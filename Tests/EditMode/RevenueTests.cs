using System;
using System.Collections.Generic;
using Cysharp.Threading.Tasks;
using NUnit.Framework;

namespace GameCore.Services.Tests
{
    public sealed class RevenueTests
    {
        private FakeClock _clock;
        private FakeAds _provider;
        private FakeAnalytics _events;
        private AnalyticsService _analytics;
        private RemoteConfigService _remote;
        private MemoryStore _store;
        private AdsConfig _config;
        private AdsService _ads;

        [SetUp]
        public void SetUp()
        {
            _clock = new FakeClock();
            _provider = new FakeAds();
            _events = new FakeAnalytics();
            _store = new MemoryStore();
            _remote = new RemoteConfigService(null, null, null, _clock);
            _analytics = new AnalyticsService(new[] { _events });
            _analytics.InitializeAsync(FakeConsent.Yes).GetAwaiter().GetResult();
            _config = new AdsConfig { InterstitialIntervalSeconds = 0, InterstitialStartLevel = 0, FirstInterstitialDelaySeconds = 0 };
            _ads = new AdsService(_provider, _config, _clock, null, _remote, _analytics);
        }

        [TearDown]
        public void TearDown() => _ads.Dispose();

        private void Start() => _ads.InitializeAsync(FakeConsent.Yes).GetAwaiter().GetResult();

        private AdResult Interstitial(string placement = "end")
        {
            var task = _ads.ShowInterstitialAsync(placement);
            if (task.Status == UniTaskStatus.Pending) _provider.Show.TrySetResult(new AdShowOutcome(true, false));
            return task.GetAwaiter().GetResult();
        }

        // ------------------------------------------------------------------------------------------ parameters

        [Test]
        public void CommonParametersAreAddedToEveryEvent()
        {
            _analytics.SetCommonParameter(new AnalyticsParam("screen", "home"));
            _ads.PlayerLevel = 4;
            _analytics.Log("open");
            Assert.AreEqual("screen=home player_level=4", _events.Last["open"]);
            _analytics.SetCommonParameter(new AnalyticsParam("screen", "shop"));
            _analytics.Log("open", new AnalyticsParam("player_level", 9));
            Assert.AreEqual("player_level=9 screen=shop", _events.Last["open"], "the event's own value wins");
            _analytics.RemoveCommonParameter("screen");
            _analytics.Log("open");
            Assert.AreEqual("player_level=4", _events.Last["open"]);
        }

        [Test]
        public void ShortFormKeepsEveryType()
        {
            _analytics.Log("a", ("text", "win"), ("int", 12), ("long", 5000000000L), ("float", 0.5f), ("double", 94.25), ("yes", true), ("no", false));
            Assert.AreEqual("text=win int=12 long=5000000000 float=0.5 double=94.25 yes=1 no=0", _events.Last["a"]);
            AnalyticsParam whole = ("n", 3), part = ("n", 3f);
            Assert.AreEqual(AnalyticsValueKind.Integer, whole.Kind);
            Assert.AreEqual(AnalyticsValueKind.Number, part.Kind);
            _analytics.LevelComplete(12, 94.5f, 3, ("score", 15400), ("boosters", 2));
            Assert.AreEqual("level=12 duration_sec=94.5 stars=3 score=15400 boosters=2", _events.Last["level_complete"]);
            _analytics.LevelStart(12);
            Assert.AreEqual("level=12 attempt=1", _events.Last["level_start"]);
            _analytics.SetCommonParameter(("mode", "hard"));
            _analytics.Log("b");
            StringAssert.Contains("mode=hard", _events.Last["b"]);
        }

        [Test]
        public void DictionaryForm()
        {
            _analytics.Log("stage_result", new EventParams
            {
                ["stage"] = 5,
                ["win"] = true,
                ["weapon"] = "shotgun",
                ["accuracy"] = 0.5f,
                ["format"] = AdFormat.Rewarded
            });
            Assert.AreEqual("stage=5 win=1 weapon=shotgun accuracy=0.5 format=Rewarded", _events.Last["stage_result"]);
            _analytics.Log("plain", new Dictionary<string, object> { { "n", 5000000000L } });
            Assert.AreEqual("n=5000000000", _events.Last["plain"]);

            UnityEngine.TestTools.LogAssert.Expect(UnityEngine.LogType.Error, new System.Text.RegularExpressions.Regex("'list' is left out"));
            UnityEngine.TestTools.LogAssert.Expect(UnityEngine.LogType.Error, new System.Text.RegularExpressions.Regex("'nothing' is left out, it is null"));
            _analytics.Log("bad", new EventParams { ["ok"] = 1, ["list"] = new int[2], ["nothing"] = null });
            Assert.AreEqual("ok=1", _events.Last["bad"], "the event itself is still sent");

            _analytics.SetCommonParameters(new EventParams { ["mode"] = "hard", ["chapter"] = 2 });
            _analytics.Log("empty");
            Assert.AreEqual("mode=hard chapter=2", _events.Last["empty"]);
        }

