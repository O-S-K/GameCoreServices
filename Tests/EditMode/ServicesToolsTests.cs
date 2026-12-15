using System.Collections.Generic;
using System.Linq;
using GameCore.Kernel;
using GameCore.Services.Editor;
using NUnit.Framework;
using UnityEngine;

namespace GameCore.Services.Tests
{
    public sealed class ServicesToolsTests
    {
        private sealed class AdsAdapter : ServicesAdapter
        {
            public override void Install(ServiceContainer container) => container.RegisterSingleton<IAdsProvider>(_ => new FakeAds());
            public override void Validate(List<ServicesProblem> problems) => problems.Add(new ServicesProblem(ProblemLevel.Info, "checked"));
        }

        private sealed class ConsentAdapter : ServicesAdapter
        {
            public override void Install(ServiceContainer container) => container.RegisterSingleton<IConsentProvider>(_ => new FakeConsent());
        }

        private readonly List<Object> _created = new();
        private GameServicesSettings _settings;

        [SetUp]
        public void SetUp() => _settings = New<GameServicesSettings>();

        [TearDown]
        public void TearDown()
        {
            foreach (Object o in _created) Object.DestroyImmediate(o);
            _created.Clear();
        }

        private T New<T>() where T : ScriptableObject
        {
            var asset = ScriptableObject.CreateInstance<T>();
            asset.name = typeof(T).Name;
            _created.Add(asset);
            return asset;
        }

        private string[] Messages(ProblemLevel level) => ServicesValidator.Check(_settings).Where(p => p.Level == level).Select(p => p.Message).ToArray();

        private void Placements(params string[] ids)
        {
            foreach (string id in ids) _settings.Ads.Placements.Add(new AdPlacement { Id = id });
        }

        [Test]
        public void EmptySettingsAreFine() => Assert.IsEmpty(ServicesValidator.Check(_settings));

        [Test]
        public void PlacementIds()
        {
            Placements("ok_1", "", " x", "twice", "twice");
            Assert.AreEqual(4, Messages(ProblemLevel.Error).Length);
            Assert.IsEmpty(Messages(ProblemLevel.Warning));

            _settings.Ads.Placements.Clear();
            Placements("level-end", new string('a', 101));
            Assert.AreEqual(2, Messages(ProblemLevel.Warning).Length);
            Assert.IsEmpty(Messages(ProblemLevel.Error));
        }

        [Test]
        public void Products()
        {
            _settings.Products.Add(new IapProduct { Id = "gems_100" });
            _settings.Products.Add(new IapProduct { Id = "no_ads", Type = IapProductType.NonConsumable, RemovesAds = true });
            Assert.IsEmpty(ServicesValidator.Check(_settings));

            _settings.Products.Add(new IapProduct { Id = "vip", Type = IapProductType.Subscription, RemovesAds = true });
            Assert.IsEmpty(ServicesValidator.Check(_settings));

            _settings.Products[2].Type = IapProductType.Consumable;
            StringAssert.Contains("NonConsumable", Messages(ProblemLevel.Error).Single());

            _settings.Products[2] = new IapProduct { Id = "gems!" };
            StringAssert.Contains("does not accept", Messages(ProblemLevel.Error).Single());

            _settings.Products[2] = new IapProduct { Id = "other", GooglePlayId = "gems_100", AppStoreId = "gems_100" };
            StringAssert.Contains("same store id", Messages(ProblemLevel.Error).Single());
        }

        [Test]
        public void Adapters()
        {
            var ads = New<AdsAdapter>();
            _settings.Adapters.Add(ads);
            StringAssert.Contains("consent", Messages(ProblemLevel.Warning).Single());
            Assert.AreEqual(1, Messages(ProblemLevel.Info).Length, "the adapter's own check runs");

            _settings.Adapters.Add(New<ConsentAdapter>());
            Assert.IsEmpty(Messages(ProblemLevel.Warning));

            _settings.Adapters.Add(New<AdsAdapter>());
            StringAssert.Contains("More than one ads adapter", Messages(ProblemLevel.Error).Single());

            _settings.Adapters[2] = null;
            StringAssert.Contains("missing", Messages(ProblemLevel.Error).Single());

            _settings.Adapters[2] = ads;
            StringAssert.Contains("listed twice", Messages(ProblemLevel.Error).Single());
        }

