using System;
using System.Collections.Generic;

namespace GameCore.Services
{
    public interface IRevenueTracker
    {
        /// <summary>All ad revenue of this player on this device, in USD.</summary>
        double TotalAdRevenueUsd { get; }
        int Impressions { get; }
    }

    /// <summary>
    /// Adds up ad revenue and turns it into events ad campaigns can optimize for: one event per collected amount, and one
    /// event the first time a total is reached.
    /// </summary>
    public sealed class RevenueTracker : IRevenueTracker, IDisposable
    {
        internal const string StoreKey = "ad_revenue";

        [Serializable]
        internal sealed class Data
        {
            public double Total;
            public double Pending;
            public int Impressions;
            public List<string> Reached = new();
        }

        private readonly IAdsService _ads;
        private readonly RevenueConfig _config;
        private readonly IAnalyticsService _analytics;
        private readonly IServicesStore _store;
        private readonly Data _data;

        public double TotalAdRevenueUsd => _data.Total;
        public int Impressions => _data.Impressions;

        public RevenueTracker(IAdsService ads, RevenueConfig config, IAnalyticsService analytics, IServicesStore store)
        {
            _ads = ads;
            _config = config;
            _analytics = analytics;
            _store = store;
            if (!store.TryLoad(StoreKey, out _data)) _data = new Data();
            _data.Reached ??= new List<string>();
            _ads.RevenuePaid += OnRevenue;
        }

        private void OnRevenue(AdRevenue revenue)
        {
            _data.Impressions++;
            // Mediations report USD. Another currency cannot be added without an exchange rate.
            if (revenue.Value > 0 && string.Equals(revenue.Currency, "USD", StringComparison.OrdinalIgnoreCase))
            {
                _data.Total += revenue.Value;
                _data.Pending += revenue.Value;
                if (_config.RevenueBatchUsd > 0 && _data.Pending >= _config.RevenueBatchUsd && !string.IsNullOrEmpty(_config.RevenueBatchEvent))
                {
                    double value = _data.Pending;
                    _data.Pending = 0;
                    _analytics.Log(_config.RevenueBatchEvent, new AnalyticsParam("value", value), new AnalyticsParam("currency", "USD"));
                }
                for (int i = 0; i < _config.Milestones.Count; i++)
                {
                    RevenueMilestone m = _config.Milestones[i];
                    if (m == null || string.IsNullOrEmpty(m.EventName) || _data.Total < m.Usd || _data.Reached.Contains(m.EventName)) continue;
                    _data.Reached.Add(m.EventName);
                    _analytics.Log(m.EventName, new AnalyticsParam("value", m.Usd), new AnalyticsParam("currency", "USD"));
                }
            }
            _store.Save(StoreKey, _data);
        }

        public void Dispose() => _ads.RevenuePaid -= OnRevenue;
    }
}
