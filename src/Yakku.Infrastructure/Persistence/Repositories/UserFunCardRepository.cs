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
    /// <summary>Made fun cards (user_fun_cards) and their answers. Templates live in <see cref="FunCardRepository"/>.</summary>
    public class UserFunCardRepository : IUserFunCardRepository
    {
        private const string OneUsePerUserConstraint = "IX_user_fun_cards_user_id_fun_card_id";
        private const string ShareCodeConstraint = "IX_user_fun_cards_share_code";
        private const string ShareCodeRegistryConstraint = "PK_share_codes";
        private const string OneVotePerItemConstraint = "IX_user_fun_card_votes_user_fun_card_id_voter_id";

        private readonly YakkuDbContext _context;

        public UserFunCardRepository(YakkuDbContext context)
        {
            _context = context;
        }

        public async Task<Dictionary<Guid, UserFunCard>> GetUserFunCardsByCheckAsync(
            Guid userId,
            CancellationToken cancellationToken = default)
        {
            return await _context.UserFunCards
                .AsNoTracking()
                .Where(item => item.UserId == userId)
                .ToDictionaryAsync(item => item.FunCardId, cancellationToken);
        }

        public Task<List<UserFunCard>> GetUserFunCardsAsync(Guid userId, CancellationToken cancellationToken = default)
        {
            return WithCard(_context.UserFunCards.AsNoTracking())
                .Where(item => item.UserId == userId)
                .OrderBy(item => item.CreatedAt)
                .ThenBy(item => item.Id)
                .ToListAsync(cancellationToken);
        }

        public Task<List<UserFunCard>> GetUserFunCardsPageAsync(
            Guid userId,
            DateTime? cursorCreatedAt,
            Guid? cursorId,
            int take,
            CancellationToken cancellationToken = default)
        {
            var query = WithCard(_context.UserFunCards.AsNoTracking())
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
            IReadOnlyCollection<Guid> userFunCardIds,
            CancellationToken cancellationToken = default)
        {
            if (userFunCardIds.Count == 0)
            {
                return new Dictionary<Guid, PollVoteCountSnapshot>();
            }

            var rows = await _context.UserFunCardVotes
                .AsNoTracking()
                .Where(vote => userFunCardIds.Contains(vote.UserFunCardId))
                .Join(
                    _context.UserFunCards,
                    vote => vote.UserFunCardId,
                    check => check.Id,
                    (vote, check) => new
                    {
                        vote.UserFunCardId,
                        vote.FunCardOptionId,
                        HasReason = vote.Reason != null,
                        IsOther = vote.VoterId != check.UserId
                    })
                .Where(item => item.IsOther)
                .GroupBy(item => new { item.UserFunCardId, item.FunCardOptionId })
                .Select(group => new
                {
                    group.Key.UserFunCardId,
                    group.Key.FunCardOptionId,
                    Count = group.Count(),
                    WhyCount = group.Count(item => item.HasReason),
                    OtherCount = group.Count()
                })
                .ToListAsync(cancellationToken);

            return PollVoteCountSnapshot.Combine(rows.Select(row =>
                new PollVoteCountRow(row.UserFunCardId, row.FunCardOptionId, row.Count, row.WhyCount, row.OtherCount)));
        }

        public Task<UserFunCardVote?> GetViewerVoteAsync(
            Guid userFunCardId,
            Guid viewerId,
            CancellationToken cancellationToken = default)
        {
            return _context.UserFunCardVotes
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    vote => vote.UserFunCardId == userFunCardId && vote.VoterId == viewerId,
                    cancellationToken);
        }

        public Task<UserFunCard?> GetOwnedUserFunCardForUpdateAsync(
            Guid userFunCardId,
            Guid userId,
            CancellationToken cancellationToken = default)
        {
            return _context.UserFunCards
                .FirstOrDefaultAsync(item => item.Id == userFunCardId && item.UserId == userId, cancellationToken);
        }

        public async Task DeleteUserFunCardAsync(UserFunCard userFunCard, CancellationToken cancellationToken = default)
        {
            // ExecuteDelete lets the database cascade the answers and the share-code row. Removing the
            // tracked check instead can null that optional foreign key, which the share-code check forbids.
            var id = userFunCard.Id;
            _context.Entry(userFunCard).State = EntityState.Detached;
            await _context.UserFunCards
                .Where(item => item.Id == id)
                .ExecuteDeleteAsync(cancellationToken);
        }

        public Task<UserFunCard?> GetUserFunCardByIdAsync(Guid userFunCardId, CancellationToken cancellationToken = default)
        {
            // Card + options only; callers load tallies / viewer vote separately (no Include Votes).
            return WithCard(_context.UserFunCards.AsNoTracking())
                .FirstOrDefaultAsync(item => item.Id == userFunCardId, cancellationToken);
        }

        public Task<UserFunCard?> GetUserFunCardByShareCodeAsync(string shareCode, CancellationToken cancellationToken = default)
        {
            return WithCard(_context.UserFunCards.AsNoTracking())
                .FirstOrDefaultAsync(item => item.ShareCode == shareCode, cancellationToken);
        }

        public async Task<bool> TryAddUserFunCardAsync(
            UserFunCard userFunCard,
            UserFunCardVote ownerAnswer,
            Func<CancellationToken, Task>? afterAdded = null,
            CancellationToken cancellationToken = default)
        {
            // One SaveChanges: the check, the maker's answer and the share code registry row are stored together
            // or not at all. The transaction also covers afterAdded (the streak credit), so a check that is not
            // stored earns nothing and a stored one cannot lose its credit. A failed attempt rolls back and the
            // caller retries with a fresh transaction.
            var registry = ShareCode.ForFunCard(userFunCard);
            var shares = CardShare.ForFunCard(userFunCard);
            await using var transaction = await _context.Database.BeginTransactionAsync(cancellationToken);
            try
            {
                await _context.UserFunCards.AddAsync(userFunCard, cancellationToken);
                await _context.UserFunCardVotes.AddAsync(ownerAnswer, cancellationToken);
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
                Detach(userFunCard, ownerAnswer, registry, shares);
                throw CheckExceptions.AlreadyUsed();
            }
            catch (DbUpdateException exception) when (
                IsUniqueViolation(exception, ShareCodeConstraint)
                || IsUniqueViolation(exception, ShareCodeRegistryConstraint))
            {
                await transaction.RollbackAsync(CancellationToken.None);
                Detach(userFunCard, ownerAnswer, registry, shares);
                return false;
            }
            catch
            {
                await transaction.RollbackAsync(CancellationToken.None);
                Detach(userFunCard, ownerAnswer, registry, shares);
                throw;
            }
        }

        private void Detach(UserFunCard userFunCard, UserFunCardVote vote, ShareCode registry, CardShare shares)
        {
            _context.Entry(shares).State = EntityState.Detached;
            _context.Entry(registry).State = EntityState.Detached;
            _context.Entry(vote).State = EntityState.Detached;
            _context.Entry(userFunCard).State = EntityState.Detached;
        }

        public Task<UserFunCardVote?> GetOwnerVoteForUpdateAsync(
            Guid userFunCardId,
            Guid ownerId,
            CancellationToken cancellationToken = default)
        {
            return _context.UserFunCardVotes
                .FirstOrDefaultAsync(
                    vote => vote.UserFunCardId == userFunCardId && vote.VoterId == ownerId,
                    cancellationToken);
        }

        public async Task SaveAsync(CancellationToken cancellationToken = default)
        {
            await _context.SaveChangesAsync(cancellationToken);
        }

        public async Task<bool> TryActivateAsync(Guid userFunCardId, DateTime utcNow, CancellationToken cancellationToken = default)
        {
            var expiresAt = utcNow + UserFunCard.MadeCardLifetime;
            var changed = await _context.UserFunCards
                .Where(item => item.Id == userFunCardId
                    && item.Status == CardStatus.Draft)
                .ExecuteUpdateAsync(
                    set => set
                        .SetProperty(item => item.Status, CardStatus.Active)
                        .SetProperty(item => item.ExpiresAt, expiresAt),
                    cancellationToken);
            return changed > 0;
        }

        public async Task<bool> TryReplaceOwnerAnswerAsync(UserFunCardVote vote, CancellationToken cancellationToken = default)
        {
            // FOR SHARE blocks a concurrent activation (the owner sharing) until this edit commits, and the row only
            // matches while the card is still editable (draft 0, created 4, registered 5).
            await using var transaction = await _context.Database.BeginTransactionAsync(cancellationToken);
            var cardId = vote.UserFunCardId;
            var stillEditable = await _context.Database
                .SqlQuery<int>($"SELECT 1 AS \"Value\" FROM user_fun_cards WHERE id = {cardId} AND status = 0 FOR SHARE")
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

        public async Task AddVoteAsync(UserFunCardVote vote, CancellationToken cancellationToken = default)
        {
            await _context.UserFunCardVotes.AddAsync(vote, cancellationToken);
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
        private static IQueryable<UserFunCard> WithCard(IQueryable<UserFunCard> query)
        {
            return query
                .Include(item => item.FunCard)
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
