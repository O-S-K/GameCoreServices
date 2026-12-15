using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Kernel;

namespace GameCore.Services
{
    public enum NotificationPermission : byte { NotAsked, Allowed, Denied }

    public sealed class ScheduledNotification
    {
        public string Id;
        public string Title;
        public string Body;
        public DateTime FireTimeUtc;
        /// <summary>Returned by <see cref="INotificationProvider.GetOpenedData"/> when the player taps it.</summary>
        public string Data;
    }

    /// <summary>Adapter for a local notification package.</summary>
    public interface INotificationProvider
    {
        void Initialize(NotificationsConfig config);
        NotificationPermission Permission { get; }
        /// <summary>Shows the system prompt when it was never answered.</summary>
        UniTask<bool> RequestPermissionAsync(CancellationToken ct);
        /// <summary>Replaces a notification with the same id.</summary>
        void Schedule(ScheduledNotification notification);
        /// <summary>Removes it from the schedule and from the notification list of the device.</summary>
        void Cancel(string id);
        /// <summary>Data of the notification that opened the app, or null.</summary>
        string GetOpenedData();
    }

    /// <summary>
    /// Invites the player back: the reminders in the settings are scheduled whenever the app goes to the background and
    /// cancelled when the player returns.
    /// </summary>
    public interface INotificationService
    {
        NotificationPermission Permission { get; }
        /// <summary>The switch in the game's own settings screen. Saved.</summary>
        bool EnabledByPlayer { get; set; }
        /// <summary>Id of the reminder that opened the app this time, or null.</summary>
        string OpenedFrom { get; }

        /// <summary>
        /// Shows the system prompt (iOS, Android 13 and later). It can be refused only once or twice, so explain the benefit
        /// first and ask at a fitting moment. Never called by the package itself.
        /// </summary>
        UniTask<bool> RequestPermissionAsync(CancellationToken ct = default);
    }

    internal sealed class NotificationService : INotificationService, IServicesStarted, IDisposable
    {
        internal const string StoreKey = "notifications";

        [Serializable]
        internal sealed class Data { public bool TurnedOff; }

        private readonly INotificationProvider _provider;
        private readonly NotificationsConfig _config;
        private readonly ISessionService _session;
        private readonly IServicesStore _store;
        private readonly ILiveOpsTime _time;
        private readonly IRemoteConfigService _remote;
        private readonly IAnalyticsService _analytics;
        private readonly ILogService _log;
        private readonly AppBootstrapper _app;
        private readonly Data _data;
        private string _reported;
        private bool _started;

        public string OpenedFrom { get; private set; }

        public NotificationService(INotificationProvider provider, NotificationsConfig config, ISessionService session, IServicesStore store,
            ILiveOpsTime time, IRemoteConfigService remote = null, IAnalyticsService analytics = null, ILogService log = null, AppBootstrapper app = null)
        {
            _provider = provider;
            _config = config;
            _session = session;
            _store = store;
            _time = time;
            _remote = remote;
            _analytics = analytics;
            _log = log;
            _app = app;
            _data = store.TryLoad(StoreKey, out Data saved) ? saved : new Data();
            if (_app != null) _app.OnPauseChanged += OnPause;
        }

        public NotificationPermission Permission
        {
            get
            {
                var result = NotificationPermission.Denied;
                if (_provider != null) Guard(() => result = _provider.Permission, "permission check");
                return result;
            }
        }

        public bool EnabledByPlayer
        {
            get => !_data.TurnedOff;
            set
            {
                if (_data.TurnedOff == !value) return;
                _data.TurnedOff = !value;
                _store.Save(StoreKey, _data);
            }
        }

        public void OnServicesStarted()
        {
            if (_provider == null || _started) return;
            if (!Guard(() => _provider.Initialize(_config), "start")) return;
            _started = true;
            Welcome();
        }

        public async UniTask<bool> RequestPermissionAsync(CancellationToken ct = default)
        {
            if (_provider == null) return false;
            bool allowed = false;
            try { allowed = await _provider.RequestPermissionAsync(ct); }
            catch (Exception ex) when (!ct.IsCancellationRequested) { _log?.Warn($"Notification permission failed: {ex.Message}", "Services"); }
            await UniTask.SwitchToMainThread();
            _analytics?.Log("notification_permission", new AnalyticsParam("allowed", allowed ? 1 : 0));
            ServicesMonitor.Record(MonitorKind.LiveOps, "Notification permission", allowed ? "allowed" : "denied");
            return allowed;
        }

