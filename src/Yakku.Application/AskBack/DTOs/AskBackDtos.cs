namespace Yakku.Application.AskBack.DTOs
{
    public class CreateAskBackConversationRequest
    {
        /// <summary>The vote (the reason's id) to ask back about.</summary>
        public Guid VoteId { get; set; }
    }

    public class SendAskBackMessageRequest
    {
        /// <summary>Chosen by the client for each message; sending it again returns the same message.</summary>
        public Guid ClientMessageId { get; set; }
        public string Content { get; set; } = string.Empty;
    }

    public class MarkAskBackReadRequest
    {
        public Guid LastReadMessageId { get; set; }
    }

    public class BlockAskBackRequest
    {
        /// <summary>Optional. When given, it is also recorded as a report of the other participant.</summary>
        public string? Reason { get; set; }
    }

    /// <summary>A participant as the other one sees them: only the Yakku-generated anonymous name.</summary>
    public class AskBackParticipantResponse
    {
        public string AnonymousName { get; set; } = string.Empty;

        /// <summary>True when that account was permanently deleted.</summary>
        public bool IsDeleted { get; set; }
    }

    /// <summary>What the conversation is about. Read live from the vote; never copied into a message.</summary>
    public class AskBackContextResponse
    {
        /// <summary>poll or check.</summary>
        public string ContentType { get; set; } = string.Empty;

        /// <summary>The card id (poll or made check) for unlocks and card-access.</summary>
        public Guid ContentId { get; set; }

        /// <summary>
        /// Short label for the list tag: a check's title (e.g. Mirror Check), or "Question" for a poll.
        /// </summary>
        public string? Title { get; set; }

        public string? Question { get; set; }

        /// <summary>The option the voter picked, or their custom answer. Null when the vote no longer exists.</summary>
        public string? SelectedOption { get; set; }

        /// <summary>The voter's reason. Null when it was removed (reported) or the vote no longer exists.</summary>
        public string? Reason { get; set; }
    }

    public class AskBackMessagePreviewResponse
    {
        public string Preview { get; set; } = string.Empty;
        public bool IsMine { get; set; }
        public DateTime CreatedAt { get; set; }
    }

    public class AskBackConversationResponse
    {
        public Guid Id { get; set; }

        /// <summary>The vote this chat is about; used to spend a plan ticket on the card.</summary>
        public Guid VoteId { get; set; }

        /// <summary>active, closed or blocked.</summary>
        public string Status { get; set; } = string.Empty;

        /// <summary>asker (the poll or check owner) or voter.</summary>
        public string MyRole { get; set; } = string.Empty;
        public AskBackParticipantResponse Other { get; set; } = new();
        public AskBackContextResponse Context { get; set; } = new();
        public DateTime CreatedAt { get; set; }
        public DateTime? ClosedAt { get; set; }
        public int UnreadCount { get; set; }

        /// <summary>
        /// The caller can send a message now: the conversation is active, it is the caller's turn, and it is not paused.
        /// </summary>
        public bool CanSend { get; set; }

        /// <summary>me (the caller's turn), them (waiting for the other person) or done (every question was answered).</summary>
        public string Turn { get; set; } = "them";

        /// <summary>
        /// True when the asker is on Yakku Love: there are no turns, either person can send any number of messages in a
        /// row (the asker still writes first). False on the free and Lite plans, which follow the one-by-one rule.
        /// </summary>
        public bool FreeFlow { get; set; }

        /// <summary>Messages the caller can still send; null when there is no limit.</summary>
        public int? MessagesLeft { get; set; }

        /// <summary>
        /// Read-only for both people because the asker's plan expired. A paused conversation comes back to life when
        /// the asker has an active plan again.
        /// </summary>
        public bool IsPaused { get; set; }

        /// <summary>The caller can reopen it (closed, and the caller is the asker).</summary>
        public bool CanReopen { get; set; }

        /// <summary>The caller can lift the block (blocked, and the caller blocked).</summary>
        public bool CanUnblock { get; set; }

        /// <summary>
        /// Reasons still waiting on this card (for the unlock CTA once the user's free ask back is used). Null when not needed.
        /// </summary>
        public int? WaitingReplies { get; set; }

        /// <summary>The caller can buy a top-up for this conversation now (asker, budget used up, card unlocked).</summary>
        public bool CanTopUp { get; set; }

        /// <summary>
        /// The caller can continue this conversation by buying Yakku Lite or Yakku Love (budget used up or card paused,
        /// and the chat is not blocked).
        /// </summary>
        public bool CanUpgrade { get; set; }

        /// <summary>The top-up options the app can offer for this conversation (empty when none apply to the caller).</summary>
        public IReadOnlyList<AskBackTopUpOptionResponse> TopUpPlans { get; set; } = Array.Empty<AskBackTopUpOptionResponse>();
    }

    /// <summary>One conversation top-up the caller can buy.</summary>
    public sealed class AskBackTopUpOptionResponse
    {
        public string PlanCode { get; set; } = string.Empty;
        public string PlanName { get; set; } = string.Empty;
        public int PriceMinor { get; set; }
        public string Currency { get; set; } = "INR";

        /// <summary>Questions this top-up adds to the conversation.</summary>
        public int MessageCount { get; set; }
    }

    public class AskBackConversationListItemResponse
    {
        public Guid Id { get; set; }
        public string Status { get; set; } = string.Empty;
        public string MyRole { get; set; } = string.Empty;
        public AskBackParticipantResponse Other { get; set; } = new();
        public AskBackContextResponse Context { get; set; } = new();
        public AskBackMessagePreviewResponse? LastMessage { get; set; }
        public DateTime? LastMessageAt { get; set; }
        public DateTime LastActivityAt { get; set; }
        public int UnreadCount { get; set; }
        public DateTime CreatedAt { get; set; }

        /// <summary>me, them or done, as the caller sees it.</summary>
        public string Turn { get; set; } = "them";

        /// <summary>True when the asker is on Yakku Love and the conversation has no turns.</summary>
        public bool FreeFlow { get; set; }

        /// <summary>Active, not paused and the caller's turn.</summary>
        public bool CanSend { get; set; }

        /// <summary>Read-only because the asker's plan expired.</summary>
        public bool IsPaused { get; set; }

        /// <summary>Messages the caller can still send; null when unlimited.</summary>
        public int? MessagesLeft { get; set; }

        /// <summary>True when status is blocked and the caller is who blocked (can lift it).</summary>
        public bool CanUnblock { get; set; }

        /// <summary>The caller can buy a top-up for this conversation now.</summary>
        public bool CanTopUp { get; set; }

        /// <summary>The caller can continue this conversation by buying Yakku Lite or Yakku Love.</summary>
        public bool CanUpgrade { get; set; }
    }

    public class AskBackMessageResponse
    {
        public Guid Id { get; set; }
        public Guid ConversationId { get; set; }
        public Guid ClientMessageId { get; set; }
        public string Content { get; set; } = string.Empty;
        public string SenderName { get; set; } = string.Empty;

        /// <summary>True when the caller sent it. The sender's user id is never returned.</summary>
        public bool IsMine { get; set; }
        public DateTime CreatedAt { get; set; }

        /// <summary>Pass as <c>cursor</c> to page from this message.</summary>
        public string Cursor { get; set; } = string.Empty;
    }

    public class AskBackPage<T>
    {
        public IReadOnlyList<T> Items { get; set; } = Array.Empty<T>();

        /// <summary>Pass as <c>cursor</c> for the next page; null when there is no more.</summary>
        public string? NextCursor { get; set; }
        public bool HasMore { get; set; }
    }

    public class AskBackReadResponse
    {
        public Guid LastReadMessageId { get; set; }

        /// <summary>False when the position was not newer than the current one and was ignored.</summary>
        public bool Advanced { get; set; }
        public int UnreadCount { get; set; }
    }

    /// <summary>One person the caller blocked from Ask Back (anonymous name only).</summary>
    public sealed class AskBackBlockItemResponse
    {
        public Guid BlockId { get; set; }
        public string AnonymousName { get; set; } = string.Empty;
        public DateTime BlockedAt { get; set; }
        public Guid? SourceConversationId { get; set; }
    }
}
