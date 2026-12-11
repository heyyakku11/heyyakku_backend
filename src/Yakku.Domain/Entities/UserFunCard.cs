using Yakku.Domain.Enums;

namespace Yakku.Domain.Entities
{
    /// <summary>
    /// Maps a user to a fun card they used. A user uses a check at most once; a check can be used by many users
    /// and a user can use many checks. The share code lets others open and answer it.
    /// </summary>
    public class UserFunCard
    {
        public Guid Id { get; private set; }
        public Guid UserId { get; private set; }
        public Guid FunCardId { get; private set; }
        public string ShareCode { get; private set; } = string.Empty;
        public DateTime CreatedAt { get; private set; }
        
        public CardStatus Status { get; private set; }

        /// <summary>When the owner closed it so it stops taking answers; null while it is live.</summary>
        public DateTime? ClosedAt { get; private set; }

        /// <summary>
        /// When the card stops taking answers on its own. A made card gets
        /// <see cref="MadeCardLifetime"/> from the moment its owner shares it (it is editable and has no expiry until then), and from its close time when it is reshared.
        /// Null while the card is still a draft.
        /// </summary>
        public DateTime? ExpiresAt { get; private set; }

        /// <summary>How long a made card stays open after it is made, and after its close time when it is reshared.</summary>
        public static readonly TimeSpan MadeCardLifetime = TimeSpan.FromHours(24);

        /// <summary>True when the owner closed it or its time ran out.</summary>
        public bool IsClosed => IsClosedAt(DateTime.UtcNow);

        public bool IsClosedAt(DateTime utcNow) =>
            ClosedAt is not null || (ExpiresAt is { } end && end <= utcNow);

        public User User { get; private set; } = null!;
        public FunCard FunCard { get; private set; } = null!;
        public List<UserFunCardVote> Votes { get; private set; } = new();

        private UserFunCard()
        {
        }

        /// <summary>True while the owner may still change their own answer (not yet shared).</summary>
        public bool IsEditable => Status.IsEditable();

        /// <summary>
        /// The owner shared the card: it becomes Active, can no longer be edited, and its 24 hour lifetime starts now.
        /// False when it was already past the editable states.
        /// </summary>
        public bool TryActivate(DateTime utcNow)
        {
            if (!IsEditable)
            {
                return false;
            }

            Status = CardStatus.Active;
            ExpiresAt = utcNow + MadeCardLifetime;
            return true;
        }

        /// <summary>Stops the check taking answers. False when it is already closed.</summary>
        public bool TryClose()
        {
            if (ClosedAt is not null)
            {
                return false;
            }

            ClosedAt = DateTime.UtcNow;
            Status = CardStatus.Closed;
            return true;
        }

        /// <summary>
        /// Opens a closed card again so it takes answers and can be shared once more. A card that has an expiry gets
        /// a new one: <see cref="ClosedAt"/> plus <see cref="MadeCardLifetime"/> (counted from now when it only ran out
        /// of time and has no close time). A card with no expiry (made before the 24 hour rule) is simply reopened.
        /// <see cref="ClosedAt"/> is cleared.
        /// False when the card is not closed.
        /// </summary>
        public bool TryReshare(DateTime utcNow)
        {
            if (!IsClosedAt(utcNow))
            {
                return false;
            }

            if (ExpiresAt is not null)
            {
                var closedAt = ClosedAt ?? utcNow;
                ExpiresAt = closedAt + MadeCardLifetime;
            }

            ClosedAt = null;
            Status = CardStatus.Active;
            return true;
        }

        public static UserFunCard Create(Guid userId, Guid funCardId, string shareCode, DateTime? expiresAt = null)
        {
            return new UserFunCard
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                FunCardId = funCardId,
                ShareCode = shareCode,
                CreatedAt = DateTime.UtcNow,
                Status = CardStatus.Draft,
                ExpiresAt = expiresAt
            };
        }
    }
}
