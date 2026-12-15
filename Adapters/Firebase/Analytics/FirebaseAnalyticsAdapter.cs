using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using Firebase;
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
            DependencyStatus status = await FirebaseApp.CheckAndFixDependenciesAsync().AsUniTask().AttachExternalCancellation(ct);
            await UniTask.SwitchToMainThread();
            if (status != DependencyStatus.Available) throw new InvalidOperationException($"Firebase: {status}");
            SetConsent(consent);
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
        public void SetUserProperty(string name, string value) => FirebaseAnalytics.SetUserProperty(name, value);

        private static FirebaseConsent Granted(bool yes) => yes ? FirebaseConsent.Granted : FirebaseConsent.Denied;
    }
}
