using System;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

namespace AutoDLWatch
{
    internal static class BillingDialogs
    {
        internal static RentalImage ConfirmNewRental(Form owner, HostStock host, int cards,
            decimal hourlyQuote, RentalImage[] images)
        {
            if (host == null || images == null || images.Length == 0)
                return null;
            bool hasImage = false;
            foreach (RentalImage image in images)
                hasImage |= image != null;
            if (!hasImage)
                return null;

            using (DialogLayout layout = new DialogLayout(owner, "确认租用并启动", "确认租用并开机"))
            {
                layout.AddHeading("将为此主机租用 GPU 实例并立即开机。");

                TableLayoutPanel details = layout.CreateDetailsTable();
                layout.AddDetail(details, "地区", Display(host.Region, "未知地区"));
                layout.AddDetail(details, "主机", Display(host.Name, "未知主机"));
                layout.AddDetail(details, "型号与卡数", String.Format(CultureInfo.CurrentCulture,
                    "{0} × {1} 张", Display(host.Gpu, "未知型号"), cards));
                layout.AddDetail(details, "本次报价", FormatRate(hourlyQuote), emphasize: true);
                layout.AddControl(details);

                layout.AddHeading("公共镜像");
                ComboBox imageSelector = layout.AddImageSelector(images);
                layout.AddNote("开机后按时计费，费用以 AutoDL 账单为准。");

                RentalImage selected = null;
                layout.ConfirmButton.Enabled = false;
                imageSelector.SelectedIndexChanged += delegate
                {
                    layout.ConfirmButton.Enabled = imageSelector.SelectedItem is RentalImage;
                    RentalImage hovered = imageSelector.SelectedItem as RentalImage;
                    layout.SetImageToolTip(imageSelector, hovered == null ? "" : hovered.Label);
                };
                layout.ConfirmButton.Click += delegate
                {
                    selected = imageSelector.SelectedItem as RentalImage;
                    if (selected != null)
                        layout.DialogResult = DialogResult.OK;
                };

                return layout.Show(owner) == DialogResult.OK ? selected : null;
            }
        }

        internal static bool ConfirmInstanceStartup(Form owner, StartupQuote quote)
        {
            if (quote == null)
                return false;

            string title = quote.WithoutGpu ? "确认无卡开机" : "确认已有实例开机";
            using (DialogLayout layout = new DialogLayout(owner, title, quote.WithoutGpu ? "确认无卡开机" : "确认开机"))
            {
                layout.AddHeading(quote.WithoutGpu ? "无卡模式使用 0 张 GPU、0.5 核 CPU 和 2 GB 内存。"
                    : "确认后将为已有实例分配 GPU，开机后开始计费。");

                TableLayoutPanel details = layout.CreateDetailsTable();
                layout.AddDetail(details, "实例", Display(quote.InstanceName, quote.InstanceId));
                if (!String.IsNullOrWhiteSpace(quote.InstanceId) &&
                    !String.Equals(quote.InstanceName, quote.InstanceId, StringComparison.Ordinal))
                    layout.AddDetail(details, "实例 ID", quote.InstanceId);
                layout.AddDetail(details, "主机号", Display(quote.MachineName, "未知主机号"));
                if (!quote.WithoutGpu)
                {
                    layout.AddDetail(details, "GPU 与卡数", String.Format(CultureInfo.CurrentCulture,
                        "{0} × {1} 张", Display(quote.Gpu, "未知型号"), quote.RequiredCards));
                }
                layout.AddDetail(details, quote.WithoutGpu ? "无卡费率" : "本次报价", FormatRate(quote.HourlyTotal), emphasize: true);
                layout.AddControl(details);

                layout.AddNote(quote.WithoutGpu ? "无卡模式按 AutoDL 的统一费率计费。" : "请核对实例和小时价，费用以 AutoDL 账单为准。");
                layout.ConfirmButton.Click += delegate
                {
                    layout.DialogResult = DialogResult.OK;
                };
                return layout.Show(owner) == DialogResult.OK;
            }
        }

