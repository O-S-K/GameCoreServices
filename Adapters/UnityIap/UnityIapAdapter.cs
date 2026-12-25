using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Kernel;
using UnityEngine;
using UnityEngine.Purchasing;

namespace GameCore.Services.UnityIap
{
    /// <summary>Google Play and App Store purchases through Unity IAP 5. Products come from the Game Services settings.</summary>
    [GameCoreSettings("Packages/Services", Order = 73, Title = "Unity IAP")]
    [CreateAssetMenu(menuName = "GameCore/Services/Unity IAP", fileName = "UnityIapAdapter")]
    public sealed class UnityIapAdapter : ServicesAdapter
    {
        public override void Install(ServiceContainer container) =>
            container.RegisterSingleton<IIapProvider>(_ => new UnityIapProvider());
    }

    internal sealed class UnityIapProvider : IIapProvider, IIapOwnership, IDisposable
    {
        // Waiting for the store to confirm: the order object is needed again in Confirm.
        private readonly Dictionary<string, PendingOrder> _pending = new(StringComparer.Ordinal);
        private StoreController _store;
        private string _disconnected;
        private UniTaskCompletionSource<string> _fetch;

        public event Action<IapPurchase> Purchased;
        public event Action<string, IapStatus, string> PurchaseFailed;
        public event Action<IReadOnlyList<IapSubscription>> SubscriptionsFetched;
        public event Action<IReadOnlyList<string>> OwnedFetched;

        public async UniTask InitializeAsync(IReadOnlyList<IapProduct> products, CancellationToken ct)
        {
            if (_store == null)
            {
                _store = UnityIAPServices.StoreController();
                _store.OnStoreConnected += OnConnected;
                _store.OnStoreDisconnected += OnDisconnected;
                _store.OnProductsFetched += OnProductsFetched;
                _store.OnProductsFetchFailed += OnProductsFetchFailed;
                _store.OnPurchasePending += OnPending;
                _store.OnPurchaseFailed += OnFailed;
                _store.OnPurchaseDeferred += OnDeferred;
                _store.OnPurchasesFetched += OnPurchasesFetched;
                _store.OnPurchasesFetchFailed += OnPurchasesFetchFailed;
            }

            // Connect() completes without an exception even when the store is unreachable; only the event tells.
            _disconnected = null;
            await _store.Connect().AsUniTask().AttachExternalCancellation(ct);
            if (_disconnected != null) throw new InvalidOperationException(_disconnected);

            var definitions = new List<ProductDefinition>(products.Count);
            foreach (IapProduct p in products)
                if (p != null && !string.IsNullOrEmpty(p.StoreId)) definitions.Add(new ProductDefinition(p.StoreId, p.StoreId, ToUnity(p.Type)));

            _fetch = new UniTaskCompletionSource<string>();
            _store.FetchProducts(definitions);
            string error = await _fetch.Task.AttachExternalCancellation(ct);
            if (error != null) throw new InvalidOperationException(error);

            // Brings back purchases interrupted by a crash, and what this store account already owns.
            _store.FetchPurchases();
        }

        public bool TryGetPrice(string storeProductId, out IapPrice price)
        {
            ProductMetadata data = _store?.GetProductById(storeProductId)?.metadata;
            price = data == null ? default : new IapPrice(data.localizedPriceString, (double)data.localizedPrice, data.isoCurrencyCode);
            return data != null;
        }

        public void RefreshSubscriptions() => _store?.FetchPurchases();

        public bool TryGetSubscriptionOffer(string storeProductId, out IapSubscriptionOffer offer)
        {
            offer = default;
            ProductMetadata data = _store?.GetProductById(storeProductId)?.metadata;
            if (data == null) return false;

            GoogleProductMetadata google = data.GetGoogleProductMetadata();
            if (google != null)
            {
                offer = new IapSubscriptionOffer(IapPeriod.Parse(google.subscriptionPeriod), IapPeriod.Parse(google.freeTrialPeriod),
                    google.introductoryPrice, IapPeriod.Parse(google.introductoryPricePeriod), google.introductoryPriceCycles);
                return !offer.Period.IsEmpty;
            }

            Dictionary<string, string> apple = _store.AppleStoreExtendedProductService?.GetIntroductoryPriceDictionary();
            return apple != null && apple.TryGetValue(storeProductId, out string json) && AppleIntroOffer.TryParse(json, out offer);
        }

        public void StartPurchase(string storeProductId)
        {
            if (_store?.GetProductById(storeProductId) == null)
                throw new InvalidOperationException($"'{storeProductId}' is not available in the store.");
            _store.PurchaseProduct(storeProductId);
        }

        public void Confirm(IapPurchase purchase)
        {
            if (!_pending.Remove(purchase.TransactionId, out PendingOrder order)) return; // already confirmed in the store
            _store.ConfirmPurchase(order);
        }

        public async UniTask<bool> RestoreAsync(CancellationToken ct)
        {
            var done = new UniTaskCompletionSource<bool>();
            _store.RestoreTransactions((ok, _) => done.TrySetResult(ok));
            bool restored = await done.Task.AttachExternalCancellation(ct);
            if (restored) _store.FetchPurchases();
            return restored;
        }

        private void OnConnected() => _disconnected = null;
        private void OnDisconnected(StoreConnectionFailureDescription failure) => _disconnected = failure?.Message ?? "Store disconnected.";
        private void OnProductsFetched(List<Product> products) => _fetch?.TrySetResult(null);

