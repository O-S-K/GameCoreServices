using System.Collections.Generic;
using UnityEditor;

namespace GameCore.Services.Editor
{
    internal sealed class OffersSection : ListSection
    {
        private static readonly Column[] s_Columns =
        {
            new() { Title = "Product", Width = 120f, Property = "ProductId" },
            new() { Title = "Minutes", Width = 64f, Property = "DurationMinutes" },
            new() { Title = "Level", Width = 48f, Property = "MinLevel" },
            new() { Title = "On", Width = 34f, Property = "Enabled" }
        };

        public override string Title => "Offers";
        protected override string ListPath => "Offers.Offers";
        protected override string ItemName => "offer";
        protected override string EmptyText => "No timed offers yet.\n\nAn offer sells one of the products for a limited time, such as a starter pack. It can start by itself at a level, and shows the normal price crossed out when that product is really sold in the store.";
        protected override Column[] Columns => s_Columns;

        protected override void InitNew(SerializedProperty item)
        {
            var d = new OfferDefinition();
            item.FindPropertyRelative("Enabled").boolValue = d.Enabled;
            item.FindPropertyRelative("ProductId").stringValue = "";
            item.FindPropertyRelative("OriginalProductId").stringValue = "";
            item.FindPropertyRelative("DurationMinutes").floatValue = d.DurationMinutes;
            item.FindPropertyRelative("MinLevel").intValue = d.MinLevel;
            item.FindPropertyRelative("CooldownHours").floatValue = d.CooldownHours;
            item.FindPropertyRelative("MaxPurchases").intValue = d.MaxPurchases;
            item.FindPropertyRelative("AutoStart").boolValue = d.AutoStart;
            item.FindPropertyRelative("Priority").intValue = d.Priority;
        }

        protected override string IdProblem(IReadOnlyList<string> ids, int index, out ProblemLevel level) => ServicesValidator.PlacementIdProblem(ids, index, out level);

        protected override IEnumerable<string> ItemProblems(ServicesContext context, int index)
        {
            List<OfferDefinition> offers = context.Settings.Offers.Offers;
            return index < offers.Count && offers[index] != null ? ServicesValidator.OfferProblems(context.Settings, offers[index]) : new string[0];
        }

        protected override string CodeSnippet(SerializedProperty item)
        {
            string id = item.FindPropertyRelative("Id").stringValue;
            return $"var offers = Core.Get<IOfferService>();\nif (offers.IsActive(\"{id}\") && offers.TryGetPrices(\"{id}\", out OfferPrices prices))\n    Show(prices.Price.PriceText, prices.DiscountPercent, offers.GetTimeLeft(\"{id}\"));\noffers.Buy(\"{id}\", status => ShowMessage(status));";
        }
    }

    internal sealed class ExperimentsSection : ListSection
    {
        private static readonly Column[] s_Columns =
        {
            new() { Title = "Players %", Width = 130f, Property = "TrafficPercent" },
            new() { Title = "On", Width = 34f, Property = "Enabled" }
        };

        public override string Title => "Experiments";
        protected override string ListPath => "Revenue.Experiments";
        protected override string ItemName => "experiment";
        protected override string EmptyText => "No experiments yet.\n\nAn experiment splits the players into groups that get different remote config values, such as a shorter interstitial interval. Each player keeps the group, and analytics gets it as the user property exp_<id>.";
        protected override Column[] Columns => s_Columns;

        protected override void InitNew(SerializedProperty item)
        {
            item.FindPropertyRelative("Enabled").boolValue = true;
            item.FindPropertyRelative("TrafficPercent").floatValue = 100f;
            // A control group and one to compare it with.
            SerializedProperty variants = item.FindPropertyRelative("Variants");
            variants.arraySize = 2;
            variants.isExpanded = true;
            for (int i = 0; i < 2; i++)
            {
                SerializedProperty variant = variants.GetArrayElementAtIndex(i);
                variant.FindPropertyRelative("Name").stringValue = i == 0 ? "A" : "B";
                variant.FindPropertyRelative("Weight").floatValue = 1f;
                variant.FindPropertyRelative("Values").arraySize = 0;
            }
        }

        protected override string IdProblem(IReadOnlyList<string> ids, int index, out ProblemLevel level) => ServicesValidator.PlacementIdProblem(ids, index, out level);

        protected override IEnumerable<string> ItemProblems(ServicesContext context, int index)
        {
            List<ExperimentDefinition> all = context.Settings.Revenue.Experiments;
            return index < all.Count && all[index] != null ? ServicesValidator.ExperimentProblems(all[index]) : new string[0];
        }

        protected override string CodeSnippet(SerializedProperty item) =>
            $"// The values of the group arrive through remote config by themselves.\nstring group = Core.Get<IExperimentService>().GetVariant(\"{item.FindPropertyRelative("Id").stringValue}\");";
    }
}
