using System.Text.Json;
using FluentValidation;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Yakku.Application.AskBack.DTOs;
using Yakku.Application.AskBack.Interfaces;
using Yakku.Application.Caching;
using Yakku.Application.Common;
using Yakku.Application.Common.Exceptions;
using Yakku.Application.Common.Responses;
using Yakku.Application.Configuration;
using Yakku.Application.Entitlements;
using Yakku.Application.Notifications.Interfaces;
using Yakku.Application.PushNotifications;
using Yakku.Domain.Entities;
using Yakku.Domain.Enums;

namespace Yakku.Application.AskBack.Services
{
    /// <summary>
    /// Ask Back business rules. Identities come from the database and the caller's token, never from the request.
    /// A user who is not a participant of a conversation gets a 404, the same as for one that does not exist, so
    /// conversation ids reveal nothing.
    /// </summary>
    public class AskBackService : IAskBackService, IConversationTopUpGate
    {
        private readonly IAskBackRepository _repository;
        private readonly IAskBackRealtime _realtime;
        private readonly INotificationRepository _notifications;
        private readonly IValidator<CreateAskBackConversationRequest> _createValidator;
        private readonly IValidator<SendAskBackMessageRequest> _sendValidator;
        private readonly IValidator<MarkAskBackReadRequest> _readValidator;
        private readonly IValidator<BlockAskBackRequest> _blockValidator;
        private readonly IEntitlementService _entitlements;
        private readonly IResponseCache _cache;
        private readonly ResponseCacheOptions _cacheOptions;
        private readonly TimeProvider _time;
        private readonly ILogger<AskBackService> _logger;
        private readonly IAskBackPresence _presence;

        public AskBackService(
            IAskBackRepository repository,
            IAskBackRealtime realtime,
            INotificationRepository notifications,
            IValidator<CreateAskBackConversationRequest> createValidator,
            IValidator<SendAskBackMessageRequest> sendValidator,
            IValidator<MarkAskBackReadRequest> readValidator,
            IValidator<BlockAskBackRequest> blockValidator,
            IEntitlementService entitlements,
            TimeProvider time,
            ILogger<AskBackService> logger,
            IResponseCache? cache = null,
            IOptions<ResponseCacheOptions>? cacheOptions = null,
            IAskBackPresence? presence = null)
        {
            _entitlements = entitlements;
            _repository = repository;
            _realtime = realtime;
            _presence = presence ?? new NullAskBackPresence();
            _notifications = notifications;
            _cache = cache ?? new NullResponseCache();
            _cacheOptions = cacheOptions?.Value ?? new ResponseCacheOptions();
            _createValidator = createValidator;
            _sendValidator = sendValidator;
            _readValidator = readValidator;
            _blockValidator = blockValidator;
            _time = time;
            _logger = logger;
        }