        [Test]
        public void AssetsOutsideTheListAreReported()
        {
            var unused = New<ConsentAdapter>();
            FoundProblem problem = ServicesValidator.Check(_settings, new[] { unused }).Single();
            Assert.AreEqual(ProblemLevel.Warning, problem.Level);
            Assert.AreSame(unused, problem.Source);
        }

        [Test]
        public void RemoteConfigKeys()
        {
            foreach (string key in new[] { "speed", "speed", "", "level " }) _settings.RemoteConfigDefaults.Add(new RemoteConfigEntry { Key = key, Value = "1" });
            Assert.AreEqual(2, Messages(ProblemLevel.Warning).Length);
            Assert.AreEqual(1, Messages(ProblemLevel.Error).Length);
        }

        [Test]
        public void TableOrderAndSearch()
        {
            string[] names = { "revive", "Bonus", "level_end", "bonus_2" };
            float[] cooldowns = { 5, 0, 5, 1 };
            CollectionAssert.AreEqual(new[] { 0, 1, 2, 3 }, ServicesTable.Order(4, i => names[i], "", null, true));
            CollectionAssert.AreEqual(new[] { 1, 3 }, ServicesTable.Order(4, i => names[i], " BONUS ", null, true));
            CollectionAssert.AreEqual(new[] { 1, 3, 2, 0 }, ServicesTable.Order(4, i => names[i], null, i => names[i], true));
            CollectionAssert.AreEqual(new[] { 0, 2, 3, 1 }, ServicesTable.Order(4, i => names[i], null, i => cooldowns[i], false), "equal keys keep their order");
        }

        [Test]
        public void UniqueIds()
        {
            Assert.AreEqual("a", ServicesTable.UniqueId(new[] { "b", null }, "a"));
            Assert.AreEqual("a_2", ServicesTable.UniqueId(new[] { "a" }, "a"));
            Assert.AreEqual("a_3", ServicesTable.UniqueId(new[] { "a", "a_2" }, "a_2"));
        }

        [Test]
        public void OffersAndExperiments()
        {
            _settings.Products.Add(new IapProduct { Id = "pack" });
            _settings.Offers.Offers.Add(new OfferDefinition { Id = "good", ProductId = "pack" });
            _settings.Offers.Offers.Add(new OfferDefinition { Id = "no_product" });
            _settings.Offers.Offers.Add(new OfferDefinition { Id = "unknown", ProductId = "nope" });
            _settings.Offers.Offers.Add(new OfferDefinition { Id = "same", ProductId = "pack", OriginalProductId = "pack" });
            var e = new ExperimentDefinition { Id = "one_group" };
            e.Variants.Add(new ExperimentVariant { Name = "A" });
            _settings.Revenue.Experiments.Add(e);
            Assert.AreEqual(4, Messages(ProblemLevel.Error).Length, string.Join("\n", Messages(ProblemLevel.Error)));
            e.Variants.Add(new ExperimentVariant { Name = "B" });
            Assert.AreEqual(3, Messages(ProblemLevel.Error).Length);
            _settings.Ads.RewardWithInterstitial = true;
            StringAssert.Contains("suspend", Messages(ProblemLevel.Warning).Single());
        }

        [Test]
        public void EverySettingIsOnAPage()
        {
            var onPages = new HashSet<string>(RulesSection.AllFields) { "Adapters", "Products", "RemoteConfigDefaults", "Ads.Placements", "Offers.Offers", "Revenue.Experiments" };
            var missing = new List<string>();
            var serialized = new UnityEditor.SerializedObject(_settings);
            foreach (string path in onPages) Assert.IsNotNull(serialized.FindProperty(path), path);
            UnityEditor.SerializedProperty p = serialized.GetIterator();
            bool enter = true;
            while (p.NextVisible(enter))
            {
                bool group = p.propertyType == UnityEditor.SerializedPropertyType.Generic && !p.isArray;
                enter = group && !onPages.Contains(p.propertyPath);
                if (!group && p.name != "m_Script" && !onPages.Contains(p.propertyPath)) missing.Add(p.propertyPath);
            }
            Assert.IsEmpty(missing, string.Join(", ", missing));
        }
    }
}
