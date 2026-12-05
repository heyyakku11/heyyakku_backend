using Yakku.Application.CardShares.DTOs;

namespace Yakku.Application.CardShares.Interfaces
{
    public interface ICardShareService
    {
        Task<CardShareResponse> TrackAsync(
            Guid userId,
            TrackCardShareRequest request,
            CancellationToken cancellationToken = default);
    }
}
