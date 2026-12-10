using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using Microsoft.Extensions.Logging;

namespace Yakku.Application.Diagnostics
{
    /// <summary>Settings for the OTP route timing diagnostics (section <c>AuthPerf</c>). Off unless enabled.</summary>
    public sealed class AuthPerfOptions
    {
        public const string SectionName = "AuthPerf";

        /// <summary>Master switch. When false no scope is created and every call below is a no-op.</summary>
        public bool Enabled { get; set; }

        /// <summary>One <c>[AUTH_PERF]</c> line per operation. When false only the per-request summary is logged.</summary>
        public bool LogOperations { get; set; } = true;

        /// <summary>Adds <c>Server-Timing: app;dur=…</c> to the response so a load test can compare it to its own timing.</summary>
        public bool EmitServerTimingHeader { get; set; }

        /// <summary>Interval of the runtime/Npgsql pool sampler. 0 disables the sampler.</summary>
        public int RuntimeSamplerIntervalMs { get; set; } = 500;
    }

    public enum AuthPerfKind
    {
        /// <summary>A service-level step the request waits for.</summary>
        Service,

        /// <summary>A finer measurement nested inside a service step (a SQL command, a connection open, a Redis call).</summary>
        Detail,

        /// <summary>Work started by the request but not awaited by it (fire-and-forget audit writes).</summary>
        Background
    }

    /// <summary>MVC pipeline boundaries, marked by the phase filter on the verify actions.</summary>
    public enum AuthPerfPhase
    {
        ResourceStart,
        ActionStart,
        ActionEnd,
        ResultStart,
        ResultEnd,
        ResourceEnd
    }

    internal readonly record struct AuthPerfEntry(
        string Name,
        AuthPerfKind Kind,
        double StartMs,
        double EndMs,
        bool Success,
        string? Exception,
        string? Info = null)
    {
        public double DurationMs => EndMs - StartMs;
    }

    /// <summary>
    /// All measurements of one request. Created by the middleware, reachable from any code the request awaits (and
    /// from work it starts) through <see cref="AuthPerf.Current"/>. Thread-safe: background tasks may add entries.
    /// </summary>
    public sealed class AuthPerfScope
    {
        private readonly object _gate = new();
        private readonly List<AuthPerfEntry> _entries = new(32);
        private int _completed;
        private long _probeTicks = -1;

        internal AuthPerfScope(string endpoint, string traceId, long sequence)
        {
            Endpoint = endpoint;
            TraceId = traceId;
            Sequence = sequence;
            StartUtc = DateTime.UtcNow;
            StartTimestamp = Stopwatch.GetTimestamp();
        }

        public string Endpoint { get; }
        public string TraceId { get; }
        public long Sequence { get; }
        public DateTime StartUtc { get; }
        internal long StartTimestamp { get; }
        public long StartTimestampForHeader => StartTimestamp;
        internal int ThreadsAtStart { get; set; }
        internal long PendingAtStart { get; set; }
        internal int ActiveAtStart { get; set; }
        internal TimeSpan GcPauseAtStart { get; set; }
        internal int Gen0AtStart { get; set; }
        internal int Gen2AtStart { get; set; }
        internal TimeSpan CpuAtStart { get; set; }
        internal int ActiveSameEndpointAtStart { get; set; }
        internal int AvailableWorkersAtStart { get; set; }
        internal string? FailureReason { get; set; }

        // Phase boundaries in ms from request start; -1 = never reached (for example rejected by the rate limiter).
        internal double ServiceStartMs { get; set; } = -1;
        internal double ServiceEndMs { get; set; } = -1;
        internal double[] Phases { get; } = [-1, -1, -1, -1, -1, -1];

        public bool Completed => Volatile.Read(ref _completed) != 0;

        internal bool TryComplete() => Interlocked.Exchange(ref _completed, 1) == 0;

        internal void OnProbeRan() =>
            Interlocked.CompareExchange(ref _probeTicks, Stopwatch.GetTimestamp() - StartTimestamp, -1);

