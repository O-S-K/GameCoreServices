using System.Collections.Generic;
using System.Text.RegularExpressions;
using Cysharp.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace GameCore.Services.Tests
{
    public sealed class CallbackTests
    {
        private FakeClock _clock;
        private FakeAds _provider;
        private AdsService _ads;
        private List<AdStatus> _statuses;

        [SetUp]
        public void SetUp()
        {
            _clock = new FakeClock();
            _provider = new FakeAds();
            _provider.Missing.Clear();
            var config = new AdsConfig { InterstitialStartLevel = 0, FirstInterstitialDelaySeconds = 0 };
            foreach (AdFormat format in new[] { AdFormat.Rewarded, AdFormat.Interstitial, AdFormat.AppOpen })
                config.Placements.Add(new AdPlacement { Id = format.ToString(), Format = format });
            _ads = new AdsService(_provider, config, _clock, null);
            _statuses = new List<AdStatus>();
        }

        [TearDown]
        public void TearDown() => _ads.Dispose();

        private void Start() => _ads.InitializeAsync(FakeConsent.Yes).GetAwaiter().GetResult();

        [TestCase(true, true, AdStatus.Rewarded)]
        [TestCase(true, false, AdStatus.Closed)]
        [TestCase(false, false, AdStatus.Failed)]
        public void RewardedReportsOnceWhenTheAdIsClosed(bool shown, bool rewarded, AdStatus expected)
        {
            Start();
            _ads.ShowRewarded("Rewarded", _statuses.Add);
            Assert.IsEmpty(_statuses, "the ad is still open");
            _provider.Show.TrySetResult(new AdShowOutcome(shown, rewarded));
            CollectionAssert.AreEqual(new[] { expected }, _statuses);
        }

        [Test]
        public void BlockedAdsStillReport()
        {
            _ads.ShowRewarded("Rewarded", _statuses.Add);
            _ads.ShowInterstitial("Interstitial", _statuses.Add);
            _ads.ShowAppOpen("AppOpen", 0f, _statuses.Add);
            CollectionAssert.AreEqual(new[] { AdStatus.NotReady, AdStatus.NotReady, AdStatus.NotReady }, _statuses);
        }

        [Test]
        public void InterstitialNeedsNoCallback()
        {
            Start();
            _ads.ShowInterstitial("Interstitial");
            _provider.Show.TrySetResult(new AdShowOutcome(true, false));
            Assert.IsFalse(_ads.IsShowing);
        }

        [Test]
        public void AppOpenWaitsUntilItIsLoaded()
        {
            _ads.ShowAppOpen("AppOpen", 4f, _statuses.Add);
            Assert.IsNull(_provider.Show);
            Start();
            _clock.Advance(0.2);
            Assert.IsNotNull(_provider.Show, "shown as soon as it is loaded");
            _provider.Show.TrySetResult(new AdShowOutcome(true, false));
            CollectionAssert.AreEqual(new[] { AdStatus.Closed }, _statuses);
        }

        [Test]
        public void WrongUseIsLoggedAndStillReports()
        {
            LogAssert.Expect(LogType.Exception, new Regex("ArgumentException"));
            _ads.ShowRewarded("", _statuses.Add);
            CollectionAssert.AreEqual(new[] { AdStatus.Failed }, _statuses);
        }

        [TestCase(IapStatus.Success, BuyStatus.Success)]
        [TestCase(IapStatus.AlreadyOwned, BuyStatus.Success)]
        [TestCase(IapStatus.Deferred, BuyStatus.Pending)]
        [TestCase(IapStatus.PendingDelivery, BuyStatus.Pending)]
        [TestCase(IapStatus.Cancelled, BuyStatus.Cancelled)]
        [TestCase(IapStatus.Failed, BuyStatus.Failed)]
        [TestCase(IapStatus.NotReady, BuyStatus.NotReady)]
        [TestCase(IapStatus.UnknownProduct, BuyStatus.Failed)]
        [TestCase(IapStatus.Busy, BuyStatus.Failed)]
        [TestCase(IapStatus.InvalidReceipt, BuyStatus.Failed)]
        public void EveryPurchaseStatusHasASimpleOne(IapStatus status, BuyStatus expected) =>
            Assert.AreEqual(expected, ServicesCallbacks.ToStatus(new IapResult(status, "x")));

        [Test]
        public void PurchaseReportsAfterTheDelivery()
        {
            var store = new FakeStore();
            using var iap = new IapService(store, new List<IapProduct> { new() { Id = "gems" } }, new MemoryStore(), _clock);
            var log = new List<string>();
            iap.OnGiveItem(purchase => { log.Add("give " + purchase.Product.Id); return UniTask.FromResult(true); });
            iap.InitializeAsync().GetAwaiter().GetResult();

            iap.Purchase("gems", status => log.Add(status.ToString()));
            Assert.IsEmpty(log);
            store.Send("gems", "t1");
            iap.RestorePurchases(ok => log.Add("restore " + ok));
            CollectionAssert.AreEqual(new[] { "give gems", "Success", "restore True" }, log);
        }

        [Test]
        public void AnItemThatCouldNotBeGivenIsTriedAgain()
        {
            var store = new FakeStore();
            using var iap = new IapService(store, new List<IapProduct> { new() { Id = "gems" } }, new MemoryStore(), _clock);
            bool saved = false;
            var statuses = new List<BuyStatus>();
            iap.OnGiveItem(_ => UniTask.FromResult(saved));
            iap.InitializeAsync().GetAwaiter().GetResult();

            iap.Purchase("gems", statuses.Add);
            store.Send("gems", "t1");
            CollectionAssert.AreEqual(new[] { BuyStatus.Pending }, statuses);
            Assert.IsEmpty(store.Confirmed);
            saved = true;
            _clock.Advance(600);
            CollectionAssert.AreEqual(new[] { "t1" }, store.Confirmed);
        }

        [Test]
        public void PrivacyOptionsReportTheNewAnswer()
        {
            ConsentState? answer = null;
            new ConsentService(new FakeConsent { OnForm = _ => UniTask.FromResult(FakeConsent.Yes) }, _clock).ShowPrivacyOptions(state => answer = state);
            Assert.AreEqual(FakeConsent.Yes, answer);
        }
    }
}
