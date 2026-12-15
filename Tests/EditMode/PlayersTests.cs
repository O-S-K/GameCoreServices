using System;
using System.Collections.Generic;
using Cysharp.Threading.Tasks;
using NUnit.Framework;

namespace GameCore.Services.Tests
{
    public sealed class PlayersTests
    {
        private sealed class Source : IAttributionSource
        {
            public event Action<AttributionData> Received;
            public void Send(AttributionData data) => Received?.Invoke(data);
        }

        private sealed class ViewAds : IAdViewControl
        {
            public readonly List<string> Calls = new();
            public void SetViewVisible(AdFormat format, bool visible) => Calls.Add($"{format} {(visible ? "on" : "off")}");
            public float GetViewHeight(AdFormat format) => 120f;
        }

        /// <summary>The normal fake plus the optional view control.</summary>
        private sealed class ControlledAds : IAdsProvider, IAdViewControl
        {
            public readonly FakeAds Inner = new();
            public readonly ViewAds View = new();
            public event Action<AdRevenue> RevenuePaid { add => Inner.RevenuePaid += value; remove => Inner.RevenuePaid -= value; }
            public UniTask InitializeAsync(ConsentState consent, System.Threading.CancellationToken ct) => Inner.InitializeAsync(consent, ct);
            public void SetConsent(ConsentState consent) { }
            public bool Supports(AdFormat format) => Inner.Supports(format);
            public bool IsReady(AdFormat format) => Inner.IsReady(format);
            public UniTask<bool> LoadAsync(AdFormat format, System.Threading.CancellationToken ct) => Inner.LoadAsync(format, ct);
            public UniTask<AdShowOutcome> ShowAsync(AdFormat format, string placement, System.Threading.CancellationToken ct) => Inner.ShowAsync(format, placement, ct);
            public UniTask<bool> ShowViewAsync(AdFormat format, string placement, AdViewLayout layout, System.Threading.CancellationToken ct) => Inner.ShowViewAsync(format, placement, layout, ct);
            public void HideView(AdFormat format) => Inner.HideView(format);
            public void SetViewVisible(AdFormat format, bool visible) => View.SetViewVisible(format, visible);
            public float GetViewHeight(AdFormat format) => View.GetViewHeight(format);
        }

        private FakeClock _clock;
        private MemoryStore _store;
        private FakeAnalytics _events;
        private AnalyticsService _analytics;
        private AdsConfig _config;

        [SetUp]
        public void SetUp()
        {
            _clock = new FakeClock();
            _store = new MemoryStore();
            _events = new FakeAnalytics();
            _analytics = new AnalyticsService(new[] { _events });
            _analytics.InitializeAsync(FakeConsent.Yes).GetAwaiter().GetResult();
            _config = new AdsConfig { InterstitialIntervalSeconds = 0, InterstitialStartLevel = 0, FirstInterstitialDelaySeconds = 0 };
        }

        private AdsService Ads(IAdsProvider provider, int memory = 0)
        {
            var ads = new AdsService(provider, _config, _clock, null, null, _analytics, null, memory);
            ads.InitializeAsync(FakeConsent.Yes).GetAwaiter().GetResult();
            return ads;
        }

        // ---------------------------------------------------------------------------------------- routing

        [TestCase("iap_*", "iap_success", true)]
        [TestCase("iap_*", "ia", false)]
        [TestCase("level_10", "level_1", false)]
        [TestCase("*", "anything", true)]
        [TestCase("", "x", false)]
        public void RoutePatterns(string pattern, string name, bool match) => Assert.AreEqual(match, AnalyticsRoute.Matches(pattern, name));

        [Test]
        public void RoutesDecidePerSdk()
        {
            var fake = new FakeAnalytics();
            var routes = new List<AnalyticsRoute> { new() { Provider = " fake ", Events = { "iap_*", "level_10" } } };
            var service = new AnalyticsService(new IAnalyticsProvider[] { fake }, null, routes);
            service.InitializeAsync(FakeConsent.Yes).GetAwaiter().GetResult();
            foreach (string name in new[] { "level_1", "iap_success", "level_10" }) service.Log(name);
            CollectionAssert.AreEqual(new[] { "iap_success", "level_10" }, fake.Events);

            routes[0].Mode = AnalyticsRouteMode.AllExceptThese;
            service.Log("level_1");
            service.Log("level_10");
            CollectionAssert.AreEqual(new[] { "iap_success", "level_10", "level_1" }, fake.Events);

            routes[0].Provider = "AppsFlyer"; // another SDK's route changes nothing here
            service.Log("level_10");
            Assert.AreEqual(4, fake.Events.Count);
        }

