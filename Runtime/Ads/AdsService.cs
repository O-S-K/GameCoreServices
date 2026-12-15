using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Kernel;

namespace GameCore.Services
{
    /// <summary>
    /// Placement rules, frequency caps, automatic reloading and pausing on top of an <see cref="IAdsProvider"/>.
    /// </summary>
    public sealed class AdsService : IAdsService, IDisposable
    {
        private sealed class View { public string Placement; public AdViewLayout Layout; public CancellationTokenSource Cts; public bool Visible; }
        private sealed class PlacementUse { public double LastShown; public int Count; }

        private readonly IAdsProvider _provider;
        private readonly IAdViewControl _control;
        private readonly int _memory;
        private readonly AdsConfig _config;
        private int _viewsHidden;
        private int _loadsRunning;
        private readonly IServicesClock _clock;
        private readonly IAdPauseHandler _pause;
        private readonly IRemoteConfigService _remote;
        private readonly IAnalyticsService _analytics;
        private readonly ILogService _log;
        private readonly CancellationTokenSource _lifetime = new();

        private readonly Dictionary<string, PlacementUse> _use = new(StringComparer.Ordinal);
        private readonly HashSet<string> _unknown = new(StringComparer.Ordinal);
        private readonly bool[] _loading = new bool[AdFormats.Count];
        private const float LoadLimitSeconds = 90f;
        private readonly View[] _views = new View[AdFormats.Count];
        private readonly double _sessionStart;
        private double _lastFullScreen = double.NegativeInfinity;
        private string _currentPlacement = "";
        private bool _initializing;
        private bool _consented;
        private bool _noAds;
        private int _levelsSinceInterstitial;
        private string _scheduleText;
        private readonly List<AdLevelRule> _remoteRules = new();

        public bool IsInitialized { get; private set; }
        public bool IsShowing { get; private set; }
        public int PlayerLevel
        {
            get => _playerLevel;
            set
            {
                if (_playerLevel == value) return;
                _playerLevel = value;
                _analytics?.SetCommonParameter(new AnalyticsParam("player_level", value));
                PlayerLevelChanged?.Invoke();
            }
        }
        public event Action PlayerLevelChanged;
        private int _playerLevel;
        public bool HoldAppOpenOnResume { get; set; }

        public event Action<AdFormat> Loaded;
        public event Action<AdFormat, string, AdResult> Closed;
        public event Action<AdRevenue> RevenuePaid;

        public AdsService(IAdsProvider provider, AdsConfig config, IServicesClock clock, IAdPauseHandler pause = null,
            IRemoteConfigService remote = null, IAnalyticsService analytics = null, ILogService log = null, int memoryMegabytes = 0)
        {
            _provider = provider;
            _control = provider as IAdViewControl;
            _memory = memoryMegabytes;
            _config = config ?? new AdsConfig();
            _clock = clock ?? throw new ArgumentNullException(nameof(clock));
            _pause = pause;
            _remote = remote;
            _analytics = analytics;
            _log = log;
            _sessionStart = clock.Now;
            if (_provider != null) _provider.RevenuePaid += OnRevenuePaid;
        }

        public bool NoAds
        {
            get => _noAds;
            set
            {
                if (_noAds == value) return;
                _noAds = value;
                if (value) HideAllViews();
                else KeepAllLoaded();
            }
        }

        public async UniTask InitializeAsync(ConsentState consent, CancellationToken ct = default)
        {
            SetConsent(consent);
            if (_provider == null || IsInitialized || _initializing || !consent.CanRequestAds) return;
            _initializing = true;
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct, _lifetime.Token);
                for (int attempt = 0; !IsInitialized; attempt++)
                {
                    try
                    {
                        await _provider.InitializeAsync(consent, cts.Token);
                        await UniTask.SwitchToMainThread();
                        cts.Token.ThrowIfCancellationRequested();
                        IsInitialized = true;
                    }
                    catch (Exception ex) when (!cts.IsCancellationRequested)
                    {
                        _log?.Warn($"Ads SDK did not start: {ex.Message}", "Services");
                        await _clock.Delay(RetryDelay(attempt), cts.Token);
                        await UniTask.SwitchToMainThread();
                    }
                }
            }
            finally { _initializing = false; }