        internal static bool ConfirmBatchInstanceStartup(Form owner, StartupQuote[] quotes, string[] skipped)
        {
            if (quotes == null || quotes.Length == 0 || quotes.Any(quote => quote == null || quote.WithoutGpu))
                return false;

            using (DialogLayout layout = new DialogLayout(owner, "确认批量开机", "确认批量开机"))
            {
                layout.AddHeading(String.Format(CultureInfo.CurrentCulture,
                    "将为 {0} 台已有实例提交 GPU 开机请求。", quotes.Length));

                TableLayoutPanel total = layout.CreateDetailsTable();
                layout.AddDetail(total, "合计小时价", FormatRate(quotes.Sum(quote => quote.HourlyTotal)), emphasize: true);
                layout.AddControl(total);
                foreach (StartupQuote quote in quotes)
                {
                    layout.AddHeading(Display(quote.InstanceName, quote.InstanceId));
                    TableLayoutPanel details = layout.CreateDetailsTable();
                    if (!String.IsNullOrWhiteSpace(quote.InstanceId) &&
                        !String.Equals(quote.InstanceName, quote.InstanceId, StringComparison.Ordinal))
                        layout.AddDetail(details, "实例 ID", quote.InstanceId);
                    layout.AddDetail(details, "主机号", Display(quote.MachineName, "未知主机号"));
                    layout.AddDetail(details, "GPU 与卡数", String.Format(CultureInfo.CurrentCulture,
                        "{0} × {1} 张", Display(quote.Gpu, "未知型号"), quote.RequiredCards));
                    layout.AddDetail(details, "本次小时价", FormatRate(quote.HourlyTotal));
                    layout.AddControl(details);
                }

                if (skipped != null && skipped.Length > 0)
                {
                    layout.AddHeading("预检跳过 " + skipped.Length + " 台");
                    foreach (string reason in skipped)
                        layout.AddNote(reason);
                }

                layout.AddNote("请核对每台实例及小时价。费用以 AutoDL 账单为准。");
                layout.ConfirmButton.Click += delegate
                {
                    layout.DialogResult = DialogResult.OK;
                };
                return layout.Show(owner) == DialogResult.OK;
            }
        }

        internal static void ShowInstanceStartupResults(Form owner, string[] results, int submitted, int total)
        {
            using (DialogLayout layout = new DialogLayout(owner, "开机结果", "关闭", closeOnly: true))
            {
                layout.AddHeading(String.Format(CultureInfo.CurrentCulture,
                    "已提交 {0} / {1} 台实例的开机请求", submitted, total));
                foreach (string result in results)
                    layout.AddNote(result);
                layout.AddNote("提交后的开机进度可在 AutoDL 实例页查看。");

                layout.Show(owner);
            }
        }

        private static string FormatRate(decimal amount)
        {
            return amount.ToString("0.###", CultureInfo.CurrentCulture) + " 元/小时";
        }

        private static string Display(string value, string fallback)
        {
            return String.IsNullOrWhiteSpace(value) ? (fallback ?? "") : value.Trim();
        }

        private sealed class DialogLayout : IDisposable
        {
            private readonly Form form;
            private readonly Panel contentPanel;
            private readonly FlowLayoutPanel content;
            private readonly FlowLayoutPanel footer;
            private readonly ToolTip imageToolTip;
            private readonly Font boldFont;
            private readonly Font priceFont;
            private readonly int dpi;
            private readonly int contentWidth;
            private readonly int maximumHeight;
            private readonly int fixedHeight;

