using System;
using System.Collections.Generic;
using UnityEngine;

namespace GameCore.Services
{
    [Serializable]
    public sealed class AdBreakConfig
    {
        [Tooltip("Show an interstitial by itself during long play, after a visible countdown. Remote config: ad_break_enabled")]
        public bool Enabled;
        [Tooltip("Seconds of active play between two breaks. Remote config: ad_break_interval")]
        [Min(30)] public float IntervalSeconds = 180f;
        [Tooltip("The player always gets a warning: an ad that appears without notice breaks store and ad network rules.")]
        [Range(2, 10)] public int CountdownSeconds = 3;
        public string Placement = "ad_break";
    }

    [Serializable]
    public sealed class ExperimentVariant
    {
        public string Name = "A";
        [Min(0)] public float Weight = 1f;
        [Tooltip("Remote config values players of this group get. Leave it empty for the control group.")]
        public List<RemoteConfigEntry> Values = new();
    }

    [Serializable]
    public sealed class ExperimentDefinition
    {
        [Tooltip("Also the analytics user property exp_<id>. Keep it under 20 characters.")]
        public string Id;
        [Tooltip("Remote config: exp_<id>_enabled")]
        public bool Enabled = true;
        [Tooltip("Share of players who take part. The others keep the normal values.")]
        [Range(0, 100)] public float TrafficPercent = 100f;
        public List<ExperimentVariant> Variants = new();
    }

    [Serializable]
    public sealed class RevenueMilestone
    {
        [Tooltip("Analytics event sent once, when the player's total ad revenue reaches the amount.")]
        public string EventName = "ad_ltv_010";
        [Min(0)] public double Usd = 0.1;
    }

    /// <summary>Ad breaks, experiments and revenue milestones.</summary>
    [Serializable]
    public sealed class RevenueConfig
    {
        public AdBreakConfig AdBreak = new();
        public List<ExperimentDefinition> Experiments = new();
        [Tooltip("Single impressions are too small for campaign bidding. Revenue is collected and sent as one event each time it reaches this amount. 0 = off.")]
        [Min(0)] public double RevenueBatchUsd = 0.01;
        public string RevenueBatchEvent = "total_ads_revenue_001";
        public List<RevenueMilestone> Milestones = new();
    }
}
