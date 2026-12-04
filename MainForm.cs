using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Security;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AutoDLWatch
{
    internal sealed class MainForm : Form, IMessageFilter
    {
        private const int WmLeftButtonDown = 0x0201;
        private const int WmRightButtonDown = 0x0204;
        private const int WmMiddleButtonDown = 0x0207;
        private static readonly Color Ink = Color.FromArgb(22, 37, 50);
        private static readonly Color Muted = Color.FromArgb(76, 94, 109);
        private static readonly Color Accent = Color.FromArgb(12, 102, 104);
        private static readonly Color Warning = Color.FromArgb(139, 69, 22);

        private readonly AutoDlClient api;
        private readonly SettingsStore store;
        private readonly int layoutDpi;
        private readonly TextBox token = new TextBox { UseSystemPasswordChar = true, MaxLength = 4096, AccessibleName = "AutoDL 网页令牌" };
        private readonly CheckBox remember = Check("记住令牌");
        private readonly CheckBox subAccount = Check("子账号");
        private readonly CheckBox marketEnabled = Check("监控市场");
        private readonly CheckBox existingEnabled = Check("监控已有实例");
        private readonly CheckBox noGpuStartup = Check("无卡开机");
        private readonly MultiSelectButton gpu;
        private readonly MultiSelectButton region;
        private readonly StockTree stockTree;
        private readonly MarketDataPage marketDataPage;
        private readonly TabControl queryTabs = new TabControl { Name = "queryTabs" };
        private readonly TabPage stockTab = new TabPage("库存结果") { UseVisualStyleBackColor = true };
        private readonly TabPage ownedTab = new TabPage("已有实例") { UseVisualStyleBackColor = true };
        private readonly ListView ownedInstances = new ListView
        {
            Name = "ownedInstances", View = View.Details, FullRowSelect = true, MultiSelect = true,
            HideSelection = false, ShowItemToolTips = true, HeaderStyle = ColumnHeaderStyle.Nonclickable
        };
        private readonly Label ownedHint = MessageLabel();
        private readonly MultiSelectButton existing;
        private readonly NumericUpDown marketCards = NumberBox(1, 64, "租用卡数");
        private readonly NumericUpDown existingCards = NumberBox(1, 64, "提醒卡数");
        private readonly NumericUpDown seconds = NumberBox(PollBackoff.MinimumSeconds, PollBackoff.MaximumSeconds, "轮询间隔秒数");
        private readonly Label status = MessageLabel();
        private readonly Label marketResult = MessageLabel();
        private readonly Label existingResult = MessageLabel();
        private readonly Label lastMatch = MessageLabel();
        private readonly Label modelHint = MessageLabel();
        private readonly Label accountStatus = MessageLabel();
        private readonly System.Windows.Forms.Timer regionDebounce = new System.Windows.Forms.Timer { Interval = 300 };
        private readonly TaskbarAlert taskbarAlert;
        private readonly Button start;
        private readonly Button pause;
        private readonly Button refreshCatalog;
        private readonly Button refreshInstances;
        private readonly Button rentAndStart;
        private readonly Button startExisting;

        private RegionGroup[] regions = new RegionGroup[0];
        private string[] modelCatalog = new string[0];
        private ExistingInstance[] existingInstances = new ExistingInstance[0];
        private int existingDefaultCards = 1;
        private CancellationTokenSource operation;
        private CancellationTokenSource regionLookup;
        private CancellationTokenSource accountOperation;
        private bool needsRegionModels;
        private bool polling;
        private bool exiting;
        private bool wasMinimized;
        private bool latestRoundHasStock;

        internal MainForm(AutoDlClient api, SettingsStore store)
        {
            this.api = api;
            this.store = store;
            string tokenWarning;
            string savedToken = store.LoadToken(out tokenWarning);

            Text = "AutoDL 库存提醒";
            Icon = System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? SystemIcons.Application;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            Font = new Font("Microsoft YaHei UI", 9F);
            BackColor = Color.FromArgb(242, 245, 247);
            ForeColor = Ink;
            using (Graphics graphics = CreateGraphics())
                layoutDpi = (int)Math.Round(graphics.DpiX);
            gpu = new MultiSelectButton("勾选 GPU 型号", "个型号", null, layoutDpi) { Name = "gpuChoices", AccessibleName = "GPU 型号" };
            region = new MultiSelectButton("勾选地区", "个地区", "全部地区", layoutDpi) { Name = "regionChoices", AccessibleName = "租用地区" };
            existing = new MultiSelectButton("勾选已有实例", "个实例", "全部实例", layoutDpi, StringComparer.Ordinal)
                { Name = "existingChoices", AccessibleName = "勾选已有实例" };
            stockTree = new StockTree(layoutDpi) { Name = "matchingHosts", AccessibleName = "符合条件的主机",
                AccessibleDescription = "按住 Ctrl 可多选，点左侧加号展开配置" };
            lastMatch.Name = "lastStock";
            modelHint.Name = "modelHint";
            status.Name = "pollStatus";
            accountStatus.Name = "accountStatus";
            existingResult.Name = "existingStockResult";

            token.Text = savedToken;
            remember.Checked = savedToken.Length > 0;
            marketEnabled.Checked = true;
            SetNumber(marketCards, 1);
            SetNumber(existingCards, 1);
            SetNumber(seconds, PollBackoff.DefaultSeconds);
            SetRow(marketResult, "待查询");
            SetRow(existingResult, "未启用");

            start = ActionButton("开始监控", async () => await StartAsync(), 100);
            start.Name = "startMonitoring";
            start.BackColor = Accent;
            start.ForeColor = Color.White;
            start.FlatStyle = FlatStyle.Flat;
            start.FlatAppearance.BorderSize = 0;
            pause = ActionButton("暂停", PauseMonitoring, 70);
            pause.Name = "pauseMonitoring";
            refreshCatalog = ActionButton("刷新型号和地区", async () => await RefreshCatalogAsync(), 116);
            refreshInstances = ActionButton("读取实例", async () => await RefreshInstancesAsync(), 84);
            rentAndStart = ActionButton("租用并开机…", async () => await OpenRentalAsync(), 104);
            rentAndStart.Name = "rentAndStart";
            startExisting = ActionButton("开机…", async () => await OpenExistingStartupAsync(), 75);
            startExisting.Name = "startExisting";
            noGpuStartup.Name = "noGpuStartup";
            AcceptButton = start;

            marketDataPage = new MarketDataPage(api, () => token.Text, () => subAccount.Checked, layoutDpi);
            taskbarAlert = new TaskbarAlert(this);
            BuildLayout();
            regionDebounce.Tick += async (sender, args) => await RefreshRegionGpuChoicesAsync();
            region.SelectionChanged += (sender, args) => RequestRegionModelRefresh();
            stockTree.SelectionChanged += (sender, args) => UpdateBillingButtons();
            queryTabs.SelectedIndexChanged += (sender, args) =>
            {
                ClearActionSelection();
                UpdateBillingButtons();
            };
            marketEnabled.CheckedChanged += async (sender, args) =>
            {
                SetRow(marketResult, marketEnabled.Checked ? "待查询" : "未启用");
                UpdateControls();
                if (marketEnabled.Checked && regions.Length == 0)
                    await RefreshCatalogAsync();
                else
                    RequestRegionModelRefresh();
            };
            existingEnabled.CheckedChanged += (sender, args) =>
            {
                SetRow(existingResult, existingEnabled.Checked ? "待查询" : "未启用");
                UpdateControls();
            };
            existing.SelectionChanged += (sender, args) => UpdateExistingReminderDefault();
            ownedInstances.SelectedIndexChanged += (sender, args) => UpdateBillingButtons();
            ownedInstances.MouseDown += (sender, args) =>
            {
                if (ownedInstances.HitTest(args.Location).Item == null)
                    ClearActionSelection();
            };
            noGpuStartup.CheckedChanged += (sender, args) => UpdateBillingButtons();
            token.TextChanged += (sender, args) => AccountChanged();
            subAccount.CheckedChanged += (sender, args) => AccountChanged();
            remember.CheckedChanged += (sender, args) =>
            {
                if (!remember.Checked)
                    SaveRememberedToken(null);
            };
            Shown += async (sender, args) =>
            {
                if (marketEnabled.Checked && tokenWarning == null)
                    await RefreshCatalogAsync();
            };
            SetStatus(tokenWarning ?? "待启动。最小化后继续监控。", tokenWarning != null);
            UpdateControls();
            Application.AddMessageFilter(this);
        }

        private void BuildLayout()
        {
            SuspendLayout();
            var pages = new TabControl { Name = "workspaceTabs", Dock = DockStyle.Fill,
                Padding = new Point(Pixels(13), Pixels(4)) };
            var monitoringTab = new TabPage("库存监控") { BackColor = BackColor };
            var marketDataTab = new TabPage("市场数据") { Name = "marketDataTab", BackColor = BackColor };
            marketDataTab.Controls.Add(marketDataPage);
            pages.TabPages.AddRange(new[] { monitoringTab, marketDataTab });
            pages.SelectedIndexChanged += (sender, args) =>
            {
                bool viewingMonitor = pages.SelectedTab == monitoringTab;
                AcceptButton = viewingMonitor ? start : null;
                if (!viewingMonitor)
                    ClearActionSelection();
                UpdateBillingButtons();
            };
            Controls.Add(pages);

            var viewport = new Panel { Name = "monitorViewport", Dock = DockStyle.Fill, AutoScroll = true };
            var root = Grid(5, Stretch());
            root.Dock = DockStyle.Top;
            root.Padding = Spacing(18, 12, 18, 4);
            viewport.Controls.Add(root);
            monitoringTab.Controls.Add(viewport);
            var footer = Grid(4, Stretch());
            footer.Dock = DockStyle.Bottom;
            footer.Padding = Spacing(18, 3, 18, 8);
            monitoringTab.Controls.Add(footer);

            var header = Grid(1, Stretch(), Fit());
            header.Margin = Spacing(0, 0, 0, 9);
            header.Controls.Add(new Label
            {
                Text = Text,
                AutoSize = true,
                Font = new Font(Font.FontFamily, 18F, FontStyle.Bold),
                Anchor = AnchorStyles.Left,
                Margin = Padding.Empty
            }, 0, 0);
            var links = Row(PageLink("租用页", AutoDlClient.MarketPage), PageLink("实例页", AutoDlClient.InstancePage),
                NavigationLink("联系作者", ShowAuthorContact));
            links.WrapContents = false;
            header.Controls.Add(links, 1, 0);
            root.Controls.Add(header, 0, 0);

            var credentials = Grid(1, Stretch(), Fit());
            StretchField(token, 8);
            credentials.Controls.Add(token, 0, 0);
            credentials.Controls.Add(ActionButton("获取方式", ShowTokenHelp, 80), 1, 0);
            var tokenOptions = Row(remember, subAccount);
            tokenOptions.WrapContents = false;
            root.Controls.Add(Section("AutoDL 网页令牌", credentials, tokenOptions), 0, 1);

            StretchField(gpu, 10);
            StretchField(region, 10);
            StretchField(existing, 11);
            foreach (NumericUpDown number in new[] { marketCards, existingCards, seconds })
            {
                number.Width = Pixels(60);
                number.Margin = Spacing(0, 0, 9, 0);
                number.Anchor = AnchorStyles.Left;
            }
            refreshCatalog.Margin = Padding.Empty;
            startExisting.Margin = Padding.Empty;

            var market = Grid(1, Fit(), Stretch(53), Fit(), Stretch(47), Fit(), Fit(), Fit());
            market.Controls.AddRange(new Control[] { Caption("地区"), region, Caption("型号"), gpu,
                Caption("卡数"), marketCards, refreshCatalog });
            var marketOptions = Grid(2, Stretch());
            marketOptions.Controls.Add(market, 0, 0);
            modelHint.Margin = Spacing(0, 3, 0, 0);
            modelHint.MinimumSize = new Size(0, Pixels(20));
            marketOptions.RowStyles[1] = new RowStyle(SizeType.Absolute, modelHint.MinimumSize.Height + modelHint.Margin.Vertical);
            modelHint.Visible = false;
            marketOptions.Controls.Add(modelHint, 0, 1);
            root.Controls.Add(Section("租用新实例 · 按量计费", marketOptions, marketEnabled), 0, 2);

            var instances = Grid(1, Stretch(), Fit(), Fit(), Fit(), Fit());
            var powerOptions = Grid(2, Fit());
            powerOptions.Controls.Add(startExisting, 0, 0);
            noGpuStartup.Margin = Spacing(0, 4, 0, 0);
            powerOptions.Controls.Add(noGpuStartup, 0, 1);
            instances.Controls.AddRange(new Control[] { existing, Caption("提醒卡数"), existingCards, refreshInstances, powerOptions });
            root.Controls.Add(Section("已有容器实例", instances, existingEnabled), 0, 3);

            foreach (Label label in new[] { status, marketResult, existingResult, lastMatch })
                label.MinimumSize = new Size(0, Pixels(23));
            var results = Grid(2, Fit(), Stretch());
            results.Name = "resultsGrid";
            results.Controls.AddRange(new Control[] { Caption("新租用"), marketResult, Caption("已有实例"), existingResult });
            var inventory = Grid(2, Stretch());
            inventory.AutoSize = false;
            inventory.Padding = Spacing(4, 3, 4, 3);
            inventory.RowStyles[1] = new RowStyle(SizeType.Percent, 100F);
            inventory.Controls.Add(results, 0, 0);
            stockTree.Dock = DockStyle.Fill;
            stockTree.Margin = Spacing(0, 5, 0, 0);
            stockTree.Visible = false;
            inventory.Controls.Add(stockTree, 0, 1);
            stockTab.Controls.Add(inventory);

            ownedHint.Text = "点「读取实例」查看账号里的普通容器。";
            ownedHint.Padding = Spacing(10, 0, 10, 0);
            ownedInstances.Dock = DockStyle.Fill;
            ownedInstances.Visible = false;
            ownedInstances.Columns.Add("实例名称", Pixels(124));
            ownedInstances.Columns.Add("小时价", Pixels(106));
            ownedInstances.Columns.Add("GPU / 卡数", Pixels(100));
            ownedInstances.Columns.Add("地区 / 主机", Pixels(86));
            ownedInstances.Columns.Add("状态", Pixels(58));
            ownedTab.Padding = Spacing(4, 4, 4, 4);
            ownedTab.Controls.Add(ownedInstances);
            ownedTab.Controls.Add(ownedHint);

            queryTabs.Dock = DockStyle.Top;
            queryTabs.Height = Pixels(176);
            queryTabs.Margin = Padding.Empty;
            queryTabs.TabPages.AddRange(new[] { stockTab, ownedTab });
            rentAndStart.Margin = Padding.Empty;
            var rentSlot = new Panel { Size = rentAndStart.GetPreferredSize(Size.Empty), Margin = Padding.Empty };
            rentAndStart.Dock = DockStyle.Fill;
            rentSlot.Controls.Add(rentAndStart);
            root.Controls.Add(Section("最近查询", queryTabs, rentSlot), 0, 4);

            seconds.Margin = Spacing(0, 4, 8, 0);
            var actions = Row(Caption("轮询间隔", 7), seconds, Caption("秒", 7), start, pause);
            actions.Margin = Spacing(0, 1, 0, 4);
            footer.Controls.Add(actions, 0, 0);
            footer.Controls.Add(status, 0, 1);
            footer.Controls.Add(lastMatch, 0, 2);
            accountStatus.MinimumSize = new Size(0, Pixels(23));
            footer.RowStyles[3] = new RowStyle(SizeType.Absolute, accountStatus.MinimumSize.Height);
            accountStatus.Visible = false;
            footer.Controls.Add(accountStatus, 0, 3);

            Rectangle working = Screen.FromPoint(Cursor.Position).WorkingArea;
            int width = Math.Min(Pixels(778), Math.Max(Pixels(280), working.Width - Pixels(28)));
            int heightLimit = Math.Max(Pixels(200), working.Height - Pixels(45));
            ClientSize = new Size(width, heightLimit);
            ResumeLayout(true);
            Size pageArea = pages.DisplayRectangle.Size;
            int tabHeight = Math.Max(0, pages.Height - pageArea.Height);
            int tabWidth = Math.Max(0, pages.Width - pageArea.Width);
            ClientSize = new Size(width, Math.Min(heightLimit, root.Height + footer.Height + tabHeight + Pixels(18)));
            MinimumSize = SizeFromClientSize(new Size(Math.Min(width, Pixels(620) + tabWidth),
                Math.Min(ClientSize.Height, Pixels(310) + tabHeight)));
            Location = new Point(working.Left + Math.Max(0, (working.Width - Width) / 2),
                working.Top + Math.Max(0, (working.Height - Height) / 2));
        }

        private Task RefreshCatalogAsync()
        {
            return RunOperationAsync(async cancellation =>
            {
                SetStatus("正在加载型号和地区…");
                await LoadCatalogAsync(cancellation);
                SetStatus("目录已更新。选择监控目标后点击开始。");
            });
        }

        private async Task LoadCatalogAsync(CancellationToken cancellation)
        {
            string[] selectedGpus = gpu.Selected;
            string[] selectedAreas = region.Selected;
            string[] models = await api.GetGpuModelsAsync(cancellation);
            RegionGroup[] availableRegions = await api.GetRegionsAsync(cancellation);
            cancellation.ThrowIfCancellationRequested();
            if (models.Length == 0 || availableRegions.Length == 0)
                throw new AutoDlException("AutoDL 当前未返回可用的型号或地区。");

            regions = availableRegions;
            modelCatalog = models;
            marketDataPage.SetRegions(availableRegions);
            marketDataPage.SetModelCatalog(models);
            string[] names = regions.Select(item => item.Name).ToArray();
            region.SetChoices(names, selectedAreas);
            gpu.SetChoices(models, selectedGpus);
            RequestRegionModelRefresh();
        }

        private void AccountChanged()
        {
            marketDataPage.ResetAccount();
            ClearActionSelection();
            stockTree.ShowStock(new HostStock[0], new ExistingInstanceCheck[0]);
            stockTree.Visible = false;
            existingInstances = new ExistingInstance[0];
            existing.SetChoices(null, null);
            existingDefaultCards = 1;
            SetNumber(existingCards, existingDefaultCards);
            ownedInstances.Items.Clear();
            ownedInstances.Visible = false;
            ownedHint.Text = "点「读取实例」查看账号里的普通容器。";
            ownedHint.Visible = true;
            SetRow(marketResult, marketEnabled.Checked ? "待查询" : "未启用");
            SetRow(existingResult, existingEnabled.Checked ? "待查询" : "未启用");
            RequestRegionModelRefresh();
            UpdateControls();
        }

        private RegionGroup[] SelectedRegions()
        {
            var selected = new HashSet<string>(region.Selected, StringComparer.OrdinalIgnoreCase);
            return regions.Where(group => selected.Contains(group.Name)).ToArray();
        }

        private void RequestRegionModelRefresh()
        {
            StopRegionModelRefresh();
            needsRegionModels = marketEnabled.Checked && regions.Length > 0;
            if (!needsRegionModels)
                SetModelHint("");
            else if (!exiting && operation == null && accountOperation == null)
            {
                SetModelHint("正在按地区更新 GPU 型号…");
                regionDebounce.Start();
            }
            if (!exiting)
                UpdateControls();
        }

        private void StopRegionModelRefresh()
        {
            regionDebounce.Stop();
            var pending = regionLookup;
            regionLookup = null;
            if (pending != null)
                pending.Cancel();
        }

        private async Task RefreshRegionGpuChoicesAsync()
        {
            regionDebounce.Stop();
            if (exiting || operation != null || accountOperation != null || !needsRegionModels)
                return;

            needsRegionModels = false;
            RegionGroup[] selectedRegions = SelectedRegions();
            if (selectedRegions.Length == 0)
            {
                gpu.SetChoices(new string[0], gpu.Selected);
                SetModelHint("请选择至少一个地区。");
                UpdateControls();
                return;
            }

            string authorization;
            try
            {
                authorization = AutoDlClient.ReadToken(token.Text);
            }
            catch (AutoDlException)
            {
                gpu.SetChoices(modelCatalog, gpu.Selected);
                SetModelHint("粘贴网页令牌后，型号列表会随地区更新。");
                UpdateControls();
                return;
            }

            var source = new CancellationTokenSource();
            regionLookup = source;
            UpdateControls();
            try
            {
                string[] options = await api.GetRegionGpuModelsAsync(subAccount.Checked, authorization, selectedRegions,
                    source.Token, modelCatalog);
                source.Token.ThrowIfCancellationRequested();
                gpu.SetChoices(options, gpu.Selected);
                SetModelHint(options.Length == 0 ? "所选地区暂无已上架的 GPU 型号。" : "");
            }
            catch (OperationCanceledException)
            {
            }
            catch (AutoDlException error)
            {
                if (!source.IsCancellationRequested)
                    SetModelHint("地区型号读取失败。 " + error.Message, true);
            }
            finally
            {
                if (regionLookup == source)
                {
                    regionLookup = null;
                    if (!exiting)
                        UpdateControls();
                }
                source.Dispose();
            }
        }

        private void SetModelHint(string text, bool caution = false)
        {
            SetRow(modelHint, text, caution: caution);
            modelHint.Visible = text.Length > 0;
        }

        private Task RefreshInstancesAsync()
        {
            bool enableMonitoring = !polling;
            return RunAccountActionAsync(async (authorization, useSubAccount, cancellation) =>
            {
                SetAccountStatus("正在读取当前账号的普通容器实例…");
                var list = await LoadInstancesAsync(useSubAccount, authorization, cancellation);
                queryTabs.SelectedTab = ownedTab;
                if (list.Length == 0)
                {
                    SetAccountStatus("当前账号没有可读取的普通容器实例。");
                    return;
                }
                if (enableMonitoring)
                    existingEnabled.Checked = true;
                SetAccountStatus("已读取 " + list.Length + " 个实例。下方选择开机目标，按住 Ctrl 可选多台。");
            });
        }

        private async Task<ExistingInstance[]> LoadInstancesAsync(bool useSubAccount, string authorization, CancellationToken cancellation)
        {
            ExistingInstance[] list = await api.GetInstancesAsync(useSubAccount, authorization, cancellation);
            cancellation.ThrowIfCancellationRequested();
            string[] monitoredIds = existing.Selected;
            if (existingInstances.Length == 0 && list.Length == 1)
                monitoredIds = new[] { list[0].Id };
            var labels = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var group in list.GroupBy(item => item.ToString(), StringComparer.OrdinalIgnoreCase))
            {
                bool duplicate = group.Count() > 1;
                foreach (ExistingInstance item in group)
                    labels.Add(item.Id, duplicate ? item.ToString() + "  /  " + item.Id : group.Key);
            }
            existingInstances = list;
            existing.SetChoices(list.Select(item => item.Id), monitoredIds, id => labels[id]);
            UpdateExistingReminderDefault();

            ownedInstances.BeginUpdate();
            try
            {
                ownedInstances.Items.Clear();
                foreach (ExistingInstance item in list)
                {
                    var row = new ListViewItem(item.Name) { Tag = item, ToolTipText = labels[item.Id] };
                    row.SubItems.Add(OwnedHourlyRate(item.HourlyRate));
                    row.SubItems.Add(item.Gpu.Length == 0 ? "—" : item.Gpu + " × " + item.Cards);
                    row.SubItems.Add(item.Location.Length == 0 ? "—" : item.Location);
                    row.SubItems.Add(InstanceStatus(item.Status));
                    ownedInstances.Items.Add(row);
                }
                ownedInstances.Visible = list.Length > 0;
                ownedHint.Text = "当前账号没有普通容器实例。";
                ownedHint.Visible = list.Length == 0;
            }
            finally
            {
                ownedInstances.EndUpdate();
            }
            return list;
        }

        private ExistingInstance[] SelectedExistingInstances()
        {
            var ids = new HashSet<string>(existing.Selected, StringComparer.Ordinal);
            return existingInstances.Where(item => ids.Contains(item.Id)).ToArray();
        }

        private void UpdateExistingReminderDefault()
        {
            bool useDefault = existingCards.Value == existingDefaultCards;
            var selected = SelectedExistingInstances();
            existingDefaultCards = selected.Length == 1 ? Math.Min(selected[0].Cards, (int)existingCards.Maximum) : 1;
            if (useDefault)
                SetNumber(existingCards, existingDefaultCards);
        }

        private ExistingInstance[] SelectedStartupInstances()
        {
            if (queryTabs.SelectedTab == stockTab && stockTree.Visible)
                return stockTree.SelectedExistingInstances;
            if (queryTabs.SelectedTab != ownedTab || !ownedInstances.Visible)
                return new ExistingInstance[0];
            return ownedInstances.SelectedItems.Cast<ListViewItem>()
                .Select(row => (ExistingInstance)row.Tag).ToArray();
        }

        private void ClearActionSelection()
        {
            ownedInstances.SelectedIndices.Clear();
            stockTree.ClearSelection();
        }

        bool IMessageFilter.PreFilterMessage(ref Message message)
        {
            if (message.Msg == WmLeftButtonDown || message.Msg == WmRightButtonDown || message.Msg == WmMiddleButtonDown)
            {
                var target = Control.FromChildHandle(message.HWnd);
                if (target != null && target.FindForm() == this &&
                    target != ownedInstances && target != stockTree && target != startExisting
                    && target != noGpuStartup && target != rentAndStart)
                    ClearActionSelection();
            }
            return false;
        }

        private static string OwnedHourlyRate(decimal? rate)
        {
            return rate.HasValue ? "¥" + rate.Value.ToString("0.###") + "/小时" : "—";
        }

        private static string InstanceStatus(string state)
        {
            switch (state)
            {
                case "running": return "运行中";
                case "shutdown": return "已关机";
                case "starting": return "开机中";
                case "shutting_down": return "关机中";
                case "creating": return "创建中";
                default: return String.IsNullOrEmpty(state) ? "未知" : state;
            }
        }

        private Task StartAsync()
        {
            return RunOperationAsync(async cancellation =>
            {
                if (!marketEnabled.Checked && !existingEnabled.Checked)
                    throw new AutoDlException("请至少勾选一项监控。");

                string authorization = AutoDlClient.ReadToken(token.Text);
                string[] models = new string[0];
                RegionGroup[] selectedRegions = new RegionGroup[0];
                if (marketEnabled.Checked)
                {
                    if (regions.Length == 0)
                        await LoadCatalogAsync(cancellation);
                    selectedRegions = SelectedRegions();
                    if (selectedRegions.Length == 0)
                        throw new AutoDlException("请至少勾选一个租用地区。");
                    models = gpu.Selected;
                    if (models.Length == 0)
                        throw new AutoDlException("请至少勾选一个要租用的 GPU 型号。");
                }

                bool watchExisting = existingEnabled.Checked;
                if (watchExisting && existing.Selected.Length == 0)
                    throw new AutoDlException("请点击「读取实例」，再勾选要监控的已有实例。");

                cancellation.ThrowIfCancellationRequested();
                queryTabs.SelectedTab = stockTab;
                bool tokenSaved = SaveRememberedToken(authorization);
                await PollAsync(authorization, models, selectedRegions, watchExisting, (int)seconds.Value,
                    (int)marketCards.Value, subAccount.Checked, tokenSaved, cancellation);
            }, monitor: true);
        }

        private async Task PollAsync(string authorization, string[] models, RegionGroup[] selectedRegions, bool watchExisting,
            int interval, int marketMinimum, bool useSubAccount, bool tokenSaved, CancellationToken cancellation)
        {
            bool watchMarket = models.Length > 0;
            var rentalPrices = new RentalPreviewPrices();
            Task pricing = Task.FromResult(false);
            int failures = 0;
            while (true)
            {
                cancellation.ThrowIfCancellationRequested();
                var current = watchExisting ? SelectedExistingInstances() : new ExistingInstance[0];
                int existingMinimum = (int)existingCards.Value;
                SetStatus("正在查询 AutoDL…");
                MarketAvailability marketStock = null;
                AutoDlException marketError = null;
                if (watchMarket)
                {
                    try
                    {
                        marketStock = await api.CheckMarketAsync(useSubAccount, authorization, models, selectedRegions, marketMinimum, cancellation);
                        marketError = marketStock.PartialError;
                    }
                    catch (AutoDlException error)
                    {
                        marketError = error;
                    }
                }

                bool haltRound = marketError != null && (marketError.AuthorizationFailed || marketError.Limited || marketError.RetryAfterSeconds.HasValue);
                ExistingInstanceCheck[] existingChecks = current.Length > 0 && !haltRound
                    ? await api.CheckInstancesAsync(useSubAccount, authorization, current, cancellation)
                    : new ExistingInstanceCheck[0];

                cancellation.ThrowIfCancellationRequested();
                ShowRound(watchMarket, marketStock, marketError, current.Length, existingMinimum, existingChecks,
                    marketMinimum, rentalPrices.GetPrice);

                var errors = existingChecks.Select(check => check.Error).Concat(new[] { marketError }).Where(error => error != null).ToArray();
                if (errors.Any(error => error.AuthorizationFailed))
                {
                    SetStatus("监控已暂停，请重新登录 AutoDL 并更新网页令牌。", true);
                    return;
                }

                bool incomplete = errors.Length > 0;
                failures = incomplete ? Math.Min(failures + 1, 8) : 0;
                int retryAfter = errors.Select(error => error.RetryAfterSeconds.GetValueOrDefault()).DefaultIfEmpty(0).Max();
                int wait = PollBackoff.NextSeconds(interval, failures, retryAfter);

                if (pricing.IsCompleted)
                {
                    await pricing;
                    if (marketStock != null && marketStock.Hosts.Length > 0 && rentalPrices.CanRequest &&
                        !errors.Any(error => error.Limited || error.RetryAfterSeconds.HasValue))
                        pricing = RefreshRentalPricesAsync(useSubAccount, authorization, marketMinimum, rentalPrices, cancellation);
                }
                await WaitForNextRoundAsync(wait, incomplete, tokenSaved, cancellation);
            }
        }

        private async Task RefreshRentalPricesAsync(bool useSubAccount, string authorization, int cards, RentalPreviewPrices prices,
            CancellationToken cancellation)
        {
            const int quotesPerRound = 4;
            try
            {
                for (int i = 0; i < quotesPerRound && accountOperation == null; i++)
                {
                    cancellation.ThrowIfCancellationRequested();
                    HostStock host = stockTree.VisibleMarketHosts().FirstOrDefault(prices.NeedsQuote);
                    if (host == null)
                        return;

                    decimal? amount = null;
                    try
                    {
                        amount = await api.GetRentalPreviewHourlyAsync(useSubAccount, authorization, host, cards, cancellation);
                    }
                    catch (AutoDlException error)
                    {
                        if (error.AuthorizationFailed || error.Limited || error.RetryAfterSeconds.HasValue)
                        {
                            prices.DeferRequests(error);
                            return;
                        }
                    }

                    cancellation.ThrowIfCancellationRequested();
                    prices.Remember(host, amount);
                    if (amount.HasValue)
                        stockTree.RefreshMarketQuote(host.Id);
                }
            }
            catch (OperationCanceledException)
            {
                if (!cancellation.IsCancellationRequested)
                    throw;
            }
        }

        private async Task WaitForNextRoundAsync(int waitSeconds, bool incomplete, bool tokenSaved, CancellationToken cancellation)
        {
            string prefix = incomplete ? "查询未完成，" : "查询完成，";
            string suffix = tokenSaved ? "" : " 本机令牌更新失败。";
            long waitMilliseconds = waitSeconds * 1000L;
            var elapsed = Stopwatch.StartNew();
            while (true)
            {
                cancellation.ThrowIfCancellationRequested();
                long remaining = waitMilliseconds - elapsed.ElapsedMilliseconds;
                if (remaining <= 0)
                    return;

                long secondsLeft = (remaining + 999) / 1000;
                SetStatus(prefix + secondsLeft + " 秒后刷新。" + suffix, incomplete || !tokenSaved);
                await Task.Delay((int)Math.Min(1000, remaining), cancellation);
            }
        }

        private void ShowRound(bool watchMarket, MarketAvailability marketStock, AutoDlException marketError, int existingCount,
            int existingMinimum, ExistingInstanceCheck[] existingChecks, int rentalCards, Func<HostStock, decimal?> marketQuote)
        {
            string checkedAt = DateTime.Now.ToString("HH:mm:ss") + "  ";
            HostStock[] marketHosts = marketStock == null ? new HostStock[0] : marketStock.Hosts;
            bool marketReady = marketHosts.Length > 0;
            var readyInstances = existingChecks.Where(check => check.Stock != null && check.Stock.IdleCards >= existingMinimum).ToArray();
            string availableMarket = "";
            string availableExisting = "";
            if (watchMarket)
            {
                string text = marketError == null ? "暂无符合条件的主机" : marketError.Message;
                if (marketReady)
                    text = availableMarket = DescribeMarket(marketHosts);
                else if (marketStock != null)
                    text = marketStock.EmptyDetail;
                int unknownStock = marketStock == null ? 0 : marketStock.UnknownStockCount;
                if (unknownStock > 0)
                    text += " · " + unknownStock + " 台空闲卡数未知";
                if (marketStock != null && marketError != null)
                    text += " · 部分型号返回格式异常";
                SetRow(marketResult, checkedAt + text, marketReady, marketError != null || unknownStock > 0);
            }
            if (existingCount > 0)
            {
                string text = DescribeExistingRound(existingChecks, readyInstances.Length, existingCount);
                bool uncertain = existingChecks.Length < existingCount || existingChecks.Any(check => check.Stock == null || !check.Stock.IdleCards.HasValue);
                SetRow(existingResult, checkedAt + text, readyInstances.Length > 0, uncertain);
                if (readyInstances.Length == 1)
                    availableExisting = readyInstances[0].Instance.Name + " · 空闲 " + readyInstances[0].Stock.IdleCards.Value + " 张";
                else if (readyInstances.Length > 1)
                    availableExisting = readyInstances.Length + " 个已有实例符合条件";
            }
            else if (existingEnabled.Checked)
            {
                SetRow(existingResult, "请选择要监控的已有实例。", caution: true);
            }

            stockTree.ShowStock(marketHosts, readyInstances, rentalCards, marketQuote);
            stockTree.Visible = stockTree.Nodes.Count > 0;
            UpdateBillingButtons();
            latestRoundHasStock = marketReady || readyInstances.Length > 0;
            if (latestRoundHasStock)
            {
                string found = String.Join("  ·  ", new[] { availableMarket, availableExisting }.Where(text => text.Length > 0));
                SetRow(lastMatch, "上次有货  " + checkedAt + found, ready: true);
                taskbarAlert.Begin();
            }
            else
                taskbarAlert.Clear();
        }

        private static string DescribeExistingRound(ExistingInstanceCheck[] checks, int matchCount, int totalCount)
        {
            if (checks.Length == 0)
                return "本轮未查询";
            if (totalCount == 1)
            {
                var check = checks[0];
                if (check.Error != null)
                    return check.Error.Message;
                var stock = check.Stock;
                string cards = stock.IdleCards.HasValue ? "空闲 " + stock.IdleCards.Value + " 张" : "余量未知";
                string detail = check.Instance.Name + " · " + cards + " · " + stock.Detail;
                if (stock.Host != null && stock.Host.InstanceHourlyTotal.HasValue)
                    detail += " · " + StockTree.FormatHourlyPrice(stock.Host.InstanceHourlyTotal.Value, perCard: false);
                return detail;
            }

            int unknown = checks.Count(check => check.Stock != null && !check.Stock.IdleCards.HasValue);
            int failed = checks.Count(check => check.Error != null);
            string text = "符合条件 " + matchCount + " / " + totalCount + " 个";
            if (unknown > 0)
                text += " · " + unknown + " 个空闲卡数未知";
            if (failed > 0)
                text += " · " + failed + " 个查询失败";
            if (checks.Length < totalCount)
                text += " · " + (totalCount - checks.Length) + " 个本轮未查";
            return text;
        }

        private static string DescribeMarket(HostStock[] hosts)
        {
            if (hosts.Length == 1)
            {
                HostStock host = hosts[0];
                return host.Region + " · " + host.Gpu + " · " + host.Name + " · 空闲 " + host.IdleCards + " 张";
            }
            return "可租 " + hosts.Length + " 台 · " + hosts.Select(host => host.Gpu).Distinct().Count() + " 个型号 · "
                + hosts.Select(host => host.Region).Distinct().Count() + " 个地区";
        }

        private Task OpenRentalAsync()
        {
            HostStock host = queryTabs.SelectedTab == stockTab && stockTree.Visible ? stockTree.SelectedMarketHost : null;
            if (host == null)
                return Task.FromResult(false);
            int cards = (int)marketCards.Value;
            return RunAccountActionAsync(async (authorization, useSubAccount, cancellation) =>
            {
                SetAccountStatus("正在读取当前报价和公共镜像…");
                decimal quote = await api.GetRentalHourlyQuoteAsync(useSubAccount, authorization, host, cards, cancellation);
                RentalImage[] images = await api.GetRentalImagesAsync(useSubAccount, authorization, host, cancellation);
                if (images.Length == 0)
                    throw new AutoDlException("这台主机暂无可选公共镜像。可在官网查看其他镜像。");
                cancellation.ThrowIfCancellationRequested();
                RentalImage image = BillingDialogs.ConfirmNewRental(this, host, cards, quote, images);
                if (image == null)
                {
                    SetAccountStatus("已取消新租。");
                    return;
                }

                SetAccountStatus("正在向 AutoDL 提交租用请求…");
                string id = await api.SubmitNewRentalAsync(useSubAccount, authorization, host, cards, image, quote, cancellation);
                cancellation.ThrowIfCancellationRequested();
                SetAccountStatus("已提交租用请求。实例 " + id + "，可在 AutoDL 实例页查看开机进度。");
            });
        }

        private Task OpenExistingStartupAsync()
        {
            ExistingInstance[] selected = SelectedStartupInstances();
            bool withoutGpu = noGpuStartup.Checked;
            if (selected.Length == 0 || (withoutGpu && selected.Length != 1))
                return Task.FromResult(false);

            return RunAccountActionAsync((authorization, useSubAccount, cancellation) => selected.Length == 1
                ? StartOneInstanceAsync(selected[0], withoutGpu, authorization, useSubAccount, cancellation)
                : StartInstanceBatchAsync(selected, authorization, useSubAccount, cancellation));
        }

        private async Task StartOneInstanceAsync(ExistingInstance instance, bool withoutGpu, string authorization,
            bool useSubAccount, CancellationToken cancellation)
        {
            string mode = withoutGpu ? "无卡开机" : "开机";
            SetAccountStatus(withoutGpu ? "正在核对无卡开机条件…" : "正在核对实例状态、卡数和报价…");
            StartupQuote quote = await api.GetInstanceStartupQuoteAsync(useSubAccount, authorization, instance, cancellation, withoutGpu);
            cancellation.ThrowIfCancellationRequested();
            if (!BillingDialogs.ConfirmInstanceStartup(this, quote))
            {
                SetAccountStatus("已取消" + mode + "。");
                return;
            }

            ClearActionSelection();
            SetAccountStatus("正在向 AutoDL 提交" + mode + "请求…");
            await api.SubmitInstanceStartupAsync(useSubAccount, authorization, instance, quote, cancellation);
            cancellation.ThrowIfCancellationRequested();
            SetAccountStatus("已提交「" + quote.InstanceName + "」的" + mode + "请求，可在 AutoDL 实例页查看进度。");
        }

        private async Task StartInstanceBatchAsync(ExistingInstance[] instances, string authorization,
            bool useSubAccount, CancellationToken cancellation)
        {
            var quotes = new StartupQuote[instances.Length];
            var outcomes = new string[instances.Length];
            for (int i = 0; i < instances.Length; i++)
            {
                cancellation.ThrowIfCancellationRequested();
                SetAccountStatus("正在核对实例 " + (i + 1) + " / " + instances.Length + " 的状态和报价…");
                try
                {
                    quotes[i] = await api.GetInstanceStartupQuoteAsync(useSubAccount, authorization, instances[i], cancellation);
                }
                catch (AutoDlException error)
                {
                    if (StopsStartupBatch(error))
                        throw;
                    outcomes[i] = StartupOutcome(instances[i], "未提交 · " + error.Message);
                }
            }

            cancellation.ThrowIfCancellationRequested();
            StartupQuote[] eligible = quotes.Where(quote => quote != null).ToArray();
            if (eligible.Length > 0 && !BillingDialogs.ConfirmBatchInstanceStartup(this, eligible, outcomes.Where(outcome => outcome != null).ToArray()))
            {
                SetAccountStatus("已取消批量开机。");
                return;
            }

            ClearActionSelection();
            int submitted = 0;
            bool stop = false;
            for (int i = 0; i < instances.Length; i++)
            {
                StartupQuote quote = quotes[i];
                if (quote == null)
                    continue;
                if (stop)
                {
                    outcomes[i] = StartupOutcome(instances[i], "未提交 · 本次批量开机已停止");
                    continue;
                }

                cancellation.ThrowIfCancellationRequested();
                SetAccountStatus("正在提交「" + quote.InstanceName + "」的开机请求…");
                try
                {
                    await api.SubmitInstanceStartupAsync(useSubAccount, authorization, instances[i], quote, cancellation, requireSamePrice: true);
                    submitted++;
                    outcomes[i] = StartupOutcome(instances[i], "已提交");
                }
                catch (AutoDlException error)
                {
                    string status = error.SubmissionUncertain ? "结果待核对 · " : "未提交 · ";
                    outcomes[i] = StartupOutcome(instances[i], status + error.Message);
                    stop = StopsStartupBatch(error);
                }
            }

            cancellation.ThrowIfCancellationRequested();
            SetAccountStatus("已提交 " + submitted + " / " + instances.Length + " 个实例的开机请求。", submitted < instances.Length);
            BillingDialogs.ShowInstanceStartupResults(this, outcomes, submitted, instances.Length);
        }

        private static bool StopsStartupBatch(AutoDlException error)
        {
            return error.AuthorizationFailed || error.Limited || error.RetryAfterSeconds.HasValue || error.SubmissionUncertain
                || error.Code == "TORecharge" || error.Code == "TORealName" || error.Code == "OrderUnpaidMoreThanThree";
        }

        private static string StartupOutcome(ExistingInstance instance, string message)
        {
            string label = instance.Name == instance.Id ? instance.Name : instance.Name + "（" + instance.Id + "）";
            return label + " · " + message;
        }

        private async Task RunAccountActionAsync(Func<string, bool, CancellationToken, Task> action)
        {
            if (!CanRunAccountAction())
                return;
            if (regionDebounce.Enabled || regionLookup != null)
                needsRegionModels = true;
            StopRegionModelRefresh();
            var source = new CancellationTokenSource();
            accountOperation = source;
            UpdateControls();
            try
            {
                string authorization = AutoDlClient.ReadToken(token.Text);
                await action(authorization, subAccount.Checked, source.Token);
            }
            catch (AutoDlException error)
            {
                if (!exiting)
                    SetAccountStatus(error.Message, true);
            }
            catch (OperationCanceledException)
            {
                if (!exiting)
                    SetAccountStatus("操作已中止。请在 AutoDL 实例页核对当前状态。", true);
            }
            finally
            {
                accountOperation = null;
                source.Dispose();
                if (!exiting)
                {
                    if (needsRegionModels)
                        RequestRegionModelRefresh();
                    else
                        UpdateControls();
                }
            }
        }

        private async Task RunOperationAsync(Func<CancellationToken, Task> run, bool monitor = false)
        {
            if (operation != null || accountOperation != null || exiting)
                return;

            if (regionDebounce.Enabled || regionLookup != null)
                needsRegionModels = true;
            StopRegionModelRefresh();
            if (monitor && needsRegionModels)
                SetModelHint("");
            var source = new CancellationTokenSource();
            operation = source;
            polling = monitor;
            UpdateControls();
            try
            {
                await run(source.Token);
            }
            catch (OperationCanceledException)
            {
                if (!exiting)
                    SetStatus("已暂停。");
            }
            catch (AutoDlException error)
            {
                if (!exiting)
                    SetStatus(error.Message, true);
            }
            finally
            {
                if (monitor)
                    source.Cancel();
                source.Dispose();
                operation = null;
                polling = false;
                if (!exiting)
                {
                    if (monitor)
                    {
                        latestRoundHasStock = false;
                        taskbarAlert.Clear();
                    }
                    if (needsRegionModels)
                        RequestRegionModelRefresh();
                    else
                        UpdateControls();
                }
            }
        }

        private void PauseMonitoring()
        {
            if (!polling || operation == null)
                return;
            SetStatus("正在暂停…");
            latestRoundHasStock = false;
            taskbarAlert.Clear();
            operation.Cancel();
            UpdateControls();
        }

        private void UpdateControls()
        {
            bool idle = operation == null && accountOperation == null;
            bool canUseInstances = CanRunAccountAction();
            token.Enabled = remember.Enabled = subAccount.Enabled = marketEnabled.Enabled = existingEnabled.Enabled = idle;
            refreshCatalog.Enabled = seconds.Enabled = idle;
            refreshInstances.Enabled = canUseInstances;
            region.Enabled = idle && marketEnabled.Checked && regions.Length > 0;
            gpu.Enabled = region.Enabled && region.Selected.Length > 0 && !needsRegionModels && regionLookup == null;
            marketCards.Enabled = idle && marketEnabled.Checked;
            existing.Enabled = canUseInstances && existingInstances.Length > 0;
            existingCards.Enabled = canUseInstances && existingEnabled.Checked;
            ownedInstances.Enabled = canUseInstances;
            start.Enabled = idle;
            start.BackColor = idle ? Accent : Color.FromArgb(219, 230, 232);
            pause.Enabled = polling && operation != null && !operation.IsCancellationRequested;
            UpdateBillingButtons();
        }

        private bool CanRunAccountAction()
        {
            return !exiting && accountOperation == null && (operation == null || (polling && !operation.IsCancellationRequested));
        }

        private void UpdateBillingButtons()
        {
            bool ready = CanRunAccountAction() && token.Text.Length > 0;
            HostStock host = stockTree.SelectedMarketHost;
            bool viewingStock = queryTabs.SelectedTab == stockTab;
            rentAndStart.Visible = viewingStock;
            rentAndStart.Enabled = ready && viewingStock && stockTree.Visible && host != null && host.Id.Length > 0;
            int selectedCount = SelectedStartupInstances().Length;
            bool needsSingle = noGpuStartup.Checked && selectedCount > 1;
            startExisting.Text = needsSingle ? "请选择一台" : "开机…";
            startExisting.Enabled = ready && selectedCount > 0 && !needsSingle;
            noGpuStartup.Enabled = ready && selectedCount > 0;
        }

        private bool SaveRememberedToken(string authorization)
        {
            try
            {
                store.SaveToken(remember.Checked ? authorization : null);
                return true;
            }
            catch (Exception error)
            {
                if (!(error is IOException || error is UnauthorizedAccessException || error is SecurityException || error is CryptographicException))
                    throw;
                SetStatus("无法更新本机的令牌。", true);
                return false;
            }
        }

        private void ShowWindow()
        {
            if (exiting)
                return;
            if (WindowState == FormWindowState.Minimized)
                WindowState = FormWindowState.Normal;
            Show();
            Activate();
            taskbarAlert.Clear();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            bool minimized = WindowState == FormWindowState.Minimized;
            bool changed = minimized != wasMinimized;
            wasMinimized = minimized;
            if (!changed || taskbarAlert == null)
                return;
            if (!minimized)
                taskbarAlert.Clear();
            else if (polling && latestRoundHasStock)
                taskbarAlert.Begin();
        }

        protected override void OnActivated(EventArgs e)
        {
            base.OnActivated(e);
            if (WindowState != FormWindowState.Minimized && taskbarAlert != null)
                taskbarAlert.Clear();
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            if (!exiting && accountOperation == null)
                ClearActionSelection();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            base.OnFormClosing(e);
            if (e.Cancel)
                return;

            exiting = true;
            StopRegionModelRefresh();
            if (operation != null)
                operation.Cancel();
            if (accountOperation != null)
                accountOperation.Cancel();
            taskbarAlert.Clear();
            string authorization = null;
            if (remember.Checked && token.Text.Length > 0)
            {
                try { authorization = AutoDlClient.ReadToken(token.Text); }
                catch (AutoDlException) { }
            }
            SaveRememberedToken(authorization);
        }

        protected override void WndProc(ref Message message)
        {
            if (message.Msg == Program.RestoreMessage && Program.RestoreMessage != 0)
                ShowWindow();
            base.WndProc(ref message);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Application.RemoveMessageFilter(this);
                StopRegionModelRefresh();
                regionDebounce.Dispose();
                if (taskbarAlert != null)
                    taskbarAlert.Dispose();
            }
            base.Dispose(disposing);
        }

        private void SetStatus(string message, bool caution = false)
        {
            SetRow(status, message, caution: caution);
        }

        private void SetAccountStatus(string message, bool caution = false)
        {
            SetRow(accountStatus, message, caution: caution);
            accountStatus.Visible = true;
        }

        private static void SetRow(Label target, string text, bool ready = false, bool caution = false)
        {
            target.Text = text;
            target.ForeColor = caution ? Warning : ready ? Accent : Muted;
        }

        private void OpenPage(string url)
        {
            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch (System.ComponentModel.Win32Exception)
            {
                ShowWindow();
                SetStatus("无法打开默认浏览器。", true);
            }
        }

        private void ShowTokenHelp()
        {
            MessageBox.Show(this,
                "1. 点主窗口右上角「实例页」，在 Edge 或 Chrome 登录 AutoDL，停在「容器实例」页。\r\n\r\n"
                + "2. 按 F12 选「网络」，按 Ctrl+R 刷新。筛选框输入 /api/v1/instance，点列表里名为 instance 的请求。"
                + "如果没找到，可改筛 /api/v1/user/detail，点 detail。\r\n\r\n"
                + "3. 打开「标头」，展开「请求标头」。找到 authorization，右键选「复制值」。"
                + "也可以选中冒号右边的完整值，按 Ctrl+C。\r\n\r\n"
                + "4. 切回本程序，在「AutoDL 网页令牌」框按 Ctrl+V。点「读取实例」验证。"
                + "读到实例列表或显示账号没有普通容器实例，都表示令牌有效。\r\n\r\n"
                + "令牌只在本机输入框粘贴。勾选「记住令牌」可加密保存，过期后重新复制即可。",
                "获取 AutoDL 网页令牌", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private LinkLabel PageLink(string label, string url)
        {
            return NavigationLink(label, () => OpenPage(url));
        }

        private LinkLabel NavigationLink(string label, Action action)
        {
            var link = new LinkLabel { Text = label, AutoSize = true, LinkColor = Accent, Margin = Spacing(12, 7, 1, 0) };
            link.LinkClicked += (sender, args) => action();
            return link;
        }

        private void ShowAuthorContact()
        {
            const string repository = "https://github.com/lishaner/AutoDLWatch";
            const string prefix = "开源地址：";

            using (var dialog = new Form
            {
                Text = "联系作者",
                StartPosition = FormStartPosition.CenterParent,
                FormBorderStyle = FormBorderStyle.FixedDialog,
                ShowInTaskbar = false,
                ShowIcon = false,
                MinimizeBox = false,
                MaximizeBox = false,
                AutoScaleMode = AutoScaleMode.None,
                Font = Font,
                ClientSize = new Size(Pixels(380), Pixels(106))
            })
            {
                var content = Grid(2, Stretch());
                content.Dock = DockStyle.Top;
                content.Padding = Spacing(16, 12, 16, 12);
                var gitHub = PageLink(prefix + repository, repository);
                gitHub.Links.Clear();
                gitHub.Links.Add(prefix.Length, repository.Length);
                gitHub.Margin = Spacing(0, 2, 0, 8);
                content.Controls.Add(gitHub, 0, 0);

                var close = new Button
                {
                    Text = "关闭",
                    DialogResult = DialogResult.Cancel,
                    AutoSize = true,
                    MinimumSize = new Size(Pixels(68), Pixels(30)),
                    Anchor = AnchorStyles.Right,
                    Margin = Spacing(0, 10, 0, 0)
                };
                content.Controls.Add(close, 0, 1);
                dialog.Controls.Add(content);
                dialog.AcceptButton = close;
                dialog.CancelButton = close;
                dialog.ShowDialog(this);
            }
        }

        private Button ActionButton(string text, Action action, int width)
        {
            var button = new Button
            {
                Text = text,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                MinimumSize = new Size(Pixels(width), Pixels(32)),
                Padding = Spacing(7, 2, 7, 2),
                Anchor = AnchorStyles.Left,
                Margin = Spacing(0, 0, 8, 0)
            };
            button.Click += (sender, args) => action();
            return button;
        }

        private static CheckBox Check(string text)
        {
            return new CheckBox { Text = text, AutoSize = true, Anchor = AnchorStyles.Left };
        }

        private void StretchField(Control field, int gap)
        {
            field.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            field.Margin = Spacing(0, 0, gap, 0);
        }

        private static NumericUpDown NumberBox(int minimum, int maximum, string accessibleName)
        {
            return new NumericUpDown
            {
                Minimum = minimum,
                Maximum = maximum,
                AccessibleName = accessibleName
            };
        }

        private static void SetNumber(NumericUpDown target, int value)
        {
            target.Value = Math.Max(target.Minimum, Math.Min(target.Maximum, value));
        }

        private Label Caption(string text, int top = 0)
        {
            return new Label { Text = text, AutoSize = true, Anchor = AnchorStyles.Left, Margin = Spacing(0, top, 7, 0) };
        }

        private static Label MessageLabel()
        {
            return new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true, Margin = Padding.Empty };
        }

        private FlowLayoutPanel Row(params Control[] children)
        {
            var row = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Margin = Padding.Empty
            };
            foreach (CheckBox check in children.OfType<CheckBox>())
            {
                check.MinimumSize = new Size(0, Pixels(24));
                check.Margin = Spacing(0, 2, 12, 0);
            }
            row.Controls.AddRange(children);
            return row;
        }

        private Control Section(string title, Control content, Control action = null)
        {
            var section = Grid(2, Stretch());
            section.BackColor = Color.White;
            section.Padding = Spacing(12, 6, 12, 7);
            section.Margin = Spacing(0, 0, 0, 7);
            var heading = Grid(1, Stretch(), Fit());
            heading.Margin = Spacing(0, 0, 0, 4);
            var label = Caption(title);
            label.Font = new Font(Font, FontStyle.Bold);
            heading.Controls.Add(label, 0, 0);
            var toggle = action as CheckBox;
            if (toggle != null)
            {
                toggle.MinimumSize = new Size(0, Pixels(24));
                toggle.Margin = Padding.Empty;
            }
            if (action != null)
                heading.Controls.Add(action, 1, 0);
            section.Controls.Add(heading, 0, 0);
            section.Controls.Add(content, 0, 1);
            return section;
        }

        private static TableLayoutPanel Grid(int rows, params ColumnStyle[] columns)
        {
            var table = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Margin = Padding.Empty,
                RowCount = rows,
                ColumnCount = columns.Length
            };
            foreach (var column in columns)
                table.ColumnStyles.Add(column);
            for (int row = 0; row < rows; row++)
                table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            return table;
        }

        private static ColumnStyle Fit()
        {
            return new ColumnStyle(SizeType.AutoSize);
        }

        private static ColumnStyle Stretch(float weight = 100)
        {
            return new ColumnStyle(SizeType.Percent, weight);
        }

        private int Pixels(int logical)
        {
            return (int)Math.Round(logical * layoutDpi / 96.0);
        }

        private Padding Spacing(int left, int top, int right, int bottom)
        {
            return new Padding(Pixels(left), Pixels(top), Pixels(right), Pixels(bottom));
        }
    }
}
