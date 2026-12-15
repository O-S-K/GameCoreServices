using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using UnityEngine;

namespace GameCore.Services.AppLovinMax
{
    /// <summary>MAX reports everything through static events with the ad unit id, so each request waits in a table by that id.</summary>
    internal sealed class MaxProvider : IAdsProvider, IAdViewControl, IDisposable
    {
        private const int RewardGraceMilliseconds = 500;

        private sealed class Showing
        {
            /// <summary>Null = closed normally, text = the ad could not be opened.</summary>
            public readonly UniTaskCompletionSource<string> Closed = new();
            public readonly UniTaskCompletionSource<bool> Reward = new();
        }

        private readonly MaxAdapter _settings;
        private readonly Dictionary<string, UniTaskCompletionSource<string>> _loads = new(); // null = loaded, text = error
        private readonly Dictionary<string, Showing> _shows = new();
        private readonly Dictionary<string, UniTaskCompletionSource> _viewLoads = new();
        private readonly HashSet<string> _createdViews = new();
        private UniTaskCompletionSource<bool> _init;
        private bool _subscribed;

        public event Action<AdRevenue> RevenuePaid;

        public MaxProvider(MaxAdapter settings) => _settings = settings;

        public async UniTask InitializeAsync(ConsentState consent, CancellationToken ct)
        {
            Subscribe();
            SetConsent(consent); // must be known before the SDK starts
            if (_settings.TestDeviceIds.Count > 0) MaxSdk.SetTestDeviceAdvertisingIdentifiers(_settings.TestDeviceIds.ToArray());
            if (MaxSdk.IsInitialized()) return;

            _init = new UniTaskCompletionSource<bool>();
            MaxSdk.InitializeSdk();
            bool ok = await _init.Task.AttachExternalCancellation(ct);
            await UniTask.SwitchToMainThread();
            if (!ok) throw new InvalidOperationException("MAX did not initialize. Check the SDK key in AppLovin > Integration Manager.");
        }

        // Networks in the TCF list read the player's exact choices from the consent form; this flag is for all the others.
        public void SetConsent(ConsentState consent)
        {
            if (consent.GdprApplies) MaxSdk.SetHasUserConsent(consent.AdUserDataAllowed && consent.PersonalizedAdsAllowed);
        }

        public bool Supports(AdFormat format) => !string.IsNullOrEmpty(_settings.Units.Get(format));

        public bool IsReady(AdFormat format)
        {
            string unit = _settings.Units.Get(format);
            if (string.IsNullOrEmpty(unit) || !_requested.Contains(unit)) return false; // MAX logs a warning for unknown units
            return format switch
            {
                AdFormat.Interstitial => MaxSdk.IsInterstitialReady(unit),
                AdFormat.Rewarded => MaxSdk.IsRewardedAdReady(unit),
                AdFormat.AppOpen => MaxSdk.IsAppOpenAdReady(unit),
                _ => false
            };
        }

        private readonly HashSet<string> _requested = new();

        public async UniTask<bool> LoadAsync(AdFormat format, CancellationToken ct)
        {
            string unit = _settings.Units.Get(format);
            var done = new UniTaskCompletionSource<string>();
            _loads[unit] = done;
            _requested.Add(unit);
            switch (format)
            {
                case AdFormat.Interstitial: MaxSdk.LoadInterstitial(unit); break;
                case AdFormat.Rewarded: MaxSdk.LoadRewardedAd(unit); break;
                case AdFormat.AppOpen: MaxSdk.LoadAppOpenAd(unit); break;
                default: throw new ArgumentException($"{format} is not a full-screen ad.", nameof(format));
            }
            string error = await done.Task.AttachExternalCancellation(ct);
            await UniTask.SwitchToMainThread();
            if (error != null) throw new InvalidOperationException(error);
            return true;
        }

        public async UniTask<AdShowOutcome> ShowAsync(AdFormat format, string placement, CancellationToken ct)
        {
            string unit = _settings.Units.Get(format);
            if (!IsReady(format)) return new AdShowOutcome(false, false, "Not loaded.");
            var show = new Showing();
            _shows[unit] = show;
            switch (format)
            {
                case AdFormat.Interstitial: MaxSdk.ShowInterstitial(unit, placement); break;
                case AdFormat.Rewarded: MaxSdk.ShowRewardedAd(unit, placement); break;
                default: MaxSdk.ShowAppOpenAd(unit, placement); break;
            }

            string error = await show.Closed.Task;
            await UniTask.SwitchToMainThread();
            bool earned = false;
            if (error == null && format == AdFormat.Rewarded)
            {
                // The reward callback can come just after the close callback.
                var (inTime, _) = await UniTask.WhenAny(show.Reward.Task, UniTask.Delay(RewardGraceMilliseconds, DelayType.Realtime));
                earned = inTime;
                await UniTask.SwitchToMainThread();
            }
            _shows.Remove(unit);
            return new AdShowOutcome(error == null, earned, error);
        }