            internal DialogLayout(Form owner, string title, string confirmText, bool closeOnly = false)
            {
                dpi = GetDpi(owner);
                Rectangle workArea = GetWorkingArea(owner);
                int width = Math.Max(1, Math.Min(Scale(480), workArea.Width - Scale(48)));
                maximumHeight = Math.Max(1, workArea.Height - Scale(48));
                int padding = Scale(14);
                int footerHeight = Scale(48);
                fixedHeight = padding * 2 + footerHeight;

                form = new Form
                {
                    Text = title,
                    StartPosition = owner == null ? FormStartPosition.CenterScreen : FormStartPosition.CenterParent,
                    FormBorderStyle = FormBorderStyle.FixedDialog,
                    MaximizeBox = false,
                    MinimizeBox = false,
                    ShowIcon = false,
                    ShowInTaskbar = false,
                    AutoScaleMode = AutoScaleMode.None,
                    Font = owner == null ? SystemFonts.MessageBoxFont : owner.Font,
                    ClientSize = new Size(width, Math.Min(Scale(380), maximumHeight))
                };
                boldFont = new Font(form.Font, FontStyle.Bold);
                priceFont = new Font(form.Font.FontFamily, form.Font.Size + 1F, FontStyle.Bold, form.Font.Unit);

                TableLayoutPanel root = new TableLayoutPanel
                {
                    Dock = DockStyle.Fill,
                    ColumnCount = 1,
                    RowCount = 2,
                    Padding = new Padding(padding),
                    Margin = Padding.Empty
                };
                root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
                root.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
                root.RowStyles.Add(new RowStyle(SizeType.Absolute, footerHeight));

                contentPanel = new Panel
                {
                    Dock = DockStyle.Fill,
                    AutoScroll = true,
                    Margin = Padding.Empty,
                    Padding = Padding.Empty
                };
                contentWidth = Math.Max(1, width - (padding * 2) - Scale(22));
                content = new FlowLayoutPanel
                {
                    AutoSize = true,
                    AutoSizeMode = AutoSizeMode.GrowAndShrink,
                    FlowDirection = FlowDirection.TopDown,
                    WrapContents = false,
                    Width = contentWidth,
                    Location = Point.Empty,
                    Margin = Padding.Empty,
                    Padding = Padding.Empty,
                    Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
                };
                contentPanel.Controls.Add(content);

                footer = new FlowLayoutPanel
                {
                    Dock = DockStyle.Fill,
                    FlowDirection = FlowDirection.RightToLeft,
                    WrapContents = false,
                    Margin = Padding.Empty,
                    Padding = Padding.Empty,
                    TabStop = false
                };
                ConfirmButton = CreateButton(confirmText, Scale(156), Scale(36));
                CancelButton = CreateButton("取消", Scale(82), Scale(36));
                ConfirmButton.TabIndex = 1;
                CancelButton.TabIndex = 0;
                CancelButton.DialogResult = DialogResult.Cancel;
                ConfirmButton.Margin = new Padding(Scale(8), 0, 0, 0);
                CancelButton.Margin = new Padding(Scale(8), 0, 0, 0);
                footer.Controls.Add(ConfirmButton);
                if (closeOnly)
                {
                    ConfirmButton.DialogResult = DialogResult.OK;
                }
                else
                {
                    footer.Controls.Add(CancelButton);
                }

                root.Controls.Add(contentPanel, 0, 0);
                root.Controls.Add(footer, 0, 1);
                form.Controls.Add(root);
                form.AcceptButton = closeOnly ? ConfirmButton : CancelButton;
                form.CancelButton = closeOnly ? ConfirmButton : CancelButton;
                form.Shown += delegate { (closeOnly ? ConfirmButton : CancelButton).Focus(); };
                imageToolTip = new ToolTip { ShowAlways = true, AutoPopDelay = 12000 };
            }

            internal Button ConfirmButton { get; private set; }
            internal Button CancelButton { get; private set; }
            internal DialogResult DialogResult
            {
                get { return form.DialogResult; }
                set { form.DialogResult = value; }
            }

            internal void AddHeading(string text)
            {
                Label heading = new Label
                {
                    AutoSize = true,
                    MaximumSize = new Size(contentWidth, 0),
                    Text = text,
                    Font = boldFont,
                    Margin = new Padding(0, Scale(4), 0, Scale(12))
                };
                content.Controls.Add(heading);
            }

            internal TableLayoutPanel CreateDetailsTable()
            {
                TableLayoutPanel table = new TableLayoutPanel
                {
                    AutoSize = true,
                    AutoSizeMode = AutoSizeMode.GrowAndShrink,
                    ColumnCount = 2,
                    RowCount = 0,
                    Width = contentWidth,
                    Margin = new Padding(0, 0, 0, Scale(12)),
                    Padding = Padding.Empty
                };
                table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Scale(116)));
                table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
                return table;
            }

            internal void AddDetail(TableLayoutPanel table, string label, string value, bool emphasize = false)
            {
                int row = table.RowCount++;
                table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                Label key = new Label
                {
                    AutoSize = true,
                    Text = label,
                    ForeColor = SystemColors.GrayText,
                    Margin = new Padding(0, Scale(3), Scale(10), Scale(7)),
                    Anchor = AnchorStyles.Top | AnchorStyles.Left
                };
                Label detail = new Label
                {
                    AutoSize = true,
                    MaximumSize = new Size(Math.Max(1, contentWidth - Scale(126)), 0),
                    Text = value ?? "",
                    Margin = new Padding(0, Scale(3), 0, Scale(7)),
                    Anchor = AnchorStyles.Top | AnchorStyles.Left
                };
                if (emphasize)
                {
                    key.Font = priceFont;
                    detail.Font = priceFont;
                }
                table.Controls.Add(key, 0, row);
                table.Controls.Add(detail, 1, row);
            }

