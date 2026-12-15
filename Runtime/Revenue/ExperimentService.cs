using System;
using System.Collections.Generic;

namespace GameCore.Services
{
    public interface IExperimentService
    {
        /// <summary>The player's group, or "" when they do not take part.</summary>
        string GetVariant(string experimentId);
    }

    /// <summary>
    /// Splits players into groups on the device. A player stays in the same group for good, also when weights change later,
    /// because the group is saved. Values of the group go through remote config, so game code needs no changes.
    /// </summary>
    public sealed class ExperimentService : IExperimentService, IServicesStarted
    {
        internal const string StoreKey = "experiments";

        [Serializable]
        internal sealed class Data
        {
            public string PlayerKey;
            public List<RemoteConfigEntry> Groups = new(); // experiment id -> variant name, "" = not taking part
        }

        private readonly IReadOnlyList<ExperimentDefinition> _experiments;
        private readonly IRemoteConfigService _remote;
        private readonly IAnalyticsService _analytics;
        private readonly IServicesStore _store;
        private readonly Data _data;
        private readonly Dictionary<string, string> _active = new(StringComparer.Ordinal);

        public ExperimentService(IReadOnlyList<ExperimentDefinition> experiments, IRemoteConfigService remote, IAnalyticsService analytics,
            IServicesStore store, string playerKeyForTests = null)
        {
            _experiments = experiments ?? Array.Empty<ExperimentDefinition>();
            _remote = remote;
            _analytics = analytics;
            _store = store;
            if (!store.TryLoad(StoreKey, out _data) || string.IsNullOrEmpty(_data.PlayerKey))
                _data = new Data { PlayerKey = playerKeyForTests ?? Guid.NewGuid().ToString("N") };
            _data.Groups ??= new List<RemoteConfigEntry>();
        }

        public string GetVariant(string experimentId) => experimentId != null && _active.TryGetValue(experimentId, out string name) ? name : "";

        // After remote config, so an experiment can be stopped remotely before anyone sees it.
        public void OnServicesStarted()
        {
            _active.Clear();
            var values = new Dictionary<string, string>(StringComparer.Ordinal);
            bool changed = false;
            for (int i = 0; i < _experiments.Count; i++)
            {
                ExperimentDefinition e = _experiments[i];
                if (e == null || string.IsNullOrEmpty(e.Id) || e.Variants.Count == 0) continue;
                if (!_remote.GetBool(RemoteKeys.ExperimentEnabled(e.Id), e.Enabled)) continue;

                RemoteConfigEntry saved = _data.Groups.Find(g => g.Key == e.Id);
                if (saved == null)
                {
                    saved = new RemoteConfigEntry { Key = e.Id, Value = Assign(e, _data.PlayerKey) };
                    _data.Groups.Add(saved);
                    changed = true;
                }
                ExperimentVariant variant = e.Variants.Find(v => v.Name == saved.Value);
                if (variant == null) continue; // not taking part, or the group was removed
                _active[e.Id] = variant.Name;
                for (int k = 0; k < variant.Values.Count; k++)
                    if (!string.IsNullOrEmpty(variant.Values[k].Key)) values[variant.Values[k].Key] = variant.Values[k].Value;
                _analytics?.SetUserProperty("exp_" + e.Id, variant.Name);
                ServicesMonitor.Record(MonitorKind.RemoteConfig, $"Experiment {e.Id}", $"group {variant.Name}");
            }
            if (changed) _store.Save(StoreKey, _data);
            _remote.SetExperimentValues(values);
        }

        internal static string Assign(ExperimentDefinition e, string playerKey)
        {
            if (Roll(playerKey + "/traffic/" + e.Id) * 100.0 >= e.TrafficPercent) return "";
            double total = 0;
            for (int i = 0; i < e.Variants.Count; i++) total += Math.Max(0f, e.Variants[i].Weight);
            if (total <= 0) return "";
            double point = Roll(playerKey + "/group/" + e.Id) * total;
            for (int i = 0; i < e.Variants.Count; i++)
            {
                point -= Math.Max(0f, e.Variants[i].Weight);
                if (point < 0) return e.Variants[i].Name;
            }
            return e.Variants[e.Variants.Count - 1].Name;
        }

        // FNV-1a with a final mix: string.GetHashCode differs between platforms and runs.
        private static double Roll(string text)
        {
            ulong h = 14695981039346656037UL;
            for (int i = 0; i < text.Length; i++) h = unchecked((h ^ text[i]) * 1099511628211UL);
            unchecked
            {
                h ^= h >> 33; h *= 0xff51afd7ed558ccdUL;
                h ^= h >> 33; h *= 0xc4ceb9fe1a85ec53UL;
                h ^= h >> 33;
            }
            return (h >> 11) / (double)(1UL << 53);
        }
    }
}
