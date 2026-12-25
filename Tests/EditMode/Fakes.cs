using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;

namespace GameCore.Services.Tests
{
    /// <summary>Time moves only when a test says so; every requested delay is recorded.</summary>
    internal sealed class FakeClock : IServicesClock
    {
        private sealed class Waiter { public double At; public UniTaskCompletionSource Source; }

        private readonly List<Waiter> _waiters = new();
        public readonly List<float> Delays = new();
        public double Now { get; private set; } = 1000;

        public UniTask Delay(float seconds, CancellationToken ct)
        {
            Delays.Add(seconds);
            var w = new Waiter { At = Now + seconds, Source = new UniTaskCompletionSource() };
            _waiters.Add(w);
            ct.Register(() => { _waiters.Remove(w); w.Source.TrySetCanceled(ct); });
            return w.Source.Task;
        }

        public void Advance(double seconds)
        {
            double end = Now + seconds;
            while (true)
            {
                Waiter next = null;
                foreach (var w in _waiters) if (w.At <= end && (next == null || w.At < next.At)) next = w;
                if (next == null) break;
                _waiters.Remove(next);
                Now = Math.Max(Now, next.At);
                next.Source.TrySetResult();
            }
            Now = end;
        }
    }

    internal sealed class MemoryStore : IServicesStore
    {
        private readonly Dictionary<string, string> _data = new();
        public bool TryLoad<T>(string key, out T data) where T : class
        {
            data = _data.TryGetValue(key, out var json) ? UnityEngine.JsonUtility.FromJson<T>(json) : null;
            return data != null;
        }
        public bool Save<T>(string key, T data) where T : class { _data[key] = UnityEngine.JsonUtility.ToJson(data); return true; }
    }

    internal sealed class FakeConsent : IConsentProvider
    {
        public static readonly ConsentState Yes = new(ConsentStatus.Obtained, true, true);
        public static readonly ConsentState No = new(ConsentStatus.Obtained, false, false);
        public Func<CancellationToken, UniTask<ConsentState>> OnUpdate = _ => UniTask.FromResult(Yes);
        public Func<CancellationToken, UniTask<ConsentState>> OnForm = _ => UniTask.FromResult(Yes);
        public ConsentState Saved = ConsentState.Denied;
        public int Forms;
        public ConsentState GetSavedState() => Saved;
        public UniTask<ConsentState> UpdateAsync(CancellationToken ct) => OnUpdate(ct);
        public UniTask<ConsentState> ShowFormAsync(CancellationToken ct) { Forms++; return OnForm(ct); }
        public UniTask<ConsentState> ShowPrivacyOptionsAsync(CancellationToken ct) => OnForm(ct);
    }

    internal sealed class FakeAnalytics : IAnalyticsProvider
    {
        public string Name => "Fake";
        public AnalyticsFeatures Features { get; set; } = AnalyticsFeatures.All;
        public bool FailInit, FailEvents;
        public int Inits;
        public readonly List<string> Events = new();
        public readonly List<AdRevenue> Ads = new();
        public readonly List<PurchaseRevenue> Purchases = new();
        public UniTask InitializeAsync(ConsentState consent, CancellationToken ct)
        {
            Inits++;
            if (FailInit) throw new InvalidOperationException("init");
            return SlowInit != null ? SlowInit.Task.AttachExternalCancellation(ct) : UniTask.CompletedTask;
        }
        public UniTaskCompletionSource SlowInit;
        public ConsentState? Consent;
        public void SetConsent(ConsentState consent) => Consent = consent;
        public void LogEvent(string name, IReadOnlyList<AnalyticsParam> parameters)
        {
            if (FailEvents) throw new InvalidOperationException("event");
            Events.Add(name);
            Last[name] = string.Join(" ", parameters);
        }
        public readonly Dictionary<string, string> Last = new();
        public void LogAdRevenue(in AdRevenue revenue) => Ads.Add(revenue);
        public void LogPurchase(in PurchaseRevenue purchase) => Purchases.Add(purchase);
        public void SetUserId(string userId) { }
        public readonly Dictionary<string, string> Properties = new();
        public void SetUserProperty(string name, string value) => Properties[name] = value;
    }

