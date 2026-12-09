using Yakku.Domain.Entities;
using Yakku.Domain.Enums;

namespace Yakku.Application.Checks.Interfaces
{
    public interface ICheckRepository
    {
        /// <summary>
        /// Active checks (with options) scheduled for the week starting <paramref name="weekStart"/> (Monday to Sunday).
        /// Oldest first.
        /// </summary>
        Task<List<Check>> GetForWeekAsync(DateOnly weekStart, CancellationToken cancellationToken = default);
        /// <summary>An active check that is live as of <paramref name="throughWeek"/>. </summary>
        Task<Check?> GetLiveByIdAsync(Guid id, DateOnly throughWeek, CancellationToken cancellationToken = default);

        /// <summary>The caller's used checks keyed by check id.</summary>
        Task<Dictionary<Guid, UserCheck>> GetUserChecksByCheckAsync(Guid userId, CancellationToken cancellationToken = default);

        /// <summary>The caller's made checks (check + options only), earliest first. Use <see cref="GetVoteCountsAsync"/> for tallies.</summary>
        Task<List<UserCheck>> GetUserChecksAsync(Guid userId, CancellationToken cancellationToken = default);

        /// <summary>The user's made checks (check + options only), newest first, after the cursor (created-at, id).</summary>
        Task<List<UserCheck>> GetUserChecksPageAsync(
            Guid userId,
            DateTime? cursorCreatedAt,
            Guid? cursorId,
            int take,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Aggregate vote tallies for made checks (others only — excludes each check's owner).
        /// Keys are user_check ids. Does not load vote text rows.
        /// </summary>
        Task<IReadOnlyDictionary<Guid, Yakku.Application.Polls.PollVoteCountSnapshot>> GetVoteCountsAsync(
            IReadOnlyCollection<Guid> userCheckIds,
            CancellationToken cancellationToken = default);

        /// <summary>The caller's own vote on a made check, if any.</summary>
        Task<UserCheckVote?> GetViewerVoteAsync(
            Guid userCheckId,
            Guid viewerId,
            CancellationToken cancellationToken = default);

        /// <summary>A tracked made check owned by <paramref name="userId"/>, for closing or deleting; null when not theirs.</summary>
        Task<UserCheck?> GetOwnedUserCheckForUpdateAsync(Guid userCheckId, Guid userId, CancellationToken cancellationToken = default);

        /// <summary>Deletes the made check; its answers and share code registry row cascade.</summary>
        Task DeleteUserCheckAsync(UserCheck userCheck, CancellationToken cancellationToken = default);

        Task<UserCheck?> GetUserCheckByIdAsync(Guid userCheckId, CancellationToken cancellationToken = default);

        Task<UserCheck?> GetUserCheckByShareCodeAsync(string shareCode, CancellationToken cancellationToken = default);

        /// <summary>Adds the user/check mapping and the maker's own answer in one save. False when the share code was taken; throws AlreadyUsed when the user already used the check.</summary>
        /// <paramref name="afterAdded"/> runs in the same transaction after the rows are saved and before commit; if it throws, everything rolls back.
        Task<bool> TryAddUserCheckAsync(
            UserCheck userCheck,
            UserCheckVote ownerAnswer,
            Func<CancellationToken, Task>? afterAdded = null,
            CancellationToken cancellationToken = default);

        /// <summary>Adds the vote. Throws AlreadyVoted when the voter already answered this item.</summary>
        Task AddVoteAsync(UserCheckVote vote, CancellationToken cancellationToken = default);

        /// <summary>The owner's own answer on the made check (tracked), to edit while the card is still a draft.</summary>
        Task<UserCheckVote?> GetOwnerVoteForUpdateAsync(Guid userCheckId, Guid ownerId, CancellationToken cancellationToken = default);

        /// <summary>Moves the check from an editable state to Active and starts its 24 hour life, atomically. False when it was not editable.</summary>
        Task<bool> TryActivateAsync(Guid userCheckId, DateTime utcNow, CancellationToken cancellationToken = default);

        /// <summary>Saves the edited owner answer only while the card is still editable (locks out a racing share). False when it already became active.</summary>
        Task<bool> TryReplaceOwnerAnswerAsync(UserCheckVote vote, CancellationToken cancellationToken = default);

        // Admin scheduling

        /// <summary>All weekly checks (any status), optionally only those scheduled for one week.</summary>
        Task<List<Check>> GetAllAsync(DateOnly? weekStart, CancellationToken cancellationToken = default);

        /// <summary>A tracked check with its options, for editing.</summary>
        Task<Check?> GetForUpdateAsync(Guid id, CancellationToken cancellationToken = default);


        Task<bool> HasUserChecksAsync(Guid checkId, CancellationToken cancellationToken = default);

        Task AddCheckAsync(Check check, CancellationToken cancellationToken = default);

        Task RemoveCheckAsync(Check check, CancellationToken cancellationToken = default);

        /// <summary>
        /// Deletes the check even when users have already made it: their made copies (with the answers, votes and share
        /// links under them) go first, then the check with its options, all in one transaction.
        /// </summary>
        Task DeleteWithUsageAsync(Check check, CancellationToken cancellationToken = default);

        /// <summary>Saves tracked admin changes; saves the changes.</summary>
        Task SaveChecksAsync(CancellationToken cancellationToken = default);
    }
}
