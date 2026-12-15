using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Kernel;

namespace GameCore.Services
{
    /// <summary>
    /// Fans events out to every provider. Events logged before consent is known and its SDK is ready are queued;
    /// they are dropped, not sent, when the player does not allow analytics. One failing SDK never affects the others.
    /// </summary>
    public sealed class AnalyticsService : IAnalyticsService, IDisposable
    {
        private const int MaxQueued = 256;
        // Firebase limits; longer names or extra parameters are silently cut by the SDK.
        private const int MaxNameLength = 40;
        private const int MaxParameters = 25;

        private enum SlotState : byte { Off, Starting, Ready, Failed }

        private sealed class Slot
        {
            public IAnalyticsProvider Provider;
            public SlotState State;
            public readonly Queue<Action<IAnalyticsProvider>> Waiting = new();
        }

        private readonly List<Slot> _slots = new(4);
        private readonly List<AnalyticsParam> _common = new(8);
        private readonly CancellationTokenSource _lifetime = new();
        private readonly ILogService _log;
        private readonly IReadOnlyList<AnalyticsRoute> _routes;
        private ConsentState _consent;
        private bool Allowed => _consent.AnalyticsAllowed;
        private bool _consentKnown;

        public AnalyticsService(IReadOnlyList<IAnalyticsProvider> providers, ILogService log = null, IReadOnlyList<AnalyticsRoute> routes = null)
        {
            _log = log;
            _routes = routes ?? Array.Empty<AnalyticsRoute>();
            if (providers == null) return;
            for (int i = 0; i < providers.Count; i++)
                if (providers[i] != null) _slots.Add(new Slot { Provider = providers[i] });
        }

        /// <param name="ct">Stops only the waiting. A slow SDK keeps starting and then gets the events it missed.</param>
        public async UniTask InitializeAsync(ConsentState consent, CancellationToken ct = default)
        {
            SetConsent(consent);
            if (!Allowed) return;

            var starting = new List<UniTask>(_slots.Count);
            for (int i = 0; i < _slots.Count; i++)
            {
                Slot slot = _slots[i];
                if (slot.State != SlotState.Off) continue;
                slot.State = SlotState.Starting;
                starting.Add(StartAsync(slot, consent));
            }
            if (starting.Count > 0) await UniTask.WhenAll(starting).AttachExternalCancellation(ct);
        }

        public void SetConsent(ConsentState consent)
        {
            _consent = consent;
            _consentKnown = true;
            for (int i = 0; i < _slots.Count; i++)
            {
                Slot slot = _slots[i];
                if (!Allowed) slot.Waiting.Clear();
                if (slot.State == SlotState.Ready) Guard(slot, p => p.SetConsent(consent));
            }
        }

        public void Log(string eventName, params AnalyticsParam[] parameters)
        {
            if (!IsValidName(eventName))
            {
                _log?.Error($"Analytics event '{eventName}' ignored: use 1-{MaxNameLength} letters, digits or '_', starting with a letter.", "Services");
                return;
            }
            parameters = WithCommon(parameters ?? Array.Empty<AnalyticsParam>());
            if (parameters.Length > MaxParameters)
                _log?.Warn($"Analytics event '{eventName}' has {parameters.Length} parameters; Firebase keeps {MaxParameters}.", "Services");

            if (ServicesMonitor.Enabled) ServicesMonitor.Record(MonitorKind.Analytics, eventName, string.Join(", ", parameters));
            Send(p => { if ((p.Features & AnalyticsFeatures.Events) != 0 && IsRouted(p.Name, eventName)) p.LogEvent(eventName, parameters); });
        }

        private bool IsRouted(string provider, string eventName)
        {
            for (int i = 0; i < _routes.Count; i++)
                if (string.Equals(_routes[i]?.Provider?.Trim(), provider, StringComparison.OrdinalIgnoreCase) && !_routes[i].Allows(eventName)) return false;
            return true;
        }

