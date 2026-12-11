using FluentValidation;
using Yakku.Application.Audit;
using Yakku.Application.Caching;
using Yakku.Application.Common.Exceptions;
using Yakku.Application.Common.Responses;
using Yakku.Application.PushNotifications.Interfaces;
using Yakku.Application.Streaks;
using Yakku.Application.Streaks.Interfaces;
using Yakku.Application.Polls.DTOs;
using Yakku.Application.Polls.Interfaces;
using Yakku.Application.Polls.Mapper;
using MediaOwner = Yakku.Application.Polls.MediaOwner;
using Yakku.Application.Storage;
using Yakku.Application.Users;
using Yakku.Domain.Entities;
using Yakku.Domain.Enums;
using PollEntity = Yakku.Domain.Entities.Poll;

namespace Yakku.Application.Polls.Services
{
    public class PollService : IPollService
    {
        private readonly IPollRepository _pollRepository;
        private readonly IMediaUploadSessionRepository _sessions;
        private readonly IObjectStorage _storage;
        private readonly IMediaUploadPolicy _policy;
        private readonly IValidator<CreatePollRequest> _createValidator;
        private readonly IValidator<UpdatePollRequest> _updateValidator;
        private readonly IAuditLogWriter _audit;
        private readonly IStreakService _streaks;
        private readonly ICardLifecycleNotifications _lifecycle;
        private readonly IResponseCache _cache;

        public PollService(
            IPollRepository pollRepository,
            IMediaUploadSessionRepository sessions,
            IObjectStorage storage,
            IMediaUploadPolicy policy,
            IValidator<CreatePollRequest> createValidator,
            IValidator<UpdatePollRequest> updateValidator,
            IAuditLogWriter audit,
            IStreakService streaks,
            ICardLifecycleNotifications? lifecycle = null,
            IResponseCache? cache = null)
        {
            _streaks = streaks;
            _lifecycle = lifecycle ?? NullCardLifecycleNotifications.Instance;
            _pollRepository = pollRepository;
            _sessions = sessions;
            _storage = storage;
            _policy = policy;
            _createValidator = createValidator;
            _updateValidator = updateValidator;
            _audit = audit;
            _cache = cache ?? new NullResponseCache();
        }

        public Task<PollResponse> CreateAsync(
            CreatePollRequest request,
            Guid creatorId,
            string? idempotencyKey = null,
            CancellationToken cancellationToken = default)
        {
            return AuditedAsync(
                AuditEvents.Poll.Created,
                null,
                creatorId,
                null,
                CardStatus.Draft,
                () => CreateCoreAsync(request, creatorId, idempotencyKey, cancellationToken),
                response => response.Id);
        }

        private const int MaxIdempotencyKeyLength = 128;

        private static bool IsIdempotencyKeyChar(char c) =>
            char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-' or ':' or '/';

        /// <summary>SHA-256 (hex) of the parts of a create request that define the poll, so a retry matches and a different request does not.</summary>
        private static string HashCreateRequest(CreatePollRequest request)
        {
            var options = request.Options
                .Select((option, index) => $"{option.DisplayOrder?.ToString() ?? (index + 1).ToString()}:{option.Text?.Trim()}");
            var canonical = string.Join(
                "\n",
                request.Question?.Trim(),
                request.ContentType?.Trim().ToLowerInvariant(),
                request.ExpiresAt is null ? "" : ToUtc(request.ExpiresAt)?.ToString("O"),
                request.MediaUploadSessionId?.ToString("N") ?? "",
                string.Join("|", options));
            return Convert.ToHexString(global::System.Security.Cryptography.SHA256.HashData(global::System.Text.Encoding.UTF8.GetBytes(canonical)));
        }

