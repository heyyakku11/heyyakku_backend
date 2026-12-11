using Yakku.Domain.Enums;

namespace Yakku.Domain.Entities
{
    /// <summary>
    /// How often the owner shared one card, and through which app. One row per card (a poll, a made check or a
    /// personality card), created together with the card and keyed by its share code, so the share code, the card
    /// and the counters can never disagree. The counters are only ever raised by <c>CardShareRepository</c> with one
    /// atomic update; nothing here changes them in memory.
    /// </summary>
    public class CardShare
    {
        public Guid UserId { get; private set; }

        /// <summary>The poll id, the made check's (user_checks) id or the personality card id, by <see cref="CardType"/>.</summary>
        public Guid CardId { get; private set; }

        public string ShareCode { get; private set; } = string.Empty;
        public ShareContentType CardType { get; private set; }

        public int Instagram { get; private set; }
        public int Whatsapp { get; private set; }
        public int Facebook { get; private set; }
        public int Snapchat { get; private set; }

        public DateTime UpdatedAt { get; private set; }

        private CardShare()
        {
        }

        public static CardShare ForPoll(Poll poll) => Create(poll.CreatorId, poll.Id, poll.ShareCode, ShareContentType.Poll);

        public static CardShare ForCheck(UserCheck userCheck) =>
            Create(userCheck.UserId, userCheck.Id, userCheck.ShareCode, ShareContentType.Check);

        public static CardShare ForPersonalityCard(PersonalityCard card) =>
            Create(card.UserId, card.Id, card.ShareCode, ShareContentType.Personality);

        public static CardShare ForFunCard(UserFunCard card) =>
            Create(card.UserId, card.Id, card.ShareCode, ShareContentType.FunCard);

        private static CardShare Create(Guid userId, Guid cardId, string shareCode, ShareContentType cardType) => new()
        {
            UserId = userId,
            CardId = cardId,
            ShareCode = shareCode,
            CardType = cardType,
            UpdatedAt = DateTime.UtcNow
        };
    }
}