        // Created once and then shown or hidden: creating a view again would throw away its loaded ad.
        public async UniTask<bool> ShowViewAsync(AdFormat format, string placement, AdViewLayout layout, CancellationToken ct)
        {
            bool banner = format == AdFormat.Banner;
            if (!banner && format != AdFormat.MediumRectangle) throw new NotSupportedException($"MAX adapter: {format}.");
            string unit = _settings.Units.Get(format);
            MaxSdkBase.AdViewConfiguration configuration = ToConfiguration(format, layout, out bool atPoint, out Vector2 point);

            if (_createdViews.Contains(unit))
            {
                if (banner)
                {
                    if (atPoint) MaxSdk.UpdateBannerPosition(unit, point.x, point.y);
                    else MaxSdk.UpdateBannerPosition(unit, configuration.Position);
                }
                else if (atPoint) MaxSdk.UpdateMRecPosition(unit, point.x, point.y);
                else MaxSdk.UpdateMRecPosition(unit, configuration.Position);
            }
            else
            {
                _viewLoads[unit] = new UniTaskCompletionSource();
                if (banner)
                {
                    MaxSdk.CreateBanner(unit, configuration);
                    MaxSdk.SetBannerBackgroundColor(unit, _settings.BannerBackground);
                }
                else MaxSdk.CreateMRec(unit, configuration);
                _createdViews.Add(unit);
            }

            if (banner)
            {
                MaxSdk.SetBannerPlacement(unit, placement);
                MaxSdk.StartBannerAutoRefresh(unit);
                MaxSdk.ShowBanner(unit);
            }
            else
            {
                MaxSdk.SetMRecPlacement(unit, placement);
                MaxSdk.StartMRecAutoRefresh(unit);
                MaxSdk.ShowMRec(unit);
            }

            // MAX keeps retrying by itself after a failed load.
            await _viewLoads[unit].Task.AttachExternalCancellation(ct);
            await UniTask.SwitchToMainThread();
            return true;
        }

        public void HideView(AdFormat format)
        {
            string unit = _settings.Units.Get(format);
            if (string.IsNullOrEmpty(unit) || !_createdViews.Contains(unit)) return;
            if (format == AdFormat.Banner)
            {
                MaxSdk.HideBanner(unit);
                MaxSdk.StopBannerAutoRefresh(unit);
            }
            else
            {
                MaxSdk.HideMRec(unit);
                MaxSdk.StopMRecAutoRefresh(unit);
            }
        }

        public void SetViewVisible(AdFormat format, bool visible)
        {
            if (!visible) { HideView(format); return; }
            string unit = _settings.Units.Get(format);
            if (string.IsNullOrEmpty(unit) || !_createdViews.Contains(unit)) return;
            if (format == AdFormat.Banner)
            {
                MaxSdk.StartBannerAutoRefresh(unit);
                MaxSdk.ShowBanner(unit);
            }
            else
            {
                MaxSdk.StartMRecAutoRefresh(unit);
                MaxSdk.ShowMRec(unit);
            }
        }

        public float GetViewHeight(AdFormat format) =>
            (format == AdFormat.Banner ? MaxSdkUtils.GetAdaptiveBannerHeight() : 250f) * ScreenPixelsPerDp();

        // Games often render at a lower resolution than the display; the SDK works in display pixels.
        private static float ScreenPixelsPerDp()
        {
            float scale = MaxSdkUtils.GetScreenDensity();
            if (scale <= 0f) scale = 1f;
            if (Screen.width > 0 && Display.main.systemWidth > 0) scale *= Screen.width / (float)Display.main.systemWidth;
            return scale;
        }

