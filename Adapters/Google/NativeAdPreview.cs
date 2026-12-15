#if UNITY_EDITOR
using UnityEngine;

namespace GameCore.Services.Google
{
    /// <summary>The AdMob plugin draws nothing for native ads in the Editor. This box shows where the ad will be on a device.</summary>
    [AddComponentMenu("")]
    internal sealed class NativeAdPreview : MonoBehaviour
    {
        private AdMobNativeStyle _style;
        private AdViewLayout _layout;

        public static NativeAdPreview Create(AdMobNativeStyle style, AdViewLayout layout)
        {
            var preview = new GameObject("Native Ad (Editor preview)").AddComponent<NativeAdPreview>();
            preview.gameObject.hideFlags = HideFlags.DontSave;
            DontDestroyOnLoad(preview.gameObject);
            preview._style = style;
            preview._layout = layout;
            return preview;
        }

        private void OnGUI()
        {
            GUI.depth = -1000;
            Rect r = Area();
            float button = Mathf.Min(r.height * 0.25f, 60f);
            Box(r, _style.Background);
            Box(new Rect(r.x + 8, r.yMax - button - 8, r.width - 16, button), _style.Button);
            var label = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, wordWrap = true, fontSize = Mathf.Clamp((int)(r.height * 0.08f), 11, 28) };
            label.normal.textColor = _style.Text;
            GUI.Label(new Rect(r.x, r.y, r.width, r.height - button - 8), "Native ad\n(Editor preview)", label);
            label.normal.textColor = _style.ButtonText;
            GUI.Label(new Rect(r.x + 8, r.yMax - button - 8, r.width - 16, button), "INSTALL", label);
        }

        private Rect Area()
        {
            if (_layout.HasRect)
            {
                Rect p = _layout.PixelRect;
                return new Rect(p.x, Screen.height - p.yMax, p.width, p.height);
            }
            float w = Mathf.Min(Screen.width, Screen.height) * 0.8f, h = w * (_style.Large ? 0.8f : 0.25f);
            AdViewPosition at = _layout.Position;
            bool left = at == AdViewPosition.TopLeft || at == AdViewPosition.BottomLeft, right = at == AdViewPosition.TopRight || at == AdViewPosition.BottomRight;
            bool top = at == AdViewPosition.Top || at == AdViewPosition.TopLeft || at == AdViewPosition.TopRight;
            bool bottom = at == AdViewPosition.Bottom || at == AdViewPosition.BottomLeft || at == AdViewPosition.BottomRight;
            return new Rect(left ? 0 : right ? Screen.width - w : (Screen.width - w) / 2, top ? 0 : bottom ? Screen.height - h : (Screen.height - h) / 2, w, h);
        }

        private static void Box(Rect rect, Color color)
        {
            Color old = GUI.color;
            GUI.color = color;
            GUI.DrawTexture(rect, Texture2D.whiteTexture);
            GUI.color = old;
        }
    }
}
#endif
