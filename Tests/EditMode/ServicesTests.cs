using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Kernel;
using NUnit.Framework;
using UnityEngine;

namespace GameCore.Services.Tests
{
    public sealed class ConsentServiceTests
    {
        private readonly FakeClock _clock = new();

        [Test]
        public void FormIsShownOnlyWhenRequired()
        {
            var provider = new FakeConsent();
            new ConsentService(provider, new FakeClock()).GatherAsync().GetAwaiter().GetResult();
            Assert.AreEqual(0, provider.Forms);

            provider.OnUpdate = _ => UniTask.FromResult(new ConsentState(ConsentStatus.Required, false, false));
            var service = new ConsentService(provider, new FakeClock());
            Assert.IsTrue(service.GatherAsync().GetAwaiter().GetResult().CanRequestAds);
            Assert.AreEqual(1, provider.Forms);
        }

        [Test]
        public void SdkErrorKeepsAdsOffWithoutThrowing()
        {
            var provider = new FakeConsent { OnUpdate = _ => throw new InvalidOperationException("x") };
            Assert.IsFalse(new ConsentService(provider, _clock).GatherAsync().GetAwaiter().GetResult().CanRequestAds);
        }

        [Test]
        public void OfflineUsesTheAnswerOfAnEarlierSession()
        {
            var provider = new FakeConsent { OnUpdate = _ => throw new InvalidOperationException("offline"), Saved = FakeConsent.Yes };
            Assert.IsTrue(new ConsentService(provider, _clock).GatherAsync().GetAwaiter().GetResult().CanRequestAds);
        }

        [TestCase(ConsentStatus.Obtained, true, "1111111111", true, true, true)]
        [TestCase(ConsentStatus.Obtained, true, "1000000000", true, false, false)]
        [TestCase(ConsentStatus.Obtained, true, "0011001000", false, false, true)]
        [TestCase(ConsentStatus.Obtained, true, "", false, false, false)]
        [TestCase(ConsentStatus.Obtained, true, null, false, false, false)]
        [TestCase(ConsentStatus.NotRequired, false, "", true, true, true)]
        [TestCase(ConsentStatus.Required, true, "1111111111", false, false, false)]
        [TestCase(ConsentStatus.Unknown, false, "", false, false, false)]
        public void TcfChoices(ConsentStatus status, bool gdpr, string purposes, bool analytics, bool userData, bool personalized)
        {
            ConsentState s = TcfConsent.Read(status, true, false, gdpr, purposes);
            Assert.AreEqual((analytics, userData, personalized), (s.AnalyticsAllowed, s.AdUserDataAllowed, s.PersonalizedAdsAllowed));
        }

        [Test]
        public void SlowUpdateTimesOutButTheFormWaitsForThePlayer()
        {
            var never = new UniTaskCompletionSource<ConsentState>();
            var clock = new FakeClock();
            var slow = new ConsentService(new FakeConsent { OnUpdate = _ => never.Task }, clock, updateTimeoutSeconds: 5f).GatherAsync();
            Assert.AreEqual(UniTaskStatus.Pending, slow.Status);
            clock.Advance(5);
            Assert.AreEqual(UniTaskStatus.Succeeded, slow.Status);

            var answer = new UniTaskCompletionSource<ConsentState>();
            clock = new FakeClock();
            var form = new ConsentService(new FakeConsent
            {
                OnUpdate = _ => UniTask.FromResult(new ConsentState(ConsentStatus.Required, false, false)),
                OnForm = _ => answer.Task
            }, clock).GatherAsync();
            clock.Advance(600);
            Assert.AreEqual(UniTaskStatus.Pending, form.Status);
            answer.TrySetResult(FakeConsent.Yes);
            Assert.AreEqual(UniTaskStatus.Succeeded, form.Status);
        }
    }

    public sealed class AnalyticsServiceTests
    {
        [Test]
        public void EventsBeforeInitAreQueuedThenSentInOrder()
        {
            var p = new FakeAnalytics();
            var a = new AnalyticsService(new[] { p });
            a.LevelStart(1);
            a.LevelFail(1, 12f, "no_hp");
            Assert.IsEmpty(p.Events);
            a.InitializeAsync(FakeConsent.Yes).GetAwaiter().GetResult();
            a.LevelStart(2);
            CollectionAssert.AreEqual(new[] { "level_start", "level_fail", "level_start" }, p.Events);
        }

