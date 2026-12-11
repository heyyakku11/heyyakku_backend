using Yakku.Domain.Enums;

namespace Yakku.Domain.Entities
{
    /// <summary>
    /// A card someone reported from its share link, for moderation. Anyone with the link can report, signed in or
    /// not, so no reporter is kept. The card is not a foreign key, so the report outlives it.
    /// </summary>
    public class CardReport
    {
        public const int MaxReasonLength = 120;

        public Guid Id { get; private set; }
        public string ShareCode { get; private set; } = string.Empty;
        public ShareContentType CardType { get; private set; }

        /// <summary>The poll id, or the made check's or fun card's id, by <see cref="CardType"/>.</summary>
        public Guid CardId { get; private set; }

        public string Reason { get; private set; } = string.Empty;
        public DateTime CreatedAt { get; private set; }

        private CardReport()
        {
        }

        public static CardReport Create(CardShare card, string reason)
        {
            return new CardReport
            {
                Id = Guid.NewGuid(),
                ShareCode = card.ShareCode,
                CardType = card.CardType,
                CardId = card.CardId,
                Reason = reason,
                CreatedAt = DateTime.UtcNow
            };
        }
    }
}
