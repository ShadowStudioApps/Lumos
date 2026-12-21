using System;
using System.Collections.Generic;
using System.Drawing;
using System.Text;
using System.Windows.Forms;

namespace Prism
{
    sealed partial class DevicesPanel
    {
        const string Controlled = "Controlled by Lumos";
        const string Experimental = "Experimental devices";
        const string Other = "Other hardware";
        const string Problems = "Device errors";

        const string ExcludedGroup = "Excluded";

        enum CardState { Working, Experimental, Error, Uncontrolled, Excluded }

        sealed class DeviceCardData
        {
            public string Group, Name, Type, Status, Detail, LinkText, LinkUrl;
            public CardState State;
            public bool CanStopLConnect;
            public IDevice Device;
            public DeviceEntry Entry;
            public OpenRgbController OpenRgb;
            public bool CanEnableOpenRgb;
        }

        readonly List<DeviceCardData> deviceCards = new List<DeviceCardData>();
        readonly ToolTip detailTips = new ToolTip { InitialDelay = 250, AutoPopDelay = 12000 };
        readonly Label banner = LumosLayout.MakeBanner();
        readonly Label summary = LumosLayout.TextLabel("Scanning…", LumosTheme.Muted, 9.5f, false);
        readonly LumosButton rescan = new LumosButton { Text = "Auto detect", Glyph = "\uE72C" };
        readonly TableLayoutPanel cards = LumosLayout.Column();
        Panel viewport;
        Action pendingExport;

        void BuildPage()
        {
            BackColor = LumosTheme.Background;
            Disposed += delegate { detailTips.Dispose(); };
            viewport = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
            DarkChrome.Scrollbars(viewport);
            var rows = LumosLayout.Column();
            rows.Padding = new Padding(Dpi.S(22), Dpi.S(20), Dpi.S(22), Dpi.S(18));

            // Header row: Devices title on left, Auto detect + Calibrate colors on right
            var header = new Panel { Height = Dpi.S(42), Margin = new Padding(0, 0, 0, Dpi.S(8)) };
            var title = LumosLayout.TextLabel("Devices", LumosTheme.Text, 19, true);
            title.Dock = DockStyle.Left;
            title.TextAlign = ContentAlignment.MiddleLeft;
            var toolbar = new FlowLayoutPanel { Dock = DockStyle.Right, AutoSize = true, FlowDirection = FlowDirection.RightToLeft,
                WrapContents = false, Margin = Padding.Empty };
            var calibrate = new LumosButton { Text = "Calibrate colors", Glyph = "\uE790", Size = new Size(Dpi.S(154), Dpi.S(36)), Margin = new Padding(Dpi.S(8), Dpi.S(2), 0, 0) };
            calibrate.Click += delegate
            {
                using (var dialog = new CalibrationForm(lighting, settings)) dialog.ShowDialog(FindForm());
                applyNow();
            };
            rescan.Size = new Size(Dpi.S(128), Dpi.S(36));
            rescan.Margin = new Padding(0, Dpi.S(2), 0, 0);
            rescan.Click += delegate { Log.Info("Auto Detect requested"); lighting.Redetect(); applyNow(); Scan(); };
            toolbar.Controls.Add(calibrate);
            toolbar.Controls.Add(rescan);
            header.Controls.Add(title);
            header.Controls.Add(toolbar);
            LumosLayout.AddBlock(rows, header);

            LumosLayout.AddBlock(rows, banner);
            banner.Hide();

            summary.Margin = new Padding(0, 0, 0, Dpi.S(14));
            LumosLayout.AddBlock(rows, summary);
            LumosLayout.AddBlock(rows, cards);
            LumosLayout.AddScrollableRows(viewport, rows);
            Controls.Add(viewport);
        }

