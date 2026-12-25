using System;
using System.Collections.Generic;
using System.Linq;
using Cysharp.Threading.Tasks;
using GameCore.Kernel;
using NUnit.Framework;
using UnityEngine;

namespace GameCore.Services.Tests
{
    /// <summary>The wall clock: follows the fake clock, plus whatever the player changed in the device settings.</summary>
    internal sealed class FakeUtc : IUtcNow
    {
        public static readonly DateTime Start = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        private readonly FakeClock _clock;
        public TimeSpan Changed;
        public FakeUtc(FakeClock clock) => _clock = clock;
        public DateTime UtcNow => Start.AddSeconds(_clock.Now) + Changed;
    }

    public sealed class SubscriptionTests
    {
        private static readonly IapProduct[] Products =
        {
            new() { Id = "gems" },
            new() { Id = "vip", GooglePlayId = "com.x.vip", AppStoreId = "com.x.vip", Type = IapProductType.Subscription, RemovesAds = true }
        };

        private const double Day = 86400;
        private MemoryStore _saves;
        private FakeClock _clock;
        private FakeUtc _utc;
        private FakeStore _store;
        private List<string> _changes;
        private int _ownership;

        [SetUp]
        public void SetUp()
        {
            _saves = new MemoryStore();
            _clock = new FakeClock();
            _utc = new FakeUtc(_clock);
            _changes = new List<string>();
            _ownership = 0;
        }

        private sealed class FakeValidator : IReceiptValidator
        {
            public ReceiptVerdict Answer;
            public UniTask<ReceiptVerdict> ValidateAsync(IapPurchase purchase, System.Threading.CancellationToken ct) => UniTask.FromResult(Answer);
        }

        [Test]
        public void StoreListAloneIsNotEnoughWhenReceiptsAreChecked()
        {
            var validator = new FakeValidator { Answer = ReceiptVerdict.Invalid };
            var store = new FakeStore();
            var iap = new IapService(store, Products, _saves, _clock, validator, utc: _utc);
            iap.SetDelivery((_, _) => UniTask.FromResult(true));
            iap.InitializeAsync().GetAwaiter().GetResult();
            store.Subscriptions.Add(Vip(30));

            store.RefreshSubscriptions();
            Assert.IsFalse(iap.IsSubscribed("vip"), "no receipt yet");
            store.Send("com.x.vip", "fake", restored: true);
            store.RefreshSubscriptions();
            Assert.IsFalse(iap.IsSubscribed("vip"), "refused receipt");

            validator.Answer = ReceiptVerdict.Valid;
            store.Send("com.x.vip", "real", restored: true);
            Assert.IsTrue(iap.IsSubscribed("vip"));
        }

        private IapService Launch(bool offline = false)
        {
            _store = new FakeStore { Offline = offline };
            var iap = new IapService(_store, Products, _saves, _clock, utc: _utc);
            iap.SubscriptionChanged += id => _changes.Add(id + (iap.IsSubscribed(id) ? "+" : "-"));
            iap.OwnershipChanged += () => _ownership++;
            iap.SetDelivery((_, _) => UniTask.FromResult(true));
            iap.InitializeAsync().GetAwaiter().GetResult();
            return iap;
        }

        private IapSubscription Vip(double days, bool trial = false, bool renewing = true) =>
            new("com.x.vip", _utc.UtcNow.AddDays(days), trial, false, renewing);

        private IapService Subscribe(double days)
        {
            IapService iap = Launch();
            IapSubscription state = Vip(days, trial: true);
            _store.Subscriptions.Add(state);
            _store.SendSubscription("com.x.vip", "t1", state);
            return iap;
        }

        [Test]
        public void BuyingStartsTheSubscriptionAndRemovesAds()
        {
            IapService iap = Subscribe(30);
            Assert.IsTrue(iap.IsSubscribed("vip") && iap.HasNoAds);
            Assert.IsFalse(iap.IsOwned("vip"), "ownership is for permanent products");
            Assert.IsTrue(iap.TryGetSubscription("vip", out IapSubscription s) && s.IsFreeTrial && !s.IsCancelled);
            Assert.AreEqual(30, (s.ExpiresAtUtc - _utc.UtcNow).TotalDays, 0.01);
            CollectionAssert.AreEqual(new[] { "vip+" }, _changes);
            Assert.AreEqual(1, _ownership);
            Assert.AreEqual(IapStatus.AlreadyOwned, iap.PurchaseAsync("vip").GetAwaiter().GetResult().Status);
        }

