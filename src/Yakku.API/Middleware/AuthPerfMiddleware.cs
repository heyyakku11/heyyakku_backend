using System.Diagnostics;
using System.Globalization;
using Yakku.Application.Diagnostics;

namespace Yakku.API.Middleware
{
    /// <summary>
    /// Opens an <see cref="AuthPerfScope"/> for the four OTP routes and logs the timings (to the console logger) when
    /// the response is complete. Placed first in the pipeline so it also covers the rate limiter, authentication and
    /// model binding. Any other path costs a single static bool check.
    /// </summary>
    internal sealed class AuthPerfMiddleware
    {
        private readonly RequestDelegate _next;

        public AuthPerfMiddleware(RequestDelegate next)
        {
            _next = next;
        }

        public async Task InvokeAsync(HttpContext context)
        {
            var endpoint = AuthPerf.Enabled && HttpMethods.IsPost(context.Request.Method)
                ? Classify(context.Request.Path)
                : null;
            if (endpoint is null)
            {
                await _next(context);
                return;
            }

            var traceId = Activity.Current?.TraceId.ToString() ?? context.TraceIdentifier;
            var scope = AuthPerf.Begin(endpoint, traceId);
            if (scope is null)
            {
                await _next(context);
                return;
            }

            if (AuthPerf.EmitServerTimingHeader)
            {
                context.Response.OnStarting(() =>
                {
                    var elapsed = Stopwatch.GetElapsedTime(scope.StartTimestampForHeader).TotalMilliseconds;
                    context.Response.Headers["Server-Timing"] =
                        $"app;dur={elapsed.ToString("F1", CultureInfo.InvariantCulture)}";
                    return Task.CompletedTask;
                });
            }

            Exception? failure = null;
            try
            {
                await _next(context);
            }
            catch (Exception exception)
            {
                failure = exception;
                throw;
            }
            finally
            {
                AuthPerf.Complete(scope, context.Response.StatusCode, failure, context.RequestAborted.IsCancellationRequested);
            }
        }

        private static string? Classify(PathString path)
        {
            if (path.Equals("/api/v1/auth/send", StringComparison.OrdinalIgnoreCase)) return "SendOtp";
            if (path.Equals("/api/v1/auth/verify", StringComparison.OrdinalIgnoreCase)) return "VerifyOtp";
            if (path.Equals("/api/v1/web/auth/send", StringComparison.OrdinalIgnoreCase)) return "WebSendOtp";
            if (path.Equals("/api/v1/web/auth/verify", StringComparison.OrdinalIgnoreCase)) return "WebVerifyOtp";
            return null;
        }
    }
}
