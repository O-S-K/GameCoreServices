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

    /// <summary>Extra ad units with a price floor, best first. They are tried before the normal unit.</summary>
    [Serializable]
    public sealed class AdMobFloors
    {
        public List<string> Interstitial = new();
        public List<string> Rewarded = new();
        public List<string> AppOpen = new();

        internal List<string> Get(AdFormat format) => format switch
        {
            AdFormat.Interstitial => Interstitial,
            AdFormat.Rewarded => Rewarded,
            AdFormat.AppOpen => AppOpen,
            _ => null
        };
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
        [Tooltip("Optional units with a high eCPM floor, tried first from top to bottom. Each one adds loading time; two are usually enough.")]
        public AdMobFloors AndroidFloors = new();
        public AdMobFloors IOSFloors = new();
        public AdPosition BannerPosition = AdPosition.Bottom;
        [Tooltip("The banner opens larger and the player can fold it. Only for Top and Bottom.")]
        public bool CollapsibleBanner;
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

        /// <summary>Units to try for one load: floors first, then the normal unit.</summary>
        internal List<string> UnitsToTry(AdFormat format)
        {
            var units = new List<string>();
            if (!(TestAdsInDevelopment && SimulatedServices.Allowed))
            {
#if UNITY_IOS
                List<string> floors = IOSFloors.Get(format);
#else
                List<string> floors = AndroidFloors.Get(format);
#endif
                if (floors != null)
                    foreach (string id in floors) if (!string.IsNullOrWhiteSpace(id)) units.Add(id.Trim());
            }
            units.Add(Units.Get(format));
            return units;
        }

        public override void Install(ServiceContainer container) =>
            container.RegisterSingleton<IAdsProvider>(_ => new AdMobProvider(this));

        public override void Validate(List<ServicesProblem> problems)
        {
#if UNITY_IOS
            AdMobUnits units = IOS;
            AdMobFloors floors = IOSFloors;
#else
            AdMobUnits units = Android;
            AdMobFloors floors = AndroidFloors;
#endif
            var seen = new Dictionary<string, AdFormat>();
            bool any = false;
            foreach (AdFormat format in (AdFormat[])Enum.GetValues(typeof(AdFormat)))
            {
                Check(format, units.Get(format));
                if (floors.Get(format) != null) foreach (string id in floors.Get(format)) Check(format, id?.Trim());
            }
            if (!any) problems.Add(new ServicesProblem(ProblemLevel.Error, "No ad unit id for this platform, so release builds show no ads."));

            void Check(AdFormat format, string id)
            {
                if (string.IsNullOrEmpty(id)) return;
                any = true;
                if (id.Contains("~")) problems.Add(new ServicesProblem(ProblemLevel.Error, $"AdMob {format}: '{id}' is an app id. Ad unit ids contain '/'."));
                else if (!System.Text.RegularExpressions.Regex.IsMatch(id, @"^ca-app-pub-\d{16}/\d{10}$")) problems.Add(new ServicesProblem(ProblemLevel.Error, $"AdMob {format}: '{id}' does not look like an ad unit id."));
                else if (id.Contains("3940256099942544")) problems.Add(new ServicesProblem(ProblemLevel.Error, $"AdMob {format}: this is Google's test id. A release build would earn nothing."));
                if (seen.TryGetValue(id, out AdFormat other)) problems.Add(new ServicesProblem(ProblemLevel.Error, $"{format} and {other} use the same ad unit id."));
                else seen[id] = format;
            }
        }
    }
}
