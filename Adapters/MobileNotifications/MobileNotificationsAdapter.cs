using System;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Kernel;
using UnityEngine;
#if UNITY_ANDROID
using Unity.Notifications.Android;
#elif UNITY_IOS
using Unity.Notifications.iOS;
#endif

namespace GameCore.Services.MobileNotifications
{
    /// <summary>
    /// Local notifications through Unity's Mobile Notifications package, 2.1 or later. The reminders themselves are in the
    /// Game Services settings. In Project Settings > Mobile Notifications, switch off "Request Authorization on App Launch".
    /// </summary>
    [GameCoreSettings("Packages/Services", Order = 82, Title = "Mobile Notifications")]
    [CreateAssetMenu(menuName = "GameCore/Services/Mobile Notifications", fileName = "MobileNotificationsAdapter")]
    public sealed class MobileNotificationsAdapter : ServicesAdapter
    {
        [Tooltip("Android: icon identifiers from Project Settings > Mobile Notifications. Empty = the app icon.")]
        public string AndroidSmallIcon;
        public string AndroidLargeIcon;

        public override void Install(ServiceContainer container)
        {
#if UNITY_ANDROID
            container.RegisterSingleton<INotificationProvider>(_ => new AndroidNotificationProvider(this));
#elif UNITY_IOS
            container.RegisterSingleton<INotificationProvider>(_ => new IosNotificationProvider());
#endif
        }
    }

#if UNITY_ANDROID
    internal sealed class AndroidNotificationProvider : INotificationProvider
    {
        private readonly MobileNotificationsAdapter _settings;
        private string _channel = "return";

        public AndroidNotificationProvider(MobileNotificationsAdapter settings) => _settings = settings;

        public void Initialize(NotificationsConfig config)
        {
            _channel = config.ChannelId;
            AndroidNotificationCenter.Initialize();
            AndroidNotificationCenter.RegisterNotificationChannel(new AndroidNotificationChannel
            {
                Id = config.ChannelId,
                Name = config.ChannelName,
                Description = config.ChannelDescription,
                Importance = Importance.Default
            });
        }

        public NotificationPermission Permission => AndroidNotificationCenter.UserPermissionToPost switch
        {
            PermissionStatus.Allowed => NotificationPermission.Allowed,
            PermissionStatus.NotRequested => NotificationPermission.NotAsked,
            _ => NotificationPermission.Denied
        };

        public async UniTask<bool> RequestPermissionAsync(CancellationToken ct)
        {
            var request = new PermissionRequest(); // answers at once before Android 13
            while (request.Status == PermissionStatus.RequestPending) await UniTask.Yield(ct);
            return request.Status == PermissionStatus.Allowed;
        }

        public void Schedule(ScheduledNotification n)
        {
            var notification = new AndroidNotification
            {
                Title = n.Title,
                Text = n.Body,
                FireTime = n.FireTimeUtc.ToLocalTime(),
                IntentData = n.Data
            };
            if (!string.IsNullOrEmpty(_settings.AndroidSmallIcon)) notification.SmallIcon = _settings.AndroidSmallIcon;
            if (!string.IsNullOrEmpty(_settings.AndroidLargeIcon)) notification.LargeIcon = _settings.AndroidLargeIcon;
            AndroidNotificationCenter.SendNotificationWithExplicitID(notification, _channel, NumberOf(n.Id));
        }

        public void Cancel(string id) => AndroidNotificationCenter.CancelNotification(NumberOf(id));

        public string GetOpenedData() => AndroidNotificationCenter.GetLastNotificationIntent()?.Notification.IntentData;

        // Android wants a number that is the same at every launch; string.GetHashCode is not.
        private static int NumberOf(string id)
        {
            unchecked
            {
                uint hash = 2166136261;
                foreach (char c in id) hash = (hash ^ c) * 16777619;
                return (int)hash;
            }
        }
    }
#elif UNITY_IOS
    internal sealed class IosNotificationProvider : INotificationProvider
    {
        public void Initialize(NotificationsConfig config) { }

        public NotificationPermission Permission => iOSNotificationCenter.GetNotificationSettings().AuthorizationStatus switch
        {
            AuthorizationStatus.Authorized => NotificationPermission.Allowed,
            AuthorizationStatus.NotDetermined => NotificationPermission.NotAsked,
            _ => NotificationPermission.Denied
        };

        public async UniTask<bool> RequestPermissionAsync(CancellationToken ct)
        {
            using var request = new AuthorizationRequest(AuthorizationOption.Alert | AuthorizationOption.Badge | AuthorizationOption.Sound, false);
            while (!request.IsFinished) await UniTask.Yield(ct);
            return request.Granted;
        }

        public void Schedule(ScheduledNotification n)
        {
            TimeSpan wait = n.FireTimeUtc - DateTime.UtcNow;
            if (wait < TimeSpan.FromSeconds(1)) wait = TimeSpan.FromSeconds(1);
            iOSNotificationCenter.ScheduleNotification(new iOSNotification
            {
                Identifier = n.Id,
                Title = n.Title,
                Body = n.Body,
                Data = n.Data,
                ShowInForeground = false,
                Trigger = new iOSNotificationTimeIntervalTrigger { TimeInterval = wait, Repeats = false }
            });
        }

        public void Cancel(string id)
        {
            iOSNotificationCenter.RemoveScheduledNotification(id);
            iOSNotificationCenter.RemoveDeliveredNotification(id);
        }

        public string GetOpenedData() => iOSNotificationCenter.GetLastRespondedNotification()?.Data;
    }
#endif
}
