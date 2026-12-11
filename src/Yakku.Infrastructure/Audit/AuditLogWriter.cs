using System.Diagnostics;
using System.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Yakku.Application.Audit;
using Yakku.Domain.Entities;
using Yakku.Domain.Enums;
using Yakku.Infrastructure.Persistence;

namespace Yakku.Infrastructure.Audit
{
    /// <summary>
    /// Writes audit and system logs on a dedicated DbContext so they commit independently of the request's own
    /// transaction (a rolled-back operation still leaves its failure trail) and never throw into the caller.
    /// </summary>
    public sealed class AuditLogWriter : IAuditLogWriter
    {
        private static readonly TimeSpan WriteTimeout = TimeSpan.FromSeconds(3);

        private readonly IServiceScopeFactory _scopeFactory;
        private readonly IHttpContextAccessor _httpContextAccessor;
        private readonly ILogger<AuditLogWriter> _logger;

        public AuditLogWriter(
            IServiceScopeFactory scopeFactory,
            IHttpContextAccessor httpContextAccessor,
            ILogger<AuditLogWriter> logger)
        {
            _scopeFactory = scopeFactory;
            _httpContextAccessor = httpContextAccessor;
            _logger = logger;
        }

        public Task WriteAuthenticationAsync(
            AuthenticationAuditEntry entry,
            CancellationToken cancellationToken = default)
        {
            var request = CaptureRequest(entry.LatencyMs);
            var log = new AuthenticationAuditLog(
                entry.ActorType,
                entry.ActorId,
                AuditSanitizer.HashSubject(entry.Subject),
                AuditSanitizer.Truncate(entry.EventType, 64)!,
                entry.Outcome,
                AuditSanitizer.SanitizeCode(entry.FailureReason, 128),
                entry.SessionId,
                request.IpAddress,
                request.UserAgent,
                request.TraceId,
                AuditSanitizer.SerializeMetadata(entry.Metadata),
                request.LatencyMs,
                ResolveApiRoute(entry.ApiRoute, request.ApiRoute));
            return SaveAsync(context => context.AuthenticationAuditLogs.Add(log), "authentication");
        }

        public Task WritePollAsync(PollAuditEntry entry, CancellationToken cancellationToken = default)
        {
            var request = CaptureRequest(entry.LatencyMs);
            var voterRef = entry.VoterUserId is Guid voter
                ? AuditSanitizer.PseudonymizeVoter(voter, entry.PollId)
                : null;
            var log = new PollAuditLog(
                entry.PollId,
                entry.ActorType,
                voterRef is null ? entry.ActorUserId : null,
                voterRef,
                AuditSanitizer.Truncate(entry.EventType, 64)!,
                entry.Outcome,
                AuditSanitizer.Truncate(entry.FromStatus, 20),
                AuditSanitizer.Truncate(entry.ToStatus, 20),
                AuditSanitizer.SanitizeCode(entry.ErrorCode, 64),
                request.TraceId,
                AuditSanitizer.SerializeMetadata(entry.Metadata),
                request.LatencyMs,
                ResolveApiRoute(entry.ApiRoute, request.ApiRoute));
            return SaveAsync(context => context.PollAuditLogs.Add(log), "poll");
        }

        public Task WriteNotificationAsync(
            NotificationAuditEntry entry,
            CancellationToken cancellationToken = default)
        {
            var request = CaptureRequest(entry.LatencyMs);
            var log = new NotificationAuditLog(
                entry.Channel,
                AuditSanitizer.Truncate(entry.Provider, 32)!,
                AuditSanitizer.Truncate(entry.EventType, 64),
                entry.UserId,
                entry.DeviceId,
                AuditSanitizer.MaskRecipient(entry.Recipient),
                entry.CorrelationId,
                Math.Max(1, entry.AttemptNumber),
                entry.WillRetry,
                entry.Status,
                AuditSanitizer.Truncate(entry.ProviderMessageId, 256),
                AuditSanitizer.SanitizeCode(entry.ErrorCode, 64),
                AuditSanitizer.SanitizeText(entry.ErrorMessage, 500),
                request.LatencyMs,
                ResolveApiRoute(entry.ApiRoute, request.ApiRoute));
            return SaveAsync(context => context.NotificationAuditLogs.Add(log), "notification");
        }

        public Task WriteSystemAsync(SystemLogEntry entry, CancellationToken cancellationToken = default)
        {
            var request = CaptureRequest(entry.DurationMs);
            var log = new SystemLog(
                entry.Category,
                entry.Severity,
                AuditSanitizer.Truncate(entry.Source, 100)!,
                AuditSanitizer.SanitizeText(entry.Message, 500) ?? "(no message)",
                AuditSanitizer.Truncate(entry.ExceptionType, 200),
                AuditSanitizer.Truncate(entry.HttpMethod, 10) ?? request.HttpMethod,
                AuditSanitizer.NormalizePath(entry.Path) ?? request.ApiRoute,
                entry.StatusCode is >= 100 and <= 599 ? entry.StatusCode : null,
                request.LatencyMs,
                request.TraceId,
                AuditSanitizer.SerializeMetadata(entry.Metadata));
            return SaveAsync(context => context.SystemLogs.Add(log), "system");
        }

