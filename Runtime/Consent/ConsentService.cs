using System;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Kernel;

namespace GameCore.Services
{
    public sealed class ConsentService : IConsentService
    {
        private readonly IConsentProvider _provider;
        private readonly ITrackingPermissionProvider _tracking;
        private readonly IServicesClock _clock;
        private readonly ILogService _log;
        private readonly float _updateTimeoutSeconds;

        public ConsentState State { get; private set; } = ConsentState.Denied;
        public event Action<ConsentState> Changed;
        public bool IsFormOpen { get; private set; }

        /// <param name="updateTimeoutSeconds">Limits only the silent update. The form waits for the player as long as needed.</param>
        public ConsentService(IConsentProvider provider, IServicesClock clock, ITrackingPermissionProvider tracking = null,
            ILogService log = null, float updateTimeoutSeconds = 5f)
        {
            _provider = provider ?? throw new ArgumentNullException(nameof(provider));
            _clock = clock ?? throw new ArgumentNullException(nameof(clock));
            _tracking = tracking;
            _log = log;
            _updateTimeoutSeconds = updateTimeoutSeconds;
        }

        public async UniTask<ConsentState> GatherAsync(CancellationToken ct = default)
        {
            ConsentState state = await UpdateWithTimeoutAsync(ct);
            if (state.Status == ConsentStatus.Required)
                state = await WithFormAsync(_provider.ShowFormAsync, state, "form", ct);

            if (_tracking != null)
            {
                IsFormOpen = true;
                try { await _tracking.RequestAsync(ct); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex) { _log?.Warn($"Tracking prompt failed: {ex.Message}", "Services"); }
                finally { IsFormOpen = false; }
                await UniTask.SwitchToMainThread();
            }

            Set(state);
            return state;
        }

        public async UniTask<ConsentState> ShowPrivacyOptionsAsync(CancellationToken ct = default)
        {
            Set(await WithFormAsync(_provider.ShowPrivacyOptionsAsync, State, "privacy options", ct));
            return State;
        }

        private async UniTask<ConsentState> WithFormAsync(Func<CancellationToken, UniTask<ConsentState>> show, ConsentState fallback, string what, CancellationToken ct)
        {
            IsFormOpen = true;
            try { return await GuardAsync(show, fallback, what, ct); }
            finally { IsFormOpen = false; }
        }

        private async UniTask<ConsentState> UpdateWithTimeoutAsync(CancellationToken ct)
        {
            if (_updateTimeoutSeconds <= 0f)
                return await GuardAsync(_provider.UpdateAsync, SavedState(), "update", ct);

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var (updateWon, state) = await UniTask.WhenAny(
                GuardAsync(_provider.UpdateAsync, SavedState(), "update", cts.Token),
                _clock.Delay(_updateTimeoutSeconds, cts.Token).SuppressCancellationThrow().AsUniTask());
            cts.Cancel();
            ct.ThrowIfCancellationRequested();
            if (updateWon) return state;

            _log?.Warn($"Consent update took longer than {_updateTimeoutSeconds:0.#}s; using the answer saved earlier, if any.", "Services");
            return SavedState();
        }

        private ConsentState SavedState()
        {
            try { return _provider.GetSavedState(); }
            catch (Exception ex)
            {
                _log?.Warn($"Saved consent could not be read: {ex.Message}", "Services");
                return ConsentState.Denied;
            }
        }

        private async UniTask<ConsentState> GuardAsync(Func<CancellationToken, UniTask<ConsentState>> call, ConsentState fallback, string what, CancellationToken ct)
        {
            ConsentState result = fallback;
            try { result = await call(ct); }
            catch (OperationCanceledException) { }
            catch (Exception ex) { _log?.Warn($"Consent {what} failed: {ex.Message}", "Services"); }
            await UniTask.SwitchToMainThread();
            return result;
        }

        private void Set(ConsentState state)
        {
            if (state.Equals(State)) return;
            State = state;
            ServicesMonitor.Record(MonitorKind.Consent, state.Status.ToString(), $"ads={state.CanRequestAds}, analytics={state.AnalyticsAllowed}, personalized={state.PersonalizedAdsAllowed}");
            Changed?.Invoke(state);
        }
    }
}
