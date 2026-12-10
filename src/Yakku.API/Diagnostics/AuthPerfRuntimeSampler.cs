using System.Diagnostics.Metrics;
using System.Globalization;
using System.Text;
using Microsoft.Extensions.Options;
using Yakku.Application.Diagnostics;

namespace Yakku.API.Diagnostics
{
    /// <summary>
    /// While OTP requests are in flight, logs (to the console) a line every interval with thread-pool state and the
    /// Npgsql pool metrics (connections in use/idle, pending requests, wait time). This is the evidence needed to
    /// tell pool starvation or thread-pool starvation from slow queries. Idle periods log nothing.
    /// </summary>
    internal sealed class AuthPerfRuntimeSampler : BackgroundService
    {
        private readonly ILogger _logger;
        private readonly int _intervalMs;
        private readonly object _gate = new();
        private readonly Dictionary<string, double> _gauges = new();
        private readonly Dictionary<string, (long Count, double Sum, double Max)> _histograms = new();
        private TimeSpan _lastCpu = Environment.CpuUsage.TotalTime;
        private TimeSpan _lastGcPause = GC.GetTotalPauseDuration();
        private long _lastTick = System.Diagnostics.Stopwatch.GetTimestamp();

        public AuthPerfRuntimeSampler(IOptions<AuthPerfOptions> options, ILoggerFactory loggerFactory)
        {
            _logger = loggerFactory.CreateLogger("AuthPerf");
            _intervalMs = options.Value.RuntimeSamplerIntervalMs;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            if (!AuthPerf.Enabled || _intervalMs <= 0)
            {
                return;
            }

            using var listener = new MeterListener
            {
                InstrumentPublished = (instrument, meterListener) =>
                {
                    if (instrument.Meter.Name == "Npgsql")
                    {
                        meterListener.EnableMeasurementEvents(instrument);
                    }
                }
            };
            listener.SetMeasurementEventCallback<long>(OnMeasurement);
            listener.SetMeasurementEventCallback<int>((i, m, t, s) => OnMeasurement(i, m, t, s));
            listener.SetMeasurementEventCallback<double>(OnMeasurement);
            listener.Start();

            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(_intervalMs));
            var wasActive = false;
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                var active = AuthPerf.ActiveRequests;
                listener.RecordObservableInstruments();
                if (active == 0 && !wasActive)
                {
                    ClearHistograms();
                    continue;
                }

                wasActive = active > 0;
                Log(active);
            }
        }

        private void OnMeasurement<T>(
            Instrument instrument,
            T measurement,
            ReadOnlySpan<KeyValuePair<string, object?>> tags,
            object? state) where T : struct
        {
            var value = Convert.ToDouble(measurement, CultureInfo.InvariantCulture);
            var name = instrument.Name;
            foreach (var tag in tags)
            {
                if (tag.Key.EndsWith("state", StringComparison.Ordinal))
                {
                    name += "." + tag.Value;
                }
            }

            lock (_gate)
            {
                if (instrument is Histogram<double> or Histogram<long> or Histogram<int>)
                {
                    _histograms.TryGetValue(name, out var h);
                    _histograms[name] = (h.Count + 1, h.Sum + value, Math.Max(h.Max, value));
                }
                else
                {
                    _gauges[name] = value;
                }
            }
        }

        private void ClearHistograms()
        {
            lock (_gate)
            {
                _histograms.Clear();
            }
        }

        private void Log(int active)
        {
            var text = new StringBuilder();
            lock (_gate)
            {
                foreach (var (name, value) in _gauges.OrderBy(g => g.Key))
                {
                    text.Append(name).Append('=').Append(value.ToString("0.##", CultureInfo.InvariantCulture)).Append(' ');
                }

                foreach (var (name, h) in _histograms.OrderBy(h => h.Key))
                {
                    // Histogram values are seconds (OpenTelemetry semantic conventions).
                    text.Append(name).Append("{n=").Append(h.Count)
                        .Append(",avgMs=").Append((h.Sum / h.Count * 1000).ToString("F1", CultureInfo.InvariantCulture))
                        .Append(",maxMs=").Append((h.Max * 1000).ToString("F1", CultureInfo.InvariantCulture))
                        .Append("} ");
                }

                _histograms.Clear();
            }

            // API-process CPU as a share of all cores over this interval (k6 and Docker are separate processes), and
            // GC stop-the-world time. A CPU share near 100% or a large GC pause explains time no operation owns.
            var now = System.Diagnostics.Stopwatch.GetTimestamp();
            var cpu = Environment.CpuUsage.TotalTime;
            var gcPause = GC.GetTotalPauseDuration();
            var wallMs = System.Diagnostics.Stopwatch.GetElapsedTime(_lastTick, now).TotalMilliseconds;
            var cpuPct = (cpu - _lastCpu).TotalMilliseconds / (wallMs * Environment.ProcessorCount) * 100;
            var gcMs = (gcPause - _lastGcPause).TotalMilliseconds;
            (_lastTick, _lastCpu, _lastGcPause) = (now, cpu, gcPause);
            _logger.LogInformation(
                "[AUTH_PERF_RUNTIME] ActiveAuthRequests={Active} ThreadCount={Threads} PendingWorkItems={Pending} ApiCpuPct={CpuPct} GcPauseMs={GcMs} Npgsql={Npgsql}",
                active,
                ThreadPool.ThreadCount,
                ThreadPool.PendingWorkItemCount,
                cpuPct.ToString("F0", CultureInfo.InvariantCulture),
                gcMs.ToString("F1", CultureInfo.InvariantCulture),
                text.ToString().TrimEnd());
        }
    }
}
