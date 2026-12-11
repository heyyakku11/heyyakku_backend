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

        public async Task<bool> ReportAsync(string shareCode, string reason, CancellationToken cancellationToken = default)
        {
            var card = await _context.CardShares
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    item => item.ShareCode == shareCode && item.CardType != ShareContentType.Personality,
                    cancellationToken);
            if (card is null)
            {
                return false;
            }

            _context.CardReports.Add(CardReport.Create(card, reason));
            await _context.SaveChangesAsync(cancellationToken);
            return true;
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
                CardShareRoute.CopyLink => await mine.ExecuteUpdateAsync(
                    set => set.SetProperty(item => item.UpdatedAt, now),
                    cancellationToken),
                _ => throw new ArgumentOutOfRangeException(nameof(route), route, "Unknown share route.")
            };

            if (updated == 0)
            {
                return null;
            }

            var share = await _context.CardShares
                .AsNoTracking()
                .FirstOrDefaultAsync(item => item.ShareCode == shareCode, cancellationToken);
            if (share is not null)
            {
                await ActivateOnShareAsync(share, now, cancellationToken);
            }

            return share;
        }

        /// <summary>
        /// The owner's first counted share makes a made check or fun card Active: it stops being editable and its
        /// 24 hour lifetime starts. One conditional UPDATE, so it only flips a card that is still editable (created or draft); later shares and finished cards are left alone. Personality cards have
        /// their own lifecycle and are skipped. A poll becomes Active the same way (its own expiry is kept).
        /// </summary>
        private async Task ActivateOnShareAsync(CardShare share, DateTime now, CancellationToken cancellationToken)
        {
            if (share.CardType == ShareContentType.Poll)
            {
                // A poll keeps the expiry its owner chose; sharing only moves it from editable to Active.
                await _context.Polls
                    .Where(item => item.Id == share.CardId
                        && item.Status == CardStatus.Draft)
                    .ExecuteUpdateAsync(
                        set => set.SetProperty(item => item.Status, CardStatus.Active)
                            .SetProperty(item => item.UpdatedAt, now),
                        cancellationToken);
                return;
            }

            var expiresAt = now + UserCheck.MadeCardLifetime;
            if (share.CardType == ShareContentType.Check)
            {
                await _context.UserChecks
                    .Where(item => item.Id == share.CardId
                        && (item.Status == CardStatus.Created || item.Status == CardStatus.Draft))
                    .ExecuteUpdateAsync(
                        set => set.SetProperty(item => item.Status, CardStatus.Active)
                            .SetProperty(item => item.ExpiresAt, expiresAt),
                        cancellationToken);
            }
            else if (share.CardType == ShareContentType.FunCard)
            {
                await _context.UserFunCards
                    .Where(item => item.Id == share.CardId
                        && item.Status == CardStatus.Draft)
                    .ExecuteUpdateAsync(
                        set => set.SetProperty(item => item.Status, CardStatus.Active)
                            .SetProperty(item => item.ExpiresAt, expiresAt),
                        cancellationToken);
            }
        }
    }
}