        [Test]
        public void OfflineLaunchWorksUntilTheEndPlusOneDay()
        {
            Subscribe(30).Dispose();
            _clock.Advance(29 * Day);
            Assert.IsTrue(Launch(offline: true).IsSubscribed("vip"));
            _clock.Advance(1.5 * Day);
            IapService inGrace = Launch(offline: true);
            Assert.IsTrue(inGrace.IsSubscribed("vip"), "the renewal could not be seen yet");
            _changes.Clear();
            _clock.Advance(1 * Day);
            Assert.IsFalse(inGrace.IsSubscribed("vip") || inGrace.HasNoAds);
            CollectionAssert.Contains(_changes, "vip-", "the running game is told");
            Assert.IsFalse(Launch(offline: true).IsSubscribed("vip"));
        }

        [Test]
        public void SettingTheClockBackDoesNotExtendIt()
        {
            Subscribe(10).Dispose();
            IapService iap = Launch(offline: true);
            _clock.Advance(12 * Day);
            Assert.IsFalse(iap.IsSubscribed("vip"));
            iap.Dispose();
            _utc.Changed = TimeSpan.FromDays(-11);
            Assert.IsFalse(Launch(offline: true).IsSubscribed("vip"));
        }

        [Test]
        public void AnEmptyAnswerDoesNotTakeAPaidSubscription()
        {
            Subscribe(30).Dispose();
            _changes.Clear();
            Assert.IsTrue(LaunchWithoutListing().IsSubscribed("vip"));
            IapService iap = LaunchWithoutListing();
            Assert.IsTrue(iap.IsSubscribed("vip"), "could be an error of the store");
            Assert.IsEmpty(_changes);

            _store.Subscriptions.Add(Vip(30));
            _store.RefreshSubscriptions();
            Assert.IsTrue(LaunchWithoutListing().IsSubscribed("vip"), "listed again: counting starts over");
            Assert.IsTrue(LaunchWithoutListing().IsSubscribed("vip"));

            _ownership = 0;
            Assert.IsFalse(LaunchWithoutListing().IsSubscribed("vip"), "refunded");
            Assert.AreEqual(1, _ownership);
            Assert.IsFalse(Launch(offline: true).IsSubscribed("vip"), "also forgotten on the device");
        }

        private IapService LaunchWithoutListing()
        {
            IapService iap = Launch();
            _store.RefreshSubscriptions();
            _store.RefreshSubscriptions(); // asked twice in one launch counts once
            return iap;
        }

        [Test]
        public void ASubscriptionThatIsNotListedEndsWithItsPaidPeriod()
        {
            IapService iap = Subscribe(7);
            _store.Subscriptions.Clear();
            _clock.Advance(7.5 * Day);
            Assert.IsTrue(iap.IsSubscribed("vip"), "one day for a renewal that could not be seen");
            _changes.Clear();
            _clock.Advance(1 * Day);
            Assert.IsFalse(iap.IsSubscribed("vip"));
            CollectionAssert.Contains(_changes, "vip-");
        }

        [Test]
        public void RenewalAndCancellationAreNoticedWhileTheGameIsOpen()
        {
            IapService iap = Subscribe(7);
            _changes.Clear();
            _store.Subscriptions[0] = Vip(37);
            _clock.Advance(8 * Day);
            Assert.IsTrue(iap.TryGetSubscription("vip", out IapSubscription s) && s.ExpiresAtUtc > _utc.UtcNow.AddDays(20));
            Assert.IsNotEmpty(_changes);

            _store.Subscriptions[0] = new IapSubscription("com.x.vip", s.ExpiresAtUtc, isAutoRenewing: false);
            _store.RefreshSubscriptions();
            Assert.IsTrue(iap.TryGetSubscription("vip", out s) && s.IsCancelled, "cancelled, but paid until the end");
            Assert.AreEqual(IapStatus.Failed, Resubscribe(iap), "the store decides about subscribing again");
        }

