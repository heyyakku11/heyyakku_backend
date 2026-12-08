
using Yakku.Application.Auth.Models;

namespace Yakku.Application.Auth.Interfaces
{
    public interface IOtpChallengeStore
    {
        Task<OtpChallenge?> GetAsync(
            string email,
            CancellationToken cancellationToken = default);

        Task SetAsync(
            string email,
            OtpChallenge challenge,
            TimeSpan ttl,
            CancellationToken cancellationToken = default);

        Task<bool> ReplaceKeepingTtlAsync(
            string email,
            OtpChallenge challenge,
            CancellationToken cancellationToken = default);

        Task DeleteAsync(
            string email,
            CancellationToken cancellationToken = default);

        Task<bool> DeleteIfChallengeMatchesAsync(
            string email,
            Guid challengeId,
            CancellationToken cancellationToken = default);

        Task<OtpIssueResult> TryIssueAsync(
            string phoneNumber,
            OtpChallenge challenge,
            OtpPolicy policy,
            CancellationToken cancellationToken = default);

        Task<OtpVerificationResult> VerifyAndConsumeAsync(
    string phoneNumber,
    string otpHash,
    OtpPolicy policy,
    CancellationToken cancellationToken = default);

        Task<bool> RevokeUndeliveredAsync(
            string phoneNumber,
            Guid challengeId,
            CancellationToken cancellationToken = default);
    }
}
