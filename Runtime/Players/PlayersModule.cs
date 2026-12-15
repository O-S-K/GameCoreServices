using GameCore.Abstractions;
using GameCore.Kernel;
using UnityEngine;

namespace GameCore.Services
{
    internal static class PlayersModule
    {
        public static void Install(ServiceContainer container)
        {
            container.RegisterSingleton<IAttributionService>(s => new AttributionService(GameServicesInstaller.Optional<IAttributionSource>(s),
                s.Resolve<IServicesStore>(), s.Resolve<IAnalyticsService>()));
            container.RegisterSingleton<IPlayerStats>(s =>
            {
                IPerformanceService performance = GameServicesInstaller.Optional<IPerformanceService>(s);
                string tier = performance != null ? performance.DetectedTier.ToString().ToLowerInvariant() : PlayerStats.TierFromMemory(SystemInfo.systemMemorySize);
                return new PlayerStats(s.Resolve<IServicesStore>(), s.Resolve<ILiveOpsTime>(), tier, s.Resolve<IAnalyticsService>(), s.Resolve<ISessionService>(),
                    s.Resolve<IAdsService>(), s.Resolve<IIapService>());
            });
            container.RegisterCollectionItem<IServicesStarted>(s => (IServicesStarted)s.Resolve<IAttributionService>());
            container.RegisterCollectionItem<IServicesStarted>(s => (IServicesStarted)s.Resolve<IPlayerStats>());
        }
    }
}
