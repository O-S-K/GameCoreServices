using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using GoogleMobileAds.Api;
using UnityEngine;

namespace GameCore.Services.Google
{
    /// <summary>SDK callbacks arrive on a background thread: they only complete tasks here, Unity work happens after the switch back.</summary>
    internal sealed class AdMobProvider : IAdsProvider, IAdViewControl, IDisposable
    {
        /// <summary>One loaded full-screen ad, the same for interstitial, rewarded and app open.</summary>
        private sealed class FullScreenAd
        {
            public Func<bool> CanShow;
            public Action Show;
            public Action Destroy;
            public double ExpiresAt;
            /// <summary>Null = closed normally, text = the ad could not be opened.</summary>
            public readonly UniTaskCompletionSource<string> Closed = new();
            public readonly UniTaskCompletionSource<bool> Reward = new();

            public void OnClosed() => Closed.TrySetResult(null);
            public void OnFailed(AdError error) => Closed.TrySetResult(error?.GetMessage() ?? "Unknown error.");
        }

        // Google serves an ad for one hour after loading (app open: four hours); showing it later earns nothing.
        private const double MaxAgeSeconds = 55 * 60;
        private const double AppOpenMaxAgeSeconds = 235 * 60;
        private const int RewardGraceMilliseconds = 500;

        private readonly AdMobAdapter _settings;
        private readonly Dictionary<AdFormat, FullScreenAd> _ready = new();
        private readonly Dictionary<AdFormat, Action> _views = new(); // visible format -> how to remove it
        private readonly Dictionary<AdFormat, (Action<bool> SetVisible, Func<float> Height)> _controls = new();

        public event Action<AdRevenue> RevenuePaid;

        public AdMobProvider(AdMobAdapter settings) => _settings = settings;

        public async UniTask InitializeAsync(ConsentState consent, CancellationToken ct)
        {
            MobileAds.SetRequestConfiguration(new RequestConfiguration { TestDeviceIds = new List<string>(_settings.TestDeviceIds) });
            var done = new UniTaskCompletionSource<bool>();
            MobileAds.Initialize(status => done.TrySetResult(status != null));
            bool ok = await done.Task.AttachExternalCancellation(ct);
            await UniTask.SwitchToMainThread();
            if (!ok) throw new InvalidOperationException("AdMob did not initialize.");
        }

        // AdMob reads the player's choices from the values saved by the consent form.
        public void SetConsent(ConsentState consent) { }

        public bool Supports(AdFormat format) => !string.IsNullOrEmpty(_settings.Units.Get(format));

        public bool IsReady(AdFormat format) =>
            _ready.TryGetValue(format, out FullScreenAd ad) && Time.realtimeSinceStartupAsDouble < ad.ExpiresAt && ad.CanShow();

        // ----------------------------------------------------------------------------------------- full-screen ads

        public async UniTask<bool> LoadAsync(AdFormat format, CancellationToken ct)
        {
            if (_ready.Remove(format, out FullScreenAd old)) old.Destroy();
            FullScreenAd ad = null;
            List<string> units = _settings.UnitsToTry(format);
            for (int i = 0; ad == null; i++)
            {
                try
                {
                    ad = format switch
                    {
                        AdFormat.Interstitial => await LoadInterstitialAsync(units[i]),
                        AdFormat.Rewarded => await LoadRewardedAsync(units[i]),
                        AdFormat.AppOpen => await LoadAppOpenAsync(units[i]),
                        _ => throw new ArgumentException($"{format} is not a full-screen ad.", nameof(format))
                    };
                }
                catch (InvalidOperationException) when (i < units.Count - 1 && !ct.IsCancellationRequested) { } // nobody paid this floor
            }
            if (ct.IsCancellationRequested) { ad.Destroy(); return false; }
            ad.ExpiresAt = Time.realtimeSinceStartupAsDouble + (format == AdFormat.AppOpen ? AppOpenMaxAgeSeconds : MaxAgeSeconds);
            _ready[format] = ad;
            return true;
        }

