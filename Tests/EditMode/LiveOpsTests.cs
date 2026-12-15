using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Kernel;
using NUnit.Framework;

namespace GameCore.Services.Tests
{
    internal sealed class FakeCalendar : ILiveOpsTime
    {
        public DateTime UtcNow { get; set; } = new(2026, 1, 10, 12, 0, 0, DateTimeKind.Utc);
        public TimeSpan LocalOffset { get; set; } = TimeSpan.Zero;
    }

    internal sealed class FakeSession : ISessionService
    {
        public DateTime InstallDateUtc { get; set; }
        public int DaysSinceInstall { get; set; } = 10;
        public int SessionCount { get; set; } = 10;
        public bool IsFirstLaunch { get; set; }
        public TimeSpan TotalPlayTime { get; set; }
        public event Action SessionStarted { add { } remove { } }
    }

    public sealed class SessionServiceTests
    {
        private MemoryStore _store;
        private FakeClock _clock;
        private FakeCalendar _time;

        [SetUp]
        public void SetUp()
        {
            _store = new MemoryStore();
            _clock = new FakeClock();
            _time = new FakeCalendar();
        }

        private SessionService Launch() => new(_store, _clock, _time, 30f);

        private void Pass(double minutes)
        {
            _clock.Advance(minutes * 60);
            _time.UtcNow = _time.UtcNow.AddMinutes(minutes);
        }

        [Test]
        public void FirstLaunchThenRestartAfterTheTimeout()
        {
            SessionService first = Launch();
            Assert.IsTrue(first.IsFirstLaunch);
            Assert.AreEqual((1, 0), (first.SessionCount, first.DaysSinceInstall));
            first.Dispose();

            Pass(5);
            SessionService quick = Launch();
            Assert.IsFalse(quick.IsFirstLaunch);
            Assert.AreEqual(1, quick.SessionCount, "restarted within the timeout");
            quick.Dispose();

            Pass(60 * 24 * 3);
            SessionService later = Launch();
            Assert.AreEqual((2, 3), (later.SessionCount, later.DaysSinceInstall));
        }

        [Test]
        public void PlayTimeCountsOnlyTheForeground()
        {
            SessionService s = Launch();
            Pass(2);
            Assert.AreEqual(2, s.TotalPlayTime.TotalMinutes, 0.001);
            s.OnPause(true);
            Pass(10);
            Assert.AreEqual(2, s.TotalPlayTime.TotalMinutes, 0.001);
            s.OnPause(false);
            Pass(1);
            s.Dispose();
            s.Dispose();
            Assert.AreEqual(3, Launch().TotalPlayTime.TotalMinutes, 0.001);
        }

        [Test]
        public void ReturningAfterTheTimeoutStartsANewSession()
        {
            SessionService s = Launch();
            int started = 0;
            s.SessionStarted += () => started++;
            s.OnPause(true);
            Pass(29);
            s.OnPause(false);
            Assert.AreEqual((0, 1), (started, s.SessionCount));
            s.OnPause(true);
            Pass(31);
            s.OnPause(false);
            Assert.AreEqual((1, 2), (started, s.SessionCount));
        }

        [Test]
        public void ClockSetBackDoesNotBreakAnything()
        {
            Launch().Dispose();
            _time.UtcNow = _time.UtcNow.AddYears(-1);
            SessionService s = Launch();
            Assert.AreEqual((1, 0), (s.SessionCount, s.DaysSinceInstall));
        }
    }

    public sealed class ReviewServiceTests
    {
        private sealed class Provider : IReviewProvider
        {
            public int Asked;
            public bool Fail;
            public UniTask RequestAsync(CancellationToken ct)
            {
                Asked++;
                if (Fail) throw new InvalidOperationException("no play store");
                return UniTask.CompletedTask;
            }
        }

        private MemoryStore _store;
        private FakeCalendar _time;
        private FakeSession _session;
        private Provider _provider;
        private LiveOpsConfig _config;
        private RemoteConfigService _remote;
        private int _level;

