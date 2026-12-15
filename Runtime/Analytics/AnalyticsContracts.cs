using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using Cysharp.Threading.Tasks;

namespace GameCore.Services
{
    public enum AnalyticsValueKind : byte { Text, Integer, Number }

    public readonly struct AnalyticsParam
    {
        public readonly string Key;
        public readonly AnalyticsValueKind Kind;
        public readonly string Text;
        public readonly long Integer;
        public readonly double Number;

        public AnalyticsParam(string key, string value) { Key = key; Kind = AnalyticsValueKind.Text; Text = value ?? ""; Integer = 0; Number = 0; }
        public AnalyticsParam(string key, long value) { Key = key; Kind = AnalyticsValueKind.Integer; Text = null; Integer = value; Number = value; }
        public AnalyticsParam(string key, double value) { Key = key; Kind = AnalyticsValueKind.Number; Text = null; Integer = 0; Number = value; }

        public string ValueAsString() => Kind switch
        {
            AnalyticsValueKind.Text => Text,
            AnalyticsValueKind.Integer => Integer.ToString(CultureInfo.InvariantCulture),
            _ => Number.ToString(CultureInfo.InvariantCulture)
        };

        public override string ToString() => $"{Key}={ValueAsString()}";
    }

    /// <summary>
    /// What a provider wants to receive. Switch AdRevenue or Purchases off for an SDK that already reports them by itself
    /// (for example through an automatic integration), otherwise the revenue is counted twice.
    /// </summary>
    [Flags]
    public enum AnalyticsFeatures : byte
    {
        None = 0,
        Events = 1,
        AdRevenue = 2,
        Purchases = 4,
        All = Events | AdRevenue | Purchases
    }

    public readonly struct AdRevenue
    {
        public readonly AdFormat Format;
        public readonly string Placement;
        public readonly double Value;
        public readonly string Currency;
        public readonly string Network;
        public readonly string AdUnitId;

        public AdRevenue(AdFormat format, string placement, double value, string currency, string network = "", string adUnitId = "")
        {
            Format = format;
            Placement = placement ?? "";
            Value = value;
            Currency = string.IsNullOrEmpty(currency) ? "USD" : currency;
            Network = network ?? "";
            AdUnitId = adUnitId ?? "";
        }

        internal AdRevenue WithPlacement(string placement) => new(Format, placement, Value, Currency, Network, AdUnitId);
    }

    public readonly struct PurchaseRevenue
    {
        public readonly string ProductId;
        public readonly string TransactionId;
        public readonly double Price;
        public readonly string Currency;

        public PurchaseRevenue(string productId, string transactionId, double price, string currency)
        {
            ProductId = productId;
            TransactionId = transactionId;
            Price = price;
            Currency = currency ?? "";
        }
    }

    /// <summary>Adapter for one analytics SDK. All calls arrive on the main thread, after InitializeAsync succeeded.</summary>
    public interface IAnalyticsProvider
    {
        string Name { get; }
        AnalyticsFeatures Features { get; }
        UniTask InitializeAsync(ConsentState consent, CancellationToken ct);
        void SetConsent(ConsentState consent);
        void LogEvent(string name, IReadOnlyList<AnalyticsParam> parameters);
        void LogAdRevenue(in AdRevenue revenue);
        void LogPurchase(in PurchaseRevenue purchase);
        void SetUserId(string userId);
        void SetUserProperty(string name, string value);
    }

    /// <summary>One entry point for game code; every event is sent to all registered providers.</summary>
    public interface IAnalyticsService
    {
        void Log(string eventName, params AnalyticsParam[] parameters);
        void LogAdRevenue(in AdRevenue revenue);
        void LogPurchase(in PurchaseRevenue purchase);
        void SetUserId(string userId);
        void SetUserProperty(string name, string value);
        UniTask InitializeAsync(ConsentState consent, CancellationToken ct = default);
        void SetConsent(ConsentState consent);
    }

    /// <summary>The standard event set, so every game uses the same names.</summary>
    public static class AnalyticsEvents
    {
        public static void LevelStart(this IAnalyticsService a, int level, int attempt = 1) =>
            a.Log("level_start", new AnalyticsParam("level", level), new AnalyticsParam("attempt", attempt));

        public static void LevelComplete(this IAnalyticsService a, int level, float seconds, int stars = 0) =>
            a.Log("level_complete", new AnalyticsParam("level", level), new AnalyticsParam("duration_sec", (double)seconds), new AnalyticsParam("stars", stars));

        public static void LevelFail(this IAnalyticsService a, int level, float seconds, string reason) =>
            a.Log("level_fail", new AnalyticsParam("level", level), new AnalyticsParam("duration_sec", (double)seconds), new AnalyticsParam("reason", reason));

        /// <param name="source">Where it came from: "level_reward", "ad_x2", "iap"...</param>
        public static void CurrencyEarned(this IAnalyticsService a, string currency, long amount, string source, long balance) =>
            a.Log("currency_earned", new AnalyticsParam("currency_name", currency), new AnalyticsParam("amount", amount),
                new AnalyticsParam("source", source), new AnalyticsParam("balance", balance));

        /// <param name="sink">What it was spent on: "upgrade_gun", "revive"...</param>
        public static void CurrencySpent(this IAnalyticsService a, string currency, long amount, string sink, long balance) =>
            a.Log("currency_spent", new AnalyticsParam("currency_name", currency), new AnalyticsParam("amount", amount),
                new AnalyticsParam("sink", sink), new AnalyticsParam("balance", balance));
    }
}