        void Populate()
        {
            var active = lighting.Devices;
            var report = lighting.LastReport;
            var errors = lighting.DeviceErrors;
            deviceCards.Clear();
            foreach (var device in active)
            {
                bool experimental = device.Entry.Status == DeviceStatus.Experimental;
                var bridge = device as OpenRgbBridge.Device;
                deviceCards.Add(new DeviceCardData
                {
                    Group = Controlled, Name = device.Name, Type = Type(device.Entry.Category), Detail = device.Detail,
                    Status = experimental ? "Experimental (on)" : "Working", State = experimental ? CardState.Experimental : CardState.Working,
                    Device = device, Entry = bridge == null ? device.Entry : null,
                    OpenRgb = bridge == null ? null : bridge.Controller
                });
            }

            foreach (var controller in lighting.OpenRgbCandidates)
            {
                bool unique = lighting.IsUniqueOpenRgb(controller);
                bool usable = unique && controller.Direct && controller.Leds > 0;
                bool saved = settings.OpenRgbApprovals.Contains(controller.Identity);
                string detail = !unique ? "More than one controller has this identity." :
                    usable ? "Confirm before sharing control with Lumos." : "Direct LED control unavailable.";
                deviceCards.Add(new DeviceCardData
                {
                    Group = "OpenRGB SDK", Name = controller.Name, Detail = OpenRgbBridge.Device.Describe(controller) + " · " + detail,
                    Status = usable || !unique ? "Disabled" : "Unavailable", State = CardState.Uncontrolled,
                    OpenRgb = usable || saved ? controller : null, CanEnableOpenRgb = usable && !saved
                });
            }

            foreach (var error in errors)
            {
                if (error.Key != "Effect")
                {
                    DeviceEntry failed = null;
                    if (report != null) report.Failed.TryGetValue(error.Key, out failed);
                    deviceCards.Add(new DeviceCardData
                    {
                        Group = Problems, Name = error.Key, Status = "Error", Detail = error.Value,
                        State = CardState.Error, Entry = failed,
                        CanStopLConnect = failed != null && report.BusyScreen == failed && report.LConnectRunning
                    });
                }
            }

            if (report != null)
            {
                foreach (var entry in report.Excluded)
                {
                    deviceCards.Add(new DeviceCardData
                    {
                        Group = ExcludedGroup, Name = entry.Name, Type = Type(entry.Category), Entry = entry,
                        Status = "Excluded", State = CardState.Excluded, Detail = "Lumos does not touch this device"
                    });
                }
                foreach (var entry in report.ExperimentalOff)
                {
                    deviceCards.Add(new DeviceCardData
                    {
                        Group = Experimental, Name = entry.Name, Type = Type(entry.Category), Entry = entry,
                        Status = "Experimental (off)", State = CardState.Experimental, Detail = "Driver " + entry.Driver + "; not probed until enabled"
                    });
                }
            }

            string scanError = null;
            foreach (var item in Scanner.UncontrolledItems(lastScan, active))
            {
                bool failed = item.Name == "Scan failed";
                if (failed && scanError == null) scanError = item.Note;
                deviceCards.Add(new DeviceCardData
                {
                    Group = Other, Name = item.Name, Type = item.Category, Status = failed ? "Error" : "Not controlled",
                    State = failed ? CardState.Error : CardState.Uncontrolled,
                    Detail = item.Note + (item.Ids != null ? " (" + item.Ids + ")" : "")
                });
            }

            // Kingston FURY memory is controlled through the PawnIO driver. Without it the memory
            // would simply never show up, so say what is missing and where to get it.
            bool kingston = false;
            foreach (var item in lastScan)
                if (item.Category == "Memory" && item.Name.IndexOf("Kingston", StringComparison.OrdinalIgnoreCase) >= 0) kingston = true;
            if (kingston && !PawnSmbus.IsInstalled())
            {
                deviceCards.Insert(0, new DeviceCardData
                {
                    Group = "Required driver", Name = "PawnIO driver", Type = "Driver", Status = "Not installed", State = CardState.Error,
                    Detail = "Kingston FURY memory needs the signed PawnIO driver. Install it, then press Auto Detect.",
                    LinkText = "Get PawnIO (pawnio.eu)", LinkUrl = "https://pawnio.eu/"
                });
            }

            string warning = "";
            if (takingScreen) warning = "Waiting for L-Connect 3 to release the screen...";
            else if (errors.ContainsKey("Effect")) warning = errors["Effect"];
            else if (errors.Count > 0) warning = "One or more devices need attention. See Device errors below.";
            else if (scanError != null) warning = "Hardware scan failed: " + scanError;
            else if (report != null && report.NeedsAdmin.Count > 0) warning = "Needs administrator: " + string.Join(", ", report.NeedsAdmin) + ".";
            else if (report != null && report.Problems.Count > 0) warning = "Device database: " + string.Join("; ", report.Problems);
            LumosLayout.SetBanner(banner, warning);
            UpdateSummary(active.Count, report);
            DisplayCards();
        }

