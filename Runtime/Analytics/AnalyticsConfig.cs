using System;
using System.Collections.Generic;
using UnityEngine;

namespace GameCore.Services
{
    public enum AnalyticsRouteMode : byte { OnlyThese, AllExceptThese }

    /// <summary>Which events one SDK receives. SDKs without a route receive every event.</summary>
    [Serializable]
    public sealed class AnalyticsRoute
    {
        [Tooltip("Firebase, AppsFlyer, Facebook or TikTok; for your own provider its Name.")]
        public string Provider = "AppsFlyer";
        public AnalyticsRouteMode Mode = AnalyticsRouteMode.OnlyThese;
        [Tooltip("Event names. A * at the end matches the rest: iap_*")]
        public List<string> Events = new();

        internal bool Allows(string eventName)
        {
            bool listed = false;
            for (int i = 0; i < Events.Count && !listed; i++) listed = Matches(Events[i]?.Trim(), eventName);
            return Mode == AnalyticsRouteMode.OnlyThese ? listed : !listed;
        }

        internal static bool Matches(string pattern, string name)
        {
            if (string.IsNullOrEmpty(pattern)) return false;
            return pattern[pattern.Length - 1] == '*'
                ? string.CompareOrdinal(pattern, 0, name, 0, pattern.Length - 1) == 0
                : pattern == name;
        }
    }

    [Serializable]
    public sealed class AnalyticsConfig
    {
        [Tooltip("SDKs that should get only some events, e.g. AppsFlyer only the milestones ad campaigns use. Ad revenue and purchases are not affected; switch those in the SDK's adapter.")]
        public List<AnalyticsRoute> Routes = new();
    }
}
