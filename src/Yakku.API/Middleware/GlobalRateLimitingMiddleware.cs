using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using Yakku.API.Configuration;
using Yakku.Application.Audit;
using Yakku.Application.Common.Responses;
using Yakku.Domain.Enums;

namespace Yakku.API.Middleware;

public class GlobalRateLimitingMiddleware
{
    private readonly RequestDelegate _next;
    private readonly RateLimiter _ipRateLimiter;
    private readonly RateLimiter _userRateLimiter;

    public GlobalRateLimitingMiddleware(RequestDelegate next)
    {
        _next = next;

        _ipRateLimiter = new FixedWindowRateLimiter(new FixedWindowRateLimiterOptions
        {
            PermitLimit = RateLimitingSettings.GlobalPerIpRequestsPerMinute,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0
        });

        _userRateLimiter = new FixedWindowRateLimiter(new FixedWindowRateLimiterOptions
        {
            PermitLimit = RateLimitingSettings.GlobalPerUserRequestsPerMinute,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0
        });
    }

    public async Task InvokeAsync(HttpContext context)
    {
        var ipAddress = context.Connection.RemoteIpAddress?.ToString() ?? "anonymous";
        var userId = context.User.FindFirstValue(ClaimTypes.NameIdentifier)
            ?? context.User.FindFirstValue("sub");
        var isAuthenticated = !string.IsNullOrWhiteSpace(userId);

        // Check IP-based rate limit (applies to all requests)
        var ipLease = await _ipRateLimiter.AcquireAsync(permitCount: 1);
        if (!ipLease.IsAcquired)
        {
            context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
            var auditWriter = context.RequestServices.GetRequiredService<IAuditLogWriter>();
            await auditWriter.WriteSystemAsync(
                new SystemLogEntry(
                    SystemLogCategory.RateLimit,
                    SystemLogSeverity.Warning,
                    "GlobalRateLimiter",
                    "Request rejected by IP-based global rate limiter.",
                    HttpMethod: context.Request.Method,
                    Path: context.Request.Path.Value,
                    StatusCode: StatusCodes.Status429TooManyRequests,
                    Metadata: new Dictionary<string, string?>
                    {
                        ["policy"] = "global-per-ip",
                        ["ip"] = ipAddress
                    }),
                CancellationToken.None);

            await context.Response.WriteAsJsonAsync(
                ApiResponse.Fail(
                    "Too many requests.",
                    [
                        new ApiError
                        {
                            Code = ApiErrorCodes.RateLimited,
                            Message = "Too many requests."
                        }
                    ]));
            return;
        }

        // Check user-based rate limit (only for authenticated users)
        RateLimitLease? userLease = null;
        if (isAuthenticated)
        {
            userLease = await _userRateLimiter.AcquireAsync(permitCount: 1);
            if (!userLease.IsAcquired)
            {
                context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
                var auditWriter = context.RequestServices.GetRequiredService<IAuditLogWriter>();
                await auditWriter.WriteSystemAsync(
                    new SystemLogEntry(
                        SystemLogCategory.RateLimit,
                        SystemLogSeverity.Warning,
                        "GlobalRateLimiter",
                        "Request rejected by user-based global rate limiter.",
                        HttpMethod: context.Request.Method,
                        Path: context.Request.Path.Value,
                        StatusCode: StatusCodes.Status429TooManyRequests,
                        Metadata: new Dictionary<string, string?>
                        {
                            ["policy"] = "global-per-user",
                            ["userId"] = userId
                        }),
                    CancellationToken.None);

                await context.Response.WriteAsJsonAsync(
                    ApiResponse.Fail(
                        "Too many requests.",
                        [
                            new ApiError
                            {
                                Code = ApiErrorCodes.RateLimited,
                                Message = "Too many requests."
                            }
                        ]));
                return;
            }
        }

        try
        {
            await _next(context);
        }
        finally
        {
            ipLease.Dispose();
            userLease?.Dispose();
        }
    }
}
