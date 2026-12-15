using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Kernel;
using UnityEngine;

namespace GameCore.Services.AppleTracking
{
    public enum TrackingStatus { NotAsked = 0, Restricted = 1, Denied = 2, Allowed = 3 }

    /// <summary>
    /// The iOS App Tracking Transparency prompt. It is shown once, after the consent form. Does nothing on other platforms.
    /// The build adds the message to Info.plist and links the system framework.
    /// </summary>
    [GameCoreSettings("Packages/Services", Order = 78, Title = "iOS Tracking Prompt")]
    [CreateAssetMenu(menuName = "GameCore/Services/iOS Tracking Prompt", fileName = "AppleTrackingAdapter")]
    public sealed class AppleTrackingAdapter : ServicesAdapter
    {
        [Tooltip("Why the game asks. Apple shows it inside the prompt and rejects vague texts.")]
        [TextArea] public string Message = "This lets us show ads that are more relevant to you and keep the game free.";

        public static TrackingStatus Status => (TrackingStatus)Native.Status();

        public override void Install(ServiceContainer container) =>
            container.RegisterSingleton<ITrackingPermissionProvider>(_ => new AppleTrackingProvider());

        public override void Validate(List<ServicesProblem> problems)
        {
            if (string.IsNullOrWhiteSpace(Message)) problems.Add(new ServicesProblem(ProblemLevel.Error, "the message is empty. iOS stops the app when it asks without one."));
        }
    }

    internal sealed class AppleTrackingProvider : ITrackingPermissionProvider
    {
        // The system shows nothing when the app is not in front or tracking is switched off for the device.
        private const float MaxWaitSeconds = 60f;

        public async UniTask RequestAsync(CancellationToken ct)
        {
            if (AppleTrackingAdapter.Status != TrackingStatus.NotAsked) return;
            double end = Time.realtimeSinceStartupAsDouble + MaxWaitSeconds;
            while (!Application.isFocused && Time.realtimeSinceStartupAsDouble < end) await UniTask.Yield(ct);
            await UniTask.Delay(300, DelayType.Realtime, cancellationToken: ct); // let the consent form finish closing
            Native.Request();
            while (AppleTrackingAdapter.Status == TrackingStatus.NotAsked && Time.realtimeSinceStartupAsDouble < end) await UniTask.Yield(ct);
        }
    }

    internal static class Native
    {
#if UNITY_IOS && !UNITY_EDITOR
        [DllImport("__Internal")] private static extern int GameCoreTracking_Status();
        [DllImport("__Internal")] private static extern void GameCoreTracking_Request();
        public static int Status() => GameCoreTracking_Status();
        public static void Request() => GameCoreTracking_Request();
#else
        public static int Status() => (int)TrackingStatus.Allowed;
        public static void Request() { }
#endif
    }
}
