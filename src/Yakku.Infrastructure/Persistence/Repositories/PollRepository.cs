using Microsoft.EntityFrameworkCore;
using Yakku.Application.Polls;
using Yakku.Application.Polls.Interfaces;
using Yakku.Domain.Entities;
using Yakku.Domain.Enums;

namespace Yakku.Infrastructure.Persistence.Repositories
{
    public class PollRepository : IPollRepository
    {
        private readonly YakkuDbContext _context;

        public PollRepository(YakkuDbContext context)
        {
            _context = context;
        }

        public async Task AddAsync(Poll poll, CancellationToken cancellationToken = default)
        {
            // Short codes can collide: pick one that no poll or check uses yet. The unique index on share_codes
            // stays the final guard against two creators picking the same code at the same instant.
            for (var attempt = 0;
                 attempt < 10 && await _context.ShareCodes.AnyAsync(code => code.Code == poll.ShareCode, cancellationToken);
                 attempt++)
            {
                poll.AssignShareCode(ShareCodeGenerator.New());
            }

            await _context.Polls.AddAsync(poll, cancellationToken);

            // Saved with the poll, so the universal share code always resolves to it.
            await _context.ShareCodes.AddAsync(ShareCode.ForPoll(poll), cancellationToken);

            // And its share counters, so every poll can be tracked from the moment it exists.
            await _context.CardShares.AddAsync(CardShare.ForPoll(poll), cancellationToken);
        }

        public void Delete(Poll poll)
        {
            _context.Polls.Remove(poll);
        }

        public async Task DeleteDependentsAsync(Guid pollId, CancellationToken cancellationToken = default)
        {
            // Votes reference options with ON DELETE RESTRICT, and that check is not deferred for a
            // statement that deletes the options on their own. They go first. Share codes and saves
            // use an optional foreign key plus a check that the target stays set, so they are deleted
            // rather than left for the database to null.
            await _context.PollVotes
                .Where(vote => vote.PollId == pollId)
                .ExecuteDeleteAsync(cancellationToken);
            await _context.ShareCodes
                .Where(code => code.PollId == pollId)
                .ExecuteDeleteAsync(cancellationToken);
            await _context.SavedCards
                .Where(card => card.PollId == pollId)
                .ExecuteDeleteAsync(cancellationToken);
        }

        public async Task<Poll?> FindByIdempotencyKeyAsync(
            Guid creatorId,
            string idempotencyKey,
            CancellationToken cancellationToken = default)
        {
            return await _context.Polls
                .Include(poll => poll.Options)
                .Include(poll => poll.Media)
                .FirstOrDefaultAsync(
                    poll => poll.CreatorId == creatorId && poll.IdempotencyKey == idempotencyKey,
                    cancellationToken);
        }

        public bool IsIdempotencyKeyViolation(Exception exception)
        {
            for (var current = exception; current is not null; current = current.InnerException)
            {
                if (current is Npgsql.PostgresException postgres
                    && postgres.SqlState == Npgsql.PostgresErrorCodes.UniqueViolation
                    && postgres.ConstraintName == Configurations.PollConfiguration.IdempotencyIndexName)
                {
                    return true;
                }
            }

            return false;
        }

        public async Task<Poll?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
        {
            return await _context.Polls
                .Include(poll => poll.Options)
                .Include(poll => poll.Media)
                .FirstOrDefaultAsync(poll => poll.Id == id, cancellationToken);
        }

        public async Task<Poll?> GetByIdAndCreatorAsync(
            Guid id,
            Guid creatorId,
            CancellationToken cancellationToken = default)
        {
            return await _context.Polls
                .Include(poll => poll.Options)
                .Include(poll => poll.Media)
                .FirstOrDefaultAsync(
                    poll => poll.Id == id && poll.CreatorId == creatorId,
                    cancellationToken);
        }

