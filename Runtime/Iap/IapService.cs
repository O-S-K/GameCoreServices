using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Kernel;

namespace GameCore.Services
{
    /// <summary>
    /// Order for every purchase, new or left over from a crash: check the receipt, give the item, record the transaction,
    /// and only then confirm it to the store. Anything that fails earlier leaves the purchase pending, so the store
    /// sends it again and the player never loses a paid item.
    /// </summary>
    public sealed class IapService : IIapService, IDisposable
    {
        internal const string LedgerKey = "iap_ledger";
        private const int MaxTransactions = 1000;

        [Serializable]
        internal sealed class Ledger
        {
            public List<string> Transactions = new();
            public List<string> Owned = new();
        }

        private readonly IIapProvider _provider;
        private readonly IReadOnlyList<IapProduct> _products;
        private readonly IReceiptValidator _validator;
        private readonly IServicesStore _store;
        private readonly IServicesClock _clock;
        private readonly IAnalyticsService _analytics;
        private readonly ILogService _log;
        private readonly CancellationTokenSource _lifetime = new();
        private readonly Ledger _ledger;
        private readonly Queue<IapPurchase> _queue = new();
        private readonly List<IapPurchase> _retry = new();

        private IapDelivery _delivery;
        private UniTaskCompletionSource<IapResult> _active;
        private string _activeProductId;
        private bool _processing;
        private bool _initializing;
        private bool _retryScheduled;
        private int _retryAttempt;

        public bool IsReady { get; private set; }
        public bool IsPurchasing => _active != null;
        public event Action Ready;
        public event Action<IapPurchase> Delivered;
        public event Action OwnershipChanged;

        public IapService(IIapProvider provider, IReadOnlyList<IapProduct> products, IServicesStore store, IServicesClock clock,
            IReceiptValidator validator = null, IAnalyticsService analytics = null, ILogService log = null)
        {
            _provider = provider;
            _products = products ?? Array.Empty<IapProduct>();
            _store = store ?? throw new ArgumentNullException(nameof(store));
            _clock = clock ?? throw new ArgumentNullException(nameof(clock));
            _validator = validator;
            _analytics = analytics;
            _log = log;
            _ledger = store.TryLoad(LedgerKey, out Ledger saved) ? saved : new Ledger();
            _ledger.Transactions ??= new List<string>();
            _ledger.Owned ??= new List<string>();
            if (_provider == null) return;
            _provider.Purchased += OnPurchased;
            _provider.PurchaseFailed += OnPurchaseFailed;
        }

        public void SetDelivery(IapDelivery delivery)
        {
            _delivery = delivery;
            Process();
        }

