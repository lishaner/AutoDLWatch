using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace AutoDLWatch
{
    internal sealed class RegionGroup
    {
        internal RegionGroup(string name, string[] signs)
        {
            Name = name;
            Signs = signs;
        }

        internal string Name { get; private set; }
        internal string[] Signs { get; private set; }

        public override string ToString()
        {
            return Name;
        }
    }

    internal sealed class ExistingInstance
    {
        internal ExistingInstance(string id, string name, string gpu, string location, int cards, string chargeType = "", string status = "",
            decimal? hourlyRate = null, string machineId = "", string machineAlias = "", string startMode = "")
        {
            Id = id;
            Name = name.Length == 0 ? id : name;
            Gpu = gpu;
            Location = location;
            Cards = cards;
            ChargeType = chargeType;
            Status = status;
            HourlyRate = hourlyRate;
            MachineId = machineId ?? "";
            MachineAlias = machineAlias ?? "";
            StartMode = startMode ?? "";
        }

        internal string Id { get; private set; }
        internal string Name { get; private set; }
        internal string Gpu { get; private set; }
        internal string Location { get; private set; }
        internal int Cards { get; private set; }
        internal string ChargeType { get; private set; }
        internal string Status { get; private set; }
        internal decimal? HourlyRate { get; private set; }
        internal string MachineId { get; private set; }
        internal string MachineAlias { get; private set; }
        internal string StartMode { get; private set; }

        public override string ToString()
        {
            return String.Join("  /  ", new[] { Name, Gpu, Location }.Where(part => part.Length > 0));
        }
    }

    internal sealed class ExistingInstanceCheck
    {
        internal ExistingInstanceCheck(ExistingInstance instance, Availability stock, AutoDlException error)
        {
            Instance = instance;
            Stock = stock;
            Error = error;
        }

        internal ExistingInstance Instance { get; private set; }
        internal Availability Stock { get; private set; }
        internal AutoDlException Error { get; private set; }
    }

    internal sealed class AutoDlException : Exception
    {
        internal AutoDlException(string message, bool authorizationFailed = false, bool limited = false, int? retryAfterSeconds = null,
            string code = null, bool dataFormatError = false, bool submissionUncertain = false)
            : base(message)
        {
            AuthorizationFailed = authorizationFailed;
            Limited = limited;
            RetryAfterSeconds = retryAfterSeconds;
            Code = code;
            DataFormatError = dataFormatError;
            SubmissionUncertain = submissionUncertain;
        }

        internal bool AuthorizationFailed { get; private set; }
        internal bool Limited { get; private set; }
        internal int? RetryAfterSeconds { get; private set; }
        internal string Code { get; private set; }
        internal bool DataFormatError { get; private set; }
        internal bool SubmissionUncertain { get; private set; }
    }

    internal sealed partial class AutoDlClient : IDisposable
    {
        private const string BaseUrl = "https://www.autodl.com/api/v1";
        internal const string MarketPage = "https://www.autodl.com/create";
        internal const string InstancePage = "https://www.autodl.com/console/instance/list";

        private readonly HttpClient http;

        internal AutoDlClient()
            : this(new HttpClientHandler
            {
                AllowAutoRedirect = false,
                AutomaticDecompression = DecompressionMethods.Deflate | DecompressionMethods.GZip,
                UseCookies = false
            })
        {
        }

        internal AutoDlClient(HttpMessageHandler handler)
        {
            http = new HttpClient(handler)
            {
                Timeout = TimeSpan.FromSeconds(12),
                MaxResponseContentBufferSize = 4 * 1024 * 1024
            };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("AutoDLWatch/1.0");
            http.DefaultRequestHeaders.Accept.ParseAdd("application/json");
            http.DefaultRequestHeaders.Referrer = new Uri(MarketPage);
            http.DefaultRequestHeaders.CacheControl = new CacheControlHeaderValue { NoCache = true };
        }

        internal static string ReadToken(string pasted)
        {
            string token = (pasted ?? "").Trim();
            if (token.StartsWith("Authorization:", StringComparison.OrdinalIgnoreCase))
                token = token.Substring("Authorization:".Length).Trim();

            if (!Regex.IsMatch(token, @"\A(?:Bearer )?[A-Za-z0-9._~+/=-]{10,4000}\z", RegexOptions.IgnoreCase))
                throw new AutoDlException("请粘贴 AutoDL 网页请求中 Authorization 的值。");
            return token;
        }

        internal async Task<string[]> GetGpuModelsAsync(CancellationToken cancellation)
        {
            var data = await CallAsync("/machine/gpu_type", null, null, cancellation).ConfigureAwait(false);
            return Rows(data).Select(row => Text(row, "gpu_name"))
                .Where(name => name.Length > 0 && !name.StartsWith("CPU", StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }

        internal async Task<string[]> GetRegionGpuModelsAsync(bool subAccount, string token, RegionGroup[] regions,
            CancellationToken cancellation, string[] preferredOrder = null)
        {
            string[] signs = RegionSigns(regions);
            if (signs.Length == 0)
                throw new AutoDlException("没有可查询的市场地区，请刷新型号和地区。");

            object stock = await CallAsync(AccountPath(subAccount, "/machine/region/gpu_type"), token,
                new { region_sign_list = signs }, cancellation).ConfigureAwait(false);
            var models = new List<string>();
            var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var groups = stock as IList;
            if (groups == null)
                throw BadFormat();

            foreach (var item in groups)
            {
                var group = item as IDictionary<string, object>;
                if (group == null)
                    continue;
                foreach (var entry in group)
                {
                    string name = entry.Key ?? "";
                    var counts = entry.Value as IDictionary<string, object>;
                    int? total = counts == null ? null : Number(counts, "total_gpu_num");
                    if (name.Length == 0 || name.StartsWith("CPU", StringComparison.OrdinalIgnoreCase)
                        || !total.HasValue || total.Value <= 0 || !known.Add(name))
                        continue;
                    models.Add(name);
                }
            }
            return (preferredOrder ?? new string[0]).Where(known.Contains).Concat(models)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }

        internal async Task<RegionGroup[]> GetRegionsAsync(CancellationToken cancellation)
        {
            var data = await CallAsync("/region/list", null, null, cancellation).ConfigureAwait(false);
            return Rows(data).Where(row => Text(row, "visible") == "all" && Text(row, "used_for") == "all"
                && Text(row, "region_name").Length > 0 && Text(row, "region_sign").Length > 0)
                .GroupBy(row => Text(row, "region_name"), StringComparer.Ordinal)
                .Select(group => new RegionGroup(group.Key, group.Select(row => Text(row, "region_sign")).Distinct().ToArray()))
                .ToArray();
        }

        internal async Task<MarketAvailability> CheckMarketAsync(bool subAccount, string token, string[] gpus, RegionGroup[] regions,
            int cards, CancellationToken cancellation)
        {
            if (RegionSigns(regions).Length == 0)
                throw new AutoDlException("没有可查询的市场地区，请刷新型号和地区。");
            gpus = (gpus ?? new string[0]).Where(gpu => !String.IsNullOrWhiteSpace(gpu))
                .Select(gpu => gpu.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (gpus.Length == 0)
                throw new AutoDlException("请至少选择一个 GPU 型号。");
            if (cards < 1)
                throw new AutoDlException("提醒卡数必须大于 0。");

            // Read the same host details as Market Data, then apply the monitor's rent rules locally.
            var matches = new Dictionary<string, HostStock>(StringComparer.OrdinalIgnoreCase);
            int unknownStock = 0, statusBlocked = 0, instanceLimit = 0, cardRule = 0;
            bool readAnyBatch = false;
            AutoDlException partialError = null;
            const int modelBatchSize = 12;
            for (int start = 0; start < gpus.Length; start += modelBatchSize)
            {
                if (start > 0)
                    await Task.Delay(250, cancellation).ConfigureAwait(false);
                string[] batch = gpus.Skip(start).Take(modelBatchSize).ToArray();
                MarketDataRow[] rows;
                try
                {
                    rows = await GetMarketDataAsync(subAccount, token, regions, null, cancellation, batch, cards,
                        error => partialError = error).ConfigureAwait(false);
                }
                catch (AutoDlException error)
                {
                    if (!error.DataFormatError)
                        throw;
                    partialError = error;
                    continue;
                }

                readAnyBatch = true;
                foreach (MarketDataRow row in rows)
                {
                    if (!row.IdleCards.HasValue)
                    {
                        unknownStock++;
                        continue;
                    }
                    if (row.IdleCards.Value < cards)
                        continue;

                    switch (row.Restriction)
                    {
                        case RentRestriction.HostStatus: statusBlocked++; break;
                        case RentRestriction.InstanceLimit: instanceLimit++; break;
                        case RentRestriction.CardCount: cardRule++; break;
                        default:
                            HostStock host = row.Host;
                            string key = host.Id.Length > 0 ? "id:" + host.Id
                                : "row:" + host.Gpu + "|" + host.Region + "|" + host.Name;
                            HostStock previous;
                            if (!matches.TryGetValue(key, out previous) || MetadataScore(host) > MetadataScore(previous))
                                matches[key] = host;
                            break;
                    }
                }
            }
            if (!readAnyBatch && partialError != null)
                throw partialError;

            var restrictions = new List<string>();
            if (statusBlocked > 0) restrictions.Add("主机状态限制 " + statusBlocked + " 台");
            if (instanceLimit > 0) restrictions.Add("实例名额已满 " + instanceLimit + " 台");
            if (cardRule > 0) restrictions.Add("起租卡数限制 " + cardRule + " 台");
            string detail = restrictions.Count > 0 ? "空闲卡数达标但受租用限制（" + String.Join("、", restrictions) + "）"
                : unknownStock > 0 ? "暂未确认有符合条件的主机" : "暂无符合条件的主机";
            HostStock[] hosts = matches.Values.OrderBy(host => host.Gpu, StringComparer.OrdinalIgnoreCase)
                .ThenBy(host => host.Region, StringComparer.OrdinalIgnoreCase)
                .ThenBy(host => host.Name, StringComparer.OrdinalIgnoreCase).ToArray();
            return new MarketAvailability(hosts, detail, unknownStock, partialError);
        }

        internal async Task<ExistingInstance[]> GetInstancesAsync(bool subAccount, string token, CancellationToken cancellation)
        {
            var instances = new List<ExistingInstance>();
            var known = new HashSet<string>(StringComparer.Ordinal);
            for (int index = 1; ; index++)
            {
                var page = Map(await CallAsync(AccountPath(subAccount, "/instance"), token, new
                {
                    page_index = index,
                    page_size = 100,
                    status = new string[0],
                    charge_type = new string[0],
                    sub_name = "",
                    unbind_sub_user = false
                }, cancellation).ConfigureAwait(false));

                foreach (var row in Listing(page))
                {
                    string id = Text(row, "uuid");
                    if (id.Length == 0 || !known.Add(id))
                        continue;
                    string machineAlias = Text(row, "machine_alias").Trim();
                    string location = (Text(row, "region_name") + " " + machineAlias).Trim();
                    int cards = Math.Max(1, Number(row, "req_gpu_amount").GetValueOrDefault(1));
                    string chargeType = Text(row, "charge_type");
                    instances.Add(new ExistingInstance(id, Text(row, "name"),
                        FirstText(row, "snapshot_gpu_alias_name", "user_define_gpu_name"), location, cards,
                        chargeType, Text(row, "status"), chargeType == "payg" ? YuanPrice(row, "payg_price") : null,
                        Text(row, "machine_id").Trim(), machineAlias, Text(row, "start_mode").Trim()));
                }
                if (index >= Number(page, "max_page").GetValueOrDefault(index))
                    return instances.ToArray();
            }
        }

        internal async Task<Availability> CheckInstanceAsync(bool subAccount, string token, ExistingInstance instance,
            CancellationToken cancellation)
        {
            string path = AccountPath(subAccount, "/instance/detail") + "?instance_uuid=" + Uri.EscapeDataString(instance.Id);
            var detail = Map(await CallAsync(path, token, null, cancellation).ConfigureAwait(false));
            object data;
            var machine = detail.TryGetValue("machine", out data) ? data as IDictionary<string, object> : null;
            int? idle = machine == null ? null : Number(machine, "gpu_idle_num");
            if (!idle.HasValue)
                return new Availability(null, "暂未读到该实例所在主机的余量");

            int? total = Number(machine, "gpu_number");
            string remark = total.HasValue ? "主机共 " + total.Value + " 张" : "实例所在主机";
            object baseData;
            var baseInfo = machine.TryGetValue("machine_base_info", out baseData)
                ? baseData as IDictionary<string, object> : null;
            object gpuData;
            var gpuInfo = machine.TryGetValue("gpu_type_info", out gpuData)
                ? gpuData as IDictionary<string, object> : null;
            string gpu = gpuInfo == null ? FirstText(machine, "gpu_name") : FirstText(gpuInfo, "gpu_name");
            if (gpu.Length == 0)
                gpu = instance.Gpu;
            long? gpuMemory = LongNumber(machine, "gpu_memory");
            if (!gpuMemory.HasValue && gpuInfo != null)
                gpuMemory = LongNumber(gpuInfo, "memory");
            string chargeType = Text(detail, "charge_type");
            if (chargeType.Length == 0)
                chargeType = instance.ChargeType;
            decimal? price = null;
            if (chargeType == "payg")
            {
                price = YuanPrice(detail, "payg_price");
                if (!price.HasValue)
                {
                    try
                    {
                        string snapshotPath = AccountPath(subAccount, "/instance/snapshot") + "?instance_uuid=" + Uri.EscapeDataString(instance.Id);
                        price = YuanPrice(Map(await CallAsync(snapshotPath, token, null, cancellation).ConfigureAwait(false)), "payg_price");
                    }
                    catch (AutoDlException error)
                    {
                        if (error.AuthorizationFailed || error.Limited)
                            throw;
                    }
                }
            }
            string machineId;
            string machineName;
            ResolveInstanceMachineIdentity(detail, instance, out machineId, out machineName);

            var host = new HostStock(machineId, machineName, gpu,
                FirstText(machine, "region_name"), idle.Value, NonNegativeNumber(machine, "gpu_number"),
                baseInfo == null ? "" : FirstText(baseInfo, "cpu_name"), DecimalNumber(machine, "cpu_per_gpu"),
                LongNumber(machine, "mem_per_gpu"), gpuMemory,
                instanceHourlyTotal: price);
            return new Availability(idle, remark, host);
        }

        private static void ResolveInstanceMachineIdentity(IDictionary<string, object> detail, ExistingInstance instance,
            out string machineId, out string machineName)
        {
            object machineData;
            var machine = detail != null && detail.TryGetValue("machine", out machineData)
                ? machineData as IDictionary<string, object> : null;
            machineId = machine == null ? "" : FirstText(machine, "machine_id", "machine_uuid").Trim();
            if (machineId.Length == 0)
                machineId = detail == null ? "" : Text(detail, "machine_id").Trim();
            if (machineId.Length == 0 && machine != null)
                machineId = FirstText(machine, "id", "uuid").Trim();

            machineName = machine == null ? "" : Text(machine, "machine_alias").Trim();
            if (machineName.Length == 0 && detail != null)
                machineName = Text(detail, "machine_alias").Trim();
            if (machineName.Length == 0 && machineId.Length > 0 && instance != null
                && machineId == instance.MachineId)
                machineName = instance.MachineAlias;
            if (machineName.Length == 0 && machine != null)
                machineName = FirstText(machine, "machine_name", "name").Trim();
        }

        internal async Task<ExistingInstanceCheck[]> CheckInstancesAsync(bool subAccount, string token,
            ExistingInstance[] instances, CancellationToken cancellation)
        {
            ExistingInstance[] selected = instances ?? new ExistingInstance[0];
            var results = new List<ExistingInstanceCheck>(selected.Length);
            const int BatchSize = 4;

            for (int offset = 0; offset < selected.Length; offset += BatchSize)
            {
                cancellation.ThrowIfCancellationRequested();
                ExistingInstance[] batch = selected.Skip(offset).Take(BatchSize).ToArray();
                Task<ExistingInstanceCheck>[] checks = batch.Select(async instance =>
                {
                    try
                    {
                        Availability stock = await CheckInstanceAsync(subAccount, token, instance, cancellation)
                            .ConfigureAwait(false);
                        return new ExistingInstanceCheck(instance, stock, null);
                    }
                    catch (AutoDlException error)
                    {
                        return new ExistingInstanceCheck(instance, null, error);
                    }
                }).ToArray();

                ExistingInstanceCheck[] completed = await Task.WhenAll(checks).ConfigureAwait(false);
                results.AddRange(completed);
                if (completed.Any(result => result.Error != null &&
                    (result.Error.AuthorizationFailed || result.Error.Limited || result.Error.RetryAfterSeconds.HasValue)))
                    break;
            }

            return results.ToArray();
        }

        private static bool CanRent(IDictionary<string, object> row, int idle, int cards, string gpu, string[] signs)
        {
            string sign = Text(row, "region_sign");
            string model = FirstText(row, "gpu_name", "gpu_type_name");
            if ((sign.Length > 0 && !signs.Contains(sign, StringComparer.OrdinalIgnoreCase))
                || (model.Length > 0 && !String.Equals(model, gpu, StringComparison.OrdinalIgnoreCase)))
                return false;
            return GetRentRestriction(row, idle, cards) == RentRestriction.None;
        }

        private static RentRestriction GetRentRestriction(IDictionary<string, object> row, int idle, int cards)
        {
            int? status = Number(row, "on_line");
            if (status >= 3 && status <= 6)
                return RentRestriction.HostStatus;
            int? maxInstances = Number(row, "max_instance_num");
            int? boundInstances = Number(row, "binding_instance_num");
            if (maxInstances.HasValue && boundInstances >= maxInstances)
                return RentRestriction.InstanceLimit;

            string mode = Text(row, "rent_mode");
            int size;
            if (!Int32.TryParse(Regex.Match(mode, @"[0-9]+").Value, out size) || size <= 1 || idle < size)
                return RentRestriction.None;
            bool allowed = mode.StartsWith("Base", StringComparison.Ordinal) ? cards >= size : cards % size == 0;
            return allowed ? RentRestriction.None : RentRestriction.CardCount;
        }

        private static string[] RegionSigns(RegionGroup[] regions)
        {
            return (regions ?? new RegionGroup[0]).Where(region => region != null && region.Signs != null)
                .SelectMany(region => region.Signs).Where(sign => !String.IsNullOrWhiteSpace(sign))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }

        private static HostStock CreateHostStock(IDictionary<string, object> row, string gpu, RegionGroup[] regions, int idle)
        {
            string sign = Text(row, "region_sign");
            string regionName = Text(row, "region_name");
            RegionGroup region = (regions ?? new RegionGroup[0]).FirstOrDefault(group => group != null
                && group.Signs != null && group.Signs.Contains(sign, StringComparer.OrdinalIgnoreCase));
            if (region == null && regionName.Length > 0)
                region = (regions ?? new RegionGroup[0]).FirstOrDefault(group => group != null
                    && String.Equals(group.Name, regionName, StringComparison.OrdinalIgnoreCase));
            if (region == null && String.IsNullOrEmpty(sign) && regionName.Length == 0
                && regions != null && regions.Length == 1)
                region = regions[0];

            object baseData;
            var baseInfo = row.TryGetValue("machine_base_info", out baseData)
                ? baseData as IDictionary<string, object> : null;
            string id = FirstText(row, "machine_id", "machine_uuid", "id", "uuid");
            string name = FirstText(row, "machine_alias", "machine_name", "name");
            return new HostStock(id, name.Length == 0 ? id : name, gpu,
                region == null ? regionName : region.Name, idle, NonNegativeNumber(row, "gpu_number"),
                baseInfo == null ? "" : FirstText(baseInfo, "cpu_name"), DecimalNumber(row, "cpu_per_gpu"),
                LongNumber(row, "mem_per_gpu"), LongNumber(row, "gpu_memory"),
                regionSign: sign, chipVendor: Text(row, "chip_corp"), listedHourlyPerCard: ListedHourlyPrice(row),
                cpuArchitecture: Text(row, "cpu_arch"));
        }

        private static decimal? ListedHourlyPrice(IDictionary<string, object> row)
        {
            decimal? price = YuanPrice(row, "payg_price");
            object data;
            var skus = row.TryGetValue("machine_sku_info", out data) ? data as IList : null;
            if (skus == null)
                return price;
            foreach (var item in skus)
            {
                var sku = item as IDictionary<string, object>;
                if (sku != null && Text(sku, "type") == "payg")
                    return YuanPrice(sku, "current_price") ?? price;
            }
            return price;
        }

        private static decimal? YuanPrice(IDictionary<string, object> row, string name)
        {
            decimal? units = DecimalNumber(row, name);
            return units > 0 ? units / 1000m : null;
        }

        private static int MetadataScore(HostStock host)
        {
            int score = 0;
            if (host.Name.Length > 0) score++;
            if (host.Region.Length > 0) score++;
            if (host.TotalCards.HasValue) score++;
            if (host.CpuModel.Length > 0) score++;
            if (host.CpuPerGpu.HasValue) score++;
            if (host.MemoryPerGpuBytes.HasValue) score++;
            if (host.GpuMemoryBytes.HasValue) score++;
            if (host.ListedHourlyPerCard.HasValue) score++;
            return score;
        }

        private async Task<IDictionary<string, object>> QueryMachinesAsync(bool subAccount, string token, string[] gpus,
            string[] signs, int cards, int page, CancellationToken cancellation, string machineId = null)
        {
            var filters = new Dictionary<string, object>
            {
                { "charge_type", "payg" },
                { "default_order", true },
                { "gpu_idle_num", cards },
                { "gpu_type_name", gpus },
                { "page_index", page },
                { "page_size", 90 },
                { "region_sign_list", signs }
            };
            if (machineId != null)
            {
                filters["machine_id"] = machineId;
                filters["region_sign"] = "";
                filters["page_size"] = 10;
            }
            return Map(await CallAsync(AccountPath(subAccount, "/user/machine/list"), token, filters, cancellation).ConfigureAwait(false));
        }

        private static string AccountPath(bool subAccount, string path)
        {
            return subAccount ? "/sub_user" + path : path;
        }

        private async Task<object> CallAsync(string path, string token, object body, CancellationToken cancellation, bool requireData = true)
        {
            var json = new JavaScriptSerializer { MaxJsonLength = 4 * 1024 * 1024 };
            try
            {
                using (var request = new HttpRequestMessage(body == null ? HttpMethod.Get : HttpMethod.Post, BaseUrl + path))
                {
                    if (token != null)
                        request.Headers.TryAddWithoutValidation("Authorization", ReadToken(token));
                    if (body != null)
                        request.Content = new StringContent(json.Serialize(body), Encoding.UTF8, "application/json");

                    using (var response = await http.SendAsync(request, cancellation).ConfigureAwait(false))
                    {
                        int status = (int)response.StatusCode;
                        if (status == 401 || status == 403)
                            throw ExpiredToken();
                        int? retryAfter = GetRetryAfter(response);
                        if (status == 429)
                            throw new AutoDlException("AutoDL 暂时限制查询频率。", limited: true, retryAfterSeconds: retryAfter ?? 30);
                        if (!response.IsSuccessStatusCode)
                            throw new AutoDlException("AutoDL 请求失败（HTTP " + status + "）。", retryAfterSeconds: retryAfter,
                                code: "HTTP_" + status);

                        string content = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                        var result = Map(json.DeserializeObject(content));
                        string code = Text(result, "code");
                        if (code.Equals("AuthorizeFailed", StringComparison.OrdinalIgnoreCase))
                            throw ExpiredToken();
                        if (code == "429" || code == "TooManyRequests" || code == "RateLimitExceeded")
                            throw new AutoDlException("AutoDL 暂时限制查询频率。", limited: true, retryAfterSeconds: retryAfter ?? 30);
                        object data;
                        if (code != "Success" || (!result.TryGetValue("data", out data) && requireData))
                            throw new AutoDlException("AutoDL 未返回查询数据，请检查网页控制台。", code: code);
                        return data;
                    }
                }
            }
            catch (OperationCanceledException)
            {
                cancellation.ThrowIfCancellationRequested();
                throw new AutoDlException("连接 AutoDL 超时。");
            }
            catch (HttpRequestException)
            {
                throw new AutoDlException("连接 AutoDL 失败，请检查网络。");
            }
            catch (IOException)
            {
                throw new AutoDlException("读取 AutoDL 响应失败，请检查网络。");
            }
            catch (ArgumentException)
            {
                throw BadFormat();
            }
            catch (InvalidOperationException)
            {
                throw BadFormat();
            }
        }

        private static int? GetRetryAfter(HttpResponseMessage response)
        {
            var retry = response.Headers.RetryAfter;
            if (retry == null)
                return null;
            TimeSpan delay = retry.Delta ?? (retry.Date.GetValueOrDefault() - DateTimeOffset.UtcNow);
            return (int)Math.Min(2147483, Math.Max(0, Math.Ceiling(delay.TotalSeconds)));
        }

        private static AutoDlException ExpiredToken()
        {
            return new AutoDlException("AutoDL 拒绝了当前令牌，请重新登录网页并复制 Authorization。", authorizationFailed: true);
        }

        private static AutoDlException BadFormat()
        {
            return new AutoDlException("AutoDL 返回的数据格式与预期不符。", dataFormatError: true);
        }

        private static IDictionary<string, object> Map(object data)
        {
            var map = data as IDictionary<string, object>;
            if (map == null)
                throw BadFormat();
            return map;
        }

        private static IEnumerable<IDictionary<string, object>> Rows(object data)
        {
            var array = data as IList;
            if (array == null)
                throw BadFormat();
            return array.Cast<object>().Select(Map);
        }

        private static IEnumerable<IDictionary<string, object>> Listing(IDictionary<string, object> page)
        {
            object list;
            if (!page.TryGetValue("list", out list))
                throw BadFormat();
            if (list == null)
            {
                int? total = Number(page, "result_total");
                if (!total.HasValue || total.Value == 0)
                    return Enumerable.Empty<IDictionary<string, object>>();
            }
            return Rows(list);
        }

        private static string Text(IDictionary<string, object> row, string name)
        {
            object value;
            return row.TryGetValue(name, out value) && value != null
                ? Convert.ToString(value, CultureInfo.InvariantCulture)
                : "";
        }

        private static string FirstText(IDictionary<string, object> row, params string[] names)
        {
            return names.Select(name => Text(row, name)).FirstOrDefault(value => value.Length > 0) ?? "";
        }

        private static int? Number(IDictionary<string, object> row, string name)
        {
            int number;
            return int.TryParse(Text(row, name), NumberStyles.None, CultureInfo.InvariantCulture, out number)
                ? (int?)number
                : null;
        }

        private static int? NonNegativeNumber(IDictionary<string, object> row, string name)
        {
            int? value = Number(row, name);
            return value.HasValue && value.Value >= 0 ? value : null;
        }

        private static decimal? DecimalNumber(IDictionary<string, object> row, string name)
        {
            decimal number;
            return Decimal.TryParse(Text(row, name), NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture, out number) && number >= 0 ? (decimal?)number : null;
        }

        private static long? LongNumber(IDictionary<string, object> row, string name)
        {
            long number;
            return Int64.TryParse(Text(row, name), NumberStyles.None, CultureInfo.InvariantCulture, out number)
                ? (long?)number : null;
        }

        public void Dispose()
        {
            http.Dispose();
        }
    }
}