        /// <summary>How long a trivial thread-pool work item queued at request start waited to run; -1 if it had not run.</summary>
        internal double ProbeDelayMs
        {
            get
            {
                var ticks = Interlocked.Read(ref _probeTicks);
                return ticks < 0 ? -1 : Stopwatch.GetElapsedTime(0, ticks).TotalMilliseconds;
            }
        }

        internal double OffsetMs(long timestamp) => Stopwatch.GetElapsedTime(StartTimestamp, timestamp).TotalMilliseconds;

        internal void Add(AuthPerfEntry entry)
        {
            lock (_gate)
            {
                _entries.Add(entry);
            }
        }

        internal AuthPerfEntry[] Snapshot()
        {
            lock (_gate)
            {
                return _entries.ToArray();
            }
        }
    }

    /// <summary>
    /// Request-scoped timing for the OTP send/verify routes. Measurements are keyed to the current request through an
    /// <see cref="AsyncLocal{T}"/>, so concurrent requests cannot see each other's data. Nothing here logs OTPs,
    /// phone numbers, tokens or connection strings: operation names are fixed strings and exceptions are recorded by
    /// type name only.
    /// </summary>
    public static class AuthPerf
    {
        private static readonly AsyncLocal<AuthPerfScope?> CurrentScope = new();
        private static readonly AsyncLocal<bool> InBackground = new();
        private static readonly ConcurrentDictionary<string, StrongBox<long>> Sequences = new();
        private static readonly ConcurrentDictionary<string, StrongBox<int>> ActiveByEndpoint = new();
        private static readonly AsyncLocal<bool> InAwaitedWrite = new();
        private static ILogger? _logger;
        private static volatile bool _enabled;
        private static volatile bool _logOperations = true;
        private static int _active;

        public static bool Enabled => _enabled;
        public static bool EmitServerTimingHeader { get; private set; }
        public static int ActiveRequests => Volatile.Read(ref _active);

        /// <summary>The current request's scope, or null when diagnostics are off or this is not an OTP request.</summary>
        public static AuthPerfScope? Current => _enabled ? CurrentScope.Value : null;

        public static void Configure(AuthPerfOptions options, ILoggerFactory loggerFactory)
        {
            _logger = loggerFactory.CreateLogger("AuthPerf");
            _logOperations = options.LogOperations;
            EmitServerTimingHeader = options.EmitServerTimingHeader;
            _enabled = options.Enabled;

            if (_enabled)
            {
                ThreadPool.GetMinThreads(out var minWorker, out var minIo);
                ThreadPool.GetMaxThreads(out var maxWorker, out var maxIo);
                _logger.LogInformation(
                    "[AUTH_PERF_STARTUP] Enabled=true LogOperations={LogOperations} MinWorkerThreads={MinWorker} MinIoThreads={MinIo} MaxWorkerThreads={MaxWorker} MaxIoThreads={MaxIo} ProcessorCount={Cpus}",
                    _logOperations, minWorker, minIo, maxWorker, maxIo, Environment.ProcessorCount);
            }
        }

        // ---------------------------------------------------------------- request lifecycle

        public static AuthPerfScope? Begin(string endpoint, string traceId)
        {
            if (!_enabled)
            {
                return null;
            }

            var sequence = Interlocked.Increment(ref Sequences.GetOrAdd(endpoint, _ => new StrongBox<long>()).Value);
            var scope = new AuthPerfScope(endpoint, traceId, sequence)
            {
                ThreadsAtStart = ThreadPool.ThreadCount,
                PendingAtStart = ThreadPool.PendingWorkItemCount,
                ActiveAtStart = Interlocked.Increment(ref _active),
                GcPauseAtStart = GC.GetTotalPauseDuration(),
                Gen0AtStart = GC.CollectionCount(0),
                Gen2AtStart = GC.CollectionCount(2),
                CpuAtStart = Environment.CpuUsage.TotalTime,
                ActiveSameEndpointAtStart = Interlocked.Increment(ref ActiveByEndpoint.GetOrAdd(endpoint, _ => new StrongBox<int>()).Value)
            };
            ThreadPool.GetAvailableThreads(out var availableWorkers, out _);
            scope.AvailableWorkersAtStart = availableWorkers;

            CurrentScope.Value = scope;
            ThreadPool.UnsafeQueueUserWorkItem(static s => s.OnProbeRan(), scope, preferLocal: false);
            return scope;
        }

