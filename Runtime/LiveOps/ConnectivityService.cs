using System;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Kernel;
using UnityEngine;
using UnityEngine.Networking;

namespace GameCore.Services
{
    /// <summary>One real request to the internet. A device can be on Wi-Fi without any connection behind it.</summary>
    public interface IConnectivityProbe
    {
        UniTask<bool> ProbeAsync(CancellationToken ct);
    }

    public interface IConnectivityService
    {
        /// <summary>The last known state. Use it for UI; always handle errors of the request itself too.</summary>
        bool IsOnline { get; }
        event Action<bool> Changed;
        /// <summary>For a "Try again" button: asks now and updates <see cref="IsOnline"/> at once.</summary>
        UniTask<bool> CheckNowAsync(CancellationToken ct = default);
    }

    internal sealed class ConnectivityService : IConnectivityService, IServicesStarted, IDisposable
    {
        private readonly ConnectivityConfig _config;
        private readonly Func<bool> _hasNetwork;
        private readonly IConnectivityProbe _probe;
        private readonly IServicesClock _clock;
        private readonly ILogService _log;
        private readonly CancellationTokenSource _lifetime = new();

        private bool _hadNetwork;
        private bool _started;
        private bool _probing;
        private double _nextProbe = double.NegativeInfinity;
        private double _offlineSince = double.NaN;

        public bool IsOnline { get; private set; }
        public event Action<bool> Changed;

        public ConnectivityService(ConnectivityConfig config, Func<bool> hasNetwork, IConnectivityProbe probe, IServicesClock clock, ILogService log = null)
        {
            _config = config;
            _hasNetwork = hasNetwork;
            _probe = probe;
            _clock = clock;
            _log = log;
            IsOnline = hasNetwork();
        }

        public void OnServicesStarted()
        {
            if (_started || !_config.Enabled) return;
            _started = true;
            WatchAsync().Forget();
        }

        public async UniTask<bool> CheckNowAsync(CancellationToken ct = default)
        {
            bool online = _hasNetwork() && await ProbeAsync(ct);
            ct.ThrowIfCancellationRequested();
            Set(online);
            return online;
        }

        private async UniTaskVoid WatchAsync()
        {
            CancellationToken ct = _lifetime.Token;
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    await _clock.Delay(Mathf.Max(0.5f, _config.CheckSeconds), ct);
                    await UniTask.SwitchToMainThread();
                    await CheckAsync(ct);
                }
            }
            catch (OperationCanceledException) { }
        }

        private async UniTask CheckAsync(CancellationToken ct)
        {
            bool network = _hasNetwork();
            bool networkIsNew = network && !_hadNetwork;
            _hadNetwork = network;
            if (!network)
            {
                SeemsOffline();
                return;
            }

            bool suspicious = !IsOnline || !double.IsNaN(_offlineSince);
            bool due = suspicious ? _clock.Now >= _nextProbe : _config.ProbeWhileOnlineSeconds > 0f && _clock.Now >= _nextProbe;
            if (!networkIsNew && !due) return;

            if (await ProbeAsync(ct)) Set(true);
            else SeemsOffline();
            // Right after the first failure ask again soon, to tell a short gap from a lost connection.
            bool undecided = IsOnline && !double.IsNaN(_offlineSince);
            _nextProbe = undecided ? _clock.Now : _clock.Now + (IsOnline ? _config.ProbeWhileOnlineSeconds : _config.ProbeWhileOfflineSeconds);
        }

        private async UniTask<bool> ProbeAsync(CancellationToken ct)
        {
            if (_probe == null) return true;
            if (_probing) return IsOnline;
            _probing = true;
            bool ok = false;
            try { ok = await _probe.ProbeAsync(ct); }
            catch (Exception ex) when (!ct.IsCancellationRequested) { _log?.Trace($"Connection check failed: {ex.Message}", "Services"); }
            finally { _probing = false; }
            await UniTask.SwitchToMainThread();
            return ok;
        }

        private void SeemsOffline()
        {
            if (!IsOnline) return;
            if (double.IsNaN(_offlineSince)) _offlineSince = _clock.Now;
            if (_clock.Now - _offlineSince >= _config.OfflineAfterSeconds) Set(false);
        }

        private void Set(bool online)
        {
            _offlineSince = double.NaN;
            if (IsOnline == online) return;
            IsOnline = online;
            ServicesMonitor.Record(MonitorKind.LiveOps, online ? "Online" : "Offline", null, !online);
            try { Changed?.Invoke(online); }
            catch (Exception ex) { _log?.Error($"Connectivity listener failed: {ex}", "Services"); }
        }

        public void Dispose() => _lifetime.Cancel();
    }

    internal sealed class WebConnectivityProbe : IConnectivityProbe
    {
        private readonly ConnectivityConfig _config;

        public WebConnectivityProbe(ConnectivityConfig config) => _config = config;

        public async UniTask<bool> ProbeAsync(CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(_config.ProbeUrl)) return true;
            using UnityWebRequest request = UnityWebRequest.Head(_config.ProbeUrl.Trim());
            request.timeout = Mathf.Max(1, Mathf.CeilToInt(_config.ProbeTimeoutSeconds));
            request.SendWebRequest();
            while (!request.isDone)
            {
                if (ct.IsCancellationRequested) request.Abort();
                ct.ThrowIfCancellationRequested();
                await UniTask.Yield();
            }
            return request.result == UnityWebRequest.Result.Success;
        }
    }
}