        /// <summary>The poll an earlier request with the same key made, or 409 when this request differs from that one.</summary>
        private async Task<PollResponse> ReplayAsync(
            PollEntity existing,
            string requestHash,
            Guid creatorId,
            CancellationToken cancellationToken)
        {
            if (!string.Equals(existing.RequestHash, requestHash, StringComparison.Ordinal))
            {
                throw Conflict("This Idempotency-Key was already used with a different request.");
            }

            return await ToResponseAsync(existing, creatorId, cancellationToken);
        }

        private async Task<PollResponse> CreateCoreAsync(
            CreatePollRequest request,
            Guid creatorId,
            string? idempotencyKey,
            CancellationToken cancellationToken)
        {
            await _createValidator.ValidateAndThrowAsync(request, cancellationToken);

            string? requestHash = null;
            if (idempotencyKey is not null)
            {
                idempotencyKey = idempotencyKey.Trim();
                if (idempotencyKey.Length is 0 or > MaxIdempotencyKeyLength
                    || !idempotencyKey.All(IsIdempotencyKeyChar))
                {
                    throw Validation("Idempotency-Key must be 1 to 128 characters: letters, digits, and . _ - : / only.");
                }

                requestHash = HashCreateRequest(request);

                // A retry (same creator, same key) gets the original poll back, before anything else is checked: its
                // media session is already attached, so the normal checks below would reject the replay.
                var existing = await _pollRepository.FindByIdempotencyKeyAsync(creatorId, idempotencyKey, cancellationToken);
                if (existing is not null)
                {
                    return await ReplayAsync(existing, requestHash, creatorId, cancellationToken);
                }
            }

            var contentType = Enum.Parse<PollContentType>(request.ContentType.Trim(), ignoreCase: true);
            MediaUploadSession? session = null;
            if (contentType == PollContentType.Question)
            {
                if (request.MediaUploadSessionId is not null)
                {
                    throw Validation("Question polls cannot have media.");
                }
            }
            else
            {
                if (request.MediaUploadSessionId is not Guid sessionId)
                {
                    throw Validation("A completed media upload is required for this poll.");
                }

                session = await _sessions.GetByIdAsync(sessionId, cancellationToken);
                if (session is null || session.UserId != creatorId)
                {
                    throw NotFound("Upload session not found");
                }

                if (!Matches(contentType, session.MediaType))
                {
                    throw Validation("Media type does not match the poll content type.");
                }

                if (session.Status is MediaUploadStatus.Pending or MediaUploadStatus.Uploading)
                {
                    throw Conflict("Media must be uploaded before creating the poll.");
                }

                if (session.Status is not MediaUploadStatus.Uploaded)
                {
                    throw Conflict("This upload can no longer be attached.");
                }

                if (await _sessions.HasBlockingSelectionAsync(
                        MediaOwner.ForUser(creatorId),
                        session.PollId,
                        session.SelectionVersion,
                        session.Id,
                        includeEqual: false,
                        cancellationToken))
                {
                    throw Conflict("This upload belongs to an older media selection.");
                }
            }

            if (request.ExpiresAt is not null && ToUtc(request.ExpiresAt) <= DateTime.UtcNow)
            {
                throw Validation("Expiry must be in the future.");
            }

            var poll = new PollEntity(
                creatorId,
                request.Question.Trim(),
                contentType,
                ToUtc(request.ExpiresAt));

            if (idempotencyKey is not null)
            {
                poll.SetIdempotency(idempotencyKey, requestHash!);
            }

            var useClientOrder = request.Options.All(option => option.DisplayOrder is > 0);
            for (var i = 0; i < request.Options.Count; i++)
            {
                var order = useClientOrder ? request.Options[i].DisplayOrder!.Value : i + 1;
                poll.AddTextOption(request.Options[i].Text!.Trim(), order);
            }

            try
            {
                await _pollRepository.ExecuteInTransactionAsync(async transactionToken =>
                {
                    await _pollRepository.AddAsync(poll, transactionToken);
                    await _pollRepository.SaveChangesAsync(transactionToken);
    
                    if (session is not null)
                    {
                        var attached = await _sessions.TryMarkAttachedAsync(
                            session.Id,
                            creatorId,
                            poll.Id,
                            transactionToken);
                        if (!attached)
                        {
                            throw Conflict("This upload can no longer be attached.");
                        }
    
                        poll.AttachMedia(CreateMedia(poll.Id, session));
                    }
    
                    await _pollRepository.SaveChangesAsync(transactionToken);
    
                    // Same transaction as the poll: a failed or rolled-back creation can never earn streak credit.
                    await _streaks.RecordAsync(creatorId, StreakActivity.PollCreated, poll.CreatedAt, transactionToken);
                }, cancellationToken);
            }
            catch (Exception exception) when (idempotencyKey is not null && _pollRepository.IsIdempotencyKeyViolation(exception))
            {
                // Two requests with the same key raced and the other one committed first: it rolled this one back (including
                // the streak credit), so replay the winner.
                var winner = await _pollRepository.FindByIdempotencyKeyAsync(creatorId, idempotencyKey, cancellationToken)
                    ?? throw Conflict("A poll with this Idempotency-Key is being created. Please retry.");
                return await ReplayAsync(winner, requestHash!, creatorId, cancellationToken);
            }

            return await ToResponseAsync(poll, creatorId, PollVoteCountSnapshot.Empty, cancellationToken);
        }