        [Test]
        public void RefusedConsentDropsEventsAndNeverStartsTheSdk()
        {
            var p = new FakeAnalytics();
            var a = new AnalyticsService(new[] { p });
            a.LevelStart(1);
            a.InitializeAsync(FakeConsent.No).GetAwaiter().GetResult();
            a.LevelStart(2);
            Assert.AreEqual(0, p.Inits);

            a.InitializeAsync(FakeConsent.Yes).GetAwaiter().GetResult();
            a.LevelStart(3);
            Assert.AreEqual(1, p.Events.Count, "only events after consent");
            a.SetConsent(FakeConsent.No);
            a.LevelStart(4);
            Assert.AreEqual(1, p.Events.Count);
        }

        [Test]
        public void OneBrokenProviderDoesNotAffectTheOthers()
        {
            var good = new FakeAnalytics();
            var a = new AnalyticsService(new[] { new FakeAnalytics { FailInit = true }, new FakeAnalytics { FailEvents = true }, good });
            a.InitializeAsync(FakeConsent.Yes).GetAwaiter().GetResult();
            a.LevelStart(1);
            Assert.AreEqual(1, good.Events.Count);
        }

        [Test]
        public void RevenueGoesOnlyToProvidersThatWantIt()
        {
            var events = new FakeAnalytics { Features = AnalyticsFeatures.Events };
            var revenue = new FakeAnalytics { Features = AnalyticsFeatures.AdRevenue };
            var a = new AnalyticsService(new[] { events, revenue });
            a.InitializeAsync(FakeConsent.Yes).GetAwaiter().GetResult();
            a.LogAdRevenue(new AdRevenue(AdFormat.Rewarded, "x", 0.02, "USD"));
            a.LevelStart(1);
            Assert.AreEqual(0, events.Ads.Count);
            Assert.AreEqual(1, revenue.Ads.Count);
            Assert.AreEqual(0, revenue.Events.Count);
        }

        [TestCase("level_start", true)]
        [TestCase("1level", false)]
        [TestCase("level start", false)]
        [TestCase("", false)]
        public void EventNames(string name, bool valid) => Assert.AreEqual(valid, AnalyticsService.IsValidName(name));
    }

    public sealed class RemoteConfigServiceTests
    {
        private sealed class Provider : IRemoteConfigProvider
        {
            public Func<UniTask<IReadOnlyDictionary<string, string>>> Fetch;
            public UniTask<IReadOnlyDictionary<string, string>> FetchAsync(CancellationToken ct) => Fetch();
        }

        private static IReadOnlyDictionary<string, string> Values(string v) => new Dictionary<string, string> { ["speed"] = v };
        private static readonly RemoteConfigEntry[] Defaults = { new() { Key = "speed", Value = "1.5" }, new() { Key = "bad", Value = "abc" } };

        [Test]
        public void OfflineUsesDefaultsThenCacheOfTheLastSession()
        {
            var store = new MemoryStore();
            var online = new RemoteConfigService(new Provider { Fetch = () => UniTask.FromResult(Values("2.5")) }, Defaults, store, new FakeClock());
            Assert.AreEqual(1.5f, online.GetFloat("speed"));
            Assert.IsTrue(online.FetchAsync(3f).GetAwaiter().GetResult());
            Assert.AreEqual(2.5f, online.GetFloat("speed"));

            var offline = new RemoteConfigService(new Provider { Fetch = () => throw new Exception("offline") }, Defaults, store, new FakeClock());
            Assert.IsFalse(offline.FetchAsync(3f).GetAwaiter().GetResult());
            Assert.AreEqual(2.5f, offline.GetFloat("speed"));
            Assert.AreEqual(RemoteConfigSource.Cached, offline.GetSource("speed"));
        }

        [Test]
        public void LateAnswerDoesNotChangeThisSessionButIsUsedNextTime()
        {
            var store = new MemoryStore();
            var clock = new FakeClock();
            var answer = new UniTaskCompletionSource<IReadOnlyDictionary<string, string>>();
            var service = new RemoteConfigService(new Provider { Fetch = () => answer.Task }, Defaults, store, clock);
            var fetch = service.FetchAsync(3f);
            clock.Advance(3);
            Assert.IsFalse(fetch.GetAwaiter().GetResult());
            answer.TrySetResult(Values("9"));
            Assert.AreEqual(1.5f, service.GetFloat("speed"));
            Assert.AreEqual(9f, new RemoteConfigService(null, Defaults, store, clock).GetFloat("speed"));
        }

        [Test]
        public void BadValuesFallBackAndOverridesWin()
        {
            var service = new RemoteConfigService(null, Defaults, null, new FakeClock());
            Assert.AreEqual(7, service.GetInt("bad", 7));
            Assert.IsTrue(service.GetBool("bad", true));
            service.SetOverride("speed", "4");
            Assert.AreEqual(4, service.GetInt("speed"));
            service.SetOverride("speed", null);
            Assert.AreEqual(1.5f, service.GetFloat("speed"));
        }
    }

