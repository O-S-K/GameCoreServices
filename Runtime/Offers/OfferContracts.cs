using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;

namespace GameCore.Services
{
    public enum OfferBlockReason : byte
    {
        None = 0,
        Unknown,
        /// <summary>Switched off in settings or by remote config.</summary>
        Disabled,
        AlreadyRunning,
        LevelTooLow,
        /// <summary>It ended and the cooldown has not passed yet.</summary>
        Cooldown,
        /// <summary>Bought as often as allowed, or the product is already owned.</summary>
        SoldOut,
        /// <summary>The store is not connected or does not sell the product, so no price could be shown.</summary>
        NotInStore
    }

    public readonly struct Offer
    {
        public readonly OfferDefinition Definition;
        public readonly DateTime StartedUtc;
        /// <summary><see cref="DateTime.MaxValue"/> when the offer has no time limit.</summary>
        public readonly DateTime EndsUtc;

        public string Id => Definition?.Id;
        public bool HasTimeLimit => EndsUtc < DateTime.MaxValue;

        internal Offer(OfferDefinition definition, DateTime startedUtc, DateTime endsUtc)
        {
            Definition = definition;
            StartedUtc = startedUtc;
            EndsUtc = endsUtc;
        }
    }

    /// <summary>Texts come from the store. The discount is calculated from two real prices, never typed in.</summary>
    public readonly struct OfferPrices
    {
        public readonly IapPrice Price;
        public readonly IapPrice Original;
        /// <summary>Rounded down, 0 when there is no original price or the product is not cheaper.</summary>
        public readonly int DiscountPercent;

        public bool HasDiscount => DiscountPercent > 0;

        internal OfferPrices(IapPrice price, IapPrice original, int discountPercent)
        {
            Price = price;
            Original = original;
            DiscountPercent = discountPercent;
        }
    }

    public interface IOfferService
    {
        /// <summary>Running offers, highest priority first.</summary>
        IReadOnlyList<Offer> Active { get; }

        event Action<Offer> Started;
        event Action<Offer> Expired;
        event Action<Offer> Purchased;

        OfferBlockReason GetBlockReason(string offerId);
        bool TryStart(string offerId);
        bool IsActive(string offerId);
        /// <summary>Zero when the offer is not running, <see cref="TimeSpan.MaxValue"/> without a time limit.</summary>
        TimeSpan GetTimeLeft(string offerId);
        bool TryGetPrices(string offerId, out OfferPrices prices);
        /// <summary>Buys the offer's product. The item is given through the normal purchase delivery.</summary>
        UniTask<IapResult> BuyAsync(string offerId, CancellationToken ct = default);
    }
}
