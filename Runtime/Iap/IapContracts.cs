using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using UnityEngine;

namespace GameCore.Services
{
    public enum IapProductType : byte { Consumable, NonConsumable, Subscription }

    [Serializable]
    public sealed class IapProduct
    {
        [Tooltip("The id used in code. Never change it after release.")]
        public string Id;
        public IapProductType Type = IapProductType.Consumable;
        [Tooltip("Product id on Google Play. Empty = same as Id.")]
        public string GooglePlayId;
        [Tooltip("Product id on the App Store. Empty = same as Id.")]
        public string AppStoreId;
        [Tooltip("Owning this product removes interstitials and banners. Use it on a NonConsumable or a Subscription.")]
        public bool RemovesAds;

        public string StoreId
        {
            get
            {
#if UNITY_IOS || UNITY_TVOS || UNITY_STANDALONE_OSX
                return string.IsNullOrEmpty(AppStoreId) ? Id : AppStoreId;
#else
                return string.IsNullOrEmpty(GooglePlayId) ? Id : GooglePlayId;
#endif
            }
        }
    }

    /// <summary>Localized store information. Show PriceText as it is; never format prices yourself.</summary>
    public readonly struct IapPrice
    {
        public readonly string PriceText;
        public readonly double Amount;
        public readonly string Currency;

        public IapPrice(string priceText, double amount, string currency)
        {
            PriceText = priceText;
            Amount = amount;
            Currency = currency;
        }
    }

    /// <summary>A paid purchase the store is waiting for the game to confirm.</summary>
    public sealed class IapPurchase
    {
        public string StoreProductId { get; }
        public string TransactionId { get; }
        public string Receipt { get; }
        /// <summary>An older purchase given back on this device. It is delivered but not counted as new revenue.</summary>
        public bool IsRestored { get; }
        /// <summary>The catalog entry. Set before the purchase reaches a validator or the delivery callback.</summary>
        public IapProduct Product { get; internal set; }
        /// <summary>Set by the store adapter when the purchase is a subscription and the store told its dates.</summary>
        public IapSubscription? Subscription { get; set; }

        public IapPurchase(string storeProductId, string transactionId, string receipt, bool isRestored = false)
        {
            StoreProductId = storeProductId;
            TransactionId = transactionId;
            Receipt = receipt ?? "";
            IsRestored = isRestored;
        }
    }

    public enum IapStatus : byte
    {
        Success,
        Cancelled,
        /// <summary>Paid later, e.g. cash payment or parental approval. The item is delivered when the store reports it.</summary>
        Deferred,
        Failed,
        /// <summary>The store is not connected, e.g. no internet.</summary>
        NotReady,
        UnknownProduct,
        AlreadyOwned,
        Busy,
        /// <summary>The receipt is not genuine; nothing was given.</summary>
        InvalidReceipt,
        /// <summary>Paid, but the item could not be checked or given yet. It is retried automatically.</summary>
        PendingDelivery
    }

    public readonly struct IapResult
    {
        public readonly IapStatus Status;
        public readonly string ProductId;
        public readonly string Error;

        public IapResult(IapStatus status, string productId, string error = null)
        {
            Status = status;
            ProductId = productId;
            Error = error;
        }

        public bool IsSuccess => Status == IapStatus.Success;
    }

    /// <summary>Adapter for a store SDK. Events may be raised on any thread.</summary>
    public interface IIapProvider
    {
        UniTask InitializeAsync(IReadOnlyList<IapProduct> products, CancellationToken ct);
        bool TryGetPrice(string storeProductId, out IapPrice price);
        void StartPurchase(string storeProductId);
        /// <summary>Tells the store the item was delivered. Until then the store sends the purchase again at every launch.</summary>
        void Confirm(IapPurchase purchase);
        /// <summary>Restored products arrive through <see cref="Purchased"/>.</summary>
        UniTask<bool> RestoreAsync(CancellationToken ct);

        event Action<IapPurchase> Purchased;
        /// <summary>Store product id, status (Cancelled, Deferred, NotReady or Failed), error text.</summary>
        event Action<string, IapStatus, string> PurchaseFailed;

        /// <summary>Trial and introductory price of a subscription. False when the store reports none.</summary>
        bool TryGetSubscriptionOffer(string storeProductId, out IapSubscriptionOffer offer);
        /// <summary>Asks the store again what the player owns. The answer arrives through <see cref="SubscriptionsFetched"/>.</summary>
        void RefreshSubscriptions();
        /// <summary>
        /// EVERY subscription that is active for this store account. One that is missing keeps running until the end of its paid
        /// period plus one day, or until it was missing at three launches in a row. Do not raise it when the
        /// store could not answer.
        /// </summary>
        event Action<IReadOnlyList<IapSubscription>> SubscriptionsFetched;
    }

    /// <summary>Optional, for an <see cref="IIapProvider"/> that can list what the store account owns. Needed to notice refunds.</summary>
    public interface IIapOwnership
    {
        /// <summary>
        /// Store product ids of EVERY purchase the store lists for this account. Do not raise it when the store could not answer.
        /// </summary>
        event Action<IReadOnlyList<string>> OwnedFetched;
    }

    public enum ReceiptVerdict : byte
    {
        Valid,
        Invalid,
        /// <summary>No answer, e.g. the server is unreachable. The purchase stays pending and is checked again later.</summary>
        Unavailable
    }

    /// <summary>Checks a receipt. Prefer a server check: a check on the device only stops simple cracks.</summary>
    public interface IReceiptValidator
    {
        UniTask<ReceiptVerdict> ValidateAsync(IapPurchase purchase, CancellationToken ct);
    }

    /// <summary>
    /// Gives the purchased item. Return true only after the game's save was written.
    /// <para>Keep the transaction id in that same save and return true at once when you see it again: if the app is killed
    /// right after your save, the store sends the purchase once more and the item must not be given twice.</para>
    /// </summary>
    public delegate UniTask<bool> IapDelivery(IapPurchase purchase, CancellationToken ct);

    public interface IIapService
    {
        bool IsReady { get; }
        /// <summary>The store's payment window may be open.</summary>
        bool IsPurchasing { get; }
        event Action Ready;
        event Action<IapPurchase> Delivered;
        /// <summary>An owned product or a subscription was gained or lost.</summary>
        event Action OwnershipChanged;
        /// <summary>The id of a subscription that started, changed (renewed, cancelled) or ended.</summary>
        event Action<string> SubscriptionChanged;
        /// <summary>True while any product marked Removes Ads is owned or subscribed.</summary>
        bool HasNoAds { get; }

        /// <summary>Call once at startup, when the player's save is loaded. Purchases wait until then.</summary>
        void SetDelivery(IapDelivery delivery);
        UniTask InitializeAsync(CancellationToken ct = default);
        bool TryGetPrice(string productId, out IapPrice price);
        /// <summary>
        /// Permanent products only; for subscriptions use <see cref="IsSubscribed"/>. Becomes false after a refund, once the store
        /// has not listed the product at three launches in a row.
        /// </summary>
        bool IsOwned(string productId);
        /// <summary>
        /// Also answers offline, from the last known end of the paid period plus one day for a renewal that could not be seen.
        /// </summary>
        bool IsSubscribed(string productId);
        bool TryGetSubscription(string productId, out IapSubscription subscription);
        /// <summary>Trial and introductory price, for the shop screen.</summary>
        bool TryGetSubscriptionOffer(string productId, out IapSubscriptionOffer offer);
        UniTask<IapResult> PurchaseAsync(string productId, CancellationToken ct = default);
        UniTask<bool> RestoreAsync(CancellationToken ct = default);
    }
}