    public sealed class AdsServiceTests
    {
        private FakeClock _clock;
        private FakeAds _provider;
        private FakeAnalytics _events;
        private AdsConfig _config;
        private AdsService _ads;
        private TickRunner _runner;
        private TimeService _time;

        [SetUp]
        public void SetUp()
        {
            _clock = new FakeClock();
            _provider = new FakeAds();
            _events = new FakeAnalytics();
            _config = new AdsConfig { InterstitialIntervalSeconds = 45, InterstitialStartLevel = 3, FirstInterstitialDelaySeconds = 30 };
            _config.Placements.Add(new AdPlacement { Id = "revive", MaxPerSession = 2, CooldownSeconds = 10 });
            var analytics = new AnalyticsService(new[] { _events });
            analytics.InitializeAsync(FakeConsent.Yes).GetAwaiter().GetResult();
            _runner = new TickRunner();
            _time = new TimeService(_runner);
            _ads = new AdsService(_provider, _config, _clock, new AdPauseHandler(_time), null, analytics) { PlayerLevel = 5 };
        }

        [TearDown]
        public void TearDown()
        {
            _ads.Dispose();
            _runner.Dispose();
            Time.timeScale = 1f;
            AudioListener.pause = false;
        }

        private void Start() => _ads.InitializeAsync(FakeConsent.Yes).GetAwaiter().GetResult();

        private AdResult Watch(AdFormat format, string placement, bool rewarded = true)
        {
            var task = format == AdFormat.Rewarded ? _ads.ShowRewardedAsync(placement) : _ads.ShowInterstitialAsync(placement);
            if (task.Status == UniTaskStatus.Pending) _provider.Show.TrySetResult(new AdShowOutcome(true, rewarded));
            return task.GetAwaiter().GetResult();
        }

        [Test]
        public void NothingStartsWithoutConsentAndLaterConsentStartsIt()
        {
            _ads.InitializeAsync(FakeConsent.No).GetAwaiter().GetResult();
            Assert.AreEqual(0, _provider.Inits);
            Assert.AreEqual(AdBlockReason.NotInitialized, _ads.GetBlockReason(AdFormat.Rewarded, "revive"));
            Start();
            Assert.IsTrue(_ads.CanShow(AdFormat.Rewarded, "revive"));
        }

        [Test]
        public void FailedLoadsRetryWithGrowingDelays()
        {
            _ads.NoAds = true; // only the rewarded loop
            _provider.FailLoads = 7;
            Start();
            _clock.Advance(1000);
            CollectionAssert.AreEqual(new[] { 2f, 4f, 8f, 16f, 32f, 64f, 64f }, _clock.Delays);
            Assert.IsTrue(_ads.CanShow(AdFormat.Rewarded, "revive"));
        }

        [Test]
        public void FailedSdkStartIsRetried()
        {
            _provider.FailInits = 1;
            var init = _ads.InitializeAsync(FakeConsent.Yes);
            Assert.IsFalse(_ads.IsInitialized);
            _clock.Advance(2);
            Assert.AreEqual(UniTaskStatus.Succeeded, init.Status);
            Assert.IsTrue(_ads.IsInitialized);
        }

        [Test]
        public void InterstitialRules()
        {
            Start();
            Assert.AreEqual(AdBlockReason.Cooldown, _ads.GetBlockReason(AdFormat.Interstitial, "end"), "first seconds of the session");
            _clock.Advance(30);
            _ads.PlayerLevel = 2;
            Assert.AreEqual(AdBlockReason.LevelTooLow, _ads.GetBlockReason(AdFormat.Interstitial, "end"));
            _ads.PlayerLevel = 3;
            Assert.IsTrue(_ads.CanShow(AdFormat.Interstitial, "end"));

            Watch(AdFormat.Rewarded, "revive");
            Assert.AreEqual(AdBlockReason.Cooldown, _ads.GetBlockReason(AdFormat.Interstitial, "end"), "right after a rewarded ad");
            _clock.Advance(45);
            Assert.AreEqual(AdResultStatus.Shown, Watch(AdFormat.Interstitial, "end").Status);
            Assert.AreEqual(AdBlockReason.Cooldown, _ads.GetBlockReason(AdFormat.Interstitial, "end"));
        }

