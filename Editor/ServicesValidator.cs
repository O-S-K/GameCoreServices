using System;
using System.Collections.Generic;
using System.Linq;
using GameCore.Kernel;
using Object = UnityEngine.Object;

namespace GameCore.Services.Editor
{
    /// <summary>A problem and the asset to open to fix it.</summary>
    internal readonly struct FoundProblem
    {
        public readonly ProblemLevel Level;
        public readonly string Message;
        public readonly Object Source;

        public FoundProblem(ProblemLevel level, string message, Object source)
        {
            Level = level;
            Message = message;
            Source = source;
        }
    }

    /// <summary>Checks a settings asset without touching the project, so it can be tested.</summary>
    internal static class ServicesValidator
    {
        // Firebase cuts longer parameter values, and the placement is sent with every ad event.
        internal const int MaxIdLength = 100;

        // Contracts of which the container keeps only one registration.
        private static readonly (Type Contract, string Name)[] SingleProviders =
        {
            (typeof(IAdsProvider), "ads"),
            (typeof(IIapProvider), "store"),
            (typeof(IConsentProvider), "consent"),
            (typeof(IRemoteConfigProvider), "remote config"),
            (typeof(ICrashProvider), "crash")
        };

        /// <param name="unlisted">Adapter assets of the project that no settings asset uses.</param>
        public static List<FoundProblem> Check(GameServicesSettings settings, IReadOnlyList<ServicesAdapter> unlisted = null)
        {
            var found = new List<FoundProblem>();
            void Add(ProblemLevel level, string message, Object source = null) => found.Add(new FoundProblem(level, message, source != null ? source : settings));

            CheckAdapters(settings, Add);
            if (unlisted != null)
                foreach (ServicesAdapter adapter in unlisted)
                    Add(ProblemLevel.Warning, $"'{adapter.name}' is not in the Adapters list, so it does nothing.", adapter);

            CheckPlacements(settings, Add);
            CheckProducts(settings, Add);
            CheckRemoteConfig(settings, Add);
            CheckOffersAndExperiments(settings, Add);
            return found;
        }

        private static void CheckAdapters(GameServicesSettings settings, Action<ProblemLevel, string, Object> add)
        {
            var providers = new Dictionary<Type, List<string>>();
            bool needsConsent = false;
            for (int i = 0; i < settings.Adapters.Count; i++)
            {
                ServicesAdapter adapter = settings.Adapters[i];
                if (adapter == null)
                {
                    add(ProblemLevel.Error, $"Adapter {i} is missing. Remove the entry, or install its SDK again.", null);
                    continue;
                }
                if (settings.Adapters.IndexOf(adapter) != i)
                {
                    add(ProblemLevel.Error, $"'{adapter.name}' is listed twice.", adapter);
                    continue;
                }

                try
                {
                    IReadOnlyCollection<Type> contracts = ContractsOf(adapter);
                    foreach (Type contract in contracts)
                    {
                        if (!providers.TryGetValue(contract, out var names)) providers[contract] = names = new List<string>();
                        names.Add(adapter.name);
                    }
                    if (contracts.Contains(typeof(IAdsProvider)) || contracts.Contains(typeof(IAnalyticsProvider)))
                        needsConsent = true;
                }
                catch (Exception ex) { add(ProblemLevel.Error, $"'{adapter.name}' cannot be installed: {ex.Message}", adapter); }

                var own = new List<ServicesProblem>();
                try { adapter.Validate(own); }
                catch (Exception ex) { add(ProblemLevel.Warning, $"'{adapter.name}' could not be checked: {ex.Message}", adapter); }
                foreach (ServicesProblem p in own) add(p.Level, $"{adapter.name}: {p.Message}", adapter);
            }

            foreach (var (contract, name) in SingleProviders)
                if (providers.TryGetValue(contract, out var names) && names.Count > 1)
                    add(ProblemLevel.Error, $"More than one {name} adapter: {string.Join(", ", names)}. Only one can be used.", null);

            if (needsConsent && !providers.ContainsKey(typeof(IConsentProvider)))
                add(ProblemLevel.Warning, "No consent adapter. In a release build ads and analytics stay off, unless the game registers an IConsentProvider itself.", null);
        }

