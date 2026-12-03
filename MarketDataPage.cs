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

        private readonly AutoDlClient api;
        private readonly Func<string> readToken;
        private readonly Func<bool> useSubAccount;
        private readonly int dpi;
        private readonly MultiSelectButton regionPicker;
        private readonly Button query;
        private readonly Button cancel;
        private readonly Button export;
        private readonly DataGridView grid;
        private readonly Label status;
        private RegionGroup[] regions = new RegionGroup[0];
        private MarketDataRow[] rows = new MarketDataRow[0];
        private CancellationTokenSource querySource;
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
            regionPicker.SelectionChanged += (sender, args) => ClearResults("地区已更改，请重新查询。");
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
            BuildLayout();
            UpdateActions();
        }

        internal void SetRegions(RegionGroup[] available)
        {
            string[] previous = regionPicker.Selected;
            bool selectAll = regions.Length == 0 || previous.Length == regions.Length;
            regions = available;
            string[] names = regions.Select(region => region.Name).ToArray();
            regionPicker.SetChoices(names, selectAll ? names : previous);
            if (rows.Length > 0 && !previous.SequenceEqual(regionPicker.Selected))
                ClearResults("地区目录已更新，请重新查询。");
            UpdateActions();
        }

        internal void ResetAccount()
        {
            if (querySource != null)
                querySource.Cancel();
            ClearResults("账号设置已更改，请重新查询。");
        }

        private void BuildLayout()
        {
            var layout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill, RowCount = 4, ColumnCount = 1,
                Padding = new Padding(Pixels(16), Pixels(12), Pixels(16), Pixels(6))
            };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, Pixels(30)));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, Pixels(29)));

            var toolbar = new TableLayoutPanel
            {
                Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Margin = Padding.Empty, RowCount = 1, ColumnCount = 5
            };
            toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            for (int column = 2; column < toolbar.ColumnCount; column++)
                toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            toolbar.Controls.Add(new Label { Text = "地区", Anchor = AnchorStyles.Left, AutoSize = true,
                Margin = new Padding(0, 0, Pixels(9), 0) }, 0, 0);
            toolbar.Controls.Add(regionPicker, 1, 0);
            toolbar.Controls.Add(query, 2, 0);
            toolbar.Controls.Add(cancel, 3, 0);
            toolbar.Controls.Add(export, 4, 0);

            layout.Controls.Add(toolbar, 0, 0);
            layout.Controls.Add(MessageLabel("查询当前账号可见的按量主机，平台未返回的字段留空。"), 0, 1);
            layout.Controls.Add(grid, 0, 2);
            layout.Controls.Add(status, 0, 3);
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
            if (querySource != null || saving)
                return;
            var source = new CancellationTokenSource();
            querySource = source;
            ClearResults("正在准备查询…");
            try
            {
                string pasted = readToken();
                if (String.IsNullOrWhiteSpace(pasted))
                    throw new AutoDlException("请先在「库存监控」页填写 AutoDL 网页令牌。");
                string authorization = AutoDlClient.ReadToken(pasted);
                bool subAccount = useSubAccount();
                if (regions.Length == 0)
                {
                    var catalog = await api.GetRegionsAsync(source.Token);
                    source.Token.ThrowIfCancellationRequested();
                    if (IsDisposed)
                        return;
                    SetRegions(catalog);
                }

                string[] selected = regionPicker.Selected;
                var requested = regions.Where(region => selected.Contains(region.Name, StringComparer.OrdinalIgnoreCase)).ToArray();
                if (requested.Length == 0)
                    throw new AutoDlException("请选择要查询的地区。若目录为空，请刷新后重试。");

                string scope = requested.Length == regions.Length ? "全部地区"
                    : requested.Length == 1 ? requested[0].Name : requested.Length + " 个地区";
                SetStatus("正在读取" + scope + "的市场主机…");
                var progress = new Progress<int>(count =>
                {
                    if (querySource == source && !source.IsCancellationRequested && !IsDisposed)
                        SetStatus("正在读取" + scope + "，已收到 " + count + " 台主机…");
                });
                MarketDataRow[] result = await api.GetMarketDataAsync(subAccount, authorization, requested, progress, source.Token);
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
                    UpdateActions();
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
                    UpdateActions();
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
            regionPicker.Enabled = available && regions.Length > 0;
            query.Enabled = available && (regions.Length == 0 || regionPicker.Selected.Length > 0);
            query.BackColor = query.Enabled ? Accent : Color.FromArgb(219, 230, 232);
            cancel.Enabled = querySource != null && !querySource.IsCancellationRequested;
            export.Enabled = available && rows.Length > 0;
        }

        private void SetStatus(string text, bool error = false)
        {
            status.Text = text;
            status.ForeColor = error ? Warning : Muted;
        }

        private Button ActionButton(string name, string text, int width)
        {
            return new Button { Name = name, Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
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
            if (disposing && querySource != null)
                querySource.Cancel();
            base.Dispose(disposing);
        }
    }
}
