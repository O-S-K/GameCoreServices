using System.Collections.Generic;
using UnityEngine;

namespace GameCore.Services
{
    [GameCoreSettings("Packages/Services", Order = 70, Title = "Game Services",
        DefaultAssetPath = "Assets/_Game/Configs/GameServicesSettings.asset",
        Description = "Ads, purchases, remote config defaults and startup limits.")]
    [CreateAssetMenu(menuName = "GameCore/Services/Game Services Settings", fileName = "GameServicesSettings")]
    public sealed class GameServicesSettings : ScriptableObject
    {
        [Header("Startup")]
        [Tooltip("Longest wait for the silent consent update. The form itself waits for the player.")]
        [Min(0)] public float ConsentTimeoutSeconds = 5f;
        [Tooltip("Longest wait on the loading screen. Late values are used at the next launch.")]
        [Min(0)] public float RemoteConfigTimeoutSeconds = 3f;
        [Min(0)] public float AnalyticsTimeoutSeconds = 5f;
        [Tooltip("Off: crash reports start only when analytics is allowed.")]
        public bool CrashReportsWithoutConsent;

        [Tooltip("The SDKs this game uses. Create them with Create > GameCore > Services.")]
        public List<ServicesAdapter> Adapters = new();

        public AnalyticsConfig Analytics = new();
        public AdsConfig Ads = new();
        public RevenueConfig Revenue = new();
        public List<IapProduct> Products = new();
        public OffersConfig Offers = new();
        public LiveOpsConfig LiveOps = new();
        [Tooltip("Used when the game is offline and nothing was fetched before.")]
        public List<RemoteConfigEntry> RemoteConfigDefaults = new();

        [Tooltip("Editor and development builds simulate every SDK that is not installed. Release builds never do.")]
        public bool SimulateMissingServices = true;
    }
}
