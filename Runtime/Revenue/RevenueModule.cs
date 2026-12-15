using GameCore.Kernel;

namespace GameCore.Services
{
    internal static class RevenueModule
    {
        public static void Install(ServiceContainer container, GameServicesSettings settings)
        {
            container.RegisterSingleton<IAdBreakService>(s => new AdBreakService(s.Resolve<IAdsService>(), settings.Revenue.AdBreak,
                s.Resolve<IRemoteConfigService>(), s.Resolve<IServicesClock>(), GameServicesInstaller.Optional<ITimeService>(s)));
            container.RegisterSingleton<IRevenueTracker>(s => new RevenueTracker(s.Resolve<IAdsService>(), settings.Revenue,
                s.Resolve<IAnalyticsService>(), s.Resolve<IServicesStore>()));
            container.RegisterSingleton<IExperimentService>(s => new ExperimentService(settings.Revenue.Experiments, s.Resolve<IRemoteConfigService>(),
                s.Resolve<IAnalyticsService>(), s.Resolve<IServicesStore>()));
            container.RegisterCollectionItem<IServicesStarted>(s => (IServicesStarted)s.Resolve<IExperimentService>());
            // Nothing asks for the tracker by itself, and it must not miss the first impression.
            container.RegisterCollectionItem<IServicesStarted>(s => new Wake(s.Resolve<IRevenueTracker>()));
        }

        private sealed class Wake : IServicesStarted
        {
            public Wake(object service) { }
            public void OnServicesStarted() { }
        }
    }
}
