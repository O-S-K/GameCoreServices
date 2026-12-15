using System;
using System.Threading;
using Cysharp.Threading.Tasks;
using Firebase.Crashlytics;
using GameCore.Kernel;
using UnityEngine;

namespace GameCore.Services.FirebaseSdk
{
    [GameCoreSettings("Packages/Services", Order = 75, Title = "Firebase Crashlytics")]
    [CreateAssetMenu(menuName = "GameCore/Services/Firebase Crashlytics", fileName = "FirebaseCrashlyticsAdapter")]
    public sealed class FirebaseCrashlyticsAdapter : ServicesAdapter
    {
        [Tooltip("Count uncaught C# exceptions as crashes. Off: they are reported as non-fatal, because the game usually keeps running.")]
        public bool UncaughtExceptionsAreCrashes;

        public override void Install(ServiceContainer container) =>
            container.RegisterSingleton<ICrashProvider>(_ => new CrashlyticsProvider(this));
    }

    internal sealed class CrashlyticsProvider : ICrashProvider
    {
        private readonly FirebaseCrashlyticsAdapter _settings;

        public CrashlyticsProvider(FirebaseCrashlyticsAdapter settings) => _settings = settings;

        public async UniTask InitializeAsync(CancellationToken ct)
        {
            await FirebaseStart.EnsureAsync(ct);
            Crashlytics.ReportUncaughtExceptionsAsFatal = _settings.UncaughtExceptionsAreCrashes;
        }

        public void SetCollectionEnabled(bool enabled) => Crashlytics.IsCrashlyticsCollectionEnabled = enabled;
        public void Log(string breadcrumb) => Crashlytics.Log(breadcrumb);
        public void SetKey(string key, string value) => Crashlytics.SetCustomKey(key, value);
        public void RecordException(Exception exception) => Crashlytics.LogException(exception);
        public void SetUserId(string userId) => Crashlytics.SetUserId(userId);
    }
}