        public async Task<(AskBackConversationResponse Conversation, bool Created)> CreateConversationAsync(
            Guid userId,
            CreateAskBackConversationRequest request,
            CancellationToken cancellationToken = default)
        {
            await _createValidator.ValidateAndThrowAsync(request, cancellationToken);

            var vote = await _repository.FindVoteContextAsync(request.VoteId, cancellationToken);

            // Not the owner is a 404, like the reasons list: a vote id says nothing to anyone but the owner.
            if (vote is null || vote.OwnerId != userId)
            {
                throw NotFound("Answer not found.");
            }

            if (vote.VoterId == userId)
            {
                throw new AppException(
                    400,
                    ApiErrorCodes.ValidationError,
                    "You cannot ask yourself back.",
                    "voteId");
            }

            // Reasons are revealed only once enough other people answered; so is Ask Back.
            if (vote.OtherVotes < OperationalSettings.Results.MinVotesToReveal)
            {
                throw NotFound("Answer not found.");
            }

            // The caller owns the vote, so is the asker of its conversation: return it as it is.
            var existingId = await _repository.FindConversationIdByVoteAsync(vote.VoteId, cancellationToken);
            if (existingId is { } found)
            {
                return (await LoadDetailsAsync(found, userId, cancellationToken), false);
            }

            if (vote.VoterRole != VoterRole.User)
            {
                throw NotAllowed("This answerer cannot be asked back.");
            }

            if (!vote.HasReason)
            {
                throw new AppException(
                    400,
                    ApiErrorCodes.ValidationError,
                    "This answer has no reason to ask about.",
                    "voteId");
            }

            var usable = await _repository.GetUsableUserIdsAsync([userId, vote.VoterId], cancellationToken);
            if (!usable.Contains(userId) || !usable.Contains(vote.VoterId))
            {
                throw NotAllowed("This answerer cannot be asked back.");
            }

            // The voter decides whether the people they answered may start a conversation.
            if (!await _repository.AcceptsAskBacksAsync(vote.VoterId, cancellationToken))
            {
                throw NotAllowed("This answerer cannot be asked back.");
            }

            // Someone who blocked the other (either way) cannot start a new conversation with them, and is not told why.
            if (await _repository.IsBlockedEitherWayAsync(userId, vote.VoterId, cancellationToken))
            {
                throw NotAllowed("This answerer cannot be asked back.");
            }

            // Who may ask back: a card unlocked by a plan ticket (or automatically by an unlimited plan) or on its
            // own, or, once per user, a reason that is readable on the free plan (the user's one free ask back).
            var useFreeAsk = false;
            var access = await _entitlements.GetCardAccessAsync(
                userId, vote.ContentType, vote.ContentId, cancellationToken);
            if (!access.Unlocked)
            {
                if (access.CanAutoUnlock)
                {
                    if (!await _entitlements.TryAutoUnlockAsync(
                            userId, vote.ContentType, vote.ContentId, cancellationToken))
                    {
                        throw Locked();
                    }
                }
                else
                {
                    // The free ask is the only way left, and only on a reason the owner can read for free. Spending
                    // it is decided atomically when the conversation is saved.
                    if (!await _repository.IsFreeAskAvailableAsync(userId, cancellationToken)
                        || !await _repository.IsTopAskableReasonAsync(vote, cancellationToken))
                    {
                        throw Locked();
                    }

                    useFreeAsk = true;
                }
            }
            else if (access.Paused)
            {
                throw new AppException(
                    403,
                    ApiErrorCodes.AskBackPlanExpired,
                    "Your plan has expired. Choose a plan to keep asking back on this card.");
            }

            var now = _time.GetUtcNow().UtcDateTime;
            var conversation = AskBackConversation.Create(
                vote.ContentType,
                vote.ContentId,
                vote.VoteId,
                userId,
                vote.VoterId,
                now,
                isFreeAsk: useFreeAsk);

            Guid conversationId;
            bool created;
            if (useFreeAsk)
            {
                var (outcome, freeId) = await _repository.AddFreeAskConversationAsync(
                    conversation, now, cancellationToken);
                if (outcome == FreeAskOutcome.AlreadyUsed)
                {
                    throw Locked();
                }

                conversationId = freeId!.Value;
                created = outcome == FreeAskOutcome.Created;
                if (created)
                {
                    // The profile shows whether the free ask is still available.
                    await _cache.RemoveManyAsync(ResponseCacheKeys.AfterUserProfileChange(userId), cancellationToken);
                }
            }
            else
            {
                (conversationId, created) = await _repository.AddOrGetAsync(conversation, cancellationToken);
            }

            if (created)
            {
                _logger.LogInformation("Ask Back conversation {ConversationId} created.", conversationId);
            }

            await _cache.RemoveManyAsync(ResponseCacheKeys.AfterAskBackListChange(userId), cancellationToken);
            if (vote.VoterId != userId)
            {
                await _cache.RemoveManyAsync(ResponseCacheKeys.AfterAskBackListChange(vote.VoterId), cancellationToken);
            }

            var details = await LoadDetailsAsync(conversationId, userId, cancellationToken);
            return (details, created);
        }

        public Task<AskBackPage<AskBackConversationListItemResponse>> ListConversationsAsync(
            Guid userId,
            string? cursor,
            int? limit,
            CancellationToken cancellationToken = default)
        {
            // Only cache the default page size so limit variants do not thrash Redis.
            var pageSize = ClampPageSize(limit, AskBackOptions.ConversationPageSize);
            if (pageSize != AskBackOptions.ConversationPageSize)
            {
                return LoadConversationsAsync(userId, cursor, pageSize, cancellationToken);
            }

            return _cache.GetOrSetAsync(
                ResponseCacheKeys.AskBackList(userId, cursor),
                _cacheOptions.AskBackListSoft,
                _cacheOptions.AskBackListHard,
                ct => LoadConversationsAsync(userId, cursor, pageSize, ct),
                cancellationToken);
        }

        private async Task<AskBackPage<AskBackConversationListItemResponse>> LoadConversationsAsync(
            Guid userId,
            string? cursor,
            int pageSize,
            CancellationToken cancellationToken)
        {
            var page = await _repository.ListAsync(
                userId,
                AskBackCursor.TryDecode(cursor),
                pageSize,
                cancellationToken);

            if (page.Items.Count == 0)
            {
                return page;
            }

            var conversations = await _repository.FindForParticipantsAsync(
                page.Items.Select(item => item.Id).ToArray(),
                userId,
                cancellationToken);
            var byId = conversations.ToDictionary(conversation => conversation.Id);
            var freeLimit = await _entitlements.GetFreeMessageLimitAsync(cancellationToken);
            var accessByConversation = new Dictionary<Guid, (int? MessageLimit, bool Paused, bool Unlocked, bool EnforceTurns)>();

            foreach (var group in conversations.GroupBy(c => c.CreatorUserId))
            {
                if (group.Key is not { } askerId)
                {
                    foreach (var conversation in group)
                    {
                        accessByConversation[conversation.Id] = (freeLimit, false, false, true);
                    }

                    continue;
                }

                var cards = group
                    .Select(c => (c.ContentType, c.ContentId))
                    .Distinct()
                    .ToArray();
                var batch = await _entitlements.GetCardAccessBatchAsync(askerId, cards, cancellationToken);
                foreach (var conversation in group)
                {
                    // A card with no row here is treated as locked: the asker gets the free limit.
                    var access = batch.GetValueOrDefault((conversation.ContentType, conversation.ContentId));
                    accessByConversation[conversation.Id] = access is null
                        ? (LimitFor(conversation, freeLimit, false), false, false, true)
                        : (LimitFor(conversation, access.MessageLimit, access.Unlocked), access.Paused, access.Unlocked,
                            EnforceTurnsFor(access.Plan));
                }
            }

            foreach (var item in page.Items)
            {
                if (!byId.TryGetValue(item.Id, out var conversation))
                {
                    continue;
                }

                var (messageLimit, paused, unlocked, enforceTurns) = accessByConversation.GetValueOrDefault(
                    item.Id,
                    (freeLimit, false, false, true));
                var turn = conversation.TurnFor(userId, messageLimit, enforceTurns);
                item.Turn = turn.ToString().ToLowerInvariant();
                item.FreeFlow = !enforceTurns;
                item.MessagesLeft = conversation.MessagesLeft(userId, messageLimit);
                item.IsPaused = paused;
                item.CanSend = conversation.CanSend && !paused && turn == AskBackTurn.Me;
                item.CanTopUp = conversation.TopUpBlockReason(userId, messageLimit, unlocked, paused) is null;
                item.CanUpgrade = conversation.CanContinueWithPlan(userId, messageLimit, unlocked, paused);
            }

            return page;
        }

