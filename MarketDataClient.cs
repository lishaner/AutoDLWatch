using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace AutoDLWatch
{
    internal sealed class MarketDataRow
    {
        internal MarketDataRow(HostStock host, int? idleCards, RentRestriction restriction = RentRestriction.None)
        {
            if (host == null)
                throw new ArgumentNullException("host");
            Host = host;
            IdleCards = idleCards;
            Restriction = restriction;
        }

        internal HostStock Host { get; private set; }
        internal int? IdleCards { get; private set; }
        internal RentRestriction Restriction { get; private set; }
    }

    internal sealed partial class AutoDlClient
    {
        private const int MarketDataPageSize = 90;

        internal async Task<MarketDataRow[]> GetMarketDataAsync(bool subAccount, string token, RegionGroup[] regions,
            IProgress<int> progress, CancellationToken cancellation, string[] gpus = null, int? rentCards = null,
            Action<AutoDlException> reportPartial = null)
        {
            string[] signs = RegionSigns(regions);
            if (signs.Length == 0)
                throw new AutoDlException("没有可查询的地区，请先选择至少一个地区。");

            string[] selectedGpus = (gpus ?? new string[0])
                .Where(gpu => !String.IsNullOrWhiteSpace(gpu))
                .Select(gpu => gpu.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            var selectedGpuNames = new HashSet<string>(selectedGpus, StringComparer.OrdinalIgnoreCase);

            if (progress != null)
                progress.Report(0);

            var results = new List<MarketDataRow>();
            var machineIndexes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var fallbackPageSignatures = new HashSet<string>(StringComparer.Ordinal);

            for (int pageNumber = 1; ; pageNumber++)
            {
                cancellation.ThrowIfCancellationRequested();
                IDictionary<string, object> page;
                IDictionary<string, object>[] machines;
                try
                {
                    page = await QueryMachinesAsync(subAccount, token, selectedGpus, signs,
                        0, pageNumber, cancellation).ConfigureAwait(false);
                    cancellation.ThrowIfCancellationRequested();
                    machines = Listing(page).ToArray();
                }
                catch (AutoDlException error)
                {
                    if (reportPartial == null || !error.DataFormatError || pageNumber == 1)
                        throw;
                    reportPartial(error);
                    break;
                }

                int? maximumPage = Number(page, "max_page");
                int? resultTotal = Number(page, "result_total");
                if (!maximumPage.HasValue && !resultTotal.HasValue && machines.Length >= MarketDataPageSize
                    && !fallbackPageSignatures.Add(PageSignature(machines)))
                    throw new AutoDlException("平台多次返回了同一页，查询未完成。请稍后重试或缩小地区范围。");

                foreach (IDictionary<string, object> machine in machines)
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (!IsInSelectedRegions(machine, signs, regions))
                        continue;

                    string gpu = FirstText(machine, "gpu_name", "gpu_type_name");
                    if (selectedGpus.Length > 0 && !selectedGpuNames.Contains(gpu))
                        continue;

                    int? idleCards = Number(machine, "gpu_idle_num");
                    var host = CreateHostStock(machine, gpu, regions, idleCards.GetValueOrDefault());
                    RentRestriction restriction = rentCards.HasValue && idleCards >= rentCards
                        ? GetRentRestriction(machine, idleCards.Value, rentCards.Value) : RentRestriction.None;
                    var row = new MarketDataRow(host, idleCards, restriction);

                    if (host.Id.Length == 0)
                    {
                        results.Add(row);
                        continue;
                    }

                    int existingIndex;
                    if (!machineIndexes.TryGetValue(host.Id, out existingIndex))
                    {
                        machineIndexes.Add(host.Id, results.Count);
                        results.Add(row);
                        continue;
                    }

                    MarketDataRow existing = results[existingIndex];
                    int score = MetadataScore(host) + (idleCards.HasValue ? 1 : 0);
                    int existingScore = MetadataScore(existing.Host) + (existing.IdleCards.HasValue ? 1 : 0);
                    if (score > existingScore)
                        results[existingIndex] = row;
                }

                if (progress != null)
                    progress.Report(results.Count);

                if (maximumPage.HasValue)
                {
                    if (pageNumber >= Math.Max(1, maximumPage.Value))
                        break;
                }
                else if (resultTotal.HasValue)
                {
                    int totalPages = (int)Math.Ceiling(Math.Max(0, resultTotal.Value) / (double)MarketDataPageSize);
                    if (pageNumber >= Math.Max(1, totalPages))
                        break;
                }
                else if (machines.Length < MarketDataPageSize)
                    break;

                await Task.Delay(250, cancellation).ConfigureAwait(false);
            }

            return results.ToArray();
        }

        private static string PageSignature(IEnumerable<IDictionary<string, object>> machines)
        {
            return String.Join("\u001e", machines.Select(machine => String.Join("\u001f", new[]
            {
                FirstText(machine, "machine_id", "machine_uuid", "id", "uuid"),
                FirstText(machine, "gpu_name", "gpu_type_name"),
                FirstText(machine, "region_sign", "region_name"),
                FirstText(machine, "machine_alias", "machine_name", "name"),
                Text(machine, "gpu_idle_num"),
                Text(machine, "payg_price")
            })));
        }

        private static bool IsInSelectedRegions(IDictionary<string, object> machine, string[] signs, RegionGroup[] regions)
        {
            string sign = Text(machine, "region_sign");
            if (sign.Length > 0)
                return signs.Contains(sign, StringComparer.OrdinalIgnoreCase);

            string name = Text(machine, "region_name");
            if (name.Length == 0)
                return true;

            return (regions ?? new RegionGroup[0]).Any(region => region != null
                && String.Equals(region.Name, name, StringComparison.OrdinalIgnoreCase));
        }
    }
}
