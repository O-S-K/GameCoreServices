using System;
using GameCore.Kernel;
using UnityEngine;

namespace GameCore.Services
{
    /// <summary>Calendar time. Replaced by a fake in tests.</summary>
    internal interface ILiveOpsTime
    {
        DateTime UtcNow { get; }
        TimeSpan LocalOffset { get; }
    }

    internal sealed class LiveOpsTime : ILiveOpsTime
    {
        private readonly IUtcNow _utc;

        public LiveOpsTime(IUtcNow utc) => _utc = utc;

        public DateTime UtcNow => _utc.UtcNow;
        public TimeSpan LocalOffset => TimeZoneInfo.Local.GetUtcOffset(DateTime.UtcNow);
    }

    internal static class StoreLinks
    {
        public static string ForThisDevice(string appStoreId, bool writeReview = false) =>
            Build(Application.platform == RuntimePlatform.IPhonePlayer, Application.identifier, appStoreId, writeReview);

        internal static string Build(bool ios, string packageName, string appStoreId, bool writeReview)
        {
            if (!ios) return $"https://play.google.com/store/apps/details?id={packageName}"; // opens in the Play app
            string id = appStoreId?.Trim();
            if (string.IsNullOrEmpty(id)) return null;
            return $"https://apps.apple.com/app/id{id}{(writeReview ? "?action=write-review" : "")}";
        }

        public static bool Open(string url, Action<string> open, ILogService log)
        {
            if (string.IsNullOrEmpty(url))
            {
                log?.Error("The store page cannot be opened: set the App Store id in the Services settings.", "Services");
                return false;
            }
            open(url);
            return true;
        }
    }
}
