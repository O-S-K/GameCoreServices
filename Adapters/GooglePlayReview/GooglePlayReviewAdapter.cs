using System;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Kernel;
using Google.Play.Common;
using Google.Play.Review;
using UnityEngine;

namespace GameCore.Services.GooglePlayReview
{
    /// <summary>The rating dialog of Google Play. iOS needs no adapter: it is built into the package.</summary>
    [GameCoreSettings("Packages/Services", Order = 81, Title = "Google Play Review")]
    [CreateAssetMenu(menuName = "GameCore/Services/Google Play Review", fileName = "GooglePlayReviewAdapter")]
    public sealed class GooglePlayReviewAdapter : ServicesAdapter
    {
        public override void Install(ServiceContainer container)
        {
#if UNITY_ANDROID
            container.RegisterSingleton<IReviewProvider>(_ => new GooglePlayReviewProvider());
#endif
        }
    }

    internal sealed class GooglePlayReviewProvider : IReviewProvider
    {
        private ReviewManager _manager;

        public async UniTask RequestAsync(CancellationToken ct)
        {
            _manager ??= new ReviewManager();
            // The answer is only valid for a short time, so it is requested right before the dialog and never kept.
            PlayReviewInfo info = await WaitAsync(_manager.RequestReviewFlow(), ct);
            await WaitAsync(_manager.LaunchReviewFlow(info), ct);
        }

        private static async UniTask<T> WaitAsync<T>(PlayAsyncOperation<T, ReviewErrorCode> operation, CancellationToken ct)
        {
            while (!operation.IsDone) await UniTask.Yield(ct);
            if (operation.Error != ReviewErrorCode.NoError) throw new InvalidOperationException($"Google Play: {operation.Error}");
            return operation.GetResult();
        }
    }
}
