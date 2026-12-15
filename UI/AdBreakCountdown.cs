using UnityEngine;
using UnityEngine.UI;

namespace GameCore.Services.UI
{
    /// <summary>Shows the ad break countdown on a label. Put it on an object that stays active and assign the panel to show and hide.</summary>
    [AddComponentMenu("GameCore/Ads/Ad Break Countdown")]
    public sealed class AdBreakCountdown : MonoBehaviour
    {
        [SerializeField] private GameObject _panel;
        [SerializeField] private Text _label;
        [Tooltip("{0} is the number of seconds.")]
        [SerializeField] private string _format = "Ad in {0}";

        private IAdBreakService _breaks;

        private void Start()
        {
            if (_panel != null) _panel.SetActive(false);
            if (GameCore.Core.IsReady && GameCore.Core.TryGet(out _breaks)) _breaks.Countdown += OnCountdown;
        }

        private void OnCountdown(int seconds)
        {
            if (_panel != null) _panel.SetActive(seconds > 0);
            if (_label != null) _label.text = string.Format(_format, seconds);
        }

        private void OnDestroy()
        {
            if (_breaks != null) _breaks.Countdown -= OnCountdown;
        }
    }
}
