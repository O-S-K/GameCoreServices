using System;
using System.Collections.Generic;
using GameCore.Kernel;
using GoogleMobileAds.Api;
using UnityEngine;

namespace GameCore.Services.Google
{
    /// <summary>Ad unit ids of one platform. A format with an empty id is off.</summary>
    [Serializable]
    public struct AdMobUnits
    {
        public string Interstitial;
        public string Rewarded;
        public string Banner;
        public string AppOpen;
        [Tooltip("300x250 rectangle. Create it in AdMob as a Banner unit.")]
        public string MediumRectangle;
        public string Native;

        internal string Get(AdFormat format) => (format switch
        {
            AdFormat.Interstitial => Interstitial,
            AdFormat.Rewarded => Rewarded,
            AdFormat.Banner => Banner,
            AdFormat.AppOpen => AppOpen,
            AdFormat.MediumRectangle => MediumRectangle,
            AdFormat.Native => Native,
            _ => null
        })?.Trim();
    }

    /// <summary>Look of native ads, so they match the game.</summary>
    [Serializable]
    public sealed class AdMobNativeStyle
    {
        [Tooltip("On: large template with picture. Off: one row.")]
        public bool Large = true;
        public Color Background = new(0.13f, 0.15f, 0.2f);
        public Color Text = Color.white;
        public Color Button = new(0.2f, 0.7f, 0.35f);
        public Color ButtonText = Color.white;
    }

    /// <summary>Ads through Google AdMob. The app ids are set in Assets > Google Mobile Ads > Settings, as usual.</summary>
    [GameCoreSettings("Packages/Services", Order = 72, Title = "AdMob")]
    [CreateAssetMenu(menuName = "GameCore/Services/AdMob", fileName = "AdMobAdapter")]
    public sealed class AdMobAdapter : ServicesAdapter
    {
        public AdMobUnits Android;
        public AdMobUnits IOS;
        public AdPosition BannerPosition = AdPosition.Bottom;
        public AdMobNativeStyle NativeStyle = new();
        [Tooltip("Use Google's public test ads in the Editor and in development builds. Clicking real ads while testing can get the account suspended.")]
        public bool TestAdsInDevelopment = true;
        [Tooltip("Devices that always get test ads, also in release builds.")]
        public List<string> TestDeviceIds = new();

        // https://developers.google.com/admob/unity/test-ads
        private static readonly AdMobUnits AndroidTest = new()
        {
            Interstitial = "ca-app-pub-3940256099942544/1033173712",
            Rewarded = "ca-app-pub-3940256099942544/5224354917",
            Banner = "ca-app-pub-3940256099942544/9214589741",
            AppOpen = "ca-app-pub-3940256099942544/9257395921",
            MediumRectangle = "ca-app-pub-3940256099942544/6300978111",
            Native = "ca-app-pub-3940256099942544/2247696110"
        };
        private static readonly AdMobUnits IosTest = new()
        {
            Interstitial = "ca-app-pub-3940256099942544/4411468910",
            Rewarded = "ca-app-pub-3940256099942544/1712485313",
            Banner = "ca-app-pub-3940256099942544/2435281174",
            AppOpen = "ca-app-pub-3940256099942544/5575463023",
            MediumRectangle = "ca-app-pub-3940256099942544/2934735716",
            Native = "ca-app-pub-3940256099942544/3986624511"
        };

        internal AdMobUnits Units
        {
            get
            {
                bool test = TestAdsInDevelopment && SimulatedServices.Allowed;
#if UNITY_IOS
                return test ? IosTest : IOS;
#else
                return test ? AndroidTest : Android;
#endif
            }
        }

        public override void Install(ServiceContainer container) =>
            container.RegisterSingleton<IAdsProvider>(_ => new AdMobProvider(this));
    }
}
