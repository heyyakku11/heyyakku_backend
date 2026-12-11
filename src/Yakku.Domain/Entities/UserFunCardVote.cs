using Yakku.Domain.Enums;

namespace Yakku.Domain.Entities
{
    /// <summary>
    /// One person's answer to a made fun card: either one of the check's options or a custom answer.
    /// The owner's own answer is recorded here too, when they make the check.
    /// </summary>
    public class UserFunCardVote
    {
        public Guid Id { get; private set; }
        public Guid UserFunCardId { get; private set; }
        public Guid FunCardId { get; private set; }
        public Guid? FunCardOptionId { get; private set; }
        public string? CustomAnswer { get; private set; }

        /// <summary>A user id or a guest id, as told by <see cref="VoterRole"/>. Not a foreign key.</summary>
        public Guid VoterId { get; private set; }
        public VoterRole VoterRole { get; private set; }
        public string? Reason { get; private set; }
        public DateTime CreatedAt { get; private set; }

        public UserFunCard UserFunCard { get; private set; } = null!;
        public FunCardOption? FunCardOption { get; private set; }

        private UserFunCardVote()
        {
        }

        /// <summary>Drops the reason text (a reported reason); the vote itself stays.</summary>
        public void RemoveReason()
        {
            Reason = null;
        }

        /// <summary>Replaces the answer in place while the card is still a draft. Exactly one of option or custom answer.</summary>
        public void ReplaceAnswer(Guid? funCardOptionId, string? customAnswer, string? reason)
        {
            FunCardOptionId = funCardOptionId;
            CustomAnswer = customAnswer;
            Reason = reason;
        }

        public static UserFunCardVote ForOption(
            Guid userFunCardId,
            Guid funCardId,
            Guid funCardOptionId,
            Guid voterId,
            string? reason,
            VoterRole voterRole = VoterRole.User)
        {
            return Create(userFunCardId, funCardId, funCardOptionId, customAnswer: null, voterId, reason, voterRole);
        }

        public static UserFunCardVote ForCustomAnswer(
            Guid userFunCardId,
            Guid funCardId,
            string customAnswer,
            Guid voterId,
            string? reason,
            VoterRole voterRole = VoterRole.User)
        {
            return Create(userFunCardId, funCardId, funCardOptionId: null, customAnswer, voterId, reason, voterRole);
        }

        private static UserFunCardVote Create(
            Guid userFunCardId,
            Guid funCardId,
            Guid? funCardOptionId,
            string? customAnswer,
            Guid voterId,
            string? reason,
            VoterRole voterRole)
        {
            return new UserFunCardVote
            {
                Id = Guid.NewGuid(),
                UserFunCardId = userFunCardId,
                FunCardId = funCardId,
                FunCardOptionId = funCardOptionId,
                CustomAnswer = customAnswer,
                VoterId = voterId,
                VoterRole = voterRole,
                Reason = reason,
                CreatedAt = DateTime.UtcNow
            };
        }
    }
}
