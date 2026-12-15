using System;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Kernel;

namespace GameCore.Services
{
    public interface IAdBreakService
    {
        bool IsRunning { get; }
        /// <summary>Set it during a boss fight, a tutorial or any moment that must not be interrupted. The timer keeps its value.</summary>
        bool Hold { get; set; }
        float SecondsUntilBreak { get; }

        /// <summary>Seconds left: 3, 2, 1, then 0 when the countdown ends, whether the ad opens or not.</summary>
        event Action<int> Countdown;
        event Action<AdResult> Finished;

        /// <summary>Call it when gameplay starts, and Stop when it ends.</summary>
        void Start();
        void Stop();
    }

    /// <summary>Counts active play time and shows an interstitial after a countdown, following all the normal interstitial rules.</summary>
    public sealed class AdBreakService : IAdBreakService, IDisposable
    {
        private readonly IAdsService _ads;
        private readonly AdBreakConfig _config;
        private readonly IRemoteConfigService _remote;
        private readonly IServicesClock _clock;
        private readonly ITimeService _time;
        private CancellationTokenSource _run;
        private float _played;

        public bool IsRunning => _run != null;
        public bool Hold { get; set; }
        public float SecondsUntilBreak => Math.Max(0f, Interval - _played);

        public event Action<int> Countdown;
        public event Action<AdResult> Finished;

        public AdBreakService(IAdsService ads, AdBreakConfig config, IRemoteConfigService remote, IServicesClock clock, ITimeService time = null)
        {
            _ads = ads;
            _config = config;
            _remote = remote;
            _clock = clock;
            _time = time;
            // Any other full-screen ad starts the wait again.
            _ads.Closed += OnAdClosed;
        }

        private float Interval => Math.Max(30f, _remote.GetFloat(RemoteKeys.AdBreakInterval, _config.IntervalSeconds));
        private bool CanBreak => !Hold && !(_time != null && _time.IsPaused) && _ads.CanShow(AdFormat.Interstitial, _config.Placement);

        public void Start()
        {
            if (IsRunning) return;
            _run = new CancellationTokenSource();
            _played = 0f;
            RunAsync(_run.Token).Forget();
        }

        public void Stop()
        {
            if (_run == null) return;
            _run.Cancel();
            _run = null;
        }

        private async UniTaskVoid RunAsync(CancellationToken ct)
        {
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    await _clock.Delay(1f, ct);
                    await UniTask.SwitchToMainThread();
                    if (Hold || (_time != null && _time.IsPaused) || !_remote.GetBool(RemoteKeys.AdBreakEnabled, _config.Enabled)) continue;
                    _played += 1f;
                    if (_played >= Interval && CanBreak) await BreakAsync(ct);
                }
            }
            catch (OperationCanceledException) { }
        }

        private async UniTask BreakAsync(CancellationToken ct)
        {
            try
            {
                for (int left = _config.CountdownSeconds; left > 0; left--)
                {
                    Countdown?.Invoke(left);
                    await _clock.Delay(1f, ct);
                    await UniTask.SwitchToMainThread();
                    if (!CanBreak) return; // paused, held, or the ad expired: try again a second later
                }
            }
            finally { Countdown?.Invoke(0); }

            AdResult result = await _ads.ShowInterstitialAsync(_config.Placement, ct);
            _played = 0f;
            Finished?.Invoke(result);
        }

        private void OnAdClosed(AdFormat format, string placement, AdResult result)
        {
            if (result.Status == AdResultStatus.Shown) _played = 0f;
        }

        public void Dispose()
        {
            Stop();
            _ads.Closed -= OnAdClosed;
        }
    }
}
