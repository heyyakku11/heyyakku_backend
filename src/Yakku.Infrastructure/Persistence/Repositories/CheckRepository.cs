using Microsoft.EntityFrameworkCore;
using Npgsql;
using Yakku.Application.Checks;
using Yakku.Application.Checks.Interfaces;
using Yakku.Application.Polls;
using Yakku.Application.Votes;
using Yakku.Domain.Entities;
using Yakku.Domain.Enums;

namespace Yakku.Infrastructure.Persistence.Repositories
{
    public class CheckRepository : ICheckRepository
    {
        private const string OneUsePerUserConstraint = "IX_user_checks_user_id_check_id";
        private const string ShareCodeConstraint = "IX_user_checks_share_code";
        private const string ShareCodeRegistryConstraint = "PK_share_codes";
        private const string OneVotePerItemConstraint = "IX_user_check_votes_user_check_id_voter_id";

        private readonly YakkuDbContext _context;

        public CheckRepository(YakkuDbContext context)
        {
            _context = context;
        }

        public Task<List<Check>> GetForWeekAsync(DateOnly weekStart, CancellationToken cancellationToken = default)
        {
            return _context.Checks
                .AsNoTracking()
                .Include(check => check.Options)
                .Include(check => check.CardTheme)
                .Where(check => check.IsActive && check.LiveWeekStart == weekStart)
                .OrderBy(check => check.CreatedAt)
                .ThenBy(check => check.Id)
                .ToListAsync(cancellationToken);
        }

        public Task<Check?> GetLiveByIdAsync(Guid id, DateOnly throughWeek, CancellationToken cancellationToken = default)
        {
            return _context.Checks
                .AsNoTracking()
                .Include(check => check.Options)
                .FirstOrDefaultAsync(
                    check => check.Id == id && check.IsActive && check.LiveWeekStart <= throughWeek,
                    cancellationToken);
        }

        public Task<List<Check>> GetAllAsync(DateOnly? weekStart, CancellationToken cancellationToken = default)
        {
            IQueryable<Check> query = _context.Checks
                .AsNoTracking()
                .Include(check => check.Options);
            if (weekStart is not null)
            {
                query = query.Where(check => check.LiveWeekStart == weekStart);
            }

            return query
                .OrderBy(check => check.LiveWeekStart)
                .ThenBy(check => check.CreatedAt)
                .ThenBy(check => check.Id)
                .ToListAsync(cancellationToken);
        }

        public Task<Check?> GetForUpdateAsync(Guid id, CancellationToken cancellationToken = default)
        {
            return _context.Checks
                .Include(check => check.Options)
                .FirstOrDefaultAsync(check => check.Id == id, cancellationToken);
        }

        public async Task<bool> HasUserChecksAsync(Guid checkId, CancellationToken cancellationToken = default)
        {
            return await _context.UserChecks.AnyAsync(item => item.CheckId == checkId, cancellationToken);
        }

        public async Task AddCheckAsync(Check check, CancellationToken cancellationToken = default)
        {
            await _context.Checks.AddAsync(check, cancellationToken);
        }

        public Task RemoveCheckAsync(Check check, CancellationToken cancellationToken = default)
        {
            _context.Checks.Remove(check);
            return Task.CompletedTask;
        }

