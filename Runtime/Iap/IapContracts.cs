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
        [Tooltip("Owning this product removes interstitials and banners. Use it on a NonConsumable.")]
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
        /// <summary>Store product id, status (Cancelled, Deferred or Failed), error text.</summary>
        event Action<string, IapStatus, string> PurchaseFailed;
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
        event Action OwnershipChanged;

        /// <summary>Call once at startup, when the player's save is loaded. Purchases wait until then.</summary>
        void SetDelivery(IapDelivery delivery);
        UniTask InitializeAsync(CancellationToken ct = default);
        bool TryGetPrice(string productId, out IapPrice price);
        /// <summary>Permanent products only. Subscriptions expire, so ask the store or your server about them.</summary>
        bool IsOwned(string productId);
        UniTask<IapResult> PurchaseAsync(string productId, CancellationToken ct = default);
        UniTask<bool> RestoreAsync(CancellationToken ct = default);
    }
}
