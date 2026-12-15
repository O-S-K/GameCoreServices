using System;

namespace GameCore.Services
{
    /// <summary>Where this install came from. Empty texts when the attribution SDK did not tell.</summary>
    [Serializable]
    public sealed class AttributionData
    {
        public bool IsOrganic;
        /// <summary>The ad network, e.g. "googleadwords_int".</summary>
        public string Network = "";
        public string Campaign = "";
        public string AdGroup = "";
        public string Creative = "";

        internal bool SameAs(AttributionData o) => o != null && IsOrganic == o.IsOrganic && Network == o.Network && Campaign == o.Campaign
            && AdGroup == o.AdGroup && Creative == o.Creative;
    }

    /// <summary>Implemented by the adapter of an attribution SDK. May be raised on any thread.</summary>
    public interface IAttributionSource
    {
        event Action<AttributionData> Received;
    }

    public interface IAttributionService
    {
        /// <summary>Null until the attribution SDK has answered once; kept for the next launches.</summary>
        AttributionData Data { get; }
        event Action<AttributionData> Changed;
    }

    /// <summary>Keeps the answer and gives it to analytics, so revenue and retention can be compared per campaign.</summary>
    internal sealed class AttributionService : IAttributionService, IServicesStarted, IDisposable
    {
        internal const string StoreKey = "attribution";

        private readonly IAttributionSource _source;
        private readonly IServicesStore _store;
        private readonly IAnalyticsService _analytics;
        private bool _disposed;

        public AttributionData Data { get; private set; }
        public event Action<AttributionData> Changed;

        public AttributionService(IAttributionSource source, IServicesStore store, IAnalyticsService analytics)
        {
            _source = source;
            _store = store;
            _analytics = analytics;
            if (store.TryLoad(StoreKey, out AttributionData saved)) Data = saved;
            if (_source != null) _source.Received += OnReceived;
        }

        public void OnServicesStarted()
        {
            if (Data != null) SendProperties();
        }

        private void OnReceived(AttributionData data) => ServicesMainThread.Post(() =>
        {
            if (_disposed || data == null || data.SameAs(Data)) return;
            bool first = Data == null;
            Data = data;
            _store.Save(StoreKey, data);
            SendProperties();
            ServicesMonitor.Record(MonitorKind.Analytics, "Install source", data.IsOrganic ? "organic" : $"{data.Network} / {data.Campaign}");
            if (first) _analytics?.Log("install_source", ("network", NetworkName), ("campaign", data.Campaign), ("adgroup", data.AdGroup), ("creative", data.Creative));
            Changed?.Invoke(data);
        });

        private string NetworkName => Data.IsOrganic ? "organic" : Data.Network;

        private void SendProperties()
        {
            if (_analytics == null) return;
            _analytics.SetUserProperty("ua_network", NetworkName);
            _analytics.SetUserProperty("ua_campaign", Data.Campaign);
            _analytics.SetUserProperty("ua_adgroup", Data.AdGroup);
            _analytics.SetUserProperty("ua_creative", Data.Creative);
        }

        public void Dispose()
        {
            _disposed = true;
            if (_source != null) _source.Received -= OnReceived;
        }
    }
}
