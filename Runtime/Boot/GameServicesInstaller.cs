using System;
using System.Collections.Generic;
using GameCore.Abstractions;
using GameCore.Kernel;
using UnityEngine;

namespace GameCore.Services
{
    /// <summary>
    /// Registers every service. Register SDK adapters in the same container (IAdsProvider, IIapProvider, IConsentProvider,
    /// IRemoteConfigProvider, ICrashProvider, and IAnalyticsProvider with RegisterCollectionItem), before or after this installer.
    /// </summary>
    public sealed class GameServicesInstaller : IModuleInstaller
    {
        private readonly GameServicesSettings _settings;

        public GameServicesInstaller(GameServicesSettings settings = null) => _settings = settings;

        public void Install(ServiceContainer container)
        {
            GameServicesSettings settings = _settings != null ? _settings : ScriptableObject.CreateInstance<GameServicesSettings>();
            bool simulate = settings.SimulateMissingServices && SimulatedServices.Allowed;

            container.RegisterInstance(settings);
            for (int i = 0; i < settings.Adapters.Count; i++)
            {
                if (settings.Adapters[i] != null) settings.Adapters[i].Install(container);
                else Debug.LogError($"[GameCore.Services] Adapter {i} in '{settings.name}' is missing. Its SDK is probably not installed, so that service is off.");
            }
            RegisterDefault<IServicesClock>(container, _ => new UnityServicesClock());
            // Follows the server time when the game synchronizes the framework's clock.
            RegisterDefault<IUtcNow>(container, s => new FrameworkUtcNow(Optional<ITimeService>(s)));
            RegisterDefault<IServicesStore>(container, s =>
            {
                if (s.TryResolve<IStorageService>(out var storage)) return new StorageServicesStore(storage);
                return new PlayerPrefsServicesStore();
            });

            container.RegisterSingleton<IConsentService>(s =>
            {
                IConsentProvider provider = Optional<IConsentProvider>(s);
                if (provider == null && simulate) provider = new SimulatedConsentProvider();
                return new ConsentService(provider ?? new NoConsentProvider(), s.Resolve<IServicesClock>(),
                    Optional<ITrackingPermissionProvider>(s), Optional<ILogService>(s), settings.ConsentTimeoutSeconds);
            });

            container.RegisterSingleton<IRemoteConfigService>(s => new RemoteConfigService(
                Optional<IRemoteConfigProvider>(s), settings.RemoteConfigDefaults, s.Resolve<IServicesStore>(), s.Resolve<IServicesClock>(),
                Optional<ILogService>(s)));

            container.RegisterSingleton<IAnalyticsService>(s =>
            {
                var providers = s.ResolveAll<IAnalyticsProvider>();
                if (providers.Count == 0 && simulate) providers = new IAnalyticsProvider[] { new LogAnalyticsProvider(Optional<ILogService>(s)) };
                return new AnalyticsService(providers, Optional<ILogService>(s), settings.Analytics.Routes);
            });

            container.RegisterSingleton<ICrashService>(s => new CrashService(Optional<ICrashProvider>(s), Optional<ILogService>(s)));

            container.RegisterSingleton<IAdsService>(s => new AdsService(
                Optional<IAdsProvider>(s) ?? (simulate ? new SimulatedAdsProvider() : null), settings.Ads, s.Resolve<IServicesClock>(),
                Optional<IAdPauseHandler>(s) ?? new AdPauseHandler(Optional<ITimeService>(s)),
                s.Resolve<IRemoteConfigService>(), s.Resolve<IAnalyticsService>(), Optional<ILogService>(s), SystemInfo.systemMemorySize));

            container.RegisterSingleton<IIapService>(s => new IapService(
                Optional<IIapProvider>(s) ?? (simulate ? new SimulatedIapProvider() : null), settings.Products, s.Resolve<IServicesStore>(),
                s.Resolve<IServicesClock>(), Optional<IReceiptValidator>(s), s.Resolve<IAnalyticsService>(), Optional<ILogService>(s), s.Resolve<IUtcNow>()));

            container.RegisterSingleton<AppOpenOnResume>(s => new AppOpenOnResume(s.Resolve<IAdsService>(), s.Resolve<IIapService>(),
                s.Resolve<IConsentService>(), s.Resolve<IRemoteConfigService>(), settings.Ads, s.Resolve<IServicesClock>(), Optional<AppBootstrapper>(s)));

            RevenueModule.Install(container, settings);
            OffersModule.Install(container, settings);
            LiveOpsModule.Install(container, settings);
            PlayersModule.Install(container);

            container.RegisterSingleton<GameServicesBoot>(s => new GameServicesBoot(settings, s.Resolve<IConsentService>(),
                s.Resolve<IRemoteConfigService>(), s.Resolve<IAnalyticsService>(), s.Resolve<ICrashService>(), s.Resolve<IAdsService>(),
                s.Resolve<IIapService>(), Optional<ILogService>(s), s.ResolveAll<IServicesStarted>()));
        }

        /// <summary>Keeps what the game registered first. (The container's replaceExisting: false adds a second one, and the last one wins.)</summary>
        internal static void RegisterDefault<T>(ServiceContainer container, Func<IServiceScope, T> factory) where T : class
        {
            IReadOnlyList<Type> registered = container.GetRegisteredContracts();
            for (int i = 0; i < registered.Count; i++)
                if (registered[i] == typeof(T)) return;
            container.RegisterSingleton(factory);
        }

        internal static T Optional<T>(IServiceScope scope) where T : class => scope.TryResolve<T>(out var service) ? service : null;
    }
}
