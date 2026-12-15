using GameCore.Kernel;
using UnityEngine;

namespace GameCore.Services
{
    internal static class LiveOpsModule
    {
        public static void Install(ServiceContainer container, GameServicesSettings settings)
        {
            LiveOpsConfig config = settings.LiveOps;
            bool simulate = settings.SimulateMissingServices && SimulatedServices.Allowed;

            GameServicesInstaller.RegisterDefault<ILiveOpsTime>(container, s => new LiveOpsTime(s.Resolve<IUtcNow>()));

            container.RegisterSingleton<ISessionService>(s => new SessionService(s.Resolve<IServicesStore>(), s.Resolve<IServicesClock>(),
                s.Resolve<ILiveOpsTime>(), config.SessionTimeoutMinutes, s.Resolve<IAnalyticsService>(), GameServicesInstaller.Optional<AppBootstrapper>(s)));

            container.RegisterSingleton<IReviewService>(s =>
            {
                IReviewProvider provider = GameServicesInstaller.Optional<IReviewProvider>(s);
#if UNITY_IOS && !UNITY_EDITOR
                provider ??= new AppleReviewProvider();
#endif
                if (provider == null && simulate) provider = new SimulatedReviewProvider();
                IAdsService ads = s.Resolve<IAdsService>();
                return new ReviewService(provider, config, s.Resolve<ISessionService>(), () => ads.PlayerLevel, s.Resolve<IServicesStore>(),
                    s.Resolve<ILiveOpsTime>(), Application.version, Application.OpenURL, s.Resolve<IRemoteConfigService>(),
                    s.Resolve<IAnalyticsService>(), GameServicesInstaller.Optional<ILogService>(s));
            });

            container.RegisterSingleton<IAppUpdateService>(s => new AppUpdateService(config, s.Resolve<IRemoteConfigService>(),
                s.Resolve<IServicesStore>(), s.Resolve<ILiveOpsTime>(), Application.version, Application.OpenURL,
                s.Resolve<IAnalyticsService>(), GameServicesInstaller.Optional<ILogService>(s)));

            container.RegisterSingleton<INotificationService>(s =>
            {
                INotificationProvider provider = GameServicesInstaller.Optional<INotificationProvider>(s);
                if (provider == null && simulate) provider = new SimulatedNotificationProvider();
                return new NotificationService(provider, config.Notifications, s.Resolve<ISessionService>(), s.Resolve<IServicesStore>(),
                    s.Resolve<ILiveOpsTime>(), s.Resolve<IRemoteConfigService>(), s.Resolve<IAnalyticsService>(),
                    GameServicesInstaller.Optional<ILogService>(s), GameServicesInstaller.Optional<AppBootstrapper>(s));
            });

            container.RegisterSingleton<IConnectivityService>(s => new ConnectivityService(config.Connectivity,
                () => Application.internetReachability != NetworkReachability.NotReachable,
                GameServicesInstaller.Optional<IConnectivityProbe>(s) ?? new WebConnectivityProbe(config.Connectivity),
                s.Resolve<IServicesClock>(), GameServicesInstaller.Optional<ILogService>(s)));

            container.RegisterCollectionItem<IServicesStarted>(s => (IServicesStarted)s.Resolve<ISessionService>());
            container.RegisterCollectionItem<IServicesStarted>(s => (IServicesStarted)s.Resolve<IAppUpdateService>());
            container.RegisterCollectionItem<IServicesStarted>(s => (IServicesStarted)s.Resolve<INotificationService>());
            container.RegisterCollectionItem<IServicesStarted>(s => (IServicesStarted)s.Resolve<IConnectivityService>());
        }
    }
}