        private static void CheckPlacements(GameServicesSettings settings, Action<ProblemLevel, string, Object> add)
        {
            var ids = settings.Ads.Placements.Select(p => p?.Id ?? "").ToList();
            for (int i = 0; i < ids.Count; i++)
            {
                string problem = PlacementIdProblem(ids, i, out ProblemLevel level);
                if (problem != null) add(level, $"Placement {i} '{ids[i]}': {problem}", null);
            }
        }

        private static void CheckProducts(GameServicesSettings settings, Action<ProblemLevel, string, Object> add)
        {
            var ids = settings.Products.Select(p => p?.Id ?? "").ToList();
            var storeIds = new Dictionary<string, string>(StringComparer.Ordinal);
            for (int i = 0; i < ids.Count; i++)
            {
                string problem = ProductIdProblem(ids, i, out ProblemLevel level);
                if (problem != null) add(level, $"Product {i} '{ids[i]}': {problem}", null);

                IapProduct product = settings.Products[i];
                if (product == null || string.IsNullOrWhiteSpace(product.Id)) continue;
                foreach (string message in ProductProblems(product)) add(ProblemLevel.Error, $"Product '{product.Id}': {message}", null);

                if (storeIds.TryGetValue(product.StoreId, out string other) && other != product.Id)
                    add(ProblemLevel.Error, $"Products '{other}' and '{product.Id}' use the same store id '{product.StoreId}'.", null);
                storeIds[product.StoreId] = product.Id;
            }
        }

        private static void CheckOffersAndExperiments(GameServicesSettings settings, Action<ProblemLevel, string, Object> add)
        {
            var offers = settings.Offers.Offers.Select(o => o?.Id ?? "").ToList();
            for (int i = 0; i < offers.Count; i++)
            {
                string problem = PlacementIdProblem(offers, i, out ProblemLevel level);
                if (problem != null) add(level, $"Offer {i} '{offers[i]}': {problem}", null);
                if (settings.Offers.Offers[i] == null) continue;
                foreach (string message in OfferProblems(settings, settings.Offers.Offers[i])) add(ProblemLevel.Error, $"Offer '{offers[i]}': {message}", null);
            }

            var experiments = settings.Revenue.Experiments.Select(e => e?.Id ?? "").ToList();
            for (int i = 0; i < experiments.Count; i++)
            {
                string problem = PlacementIdProblem(experiments, i, out ProblemLevel level);
                if (problem != null) add(level, $"Experiment {i} '{experiments[i]}': {problem}", null);
                if (settings.Revenue.Experiments[i] == null) continue;
                foreach (string message in ExperimentProblems(settings.Revenue.Experiments[i])) add(ProblemLevel.Error, $"Experiment '{experiments[i]}': {message}", null);
            }

            foreach (AnalyticsRoute route in settings.Analytics.Routes)
            {
                if (route == null) continue;
                if (string.IsNullOrWhiteSpace(route.Provider)) add(ProblemLevel.Error, "An event route has no SDK name.", null);
                else if (route.Mode == AnalyticsRouteMode.OnlyThese && route.Events.All(string.IsNullOrWhiteSpace))
                    add(ProblemLevel.Error, $"The event route of '{route.Provider}' lists no events, so it receives none.", null);
            }

            if (settings.Ads.RewardWithInterstitial)
                add(ProblemLevel.Warning, "Rewards for interstitials are on. AdMob and other networks forbid this and can suspend the account.", null);
        }

        public static IEnumerable<string> OfferProblems(GameServicesSettings settings, OfferDefinition offer)
        {
            bool Sold(string id) => settings.Products.Any(p => p != null && p.Id == id);
            if (string.IsNullOrWhiteSpace(offer.ProductId)) yield return "it has no product to sell.";
            else if (!Sold(offer.ProductId)) yield return $"product '{offer.ProductId}' is not in the Products list.";
            if (string.IsNullOrWhiteSpace(offer.OriginalProductId)) yield break;
            if (!Sold(offer.OriginalProductId)) yield return $"product '{offer.OriginalProductId}' with the normal price is not in the Products list.";
            else if (offer.OriginalProductId == offer.ProductId) yield return "the product with the normal price is the same one, so there is no discount.";
        }