        void UpdateSummary(int count, DetectReport report)
        {
            string controlled = count == 0 ? "No supported lighting devices detected" : count + (count == 1 ? " device controlled" : " devices controlled");
            summary.Text = report == null ? controlled : controlled + "  ·  " + report.Entries + " models  ·  " + report.Drivers + " drivers";
        }

        void DisplayCards()
        {
            Point scroll = viewport.AutoScrollPosition;
            cards.SuspendLayout();
            while (cards.Controls.Count > 0) cards.Controls[0].Dispose();
            cards.RowCount = 0;
            detailTips.RemoveAll();
            if (deviceCards.Count == 0)
            {
                LumosLayout.AddBlock(cards, CreateEmptyCard());
                cards.ResumeLayout(true);
                viewport.AutoScrollPosition = Point.Empty;
                return;
            }
            string group = null;
            foreach (var data in deviceCards)
            {
                if (data.Group != group)
                {
                    var heading = LumosLayout.SectionHeading(data.Group);
                    if (group != null) heading.Margin = new Padding(0, Dpi.S(12), 0, Dpi.S(8));
                    LumosLayout.AddBlock(cards, heading);
                    group = data.Group;
                }
                LumosLayout.AddBlock(cards, CreateCard(data));
            }
            cards.ResumeLayout(true);
            viewport.AutoScrollPosition = new Point(-scroll.X, -scroll.Y);
        }

        Control CreateEmptyCard()
        {
            var card = new LumosCard { Height = Dpi.S(142), Padding = new Padding(Dpi.S(20)), Margin = new Padding(0, Dpi.S(4), 0, Dpi.S(8)) };
            var stack = LumosLayout.Column();
            stack.BackColor = LumosTheme.Surface;
            var heading = LumosLayout.TextLabel("No supported lighting devices detected", LumosTheme.Text, 12, true);
            heading.Margin = new Padding(0, 0, 0, Dpi.S(6));
            var desc = LumosLayout.TextLabel("Connect a supported device and scan again, or export a report to help add support.", LumosTheme.Muted, 9.5f, false);
            desc.Margin = new Padding(0, 0, 0, Dpi.S(14));
            var actions = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = Padding.Empty };
            var scanAgain = new LumosButton { Text = "Scan again", Glyph = "\uE72C", Size = new Size(Dpi.S(126), Dpi.S(36)), Margin = new Padding(0, 0, Dpi.S(8), 0) };
            scanAgain.Click += delegate { lighting.Redetect(); applyNow(); Scan(); };
            var reportBtn = new LumosButton { Text = "Report or add a device", Glyph = "\uE90A", Size = new Size(Dpi.S(198), Dpi.S(36)), Margin = Padding.Empty };
            reportBtn.Click += delegate
            {
                Export(false, delegate(string err, bool saved)
                {
                    if (!string.IsNullOrEmpty(err)) LumosLayout.SetBanner(banner, err);
                });
            };
            actions.Controls.Add(scanAgain);
            actions.Controls.Add(reportBtn);
            LumosLayout.AddBlock(stack, heading);
            LumosLayout.AddBlock(stack, desc);
            LumosLayout.AddBlock(stack, actions);
            card.Controls.Add(stack);
            return card;
        }

