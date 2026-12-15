using System;

namespace GameCore.Services
{
    /// <summary>A subscription the player has right now.</summary>
    public readonly struct IapSubscription
    {
        public readonly string StoreProductId;
        /// <summary>End of the paid period in UTC. <see cref="DateTime.MinValue"/> when the store did not tell.</summary>
        public readonly DateTime ExpiresAtUtc;
        public readonly bool IsFreeTrial;
        public readonly bool IsIntroductoryPeriod;
        /// <summary>False after the player cancelled: the subscription still works until it expires.</summary>
        public readonly bool IsAutoRenewing;

        public bool IsCancelled => !IsAutoRenewing;
        public bool HasExpiry => ExpiresAtUtc > DateTime.MinValue;

        public IapSubscription(string storeProductId, DateTime expiresAtUtc, bool isFreeTrial = false, bool isIntroductoryPeriod = false, bool isAutoRenewing = true)
        {
            StoreProductId = storeProductId;
            ExpiresAtUtc = expiresAtUtc;
            IsFreeTrial = isFreeTrial;
            IsIntroductoryPeriod = isIntroductoryPeriod;
            IsAutoRenewing = isAutoRenewing;
        }
    }

    public enum IapPeriodUnit : byte { None, Day, Week, Month, Year }

    /// <summary>A billing period such as "3 months". Show Count and Unit in the player's language.</summary>
    public readonly struct IapPeriod : IEquatable<IapPeriod>
    {
        public readonly int Count;
        public readonly IapPeriodUnit Unit;

        public bool IsEmpty => Count <= 0 || Unit == IapPeriodUnit.None;

        public IapPeriod(int count, IapPeriodUnit unit)
        {
            Count = count;
            Unit = unit;
        }

        /// <summary>Reads the ISO 8601 periods used by Google Play: P1W, P3M, P1Y, P14D. Empty when the text is something else.</summary>
        public static IapPeriod Parse(string iso)
        {
            if (string.IsNullOrEmpty(iso) || iso.Length < 3 || iso[0] != 'P') return default;
            if (!int.TryParse(iso.Substring(1, iso.Length - 2), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int count))
                return default;
            IapPeriodUnit unit = iso[iso.Length - 1] switch
            {
                'D' => IapPeriodUnit.Day,
                'W' => IapPeriodUnit.Week,
                'M' => IapPeriodUnit.Month,
                'Y' => IapPeriodUnit.Year,
                _ => IapPeriodUnit.None
            };
            return unit == IapPeriodUnit.None ? default : new IapPeriod(count, unit);
        }

        public bool Equals(IapPeriod other) => Count == other.Count && Unit == other.Unit;
        public override bool Equals(object obj) => obj is IapPeriod other && Equals(other);
        public override int GetHashCode() => (Count << 3) | (int)Unit;
        public override string ToString() => IsEmpty ? "" : $"{Count} {Unit}{(Count == 1 ? "" : "s")}";
    }

    /// <summary>
    /// What a new subscriber gets first. The store decides whether this player may still use it, so write "new subscribers"
    /// next to it; the store's own window shows the final terms.
    /// </summary>
    public readonly struct IapSubscriptionOffer
    {
        /// <summary>The normal billing period. Empty when the store does not tell.</summary>
        public readonly IapPeriod Period;
        public readonly IapPeriod FreeTrial;
        /// <summary>Localized, as the store writes it. Empty when there is no introductory price.</summary>
        public readonly string IntroPriceText;
        public readonly IapPeriod IntroPeriod;
        /// <summary>How many periods are billed at the introductory price.</summary>
        public readonly int IntroCycles;

        public bool HasFreeTrial => !FreeTrial.IsEmpty;
        public bool HasIntroPrice => !string.IsNullOrEmpty(IntroPriceText);

        public IapSubscriptionOffer(IapPeriod period, IapPeriod freeTrial, string introPriceText = "", IapPeriod introPeriod = default, int introCycles = 0)
        {
            Period = period;
            FreeTrial = freeTrial;
            IntroPriceText = introPriceText ?? "";
            IntroPeriod = introPeriod;
            IntroCycles = introCycles;
        }
    }

    /// <summary>The wall clock. Register your own to use server time.</summary>
    public interface IUtcNow
    {
        DateTime UtcNow { get; }
    }

    internal sealed class FrameworkUtcNow : IUtcNow
    {
        private readonly GameCore.Kernel.ITimeService _time;
        public FrameworkUtcNow(GameCore.Kernel.ITimeService time) => _time = time;
        public DateTime UtcNow => _time?.UtcNow ?? DateTime.UtcNow;
    }

    public sealed class SystemUtcNow : IUtcNow
    {
        public DateTime UtcNow => DateTime.UtcNow;
    }

    /// <summary>
    /// A wall clock that never runs backwards: setting the device clock back does not win extra time. It continues from the
    /// latest moment ever seen, at the speed of the monotonic clock.
    /// </summary>
    internal sealed class TrustedTime
    {
        private readonly IUtcNow _utc;
        private readonly IServicesClock _clock;
        private DateTime _anchor;
        private double _anchorClock;

        public TrustedTime(IUtcNow utc, IServicesClock clock, DateTime latestSeen)
        {
            _utc = utc;
            _clock = clock;
            _anchor = latestSeen;
            _anchorClock = clock.Now;
        }

        public DateTime Now
        {
            get
            {
                double clock = _clock.Now;
                DateTime expected = _anchor.AddSeconds(Math.Max(0, clock - _anchorClock));
                DateTime wall = _utc.UtcNow;
                _anchor = wall > expected ? wall : expected;
                _anchorClock = clock;
                return _anchor;
            }
        }

        public static DateTime FromTicks(long ticks) =>
            ticks <= 0 || ticks > DateTime.MaxValue.Ticks ? DateTime.MinValue : new DateTime(ticks, DateTimeKind.Utc);
    }
}
