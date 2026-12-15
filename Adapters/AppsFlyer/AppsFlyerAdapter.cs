using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using AppsFlyerSDK;
using Cysharp.Threading.Tasks;
using GameCore.Kernel;
using UnityEngine;

namespace GameCore.Services.AppsFlyerAdapters
{
    [GameCoreSettings("Packages/Services", Order = 77, Title = "AppsFlyer")]
    [CreateAssetMenu(menuName = "GameCore/Services/AppsFlyer", fileName = "AppsFlyerAdapter")]
    public sealed class AppsFlyerAdapter : ServicesAdapter
    {
        public string DevKey;
        [Tooltip("App Store id, digits only.")]
        public string IosAppId;
        [Tooltip("The SDK that shows the ads.")]
        public MediationNetwork Mediation = MediationNetwork.GoogleAdMob;
        [Tooltip("Turn it off when ad revenue reaches AppsFlyer through another integration.")]
        public bool SendAdRevenue = true;
        [Tooltip("Turn it off when you use AppsFlyer's Purchase Connector or server-to-server purchases.")]
        public bool SendPurchases = true;

        [Tooltip("Read which campaign brought the player. IAttributionService keeps it and adds it to the other analytics SDKs as ua_network, ua_campaign, ua_adgroup and ua_creative.")]
        public bool ReadInstallSource = true;

        public override void Install(ServiceContainer container)
        {
            container.RegisterSingleton<AppsFlyerProvider>(_ => new AppsFlyerProvider(this));
            container.RegisterCollectionItem<IAnalyticsProvider>(s => s.Resolve<AppsFlyerProvider>());
            container.RegisterSingleton<IAttributionSource>(s => s.Resolve<AppsFlyerProvider>());
        }

        public override void Validate(List<ServicesProblem> problems)
        {
            if (string.IsNullOrWhiteSpace(DevKey)) problems.Add(new ServicesProblem(ProblemLevel.Error, "the dev key is empty."));
#if UNITY_IOS
            string id = (IosAppId ?? "").Trim();
            bool digits = id.Length > 0;
            for (int i = 0; i < id.Length; i++) digits &= char.IsDigit(id[i]);
            if (!digits) problems.Add(new ServicesProblem(ProblemLevel.Error, "the iOS app id must be the digits of the App Store id, without 'id'."));
#endif
        }
    }

    internal sealed class AppsFlyerProvider : IAnalyticsProvider, IAttributionSource
    {
        public event Action<AttributionData> Received;

        private readonly AppsFlyerAdapter _settings;

        public AppsFlyerProvider(AppsFlyerAdapter settings) => _settings = settings;

        public string Name => "AppsFlyer";

        public AnalyticsFeatures Features => AnalyticsFeatures.Events
            | (_settings.SendAdRevenue ? AnalyticsFeatures.AdRevenue : AnalyticsFeatures.None)
            | (_settings.SendPurchases ? AnalyticsFeatures.Purchases : AnalyticsFeatures.None);

        public UniTask InitializeAsync(ConsentState consent, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(_settings.DevKey)) throw new InvalidOperationException("The dev key is empty.");
            // The SDK sends its answers to a component by the name of its object.
            AppsFlyerReceiver receiver = _settings.ReadInstallSource ? AppsFlyerReceiver.Create(data => Received?.Invoke(data)) : null;
            AppsFlyer.initSDK(_settings.DevKey.Trim(), (_settings.IosAppId ?? "").Trim(), receiver);
            if (receiver != null) AppsFlyer.getConversionData(receiver.name);
            SendConsent(consent); // must be known before the first session is sent
            AppsFlyer.startSDK();
            return UniTask.CompletedTask;
        }

        public void SetConsent(ConsentState consent)
        {
            SendConsent(consent);
            AppsFlyer.stopSDK(!consent.AnalyticsAllowed);
        }

        private static void SendConsent(ConsentState c) => AppsFlyer.setConsentData(c.GdprApplies
            ? new AppsFlyerConsent(true, c.AdUserDataAllowed, c.PersonalizedAdsAllowed, c.AnalyticsAllowed)
            : new AppsFlyerConsent(false));

        public void LogEvent(string name, IReadOnlyList<AnalyticsParam> parameters)
        {
            var values = new Dictionary<string, string>(parameters.Count);
            for (int i = 0; i < parameters.Count; i++) values[parameters[i].Key] = parameters[i].ValueAsString();
            AppsFlyer.sendEvent(name, values);
        }

        public void LogAdRevenue(in AdRevenue revenue) => AppsFlyer.logAdRevenue(
            new AFAdRevenueData(string.IsNullOrEmpty(revenue.Network) ? _settings.Mediation.ToString() : revenue.Network,
                _settings.Mediation, revenue.Currency, revenue.Value),
            new Dictionary<string, string>
            {
                [AdRevenueScheme.AD_UNIT] = revenue.AdUnitId,
                [AdRevenueScheme.AD_TYPE] = revenue.Format.ToString(),
                [AdRevenueScheme.PLACEMENT] = revenue.Placement
            });

        public void LogPurchase(in PurchaseRevenue purchase) => AppsFlyer.sendEvent(AFInAppEvents.PURCHASE, new Dictionary<string, string>
        {
            [AFInAppEvents.REVENUE] = purchase.Price.ToString(CultureInfo.InvariantCulture),
            [AFInAppEvents.CURRENCY] = purchase.Currency,
            [AFInAppEvents.CONTENT_ID] = purchase.ProductId,
            [AFInAppEvents.QUANTITY] = "1",
            ["af_order_id"] = purchase.TransactionId
        });

        public void SetUserId(string userId) => AppsFlyer.setCustomerUserId(userId);

        // AppsFlyer has no user properties.
        public void SetUserProperty(string name, string value) { }
    }
}
