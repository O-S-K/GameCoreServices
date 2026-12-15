using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Kernel;
using UnityEngine;

namespace GameCore.Services
{
    /// <summary>
    /// Switches for trying failure cases in the Editor. Simulated services are never created in release builds: a
    /// simulated store there would give away paid items.
    /// </summary>
    public static class SimulatedServices
    {
        public static bool Allowed =>
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            true;
#else
            false;
#endif

        public static bool AdsFailToLoad;
        public static bool PlayerClosesRewardedEarly;
        public static IapStatus PurchaseOutcome = IapStatus.Success;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset()
        {
            AdsFailToLoad = false;
            PlayerClosesRewardedEarly = false;
            PurchaseOutcome = IapStatus.Success;
        }
    }

    /// <summary>Used in release builds without a consent SDK: ads and analytics stay off.</summary>
    public sealed class NoConsentProvider : IConsentProvider
    {
        public ConsentState GetSavedState() => ConsentState.Denied;
        public UniTask<ConsentState> UpdateAsync(CancellationToken ct) => UniTask.FromResult(ConsentState.Denied);
        public UniTask<ConsentState> ShowFormAsync(CancellationToken ct) => UniTask.FromResult(ConsentState.Denied);
        public UniTask<ConsentState> ShowPrivacyOptionsAsync(CancellationToken ct) => UniTask.FromResult(ConsentState.Denied);
    }

    /// <summary>
    /// Everything allowed without asking. Register it yourself for a game that collects consent some other way or is
    /// only released where none is needed.
    /// </summary>
    public sealed class AlwaysAllowedConsentProvider : IConsentProvider
    {
        private static readonly ConsentState Allowed = new(ConsentStatus.NotRequired, true, true);
        public ConsentState GetSavedState() => Allowed;
        public UniTask<ConsentState> UpdateAsync(CancellationToken ct) => UniTask.FromResult(Allowed);
        public UniTask<ConsentState> ShowFormAsync(CancellationToken ct) => UniTask.FromResult(Allowed);
        public UniTask<ConsentState> ShowPrivacyOptionsAsync(CancellationToken ct) => UniTask.FromResult(Allowed);
    }

    internal sealed class SimulatedConsentProvider : IConsentProvider
    {
        private static readonly ConsentState Accepted = new(ConsentStatus.Obtained, true, true, true);
        public ConsentState GetSavedState() => Accepted;
        public UniTask<ConsentState> UpdateAsync(CancellationToken ct) => UniTask.FromResult(Accepted);
        public UniTask<ConsentState> ShowFormAsync(CancellationToken ct) => UniTask.FromResult(Accepted);
        public UniTask<ConsentState> ShowPrivacyOptionsAsync(CancellationToken ct) => UniTask.FromResult(Accepted);
    }

    internal sealed class SimulatedAdsProvider : IAdsProvider
    {
        private readonly bool[] _ready = new bool[AdFormats.Count];
        public event Action<AdRevenue> RevenuePaid;

        public UniTask InitializeAsync(ConsentState consent, CancellationToken ct) => UniTask.CompletedTask;
        public void SetConsent(ConsentState consent) { }
        public bool Supports(AdFormat format) => true;
        public bool IsReady(AdFormat format) => _ready[(int)format];

        public async UniTask<bool> LoadAsync(AdFormat format, CancellationToken ct)
        {
            await UniTask.Delay(500, DelayType.Realtime, cancellationToken: ct);
            return _ready[(int)format] = !SimulatedServices.AdsFailToLoad;
        }

        public async UniTask<AdShowOutcome> ShowAsync(AdFormat format, string placement, CancellationToken ct)
        {
            _ready[(int)format] = false;
            RevenuePaid?.Invoke(new AdRevenue(format, placement, 0.01, "USD", "Simulated"));
            await UniTask.Delay(1000, DelayType.Realtime, cancellationToken: ct);
            return new AdShowOutcome(true, format == AdFormat.Rewarded && !SimulatedServices.PlayerClosesRewardedEarly);
        }

        public async UniTask<bool> ShowViewAsync(AdFormat format, string placement, AdViewLayout layout, CancellationToken ct)
        {
            await UniTask.Delay(300, DelayType.Realtime, cancellationToken: ct);
            return !SimulatedServices.AdsFailToLoad;
        }
        public void HideView(AdFormat format) { }
    }

    internal sealed class SimulatedIapProvider : IIapProvider
    {
        public event Action<IapPurchase> Purchased;
        public event Action<string, IapStatus, string> PurchaseFailed;

        public UniTask InitializeAsync(IReadOnlyList<IapProduct> products, CancellationToken ct) => UniTask.CompletedTask;

        public bool TryGetPrice(string storeProductId, out IapPrice price)
        {
            price = new IapPrice("$0.99", 0.99, "USD");
            return true;
        }

        public void StartPurchase(string storeProductId) => FinishLaterAsync(storeProductId).Forget();

        private async UniTaskVoid FinishLaterAsync(string storeProductId)
        {
            await UniTask.Delay(700, DelayType.Realtime);
            if (SimulatedServices.PurchaseOutcome == IapStatus.Success)
                Purchased?.Invoke(new IapPurchase(storeProductId, "sim-" + Guid.NewGuid().ToString("N"), "simulated"));
            else
                PurchaseFailed?.Invoke(storeProductId, SimulatedServices.PurchaseOutcome, "Simulated");
        }

        public void Confirm(IapPurchase purchase) { }
        public UniTask<bool> RestoreAsync(CancellationToken ct) => UniTask.FromResult(true);
    }

    /// <summary>Writes every event to the GameCore log.</summary>
    public sealed class LogAnalyticsProvider : IAnalyticsProvider
    {
        private readonly ILogService _log;
        public LogAnalyticsProvider(ILogService log) => _log = log;

        public string Name => "Log";
        public AnalyticsFeatures Features => AnalyticsFeatures.All;
        public UniTask InitializeAsync(ConsentState consent, CancellationToken ct) => UniTask.CompletedTask;
        public void SetConsent(ConsentState consent) { }

        public void LogEvent(string name, IReadOnlyList<AnalyticsParam> parameters)
        {
            var text = new StringBuilder(name);
            for (int i = 0; i < parameters.Count; i++) text.Append(i == 0 ? "  " : ", ").Append(parameters[i].ToString());
            Write(text.ToString());
        }

        public void LogAdRevenue(in AdRevenue r) => Write($"ad_revenue  {r.Format} {r.Placement} {r.Value} {r.Currency}");
        public void LogPurchase(in PurchaseRevenue p) => Write($"purchase  {p.ProductId} {p.Price} {p.Currency}");
        public void SetUserId(string userId) => Write($"user_id  {userId}");
        public void SetUserProperty(string name, string value) => Write($"user_property  {name}={value}");
        private void Write(string text) => _log?.Info(text, "Analytics");
    }
}
