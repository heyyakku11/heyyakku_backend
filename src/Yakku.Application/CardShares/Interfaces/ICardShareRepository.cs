using Yakku.Domain.Entities;
using Yakku.Domain.Enums;

namespace Yakku.Application.CardShares.Interfaces
{
    public interface ICardShareRepository
    {
        /// <summary>
        /// Adds one to the route's counter of the user's card with that share code, in a single atomic update (no
        /// read-modify-write, so parallel shares are never lost). Null when the code is unknown or the card belongs
        /// to someone else.
        /// </summary>
        Task<CardShare?> IncrementAsync(
            Guid userId,
            string shareCode,
            CardShareRoute route,
            CancellationToken cancellationToken = default);
    }
}
