using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using UnityEngine;

namespace GameCore.Services
{
    public enum AdFormat : byte
    {
        Interstitial = 0,
        Rewarded = 1,
        Banner = 2,
        /// <summary>Full-screen ad for app start and for coming back to the game.</summary>
        AppOpen = 3,
        /// <summary>300x250 rectangle (MREC) for pause or result screens.</summary>
        MediumRectangle = 4,
        /// <summary>Ad drawn in the game's own style.</summary>
        Native = 5
    }

    public static class AdFormats
    {
        internal const int Count = 6;

        /// <summary>Full-screen ads pause the game; the others stay on screen until they are hidden.</summary>
        public static bool IsFullScreen(this AdFormat format) =>
            format == AdFormat.Interstitial || format == AdFormat.Rewarded || format == AdFormat.AppOpen;
    }

    public enum AdViewPosition : byte { Default, Top, Bottom, TopLeft, TopRight, BottomLeft, BottomRight, Center }

    /// <summary>Where a banner, rectangle or native ad goes. SDKs draw these above all Unity UI, so hide them while a popup is open.</summary>
    public readonly struct AdViewLayout
    {
        public readonly AdViewPosition Position;
        /// <summary>Screen pixels, origin at the bottom left. Empty when <see cref="Position"/> is used.</summary>
        public readonly Rect PixelRect;
        public bool HasRect => PixelRect.width > 0f && PixelRect.height > 0f;

        private AdViewLayout(AdViewPosition position, Rect pixelRect) { Position = position; PixelRect = pixelRect; }

        public static AdViewLayout At(AdViewPosition position) => new(position, default);
        public static AdViewLayout At(Rect pixelRect) => new(AdViewPosition.Default, pixelRect);

        /// <summary>Covers a UI element. Call it after layout was calculated, and show the ad again if the element moves.</summary>
        public static AdViewLayout Over(RectTransform target)
        {
            var corners = new Vector3[4];
            target.GetWorldCorners(corners);
            Canvas canvas = target.GetComponentInParent<Canvas>();
            if (canvas != null) canvas = canvas.rootCanvas;
            Camera camera = canvas == null || canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;
            Vector2 min = RectTransformUtility.WorldToScreenPoint(camera, corners[0]);
            Vector2 max = RectTransformUtility.WorldToScreenPoint(camera, corners[2]);
            return At(Rect.MinMaxRect(min.x, min.y, max.x, max.y));
        }
    }

    public enum AdBlockReason : byte
    {
        None = 0,
        /// <summary>Ads have not started: no consent, no provider, or still initializing.</summary>
        NotInitialized,
        /// <summary>The player bought "No Ads". Rewarded ads still work.</summary>
        NoAdsPurchased,
        AnotherAdShowing,
        /// <summary>Too soon after the last full-screen ad, or inside this placement's own cooldown.</summary>
        Cooldown,
        LevelTooLow,
        /// <summary>The level rule wants more finished levels since the last interstitial.</summary>
        MoreLevelsFirst,
        SessionLimit,
        /// <summary>Switched off in settings or by remote config.</summary>
        Disabled,
        /// <summary>Nothing is loaded yet.</summary>
        NotLoaded,
        /// <summary>This format is switched off on phones with little memory.</summary>
        WeakDevice
    }

    public enum AdResultStatus : byte
    {
        /// <summary>Shown and closed. Check <see cref="AdResult.Rewarded"/> before giving a reward.</summary>
        Shown,
        Blocked,
        Failed
    }

    public readonly struct AdResult
    {
        public readonly AdResultStatus Status;
        /// <summary>True only when a rewarded ad was watched to the end.</summary>
        public readonly bool Rewarded;
        public readonly AdBlockReason BlockReason;
        public readonly string Error;

        private AdResult(AdResultStatus status, bool rewarded, AdBlockReason reason, string error)
        {
            Status = status;
            Rewarded = rewarded;
            BlockReason = reason;
            Error = error;
        }

        public static AdResult Shown(bool rewarded) => new(AdResultStatus.Shown, rewarded, AdBlockReason.None, null);
        public static AdResult Blocked(AdBlockReason reason) => new(AdResultStatus.Blocked, false, reason, null);
        public static AdResult Failed(string error) => new(AdResultStatus.Failed, false, AdBlockReason.None, error);
    }