        public async Task<IReadOnlyList<Poll>> GetCreatedByUserAsync(
            Guid userId,
            DateTime? cursorCreatedAt,
            Guid? cursorId,
            int take,
            CancellationToken cancellationToken = default)
        {
            var query = _context.Polls
                .AsNoTracking()
                .Include(poll => poll.Options)
                .Where(poll => poll.CreatorId == userId);

            if (cursorCreatedAt is not null && cursorId is not null)
            {
                query = query.Where(poll =>
                    poll.CreatedAt < cursorCreatedAt.Value
                    || (poll.CreatedAt == cursorCreatedAt.Value && poll.Id < cursorId.Value));
            }

            return await query
                .OrderByDescending(poll => poll.CreatedAt)
                .ThenByDescending(poll => poll.Id)
                .Take(take)
                .ToListAsync(cancellationToken);
        }

        public async Task<IReadOnlyList<AnsweredPollEntry>> GetAnsweredByUserAsync(
            Guid userId,
            DateTime? cursorVotedAt,
            Guid? cursorPollId,
            int take,
            CancellationToken cancellationToken = default)
        {
            var voteQuery = _context.PollVotes
                .AsNoTracking()
                .Where(vote => vote.VoterId == userId && vote.VoterRole == VoterRole.User);

            if (cursorVotedAt is not null && cursorPollId is not null)
            {
                voteQuery = voteQuery.Where(vote =>
                    vote.CreatedAt < cursorVotedAt.Value
                    || (vote.CreatedAt == cursorVotedAt.Value && vote.PollId < cursorPollId.Value));
            }

            var votes = await voteQuery
                .OrderByDescending(vote => vote.CreatedAt)
                .ThenByDescending(vote => vote.PollId)
                .Select(vote => new { vote.PollId, VotedAt = vote.CreatedAt })
                .Take(take)
                .ToListAsync(cancellationToken);

            if (votes.Count == 0)
            {
                return [];
            }

            var pollIds = votes.Select(vote => vote.PollId).ToArray();
            var polls = await _context.Polls
                .AsNoTracking()
                .Include(poll => poll.Options)
                .Where(poll => pollIds.Contains(poll.Id))
                .ToDictionaryAsync(poll => poll.Id, cancellationToken);

            return votes
                .Where(vote => polls.ContainsKey(vote.PollId))
                .Select(vote => new AnsweredPollEntry
                {
                    Poll = polls[vote.PollId],
                    VotedAt = vote.VotedAt
                })
                .ToList();
        }

        public async Task<IReadOnlyDictionary<Guid, PollVoteCountSnapshot>> GetVoteCountsAsync(
            IReadOnlyCollection<Guid> pollIds,
            CancellationToken cancellationToken = default)
        {
            if (pollIds.Count == 0)
            {
                return new Dictionary<Guid, PollVoteCountSnapshot>();
            }

            var rows = await _context.PollVotes
                .AsNoTracking()
                .Where(vote => pollIds.Contains(vote.PollId))
                .Join(
                    _context.Polls,
                    vote => vote.PollId,
                    poll => poll.Id,
                    (vote, poll) => new
                    {
                        vote.PollId,
                        vote.PollOptionId,
                        HasReason = vote.Reason != null,
                        IsOther = vote.VoterId != poll.CreatorId
                    })
                // The asker's own answer is never part of the tally: no vote count, percentage, why count or
                // custom-answer count includes it.
                .Where(item => item.IsOther)
                .GroupBy(item => new { item.PollId, item.PollOptionId })
                .Select(group => new
                {
                    group.Key.PollId,
                    group.Key.PollOptionId,
                    Count = group.Count(),
                    WhyCount = group.Count(item => item.HasReason),
                    OtherCount = group.Count()
                })
                .ToListAsync(cancellationToken);

            return PollVoteCountSnapshot.Combine(rows.Select(row =>
                new PollVoteCountRow(row.PollId, row.PollOptionId, row.Count, row.WhyCount, row.OtherCount)));
        }

