using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace GameCore.Services
{
    /// <summary>
    /// Parameters of an event, one per line: new EventParams { ["level"] = 12, ["win"] = true }.
    /// A plain Dictionary&lt;string, object&gt; works the same way.
    /// </summary>
    public sealed class EventParams : Dictionary<string, object> { }

    public static class AnalyticsDictionaryExtensions
    {
        public static void Log(this IAnalyticsService analytics, string eventName, Dictionary<string, object> parameters) =>
            analytics.Log(eventName, parameters.ToAnalyticsParams(eventName));

        public static void SetCommonParameters(this IAnalyticsService analytics, Dictionary<string, object> parameters)
        {
            foreach (AnalyticsParam parameter in parameters.ToAnalyticsParams("common parameters")) analytics.SetCommonParameter(parameter);
        }

        /// <summary>Text, numbers, true/false (as 1 or 0) and enums (as text). Anything else is left out and reported as an error.</summary>
        public static AnalyticsParam[] ToAnalyticsParams(this Dictionary<string, object> parameters, string eventName = "")
        {
            if (parameters == null || parameters.Count == 0) return Array.Empty<AnalyticsParam>();
            var result = new List<AnalyticsParam>(parameters.Count);
            foreach (KeyValuePair<string, object> pair in parameters)
            {
                switch (pair.Value)
                {
                    case string text: result.Add(new AnalyticsParam(pair.Key, text)); break;
                    case bool yes: result.Add(new AnalyticsParam(pair.Key, yes ? 1L : 0L)); break;
                    case Enum name: result.Add(new AnalyticsParam(pair.Key, name.ToString())); break;
                    case float or double or decimal:
                        result.Add(new AnalyticsParam(pair.Key, Convert.ToDouble(pair.Value, CultureInfo.InvariantCulture)));
                        break;
                    case sbyte or byte or short or ushort or int or uint or long:
                        result.Add(new AnalyticsParam(pair.Key, Convert.ToInt64(pair.Value, CultureInfo.InvariantCulture)));
                        break;
                    default:
                        Debug.LogError($"[GameCore.Services] Analytics '{eventName}': '{pair.Key}' is left out, {(pair.Value == null ? "it is null" : $"{pair.Value.GetType().Name} is not text, a number or true/false")}.");
                        break;
                }
            }
            return result.ToArray();
        }
    }
}