        private async UniTask<FullScreenAd> LoadInterstitialAsync(string unit)
        {
            InterstitialAd ad = await RequestAsync<InterstitialAd>(done => InterstitialAd.Load(unit, new AdRequest(), (a, e) => done(a, e)));
            var slot = new FullScreenAd { CanShow = ad.CanShowAd, Show = ad.Show, Destroy = ad.Destroy };
            string network = NetworkOf(ad.GetResponseInfo());
            ad.OnAdPaid += value => Paid(AdFormat.Interstitial, value, network, unit);
            ad.OnAdFullScreenContentClosed += slot.OnClosed;
            ad.OnAdFullScreenContentFailed += slot.OnFailed;
            return slot;
        }

        private async UniTask<FullScreenAd> LoadRewardedAsync(string unit)
        {
            RewardedAd ad = await RequestAsync<RewardedAd>(done => RewardedAd.Load(unit, new AdRequest(), (a, e) => done(a, e)));
            var slot = new FullScreenAd { CanShow = ad.CanShowAd, Destroy = ad.Destroy };
            slot.Show = () => ad.Show(_ => slot.Reward.TrySetResult(true));
            string network = NetworkOf(ad.GetResponseInfo());
            ad.OnAdPaid += value => Paid(AdFormat.Rewarded, value, network, unit);
            ad.OnAdFullScreenContentClosed += slot.OnClosed;
            ad.OnAdFullScreenContentFailed += slot.OnFailed;
            return slot;
        }

        private async UniTask<FullScreenAd> LoadAppOpenAsync(string unit)
        {
            AppOpenAd ad = await RequestAsync<AppOpenAd>(done => AppOpenAd.Load(unit, new AdRequest(), (a, e) => done(a, e)));
            var slot = new FullScreenAd { CanShow = ad.CanShowAd, Show = ad.Show, Destroy = ad.Destroy };
            string network = NetworkOf(ad.GetResponseInfo());
            ad.OnAdPaid += value => Paid(AdFormat.AppOpen, value, network, unit);
            ad.OnAdFullScreenContentClosed += slot.OnClosed;
            ad.OnAdFullScreenContentFailed += slot.OnFailed;
            return slot;
        }

        public async UniTask<AdShowOutcome> ShowAsync(AdFormat format, string placement, CancellationToken ct)
        {
            if (!_ready.Remove(format, out FullScreenAd ad)) return new AdShowOutcome(false, false, "Not loaded.");
            ad.Show();
            string error = await ad.Closed.Task;
            await UniTask.SwitchToMainThread();

            bool earned = false;
            if (error == null && format == AdFormat.Rewarded)
            {
                // The reward callback can come just after the close callback.
                var (inTime, _) = await UniTask.WhenAny(ad.Reward.Task, UniTask.Delay(RewardGraceMilliseconds, DelayType.Realtime));
                earned = inTime;
                await UniTask.SwitchToMainThread();
            }
            ad.Destroy();
            return new AdShowOutcome(error == null, earned, error);
        }

        // ------------------------------------------------------------------------- banner, rectangle and native ads

        public UniTask<bool> ShowViewAsync(AdFormat format, string placement, AdViewLayout layout, CancellationToken ct) =>
            format == AdFormat.Native ? ShowNativeAsync(layout, ct) : ShowBannerAsync(format, layout, ct);