        /// <summary>Logs the per-operation lines and the summary. Call once, when the response is complete.</summary>
        public static void Complete(AuthPerfScope scope, int httpStatus, Exception? exception, bool requestAborted = false)
        {
            if (!scope.TryComplete())
            {
                return;
            }

            Interlocked.Decrement(ref _active);
            var sameEndpointAtEnd = ActiveByEndpoint.TryGetValue(scope.Endpoint, out var box)
                ? Interlocked.Decrement(ref box.Value)
                : 0;
            var logger = _logger;
            if (logger is null)
            {
                return;
            }

            var totalMs = scope.OffsetMs(Stopwatch.GetTimestamp());
            var entries = scope.Snapshot();
            Array.Sort(entries, static (a, b) => a.StartMs.CompareTo(b.StartMs));

            var success = exception is null && httpStatus is >= 200 and < 400;
            var status = success ? "Success" : "Failure";

            // The time spent writing the per-operation lines is reported too: it runs on the request path, so a slow
            // or backed-up console could otherwise hide inside the request duration.
            var logStart = Stopwatch.GetTimestamp();
            if (_logOperations)
            {
                foreach (var entry in entries)
                {
                    LogEntry(logger, scope, entry, kindLabel: entry.Kind.ToString());
                }
            }

            var instrumentationLogMs = Stopwatch.GetElapsedTime(logStart).TotalMilliseconds;

            var services = new List<(string Name, double Ms)>();
            var details = new Dictionary<string, (double Ms, int Count)>();
            var intervals = new List<(double Start, double End)>();
            var firstStart = double.MaxValue;
            var lastEnd = 0d;
            foreach (var entry in entries)
            {
                var end = Math.Min(entry.EndMs, totalMs);
                intervals.Add((Math.Min(entry.StartMs, totalMs), end));
                firstStart = Math.Min(firstStart, entry.StartMs);
                lastEnd = Math.Max(lastEnd, end);

                if (entry.Kind == AuthPerfKind.Service)
                {
                    var index = services.FindIndex(s => s.Name == entry.Name);
                    if (index >= 0)
                    {
                        services[index] = (entry.Name, services[index].Ms + entry.DurationMs);
                    }
                    else
                    {
                        services.Add((entry.Name, entry.DurationMs));
                    }
                }
                else
                {
                    details.TryGetValue(entry.Name, out var existing);
                    details[entry.Name] = (existing.Ms + entry.DurationMs, existing.Count + 1);
                }
            }

            var covered = UnionLength(intervals);
            var other = Math.Max(0, totalMs - covered);
            var pre = entries.Length == 0 ? totalMs : Math.Min(firstStart, totalMs);
            var post = entries.Length == 0 ? 0 : Math.Max(0, totalMs - lastEnd);
            var gap = Math.Max(0, other - pre - post);

            var operations = new StringBuilder();
            foreach (var (name, ms) in services)
            {
                operations.Append(name).Append('=').Append(F(ms)).Append(' ');
            }

            var detailText = new StringBuilder();
            foreach (var (name, value) in details.OrderByDescending(d => d.Value.Ms))
            {
                detailText.Append(name).Append('=').Append(F(value.Ms)).Append('/').Append(value.Count).Append(' ');
            }

            // The one-line, human-readable result for this request (printed to the terminal, never stored in a DB).
            logger.LogInformation(
                "[AUTH_PERF_REQUEST] {Endpoint} #{Seq} HTTP {HttpStatus} {Status} took {TotalMs} ms (TraceId={TraceId})",
                scope.Endpoint, scope.Sequence, httpStatus, status, F(totalMs), scope.TraceId);

            var probe = scope.ProbeDelayMs;
            logger.LogInformation(
                "[AUTH_PERF_SUMMARY] Endpoint={Endpoint} TraceId={TraceId} Seq={Seq} StartUtc={StartUtc} TotalDurationMs={TotalMs} Status={Status} HttpStatus={HttpStatus} Exception={Exception} PreServiceMs={PreMs} PostServiceMs={PostMs} UninstrumentedGapMs={GapMs} OtherMs={OtherMs} PoolQueueDelayMs={PoolDelayMs} ActiveAuthRequestsAtStart={ActiveStart} ActiveAuthRequestsAtEnd={ActiveEnd} ThreadsAtStart={ThreadsStart} ThreadsAtEnd={ThreadsEnd} PendingWorkAtStart={PendingStart} PendingWorkAtEnd={PendingEnd} RequestAborted={Aborted} GcPauseMs={GcPauseMs} Gen0={Gen0} Gen2={Gen2} ProcessCpuMs={CpuMs} InstrumentationLogMs={LogMs} Operations={Operations} Details={Details}",
                scope.Endpoint,
                scope.TraceId,
                scope.Sequence,
                scope.StartUtc.ToString("O", CultureInfo.InvariantCulture),
                F(totalMs),
                status,
                httpStatus,
                exception?.GetType().Name ?? "-",
                F(pre),
                F(post),
                F(gap),
                F(other),
                probe < 0 ? "-1" : F(probe),
                scope.ActiveAtStart,
                Volatile.Read(ref _active),
                scope.ThreadsAtStart,
                ThreadPool.ThreadCount,
                scope.PendingAtStart,
                ThreadPool.PendingWorkItemCount,
                requestAborted,
                F((GC.GetTotalPauseDuration() - scope.GcPauseAtStart).TotalMilliseconds),
                GC.CollectionCount(0) - scope.Gen0AtStart,
                GC.CollectionCount(2) - scope.Gen2AtStart,
                F((Environment.CpuUsage.TotalTime - scope.CpuAtStart).TotalMilliseconds),
                F(instrumentationLogMs),
                operations.ToString().TrimEnd(),
                detailText.ToString().TrimEnd());

            if (scope.Endpoint.EndsWith("VerifyOtp", StringComparison.Ordinal))
            {
                LogVerifySummary(logger, scope, entries, totalMs, status, httpStatus, requestAborted, instrumentationLogMs, sameEndpointAtEnd);
            }
        }