        public Task<PollResponse> UpdateAsync(
            Guid pollId,
            UpdatePollRequest request,
            Guid creatorId,
            CancellationToken cancellationToken = default)
        {
            return AuditedAsync(
                AuditEvents.Poll.Updated,
                pollId,
                creatorId,
                CardStatus.Draft,
                CardStatus.Draft,
                () => UpdateCoreAsync(pollId, request, creatorId, cancellationToken),
                response => response.Id);
        }

        private async Task<PollResponse> UpdateCoreAsync(
            Guid pollId,
            UpdatePollRequest request,
            Guid creatorId,
            CancellationToken cancellationToken)
        {
            await _updateValidator.ValidateAndThrowAsync(request, cancellationToken);

            var storageToDelete = new List<(string BucketName, string ObjectKey)>();

            await _pollRepository.ExecuteInTransactionAsync(async transactionToken =>
            {
                var poll = await GetOwnedPollAsync(pollId, creatorId, transactionToken);
                if (!poll.IsEditable)
                {
                    throw Conflict("This poll has been shared, so it can no longer be edited.");
                }

                if (request.Question is not null)
                {
                    poll.UpdateQuestion(request.Question.Trim());
                }

                if (request.ExpiresAt is not null)
                {
                    poll.UpdateExpiresAt(ToUtc(request.ExpiresAt));
                }

                if (request.Options is not null)
                {
                    var useClientOrder = request.Options.All(option => option.DisplayOrder is > 0);
                    var options = new List<(string Text, int DisplayOrder)>(request.Options.Count);
                    for (var i = 0; i < request.Options.Count; i++)
                    {
                        var order = useClientOrder ? request.Options[i].DisplayOrder!.Value : i + 1;
                        options.Add((request.Options[i].Text!.Trim(), order));
                    }

                    if (options.Count != poll.Options.Count)
                    {
                        throw Validation("The number of options cannot be changed.", "options");
                    }

                    poll.UpdateOptionTexts(options);
                }

                if (request.MediaUploadSessionIdSpecified)
                {
                    if (request.MediaUploadSessionId is null)
                    {
                        var cleared = poll.ClearMedia();
                        if (cleared is not null)
                        {
                            await _sessions.UnlinkAttachedObjectAsync(
                                cleared.BucketName,
                                cleared.ObjectKey,
                                transactionToken);
                            storageToDelete.Add((cleared.BucketName, cleared.ObjectKey));
                        }
                    }
                    else
                    {
                        await ReplaceMediaAsync(
                            poll,
                            creatorId,
                            request.MediaUploadSessionId.Value,
                            storageToDelete,
                            transactionToken);
                    }
                }

                await _pollRepository.SaveChangesAsync(transactionToken);
            }, cancellationToken);

            foreach (var item in storageToDelete.Distinct())
            {
                if (await _sessions.IsReferencedByPollMediaAsync(item.BucketName, item.ObjectKey, cancellationToken))
                {
                    continue;
                }

                try
                {
                    await _storage.DeleteAsync(item.BucketName, item.ObjectKey, cancellationToken);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                }
            }

            var updated = await GetOwnedPollAsync(pollId, creatorId, cancellationToken);
            return await ToResponseAsync(updated, creatorId, cancellationToken);
        }

