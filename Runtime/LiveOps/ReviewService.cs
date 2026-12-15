using System;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Kernel;

namespace GameCore.Services
{
    /// <summary>Adapter for the store's own rating dialog.</summary>
    public interface IReviewProvider
    {
        /// <summary>
        /// Asks the store to show its dialog; completes when the player is back in the game. Throw on errors. The stores never
        /// tell whether the dialog was really shown or what the player did.
        /// </summary>
        UniTask RequestAsync(CancellationToken ct);
    }

    public enum ReviewBlockReason : byte
    {
        None,
        Disabled,
        NotAvailable,
        LevelTooLow,
        TooFewSessions,
        TooSoonAfterInstall,
        AskedRecently,
        LimitReached,
        Busy,
        /// <summary>The store reported an error. It does not count as a prompt.</summary>
        Failed
    }

    /// <summary>
    /// Decides when to ask for a rating. Call it at a good moment, such as after a won level.
    /// <para>Never put a "Do you like the game?" question in front that sends only happy players to the store: Google Play and
    /// the App Store forbid it. Never give a reward for rating either.</para>
    /// </summary>
    public interface IReviewService
    {
        ReviewBlockReason GetBlockReason();
        /// <param name="trigger">The moment in the game, for analytics: "level_10_won".</param>
        /// <returns>None when the store was asked.</returns>
        UniTask<ReviewBlockReason> RequestAsync(string trigger, CancellationToken ct = default);
        /// <summary>For a "Rate us" button in the settings: the dialog may not appear there, the page always does.</summary>
        bool OpenStorePage();
    }

    internal sealed class ReviewService : IReviewService
    {
        internal const string StoreKey = "review";

        [Serializable]
        internal sealed class Data
        {
            public int Total;
            public string Version = "";
            public int InVersion;
            public long LastTicks;
        }

        private readonly IReviewProvider _provider;
        private readonly LiveOpsConfig _config;
        private readonly ISessionService _session;
        private readonly Func<int> _playerLevel;
        private readonly IServicesStore _store;
        private readonly ILiveOpsTime _time;
        private readonly string _version;
        private readonly Action<string> _openUrl;
        private readonly IRemoteConfigService _remote;
        private readonly IAnalyticsService _analytics;
        private readonly ILogService _log;
        private readonly Data _data;
        private bool _busy;

        public ReviewService(IReviewProvider provider, LiveOpsConfig config, ISessionService session, Func<int> playerLevel, IServicesStore store,
            ILiveOpsTime time, string version, Action<string> openUrl, IRemoteConfigService remote = null, IAnalyticsService analytics = null,
            ILogService log = null)
        {
            _provider = provider;
            _config = config;
            _session = session;
            _playerLevel = playerLevel;
            _store = store;
            _time = time;
            _version = version;
            _openUrl = openUrl;
            _remote = remote;
            _analytics = analytics;
            _log = log;
            _data = store.TryLoad(StoreKey, out Data saved) ? saved : new Data();
            if (_data.Version == version) return;
            _data.Version = version;
            _data.InVersion = 0;
        }

        public ReviewBlockReason GetBlockReason()
        {
            ReviewConfig c = _config.Review;
            if (!(_remote?.GetBool(LiveOpsKeys.ReviewEnabled, c.Enabled) ?? c.Enabled)) return ReviewBlockReason.Disabled;
            if (_provider == null) return ReviewBlockReason.NotAvailable;
            if (_busy) return ReviewBlockReason.Busy;
            if (c.MaxPromptsTotal > 0 && _data.Total >= c.MaxPromptsTotal) return ReviewBlockReason.LimitReached;
            if (c.MaxPromptsPerVersion > 0 && _data.InVersion >= c.MaxPromptsPerVersion) return ReviewBlockReason.LimitReached;
            if (_playerLevel() < c.MinLevel) return ReviewBlockReason.LevelTooLow;
            if (_session.SessionCount < c.MinSessions) return ReviewBlockReason.TooFewSessions;
            if (_session.DaysSinceInstall < c.MinDaysSinceInstall) return ReviewBlockReason.TooSoonAfterInstall;
            if (_data.LastTicks > 0 && (_time.UtcNow.Ticks - _data.LastTicks) < TimeSpan.FromDays(c.DaysBetweenPrompts).Ticks)
                return ReviewBlockReason.AskedRecently;
            return ReviewBlockReason.None;
        }

        public async UniTask<ReviewBlockReason> RequestAsync(string trigger, CancellationToken ct = default)
        {
            ReviewBlockReason reason = GetBlockReason();
            if (reason != ReviewBlockReason.None)
            {
                ServicesMonitor.Record(MonitorKind.LiveOps, "Review not asked", $"{trigger}: {reason}");
                return reason;
            }

            _busy = true;
            try { await _provider.RequestAsync(ct); }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                await UniTask.SwitchToMainThread();
                _log?.Warn($"Rating dialog failed: {ex.Message}", "Services");
                ServicesMonitor.Record(MonitorKind.LiveOps, "Review failed", ex.Message, true);
                return ReviewBlockReason.Failed;
            }
            finally { _busy = false; }
            await UniTask.SwitchToMainThread();

            _data.Total++;
            _data.InVersion++;
            _data.LastTicks = _time.UtcNow.Ticks;
            _store.Save(StoreKey, _data);
            _analytics?.Log("review_prompt", new AnalyticsParam("trigger", trigger), new AnalyticsParam("count", _data.Total));
            ServicesMonitor.Record(MonitorKind.LiveOps, "Review asked", trigger);
            return ReviewBlockReason.None;
        }

        public bool OpenStorePage() => StoreLinks.Open(StoreLinks.ForThisDevice(_config.AppStoreId, writeReview: true), _openUrl, _log);
    }

#if UNITY_IOS && !UNITY_EDITOR
    /// <summary>The App Store dialog. iOS shows it at most three times a year, whatever the game asks.</summary>
    internal sealed class AppleReviewProvider : IReviewProvider
    {
        public UniTask RequestAsync(CancellationToken ct)
        {
            if (!UnityEngine.iOS.Device.RequestStoreReview()) throw new InvalidOperationException("Not supported on this iOS version.");
            return UniTask.CompletedTask;
        }
    }
#endif

    internal sealed class SimulatedReviewProvider : IReviewProvider
    {
        public UniTask RequestAsync(CancellationToken ct) => UniTask.CompletedTask;
    }
}