        public void SetCommonParameter(AnalyticsParam parameter)
        {
            if (!IsValidName(parameter.Key))
            {
                _log?.Error($"Common analytics parameter '{parameter.Key}' ignored: use 1-{MaxNameLength} letters, digits or '_', starting with a letter.", "Services");
                return;
            }
            RemoveCommonParameter(parameter.Key);
            _common.Add(parameter);
        }

        public void RemoveCommonParameter(string key) => _common.RemoveAll(p => p.Key == key);

        // Taken when the event happens: a queued event keeps the level it was logged at.
        private AnalyticsParam[] WithCommon(AnalyticsParam[] own)
        {
            if (_common.Count == 0) return own;
            var all = new List<AnalyticsParam>(own.Length + _common.Count);
            all.AddRange(own);
            for (int i = 0; i < _common.Count && all.Count < MaxParameters; i++)
            {
                string key = _common[i].Key;
                if (!Array.Exists(own, p => p.Key == key)) all.Add(_common[i]);
            }
            return all.ToArray();
        }

        public void LogAdRevenue(in AdRevenue revenue)
        {
            AdRevenue copy = revenue;
            if (ServicesMonitor.Enabled) ServicesMonitor.Record(MonitorKind.Analytics, "(ad revenue)", $"{copy.Format} {copy.Placement} {copy.Value} {copy.Currency} {copy.Network}");
            Send(p => { if ((p.Features & AnalyticsFeatures.AdRevenue) != 0) p.LogAdRevenue(copy); });
        }

        public void LogPurchase(in PurchaseRevenue purchase)
        {
            PurchaseRevenue copy = purchase;
            if (ServicesMonitor.Enabled) ServicesMonitor.Record(MonitorKind.Analytics, "(purchase)", $"{copy.ProductId} {copy.Price} {copy.Currency}");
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
            if (_consentKnown && !Allowed) return;
            for (int i = 0; i < _slots.Count; i++)
            {
                Slot slot = _slots[i];
                if (slot.State == SlotState.Ready) Guard(slot, call);
                else if (slot.State != SlotState.Failed)
                {
                    if (slot.Waiting.Count >= MaxQueued) slot.Waiting.Dequeue();
                    slot.Waiting.Enqueue(call);
                }
            }
        }

        private async UniTask StartAsync(Slot slot, ConsentState consent)
        {
            try
            {
                await slot.Provider.InitializeAsync(consent, _lifetime.Token);
                await UniTask.SwitchToMainThread();
                if (_lifetime.IsCancellationRequested) return;
            }
            catch (Exception ex)
            {
                await UniTask.SwitchToMainThread();
                slot.State = SlotState.Failed;
                slot.Waiting.Clear();
                if (_lifetime.IsCancellationRequested) return;
                ServicesMonitor.Record(MonitorKind.Analytics, $"{slot.Provider.Name} did not start", ex.Message, true);
                _log?.Warn($"Analytics provider '{slot.Provider.Name}' is off this session: {ex.Message}", "Services");
                return;
            }
            slot.State = SlotState.Ready;
            ServicesMonitor.Record(MonitorKind.Analytics, $"{slot.Provider.Name} started", $"{slot.Waiting.Count} waiting events");
            // The player may have changed the answer while the SDK was starting.
            ConsentState now = _consent;
            if (!now.Equals(consent)) Guard(slot, p => p.SetConsent(now));
            while (slot.Waiting.Count > 0) Guard(slot, slot.Waiting.Dequeue());
        }

        public void Dispose() => _lifetime.Cancel();

        private void Guard(Slot slot, Action<IAnalyticsProvider> call)
        {
            try { call(slot.Provider); }
            catch (Exception ex)
            {
                ServicesMonitor.Record(MonitorKind.Analytics, $"{slot.Provider.Name} failed", ex.Message, true);
                _log?.Warn($"Analytics provider '{slot.Provider.Name}' failed: {ex.Message}", "Services");
            }
        }
    }
}
