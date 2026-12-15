using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Kernel;

namespace GameCore.Services
{
    /// <summary>
    /// Starts the services in the required order: consent, then remote config + analytics + crash reports together, then
    /// ads and the store in the background. No SDK can hold the loading screen; only the consent form waits for the player.
    /// </summary>
    public sealed class GameServicesBoot : IDisposable
    {
        private readonly GameServicesSettings _settings;
        private readonly IConsentService _consent;
        private readonly IRemoteConfigService _remote;
        private readonly IAnalyticsService _analytics;
        private readonly ICrashService _crash;
        private readonly IAdsService _ads;
        private readonly IIapService _iap;
        private readonly ILogService _log;
        private readonly IReadOnlyList<IServicesStarted> _startedListeners;
        private readonly CancellationTokenSource _lifetime = new();
        private bool _started;
        private bool _noAdsBought;

        public GameServicesBoot(GameServicesSettings settings, IConsentService consent, IRemoteConfigService remote, IAnalyticsService analytics,
            ICrashService crash, IAdsService ads, IIapService iap, ILogService log = null, IReadOnlyList<IServicesStarted> startedListeners = null)
        {
            _settings = settings;
            _consent = consent;
            _remote = remote;
            _analytics = analytics;
            _crash = crash;
            _ads = ads;
            _iap = iap;
            _log = log;
            _startedListeners = startedListeners;
            _iap.OwnershipChanged += ApplyNoAds;
            ApplyNoAds();
        }

        /// <summary>Adds the steps to the game's own boot pipeline.</summary>
        public AsyncBootPipeline AddTo(AsyncBootPipeline pipeline) => pipeline
            .AddStep("Consent", (_, ct) => _consent.GatherAsync(ct), isOptional: true)
            .AddParallel("Live services",
                new DelegateBootStep("Remote config", (_, ct) => _remote.FetchAsync(_settings.RemoteConfigTimeoutSeconds, ct), isOptional: true),
                new DelegateBootStep("Analytics", (_, ct) => _analytics.InitializeAsync(_consent.State, ct),
                    timeoutSeconds: _settings.AnalyticsTimeoutSeconds, isOptional: true),
                new DelegateBootStep("Crash reports", (_, ct) => StartCrashAsync(ct),
                    timeoutSeconds: _settings.AnalyticsTimeoutSeconds, isOptional: true))
            .AddStep("Ads and store", (_, _) =>
            {
                StartBackground();
                return UniTask.CompletedTask;
            }, isOptional: true);

        /// <summary>Runs only these steps, for games without a boot pipeline.</summary>
        public UniTask<BootReport> RunAsync(IEventBus events = null, CancellationToken ct = default) =>
            AddTo(new AsyncBootPipeline(events, _log)).RunWithReportAsync(null, ct);

        private UniTask StartCrashAsync(CancellationToken ct) =>
            _settings.CrashReportsWithoutConsent || _consent.State.AnalyticsAllowed ? _crash.InitializeAsync(ct) : UniTask.CompletedTask;

        private void StartBackground()
        {
            if (_started) return;
            _started = true;
            _consent.Changed += OnConsentChanged;
            Run(_ads.InitializeAsync(_consent.State, _lifetime.Token), "Ads");
            Run(_iap.InitializeAsync(_lifetime.Token), "Store");
            if (_startedListeners == null) return;
            for (int i = 0; i < _startedListeners.Count; i++)
            {
                try { _startedListeners[i].OnServicesStarted(); }
                catch (Exception ex) { _log?.Error($"{_startedListeners[i].GetType().Name} did not start: {ex.Message}", "Services"); }
            }
        }

        // The player can change their mind later from the settings screen.
        private void OnConsentChanged(ConsentState state)
        {
            Run(_analytics.InitializeAsync(state, _lifetime.Token), "Analytics");
            Run(_ads.InitializeAsync(state, _lifetime.Token), "Ads");
            if (_settings.CrashReportsWithoutConsent) return;
            _crash.SetCollectionEnabled(state.AnalyticsAllowed); // also remembered while it is still starting
            if (!_crash.IsActive) Run(StartCrashAsync(_lifetime.Token), "Crash reports");
        }

        // Also switches ads back on when a subscription ends. A NoAds the game sets itself is left alone.
        private void ApplyNoAds()
        {
            bool bought = _iap.HasNoAds;
            if (bought == _noAdsBought) return;
            _noAdsBought = bought;
            _ads.NoAds = bought;
        }

        private void Run(UniTask task, string name) => ObserveAsync(task, name).Forget();

        private async UniTaskVoid ObserveAsync(UniTask task, string name)
        {
            try { await task; }
            catch (OperationCanceledException) { }
            catch (Exception ex) { _log?.Error($"{name} stopped: {ex.Message}", "Services"); }
        }

        public void Dispose()
        {
            if (_lifetime.IsCancellationRequested) return;
            _lifetime.Cancel();
            _consent.Changed -= OnConsentChanged;
            _iap.OwnershipChanged -= ApplyNoAds;
        }
    }
}
