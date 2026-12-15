using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Kernel;
using GoogleMobileAds.Api;
using GoogleMobileAds.Ump.Api;
using UnityEngine;

namespace GameCore.Services.Google
{
    /// <summary>Consent through Google UMP (included in the Google Mobile Ads plugin).</summary>
    [GameCoreSettings("Packages/Services", Order = 71, Title = "Google Consent (UMP)")]
    [CreateAssetMenu(menuName = "GameCore/Services/Google Consent (UMP)", fileName = "GoogleConsentAdapter")]
    public sealed class GoogleConsentAdapter : ServicesAdapter
    {
        [Tooltip("Set it when the player is known to be under the age of consent: no form is shown and ads are restricted.")]
        public bool UnderAgeOfConsent;

        [Header("Testing (Editor and development builds only)")]
        [Tooltip("Behave as if the device were in Europe, to see the form.")]
        public bool SimulateEurope;
        [Tooltip("Test device ids printed in the device log by UMP.")]
        public List<string> TestDeviceIds = new();

        public override void Install(ServiceContainer container) =>
            container.RegisterSingleton<IConsentProvider>(_ => new UmpConsentProvider(this));
    }

    internal sealed class UmpConsentProvider : IConsentProvider
    {
        private readonly GoogleConsentAdapter _settings;

        public UmpConsentProvider(GoogleConsentAdapter settings) => _settings = settings;

        public async UniTask<ConsentState> UpdateAsync(CancellationToken ct)
        {
            var request = new ConsentRequestParameters { TagForUnderAgeOfConsent = _settings.UnderAgeOfConsent };
            if (_settings.SimulateEurope && SimulatedServices.Allowed)
            {
                request.ConsentDebugSettings = new ConsentDebugSettings
                {
                    DebugGeography = DebugGeography.EEA,
                    TestDeviceHashedIds = new List<string>(_settings.TestDeviceIds)
                };
            }
            await RunAsync(done => ConsentInformation.Update(request, done), ct);
            return GetSavedState();
        }

        public async UniTask<ConsentState> ShowFormAsync(CancellationToken ct)
        {
            await RunAsync(ConsentForm.LoadAndShowConsentFormIfRequired, ct);
            return GetSavedState();
        }

        public async UniTask<ConsentState> ShowPrivacyOptionsAsync(CancellationToken ct)
        {
#if UNITY_EDITOR
            // The Editor version of UMP only shows a form that was loaded just before; devices load it themselves.
            await RunAsync(done => ConsentForm.Load((_, error) => done(error)), ct);
#endif
            await RunAsync(ConsentForm.ShowPrivacyOptionsForm, ct);
            return GetSavedState();
        }

        public ConsentState GetSavedState() => TcfConsent.Read(
            ConsentInformation.ConsentStatus switch
            {
                global::GoogleMobileAds.Ump.Api.ConsentStatus.NotRequired => ConsentStatus.NotRequired,
                global::GoogleMobileAds.Ump.Api.ConsentStatus.Required => ConsentStatus.Required,
                global::GoogleMobileAds.Ump.Api.ConsentStatus.Obtained => ConsentStatus.Obtained,
                _ => ConsentStatus.Unknown
            },
            ConsentInformation.CanRequestAds(),
            ConsentInformation.PrivacyOptionsRequirementStatus == PrivacyOptionsRequirementStatus.Required,
            ApplicationPreferences.GetInt(TcfConsent.GdprAppliesKey) == 1,
            ApplicationPreferences.GetString(TcfConsent.PurposeConsentsKey));

        private static async UniTask RunAsync(Action<Action<FormError>> call, CancellationToken ct)
        {
            var done = new UniTaskCompletionSource<FormError>();
            call(error => done.TrySetResult(error));
            FormError result = await done.Task.AttachExternalCancellation(ct);
            await UniTask.SwitchToMainThread();
            if (result != null) throw new InvalidOperationException($"UMP {result.ErrorCode}: {result.Message}");
        }
    }
}
