using System;
using System.Collections.Generic;

namespace AutoDLWatch
{
    internal sealed class HostStock
    {
        internal HostStock(string id, string name, string gpu, string region, int idleCards, int? totalCards,
            string cpuModel, decimal? cpuPerGpu, long? memoryPerGpuBytes, long? gpuMemoryBytes,
            string regionSign = null, string chipVendor = null, decimal? listedHourlyPerCard = null,
            decimal? instanceHourlyTotal = null, string cpuArchitecture = null)
        {
            Id = id ?? "";
            Name = name ?? "";
            Gpu = gpu ?? "";
            Region = region ?? "";
            IdleCards = idleCards;
            TotalCards = totalCards;
            CpuModel = cpuModel ?? "";
            CpuPerGpu = cpuPerGpu;
            MemoryPerGpuBytes = memoryPerGpuBytes;
            GpuMemoryBytes = gpuMemoryBytes;
            RegionSign = regionSign ?? "";
            ChipVendor = chipVendor ?? "";
            ListedHourlyPerCard = listedHourlyPerCard;
            InstanceHourlyTotal = instanceHourlyTotal;
            CpuArchitecture = cpuArchitecture ?? "";
        }

        internal string Id { get; private set; }
        internal string Name { get; private set; }
        internal string Gpu { get; private set; }
        internal string Region { get; private set; }
        internal int IdleCards { get; private set; }
        internal int? TotalCards { get; private set; }
        internal string CpuModel { get; private set; }
        internal decimal? CpuPerGpu { get; private set; }
        internal long? MemoryPerGpuBytes { get; private set; }
        internal long? GpuMemoryBytes { get; private set; }
        internal string RegionSign { get; private set; }
        internal string ChipVendor { get; private set; }
        internal decimal? ListedHourlyPerCard { get; private set; }
        internal decimal? InstanceHourlyTotal { get; private set; }
        internal string CpuArchitecture { get; private set; }
    }

    internal sealed class Availability
    {
        internal Availability(int? idleCards, string detail, HostStock host = null)
        {
            IdleCards = idleCards;
            Detail = detail;
            Host = host;
        }

        internal int? IdleCards { get; private set; }
        internal string Detail { get; private set; }
        internal HostStock Host { get; private set; }
    }

    internal enum RentRestriction
    {
        None,
        HostStatus,
        InstanceLimit,
        CardCount
    }

    internal sealed class MarketAvailability
    {
        internal MarketAvailability(HostStock[] hosts, string emptyDetail, int unknownStockCount, AutoDlException partialError)
        {
            Hosts = hosts;
            EmptyDetail = emptyDetail;
            UnknownStockCount = unknownStockCount;
            PartialError = partialError;
        }

        internal HostStock[] Hosts { get; private set; }
        internal string EmptyDetail { get; private set; }
        internal int UnknownStockCount { get; private set; }
        internal AutoDlException PartialError { get; private set; }
    }

    internal sealed class RentalPreviewPrices
    {
        private const int QuoteLifetimeSeconds = 60;
        private readonly Dictionary<string, Quote> quotes = new Dictionary<string, Quote>(StringComparer.Ordinal);
        private DateTime resumeRequestsAt;

        internal bool CanRequest { get { return DateTime.UtcNow >= resumeRequestsAt; } }

        internal bool NeedsQuote(HostStock host)
        {
            return FindQuote(host) == null;
        }

        internal decimal? GetPrice(HostStock host)
        {
            Quote quote = FindQuote(host);
            return quote == null ? null : quote.Amount;
        }

        internal void Remember(HostStock host, decimal? amount)
        {
            quotes[host.Id] = new Quote(host.ListedHourlyPerCard, amount, DateTime.UtcNow.AddSeconds(QuoteLifetimeSeconds));
        }

        internal void DeferRequests(AutoDlException error)
        {
            resumeRequestsAt = error.AuthorizationFailed ? DateTime.MaxValue
                : DateTime.UtcNow.AddSeconds(Math.Max(QuoteLifetimeSeconds, error.RetryAfterSeconds.GetValueOrDefault()));
        }

        private Quote FindQuote(HostStock host)
        {
            Quote quote;
            return quotes.TryGetValue(host.Id, out quote) && quote.ValidUntil > DateTime.UtcNow && quote.ListedRate == host.ListedHourlyPerCard
                ? quote : null;
        }

        private sealed class Quote
        {
            internal readonly decimal? ListedRate;
            internal readonly decimal? Amount;
            internal readonly DateTime ValidUntil;

            internal Quote(decimal? listedRate, decimal? amount, DateTime validUntil)
            {
                ListedRate = listedRate;
                Amount = amount;
                ValidUntil = validUntil;
            }
        }
    }

    internal static class PollBackoff
    {
        internal const int DefaultSeconds = 8;
        internal const int MinimumSeconds = 5;
        internal const int MaximumSeconds = 300;

        internal static int NextSeconds(int interval, int consecutiveFailures, int? retryAfterSeconds)
        {
            int local = (int)Math.Min(MaximumSeconds, interval * Math.Pow(2, Math.Min(consecutiveFailures, 8)));
            return Math.Max(local, retryAfterSeconds.GetValueOrDefault());
        }
    }
}