        private IapStatus Resubscribe(IapService iap)
        {
            var buy = iap.PurchaseAsync("vip");
            _store.Fail("com.x.vip", IapStatus.Failed);
            return buy.GetAwaiter().GetResult().Status;
        }

        [Test]
        public void UnknownEndDateAsksTheStoreAndDoesNotLoop()
        {
            IapService iap = Launch();
            _store.Subscriptions.Add(new IapSubscription("com.x.vip", DateTime.MinValue));
            _store.SendSubscription("com.x.vip", "t1", null);
            Assert.IsTrue(iap.IsSubscribed("vip"));
            Assert.AreEqual(1, _store.Refreshes);
            _store.SendSubscription("com.x.vip", "t1", null);
            Assert.AreEqual(1, _store.Refreshes);
            _clock.Advance(5 * Day);
            Assert.IsTrue(iap.IsSubscribed("vip"), "kept alive by the store's answers");
            _store.Offline = true;
            _clock.Advance(3 * Day);
            Assert.IsFalse(iap.IsSubscribed("vip"));
        }

        [Test]
        public void OffersAreOnlyForSubscriptions()
        {
            IapService iap = Launch();
            _store.SubscriptionOffers["com.x.vip"] = new IapSubscriptionOffer(IapPeriod.Parse("P1M"), IapPeriod.Parse("P3D"));
            _store.SubscriptionOffers["gems"] = default;
            Assert.IsTrue(iap.TryGetSubscriptionOffer("vip", out IapSubscriptionOffer offer) && offer.HasFreeTrial && !offer.HasIntroPrice);
            Assert.AreEqual("3 Days", offer.FreeTrial.ToString());
            Assert.IsFalse(iap.TryGetSubscriptionOffer("gems", out _));
        }

        [TestCase("P1W", 1, IapPeriodUnit.Week)]
        [TestCase("P12M", 12, IapPeriodUnit.Month)]
        [TestCase("P1Y", 1, IapPeriodUnit.Year)]
        [TestCase("", 0, IapPeriodUnit.None)]
        [TestCase("P1Y6M", 0, IapPeriodUnit.None)]
        [TestCase("PXD", 0, IapPeriodUnit.None)]
        public void Periods(string iso, int count, IapPeriodUnit unit) => Assert.AreEqual(new IapPeriod(count, unit), IapPeriod.Parse(iso));
    }

    public sealed class WebReceiptValidatorTests
    {
        [TestCase(200, "{\"valid\":true}", ReceiptVerdict.Valid)]
        [TestCase(200, " { \"reason\" : \"x\", \"valid\" : false } ", ReceiptVerdict.Invalid)]
        [TestCase(200, "{}", ReceiptVerdict.Unavailable)]
        [TestCase(200, "", ReceiptVerdict.Unavailable)]
        [TestCase(200, "<html>valid</html>", ReceiptVerdict.Unavailable)]
        [TestCase(200, "{\"valid\":\"false\"}", ReceiptVerdict.Unavailable)]
        [TestCase(200, "{\"valid\":false", ReceiptVerdict.Unavailable)]
        [TestCase(204, "{\"valid\":true}", ReceiptVerdict.Unavailable)]
        [TestCase(500, "{\"valid\":false}", ReceiptVerdict.Unavailable)]
        public void Answers(int code, string body, ReceiptVerdict expected) => Assert.AreEqual(expected, WebReceiptValidator.Read(code, body));

        [Test]
        public void ReceiptIsNeverSentWithoutEncryption()
        {
            var purchase = new IapPurchase("com.x.gems", "t1", "secret");
            Assert.AreEqual(ReceiptVerdict.Unavailable, new WebReceiptValidator("http://example.com").ValidateAsync(purchase, default).GetAwaiter().GetResult());

            var adapter = ScriptableObject.CreateInstance<ReceiptServerAdapter>();
            foreach (string url in new[] { "", "http://example.com", "example.com/x" })
            {
                adapter.Url = url;
                var problems = new List<ServicesProblem>();
                adapter.Validate(problems);
                Assert.AreEqual(ProblemLevel.Error, problems.Single().Level, url);
            }
            adapter.Url = "https://example.com/receipt";
            var none = new List<ServicesProblem>();
            adapter.Validate(none);
            Assert.IsEmpty(none);
            UnityEngine.Object.DestroyImmediate(adapter);
        }