        public Task<PollResponse> EditMyAnswerAsync(
            Guid pollId,
            Guid creatorId,
            Yakku.Application.Votes.DTOs.CastVoteRequest request,
            CancellationToken cancellationToken = default)
        {
            return AuditedAsync(
                AuditEvents.Poll.Updated,
                pollId,
                creatorId,
                CardStatus.Draft,
                CardStatus.Draft,
                () => EditMyAnswerCoreAsync(pollId, creatorId, request, cancellationToken),
                response => response.Id);
        }

        private async Task<PollResponse> EditMyAnswerCoreAsync(
            Guid pollId,
            Guid creatorId,
            Yakku.Application.Votes.DTOs.CastVoteRequest request,
            CancellationToken cancellationToken)
        {
            request.PollId = pollId;
            await new Yakku.Application.Votes.Validators.CastVoteValidator().ValidateAndThrowAsync(request, cancellationToken);

            var poll = await GetOwnedPollAsync(pollId, creatorId, cancellationToken);
            if (!poll.IsEditable)
            {
                throw Conflict("This poll has been shared, so your answer can no longer be changed.");
            }

            if (request.PollOptionId is { } optionId && poll.Options.All(option => option.Id != optionId))
            {
                throw Validation("Option does not belong to this poll.", "pollOptionId");
            }

            var reason = string.IsNullOrWhiteSpace(request.Reason) ? null : request.Reason.Trim();
            var saved = await _pollRepository.TryUpsertOwnerAnswerAsync(
                pollId,
                creatorId,
                request.PollOptionId,
                request.PollOptionId is null ? request.CustomAnswer!.Trim() : null,
                reason,
                cancellationToken);
            if (!saved)
            {
                throw Conflict("This poll has been shared, so your answer can no longer be changed.");
            }

            var updated = await GetOwnedPollAsync(pollId, creatorId, cancellationToken);
            return await ToResponseAsync(updated, creatorId, cancellationToken);
        }

        public async Task<PollResultsResponse> GetResultsAsync(
            Guid pollId,
            Guid? viewerId,
            CancellationToken cancellationToken = default)
        {
            var poll = await GetReadablePollAsync(pollId, viewerId, cancellationToken);
            var counts = await _pollRepository.GetVoteCountsAsync([poll.Id], cancellationToken);
            var snapshot = (counts.GetValueOrDefault(poll.Id) ?? PollVoteCountSnapshot.Empty).ForDisplay();
            return new PollResultsResponse
            {
                PollId = poll.Id,
                TotalVoteCount = snapshot.TotalVotes,
                MinVotes = snapshot.MinVotes,
                VoteProgress = snapshot.OtherVotes,
                ResultsUnlocked = snapshot.ResultsUnlocked,
                CustomAnswerCount = snapshot.CustomAnswerCount,
                TotalWhyCount = snapshot.WhyCount,
                Options = poll.Options
                    .OrderBy(option => option.SortOrder)
                    .Select(option => new PollOptionResultResponse
                    {
                        Id = option.Id,
                        Text = option.Text,
                        DisplayOrder = option.SortOrder,
                        VoteCount = snapshot.CountFor(option.Id)
                    })
                    .ToList()
            };
        }

