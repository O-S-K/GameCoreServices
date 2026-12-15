using System;
using System.Collections.Generic;
using UnityEngine;

namespace GameCore.Services
{
    /// <summary>Rating prompt, updates, notifications and connectivity.</summary>
    [Serializable]
    public sealed class LiveOpsConfig
    {
        [Tooltip("App Store id, digits only. Used to open the store page on iOS.")]
        public string AppStoreId;
        [Tooltip("Coming back after this many minutes counts as a new session.")]
        [Min(1)] public float SessionTimeoutMinutes = 30f;

        public ReviewConfig Review = new();
        public AppUpdateConfig Update = new();
        public NotificationsConfig Notifications = new();
        public ConnectivityConfig Connectivity = new();
    }

    [Serializable]
    public sealed class ReviewConfig
    {
        [Tooltip("Remote config: review_enabled")]
        public bool Enabled = true;
        [Min(0)] public int MinLevel = 5;
        [Min(0)] public int MinSessions = 3;
        [Min(0)] public int MinDaysSinceInstall = 1;
        [Tooltip("The stores also limit how often they really show the dialog.")]
        [Min(0)] public int DaysBetweenPrompts = 30;
        [Tooltip("0 = no limit.")]
        [Min(0)] public int MaxPromptsPerVersion = 1;
        [Tooltip("0 = no limit.")]
        [Min(0)] public int MaxPromptsTotal = 5;
    }

    [Serializable]
    public sealed class AppUpdateConfig
    {
        [Tooltip("Remote config: update_min_version (older versions must update) and update_latest_version (older versions are invited to).")]
        public bool Enabled = true;
        [Tooltip("Days before an optional update is offered again.")]
        [Min(0)] public float RemindAfterDays = 3f;
    }

    /// <summary>Sent when the player has been away for some time.</summary>
    [Serializable]
    public sealed class ReturnNotification
    {
        [Tooltip("The id used in analytics, e.g. day1.")]
        public string Id;
        public bool Enabled = true;
        public string Title;
        [Tooltip("One of these is used, a different one each session.")]
        [TextArea] public List<string> Bodies = new();
        [Min(0.1f)] public float HoursAfterLeaving = 24f;
        [Tooltip("Only between the two hours below, in the player's local time. Outside them it waits for the next start hour.")]
        public bool LimitHours = true;
        [Range(0, 23)] public int FromHour = 9;
        [Range(1, 24)] public int ToHour = 21;
    }

    [Serializable]
    public sealed class NotificationsConfig
    {
        [Tooltip("Remote config: notifications_enabled")]
        public bool Enabled = true;
        [Tooltip("Android channel. Players see the name in the system settings. Never change the id after release.")]
        public string ChannelId = "return";
        public string ChannelName = "Reminders";
        public string ChannelDescription = "Reminders to come back to the game";
        public List<ReturnNotification> ReturnNotifications = new();
    }

    [Serializable]
    public sealed class ConnectivityConfig
    {
        public bool Enabled = true;
        [Tooltip("A small HTTPS address that answers 2xx. Use your own server when the game is released where Google is not reachable.")]
        public string ProbeUrl = "https://www.gstatic.com/generate_204";
        [Min(1)] public float ProbeTimeoutSeconds = 5f;
        [Tooltip("How often the device's network state is read. This costs no traffic.")]
        [Min(0.5f)] public float CheckSeconds = 2f;
        [Tooltip("While offline with a network present, ask the address this often.")]
        [Min(1)] public float ProbeWhileOfflineSeconds = 10f;
        [Tooltip("While online, also ask the address this often. 0 = never.")]
        [Min(0)] public float ProbeWhileOnlineSeconds;
        [Tooltip("The connection must be gone this long before the game is told, so a short gap shows no popup.")]
        [Min(0)] public float OfflineAfterSeconds = 4f;
    }

    /// <summary>Remote config keys read by these services.</summary>
    public static class LiveOpsKeys
    {
        public const string ReviewEnabled = "review_enabled";
        public const string UpdateMinVersion = "update_min_version";
        public const string UpdateLatestVersion = "update_latest_version";
        public const string NotificationsEnabled = "notifications_enabled";
    }
}