        [SetUp]
        public void SetUp()
        {
            _store = new MemoryStore();
            _time = new FakeCalendar();
            _session = new FakeSession();
            _provider = new Provider();
            _config = new LiveOpsConfig();
            _remote = new RemoteConfigService(null, null, null, new FakeClock());
            _level = 10;
        }

        private ReviewService Create(string version = "1.0", IReviewProvider provider = null) =>
            new(provider ?? _provider, _config, _session, () => _level, _store, _time, version, _ => { }, _remote);

        private static ReviewBlockReason Ask(ReviewService s) => s.RequestAsync("test").GetAwaiter().GetResult();

        [Test]
        public void RulesAreCheckedBeforeAsking()
        {
            ReviewService s = Create();
            _level = 4;
            Assert.AreEqual(ReviewBlockReason.LevelTooLow, Ask(s));
            _level = 5;
            _session.SessionCount = 2;
            Assert.AreEqual(ReviewBlockReason.TooFewSessions, Ask(s));
            _session.SessionCount = 3;
            _session.DaysSinceInstall = 0;
            Assert.AreEqual(ReviewBlockReason.TooSoonAfterInstall, Ask(s));
            _session.DaysSinceInstall = 1;
            _remote.SetOverride(LiveOpsKeys.ReviewEnabled, "false");
            Assert.AreEqual(ReviewBlockReason.Disabled, Ask(s));
            _remote.SetOverride(LiveOpsKeys.ReviewEnabled, null);
            Assert.AreEqual(0, _provider.Asked);
            Assert.AreEqual(ReviewBlockReason.None, Ask(s));
            Assert.AreEqual(1, _provider.Asked);
        }

        [Test]
        public void LimitsSurviveARestart()
        {
            _config.Review.MaxPromptsTotal = 2;
            Assert.AreEqual(ReviewBlockReason.None, Ask(Create()));
            Assert.AreEqual(ReviewBlockReason.LimitReached, Ask(Create()), "once per version");
            Assert.AreEqual(ReviewBlockReason.AskedRecently, Ask(Create("1.1")));
            _time.UtcNow = _time.UtcNow.AddDays(30);
            Assert.AreEqual(ReviewBlockReason.None, Ask(Create("1.1")));
            _time.UtcNow = _time.UtcNow.AddDays(30);
            Assert.AreEqual(ReviewBlockReason.LimitReached, Ask(Create("1.2")), "total");
        }

        [Test]
        public void FailureIsNotCounted()
        {
            _provider.Fail = true;
            ReviewService s = Create();
            Assert.AreEqual(ReviewBlockReason.Failed, Ask(s));
            _provider.Fail = false;
            Assert.AreEqual(ReviewBlockReason.None, Ask(s));
        }

        [Test]
        public void StoreLinksPerPlatform()
        {
            Assert.AreEqual("https://play.google.com/store/apps/details?id=com.x.game", StoreLinks.Build(false, "com.x.game", "", true));
            Assert.AreEqual("https://apps.apple.com/app/id123?action=write-review", StoreLinks.Build(true, "com.x.game", " 123 ", true));
            Assert.AreEqual("https://apps.apple.com/app/id123", StoreLinks.Build(true, "com.x.game", "123", false));
            Assert.IsNull(StoreLinks.Build(true, "com.x.game", "", false));
            Assert.IsFalse(StoreLinks.Open(null, _ => Assert.Fail(), null));
        }
    }

    public sealed class AppUpdateServiceTests
    {
        private readonly FakeCalendar _time = new();
        private MemoryStore _store;
        private RemoteConfigService _remote;

        [SetUp]
        public void SetUp()
        {
            _store = new MemoryStore();
            _remote = new RemoteConfigService(null, null, null, new FakeClock());
        }

        private AppUpdateService Create(string version = "1.2.0") => new(new LiveOpsConfig(), _remote, _store, _time, version, _ => { });

