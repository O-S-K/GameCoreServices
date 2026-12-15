using System.Collections.Generic;
using GameCore.Kernel;
using UnityEngine;

namespace GameCore.Services
{
    public enum ProblemLevel : byte { Info, Warning, Error }

    /// <summary>Something wrong in the configuration. Errors stop a release build.</summary>
    public readonly struct ServicesProblem
    {
        public readonly ProblemLevel Level;
        public readonly string Message;

        public ServicesProblem(ProblemLevel level, string message)
        {
            Level = level;
            Message = message;
        }
    }

    /// <summary>
    /// One SDK connection, configured as an asset and listed in <see cref="GameServicesSettings.Adapters"/>. When a store or
    /// an SDK changes its rules, only its adapter changes.
    /// </summary>
    public abstract class ServicesAdapter : ScriptableObject
    {
        /// <summary>Registers the provider(s) of this SDK in the container. Do not start the SDK here: consent comes first.</summary>
        public abstract void Install(ServiceContainer container);

        /// <summary>Adds what is missing or wrong in this asset for the active platform. Shown in the Hub and before a build.</summary>
        public virtual void Validate(List<ServicesProblem> problems) { }
    }

    /// <summary>Called on the main thread when consent, remote config and analytics are done, just before the game continues.</summary>
    public interface IServicesStarted
    {
        void OnServicesStarted();
    }
}
