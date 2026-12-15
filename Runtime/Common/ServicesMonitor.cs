using System;
using System.Collections.Generic;
using UnityEngine;

namespace GameCore.Services
{
    public enum MonitorKind : byte { Consent, Ads, Analytics, Iap, RemoteConfig, LiveOps, Crash }

    public readonly struct MonitorEntry
    {
        public readonly double Time;
        public readonly MonitorKind Kind;
        public readonly string Title;
        public readonly string Detail;
        public readonly bool IsProblem;

        internal MonitorEntry(double time, MonitorKind kind, string title, string detail, bool isProblem)
        {
            Time = time;
            Kind = kind;
            Title = title;
            Detail = detail ?? "";
            IsProblem = isProblem;
        }
    }

    /// <summary>
    /// The last things the services did, for the Hub page and the on-device debug panel. Records nothing in release builds.
    /// Main thread only.
    /// </summary>
    public static class ServicesMonitor
    {
        public const int Capacity = 500;

        private static readonly List<MonitorEntry> s_Entries = new(Capacity);

        public static bool Enabled => SimulatedServices.Allowed;
        /// <summary>Oldest first.</summary>
        public static IReadOnlyList<MonitorEntry> Entries => s_Entries;
        public static event Action<MonitorEntry> Recorded;

        public static void Record(MonitorKind kind, string title, string detail = null, bool isProblem = false)
        {
            if (!Enabled) return;
            if (s_Entries.Count == Capacity) s_Entries.RemoveRange(0, Capacity / 5);
            var entry = new MonitorEntry(Time.realtimeSinceStartupAsDouble, kind, title, detail, isProblem);
            s_Entries.Add(entry);
            Recorded?.Invoke(entry);
        }

        public static void Clear() => s_Entries.Clear();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset()
        {
            s_Entries.Clear();
            Recorded = null;
        }
    }
}
