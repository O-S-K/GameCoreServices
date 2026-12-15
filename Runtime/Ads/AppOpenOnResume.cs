using System;
using Cysharp.Threading.Tasks;
using GameCore.Kernel;

namespace GameCore.Services
{
    /// <summary>
    /// Shows an app open ad when the player comes back to the game. Leaving because of our own ad, a purchase window or a
    /// consent form does not count: an ad right after paying or closing an ad is the fastest way to lose a player.
    /// </summary>
    public sealed class AppOpenOnResume : IDisposable
    {
        public const string Placement = "app_resume";

        private readonly IAdsService _ads;
        private readonly IIapService _iap;
        private readonly IConsentService _consent;
        private readonly IRemoteConfigService _remote;
        private readonly AdsConfig _config;
        private readonly IServicesClock _clock;
        private readonly AppBootstrapper _app;
        private double _leftAt = double.NaN;
        private bool _ownReason;

        public AppOpenOnResume(IAdsService ads, IIapService iap, IConsentService consent, IRemoteConfigService remote, AdsConfig config,
            IServicesClock clock, AppBootstrapper app = null)
        {
            _ads = ads;
            _iap = iap;
            _consent = consent;
            _remote = remote;
            _config = config;
            _clock = clock;
            _app = app;
            if (_app != null) _app.OnPauseChanged += OnPause;
        }

        internal void OnPause(bool paused)
        {
            if (paused)
            {
                _leftAt = _clock.Now;
                _ownReason = IsOurs();
                return;
            }
            bool away = _clock.Now - _leftAt >= _config.AppOpenMinAwaySeconds; // false for NaN: never left
            _leftAt = double.NaN;
            if (!away || _ownReason || IsOurs() || !_remote.GetBool(RemoteKeys.AppOpenOnResume, _config.AppOpenOnResume)) return;
            if (_ads.CanShow(AdFormat.AppOpen, Placement)) _ads.ShowAppOpenAsync(Placement).Forget();
        }

        private bool IsOurs() => _ads.IsShowing || _iap.IsPurchasing || _consent.IsFormOpen || _ads.HoldAppOpenOnResume;

        public void Dispose()
        {
            if (_app != null) _app.OnPauseChanged -= OnPause;
        }
    }
}
