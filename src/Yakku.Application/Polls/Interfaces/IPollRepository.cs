using Yakku.Domain.Enums;
using PollEntity = Yakku.Domain.Entities.Poll;

namespace Yakku.Application.Polls.Interfaces
{
    public interface IPollRepository
    {
        Task AddAsync(PollEntity poll, CancellationToken cancellationToken = default);

        void Delete(PollEntity poll);

        /// <summary>
        /// Removes the rows that must not outlive the poll: votes (they restrict option deletion),
        /// the share-code registry row, and saves. Options and media go with the poll itself.
        /// </summary>
        Task DeleteDependentsAsync(Guid pollId, CancellationToken cancellationToken = default);

        Task<PollEntity?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);

        /// <summary>The creator's poll made with this idempotency key, if any.</summary>
        Task<PollEntity?> FindByIdempotencyKeyAsync(Guid creatorId, string idempotencyKey, CancellationToken cancellationToken = default);

        /// <summary>True when the exception is the unique violation on (creator, idempotency key): another request with the same key won.</summary>
        bool IsIdempotencyKeyViolation(Exception exception);

        Task<PollEntity?> GetByIdAndCreatorAsync(
            Guid id,
            Guid creatorId,
            CancellationToken cancellationToken = default);

        Task<IReadOnlyList<PollEntity>> GetCreatedByUserAsync(
            Guid userId,
            DateTime? cursorCreatedAt,
            Guid? cursorId,
            int take,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Saves the owner's own answer to their poll (adds it, or replaces the existing one) only while the poll is still
        /// editable; a row lock keeps a racing share from slipping in between. False when the poll is not theirs or is no longer editable.
        /// </summary>
        Task<bool> TryUpsertOwnerAnswerAsync(
            Guid pollId,
            Guid ownerId,
            Guid? pollOptionId,
            string? customAnswer,
            string? reason,
            CancellationToken cancellationToken = default);

        Task<int> TryMarkActiveAsync(
            Guid pollId,
            Guid creatorId,
            CancellationToken cancellationToken = default);

        Task ExecuteInTransactionAsync(
            Func<CancellationToken, Task> action,
            CancellationToken cancellationToken = default);

        Task<IReadOnlyList<AnsweredPollEntry>> GetAnsweredByUserAsync(
            Guid userId,
            DateTime? cursorVotedAt,
            Guid? cursorPollId,
            int take,
            CancellationToken cancellationToken = default);

        Task<IReadOnlyDictionary<Guid, PollVoteCountSnapshot>> GetVoteCountsAsync(
            IReadOnlyCollection<Guid> pollIds,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Totals only (no per-option breakdown). Prefer for list endpoints that omit option arrays.
        /// </summary>
        Task<IReadOnlyDictionary<Guid, PollVoteCountSnapshot>> GetVoteSummariesAsync(
            IReadOnlyCollection<Guid> pollIds,
            CancellationToken cancellationToken = default);

        Task SaveChangesAsync(CancellationToken cancellationToken = default);
    }
}
