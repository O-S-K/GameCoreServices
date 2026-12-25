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
        /// <summary>Google Play errors can reach us as an empty list, so one launch without the product is no proof of a refund.</summary>
        internal const int LaunchesUntilRefunded = 3;
        /// <summary>Seconds of running game, the time behind the payment window is not counted.</summary>
        internal const int StoreAnswerSeconds = 120;
        private const float MaxSubscriptionWait = 6 * 3600f;
        /// <summary>How long a subscription keeps working after its known end while the store cannot be asked.</summary>
        public static readonly TimeSpan SubscriptionGrace = TimeSpan.FromDays(1);

        [Serializable]
        internal sealed class Ledger
        {
            public List<string> Transactions = new();
            public List<string> Owned = new();
            /// <summary>Owned products and running subscriptions the store did not list, one entry for each launch in a row.</summary>
            public List<string> Missing = new();
            public List<SubscriptionRecord> Subscriptions = new();
            public long LatestUtcTicks;
        }

        [Serializable]
        internal sealed class SubscriptionRecord
        {
            public string ProductId;
            public long ExpiresUtcTicks;
            public bool FreeTrial;
            public bool Introductory;
            public bool Renewing;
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
        private readonly IUtcNow _utc;
        private readonly TrustedTime _time;
        /// <summary>Reported by the store in this session, so the device clock at launch does not matter for them.</summary>
        private readonly HashSet<string> _confirmed = new(StringComparer.Ordinal);
        private readonly HashSet<string> _subscribed = new(StringComparer.Ordinal);
        /// <summary>With a receipt validator: subscriptions whose receipt was accepted, and what the store said about the others.</summary>
        private readonly HashSet<string> _verified = new(StringComparer.Ordinal);
        private readonly Dictionary<string, IapSubscription> _unverified = new(StringComparer.Ordinal);
        private readonly HashSet<string> _boughtNow = new(StringComparer.Ordinal);
        private bool _ownedChecked;
        private bool _subscriptionsChecked;
        private bool _watching;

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
        public event Action<string> SubscriptionChanged;

        public IapService(IIapProvider provider, IReadOnlyList<IapProduct> products, IServicesStore store, IServicesClock clock,
            IReceiptValidator validator = null, IAnalyticsService analytics = null, ILogService log = null, IUtcNow utc = null)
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
            _ledger.Missing ??= new List<string>();
            _ledger.Subscriptions ??= new List<SubscriptionRecord>();
            _utc = utc ?? new SystemUtcNow();
            _time = new TrustedTime(_utc, clock, TrustedTime.FromTicks(_ledger.LatestUtcTicks));
            foreach (SubscriptionRecord record in _ledger.Subscriptions)
                if (IsActive(record)) _subscribed.Add(record.ProductId);
            if (_provider == null) return;
            _provider.SubscriptionsFetched += OnSubscriptionsFetched;
            _provider.Purchased += OnPurchased;
            _provider.PurchaseFailed += OnPurchaseFailed;
            if (_provider is IIapOwnership ownership) ownership.OwnedFetched += OnOwnedFetched;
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
            WatchSubscriptions();
        }

        public bool TryGetPrice(string productId, out IapPrice price)
        {
            price = default;
            IapProduct product = FindById(productId);
            return IsReady && product != null && _provider.TryGetPrice(product.StoreId, out price);
        }

        public bool IsOwned(string productId) => _ledger.Owned.Contains(productId);

        public bool HasNoAds
        {
            get
            {
                for (int i = 0; i < _products.Count; i++)
                {
                    IapProduct p = _products[i];
                    if (p != null && p.RemovesAds && (IsOwned(p.Id) || IsSubscribed(p.Id))) return true;
                }
                return false;
            }
        }

        public bool IsSubscribed(string productId) => TryGetSubscription(productId, out _);

        public bool TryGetSubscription(string productId, out IapSubscription subscription)
        {
            subscription = default;
            SubscriptionRecord record = FindRecord(productId);
            if (record == null || !IsActive(record)) return false;
            subscription = new IapSubscription(FindById(productId)?.StoreId ?? productId, TrustedTime.FromTicks(record.ExpiresUtcTicks),
                record.FreeTrial, record.Introductory, record.Renewing);
            return true;
        }

        public bool TryGetSubscriptionOffer(string productId, out IapSubscriptionOffer offer)
        {
            offer = default;
            IapProduct product = FindById(productId);
            return IsReady && product != null && product.Type == IapProductType.Subscription && _provider.TryGetSubscriptionOffer(product.StoreId, out offer);
        }

        public async UniTask<IapResult> PurchaseAsync(string productId, CancellationToken ct = default)
        {
            IapProduct product = FindById(productId);
            if (product == null) return new IapResult(IapStatus.UnknownProduct, productId, "Not in the product catalog.");
            if (!IsReady) return new IapResult(IapStatus.NotReady, productId);
            if (_delivery == null)
            {
                _log?.Error("Call OnGiveItem before selling anything.", "Services");
                return new IapResult(IapStatus.NotReady, productId, "Call OnGiveItem before selling anything.");
            }
            if (product.Type == IapProductType.NonConsumable && IsOwned(productId)) return new IapResult(IapStatus.AlreadyOwned, productId);
            if (_confirmed.Contains(productId) && TryGetSubscription(productId, out IapSubscription current) && current.IsAutoRenewing)
                return new IapResult(IapStatus.AlreadyOwned, productId);
            if (_active != null) return new IapResult(IapStatus.Busy, productId);

            var active = _active = new UniTaskCompletionSource<IapResult>();
            _activeProductId = productId;
            ServicesMonitor.Record(MonitorKind.Iap, "Purchase started", productId);
            LogIap("iap_start", product);
            try { _provider.StartPurchase(product.StoreId); }
            catch (Exception ex) { Finish(productId, IapStatus.Failed, ex.Message); }
            GiveUpWaitingAsync(active, productId).Forget();

            // Cancelling stops the waiting only. A purchase that still goes through is delivered as usual.
            try { return await active.Task.AttachExternalCancellation(ct); }
            finally { if (_active == active) _active = null; }
        }

        // Some stores never answer. Without this, every later purchase would be refused as Busy until the next launch.
        private async UniTaskVoid GiveUpWaitingAsync(UniTaskCompletionSource<IapResult> purchase, string productId)
        {
            try
            {
                for (int i = 0; i < StoreAnswerSeconds && _active == purchase; i++) await _clock.Delay(1f, _lifetime.Token);
            }
            catch (OperationCanceledException) { return; }
            await UniTask.SwitchToMainThread();
            if (_active != purchase) return;
            _log?.Warn($"The store did not answer for '{productId}'.", "Services");
            // Pending, not failed: the player may have paid, and then the item is still delivered when the store reports it.
            Finish(productId, IapStatus.PendingDelivery, "The store did not answer.");
        }

        // "price", not "value": Google Analytics counts "value" as revenue, and purchases are already reported on their own.
        private void LogIap(string name, IapProduct product, params AnalyticsParam[] more)
        {
            if (_analytics == null) return;
            var list = new List<AnalyticsParam>(4 + more.Length)
            {
                new("product", product.Id),
                new("product_type", product.Type.ToString().ToLowerInvariant())
            };
            if (_provider.TryGetPrice(product.StoreId, out IapPrice price))
            {
                list.Add(new AnalyticsParam("price", price.Amount));
                list.Add(new AnalyticsParam("currency", price.Currency));
            }
            list.AddRange(more);
            _analytics.Log(name, list.ToArray());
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
            // A store may not tell which product failed; then it is the one being bought.
            string id = FindByStoreId(storeProductId)?.Id ?? (string.IsNullOrEmpty(storeProductId) ? _activeProductId ?? "" : storeProductId);
            ServicesMonitor.Record(MonitorKind.Iap, $"Purchase {status}", $"{id} {error}", status == IapStatus.Failed);
            if (status is IapStatus.Failed or IapStatus.NotReady) _log?.Warn($"Purchase of '{id}' failed: {error}", "Services");
            IapProduct failed = FindById(id);
            var reason = new AnalyticsParam("reason", status.ToString().ToLowerInvariant());
            if (failed != null) LogIap("iap_fail", failed, reason);
            else _analytics?.Log("iap_fail", new AnalyticsParam("product", id), reason);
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
                bool ownedAgain = AddOwned(product); // the store lists it again after it was missing
                if (ownedAgain) SaveLedger();
                ApplySubscription(purchase, isNew: false);
                Confirm(purchase);
                if (ownedAgain) Raise(() => OwnershipChanged?.Invoke());
                Finish(product.Id, IapStatus.Success);
                return;
            }

            ReceiptVerdict verdict = await CheckReceiptAsync(purchase);
            if (_validator != null) ServicesMonitor.Record(MonitorKind.Iap, $"Receipt {verdict}", product.Id, verdict != ReceiptVerdict.Valid);
            if (verdict == ReceiptVerdict.Invalid)
            {
                _log?.Error($"Receipt for '{product.Id}' is not genuine; nothing was given.", "Services");
                _analytics?.Log("iap_invalid_receipt", new AnalyticsParam("product", product.Id));
                _unverified.Remove(product.Id);
                if (!_verified.Contains(product.Id) && Forget(product.Id)) PublishSubscriptions(new List<string> { product.Id });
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
                ServicesMonitor.Record(MonitorKind.Iap, "Delivery pending", $"{product.Id} {purchase.TransactionId}", true);
                _retry.Add(purchase);
                Finish(product.Id, IapStatus.PendingDelivery);
                return;
            }

            _retryAttempt = 0;
            _ledger.Transactions.Add(purchase.TransactionId);
            if (_ledger.Transactions.Count > MaxTransactions) _ledger.Transactions.RemoveAt(0);
            bool newlyOwned = AddOwned(product);
            if (!purchase.IsRestored) _boughtNow.Add(product.Id);
            SaveLedger();
            Confirm(purchase);
            ServicesMonitor.Record(MonitorKind.Iap, purchase.IsRestored ? "Restored" : "Delivered", $"{product.Id} {purchase.TransactionId}");
            ApplySubscription(purchase, isNew: true);

            if (!purchase.IsRestored)
            {
                _provider.TryGetPrice(product.StoreId, out IapPrice price);
                _analytics?.LogPurchase(new PurchaseRevenue(product.Id, purchase.TransactionId, price.Amount, price.Currency));
                LogIap("iap_success", product);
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

        private void OnOwnedFetched(IReadOnlyList<string> listed) => ServicesMainThread.Post(() =>
        {
            if (listed == null || _lifetime.IsCancellationRequested) return;
            bool countThisLaunch = !_ownedChecked;
            _ownedChecked = true;
            var found = new HashSet<string>(listed, StringComparer.Ordinal);
            bool changed = false, lost = false;
            for (int i = 0; i < _products.Count; i++)
            {
                IapProduct product = _products[i];
                if (product == null || product.Type != IapProductType.NonConsumable || !_ledger.Owned.Contains(product.Id)) continue;
                string id = product.Id;
                if (found.Contains(product.StoreId) || _boughtNow.Contains(id)) // the list may be older than the purchase
                {
                    changed |= _ledger.Missing.RemoveAll(m => m == id) > 0;
                    continue;
                }
                if (!countThisLaunch) continue;
                changed = true;
                if (!MissedTooOften(id)) continue;
                _ledger.Owned.Remove(id);
                lost = true;
                ServicesMonitor.Record(MonitorKind.Iap, "No longer owned", id);
            }
            if (changed) SaveLedger();
            if (lost) Raise(() => OwnershipChanged?.Invoke());
        });

        private bool MissedTooOften(string productId)
        {
            _ledger.Missing.Add(productId);
            if (_ledger.Missing.FindAll(m => m == productId).Count < LaunchesUntilRefunded) return false;
            _ledger.Missing.RemoveAll(m => m == productId);
            return true;
        }

        // --------------------------------------------------------------------------------------------- subscriptions

        private void OnSubscriptionsFetched(IReadOnlyList<IapSubscription> active) => ServicesMainThread.Post(() =>
        {
            if (_lifetime.IsCancellationRequested) return;
            bool countThisLaunch = !_subscriptionsChecked;
            _subscriptionsChecked = true;
            var changed = new List<string>();
            for (int i = 0; i < _products.Count; i++)
            {
                IapProduct product = _products[i];
                if (product == null || product.Type != IapProductType.Subscription) continue;
                if (TryFind(active, product.StoreId, out IapSubscription state))
                {
                    _ledger.Missing.RemoveAll(m => m == product.Id);
                    if (_validator != null && !_verified.Contains(product.Id) && FindRecord(product.Id) == null) _unverified[product.Id] = state;
                    else if (Store(product.Id, state)) changed.Add(product.Id);
                }
                else
                {
                    // Could be an error of the store: the paid period goes on, unless this happens at every launch.
                    _confirmed.Remove(product.Id);
                    _unverified.Remove(product.Id);
                    SubscriptionRecord record = FindRecord(product.Id);
                    if (record == null || (IsActive(record) && !(countThisLaunch && MissedTooOften(product.Id)))) continue;
                    if (Forget(product.Id)) changed.Add(product.Id);
                }
            }
            PublishSubscriptions(changed);
        });

        private static bool TryFind(IReadOnlyList<IapSubscription> list, string storeId, out IapSubscription found)
        {
            found = default;
            if (list == null) return false;
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i].StoreProductId != storeId) continue;
                found = list[i];
                return true;
            }
            return false;
        }

        private void ApplySubscription(IapPurchase purchase, bool isNew)
        {
            if (purchase.Product.Type != IapProductType.Subscription) return;
            _verified.Add(purchase.Product.Id);
            IapSubscription? state = purchase.Subscription;
            if (_unverified.Remove(purchase.Product.Id, out IapSubscription listed)) state = listed;
            if (state.HasValue)
            {
                if (Store(purchase.Product.Id, state.Value)) PublishSubscriptions(new List<string> { purchase.Product.Id });
                return;
            }
            // A restored or repeated purchase can be an old one; only the store's list tells whether it still runs.
            if (!isNew || purchase.IsRestored) return;
            if (Store(purchase.Product.Id, new IapSubscription(purchase.StoreProductId, DateTime.MinValue)))
                PublishSubscriptions(new List<string> { purchase.Product.Id });
            RefreshSubscriptions();
        }

        private bool Store(string productId, IapSubscription state)
        {
            _confirmed.Add(productId);
            SubscriptionRecord record = FindRecord(productId);
            bool isNew = record == null;
            if (isNew) _ledger.Subscriptions.Add(record = new SubscriptionRecord { ProductId = productId });
            // Without an end date, only the grace period is kept for the next offline launch.
            long expires = (state.HasExpiry ? state.ExpiresAtUtc : _utc.UtcNow).Ticks;
            bool same = !isNew && record.FreeTrial == state.IsFreeTrial && record.Introductory == state.IsIntroductoryPeriod
                && record.Renewing == state.IsAutoRenewing && (record.ExpiresUtcTicks == expires || !state.HasExpiry);
            record.ExpiresUtcTicks = expires;
            record.FreeTrial = state.IsFreeTrial;
            record.Introductory = state.IsIntroductoryPeriod;
            record.Renewing = state.IsAutoRenewing;
            return !same;
        }

        private bool Forget(string productId)
        {
            _confirmed.Remove(productId);
            _unverified.Remove(productId);
            _ledger.Missing.RemoveAll(m => m == productId);
            return _ledger.Subscriptions.RemoveAll(r => r.ProductId == productId) > 0;
        }

        private void PublishSubscriptions(List<string> changed)
        {
            SyncSubscribed(changed);
            if (_ledger.Subscriptions.Count > 0 || changed.Count > 0)
            {
                _ledger.LatestUtcTicks = _time.Now.Ticks;
                SaveLedger();
            }
            if (changed.Count == 0) return;
            foreach (string id in changed)
            {
                bool active = _subscribed.Contains(id);
                ServicesMonitor.Record(MonitorKind.Iap, active ? "Subscription active" : "Subscription ended", id);
                Raise(() => SubscriptionChanged?.Invoke(id));
            }
            Raise(() => OwnershipChanged?.Invoke());
            WatchSubscriptions();
        }

        // Adds the ids whose active state flipped since the last call.
        private void SyncSubscribed(List<string> changed)
        {
            for (int i = 0; i < _products.Count; i++)
            {
                string id = _products[i]?.Id;
                if (id == null) continue;
                bool active = IsSubscribed(id);
                if (active == _subscribed.Contains(id)) continue;
                if (active) _subscribed.Add(id);
                else _subscribed.Remove(id);
                if (!changed.Contains(id)) changed.Add(id);
            }
        }

        private bool IsActive(SubscriptionRecord record)
        {
            // The store's answer of this session is compared with the same device clock it was computed with. A saved answer is
            // compared with the latest time ever seen, so setting the clock back does not extend it.
            DateTime now = _confirmed.Contains(record.ProductId) ? _utc.UtcNow : _time.Now;
            return now < TrustedTime.FromTicks(record.ExpiresUtcTicks) + SubscriptionGrace;
        }

        private SubscriptionRecord FindRecord(string productId)
        {
            for (int i = 0; i < _ledger.Subscriptions.Count; i++)
                if (_ledger.Subscriptions[i].ProductId == productId) return _ledger.Subscriptions[i];
            return null;
        }

        private void RefreshSubscriptions()
        {
            if (!IsReady) return;
            try { _provider.RefreshSubscriptions(); }
            catch (Exception ex) { _log?.Warn($"Subscriptions could not be refreshed: {ex.Message}", "Services"); }
        }

        private void WatchSubscriptions()
        {
            if (!_watching && _ledger.Subscriptions.Count > 0 && !_lifetime.IsCancellationRequested) WatchSubscriptionsAsync().Forget();
        }

        // Asks the store around each end date, so renewals and endings are noticed while the game stays open.
        private async UniTaskVoid WatchSubscriptionsAsync()
        {
            _watching = true;
            try
            {
                while (_ledger.Subscriptions.Count > 0)
                {
                    DateTime now = _utc.UtcNow;
                    double wait = MaxSubscriptionWait;
                    foreach (SubscriptionRecord record in _ledger.Subscriptions)
                    {
                        DateTime end = TrustedTime.FromTicks(record.ExpiresUtcTicks);
                        double left = (end - now).TotalSeconds;
                        if (left <= 0) left = (end + SubscriptionGrace - now).TotalSeconds;
                        if (left > 0) wait = Math.Min(wait, left);
                    }
                    await _clock.Delay((float)wait + 5f, _lifetime.Token);
                    await UniTask.SwitchToMainThread();
                    RefreshSubscriptions();
                    PublishSubscriptions(new List<string>());
                }
            }
            catch (OperationCanceledException) { }
            finally { _watching = false; }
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
                _provider.SubscriptionsFetched -= OnSubscriptionsFetched;
                if (_provider is IIapOwnership ownership) ownership.OwnedFetched -= OnOwnedFetched;
            }
            _lifetime.Cancel();
        }
    }
}