        private async UniTask<bool> ShowBannerAsync(AdFormat format, AdViewLayout layout, CancellationToken ct)
        {
            HideView(format);
            string unit = _settings.Units.Get(format);
            AdSize size = format == AdFormat.MediumRectangle
                ? AdSize.MediumRectangle
                : AdSize.GetCurrentOrientationAnchoredAdaptiveBannerAdSizeWithWidth(AdSize.FullWidth);

            BannerView banner;
            if (layout.HasRect)
            {
                RectInt dp = ToDp(layout.PixelRect);
                if (format == AdFormat.MediumRectangle) // fixed size: keep it centered on the element
                    dp.position += new Vector2Int((dp.width - size.Width) / 2, (dp.height - size.Height) / 2);
                banner = new BannerView(unit, size, dp.x, dp.y);
            }
            else banner = new BannerView(unit, size, ToPosition(layout.Position, format));

            var loaded = new UniTaskCompletionSource<string>();
            banner.OnBannerAdLoaded += () => loaded.TrySetResult(null);
            banner.OnBannerAdLoadFailed += error => loaded.TrySetResult(error?.GetMessage() ?? "Unknown error.");
            banner.OnAdPaid += value => Paid(format, value, "", unit);
            _views[format] = banner.Destroy;
            _controls[format] = (visible => { if (visible) banner.Show(); else banner.Hide(); }, banner.GetHeightInPixels);
            var request = new AdRequest();
            AdPosition at = ToPosition(layout.Position, format);
            if (_settings.CollapsibleBanner && format == AdFormat.Banner && !layout.HasRect && (at == AdPosition.Top || at == AdPosition.Bottom))
                request.Extras["collapsible"] = at == AdPosition.Top ? "top" : "bottom";
            banner.LoadAd(request);

            string failure = await loaded.Task.AttachExternalCancellation(ct); // HideView removes it when cancelled
            await UniTask.SwitchToMainThread();
            if (failure == null) return true;
            if (!ct.IsCancellationRequested) HideView(format);
            throw new InvalidOperationException(failure);
        }

#if UNITY_EDITOR
        // In the Editor the plugin never answers a native ad request, so show where it would be.
        private UniTask<bool> ShowNativeAsync(AdViewLayout layout, CancellationToken ct)
        {
            HideView(AdFormat.Native);
            NativeAdPreview preview = NativeAdPreview.Create(_settings.NativeStyle, layout);
            _views[AdFormat.Native] = () => { if (preview != null) UnityEngine.Object.Destroy(preview.gameObject); };
            _controls[AdFormat.Native] = (visible => { if (preview != null) preview.gameObject.SetActive(visible); }, () => layout.HasRect ? layout.PixelRect.height : 0f);
            return UniTask.FromResult(true);
        }
#else
        private async UniTask<bool> ShowNativeAsync(AdViewLayout layout, CancellationToken ct)
        {
            string unit = _settings.Units.Get(AdFormat.Native);
            var options = new NativeAdOptions { AdChoicesPlacement = AdChoicesPlacement.TopRightCorner, MediaAspectRatio = MediaAspectRatio.Any };
            // The visible ad stays until the next one is ready.
            NativeOverlayAd ad = await RequestAsync<NativeOverlayAd>(done => NativeOverlayAd.Load(unit, new AdRequest(), options, (a, e) => done(a, e)));
            if (ct.IsCancellationRequested) { ad.Destroy(); return false; }

            string network = NetworkOf(ad.GetResponseInfo());
            ad.OnAdPaid += value => Paid(AdFormat.Native, value, network, unit);
            HideView(AdFormat.Native);

            AdMobNativeStyle look = _settings.NativeStyle;
            var style = new NativeTemplateStyle
            {
                TemplateId = look.Large ? NativeTemplateId.Medium : NativeTemplateId.Small,
                MainBackgroundColor = look.Background,
                PrimaryText = new NativeTemplateTextStyle { TextColor = look.Text, BackgroundColor = look.Background, Style = NativeTemplateFontStyle.Bold, FontSize = 16 },
                SecondaryText = new NativeTemplateTextStyle { TextColor = look.Text, BackgroundColor = look.Background, FontSize = 13 },
                TertiaryText = new NativeTemplateTextStyle { TextColor = look.Text, BackgroundColor = look.Background, FontSize = 13 },
                CallToActionText = new NativeTemplateTextStyle { TextColor = look.ButtonText, BackgroundColor = look.Button, Style = NativeTemplateFontStyle.Bold, FontSize = 15 }
            };
            if (layout.HasRect)
            {
                RectInt dp = ToDp(layout.PixelRect);
                ad.RenderTemplate(style, new AdSize(dp.width, dp.height), dp.x, dp.y);
            }
            else ad.RenderTemplate(style, ToPosition(layout.Position, AdFormat.Native));
            ad.Show();
            _views[AdFormat.Native] = ad.Destroy;
            _controls[AdFormat.Native] = (visible => { if (visible) ad.Show(); else ad.Hide(); }, ad.GetTemplateHeightInPixels);
            return true;
        }
#endif

