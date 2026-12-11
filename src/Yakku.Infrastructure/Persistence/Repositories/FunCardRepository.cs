using Microsoft.EntityFrameworkCore;
using Yakku.Application.Checks.Interfaces;
using Yakku.Domain.Entities;

namespace Yakku.Infrastructure.Persistence.Repositories
{
    public class FunCardRepository : IFunCardRepository
    {
        private readonly YakkuDbContext _context;

        public FunCardRepository(YakkuDbContext context)
        {
            _context = context;
        }

        public Task<List<FunCard>> GetAllAsync(bool activeOnly, CancellationToken cancellationToken = default)
        {
            var query = _context.FunCards
                .AsNoTracking()
                .Include(card => card.Options)
                .Where(card => !activeOnly || card.IsActive);

            return query
                .OrderBy(card => card.CreatedAt)
                .ThenBy(card => card.Id)
                .ToListAsync(cancellationToken);
        }

        public Task<FunCard?> GetActiveByIdAsync(Guid id, CancellationToken cancellationToken = default)
        {
            return _context.FunCards
                .AsNoTracking()
                .Include(card => card.Options)
                .FirstOrDefaultAsync(card => card.Id == id && card.IsActive, cancellationToken);
        }

        public Task<FunCard?> GetForUpdateAsync(Guid id, CancellationToken cancellationToken = default)
        {
            return _context.FunCards
                .Include(card => card.Options)
                .FirstOrDefaultAsync(card => card.Id == id, cancellationToken);
        }

        public async Task AddAsync(FunCard funCard, CancellationToken cancellationToken = default)
        {
            await _context.FunCards.AddAsync(funCard, cancellationToken);
        }

        public async Task DeleteWithUsageAsync(FunCard funCard, CancellationToken cancellationToken = default)
        {
            await using var transaction = await _context.Database.BeginTransactionAsync(cancellationToken);

            // Made copies reference the card and its options with restrict rules, so they go first. Their votes and
            // share codes are removed with them by the database.
            await _context.UserFunCards
                .Where(item => item.FunCardId == funCard.Id)
                .ExecuteDeleteAsync(cancellationToken);

            // Options and saved-by-users rows cascade from the card.
            _context.FunCards.Remove(funCard);
            await _context.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        public async Task SaveAsync(CancellationToken cancellationToken = default)
        {
            await _context.SaveChangesAsync(cancellationToken);
        }
    }
}
