using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Kernel;

namespace GameCore.Services
{
    public sealed class RemoteConfigService : IRemoteConfigService, IDisposable
    {
        internal const string CacheKey = "remote_config";

        [Serializable]
        internal sealed class CacheData { public List<RemoteConfigEntry> Entries = new(); }

        private sealed class Attempt { public bool Abandoned; }

        private readonly IRemoteConfigProvider _provider;
        private readonly IServicesStore _store;
        private readonly IServicesClock _clock;
        private readonly ILogService _log;
        private readonly CancellationTokenSource _lifetime = new();

        private readonly Dictionary<string, string> _defaults = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _cached = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _overrides = new(StringComparer.Ordinal);
        private IReadOnlyDictionary<string, string> _remote;
        private IReadOnlyDictionary<string, string> _experiments;

        public event Action Updated;

        public RemoteConfigService(IRemoteConfigProvider provider, IReadOnlyList<RemoteConfigEntry> defaults, IServicesStore store,
            IServicesClock clock, ILogService log = null)
        {
            _provider = provider;
            _store = store;
            _clock = clock ?? throw new ArgumentNullException(nameof(clock));
            _log = log;
            Copy(defaults, _defaults);
            if (store != null && store.TryLoad(CacheKey, out CacheData cache)) Copy(cache.Entries, _cached);
        }

        public async UniTask<bool> FetchAsync(float timeoutSeconds, CancellationToken ct = default)
        {
            if (_provider == null) return false;

            // The fetch has its own lifetime: a timeout stops the waiting, not the request.
            var done = new UniTaskCompletionSource<IReadOnlyDictionary<string, string>>();
            var attempt = new Attempt();
            RunFetchAsync(attempt, done).Forget();

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var (fetched, values) = await UniTask.WhenAny(done.Task,
                _clock.Delay(timeoutSeconds, cts.Token).SuppressCancellationThrow().AsUniTask());
            cts.Cancel();
            if (!fetched || ct.IsCancellationRequested)
            {
                attempt.Abandoned = true;
                ct.ThrowIfCancellationRequested();
                ServicesMonitor.Record(MonitorKind.RemoteConfig, "No answer in time", "using saved values", true);
                _log?.Warn($"Remote config did not answer in {timeoutSeconds:0.#}s; using saved values.", "Services");
                return false;
            }
            if (values == null) return false;

            _remote = values;
            ServicesMonitor.Record(MonitorKind.RemoteConfig, "Fetched", $"{values.Count} values");
            Updated?.Invoke();
            return true;
        }

        private async UniTaskVoid RunFetchAsync(Attempt attempt, UniTaskCompletionSource<IReadOnlyDictionary<string, string>> done)
        {
            IReadOnlyDictionary<string, string> values = null;
            try { values = await _provider.FetchAsync(_lifetime.Token); }
            catch (OperationCanceledException) { }
            catch (Exception ex) { _log?.Warn($"Remote config fetch failed: {ex.Message}", "Services"); }
            await UniTask.SwitchToMainThread();

            if (values != null && !_lifetime.IsCancellationRequested)
            {
                SaveCache(values);
                if (attempt.Abandoned) _log?.Info("Late remote config saved for the next launch.", "Services");
            }
            done.TrySetResult(values);
        }

        private void SaveCache(IReadOnlyDictionary<string, string> values)
        {
            if (_store == null) return;
            var data = new CacheData();
            foreach (var kv in values) data.Entries.Add(new RemoteConfigEntry { Key = kv.Key, Value = kv.Value });
            _store.Save(CacheKey, data);
        }

        public RemoteConfigSource GetSource(string key) => Find(key, out _);

        /// <summary>Every known key with the value in use, for debug tools.</summary>
        public IReadOnlyList<(string Key, string Value, RemoteConfigSource Source)> GetAll()
        {
            var keys = new SortedSet<string>(StringComparer.Ordinal);
            keys.UnionWith(_defaults.Keys);
            keys.UnionWith(_remote == null ? _cached.Keys : _remote.Keys);
            keys.UnionWith(_overrides.Keys);
            if (_experiments != null) keys.UnionWith(_experiments.Keys);
            var all = new List<(string, string, RemoteConfigSource)>(keys.Count);
            foreach (string key in keys) all.Add((key, Find(key, out string value) == RemoteConfigSource.None ? "" : value, GetSource(key)));
            return all;
        }

        public string GetString(string key, string fallback = "") =>
            Find(key, out var v) != RemoteConfigSource.None && v != null ? v : fallback;

        public int GetInt(string key, int fallback = 0) =>
            TryGetNumber(key, out double v) && v >= int.MinValue && v <= int.MaxValue ? (int)v : fallback;

        public float GetFloat(string key, float fallback = 0f) => TryGetNumber(key, out double v) ? (float)v : fallback;

        public bool GetBool(string key, bool fallback = false)
        {
            if (Find(key, out var v) == RemoteConfigSource.None || v == null) return fallback;
            switch (v.Trim().ToLowerInvariant())
            {
                case "true": case "1": case "yes": case "on": return true;
                case "false": case "0": case "no": case "off": return false;
                default: return BadValue(key, v, fallback);
            }
        }

        public void SetOverride(string key, string value)
        {
            if (string.IsNullOrEmpty(key)) return;
            if (value == null) _overrides.Remove(key);
            else _overrides[key] = value;
            Updated?.Invoke();
        }

        public void SetExperimentValues(IReadOnlyDictionary<string, string> values)
        {
            _experiments = values;
            Updated?.Invoke();
        }

        private RemoteConfigSource Find(string key, out string value)
        {
            value = null;
            if (string.IsNullOrEmpty(key)) return RemoteConfigSource.None;
            if (_overrides.TryGetValue(key, out value)) return RemoteConfigSource.Override;
            if (_experiments != null && _experiments.TryGetValue(key, out value)) return RemoteConfigSource.Experiment;
            if (_remote != null)
            {
                if (_remote.TryGetValue(key, out value)) return RemoteConfigSource.Remote;
            }
            else if (_cached.TryGetValue(key, out value)) return RemoteConfigSource.Cached;
            return _defaults.TryGetValue(key, out value) ? RemoteConfigSource.Default : RemoteConfigSource.None;
        }

        private bool TryGetNumber(string key, out double value)
        {
            value = 0;
            if (Find(key, out var text) == RemoteConfigSource.None || string.IsNullOrEmpty(text)) return false;
            if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && !double.IsNaN(value) && !double.IsInfinity(value))
                return true;
            return BadValue(key, text, false);
        }

        private T BadValue<T>(string key, string text, T fallback)
        {
            _log?.Warn($"Remote config '{key}' has an unusable value '{text}'.", "Services");
            return fallback;
        }

        private static void Copy(IReadOnlyList<RemoteConfigEntry> from, Dictionary<string, string> to)
        {
            if (from == null) return;
            for (int i = 0; i < from.Count; i++)
                if (from[i] != null && !string.IsNullOrEmpty(from[i].Key)) to[from[i].Key] = from[i].Value ?? "";
        }

        public void Dispose() => _lifetime.Cancel();
    }
}
