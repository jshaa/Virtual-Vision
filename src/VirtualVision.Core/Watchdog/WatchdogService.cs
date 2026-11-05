using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using VirtualVision.Core.Configuration;

namespace VirtualVision.Core.Watchdog
{
    /// <summary>
    /// A single centralized background loop that periodically scans every registered sequence target's
    /// cumulative and per-step elapsed time - deliberately not one Timer per session/sequence.
    /// </summary>
    public sealed class WatchdogService
    {
        private readonly WatchdogOptions _options;
        private readonly TimeProvider _timeProvider;
        private readonly List<ISequenceWatchdogTarget> _targets = new List<ISequenceWatchdogTarget>();

        public WatchdogService(WatchdogOptions options, TimeProvider timeProvider)
        {
            _options = options;
            _timeProvider = timeProvider;
        }

        public void Register(ISequenceWatchdogTarget target)
        {
            _targets.Add(target);
        }

        public async Task RunAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await ScanOnceAsync().ConfigureAwait(false);
                    await Task.Delay(TimeSpan.FromMilliseconds(_options.PollIntervalMs), _timeProvider, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Trace.TraceError("Watchdog scan failed: " + ex);
                }
            }
        }

        public async Task ScanOnceAsync()
        {
            var now = _timeProvider.GetUtcNow();
            foreach (var target in _targets)
            {
                if (!target.IsActive)
                {
                    continue;
                }

                var cumulativeElapsedMs = (now - target.CycleStartedUtc).TotalMilliseconds;
                var stepElapsedMs = (now - target.CurrentStepStartedUtc).TotalMilliseconds;

                if (cumulativeElapsedMs >= _options.CumulativeTimeoutMs)
                {
                    await target.FailFastAsync(string.Format("누적 타임아웃 초과 ({0}ms)", _options.CumulativeTimeoutMs)).ConfigureAwait(false);
                }
                else if (stepElapsedMs >= _options.StepTimeoutMs)
                {
                    await target.FailFastAsync(string.Format("단계 타임아웃 초과 ({0}ms)", _options.StepTimeoutMs)).ConfigureAwait(false);
                }
            }
        }
    }
}