        public async Task DeleteWithUsageAsync(Check check, CancellationToken cancellationToken = default)
        {
            await using var transaction = await _context.Database.BeginTransactionAsync(cancellationToken);

            // Made copies reference the check and its options with restrict rules, so they go first. Their votes and
            // share codes are removed with them by the database.
            await _context.UserChecks
                .Where(item => item.CheckId == check.Id)
                .ExecuteDeleteAsync(cancellationToken);

            // Options and saved-by-users rows cascade from the check.
            _context.Checks.Remove(check);
            await _context.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        public async Task SaveChecksAsync(CancellationToken cancellationToken = default)
        {
            await _context.SaveChangesAsync(cancellationToken);
        }

        public async Task<Dictionary<Guid, UserCheck>> GetUserChecksByCheckAsync(
            Guid userId,
            CancellationToken cancellationToken = default)
        {
            return await _context.UserChecks
                .AsNoTracking()
                .Where(item => item.UserId == userId)
                .ToDictionaryAsync(item => item.CheckId, cancellationToken);
        }

        public Task<List<UserCheck>> GetUserChecksAsync(Guid userId, CancellationToken cancellationToken = default)
        {
            return WithCard(_context.UserChecks.AsNoTracking())
                .Where(item => item.UserId == userId)
                .OrderBy(item => item.CreatedAt)
                .ThenBy(item => item.Id)
                .ToListAsync(cancellationToken);
        }

        public Task<List<UserCheck>> GetUserChecksPageAsync(
            Guid userId,
            DateTime? cursorCreatedAt,
            Guid? cursorId,
            int take,
            CancellationToken cancellationToken = default)
        {
            var query = WithCard(_context.UserChecks.AsNoTracking())
                .Where(item => item.UserId == userId);

            if (cursorCreatedAt is not null && cursorId is not null)
            {
                query = query.Where(item =>
                    item.CreatedAt < cursorCreatedAt.Value
                    || (item.CreatedAt == cursorCreatedAt.Value && item.Id < cursorId.Value));
            }

            return query
                .OrderByDescending(item => item.CreatedAt)
                .ThenByDescending(item => item.Id)
                .Take(take)
                .ToListAsync(cancellationToken);
        }

        public async Task<IReadOnlyDictionary<Guid, PollVoteCountSnapshot>> GetVoteCountsAsync(
            IReadOnlyCollection<Guid> userCheckIds,
            CancellationToken cancellationToken = default)
        {
            if (userCheckIds.Count == 0)
            {
                return new Dictionary<Guid, PollVoteCountSnapshot>();
            }

            var rows = await _context.UserCheckVotes
                .AsNoTracking()
                .Where(vote => userCheckIds.Contains(vote.UserCheckId))
                .Join(
                    _context.UserChecks,
                    vote => vote.UserCheckId,
                    check => check.Id,
                    (vote, check) => new
                    {
                        vote.UserCheckId,
                        vote.CheckOptionId,
                        HasReason = vote.Reason != null,
                        IsOther = vote.VoterId != check.UserId
                    })
                .Where(item => item.IsOther)
                .GroupBy(item => new { item.UserCheckId, item.CheckOptionId })
                .Select(group => new
                {
                    group.Key.UserCheckId,
                    group.Key.CheckOptionId,
                    Count = group.Count(),
                    WhyCount = group.Count(item => item.HasReason),
                    OtherCount = group.Count()
                })
                .ToListAsync(cancellationToken);

            return PollVoteCountSnapshot.Combine(rows.Select(row =>
                new PollVoteCountRow(row.UserCheckId, row.CheckOptionId, row.Count, row.WhyCount, row.OtherCount)));
        }

        public Task<UserCheckVote?> GetViewerVoteAsync(
            Guid userCheckId,
            Guid viewerId,
            CancellationToken cancellationToken = default)
        {
            return _context.UserCheckVotes
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    vote => vote.UserCheckId == userCheckId && vote.VoterId == viewerId,
                    cancellationToken);
        }

        public Task<UserCheck?> GetOwnedUserCheckForUpdateAsync(
            Guid userCheckId,
            Guid userId,
            CancellationToken cancellationToken = default)
        {
            return _context.UserChecks
                .FirstOrDefaultAsync(item => item.Id == userCheckId && item.UserId == userId, cancellationToken);
        }

        public async Task DeleteUserCheckAsync(UserCheck userCheck, CancellationToken cancellationToken = default)
        {
            // ExecuteDelete lets the database cascade the answers and the share-code row. Removing the
            // tracked check instead can null that optional foreign key, which the share-code check forbids.
            var id = userCheck.Id;
            _context.Entry(userCheck).State = EntityState.Detached;
            await _context.UserChecks
                .Where(item => item.Id == id)
                .ExecuteDeleteAsync(cancellationToken);
        }

        public Task<UserCheck?> GetUserCheckByIdAsync(Guid userCheckId, CancellationToken cancellationToken = default)
        {
            // Card + options only; callers load tallies / viewer vote separately (no Include Votes).
            return WithCard(_context.UserChecks.AsNoTracking())
                .FirstOrDefaultAsync(item => item.Id == userCheckId, cancellationToken);
        }

        public Task<UserCheck?> GetUserCheckByShareCodeAsync(string shareCode, CancellationToken cancellationToken = default)
        {
            return WithCard(_context.UserChecks.AsNoTracking())
                .FirstOrDefaultAsync(item => item.ShareCode == shareCode, cancellationToken);
        }

