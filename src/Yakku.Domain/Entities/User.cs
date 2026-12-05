using Yakku.Domain.Enums;

namespace Yakku.Domain.Entities
{
    public class User
    {
        public Guid Id { get; private set; }
        public string PhoneNumber { get; private set; } = string.Empty;
        public UserStatus Status { get; private set; }
        public DateTime CreatedAt { get; private set; }
        public DateTime UpdatedAt { get; private set; }
        public DateTime? LoginAt { get; private set; }

        /// <summary>Pending deletion ticket, if any. Null while the account is not pending deletion.</summary>
        public UserDeletionRequest? DeletionRequest { get; private set; }

        public bool IsPendingDeletion => DeletionRequest is not null;

        /// <summary>The user's current plan and its dates. Every user has one; new users start on the free plan.</summary>
        public UserPlan UserPlan { get; private set; } = null!;

        /// <summary>
        /// When the user's one free ask back was spent by starting a free-ask conversation. Buying a plan or a card
        /// unlock does not spend it. Null while it is still available. It is never refunded.
        /// </summary>
        public DateTime? FreeAskConsumedAt { get; private set; }

        /// <summary>The user still has their one free ask back.</summary>
        public bool FreeAskAvailable => FreeAskConsumedAt is null;

        /// <summary>How the user appears in the app. Unique, compared without regard to case.</summary>
        public string AnonymousName { get; private set; } = string.Empty;

        /// <summary>The user's permissions (ask back, push, SMS, WhatsApp), created together with the account.</summary>
        public UserPermission Permissions { get; private set; } = null!;

        /// <summary>The user's personality card, created together with the account.</summary>
        public PersonalityCard PersonalityCard { get; private set; } = null!;
        public ICollection<UserSession> Sessions { get; private set; } = new List<UserSession>();
        public ICollection<Poll> Polls { get; private set; } = new List<Poll>();
        public ICollection<SavedCard> SavedCards { get; private set; } = new List<SavedCard>();
        public ICollection<MediaUploadSession> UploadSessions { get; private set; } = new List<MediaUploadSession>();
        public ICollection<Device> Devices { get; private set; } = new List<Device>();
        public ICollection<Notification> Notifications { get; private set; } = new List<Notification>();

        private User()
        {
        }

        public User(string phoneNumber, string anonymousName)
        {
            Id = Guid.NewGuid();
            PhoneNumber = phoneNumber;
            Status = UserStatus.Active;
            CreatedAt = DateTime.UtcNow;
            UpdatedAt = CreatedAt;
            LoginAt = DateTime.UtcNow;
            AnonymousName = anonymousName;
            UserPlan = new UserPlan(Id);
            Permissions = new UserPermission(Id);
            PersonalityCard = new PersonalityCard(Id);
        }

        /// <summary>
        /// Puts the user on <paramref name="plan"/> from <paramref name="utcNow"/>. A plan with a duration ends that many
        /// days later; activating again restarts the period (and the tickets that count from the activation time).
        /// </summary>
        public void ActivatePlan(Plan plan, DateTime utcNow)
        {
            RequireUserPlan().Activate(plan, utcNow);
            UpdatedAt = utcNow;
        }

        /// <summary>
        /// False once a paid plan's end has passed. The free plan never expires, and neither does a paid plan that
        /// has no duration. Callers treat an inactive paid plan as the free plan.
        /// </summary>
        public bool IsPlanActive(DateTime utcNow)
        {
            return RequireUserPlan().IsActive(utcNow);
        }

        // Every user has a plan row (created with the account), so a missing one means it was not loaded with the user.
        private UserPlan RequireUserPlan()
        {
            return UserPlan ?? throw new InvalidOperationException(
                "The user's plan is not loaded. Load the user with its UserPlan.");
        }

        /// <summary>
        /// Spends the free ask back. False when it was already spent (the first time stays on record).
        /// </summary>
        public bool ConsumeFreeAsk(DateTime utcNow)
        {
            if (FreeAskConsumedAt is not null)
            {
                return false;
            }

            FreeAskConsumedAt = utcNow;
            UpdatedAt = utcNow;
            return true;
        }

        public void RecordLogin()
        {
            LoginAt = DateTime.UtcNow;
            UpdatedAt = LoginAt.Value;
        }

        /// <summary>Schedules the account for permanent deletion after <paramref name="gracePeriod"/> and suspends the user.</summary>
        public UserDeletionRequest RequestDeletion(DateTime utcNow, TimeSpan gracePeriod)
        {
            var request = UserDeletionRequest.Create(Id, utcNow, gracePeriod);
            DeletionRequest = request;
            Status = UserStatus.Suspended;
            UpdatedAt = utcNow;
            return request;
        }

        /// <summary>Discards a pending deletion and restores Active. Returns false when none was pending.</summary>
        public bool CancelDeletion()
        {
            if (!IsPendingDeletion)
            {
                return false;
            }

            DeletionRequest = null;
            Status = UserStatus.Active;
            UpdatedAt = DateTime.UtcNow;
            return true;
        }
    }
}
