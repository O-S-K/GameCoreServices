using Cysharp.Threading.Tasks;
using UnityEngine;

namespace GameCore.Services.UI
{
    /// <summary>
    /// Keeps a native ad or rectangle over this UI element while it is enabled. Put it on an empty image in a result or shop
    /// screen; the space stays empty when there is no ad.
    /// </summary>
    [RequireComponent(typeof(RectTransform))]
    [AddComponentMenu("GameCore/Ads/Ad Slot")]
    public sealed class AdSlot : MonoBehaviour
    {
        [SerializeField] private AdFormat _format = AdFormat.Native;
        [SerializeField] private string _placement = "result_screen";

        private IAdsService _ads;
        private bool _shown;

        private void OnEnable() => ShowWhenReadyAsync().Forget();

        private async UniTaskVoid ShowWhenReadyAsync()
        {
            var ct = this.GetCancellationTokenOnDestroy();
            await UniTask.DelayFrame(2, cancellationToken: ct); // layout groups place the element first
            while (isActiveAndEnabled && !_shown)
            {
                if (_ads == null && GameCore.Core.IsReady) GameCore.Core.TryGet(out _ads);
                if (_ads != null)
                {
                    AdBlockReason reason = _ads.GetBlockReason(_format, _placement);
                    if (reason == AdBlockReason.None)
                        _shown = _ads.ShowView(_format, _placement, AdViewLayout.Over((RectTransform)transform));
                    else if (reason != AdBlockReason.NotInitialized) return;
                }
                if (!_shown) await UniTask.Delay(500, DelayType.Realtime, cancellationToken: ct);
            }
        }

        private void OnDisable()
        {
            if (_shown) _ads.HideView(_format);
            _shown = false;
        }
    }
}