        public void HideView(AdFormat format)
        {
            _controls.Remove(format);
            if (_views.Remove(format, out Action destroy)) destroy();
        }

        public void SetViewVisible(AdFormat format, bool visible)
        {
            if (_controls.TryGetValue(format, out var control)) control.SetVisible(visible);
        }

        // The SDK answers in display pixels; a game may render at a lower resolution.
        public float GetViewHeight(AdFormat format)
        {
            if (!_controls.TryGetValue(format, out var control)) return 0f;
#if UNITY_EDITOR
            return control.Height();
#else
            return control.Height() * (Display.main.systemHeight > 0 ? Screen.height / (float)Display.main.systemHeight : 1f);
#endif
        }

        private AdPosition ToPosition(AdViewPosition position, AdFormat format) => position switch
        {
            AdViewPosition.Top => AdPosition.Top,
            AdViewPosition.Bottom => AdPosition.Bottom,
            AdViewPosition.TopLeft => AdPosition.TopLeft,
            AdViewPosition.TopRight => AdPosition.TopRight,
            AdViewPosition.BottomLeft => AdPosition.BottomLeft,
            AdViewPosition.BottomRight => AdPosition.BottomRight,
            AdViewPosition.Center => AdPosition.Center,
            _ => format == AdFormat.Banner ? _settings.BannerPosition : AdPosition.Center
        };

        // Unity pixels from the bottom left -> density-independent pixels from the top left.
        private static RectInt ToDp(Rect pixels)
        {
            float scale = MobileAds.Utils.GetDeviceScale();
            if (scale <= 0f) scale = 1f;
#if !UNITY_EDITOR
            // Games often render at a lower resolution than the display; the SDK works in display pixels.
            if (Screen.width > 0 && Display.main.systemWidth > 0) scale *= Screen.width / (float)Display.main.systemWidth;
#endif
            return new RectInt(Mathf.RoundToInt(pixels.xMin / scale), Mathf.RoundToInt((Screen.height - pixels.yMax) / scale),
                Mathf.RoundToInt(pixels.width / scale), Mathf.RoundToInt(pixels.height / scale));
        }

        // ------------------------------------------------------------------------------------------------- helpers

        private static async UniTask<T> RequestAsync<T>(Action<Action<T, LoadAdError>> load) where T : class
        {
            var done = new UniTaskCompletionSource<(T Ad, LoadAdError Error)>();
            load((ad, error) => done.TrySetResult((ad, error)));
            var (loaded, failure) = await done.Task;
            await UniTask.SwitchToMainThread();
            if (failure != null || loaded == null) throw new InvalidOperationException(failure?.GetMessage() ?? "Empty response.");
            return loaded;
        }

        private void Paid(AdFormat format, AdValue value, string network, string unit)
        {
            if (value != null) RevenuePaid?.Invoke(new AdRevenue(format, null, value.Value / 1_000_000d, value.CurrencyCode, network, unit));
        }

        private static string NetworkOf(ResponseInfo info) => info?.GetLoadedAdapterResponseInfo()?.AdSourceName ?? "";

        public void Dispose()
        {
            foreach (FullScreenAd ad in _ready.Values) ad.Destroy();
            _ready.Clear();
            foreach (Action destroy in _views.Values) destroy();
            _views.Clear();
        }
    }
}
