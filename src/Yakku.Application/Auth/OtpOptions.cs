
namespace Yakku.Application.Auth
{
    public static class OtpOptions
    {
        public const int ExpiryMinutes = 5;
        public static readonly TimeSpan Ttl = TimeSpan.FromMinutes(ExpiryMinutes);

        public static readonly TimeSpan ResendCooldown = TimeSpan.FromSeconds(60);

        public const int MaxVerificationAttempts = 5;

        public const int Length = 6;
        public const int ExpiresInSeconds = ExpiryMinutes * 60;

        // Phone-based OTP send limits.
        public const int MaxSendsPerWindow = 3;
        public static readonly TimeSpan SendWindow = TimeSpan.FromMinutes(10);

        public const int MaxSendsPerDay = 10;
        public static readonly TimeSpan SendDailyWindow = TimeSpan.FromHours(24);

        // Phone-based failed verification limit.
        public const int MaxPhoneVerificationFailures = 10;
        public static readonly TimeSpan PhoneVerificationFailureWindow =
            TimeSpan.FromMinutes(15);
    }
}
