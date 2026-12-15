using System;
using System.Collections.Generic;
using GameCore.Kernel;

namespace GameCore.Services
{
    public enum AppUpdateState : byte
    {
        None,
        /// <summary>A newer version is in the store.</summary>
        Optional,
        /// <summary>This version is no longer supported: do not let the player continue.</summary>
        Required
    }

    /// <summary>
    /// Compares the installed version with remote config. Set update_min_version only after the new version is available to
    /// everybody in the store, otherwise players are locked out with nothing to install.
    /// </summary>
    public interface IAppUpdateService
    {
        AppUpdateState State { get; }
        /// <summary>The version in the store, empty when unknown.</summary>
        string LatestVersion { get; }
        /// <summary>True when the popup should be shown now: always for a required update, every few days for an optional one.</summary>
        bool ShouldPrompt { get; }
        event Action<AppUpdateState> Changed;
        /// <summary>Call it when the player closed the popup of an optional update.</summary>
        void RemindLater();
        bool OpenStore();
    }

    internal sealed class AppUpdateService : IAppUpdateService, IServicesStarted, IDisposable
    {
        internal const string StoreKey = "app_update";

        [Serializable]
        internal sealed class Data
        {
            public string Version = "";
            public long RemindedTicks;
        }

        private readonly LiveOpsConfig _config;
        private readonly IRemoteConfigService _remote;
        private readonly IServicesStore _store;
        private readonly ILiveOpsTime _time;
        private readonly string _version;
        private readonly Action<string> _openUrl;
        private readonly IAnalyticsService _analytics;
        private readonly ILogService _log;
        private readonly Data _data;

        public AppUpdateState State { get; private set; }
        public string LatestVersion { get; private set; } = "";
        public event Action<AppUpdateState> Changed;

        public AppUpdateService(LiveOpsConfig config, IRemoteConfigService remote, IServicesStore store, ILiveOpsTime time, string version,
            Action<string> openUrl, IAnalyticsService analytics = null, ILogService log = null)
        {
            _config = config;
            _remote = remote;
            _store = store;
            _time = time;
            _version = version;
            _openUrl = openUrl;
            _analytics = analytics;
            _log = log;
            _data = store.TryLoad(StoreKey, out Data saved) ? saved : new Data();
            _remote.Updated += Evaluate;
            Evaluate(); // a required update stays required offline: the last fetched values are cached
        }

        public bool ShouldPrompt => State == AppUpdateState.Required || (State == AppUpdateState.Optional
            && (_data.Version != LatestVersion || _time.UtcNow.Ticks - _data.RemindedTicks >= TimeSpan.FromDays(_config.Update.RemindAfterDays).Ticks));

        public void RemindLater()
        {
            if (State != AppUpdateState.Optional) return;
            _data.Version = LatestVersion;
            _data.RemindedTicks = _time.UtcNow.Ticks;
            _store.Save(StoreKey, _data);
        }

        public bool OpenStore()
        {
            _analytics?.Log("update_open_store", new AnalyticsParam("state", State.ToString().ToLowerInvariant()), new AnalyticsParam("version", LatestVersion));
            return StoreLinks.Open(StoreLinks.ForThisDevice(_config.AppStoreId), _openUrl, _log);
        }

        public void OnServicesStarted()
        {
            if (State == AppUpdateState.None) return;
            _analytics?.Log("update_available", new AnalyticsParam("state", State.ToString().ToLowerInvariant()), new AnalyticsParam("version", LatestVersion));
        }

        private void Evaluate()
        {
            string min = _remote.GetString(LiveOpsKeys.UpdateMinVersion);
            string latest = _remote.GetString(LiveOpsKeys.UpdateLatestVersion);
            AppUpdateState next = _config.Update.Enabled ? Compare(_version, min, latest) : AppUpdateState.None;
            LatestVersion = string.IsNullOrWhiteSpace(latest) ? min ?? "" : latest;
            if (next == State) return;
            State = next;
            ServicesMonitor.Record(MonitorKind.LiveOps, $"Update: {next}", $"installed {_version}, minimum '{min}', latest '{latest}'", next == AppUpdateState.Required);
            Changed?.Invoke(next);
        }

        // An unreadable value never forces an update: a typing mistake in remote config must not lock every player out.
        private AppUpdateState Compare(string installed, string min, string latest)
        {
            if (!AppVersion.TryParse(installed, out AppVersion current)) return AppUpdateState.None;
            if (Read(LiveOpsKeys.UpdateMinVersion, min, out AppVersion minimum) && current.CompareTo(minimum) < 0) return AppUpdateState.Required;
            if (Read(LiveOpsKeys.UpdateLatestVersion, latest, out AppVersion newest) && current.CompareTo(newest) < 0) return AppUpdateState.Optional;
            return AppUpdateState.None;
        }

        private bool Read(string key, string text, out AppVersion version)
        {
            version = default;
            if (string.IsNullOrWhiteSpace(text)) return false;
            if (AppVersion.TryParse(text, out version)) return true;
            _log?.Error($"Remote config '{key}' is not a version: '{text}'.", "Services");
            return false;
        }

        public void Dispose() => _remote.Updated -= Evaluate;
    }

    /// <summary>"1.2", "v1.2.10", "1.2.3-beta4" or "1.2.3 (456)". Missing parts are 0 and anything after the numbers is ignored.</summary>
    internal readonly struct AppVersion : IComparable<AppVersion>
    {
        private readonly int[] _parts;

        private AppVersion(int[] parts) => _parts = parts;

        public static bool TryParse(string text, out AppVersion version)
        {
            version = default;
            if (string.IsNullOrWhiteSpace(text)) return false;
            text = text.Trim();
            int i = text[0] == 'v' || text[0] == 'V' ? 1 : 0;

            var parts = new List<int>(4);
            while (i < text.Length && IsDigit(text[i]))
            {
                long number = 0;
                while (i < text.Length && IsDigit(text[i]))
                {
                    number = number * 10 + (text[i++] - '0');
                    if (number > int.MaxValue) return false;
                }
                parts.Add((int)number);
                if (i + 1 < text.Length && text[i] == '.' && IsDigit(text[i + 1])) i++;
                else break;
            }
            if (parts.Count == 0) return false;
            version = new AppVersion(parts.ToArray());
            return true;
        }

        public int CompareTo(AppVersion other)
        {
            int count = Math.Max(_parts?.Length ?? 0, other._parts?.Length ?? 0);
            for (int i = 0; i < count; i++)
            {
                int difference = Part(i).CompareTo(other.Part(i));
                if (difference != 0) return difference;
            }
            return 0;
        }

        private int Part(int index) => _parts != null && index < _parts.Length ? _parts[index] : 0;
        private static bool IsDigit(char c) => c >= '0' && c <= '9';
    }
}
