using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using Facebook.Unity;
using GameCore.Kernel;
using GameCore.Services.AppleTracking;
using UnityEngine;

namespace GameCore.Services.FacebookSdk
{
    /// <summary>Facebook app events. The app id and client token are set in Facebook > Edit Settings.</summary>
    [GameCoreSettings("Packages/Services", Order = 79, Title = "Facebook")]
    [CreateAssetMenu(menuName = "GameCore/Services/Facebook", fileName = "FacebookAdapter")]
    public sealed class FacebookAdapter : ServicesAdapter
    {
        [Tooltip("Send ad revenue as AdImpression. Leave it off when your mediation already shares revenue with Facebook.")]
        public bool SendAdRevenue;
        [Tooltip("Leave it off when 'Log In-App Purchases Automatically' is on for the app in Meta's dashboard, otherwise purchases are counted twice.")]
        public bool SendPurchases;

        public override void Install(ServiceContainer container) =>
            container.RegisterCollectionItem<IAnalyticsProvider>(_ => new FacebookProvider(this));
    }

    internal sealed class FacebookProvider : IAnalyticsProvider
    {
        private readonly FacebookAdapter _settings;

        public FacebookProvider(FacebookAdapter settings) => _settings = settings;

        public string Name => "Facebook";

        public AnalyticsFeatures Features => AnalyticsFeatures.Events
            | (_settings.SendAdRevenue ? AnalyticsFeatures.AdRevenue : AnalyticsFeatures.None)
            | (_settings.SendPurchases ? AnalyticsFeatures.Purchases : AnalyticsFeatures.None);

        public async UniTask InitializeAsync(ConsentState consent, CancellationToken ct)
        {
            if (!FB.IsInitialized)
            {
                var done = new UniTaskCompletionSource();
                FB.Init(() => done.TrySetResult());
                await done.Task.AttachExternalCancellation(ct);
                await UniTask.SwitchToMainThread();
                if (!FB.IsInitialized) throw new InvalidOperationException("Facebook did not initialize. Check the app id and client token.");
            }
            SetConsent(consent);
            FB.ActivateApp();
        }

        public void SetConsent(ConsentState consent)
        {
            FB.Mobile.SetAdvertiserIDCollectionEnabled(consent.AnalyticsAllowed && consent.AdUserDataAllowed);
#if UNITY_IOS && !UNITY_EDITOR
            FB.Mobile.SetAdvertiserTrackingEnabled(consent.AdUserDataAllowed && AppleTrackingAdapter.Status == TrackingStatus.Allowed);
#endif
            FB.Mobile.SetAutoLogAppEventsEnabled(consent.AnalyticsAllowed);
        }

        public void LogEvent(string name, IReadOnlyList<AnalyticsParam> parameters)
        {
            var values = new Dictionary<string, object>(parameters.Count);
            for (int i = 0; i < parameters.Count; i++)
            {
                AnalyticsParam p = parameters[i];
                values[p.Key] = p.Kind switch
                {
                    AnalyticsValueKind.Integer => p.Integer,
                    AnalyticsValueKind.Number => p.Number,
                    _ => p.Text
                };
            }
            FB.LogAppEvent(name, null, values);
        }

        public void LogAdRevenue(in AdRevenue revenue) => FB.LogAppEvent("AdImpression", (float)revenue.Value, new Dictionary<string, object>
        {
            [AppEventParameterName.Currency] = revenue.Currency,
            ["ad_format"] = revenue.Format.ToString(),
            ["ad_source"] = revenue.Network,
            ["placement"] = revenue.Placement
        });

        public void LogPurchase(in PurchaseRevenue purchase) => FB.LogPurchase((decimal)purchase.Price, purchase.Currency, new Dictionary<string, object>
        {
            [AppEventParameterName.ContentID] = purchase.ProductId
        });

        // App events have no user id or user properties in the Unity SDK without Facebook login.
        public void SetUserId(string userId) { }
        public void SetUserProperty(string name, string value) { }
    }
}