        [Test]
        public void RequestHoldsEverythingTheServerNeeds()
        {
            string json = WebReceiptValidator.CreateBody(new IapPurchase("com.x.gems", "t\"1", "{\"a\":1}"));
            var back = JsonUtility.FromJson<WebReceiptValidator.Request>(json);
            Assert.AreEqual(("com.x.gems", "t\"1", "{\"a\":1}", "Consumable"), (back.storeProductId, back.transactionId, back.receipt, back.productType));
        }
    }

    public sealed class OfferServiceTests
    {
        private const double Hour = 3600;
        private MemoryStore _saves;
        private FakeClock _clock;
        private FakeUtc _utc;
        private FakeStore _store;
        private FakeAnalytics _events;
        private RemoteConfigService _remote;
        private OffersConfig _config;
        private IapService _iap;
        private List<string> _log;

        [SetUp]
        public void SetUp()
        {
            _saves = new MemoryStore();
            _clock = new FakeClock();
            _utc = new FakeUtc(_clock);
            _config = new OffersConfig { MaxAutoStarted = 1 };
            _config.Offers.Add(new OfferDefinition
            {
                Id = "starter", ProductId = "pack", OriginalProductId = "pack_full", DurationMinutes = 120, CooldownHours = 10, MinLevel = 3, MaxPurchases = 2
            });
            _config.Offers.Add(new OfferDefinition { Id = "weekend", ProductId = "gems", DurationMinutes = 60, CooldownHours = 0, MaxPurchases = 0, AutoStart = false, Priority = 5 });
            _log = new List<string>();
        }

        private OfferService Launch(int level = 5, bool store = true)
        {
            _store = new FakeStore();
            _store.Prices["pack"] = new IapPrice("$4.99", 4.99, "USD");
            _store.Prices["pack_full"] = new IapPrice("$9.99", 9.99, "USD");
            _store.Prices["gems"] = new IapPrice("$1.99", 1.99, "USD");
            _events = new FakeAnalytics();
            var analytics = new AnalyticsService(new[] { _events });
            analytics.InitializeAsync(FakeConsent.Yes).GetAwaiter().GetResult();
            _remote = new RemoteConfigService(null, null, null, _clock);
            var products = new[] { new IapProduct { Id = "pack" }, new IapProduct { Id = "pack_full" }, new IapProduct { Id = "gems" } };
            _iap = new IapService(_store, products, _saves, _clock, utc: _utc);
            _iap.SetDelivery((_, _) => UniTask.FromResult(true));
            var offers = new OfferService(_config, _iap, _saves, _clock, _utc, _remote, analytics);
            offers.Started += o => _log.Add("start " + o.Id);
            offers.Expired += o => _log.Add("expire " + o.Id);
            offers.Purchased += o => _log.Add("buy " + o.Id);
            offers.PlayerLevel = level;
            ((IServicesStarted)offers).OnServicesStarted();
            if (store) _iap.InitializeAsync().GetAwaiter().GetResult();
            return offers;
        }

        [Test]
        public void StartsByItselfWhenStoreAndLevelAllowIt()
        {
            OfferService offers = Launch(level: 1, store: false);
            Assert.AreEqual(OfferBlockReason.LevelTooLow, offers.GetBlockReason("starter"));
            offers.PlayerLevel = 3;
            Assert.AreEqual(OfferBlockReason.NotInStore, offers.GetBlockReason("starter"), "no price, no offer");
            _iap.InitializeAsync().GetAwaiter().GetResult();
            Assert.AreEqual("starter", offers.Active.Single().Id);
            Assert.AreEqual(2, offers.GetTimeLeft("starter").TotalHours, 0.001);
            CollectionAssert.AreEqual(new[] { "start starter" }, _log);
            CollectionAssert.AreEqual(new[] { "offer_start" }, _events.Events);
            Assert.AreEqual(OfferBlockReason.Unknown, offers.GetBlockReason("nope"));
        }