        Control CreateCard(DeviceCardData data)
        {
            var card = new LumosCard
            {
                Height = Dpi.S(68), Margin = new Padding(0, 0, 0, Dpi.S(8)),
                Padding = Padding.Empty
            };
            var glyph = new DeviceGlyph(data.Type, data.Name) { Size = new Size(Dpi.S(42), Dpi.S(42)) };
            var title = new Label
            {
                Text = data.Name, ForeColor = LumosTheme.Text, Font = new Font("Segoe UI", 10.5f, FontStyle.Bold),
                AutoSize = false, AutoEllipsis = true, UseMnemonic = false, BackColor = LumosTheme.Surface,
                TextAlign = ContentAlignment.BottomLeft
            };
            string text = string.IsNullOrEmpty(data.Type) ? data.Detail : data.Type + "  \u00b7  " + data.Detail;
            var detail = new Label
            {
                Text = text, ForeColor = LumosTheme.Muted, Font = new Font("Segoe UI", 9f),
                AutoSize = false, AutoEllipsis = true, UseMnemonic = false, BackColor = LumosTheme.Surface,
                TextAlign = ContentAlignment.TopLeft
            };
            detailTips.SetToolTip(detail, text);
            detailTips.SetToolTip(title, data.Name);

            var badge = new DeviceBadge(data.Status, data.State);
            bool experimental = data.Entry != null && data.Entry.Status == DeviceStatus.Experimental;
            var leds = data.Device as ILedDevice;
            bool canSetLeds = leds != null && !leds.FixedLedCounts;
            bool canSync = data.Device is ITimedHardwareEffect;
            bool canExclude = data.Entry != null;
            bool hasLink = !string.IsNullOrEmpty(data.LinkUrl);
            LumosButton actions = null;
            if (experimental || canSetLeds || canSync || canExclude || hasLink || data.OpenRgb != null)
            {
                actions = new LumosButton { Text = "\u22EF", AccessibleName = "Actions for " + data.Name, Size = new Size(Dpi.S(36), Dpi.S(34)), BackColor = LumosTheme.Surface };
                // WinForms still uses the dropdown after Closed while dispatching an item click.
                // Reuse it for this card and release it when the card is retired.
                var menu = new ContextMenuStrip { Renderer = new ToolStripProfessionalRenderer(new DeviceMenuColors()), ForeColor = LumosTheme.Text, ShowImageMargin = false };
                if (data.OpenRgb != null)
                {
                    bool enable = data.CanEnableOpenRgb;
                    menu.Items.Add(enable ? "Enable OpenRGB control" : "Disable OpenRGB control", null, delegate
                    {
                        if (enable && MessageBox.Show(this,
                            "Enable Lumos control of " + data.Name + " through OpenRGB? Confirm that Lumos is not already controlling this hardware through another driver.",
                            "Enable OpenRGB control", MessageBoxButtons.YesNo, MessageBoxIcon.Question,
                            MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
                        lighting.ApproveOpenRgb(settings, data.OpenRgb, enable);
                        applyNow();
                        Populate();
                    });
                }
                if (data.State == CardState.Excluded)
                    menu.Items.Add("Include in Lumos", null, delegate { ToggleExcluded(data.Entry); });
                else
                {
                    if (data.CanStopLConnect)
                        menu.Items.Add("Stop L-Connect and control this screen", null,
                            delegate { TakeScreen(data.Entry); }).Enabled = !takingScreen;
                    if (experimental)
                        menu.Items.Add(settings.EnabledExperimental.Contains(data.Entry.Id) ? "Disable experimental device" : "Enable experimental device", null, delegate { ToggleExperimental(data.Entry); });
                    if (canExclude) menu.Items.Add("Exclude from Lumos", null, delegate { ToggleExcluded(data.Entry); });
                }
                if (hasLink)
                {
                    string url = data.LinkUrl;
                    menu.Items.Add(data.LinkText, null, delegate
                    {
                        try { WebLinks.Open(url); }
                        catch (Exception ex) { MessageBox.Show("Could not open " + url + ": " + ex.Message, "Lumos"); }
                    });
                }
                if (canSetLeds) menu.Items.Add("LED counts\u2026", null, delegate { EditLedCounts(leds); });
                if (canSync) menu.Items.Add("Sync with wave\u2026", null, delegate { EditSyncOffset(data.Device); });
                card.Disposed += delegate { menu.Dispose(); };
                actions.Click += delegate { menu.Show(actions, new Point(actions.Width, actions.Height), ToolStripDropDownDirection.BelowLeft); };
                card.Controls.Add(actions);
            }

            card.Controls.Add(glyph);
            card.Controls.Add(title);
            card.Controls.Add(detail);
            card.Controls.Add(badge);

            Action layoutRow = delegate
            {
                int w = card.ClientSize.Width;
                int h = card.ClientSize.Height;
                if (w <= 0 || h <= 0) return;
                int padX = Dpi.S(14);
                int gap = Dpi.S(12);
                glyph.Location = new Point(padX, (h - glyph.Height) / 2);

                int rightEdge = w - padX;
                if (actions != null)
                {
                    actions.Location = new Point(rightEdge - actions.Width, (h - actions.Height) / 2);
                    rightEdge = actions.Left - Dpi.S(10);
                }
                badge.Location = new Point(Math.Max(glyph.Right + gap, rightEdge - badge.Width), (h - badge.Height) / 2);

                // While cards are rebuilt this row can briefly be almost zero wide. Guard the
                // calculated text width so layout never collapses or throws.
                int textLeft = glyph.Right + gap;
                int textW = Math.Max(10, badge.Left - gap - textLeft);
                int titleH = Dpi.S(23);
                int detailH = Dpi.S(19);
                int textTop = (h - titleH - detailH) / 2;
                title.SetBounds(textLeft, textTop, textW, titleH);
                detail.SetBounds(textLeft, textTop + titleH, textW, detailH);
            };
            card.SizeChanged += delegate { layoutRow(); };
            layoutRow();
            return card;
        }

        string ReportText()
        {
            var report = new StringBuilder("Lumos v" + AppVersion.Display + " device report\r\n\r\n");
            string group = null;
            foreach (var data in deviceCards)
            {
                if (data.Group != group)
                {
                    if (group != null) report.AppendLine();
                    report.AppendLine("[" + data.Group + "]");
                    group = data.Group;
                }
                report.AppendLine(string.Format("- {0} | {1} | {2} | {3}", data.Name, data.Type, data.Status, data.Detail));
            }
            report.AppendLine();
            report.AppendLine(summary.Text);
            var detection = lighting.LastReport;
            if (detection != null)
            {
                if (detection.NeedsAdmin.Count > 0) report.AppendLine("Needs administrator: " + string.Join(", ", detection.NeedsAdmin));
                foreach (string problem in detection.Problems) report.AppendLine("Device database: " + problem);
            }
            string effectError;
            if (lighting.DeviceErrors.TryGetValue("Effect", out effectError)) report.AppendLine("Effect: " + effectError);
            return report.ToString();
        }

        sealed class DeviceGlyph : Control
        {
            static readonly Font LabelFont = new Font("Segoe UI", 8.5f, FontStyle.Bold);
            readonly string code;

            public DeviceGlyph(string type, string name)
            {
                string n = (name ?? "").ToLowerInvariant();
                if (type == "Motherboard") code = "MB";
                else if (type == "Graphics card") code = "GPU";
                else if (type == "Memory") code = "RAM";
                else if (type == "Driver") code = "DRV";
                else if (n.Contains("screen")) code = "SC";
                else if (n.Contains("keyboard")) code = "KB";
                else if (n.Contains("mouse")) code = "MS";
                else if (n.Contains("fan")) code = "FAN";
                else if (n.Contains("strip")) code = "LED";
                else code = "DEV";
                DoubleBuffered = true;
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                LumosTheme.Rounded(e.Graphics, ClientRectangle, Dpi.S(9), LumosTheme.IconTile, Color.Empty);
                TextRenderer.DrawText(e.Graphics, code, LabelFont, ClientRectangle, LumosTheme.Accent,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            }
        }

        sealed class DeviceBadge : Control
        {
            readonly Color dot;
            static readonly Font BadgeFont = new Font("Segoe UI", 9f);

            public DeviceBadge(string text, CardState state)
            {
                Text = AccessibleName = text;
                dot = state == CardState.Working ? LumosTheme.Working : state == CardState.Experimental ? LumosTheme.Warning
                    : state == CardState.Error ? LumosTheme.Error : LumosTheme.Muted;
                int measured = TextRenderer.MeasureText(text, BadgeFont).Width + Dpi.S(34);
                Size = new Size(Math.Max(Dpi.S(142), measured), Dpi.S(30));
                DoubleBuffered = true;
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                LumosTheme.Rounded(e.Graphics, ClientRectangle, Dpi.S(15), LumosTheme.Field, LumosTheme.ControlBorder);
                int size = Dpi.S(7);
                int textW = TextRenderer.MeasureText(Text, BadgeFont).Width;
                int totalW = size + Dpi.S(7) + textW;
                int startX = Math.Max(Dpi.S(10), (Width - totalW) / 2);
                using (var brush = new SolidBrush(dot)) e.Graphics.FillEllipse(brush, startX, (Height - size) / 2, size, size);
                var text = new Rectangle(startX + size + Dpi.S(7), 0, Math.Max(1, Width - startX - size - Dpi.S(10)), Height);
                TextRenderer.DrawText(e.Graphics, Text, BadgeFont, text, LumosTheme.Text, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPadding);
            }
        }

        sealed class DeviceMenuColors : ProfessionalColorTable
        {
            public override Color ToolStripDropDownBackground { get { return LumosTheme.Surface; } }
            public override Color MenuBorder { get { return LumosTheme.Border; } }
            public override Color MenuItemBorder { get { return LumosTheme.Accent; } }
            public override Color MenuItemSelected { get { return LumosTheme.Selection; } }
        }
    }
}
