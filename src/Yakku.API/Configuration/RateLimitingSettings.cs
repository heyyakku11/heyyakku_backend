using Yakku.Application.Common;

namespace Yakku.API.Configuration;

/// <summary>
/// Centralized configuration for all API rate limiting policies.
/// Each value represents the maximum number of requests per minute.
/// </summary>
public static class RateLimitingSettings
{
    public const int GlobalPerIpRequestsPerMinute = 100;
    public const int GlobalPerUserRequestsPerMinute = 60;
    public static int OtpSendRequestsPerMinute => OperationalSettings.Otp.SendRateLimitPerMinute;
    public static int OtpVerifyRequestsPerMinute => OperationalSettings.Otp.VerifyRateLimitPerMinute;
    public const int PollVotesRequestsPerMinute = 30;
    public const int AdminAuthRequestsPerMinute = 10;
    public static int GuestCreateRequestsPerMinute => OperationalSettings.Guests.CreateRateLimitPerMinute;
    public static int DeviceWriteRequestsPerMinute => OperationalSettings.Devices.WriteRateLimitPerMinute;
    public static int DeviceReadRequestsPerMinute => OperationalSettings.Devices.ReadRateLimitPerMinute;
    public static int AnonymousNameRegenerateRequestsPerMinute => OperationalSettings.AnonymousNames.RegenerateRateLimitPerMinute;
    public const int CardShareWriteRequestsPerMinute = 60;
    public const int AskBackWriteRequestsPerMinute = 500;
    public const int AskBackReadRequestsPerMinute = 1000;
    public const int PaymentsWriteRequestsPerMinute = 20;
    public const int PaymentsReadRequestsPerMinute = 60;
}