        public Task<PollResponse> PublishAsync(
            Guid pollId,
            Guid creatorId,
            CancellationToken cancellationToken = default)
        {
            return AuditedAsync(
                AuditEvents.Poll.Published,
                pollId,
                creatorId,
                CardStatus.Draft,
                CardStatus.Active,
                () => PublishCoreAsync(pollId, creatorId, cancellationToken),
                response => response.Id);
        }

        private async Task<PollResponse> PublishCoreAsync(
            Guid pollId,
            Guid creatorId,
            CancellationToken cancellationToken)
        {
            await _pollRepository.ExecuteInTransactionAsync(async transactionToken =>
            {
                var poll = await GetOwnedPollAsync(pollId, creatorId, transactionToken);
                if (!poll.IsEditable)
                {
                    throw Conflict("Only a poll that has not been shared yet can be published.");
                }

                if (poll.ExpiresAt is not null && poll.ExpiresAt <= DateTime.UtcNow)
                {
                    throw Validation("This poll has expired.");
                }

                if (poll.Media is null && poll.ContentType != PollContentType.Question)
                {
                    await AttachCurrentSessionAsync(poll, creatorId, transactionToken);
                }

                var blocker = poll.GetPublishBlocker();
                if (blocker is not null)
                {
                    throw poll.ContentType == PollContentType.Question || poll.Media is not null
                        ? Validation(blocker)
                        : Conflict(blocker);
                }

                var published = await _pollRepository.TryMarkActiveAsync(poll.Id, creatorId, transactionToken);
                if (published != 1)
                {
                    throw Conflict("Only a poll that has not been shared yet can be published.");
                }

                poll.MarkPublished();
            }, cancellationToken);

            var publishedPoll = await GetOwnedPollAsync(pollId, creatorId, cancellationToken);
            return await ToResponseAsync(publishedPoll, creatorId, cancellationToken);
        }

        public Task<PollResponse> ClosePollAsync(
            Guid pollId,
            Guid creatorId,
            CancellationToken cancellationToken = default)
        {
            return AuditedAsync(
                AuditEvents.Poll.Closed,
                pollId,
                creatorId,
                null,
                CardStatus.Closed,
                () => CloseCoreAsync(pollId, creatorId, cancellationToken),
                response => response.Id);
        }

        private async Task<PollResponse> CloseCoreAsync(
            Guid pollId,
            Guid creatorId,
            CancellationToken cancellationToken)
        {
            var poll = await GetOwnedPollAsync(pollId, creatorId, cancellationToken);

            if (poll.Status == CardStatus.Closed)
            {
                throw Conflict("Poll is already closed.");
            }

            if (!poll.TryClose())
            {
                throw Validation("Poll cannot be closed in its current state.");
            }

            await _pollRepository.SaveChangesAsync(cancellationToken);
            await _lifecycle.NotifyPollClosedAsync(poll.Id, cancellationToken);
            await InvalidateShareAsync(poll.ShareCode, creatorId, cancellationToken);
            return await ToResponseAsync(poll, creatorId, cancellationToken);
        }

        public Task<PollResponse> ResharePollAsync(
            Guid pollId,
            Guid creatorId,
            CancellationToken cancellationToken = default)
        {
            return AuditedAsync(
                AuditEvents.Poll.Reshared,
                pollId,
                creatorId,
                CardStatus.Closed,
                CardStatus.Active,
                () => ReshareCoreAsync(pollId, creatorId, cancellationToken),
                response => response.Id);
        }

        private async Task<PollResponse> ReshareCoreAsync(
            Guid pollId,
            Guid creatorId,
            CancellationToken cancellationToken)
        {
            // Only the owner can reshare: any other caller gets the same 404 as for a poll that does not exist.
            var poll = await GetOwnedPollAsync(pollId, creatorId, cancellationToken);

            if (!poll.TryReshare(DateTime.UtcNow))
            {
                throw Conflict("Only a closed poll can be reshared.");
            }

            await _pollRepository.SaveChangesAsync(cancellationToken);
            await InvalidateShareAsync(poll.ShareCode, creatorId, cancellationToken);
            return await ToResponseAsync(poll, creatorId, cancellationToken);
        }