        // ---------------------------------------------------------------------------------------- attribution

        [Test]
        public void InstallSourceIsKeptAndReportedOnce()
        {
            var source = new Source();
            var service = new AttributionService(source, _store, _analytics);
            Assert.IsNull(service.Data);
            source.Send(new AttributionData { Network = "googleadwords_int", Campaign = "VN_puzzle" });
            source.Send(new AttributionData { Network = "googleadwords_int", Campaign = "VN_puzzle" }); // AppsFlyer answers at every start
            Assert.AreEqual(1, _events.Events.FindAll(e => e == "install_source").Count);
            Assert.AreEqual("VN_puzzle", _events.Properties["ua_campaign"]);
            service.Dispose();

            _events.Properties.Clear();
            service = new AttributionService(null, _store, _analytics); // next launch, offline
            service.OnServicesStarted();
            Assert.AreEqual("googleadwords_int", _events.Properties["ua_network"]);
            Assert.AreEqual(1, _events.Events.FindAll(e => e == "install_source").Count);
        }

        [Test]
        public void OrganicPlayersAreNamed()
        {
            var source = new Source();
            _ = new AttributionService(source, _store, _analytics);
            source.Send(new AttributionData { IsOrganic = true });
            Assert.AreEqual("organic", _events.Properties["ua_network"]);
        }

        // ---------------------------------------------------------------------------------------- stats

        [Test]
        public void ActiveDaysCountCalendarDaysOnce()
        {
            var time = new FakeCalendar { UtcNow = new DateTime(2026, 1, 10, 16, 30, 0, DateTimeKind.Utc), LocalOffset = TimeSpan.FromHours(7) };
            Assert.AreEqual(1, new PlayerStats(_store, time, "low").ActiveDays);
            time.UtcNow = time.UtcNow.AddMinutes(20);
            Assert.AreEqual(1, new PlayerStats(_store, time, "low").ActiveDays);
            time.UtcNow = time.UtcNow.AddMinutes(20); // past midnight in Vietnam, still the 10th in UTC
            Assert.AreEqual(2, new PlayerStats(_store, time, "low").ActiveDays);
            time.UtcNow = time.UtcNow.AddDays(-5);
            Assert.AreEqual(2, new PlayerStats(_store, time, "low").ActiveDays, "clock set back");
        }

        [Test]
        public void AdsAndPurchasesBecomeUserProperties()
        {
            var provider = new FakeAds();
            using AdsService ads = Ads(provider);
            var shop = new FakeStore();
            using var iap = new IapService(shop, new[] { new IapProduct { Id = "gems" } }, _store, _clock);
            iap.SetDelivery((_, _) => UniTask.FromResult(true));
            iap.InitializeAsync().GetAwaiter().GetResult();
            using var stats = new PlayerStats(_store, new FakeCalendar(), "high", _analytics, null, ads, iap);
            stats.OnServicesStarted();
            Assert.AreEqual("high", _events.Properties["device_tier"]);

            ads.ShowRewardedAsync("x").Forget();
            provider.Show.TrySetResult(new AdShowOutcome(true, true));
            ads.ShowInterstitialAsync("x").Forget();
            provider.Show.TrySetResult(new AdShowOutcome(true, false));
            ads.ShowInterstitialAsync("x").Forget();
            provider.Show.TrySetResult(new AdShowOutcome(false, false, "broken"));
            Assert.AreEqual("2", _events.Properties["ads_watched"]);
            Assert.AreEqual("1", _events.Properties["rewarded_watched"]);

            shop.Send("gems", "t1");
            shop.Send("gems", "t2", restored: true);
            Assert.AreEqual("1", _events.Properties["iap_count"]);
        }

        // ---------------------------------------------------------------------------------------- ad events

        [Test]
        public void AdEventsShowWhereRevenueIsLost()
        {
            var provider = new FakeAds { FailLoads = 6 }; // both formats fail three times
            using AdsService ads = Ads(provider);
            ads.ShowRewardedAsync("revive").GetAwaiter().GetResult();
            Assert.AreEqual("ad_format=rewarded placement=revive", _events.Last["ad_not_ready"]);
            Assert.AreEqual("ad_format=rewarded reason=no ad", _events.Last["ad_load_failed"]);
            _clock.Advance(30);
            Assert.AreEqual(2, _events.Events.FindAll(e => e == "ad_load_failed").Count, "once per format, not per retry");
            StringAssert.EndsWith("tries=4", _events.Last["ad_loaded"]);

            ads.ShowRewardedAsync("revive").Forget();
            _clock.Advance(12);
            provider.Show.TrySetResult(new AdShowOutcome(true, false));
            Assert.AreEqual("ad_format=rewarded placement=revive watch_sec=12 rewarded=0", _events.Last["ad_closed"]);
            ads.ShowView(AdFormat.Banner, "home");
            Assert.AreEqual("ad_format=banner placement=home", _events.Last["ad_view"]);
        }