        [Test]
        public void PlacementCooldownAndSessionLimit()
        {
            Start();
            Assert.IsTrue(Watch(AdFormat.Rewarded, "revive").Rewarded);
            Assert.AreEqual(AdBlockReason.Cooldown, _ads.GetBlockReason(AdFormat.Rewarded, "revive"));
            _clock.Advance(10);
            Watch(AdFormat.Rewarded, "revive");
            _clock.Advance(10);
            Assert.AreEqual(AdBlockReason.SessionLimit, _ads.GetBlockReason(AdFormat.Rewarded, "revive"));
        }

        [Test]
        public void ClosingEarlyGivesNoRewardAndFailureDoesNotUseTheLimit()
        {
            Start();
            var failed = _ads.ShowRewardedAsync("revive");
            _provider.Show.TrySetResult(new AdShowOutcome(false, false, "no fill"));
            Assert.AreEqual(AdResultStatus.Failed, failed.GetAwaiter().GetResult().Status);
            Assert.IsTrue(_ads.CanShow(AdFormat.Rewarded, "revive"));
            Assert.IsFalse(Watch(AdFormat.Rewarded, "revive", rewarded: false).Rewarded);
        }

        [Test]
        public void GameIsPausedDuringTheAdAndThePauseMenuStaysPaused()
        {
            Start();
            var show = _ads.ShowRewardedAsync("revive");
            Assert.IsTrue(_time.IsPaused && AudioListener.pause && Time.timeScale == 0f);
            Assert.AreEqual(AdBlockReason.AnotherAdShowing, _ads.GetBlockReason(AdFormat.Rewarded, "other"));
            _provider.Show.TrySetException(new Exception("crashed"));
            show.GetAwaiter().GetResult();
            Assert.IsTrue(!_time.IsPaused && !AudioListener.pause && Time.timeScale == 1f);

            _time.SetPaused(true);
            Watch(AdFormat.Rewarded, "revive");
            Assert.IsTrue(_time.IsPaused);
        }

        [Test]
        public void DisposingDuringAnAdUnpausesTheGame()
        {
            Start();
            _ads.ShowRewardedAsync("revive").Forget();
            Assert.IsTrue(_time.IsPaused);
            _ads.Dispose();
            Assert.IsTrue(!_time.IsPaused && !AudioListener.pause && Time.timeScale == 1f);
        }

        [Test]
        public void CancelledCallerStillLetsTheAdFinish()
        {
            Start();
            using var cts = new CancellationTokenSource();
            var show = _ads.ShowRewardedAsync("revive", cts.Token);
            cts.Cancel();
            _provider.Show.TrySetResult(new AdShowOutcome(true, true));
            Assert.IsTrue(show.GetAwaiter().GetResult().Rewarded);
        }

        [Test]
        public void ExpiredAdIsLoadedAgain()
        {
            Start();
            _provider.Ready[(int)AdFormat.Rewarded] = false;
            Assert.AreEqual(AdBlockReason.NotLoaded, _ads.GetBlockReason(AdFormat.Rewarded, "revive"));
            Assert.IsTrue(_ads.CanShow(AdFormat.Rewarded, "revive"));
        }

        [Test]
        public void NoAdsKeepsRewarded()
        {
            Start();
            _clock.Advance(100);
            Assert.IsTrue(_ads.ShowBanner("menu"));
            _ads.NoAds = true;
            Assert.AreEqual(1, _provider.BannersHidden);
            Assert.IsFalse(_ads.ShowBanner("menu"));
            Assert.AreEqual(AdBlockReason.NoAdsPurchased, _ads.GetBlockReason(AdFormat.Interstitial, "end"));
            Assert.IsTrue(_ads.CanShow(AdFormat.Rewarded, "revive"));
        }

        [Test]
        public void ViewsRetryUntilHiddenAndNativeIsRefreshed()
        {
            _config.NativeRefreshSeconds = 60;
            Start();
            _clock.Delays.Clear();
            _provider.FailViews = 2;
            Assert.IsTrue(_ads.ShowView(AdFormat.Native, "shop"));
            _clock.Advance(6);
            Assert.AreEqual(1, _provider.BannersShown);
            _clock.Advance(60);
            Assert.AreEqual(2, _provider.BannersShown, "refreshed");
            CollectionAssert.AreEqual(new[] { 2f, 4f, 60f, 60f }, _clock.Delays);
            _provider.Pay(new AdRevenue(AdFormat.Native, null, 0.01, "USD"));
            Assert.AreEqual("shop", _events.Ads[0].Placement);
            _ads.HideView(AdFormat.Native);
            _clock.Advance(600);
            Assert.AreEqual(4, _provider.ViewLoads, "nothing loads after hiding");

            _ads.ShowView(AdFormat.MediumRectangle, "result");
            _clock.Advance(600);
            Assert.AreEqual(5, _provider.ViewLoads, "the SDK refreshes rectangles itself");
            Assert.Throws<ArgumentException>(() => _ads.ShowView(AdFormat.Rewarded, "x"));
        }

