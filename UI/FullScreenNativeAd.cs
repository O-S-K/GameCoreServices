using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Kernel;
using UnityEngine;
using UnityEngine.UI;

namespace GameCore.Services.UI
{
    /// <summary>
    /// A native ad that fills the screen, with a close button. The ad SDK draws above Unity, so the button has its own strip
    /// at the top and never covers the ad. Nothing changes for the player until the ad has loaded; then the game is paused.
    /// </summary>
    public static class FullScreenNativeAd
    {
        private const float StripHeight = 0.09f;

        private static bool s_Open;

        /// <param name="closeAfterSeconds">The close button counts down first. Keep it short; networks limit forced waiting.</param>
        /// <returns>False when the ad was not allowed or did not load in time. Nothing was shown then.</returns>
        public static async UniTask<bool> ShowAsync(string placement, float closeAfterSeconds = 3f, float loadTimeoutSeconds = 5f, CancellationToken ct = default)
        {
            if (s_Open || !GameCore.Core.TryGet(out IAdsService ads) || ads.IsShowing || !ads.CanShow(AdFormat.Native, placement)) return false;
            s_Open = true;
            GameCore.Core.TryGet(out ITimeService time);
            var pause = new AdPauseHandler(time);
            GameObject root = Build(out RectTransform slot, out Button close, out Text label);
            var group = root.GetComponent<CanvasGroup>();
            bool paused = false;
            try
            {
                Canvas.ForceUpdateCanvases();
                if (!ads.ShowView(AdFormat.Native, placement, AdViewLayout.Over(slot))) return false;
                double giveUp = Time.realtimeSinceStartupAsDouble + loadTimeoutSeconds;
                while (!ads.IsViewVisible(AdFormat.Native))
                {
                    if (Time.realtimeSinceStartupAsDouble >= giveUp) return false;
                    await UniTask.Yield(ct);
                }
                pause.Pause();
                paused = true;
                group.alpha = 1f;
                group.blocksRaycasts = true;

                for (int left = Mathf.CeilToInt(closeAfterSeconds); left > 0; left--)
                {
                    label.text = left.ToString();
                    await UniTask.Delay(1000, DelayType.Realtime, cancellationToken: ct);
                }
                label.text = "X";
                close.interactable = true;
                await close.OnClickAsync(ct);
                return true;
            }
            finally
            {
                ads.HideView(AdFormat.Native);
                if (paused) pause.Resume();
                if (root != null) Object.Destroy(root);
                s_Open = false;
            }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset() => s_Open = false;

        private static GameObject Build(out RectTransform slot, out Button close, out Text label)
        {
            var root = new GameObject("Full-screen Native Ad", typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster), typeof(CanvasGroup));
            Object.DontDestroyOnLoad(root);
            root.GetComponent<CanvasGroup>().alpha = 0f; // until the ad has loaded
            root.GetComponent<CanvasGroup>().blocksRaycasts = false;
            var canvas = root.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 30000;

            Image background = Child<Image>(root.transform, "Background", Vector2.zero, Vector2.one);
            background.color = Color.black;
            Rect safe = Screen.safeArea;
            var min = new Vector2(safe.xMin / Screen.width, safe.yMin / Screen.height);
            var max = new Vector2(safe.xMax / Screen.width, safe.yMax / Screen.height);
            slot = Child<Image>(root.transform, "Ad", min, new Vector2(max.x, max.y - StripHeight)).rectTransform;
            slot.GetComponent<Image>().color = Color.clear;

            float width = StripHeight * Screen.height / Mathf.Max(1, Screen.width);
            Image button = Child<Image>(root.transform, "Close", new Vector2(max.x - width, max.y - StripHeight), max);
            button.color = new Color(1f, 1f, 1f, 0.15f);
            close = button.gameObject.AddComponent<Button>();
            close.interactable = false;
            label = Child<Text>(button.transform, "Label", Vector2.zero, Vector2.one);
            label.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            label.alignment = TextAnchor.MiddleCenter;
            label.color = Color.white;
            label.resizeTextForBestFit = true;
            label.resizeTextMaxSize = 60;
            label.raycastTarget = false;
            return root;
        }

        private static T Child<T>(Transform parent, string name, Vector2 anchorMin, Vector2 anchorMax) where T : Graphic
        {
            var item = new GameObject(name, typeof(RectTransform)).AddComponent<T>();
            item.transform.SetParent(parent, false);
            item.rectTransform.anchorMin = anchorMin;
            item.rectTransform.anchorMax = anchorMax;
            item.rectTransform.offsetMin = item.rectTransform.offsetMax = Vector2.zero;
            return item;
        }
    }
}