        /// <summary>
        /// The verify-only roll-up. Every category figure is the UNION of its intervals on the request path (so nested
        /// or overlapping measurements are never counted twice). Categories overlap each other (an awaited audit write
        /// is also database time), so they must not be added together. Background work is excluded.
        /// </summary>
        private static void LogVerifySummary(
            ILogger logger,
            AuthPerfScope scope,
            AuthPerfEntry[] entries,
            double totalMs,
            string status,
            int httpStatus,
            bool requestAborted,
            double instrumentationLogMs,
            int activeAtEnd)
        {
            double Union(Func<string, bool> match, double from = 0, double to = double.MaxValue)
            {
                var intervals = new List<(double Start, double End)>();
                foreach (var entry in entries)
                {
                    var start = Math.Max(entry.StartMs, from);
                    var end = Math.Min(Math.Min(entry.EndMs, to), totalMs);
                    if (end > start && match(entry.Name))
                    {
                        intervals.Add((start, end));
                    }
                }

                return UnionLength(intervals);
            }

            static bool Starts(string name, string prefix) => name.StartsWith(prefix, StringComparison.Ordinal);

            var serviceRan = scope.ServiceStartMs >= 0 && scope.ServiceEndMs >= 0;
            var service = serviceRan ? scope.ServiceEndMs - scope.ServiceStartMs : -1;
            var serviceGap = serviceRan
                ? Math.Max(0, service - Union(_ => true, scope.ServiceStartMs, scope.ServiceEndMs))
                : -1;

            var p = scope.Phases;
            double Between(AuthPerfPhase a, AuthPerfPhase b) =>
                p[(int)a] >= 0 && p[(int)b] >= 0 ? p[(int)b] - p[(int)a] : -1;
            static string Ms(double value) => value < 0 ? "-1" : F(value);

            var reason = scope.FailureReason ?? (status == "Success" ? "-" : "Http" + httpStatus.ToString(CultureInfo.InvariantCulture));

            logger.LogInformation(
                "[VERIFY_OTP_SUMMARY] Endpoint={Endpoint} TraceId={TraceId} Seq={Seq} StartUtc={StartUtc} Status={Status} HttpStatus={HttpStatus} FailureReason={Reason} RequestAborted={Aborted} TotalDurationMs={TotalMs} PreServiceMs={PreMs} ServiceDurationMs={ServiceMs} PostServiceMs={PostMs} PipelineBeforeMvcMs={PipelineMs} ControllerActivationAndBindingMs={ActivationMs} ControllerActionMs={ActionMs} ResponseWriteMs={ResponseMs} DatabaseDurationMs={DbMs} ConnectionOpenMs={ConnMs} SqlCommandMs={SqlMs} SaveChangesMs={SaveMs} RedisDurationMs={RedisMs} TokenGenerationDurationMs={TokenMs} AuditDurationMs={AuditMs} AwaitedAuditWriteTimeouts={AuditTimeouts} UninstrumentedGapMs={GapMs} InstrumentationLogMs={LogMs} ActiveVerifyAtStart={ActiveStart} ActiveVerifyAtEnd={ActiveEnd} AvailableWorkerThreadsAtStart={Workers} PoolQueueDelayMs={QueueMs} GcPauseMs={GcMs} ProcessCpuMs={CpuMs}",
                scope.Endpoint,
                scope.TraceId,
                scope.Sequence,
                scope.StartUtc.ToString("O", CultureInfo.InvariantCulture),
                status,
                httpStatus,
                reason,
                requestAborted,
                F(totalMs),
                Ms(scope.ServiceStartMs),
                Ms(service),
                Ms(serviceRan ? Math.Max(0, totalMs - scope.ServiceEndMs) : -1),
                Ms(p[(int)AuthPerfPhase.ResourceStart]),
                Ms(Between(AuthPerfPhase.ResourceStart, AuthPerfPhase.ActionStart)),
                Ms(Between(AuthPerfPhase.ActionStart, AuthPerfPhase.ActionEnd)),
                Ms(Between(AuthPerfPhase.ResultStart, AuthPerfPhase.ResultEnd)),
                F(Union(n => Starts(n, "Db."))),
                F(Union(n => n == "Db.ConnectionOpen")),
                F(Union(n => Starts(n, "Db.Cmd."))),
                F(Union(n => n == "Db.SaveChanges")),
                F(Union(n => Starts(n, "Redis"))),
                F(Union(n => Starts(n, "Jwt") || Starts(n, "RefreshTokenGeneration") || Starts(n, "RefreshTokenHashing"))),
                F(Union(n => Starts(n, "Audit."))),
                entries.Count(e => e.Name == "Audit.Step.WriteTimeoutFired"),
                Ms(serviceGap),
                F(instrumentationLogMs),
                scope.ActiveSameEndpointAtStart,
                activeAtEnd,
                scope.AvailableWorkersAtStart,
                Ms(scope.ProbeDelayMs),
                F((GC.GetTotalPauseDuration() - scope.GcPauseAtStart).TotalMilliseconds),
                F((Environment.CpuUsage.TotalTime - scope.CpuAtStart).TotalMilliseconds));
        }