        [Test]
        public void QueuedEventsKeepTheValuesOfTheirMoment()
        {
            var events = new FakeAnalytics();
            var service = new AnalyticsService(new[] { events });
            service.SetCommonParameter(new AnalyticsParam("player_level", 1));
            service.Log("start");
            service.SetCommonParameter(new AnalyticsParam("player_level", 2));
            service.InitializeAsync(FakeConsent.Yes).GetAwaiter().GetResult();
            Assert.AreEqual("player_level=1", events.Last["start"]);
        }

        [Test]
        public void PurchaseEventsCarryProductAndPrice()
        {
            var store = new FakeStore();
            using var iap = new IapService(store, new[] { new IapProduct { Id = "gems", GooglePlayId = "com.x.gems", AppStoreId = "com.x.gems" } }, _store, _clock, null, _analytics);
            iap.SetDelivery((_, _) => UniTask.FromResult(true));
            iap.InitializeAsync().GetAwaiter().GetResult();
            iap.PurchaseAsync("gems").Forget();
            Assert.AreEqual("product=gems product_type=consumable price=1.99 currency=USD", _events.Last["iap_start"]);
            store.Fail("com.x.gems", IapStatus.Cancelled);
            StringAssert.EndsWith("reason=cancelled", _events.Last["iap_fail"]);
            iap.PurchaseAsync("gems").Forget();
            store.Send("com.x.gems", "t1");
            StringAssert.StartsWith("product=gems", _events.Last["iap_success"]);
        }

        // ------------------------------------------------------------------------------------------ slow SDKs

        [Test]
        public void SlowAnalyticsSdkStartsAfterTheLoadingScreenAndGetsItsEvents()
        {
            var slow = new FakeAnalytics { SlowInit = new UniTaskCompletionSource() };
            var fast = new FakeAnalytics();
            var service = new AnalyticsService(new[] { slow, fast });
            using var boot = new System.Threading.CancellationTokenSource();
            service.Log("app_start");
            var init = service.InitializeAsync(FakeConsent.Yes, boot.Token);
            CollectionAssert.AreEqual(new[] { "app_start" }, fast.Events, "a fast SDK does not wait for a slow one");
            boot.Cancel(); // the boot step ran out of time
            Assert.Throws<OperationCanceledException>(() => init.GetAwaiter().GetResult());
            service.Log("level_start");
            slow.SlowInit.TrySetResult();
            CollectionAssert.AreEqual(new[] { "app_start", "level_start" }, slow.Events);
            Assert.AreEqual(1, slow.Inits);
        }

        [Test]
        public void RefusingWhileTheSdkStartsSendsNothing()
        {
            var slow = new FakeAnalytics { SlowInit = new UniTaskCompletionSource() };
            var service = new AnalyticsService(new[] { slow });
            service.InitializeAsync(FakeConsent.Yes).Forget();
            service.Log("secret");
            service.SetConsent(FakeConsent.No);
            slow.SlowInit.TrySetResult();
            Assert.IsEmpty(slow.Events);
            Assert.IsFalse(slow.Consent.Value.AnalyticsAllowed, "the SDK hears the latest answer");
        }

        private sealed class SlowCrash : ICrashProvider
        {
            public readonly UniTaskCompletionSource Done = new();
            public bool? Collecting;
            public UniTask InitializeAsync(System.Threading.CancellationToken ct) => Done.Task.AttachExternalCancellation(ct);
            public void SetCollectionEnabled(bool enabled) => Collecting = enabled;
            public void Log(string breadcrumb) { }
            public void SetKey(string key, string value) { }
            public void RecordException(Exception exception) { }
            public void SetUserId(string userId) { }
        }

        [Test]
        public void SlowCrashSdkStillStartsAndKeepsTheLatestAnswer()
        {
            var sdk = new SlowCrash();
            using var crash = new CrashService(sdk);
            using var boot = new System.Threading.CancellationTokenSource();
            var init = crash.InitializeAsync(boot.Token);
            boot.Cancel();
            Assert.Throws<OperationCanceledException>(() => init.GetAwaiter().GetResult());
            crash.SetCollectionEnabled(false);
            sdk.Done.TrySetResult();
            Assert.IsTrue(crash.IsActive);
            Assert.IsFalse(sdk.Collecting.Value);
        }

