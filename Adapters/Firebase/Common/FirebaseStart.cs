using System;
using System.Threading;
using Cysharp.Threading.Tasks;
using Firebase;
using UnityEngine;

namespace GameCore.Services.FirebaseSdk
{
    /// <summary>
    /// The dependency check shared by all Firebase adapters. On Android, Firebase throws when anything else is called while the
    /// check runs, including a second check, and the adapters start at the same time.
    /// </summary>
    public static class FirebaseStart
    {
        private static UniTaskCompletionSource s_check;

        /// <summary>Returns on the main thread once Firebase may be used; throws when it cannot run on this device.</summary>
        /// <param name="ct">Stops only the waiting; the check goes on for the other adapters.</param>
        public static async UniTask EnsureAsync(CancellationToken ct)
        {
            await UniTask.SwitchToMainThread(ct);
            UniTaskCompletionSource check = s_check;
            if (check == null)
            {
                s_check = check = new UniTaskCompletionSource();
                CheckAsync(check).Forget();
            }
            await check.Task.AttachExternalCancellation(ct);
            await UniTask.SwitchToMainThread();
        }

        private static async UniTaskVoid CheckAsync(UniTaskCompletionSource check)
        {
            try
            {
                DependencyStatus status = await FirebaseApp.CheckAndFixDependenciesAsync().AsUniTask();
                await UniTask.SwitchToMainThread();
                if (status != DependencyStatus.Available) throw new InvalidOperationException($"Firebase: {status}");
                check.TrySetResult();
            }
            catch (Exception ex)
            {
                await UniTask.SwitchToMainThread();
                if (s_check == check) s_check = null; // the next call tries again
                check.TrySetException(ex);
            }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset() => s_check = null;
    }
}
