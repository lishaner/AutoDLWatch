using System;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AutoDLWatch
{
    internal sealed class MarketDataPage : UserControl
    {
        private static readonly Color Accent = Color.FromArgb(12, 102, 104);
        private static readonly Color Muted = Color.FromArgb(76, 94, 109);
        private static readonly Color Warning = Color.FromArgb(139, 69, 22);
        private const string MarketHint = "空闲卡取自平台库存，租用还受主机状态、实例名额和起租卡数限制。";

        private readonly AutoDlClient api;
        private readonly Func<string> readToken;
        private readonly Func<bool> useSubAccount;
        private readonly int dpi;
        private readonly MultiSelectButton regionPicker;
        private readonly MultiSelectButton gpuPicker;
        private readonly Button query;
        private readonly Button cancel;
        private readonly Button export;
        private readonly DataGridView grid;
        private readonly Label status;
        private readonly Label modelHint;
        private readonly System.Windows.Forms.Timer regionDebounce = new System.Windows.Forms.Timer { Interval = 300 };
        private RegionGroup[] regions = new RegionGroup[0];
        private string[] modelCatalog = new string[0];
        private string[] modelOptions = new string[0];
        private MarketDataRow[] rows = new MarketDataRow[0];
        private CancellationTokenSource querySource;
        private CancellationTokenSource regionLookup;
        private bool needsRegionModels;
        private bool saving;

        internal MarketDataPage(AutoDlClient api, Func<string> readToken, Func<bool> useSubAccount, int dpi)
        {
            this.api = api;
            this.readToken = readToken;
            this.useSubAccount = useSubAccount;
            this.dpi = dpi;
            Dock = DockStyle.Fill;

            regionPicker = new MultiSelectButton("勾选地区", "个地区", "全部地区", dpi)
            {
                Name = "marketDataRegions", AccessibleName = "数据查询地区", Dock = DockStyle.Fill,
                MinimumSize = new Size(0, Pixels(33)), Margin = new Padding(0, 0, Pixels(10), 0)
            };
            regionPicker.SelectionChanged += (sender, args) =>
            {
                ClearResults("地区已更改，请重新查询。");
                RequestRegionModelRefresh();
            };
            gpuPicker = new MultiSelectButton("不限型号", "种型号", "全部型号", dpi)
            {
                Name = "marketDataGpuModels", AccessibleName = "数据查询 GPU 型号", Dock = DockStyle.Fill,
                MinimumSize = new Size(0, Pixels(33)), Margin = Padding.Empty
            };
            gpuPicker.SelectionChanged += (sender, args) => ClearResults("GPU 型号已更改，请重新查询。");
            query = ActionButton("marketDataQuery", "查询主机", 94);
            query.FlatStyle = FlatStyle.Flat;
            query.FlatAppearance.BorderSize = 0;
            query.BackColor = Accent;
            query.ForeColor = Color.White;
            query.Click += async (sender, args) => await QueryAsync();
            cancel = ActionButton("marketDataCancel", "取消查询", 86);
            cancel.Click += (sender, args) => CancelQuery();
            export = ActionButton("marketDataExport", "导出 CSV…", 108);
            export.Margin = Padding.Empty;
            export.Click += async (sender, args) => await ExportAsync();

            grid = CreateGrid();
            status = MessageLabel("在「库存监控」填好网页令牌后，选择地区并查询。");
            status.Name = "marketDataStatus";
            modelHint = MessageLabel(MarketHint);
            modelHint.Name = "marketDataModelHint";
            BuildLayout();
            regionDebounce.Tick += async (sender, args) => await RefreshRegionModelsAsync();
            UpdateActions();
        }

        internal void SetRegions(RegionGroup[] available)
        {
            string[] previous = regionPicker.Selected;
            regions = available ?? new RegionGroup[0];
            string[] names = regions.Select(region => region.Name).ToArray();
            regionPicker.SetChoices(names, previous);
            string[] selected = regionPicker.Selected;
            bool selectionChanged = previous.Length != selected.Length
                || previous.Any(name => !selected.Contains(name, StringComparer.OrdinalIgnoreCase));
            if (selectionChanged)
            {
                if (querySource != null)
                    querySource.Cancel();
                ClearResults("地区目录已更新，请重新查询。");
            }
            else if (regions.Length == 0)
                SetStatus("没有可用地区。点「读取地区」可重试。", true);
            else if (previous.Length == 0)
                SetStatus("地区目录已加载，请先选择要查询的地区。");
            RequestRegionModelRefresh();
        }

        internal void ResetAccount()
        {
            if (querySource != null)
                querySource.Cancel();
            ClearResults("账号设置已更改，请重新查询。");
            RequestRegionModelRefresh();
        }

        internal void SetModelCatalog(string[] available)
        {
            modelCatalog = available ?? new string[0];
            RequestRegionModelRefresh();
        }

        private RegionGroup[] SelectedRegions()
        {
            string[] selected = regionPicker.Selected;
            return regions.Where(region => selected.Contains(region.Name, StringComparer.OrdinalIgnoreCase)).ToArray();
        }

        private void RequestRegionModelRefresh()
        {
            StopRegionModelRefresh();
            needsRegionModels = regionPicker.Selected.Length > 0;
            if (needsRegionModels)
                ScheduleRegionModelRefresh();
            else
            {
                ApplyModelChoices(new string[0]);
                SetModelHint(MarketHint);
            }
            UpdateActions();
        }

        private void ScheduleRegionModelRefresh()
        {
            if (!needsRegionModels || querySource != null || saving || IsDisposed)
                return;
            SetModelHint("正在按地区更新 GPU 型号…");
            regionDebounce.Start();
        }

        private void StopRegionModelRefresh()
        {
            regionDebounce.Stop();
            var pending = regionLookup;
            regionLookup = null;
            if (pending != null)
                pending.Cancel();
        }

        private async Task RefreshRegionModelsAsync()
        {
            regionDebounce.Stop();
            if (!needsRegionModels || querySource != null || saving || IsDisposed)
                return;

            needsRegionModels = false;
            RegionGroup[] requested = SelectedRegions();
            string authorization;
            try
            {
                authorization = AutoDlClient.ReadToken(readToken());
            }
            catch (AutoDlException)
            {
                ApplyModelChoices(modelCatalog);
                SetModelHint("粘贴网页令牌后，型号列表会随地区更新。");
                UpdateActions();
                return;
            }

            var source = new CancellationTokenSource();
            regionLookup = source;
            UpdateActions();
            try
            {
                string[] options = await api.GetRegionGpuModelsAsync(useSubAccount(), authorization, requested,
                    source.Token, modelCatalog);
                source.Token.ThrowIfCancellationRequested();
                if (!IsDisposed)
                {
                    ApplyModelChoices(options);
                    SetModelHint(options.Length == 0 ? "所选地区暂无已上架的 GPU 型号。" : MarketHint);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (AutoDlException error)
            {
                if (!source.IsCancellationRequested && !IsDisposed)
                {
                    ApplyModelChoices(modelCatalog);
                    SetModelHint("暂时无法按地区更新型号。 " + error.Message, true);
                }
            }
            finally
            {
                if (regionLookup == source)
                {
                    regionLookup = null;
                    if (!IsDisposed)
                        UpdateActions();
                }
                source.Dispose();
            }
        }

        private void ApplyModelChoices(string[] options)
        {
            string[] previousFilter = SelectedModels();
            modelOptions = options;
            gpuPicker.SetChoices(modelOptions, gpuPicker.Selected);
            if (rows.Length > 0 && !previousFilter.SequenceEqual(SelectedModels(), StringComparer.OrdinalIgnoreCase))
                ClearResults("GPU 型号目录已更新，请重新查询。");
        }

        private string[] SelectedModels()
        {
            string[] selected = gpuPicker.Selected;
            return selected.Length == modelOptions.Length ? new string[0] : selected;
        }

        private void BuildLayout()
        {
            var layout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill, RowCount = 5, ColumnCount = 1,
                Padding = new Padding(Pixels(16), Pixels(12), Pixels(16), Pixels(6))
            };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, Pixels(36)));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, Pixels(41)));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, Pixels(25)));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, Pixels(29)));

            var filters = new TableLayoutPanel
            {
                Dock = DockStyle.Fill, Margin = Padding.Empty, RowCount = 1, ColumnCount = 4
            };
            filters.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Pixels(39)));
            filters.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50F));
            filters.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Pixels(74)));
            filters.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50F));
            filters.Controls.Add(MessageLabel("地区"), 0, 0);
            filters.Controls.Add(regionPicker, 1, 0);
            filters.Controls.Add(MessageLabel("GPU 型号"), 2, 0);
            filters.Controls.Add(gpuPicker, 3, 0);

            var actions = new TableLayoutPanel
            {
                Dock = DockStyle.Fill, Margin = new Padding(0, Pixels(6), 0, 0), RowCount = 1, ColumnCount = 4
            };
            actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            actions.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Pixels(102)));
            actions.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Pixels(94)));
            actions.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Pixels(108)));
            actions.Controls.Add(query, 1, 0);
            actions.Controls.Add(cancel, 2, 0);
            actions.Controls.Add(export, 3, 0);

            layout.Controls.Add(filters, 0, 0);
            layout.Controls.Add(actions, 0, 1);
            layout.Controls.Add(modelHint, 0, 2);
            layout.Controls.Add(grid, 0, 3);
            layout.Controls.Add(status, 0, 4);
            Controls.Add(layout);
        }

        private DataGridView CreateGrid()
        {
            var table = new DataGridView
            {
                Name = "marketDataGrid", AccessibleName = "市场主机配置与价格", Dock = DockStyle.Fill, Margin = Padding.Empty,
                VirtualMode = true, ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
                AllowUserToResizeRows = false, RowHeadersVisible = false, BackgroundColor = Color.White,
                EnableHeadersVisualStyles = false, ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing,
                ColumnHeadersHeight = Pixels(36), SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                ClipboardCopyMode = DataGridViewClipboardCopyMode.EnableAlwaysIncludeHeaderText
            };
            table.RowTemplate.Height = Pixels(28);
            table.GridColor = Color.FromArgb(222, 229, 232);
            table.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(232, 239, 241);
            table.ColumnHeadersDefaultCellStyle.WrapMode = DataGridViewTriState.False;
            table.AlternatingRowsDefaultCellStyle.BackColor = Color.FromArgb(247, 250, 251);
            table.DefaultCellStyle.SelectionBackColor = Accent;
            table.DefaultCellStyle.SelectionForeColor = Color.White;
            string[] headings = { "地区", "主机名称", "GPU 型号", "价格（元/卡时）", "空闲卡", "总卡数",
                "CPU 型号", "CPU 核/卡", "内存 GiB/卡", "显存 GiB", "地区代码", "主机 ID" };
            int[] widths = { 80, 106, 110, 125, 55, 55, 144, 95, 111, 96, 96, 140 };
            for (int index = 0; index < headings.Length; index++)
            {
                var column = new DataGridViewTextBoxColumn
                {
                    HeaderText = headings[index], ToolTipText = MarketDataCsv.Columns[index], Width = Pixels(widths[index]),
                    SortMode = DataGridViewColumnSortMode.NotSortable
                };
                if (MarketDataCsv.IsNumericColumn(index))
                    column.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
                table.Columns.Add(column);
            }
            table.CellValueNeeded += (sender, args) =>
            {
                if (args.RowIndex >= 0 && args.RowIndex < rows.Length)
                    args.Value = MarketDataCsv.CellText(rows[args.RowIndex], args.ColumnIndex);
            };
            return table;
        }

        private async Task QueryAsync()
        {
            if (querySource != null || saving || needsRegionModels || regionLookup != null)
                return;
            var source = new CancellationTokenSource();
            querySource = source;
            ClearResults("正在准备查询…");
            try
            {
                if (regions.Length == 0)
                {
                    SetStatus("正在读取公开地区目录…");
                    var catalog = await api.GetRegionsAsync(source.Token);
                    source.Token.ThrowIfCancellationRequested();
                    if (IsDisposed)
                        return;
                    SetRegions(catalog);
                    if (regions.Length > 0 && modelCatalog.Length == 0)
                    {
                        string[] available = await api.GetGpuModelsAsync(source.Token);
                        source.Token.ThrowIfCancellationRequested();
                        if (!IsDisposed)
                            SetModelCatalog(available);
                    }
                    return;
                }

                RegionGroup[] requested = SelectedRegions();
                if (requested.Length == 0)
                {
                    SetStatus("请先选择要查询的地区。");
                    return;
                }

                string pasted = readToken();
                if (String.IsNullOrWhiteSpace(pasted))
                    throw new AutoDlException("请先在「库存监控」页填写 AutoDL 网页令牌。");
                string authorization = AutoDlClient.ReadToken(pasted);
                bool subAccount = useSubAccount();

                string[] selectedGpu = SelectedModels();
                string regionScope = requested.Length == regions.Length ? "全部地区"
                    : requested.Length == 1 ? requested[0].Name : requested.Length + " 个地区";
                string modelScope = selectedGpu.Length == 0 ? "不限型号"
                    : selectedGpu.Length == 1 ? selectedGpu[0] : selectedGpu.Length + " 种型号";
                string scope = regionScope + " · " + modelScope;
                SetStatus("正在读取" + scope + "的市场主机…");
                var progress = new Progress<int>(count =>
                {
                    if (querySource == source && !source.IsCancellationRequested && !IsDisposed)
                        SetStatus("正在读取" + scope + "，已收到 " + count + " 台主机…");
                });
                MarketDataRow[] result = await api.GetMarketDataAsync(subAccount, authorization, requested, progress, source.Token, selectedGpu);
                source.Token.ThrowIfCancellationRequested();
                if (IsDisposed)
                    return;
                rows = result;
                grid.RowCount = rows.Length;
                grid.ClearSelection();
                SetStatus(rows.Length == 0 ? scope + "暂未返回主机。"
                    : "查询完成 · " + scope + " · " + rows.Length + " 台主机，可导出 CSV。");
            }
            catch (OperationCanceledException)
            {
                if (!IsDisposed)
                    SetStatus("查询已取消。可以重新查询。");
            }
            catch (AutoDlException error)
            {
                if (!IsDisposed)
                    SetStatus(error.Message, true);
            }
            finally
            {
                querySource = null;
                source.Dispose();
                if (!IsDisposed)
                {
                    ScheduleRegionModelRefresh();
                    UpdateActions();
                }
            }
        }

        private void CancelQuery()
        {
            if (querySource == null)
                return;
            SetStatus("正在取消查询…");
            querySource.Cancel();
            UpdateActions();
        }

        private async Task ExportAsync()
        {
            MarketDataRow[] snapshot = rows;
            string path;
            using (var dialog = new SaveFileDialog
            {
                Title = "导出 AutoDL 市场数据", Filter = "CSV 文件 (*.csv)|*.csv", DefaultExt = "csv",
                AddExtension = true, OverwritePrompt = true, RestoreDirectory = true,
                FileName = "AutoDL-市场主机-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".csv"
            })
            {
                if (dialog.ShowDialog(FindForm()) != DialogResult.OK)
                    return;
                path = dialog.FileName;
            }

            saving = true;
            UpdateActions();
            SetStatus("正在保存 CSV…");
            try
            {
                await Task.Run(() => MarketDataCsv.Save(path, snapshot));
                if (!IsDisposed && ReferenceEquals(rows, snapshot))
                    SetStatus("已导出 " + snapshot.Length + " 台主机 · " + Path.GetFileName(path));
            }
            catch (Exception error)
            {
                if (!(error is IOException || error is UnauthorizedAccessException || error is SecurityException))
                    throw;
                if (!IsDisposed && ReferenceEquals(rows, snapshot))
                    SetStatus("保存 CSV 失败。请检查文件是否正在使用，或更换保存位置。", true);
            }
            finally
            {
                saving = false;
                if (!IsDisposed)
                {
                    ScheduleRegionModelRefresh();
                    UpdateActions();
                }
            }
        }

        private void ClearResults(string message)
        {
            rows = new MarketDataRow[0];
            grid.RowCount = 0;
            SetStatus(message);
            UpdateActions();
        }

        private void UpdateActions()
        {
            bool available = querySource == null && !saving;
            bool choicesReady = !needsRegionModels && regionLookup == null;
            regionPicker.Enabled = available && regions.Length > 0;
            gpuPicker.Enabled = available && choicesReady && modelOptions.Length > 0;
            query.Text = regions.Length == 0 ? "读取地区" : "查询主机";
            query.Enabled = available && choicesReady && (regions.Length == 0 || regionPicker.Selected.Length > 0);
            query.BackColor = query.Enabled ? Accent : Color.FromArgb(219, 230, 232);
            cancel.Enabled = querySource != null && !querySource.IsCancellationRequested;
            export.Enabled = available && choicesReady && rows.Length > 0;
        }

        private void SetModelHint(string text, bool error = false)
        {
            modelHint.Text = text;
            modelHint.ForeColor = error ? Warning : Muted;
        }

        private void SetStatus(string text, bool error = false)
        {
            status.Text = text;
            status.ForeColor = error ? Warning : Muted;
        }

        private Button ActionButton(string name, string text, int width)
        {
            return new Button { Name = name, Text = text, Dock = DockStyle.Fill,
                MinimumSize = new Size(Pixels(width), Pixels(33)), Margin = new Padding(0, 0, Pixels(8), 0) };
        }

        private static Label MessageLabel(string text)
        {
            return new Label { Text = text, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft,
                Margin = Padding.Empty, AutoEllipsis = true, ForeColor = Muted };
        }

        private int Pixels(int value)
        {
            return (int)Math.Round(value * dpi / 96F);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                needsRegionModels = false;
                StopRegionModelRefresh();
                if (querySource != null)
                    querySource.Cancel();
                regionDebounce.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
