using Yakku.Application.AskBack.DTOs;
using Yakku.Application.Common.Responses;

namespace Yakku.Application.AskBack.Interfaces
{
    public interface IAskBackService
    {
        /// <summary>Creates the conversation for a vote, or returns the one that already exists.</summary>
        Task<(AskBackConversationResponse Conversation, bool Created)> CreateConversationAsync(
            Guid userId,
            CreateAskBackConversationRequest request,
            CancellationToken cancellationToken = default);

        Task<AskBackPage<AskBackConversationListItemResponse>> ListConversationsAsync(
            Guid userId,
            string? cursor,
            int? limit,
            CancellationToken cancellationToken = default);

        Task<AskBackConversationResponse> GetConversationAsync(
            Guid userId,
            Guid conversationId,
            CancellationToken cancellationToken = default);

        Task<AskBackPage<AskBackMessageResponse>> ListMessagesAsync(
            Guid userId,
            Guid conversationId,
            string? cursor,
            string? direction,
            int? limit,
            CancellationToken cancellationToken = default);

        Task<AskBackMessageResponse> SendMessageAsync(
            Guid userId,
            Guid conversationId,
            SendAskBackMessageRequest request,
            CancellationToken cancellationToken = default);

        Task<AskBackReadResponse> MarkReadAsync(
            Guid userId,
            Guid conversationId,
            MarkAskBackReadRequest request,
            CancellationToken cancellationToken = default);

        Task<AskBackConversationResponse> CloseAsync(
            Guid userId,
            Guid conversationId,
            CancellationToken cancellationToken = default);

        Task<AskBackConversationResponse> ReopenAsync(
            Guid userId,
            Guid conversationId,
            CancellationToken cancellationToken = default);

        /// <summary>Files a report on the other participant without blocking them.</summary>
        Task ReportAsync(
            Guid userId,
            Guid conversationId,
            BlockAskBackRequest request,
            CancellationToken cancellationToken = default);

        Task<AskBackConversationResponse> BlockAsync(
            Guid userId,
            Guid conversationId,
            BlockAskBackRequest request,
            CancellationToken cancellationToken = default);

        Task<AskBackConversationResponse> UnblockAsync(
            Guid userId,
            Guid conversationId,
            CancellationToken cancellationToken = default);

        /// <summary>People the caller blocked, newest first.</summary>
        Task<(IReadOnlyList<AskBackBlockItemResponse> Items, PaginationMeta Meta)> ListBlocksAsync(
            Guid userId,
            int page,
            int pageSize,
            CancellationToken cancellationToken = default);

        /// <summary>Lift a block by its id; also reactivates Ask Back chats the caller blocked with that person.</summary>
        Task UnblockByBlockIdAsync(
            Guid userId,
            Guid blockId,
            CancellationToken cancellationToken = default);

        /// <summary>Whether the user may join the conversation's real-time group. Used by the hub.</summary>
        Task<bool> CanJoinAsync(Guid userId, Guid conversationId, CancellationToken cancellationToken = default);

        /// <summary>
        /// The recipient's client received a message over SignalR. <paramref name="userId"/> comes from the caller's
        /// token; only the message's recipient matches. Idempotent. Used by the hub.
        /// </summary>
        Task<AskBackAckOutcome> AcknowledgeDeliveryAsync(
            Guid userId,
            Guid messageId,
            CancellationToken cancellationToken = default);
    }
}
