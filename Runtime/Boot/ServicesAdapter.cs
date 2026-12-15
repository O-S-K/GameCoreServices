using GameCore.Kernel;
using UnityEngine;

namespace GameCore.Services
{
    /// <summary>
    /// One SDK connection, configured as an asset and listed in <see cref="GameServicesSettings.Adapters"/>. When a store or
    /// an SDK changes its rules, only its adapter changes.
    /// </summary>
    public abstract class ServicesAdapter : ScriptableObject
    {
        /// <summary>Registers the provider(s) of this SDK in the container. Do not start the SDK here: consent comes first.</summary>
        public abstract void Install(ServiceContainer container);
    }
}
