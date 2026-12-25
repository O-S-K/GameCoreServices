using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Kernel;

namespace GameCore.Services
{
    /// <summary>
    /// Starts, times and ends offers. An offer that ended stays closed until its cooldown passed, also after a restart or when
    /// the device clock is set back, so "ends in 2 hours" is always true.
    /// </summary>
    public sealed class OfferService : IOfferService, IServicesStarted, IDisposable
    {
        internal const string SaveKey = "offers";
        private const float MaxWaitSeconds = 30f;

        [Serializable]
        internal sealed class State
        {
            public string Id;
            public bool Running;
            public long StartedTicks;
            /// <summary>0 = no time limit.</summary>
            public long EndsTicks;
            public long CooldownUntilTicks;
            public int Purchases;
        }

        [Serializable]
        internal sealed class SaveData
        {
            public List<State> Offers = new();
            public long LatestUtcTicks;
        }

        private readonly OffersConfig _config;
        private readonly IIapService _iap;
        private readonly IServicesStore _store;
        private readonly IServicesClock _clock;
        private readonly IRemoteConfigService _remote;
        private readonly IAnalyticsService _analytics;
        private readonly ILogService _log;
        private readonly TrustedTime _time;
        private readonly SaveData _save;
        private readonly CancellationTokenSource _lifetime = new();
        private List<Offer> _active = new();
        private string _buying;
        /// <summary>The offer whose payment the store has not finished yet.</summary>
        private string _unfinished;
        private bool _started;
        private bool _refreshing;
        private int _playerLevel;

        public event Action<Offer> Started;
        public event Action<Offer> Expired;
        public event Action<Offer> Purchased;

        public IReadOnlyList<Offer> Active => _active;

        public OfferService(OffersConfig config, IIapService iap, IServicesStore store, IServicesClock clock, IUtcNow utc = null,
            IRemoteConfigService remote = null, IAnalyticsService analytics = null, ILogService log = null)
        {
            _config = config ?? new OffersConfig();
            _iap = iap ?? throw new ArgumentNullException(nameof(iap));
            _store = store ?? throw new ArgumentNullException(nameof(store));
            _clock = clock ?? throw new ArgumentNullException(nameof(clock));
            _remote = remote;
            _analytics = analytics;
            _log = log;
            _save = store.TryLoad(SaveKey, out SaveData saved) ? saved : new SaveData();
            _save.Offers ??= new List<State>();
            _time = new TrustedTime(utc ?? new SystemUtcNow(), clock, TrustedTime.FromTicks(_save.LatestUtcTicks));
            _iap.Delivered += OnDelivered;
            _iap.Ready += Refresh;
        }

        public int PlayerLevel
        {
            get => _playerLevel;
            set
            {
                if (_playerLevel == value) return;
                _playerLevel = value;
                Refresh();
            }
        }

        void IServicesStarted.OnServicesStarted()
        {
            if (_started) return;
            _started = true;
            Refresh();
            if (_config.Offers.Count > 0) WatchAsync().Forget();
        }

        public OfferBlockReason GetBlockReason(string offerId)
        {
            OfferDefinition offer = _config.Find(offerId);
            if (offer == null) return OfferBlockReason.Unknown;
            if (!IsEnabled(offer)) return OfferBlockReason.Disabled;
            State state = Find(offerId);
            if (IsRunning(state)) return OfferBlockReason.AlreadyRunning;
            if (IsSoldOut(offer, state)) return OfferBlockReason.SoldOut;
            if (PlayerLevel < offer.MinLevel) return OfferBlockReason.LevelTooLow;
            if (state != null && (state.Running || _time.Now.Ticks < state.CooldownUntilTicks)) return OfferBlockReason.Cooldown;
            return _iap.TryGetPrice(offer.ProductId, out _) ? OfferBlockReason.None : OfferBlockReason.NotInStore;
        }

        public bool TryStart(string offerId)
        {
            Refresh(); // ends a run that is over first, so its cooldown counts
            if (GetBlockReason(offerId) != OfferBlockReason.None) return false;
            Start(_config.Find(offerId));
            UpdateActive();
            return true;
        }

        public bool IsActive(string offerId)
        {
            OfferDefinition offer = _config.Find(offerId);
            return offer != null && IsEnabled(offer) && IsRunning(Find(offerId));
        }

        public TimeSpan GetTimeLeft(string offerId)
        {
            if (!IsActive(offerId)) return TimeSpan.Zero;
            State state = Find(offerId);
            return state.EndsTicks == 0 ? TimeSpan.MaxValue : TrustedTime.FromTicks(state.EndsTicks) - _time.Now;
        }