    internal sealed class FakeAds : IAdsProvider
    {
        public readonly bool[] Ready = new bool[6];
        public int FailLoads, FailInits, Inits, Loads, BannersShown, BannersHidden;
        public UniTaskCompletionSource<AdShowOutcome> Show;
        public event Action<AdRevenue> RevenuePaid;
        public UniTask InitializeAsync(ConsentState consent, CancellationToken ct)
        {
            Inits++;
            if (FailInits-- > 0) throw new InvalidOperationException("offline");
            return UniTask.CompletedTask;
        }
        public void SetConsent(ConsentState consent) { }
        public readonly HashSet<AdFormat> Missing = new() { AdFormat.AppOpen };
        public bool NeverAnswer;
        public int FailViews, ViewLoads;
        public bool Supports(AdFormat format) => !Missing.Contains(format);
        public bool IsReady(AdFormat format) => Ready[(int)format];
        public UniTask<bool> LoadAsync(AdFormat format, CancellationToken ct)
        {
            Loads++;
            if (NeverAnswer) return new UniTaskCompletionSource<bool>().Task;
            if (FailLoads-- > 0) return UniTask.FromResult(false);
            Ready[(int)format] = true;
            return UniTask.FromResult(true);
        }
        public UniTask<AdShowOutcome> ShowAsync(AdFormat format, string placement, CancellationToken ct)
        {
            Ready[(int)format] = false;
            Show = new UniTaskCompletionSource<AdShowOutcome>();
            return Show.Task;
        }
        public void Pay(AdRevenue revenue) => RevenuePaid?.Invoke(revenue);
        public UniTask<bool> ShowViewAsync(AdFormat format, string placement, AdViewLayout layout, CancellationToken ct)
        {
            ViewLoads++;
            if (FailViews-- > 0) throw new InvalidOperationException("no fill");
            BannersShown++;
            return UniTask.FromResult(true);
        }
        public void HideView(AdFormat format) => BannersHidden++;
    }

    internal sealed class FakeStore : IIapProvider, IIapOwnership
    {
        public readonly List<string> Confirmed = new();
        public readonly List<string> Started = new();
        public event Action<IapPurchase> Purchased;
        public event Action<string, IapStatus, string> PurchaseFailed;
        public UniTask InitializeAsync(IReadOnlyList<IapProduct> products, CancellationToken ct) => UniTask.CompletedTask;
        /// <summary>Empty = everything costs 1.99 USD; otherwise unlisted products are not available.</summary>
        public readonly Dictionary<string, IapPrice> Prices = new();
        public readonly Dictionary<string, IapSubscriptionOffer> SubscriptionOffers = new();
        public List<IapSubscription> Subscriptions = new();
        public int Refreshes;
        public bool Offline;
        public event Action<IReadOnlyList<IapSubscription>> SubscriptionsFetched;
        public bool TryGetPrice(string id, out IapPrice price)
        {
            price = new IapPrice("$1.99", 1.99, "USD");
            return Prices.Count == 0 || Prices.TryGetValue(id, out price);
        }
        public bool TryGetSubscriptionOffer(string id, out IapSubscriptionOffer offer) => SubscriptionOffers.TryGetValue(id, out offer);
        public void RefreshSubscriptions() { Refreshes++; if (!Offline) SubscriptionsFetched?.Invoke(Subscriptions); }
        public void SendSubscription(string id, string transaction, IapSubscription? state) =>
            Purchased?.Invoke(new IapPurchase(id, transaction, "r") { Subscription = state });
        public void StartPurchase(string id) => Started.Add(id);
        public event Action<IReadOnlyList<string>> OwnedFetched;
        public void SendOwned(params string[] ids) => OwnedFetched?.Invoke(ids);
        public void Confirm(IapPurchase purchase) => Confirmed.Add(purchase.TransactionId);
        public UniTask<bool> RestoreAsync(CancellationToken ct) => UniTask.FromResult(true);
        public void Send(string id, string transaction, bool restored = false) => Purchased?.Invoke(new IapPurchase(id, transaction, "r", restored));
        public void Fail(string id, IapStatus status) => PurchaseFailed?.Invoke(id, status, "x");
    }
}