        [Test]
        public void FormatWithoutAnAdUnitIsOffAndNeverLoaded()
        {
            _provider.Missing.Add(AdFormat.Interstitial);
            Start();
            Assert.AreEqual(1, _provider.Loads, "rewarded only");
            Assert.AreEqual(AdBlockReason.Disabled, _ads.GetBlockReason(AdFormat.Interstitial, "end"));
            Assert.AreEqual(AdBlockReason.Disabled, _ads.GetBlockReason(AdFormat.AppOpen, "start"));
        }

        [Test]
        public void SplashWaitsForTheAppOpenAdButNotForever()
        {
            _provider.Missing.Clear();
            _ads.NoAds = true;
            Start();
            Assert.IsFalse(_ads.WaitUntilReadyAsync(AdFormat.AppOpen, "start", 3).GetAwaiter().GetResult(), "bought No Ads");
            _provider.FailLoads = 1;
            _ads.NoAds = false; // interstitial fails once, app open loads
            Assert.IsTrue(_ads.WaitUntilReadyAsync(AdFormat.AppOpen, "start", 3).GetAwaiter().GetResult());

            _provider.Ready[(int)AdFormat.AppOpen] = false;
            _provider.FailLoads = 100;
            var wait = _ads.WaitUntilReadyAsync(AdFormat.AppOpen, "start", 3);
            Assert.AreEqual(UniTaskStatus.Pending, wait.Status);
            _clock.Advance(3.2);
            Assert.IsFalse(wait.GetAwaiter().GetResult());
        }

        [Test]
        public void AppOpenOnResumeOnlyAfterReallyLeaving()
        {
            _provider.Missing.Clear();
            _config.AppOpenOnResume = true;
            _config.AppOpenMinAwaySeconds = 10;
            _config.AppOpenIntervalSeconds = 0;
            Start();
            var store = new FakeStore();
            var iap = new IapService(store, new[] { new IapProduct { Id = "gems" } }, new MemoryStore(), _clock);
            iap.InitializeAsync().GetAwaiter().GetResult();
            iap.SetDelivery((_, _) => UniTask.FromResult(true));
            var resume = new AppOpenOnResume(_ads, iap, new ConsentService(new FakeConsent(), _clock), new RemoteConfigService(null, null, null, _clock), _config, _clock);

            bool Leave(double seconds, Action whileAway = null)
            {
                resume.OnPause(true);
                whileAway?.Invoke();
                _clock.Advance(seconds);
                resume.OnPause(false);
                bool shown = _ads.IsShowing;
                if (shown) _provider.Show.TrySetResult(new AdShowOutcome(true, false));
                return shown;
            }

            resume.OnPause(false);
            Assert.IsFalse(_ads.IsShowing, "app start");
            Assert.IsFalse(Leave(5), "too short");
            Assert.IsTrue(Leave(10));

            var buy = iap.PurchaseAsync("gems");
            Assert.IsFalse(Leave(30, () => store.Send("gems", "t1")), "back from the payment window");
            Assert.IsTrue(buy.GetAwaiter().GetResult().IsSuccess);

            var ad = _ads.ShowRewardedAsync("other");
            Assert.IsFalse(Leave(30, () => _provider.Show.TrySetResult(new AdShowOutcome(true, true))), "back from our own ad");
            ad.GetAwaiter().GetResult();

            _ads.HoldAppOpenOnResume = true;
            Assert.IsFalse(Leave(30));
            _ads.HoldAppOpenOnResume = false;
            Assert.IsTrue(Leave(30));
        }

        [Test]
        public void RevenueGetsThePlacementOfTheOpenAd()
        {
            Start();
            _ads.ShowRewardedAsync("revive").Forget();
            _provider.Pay(new AdRevenue(AdFormat.Rewarded, null, 0.03, "USD"));
            Assert.AreEqual("revive", _events.Ads[0].Placement);
            _provider.Show.TrySetResult(new AdShowOutcome(true, true));
        }

        [Test]
        public void RemoteConfigOverridesSettings()
        {
            var remote = new RemoteConfigService(null, null, null, _clock);
            using var ads = new AdsService(_provider, _config, _clock, null, remote) { PlayerLevel = 1 };
            ads.InitializeAsync(FakeConsent.Yes).GetAwaiter().GetResult();
            remote.SetOverride(RemoteKeys.InterstitialStartLevel, "1");
            remote.SetOverride(RemoteKeys.InterstitialFirstDelay, "0");
            Assert.IsTrue(ads.CanShow(AdFormat.Interstitial, "end"));
            remote.SetOverride(RemoteKeys.PlacementEnabled("end"), "false");
            Assert.AreEqual(AdBlockReason.Disabled, ads.GetBlockReason(AdFormat.Interstitial, "end"));
        }
    }

