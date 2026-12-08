using Yakku.Application.Auth;
using Yakku.Application.Auth.Models;

namespace Yakku.Application.Auth
{
    public sealed record OtpPolicy
    {
        public static readonly OtpPolicy Default = new();

        private readonly TimeSpan _ttl = OtpOptions.Ttl;

        public TimeSpan Ttl
        {
            get => _ttl;
            init => _ttl = value > TimeSpan.Zero && value <= OtpOptions.Ttl
                ? value
                : throw new ArgumentOutOfRangeException(
                    nameof(value),
                    "OTP TTL must be positive and cannot exceed the configured maximum.");
        }

        public TimeSpan ResendCooldown { get; init; } =
            OtpOptions.ResendCooldown;

        public int MaxSendsPerWindow { get; init; } =
            OtpOptions.MaxSendsPerWindow;

        public TimeSpan SendWindow { get; init; } =
            OtpOptions.SendWindow;

        public int MaxSendsPerDay { get; init; } =
            OtpOptions.MaxSendsPerDay;

        public TimeSpan SendDailyWindow { get; init; } =
            OtpOptions.SendDailyWindow;

        public int MaxVerificationAttempts { get; init; } =
            OtpOptions.MaxVerificationAttempts;

        public int MaxPhoneVerificationFailures { get; init; } =
            OtpOptions.MaxPhoneVerificationFailures;

        public TimeSpan PhoneVerificationFailureWindow { get; init; } =
            OtpOptions.PhoneVerificationFailureWindow;

        public int ExpiresInSeconds => (int)Math.Ceiling(Ttl.TotalSeconds);
    }
}
