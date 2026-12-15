using System;
using System.Collections.Generic;
using AppsFlyerSDK;
using UnityEngine;

namespace GameCore.Services.AppsFlyerAdapters
{
    /// <summary>Receives the install data AppsFlyer sends to an object by name.</summary>
    internal sealed class AppsFlyerReceiver : MonoBehaviour, IAppsFlyerConversionData
    {
        private Action<AttributionData> _received;

        public static AppsFlyerReceiver Create(Action<AttributionData> received)
        {
            var host = new GameObject("GameCore AppsFlyer");
            DontDestroyOnLoad(host);
            var receiver = host.AddComponent<AppsFlyerReceiver>();
            receiver._received = received;
            return receiver;
        }

        public void onConversionDataSuccess(string conversionData)
        {
            AttributionData data = Parse(conversionData);
            if (data != null) _received?.Invoke(data);
        }

        public void onConversionDataFail(string error) => ServicesMonitor.Record(MonitorKind.Analytics, "AppsFlyer install source", error, true);
        public void onAppOpenAttribution(string attributionData) { }
        public void onAppOpenAttributionFailure(string error) { }

        internal static AttributionData Parse(string json)
        {
            Dictionary<string, object> values;
            try { values = AppsFlyer.CallbackStringToDictionary(json); }
            catch (Exception) { return null; }
            if (values == null || !values.TryGetValue("af_status", out object status) || status == null) return null;
            // Networks name the levels below the campaign differently.
            return new AttributionData
            {
                IsOrganic = string.Equals(status.ToString(), "Organic", StringComparison.OrdinalIgnoreCase),
                Network = First(values, "media_source"),
                Campaign = First(values, "campaign", "campaign_id"),
                AdGroup = First(values, "af_adset", "adset", "adset_name", "adgroup"),
                Creative = First(values, "af_ad", "ad", "ad_name", "adgroup_name")
            };
        }

        private static string First(Dictionary<string, object> values, params string[] keys)
        {
            foreach (string key in keys)
                if (values.TryGetValue(key, out object value) && value != null && value.ToString().Length > 0) return value.ToString();
            return "";
        }
    }
}