        /// <summary>Connects to the store and keeps trying while offline.</summary>
        public async UniTask InitializeAsync(CancellationToken ct = default)
        {
            if (_provider == null || IsReady || _initializing || _products.Count == 0) return;
            _initializing = true;
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct, _lifetime.Token);
                for (int attempt = 0; !IsReady; attempt++)
                {
                    try
                    {
                        await _provider.InitializeAsync(_products, cts.Token);
                        await UniTask.SwitchToMainThread();
                        cts.Token.ThrowIfCancellationRequested();
                        IsReady = true;
                    }
                    catch (Exception ex) when (!cts.IsCancellationRequested)
                    {
                        _log?.Warn($"Store is not available: {ex.Message}", "Services");
                        await _clock.Delay(Backoff.Seconds(attempt, 2f, 64f), cts.Token);
                        await UniTask.SwitchToMainThread();
                    }
                }
            }
            finally { _initializing = false; }
            Raise(() => Ready?.Invoke());
        }

        public bool TryGetPrice(string productId, out IapPrice price)
        {
            price = default;
            IapProduct product = FindById(productId);
            return IsReady && product != null && _provider.TryGetPrice(product.StoreId, out price);
        }

        public bool IsOwned(string productId) => _ledger.Owned.Contains(productId);

        public async UniTask<IapResult> PurchaseAsync(string productId, CancellationToken ct = default)
        {
            IapProduct product = FindById(productId);
            if (product == null) return new IapResult(IapStatus.UnknownProduct, productId, "Not in the product catalog.");
            if (!IsReady) return new IapResult(IapStatus.NotReady, productId);
            if (_delivery == null) return new IapResult(IapStatus.NotReady, productId, "Call SetDelivery before selling anything.");
            if (product.Type == IapProductType.NonConsumable && IsOwned(productId)) return new IapResult(IapStatus.AlreadyOwned, productId);
            if (_active != null) return new IapResult(IapStatus.Busy, productId);

            var active = _active = new UniTaskCompletionSource<IapResult>();
            _activeProductId = productId;
            _analytics?.Log("iap_start", new AnalyticsParam("product", productId));
            try { _provider.StartPurchase(product.StoreId); }
            catch (Exception ex) { Finish(productId, IapStatus.Failed, ex.Message); }

            // Cancelling stops the waiting only. A purchase that still goes through is delivered as usual.
            try { return await active.Task.AttachExternalCancellation(ct); }
            finally { if (_active == active) _active = null; }
        }

        public async UniTask<bool> RestoreAsync(CancellationToken ct = default)
        {
            if (!IsReady) return false;
            bool ok = false;
            try { ok = await _provider.RestoreAsync(ct); }
            catch (Exception ex) when (!ct.IsCancellationRequested) { _log?.Warn($"Restore failed: {ex.Message}", "Services"); }
            await UniTask.SwitchToMainThread();
            return ok;
        }

        private void OnPurchased(IapPurchase purchase) => ServicesMainThread.Post(() =>
        {
            if (purchase == null || _lifetime.IsCancellationRequested) return;
            _queue.Enqueue(purchase);
            Process();
        });

        private void OnPurchaseFailed(string storeProductId, IapStatus status, string error) => ServicesMainThread.Post(() =>
        {
            string id = FindByStoreId(storeProductId)?.Id ?? storeProductId;
            if (status == IapStatus.Failed) _log?.Warn($"Purchase of '{id}' failed: {error}", "Services");
            _analytics?.Log("iap_fail", new AnalyticsParam("product", id), new AnalyticsParam("reason", status.ToString().ToLowerInvariant()));
            Finish(id, status, error);
        });

        private void Process()
        {
            if (!_processing && _delivery != null && _queue.Count > 0) ProcessAsync().Forget();
        }

        // One purchase at a time, so a purchase reported twice cannot be delivered twice in parallel.
        private async UniTaskVoid ProcessAsync()
        {
            _processing = true;
            try
            {
                while (_queue.Count > 0 && !_lifetime.IsCancellationRequested)
                    await HandleAsync(_queue.Dequeue());
            }
            finally { _processing = false; }
            ScheduleRetry();
        }

        private async UniTask HandleAsync(IapPurchase purchase)
        {
            IapProduct product = FindByStoreId(purchase.StoreProductId);
            if (product == null || string.IsNullOrEmpty(purchase.TransactionId))
            {
                // Not confirmed on purpose: a later version of the game may know this product.
                _log?.Error($"Purchase of '{purchase.StoreProductId}' cannot be delivered: unknown product or no transaction id.", "Services");
                Finish(product?.Id ?? purchase.StoreProductId, IapStatus.Failed, "Unknown product or transaction.");
                return;
            }
            purchase.Product = product;

            if (_ledger.Transactions.Contains(purchase.TransactionId))
            {
                // Delivered before, but the app stopped before the store heard about it.
                if (AddOwned(product)) SaveLedger();
                Confirm(purchase);
                Finish(product.Id, IapStatus.Success);
                return;
            }

            ReceiptVerdict verdict = await CheckReceiptAsync(purchase);
            if (verdict == ReceiptVerdict.Invalid)
            {
                _log?.Error($"Receipt for '{product.Id}' is not genuine; nothing was given.", "Services");
                _analytics?.Log("iap_invalid_receipt", new AnalyticsParam("product", product.Id));
                Finish(product.Id, IapStatus.InvalidReceipt);
                return;
            }

            bool delivered = false;
            if (verdict == ReceiptVerdict.Valid)
            {
                try { delivered = await _delivery(purchase, _lifetime.Token); }
                catch (Exception ex) { _log?.Error($"Delivering '{product.Id}' failed: {ex.Message}", "Services"); }
                await UniTask.SwitchToMainThread();
            }

            if (!delivered)
            {
                _retry.Add(purchase);
                Finish(product.Id, IapStatus.PendingDelivery);
                return;
            }

            _retryAttempt = 0;
            _ledger.Transactions.Add(purchase.TransactionId);
            if (_ledger.Transactions.Count > MaxTransactions) _ledger.Transactions.RemoveAt(0);
            bool newlyOwned = AddOwned(product);
            SaveLedger();
            Confirm(purchase);

            if (!purchase.IsRestored)
            {
                _provider.TryGetPrice(product.StoreId, out IapPrice price);
                _analytics?.LogPurchase(new PurchaseRevenue(product.Id, purchase.TransactionId, price.Amount, price.Currency));
            }
            if (newlyOwned) Raise(() => OwnershipChanged?.Invoke());
            Raise(() => Delivered?.Invoke(purchase));
            Finish(product.Id, IapStatus.Success);
        }

        private async UniTask<ReceiptVerdict> CheckReceiptAsync(IapPurchase purchase)
        {
            if (_validator == null) return ReceiptVerdict.Valid;
            ReceiptVerdict verdict = ReceiptVerdict.Unavailable;
            try { verdict = await _validator.ValidateAsync(purchase, _lifetime.Token); }
            catch (Exception ex) { _log?.Warn($"Receipt check failed: {ex.Message}", "Services"); }
            await UniTask.SwitchToMainThread();
            return verdict;
        }

        private void ScheduleRetry()
        {
            if (_retry.Count == 0 || _retryScheduled || _lifetime.IsCancellationRequested) return;
            _retryScheduled = true;
            RetryLaterAsync().Forget();
        }

        private async UniTaskVoid RetryLaterAsync()
        {
            try { await _clock.Delay(Backoff.Seconds(_retryAttempt++, 5f, 300f), _lifetime.Token); }
            catch (OperationCanceledException) { return; }
            await UniTask.SwitchToMainThread();
            _retryScheduled = false;
            for (int i = 0; i < _retry.Count; i++) _queue.Enqueue(_retry[i]);
            _retry.Clear();
            Process();
        }

        private bool AddOwned(IapProduct product)
        {
            if (product.Type != IapProductType.NonConsumable || _ledger.Owned.Contains(product.Id)) return false;
            _ledger.Owned.Add(product.Id);
            return true;
        }

        private void SaveLedger()
        {
            if (!_store.Save(LedgerKey, _ledger)) _log?.Error("Could not save the purchase ledger.", "Services");
        }

        private void Confirm(IapPurchase purchase)
        {
            try { _provider.Confirm(purchase); }
            catch (Exception ex) { _log?.Warn($"Confirming '{purchase.StoreProductId}' failed; the store will send it again: {ex.Message}", "Services"); }
        }

        private void Finish(string productId, IapStatus status, string error = null)
        {
            if (_active == null || _activeProductId != productId) return;
            var active = _active;
            _active = null;
            active.TrySetResult(new IapResult(status, productId, error));
        }

        private void Raise(Action call)
        {
            try { call(); }
            catch (Exception ex) { _log?.Error($"Purchase listener failed: {ex}", "Services"); }
        }

        private IapProduct FindById(string id)
        {
            for (int i = 0; i < _products.Count; i++) if (_products[i] != null && _products[i].Id == id) return _products[i];
            return null;
        }

        private IapProduct FindByStoreId(string storeId)
        {
            for (int i = 0; i < _products.Count; i++) if (_products[i] != null && _products[i].StoreId == storeId) return _products[i];
            return null;
        }

        public void Dispose()
        {
            if (_lifetime.IsCancellationRequested) return;
            if (_provider != null)
            {
                _provider.Purchased -= OnPurchased;
                _provider.PurchaseFailed -= OnPurchaseFailed;
            }
            _lifetime.Cancel();
        }
    }
}