        [Test]
        public void ExpiresAndStaysClosedUntilTheCooldownPassed()
        {
            OfferService offers = Launch();
            _clock.Advance(2 * Hour + 1);
            Assert.IsEmpty(offers.Active);
            CollectionAssert.AreEqual(new[] { "start starter", "expire starter" }, _log);
            CollectionAssert.AreEqual(new[] { "offer_start", "offer_expire" }, _events.Events);
            Assert.IsFalse(offers.TryStart("starter"));
            Assert.AreEqual(TimeSpan.Zero, offers.GetTimeLeft("starter"));
            offers.Dispose();

            offers = Launch();
            Assert.AreEqual(OfferBlockReason.Cooldown, offers.GetBlockReason("starter"), "also after a restart");
            _clock.Advance(10 * Hour);
            Assert.IsTrue(offers.IsActive("starter"), "came back after the cooldown");
        }

        [Test]
        public void RunsOnWhileTheGameIsClosedAndIgnoresTheClockBeingSetBack()
        {
            OfferService offers = Launch();
            _clock.Advance(0.5 * Hour);
            offers.Dispose();
            _clock.Advance(1 * Hour);
            offers = Launch();
            Assert.AreEqual(30, offers.GetTimeLeft("starter").TotalMinutes, 0.1);

            _utc.Changed = TimeSpan.FromHours(-5);
            Assert.AreEqual(30, offers.GetTimeLeft("starter").TotalMinutes, 0.1, "while running");
            offers.Dispose();
            offers = Launch();
            Assert.LessOrEqual(offers.GetTimeLeft("starter").TotalMinutes, 30.1, "after a restart");
            _clock.Advance(0.6 * Hour);
            Assert.IsFalse(offers.IsActive("starter"));
        }

        [Test]
        public void DiscountComesFromRealPrices()
        {
            OfferService offers = Launch();
            Assert.IsTrue(offers.TryGetPrices("starter", out OfferPrices prices));
            Assert.AreEqual(("$4.99", "$9.99", 50), (prices.Price.PriceText, prices.Original.PriceText, prices.DiscountPercent));

            _store.Prices["pack_full"] = new IapPrice("€9.99", 9.99, "EUR");
            Assert.IsTrue(offers.TryGetPrices("starter", out prices) && !prices.HasDiscount, "different currency");
            _store.Prices["pack_full"] = new IapPrice("$4.99", 4.99, "USD");
            Assert.IsTrue(offers.TryGetPrices("starter", out prices) && !prices.HasDiscount && prices.Original.PriceText == null, "not cheaper");
            Assert.IsTrue(offers.TryGetPrices("weekend", out prices) && !prices.HasDiscount, "no original product");
        }

        [Test]
        public void BuyingCountsAndEndsTheOfferWhenSoldOut()
        {
            OfferService offers = Launch();
            Assert.IsTrue(Buy(offers, "starter", "pack", "t1").IsSuccess);
            Assert.IsTrue(offers.IsActive("starter"), "two are allowed");
            Buy(offers, "starter", "pack", "t2");
            Assert.IsFalse(offers.IsActive("starter"));
            Assert.AreEqual(OfferBlockReason.SoldOut, offers.GetBlockReason("starter"));
            Assert.AreEqual(2, _events.Events.Count(e => e == "offer_purchase"));
            CollectionAssert.DoesNotContain(_log, "expire starter");
            offers.Dispose();
            _clock.Advance(1000 * Hour);
            Assert.AreEqual(OfferBlockReason.SoldOut, Launch().GetBlockReason("starter"));
        }

        private IapResult Buy(OfferService offers, string offer, string product, string transaction)
        {
            var buy = offers.BuyAsync(offer);
            _store.Send(product, transaction);
            return buy.GetAwaiter().GetResult();
        }

        [Test]
        public void PaymentFinishedAfterTheEndStillCounts()
        {
            OfferService offers = Launch();
            _clock.Advance(offers.GetTimeLeft("starter").TotalSeconds - 10);
            var buy = offers.BuyAsync("starter");
            _clock.Advance(60);
            Assert.IsFalse(offers.IsActive("starter"));
            _store.Send("pack", "t1");
            Assert.IsTrue(buy.GetAwaiter().GetResult().IsSuccess);
            CollectionAssert.Contains(_log, "buy starter");
            Assert.AreEqual(IapStatus.NotReady, offers.BuyAsync("starter").GetAwaiter().GetResult().Status, "no new purchase after the end");
        }