        public async Task<AskBackConversationResponse> GetConversationAsync(
            Guid userId,
            Guid conversationId,
            CancellationToken cancellationToken = default)
        {
            return await LoadDetailsAsync(conversationId, userId, cancellationToken);
        }

        public async Task<AskBackPage<AskBackMessageResponse>> ListMessagesAsync(
            Guid userId,
            Guid conversationId,
            string? cursor,
            string? direction,
            int? limit,
            CancellationToken cancellationToken = default)
        {
            var newer = ParseDirection(direction);
            if (newer && string.IsNullOrWhiteSpace(cursor))
            {
                throw new AppException(
                    400,
                    ApiErrorCodes.ValidationError,
                    "A cursor is required to load newer messages.",
                    "cursor");
            }

            return await _repository.ListMessagesAsync(
                    conversationId,
                    userId,
                    AskBackCursor.TryDecode(cursor),
                    newer,
                    ClampPageSize(limit, AskBackOptions.MessagePageSize),
                    cancellationToken)
                ?? throw NotFound("Conversation not found.");
        }

        /// <summary>How many times a send without turns (Yakku Love) is tried when it keeps losing the counter race.</summary>
        private const int FreeFlowSendAttempts = 5;

        /// <summary>
        /// A send without turns lost the race on the conversation's message counters: someone else's message was
        /// saved first. Nothing was saved, so the send can simply be run again against the new counts.
        /// </summary>
        private sealed class FreeFlowSendConflictException : Exception
        {
            public FreeFlowSendConflictException(AppException original)
                : base(original.Message, original)
            {
                Original = original;
            }

            public AppException Original { get; }
        }

