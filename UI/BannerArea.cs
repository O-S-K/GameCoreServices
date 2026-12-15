using UnityEngine;
using UnityEngine.UI;

namespace GameCore.Services.UI
{
    /// <summary>
    /// Keeps the game's UI clear of the banner. Give it a panel at the edge with the banner: it becomes as high as the banner
    /// plus the safe area, and zero when there is none. An Image on the same object serves as the banner's background.
    /// </summary>
    [RequireComponent(typeof(RectTransform))]
    [AddComponentMenu("GameCore/Ads/Banner Area")]
    public sealed class BannerArea : MonoBehaviour
    {
        [Tooltip("On for a banner at the top, off for the bottom.")]
        [SerializeField] private bool _top;
        [Tooltip("Optional: the full-screen panel with the game's UI. Its edge moves away from the banner.")]
        [SerializeField] private RectTransform _content;

        private RectTransform _rect;
        private LayoutElement _layout;
        private Canvas _canvas;
        private IAdsService _ads;
        private float _contentOffset;
        private float _height = -1f;

        private void Awake()
        {
            _rect = (RectTransform)transform;
            _layout = GetComponent<LayoutElement>();
            _canvas = GetComponentInParent<Canvas>();
            if (_content != null) _contentOffset = _top ? _content.offsetMax.y : _content.offsetMin.y;
        }

        private void OnDisable() => Apply(0f);

        // The height changes when the ad loads, the screen turns or a popup hides the ads.
        private void LateUpdate()
        {
            if (_ads == null && (!GameCore.Core.IsReady || !GameCore.Core.TryGet(out _ads))) return;
            float pixels = _ads.GetViewHeight(AdFormat.Banner);
            if (pixels > 0f) pixels += _top ? Screen.height - Screen.safeArea.yMax : Screen.safeArea.yMin;
            Apply(pixels / Mathf.Max(0.01f, _canvas != null ? _canvas.scaleFactor : 1f));
        }

        private void Apply(float height)
        {
            if (_rect == null || Mathf.Approximately(height, _height)) return;
            _height = height;
            if (_layout != null) _layout.preferredHeight = _layout.minHeight = height;
            _rect.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, height);
            if (_content == null) return;
            if (_top) _content.offsetMax = new Vector2(_content.offsetMax.x, _contentOffset - height);
            else _content.offsetMin = new Vector2(_content.offsetMin.x, _contentOffset + height);
        }
    }
}