        [Test]
        public void PaymentReportedLongAfterTheEndStillCounts()
        {
            OfferService offers = Launch();
            var buy = offers.BuyAsync("starter");
            _clock.Advance(3 * Hour);
            Assert.IsFalse(offers.IsActive("starter"));
            Assert.AreEqual(IapStatus.PendingDelivery, buy.GetAwaiter().GetResult().Status, "the store did not answer");
            _store.Send("pack", "t1");
            CollectionAssert.Contains(_log, "buy starter");
        }

        [Test]
        public void PurchaseFromAnotherShopButtonDoesNotCountForClosedOffers()
        {
            OfferService offers = Launch();
            _store.Send("gems", "t1");
            CollectionAssert.DoesNotContain(_log, "buy weekend");
            Assert.IsTrue(offers.TryStart("weekend"));
            Assert.AreEqual("weekend", offers.Active[0].Id, "higher priority first");
            Assert.AreEqual(2, offers.Active.Count);
        }

        [Test]
        public void RemoteConfigSwitchesAnOfferOff()
        {
            OfferService offers = Launch();
            _remote.SetOverride("offer_starter_enabled", "false");
            Assert.IsFalse(offers.IsActive("starter"));
            Assert.AreEqual(OfferBlockReason.Disabled, offers.GetBlockReason("starter"));
            _clock.Advance(31);
            Assert.IsEmpty(offers.Active);
        }

        [Test]
        public void OnlyTheAllowedNumberStartsByItself()
        {
            _config.Offers[1].AutoStart = true;
            OfferService offers = Launch();
            Assert.AreEqual("weekend", offers.Active.Single().Id, "the one with the higher priority");
            _config.MaxAutoStarted = 0;
            _clock.Advance(31);
            Assert.AreEqual(2, offers.Active.Count);
        }
    }

    public sealed class ServicesWiringTests
    {
        [Test]
        public void SubscriptionSwitchesAdsOffAndOnAgain_AndOneLevelServesAll()
        {
            var settings = UnityEngine.ScriptableObject.CreateInstance<GameServicesSettings>();
            settings.Products.Add(new IapProduct { Id = "vip", Type = IapProductType.Subscription, RemovesAds = true });
            settings.Products.Add(new IapProduct { Id = "pack" });
            settings.Offers.Offers.Add(new OfferDefinition { Id = "starter", ProductId = "pack", MinLevel = 3 });
            var clock = new FakeClock();
            var utc = new FakeUtc(clock);
            var store = new FakeStore();
            using var c = new ServiceContainer();
            c.RegisterInstance<IServicesStore>(new MemoryStore());
            c.RegisterInstance<IServicesClock>(clock);
            c.RegisterInstance<IUtcNow>(utc);
            c.RegisterInstance<IIapProvider>(store);
            c.RegisterInstance<IConsentProvider>(new FakeConsent());
            c.Install(new GameServicesInstaller(settings));
            c.Resolve<GameServicesBoot>().RunAsync().GetAwaiter().GetResult();
            var ads = c.Resolve<IAdsService>();
            Assert.IsFalse(ads.NoAds);

            store.Subscriptions.Add(new IapSubscription("vip", utc.UtcNow.AddDays(7), isAutoRenewing: true));
            store.RefreshSubscriptions();
            Assert.IsTrue(ads.NoAds);
            store.Subscriptions.Clear();
            clock.Advance(TimeSpan.FromDays(9).TotalSeconds);
            Assert.IsFalse(ads.NoAds, "ads come back when the subscription ends");
            ads.NoAds = true;
            store.RefreshSubscriptions();
            Assert.IsTrue(ads.NoAds, "what the game sets is left alone");

            var offers = c.Resolve<IOfferService>();
            Assert.AreEqual(OfferBlockReason.LevelTooLow, offers.GetBlockReason("starter"));
            ads.PlayerLevel = 3;
            Assert.IsTrue(offers.IsActive("starter"), "started by the level set on the ads service");
            UnityEngine.Object.DestroyImmediate(settings);
        }
    }
}
