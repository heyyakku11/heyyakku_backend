using FluentValidation;
using Microsoft.Extensions.Options;
using Yakku.Application.AskBack.Interfaces;
using Yakku.Application.Caching;
using Yakku.Application.Checks.DTOs;
using Yakku.Application.Checks.Interfaces;
using Yakku.Application.Checks.Themes;
using Yakku.Application.Common;
using Yakku.Application.Common.Exceptions;
using Yakku.Application.Common.Responses;
using Yakku.Application.Configuration;
using Yakku.Application.Polls;
using Yakku.Application.PushNotifications.Interfaces;
using Yakku.Application.Streaks;
using Yakku.Application.Streaks.Interfaces;
using Yakku.Application.Users;
using Yakku.Application.Votes;
using Yakku.Domain.Entities;
using Yakku.Domain.Enums;

namespace Yakku.Application.Checks.Services
{
    /// <summary>Made fun cards (table user_fun_cards). Same lifecycle as a made check: draft, editable until shared, then active.</summary>
    public class UserFunCardService : IUserFunCardService
    {
        private const int ShareCodeAttempts = 5;

        private readonly IFunCardRepository _templates;
        private readonly IUserFunCardRepository _funCards;
        private readonly IValidator<CastCheckVoteRequest> _voteValidator;
        private readonly IStreakService _streaks;
        private readonly ICardLifecycleNotifications _lifecycle;
        private readonly IUserBlockLookup? _blocks;
        private readonly IResponseCache _cache;
        private readonly ResponseCacheOptions _cacheOptions;

        public UserFunCardService(
            IFunCardRepository templates,
            IUserFunCardRepository funCards,
            IValidator<CastCheckVoteRequest> voteValidator,
            IStreakService streaks,
            ICardLifecycleNotifications? lifecycle = null,
            IUserBlockLookup? blocks = null,
            IResponseCache? cache = null,
            IOptions<ResponseCacheOptions>? cacheOptions = null)
        {
            _templates = templates;
            _funCards = funCards;
            _blocks = blocks;
            _voteValidator = voteValidator;
            _streaks = streaks;
            _lifecycle = lifecycle ?? NullCardLifecycleNotifications.Instance;
            _cache = cache ?? new NullResponseCache();
            _cacheOptions = cacheOptions?.Value ?? new ResponseCacheOptions();
        }

        public async Task<UserCheckResponse> MakeAsync(
            Guid userId,
            MakeCheckRequest request,
            CancellationToken cancellationToken = default)
        {
            if (request.CheckId == Guid.Empty)
            {
                throw new AppException(
                    400,
                    ApiErrorCodes.ValidationError,
                    "checkId is required.",
                    "checkId");
            }

            var answer = new CastCheckVoteRequest
            {
                CheckOptionId = request.CheckOptionId,
                CustomAnswer = request.CustomAnswer,
                Reason = request.Reason
            };
            await _voteValidator.ValidateAndThrowAsync(answer, cancellationToken);

            // Only active fun cards can be made.
            var check = await _templates.GetActiveByIdAsync(request.CheckId, cancellationToken)
                ?? throw CheckExceptions.NotFound();

            var used = await _funCards.GetUserFunCardsByCheckAsync(userId, cancellationToken);
            if (used.ContainsKey(check.Id))
            {
                throw CheckExceptions.AlreadyUsed();
            }

            for (var attempt = 0; attempt < ShareCodeAttempts; attempt++)
            {
                // A made check starts as a draft with no expiry; sharing it activates it and starts the 24 hour clock.
                var userFunCard = UserFunCard.Create(userId, check.Id, ShareCodeGenerator.New());

                // The maker's own answer is saved together with the check, so a check is never used without one.
                var ownerAnswer = BuildVote(userFunCard.Id, check, userId, answer);
                // Making a check earns the streak day in the same transaction that stores it.
                if (await _funCards.TryAddUserFunCardAsync(
                        userFunCard,
                        ownerAnswer,
                        token => _streaks.RecordAsync(
                            userId, StreakActivity.CheckMade, userFunCard.CreatedAt, token),
                        cancellationToken))
                {
                    await _cache.RemoveManyAsync(
                        ResponseCacheKeys.AfterUserMadeCard(
                            userId,
                            CheckWeek.Current(),
                            check.CardThemeId),
                        cancellationToken);

                    var saved = await _funCards.GetUserFunCardByIdAsync(userFunCard.Id, cancellationToken)
                        ?? throw CheckExceptions.NotFound();
                    return await MapUserFunCardAsync(saved, userId, cancellationToken);
                }
            }

            throw new AppException(
                500,
                ApiErrorCodes.InternalServerError,
                "Could not create a share code. Please try again.");
        }