        private Task InvalidateShareAsync(string shareCode, Guid ownerId, CancellationToken cancellationToken) =>
            _cache.RemoveManyAsync(
                ResponseCacheKeys.AfterShareMutation(shareCode, ownerId),
                cancellationToken);

        public async Task DeletePollAsync(
            Guid pollId,
            Guid creatorId,
            CancellationToken cancellationToken = default)
        {
            await AuditedAsync(
                AuditEvents.Poll.Deleted,
                pollId,
                creatorId,
                null,
                null,
                async () =>
                {
                    await DeleteCoreAsync(pollId, creatorId, cancellationToken);
                    return pollId;
                },
                id => id);
        }

        private async Task DeleteCoreAsync(
            Guid pollId,
            Guid creatorId,
            CancellationToken cancellationToken)
        {
            var keys = new List<StoredObjectReference>();
            await _pollRepository.ExecuteInTransactionAsync(async transactionToken =>
            {
                // The owner may delete a poll in any state (draft, active, closed, expired). Its votes, options and
                // saves go with it.
                var poll = await GetOwnedPollAsync(pollId, creatorId, transactionToken);

                if (poll.Media is not null)
                {
                    keys.Add(new StoredObjectReference(Guid.Empty, poll.Media.BucketName, poll.Media.ObjectKey));
                }

                keys.AddRange(await _sessions.DetachForDeletedDraftAsync(poll.Id, transactionToken));
                await _pollRepository.DeleteDependentsAsync(poll.Id, transactionToken);
                _pollRepository.Delete(poll);
                await _pollRepository.SaveChangesAsync(transactionToken);
            }, cancellationToken);

            foreach (var group in keys.GroupBy(item => (item.BucketName, item.ObjectKey)))
            {
                if (await _sessions.IsReferencedByPollMediaAsync(group.Key.BucketName, group.Key.ObjectKey, cancellationToken))
                {
                    continue;
                }

                try
                {
                    await _storage.DeleteAsync(group.Key.BucketName, group.Key.ObjectKey, cancellationToken);
                    foreach (var item in group.Where(item => item.SessionId != Guid.Empty))
                    {
                        await _sessions.MarkPurgedAsync(item.SessionId, cancellationToken);
                    }
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    foreach (var item in group.Where(item => item.SessionId != Guid.Empty))
                    {
                        await _sessions.RecordFailureAsync(
                            item.SessionId,
                            MediaFailure.Sanitize("Storage delete failed."),
                            cancellationToken);
                    }
                }
            }
        }

        private async Task ReplaceMediaAsync(
            PollEntity poll,
            Guid creatorId,
            Guid sessionId,
            List<(string BucketName, string ObjectKey)> storageToDelete,
            CancellationToken cancellationToken)
        {
            if (poll.ContentType == PollContentType.Question)
            {
                throw Validation("Question polls cannot have media.");
            }

            var session = await _sessions.GetByIdAsync(sessionId, cancellationToken);
            if (session is null || session.UserId != creatorId)
            {
                throw NotFound("Upload session not found");
            }

            if (!Matches(poll.ContentType, session.MediaType))
            {
                throw Validation("Media type does not match the poll content type.");
            }

            if (session.Status is MediaUploadStatus.Cancelled
                or MediaUploadStatus.Failed
                or MediaUploadStatus.Expired
                or MediaUploadStatus.Attached)
            {
                throw Conflict("This upload can no longer be attached.");
            }

            if (await _sessions.HasBlockingSelectionAsync(
                    MediaOwner.ForUser(creatorId),
                    session.PollId,
                    session.SelectionVersion,
                    session.Id,
                    includeEqual: false,
                    cancellationToken))
            {
                throw Conflict("This upload belongs to an older media selection.");
            }

            var previous = poll.ClearMedia();
            if (previous is not null)
            {
                await _sessions.UnlinkAttachedObjectAsync(
                    previous.BucketName,
                    previous.ObjectKey,
                    cancellationToken);
                storageToDelete.Add((previous.BucketName, previous.ObjectKey));
            }

            if (session.Status is MediaUploadStatus.Pending or MediaUploadStatus.Uploading)
            {
                var linked = await _sessions.TryLinkPendingAsync(session.Id, creatorId, poll.Id, cancellationToken);
                if (!linked)
                {
                    throw Conflict("This upload can no longer be attached.");
                }

                return;
            }

            var attached = await _sessions.TryMarkAttachedAsync(session.Id, creatorId, poll.Id, cancellationToken);
            if (!attached)
            {
                throw Conflict("This upload can no longer be attached.");
            }

            poll.AttachMedia(CreateMedia(poll.Id, session));
        }