    public sealed class IapServiceTests
    {
        private sealed class Validator : IReceiptValidator
        {
            public ReceiptVerdict Verdict;
            public UniTask<ReceiptVerdict> ValidateAsync(IapPurchase purchase, CancellationToken ct) => UniTask.FromResult(Verdict);
        }

        private static readonly IapProduct[] Products =
        {
            new() { Id = "gems", GooglePlayId = "com.x.gems", AppStoreId = "com.x.gems" },
            new() { Id = "no_ads", Type = IapProductType.NonConsumable, RemovesAds = true }
        };

        private MemoryStore _saves;
        private FakeStore _store;
        private FakeClock _clock;
        private FakeAnalytics _events;
        private int _given;

        [SetUp]
        public void SetUp()
        {
            _saves = new MemoryStore();
            _clock = new FakeClock();
            _events = new FakeAnalytics();
            _given = 0;
        }

        private IapService Create(IReceiptValidator validator = null)
        {
            _store = new FakeStore();
            var analytics = new AnalyticsService(new[] { _events });
            analytics.InitializeAsync(FakeConsent.Yes).GetAwaiter().GetResult();
            var iap = new IapService(_store, Products, _saves, _clock, validator, analytics);
            iap.InitializeAsync().GetAwaiter().GetResult();
            return iap;
        }

        private UniTask<bool> Give(IapPurchase p, CancellationToken ct) { _given++; return UniTask.FromResult(true); }

        [Test]
        public void PurchaseIsDeliveredThenConfirmed()
        {
            var iap = Create();
            iap.SetDelivery((p, _) =>
            {
                Assert.IsEmpty(_store.Confirmed, "not confirmed before delivery");
                Assert.AreEqual("gems", p.Product.Id);
                _given++;
                return UniTask.FromResult(true);
            });
            var buy = iap.PurchaseAsync("gems");
            Assert.AreEqual(IapStatus.Busy, iap.PurchaseAsync("gems").GetAwaiter().GetResult().Status);
            _store.Send("com.x.gems", "t1");
            Assert.IsTrue(buy.GetAwaiter().GetResult().IsSuccess);
            Assert.AreEqual(1, _given);
            CollectionAssert.AreEqual(new[] { "t1" }, _store.Confirmed);
            Assert.AreEqual(1.99, _events.Purchases[0].Price);
        }

        [Test]
        public void PurchaseLeftFromACrashWaitsForTheGameAndIsGivenOnce()
        {
            var iap = Create();
            _store.Send("com.x.gems", "t1");
            _store.Send("com.x.gems", "t1");
            Assert.AreEqual(0, _given, "the save is not loaded yet");
            iap.SetDelivery(Give);
            Assert.AreEqual(1, _given);

            iap = Create(); // next launch: the store did not hear the confirmation
            iap.SetDelivery(Give);
            _store.Send("com.x.gems", "t1");
            Assert.AreEqual(1, _given);
            CollectionAssert.AreEqual(new[] { "t1" }, _store.Confirmed);
        }

        [Test]
        public void FailedDeliveryStaysPendingAndIsRetried()
        {
            var iap = Create();
            bool works = false;
            iap.SetDelivery((p, _) => { if (!works) throw new Exception("disk full"); _given++; return UniTask.FromResult(true); });
            var buy = iap.PurchaseAsync("gems");
            _store.Send("com.x.gems", "t1");
            Assert.AreEqual(IapStatus.PendingDelivery, buy.GetAwaiter().GetResult().Status);
            Assert.IsEmpty(_store.Confirmed);
            works = true;
            _clock.Advance(5);
            Assert.AreEqual(1, _given);
            Assert.AreEqual(1, _store.Confirmed.Count);
        }

        [Test]
        public void ReceiptVerdicts()
        {
            var validator = new Validator { Verdict = ReceiptVerdict.Invalid };
            var iap = Create(validator);
            iap.SetDelivery(Give);
            var buy = iap.PurchaseAsync("gems");
            _store.Send("com.x.gems", "fake");
            Assert.AreEqual(IapStatus.InvalidReceipt, buy.GetAwaiter().GetResult().Status);

            validator.Verdict = ReceiptVerdict.Unavailable;
            _store.Send("com.x.gems", "t2");
            Assert.AreEqual(0, _given);
            validator.Verdict = ReceiptVerdict.Valid;
            _clock.Advance(5);
            Assert.AreEqual(1, _given);
            CollectionAssert.AreEqual(new[] { "t2" }, _store.Confirmed);
        }