        [Test]
        public void AdSdkThatNeverAnswersIsAskedAgain()
        {
            _provider.NeverAnswer = true;
            Start();
            _provider.NeverAnswer = false;
            Assert.IsFalse(_ads.CanShow(AdFormat.Interstitial, "end"));
            _clock.Advance(100);
            Assert.IsTrue(_ads.CanShow(AdFormat.Interstitial, "end"));
        }

        // ---------------------------------------------------------------------------------------- level rules

        [TestCase("3:90:2;10:60:1", true)]
        [TestCase(" 3 : 90.5 ; ", true)]
        [TestCase("", false)]
        [TestCase("3", false)]
        [TestCase("a:90", false)]
        [TestCase("3:-1", false)]
        [TestCase("3:90:x", false)]
        public void ScheduleText(string text, bool valid)
        {
            var rules = new List<AdLevelRule>();
            Assert.AreEqual(valid, AdLevelRule.TryParse(text, rules));
            Assert.AreEqual(valid, rules.Count > 0);
        }

        [Test]
        public void LevelRulesSetIntervalAndLevelCount()
        {
            _config.LevelRules.Add(new AdLevelRule { FromLevel = 10, IntervalSeconds = 20, EveryLevels = 1 });
            _config.LevelRules.Add(new AdLevelRule { FromLevel = 0, IntervalSeconds = 100, EveryLevels = 2 });
            Start();
            _ads.PlayerLevel = 1;
            _ads.LevelFinished();
            Assert.AreEqual(AdBlockReason.MoreLevelsFirst, _ads.GetBlockReason(AdFormat.Interstitial, "end"));
            _ads.LevelFinished();
            Assert.AreEqual(AdResultStatus.Shown, Interstitial().Status);

            _ads.LevelFinished();
            _ads.LevelFinished();
            _clock.Advance(50);
            Assert.AreEqual(AdBlockReason.Cooldown, _ads.GetBlockReason(AdFormat.Interstitial, "end"));
            _ads.PlayerLevel = 10;
            Assert.IsTrue(_ads.CanShow(AdFormat.Interstitial, "end"), "the next rule is shorter");

            _remote.SetOverride(RemoteKeys.AdSchedule, "0:500:0");
            Assert.AreEqual(AdBlockReason.Cooldown, _ads.GetBlockReason(AdFormat.Interstitial, "end"), "remote replaces the settings");
            _remote.SetOverride(RemoteKeys.AdSchedule, "garbage");
            Assert.IsTrue(_ads.CanShow(AdFormat.Interstitial, "end"), "bad text falls back to the settings");
        }

        [Test]
        public void InterstitialInsteadOfRewardedIsOffByDefault()
        {
            Start();
            _provider.Ready[(int)AdFormat.Rewarded] = false;
            _provider.FailLoads = 100;
            Assert.AreEqual(AdBlockReason.NotLoaded, _ads.GetBlockReason(AdFormat.Rewarded, "x"));

            _config.RewardWithInterstitial = true;
            var show = _ads.ShowRewardedAsync("x");
            Assert.IsFalse(_provider.Ready[(int)AdFormat.Interstitial], "the interstitial was used");
            _provider.Show.TrySetResult(new AdShowOutcome(true, false));
            Assert.IsTrue(show.GetAwaiter().GetResult().Rewarded);
        }

        // ------------------------------------------------------------------------------------------ ad breaks

        [Test]
        public void AdBreakCountsDownThenShowsAndStartsOver()
        {
            var config = new AdBreakConfig { Enabled = true, IntervalSeconds = 60, CountdownSeconds = 3 };
            using var breaks = new AdBreakService(_ads, config, _remote, _clock);
            var ticks = new List<int>();
            breaks.Countdown += ticks.Add;
            Start();
            breaks.Start();
            _clock.Advance(30);
            breaks.Hold = true;
            _clock.Advance(500);
            Assert.IsEmpty(ticks, "a boss fight is not interrupted");
            breaks.Hold = false;
            _clock.Advance(33);
            CollectionAssert.AreEqual(new[] { 3, 2, 1, 0 }, ticks);
            Assert.IsTrue(_ads.IsShowing);
            _provider.Show.TrySetResult(new AdShowOutcome(true, false));
            Assert.AreEqual(60f, breaks.SecondsUntilBreak, 1f);
            breaks.Stop();
            _clock.Advance(1000);
            Assert.AreEqual(4, ticks.Count);
        }