        private async Task AttachCurrentSessionAsync(
            PollEntity poll,
            Guid creatorId,
            CancellationToken cancellationToken)
        {
            var current = await _sessions.GetCurrentForPollAsync(poll.Id, creatorId, cancellationToken);
            if (current is null)
            {
                throw Conflict("This poll needs one matching media item before it can be published.");
            }

            if (current.Status is MediaUploadStatus.Pending or MediaUploadStatus.Uploading)
            {
                throw Conflict("Media is still uploading.");
            }

            if (current.Status != MediaUploadStatus.Uploaded || !poll.MatchesMedia(current.MediaType))
            {
                throw Conflict("This poll needs one matching media item before it can be published.");
            }

            var attached = await _sessions.TryMarkAttachedAsync(current.Id, creatorId, poll.Id, cancellationToken);
            if (!attached)
            {
                throw Conflict("This upload can no longer be attached.");
            }

            poll.AttachMedia(CreateMedia(poll.Id, current));
            await _pollRepository.SaveChangesAsync(cancellationToken);
        }

        private async Task<PollEntity> GetReadablePollAsync(
            Guid pollId,
            Guid? viewerId,
            CancellationToken cancellationToken)
        {
            var poll = await _pollRepository.GetByIdAsync(pollId, cancellationToken);
            if (poll is null)
            {
                throw NotFound("Poll not found");
            }

            EnsureReadable(poll, viewerId);
            return poll;
        }

        private static void EnsureReadable(PollEntity poll, Guid? viewerId)
        {
            var isOwner = viewerId is Guid userId && userId == poll.CreatorId;
            var isActive = poll.Status == CardStatus.Active;
            if (!isActive && !isOwner)
            {
                throw NotFound("Poll not found");
            }
        }

        private async Task<PollEntity> GetOwnedPollAsync(
            Guid pollId,
            Guid creatorId,
            CancellationToken cancellationToken)
        {
            var poll = await _pollRepository.GetByIdAndCreatorAsync(pollId, creatorId, cancellationToken);
            if (poll is null)
            {
                // The caller still gets a plain 404 (no existence leak), but an attempt on someone
                // else's poll is recorded as a permission failure.
                if (await _pollRepository.GetByIdAsync(pollId, cancellationToken) is not null)
                {
                    await _audit.WritePollAsync(
                        new PollAuditEntry(
                            pollId,
                            AuditActorType.User,
                            creatorId,
                            AuditEvents.Poll.PermissionDenied,
                            AuditOutcome.Denied,
                            ErrorCode: ApiErrorCodes.NotFound),
                        CancellationToken.None);
                }

                throw NotFound("Poll not found");
            }

            return poll;
        }

