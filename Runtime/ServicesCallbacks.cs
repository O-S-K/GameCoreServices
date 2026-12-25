using System;
using Cysharp.Threading.Tasks;
using UnityEngine;

namespace GameCore.Services
{
    public enum AdStatus : byte
    {
        /// <summary>A rewarded ad was watched to the end: give the reward.</summary>
        Rewarded,
        /// <summary>Shown and closed, without a reward.</summary>
        Closed,
        /// <summary>Nothing is loaded yet or a rule blocks it, see <see cref="IAdsService.GetBlockReason"/>.</summary>
        NotReady,
        Failed
    }

    public enum BuyStatus : byte
    {
        /// <summary>Delivered, or already owned.</summary>
        Success,
        /// <summary>The player may have paid already. The item is given later through <see cref="ServicesCallbacks.OnGiveItem"/>.</summary>
        Pending,
        Cancelled,
        /// <summary>The store cannot be reached, e.g. no internet. Nothing was paid.</summary>
        NotReady,
        Failed
    }

    /// <summary>
    /// The calls that take time, with a callback instead of await: ads.ShowRewarded("revive", status => { ... }).
    /// The callback runs exactly once on the main thread, before the call returns when the answer is known at once.
    /// </summary>
    public static class ServicesCallbacks
    {
        public static void ShowRewarded(this IAdsService ads, string placement, Action<AdStatus> done) =>
            Run(ads.ShowRewardedAsync(placement), ToStatus, AdStatus.Failed, done);

        /// <summary>Continue the game in the callback whatever the status is.</summary>
        public static void ShowInterstitial(this IAdsService ads, string placement, Action<AdStatus> done = null) =>
            Run(ads.ShowInterstitialAsync(placement), ToStatus, AdStatus.Failed, done);

        /// <summary>For the loading screen: waits until the ad is loaded, at most <paramref name="timeoutSeconds"/>, then shows it.</summary>
        public static void ShowAppOpen(this IAdsService ads, string placement, float timeoutSeconds, Action<AdStatus> done = null) =>
            Run(WaitAndShowAppOpenAsync(ads, placement, timeoutSeconds), status => status, AdStatus.Failed, done);

        /// <summary>
        /// What to give for a purchase. Call it once at startup, when the player's save is loaded. It also runs for purchases
        /// interrupted earlier and for restored ones. Same rules as <see cref="IapDelivery"/>: return true only after the save was
        /// written, with the transaction id in it.
        /// </summary>
        public static void OnGiveItem(this IIapService iap, Func<IapPurchase, UniTask<bool>> give)
        {
            if (give == null) throw new ArgumentNullException(nameof(give));
            iap.SetDelivery((purchase, _) => give(purchase));
        }

        /// <summary>Use the status for messages only. The item is given in <see cref="OnGiveItem"/>.</summary>
        public static void Purchase(this IIapService iap, string productId, Action<BuyStatus> done = null) =>
            Run(iap.PurchaseAsync(productId), ToStatus, BuyStatus.Failed, done);

        /// <summary>True when the store accepted the request; the products arrive through the delivery.</summary>
        public static void RestorePurchases(this IIapService iap, Action<bool> done = null) =>
            Run(iap.RestoreAsync(), ok => ok, false, done);

        public static void Buy(this IOfferService offers, string offerId, Action<BuyStatus> done = null) =>
            Run(offers.BuyAsync(offerId),
                // An offer that has ended is not a connection problem.
                result => result.Status == IapStatus.NotReady && !offers.IsActive(offerId) ? BuyStatus.Failed : ToStatus(result), BuyStatus.Failed, done);

        /// <summary>None means the store was asked; it never tells whether the player rated.</summary>
        public static void Rate(this IReviewService review, string trigger, Action<ReviewBlockReason> done = null) =>
            Run(review.RequestAsync(trigger), reason => reason, ReviewBlockReason.Failed, done);

        /// <summary>True when the player allows notifications.</summary>
        public static void RequestPermission(this INotificationService notifications, Action<bool> done = null) =>
            Run(notifications.RequestPermissionAsync(), allowed => allowed, false, done);

        /// <summary>True when the device is online.</summary>
        public static void CheckInternet(this IConnectivityService connectivity, Action<bool> done) =>
            Run(connectivity.CheckNowAsync(), online => online, false, done);

        public static void ShowPrivacyOptions(this IConsentService consent, Action<ConsentState> done = null) =>
            Run(consent.ShowPrivacyOptionsAsync(), state => state, consent.State, done);

        private static async UniTask<AdStatus> WaitAndShowAppOpenAsync(IAdsService ads, string placement, float timeoutSeconds) =>
            await ads.WaitUntilReadyAsync(AdFormat.AppOpen, placement, timeoutSeconds)
                ? ToStatus(await ads.ShowAppOpenAsync(placement))
                : AdStatus.NotReady;

        private static AdStatus ToStatus(AdResult result) => result.Status switch
        {
            AdResultStatus.Shown => result.Rewarded ? AdStatus.Rewarded : AdStatus.Closed,
            AdResultStatus.Blocked => AdStatus.NotReady,
            _ => AdStatus.Failed
        };

        internal static BuyStatus ToStatus(IapResult result) => result.Status switch
        {
            IapStatus.Success or IapStatus.AlreadyOwned => BuyStatus.Success,
            IapStatus.Deferred or IapStatus.PendingDelivery => BuyStatus.Pending,
            IapStatus.Cancelled => BuyStatus.Cancelled,
            IapStatus.NotReady => BuyStatus.NotReady,
            _ => BuyStatus.Failed
        };

        private static void Run<TResult, TStatus>(UniTask<TResult> call, Func<TResult, TStatus> convert, TStatus onError, Action<TStatus> done) =>
            RunAsync(call, convert, onError, done).Forget();

        private static async UniTaskVoid RunAsync<TResult, TStatus>(UniTask<TResult> call, Func<TResult, TStatus> convert, TStatus onError, Action<TStatus> done)
        {
            TStatus status;
            try { status = convert(await call); }
            catch (Exception ex)
            {
                Debug.LogException(ex);
                status = onError;
            }
            await UniTask.SwitchToMainThread();
            done?.Invoke(status);
        }
    }
}