        // ---------------------------------------------------------------- phases (verify)

        /// <summary>Marks when the service method was entered and left, and why it failed (error code or type only).</summary>
        public static async Task<T> MeasureServiceAsync<T>(Func<Task<T>> work)
        {
            var scope = Current;
            if (scope is null)
            {
                return await work();
            }

            scope.ServiceStartMs = scope.OffsetMs(Stopwatch.GetTimestamp());
            try
            {
                return await work();
            }
            catch (Exception exception)
            {
                scope.FailureReason = exception is Common.Exceptions.AppException app ? app.ErrorCode : exception.GetType().Name;
                throw;
            }
            finally
            {
                scope.ServiceEndMs = scope.OffsetMs(Stopwatch.GetTimestamp());
            }
        }

        public static void MarkPhase(AuthPerfPhase phase)
        {
            if (Current is { } scope)
            {
                scope.Phases[(int)phase] = scope.OffsetMs(Stopwatch.GetTimestamp());
            }
        }

        // ---------------------------------------------------------------- measuring

        /// <summary>Times an awaited step. An exception is recorded (type only) and rethrown unchanged.</summary>
        public static async Task<T> MeasureAsync<T>(string name, Func<Task<T>> work)
        {
            var scope = Current;
            if (scope is null)
            {
                return await work();
            }

            var start = Stopwatch.GetTimestamp();
            try
            {
                var result = await work();
                Record(scope, name, start, success: true, exceptionType: null);
                return result;
            }
            catch (Exception exception)
            {
                Record(scope, name, start, success: false, exceptionType: exception.GetType().Name);
                throw;
            }
        }