        private static MaxSdkBase.AdViewConfiguration ToConfiguration(AdFormat format, AdViewLayout layout, out bool atPoint, out Vector2 point)
        {
            point = default;
            atPoint = layout.HasRect;
#if UNITY_EDITOR
            // The Editor version never loads an ad placed by coordinates; show it centered instead.
            if (atPoint) { atPoint = false; layout = AdViewLayout.At(AdViewPosition.Center); }
#endif
            if (atPoint)
            {
                point = ToDp(format, layout.PixelRect);
                return new MaxSdkBase.AdViewConfiguration(point.x, point.y);
            }
            return new MaxSdkBase.AdViewConfiguration(layout.Position switch
            {
                AdViewPosition.Top => MaxSdkBase.AdViewPosition.TopCenter,
                AdViewPosition.Bottom => MaxSdkBase.AdViewPosition.BottomCenter,
                AdViewPosition.TopLeft => MaxSdkBase.AdViewPosition.TopLeft,
                AdViewPosition.TopRight => MaxSdkBase.AdViewPosition.TopRight,
                AdViewPosition.BottomLeft => MaxSdkBase.AdViewPosition.BottomLeft,
                AdViewPosition.BottomRight => MaxSdkBase.AdViewPosition.BottomRight,
                AdViewPosition.Center => MaxSdkBase.AdViewPosition.Centered,
                _ => format == AdFormat.Banner ? MaxSdkBase.AdViewPosition.BottomCenter : MaxSdkBase.AdViewPosition.Centered
            });
        }

        // Unity pixels from the bottom left -> density-independent pixels from the top left of the safe area.
        private static Vector2 ToDp(AdFormat format, Rect pixels)
        {
            float scale = ScreenPixelsPerDp();
            Rect safe = Screen.safeArea;
            var at = new Vector2((pixels.xMin - safe.xMin) / scale, (safe.yMax - pixels.yMax) / scale);
            if (format == AdFormat.MediumRectangle) // fixed 300x250: keep it centered on the element
                at += new Vector2((pixels.width / scale - 300f) / 2f, (pixels.height / scale - 250f) / 2f);
            return at;
        }

        // ------------------------------------------------------------------------------------------------- events

        private void Subscribe()
        {
            if (_subscribed) return;
            _subscribed = true;
            MaxSdkCallbacks.OnSdkInitializedEvent += OnInitialized;

            MaxSdkCallbacks.Interstitial.OnAdLoadedEvent += OnLoaded;
            MaxSdkCallbacks.Interstitial.OnAdLoadFailedEvent += OnLoadFailed;
            MaxSdkCallbacks.Interstitial.OnAdHiddenEvent += OnHidden;
            MaxSdkCallbacks.Interstitial.OnAdDisplayFailedEvent += OnDisplayFailed;
            MaxSdkCallbacks.Interstitial.OnAdRevenuePaidEvent += OnInterstitialPaid;

            MaxSdkCallbacks.Rewarded.OnAdLoadedEvent += OnLoaded;
            MaxSdkCallbacks.Rewarded.OnAdLoadFailedEvent += OnLoadFailed;
            MaxSdkCallbacks.Rewarded.OnAdHiddenEvent += OnHidden;
            MaxSdkCallbacks.Rewarded.OnAdDisplayFailedEvent += OnDisplayFailed;
            MaxSdkCallbacks.Rewarded.OnAdReceivedRewardEvent += OnReward;
            MaxSdkCallbacks.Rewarded.OnAdRevenuePaidEvent += OnRewardedPaid;

            MaxSdkCallbacks.AppOpen.OnAdLoadedEvent += OnLoaded;
            MaxSdkCallbacks.AppOpen.OnAdLoadFailedEvent += OnLoadFailed;
            MaxSdkCallbacks.AppOpen.OnAdHiddenEvent += OnHidden;
            MaxSdkCallbacks.AppOpen.OnAdDisplayFailedEvent += OnDisplayFailed;
            MaxSdkCallbacks.AppOpen.OnAdRevenuePaidEvent += OnAppOpenPaid;

            MaxSdkCallbacks.Banner.OnAdLoadedEvent += OnViewLoaded;
            MaxSdkCallbacks.Banner.OnAdRevenuePaidEvent += OnBannerPaid;
            MaxSdkCallbacks.MRec.OnAdLoadedEvent += OnViewLoaded;
            MaxSdkCallbacks.MRec.OnAdRevenuePaidEvent += OnMRecPaid;
        }

