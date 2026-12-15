namespace GameCore.Services
{
    /// <summary>
    /// Reads the player's choices from the IAB TCF values that every certified consent form (Google UMP, AppLovin) saves on
    /// the device. "Ads may be requested" does not mean that analytics or personalized ads were accepted.
    /// <para>Purpose mapping follows Google's consent mode: storage = 1, user data for ads = 1 and 7, personalization = 3 and 4.</para>
    /// </summary>
    public static class TcfConsent
    {
        public const string GdprAppliesKey = "IABTCF_gdprApplies";
        public const string PurposeConsentsKey = "IABTCF_PurposeConsents";

        public static ConsentState Read(ConsentStatus status, bool canRequestAds, bool privacyOptionsRequired, bool gdprApplies, string purposeConsents)
        {
            // Not asked yet, or no answer: nothing is allowed beyond what the SDK itself permits.
            if (status == ConsentStatus.Unknown || status == ConsentStatus.Required)
                return new ConsentState(status, canRequestAds, false, privacyOptionsRequired, gdprApplies, false, false);
            if (!gdprApplies)
                return new ConsentState(status, canRequestAds, true, privacyOptionsRequired);

            bool storage = Has(purposeConsents, 1);
            return new ConsentState(status, canRequestAds, storage, privacyOptionsRequired, true,
                storage && Has(purposeConsents, 7), Has(purposeConsents, 3) && Has(purposeConsents, 4));
        }

        // "1011000000": character n-1 is purpose n.
        private static bool Has(string purposes, int purpose) =>
            purposes != null && purposes.Length >= purpose && purposes[purpose - 1] == '1';
    }
}