        /// <summary>Like <see cref="MeasureAsync{T}"/> but recorded as a <see cref="AuthPerfKind.Detail"/> nested in a service step.</summary>
        public static async Task<T> MeasureDetailAsync<T>(string name, Func<Task<T>> work)
        {
            var scope = Current;
            if (scope is null)
            {
                return await work();
            }

            var start = Stopwatch.GetTimestamp();
            try
            {
                var result = await work();
                Record(scope, name, start, success: true, exceptionType: null, detail: true);
                return result;
            }
            catch (Exception exception)
            {
                Record(scope, name, start, success: false, exceptionType: exception.GetType().Name, detail: true);
                throw;
            }
        }

        public static async Task MeasureAsync(string name, Func<Task> work)
        {
            var scope = Current;
            if (scope is null)
            {
                await work();
                return;
            }

            var start = Stopwatch.GetTimestamp();
            try
            {
                await work();
                Record(scope, name, start, success: true, exceptionType: null);
            }
            catch (Exception exception)
            {
                Record(scope, name, start, success: false, exceptionType: exception.GetType().Name);
                throw;
            }
        }

        /// <summary>Synchronous work nested inside a service step.</summary>
        public static T MeasureDetail<T>(string name, Func<T> work)
        {
            var scope = Current;
            if (scope is null)
            {
                return work();
            }

            var start = Stopwatch.GetTimestamp();
            try
            {
                var result = work();
                Record(scope, name, start, success: true, exceptionType: null, detail: true);
                return result;
            }
            catch (Exception exception)
            {
                Record(scope, name, start, success: false, exceptionType: exception.GetType().Name, detail: true);
                throw;
            }
        }

        /// <summary>
        /// Times a write that the request AWAITS although it goes through code that normally runs in the background
        /// (the audit writer). Everything measured inside is recorded as blocking the response, not as Background.
        /// </summary>
        public static async Task MeasureAwaitedAsync(string name, Func<Task> work)
        {
            var scope = Current;
            if (scope is null)
            {
                await work();
                return;
            }

            var outer = InAwaitedWrite.Value;
            InAwaitedWrite.Value = true;
            var start = Stopwatch.GetTimestamp();
            try
            {
                await work();
                InAwaitedWrite.Value = outer;
                Record(scope, name, start, success: true, exceptionType: null);
            }
            catch (Exception exception)
            {
                InAwaitedWrite.Value = outer;
                Record(scope, name, start, success: false, exceptionType: exception.GetType().Name);
                throw;
            }
        }

        public static T Measure<T>(string name, Func<T> work)
        {
            var scope = Current;
            if (scope is null)
            {
                return work();
            }

            var start = Stopwatch.GetTimestamp();
            try
            {
                var result = work();
                Record(scope, name, start, success: true, exceptionType: null);
                return result;
            }
            catch (Exception exception)
            {
                Record(scope, name, start, success: false, exceptionType: exception.GetType().Name);
                throw;
            }
        }

        /// <summary>
        /// Times work the request started but does not wait for (a fire-and-forget audit write). Everything it
        /// measures, including SQL it runs, is logged on its own as <c>Kind=Background</c> and kept out of the
        /// request summary's accounting, because it overlaps the request rather than adding to it.
        /// </summary>
        public static async Task MeasureBackgroundAsync(string name, Func<Task> work)
        {
            var scope = Current;
            if (scope is null)
            {
                await work();
                return;
            }

            var awaited = InAwaitedWrite.Value;
            if (!awaited)
            {
                InBackground.Value = true;
            }

            var start = Stopwatch.GetTimestamp();
            try
            {
                await work();
                Record(scope, name, start, success: true, exceptionType: null, detail: awaited);
            }
            catch (Exception exception)
            {
                Record(scope, name, start, success: false, exceptionType: exception.GetType().Name, detail: awaited);
                throw;
            }
        }