            KeepAllLoaded();
        }

        public void SetConsent(ConsentState consent)
        {
            _consented = consent.CanRequestAds;
            if (!_consented) HideAllViews();
            if (!IsInitialized) return;
            Guard(() => _provider.SetConsent(consent), "consent update");
            KeepAllLoaded();
        }

        public bool CanShow(AdFormat format, string placement) => GetBlockReason(format, placement) == AdBlockReason.None;

        public AdBlockReason GetBlockReason(AdFormat format, string placement)
        {
            if (!IsInitialized || !_consented) return AdBlockReason.NotInitialized;
            if (_noAds && format != AdFormat.Rewarded) return AdBlockReason.NoAdsPurchased;
            if (!GetBool(RemoteKeys.AdsEnabled, _config.Enabled)) return AdBlockReason.Disabled;

            AdPlacement rule = _config.Find(placement);
            if (!GetBool(RemoteKeys.PlacementEnabled(placement), rule == null || rule.Enabled)) return AdBlockReason.Disabled;
            if (!Supports(format)) return AdBlockReason.Disabled;
            if (IsOffOnThisDevice(format)) return AdBlockReason.WeakDevice;
            if (!format.IsFullScreen()) return AdBlockReason.None;
            if (IsShowing) return AdBlockReason.AnotherAdShowing;

            double now = _clock.Now;
            if (format == AdFormat.Interstitial)
            {
                if (PlayerLevel < GetInt(RemoteKeys.InterstitialStartLevel, _config.InterstitialStartLevel)) return AdBlockReason.LevelTooLow;
                if (now - _sessionStart < GetFloat(RemoteKeys.InterstitialFirstDelay, _config.FirstInterstitialDelaySeconds)) return AdBlockReason.Cooldown;
                AdLevelRule level = AdLevelRule.Find(LevelRules, PlayerLevel);
                float interval = level?.IntervalSeconds ?? GetFloat(RemoteKeys.InterstitialInterval, _config.InterstitialIntervalSeconds);
                if (now - _lastFullScreen < interval) return AdBlockReason.Cooldown;
                if (level != null && _levelsSinceInterstitial < level.EveryLevels) return AdBlockReason.MoreLevelsFirst;
            }

            if (format == AdFormat.AppOpen && now - _lastFullScreen < GetFloat(RemoteKeys.AppOpenInterval, _config.AppOpenIntervalSeconds))
                return AdBlockReason.Cooldown;

            if (rule != null && _use.TryGetValue(placement, out var use))
            {
                if (rule.MaxPerSession > 0 && use.Count >= rule.MaxPerSession) return AdBlockReason.SessionLimit;
                if (now - use.LastShown < rule.CooldownSeconds) return AdBlockReason.Cooldown;
            }

            if (IsProviderReady(format)) return AdBlockReason.None;
            // A loaded ad can expire while the game is open; without this the button would stay disabled forever.
            KeepLoaded(format);
            return UsesInterstitialInstead(format) ? AdBlockReason.None : AdBlockReason.NotLoaded;
        }

        public void LevelFinished() => _levelsSinceInterstitial++;

        private IReadOnlyList<AdLevelRule> LevelRules
        {
            get
            {
                string text = _remote?.GetString(RemoteKeys.AdSchedule, "") ?? "";
                if (text != _scheduleText)
                {
                    _scheduleText = text;
                    if (!AdLevelRule.TryParse(text, _remoteRules) && text.Length > 0)
                        _log?.Warn($"Remote config '{RemoteKeys.AdSchedule}' cannot be read: '{text}'. Using the settings.", "Services");
                }
                return _remoteRules.Count > 0 ? _remoteRules : _config.LevelRules;
            }
        }

        private bool UsesInterstitialInstead(AdFormat format) => format == AdFormat.Rewarded && _config.RewardWithInterstitial && !_noAds
            && !IsProviderReady(AdFormat.Rewarded) && Supports(AdFormat.Interstitial) && IsProviderReady(AdFormat.Interstitial);

        public UniTask<AdResult> ShowInterstitialAsync(string placement, CancellationToken ct = default) => ShowAsync(AdFormat.Interstitial, placement, ct);
        public UniTask<AdResult> ShowRewardedAsync(string placement, CancellationToken ct = default) => ShowAsync(AdFormat.Rewarded, placement, ct);

        public UniTask<AdResult> ShowAppOpenAsync(string placement, CancellationToken ct = default) => ShowAsync(AdFormat.AppOpen, placement, ct);

        public async UniTask<bool> WaitUntilReadyAsync(AdFormat format, string placement, float timeoutSeconds, CancellationToken ct = default)
        {
            double end = _clock.Now + timeoutSeconds;
            while (true)
            {
                AdBlockReason reason = GetBlockReason(format, placement);
                if (reason == AdBlockReason.None) return true;
                bool canChange = reason == AdBlockReason.NotLoaded || reason == AdBlockReason.NotInitialized;
                if (!canChange || _provider == null || _clock.Now >= end) return false;
                await _clock.Delay(0.1f, ct);
                await UniTask.SwitchToMainThread();
            }
        }

        private async UniTask<AdResult> ShowAsync(AdFormat format, string placement, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(placement)) throw new ArgumentException("Every ad needs a placement id, e.g. \"revive_player\".", nameof(placement));
            ct.ThrowIfCancellationRequested();
            WarnUnknown(placement);

            AdBlockReason reason = GetBlockReason(format, placement);
            if (reason != AdBlockReason.None)
            {
                ServicesMonitor.Record(MonitorKind.Ads, $"{format} blocked", $"{placement}: {reason}", true);
                if (reason == AdBlockReason.NotLoaded && DetailedEvents) LogEvent("ad_not_ready", format, placement);
                return AdResult.Blocked(reason);
            }

            bool instead = UsesInterstitialInstead(format);
            AdFormat shown = instead ? AdFormat.Interstitial : format;
            IsShowing = true;
            _currentPlacement = placement;
            LogEvent("ad_show", format, placement);
            AdResult result;
            double opened = _clock.Now;
            _pause?.Pause();
            try
            {
                // An ad on screen cannot be cancelled: the caller's token must not cut off a reward that was earned.
                // Only disposing the service stops the waiting, so the game is never left paused.
                AdShowOutcome outcome = await _provider.ShowAsync(shown, placement, _lifetime.Token).AttachExternalCancellation(_lifetime.Token);
                result = outcome.WasShown
                    ? AdResult.Shown(instead || (format == AdFormat.Rewarded && outcome.Rewarded))
                    : AdResult.Failed(outcome.Error ?? "The ad did not open.");
            }
            catch (Exception ex) { result = AdResult.Failed(ex.Message); }
            await UniTask.SwitchToMainThread();
            _pause?.Resume();
            IsShowing = false;

            ServicesMonitor.Record(MonitorKind.Ads, $"{format} {result.Status}", $"{placement}{(result.Rewarded ? ", rewarded" : "")} {result.Error}", result.Status == AdResultStatus.Failed);
            if (result.Status == AdResultStatus.Shown)
            {
                if (!_use.TryGetValue(placement, out var use)) _use[placement] = use = new PlacementUse();
                use.LastShown = _lastFullScreen = _clock.Now;
                use.Count++;
                if (shown == AdFormat.Interstitial) _levelsSinceInterstitial = 0;
                if (result.Rewarded) LogEvent("ad_reward", format, placement);
                if (DetailedEvents) _analytics.Log("ad_closed", ("ad_format", Name(format)), ("placement", placement), ("watch_sec", Math.Round(_clock.Now - opened, 1)), ("rewarded", result.Rewarded));
            }
            else
            {
                _log?.Warn($"{format} ad at '{placement}' failed: {result.Error}", "Services");
                _analytics?.Log("ad_show_failed", new AnalyticsParam("ad_format", format.ToString().ToLowerInvariant()), new AnalyticsParam("placement", placement),
                    new AnalyticsParam("reason", result.Error));
            }

            KeepLoaded(format);
            if (instead) KeepLoaded(shown);
            try { Closed?.Invoke(format, placement, result); }
            catch (Exception ex) { _log?.Error($"Ad listener failed: {ex}", "Services"); }
            return result;
        }

        public bool ShowView(AdFormat format, string placement, AdViewLayout layout = default)
        {
            if (format.IsFullScreen()) throw new ArgumentException($"{format} is a full-screen ad; use Show{format}Async.", nameof(format));
            if (string.IsNullOrWhiteSpace(placement)) throw new ArgumentException("Every ad needs a placement id.", nameof(placement));
            WarnUnknown(placement);
            if (GetBlockReason(format, placement) != AdBlockReason.None) return false;
            HideView(format);
            var view = new View { Placement = placement, Layout = layout, Cts = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token) };
            _views[(int)format] = view;
            KeepVisibleAsync(format, layout, view).Forget();
            return true;
        }

        public bool IsViewVisible(AdFormat format) => _viewsHidden == 0 && (_views[(int)format]?.Visible ?? false);

        public float GetViewHeight(AdFormat format)
        {
            if (!IsViewVisible(format) || _control == null) return 0f;
            float height = 0f;
            Guard(() => height = _control.GetViewHeight(format), $"{format} size");
            return height;
        }

        public IDisposable HideViewsWhile()
        {
            if (_viewsHidden++ == 0) SetViewsVisible(false);
            return new HiddenViews(this);
        }

        private sealed class HiddenViews : IDisposable
        {
            private AdsService _owner;
            public HiddenViews(AdsService owner) => _owner = owner;
            public void Dispose()
            {
                AdsService owner = _owner;
                _owner = null;
                if (owner == null || --owner._viewsHidden > 0 || owner._lifetime.IsCancellationRequested) return;
                owner.SetViewsVisible(true);
            }
        }

        private void SetViewsVisible(bool visible)
        {
            for (int i = 0; i < _views.Length; i++)
            {
                if (_views[i] == null || !_views[i].Visible) continue;
                var format = (AdFormat)i;
                if (_control != null) Guard(() => _control.SetViewVisible(format, visible), $"{format} visibility");
                else if (!visible) Guard(() => _provider.HideView(format), $"{format} hide");
                else ShowView(format, _views[i].Placement, _views[i].Layout); // this SDK has to load it again
            }
        }

        public void HideView(AdFormat format)
        {
            View view = _views[(int)format];
            if (view == null) return;
            _views[(int)format] = null;
            view.Cts.Cancel();
            Guard(() => _provider.HideView(format), $"{format} hide");
        }

        private void HideAllViews()
        {
            for (int i = 0; i < _views.Length; i++) HideView((AdFormat)i);
        }

        private async UniTaskVoid KeepVisibleAsync(AdFormat format, AdViewLayout layout, View view)
        {
            CancellationToken ct = view.Cts.Token;
            try
            {
                for (int attempt = 0; !ct.IsCancellationRequested;)
                {
                    while (_viewsHidden > 0) await _clock.Delay(0.25f, ct);
                    await UniTask.SwitchToMainThread();
                    bool shown = false;
                    try { shown = await _provider.ShowViewAsync(format, view.Placement, layout, ct); }
                    catch (Exception ex) when (!ct.IsCancellationRequested) { _log?.Warn($"{format} load failed: {ex.Message}", "Services"); }
                    await UniTask.SwitchToMainThread();

                    float wait;
                    if (!shown) wait = RetryDelay(attempt++);
                    else
                    {
                        attempt = 0;
                        if (!view.Visible && DetailedEvents) LogEvent("ad_view", format, view.Placement);
                        view.Visible = true;
                        if (_viewsHidden > 0) SetViewsVisible(false); // a popup opened while it was loading
                        // Banners and rectangles are refreshed by the SDK; a native ad stays the same until it is replaced.
                        if (format != AdFormat.Native || _config.NativeRefreshSeconds <= 0f) return;
                        wait = _config.NativeRefreshSeconds;
                    }
                    await _clock.Delay(wait, ct);
                    await UniTask.SwitchToMainThread();
                }
            }
            catch (OperationCanceledException) { }
        }

        private void KeepAllLoaded()
        {
            for (int i = 0; i < _config.PreloadOrder.Count; i++)
                if (_config.PreloadOrder[i].IsFullScreen()) KeepLoaded(_config.PreloadOrder[i]);
            KeepLoaded(AdFormat.Interstitial);
            KeepLoaded(AdFormat.Rewarded);
            KeepLoaded(AdFormat.AppOpen);
        }

        private bool IsWeakDevice => _memory > 0 && _memory <= GetInt(RemoteKeys.AdWeakDeviceRam, _config.WeakDevice.MaxRamMegabytes);
        private bool IsOffOnThisDevice(AdFormat format) => _config.WeakDevice.FormatsOff.Contains(format) && IsWeakDevice;
        private bool DetailedEvents => _analytics != null && GetBool(RemoteKeys.AdEventsDetail, _config.DetailedEvents);
        private static string Name(AdFormat format) => format.ToString().ToLowerInvariant();

        private bool Supports(AdFormat format)
        {
            bool yes = false;
            Guard(() => yes = _provider.Supports(format), "format check");
            return yes;
        }

        private void KeepLoaded(AdFormat format)
        {
            if (!_loading[(int)format] && ShouldLoad(format)) KeepLoadedAsync(format).Forget();
        }

        // Loads until an ad is ready, waiting 2s, 4s, 8s... between failures. One loop per format.
        private async UniTaskVoid KeepLoadedAsync(AdFormat format)
        {
            _loading[(int)format] = true;
            CancellationToken ct = _lifetime.Token;
            bool loaded = false;
            try
            {
                for (int attempt = 0; !loaded && ShouldLoad(format); attempt++)
                {
                    while (_loadsRunning > 0 && _config.WeakDevice.LoadOneByOne && IsWeakDevice)
                    {
                        await _clock.Delay(0.5f, ct);
                        await UniTask.SwitchToMainThread();
                    }
                    double asked = _clock.Now;
                    string error = "no ad";
                    _loadsRunning++;
                    try { loaded = await LoadWithLimitAsync(format, ct); }
                    catch (Exception ex) when (!ct.IsCancellationRequested)
                    {
                        error = ex.Message;
                        _log?.Warn($"{format} load failed: {ex.Message}", "Services");
                    }
                    finally { _loadsRunning--; }
                    await UniTask.SwitchToMainThread();
                    if (DetailedEvents)
                    {
                        if (loaded) _analytics.Log("ad_loaded", ("ad_format", Name(format)), ("load_sec", Math.Round(_clock.Now - asked, 1)), ("tries", attempt + 1));
                        // Once per dry spell: an offline player would send the same event for hours.
                        else if (attempt == 0) _analytics.Log("ad_load_failed", ("ad_format", Name(format)), ("reason", error));
                    }
                    ServicesMonitor.Record(MonitorKind.Ads, loaded ? $"{format} loaded" : $"{format} not loaded", loaded ? null : $"next try in {RetryDelay(attempt):0}s", !loaded);
                    if (loaded) break;
                    await _clock.Delay(RetryDelay(attempt), ct);
                    await UniTask.SwitchToMainThread();
                }
            }
            catch (OperationCanceledException) { }
            finally { _loading[(int)format] = false; }
            if (loaded) Loaded?.Invoke(format);
        }

        // SDKs have their own limit of about a minute. If one never answers, the format must not stay blocked for the whole session.
        private async UniTask<bool> LoadWithLimitAsync(AdFormat format, CancellationToken ct)
        {
            UniTask<bool> load = _provider.LoadAsync(format, ct);
            if (load.Status != UniTaskStatus.Pending) return await load;
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            try
            {
                var (answered, loaded) = await UniTask.WhenAny(load, _clock.Delay(LoadLimitSeconds, limit.Token));
                if (!answered) throw new TimeoutException($"no answer after {LoadLimitSeconds:0}s");
                return loaded;
            }
            finally { limit.Cancel(); }
        }

        private bool ShouldLoad(AdFormat format) => IsInitialized && _consented && !_lifetime.IsCancellationRequested
            && !(_noAds && format != AdFormat.Rewarded) && Supports(format) && !IsOffOnThisDevice(format) && !IsProviderReady(format);

        private float RetryDelay(int attempt) => Backoff.Seconds(attempt, _config.RetryInitialSeconds, _config.RetryMaxSeconds);

        private bool IsProviderReady(AdFormat format)
        {
            bool ready = false;
            Guard(() => ready = _provider.IsReady(format), "ready check");
            return ready;
        }

        private void OnRevenuePaid(AdRevenue revenue) => ServicesMainThread.Post(() =>
        {
            AdRevenue full = string.IsNullOrEmpty(revenue.Placement)
                ? revenue.WithPlacement(revenue.Format.IsFullScreen() ? _currentPlacement : _views[(int)revenue.Format]?.Placement ?? "")
                : revenue;
            _analytics?.LogAdRevenue(full);
            try { RevenuePaid?.Invoke(full); }
            catch (Exception ex) { _log?.Error($"Revenue listener failed: {ex}", "Services"); }
        });

        private void WarnUnknown(string placement)
        {
            if (_config.Placements.Count > 0 && _config.Find(placement) == null && _unknown.Add(placement))
                _log?.Warn($"Ad placement '{placement}' is not in the Services settings, so it has no limits of its own.", "Services");
        }

        private void LogEvent(string name, AdFormat format, string placement) => _analytics?.Log(name,
            new AnalyticsParam("ad_format", format.ToString().ToLowerInvariant()), new AnalyticsParam("placement", placement));

        private bool GetBool(string key, bool fallback) => _remote?.GetBool(key, fallback) ?? fallback;
        private int GetInt(string key, int fallback) => _remote?.GetInt(key, fallback) ?? fallback;
        private float GetFloat(string key, float fallback) => _remote?.GetFloat(key, fallback) ?? fallback;

        private bool Guard(Action call, string what)
        {
            try { call(); return true; }
            catch (Exception ex) { _log?.Warn($"Ads {what} failed: {ex.Message}", "Services"); return false; }
        }

        public void Dispose()
        {
            if (_lifetime.IsCancellationRequested) return;
            HideAllViews();
            if (_provider != null) _provider.RevenuePaid -= OnRevenuePaid;
            _lifetime.Cancel();
        }
    }
}