        public void Dispose()
        {
            if (!_subscribed) return;
            _subscribed = false;
            MaxSdkCallbacks.OnSdkInitializedEvent -= OnInitialized;

            MaxSdkCallbacks.Interstitial.OnAdLoadedEvent -= OnLoaded;
            MaxSdkCallbacks.Interstitial.OnAdLoadFailedEvent -= OnLoadFailed;
            MaxSdkCallbacks.Interstitial.OnAdHiddenEvent -= OnHidden;
            MaxSdkCallbacks.Interstitial.OnAdDisplayFailedEvent -= OnDisplayFailed;
            MaxSdkCallbacks.Interstitial.OnAdRevenuePaidEvent -= OnInterstitialPaid;

            MaxSdkCallbacks.Rewarded.OnAdLoadedEvent -= OnLoaded;
            MaxSdkCallbacks.Rewarded.OnAdLoadFailedEvent -= OnLoadFailed;
            MaxSdkCallbacks.Rewarded.OnAdHiddenEvent -= OnHidden;
            MaxSdkCallbacks.Rewarded.OnAdDisplayFailedEvent -= OnDisplayFailed;
            MaxSdkCallbacks.Rewarded.OnAdReceivedRewardEvent -= OnReward;
            MaxSdkCallbacks.Rewarded.OnAdRevenuePaidEvent -= OnRewardedPaid;

            MaxSdkCallbacks.AppOpen.OnAdLoadedEvent -= OnLoaded;
            MaxSdkCallbacks.AppOpen.OnAdLoadFailedEvent -= OnLoadFailed;
            MaxSdkCallbacks.AppOpen.OnAdHiddenEvent -= OnHidden;
            MaxSdkCallbacks.AppOpen.OnAdDisplayFailedEvent -= OnDisplayFailed;
            MaxSdkCallbacks.AppOpen.OnAdRevenuePaidEvent -= OnAppOpenPaid;

            MaxSdkCallbacks.Banner.OnAdLoadedEvent -= OnViewLoaded;
            MaxSdkCallbacks.Banner.OnAdRevenuePaidEvent -= OnBannerPaid;
            MaxSdkCallbacks.MRec.OnAdLoadedEvent -= OnViewLoaded;
            MaxSdkCallbacks.MRec.OnAdRevenuePaidEvent -= OnMRecPaid;

            foreach (string unit in _createdViews)
            {
                if (unit == _settings.Units.Get(AdFormat.Banner)) MaxSdk.DestroyBanner(unit);
                else MaxSdk.DestroyMRec(unit);
            }
            _createdViews.Clear();
        }

        // Before this event nothing is known, so only an explicit "false" counts as a failure.
        private void OnInitialized(MaxSdkBase.SdkConfiguration configuration) =>
            _init?.TrySetResult(Application.isEditor || configuration == null || configuration.IsSuccessfullyInitialized);

        private void OnLoaded(string unit, MaxSdkBase.AdInfo info)
        {
            if (_loads.TryGetValue(unit, out var load)) load.TrySetResult(null);
        }

        private void OnLoadFailed(string unit, MaxSdkBase.ErrorInfo error)
        {
            if (_loads.TryGetValue(unit, out var load)) load.TrySetResult(error?.Message ?? "Unknown error.");
        }

        private void OnHidden(string unit, MaxSdkBase.AdInfo info)
        {
            if (_shows.TryGetValue(unit, out Showing show)) show.Closed.TrySetResult(null);
        }

        private void OnDisplayFailed(string unit, MaxSdkBase.ErrorInfo error, MaxSdkBase.AdInfo info)
        {
            if (_shows.TryGetValue(unit, out Showing show)) show.Closed.TrySetResult(error?.Message ?? "Unknown error.");
        }

        private void OnReward(string unit, MaxSdkBase.Reward reward, MaxSdkBase.AdInfo info)
        {
            if (_shows.TryGetValue(unit, out Showing show)) show.Reward.TrySetResult(true);
        }

        private void OnViewLoaded(string unit, MaxSdkBase.AdInfo info)
        {
            if (_viewLoads.TryGetValue(unit, out var load)) load.TrySetResult();
        }

        private void OnInterstitialPaid(string unit, MaxSdkBase.AdInfo info) => Paid(AdFormat.Interstitial, unit, info);
        private void OnRewardedPaid(string unit, MaxSdkBase.AdInfo info) => Paid(AdFormat.Rewarded, unit, info);
        private void OnAppOpenPaid(string unit, MaxSdkBase.AdInfo info) => Paid(AdFormat.AppOpen, unit, info);
        private void OnBannerPaid(string unit, MaxSdkBase.AdInfo info) => Paid(AdFormat.Banner, unit, info);
        private void OnMRecPaid(string unit, MaxSdkBase.AdInfo info) => Paid(AdFormat.MediumRectangle, unit, info);

        // MAX always reports USD, and a negative value when the revenue is not known.
        private void Paid(AdFormat format, string unit, MaxSdkBase.AdInfo info)
        {
            if (info != null && info.Revenue >= 0) RevenuePaid?.Invoke(new AdRevenue(format, info.Placement, info.Revenue, "USD", info.NetworkName, unit));
        }
    }
}