        public Task<UserChecksPage> GetMineAsync(
            Guid userId,
            string? cursor,
            CancellationToken cancellationToken = default)
        {
            return _cache.GetOrSetAsync(
                ResponseCacheKeys.FunCardsMine(userId, cursor),
                _cacheOptions.ListSoft,
                _cacheOptions.ListHard,
                ct => LoadMineAsync(userId, cursor, ct),
                cancellationToken);
        }

        private async Task<UserChecksPage> LoadMineAsync(
            Guid userId,
            string? cursor,
            CancellationToken cancellationToken)
        {
            var decoded = PollCursor.TryDecode(cursor);
            var take = PollCursor.PageSize + 1;
            var items = await _funCards.GetUserFunCardsPageAsync(
                userId,
                decoded?.CreatedAt,
                decoded?.Id,
                take,
                cancellationToken);

            var hasMore = items.Count > PollCursor.PageSize;
            var page = items.Take(PollCursor.PageSize).ToList();
            var tallies = await _funCards.GetVoteCountsAsync(
                page.Select(item => item.Id).ToArray(),
                cancellationToken);

            var mapped = new List<UserCheckResponse>(page.Count);
            foreach (var item in page)
            {
                var tally = tallies.GetValueOrDefault(item.Id) ?? PollVoteCountSnapshot.Empty;
                mapped.Add(ToUserCheckResponse(item, userId, tally, myVote: null, summaryOnly: true));
            }

            string? nextCursor = null;
            if (hasMore && page.Count > 0)
            {
                var last = page[^1];
                nextCursor = PollCursor.Encode(last.CreatedAt, last.Id);
            }

            return new UserChecksPage
            {
                Items = mapped,
                Meta = PaginationMeta.ForCursor(PollCursor.PageSize, nextCursor, hasMore)
            };
        }

        public async Task<UserCheckResponse> EditMyAnswerAsync(
            Guid userFunCardId,
            Guid userId,
            CastCheckVoteRequest request,
            CancellationToken cancellationToken = default)
        {
            await _voteValidator.ValidateAndThrowAsync(request, cancellationToken);

            var item = await _funCards.GetOwnedUserFunCardForUpdateAsync(userFunCardId, userId, cancellationToken)
                ?? throw CheckExceptions.NotFound();
            if (!item.IsEditable)
            {
                throw CheckExceptions.NotEditable();
            }

            var card = await _funCards.GetUserFunCardByIdAsync(userFunCardId, cancellationToken)
                ?? throw CheckExceptions.NotFound();
            var answer = BuildVote(userFunCardId, card.FunCard, userId, request);
            var existing = await _funCards.GetOwnerVoteForUpdateAsync(userFunCardId, userId, cancellationToken)
                ?? throw CheckExceptions.NotFound();

            // Replace the owner's answer; the activation update only flips editable cards, so a share racing this
            // edit either wins (this edit is rejected on save below) or loses (the edit lands first).
            existing.ReplaceAnswer(answer.FunCardOptionId, answer.CustomAnswer, answer.Reason);
            if (!await _funCards.TryReplaceOwnerAnswerAsync(existing, cancellationToken))
            {
                throw CheckExceptions.NotEditable();
            }

            await InvalidateShareAsync(item.ShareCode, userId, cancellationToken);
            var updated = await _funCards.GetUserFunCardByIdAsync(userFunCardId, cancellationToken)
                ?? throw CheckExceptions.NotFound();
            return await MapUserFunCardAsync(updated, userId, cancellationToken);
        }

        public async Task<UserCheckResponse> GetMineByIdAsync(
            Guid userFunCardId,
            Guid userId,
            CancellationToken cancellationToken = default)
        {
            var item = await _funCards.GetUserFunCardByIdAsync(userFunCardId, cancellationToken);
            if (item is null || item.UserId != userId)
            {
                throw CheckExceptions.NotFound();
            }

            return await MapUserFunCardAsync(item, userId, cancellationToken);
        }

        public async Task<UserCheckResponse> GetSharedAsync(
            string shareCode,
            Guid? userId,
            CancellationToken cancellationToken = default)
        {
            var item = await _funCards.GetUserFunCardByShareCodeAsync(shareCode, cancellationToken)
                ?? throw CheckExceptions.NotFound();
            return await MapUserFunCardAsync(item, userId, cancellationToken);
        }

