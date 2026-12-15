using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using Firebase;
using Firebase.RemoteConfig;
using GameCore.Kernel;
using UnityEngine;

namespace GameCore.Services.FirebaseSdk
{
    [GameCoreSettings("Packages/Services", Order = 76, Title = "Firebase Remote Config")]
    [CreateAssetMenu(menuName = "GameCore/Services/Firebase Remote Config", fileName = "FirebaseRemoteConfigAdapter")]
    public sealed class FirebaseRemoteConfigAdapter : ServicesAdapter
    {
        [Tooltip("Firebase answers from its own cache until this much time has passed. It limits devices that ask too often. Development builds always ask the server.")]
        [Min(0)] public float CacheHours = 1f;

        public override void Install(ServiceContainer container) =>
            container.RegisterSingleton<IRemoteConfigProvider>(_ => new FirebaseRemoteConfigProvider(this));
    }

    internal sealed class FirebaseRemoteConfigProvider : IRemoteConfigProvider
    {
        private readonly FirebaseRemoteConfigAdapter _settings;

        public FirebaseRemoteConfigProvider(FirebaseRemoteConfigAdapter settings) => _settings = settings;

        public async UniTask<IReadOnlyDictionary<string, string>> FetchAsync(CancellationToken ct)
        {
            DependencyStatus status = await FirebaseApp.CheckAndFixDependenciesAsync().AsUniTask().AttachExternalCancellation(ct);
            if (status != DependencyStatus.Available) throw new InvalidOperationException($"Firebase: {status}");

            FirebaseRemoteConfig config = FirebaseRemoteConfig.DefaultInstance;
            TimeSpan cache = SimulatedServices.Allowed ? TimeSpan.Zero : TimeSpan.FromHours(_settings.CacheHours);
            await config.FetchAsync(cache).AsUniTask().AttachExternalCancellation(ct);
            await config.ActivateAsync().AsUniTask().AttachExternalCancellation(ct);

            var values = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, ConfigValue> item in config.AllValues) values[item.Key] = item.Value.StringValue;
            return values;
        }
    }
}
