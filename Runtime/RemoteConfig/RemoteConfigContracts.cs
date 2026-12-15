using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;

namespace GameCore.Services
{
    /// <summary>Adapter for a remote config backend. Returns every value as text.</summary>
    public interface IRemoteConfigProvider
    {
        UniTask<IReadOnlyDictionary<string, string>> FetchAsync(CancellationToken ct);
    }

    public enum RemoteConfigSource : byte { None, Default, Cached, Remote, Override, Experiment }

    /// <summary>
    /// Values are looked up in this order: test override, experiment group, fetched, cached from the last session, game defaults,
    /// then the fallback passed by the caller. Reading never waits for the network.
    /// </summary>
    public interface IRemoteConfigService
    {
        event Action Updated;

        /// <summary>
        /// Fetches and applies new values. When the timeout passes first, the game goes on with the values it has and a
        /// late answer is kept for the next launch, so values never change in the middle of a session.
        /// </summary>
        /// <returns>True when fresh values were applied.</returns>
        UniTask<bool> FetchAsync(float timeoutSeconds, CancellationToken ct = default);

        RemoteConfigSource GetSource(string key);
        IReadOnlyList<(string Key, string Value, RemoteConfigSource Source)> GetAll();
        string GetString(string key, string fallback = "");
        int GetInt(string key, int fallback = 0);
        float GetFloat(string key, float fallback = 0f);
        bool GetBool(string key, bool fallback = false);

        /// <summary>Forces a value for testing; null removes the override.</summary>
        void SetOverride(string key, string value);
        /// <summary>Values of the player's experiment groups. Replaces the previous set.</summary>
        void SetExperimentValues(IReadOnlyDictionary<string, string> values);
    }

    [Serializable]
    public sealed class RemoteConfigEntry
    {
        public string Key;
        public string Value;
    }

    /// <summary>Remote config keys the services read themselves.</summary>
    public static class RemoteKeys
    {
        public const string AdsEnabled = "ads_enabled";
        public const string InterstitialInterval = "interstitial_interval";
        public const string InterstitialStartLevel = "interstitial_start_level";
        public const string InterstitialFirstDelay = "interstitial_first_delay";
        public const string AppOpenOnResume = "app_open_on_resume";
        public const string AppOpenInterval = "app_open_interval";
        /// <summary>Text form of the level rules, see <see cref="AdLevelRule.TryParse"/>.</summary>
        public const string AdSchedule = "ad_schedule";
        public const string AdEventsDetail = "ad_events_detail";
        public const string AdWeakDeviceRam = "ad_weak_device_ram";
        public const string AdBreakEnabled = "ad_break_enabled";
        public const string AdBreakInterval = "ad_break_interval";
        public static string ExperimentEnabled(string id) => $"exp_{id}_enabled";
        public static string PlacementEnabled(string placement) => $"ad_{placement}_enabled";
    }
}