        public async Task<AskBackMessageResponse> SendMessageAsync(
            Guid userId,
            Guid conversationId,
            SendAskBackMessageRequest request,
            CancellationToken cancellationToken = default)
        {
            // On the free and Lite plans a lost race is a real "not your turn" and goes straight back as a 409. On
            // Yakku Love there are no turns, so the message counters only exist to be correct: two messages sent at
            // the same moment (the asker and the voter, or a quick double send) are both valid, and the loser is
            // simply sent again against the counts the winner left.
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    return await SendMessageOnceAsync(userId, conversationId, request, cancellationToken);
                }
                catch (FreeFlowSendConflictException conflict)
                {
                    if (attempt >= FreeFlowSendAttempts)
                    {
                        throw conflict.Original;
                    }
                }
            }
        }

        private async Task<AskBackMessageResponse> SendMessageOnceAsync(
            Guid userId,
            Guid conversationId,
            SendAskBackMessageRequest request,
            CancellationToken cancellationToken)
        {
            await _sendValidator.ValidateAndThrowAsync(request, cancellationToken);

            var conversation = await _repository.FindForParticipantAsync(conversationId, userId, cancellationToken)
                ?? throw NotFound("Conversation not found.");

            // A retry of a message that was saved must succeed even if the conversation has been closed since.
            var existing = await _repository.FindByClientMessageIdAsync(
                conversationId, userId, request.ClientMessageId, cancellationToken);
            if (existing is not null)
            {
                return existing;
            }

            if (!conversation.CanSend)
            {
                throw NotActive(conversation);
            }

            var usable = await _repository.GetUsableUserIdsAsync([userId], cancellationToken);
            if (!usable.Contains(userId))
            {
                throw NotAllowed("Your account cannot send messages.");
            }

            // A conversation unlocked through a plan stops for both people when that plan has expired.
            var access = await ResolveAccessAsync(conversation, cancellationToken);
            if (access.Paused)
            {
                throw new AppException(
                    403,
                    ApiErrorCodes.AskBackPlanExpired,
                    "This conversation is paused.");
            }

            // The asker sends first, the voter answers once, and the asker has a limited number of questions. When the
            // asker is on Yakku Love there are no turns: only the asker-first order and the budget remain.
            var now = _time.GetUtcNow().UtcDateTime;
            switch (conversation.TryRecordMessage(userId, access.MessageLimit, now, access.EnforceTurns))
            {
                case AskBackSendResult.NotYourTurn:
                    throw new AppException(
                        409,
                        ApiErrorCodes.AskBackNotYourTurn,
                        "It is not your turn to send a message.");
                case AskBackSendResult.LimitReached:
                    throw new AppException(
                        409,
                        ApiErrorCodes.AskBackLimitReached,
                        "This conversation is finished.");
            }

            var message = AskBackMessage.Create(
                conversationId, userId, request.ClientMessageId, request.Content.Trim(), now);

            var recipientId = conversation.OtherParticipant(userId);
            Notification? notification = null;
            AskBackOutboxEvent? outbox = null;

            // The first message always gets an inbox row. A reply gets one too, unless the recipient is looking at
            // this conversation right now (joined its SignalR group): they see the reply live, so no "They
            // replied" row and no push (the outbox row is skipped as well, otherwise the dispatcher would send a
            // generic push with no inbox row if they leave within the push delay).
            var isFirstMessage = conversation.AskerMessageCount + conversation.VoterMessageCount == 1;
            var recipientIsViewing = recipientId is { } viewer && _presence.IsViewing(conversationId, viewer);
            if (recipientId is { } recipient && (isFirstMessage || !recipientIsViewing))
            {
                var senderNameForInbox = await _repository.GetAnonymousNameAsync(userId, cancellationToken)
                    ?? AskBackOptions.DeletedUserName;
                var eventType = isFirstMessage
                    ? NotificationEventType.AskBackStarted
                    : NotificationEventType.AskBackReply;
                var copy = isFirstMessage
                    ? CardActivityCopy.ForAskBackStarted(message.Content, SourceLabel(conversation.ContentType))
                    : CardActivityCopy.ForAskBackReply(message.Content);

                notification = new Notification(
                    recipient,
                    NotificationType.Normal,
                    eventType,
                    copy.Title,
                    copy.Body,
                    data: JsonSerializer.Serialize(new
                    {
                        kind = isFirstMessage ? "ask_back_started" : "ask_back_reply",
                        conversationId,
                        messageId = message.Id,
                        actorUserId = userId,
                        actorAnonymousName = senderNameForInbox,
                        avatarTone = CardActivityCopy.AvatarToneFor(userId),
                        contentType = conversation.ContentType.ToString().ToLowerInvariant(),
                        contentId = conversation.ContentId,
                        deepLink = $"yakku://ask-back/{conversationId}"
                    }));

                outbox = AskBackOutboxEvent.ForMessage(
                    conversationId,
                    message.Id,
                    recipient,
                    notification.Id,
                    now,
                    AskBackOptions.PushDelay);
            }

            var delivery = recipientId is { } deliveryRecipient
                ? AskBackMessageDeliveryTracking.Create(message.Id, deliveryRecipient, now)
                : null;

            Guid messageId;
            bool created;
            try
            {
                (messageId, created) = await _repository.AddMessageAsync(
                    conversation, message, notification, outbox, delivery, cancellationToken);
            }
            catch (AppException exception) when (!access.EnforceTurns
                && exception.ErrorCode == ApiErrorCodes.AskBackNotYourTurn)
            {
                // The repository reports a lost counter race as "not your turn"; without turns it is only a conflict.
                throw new FreeFlowSendConflictException(exception);
            }

            if (!created)
            {
                return await _repository.FindByClientMessageIdAsync(
                        conversationId, userId, request.ClientMessageId, cancellationToken)
                    ?? throw NotFound("Message not found.");
            }

            if (delivery is not null)
            {
                _logger.LogInformation(
                    "Ask Back delivery tracking created for message {MessageId} in conversation {ConversationId} to recipient {RecipientUserId} with status {DeliveryStatus} at {Timestamp}.",
                    message.Id, conversationId, delivery.RecipientUserId, delivery.Status, now);
            }

            var senderName = await _repository.GetAnonymousNameAsync(userId, cancellationToken)
                ?? AskBackOptions.DeletedUserName;
            var forSender = ToResponse(message, senderName, isMine: true);
            var forRecipient = ToResponse(message, senderName, isMine: false);

            // The message is saved; delivery is best effort. A client that misses this reads it from the history.
            // The recipient goes first so a failure of the untracked echo cannot be mistaken for theirs.
            if (recipientId is { } target)
            {
                await DeliverToRecipientAsync(conversationId, message.Id, target, forRecipient, cancellationToken);
            }

            // The sender's other devices get the copy with isMine = true.
            await TryPublishAsync(
                () => _realtime.SendMessageToUserAsync(userId, forSender, cancellationToken),
                "message");

            await _cache.RemoveManyAsync(ResponseCacheKeys.AfterAskBackListChange(userId), cancellationToken);
            if (recipientId is { } other)
            {
                await _cache.RemoveManyAsync(ResponseCacheKeys.AfterAskBackListChange(other), cancellationToken);
                await _cache.RemoveManyAsync(ResponseCacheKeys.AfterNotificationChange(other), cancellationToken);
            }

            return forSender;
        }

        public async Task<AskBackReadResponse> MarkReadAsync(
            Guid userId,
            Guid conversationId,
            MarkAskBackReadRequest request,
            CancellationToken cancellationToken = default)
        {
            await _readValidator.ValidateAndThrowAsync(request, cancellationToken);

            var conversation = await _repository.FindForParticipantAsync(conversationId, userId, cancellationToken)
                ?? throw NotFound("Conversation not found.");
            var message = await _repository.FindMessageAsync(conversationId, request.LastReadMessageId, cancellationToken)
                ?? throw NotFound("Message not found.");
            var participant = conversation.Participants.First(p => p.UserId == userId);

            var now = _time.GetUtcNow().UtcDateTime;
            var advanced = participant.TryAdvanceRead(message.Id, message.CreatedAt, now);
            if (advanced)
            {
                await _repository.SaveAsync(cancellationToken);
                await _notifications.MarkAskBackConversationReadAsync(
                    userId, conversationId, cancellationToken);
                await TryPublishAsync(
                    () => _realtime.MessageReadAsync(
                        conversationId, conversation.OtherParticipant(userId), message.Id, now, cancellationToken),
                    "read");
            }

            return new AskBackReadResponse
            {
                LastReadMessageId = participant.LastReadMessageId ?? message.Id,
                Advanced = advanced,
                UnreadCount = await _repository.CountUnreadAsync(conversationId, userId, cancellationToken)
            };
        }

        public async Task<AskBackConversationResponse> CloseAsync(
            Guid userId,
            Guid conversationId,
            CancellationToken cancellationToken = default)
        {
            var conversation = await _repository.FindForParticipantAsync(conversationId, userId, cancellationToken)
                ?? throw NotFound("Conversation not found.");

            if (conversation.Status == AskBackStatus.Blocked)
            {
                throw NotActive(conversation);
            }

            if (conversation.TryClose(_time.GetUtcNow().UtcDateTime))
            {
                await _repository.SaveAsync(cancellationToken);
                await PublishStatusAsync(conversation, cancellationToken);
            }

            return await GetConversationAsync(userId, conversationId, cancellationToken);
        }

        public async Task<AskBackConversationResponse> ReopenAsync(
            Guid userId,
            Guid conversationId,
            CancellationToken cancellationToken = default)
        {
            var conversation = await _repository.FindForParticipantAsync(conversationId, userId, cancellationToken)
                ?? throw NotFound("Conversation not found.");

            if (conversation.Status == AskBackStatus.Active)
            {
                return await GetConversationAsync(userId, conversationId, cancellationToken);
            }

            if (conversation.Status == AskBackStatus.Blocked)
            {
                throw NotActive(conversation);
            }

            if (!conversation.TryReopen(userId))
            {
                throw NotAllowed("Only the person who asked can reopen this conversation.");
            }

            await _repository.SaveAsync(cancellationToken);
            await PublishStatusAsync(conversation, cancellationToken);
            return await GetConversationAsync(userId, conversationId, cancellationToken);
        }

        public async Task ReportAsync(
            Guid userId,
            Guid conversationId,
            BlockAskBackRequest request,
            CancellationToken cancellationToken = default)
        {
            await _blockValidator.ValidateAndThrowAsync(request, cancellationToken);

            var conversation = await _repository.FindForParticipantAsync(conversationId, userId, cancellationToken)
                ?? throw NotFound("Conversation not found.");

            var reason = string.IsNullOrWhiteSpace(request.Reason) ? "Not specified" : request.Reason.Trim();
            _repository.AddReport(AskBackReport.Create(
                conversationId, userId, conversation.OtherParticipant(userId), reason, _time.GetUtcNow().UtcDateTime));
            await _repository.SaveAsync(cancellationToken);
        }

        public async Task<AskBackConversationResponse> BlockAsync(
            Guid userId,
            Guid conversationId,
            BlockAskBackRequest request,
            CancellationToken cancellationToken = default)
        {
            await _blockValidator.ValidateAndThrowAsync(request, cancellationToken);

            var conversation = await _repository.FindForParticipantAsync(conversationId, userId, cancellationToken)
                ?? throw NotFound("Conversation not found.");

            var now = _time.GetUtcNow().UtcDateTime;
            if (conversation.TryBlock(userId, now))
            {
                // Blocking always files a report, and the person is blocked everywhere: they can no longer vote on
                // this user's cards or ask them back. The reason is optional on the wire but the report is not.
                var reason = string.IsNullOrWhiteSpace(request.Reason) ? "Not specified" : request.Reason.Trim();
                var other = conversation.OtherParticipant(userId);
                _repository.AddReport(AskBackReport.Create(conversationId, userId, other, reason, now));
                if (other is { } otherUserId)
                {
                    await _repository.AddUserBlockAsync(userId, otherUserId, conversationId, now, cancellationToken);
                }

                await _repository.SaveAsync(cancellationToken);
                await PublishStatusAsync(conversation, cancellationToken);
            }

            return await GetConversationAsync(userId, conversationId, cancellationToken);
        }

        public async Task<AskBackConversationResponse> UnblockAsync(
            Guid userId,
            Guid conversationId,
            CancellationToken cancellationToken = default)
        {
            var conversation = await _repository.FindForParticipantAsync(conversationId, userId, cancellationToken)
                ?? throw NotFound("Conversation not found.");

            if (conversation.Status != AskBackStatus.Blocked)
            {
                return await GetConversationAsync(userId, conversationId, cancellationToken);
            }

            if (!conversation.TryUnblock(userId))
            {
                throw NotAllowed("Only the person who blocked can lift the block.");
            }

            if (conversation.OtherParticipant(userId) is { } blockedUserId)
            {
                await _repository.RemoveUserBlockAsync(userId, blockedUserId, cancellationToken);
            }

            await _repository.SaveAsync(cancellationToken);
            await PublishStatusAsync(conversation, cancellationToken);
            return await GetConversationAsync(userId, conversationId, cancellationToken);
        }

        public const int BlocksDefaultPageSize = 20;
        public const int BlocksMaxPageSize = 50;

        public async Task<(IReadOnlyList<AskBackBlockItemResponse> Items, PaginationMeta Meta)> ListBlocksAsync(
            Guid userId,
            int page,
            int pageSize,
            CancellationToken cancellationToken = default)
        {
            page = Math.Max(1, page);
            pageSize = Math.Clamp(pageSize <= 0 ? BlocksDefaultPageSize : pageSize, 1, BlocksMaxPageSize);

            var (blocks, total) = await _repository.ListBlocksForBlockerAsync(
                userId, page, pageSize, cancellationToken);

            var items = new List<AskBackBlockItemResponse>(blocks.Count);
            foreach (var block in blocks)
            {
                var name = await _repository.GetAnonymousNameAsync(block.BlockedUserId, cancellationToken)
                    ?? AskBackOptions.DeletedUserName;
                items.Add(new AskBackBlockItemResponse
                {
                    BlockId = block.Id,
                    AnonymousName = name,
                    BlockedAt = block.CreatedAt,
                    SourceConversationId = block.SourceConversationId
                });
            }

            return (items, PaginationMeta.Create(page, pageSize, total));
        }

        public async Task UnblockByBlockIdAsync(
            Guid userId,
            Guid blockId,
            CancellationToken cancellationToken = default)
        {
            var block = await _repository.FindOwnedBlockAsync(userId, blockId, cancellationToken)
                ?? throw NotFound("Block not found.");

            var blockedUserId = block.BlockedUserId;
            var conversations = await _repository.ListBlockedConversationsByPairAsync(
                userId, blockedUserId, cancellationToken);

            foreach (var conversation in conversations)
            {
                conversation.TryUnblock(userId);
            }

            await _repository.RemoveUserBlockAsync(userId, blockedUserId, cancellationToken);
            await _repository.SaveAsync(cancellationToken);

            foreach (var conversation in conversations)
            {
                await PublishStatusAsync(conversation, cancellationToken);
            }
        }

        public async Task<bool> CanJoinAsync(
            Guid userId,
            Guid conversationId,
            CancellationToken cancellationToken = default)
        {
            if (userId == Guid.Empty || conversationId == Guid.Empty)
            {
                return false;
            }

            if (!await _repository.IsParticipantAsync(conversationId, userId, cancellationToken))
            {
                return false;
            }

            var usable = await _repository.GetUsableUserIdsAsync([userId], cancellationToken);
            return usable.Contains(userId);
        }

        public async Task<AskBackAckOutcome> AcknowledgeDeliveryAsync(
            Guid userId,
            Guid messageId,
            CancellationToken cancellationToken = default)
        {
            var now = _time.GetUtcNow().UtcDateTime;
            if (userId == Guid.Empty || messageId == Guid.Empty)
            {
                _logger.LogWarning(
                    "Ask Back invalid acknowledgment rejected for message {MessageId} from user {UserId} at {Timestamp}.",
                    messageId, userId, now);
                return AskBackAckOutcome.NotFound;
            }

            _logger.LogInformation(
                "Ask Back acknowledgment received for message {MessageId} from recipient {RecipientUserId} at {Timestamp}.",
                messageId, userId, now);

            AskBackAckResult result;
            try
            {
                result = await _repository.AcknowledgeDeliveryAsync(messageId, userId, now, cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // Nothing changed; the client keeps the acknowledgment and sends it again.
                _logger.LogError(
                    exception,
                    "Ask Back acknowledgment could not be saved for message {MessageId} from recipient {RecipientUserId} at {Timestamp}.",
                    messageId, userId, now);
                throw;
            }

            switch (result.Outcome)
            {
                case AskBackAckOutcome.Delivered:
                    _logger.LogInformation(
                        "Ask Back message {MessageId} in conversation {ConversationId} marked {DeliveryStatus} for recipient {RecipientUserId} at {Timestamp} after {LatencyMs} ms.",
                        messageId,
                        result.ConversationId,
                        AskBackDeliveryStatus.Delivered,
                        userId,
                        result.DeliveredAt,
                        result.SentAt is { } sentAt && result.DeliveredAt is { } deliveredAt
                            ? (deliveredAt - sentAt).TotalMilliseconds
                            : null);
                    break;
                case AskBackAckOutcome.AlreadyDelivered:
                    _logger.LogInformation(
                        "Ask Back duplicate acknowledgment ignored for message {MessageId} in conversation {ConversationId} from recipient {RecipientUserId}; status stays {DeliveryStatus} since {DeliveredAt}.",
                        messageId, result.ConversationId, userId, AskBackDeliveryStatus.Delivered, result.DeliveredAt);
                    break;
                default:
                    _logger.LogWarning(
                        "Ask Back invalid acknowledgment rejected for message {MessageId} from user {UserId} at {Timestamp}.",
                        messageId, userId, now);
                    break;
            }

            return result.Outcome;
        }

        /// <summary>
        /// Records the attempt, then sends to the recipient's connections. Tracking writes never stop the send: a
        /// failed write is logged and the message still goes out; the sweeper settles rows left behind.
        /// </summary>
        private async Task DeliverToRecipientAsync(
            Guid conversationId,
            Guid messageId,
            Guid recipientId,
            AskBackMessageResponse payload,
            CancellationToken cancellationToken)
        {
            // Without a connection that acknowledges, a send cannot be confirmed, so it is not counted as an attempt.
            var status = _presence.HasAckCapableConnection(recipientId)
                ? AskBackDeliveryStatus.Sent
                : AskBackDeliveryStatus.NoAckConnection;
            var attemptAt = _time.GetUtcNow().UtcDateTime;
            try
            {
                await _repository.MarkDeliveryAttemptAsync(messageId, recipientId, status, attemptAt, cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                _logger.LogError(
                    exception,
                    "Ask Back delivery tracking could not be set to {DeliveryStatus} for message {MessageId} in conversation {ConversationId} to recipient {RecipientUserId} at {Timestamp}.",
                    status, messageId, conversationId, recipientId, attemptAt);
            }

            _logger.LogInformation(
                "Ask Back delivery attempt started for message {MessageId} in conversation {ConversationId} to recipient {RecipientUserId} with status {DeliveryStatus} at {Timestamp}.",
                messageId, conversationId, recipientId, status, attemptAt);
            try
            {
                await _realtime.SendMessageToUserAsync(recipientId, payload, cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                var failedAt = _time.GetUtcNow().UtcDateTime;
                _logger.LogWarning(
                    exception,
                    "Ask Back delivery attempt failed for message {MessageId} in conversation {ConversationId} to recipient {RecipientUserId} with status {DeliveryStatus} at {Timestamp}.",
                    messageId, conversationId, recipientId, AskBackDeliveryStatus.Failed, failedAt);
                try
                {
                    await _repository.MarkDeliveryFailedAsync(messageId, recipientId, failedAt, cancellationToken);
                }
                catch (Exception trackingException) when (trackingException is not OperationCanceledException)
                {
                    _logger.LogError(
                        trackingException,
                        "Ask Back delivery tracking could not be set to {DeliveryStatus} for message {MessageId} in conversation {ConversationId} to recipient {RecipientUserId} at {Timestamp}.",
                        AskBackDeliveryStatus.Failed, messageId, conversationId, recipientId, failedAt);
                }

                return;
            }

            _logger.LogInformation(
                "Ask Back delivery attempt completed for message {MessageId} in conversation {ConversationId} to recipient {RecipientUserId} with status {DeliveryStatus} at {Timestamp}.",
                messageId, conversationId, recipientId, status, _time.GetUtcNow().UtcDateTime);
        }

        /// <summary>
        /// The asker's live card access: the message limit that applies to this conversation, whether the card is
        /// unlocked and whether the asker's plan is paused. It is read live, so a plan change shows up on existing
        /// conversations. Nothing is written here: a budget only changes on a purchase reset or a sent message.
        /// </summary>
        private async Task<(int? MessageLimit, bool Paused, bool Unlocked, bool EnforceTurns)> ResolveAccessAsync(
            AskBackConversation conversation,
            CancellationToken cancellationToken)
        {
            if (conversation.CreatorUserId is not { } askerId)
            {
                // The asker's account is gone; nobody can send anyway.
                return (await _entitlements.GetFreeMessageLimitAsync(cancellationToken), false, false, true);
            }

            var access = await _entitlements.GetCardAccessAsync(
                askerId, conversation.ContentType, conversation.ContentId, cancellationToken);
            return (
                LimitFor(conversation, access.MessageLimit, access.Unlocked),
                access.Paused,
                access.Unlocked,
                EnforceTurnsFor(access.Plan));
        }

        /// <summary>
        /// The one-by-one rule (asker, voter, asker, ...) applies to every plan except an active Yakku Love plan of the
        /// asker. A Love plan that has ended counts as free, so the rule applies again.
        /// </summary>
        private static bool EnforceTurnsFor(EffectivePlan plan)
        {
            return !(plan.IsPaid && plan.Plan.Code == Plan.YakkuLoveCode);
        }

        /// <summary>
        /// A conversation started with the free ask gets the free ask's own limit while its card is still locked
        /// (a locked card otherwise gets no questions). Once the card is unlocked, the live limit applies.
        /// </summary>
        private static int? LimitFor(AskBackConversation conversation, int? cardLimit, bool unlocked)
        {
            return conversation.IsFreeAsk && !unlocked ? AskBackOptions.FreeAskMessageLimit : cardLimit;
        }

        /// <inheritdoc />
        public async Task EnsureCanTopUpAsync(
            Guid userId,
            Guid conversationId,
            CancellationToken cancellationToken = default)
        {
            var conversation = await _repository.FindForParticipantAsync(conversationId, userId, cancellationToken)
                ?? throw NotFound("Conversation not found.");
            var access = await ResolveAccessAsync(conversation, cancellationToken);
            var reason = conversation.TopUpBlockReason(userId, access.MessageLimit, access.Unlocked, access.Paused);
            if (reason is not null)
            {
                throw new AppException(409, ApiErrorCodes.AskBackTopUpNotAvailable, reason);
            }
        }

        /// <summary>The conversation as the caller sees it, with whose turn it is and how many messages are left.</summary>
        private async Task<AskBackConversationResponse> LoadDetailsAsync(
            Guid conversationId,
            Guid userId,
            CancellationToken cancellationToken)
        {
            var response = await _repository.GetDetailsAsync(conversationId, userId, cancellationToken)
                ?? throw NotFound("Conversation not found.");
            var conversation = await _repository.FindForParticipantAsync(
                conversationId, userId, cancellationToken)
                ?? throw NotFound("Conversation not found.");

            var access = await ResolveAccessAsync(conversation, cancellationToken);
            var turn = conversation.TurnFor(userId, access.MessageLimit, access.EnforceTurns);
            response.Turn = turn.ToString().ToLowerInvariant();
            response.FreeFlow = !access.EnforceTurns;
            // Asker-only budget; voters reply on turn and get null.
            response.MessagesLeft = conversation.MessagesLeft(userId, access.MessageLimit);
            response.IsPaused = access.Paused;
            response.CanSend = response.CanSend && !access.Paused && turn == AskBackTurn.Me;
            response.CanTopUp = conversation.TopUpBlockReason(
                userId, access.MessageLimit, access.Unlocked, access.Paused) is null;
            response.CanUpgrade = conversation.CanContinueWithPlan(
                userId, access.MessageLimit, access.Unlocked, access.Paused);
            if (response.CanTopUp)
            {
                response.TopUpPlans = await _repository.ListTopUpOptionsAsync(cancellationToken);
            }
            if (turn == AskBackTurn.Done && response.MyRole == "asker")
            {
                response.WaitingReplies = await _repository.CountReasonsOnCardAsync(
                    conversation.ContentType, conversation.ContentId, cancellationToken);
            }

            return response;
        }

        private static AppException Locked()
        {
            return new AppException(
                403,
                ApiErrorCodes.AskBackLocked,
                "Unlock this card to ask back on this reason. Every account has one free ask back, on a reason you can read for free.");
        }

        private Task PublishStatusAsync(AskBackConversation conversation, CancellationToken cancellationToken)
        {
            var userIds = new[] { conversation.CreatorUserId, conversation.VoterUserId }
                .Where(id => id.HasValue)
                .Select(id => id!.Value)
                .ToArray();
            return TryPublishAsync(
                () => _realtime.StatusChangedAsync(
                    conversation.Id, userIds, conversation.Status.ToString().ToLowerInvariant(), cancellationToken),
                "status");
        }

        private async Task TryPublishAsync(Func<Task> publish, string what)
        {
            try
            {
                await publish();
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                _logger.LogWarning(exception, "Ask Back real-time {Event} delivery failed.", what);
            }
        }

        private static string SourceLabel(ShareContentType contentType) =>
            contentType switch
            {
                ShareContentType.Check => "check",
                ShareContentType.FunCard => "fun card",
                ShareContentType.Poll => "poll",
                ShareContentType.Personality => "personality card",
                _ => contentType.ToString().ToLowerInvariant()
            };

        private static AskBackMessageResponse ToResponse(AskBackMessage message, string senderName, bool isMine)
        {
            return new AskBackMessageResponse
            {
                Id = message.Id,
                ConversationId = message.ConversationId,
                ClientMessageId = message.ClientMessageId,
                Content = message.Content,
                SenderName = senderName,
                IsMine = isMine,
                CreatedAt = message.CreatedAt,
                Cursor = AskBackCursor.Encode(message.CreatedAt, message.Id)
            };
        }

        private static bool ParseDirection(string? direction)
        {
            if (string.IsNullOrWhiteSpace(direction) || direction.Equals("older", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (direction.Equals("newer", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            throw new AppException(
                400,
                ApiErrorCodes.ValidationError,
                "Direction must be older or newer.",
                "direction");
        }

        private static int ClampPageSize(int? requested, int defaultSize)
        {
            return requested is null or <= 0 ? defaultSize : Math.Min(requested.Value, AskBackOptions.MaxPageSize);
        }

        private static AppException NotFound(string message)
        {
            return new AppException(404, ApiErrorCodes.NotFound, message);
        }

        private static AppException NotAllowed(string message)
        {
            return new AppException(403, ApiErrorCodes.AskBackNotAllowed, message);
        }

        private static AppException NotActive(AskBackConversation conversation)
        {
            var message = conversation.Status switch
            {
                AskBackStatus.Blocked => "This conversation is blocked.",
                AskBackStatus.Closed => "This conversation is closed.",
                _ => "The other person is no longer on Yakku."
            };
            return new AppException(409, ApiErrorCodes.AskBackNotActive, message);
        }
    }
}
