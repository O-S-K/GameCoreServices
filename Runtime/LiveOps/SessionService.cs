using System;
using System.Globalization;
using GameCore.Kernel;

namespace GameCore.Services
{
    /// <summary>How long and how often the player has been playing on this device.</summary>
    public interface ISessionService
    {
        DateTime InstallDateUtc { get; }
        int DaysSinceInstall { get; }
        /// <summary>1 during the first session.</summary>
        int SessionCount { get; }
        /// <summary>True until the app is closed for the first time.</summary>
        bool IsFirstLaunch { get; }
        /// <summary>Time in the foreground over all sessions, this one included.</summary>
        TimeSpan TotalPlayTime { get; }
        /// <summary>The player came back after the session timeout. Not raised for the session that is running at startup.</summary>
        event Action SessionStarted;
    }

    internal sealed class SessionService : ISessionService, IServicesStarted, IDisposable
    {
        internal const string StoreKey = "session";

        [Serializable]
        internal sealed class Data
        {
            public long InstallTicks;
            public long LastSeenTicks;
            public int Count;
            public double PlaySeconds;
        }

        private readonly IServicesStore _store;
        private readonly IServicesClock _clock;
        private readonly ILiveOpsTime _time;
        private readonly IAnalyticsService _analytics;
        private readonly AppBootstrapper _app;
        private readonly TimeSpan _timeout;
        private readonly Data _data;
        private double _activeSince; // NaN in the background

        public bool IsFirstLaunch { get; }
        public DateTime InstallDateUtc => new(_data.InstallTicks, DateTimeKind.Utc);
        public int DaysSinceInstall => Math.Max(0, (int)(_time.UtcNow - InstallDateUtc).TotalDays);
        public int SessionCount => _data.Count;
        public TimeSpan TotalPlayTime => TimeSpan.FromSeconds(_data.PlaySeconds + ActiveSeconds());

        public event Action SessionStarted;

        public SessionService(IServicesStore store, IServicesClock clock, ILiveOpsTime time, float timeoutMinutes,
            IAnalyticsService analytics = null, AppBootstrapper app = null)
        {
            _store = store;
            _clock = clock;
            _time = time;
            _analytics = analytics;
            _app = app;
            _timeout = TimeSpan.FromMinutes(Math.Max(1f, timeoutMinutes));
            _activeSince = clock.Now;

            long now = time.UtcNow.Ticks;
            if (store.TryLoad(StoreKey, out Data saved) && saved.InstallTicks > 0)
            {
                _data = saved;
                CountIfNew(now);
            }
            else
            {
                IsFirstLaunch = true;
                _data = new Data { InstallTicks = now, Count = 1 };
            }
            Save();

            if (_app == null) return;
            _app.OnPauseChanged += OnPause;
            _app.OnQuitting += Flush;
        }

        public void OnServicesStarted() => SendProperties();

        internal void OnPause(bool paused)
        {
            if (paused)
            {
                Flush();
                _activeSince = double.NaN;
                return;
            }
            _activeSince = _clock.Now;
            bool isNew = CountIfNew(_time.UtcNow.Ticks);
            Save();
            if (!isNew) return;
            SendProperties();
            SessionStarted?.Invoke();
        }

        private bool CountIfNew(long nowTicks)
        {
            if (nowTicks - _data.LastSeenTicks < _timeout.Ticks) return false; // also when the device clock was set back
            _data.Count++;
            return true;
        }

        private double ActiveSeconds() => double.IsNaN(_activeSince) ? 0 : Math.Max(0, _clock.Now - _activeSince);

        private void Flush()
        {
            if (double.IsNaN(_activeSince)) return; // already saved when the app went to the background
            _data.PlaySeconds += ActiveSeconds();
            _activeSince = _clock.Now;
            Save();
        }

        private void Save()
        {
            _data.LastSeenTicks = _time.UtcNow.Ticks;
            _store.Save(StoreKey, _data);
        }

        private void SendProperties()
        {
            ServicesMonitor.Record(MonitorKind.LiveOps, "Session", $"#{SessionCount}, day {DaysSinceInstall}");
            if (_analytics == null) return;
            _analytics.SetCommonParameter(new AnalyticsParam("session_no", SessionCount));
            _analytics.SetUserProperty("session_count", SessionCount.ToString(CultureInfo.InvariantCulture));
            _analytics.SetUserProperty("days_since_install", DaysSinceInstall.ToString(CultureInfo.InvariantCulture));
            _analytics.SetUserProperty("install_date", InstallDateUtc.ToString("yyyyMMdd", CultureInfo.InvariantCulture));
        }

        private bool _disposed;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (_app != null)
            {
                _app.OnPauseChanged -= OnPause;
                _app.OnQuitting -= Flush;
            }
            Flush();
        }
    }
}