        private async Task<T> AuditedAsync<T>(
            string eventType,
            Guid? pollId,
            Guid actorId,
            CardStatus? fromStatus,
            CardStatus? toStatus,
            Func<Task<T>> action,
            Func<T, Guid?> pollIdOf)
        {
            T result;
            try
            {
                result = await action();
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                var errorCode = exception switch
                {
                    AppException app => app.ErrorCode,
                    ValidationException => ApiErrorCodes.ValidationError,
                    _ => exception.GetType().Name
                };

                await _audit.WritePollAsync(
                    new PollAuditEntry(
                        pollId,
                        AuditActorType.User,
                        actorId,
                        AuditEvents.Poll.OperationFailed,
                        AuditOutcome.Failure,
                        fromStatus?.ToString().ToLowerInvariant(),
                        toStatus?.ToString().ToLowerInvariant(),
                        errorCode,
                        Metadata: new Dictionary<string, string?> { ["attempted"] = eventType }),
                    CancellationToken.None);
                throw;
            }

            _ = _audit.WritePollAsync(
                new PollAuditEntry(
                    pollId ?? pollIdOf(result),
                    AuditActorType.User,
                    actorId,
                    eventType,
                    AuditOutcome.Success,
                    fromStatus?.ToString().ToLowerInvariant(),
                    toStatus?.ToString().ToLowerInvariant()),
                CancellationToken.None);
            return result;
        }

        private async Task<PollResponse> ToResponseAsync(
            PollEntity poll,
            Guid? viewerId,
            CancellationToken cancellationToken)
        {
            var counts = await _pollRepository.GetVoteCountsAsync([poll.Id], cancellationToken);
            return await ToResponseAsync(
                poll,
                viewerId,
                counts.GetValueOrDefault(poll.Id) ?? PollVoteCountSnapshot.Empty,
                cancellationToken);
        }

        private async Task<PollResponse> ToResponseAsync(
            PollEntity poll,
            Guid? viewerId,
            PollVoteCountSnapshot counts,
            CancellationToken cancellationToken)
        {
            var response = poll.ToResponse(counts);
            if (poll.Media is not null && response.Media is not null)
            {
                var download = await _storage.CreateDownloadUrlAsync(
                    poll.Media.BucketName,
                    poll.Media.ObjectKey,
                    _policy.DownloadUrlLifetime,
                    cancellationToken);
                response.Media.Url = download.Url;
                response.Media.UrlExpiresAt = download.ExpiresAt;
                response.MediaReadiness = "ready";
                return response;
            }

            if (viewerId == poll.CreatorId)
            {
                var current = await _sessions.GetCurrentForPollAsync(poll.Id, poll.CreatorId, cancellationToken);
                if (current?.Status is MediaUploadStatus.Pending or MediaUploadStatus.Uploading)
                {
                    response.MediaReadiness = "pending";
                }
            }

            return response;
        }

        private static PollMedia CreateMedia(Guid pollId, MediaUploadSession session)
        {
            var size = session.ActualFileSize ?? session.ExpectedFileSize ?? 0;
            return new PollMedia(
                pollId,
                session.MediaType,
                session.BucketName,
                session.ObjectKey,
                session.MimeType,
                size,
                durationMs: session.DurationMs,
                thumbnailObjectKey: null);
        }

        private static bool Matches(PollContentType contentType, PollMediaType mediaType)
        {
            return contentType switch
            {
                PollContentType.Image => mediaType == PollMediaType.Image,
                PollContentType.Video => mediaType == PollMediaType.Video,
                PollContentType.Audio => mediaType == PollMediaType.Audio,
                _ => false
            };
        }

        private static DateTime? ToUtc(DateTime? value)
        {
            if (value is null)
            {
                return null;
            }

            return value.Value.Kind switch
            {
                DateTimeKind.Utc => value,
                DateTimeKind.Local => value.Value.ToUniversalTime(),
                _ => DateTime.SpecifyKind(value.Value, DateTimeKind.Utc)
            };
        }

        private static AppException NotFound(string message)
        {
            return new AppException(404, ApiErrorCodes.NotFound, message);
        }

        private static AppException Conflict(string message)
        {
            return new AppException(409, ApiErrorCodes.Conflict, message);
        }

        private static AppException Validation(string message, string? field = null)
        {
            return new AppException(400, ApiErrorCodes.ValidationError, message, field);
        }
    }
}