        public async Task<bool> RecordNotificationDeliveryAsync(
            NotificationChannel channel,
            string provider,
            string providerMessageId,
            NotificationDeliveryStatus deliveryStatus,
            DateTime occurredAtUtc,
            string? errorCode = null,
            string? errorMessage = null,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(providerMessageId))
            {
                return false;
            }

            try
            {
                using var timeout = new CancellationTokenSource(WriteTimeout);
                await using var scope = _scopeFactory.CreateAsyncScope();
                var context = scope.ServiceProvider.GetRequiredService<YakkuDbContext>();
                var attempt = await context.NotificationAuditLogs
                    .Where(log => log.Channel == channel
                        && log.Provider == provider
                        && log.ProviderMessageId == providerMessageId
                        && log.Status == NotificationAuditStatus.Accepted)
                    .OrderByDescending(log => log.CreatedAt)
                    .FirstOrDefaultAsync(timeout.Token);
                if (attempt is null)
                {
                    return false;
                }

                var applied = attempt.ApplyDeliveryReport(
                    deliveryStatus,
                    occurredAtUtc,
                    AuditSanitizer.SanitizeCode(errorCode, 64),
                    AuditSanitizer.SanitizeText(errorMessage, 500));
                if (applied)
                {
                    await context.SaveChangesAsync(timeout.Token);
                }

                return applied;
            }
            catch (Exception exception)
            {
                _logger.LogWarning(
                    "Notification delivery report could not be recorded ({ExceptionType}).",
                    exception.GetType().Name);
                return false;
            }
        }

        private async Task SaveAsync(Action<YakkuDbContext> add, string kind)
        {
            try
            {
                // Diagnostics only (no-op unless an OTP request is being timed): whole write, from creating the scope
                // and DbContext to the committed insert, so connection waits show up as Kind=Background lines.
                await Yakku.Application.Diagnostics.AuthPerf.MeasureBackgroundAsync("Audit.Write." + kind, async () =>
                {
                    using var timeout = new CancellationTokenSource(WriteTimeout);
                    try
                    {
                        // Step timings (Kind=Background lines): compare their StartMs/EndMs with the Audit.Dispatch line
                        // to see which steps ran on the request's own thread before the first real await.
                        await using var scope = Yakku.Application.Diagnostics.AuthPerf.Measure(
                            "Audit.Step.ScopeCreate", () => _scopeFactory.CreateAsyncScope());
                        var context = Yakku.Application.Diagnostics.AuthPerf.Measure(
                            "Audit.Step.DbContextResolve", () => scope.ServiceProvider.GetRequiredService<YakkuDbContext>());
                        add(context);
                        // "Call" is the synchronous part of SaveChangesAsync (until it first yields); "Await" is the rest.
                        var save = Yakku.Application.Diagnostics.AuthPerf.Measure(
                            "Audit.Step.SaveChangesCall", () => context.SaveChangesAsync(timeout.Token));
                        await Yakku.Application.Diagnostics.AuthPerf.MeasureAsync("Audit.Step.SaveChangesAwait", () => save);
                    }
                    catch (OperationCanceledException) when (timeout.IsCancellationRequested)
                    {
                        // The cancelling token here is this writer's own 3 s WriteTimeout, not the HTTP request's token.
                        Yakku.Application.Diagnostics.AuthPerf.RecordDetail(
                            "Audit.Step.WriteTimeoutFired", WriteTimeout.TotalMilliseconds, false, nameof(OperationCanceledException));
                        throw;
                    }
                });
            }
            catch (Exception exception)
            {
                // Auditing is best effort: log the type only, never the entry or the exception message.
                _logger.LogWarning(
                    "Failed to write {AuditKind} audit log ({ExceptionType}).",
                    kind,
                    exception.GetType().Name);
            }
        }

        private RequestInfo CaptureRequest(int? explicitLatencyMs = null)
        {
            var http = _httpContextAccessor.HttpContext;
            var latencyMs = AuditRequestTiming.Resolve(explicitLatencyMs, http?.Items);
            var traceId = AuditSanitizer.Truncate(
                Activity.Current?.TraceId.ToString() ?? http?.TraceIdentifier,
                64);
            if (http is null)
            {
                return new RequestInfo(null, null, traceId, latencyMs, null, null);
            }

            var ip = http.Connection.RemoteIpAddress;
            if (ip is not null && ip.IsIPv4MappedToIPv6)
            {
                ip = ip.MapToIPv4();
            }

            var userAgent = http.Request.Headers.UserAgent.ToString();
            return new RequestInfo(
                ip,
                AuditSanitizer.SanitizeUserAgent(userAgent),
                traceId,
                latencyMs,
                AuditSanitizer.Truncate(http.Request.Method, 10),
                AuditSanitizer.NormalizePath(http.Request.Path.Value));
        }

        /// <summary>Explicit route wins; otherwise use the current HTTP path. Stays null outside a request.</summary>
        private static string? ResolveApiRoute(string? explicitRoute, string? requestRoute)
            => AuditSanitizer.NormalizePath(explicitRoute) ?? requestRoute;

        private readonly record struct RequestInfo(
            IPAddress? IpAddress,
            string? UserAgent,
            string? TraceId,
            int? LatencyMs,
            string? HttpMethod,
            string? ApiRoute);
    }
}