        [Test]
        public void RestoreGivesOwnershipWithoutCountingRevenue()
        {
            var iap = Create();
            iap.SetDelivery(Give);
            _store.Send("no_ads", "old", restored: true);
            Assert.IsTrue(iap.IsOwned("no_ads"));
            Assert.IsEmpty(_events.Purchases);
            Assert.AreEqual(IapStatus.AlreadyOwned, iap.PurchaseAsync("no_ads").GetAwaiter().GetResult().Status);
            Assert.IsTrue(Create().IsOwned("no_ads"), "kept after a restart");
        }

        private IapService LaunchWith(params string[] owned)
        {
            var iap = Create();
            iap.SetDelivery(Give);
            _store.SendOwned(owned);
            _store.SendOwned(owned); // asked twice in one launch counts once
            return iap;
        }

        [Test]
        public void RefundIsNoticedAfterThreeLaunchesInARow()
        {
            var iap = Create();
            iap.SetDelivery(Give);
            iap.PurchaseAsync("no_ads").Forget();
            _store.Send("no_ads", "t1");
            _store.SendOwned(); // a list that is older than the purchase
            Assert.IsTrue(iap.HasNoAds);

            Assert.IsTrue(LaunchWith().HasNoAds);
            Assert.IsTrue(LaunchWith().HasNoAds, "could be an error of the store");
            Assert.IsTrue(LaunchWith("no_ads").HasNoAds, "listed again: counting starts over");
            Assert.IsTrue(LaunchWith().HasNoAds);
            Assert.IsTrue(LaunchWith().HasNoAds);
            Assert.IsTrue(Create().HasNoAds, "no answer of the store changes nothing");

            iap = Create();
            iap.SetDelivery(Give);
            int changes = 0;
            iap.OwnershipChanged += () => changes++;
            _store.SendOwned();
            Assert.IsFalse(iap.HasNoAds);
            Assert.AreEqual(1, changes);

            _store.Send("no_ads", "t1", restored: true);
            Assert.IsTrue(iap.HasNoAds, "comes back when the store lists it again");
            Assert.AreEqual(2, changes);
            Assert.AreEqual(1, _given);
        }

        [Test]
        public void StoreThatNeverAnswersDoesNotBlockTheNextPurchase()
        {
            var iap = Create();
            iap.SetDelivery(Give);
            var first = iap.PurchaseAsync("gems");
            _clock.Advance(IapService.StoreAnswerSeconds - 1);
            Assert.IsTrue(iap.IsPurchasing);
            _clock.Advance(1);
            Assert.AreEqual(IapStatus.PendingDelivery, first.GetAwaiter().GetResult().Status);

            var second = iap.PurchaseAsync("gems");
            _clock.Advance(IapService.StoreAnswerSeconds - 1);
            Assert.AreEqual(UniTaskStatus.Pending, second.Status, "has its own time");
            _store.Send("com.x.gems", "late");
            Assert.IsTrue(second.GetAwaiter().GetResult().IsSuccess);
            Assert.AreEqual(1, _given);
        }

        [Test]
        public void FailureWithoutAProductEndsTheCurrentPurchase()
        {
            var iap = Create();
            iap.SetDelivery(Give);
            var buy = iap.PurchaseAsync("gems");
            _store.Fail("", IapStatus.NotReady);
            Assert.AreEqual(IapStatus.NotReady, buy.GetAwaiter().GetResult().Status);
        }

        [Test]
        public void CancelAndUnknownProducts()
        {
            var iap = Create();
            Assert.AreEqual(IapStatus.NotReady, iap.PurchaseAsync("gems").GetAwaiter().GetResult().Status, "no delivery callback");
            iap.SetDelivery(Give);
            Assert.AreEqual(IapStatus.UnknownProduct, iap.PurchaseAsync("nope").GetAwaiter().GetResult().Status);
            var buy = iap.PurchaseAsync("gems");
            _store.Fail("com.x.gems", IapStatus.Cancelled);
            Assert.AreEqual(IapStatus.Cancelled, buy.GetAwaiter().GetResult().Status);
        }
    }