        public async Task<UserCheckResponse> CloseMineAsync(
            Guid userFunCardId,
            Guid userId,
            CancellationToken cancellationToken = default)
        {
            var item = await _funCards.GetOwnedUserFunCardForUpdateAsync(userFunCardId, userId, cancellationToken)
                ?? throw CheckExceptions.NotFound();

            if (!item.TryClose())
            {
                throw CheckExceptions.AlreadyClosed();
            }

            await _funCards.SaveAsync(cancellationToken);
            await _lifecycle.NotifyCheckClosedAsync(userFunCardId, cancellationToken);
            await InvalidateShareAsync(item.ShareCode, userId, cancellationToken);
            var closed = await _funCards.GetUserFunCardByIdAsync(userFunCardId, cancellationToken)
                ?? throw CheckExceptions.NotFound();
            return await MapUserFunCardAsync(closed, userId, cancellationToken);
        }

        public async Task<UserCheckResponse> ReshareMineAsync(
            Guid userFunCardId,
            Guid userId,
            CancellationToken cancellationToken = default)
        {
            var item = await _funCards.GetOwnedUserFunCardForUpdateAsync(userFunCardId, userId, cancellationToken)
                ?? throw CheckExceptions.NotFound();

            if (!item.TryReshare(DateTime.UtcNow))
            {
                throw CheckExceptions.NotClosed();
            }

            await _funCards.SaveAsync(cancellationToken);
            await InvalidateShareAsync(item.ShareCode, userId, cancellationToken);
            var reopened = await _funCards.GetUserFunCardByIdAsync(userFunCardId, cancellationToken)
                ?? throw CheckExceptions.NotFound();
            return await MapUserFunCardAsync(reopened, userId, cancellationToken);
        }

        public async Task DeleteMineAsync(
            Guid userFunCardId,
            Guid userId,
            CancellationToken cancellationToken = default)
        {
            var item = await _funCards.GetOwnedUserFunCardForUpdateAsync(userFunCardId, userId, cancellationToken)
                ?? throw CheckExceptions.NotFound();
            var shareCode = item.ShareCode;
            await _funCards.DeleteUserFunCardAsync(item, cancellationToken);
            await _cache.RemoveManyAsync(
                ResponseCacheKeys.AfterUserMadeCard(userId, CheckWeek.Current()),
                cancellationToken);
            await InvalidateShareAsync(shareCode, userId, cancellationToken);
        }

        private async Task InvalidateShareAsync(string shareCode, Guid ownerId, CancellationToken cancellationToken)
        {
            var keys = ResponseCacheKeys.AfterShareMutation(shareCode, ownerId)
                .Concat(ResponseCacheKeys.AfterAskListMutation(ownerId))
                .ToArray();
            await _cache.RemoveManyAsync(keys, cancellationToken);
        }

        public async Task<CheckVoteResponse> VoteAsync(
            string shareCode,
            Guid userId,
            CastCheckVoteRequest request,
            CancellationToken cancellationToken = default)
        {
            await _voteValidator.ValidateAndThrowAsync(request, cancellationToken);

            var item = await _funCards.GetUserFunCardByShareCodeAsync(shareCode, cancellationToken)
                ?? throw CheckExceptions.NotFound();

            // A card whose owner blocked the voter reads exactly like a closed one.
            if (item.Status != CardStatus.Active
                || item.IsClosed
                || (item.UserId != userId
                    && _blocks is not null
                    && await _blocks.IsBlockedAsync(item.UserId, userId, cancellationToken)))
            {
                throw new AppException(400, ApiErrorCodes.ValidationError, "This check is not accepting answers.");
            }

            if (item.UserId == userId)
            {
                throw new AppException(
                    403,
                    ApiErrorCodes.Forbidden,
                    "You cannot answer your own check.");
            }

            if (await _funCards.GetViewerVoteAsync(item.Id, userId, cancellationToken) is not null)
            {
                throw VoteExceptions.AlreadyVoted();
            }

            var vote = BuildVote(item.Id, item.FunCard, userId, request);
            await _funCards.AddVoteAsync(vote, cancellationToken);

            var keys = new List<string>(ResponseCacheKeys.AfterShareMutation(item.ShareCode, item.UserId, userId))
            {
                ResponseCacheKeys.CheckCustomAnswers(item.Id, item.UserId)
            };
            if (request.CheckOptionId is { } optionId)
            {
                keys.Add(ResponseCacheKeys.CheckOptionReasons(item.Id, optionId, item.UserId));
            }

            await _cache.RemoveManyAsync(keys, cancellationToken);

            return new CheckVoteResponse
            {
                Id = vote.Id,
                UserCheckId = vote.UserFunCardId,
                CheckOptionId = vote.FunCardOptionId,
                CustomAnswer = vote.CustomAnswer,
                Reason = vote.Reason,
                CreatedAt = vote.CreatedAt
            };
        }

