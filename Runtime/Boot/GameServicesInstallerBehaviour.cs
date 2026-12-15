using GameCore.Kernel;
using UnityEngine;

namespace GameCore.Services
{
    /// <summary>Scene installer: add it next to your AppBootstrapper and assign the settings asset.</summary>
    [AddComponentMenu("GameCore/Game Services Installer")]
    public sealed class GameServicesInstallerBehaviour : MonoModuleInstaller
    {
        [SerializeField] private GameServicesSettings _settings;

        public override void Install(ServiceContainer container) => container.Install(new GameServicesInstaller(_settings));
    }
}
