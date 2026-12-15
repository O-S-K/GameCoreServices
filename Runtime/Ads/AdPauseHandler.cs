using GameCore.Kernel;
using UnityEngine;

namespace GameCore.Services
{
    /// <summary>
    /// Pauses gameplay time and audio, then puts back exactly what was there before: if the pause menu was already open
    /// when the ad started, the game is still paused when the ad closes.
    /// </summary>
    public sealed class AdPauseHandler : IAdPauseHandler
    {
        private readonly ITimeService _time;
        private int _depth;
        private bool _wasPaused;
        private bool _wasAudioPaused;
        private float _unityTimeScale;

        public AdPauseHandler(ITimeService time = null) => _time = time;

        public void Pause()
        {
            if (_depth++ > 0) return;
            _wasAudioPaused = AudioListener.pause;
            AudioListener.pause = true;
            // Physics, Animators and code that does not use ITimeService follow Time.timeScale.
            _unityTimeScale = Time.timeScale;
            Time.timeScale = 0f;
            if (_time == null) return;
            _wasPaused = _time.IsPaused;
            _time.SetPaused(true);
        }

        public void Resume()
        {
            if (_depth == 0 || --_depth > 0) return;
            AudioListener.pause = _wasAudioPaused;
            Time.timeScale = _unityTimeScale;
            _time?.SetPaused(_wasPaused);
        }
    }
}