        public async Task<IReadOnlyDictionary<Guid, PollVoteCountSnapshot>> GetVoteSummariesAsync(
            IReadOnlyCollection<Guid> pollIds,
            CancellationToken cancellationToken = default)
        {
            if (pollIds.Count == 0)
            {
                return new Dictionary<Guid, PollVoteCountSnapshot>();
            }

            var rows = await _context.PollVotes
                .AsNoTracking()
                .Where(vote => pollIds.Contains(vote.PollId))
                .Join(
                    _context.Polls,
                    vote => vote.PollId,
                    poll => poll.Id,
                    (vote, poll) => new
                    {
                        vote.PollId,
                        IsCustom = vote.PollOptionId == null,
                        HasReason = vote.Reason != null,
                        IsOther = vote.VoterId != poll.CreatorId
                    })
                .Where(item => item.IsOther)
                .GroupBy(item => item.PollId)
                .Select(group => new
                {
                    PollId = group.Key,
                    OtherVotes = group.Count(),
                    WhyCount = group.Count(item => item.HasReason),
                    CustomAnswerCount = group.Count(item => item.IsCustom)
                })
                .ToListAsync(cancellationToken);

            return rows.ToDictionary(
                row => row.PollId,
                row => new PollVoteCountSnapshot(
                    row.OtherVotes,
                    row.WhyCount,
                    row.CustomAnswerCount,
                    new Dictionary<Guid, int>(),
                    new Dictionary<Guid, int>(),
                    row.OtherVotes));
        }

        public async Task<bool> TryUpsertOwnerAnswerAsync(
            Guid pollId,
            Guid ownerId,
            Guid? pollOptionId,
            string? customAnswer,
            string? reason,
            CancellationToken cancellationToken = default)
        {
            await using var transaction = await _context.Database.BeginTransactionAsync(cancellationToken);

            // FOR SHARE keeps the poll from turning Active (the owner sharing it) until this commits; the row only
            // matches while the poll is still editable. Status is stored as text, uppercase.
            var editable = await _context.Database
                .SqlQuery<int>($"SELECT 1 AS \"Value\" FROM polls WHERE id = {pollId} AND created_by = {ownerId} AND status = 'DRAFT' FOR SHARE")
                .AnyAsync(cancellationToken);
            if (!editable)
            {
                await transaction.RollbackAsync(CancellationToken.None);
                return false;
            }

            var existing = await _context.PollVotes
                .FirstOrDefaultAsync(vote => vote.PollId == pollId && vote.VoterId == ownerId, cancellationToken);
            if (existing is not null)
            {
                existing.ReplaceAnswer(pollOptionId, customAnswer, reason);
            }
            else
            {
                await _context.PollVotes.AddAsync(
                    pollOptionId is { } optionId
                        ? PollVote.ForOption(ownerId, pollId, optionId, reason)
                        : PollVote.ForCustomAnswer(ownerId, pollId, customAnswer!, reason),
                    cancellationToken);
            }

            await _context.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return true;
        }

        public async Task<int> TryMarkActiveAsync(
            Guid pollId,
            Guid creatorId,
            CancellationToken cancellationToken = default)
        {
            var utcNow = DateTime.UtcNow;
            return await _context.Polls
                .Where(poll =>
                    poll.Id == pollId
                    && poll.CreatorId == creatorId
                    && poll.Status == CardStatus.Draft)
                .ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(poll => poll.Status, CardStatus.Active)
                        .SetProperty(poll => poll.UpdatedAt, utcNow),
                    cancellationToken);
        }

        public async Task ExecuteInTransactionAsync(
            Func<CancellationToken, Task> action,
            CancellationToken cancellationToken = default)
        {
            await using var transaction = await _context.Database.BeginTransactionAsync(cancellationToken);
            try
            {
                await action(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }
            catch
            {
                await transaction.RollbackAsync(cancellationToken);
                _context.ChangeTracker.Clear();
                throw;
            }
        }

        public async Task SaveChangesAsync(CancellationToken cancellationToken = default)
        {
            await _context.SaveChangesAsync(cancellationToken);
        }
    }
}
