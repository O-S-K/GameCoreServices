using System.Collections.Generic;
using UnityEditor;

namespace GameCore.Services.Editor
{
    internal sealed class PlacementsSection : ListSection
    {
        private static readonly Column[] s_Columns =
        {
            new() { Title = "Format", Width = 110f, Property = "Format" },
            new() { Title = "Cooldown", Width = 70f, Property = "CooldownSeconds" },
            new() { Title = "Max", Width = 48f, Property = "MaxPerSession" },
            new() { Title = "On", Width = 34f, Property = "Enabled" }
        };

        public override string Title => "Placements";
        protected override string ListPath => "Ads.Placements";
        protected override string ItemName => "placement";
        protected override string EmptyText => "No placements yet.\n\nA placement names one spot in the game that shows an ad, such as revive_player. Analytics reports revenue per placement, and each can have its own cooldown and limit.";
        protected override Column[] Columns => s_Columns;

        protected override void InitNew(SerializedProperty item)
        {
            // A new array element copies the last one; start from the defaults of the class instead.
            var defaults = new AdPlacement();
            item.FindPropertyRelative("Format").enumValueIndex = (int)defaults.Format;
            item.FindPropertyRelative("Enabled").boolValue = defaults.Enabled;
            item.FindPropertyRelative("CooldownSeconds").floatValue = defaults.CooldownSeconds;
            item.FindPropertyRelative("MaxPerSession").intValue = defaults.MaxPerSession;
        }

        protected override string IdProblem(IReadOnlyList<string> ids, int index, out ProblemLevel level) =>
            ServicesValidator.PlacementIdProblem(ids, index, out level);

        protected override string CodeSnippet(SerializedProperty item) =>
            Snippet((AdFormat)item.FindPropertyRelative("Format").enumValueIndex, item.FindPropertyRelative("Id").stringValue);

        internal static string Snippet(AdFormat format, string id) => format switch
        {
            AdFormat.Rewarded => $"AdResult result = await Core.Get<IAdsService>().ShowRewardedAsync(\"{id}\");\nif (result.Rewarded) GiveReward();",
            AdFormat.Interstitial => $"await Core.Get<IAdsService>().ShowInterstitialAsync(\"{id}\");",
            AdFormat.AppOpen => $"var ads = Core.Get<IAdsService>();\nif (await ads.WaitUntilReadyAsync(AdFormat.AppOpen, \"{id}\", 4f))\n    await ads.ShowAppOpenAsync(\"{id}\");",
            _ => $"Core.Get<IAdsService>().ShowView(AdFormat.{format}, \"{id}\");\nCore.Get<IAdsService>().HideView(AdFormat.{format});"
        };
    }

    internal sealed class ProductsSection : ListSection
    {
        private static readonly Column[] s_Columns =
        {
            new() { Title = "Type", Width = 120f, Property = "Type" },
            new() { Title = "Google Play id", Width = 130f, Property = "GooglePlayId" },
            new() { Title = "No ads", Width = 52f, Property = "RemovesAds" }
        };

        public override string Title => "Products";
        protected override string ListPath => "Products";
        protected override string ItemName => "product";
        protected override string EmptyText => "No products yet.\n\nAdd every product of Google Play and the App Store here. The id is the name used in code; store ids can be left empty when they are the same.";
        protected override Column[] Columns => s_Columns;

        protected override void InitNew(SerializedProperty item)
        {
            item.FindPropertyRelative("Type").enumValueIndex = (int)IapProductType.Consumable;
            item.FindPropertyRelative("GooglePlayId").stringValue = "";
            item.FindPropertyRelative("AppStoreId").stringValue = "";
            item.FindPropertyRelative("RemovesAds").boolValue = false;
        }

        protected override string IdProblem(IReadOnlyList<string> ids, int index, out ProblemLevel level) =>
            ServicesValidator.ProductIdProblem(ids, index, out level);

        // Read from the object: unapplied edits show up on the next repaint.
        protected override IEnumerable<string> ItemProblems(ServicesContext context, int index)
        {
            List<IapProduct> products = context.Settings.Products;
            if (index >= products.Count || products[index] == null || string.IsNullOrWhiteSpace(products[index].Id)) yield break;
            foreach (string problem in ServicesValidator.ProductProblems(products[index])) yield return problem;
        }

        protected override string CodeSnippet(SerializedProperty item)
        {
            string id = item.FindPropertyRelative("Id").stringValue;
            return $"var iap = Core.Get<IIapService>();\nif (iap.TryGetPrice(\"{id}\", out IapPrice price)) priceLabel.text = price.PriceText;\nIapResult result = await iap.PurchaseAsync(\"{id}\");";
        }
    }
}
