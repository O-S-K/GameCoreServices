using System;
using System.Collections.Generic;
using GameCore.Kernel;
using UnityEngine;

namespace GameCore.Services.AppLovinMax
{
    /// <summary>Ad unit ids of one platform. A format with an empty id is off.</summary>
    [Serializable]
    public struct MaxUnits
    {
        public string Interstitial;
        public string Rewarded;
        public string Banner;
        public string AppOpen;
        [Tooltip("300x250 rectangle (MREC).")]
        public string MediumRectangle;

        internal string Get(AdFormat format) => (format switch
        {
            AdFormat.Interstitial => Interstitial,
            AdFormat.Rewarded => Rewarded,
            AdFormat.Banner => Banner,
            AdFormat.AppOpen => AppOpen,
            AdFormat.MediumRectangle => MediumRectangle,
            _ => null
        })?.Trim();
    }

    /// <summary>
    /// Ads through AppLovin MAX. The SDK key is set in AppLovin > Integration Manager.
    /// <para>Keep MAX's own Terms and Privacy Policy Flow switched off there: consent is asked by this package, and the player
    /// would see two forms.</para>
    /// </summary>
    [GameCoreSettings("Packages/Services", Order = 72, Title = "AppLovin MAX")]
    [CreateAssetMenu(menuName = "GameCore/Services/AppLovin MAX", fileName = "MaxAdapter")]
    public sealed class MaxAdapter : ServicesAdapter
    {
        public MaxUnits Android;
        public MaxUnits IOS;
        public Color BannerBackground = Color.black;
        [Tooltip("Advertising ids that always get test ads. MAX has no public test ad units, so add your own phones here.")]
        public List<string> TestDeviceIds = new();

        internal MaxUnits Units =>
#if UNITY_IOS
            IOS;
#else
            Android;
#endif

        public override void Install(ServiceContainer container) =>
            container.RegisterSingleton<IAdsProvider>(_ => new MaxProvider(this));

        public override void Validate(List<ServicesProblem> problems)
        {
            var used = new Dictionary<string, AdFormat>(StringComparer.Ordinal);
            foreach (AdFormat format in (AdFormat[])Enum.GetValues(typeof(AdFormat)))
            {
                string id = Units.Get(format);
                if (string.IsNullOrEmpty(id)) continue;
                for (int i = 0; i < id.Length; i++)
                    if (char.IsWhiteSpace(id[i]))
                    {
                        problems.Add(new ServicesProblem(ProblemLevel.Error, $"the {format} ad unit id contains a space."));
                        break;
                    }
                if (used.TryGetValue(id, out AdFormat other))
                    problems.Add(new ServicesProblem(ProblemLevel.Error, $"{other} and {format} use the same ad unit id."));
                else used[id] = format;
            }
            if (used.Count == 0) problems.Add(new ServicesProblem(ProblemLevel.Error, "no ad unit id for this platform, so no ad can be shown."));
        }
    }
}
