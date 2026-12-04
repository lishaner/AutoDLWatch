using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

namespace AutoDLWatch
{
    internal sealed class MultiSelectButton : Button
    {
        private readonly string emptyText;
        private readonly string countUnit;
        private readonly string allText;
        private readonly int dpi;
        private readonly List<string> choices = new List<string>();
        private readonly HashSet<string> selected;
        private readonly ToolStripDropDown popup;
        private readonly TableLayoutPanel popupLayout;
        private readonly CheckedListBox choiceList;
        private readonly Button selectAll;
        private readonly Button clearSelection;
        private Func<string, string> choiceLabel;
        private bool binding;

        internal MultiSelectButton(string emptyText, string countUnit, string allText, int dpi, StringComparer comparer = null)
        {
            this.emptyText = emptyText ?? String.Empty;
            this.countUnit = countUnit ?? String.Empty;
            this.allText = allText;
            this.dpi = dpi > 0 ? dpi : 96;
            selected = new HashSet<string>(comparer ?? StringComparer.OrdinalIgnoreCase);

            TextAlign = ContentAlignment.MiddleLeft;
            AutoEllipsis = true;
            AccessibleName = this.emptyText;
            Height = Pixels(30);
            Padding = new Padding(Pixels(7), 0, Pixels(24), 0);

            popup = new ToolStripDropDown
            {
                AutoClose = true,
                Padding = System.Windows.Forms.Padding.Empty,
                Margin = System.Windows.Forms.Padding.Empty
            };

            popupLayout = new TableLayoutPanel
            {
                ColumnCount = 1,
                RowCount = 2,
                BackColor = SystemColors.Window,
                Font = Font,
                Padding = new Padding(Pixels(5)),
                Margin = System.Windows.Forms.Padding.Empty,
                Size = new Size(Pixels(260), Pixels(240))
            };
            popupLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            popupLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            popupLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, Pixels(38)));

            choiceList = new CheckedListBox
            {
                CheckOnClick = true,
                IntegralHeight = false,
                Dock = DockStyle.Fill,
                HorizontalScrollbar = true,
                BorderStyle = BorderStyle.FixedSingle,
                Margin = System.Windows.Forms.Padding.Empty
            };
            choiceList.ItemCheck += ChoiceListItemCheck;

