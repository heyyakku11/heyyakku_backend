using Yakku.Application.Polls.DTOs;

namespace Yakku.Application.Polls.Interfaces
{
    public interface IPollService
    {
        Task<PollResponse> CreateAsync(
            CreatePollRequest request,
            Guid creatorId,
            string? idempotencyKey = null,
            CancellationToken cancellationToken = default);

        Task<PollResponse> UpdateAsync(
            Guid pollId,
            UpdatePollRequest request,
            Guid creatorId,
            CancellationToken cancellationToken = default);

        /// <summary>Changes the owner's own answer on their poll while it has not been shared yet. 404 when it is not theirs, 409 once it is active or finished.</summary>
        Task<PollResponse> EditMyAnswerAsync(
            Guid pollId,
            Guid creatorId,
            Yakku.Application.Votes.DTOs.CastVoteRequest request,
            CancellationToken cancellationToken = default);

        Task<PollResultsResponse> GetResultsAsync(
            Guid pollId,
            Guid? viewerId,
            CancellationToken cancellationToken = default);

        Task<PollResponse> PublishAsync(
            Guid pollId,
            Guid creatorId,
            CancellationToken cancellationToken = default);

        /// <summary>Opens one of the owner's closed polls again. Status returns to active, closedAt is cleared, and the expiry becomes the close time plus 24 hours. 404 when it is not theirs, 409 when it is not closed.</summary>
        Task<PollResponse> ResharePollAsync(
            Guid pollId,
            Guid creatorId,
            CancellationToken cancellationToken = default);

        Task<PollResponse> ClosePollAsync(
            Guid pollId,
            Guid creatorId,
            CancellationToken cancellationToken = default);

        Task DeletePollAsync(
            Guid pollId,
            Guid creatorId,
            CancellationToken cancellationToken = default);
    }
}