        [Test]
        public void DetailedAdEventsCanBeSwitchedOff()
        {
            _config.DetailedEvents = false;
            var provider = new FakeAds();
            using AdsService ads = Ads(provider);
            ads.ShowRewardedAsync("x").Forget();
            provider.Show.TrySetResult(new AdShowOutcome(true, true));
            CollectionAssert.AreEqual(new[] { "ad_show", "ad_reward" }, _events.Events);
        }

        // ---------------------------------------------------------------------------------------- banner helpers

        [Test]
        public void PopupsHideTheBannerWithoutLoadingItAgain()
        {
            var provider = new ControlledAds();
            using AdsService ads = Ads(provider);
            Assert.AreEqual(0f, ads.GetViewHeight(AdFormat.Banner));
            ads.ShowView(AdFormat.Banner, "home");
            Assert.AreEqual(120f, ads.GetViewHeight(AdFormat.Banner));

            IDisposable shop = ads.HideViewsWhile(), confirm = ads.HideViewsWhile();
            Assert.IsFalse(ads.IsViewVisible(AdFormat.Banner));
            Assert.AreEqual(0f, ads.GetViewHeight(AdFormat.Banner));
            shop.Dispose();
            shop.Dispose(); // a second call must not count
            Assert.IsFalse(ads.IsViewVisible(AdFormat.Banner), "the other popup is still open");
            confirm.Dispose();
            Assert.IsTrue(ads.IsViewVisible(AdFormat.Banner));
            CollectionAssert.AreEqual(new[] { "Banner off", "Banner on" }, provider.View.Calls);
            Assert.AreEqual(1, provider.Inner.ViewLoads);
        }

        [Test]
        public void BannerAskedForDuringAPopupComesAfterIt()
        {
            var provider = new ControlledAds();
            using AdsService ads = Ads(provider);
            IDisposable popup = ads.HideViewsWhile();
            ads.ShowView(AdFormat.Banner, "home");
            _clock.Advance(2);
            Assert.AreEqual(0, provider.Inner.ViewLoads);
            popup.Dispose();
            _clock.Advance(1);
            Assert.IsTrue(ads.IsViewVisible(AdFormat.Banner));
        }

        [Test]
        public void SdkWithoutViewControlLoadsTheBannerAgain()
        {
            var provider = new FakeAds();
            using AdsService ads = Ads(provider);
            ads.ShowView(AdFormat.Banner, "home");
            ads.HideViewsWhile().Dispose();
            Assert.IsTrue(ads.IsViewVisible(AdFormat.Banner));
            Assert.AreEqual(2, provider.ViewLoads);
        }

        // ---------------------------------------------------------------------------------------- weak phones

        [Test]
        public void WeakPhonesSkipFormatsAndLoadOneByOne()
        {
            _config.WeakDevice.FormatsOff.Add(AdFormat.Native);
            using (AdsService strong = Ads(new FakeAds(), 6000)) Assert.AreEqual(AdBlockReason.None, strong.GetBlockReason(AdFormat.Native, "x"));

            var provider = new FakeAds { NeverAnswer = true };
            using AdsService weak = Ads(provider, 1900);
            Assert.AreEqual(AdBlockReason.WeakDevice, weak.GetBlockReason(AdFormat.Native, "x"));
            Assert.AreEqual(1, provider.Loads, "the second ad waits for the first");
            provider.NeverAnswer = false;
            _clock.Advance(100); // the first one times out
            Assert.IsTrue(weak.CanShow(AdFormat.Rewarded, "x"));
        }

        [Test]
        public void PreloadOrderIsFollowed()
        {
            _config.PreloadOrder = new List<AdFormat> { AdFormat.Rewarded };
            using AdsService ads = Ads(new FakeAds());
            Assert.AreEqual("ad_format=interstitial load_sec=0 tries=1", _events.Last["ad_loaded"], "rewarded first, the rest after it");
        }
    }
}
