using Microsoft.EntityFrameworkCore;
using Yakku.Application.CardShares.Interfaces;
using Yakku.Domain.Entities;
using Yakku.Domain.Enums;

namespace Yakku.Infrastructure.Persistence.Repositories
{
    public class CardShareRepository : ICardShareRepository
    {
        private readonly YakkuDbContext _context;

        public CardShareRepository(YakkuDbContext context)
        {
            _context = context;
        }

        public async Task<CardShare?> IncrementAsync(
            Guid userId,
            string shareCode,
            CardShareRoute route,
            CancellationToken cancellationToken = default)
        {
            var mine = _context.CardShares.Where(item => item.ShareCode == shareCode && item.UserId == userId);
            var now = DateTime.UtcNow;

            // One UPDATE ... SET counter = counter + 1: two shares at the same moment both count. The column is
            // chosen by this switch over the enum, never from the request text.
            var updated = route switch
            {
                CardShareRoute.Instagram => await mine.ExecuteUpdateAsync(
                    set => set.SetProperty(item => item.Instagram, item => item.Instagram + 1)
                        .SetProperty(item => item.UpdatedAt, now),
                    cancellationToken),
                CardShareRoute.Whatsapp => await mine.ExecuteUpdateAsync(
                    set => set.SetProperty(item => item.Whatsapp, item => item.Whatsapp + 1)
                        .SetProperty(item => item.UpdatedAt, now),
                    cancellationToken),
                CardShareRoute.Snapchat => await mine.ExecuteUpdateAsync(
                    set => set.SetProperty(item => item.Snapchat, item => item.Snapchat + 1)
                        .SetProperty(item => item.UpdatedAt, now),
                    cancellationToken),
                CardShareRoute.Facebook => await mine.ExecuteUpdateAsync(
                    set => set.SetProperty(item => item.Facebook, item => item.Facebook + 1)
                        .SetProperty(item => item.UpdatedAt, now),
                    cancellationToken),
                _ => throw new ArgumentOutOfRangeException(nameof(route), route, "Unknown share route.")
            };

            if (updated == 0)
            {
                return null;
            }

            return await _context.CardShares
                .AsNoTracking()
                .FirstOrDefaultAsync(item => item.ShareCode == shareCode, cancellationToken);
        }
    }
}