        // Raised for the products that failed; the others still work.
        private void OnProductsFetchFailed(ProductFetchFailed failure)
        {
            if (_store.GetProducts().Count == 0) _fetch?.TrySetResult($"No product could be loaded: {failure.FailureReason}");
            else _fetch?.TrySetResult(null);
            Debug.LogWarning($"[GameCore.Services] Not available in the store: {string.Join(", ", failure.FailedFetchProducts.Select(p => p.storeSpecificId))} ({failure.FailureReason})");
        }

        private void OnPending(PendingOrder order)
        {
            string transaction = order.Info.TransactionID;
            if (!string.IsNullOrEmpty(transaction)) _pending[transaction] = order;
            Purchased?.Invoke(new IapPurchase(ProductId(order), transaction, order.Info.Receipt) { Subscription = SubscriptionOf(order) });
        }

        private void OnPurchasesFetched(Orders orders)
        {
            // Pending orders arrive through OnPurchasePending. Confirmed ones are what the player already owns.
            foreach (ConfirmedOrder order in orders.ConfirmedOrders)
            {
                Product product = ProductOf(order);
                if (product == null || product.definition.type == ProductType.Consumable || HasEnded(InfoOf(order))) continue;
                Purchased?.Invoke(new IapPurchase(product.definition.id, order.Info.TransactionID, order.Info.Receipt, isRestored: true)
                {
                    Subscription = SubscriptionOf(order)
                });
            }

            var subscriptions = new List<IapSubscription>();
            foreach (Order order in orders.ConfirmedOrders.Cast<Order>().Concat(orders.PendingOrders))
            {
                if (ProductOf(order)?.definition.type != ProductType.Subscription || HasEnded(InfoOf(order))) continue;
                subscriptions.Add(SubscriptionOf(order) ?? new IapSubscription(ProductId(order), DateTime.MinValue));
            }
            SubscriptionsFetched?.Invoke(subscriptions);

            List<string> listed = orders.ConfirmedOrders.Cast<Order>().Concat(orders.PendingOrders).Select(ProductId).ToList();
            if (!listed.Contains("")) OwnedFetched?.Invoke(listed); // an unreadable order could be the product that seems to be missing
        }

        private static SubscriptionInfo InfoOf(Order order)
        {
            string id = ProductOf(order)?.definition.storeSpecificId;
            return order.Info.PurchasedProductInfo?.FirstOrDefault(i => i != null && i.productId == id)?.subscriptionInfo;
        }

        // Google Play only lists running subscriptions. Apple may list one that was refunded or has run out.
        private static bool HasEnded(SubscriptionInfo info)
        {
            if (info == null) return false;
#if UNITY_IOS || UNITY_TVOS || UNITY_STANDALONE_OSX
            if (info.IsCancelled() == Result.True) return true;
#endif
            return ExpiryOf(info) > DateTime.MinValue && info.IsExpired() == Result.True;
        }

        private static IapSubscription? SubscriptionOf(Order order)
        {
            if (ProductOf(order)?.definition.type != ProductType.Subscription) return null;
            SubscriptionInfo info = InfoOf(order);
            if (info == null || HasEnded(info)) return null;
            return new IapSubscription(ProductId(order), ExpiryOf(info), info.IsFreeTrial() == Result.True, info.IsIntroductoryPricePeriod() == Result.True,
                info.IsAutoRenewing() != Result.False);
        }

        // Unity answers 1970 or nothing when the period is unknown.
        private static DateTime ExpiryOf(SubscriptionInfo info)
        {
            DateTime date = info.GetExpireDate();
            if (date.Year < 2000) return DateTime.MinValue;
            return date.Kind == DateTimeKind.Local ? date.ToUniversalTime() : DateTime.SpecifyKind(date, DateTimeKind.Utc);
        }

        private void OnPurchasesFetchFailed(PurchasesFetchFailureDescription failure) =>
            Debug.LogWarning($"[GameCore.Services] Earlier purchases could not be loaded: {failure.Message}");

        private void OnFailed(FailedOrder order) => PurchaseFailed?.Invoke(ProductId(order),
            order.FailureReason switch
            {
                PurchaseFailureReason.UserCancelled => IapStatus.Cancelled,
                PurchaseFailureReason.StoreNotConnected or PurchaseFailureReason.PurchasingUnavailable => IapStatus.NotReady,
                _ => IapStatus.Failed
            },
            $"{order.FailureReason}: {order.Details}");

        private void OnDeferred(DeferredOrder order) => PurchaseFailed?.Invoke(ProductId(order), IapStatus.Deferred, "Waiting for payment or approval.");

        private static Product ProductOf(Order order) => order.CartOrdered?.Items().FirstOrDefault()?.Product;
        private static string ProductId(Order order) => ProductOf(order)?.definition.id ?? "";

        private static ProductType ToUnity(IapProductType type) => type switch
        {
            IapProductType.NonConsumable => ProductType.NonConsumable,
            IapProductType.Subscription => ProductType.Subscription,
            _ => ProductType.Consumable
        };

        public void Dispose()
        {
            if (_store == null) return;
            _store.OnStoreConnected -= OnConnected;
            _store.OnStoreDisconnected -= OnDisconnected;
            _store.OnProductsFetched -= OnProductsFetched;
            _store.OnProductsFetchFailed -= OnProductsFetchFailed;
            _store.OnPurchasePending -= OnPending;
            _store.OnPurchaseFailed -= OnFailed;
            _store.OnPurchaseDeferred -= OnDeferred;
            _store.OnPurchasesFetched -= OnPurchasesFetched;
            _store.OnPurchasesFetchFailed -= OnPurchasesFetchFailed;
            _store = null;
        }
    }
}