    /// <summary>What the SDK reports after a full-screen ad.</summary>
    public readonly struct AdShowOutcome
    {
        public readonly bool WasShown;
        public readonly bool Rewarded;
        public readonly string Error;

        public AdShowOutcome(bool wasShown, bool rewarded, string error = null)
        {
            WasShown = wasShown;
            Rewarded = rewarded;
            Error = error;
        }
    }

    /// <summary>Adapter for an ads SDK or mediation (AppLovin MAX, AdMob, LevelPlay).</summary>
    public interface IAdsProvider
    {
        UniTask InitializeAsync(ConsentState consent, CancellationToken ct);
        void SetConsent(ConsentState consent);
        /// <summary>False when the SDK or the configuration has nothing for this format, e.g. the ad unit id is empty.</summary>
        bool Supports(AdFormat format);
        bool IsReady(AdFormat format);

        /// <summary>One load attempt for a full-screen format. Retrying is done by the service.</summary>
        UniTask<bool> LoadAsync(AdFormat format, CancellationToken ct);

        /// <summary>
        /// Completes when the ad is CLOSED or failed to open. SDKs may send the reward callback after the close callback:
        /// the adapter must wait for it briefly, so a player who watched the ad is never refused the reward.
        /// </summary>
        UniTask<AdShowOutcome> ShowAsync(AdFormat format, string placement, CancellationToken ct);

        /// <summary>
        /// Loads and shows a banner, rectangle or native ad; true once it is visible. When called again while visible, replaces
        /// the ad with a fresh one. Must leave nothing on screen when the token is cancelled.
        /// </summary>
        UniTask<bool> ShowViewAsync(AdFormat format, string placement, AdViewLayout layout, CancellationToken ct);
        void HideView(AdFormat format);

        /// <summary>Impression-level revenue. May be raised on any thread.</summary>
        event Action<AdRevenue> RevenuePaid;
    }

    public interface IAdsService
    {
        bool IsInitialized { get; }
        bool IsShowing { get; }
        /// <summary>Removes interstitials and banners, keeps rewarded ads.</summary>
        bool NoAds { get; set; }
        /// <summary>The player's current level, compared with the interstitial start level.</summary>
        int PlayerLevel { get; set; }
        event Action PlayerLevelChanged;
        /// <summary>Set it while the game opens a share sheet, a browser or another app, so no ad greets the player on return.</summary>
        bool HoldAppOpenOnResume { get; set; }
        /// <summary>Call it each time a level ends, before asking for an interstitial. Used by the level rules.</summary>
        void LevelFinished();

        event Action<AdFormat> Loaded;
        event Action<AdFormat, string, AdResult> Closed;
        /// <summary>Every paid impression, with the placement filled in. Main thread.</summary>
        event Action<AdRevenue> RevenuePaid;

        UniTask InitializeAsync(ConsentState consent, CancellationToken ct = default);
        void SetConsent(ConsentState consent);

        /// <summary>Use it to enable or hide the "watch ad" button.</summary>
        AdBlockReason GetBlockReason(AdFormat format, string placement);
        bool CanShow(AdFormat format, string placement);

        UniTask<AdResult> ShowInterstitialAsync(string placement, CancellationToken ct = default);
        UniTask<AdResult> ShowRewardedAsync(string placement, CancellationToken ct = default);
        UniTask<AdResult> ShowAppOpenAsync(string placement, CancellationToken ct = default);

        /// <summary>For the loading screen: waits until the ad can be shown. False when the time is over or a rule blocks it.</summary>
        UniTask<bool> WaitUntilReadyAsync(AdFormat format, string placement, float timeoutSeconds, CancellationToken ct = default);

        /// <summary>
        /// Shows a Banner, MediumRectangle or Native ad and keeps trying until it loads or <see cref="HideView"/> is called.
        /// False when a rule blocks it.
        /// </summary>
        bool ShowView(AdFormat format, string placement, AdViewLayout layout = default);
        /// <summary>The ad asked for with <see cref="ShowView"/> has loaded and is on the screen.</summary>
        bool IsViewVisible(AdFormat format);
        /// <summary>Height in screen pixels, 0 while nothing is visible.</summary>
        float GetViewHeight(AdFormat format);
        void HideView(AdFormat format);
        /// <summary>
        /// Hides banners, rectangles and native ads until the result is disposed, without throwing the loaded ads away. For
        /// popups: the SDK draws those ads above all Unity UI. Several popups may overlap.
        /// </summary>
        IDisposable HideViewsWhile();
    }

