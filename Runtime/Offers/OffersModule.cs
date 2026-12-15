using GameCore.Kernel;

namespace GameCore.Services
{
    internal static class OffersModule
    {
        public static void Install(ServiceContainer container, GameServicesSettings settings)
        {
            container.RegisterSingleton<IOfferService>(s =>
            {
                var offers = new OfferService(settings.Offers, s.Resolve<IIapService>(), s.Resolve<IServicesStore>(), s.Resolve<IServicesClock>(),
                    s.Resolve<IUtcNow>(), s.Resolve<IRemoteConfigService>(), s.Resolve<IAnalyticsService>(), GameServicesInstaller.Optional<ILogService>(s));
                // The game sets the level once, on IAdsService.
                IAdsService ads = s.Resolve<IAdsService>();
                offers.PlayerLevel = ads.PlayerLevel;
                ads.PlayerLevelChanged += () => offers.PlayerLevel = ads.PlayerLevel;
                return offers;
            });
            container.RegisterCollectionItem<IServicesStarted>(s => (OfferService)s.Resolve<IOfferService>());
        }
    }
}
