using System;
using System.Globalization;

namespace GameCore.Services
{
    /// <summary>What this player did on this device so far. Also sent to analytics as user properties.</summary>
    public interface IPlayerStats
    {
        /// <summary>Different calendar days on which the game was opened. 1 on the first day.</summary>
        int ActiveDays { get; }
        /// <summary>Full-screen ads watched.</summary>
        int AdsWatched { get; }
        int RewardedWatched { get; }
        /// <summary>Delivered purchases, without restored ones.</summary>
        int Purchases { get; }
        /// <summary>"low", "medium", "high" or "ultra".</summary>
        string DeviceTier { get; }
    }

    internal sealed class PlayerStats : IPlayerStats, IServicesStarted, IDisposable
    {
        internal const string StoreKey = "player_stats";

        [Serializable]
        internal sealed class Data
        {
            public long LastDay;
            public int ActiveDays;
            public int Ads;
            public int Rewarded;
            public int Purchases;
        }

        private readonly IServicesStore _store;
        private readonly ILiveOpsTime _time;
        private readonly IAnalyticsService _analytics;
        private readonly ISessionService _sessions;
        private readonly IAdsService _ads;
        private readonly IIapService _iap;
        private readonly Data _data;

        public int ActiveDays => _data.ActiveDays;
        public int AdsWatched => _data.Ads;
        public int RewardedWatched => _data.Rewarded;
        public int Purchases => _data.Purchases;
        public string DeviceTier { get; }

        public PlayerStats(IServicesStore store, ILiveOpsTime time, string deviceTier, IAnalyticsService analytics = null, ISessionService sessions = null,
            IAdsService ads = null, IIapService iap = null)
        {
            _store = store;
            _time = time;
            _analytics = analytics;
            _sessions = sessions;
            _ads = ads;
            _iap = iap;
            DeviceTier = deviceTier ?? "";
            _data = store.TryLoad(StoreKey, out Data saved) ? saved : new Data();
            CountDay();
            if (_sessions != null) _sessions.SessionStarted += OnSession;
            if (_ads != null) _ads.Closed += OnAdClosed;
            if (_iap != null) _iap.Delivered += OnDelivered;
        }

        public void OnServicesStarted()
        {
            Send("active_days", ActiveDays);
            Send("ads_watched", AdsWatched);
            Send("rewarded_watched", RewardedWatched);
            Send("iap_count", Purchases);
            _analytics?.SetUserProperty("device_tier", DeviceTier);
        }

        private void OnSession()
        {
            if (CountDay()) Send("active_days", ActiveDays);
        }

        private bool CountDay()
        {
            long today = (_time.UtcNow + _time.LocalOffset).Ticks / TimeSpan.TicksPerDay;
            if (today <= _data.LastDay) return false; // also when the device clock was set back
            _data.LastDay = today;
            _data.ActiveDays++;
            Save();
            return true;
        }

        private void OnAdClosed(AdFormat format, string placement, AdResult result)
        {
            if (result.Status != AdResultStatus.Shown) return;
            _data.Ads++;
            if (format == AdFormat.Rewarded) _data.Rewarded++;
            Save();
            Send("ads_watched", AdsWatched);
            if (format == AdFormat.Rewarded) Send("rewarded_watched", RewardedWatched);
        }

        private void OnDelivered(IapPurchase purchase)
        {
            if (purchase.IsRestored) return;
            _data.Purchases++;
            Save();
            Send("iap_count", Purchases);
        }

        private void Save() => _store.Save(StoreKey, _data);
        private void Send(string name, int value) => _analytics?.SetUserProperty(name, value.ToString(CultureInfo.InvariantCulture));

        /// <summary>Used without the framework's performance service. Devices report less than their label: a 4 GB phone about 3700 MB.</summary>
        internal static string TierFromMemory(int megabytes) => megabytes <= 0 ? "" : megabytes <= 3000 ? "low" : megabytes <= 6000 ? "medium" : "high";

        public void Dispose()
        {
            if (_sessions != null) _sessions.SessionStarted -= OnSession;
            if (_ads != null) _ads.Closed -= OnAdClosed;
            if (_iap != null) _iap.Delivered -= OnDelivered;
        }
    }
}