        /// <summary>Builds the vote from an already validated request (exactly one of option or custom answer).</summary>
        private static UserFunCardVote BuildVote(Guid userFunCardId, FunCard check, Guid voterId, CastCheckVoteRequest request)
        {
            var reason = string.IsNullOrWhiteSpace(request.Reason) ? null : request.Reason.Trim();

            if (request.CheckOptionId is not null)
            {
                var option = check.Options.FirstOrDefault(candidate => candidate.Id == request.CheckOptionId.Value);
                if (option is null)
                {
                    throw new AppException(
                        400,
                        ApiErrorCodes.ValidationError,
                        "Option does not belong to this check.",
                        "checkOptionId");
                }

                return UserFunCardVote.ForOption(userFunCardId, check.Id, option.Id, voterId, reason);
            }

            return UserFunCardVote.ForCustomAnswer(userFunCardId, check.Id, request.CustomAnswer!.Trim(), voterId, reason);
        }

        private async Task<UserCheckResponse> MapUserFunCardAsync(
            UserFunCard item,
            Guid? viewerId,
            CancellationToken cancellationToken)
        {
            var tallies = await _funCards.GetVoteCountsAsync([item.Id], cancellationToken);
            var tally = tallies.GetValueOrDefault(item.Id) ?? PollVoteCountSnapshot.Empty;
            UserFunCardVote? myVote = null;
            if (viewerId is { } vid)
            {
                myVote = await _funCards.GetViewerVoteAsync(item.Id, vid, cancellationToken);
            }

            return ToUserCheckResponse(item, viewerId, tally, myVote, summaryOnly: false);
        }

        private static UserCheckResponse ToUserCheckResponse(
            UserFunCard item,
            Guid? viewerId,
            PollVoteCountSnapshot tally,
            UserFunCardVote? myVote,
            bool summaryOnly)
        {
            var display = tally.ForDisplay();
            var isOwner = item.UserId == viewerId;
            var voteProgress = display.OtherVotes;
            var unlocked = display.ResultsUnlocked;
            var showResults = unlocked && (isOwner || myVote is not null);

            var theme = CheckThemeMapper.ToResponse(item.FunCard);
            var options = summaryOnly
                ? []
                : item.FunCard.Options
                    .OrderBy(option => option.SortOrder)
                    .Select(option => new UserCheckOptionResponse
                    {
                        Id = option.Id,
                        Text = option.Text,
                        Votes = showResults ? display.CountFor(option.Id) : null,
                        WhyCount = showResults ? display.WhyCountFor(option.Id) : null
                    })
                    .ToList();

            return new UserCheckResponse
            {
                CheckType = theme.CheckType,
                Theme = summaryOnly
                    ? new CheckThemeResponse
                    {
                        CheckType = theme.CheckType,
                        CheckTypeId = theme.CheckTypeId,
                        IsLegacy = theme.IsLegacy
                    }
                    : theme,
                Id = item.Id,
                CheckId = item.FunCardId,
                Title = item.FunCard.Title,
                Question = item.FunCard.Question,
                BackgroundColor = theme.Config.BackgroundColor,
                ShareCode = item.ShareCode,
                Status = item.Status.ToString().ToUpperInvariant(),
                IsEditable = item.IsEditable,
                ExpiresAt = item.ExpiresAt,
                IsClosed = item.IsClosed,
                ClosedAt = item.ClosedAt,
                IsOwner = isOwner,
                MyVoteOptionId = summaryOnly ? null : myVote?.FunCardOptionId,
                MyCustomAnswer = summaryOnly ? null : myVote?.CustomAnswer,
                TotalVotes = showResults ? display.TotalVotes : null,
                MinVotes = OperationalSettings.Results.MinVotesToReveal,
                VoteProgress = voteProgress,
                ResultsUnlocked = unlocked,
                CustomAnswerVotes = showResults ? display.CustomAnswerCount : null,
                Options = options,
                CreatedAt = item.CreatedAt
            };
        }

    }
}