        public bool TryGetPrices(string offerId, out OfferPrices prices)
        {
            prices = default;
            OfferDefinition offer = _config.Find(offerId);
            if (offer == null || !_iap.TryGetPrice(offer.ProductId, out IapPrice price)) return false;
            int discount = 0;
            IapPrice original = default;
            if (!string.IsNullOrEmpty(offer.OriginalProductId) && _iap.TryGetPrice(offer.OriginalProductId, out IapPrice normal)
                && normal.Currency == price.Currency && normal.Amount > price.Amount && price.Amount > 0)
            {
                // The small addition keeps 50% from becoming 49% through floating point.
                discount = (int)Math.Floor((1.0 - price.Amount / normal.Amount) * 100.0 + 1e-6);
                if (discount > 0) original = normal;
            }
            prices = new OfferPrices(price, original, discount);
            return true;
        }

        public async UniTask<IapResult> BuyAsync(string offerId, CancellationToken ct = default)
        {
            Refresh();
            OfferDefinition offer = _config.Find(offerId);
            if (offer == null) return new IapResult(IapStatus.UnknownProduct, offerId, "Unknown offer.");
            if (!IsActive(offerId)) return new IapResult(IapStatus.NotReady, offer.ProductId, "The offer is not running.");
            if (_buying != null) return new IapResult(IapStatus.Busy, offer.ProductId);

            // Keeps the purchase tied to this offer even when the time runs out while the payment window is open.
            _buying = offerId;
            try
            {
                IapResult result = await _iap.PurchaseAsync(offer.ProductId, ct);
                if (result.Status is IapStatus.PendingDelivery or IapStatus.Deferred) _unfinished = offerId;
                return result;
            }
            finally { _buying = null; }
        }

        private void OnDelivered(IapPurchase purchase)
        {
            if (purchase.IsRestored) return;
            State state = FindBought(purchase.Product?.Id);
            if (state == null) return;
            OfferDefinition offer = _config.Find(state.Id);
            Offer bought = ToOffer(offer, state);
            state.Purchases++;
            if (state.Running && IsSoldOut(offer, state)) End(offer, state);
            Save();
            UpdateActive();
            ServicesMonitor.Record(MonitorKind.Iap, "Offer bought", offer.Id);
            LogOffer("offer_purchase", offer);
            Raise(Purchased, bought);
        }

        private void LogOffer(string name, OfferDefinition offer)
        {
            if (_analytics == null) return;
            TryGetPrices(offer.Id, out OfferPrices prices);
            _analytics.Log(name, new AnalyticsParam("offer", offer.Id), new AnalyticsParam("product", offer.ProductId),
                new AnalyticsParam("price", prices.Price.Amount), new AnalyticsParam("currency", prices.Price.Currency), new AnalyticsParam("discount", prices.DiscountPercent));
        }

        private State FindBought(string productId)
        {
            if (productId == null) return null;
            if (_buying != null && _config.Find(_buying)?.ProductId == productId) return Find(_buying);
            if (_unfinished != null && _config.Find(_unfinished)?.ProductId == productId)
            {
                State late = Find(_unfinished);
                _unfinished = null;
                return late;
            }
            // A purchase finished after a restart: count it for the running offer that sells the product.
            for (int i = 0; i < _active.Count; i++)
                if (_active[i].Definition.ProductId == productId) return Find(_active[i].Id);
            return null;
        }

        private async UniTaskVoid WatchAsync()
        {
            try
            {
                while (!_lifetime.IsCancellationRequested)
                {
                    await _clock.Delay(SecondsToNextChange(), _lifetime.Token);
                    await UniTask.SwitchToMainThread();
                    Refresh();
                }
            }
            catch (OperationCanceledException) { }
        }

        private float SecondsToNextChange()
        {
            double wait = MaxWaitSeconds;
            DateTime now = _time.Now;
            foreach (State state in _save.Offers)
            {
                long next = state.Running ? state.EndsTicks : state.CooldownUntilTicks;
                if (next > now.Ticks) wait = Math.Min(wait, (TrustedTime.FromTicks(next) - now).TotalSeconds);
            }
            return (float)Math.Max(0.1, wait);
        }

        /// <summary>Ends offers that ran out and starts those that may start by themselves.</summary>
        private void Refresh()
        {
            // Listeners may call back in here.
            if (!_started || _refreshing || _lifetime.IsCancellationRequested) return;
            _refreshing = true;
            try
            {
                for (int i = _save.Offers.Count - 1; i >= 0; i--)
                {
                    State state = _save.Offers[i];
                    if (!state.Running) continue;
                    OfferDefinition offer = _config.Find(state.Id);
                    bool soldOut = offer != null && IsSoldOut(offer, state);
                    if (offer != null && !soldOut && IsRunning(state)) continue;

                    Offer ended = ToOffer(offer, state);
                    End(offer, state);
                    Save();
                    if (offer == null || soldOut) continue;
                    UpdateActive();
                    ServicesMonitor.Record(MonitorKind.Iap, "Offer expired", state.Id);
                    _analytics?.Log("offer_expire", new AnalyticsParam("offer", state.Id));
                    Raise(Expired, ended);
                }
                AutoStart();
                UpdateActive();
            }
            finally { _refreshing = false; }
        }

