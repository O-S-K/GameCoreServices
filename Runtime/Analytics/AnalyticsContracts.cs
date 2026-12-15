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

        // Short form: analytics.Log("level_result", ("level", 12), ("result", "win"));
        public static implicit operator AnalyticsParam((string Key, string Value) p) => new(p.Key, p.Value);
        public static implicit operator AnalyticsParam((string Key, int Value) p) => new(p.Key, (long)p.Value);
        public static implicit operator AnalyticsParam((string Key, long Value) p) => new(p.Key, p.Value);
        public static implicit operator AnalyticsParam((string Key, float Value) p) => new(p.Key, (double)p.Value);
        public static implicit operator AnalyticsParam((string Key, double Value) p) => new(p.Key, p.Value);
        /// <summary>Sent as 1 or 0: analytics SDKs have no booleans.</summary>
        public static implicit operator AnalyticsParam((string Key, bool Value) p) => new(p.Key, p.Value ? 1L : 0L);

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
        /// <summary>
        /// Added to every event from now on, e.g. the current screen or game mode. A parameter of the event with the same key
        /// wins. The package sets player_level and session_no by itself.
        /// </summary>
        void SetCommonParameter(AnalyticsParam parameter);
        void RemoveCommonParameter(string key);
        void LogAdRevenue(in AdRevenue revenue);
        void LogPurchase(in PurchaseRevenue purchase);
        void SetUserId(string userId);
        void SetUserProperty(string name, string value);
        UniTask InitializeAsync(ConsentState consent, CancellationToken ct = default);
        void SetConsent(ConsentState consent);
    }

    /// <summary>The standard event set, so every game uses the same names. Each one takes more parameters at the end.</summary>
    public static class AnalyticsEvents
    {
        public static void LevelStart(this IAnalyticsService a, int level, int attempt = 1, params AnalyticsParam[] more) =>
            a.Log("level_start", With(more, ("level", level), ("attempt", attempt)));

        public static void LevelComplete(this IAnalyticsService a, int level, float seconds, int stars = 0, params AnalyticsParam[] more) =>
            a.Log("level_complete", With(more, ("level", level), ("duration_sec", seconds), ("stars", stars)));

        public static void LevelFail(this IAnalyticsService a, int level, float seconds, string reason, params AnalyticsParam[] more) =>
            a.Log("level_fail", With(more, ("level", level), ("duration_sec", seconds), ("reason", reason)));

        /// <param name="source">Where it came from: "level_reward", "ad_x2", "iap"...</param>
        public static void CurrencyEarned(this IAnalyticsService a, string currency, long amount, string source, long balance, params AnalyticsParam[] more) =>
            a.Log("currency_earned", With(more, ("currency_name", currency), ("amount", amount), ("source", source), ("balance", balance)));

        /// <param name="sink">What it was spent on: "upgrade_gun", "revive"...</param>
        public static void CurrencySpent(this IAnalyticsService a, string currency, long amount, string sink, long balance, params AnalyticsParam[] more) =>
            a.Log("currency_spent", With(more, ("currency_name", currency), ("amount", amount), ("sink", sink), ("balance", balance)));

        private static AnalyticsParam[] With(AnalyticsParam[] more, params AnalyticsParam[] standard)
        {
            if (more == null || more.Length == 0) return standard;
            var all = new AnalyticsParam[standard.Length + more.Length];
            standard.CopyTo(all, 0);
            more.CopyTo(all, standard.Length);
            return all;
        }
    }
}
