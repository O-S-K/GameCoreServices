using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Kernel;

namespace GameCore.Services
{
    /// <summary>
    /// Fans events out to every provider. Events logged before consent is known and the SDKs are ready are queued;
    /// they are dropped, not sent, when the player does not allow analytics. One failing SDK never affects the others.
    /// </summary>
    public sealed class AnalyticsService : IAnalyticsService
    {
        private const int MaxQueued = 256;
        // Firebase limits; longer names or extra parameters are silently cut by the SDK.
        private const int MaxNameLength = 40;
        private const int MaxParameters = 25;

        private sealed class Slot
        {
            public IAnalyticsProvider Provider;
            public bool Ready;
        }

        private readonly List<Slot> _slots = new(4);
        private readonly Queue<Action<IAnalyticsProvider>> _queue = new();
        private readonly ILogService _log;
        private bool _initialized;
        private bool _allowed;
        private bool _consentKnown;

        public AnalyticsService(IReadOnlyList<IAnalyticsProvider> providers, ILogService log = null)
        {
            _log = log;
            if (providers == null) return;
            for (int i = 0; i < providers.Count; i++)
                if (providers[i] != null) _slots.Add(new Slot { Provider = providers[i] });
        }

        public async UniTask InitializeAsync(ConsentState consent, CancellationToken ct = default)
        {
            SetConsent(consent);
            if (_initialized || !_allowed) return;
            _initialized = true;

            var tasks = new UniTask[_slots.Count];
            for (int i = 0; i < tasks.Length; i++) tasks[i] = InitializeSlotAsync(_slots[i], consent, ct);
            await UniTask.WhenAll(tasks);
            await UniTask.SwitchToMainThread();

            if (!_allowed) _queue.Clear();
            while (_queue.Count > 0) SendNow(_queue.Dequeue());
            _flushed = true;
        }

        private bool _flushed;

        public void SetConsent(ConsentState consent)
        {
            _consentKnown = true;
            _allowed = consent.AnalyticsAllowed;
            if (!_allowed) _queue.Clear();
            for (int i = 0; i < _slots.Count; i++)
                if (_slots[i].Ready) Guard(_slots[i], p => p.SetConsent(consent));
        }

        public void Log(string eventName, params AnalyticsParam[] parameters)
        {
            if (!IsValidName(eventName))
            {
                _log?.Error($"Analytics event '{eventName}' ignored: use 1-{MaxNameLength} letters, digits or '_', starting with a letter.", "Services");
                return;
            }
            parameters ??= Array.Empty<AnalyticsParam>();
            if (parameters.Length > MaxParameters)
                _log?.Warn($"Analytics event '{eventName}' has {parameters.Length} parameters; Firebase keeps {MaxParameters}.", "Services");

            Send(p => { if ((p.Features & AnalyticsFeatures.Events) != 0) p.LogEvent(eventName, parameters); });
        }

        public void LogAdRevenue(in AdRevenue revenue)
        {
            AdRevenue copy = revenue;
            Send(p => { if ((p.Features & AnalyticsFeatures.AdRevenue) != 0) p.LogAdRevenue(copy); });
        }

        public void LogPurchase(in PurchaseRevenue purchase)
        {
            PurchaseRevenue copy = purchase;
            Send(p => { if ((p.Features & AnalyticsFeatures.Purchases) != 0) p.LogPurchase(copy); });
        }

        public void SetUserId(string userId) => Send(p => p.SetUserId(userId));
        public void SetUserProperty(string name, string value) => Send(p => p.SetUserProperty(name, value));

        internal static bool IsValidName(string name)
        {
            if (string.IsNullOrEmpty(name) || name.Length > MaxNameLength || !IsLetter(name[0])) return false;
            for (int i = 1; i < name.Length; i++)
            {
                char c = name[i];
                if (!IsLetter(c) && !(c >= '0' && c <= '9') && c != '_') return false;
            }
            return true;
        }

        private static bool IsLetter(char c) => (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z');

        private void Send(Action<IAnalyticsProvider> call)
        {
            if (_slots.Count == 0 || (_consentKnown && !_allowed)) return;
            if (_flushed) { SendNow(call); return; }
            if (_queue.Count >= MaxQueued) _queue.Dequeue();
            _queue.Enqueue(call);
        }

        private void SendNow(Action<IAnalyticsProvider> call)
        {
            for (int i = 0; i < _slots.Count; i++)
                if (_slots[i].Ready) Guard(_slots[i], call);
        }

        private async UniTask InitializeSlotAsync(Slot slot, ConsentState consent, CancellationToken ct)
        {
            try
            {
                await slot.Provider.InitializeAsync(consent, ct);
                slot.Ready = true;
            }
            catch (Exception ex)
            {
                _log?.Warn($"Analytics provider '{slot.Provider.Name}' is off this session: {ex.Message}", "Services");
            }
        }

        private void Guard(Slot slot, Action<IAnalyticsProvider> call)
        {
            try { call(slot.Provider); }
            catch (Exception ex) { _log?.Warn($"Analytics provider '{slot.Provider.Name}' failed: {ex.Message}", "Services"); }
        }
    }
}