        [TestCase("1.2", "1.2.0", 0)]
        [TestCase("1.10", "1.9", 1)]
        [TestCase("v2.0.1", "2.0.0", 1)]
        [TestCase("1.2.3-beta4", "1.2.3", 0)]
        [TestCase("1.2.3 (456)", "1.2.4", -1)]
        [TestCase("1.2.", "1.2", 0)]
        [TestCase("1", "1.0.0.1", -1)]
        public void Versions(string a, string b, int expected)
        {
            Assert.IsTrue(AppVersion.TryParse(a, out AppVersion x) & AppVersion.TryParse(b, out AppVersion y));
            Assert.AreEqual(expected, Math.Sign(x.CompareTo(y)));
        }

        [TestCase("")]
        [TestCase(null)]
        [TestCase("beta")]
        [TestCase("v")]
        [TestCase("99999999999")]
        public void UnreadableVersions(string text) => Assert.IsFalse(AppVersion.TryParse(text, out _));

        [Test]
        public void StatesFollowRemoteConfig()
        {
            AppUpdateService s = Create();
            var seen = new List<AppUpdateState>();
            s.Changed += seen.Add;
            Assert.AreEqual(AppUpdateState.None, s.State);
            Assert.IsFalse(s.ShouldPrompt);
            _remote.SetOverride(LiveOpsKeys.UpdateLatestVersion, "1.3");
            _remote.SetOverride(LiveOpsKeys.UpdateMinVersion, "1.2.1");
            _remote.SetOverride(LiveOpsKeys.UpdateMinVersion, "one.two");
            CollectionAssert.AreEqual(new[] { AppUpdateState.Optional, AppUpdateState.Required, AppUpdateState.Optional }, seen,
                "a typing mistake never locks players out");
            s.Dispose();
            _remote.SetOverride(LiveOpsKeys.UpdateMinVersion, "9");
            Assert.AreEqual(3, seen.Count);
        }

        [Test]
        public void OptionalUpdateIsOfferedAgainLaterOrForANewerVersion()
        {
            _remote.SetOverride(LiveOpsKeys.UpdateLatestVersion, "1.3");
            AppUpdateService s = Create();
            Assert.IsTrue(s.ShouldPrompt);
            s.RemindLater();
            Assert.IsFalse(s.ShouldPrompt);
            Assert.IsFalse(Create().ShouldPrompt, "after a restart");
            _remote.SetOverride(LiveOpsKeys.UpdateLatestVersion, "1.4");
            Assert.IsTrue(s.ShouldPrompt);
            s.RemindLater();
            _time.UtcNow = _time.UtcNow.AddDays(3);
            Assert.IsTrue(s.ShouldPrompt);
            _remote.SetOverride(LiveOpsKeys.UpdateMinVersion, "1.4");
            s.RemindLater();
            Assert.IsTrue(s.ShouldPrompt, "a required update cannot be postponed");
        }
    }

    public sealed class NotificationServiceTests
    {
        private sealed class Provider : INotificationProvider
        {
            public readonly Dictionary<string, ScheduledNotification> Scheduled = new();
            public string Opened;
            public int Requests;
            public NotificationPermission Permission { get; set; } = NotificationPermission.Allowed;
            public void Initialize(NotificationsConfig config) { }
            public UniTask<bool> RequestPermissionAsync(CancellationToken ct) { Requests++; return UniTask.FromResult(true); }
            public void Schedule(ScheduledNotification n) => Scheduled[n.Id] = n;
            public void Cancel(string id) => Scheduled.Remove(id);
            public string GetOpenedData() => Opened;
        }

        private Provider _provider;
        private NotificationsConfig _config;
        private FakeCalendar _time;
        private FakeSession _session;
        private FakeAnalytics _events;
        private RemoteConfigService _remote;
        private MemoryStore _store;

        [SetUp]
        public void SetUp()
        {
            _provider = new Provider();
            _time = new FakeCalendar();
            _session = new FakeSession { SessionCount = 4 };
            _events = new FakeAnalytics();
            _remote = new RemoteConfigService(null, null, null, new FakeClock());
            _store = new MemoryStore();
            _config = new NotificationsConfig();
            _config.ReturnNotifications.Add(new ReturnNotification { Id = "day1", Title = "Hi", Bodies = { "a", "b", "c" }, HoursAfterLeaving = 24 });
            _config.ReturnNotifications.Add(new ReturnNotification { Id = "off", Bodies = { "x" }, Enabled = false });
            _config.ReturnNotifications.Add(new ReturnNotification { Id = "empty" });
        }

