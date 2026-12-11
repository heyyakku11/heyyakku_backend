using Yakku.Domain.Entities;

namespace Yakku.Application.Checks.Interfaces
{
    /// <summary>Made fun cards (table user_fun_cards) and their answers. Mirrors the made-check half of <see cref="ICheckRepository"/>.</summary>
    public interface IUserFunCardRepository
    {
        /// <summary>The caller's made fun cards keyed by fun-card template (check) id.</summary>
        Task<Dictionary<Guid, UserFunCard>> GetUserFunCardsByCheckAsync(Guid userId, CancellationToken cancellationToken = default);

        Task<List<UserFunCard>> GetUserFunCardsAsync(Guid userId, CancellationToken cancellationToken = default);

        Task<List<UserFunCard>> GetUserFunCardsPageAsync(
            Guid userId,
            DateTime? cursorCreatedAt,
            Guid? cursorId,
            int take,
            CancellationToken cancellationToken = default);

        /// <summary>Tallies from others only (excludes the owner). Keys are user_fun_card ids.</summary>
        Task<IReadOnlyDictionary<Guid, Yakku.Application.Polls.PollVoteCountSnapshot>> GetVoteCountsAsync(
            IReadOnlyCollection<Guid> userFunCardIds,
            CancellationToken cancellationToken = default);

        Task<UserFunCardVote?> GetViewerVoteAsync(Guid userFunCardId, Guid viewerId, CancellationToken cancellationToken = default);

        /// <summary>A tracked fun card owned by <paramref name="userId"/>; null when not theirs.</summary>
        Task<UserFunCard?> GetOwnedUserFunCardForUpdateAsync(Guid userFunCardId, Guid userId, CancellationToken cancellationToken = default);

        Task DeleteUserFunCardAsync(UserFunCard userFunCard, CancellationToken cancellationToken = default);

        Task<UserFunCard?> GetUserFunCardByIdAsync(Guid userFunCardId, CancellationToken cancellationToken = default);

        Task<UserFunCard?> GetUserFunCardByShareCodeAsync(string shareCode, CancellationToken cancellationToken = default);

        /// <summary>Adds the card and the maker's own answer in one save. False when the share code was taken; throws AlreadyUsed when the user already made this card.</summary>
        Task<bool> TryAddUserFunCardAsync(
            UserFunCard userFunCard,
            UserFunCardVote ownerAnswer,
            Func<CancellationToken, Task>? afterAdded = null,
            CancellationToken cancellationToken = default);

        Task AddVoteAsync(UserFunCardVote vote, CancellationToken cancellationToken = default);

        /// <summary>The owner's own answer on the card (tracked), for editing while the card is still a draft.</summary>
        Task<UserFunCardVote?> GetOwnerVoteForUpdateAsync(Guid userFunCardId, Guid ownerId, CancellationToken cancellationToken = default);

        Task<bool> TryReplaceOwnerAnswerAsync(UserFunCardVote vote, CancellationToken cancellationToken = default);

        /// <summary>Saves tracked changes on a fun card or its owner answer.</summary>
        Task SaveAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// Moves the card from an editable state to Active and starts its 24 hour lifetime, atomically
        /// (<c>WHERE status IN (draft)</c>). False when it was already active or finished.
        /// </summary>
        Task<bool> TryActivateAsync(Guid userFunCardId, DateTime utcNow, CancellationToken cancellationToken = default);
    }
}
