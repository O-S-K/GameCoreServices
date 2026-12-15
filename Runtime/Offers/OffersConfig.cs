using System;
using System.Collections.Generic;
using UnityEngine;

namespace GameCore.Services
{
    /// <summary>One timed offer, such as a starter pack or a weekend discount.</summary>
    [Serializable]
    public sealed class OfferDefinition
    {
        [Tooltip("The id used in code and analytics. Never change it after release. Remote config: offer_<id>_enabled")]
        public string Id;
        public bool Enabled = true;
        [Tooltip("The product that is sold, from the Products list.")]
        public string ProductId;
        [Tooltip("Optional: the product with the normal price, really sold in the store. Its price is shown crossed out and the discount is calculated from it.")]
        public string OriginalProductId;
        [Tooltip("0 = no time limit.")]
        [Min(0)] public float DurationMinutes = 1440f;
        [Min(0)] public int MinLevel;
        [Tooltip("Hours after the end before the offer may come back.")]
        [Min(0)] public float CooldownHours = 72f;
        [Tooltip("After this many purchases the offer never comes back. 0 = no limit.")]
        [Min(0)] public int MaxPurchases = 1;
        [Tooltip("Starts by itself as soon as the conditions are met. Off: the game calls TryStart.")]
        public bool AutoStart = true;
        [Tooltip("Higher is listed first.")]
        public int Priority;
    }

    /// <summary>Timed offers.</summary>
    [Serializable]
    public sealed class OffersConfig
    {
        [Tooltip("How many offers may start by themselves at the same time. 0 = no limit.")]
        [Min(0)] public int MaxAutoStarted = 1;
        public List<OfferDefinition> Offers = new();

        public OfferDefinition Find(string id)
        {
            for (int i = 0; i < Offers.Count; i++)
                if (Offers[i] != null && Offers[i].Id == id) return Offers[i];
            return null;
        }
    }
}
