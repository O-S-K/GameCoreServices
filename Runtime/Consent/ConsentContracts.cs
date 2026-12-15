using System;
using System.Threading;
using Cysharp.Threading.Tasks;

namespace GameCore.Services
{
    public enum ConsentStatus : byte
    {
        /// <summary>Not asked yet, or the consent SDK could not answer.</summary>
        Unknown = 0,
        /// <summary>The player is in a region where no form is needed.</summary>
        NotRequired = 1,
        /// <summary>A form must be shown before ads can be requested.</summary>
        Required = 2,
        /// <summary>The player answered the form (which does not mean they accepted everything).</summary>
        Obtained = 3
    }

    public readonly struct ConsentState : IEquatable<ConsentState>
    {
        public readonly ConsentStatus Status;
        public readonly bool CanRequestAds;
        public readonly bool AnalyticsAllowed;
        /// <summary>True when the game must offer a "Privacy options" button (GDPR).</summary>
        public readonly bool PrivacyOptionsRequired;
        public readonly bool GdprApplies;
        /// <summary>The player's data may be sent to ad platforms for measurement.</summary>
        public readonly bool AdUserDataAllowed;
        public readonly bool PersonalizedAdsAllowed;

        public ConsentState(ConsentStatus status, bool canRequestAds, bool analyticsAllowed, bool privacyOptionsRequired = false,
            bool gdprApplies = false, bool adUserDataAllowed = true, bool personalizedAdsAllowed = true)
        {
            Status = status;
            CanRequestAds = canRequestAds;
            AnalyticsAllowed = analyticsAllowed;
            PrivacyOptionsRequired = privacyOptionsRequired;
            GdprApplies = gdprApplies;
            AdUserDataAllowed = adUserDataAllowed;
            PersonalizedAdsAllowed = personalizedAdsAllowed;
        }

        /// <summary>Nothing is allowed. Used until the consent SDK answers.</summary>
        public static ConsentState Denied => default;

        public bool Equals(ConsentState other) => Status == other.Status && CanRequestAds == other.CanRequestAds
            && AnalyticsAllowed == other.AnalyticsAllowed && PrivacyOptionsRequired == other.PrivacyOptionsRequired
            && GdprApplies == other.GdprApplies && AdUserDataAllowed == other.AdUserDataAllowed
            && PersonalizedAdsAllowed == other.PersonalizedAdsAllowed;
        public override bool Equals(object obj) => obj is ConsentState other && Equals(other);
        public override int GetHashCode() => ((int)Status << 6) | (CanRequestAds ? 1 : 0) | (AnalyticsAllowed ? 2 : 0)
            | (PrivacyOptionsRequired ? 4 : 0) | (GdprApplies ? 8 : 0) | (AdUserDataAllowed ? 16 : 0) | (PersonalizedAdsAllowed ? 32 : 0);
    }

    /// <summary>Adapter for a consent SDK such as Google UMP.</summary>
    public interface IConsentProvider
    {
        /// <summary>The answer saved on the device by an earlier session, without any network call. Denied when there is none.</summary>
        ConsentState GetSavedState();

        /// <summary>Refreshes the consent information without showing UI. Throw when the SDK reports an error.</summary>
        UniTask<ConsentState> UpdateAsync(CancellationToken ct);

        /// <summary>Shows the form and returns once the player closed it. Only called when the status is Required.</summary>
        UniTask<ConsentState> ShowFormAsync(CancellationToken ct);

        /// <summary>Reopens the choices from the game's settings screen.</summary>
        UniTask<ConsentState> ShowPrivacyOptionsAsync(CancellationToken ct);
    }

    /// <summary>Optional: the iOS App Tracking Transparency prompt. Runs after the consent form, before ads start.</summary>
    public interface ITrackingPermissionProvider
    {
        UniTask RequestAsync(CancellationToken ct);
    }

    public interface IConsentService
    {
        ConsentState State { get; }
        event Action<ConsentState> Changed;
        /// <summary>A consent form or the iOS tracking prompt is on screen.</summary>
        bool IsFormOpen { get; }

        /// <summary>Update, then the form if one is required, then the tracking prompt. Never throws on SDK errors.</summary>
        UniTask<ConsentState> GatherAsync(CancellationToken ct = default);
        UniTask<ConsentState> ShowPrivacyOptionsAsync(CancellationToken ct = default);
    }
}