        public async Task<bool> TryAddUserCheckAsync(
            UserCheck userCheck,
            UserCheckVote ownerAnswer,
            Func<CancellationToken, Task>? afterAdded = null,
            CancellationToken cancellationToken = default)
        {
            // One SaveChanges: the check, the maker's answer and the share code registry row are stored together
            // or not at all. The transaction also covers afterAdded (the streak credit), so a check that is not
            // stored earns nothing and a stored one cannot lose its credit. A failed attempt rolls back and the
            // caller retries with a fresh transaction.
            var registry = ShareCode.ForCheck(userCheck);
            var shares = CardShare.ForCheck(userCheck);
            await using var transaction = await _context.Database.BeginTransactionAsync(cancellationToken);
            try
            {
                await _context.UserChecks.AddAsync(userCheck, cancellationToken);
                await _context.UserCheckVotes.AddAsync(ownerAnswer, cancellationToken);
                await _context.ShareCodes.AddAsync(registry, cancellationToken);
                await _context.CardShares.AddAsync(shares, cancellationToken);
                await _context.SaveChangesAsync(cancellationToken);
                if (afterAdded is not null)
                {
                    await afterAdded(cancellationToken);
                }

                await transaction.CommitAsync(cancellationToken);
                return true;
            }
            catch (DbUpdateException exception) when (IsUniqueViolation(exception, OneUsePerUserConstraint))
            {
                await transaction.RollbackAsync(CancellationToken.None);
                Detach(userCheck, ownerAnswer, registry, shares);
                throw CheckExceptions.AlreadyUsed();
            }
            catch (DbUpdateException exception) when (
                IsUniqueViolation(exception, ShareCodeConstraint)
                || IsUniqueViolation(exception, ShareCodeRegistryConstraint))
            {
                await transaction.RollbackAsync(CancellationToken.None);
                Detach(userCheck, ownerAnswer, registry, shares);
                return false;
            }
            catch
            {
                await transaction.RollbackAsync(CancellationToken.None);
                Detach(userCheck, ownerAnswer, registry, shares);
                throw;
            }
        }

        private void Detach(UserCheck userCheck, UserCheckVote vote, ShareCode registry, CardShare shares)
        {
            _context.Entry(shares).State = EntityState.Detached;
            _context.Entry(registry).State = EntityState.Detached;
            _context.Entry(vote).State = EntityState.Detached;
            _context.Entry(userCheck).State = EntityState.Detached;
        }

        public Task<UserCheckVote?> GetOwnerVoteForUpdateAsync(
            Guid userCheckId,
            Guid ownerId,
            CancellationToken cancellationToken = default)
        {
            return _context.UserCheckVotes
                .FirstOrDefaultAsync(
                    vote => vote.UserCheckId == userCheckId && vote.VoterId == ownerId,
                    cancellationToken);
        }

        public async Task<bool> TryActivateAsync(Guid userCheckId, DateTime utcNow, CancellationToken cancellationToken = default)
        {
            var expiresAt = utcNow + UserCheck.MadeCardLifetime;
            var changed = await _context.UserChecks
                .Where(item => item.Id == userCheckId
                    && (item.Status == CardStatus.Created || item.Status == CardStatus.Draft))
                .ExecuteUpdateAsync(
                    set => set
                        .SetProperty(item => item.Status, CardStatus.Active)
                        .SetProperty(item => item.ExpiresAt, expiresAt),
                    cancellationToken);
            return changed > 0;
        }

        public async Task<bool> TryReplaceOwnerAnswerAsync(UserCheckVote vote, CancellationToken cancellationToken = default)
        {
            // FOR SHARE blocks a concurrent activation (the owner sharing) until this edit commits, and the row only
            // matches while the card is still editable (not yet shared).
            await using var transaction = await _context.Database.BeginTransactionAsync(cancellationToken);
            var cardId = vote.UserCheckId;
            var stillEditable = await _context.Database
                .SqlQuery<int>($"SELECT 1 AS \"Value\" FROM user_checks WHERE id = {cardId} AND status IN ('CREATED', 'DRAFT') FOR SHARE")
                .AnyAsync(cancellationToken);
            if (!stillEditable)
            {
                await transaction.RollbackAsync(CancellationToken.None);
                _context.Entry(vote).State = EntityState.Detached;
                return false;
            }

            await _context.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return true;
        }

        public async Task AddVoteAsync(UserCheckVote vote, CancellationToken cancellationToken = default)
        {
            await _context.UserCheckVotes.AddAsync(vote, cancellationToken);
            try
            {
                await _context.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException exception) when (IsUniqueViolation(exception, OneVotePerItemConstraint))
            {
                _context.Entry(vote).State = EntityState.Detached;
                throw VoteExceptions.AlreadyVoted();
            }
        }

        /// <summary>Check template + options (and AutoInclude theme). Does not load vote rows.</summary>
        private static IQueryable<UserCheck> WithCard(IQueryable<UserCheck> query)
        {
            return query
                .Include(item => item.Check)
                .ThenInclude(check => check.Options);
        }

        private static bool IsUniqueViolation(DbUpdateException exception, string constraintName)
        {
            return exception.InnerException is PostgresException postgres &&
                   postgres.SqlState == PostgresErrorCodes.UniqueViolation &&
                   string.Equals(postgres.ConstraintName, constraintName, StringComparison.Ordinal);
        }
    }
}