        [Test]
        public void AdBreakWaitsWhenNoAdIsAllowedAndStopsTheCountdownOnHold()
        {
            var config = new AdBreakConfig { Enabled = true, IntervalSeconds = 60, CountdownSeconds = 3 };
            using var breaks = new AdBreakService(_ads, config, _remote, _clock);
            var ticks = new List<int>();
            breaks.Countdown += ticks.Add;
            breaks.Start();
            _clock.Advance(120);
            Assert.IsEmpty(ticks, "no countdown without an ad behind it");
            Start();
            _clock.Advance(1);
            Assert.AreEqual(3, ticks[0]);
            breaks.Hold = true;
            _clock.Advance(1);
            Assert.AreEqual(0, ticks[ticks.Count - 1]);
            Assert.IsFalse(_ads.IsShowing);
        }

        // ---------------------------------------------------------------------------------------- experiments

        private static ExperimentDefinition Experiment(float traffic = 100)
        {
            var e = new ExperimentDefinition { Id = "ads", TrafficPercent = traffic };
            e.Variants.Add(new ExperimentVariant { Name = "A" });
            var b = new ExperimentVariant { Name = "B" };
            b.Values.Add(new RemoteConfigEntry { Key = "interstitial_interval", Value = "90" });
            e.Variants.Add(b);
            return e;
        }

        private ExperimentService Run(ExperimentDefinition e, IServicesStore store, string key)
        {
            var service = new ExperimentService(new[] { e }, _remote, _analytics, store, key);
            service.OnServicesStarted();
            return service;
        }

        [Test]
        public void GroupsFollowWeightsAndTraffic()
        {
            var count = new Dictionary<string, int> { ["A"] = 0, ["B"] = 0, [""] = 0 };
            ExperimentDefinition e = Experiment(50);
            e.Variants[1].Weight = 3;
            for (int i = 0; i < 20000; i++) count[ExperimentService.Assign(e, "player" + i)]++;
            Assert.AreEqual(10000, count[""], 400);
            Assert.AreEqual(2500, count["A"], 250);
            Assert.AreEqual(7500, count["B"], 400);
        }

        [Test]
        public void PlayerKeepsTheGroupAndItsValues()
        {
            ExperimentDefinition e = Experiment();
            string key = "p0";
            for (int i = 0; ExperimentService.Assign(e, key) != "B"; i++) key = "p" + i;
            Assert.AreEqual("B", Run(e, _store, key).GetVariant("ads"));
            Assert.AreEqual(90, _remote.GetInt("interstitial_interval", 45));
            Assert.AreEqual(RemoteConfigSource.Experiment, _remote.GetSource("interstitial_interval"));

            e.Variants[1].Weight = 0; // weights change in an update
            Assert.AreEqual("B", Run(e, _store, null).GetVariant("ads"), "kept after a restart");

            _remote.SetOverride(RemoteKeys.ExperimentEnabled("ads"), "false");
            Assert.AreEqual("", Run(e, _store, null).GetVariant("ads"), "stopped remotely");
            Assert.AreEqual(45, _remote.GetInt("interstitial_interval", 45));
        }

        // -------------------------------------------------------------------------------------------- revenue

        [Test]
        public void RevenueIsBatchedAndMilestonesComeOnce()
        {
            var config = new RevenueConfig { RevenueBatchUsd = 0.01, RevenueBatchEvent = "batch" };
            config.Milestones.Add(new RevenueMilestone { EventName = "ltv_002", Usd = 0.02 });
            var tracker = new RevenueTracker(_ads, config, _analytics, _store);
            void Pay(double value, string currency = "USD") => _provider.Pay(new AdRevenue(AdFormat.Rewarded, "x", value, currency));
            int Count(string name) => _events.Events.FindAll(x => x == name).Count;

            Pay(0.004);
            Pay(0.004);
            Assert.AreEqual(0, Count("batch"));
            Pay(5, "VND");
            Pay(0.004);
            Assert.AreEqual(1, Count("batch"));
            Assert.AreEqual(0.012, tracker.TotalAdRevenueUsd, 1e-9);
            Assert.AreEqual(4, tracker.Impressions);
            tracker.Dispose();

            tracker = new RevenueTracker(_ads, config, _analytics, _store); // next launch
            Pay(0.009);
            Pay(0.009);
            Assert.AreEqual(1, Count("ltv_002"));
            Assert.AreEqual(0.030, tracker.TotalAdRevenueUsd, 1e-9);
            tracker.Dispose();
        }
    }
}