            internal void AddControl(Control control)
            {
                content.Controls.Add(control);
            }

            internal ComboBox AddImageSelector(RentalImage[] images)
            {
                ComboBox selector = new ComboBox
                {
                    AccessibleName = "公共镜像",
                    DropDownStyle = ComboBoxStyle.DropDownList,
                    DrawMode = DrawMode.OwnerDrawFixed,
                    IntegralHeight = false,
                    MaxDropDownItems = 10,
                    ItemHeight = Scale(24),
                    Width = contentWidth,
                    Margin = new Padding(0, 0, 0, Scale(10)),
                    SelectedIndex = -1
                };
                foreach (RentalImage image in images)
                {
                    if (image != null)
                        selector.Items.Add(image);
                }
                selector.DrawItem += delegate(object sender, DrawItemEventArgs e)
                {
                    e.DrawBackground();
                    if (e.Index >= 0 && e.Index < selector.Items.Count)
                    {
                        object item = selector.Items[e.Index];
                        string text = item == null ? "" : item.ToString();
                        TextRenderer.DrawText(e.Graphics, text, selector.Font, e.Bounds,
                            e.ForeColor, TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter |
                            TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                    }
                    e.DrawFocusRectangle();
                };
                selector.DropDown += delegate
                {
                    int largest = selector.Width;
                    foreach (RentalImage image in images)
                    {
                        if (image == null)
                            continue;
                        Size measured = TextRenderer.MeasureText(Display(image.ToString(), image.Label),
                            selector.Font, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
                        largest = Math.Max(largest, measured.Width + Scale(36));
                    }
                    Rectangle workArea = Screen.FromControl(form).WorkingArea;
                    Point location = selector.PointToScreen(Point.Empty);
                    int available = Math.Max(selector.Width, workArea.Right - location.X - Scale(12));
                    selector.DropDownWidth = Math.Min(largest, available);
                    selector.DropDownHeight = Math.Min(Scale(240), workArea.Height / 2);
                };
                content.Controls.Add(selector);
                return selector;
            }

            internal void AddNote(string text)
            {
                Label note = new Label
                {
                    AutoSize = true,
                    MaximumSize = new Size(contentWidth, 0),
                    Text = text,
                    ForeColor = SystemColors.GrayText,
                    Margin = new Padding(0, Scale(2), 0, Scale(8))
                };
                content.Controls.Add(note);
            }

            internal void SetImageToolTip(ComboBox selector, string text)
            {
                imageToolTip.SetToolTip(selector, text);
            }

            internal DialogResult Show(Form owner)
            {
                int desiredHeight = content.GetPreferredSize(new Size(contentWidth, 0)).Height + fixedHeight;
                form.ClientSize = new Size(form.ClientSize.Width, Math.Min(maximumHeight, Math.Max(Scale(160), desiredHeight)));
                return owner == null ? form.ShowDialog() : form.ShowDialog(owner);
            }

            public void Dispose()
            {
                imageToolTip.Dispose();
                form.Dispose();
                boldFont.Dispose();
                priceFont.Dispose();
            }

            private Button CreateButton(string text, int width, int height)
            {
                return new Button
                {
                    Text = text,
                    Width = width,
                    Height = height,
                    UseVisualStyleBackColor = true,
                    AutoSize = false,
                    FlatStyle = FlatStyle.System
                };
            }

            private int Scale(int logical)
            {
                return Math.Max(1, (int)Math.Round(logical * dpi / 96.0));
            }

            private static int GetDpi(Form owner)
            {
                try
                {
                    using (Graphics graphics = owner == null ? Graphics.FromHwnd(IntPtr.Zero) : owner.CreateGraphics())
                        return Math.Max(96, (int)Math.Round(graphics.DpiX));
                }
                catch
                {
                    return 96;
                }
            }

            private static Rectangle GetWorkingArea(Form owner)
            {
                try
                {
                    return owner != null ? Screen.FromControl(owner).WorkingArea : Screen.PrimaryScreen.WorkingArea;
                }
                catch
                {
                    return SystemInformation.WorkingArea;
                }
            }
        }
    }
}
