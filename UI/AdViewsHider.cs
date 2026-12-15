using System;
using UnityEngine;

namespace GameCore.Services.UI
{
    /// <summary>Put it on a popup: banners, rectangles and native ads disappear while the popup is open and come back after it.</summary>
    [AddComponentMenu("GameCore/Ads/Hide Ads While Open")]
    public sealed class AdViewsHider : MonoBehaviour
    {
        private IDisposable _hidden;

        private void OnEnable()
        {
            if (GameCore.Core.IsReady && GameCore.Core.TryGet(out IAdsService ads)) _hidden = ads.HideViewsWhile();
        }

        private void OnDisable()
        {
            _hidden?.Dispose();
            _hidden = null;
        }
    }
}