        /// <summary>Records a measurement that finished just now and took <paramref name="durationMs"/> (EF interceptors).</summary>
        public static void RecordDetail(string name, double durationMs, bool success, string? exceptionType, string? info = null)
        {
            var scope = Current;
            if (scope is null)
            {
                return;
            }

            var end = Stopwatch.GetTimestamp();
            var start = end - (long)(durationMs * Stopwatch.Frequency / 1000d);
            Record(scope, name, start, success, exceptionType, end, detail: true, info: info);
        }

        /// <summary>A one-off measurement outside any request (for example creating the Redis connection at startup).</summary>
        public static void LogStartup(string operation, double durationMs, bool success)
        {
            if (!_enabled || _logger is null)
            {
                return;
            }

            _logger.LogInformation(
                "[AUTH_PERF] TraceId=startup Endpoint=Startup Operation={Operation} Kind=Startup StartMs=0.0 EndMs={EndMs} DurationMs={DurationMs} Status={Status} Exception=-",
                operation,
                F(durationMs),
                F(durationMs),
                success ? "Success" : "Failure");
        }

        private static void Record(
            AuthPerfScope scope,
            string name,
            long startTimestamp,
            bool success,
            string? exceptionType,
            long? endTimestamp = null,
            bool detail = false,
            string? info = null)
        {
            var end = endTimestamp ?? Stopwatch.GetTimestamp();
            var kind = InBackground.Value
                ? AuthPerfKind.Background
                : detail || InAwaitedWrite.Value ? AuthPerfKind.Detail : AuthPerfKind.Service;
            var entry = new AuthPerfEntry(
                name,
                kind,
                scope.OffsetMs(startTimestamp),
                scope.OffsetMs(end),
                success,
                exceptionType,
                info);

            if (kind == AuthPerfKind.Background || scope.Completed)
            {
                // Not part of the (already written or still running) request summary: log it as it finishes.
                if (_logger is { } logger && _logOperations)
                {
                    LogEntry(logger, scope, entry, kind == AuthPerfKind.Background ? "Background" : "Late" + kind);
                }

                return;
            }

            scope.Add(entry);
        }

        private static void LogEntry(ILogger logger, AuthPerfScope scope, AuthPerfEntry entry, string kindLabel)
        {
            logger.LogInformation(
                "[AUTH_PERF] TraceId={TraceId} Endpoint={Endpoint} Operation={Operation} Kind={Kind} StartMs={StartMs} EndMs={EndMs} DurationMs={DurationMs} Status={Status} Exception={Exception} Blocking={Blocking} Info={Info}",
                scope.TraceId,
                scope.Endpoint,
                entry.Name,
                kindLabel,
                F(entry.StartMs),
                F(entry.EndMs),
                F(entry.DurationMs),
                Outcome(entry),
                entry.Exception ?? "-",
                entry.Kind != AuthPerfKind.Background,
                entry.Info ?? "-");
        }

        /// <summary>Success, or why not: cancellations and timeouts are told apart from other failures.</summary>
        private static string Outcome(in AuthPerfEntry entry)
        {
            if (entry.Success)
            {
                return "Success";
            }

            var type = entry.Exception ?? string.Empty;
            return type.Contains("Cancel", StringComparison.Ordinal) ? "Cancelled"
                : type.Contains("Timeout", StringComparison.Ordinal) ? "Timeout"
                : "Failure";
        }

        private static double UnionLength(List<(double Start, double End)> intervals)
        {
            if (intervals.Count == 0)
            {
                return 0;
            }

            intervals.Sort(static (a, b) => a.Start.CompareTo(b.Start));
            var total = 0d;
            var (curStart, curEnd) = intervals[0];
            for (var i = 1; i < intervals.Count; i++)
            {
                var (start, end) = intervals[i];
                if (start <= curEnd)
                {
                    curEnd = Math.Max(curEnd, end);
                }
                else
                {
                    total += curEnd - curStart;
                    (curStart, curEnd) = (start, end);
                }
            }

            return total + (curEnd - curStart);
        }

        private static string F(double value) => value.ToString("F1", CultureInfo.InvariantCulture);
    }
}
