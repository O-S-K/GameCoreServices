using System.Globalization;
using System.Text.RegularExpressions;

namespace GameCore.Services.UnityIap
{
    /// <summary>
    /// Reads the introductory offer Unity IAP returns for Apple products, e.g.
    /// {"introductoryPrice":"$0.99","introductoryPriceNumberOfPeriods":"1","numberOfUnits":"1","unit":"2"}.
    /// </summary>
    internal static class AppleIntroOffer
    {
        public static bool TryParse(string json, out IapSubscriptionOffer offer)
        {
            offer = default;
            string price = (Value(json, "introductoryPrice") + Value(json, "introductoryPriceLocale")).Trim();
            if (price.Length == 0) return false;

            var period = new IapPeriod(Number(json, "numberOfUnits"), Number(json, "unit", -1) switch
            {
                0 => IapPeriodUnit.Day,
                1 => IapPeriodUnit.Week,
                2 => IapPeriodUnit.Month,
                3 => IapPeriodUnit.Year,
                _ => IapPeriodUnit.None
            });
            if (period.IsEmpty) return false;

            int cycles = System.Math.Max(1, Number(json, "introductoryPriceNumberOfPeriods", 1));
            // Apple reports a free trial as an introductory price of zero.
            offer = Regex.IsMatch(price, "[1-9]")
                ? new IapSubscriptionOffer(default, default, price, period, cycles)
                : new IapSubscriptionOffer(default, new IapPeriod(period.Count * cycles, period.Unit));
            return true;
        }

        private static string Value(string json, string key)
        {
            Match m = Regex.Match(json ?? "", "\"" + key + "\"\\s*:\\s*(?:\"((?:[^\"\\\\]|\\\\.)*)\"|([0-9.]+))");
            if (!m.Success) return "";
            return m.Groups[1].Success ? Regex.Unescape(m.Groups[1].Value) : m.Groups[2].Value;
        }

        private static int Number(string json, string key, int fallback = 0) =>
            int.TryParse(Value(json, key), NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) ? n : fallback;
    }
}
