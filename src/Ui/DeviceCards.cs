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
        readonly Label banner = LumosLayout.MakeBanner();
        readonly Label summary = LumosLayout.TextLabel("Scanning…", LumosTheme.Muted, 10, false);
        readonly LumosButton rescan = new LumosButton { Text = "Auto Detect", Glyph = "\uE72C" };
        readonly TableLayoutPanel cards = LumosLayout.Column();
        Panel viewport;
        Action pendingExport;

        void BuildPage()
        {
            BackColor = LumosTheme.Background;
            viewport = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
            DarkChrome.Scrollbars(viewport);
            var rows = LumosLayout.Column();
            rows.Padding = new Padding(Dpi.S(30), Dpi.S(22), Dpi.S(30), Dpi.S(18));
            var title = LumosLayout.TextLabel("Devices", LumosTheme.Text, 25, true);
            title.Margin = new Padding(0, 0, 0, Dpi.S(10));
            LumosLayout.AddBlock(rows, title);
            LumosLayout.AddBlock(rows, banner);
            banner.Hide();

            var toolbar = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(0, 0, 0, Dpi.S(12)) };
            rescan.Size = new Size(Dpi.S(132), Dpi.S(39));
            rescan.Margin = new Padding(0, 0, Dpi.S(8), 0);
            rescan.Click += delegate { Log.Info("Auto Detect requested"); lighting.Redetect(); applyNow(); Scan(); };
            toolbar.Controls.Add(rescan);
            var calibrate = new LumosButton { Text = "Calibrate colors", Glyph = "\uE790", Size = new Size(Dpi.S(162), Dpi.S(39)), Margin = Padding.Empty };
            calibrate.Click += delegate
            {
                using (var dialog = new CalibrationForm(lighting, settings)) dialog.ShowDialog(FindForm());
                applyNow();
            };
            toolbar.Controls.Add(calibrate);
            LumosLayout.AddBlock(rows, toolbar);

            summary.Margin = new Padding(0, 0, 0, Dpi.S(18));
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
            string group = null;
            foreach (var data in deviceCards)
            {
                if (data.Group != group)
                {
                    var heading = LumosLayout.SectionHeading(data.Group);
                    if (group != null) heading.Margin = new Padding(0, Dpi.S(8), 0, Dpi.S(8));
                    LumosLayout.AddBlock(cards, heading);
                    group = data.Group;
                }
                LumosLayout.AddBlock(cards, CreateCard(data));
            }
            cards.ResumeLayout(true);
            viewport.AutoScrollPosition = new Point(-scroll.X, -scroll.Y);
        }

        Control CreateCard(DeviceCardData data)
        {
            var card = new LumosCard
            {
                AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(0, 0, 0, Dpi.S(8)),
                Padding = new Padding(Dpi.S(13), Dpi.S(11), Dpi.S(13), Dpi.S(11))
            };
            var layout = new TableLayoutPanel
            {
                AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, BackColor = LumosTheme.Surface, Margin = Padding.Empty,
                ColumnCount = 4, Dock = DockStyle.Top
            };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Dpi.S(49)));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Dpi.S(40)));
            layout.Controls.Add(new DeviceGlyph(data.Type) { Size = new Size(Dpi.S(37), Dpi.S(37)), Anchor = AnchorStyles.Left, Margin = Padding.Empty }, 0, 0);

            var copy = LumosLayout.Column();
            copy.Dock = DockStyle.Fill;
            var title = LumosLayout.TextLabel(data.Name, LumosTheme.Text, 11, true);
            title.Margin = new Padding(0, 0, 0, Dpi.S(3));
            string text = string.IsNullOrEmpty(data.Type) ? data.Detail : data.Type + "  ·  " + data.Detail;
            var detail = LumosLayout.TextLabel(text, LumosTheme.Muted, 9, false);
            copy.SizeChanged += delegate
            {
                // While cards are rebuilt this column is briefly almost zero wide. Wrapping the
                // text at that width would make the card thousands of pixels tall, so there is
                // no limit until a real width is known.
                int width = copy.ClientSize.Width;
                var maximum = width < Dpi.S(120) ? Size.Empty : new Size(width, 0);
                title.MaximumSize = detail.MaximumSize = maximum;
            };
            LumosLayout.AddBlock(copy, title);
            LumosLayout.AddBlock(copy, detail);
            layout.Controls.Add(copy, 1, 0);

            var badge = new DeviceBadge(data.Status, data.State) { Margin = new Padding(Dpi.S(10), 0, Dpi.S(8), 0), Anchor = AnchorStyles.Right };
            layout.Controls.Add(badge, 2, 0);
            bool experimental = data.Entry != null && data.Entry.Status == DeviceStatus.Experimental;
            var leds = data.Device as ILedDevice;
            bool canSetLeds = leds != null && !leds.FixedLedCounts;
            bool canSync = data.Device is ITimedHardwareEffect;
            bool canExclude = data.Entry != null;
            bool hasLink = !string.IsNullOrEmpty(data.LinkUrl);
            if (experimental || canSetLeds || canSync || canExclude || hasLink || data.OpenRgb != null)
            {
                var actions = new LumosButton { Text = "⋯", AccessibleName = "Actions for " + data.Name, Size = new Size(Dpi.S(38), Dpi.S(34)), Anchor = AnchorStyles.Right, Margin = Padding.Empty };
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
                if (canSetLeds) menu.Items.Add("LED counts…", null, delegate { EditLedCounts(leds); });
                if (canSync) menu.Items.Add("Sync with wave…", null, delegate { EditSyncOffset(data.Device); });
                card.Disposed += delegate { menu.Dispose(); };
                actions.Click += delegate { menu.Show(actions, new Point(actions.Width, actions.Height), ToolStripDropDownDirection.BelowLeft); };
                layout.Controls.Add(actions, 3, 0);
            }
            card.Controls.Add(layout);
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
            static readonly Font Symbols = new Font("Segoe MDL2 Assets", 11f);
            readonly string glyph;

            public DeviceGlyph(string type)
            {
                glyph = type == "Motherboard" ? "\uE950" : type == "Graphics card" ? "\uE7F4" : type == "Memory" ? "\uE964" : "\uE772";
                DoubleBuffered = true;
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                LumosTheme.Rounded(e.Graphics, ClientRectangle, Dpi.S(8), LumosTheme.Selection, Color.Empty);
                TextRenderer.DrawText(e.Graphics, glyph, Symbols, ClientRectangle, LumosTheme.Accent, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }
        }

        sealed class DeviceBadge : Control
        {
            readonly Color dot;
            static readonly Font BadgeFont = new Font("Segoe UI", 9f);

            public DeviceBadge(string text, CardState state)
            {
                Text = AccessibleName = text;
                dot = state == CardState.Working ? Color.FromArgb(107, 219, 169) : state == CardState.Experimental ? Color.FromArgb(255, 196, 106)
                    : state == CardState.Error ? Color.FromArgb(255, 131, 145) : LumosTheme.Muted;
                Size = new Size(TextRenderer.MeasureText(text, BadgeFont).Width + Dpi.S(31), Dpi.S(28));
                DoubleBuffered = true;
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                LumosTheme.Rounded(e.Graphics, ClientRectangle, Dpi.S(13), LumosTheme.Field, LumosTheme.Border);
                int size = Dpi.S(7);
                using (var brush = new SolidBrush(dot)) e.Graphics.FillEllipse(brush, Dpi.S(10), (Height - size) / 2, size, size);
                var text = new Rectangle(Dpi.S(22), 0, Width - Dpi.S(26), Height);
                TextRenderer.DrawText(e.Graphics, Text, BadgeFont, text, LumosTheme.Text, TextFormatFlags.VerticalCenter | TextFormatFlags.Left);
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
