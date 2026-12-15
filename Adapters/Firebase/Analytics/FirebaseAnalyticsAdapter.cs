using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using Firebase.Analytics;
using GameCore.Kernel;
using UnityEngine;
using FirebaseConsent = Firebase.Analytics.ConsentStatus;

namespace GameCore.Services.FirebaseSdk
{
    [GameCoreSettings("Packages/Services", Order = 74, Title = "Firebase Analytics")]
    [CreateAssetMenu(menuName = "GameCore/Services/Firebase Analytics", fileName = "FirebaseAnalyticsAdapter")]
    public sealed class FirebaseAnalyticsAdapter : ServicesAdapter
    {
        [Tooltip("Send ad_impression with revenue. Leave it off when AdMob is linked to Firebase: the two already share revenue and it would be counted twice. Turn it on for AppLovin MAX or LevelPlay.")]
        public bool SendAdRevenue;

        public override void Install(ServiceContainer container) =>
            container.RegisterCollectionItem<IAnalyticsProvider>(_ => new FirebaseAnalyticsProvider(this));
    }

    internal sealed class FirebaseAnalyticsProvider : IAnalyticsProvider
    {
        private readonly FirebaseAnalyticsAdapter _settings;

        public FirebaseAnalyticsProvider(FirebaseAnalyticsAdapter settings) => _settings = settings;

        public string Name => "Firebase";

        // Purchases are left out: Firebase records in_app_purchase by itself.
        public AnalyticsFeatures Features => _settings.SendAdRevenue ? AnalyticsFeatures.Events | AnalyticsFeatures.AdRevenue : AnalyticsFeatures.Events;

        public async UniTask InitializeAsync(ConsentState consent, CancellationToken ct)
        {
            await FirebaseStart.EnsureAsync(ct);
            SetConsent(consent);
            if (SimulatedServices.Allowed) ReportInstanceAsync().Forget();
        }

        // For testers: an id proves that the Analytics SDK runs and may collect. Events are still uploaded in batches, up to an hour later.
        private static async UniTaskVoid ReportInstanceAsync()
        {
            try
            {
                string id = await FirebaseAnalytics.GetAnalyticsInstanceIdAsync().AsUniTask();
                await UniTask.SwitchToMainThread();
                bool none = string.IsNullOrEmpty(id);
                ServicesMonitor.Record(MonitorKind.Analytics, none ? "Firebase has no instance id" : "Firebase is collecting", none ? "collection is off" : id, none);
            }
            catch (Exception ex)
            {
                await UniTask.SwitchToMainThread();
                ServicesMonitor.Record(MonitorKind.Analytics, "Firebase has no instance id", ex.Message, true);
            }
        }

        public void SetConsent(ConsentState consent)
        {
            FirebaseAnalytics.SetConsent(new Dictionary<ConsentType, FirebaseConsent>
            {
                [ConsentType.AnalyticsStorage] = Granted(consent.AnalyticsAllowed),
                [ConsentType.AdStorage] = Granted(consent.AnalyticsAllowed && consent.CanRequestAds),
                [ConsentType.AdUserData] = Granted(consent.AdUserDataAllowed),
                [ConsentType.AdPersonalization] = Granted(consent.PersonalizedAdsAllowed)
            });
            FirebaseAnalytics.SetAnalyticsCollectionEnabled(consent.AnalyticsAllowed);
        }

        public void LogEvent(string name, IReadOnlyList<AnalyticsParam> parameters)
        {
            var list = new Parameter[parameters.Count];
            for (int i = 0; i < list.Length; i++)
            {
                AnalyticsParam p = parameters[i];
                list[i] = p.Kind switch
                {
                    AnalyticsValueKind.Integer => new Parameter(p.Key, p.Integer),
                    AnalyticsValueKind.Number => new Parameter(p.Key, p.Number),
                    _ => new Parameter(p.Key, p.Text.Length > 100 ? p.Text.Substring(0, 100) : p.Text) // Firebase's limit
                };
            }
            FirebaseAnalytics.LogEvent(name, list);
        }

        public void LogAdRevenue(in AdRevenue revenue) => FirebaseAnalytics.LogEvent("ad_impression", new[]
        {
            new Parameter("ad_source", revenue.Network),
            new Parameter("ad_unit_name", revenue.AdUnitId),
            new Parameter("ad_format", revenue.Format.ToString()),
            new Parameter("placement", revenue.Placement),
            new Parameter("value", revenue.Value),
            new Parameter("currency", revenue.Currency)
        });

        public void LogPurchase(in PurchaseRevenue purchase) { }
        public void SetUserId(string userId) => FirebaseAnalytics.SetUserId(userId);
        // Firebase accepts at most 36 characters.
        public void SetUserProperty(string name, string value) =>
            FirebaseAnalytics.SetUserProperty(name, value != null && value.Length > 36 ? value.Substring(0, 36) : value);

        private static FirebaseConsent Granted(bool yes) => yes ? FirebaseConsent.Granted : FirebaseConsent.Denied;
    }
}
