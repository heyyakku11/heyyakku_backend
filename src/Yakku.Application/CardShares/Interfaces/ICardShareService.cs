using Yakku.Application.CardShares.DTOs;

namespace Yakku.Application.CardShares.Interfaces
{
    public interface ICardShareService
    {
        /// <summary>Reports a card (not a personality card) for moderation.</summary>
        Task ReportAsync(string shareCode, ReportCardRequest? request, CancellationToken cancellationToken = default);

        Task<CardShareResponse> TrackAsync(
            Guid userId,
            TrackCardShareRequest request,
            CancellationToken cancellationToken = default);
    }
}