            var footer = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.RightToLeft,
                WrapContents = false,
                Margin = System.Windows.Forms.Padding.Empty,
                Padding = new Padding(0, Pixels(4), 0, 0)
            };
            selectAll = PopupButton("全选");
            clearSelection = PopupButton("清空");
            selectAll.Click += (sender, args) => ApplySelection(choices);
            clearSelection.Click += (sender, args) => ApplySelection(new string[0]);
            footer.Controls.Add(selectAll);
            footer.Controls.Add(clearSelection);
            popupLayout.Controls.Add(choiceList, 0, 0);
            popupLayout.Controls.Add(footer, 0, 1);

            var host = new ToolStripControlHost(popupLayout)
            {
                AutoSize = false,
                Size = popupLayout.Size,
                Margin = System.Windows.Forms.Padding.Empty,
                Padding = System.Windows.Forms.Padding.Empty
            };
            popup.Items.Add(host);
            Click += TogglePopup;
            SetChoices(null, null);
        }

        internal string[] Selected
        {
            get { return choices.Where(value => selected.Contains(value)).ToArray(); }
        }

        internal event EventHandler SelectionChanged;

        internal void SetChoices(IEnumerable<string> choices, IEnumerable<string> selected, Func<string, string> label = null)
        {
            if (IsDisposed || Disposing)
                return;
            if (popup.Visible)
                popup.Close(ToolStripDropDownCloseReason.CloseCalled);

            choiceLabel = label ?? (choice => choice);
            this.choices.Clear();
            foreach (string choice in choices ?? Enumerable.Empty<string>())
            {
                if (String.IsNullOrWhiteSpace(choice))
                    continue;
                string key = label == null ? choice.Trim() : choice;
                if (!this.choices.Contains(key, this.selected.Comparer))
                    this.choices.Add(key);
            }

            this.selected.Clear();
            if (selected != null)
            {
                foreach (string value in selected)
                {
                    if (!String.IsNullOrWhiteSpace(value))
                    {
                        string key = label == null ? value.Trim() : value;
                        string match = this.choices.FirstOrDefault(choice => this.selected.Comparer.Equals(choice, key));
                        if (match != null)
                            this.selected.Add(match);
                    }
                }
            }

            binding = true;
            try
            {
                choiceList.Items.Clear();
                foreach (string choice in this.choices)
                    choiceList.Items.Add(choiceLabel(choice), this.selected.Contains(choice));

                if (this.choices.Count == 0)
                {
                    choiceList.Items.Add("暂无可选项");
                    choiceList.Enabled = false;
                }
                else
                {
                    choiceList.Enabled = true;
                }

                int rows = Math.Max(1, Math.Min(8, this.choices.Count));
                int rowHeight = Math.Max(choiceList.ItemHeight, Pixels(25));
                int listHeight = rows * rowHeight + Pixels(4);
                int widest = 0;
                foreach (string choice in this.choices)
                    widest = Math.Max(widest, TextRenderer.MeasureText(choiceLabel(choice), Font).Width + Pixels(38));
                choiceList.HorizontalExtent = widest;

                int width = Math.Max(Pixels(260), Math.Min(Pixels(420), widest + Pixels(18)));
                int height = listHeight + Pixels(48);
                popupLayout.Size = new Size(width, height);
                popup.Items[0].Size = popupLayout.Size;
            }
            finally
            {
                binding = false;
            }

            UpdateButtonText();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            int x = ClientSize.Width - Pixels(14);
            int y = ClientSize.Height / 2;
            int horizontal = Pixels(4);
            int vertical = Pixels(2);
            var smoothing = e.Graphics.SmoothingMode;
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using (var pen = new Pen(Enabled ? SystemColors.ControlText : SystemColors.GrayText, dpi / 96f))
            {
                e.Graphics.DrawLines(pen, new[] {
                    new Point(x - horizontal, y - vertical), new Point(x, y + vertical),
                    new Point(x + horizontal, y - vertical)
                });
            }
            e.Graphics.SmoothingMode = smoothing;
        }

        protected override void OnEnabledChanged(EventArgs e)
        {
            base.OnEnabledChanged(e);
            if (!Enabled && popup != null && popup.Visible)
                popup.Close(ToolStripDropDownCloseReason.CloseCalled);
        }

        protected override void OnFontChanged(EventArgs e)
        {
            base.OnFontChanged(e);
            if (popupLayout != null)
                popupLayout.Font = Font;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (popup.Visible)
                    popup.Close(ToolStripDropDownCloseReason.CloseCalled);
                popup.Dispose();
            }
            base.Dispose(disposing);
        }

        private void TogglePopup(object sender, EventArgs e)
        {
            if (!Enabled || IsDisposed || Disposing)
                return;

            if (popup.Visible)
            {
                popup.Close(ToolStripDropDownCloseReason.CloseCalled);
                return;
            }

            popup.Show(this, new Point(0, Height), ToolStripDropDownDirection.BelowRight);
            choiceList.Focus();
        }

        private void ChoiceListItemCheck(object sender, ItemCheckEventArgs e)
        {
            if (binding || e.Index < 0 || e.Index >= choices.Count)
                return;

            string choice = choices[e.Index];
            bool wasSelected = selected.Contains(choice);
            bool willBeSelected = e.NewValue == CheckState.Checked;
            if (wasSelected == willBeSelected)
                return;

            if (willBeSelected)
                selected.Add(choice);
            else
                selected.Remove(choice);

            UpdateButtonText();
            RaiseSelectionChanged();
        }

        private void ApplySelection(IEnumerable<string> values)
        {
            var next = new HashSet<string>(values ?? Enumerable.Empty<string>(), selected.Comparer);
            bool changed = !selected.SetEquals(next);

            binding = true;
            try
            {
                selected.Clear();
                for (int index = 0; index < choices.Count; index++)
                {
                    string choice = choices[index];
                    bool check = next.Contains(choice);
                    if (check)
                        selected.Add(choice);
                    if (choiceList.GetItemChecked(index) != check)
                        choiceList.SetItemChecked(index, check);
                }
            }
            finally
            {
                binding = false;
            }

            UpdateButtonText();
            if (changed)
                RaiseSelectionChanged();
        }

        private void UpdateButtonText()
        {
            int count = selected.Count;
            if (count == 0)
                Text = emptyText;
            else if (count == choices.Count && choices.Count > 0 && allText != null)
                Text = allText;
            else if (count == 1)
                Text = choiceLabel(Selected[0]);
            else
                Text = count.ToString(CultureInfo.CurrentCulture) + countUnit;

            selectAll.Enabled = choices.Count > 0 && count < choices.Count;
            clearSelection.Enabled = count > 0;
        }

        private void RaiseSelectionChanged()
        {
            EventHandler handler = SelectionChanged;
            if (handler != null)
                handler(this, EventArgs.Empty);
        }

        private Button PopupButton(string text)
        {
            return new Button
            {
                Text = text,
                AutoSize = false,
                Width = Pixels(54),
                Height = Pixels(25),
                Margin = new Padding(Pixels(3), 0, 0, 0)
            };
        }

        private int Pixels(int logical)
        {
            return Math.Max(1, (int)Math.Round(logical * dpi / 96.0));
        }
    }

    internal sealed class StockTree : TreeView
    {
        private const int DetailCount = 3;
        private const int WmLeftButtonDown = 0x0201;
        private const int WmLeftButtonDoubleClick = 0x0203;
        private const long MkControl = 0x0008;
        private readonly int dpi;
        private readonly Dictionary<string, HostStock> marketByKey = new Dictionary<string, HostStock>(StringComparer.Ordinal);
        private readonly Dictionary<string, ExistingInstance> existingByKey = new Dictionary<string, ExistingInstance>(StringComparer.Ordinal);
        private readonly HashSet<string> selectedKeys = new HashSet<string>(StringComparer.Ordinal);
        private int marketCards = 1;
        private Func<HostStock, decimal?> marketQuote;
        private bool changingSelection;

        internal event EventHandler SelectionChanged;

        internal StockTree(int dpi)
        {
            this.dpi = dpi > 0 ? dpi : 96;
            HideSelection = false;
            FullRowSelect = true;
            ShowPlusMinus = true;
            ShowRootLines = true;
            Indent = Pixels(17);
            ItemHeight = Math.Max(Font.Height + Pixels(4), Pixels(24));
            DoubleBuffered = true;
            AccessibleName = "GPU 实例库存及主机配置";
        }

        internal void ShowStock(HostStock[] market, ExistingInstanceCheck[] existing, int marketCards = 1,
            Func<HostStock, decimal?> marketQuote = null)
        {
            this.marketCards = Math.Max(1, marketCards);
            this.marketQuote = marketQuote;
            var rows = new List<StockRow>();
            var keys = new HashSet<string>(StringComparer.Ordinal);
            marketByKey.Clear();
            existingByKey.Clear();
            if (market != null)
            {
                for (int i = 0; i < market.Length; i++)
                {
                    HostStock stock = market[i];
                    if (stock != null)
                    {
                        StockRow row = CreateRow(stock, null, i, keys, this.marketCards, this.marketQuote);
                        rows.Add(row);
                        marketByKey.Add(row.Key, stock);
                    }
                }
            }
            foreach (ExistingInstanceCheck check in existing)
            {
                if (check.Stock.Host != null)
                {
                    StockRow row = CreateRow(check.Stock.Host, check.Instance, 0, keys, this.marketCards, this.marketQuote);
                    rows.Add(row);
                    existingByKey.Add(row.Key, check.Instance);
                }
            }

            var previousNodes = Nodes.Cast<TreeNode>().ToList();
            var previousByKey = previousNodes.ToDictionary(node => (string)node.Tag, StringComparer.Ordinal);
            var nextNodes = new List<TreeNode>(rows.Count);
            bool structureChanged = previousNodes.Count != rows.Count;
            bool changed = structureChanged;

            for (int i = 0; i < rows.Count; i++)
            {
                StockRow row = rows[i];
                TreeNode node;
                if (!previousByKey.TryGetValue(row.Key, out node))
                {
                    node = new TreeNode();
                    structureChanged = true;
                    changed = true;
                }
                else if (!String.Equals((string)node.Tag, row.Key, StringComparison.Ordinal) || i >= previousNodes.Count ||
                    !Object.ReferenceEquals(previousNodes[i], node))
                {
                    structureChanged = true;
                    changed = true;
                }

                if (!String.Equals(node.Text, row.Text, StringComparison.Ordinal) || node.Nodes.Count != DetailCount)
                    changed = true;
                for (int detail = 0; detail < row.Details.Length; detail++)
                {
                    if (detail >= node.Nodes.Count ||
                        !String.Equals(node.Nodes[detail].Text, row.Details[detail], StringComparison.Ordinal))
                        changed = true;
                }
                nextNodes.Add(node);
            }

            if (!changed)
                return;

            var expanded = new HashSet<string>(previousNodes.Where(node => node.IsExpanded)
                .Select(node => (string)node.Tag), StringComparer.Ordinal);
            string selectedTag = TagOf(SelectedNode);
            string topTag = TagOf(TopNode);
            bool selectionChanged = false;
            var nextKeys = new HashSet<string>(rows.Select(row => row.Key), StringComparer.Ordinal);
            if (selectedKeys.Any(key => !nextKeys.Contains(key)))
            {
                selectedKeys.Clear();
                selectionChanged = true;
            }

            changingSelection = true;
            BeginUpdate();
            try
            {
                for (int i = 0; i < rows.Count; i++)
                {
                    StockRow row = rows[i];
                    TreeNode node = nextNodes[i];
                    node.Tag = row.Key;
                    node.Text = row.Text;
                    while (node.Nodes.Count > row.Details.Length)
                        node.Nodes.RemoveAt(node.Nodes.Count - 1);
                    for (int detail = 0; detail < row.Details.Length; detail++)
                    {
                        string detailTag = row.Key + "/detail/" + detail.ToString(CultureInfo.InvariantCulture);
                        if (detail >= node.Nodes.Count)
                            node.Nodes.Add(new TreeNode());
                        node.Nodes[detail].Tag = detailTag;
                        node.Nodes[detail].Text = row.Details[detail];
                    }
                }

                if (structureChanged)
                {
                    Nodes.Clear();
                    foreach (TreeNode node in nextNodes)
                        Nodes.Add(node);

                    foreach (TreeNode node in nextNodes)
                    {
                        if (expanded.Contains((string)node.Tag))
                            node.Expand();
                    }

                    TreeNode selectedNode = FindNode(nextNodes, selectedTag);
                    if (RootKeyOf(selectedNode) == null || !selectedKeys.Contains(RootKeyOf(selectedNode)))
                        selectedNode = FirstSelectedRoot(nextNodes);
                    if (selectedNode != null)
                        SelectedNode = selectedNode;
                    else
                        SelectedNode = null;
                    TreeNode topNode = FindNode(nextNodes, topTag);
                    if (topNode != null)
                        TopNode = topNode;
                }
                UpdateSelectionColors();
            }
            finally
            {
                EndUpdate();
                changingSelection = false;
            }
            if (selectionChanged)
                RaiseSelectionChanged();
        }

        internal void RefreshMarketQuote(string hostId)
        {
            if (String.IsNullOrWhiteSpace(hostId) || marketQuote == null)
                return;

            foreach (TreeNode node in Nodes)
            {
                HostStock stock;
                if (marketByKey.TryGetValue(TagOf(node), out stock) &&
                    String.Equals(stock.Id, hostId, StringComparison.Ordinal))
                    node.Text = CreateRowText(stock, null, marketCards, marketQuote);
            }
        }

        internal HostStock[] VisibleMarketHosts()
        {
            if (!Visible || TopNode == null || VisibleCount <= 0)
                return new HostStock[0];

            var hosts = new List<HostStock>();
            var visitedKeys = new HashSet<string>(StringComparer.Ordinal);
            TreeNode node = TopNode;
            int visibleNodes = VisibleCount;
            for (int i = 0; node != null && i < visibleNodes; i++, node = node.NextVisibleNode)
            {
                string key = RootKeyOf(node);
                HostStock stock;
                if (key != null && visitedKeys.Add(key) && marketByKey.TryGetValue(key, out stock) &&
                    !String.IsNullOrWhiteSpace(stock.Id))
                    hosts.Add(stock);
            }
            return hosts.ToArray();
        }

        internal HostStock SelectedMarketHost
        {
            get
            {
                if (selectedKeys.Count != 1)
                    return null;
                string key = selectedKeys.First();
                HostStock host;
                return key != null && marketByKey.TryGetValue(key, out host) ? host : null;
            }
        }

        internal ExistingInstance[] SelectedExistingInstances
        {
            get
            {
                if (selectedKeys.Count == 0 || selectedKeys.Any(key => !existingByKey.ContainsKey(key)))
                    return new ExistingInstance[0];
                ExistingInstance[] selected = Nodes.Cast<TreeNode>()
                    .Where(node => selectedKeys.Contains(TagOf(node)))
                    .Select(node => existingByKey[TagOf(node)])
                    .ToArray();
                return selected.Length == selectedKeys.Count ? selected : new ExistingInstance[0];
            }
        }

        internal void ClearSelection()
        {
            if (selectedKeys.Count == 0 && SelectedNode == null)
                return;
            bool changed = selectedKeys.Count > 0;
            selectedKeys.Clear();
            changingSelection = true;
            try
            {
                SelectedNode = null;
                UpdateSelectionColors();
            }
            finally
            {
                changingSelection = false;
            }
            if (changed)
                RaiseSelectionChanged();
        }

        protected override void OnAfterSelect(TreeViewEventArgs e)
        {
            base.OnAfterSelect(e);
            if (changingSelection || e.Action != TreeViewAction.ByKeyboard || e.Node == null)
                return;

            string key = RootKeyOf(e.Node);
            if (key == null || !marketByKey.ContainsKey(key) && !existingByKey.ContainsKey(key))
                return;

            bool changed = selectedKeys.Count != 1 || !selectedKeys.Contains(key);
            selectedKeys.Clear();
            selectedKeys.Add(key);
            if (changed)
            {
                UpdateSelectionColors();
                RaiseSelectionChanged();
            }
        }

        protected override void WndProc(ref Message message)
        {
            if (message.Msg == WmLeftButtonDown || message.Msg == WmLeftButtonDoubleClick)
            {
                long point = message.LParam.ToInt64();
                var hit = HitTest(unchecked((short)point), unchecked((short)(point >> 16)));
                if ((hit.Location & TreeViewHitTestLocations.PlusMinus) == 0)
                {
                    if (message.Msg == WmLeftButtonDoubleClick)
                        return;
                    if (hit.Node != null)
                    {
                        Focus();
                        string key = RootKeyOf(hit.Node);
                        if (key != null && (marketByKey.ContainsKey(key) || existingByKey.ContainsKey(key)))
                        {
                            bool controlPressed = (message.WParam.ToInt64() & MkControl) != 0;
                            bool changed;
                            if (controlPressed)
                            {
                                if (!selectedKeys.Add(key))
                                    selectedKeys.Remove(key);
                                changed = true;
                            }
                            else
                            {
                                changed = selectedKeys.Count != 1 || !selectedKeys.Contains(key);
                                selectedKeys.Clear();
                                selectedKeys.Add(key);
                            }

                            changingSelection = true;
                            try
                            {
                                if (selectedKeys.Count == 0)
                                    SelectedNode = null;
                                else if (!selectedKeys.Contains(key))
                                    SelectedNode = FirstSelectedRoot(Nodes.Cast<TreeNode>());
                                else
                                    SelectedNode = hit.Node;
                                UpdateSelectionColors();
                            }
                            finally
                            {
                                changingSelection = false;
                            }
                            if (changed)
                                RaiseSelectionChanged();
                        }
                        return;
                    }
                    if (message.Msg == WmLeftButtonDown)
                    {
                        Focus();
                        ClearSelection();
                        return;
                    }
                }
            }
            base.WndProc(ref message);
        }

        private static StockRow CreateRow(HostStock stock, ExistingInstance instance, int index, HashSet<string> usedKeys,
            int marketCards, Func<HostStock, decimal?> marketQuote)
        {
            bool isExisting = instance != null;
            string identity = isExisting ? instance.Id : FirstNonEmpty(stock.Id, stock.Name,
                stock.Region + "|" + stock.Gpu + "|" + index.ToString(CultureInfo.InvariantCulture));
            string key = (isExisting ? "existing:" : "market:") + Uri.EscapeDataString(identity);
            string uniqueKey = key;
            int duplicate = 2;
            while (!usedKeys.Add(uniqueKey))
                uniqueKey = key + "#" + (duplicate++).ToString(CultureInfo.InvariantCulture);

            string text = CreateRowText(stock, instance, marketCards, marketQuote);
            string total = stock.TotalCards.HasValue
                ? stock.TotalCards.Value.ToString(CultureInfo.CurrentCulture)
                : "未知";
            var details = new[]
            {
                "CPU 型号：" + Available(stock.CpuModel),
                "每卡配置：CPU " + (stock.CpuPerGpu.HasValue
                    ? stock.CpuPerGpu.Value.ToString("0.##", CultureInfo.CurrentCulture) + " 核"
                    : "未知") + " · 内存 " + FormatGiB(stock.MemoryPerGpuBytes) +
                    " · 显存 " + FormatGiB(stock.GpuMemoryBytes),
                "显卡卡数：空闲 " + stock.IdleCards.ToString(CultureInfo.CurrentCulture) +
                    " / 总数 " + total
            };
            return new StockRow(uniqueKey, text, details);
        }

        private static string CreateRowText(HostStock stock, ExistingInstance instance, int marketCards,
            Func<HostStock, decimal?> marketQuote)
        {
            bool isExisting = instance != null;
            var parts = new List<string>
            {
                Available(stock.Gpu),
                Available(stock.Region),
                String.IsNullOrWhiteSpace(stock.Name) ? "主机编号未知" : stock.Name.Trim()
            };
            if (isExisting)
            {
                parts.Insert(0, "已有实例");
                parts.Add(Available(instance.Name));
            }
            parts.Add("空闲 " + stock.IdleCards.ToString(CultureInfo.CurrentCulture) + " 张");
            if (isExisting)
            {
                if (stock.InstanceHourlyTotal.HasValue)
                    parts.Add(FormatHourlyPrice(stock.InstanceHourlyTotal.Value, perCard: false));
            }
            else
            {
                decimal? quote = marketQuote == null ? null : marketQuote(stock);
                if (quote.HasValue)
                    parts.Add(String.Format(CultureInfo.CurrentCulture,
                        "租用报价 ¥{0:0.###}/小时（{1} 张）", quote.Value, marketCards));
                else if (stock.ListedHourlyPerCard.HasValue)
                    parts.Add(String.Format(CultureInfo.CurrentCulture,
                        "参考价 ¥{0:0.###}/卡·小时", stock.ListedHourlyPerCard.Value));
                else
                    parts.Add("参考价暂缺");
            }
            return String.Join(" · ", parts);
        }

        internal static string FormatHourlyPrice(decimal price, bool perCard)
        {
            return String.Format(CultureInfo.CurrentCulture, "租用报价 ¥{0:0.###}{1}", price, perCard ? "/卡·小时" : "/小时");
        }

        private static string FormatGiB(long? bytes)
        {
            if (!bytes.HasValue || bytes.Value < 0)
                return "未知";
            return (bytes.Value / 1073741824d).ToString("0.##", CultureInfo.CurrentCulture) + " GiB";
        }

        private static string Available(string value)
        {
            return String.IsNullOrWhiteSpace(value) ? "未知" : value.Trim();
        }

        private static string FirstNonEmpty(params string[] values)
        {
            return values.FirstOrDefault(value => !String.IsNullOrWhiteSpace(value)) ?? String.Empty;
        }

        private static string TagOf(TreeNode node)
        {
            return node == null ? null : node.Tag as string;
        }

        private static TreeNode FindNode(IEnumerable<TreeNode> nodes, string tag)
        {
            if (tag == null)
                return null;
            foreach (TreeNode node in nodes)
            {
                if (String.Equals(TagOf(node), tag, StringComparison.Ordinal))
                    return node;
                TreeNode child = FindNode(node.Nodes.Cast<TreeNode>(), tag);
                if (child != null)
                    return child;
            }
            return null;
        }

        private static string RootKeyOf(TreeNode node)
        {
            while (node != null && node.Parent != null)
                node = node.Parent;
            return TagOf(node);
        }

        private TreeNode FirstSelectedRoot(IEnumerable<TreeNode> nodes)
        {
            foreach (TreeNode node in nodes)
            {
                if (selectedKeys.Contains(TagOf(node)))
                    return node;
            }
            return null;
        }

        private void UpdateSelectionColors()
        {
            foreach (TreeNode node in Nodes)
            {
                bool selected = selectedKeys.Contains(TagOf(node));
                node.BackColor = selected ? SystemColors.Highlight : Color.Empty;
                node.ForeColor = selected ? SystemColors.HighlightText : Color.Empty;
            }
            Invalidate();
        }

        private void RaiseSelectionChanged()
        {
            EventHandler handler = SelectionChanged;
            if (handler != null)
                handler(this, EventArgs.Empty);
        }

        private int Pixels(int logical)
        {
            return Math.Max(1, (int)Math.Round(logical * dpi / 96.0));
        }

        private sealed class StockRow
        {
            internal StockRow(string key, string text, string[] details)
            {
                Key = key;
                Text = text;
                Details = details;
            }

            internal string Key;
            internal string Text;
            internal string[] Details;
        }
    }
}