        private NotificationService Start()
        {
            var analytics = new AnalyticsService(new[] { _events });
            analytics.InitializeAsync(FakeConsent.Yes).GetAwaiter().GetResult();
            var s = new NotificationService(_provider, _config, _session, _store, _time, _remote, analytics);
            s.OnServicesStarted();
            return s;
        }

        [Test]
        public void ScheduledWhenLeavingAndCancelledOnReturn()
        {
            NotificationService s = Start();
            Assert.AreEqual(0, _provider.Requests, "the game decides when to ask");
            s.OnPause(true);
            Assert.AreEqual(1, _provider.Scheduled.Count);
            Assert.AreEqual("b", _provider.Scheduled["day1"].Body, "variant of session 4");
            Assert.AreEqual(_time.UtcNow.AddHours(24), _provider.Scheduled["day1"].FireTimeUtc);
            s.OnPause(false);
            Assert.IsEmpty(_provider.Scheduled);
        }

        [Test]
        public void NothingIsScheduledWithoutPermissionOrWhenSwitchedOff()
        {
            NotificationService s = Start();
            _provider.Permission = NotificationPermission.NotAsked;
            s.OnPause(true);
            _provider.Permission = NotificationPermission.Allowed;
            _remote.SetOverride(LiveOpsKeys.NotificationsEnabled, "false");
            s.OnPause(true);
            _remote.SetOverride(LiveOpsKeys.NotificationsEnabled, null);
            s.EnabledByPlayer = false;
            s.OnPause(true);
            Assert.IsFalse(Start().EnabledByPlayer, "saved");
            Assert.IsEmpty(_provider.Scheduled);
            s.EnabledByPlayer = true;
            s.OnPause(true);
            Assert.AreEqual(1, _provider.Scheduled.Count);
        }

        // Leaves at 12:00 UTC on January 10.
        [TestCase(24, 0, "2026-01-11 12:00")]
        [TestCase(10, 0, "2026-01-11 09:00")] // 22:00 -> next morning
        [TestCase(18, 0, "2026-01-11 09:00")] // 06:00 -> same morning
        [TestCase(9, 0, "2026-01-11 09:00")] // 21:00 is already outside
        [TestCase(10, 7, "2026-01-11 02:00")] // 05:00 local -> 09:00 local
        public void QuietHours(int hours, int offset, string expectedUtc)
        {
            var n = new ReturnNotification { HoursAfterLeaving = hours };
            DateTime at = NotificationService.FireTime(_time.UtcNow, TimeSpan.FromHours(offset), n);
            Assert.AreEqual(expectedUtc, at.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture));
            Assert.AreEqual(DateTimeKind.Utc, at.Kind);
        }

        [Test]
        public void OpeningIsReportedOncePerTap()
        {
            _provider.Opened = "day1|1";
            NotificationService s = Start();
            Assert.AreEqual("day1", s.OpenedFrom);
            s.OnPause(true);
            s.OnPause(false);
            Assert.AreEqual(1, _events.Events.FindAll(e => e == "notification_open").Count);
            _provider.Opened = "day1|2";
            s.OnPause(true);
            s.OnPause(false);
            Assert.AreEqual(2, _events.Events.FindAll(e => e == "notification_open").Count);
        }