        private void AutoStart()
        {
            int running = 0;
            foreach (State state in _save.Offers)
                if (IsRunning(state) && _config.Find(state.Id) is { AutoStart: true } o && IsEnabled(o)) running++;

            while (_config.MaxAutoStarted <= 0 || running < _config.MaxAutoStarted)
            {
                OfferDefinition best = null;
                foreach (OfferDefinition offer in _config.Offers)
                    if (offer != null && offer.AutoStart && (best == null || offer.Priority > best.Priority) && GetBlockReason(offer.Id) == OfferBlockReason.None)
                        best = offer;
                if (best == null) return;
                Start(best);
                running++;
            }
        }

        private void Start(OfferDefinition offer)
        {
            State state = Find(offer.Id);
            if (state == null) _save.Offers.Add(state = new State { Id = offer.Id });
            DateTime now = _time.Now;
            state.Running = true;
            state.StartedTicks = now.Ticks;
            state.EndsTicks = offer.DurationMinutes > 0f ? now.AddMinutes(offer.DurationMinutes).Ticks : 0;
            Save();
            UpdateActive();
            ServicesMonitor.Record(MonitorKind.Iap, "Offer started", $"{offer.Id}, {offer.DurationMinutes:0} min");
            LogOffer("offer_start", offer);
            Raise(Started, ToOffer(offer, state));
        }

        // The cooldown counts from the planned end, not from the moment the game was opened again.
        private void End(OfferDefinition offer, State state)
        {
            DateTime now = _time.Now;
            DateTime end = state.EndsTicks > 0 && state.EndsTicks < now.Ticks ? TrustedTime.FromTicks(state.EndsTicks) : now;
            state.Running = false;
            state.CooldownUntilTicks = end.AddHours(offer?.CooldownHours ?? 0f).Ticks;
        }

        private void UpdateActive()
        {
            // A new list, so a caller can still be looping over the old one.
            var active = new List<Offer>();
            foreach (State state in _save.Offers)
            {
                OfferDefinition offer = _config.Find(state.Id);
                if (offer != null && IsRunning(state) && IsEnabled(offer)) active.Add(ToOffer(offer, state));
            }
            active.Sort((a, b) =>
            {
                int byPriority = b.Definition.Priority.CompareTo(a.Definition.Priority);
                return byPriority != 0 ? byPriority : a.StartedUtc.CompareTo(b.StartedUtc);
            });
            _active = active;
        }

        private bool IsRunning(State state) => state != null && state.Running && (state.EndsTicks == 0 || _time.Now.Ticks < state.EndsTicks);

        private bool IsSoldOut(OfferDefinition offer, State state) =>
            (offer.MaxPurchases > 0 && state != null && state.Purchases >= offer.MaxPurchases) || _iap.IsOwned(offer.ProductId)
            || _iap.IsSubscribed(offer.ProductId);

        private bool IsEnabled(OfferDefinition offer) => _remote?.GetBool($"offer_{offer.Id}_enabled", offer.Enabled) ?? offer.Enabled;

        private static Offer ToOffer(OfferDefinition offer, State state) =>
            new(offer, TrustedTime.FromTicks(state.StartedTicks), state.EndsTicks == 0 ? DateTime.MaxValue : TrustedTime.FromTicks(state.EndsTicks));

        private State Find(string id)
        {
            for (int i = 0; i < _save.Offers.Count; i++) if (_save.Offers[i].Id == id) return _save.Offers[i];
            return null;
        }

        private void Save()
        {
            _save.LatestUtcTicks = _time.Now.Ticks;
            if (!_store.Save(SaveKey, _save)) _log?.Error("Could not save the offers.", "Services");
        }

        private void Raise(Action<Offer> handler, Offer offer)
        {
            try { handler?.Invoke(offer); }
            catch (Exception ex) { _log?.Error($"Offer listener failed: {ex}", "Services"); }
        }

        public void Dispose()
        {
            if (_lifetime.IsCancellationRequested) return;
            if (_save.Offers.Count > 0) Save(); // remembers the latest time seen
            _iap.Delivered -= OnDelivered;
            _iap.Ready -= Refresh;
            _lifetime.Cancel();
        }
    }
}