        public static IEnumerable<string> ExperimentProblems(ExperimentDefinition experiment)
        {
            List<ExperimentVariant> groups = experiment.Variants.Where(v => v != null).ToList();
            if (groups.Count(v => v.Weight > 0) < 2) yield return "it needs at least two groups with a weight above 0.";
            if (groups.Any(v => string.IsNullOrWhiteSpace(v.Name))) yield return "a group has no name.";
            else if (groups.Select(v => v.Name).Distinct().Count() < groups.Count) yield return "two groups have the same name.";
            if (groups.SelectMany(v => v.Values).Any(v => v == null || string.IsNullOrWhiteSpace(v.Key))) yield return "a value has no remote config key.";
        }

        private static void CheckRemoteConfig(GameServicesSettings settings, Action<ProblemLevel, string, Object> add)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < settings.RemoteConfigDefaults.Count; i++)
            {
                string key = settings.RemoteConfigDefaults[i]?.Key;
                if (string.IsNullOrWhiteSpace(key)) add(ProblemLevel.Warning, $"Remote config default {i} has no key.", null);
                else if (key != key.Trim()) add(ProblemLevel.Error, $"Remote config key '{key}' has a space at the start or end, so it never matches.", null);
                else if (!seen.Add(key)) add(ProblemLevel.Warning, $"Remote config key '{key}' is listed twice; the last value is used.", null);
            }
        }

        // ------------------------------------------------------------------------------------- single values, also used by the tables

        public static string PlacementIdProblem(IReadOnlyList<string> ids, int index, out ProblemLevel level)
        {
            string id = ids[index];
            string common = CommonIdProblem(ids, index, out level);
            if (common != null) return common;
            level = ProblemLevel.Warning;
            // The id is part of the remote config key ad_<id>_enabled, which allows only these characters.
            return id.All(c => IsAsciiLetterOrDigit(c) || c == '_') ? null : "use only letters, digits and '_', otherwise remote config cannot switch it off.";
        }

        public static string ProductIdProblem(IReadOnlyList<string> ids, int index, out ProblemLevel level) => CommonIdProblem(ids, index, out level);

        private static string CommonIdProblem(IReadOnlyList<string> ids, int index, out ProblemLevel level)
        {
            string id = ids[index];
            level = ProblemLevel.Error;
            if (string.IsNullOrWhiteSpace(id)) return "the id is empty.";
            if (id.Any(char.IsWhiteSpace)) return "the id contains a space.";
            for (int i = 0; i < ids.Count; i++)
                if (i != index && ids[i] == id) return "the id is used twice.";
            level = ProblemLevel.Warning;
            return id.Length > MaxIdLength ? $"longer than {MaxIdLength} characters; analytics cuts it." : null;
        }

        public static IEnumerable<string> ProductProblems(IapProduct product)
        {
            if (product.RemovesAds && product.Type == IapProductType.Consumable)
                yield return "Removes Ads needs the type NonConsumable or Subscription, because a consumable is never owned.";

            // Only the store of the current platform: a game may be on one store and use ids the other would refuse.
            string id = product.StoreId;
#if UNITY_IOS || UNITY_TVOS || UNITY_STANDALONE_OSX
            if (!IsStoreId(id, c => IsAsciiLetterOrDigit(c) || c == '_' || c == '.' || c == '-'))
                yield return $"The App Store does not accept the id '{id}' (letters, digits, '_', '.' and '-').";
#else
            if (!IsStoreId(id, c => (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_' || c == '.') || id[0] == '_' || id[0] == '.')
                yield return $"Google Play does not accept the id '{id}' (lowercase letters, digits, '_' and '.').";
#endif
        }

        private static bool IsStoreId(string id, Func<char, bool> allowed) => !string.IsNullOrEmpty(id) && id.All(allowed);
        private static bool IsAsciiLetterOrDigit(char c) => (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9');

        /// <summary>What an adapter registers. Safe at edit time: Install must not start the SDK.</summary>
        public static IReadOnlyCollection<Type> ContractsOf(ServicesAdapter adapter)
        {
            using var container = new ServiceContainer();
            adapter.Install(container);
            return container.GetRegisteredContracts().ToArray();
        }
    }
}