    public sealed class BootTests
    {
        private sealed class CrashSpy : ICrashProvider
        {
            public bool Enabled;
            public readonly List<string> Logs = new();
            public UniTask InitializeAsync(CancellationToken ct) => UniTask.CompletedTask;
            public void SetCollectionEnabled(bool enabled) => Enabled = enabled;
            public void Log(string breadcrumb) => Logs.Add(breadcrumb);
            public void SetKey(string key, string value) { }
            public void RecordException(Exception exception) { }
            public void SetUserId(string userId) { }
        }

        private static ServiceContainer Build(GameServicesSettings settings, FakeConsent consent, FakeAds ads, FakeAnalytics analytics, CrashSpy crash, FakeStore store)
        {
            var c = new ServiceContainer();
            c.Install(new GameServicesInstaller(settings)); // adapters registered afterwards on purpose
            c.RegisterInstance<ILogService>(new LogService(new SilentSink()));
            c.RegisterInstance<IServicesStore>(new MemoryStore());
            c.RegisterInstance<IServicesClock>(new FakeClock());
            c.RegisterInstance<IConsentProvider>(consent);
            c.RegisterInstance<IAdsProvider>(ads);
            c.RegisterInstance<ICrashProvider>(crash);
            c.RegisterInstance<IIapProvider>(store);
            c.RegisterCollectionItem<IAnalyticsProvider>(_ => analytics);
            return c;
        }

        private sealed class SilentSink : ILogSink { public void Write(LogLevel level, string category, string message) { } }

        [Test]
        public void ConsentComesFirstAndEverythingStarts()
        {
            var settings = ScriptableObject.CreateInstance<GameServicesSettings>();
            settings.Products.Add(new IapProduct { Id = "no_ads", Type = IapProductType.NonConsumable, RemovesAds = true });
            var answer = new UniTaskCompletionSource<ConsentState>();
            var consent = new FakeConsent { OnUpdate = _ => UniTask.FromResult(new ConsentState(ConsentStatus.Required, false, false)), OnForm = _ => answer.Task };
            var ads = new FakeAds();
            var analytics = new FakeAnalytics();
            var crash = new CrashSpy();
            var store = new FakeStore();
            using var c = Build(settings, consent, ads, analytics, crash, store);
            c.Validate();

            var boot = c.Resolve<GameServicesBoot>().RunAsync();
            Assert.AreEqual(0, ads.Inits + analytics.Inits, "nothing starts while the form is open");
            answer.TrySetResult(FakeConsent.Yes);
            BootReport report = boot.GetAwaiter().GetResult();
            Assert.IsTrue(report.Succeeded && !report.HasWarnings, report.ToSummaryString());
            Assert.IsTrue(crash.Enabled);
            Assert.AreEqual(1, analytics.Inits);
            Assert.IsTrue(c.Resolve<IAdsService>().IsInitialized);

            c.Resolve<ILogService>().Warn("low hp", "Game");
            Assert.IsTrue(crash.Logs.Exists(l => l.Contains("low hp")));

            c.Resolve<IIapService>().SetDelivery((_, _) => UniTask.FromResult(true));
            store.Send("no_ads", "t1");
            Assert.IsTrue(c.Resolve<IAdsService>().NoAds);
            UnityEngine.Object.DestroyImmediate(settings);
        }

        [Test]
        public void RefusedThenAcceptedInSettings()
        {
            var settings = ScriptableObject.CreateInstance<GameServicesSettings>();
            var consent = new FakeConsent { OnUpdate = _ => UniTask.FromResult(FakeConsent.No) };
            var ads = new FakeAds();
            var analytics = new FakeAnalytics();
            var crash = new CrashSpy();
            using var c = Build(settings, consent, ads, analytics, crash, new FakeStore());
            c.Resolve<GameServicesBoot>().RunAsync().GetAwaiter().GetResult();
            Assert.AreEqual(0, ads.Inits + analytics.Inits);
            Assert.IsFalse(crash.Enabled);

            c.Resolve<IConsentService>().ShowPrivacyOptionsAsync().GetAwaiter().GetResult();
            Assert.IsTrue(c.Resolve<IAdsService>().IsInitialized && crash.Enabled);
            Assert.AreEqual(1, analytics.Inits);
            UnityEngine.Object.DestroyImmediate(settings);
        }

        [Test]
        public void WorksWithoutAnySdkInTheEditor()
        {
            using var c = new ServiceContainer();
            c.RegisterInstance<IServicesStore>(new MemoryStore());
            c.RegisterInstance<ILogService>(new LogService(new SilentSink()));
            c.Install(new GameServicesInstaller());
            Assert.IsTrue(c.Resolve<GameServicesBoot>().RunAsync().GetAwaiter().GetResult().Succeeded);
            Assert.IsTrue(c.Resolve<IAdsService>().IsInitialized);
        }
    }
}