        internal void OnPause(bool paused)
        {
            if (!_started) return;
            if (paused) ScheduleAll();
            else Welcome();
        }

        private void Welcome()
        {
            ReportOpened(); // before cancelling, which may clear it
            foreach (ReturnNotification n in _config.ReturnNotifications)
                if (IsUsable(n)) Guard(() => _provider.Cancel(n.Id), "cancel");
        }

        private void ScheduleAll()
        {
            if (!EnabledByPlayer || Permission != NotificationPermission.Allowed) return;
            if (!(_remote?.GetBool(LiveOpsKeys.NotificationsEnabled, _config.Enabled) ?? _config.Enabled)) return;

            int count = 0;
            foreach (ReturnNotification n in _config.ReturnNotifications)
            {
                if (!IsUsable(n) || !n.Enabled) continue;
                DateTime at = FireTime(_time.UtcNow, _time.LocalOffset, n);
                bool ok = Guard(() => _provider.Schedule(new ScheduledNotification
                {
                    Id = n.Id,
                    Title = n.Title ?? "",
                    Body = n.Bodies[_session.SessionCount % n.Bodies.Count],
                    FireTimeUtc = at,
                    // The time makes two taps on the same reminder different from one tap seen twice.
                    Data = $"{n.Id}|{at.Ticks}"
                }), "schedule");
                if (ok) count++;
            }
            if (count > 0) ServicesMonitor.Record(MonitorKind.LiveOps, "Reminders scheduled", count.ToString());
        }

        private static bool IsUsable(ReturnNotification n) => n != null && !string.IsNullOrEmpty(n.Id) && n.Bodies != null && n.Bodies.Count > 0;

        internal static DateTime FireTime(DateTime utcNow, TimeSpan localOffset, ReturnNotification n)
        {
            DateTime local = utcNow.AddHours(Math.Max(0.1f, n.HoursAfterLeaving)) + localOffset;
            if (n.LimitHours && n.FromHour < n.ToHour)
            {
                if (local.Hour < n.FromHour) local = local.Date.AddHours(n.FromHour);
                else if (local.Hour >= n.ToHour) local = local.Date.AddDays(1).AddHours(n.FromHour);
            }
            return DateTime.SpecifyKind(local - localOffset, DateTimeKind.Utc);
        }

        private void ReportOpened()
        {
            string data = null;
            Guard(() => data = _provider.GetOpenedData(), "open check");
            if (string.IsNullOrEmpty(data) || data == _reported) return; // the system keeps returning the same one
            _reported = data;
            int separator = data.LastIndexOf('|');
            string id = separator > 0 ? data.Substring(0, separator) : data;
            OpenedFrom = id;
            _analytics?.Log("notification_open", new AnalyticsParam("id", id));
            ServicesMonitor.Record(MonitorKind.LiveOps, "Opened from notification", id);
        }

        private bool Guard(Action call, string what)
        {
            try { call(); return true; }
            catch (Exception ex) { _log?.Warn($"Notification {what} failed: {ex.Message}", "Services"); return false; }
        }

        public void Dispose()
        {
            if (_app != null) _app.OnPauseChanged -= OnPause;
        }
    }

    internal sealed class SimulatedNotificationProvider : INotificationProvider
    {
        public NotificationPermission Permission { get; private set; } = NotificationPermission.NotAsked;
        public void Initialize(NotificationsConfig config) { }
        public UniTask<bool> RequestPermissionAsync(CancellationToken ct)
        {
            Permission = NotificationPermission.Allowed;
            return UniTask.FromResult(true);
        }
        public void Schedule(ScheduledNotification n) =>
            ServicesMonitor.Record(MonitorKind.LiveOps, $"(simulated) {n.Title}", $"{n.Body} at {n.FireTimeUtc:u}");
        public void Cancel(string id) { }
        public string GetOpenedData() => null;
    }
}
