using System;
using System.Threading;
using Cysharp.Threading.Tasks;
using UnityEngine;

namespace GameCore.Services
{
    /// <summary>Real time for cooldowns and retry delays. Replaced by a fake in tests.</summary>
    public interface IServicesClock
    {
        /// <summary>Monotonic seconds, not affected by pause or time scale.</summary>
        double Now { get; }
        UniTask Delay(float seconds, CancellationToken ct);
    }

    public sealed class UnityServicesClock : IServicesClock
    {
        public double Now => Time.realtimeSinceStartupAsDouble;

        public UniTask Delay(float seconds, CancellationToken ct) =>
            UniTask.Delay(TimeSpan.FromSeconds(Mathf.Max(0f, seconds)), DelayType.Realtime, cancellationToken: ct);
    }

    /// <summary>SDK callbacks often arrive on a background thread; Unity APIs and game code need the main thread.</summary>
    public static class ServicesMainThread
    {
        /// <summary>Runs now when already on the main thread, otherwise on the next player loop update.</summary>
        public static void Post(Action action)
        {
            if (action == null) return;
            if (PlayerLoopHelper.IsMainThread) action();
            else UniTask.Post(action);
        }
    }

    public static class Backoff
    {
        /// <summary>initial, x2, x4 ... capped at max. Attempt is 0-based.</summary>
        public static float Seconds(int attempt, float initial, float max)
        {
            if (initial <= 0f) initial = 1f;
            if (max < initial) max = initial;
            float value = initial * Mathf.Pow(2f, Mathf.Clamp(attempt, 0, 30));
            return Mathf.Min(value, max);
        }
    }
}