        [Test]
        public void WorksWithoutAProvider()
        {
            var s = new NotificationService(null, _config, _session, _store, _time);
            s.OnServicesStarted();
            s.OnPause(true);
            s.OnPause(false);
            Assert.AreEqual(NotificationPermission.Denied, s.Permission);
            Assert.IsFalse(s.RequestPermissionAsync().GetAwaiter().GetResult());
        }
    }

    public sealed class ConnectivityServiceTests
    {
        private sealed class Probe : IConnectivityProbe
        {
            public bool Answer = true;
            public int Count;
            public UniTask<bool> ProbeAsync(CancellationToken ct) { Count++; return UniTask.FromResult(Answer); }
        }

        private FakeClock _clock;
        private Probe _probe;
        private bool _network;
        private List<bool> _changes;
        private ConnectivityConfig _config;

        [SetUp]
        public void SetUp()
        {
            _clock = new FakeClock();
            _probe = new Probe();
            _network = true;
            _changes = new List<bool>();
            _config = new ConnectivityConfig();
        }

        private ConnectivityService Start()
        {
            var s = new ConnectivityService(_config, () => _network, _probe, _clock);
            s.Changed += _changes.Add;
            s.OnServicesStarted();
            return s;
        }

        [Test]
        public void OneRequestWhileOnlineIsEnough()
        {
            using ConnectivityService s = Start();
            _clock.Advance(600);
            Assert.AreEqual(1, _probe.Count);
            Assert.IsTrue(s.IsOnline);
            Assert.IsEmpty(_changes);
        }

        [Test]
        public void ShortGapIsIgnoredAndALongOneIsReportedOnce()
        {
            using ConnectivityService s = Start();
            _clock.Advance(10);
            _network = false;
            _clock.Advance(3);
            _network = true;
            _clock.Advance(10);
            Assert.IsEmpty(_changes);

            _network = false;
            _clock.Advance(60);
            CollectionAssert.AreEqual(new[] { false }, _changes);
            _network = true;
            _clock.Advance(2);
            CollectionAssert.AreEqual(new[] { false, true }, _changes);
        }

        [Test]
        public void WifiWithoutInternetIsOfflineAndRecovers()
        {
            _probe.Answer = false;
            using ConnectivityService s = Start();
            _clock.Advance(10);
            Assert.IsFalse(s.IsOnline);
            int before = _probe.Count;
            _clock.Advance(60);
            Assert.That(_probe.Count - before, Is.InRange(5, 7), "every ten seconds");
            _probe.Answer = true;
            _clock.Advance(12);
            CollectionAssert.AreEqual(new[] { false, true }, _changes);
        }

        [Test]
        public void TryAgainAnswersAtOnce()
        {
            using ConnectivityService s = Start();
            _probe.Answer = false;
            Assert.IsFalse(s.CheckNowAsync().GetAwaiter().GetResult());
            Assert.IsFalse(s.IsOnline);
            _probe.Answer = true;
            Assert.IsTrue(s.CheckNowAsync().GetAwaiter().GetResult());
            CollectionAssert.AreEqual(new[] { false, true }, _changes);
        }

        [Test]
        public void DisposedServiceStopsAsking()
        {
            ConnectivityService s = Start();
            s.Dispose();
            _clock.Advance(600);
            Assert.AreEqual(0, _probe.Count);
        }
    }

    public sealed class LiveOpsInstallTests
    {
        [Test]
        public void EverythingResolvesAndStartsWithTheOtherServices()
        {
            using var c = new ServiceContainer();
            var analytics = new FakeAnalytics();
            c.RegisterInstance<IServicesStore>(new MemoryStore());
            c.RegisterInstance<IServicesClock>(new FakeClock());
            c.RegisterInstance<ILiveOpsTime>(new FakeCalendar());
            c.RegisterCollectionItem<IAnalyticsProvider>(_ => analytics);
            c.Install(new GameServicesInstaller());
            Assert.IsTrue(c.Resolve<GameServicesBoot>().RunAsync().GetAwaiter().GetResult().Succeeded);
            Assert.IsTrue(c.Resolve<ISessionService>().IsFirstLaunch);
            Assert.AreEqual(AppUpdateState.None, c.Resolve<IAppUpdateService>().State);
            Assert.IsNotNull(c.Resolve<IReviewService>());
            Assert.IsNotNull(c.Resolve<IConnectivityService>());
            Assert.IsTrue(c.Resolve<INotificationService>().RequestPermissionAsync().GetAwaiter().GetResult(), "simulated in the Editor");
        }
    }
}