    /// <summary>Optional, for an <see cref="IAdsProvider"/> that can hide a loaded view and tell its size.</summary>
    public interface IAdViewControl
    {
        void SetViewVisible(AdFormat format, bool visible);
        /// <summary>Screen pixels, 0 when unknown.</summary>
        float GetViewHeight(AdFormat format);
    }

    public static class AdsShortcuts
    {
        public static bool ShowBanner(this IAdsService ads, string placement) => ads.ShowView(AdFormat.Banner, placement);
        public static void HideBanner(this IAdsService ads) => ads.HideView(AdFormat.Banner);
    }

    /// <summary>Stops the game while a full-screen ad is open.</summary>
    public interface IAdPauseHandler
    {
        void Pause();
        void Resume();
    }

    [Serializable]
    public sealed class AdPlacement
    {
        [Tooltip("The id used in code and analytics, e.g. revive_player.")]
        public string Id;
        public AdFormat Format = AdFormat.Rewarded;
        [Tooltip("Remote config: ad_<id>_enabled")]
        public bool Enabled = true;
        [Min(0)] public float CooldownSeconds;
        [Tooltip("0 = no limit.")]
        [Min(0)] public int MaxPerSession;
    }

    /// <summary>Phones with little memory are closed by the system when several ads are loaded next to the game.</summary>
    [Serializable]
    public sealed class WeakDeviceConfig
    {
        [Tooltip("Phones that report this much memory or less. A 2 GB phone reports about 1900, a 3 GB phone about 2800. 0 = off. Remote config: ad_weak_device_ram")]
        [Min(0)] public int MaxRamMegabytes = 2200;
        [Tooltip("Load one full-screen ad after the other instead of all at once.")]
        public bool LoadOneByOne = true;
        [Tooltip("Never loaded or shown on these phones, e.g. Native and MediumRectangle. This costs ad revenue, so compare crashes first.")]
        public List<AdFormat> FormatsOff = new();
    }

    [Serializable]
    public sealed class AdsConfig
    {
        [Tooltip("Remote config: ads_enabled")]
        public bool Enabled = true;
        [Tooltip("Minimum seconds between an interstitial and the previous full-screen ad, rewarded ads included. Remote config: interstitial_interval")]
        [Min(0)] public float InterstitialIntervalSeconds = 45f;
        [Tooltip("Remote config: interstitial_start_level")]
        [Min(0)] public int InterstitialStartLevel = 3;
        [Tooltip("No interstitial during the first seconds of a session. Remote config: interstitial_first_delay")]
        [Min(0)] public float FirstInterstitialDelaySeconds = 30f;
        [Tooltip("Different intervals as the player advances. Empty = the interval above for everyone. Remote config: ad_schedule, e.g. 3:90:2;10:60:1")]
        public List<AdLevelRule> LevelRules = new();
        [Tooltip("When no rewarded ad is loaded, show an interstitial and give the reward. CAREFUL: AdMob and other networks allow rewards only for rewarded ads, and can suspend the account. Check your network's policy first.")]
        public bool RewardWithInterstitial;
        [Tooltip("Show an app open ad when the player comes back to the game. Remote config: app_open_on_resume")]
        public bool AppOpenOnResume;
        [Tooltip("Only after being away at least this long.")]
        [Min(0)] public float AppOpenMinAwaySeconds = 10f;
        [Tooltip("Minimum seconds between an app open ad and the previous full-screen ad. Remote config: app_open_interval")]
        [Min(0)] public float AppOpenIntervalSeconds = 60f;
        [Tooltip("A visible native ad is replaced after this time. 0 = never.")]
        [Min(0)] public float NativeRefreshSeconds = 60f;
        [Tooltip("Also send ad_loaded, ad_load_failed, ad_not_ready, ad_closed and ad_view to analytics, to see where ad revenue is lost. Remote config: ad_events_detail")]
        public bool DetailedEvents = true;
        [Tooltip("The first one is asked for first. Formats that are not listed follow.")]
        public List<AdFormat> PreloadOrder = new() { AdFormat.Interstitial, AdFormat.Rewarded, AdFormat.AppOpen };
        public WeakDeviceConfig WeakDevice = new();
        [Min(0.5f)] public float RetryInitialSeconds = 2f;
        [Min(1)] public float RetryMaxSeconds = 64f;
        public List<AdPlacement> Placements = new();

        public AdPlacement Find(string id)
        {
            for (int i = 0; i < Placements.Count; i++)
                if (Placements[i] != null && Placements[i].Id == id) return Placements[i];
            return null;
        }
    }
}
