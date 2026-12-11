
namespace Yakku.Application.Auth.Models
{
    public enum OtpIssueStatus
    {
        Issued,
        CooldownActive,
        SendLimitReached,
        DailySendLimitReached
    }

    public sealed record OtpIssueResult(
        OtpIssueStatus Status,
        TimeSpan RetryAfter);

    public enum OtpVerificationStatus
    {
        Verified,
        NotFound,
        Invalid,
        AttemptsExceeded,
        PhoneLocked
    }

    public sealed record OtpVerificationResult(
        OtpVerificationStatus Status,
        OtpChallenge? Challenge = null,
        TimeSpan RetryAfter = default);
}
