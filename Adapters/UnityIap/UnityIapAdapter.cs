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

    internal sealed class UnityIapProvider : IIapProvider, IDisposable
    {
        // Waiting for the store to confirm: the order object is needed again in Confirm.
        private readonly Dictionary<string, PendingOrder> _pending = new(StringComparer.Ordinal);
        private StoreController _store;
        private string _disconnected;
        private UniTaskCompletionSource<string> _fetch;

        public event Action<IapPurchase> Purchased;
        public event Action<string, IapStatus, string> PurchaseFailed;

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
            Purchased?.Invoke(new IapPurchase(ProductId(order), transaction, order.Info.Receipt));
        }

        private void OnPurchasesFetched(Orders orders)
        {
            // Pending orders arrive through OnPurchasePending. Confirmed ones are what the player already owns.
            foreach (ConfirmedOrder order in orders.ConfirmedOrders)
            {
                Product product = ProductOf(order);
                if (product == null || product.definition.type == ProductType.Consumable) continue;
                Purchased?.Invoke(new IapPurchase(product.definition.id, order.Info.TransactionID, order.Info.Receipt, isRestored: true));
            }
        }

        private void OnPurchasesFetchFailed(PurchasesFetchFailureDescription failure) =>
            Debug.LogWarning($"[GameCore.Services] Earlier purchases could not be loaded: {failure.Message}");

        private void OnFailed(FailedOrder order) => PurchaseFailed?.Invoke(ProductId(order),
            order.FailureReason == PurchaseFailureReason.UserCancelled ? IapStatus.Cancelled : IapStatus.Failed,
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
