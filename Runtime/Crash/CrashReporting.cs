using System;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Kernel;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace GameCore.Services
{
    /// <summary>Adapter for a crash SDK such as Firebase Crashlytics.</summary>
    public interface ICrashProvider
    {
        UniTask InitializeAsync(CancellationToken ct);
        void SetCollectionEnabled(bool enabled);
        void Log(string breadcrumb);
        void SetKey(string key, string value);
        void RecordException(Exception exception);
        void SetUserId(string userId);
    }

    public interface ICrashService
    {
        bool IsActive { get; }
        UniTask InitializeAsync(CancellationToken ct = default);
        void SetCollectionEnabled(bool enabled);
        /// <summary>Adds a line of context to the next report: "opened shop", "pressed revive".</summary>
        void Log(string breadcrumb);
        void SetKey(string key, string value);
        /// <summary>
        /// Reports an exception the game caught itself. Do not forward Application.logMessageReceived here: Crashlytics
        /// already reports uncaught exceptions, and they would be counted twice.
        /// </summary>
        void RecordException(Exception exception);
        void SetUserId(string userId);
    }

    /// <summary>Adds scene, memory and the game's warning/error logs as context. Does nothing without a provider.</summary>
    public sealed class CrashService : ICrashService, ILogSink, IDisposable
    {
        private readonly ICrashProvider _provider;
        private readonly ILogService _log;
        private readonly CancellationTokenSource _lifetime = new();
        private UniTaskCompletionSource _starting;
        private bool _collecting;
        private bool _wanted = true;

        public bool IsActive { get; private set; }

        public CrashService(ICrashProvider provider = null, ILogService log = null)
        {
            _provider = provider;
            _log = log;
        }

        public async UniTask InitializeAsync(CancellationToken ct = default)
        {
            if (_provider == null || IsActive) return;
            // The token stops only the waiting: on a slow device the SDK still starts a little later.
            UniTaskCompletionSource done = _starting;
            if (done == null)
            {
                _starting = done = new UniTaskCompletionSource();
                StartAsync(done).Forget();
            }
            await done.Task.AttachExternalCancellation(ct);
        }

        private async UniTaskVoid StartAsync(UniTaskCompletionSource done)
        {
            try
            {
                await _provider.InitializeAsync(_lifetime.Token);
                await UniTask.SwitchToMainThread();
                if (!_lifetime.IsCancellationRequested) Activate();
                done.TrySetResult();
            }
            catch (Exception ex)
            {
                await UniTask.SwitchToMainThread();
                _starting = null; // may be tried again
                if (!_lifetime.IsCancellationRequested) ServicesMonitor.Record(MonitorKind.Crash, "Crash reports did not start", ex.Message, true);
                done.TrySetException(ex);
            }
        }

        private void Activate()
        {
            IsActive = true;
            SetCollectionEnabled(_wanted);
            ServicesMonitor.Record(MonitorKind.Crash, "Crash reports started", _wanted ? "on" : "off");
            SetKey("device_ram_mb", SystemInfo.systemMemorySize.ToString());
            SetKey("scene", SceneManager.GetActiveScene().name);
            SceneManager.activeSceneChanged += OnSceneChanged;
            Application.lowMemory += OnLowMemory;
            _log?.AddSink(this);
        }

        public void SetCollectionEnabled(bool enabled)
        {
            _wanted = _collecting = enabled;
            if (IsActive) Guard(() => _provider.SetCollectionEnabled(enabled));
        }

        public void Log(string breadcrumb) { if (IsActive && _collecting) Guard(() => _provider.Log(breadcrumb)); }
        public void SetKey(string key, string value) { if (IsActive && _collecting) Guard(() => _provider.SetKey(key, value ?? "")); }
        public void RecordException(Exception exception)
        {
            if (exception == null) return;
            bool sent = IsActive && _collecting;
            ServicesMonitor.Record(MonitorKind.Crash, sent ? "Error reported" : "Error not reported: crash reports are off", exception.Message, !sent);
            if (sent) Guard(() => _provider.RecordException(exception));
        }
        public void SetUserId(string userId) { if (IsActive && _collecting) Guard(() => _provider.SetUserId(userId ?? "")); }

        void ILogSink.Write(LogLevel level, string category, string message)
        {
            if (level >= LogLevel.Warning) Log($"{level} [{category}] {message}");
        }

        public void Dispose()
        {
            _lifetime.Cancel();
            if (!IsActive) return;
            IsActive = false;
            SceneManager.activeSceneChanged -= OnSceneChanged;
            Application.lowMemory -= OnLowMemory;
            _log?.RemoveSink(this);
        }

        private void OnSceneChanged(Scene from, Scene to) => SetKey("scene", to.name);
        private void OnLowMemory() => Log("Low memory warning");

        // Never log here: this service is a log sink, so logging a failure would call itself again.
        private static void Guard(Action call)
        {
            try { call(); }
            catch (Exception ex) { ServicesMonitor.Record(MonitorKind.Crash, "Crash SDK call failed", ex.Message, true); }
        }
    }
}
