using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace AutoDLWatch
{
    internal sealed class RentalImage
    {
        internal RentalImage(string id, string label)
        {
            Id = id;
            Label = label;
        }

        internal string Id { get; private set; }
        internal string Label { get; private set; }

        public override string ToString()
        {
            return Label;
        }
    }

    internal sealed class StartupQuote
    {
        internal StartupQuote(string instanceId, string instanceName, string gpu, int requiredCards, decimal hourlyTotal)
        {
            InstanceId = instanceId;
            InstanceName = instanceName;
            Gpu = gpu;
            RequiredCards = requiredCards;
            HourlyTotal = hourlyTotal;
        }

        internal string InstanceId { get; private set; }
        internal string InstanceName { get; private set; }
        internal string Gpu { get; private set; }
        internal int RequiredCards { get; private set; }
        internal decimal HourlyTotal { get; private set; }
    }

    internal sealed partial class AutoDlClient
    {
        internal async Task<RentalImage[]> GetRentalImagesAsync(bool subAccount, string token, HostStock host, CancellationToken cancellation)
        {
            string machineId = RentalMachineId(host);
            string chip = host.ChipVendor;
            string arch = host.CpuArchitecture;
            if (chip.Length == 0 || arch.Length == 0)
            {
                var machine = Map(await CallAsync(AccountPath(subAccount, "/machine/detail"), token,
                    new { machine_id = machineId }, cancellation).ConfigureAwait(false));
                chip = Text(machine, "chip_corp");
                arch = Text(machine, "cpu_arch");
            }

            object data = await CallAsync(AccountPath(subAccount, "/image/all"), token, new
            {
                cpu_arch = arch.Length == 0 ? new string[0] : new[] { arch },
                chip_corp = chip.Length == 0 || chip == "cpu" ? new string[0] : new[] { chip }
            }, cancellation).ConfigureAwait(false);
            var images = new List<RentalImage>();
            ReadImageChoices(Rows(data), new string[0], images);
            return images.GroupBy(image => image.Id, StringComparer.Ordinal).Select(group => group.First()).ToArray();
        }

        internal async Task<decimal> GetRentalHourlyQuoteAsync(bool subAccount, string token, HostStock host, int cards,
            CancellationToken cancellation)
        {
            string machineId = RentalMachineId(host);
            if (cards < 1)
                throw new AutoDlException("请输入需要租用的卡数。");

            var machine = Map(await CallAsync(AccountPath(subAccount, "/machine/detail"), token,
                new { machine_id = machineId }, cancellation).ConfigureAwait(false));
            string receivedId = FirstText(machine, "machine_id", "id");
            string region = host.RegionSign.Length == 0 ? Text(machine, "region_sign") : host.RegionSign;
            int? idle = Number(machine, "gpu_idle_num");
            if ((receivedId.Length > 0 && receivedId != machineId) || !idle.HasValue || idle.Value < cards
                || !CanRent(machine, idle.Value, cards, host.Gpu, new[] { region }))
                throw new AutoDlException("该主机的空闲卡或租用条件已变化，请刷新后重新选择。");

            var quote = Map(await CallAsync(AccountPath(subAccount, "/order/price/preview"), token,
                PaygPricePayload(machineId, cards), cancellation).ConfigureAwait(false));
            decimal? listed = YuanPrice(quote, "origin_price");
            if (!listed.HasValue)
                throw new AutoDlException("AutoDL 未返回可确认的租用小时价，请在官网核对。");

            object discounts;
            var entries = quote.TryGetValue("discount_list", out discounts) ? discounts as IList : null;
            if (entries != null)
            {
                foreach (var entry in entries)
                {
                    var row = entry as IDictionary<string, object>;
                    if (row == null || Text(row, "product_type") != "instance" || Text(row, "type") != "member_discount")
                        continue;
                    decimal? origin = YuanPrice(row, "origin_price");
                    decimal? reduction = YuanPrice(row, "total_reduction");
                    if (origin == listed && reduction.HasValue && reduction.Value < listed.Value)
                        return listed.Value - reduction.Value;
                }
            }
            return listed.Value;
        }

        internal async Task<string> SubmitNewRentalAsync(bool subAccount, string token, HostStock host, int cards,
            RentalImage image, decimal confirmedHourlyTotal, CancellationToken cancellation)
        {
            if (image == null || String.IsNullOrWhiteSpace(image.Id))
                throw new AutoDlException("请先选择一个公共镜像。");
            decimal currentPrice = await GetRentalHourlyQuoteAsync(subAccount, token, host, cards, cancellation).ConfigureAwait(false);
            RequireConfirmedQuote(currentPrice, confirmedHourlyTotal);
            string machineId = RentalMachineId(host);

            object data = await SubmitBillingAsync(AccountPath(subAccount, "/order/instance/create/payg"), token, new
            {
                instance_info = new
                {
                    machine_id = machineId,
                    charge_type = "payg",
                    req_gpu_amount = cards,
                    base_image_uuid = image.Id,
                    private_image_uuid = "",
                    reproduction_uuid = "",
                    cg_application_uuid = "",
                    cg_application_info = new { image_name = "", current_version_id = 0, current_version = "", image_id = 0 },
                    instance_name = "",
                    expand_data_disk = 0,
                    reproduction_id = 0
                },
                price_info = PaygPricePayload(machineId, cards)
            }, cancellation).ConfigureAwait(false);
            string id = data as string;
            if (String.IsNullOrWhiteSpace(id))
                throw new AutoDlException("AutoDL 未返回实例编号。请先在官网核对是否已创建，再决定是否重试。");
            return id;
        }

        internal async Task<StartupQuote> GetInstanceStartupQuoteAsync(bool subAccount, string token, ExistingInstance instance,
            CancellationToken cancellation)
        {
            if (instance == null || String.IsNullOrWhiteSpace(instance.Id))
                throw new AutoDlException("请先选择要开机的已有实例。");

            string query = "?instance_uuid=" + Uri.EscapeDataString(instance.Id);
            var detail = Map(await CallAsync(AccountPath(subAccount, "/instance/detail") + query, token, null, cancellation)
                .ConfigureAwait(false));
            string state = Text(detail, "status");
            string chargeType = Text(detail, "charge_type");
            if (state.Length == 0 || chargeType.Length == 0)
            {
                var current = (await GetInstancesAsync(subAccount, token, cancellation).ConfigureAwait(false))
                    .FirstOrDefault(item => item.Id == instance.Id);
                if (current == null)
                    throw new AutoDlException("当前账号已找不到这个实例，请刷新实例列表。");
                if (state.Length == 0)
                    state = current.Status;
                if (chargeType.Length == 0)
                    chargeType = current.ChargeType;
            }
            if (chargeType != "payg")
                throw new AutoDlException("应用内开机适用于按量计费的普通容器实例。");
            if (state != "shutdown")
                throw new AutoDlException("请确认该实例已关机。可以在 AutoDL 实例页查看当前状态。");

            int? cards = Number(detail, "req_gpu_amount");
            object machineData;
            var machine = detail.TryGetValue("machine", out machineData) ? machineData as IDictionary<string, object> : null;
            int? idle = machine == null ? null : Number(machine, "gpu_idle_num");
            if (!cards.HasValue || cards.Value < 1 || !idle.HasValue || idle.Value < cards.Value)
                throw new AutoDlException("目前无法确认该实例所需的卡数，或主机空闲卡不足。");

            var snapshot = Map(await CallAsync(AccountPath(subAccount, "/instance/snapshot") + query, token, null, cancellation)
                .ConfigureAwait(false));
            decimal? price = YuanPrice(snapshot, "payg_price");
            if (!price.HasValue)
                throw new AutoDlException("AutoDL 未返回可确认的实例小时价，请在官网核对。");
            string name = Text(detail, "name");
            string model = FirstText(snapshot, "snapshot_gpu_alias_name", "gpu_name");
            return new StartupQuote(instance.Id, name.Length == 0 ? instance.Name : name,
                model.Length == 0 ? instance.Gpu : model, cards.Value, price.Value);
        }

        internal async Task SubmitInstanceStartupAsync(bool subAccount, string token, ExistingInstance instance, StartupQuote quote,
            CancellationToken cancellation)
        {
            if (quote == null || instance == null || quote.InstanceId != instance.Id)
                throw new AutoDlException("请重新核对并确认要开机的实例。");
            StartupQuote latest = await GetInstanceStartupQuoteAsync(subAccount, token, instance, cancellation).ConfigureAwait(false);
            if (quote.RequiredCards != latest.RequiredCards || !String.Equals(quote.Gpu, latest.Gpu, StringComparison.OrdinalIgnoreCase))
                throw new AutoDlException("实例配置已变更，请重新确认开机。");
            RequireConfirmedQuote(latest.HourlyTotal, quote.HourlyTotal);
            await SubmitBillingAsync(AccountPath(subAccount, "/instance/power_on"), token,
                new { instance_uuid = instance.Id }, cancellation).ConfigureAwait(false);
        }

        private async Task<object> SubmitBillingAsync(string path, string token, object payload, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            try
            {
                return await CallAsync(path, token, payload, cancellation, requireData: false).ConfigureAwait(false);
            }
            catch (AutoDlException error)
            {
                if (error.AuthorizationFailed)
                    throw;
                switch (error.Code)
                {
                    case "MachineGpuNumUpdateFailed":
                        throw new AutoDlException("这台主机的余量刚刚发生变化，请刷新后重新选择。");
                    case "TORecharge":
                        throw new AutoDlException("AutoDL 余额不足，请在官网核对账户余额。");
                    case "TORealName":
                        throw new AutoDlException("AutoDL 要求先完成实名认证，请打开官网处理。");
                    case "OrderUnpaidMoreThanThree":
                        throw new AutoDlException("AutoDL 拒绝了新订单，请先在官网处理未支付订单。");
                }
                throw new AutoDlException("未收到 AutoDL 的明确提交结果。请先在官网核对实例状态，再决定是否重试。",
                    limited: error.Limited, retryAfterSeconds: error.RetryAfterSeconds);
            }
        }

        private static object PaygPricePayload(string machineId, int cards)
        {
            return new
            {
                charge_type = "payg",
                coupon_id_list = new string[0],
                duration = 1,
                expand_data_disk = 0,
                machine_id = machineId,
                num = cards
            };
        }

        private static string RentalMachineId(HostStock host)
        {
            if (host == null || String.IsNullOrWhiteSpace(host.Id))
                throw new AutoDlException("请先选择一个有库存的市场主机。");
            return host.Id;
        }

        private static void RequireConfirmedQuote(decimal currentPrice, decimal confirmedPrice)
        {
            if (confirmedPrice <= 0 || currentPrice > confirmedPrice)
                throw new AutoDlException("小时价已变化，请重新查看报价并确认。");
        }

        private static void ReadImageChoices(IEnumerable<IDictionary<string, object>> nodes, string[] labels, List<RentalImage> images)
        {
            foreach (var node in nodes)
            {
                object label;
                node.TryGetValue("label_name", out label);
                var leaf = label as IDictionary<string, object>;
                if (leaf != null)
                {
                    string id = Text(leaf, "uuid");
                    string runtime = FirstText(leaf, "v", "name");
                    if (id.Length > 0)
                        images.Add(new RentalImage(id, String.Join(" / ", labels.Concat(new[] { runtime }).Where(item => item.Length > 0))));
                }
                else
                {
                    object children;
                    string name = label as string;
                    if (node.TryGetValue("children", out children) && children is IList)
                        ReadImageChoices(Rows(children), labels.Concat(new[] { name ?? "" }).ToArray(), images);
                }
            }
        }
    }
}
