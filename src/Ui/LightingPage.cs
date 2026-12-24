using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Prism
{
    sealed class EffectCard : Control
    {
        static readonly SolidBrush SharedBrush = new SolidBrush(Color.White);
        static readonly Font NameFont = new Font("Segoe UI", 9.5f);
        static readonly Font TagFont = new Font("Segoe UI", 7.5f, FontStyle.Bold);
        const int SegmentCount = 30;

        public readonly string EffectId;
        public readonly IEffect Effect;
        public readonly CustomEffect Custom;
        public bool Selected;
        public bool Active;
        public bool Edited;
        public Color HighlightColor = LumosTheme.Accent;
        bool hovered;
        readonly EffectFrame sampleFrame = new EffectFrame { GpuTemperature = float.NaN };
        readonly int[] stripColors = new int[SegmentCount];
        readonly int[] nextColors = new int[SegmentCount];
        bool stripValid;
        LumosButton moreButton;

        public EffectCard(string id, string name, IEffect effect, CustomEffect custom)
        {
            EffectId = id;
            Text = AccessibleName = name;
            Effect = effect;
            Custom = custom;
            AccessibleRole = AccessibleRole.RadioButton;
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        public Color CardFill
        {
            get { return Selected ? LumosTheme.Selection : hovered ? LumosTheme.Hover : LumosTheme.Field; }
        }

        public Rectangle StripBounds
        {
            get
            {
                int padX = Dpi.S(10);
                int stripH = Dpi.S(12);
                int stripY = Height - Dpi.S(10) - stripH;
                return new Rectangle(padX, stripY, Math.Max(10, Width - padX * 2), stripH);
            }
        }

        public void AttachMoreButton(LumosButton button)
        {
            moreButton = button;
            SyncMoreFill();
            button.MouseEnter += delegate { if (!hovered) { hovered = true; SyncMoreFill(); Invalidate(); } };
            button.MouseLeave += delegate { if (hovered && !ClientRectangle.Contains(PointToClient(MousePosition))) { hovered = false; SyncMoreFill(); Invalidate(); } };
        }

        public void SyncMoreFill()
        {
            if (moreButton == null) return;
            Color fill = CardFill;
            if (moreButton.BackColor != fill)
            {
                moreButton.BackColor = fill;
                moreButton.Invalidate();
            }
        }

        // Update the cached strip sample and return true only if any LED color changed.
        public bool UpdateSample(double seconds, int speed, Color baseColor)
        {
            sampleFrame.Seconds = seconds;
            sampleFrame.Speed = speed;
            sampleFrame.BaseColor = baseColor;
            var led = Effect as ILedEffect;
            bool changed = !stripValid;
            for (int i = 0; i < SegmentCount; i++)
            {
                Color c;
                if (Effect == null) c = sampleFrame.BaseColor;
                else if (led != null) c = led.ColorAt(sampleFrame, 0, 1, i / (double)SegmentCount);
                else c = Effect.ColorFor(sampleFrame, 0, 1);

                // Keep unlit pixels visible as dark slots like the mockup.
                int r = c.R, gr = c.G, b = c.B;
                if (r < 28 && gr < 28 && b < 36)
                {
                    if (r < 26) r = 26;
                    if (gr < 28) gr = 28;
                    if (b < 38) b = 38;
                }
                int argb = (255 << 24) | (r << 16) | (gr << 8) | b;
                nextColors[i] = argb;
                if (stripColors[i] != argb) changed = true;
            }
            if (changed)
            {
                Array.Copy(nextColors, stripColors, SegmentCount);
                stripValid = true;
            }
            return changed;
        }

        public void SetSample(double seconds, int speed, Color baseColor)
        {
            UpdateSample(seconds, speed, baseColor);
        }

        protected override void OnMouseEnter(EventArgs e) { hovered = true; SyncMoreFill(); Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e)
        {
            if (!ClientRectangle.Contains(PointToClient(MousePosition)))
            {
                hovered = false;
                SyncMoreFill();
                Invalidate();
            }
            base.OnMouseLeave(e);
        }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Rectangle strip = StripBounds;
            if (!stripValid) UpdateSample(sampleFrame.Seconds, sampleFrame.Speed, sampleFrame.BaseColor);

            // Fast path: when only the LED strip was invalidated, skip background, border and text.
            if (!strip.Contains(e.ClipRectangle))
            {
                g.Clear(Parent == null ? LumosTheme.Background : Parent.BackColor);
                Color fill = CardFill;
                Color border = Selected ? HighlightColor : (Focused && ShowFocusCues) ? LumosTheme.Accent : LumosTheme.ControlBorder;
                LumosTheme.Rounded(g, ClientRectangle, Dpi.S(8), fill, border);

                int padX = Dpi.S(10);
                int topY = Dpi.S(8);
                int rightPad = HasChildren ? Dpi.S(34) : padX;
                int tagW = 0;

                if (Active)
                {
                    tagW = Dpi.S(46);
                    var tagRect = new Rectangle(Width - rightPad - tagW, topY, tagW, Dpi.S(17));
                    LumosTheme.Rounded(g, tagRect, Dpi.S(6), LumosTheme.Accent, Color.Empty);
                    TextRenderer.DrawText(g, "Active", TagFont, tagRect, LumosTheme.AccentText,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                    tagW += Dpi.S(6);
                }
                else if (Edited)
                {
                    tagW = Dpi.S(44);
                    var tagRect = new Rectangle(Width - rightPad - tagW, topY, tagW, Dpi.S(17));
                    LumosTheme.Rounded(g, tagRect, Dpi.S(6), LumosTheme.Hover, LumosTheme.ControlBorder);
                    TextRenderer.DrawText(g, "Edited", TagFont, tagRect, LumosTheme.Muted,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                    tagW += Dpi.S(6);
                }

                var nameRect = new Rectangle(padX, topY - Dpi.S(1), Math.Max(1, Width - padX - rightPad - tagW), Dpi.S(20));
                TextRenderer.DrawText(g, Text, NameFont, nameRect, LumosTheme.Text,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
            }

            // Live animated segmented LED strip
            float pitch = strip.Width / (float)SegmentCount;
            float gap = Math.Max(1f, Dpi.S(1));
            float segW = Math.Max(1f, pitch - gap);
            for (int i = 0; i < SegmentCount; i++)
            {
                SharedBrush.Color = Color.FromArgb(stripColors[i]);
                g.FillRectangle(SharedBrush, strip.X + i * pitch, strip.Y, segW, strip.Height);
            }
        }
    }

    sealed partial class MainForm
    {
        readonly LumosButton powerButton = new LumosButton { AccessibleName = "Lighting power", AccessibleRole = AccessibleRole.CheckButton, Switch = true };
        readonly Label settingsStatus = LumosLayout.MakeBanner();
        readonly Dictionary<string, EffectCard> effectCards = new Dictionary<string, EffectCard>(StringComparer.OrdinalIgnoreCase);
        readonly List<LumosButton> pageButtons = new List<LumosButton>();
        readonly List<Control> pages = new List<Control>();
        readonly StudioBranding studio = new StudioBranding();
        Panel titleBar;
        Panel pageHost;
        Panel lightingPage;
        Panel lightingTop;
        Panel sidePanel;
        Panel swatchRow;
        Label deviceCountLabel;
        Label colorsLabel;
        TableLayoutPanel effectsGrid;
        Control colorControls;
        Control speedControls;
        LumosPreview preview;
        LumosButton tabAll, tabCalm, tabEnergetic;
        string activeFilter = "All";
        int pageIndex = -1;
        bool showColor;
        bool updatingCards;
        double lastCardUpdateSeconds = -1;

        bool processingPositionChange;

        protected override CreateParams CreateParams
        {
            get
            {
                const int WS_MINIMIZEBOX = 0x00020000, WS_MAXIMIZEBOX = 0x00010000;
                const int WS_THICKFRAME = 0x00040000, WS_SYSMENU = 0x00080000;
                var parameters = base.CreateParams;
                parameters.Style |= WS_MINIMIZEBOX | WS_MAXIMIZEBOX | WS_SYSMENU;
                // WinForms consults CreateParams during restore to calculate the
                // outer size. Our sizing border occupies no non-client space.
                if (!processingPositionChange) parameters.Style |= WS_THICKFRAME;
                return parameters;
            }
        }

        void BuildWindow()
        {
            Text = "Lumos";
            Font = new Font("Segoe UI", 9.5f);
            AutoScaleMode = AutoScaleMode.None; // Layout measurements are scaled explicitly by Dpi.
            ForeColor = LumosTheme.Text;
            BackColor = LumosTheme.Background;
            FormBorderStyle = FormBorderStyle.None;
            DarkChrome.Window(this);
            StartPosition = FormStartPosition.CenterScreen;
            SizeGripStyle = SizeGripStyle.Hide;
            var windowIcon = LumosIcons.Load(SystemInformation.IconSize);
            Icon = windowIcon;
            Disposed += delegate { windowIcon.Dispose(); studio.Dispose(); };

            Rectangle screen = Screen.FromPoint(Cursor.Position).WorkingArea;
            MinimumSize = new Size(Math.Min(Dpi.S(680), screen.Width), Math.Min(Dpi.S(460), screen.Height));
            Size = new Size(Math.Min(Dpi.S(1100), screen.Width), Math.Min(Dpi.S(780), screen.Height));

            titleBar = new Panel { Dock = DockStyle.Top, Height = Dpi.S(42), BackColor = LumosTheme.Sidebar };
            var brandSize = new Size(Dpi.S(18), Dpi.S(18));
            Bitmap brandImage;
            using (var brandResource = LumosIcons.Load(brandSize)) brandImage = brandResource.ToBitmap();
            var brandIcon = new PictureBox { Image = brandImage, SizeMode = PictureBoxSizeMode.Zoom, Location = new Point(Dpi.S(18), Dpi.S(12)), Size = brandSize };
            brandIcon.Disposed += delegate { brandImage.Dispose(); };
            var brand = LumosLayout.TextLabel("Lumos", LumosTheme.Text, 11.5f, true);
            brand.Location = new Point(Dpi.S(44), Dpi.S(10));
            titleBar.Controls.Add(brandIcon);
            titleBar.Controls.Add(brand);
            titleBar.MouseDown += DragWindow;
            brand.MouseDown += DragWindow;
            brandIcon.MouseDown += DragWindow;
            titleBar.MouseUp += CaptionMenu;
            brand.MouseUp += CaptionMenu;
            brandIcon.MouseUp += CaptionMenu;

            AddCaptionButton("\uE8BB", "Close to tray", delegate { Close(); });
            var maximize = AddCaptionButton("\uE922", "Maximize or restore", ToggleMaximized);
            AddCaptionButton("\uE921", "Minimize", delegate { WindowState = FormWindowState.Minimized; });
            titleBar.DoubleClick += ToggleMaximized;
            Resize += delegate
            {
                maximize.Text = WindowState == FormWindowState.Maximized ? "\uE923" : "\uE922";
                UpdatePlayback();
            };

            var sidebar = new Panel { Dock = DockStyle.Left, Width = Dpi.S(170), BackColor = LumosTheme.Sidebar, Padding = new Padding(Dpi.S(12), Dpi.S(16), Dpi.S(12), Dpi.S(12)) };
            var navigation = LumosLayout.Column();
            sidebar.Controls.Add(navigation);
            var studioLink = new StudioLink(studio.Sidebar);
            studioLink.Click += delegate { ShowPage(3); };
            sidebar.Controls.Add(studioLink);

            pageHost = new Panel { Dock = DockStyle.Fill, BackColor = LumosTheme.Background };
            var content = new Panel { Dock = DockStyle.Fill, Padding = new Padding(0, Dpi.S(1), 0, 0), BackColor = LumosTheme.Border };
            content.Controls.Add(pageHost);
            content.Controls.Add(sidebar);
            Controls.Add(content);
            Controls.Add(titleBar);

            AddPage(navigation, "Lighting", "\uE706", BuildLightingPage());
            AddPage(navigation, "Devices", "\uE772", devices);
            AddPage(navigation, "Settings", "\uE713", BuildSettingsPage());
            AddPage(navigation, "About", "\uE946", BuildAboutPage());
            VisibleChanged += delegate { UpdatePlayback(); };
            ShowPage(0);
        }

        LumosButton AddCaptionButton(string glyph, string name, EventHandler click)
        {
            var button = new LumosButton { Text = glyph, AccessibleName = name, Dock = DockStyle.Right, Width = Dpi.S(42), Caption = true };
            button.Click += click;
            titleBar.Controls.Add(button);
            button.BringToFront();
            return button;
        }

        void AddPage(TableLayoutPanel navigation, string name, string glyph, Control page)
        {
            int index = pages.Count;
            var button = new LumosButton { Text = name, Glyph = glyph, Navigation = true, Height = Dpi.S(40), Margin = new Padding(0, 0, 0, Dpi.S(5)) };
            button.Click += delegate { ShowPage(index); };
            LumosLayout.AddBlock(navigation, button);
            pageButtons.Add(button);
            pages.Add(page);
            page.Dock = DockStyle.Fill;
            page.Visible = false;
            pageHost.Controls.Add(page);
        }

        void UpdatePlayback()
        {
            if (preview != null && !preview.IsDisposed)
                preview.SetPaused(pageIndex != 0 || !Visible || WindowState == FormWindowState.Minimized);
        }

        void ShowPage(int index)
        {
            if (pageIndex == index) return;
            if (pageIndex >= 0)
            {
                pages[pageIndex].Hide();
                pageButtons[pageIndex].Selected = false;
            }
            pageIndex = index;
            pages[index].Show();
            pages[index].BringToFront();
            pageButtons[index].Selected = true;
            UpdatePlayback();
            if (pages[index] == devices && !devices.HasScanned) devices.Scan();
        }

        Control BuildLightingPage()
        {
            lightingPage = new Panel { AutoScroll = true, BackColor = LumosTheme.Background };
            DarkChrome.Scrollbars(lightingPage);
            var rows = LumosLayout.Column();
            rows.Padding = new Padding(Dpi.S(22), Dpi.S(18), Dpi.S(22), Dpi.S(18));

            // Header row: Lighting title + dynamic device count + On/Off switch
            var header = new Panel { Height = Dpi.S(40), Margin = new Padding(0, 0, 0, Dpi.S(12)) };
            var heading = LumosLayout.TextLabel("Lighting", LumosTheme.Text, 19, true);
            heading.Dock = DockStyle.Left;
            heading.TextAlign = ContentAlignment.MiddleLeft;
            var rightHeader = new FlowLayoutPanel { Dock = DockStyle.Right, AutoSize = true, FlowDirection = FlowDirection.RightToLeft,
                WrapContents = false, Margin = Padding.Empty, Padding = Padding.Empty };
            powerButton.Size = new Size(Dpi.S(98), Dpi.S(34));
            powerButton.Margin = new Padding(Dpi.S(12), Dpi.S(3), 0, 0);
            deviceCountLabel = LumosLayout.TextLabel("", LumosTheme.Muted, 9.5f, false);
            deviceCountLabel.AutoSize = true;
            deviceCountLabel.Margin = new Padding(0, Dpi.S(10), 0, 0);
            rightHeader.Controls.Add(powerButton);
            rightHeader.Controls.Add(deviceCountLabel);
            header.Controls.Add(heading);
            header.Controls.Add(rightHeader);
            LumosLayout.AddBlock(rows, header);

            LumosLayout.AddBlock(rows, status);
            status.Hide();

            // Top area: Preview stage (left) + Side panel (right)
            // Keep the stage and Apply/Cancel controls visible above the scrolling card grid.
            lightingTop = new Panel { Margin = new Padding(0, 0, 0, Dpi.S(14)) };
            preview = new LumosPreview();
            preview.OnScanAgain = delegate
            {
                devices.Scan();
                var _ = RedetectScreenAsync();
            };
            preview.OnReportDevice = delegate
            {
                ShowPage(1);
                devices.Export(false, delegate(string err, bool saved)
                {
                    if (!string.IsNullOrEmpty(err)) LumosLayout.SetBanner(status, err);
                });
            };
            preview.FrameAdvanced += OnPreviewFrameAdvanced;
            sidePanel = BuildSidePanel();
            lightingTop.Controls.Add(preview);
            lightingTop.Controls.Add(sidePanel);
            LumosLayout.AddBlock(rows, lightingTop);

            // Tabs + Import / New effect toolbar
            var toolbar = new Panel { Height = Dpi.S(38), Margin = new Padding(0, Dpi.S(2), 0, Dpi.S(10)) };
            var tabs = new FlowLayoutPanel { Dock = DockStyle.Left, AutoSize = true, WrapContents = false, Margin = Padding.Empty };
            tabAll = MakeFilterTab("All");
            tabCalm = MakeFilterTab("Calm");
            tabEnergetic = MakeFilterTab("Energetic");
            tabs.Controls.Add(tabAll);
            tabs.Controls.Add(tabCalm);
            tabs.Controls.Add(tabEnergetic);

            var actions = new FlowLayoutPanel { Dock = DockStyle.Right, AutoSize = true, FlowDirection = FlowDirection.RightToLeft,
                WrapContents = false, Margin = Padding.Empty };
            var newBtn = new LumosButton { Text = "+ New effect", Size = new Size(Dpi.S(112), Dpi.S(34)), Margin = new Padding(Dpi.S(6), 0, 0, 0) };
            newBtn.Click += delegate { EditCustom(null, false); };
            var importBtn = new LumosButton { Text = "Import effect...", Size = new Size(Dpi.S(122), Dpi.S(34)), Margin = Padding.Empty };
            importBtn.Click += delegate { ChooseImport(); };
            actions.Controls.Add(newBtn);
            actions.Controls.Add(importBtn);
            toolbar.Controls.Add(tabs);
            toolbar.Controls.Add(actions);
            LumosLayout.AddBlock(rows, toolbar);

            LumosLayout.AddBlock(rows, transferError);
            transferError.UseMnemonic = false;
            transferError.Hide();

            effectsGrid = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 4, Margin = Padding.Empty };
            effectsGrid.SizeChanged += delegate { ArrangeEffectGrid(effectsGrid); };
            LumosLayout.AddBlock(rows, effectsGrid);

            BuildEffectCards();
            LumosLayout.AddScrollableRows(lightingPage, rows);

            Action layoutTop = delegate { LayoutLightingTop(lightingTop); };
            lightingTop.SizeChanged += delegate { layoutTop(); };
            lightingPage.SizeChanged += delegate { layoutTop(); };
            return lightingPage;
        }

        void LayoutLightingTop(Panel container)
        {
            if (container == null || preview == null || sidePanel == null) return;
            int w = container.ClientSize.Width;
            if (w <= 0) return;
            int gap = Dpi.S(14);
            int sideW = Dpi.S(248);
            // On short screens stack the side panel below the preview instead of squeezing controls.
            bool stack = w < Dpi.S(640);
            int previewW = stack ? w : Math.Max(Dpi.S(260), w - sideW - gap);
            int previewH = preview.PreferredHeightForWidth(previewW);
            int sideMinH = RequiredSidePanelHeight();

            if (stack)
            {
                preview.SetBounds(0, 0, w, previewH);
                sidePanel.SetBounds(0, previewH + gap, w, sideMinH);
                container.Height = previewH + gap + sideMinH;
            }
            else
            {
                int totalH = Math.Max(previewH, sideMinH);
                preview.SetBounds(0, 0, previewW, totalH);
                sidePanel.SetBounds(previewW + gap, 0, sideW, totalH);
                container.Height = totalH;
            }
            LayoutSidePanelControls();
        }

        int RequiredSidePanelHeight()
        {
            int pad = Dpi.S(14);
            int y = pad + Dpi.S(24) + Dpi.S(24) + Dpi.S(20);
            if (swatchRow != null && swatchRow.Visible) y += Dpi.S(40);
            if (colorControls != null && colorControls.Visible) y += Dpi.S(42);
            else if (swatchRow == null || !swatchRow.Visible) y += Dpi.S(6);
            y += Dpi.S(46) + Dpi.S(44) + Dpi.S(22);
            int btnH = Dpi.S(36);
            int btnGap = Dpi.S(8);
            return y + btnH * 2 + btnGap + pad;
        }

        Panel BuildSidePanel()
        {
            var card = new LumosCard { BackColor = LumosTheme.Surface, Padding = new Padding(Dpi.S(14)) };
            colorsLabel = LumosLayout.TextLabel("Colors", LumosTheme.Muted, 8.8f, false);
            swatchRow = new Panel { BackColor = LumosTheme.Surface };
            colorControls = BuildColorControls();
            colorControls.BackColor = LumosTheme.Surface;
            brightness.BackColor = LumosTheme.Surface;
            speed.BackColor = LumosTheme.Surface;
            speedControls = speed;

            applyPreview.Click += delegate { ApplyPreview(); };
            cancelPreview.Click += delegate { CancelPreview(); };

            card.Controls.Add(sideEffectName);
            card.Controls.Add(previewState);
            card.Controls.Add(colorsLabel);
            card.Controls.Add(swatchRow);
            card.Controls.Add(colorControls);
            card.Controls.Add(brightness);
            card.Controls.Add(speed);
            card.Controls.Add(brightnessHint);
            card.Controls.Add(applyPreview);
            card.Controls.Add(cancelPreview);
            return card;
        }

        void LayoutSidePanelControls()
        {
            if (sidePanel == null) return;
            int pad = Dpi.S(14);
            int innerW = Math.Max(Dpi.S(120), sidePanel.ClientSize.Width - pad * 2);
            int y = pad;

            sideEffectName.SetBounds(pad, y, innerW, Dpi.S(24));
            y += Dpi.S(24);
            previewState.SetBounds(pad, y, innerW, Dpi.S(18));
            y += Dpi.S(26);

            colorsLabel.SetBounds(pad, y, innerW, Dpi.S(17));
            y += Dpi.S(20);
            if (swatchRow.Visible)
            {
                swatchRow.SetBounds(pad, y, innerW, Dpi.S(34));
                y += Dpi.S(40);
            }
            if (colorControls.Visible)
            {
                colorControls.SetBounds(pad, y, innerW, Dpi.S(34));
                y += Dpi.S(42);
            }
            else if (!swatchRow.Visible)
            {
                y += Dpi.S(6);
            }

            brightness.SetBounds(pad, y, innerW, Dpi.S(40));
            y += Dpi.S(46);
            speed.SetBounds(pad, y, innerW, Dpi.S(40));
            y += Dpi.S(44);
            brightnessHint.SetBounds(pad, y, innerW, Dpi.S(16));

            int btnH = Dpi.S(36);
            int btnGap = Dpi.S(8);
            int bottomY = Math.Max(y + Dpi.S(22), sidePanel.ClientSize.Height - pad - btnH * 2 - btnGap);
            applyPreview.SetBounds(pad, bottomY, innerW, btnH);
            cancelPreview.SetBounds(pad, bottomY + btnH + btnGap, innerW, btnH);
        }

        Control BuildColorControls()
        {
            var line = new TableLayoutPanel { BackColor = LumosTheme.Surface, ColumnCount = 3, Margin = Padding.Empty };
            line.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Dpi.S(38)));
            line.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            line.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Dpi.S(54)));
            colorButton.Text = "";
            colorButton.Dock = hexApply.Dock = DockStyle.Fill;
            colorButton.Margin = hexApply.Margin = Padding.Empty;
            var field = new LumosCard { BackColor = LumosTheme.Field, Dock = DockStyle.Fill, Margin = new Padding(Dpi.S(6), 0, Dpi.S(6), 0) };
            hexBox.BorderStyle = BorderStyle.None;
            hexBox.AccessibleName = "Hex color";
            hexBox.BackColor = LumosTheme.Field;
            hexBox.ForeColor = LumosTheme.Text;
            hexBox.Location = new Point(Dpi.S(8), Dpi.S(8));
            hexBox.Width = Math.Max(0, field.ClientSize.Width - Dpi.S(16));
            hexBox.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            field.Controls.Add(hexBox);
            line.Controls.Add(colorButton, 0, 0);
            line.Controls.Add(field, 1, 0);
            line.Controls.Add(hexApply, 2, 0);
            return line;
        }

        LumosButton MakeFilterTab(string text)
        {
            var btn = new LumosButton
            {
                Text = text,
                Size = new Size(text == "Energetic" ? Dpi.S(92) : Dpi.S(64), Dpi.S(34)),
                Margin = new Padding(0, 0, Dpi.S(6), 0),
                Selected = text == activeFilter
            };
            btn.Click += delegate { SetFilter(text); };
            return btn;
        }

        void SetFilter(string filter)
        {
            if (activeFilter == filter) return;
            activeFilter = filter;
            tabAll.Selected = filter == "All";
            tabCalm.Selected = filter == "Calm";
            tabEnergetic.Selected = filter == "Energetic";
            BuildEffectCards();
            UpdateLightingControls();
        }

        static bool MatchesFilter(IEffect effect, CustomEffect custom, string filter)
        {
            if (filter == "All") return true;
            // Custom user effects appear under All.
            if (custom != null && !custom.IsLibrary) return false;
            bool energetic = false;
            if (custom != null)
            {
                string t = custom.Type;
                energetic = t == "comet" || t == "sparkle" || t == "scanner" ||
                    t == "meteor" || t == "wipe" || t == "collide" || t == "heartbeat";
            }
            else if (effect != null)
            {
                string id = effect.Id;
                energetic = IsEffect(id, "flash") || IsEffect(id, "rainbow-sync");
            }
            return filter == "Energetic" ? energetic : !energetic;
        }

        void OnPreviewFrameAdvanced(object sender, EventArgs e)
        {
            if (updatingCards || pageIndex != 0 || !Visible || WindowState == FormWindowState.Minimized) return;
            if (effectsGrid == null || lightingPage == null) return;
            double secs = preview.CurrentSeconds;
            // Animate effect card strips at ~10 fps instead of every 31 ms preview tick.
            if (lastCardUpdateSeconds >= 0 && secs >= lastCardUpdateSeconds && secs - lastCardUpdateSeconds < 0.095) return;
            lastCardUpdateSeconds = secs;

            int spd = preview.CurrentSpeed;
            Color baseCol = preview.CurrentBaseColor;

            // Compute viewport intersection in managed coordinates (no PointToScreen per card).
            int viewH = lightingPage.ClientSize.Height;
            int gridTop = (effectsGrid.Parent != null ? effectsGrid.Parent.Top : 0) + effectsGrid.Top;
            var controls = effectsGrid.Controls;
            for (int i = 0; i < controls.Count; i++)
            {
                var card = controls[i] as EffectCard;
                if (card == null || !card.Visible) continue;
                int cardTop = gridTop + card.Top;
                if (cardTop + card.Height < 0 || cardTop > viewH) continue;
                if (card.UpdateSample(secs, spd, baseCol))
                    card.Invalidate(card.StripBounds);
            }
        }

        void BuildEffectCards()
        {
            updatingCards = true;
            try
            {
                effectsGrid.SuspendLayout();
                while (effectsGrid.Controls.Count > 0) effectsGrid.Controls[0].Dispose();
                effectsGrid.RowCount = 0;
                effectCards.Clear();

                // Built-in effects first
                if (MatchesFilter(null, null, activeFilter))
                    AddEffectCard("", "Static", null, null);
                foreach (var effect in softwareEffects)
                {
                    if (string.IsNullOrEmpty(effect.Id)) continue;
                    var custom = effect as CustomEffect;
                    if (custom != null) continue;
                    if (MatchesFilter(effect, null, activeFilter))
                        AddEffectCard(effect.Id, effect.Name, effect, null);
                }
                // Library effects
                foreach (var effect in softwareEffects)
                {
                    var custom = effect as CustomEffect;
                    if (custom == null || !custom.IsLibrary) continue;
                    if (MatchesFilter(effect, custom, activeFilter))
                        AddEffectCard(effect.Id, effect.Name, effect, custom);
                }
                // User custom effects
                foreach (var effect in softwareEffects)
                {
                    var custom = effect as CustomEffect;
                    if (custom == null || custom.IsLibrary) continue;
                    if (MatchesFilter(effect, custom, activeFilter))
                        AddEffectCard(effect.Id, effect.Name, effect, custom);
                }

                effectsGrid.ResumeLayout(true);
                ArrangeEffectGrid(effectsGrid, true);
            }
            finally { updatingCards = false; }

            Guid missing;
            if (activeFilter == "All" && !effectCards.ContainsKey(settings.SoftwareEffect) && Guid.TryParse(settings.SoftwareEffect, out missing))
            {
                settings.SoftwareEffect = "";
                settings.Effect = Effect.Static;
            }
        }

        void AddEffectCard(string id, string name, IEffect effect, CustomEffect custom)
        {
            int index = effectsGrid.Controls.Count;
            var card = new EffectCard(id, name, effect, custom)
            {
                Height = Dpi.S(64),
                Dock = DockStyle.Fill,
                Margin = EffectCardMargin(index, Math.Max(1, effectsGrid.ColumnCount))
            };
            card.SetSample(preview != null ? preview.CurrentSeconds : 0, DisplaySettings.Speed, DisplaySettings.Color);
            if (custom != null)
            {
                var stops = custom.Stops;
                if (stops.Length > 0) card.HighlightColor = stops[0];
                card.Edited = custom.IsLibrary && custom.IsEdited;
                AttachMenu(card, custom);
            }
            card.Click += delegate { SelectPreview(id); };
            effectCards.Add(id, card);
            effectsGrid.Controls.Add(card, index % effectsGrid.ColumnCount, index / effectsGrid.ColumnCount);
        }

        void EditCustom(CustomEffect source, bool duplicate)
        {
            string id;
            bool colorsOnly = source != null && source.IsLibrary && !duplicate;
            using (var editor = new EffectEditor(DisplaySettings, source, duplicate, softwareEffects, lighting.Devices, settings, colorsOnly))
            {
                preview.SetPaused(true);
                try { if (editor.ShowDialog(this) != DialogResult.OK) return; }
                finally { UpdatePlayback(); }
                id = editor.EffectId;
            }
            RefreshCustom(id);
        }

        void RefreshCustom(string selected = null)
        {
            string previous = settings.SoftwareEffect;
            CustomFiles.Reload(softwareEffects);
            // A catalog refresh recreates even unchanged effects. Preserve identity
            // so selecting the running card still returns to immediate adjustments,
            // and apply immediately when the currently active effect itself changed.
            var active = activeEffect as CustomEffect;
            bool activeChanged = false;
            if (active != null)
            {
                int index = softwareEffects.FindIndex(e => IsEffect(e.Id, active.Id));
                if (index >= 0)
                {
                    var updated = softwareEffects[index] as CustomEffect;
                    if (active.SameDefinition(updated)) softwareEffects[index] = active;
                    else
                    {
                        activeEffect = updated;
                        activeChanged = true;
                    }
                }
            }
            BuildEffectCards();
            if (!IsEffect(previous, settings.SoftwareEffect))
            {
                // The active file was removed. Keep the existing Static fallback.
                activeEffect = null;
                CancelPreview();
                ApplyNow();
            }
            else if (activeChanged)
            {
                lighting.UseEffects(softwareEffects);
                if (selected != null && IsEffect(selected, activeEffect.Id)) draft = null;
                ApplyNow();
                if (selected != null && !IsEffect(selected, activeEffect.Id)) SelectPreview(selected);
                else if (draft != null && !effectCards.ContainsKey(draft.SoftwareEffect)) CancelPreview();
                else UpdateLightingControls();
                return;
            }
            if (selected != null) SelectPreview(selected);
            else if (draft != null && !effectCards.ContainsKey(draft.SoftwareEffect)) CancelPreview();
            else UpdateLightingControls();
        }

        bool ConfirmAction(string title, string detail, string action)
        {
            return AskAction(title, detail, action, null) == DialogResult.Yes;
        }

        DialogResult AskAction(string title, string detail, string action, string alternative)
        {
            using (var dialog = new Form {
                Text = title, FormBorderStyle = FormBorderStyle.None, ShowInTaskbar = false,
                AutoScaleMode = AutoScaleMode.None, StartPosition = FormStartPosition.CenterParent,
                BackColor = LumosTheme.Border, ForeColor = LumosTheme.Text, Font = Font,
                Padding = new Padding(1), ClientSize = new Size(Dpi.S(460), Dpi.S(210))
            })
            {
                var rows = LumosLayout.Column();
                rows.BackColor = LumosTheme.Background;
                rows.Padding = new Padding(Dpi.S(22));
                LumosLayout.AddBlock(rows, LumosLayout.SectionHeading(title));
                var message = LumosLayout.TextLabel(detail, LumosTheme.Muted, 10, false);
                message.UseMnemonic = false;
                message.MaximumSize = new Size(Dpi.S(410), 0);
                LumosLayout.AddBlock(rows, message);
                var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true,
                    Margin = new Padding(0, Dpi.S(18), 0, 0) };
                var cancel = new LumosButton { Text = "Cancel", Selected = true, DialogResult = DialogResult.Cancel };
                var confirm = new LumosButton { Text = action, DialogResult = DialogResult.Yes };
                cancel.Size = confirm.Size = new Size(Dpi.S(110), Dpi.S(38));
                buttons.Controls.Add(confirm);
                if (alternative != null)
                    buttons.Controls.Add(new LumosButton { Text = alternative, DialogResult = DialogResult.No, Size = cancel.Size });
                buttons.Controls.Add(cancel);
                LumosLayout.AddBlock(rows, buttons);
                dialog.Controls.Add(rows);
                dialog.AcceptButton = dialog.CancelButton = cancel;
                dialog.ActiveControl = cancel;
                dialog.Load += delegate { dialog.ClientSize = new Size(dialog.ClientSize.Width, rows.Height + 2); };
                return dialog.ShowDialog(this);
            }
        }

        void RevealEffectControl(Control child)
        {
            if (lightingPage != null) lightingPage.ScrollControlIntoView(child);
        }

        void DuplicateLibrary(CustomEffect source)
        {
            Transfer("duplicate", delegate
            {
                var copy = new CustomEffect(Guid.NewGuid().ToString(), CopyName(source.Name), source.Type,
                    source.Stops, source.Backward, source.Size, source.SpeedFactor, source.UsesPickedColor, null);
                CustomFiles.Save(copy);
                RefreshCustom(copy.Id);
                EffectCard card;
                if (effectCards.TryGetValue(copy.Id, out card)) RevealEffectControl(card);
            });
        }

        void AttachMenu(EffectCard card, CustomEffect effect)
        {
            var more = new LumosButton { Text = "\uE712", Caption = true, UseOwnBackColor = true,
                AccessibleName = "Options for " + effect.Name, Size = new Size(Dpi.S(26), Dpi.S(24)) };
            Action align = delegate {
                more.Location = new Point(card.Width - Dpi.S(31), Dpi.S(5));
                card.SyncMoreFill();
            };
            card.Controls.Add(more);
            card.AttachMoreButton(more);
            card.Resize += delegate { align(); };
            align();
            var menu = new ContextMenuStrip { BackColor = LumosTheme.Surface, ForeColor = LumosTheme.Text, ShowImageMargin = false };
            menu.Items.Add("Edit", null, delegate { EditCustom(effect, false); });
            if (effect.IsLibrary && effect.IsEdited)
            {
                menu.Items.Add("Reset to default", null, delegate
                {
                    try { CustomFiles.ResetLibraryOverride(effect.Id); }
                    catch (Exception ex) { LumosLayout.SetBanner(status, "Could not reset effect: " + ex.Message); return; }
                    RefreshCustom(effect.Id);
                });
            }
            menu.Items.Add("Duplicate", null, delegate
            {
                if (effect.IsLibrary) DuplicateLibrary(effect);
                else EditCustom(effect, true);
            });
            menu.Items.Add("Export...", null, delegate { ChooseExport(effect); });
            if (!effect.IsLibrary)
            {
                menu.Items.Add("Import effect...", null, delegate { ChooseImport(); });
                menu.Items.Add("Delete", null, delegate
                {
                    if (!ConfirmAction("Delete effect?", "This will permanently delete \u201c" + effect.Name + "\u201d and its file.\n" +
                        effect.FilePath, "Delete")) return;
                    try { UserFiles.Run(delegate { System.IO.File.Delete(effect.FilePath); }); }
                    catch (Exception ex) { LumosLayout.SetBanner(status, "Could not delete effect: " + ex.Message); return; }
                    RefreshCustom();
                });
            }
            menu.Font = Font;
            foreach (ToolStripItem action in menu.Items)
                action.Padding = new Padding(Dpi.S(5), Dpi.S(4), Dpi.S(5), Dpi.S(4));
            card.ContextMenuStrip = menu;
            more.Click += delegate { menu.Show(more, 0, more.Height); };
            card.Disposed += delegate { menu.Dispose(); };
        }

        static Padding EffectCardMargin(int index, int columns)
        {
            return new Padding(0, 0, (index % columns == columns - 1) ? 0 : Dpi.S(10), Dpi.S(10));
        }

        static void ArrangeEffectGrid(TableLayoutPanel grid, bool force = false)
        {
            int w = grid.ClientSize.Width;
            int minCard = Dpi.S(172);
            int columns = w <= 0 ? 4 : Math.Max(2, Math.Min(6, w / minCard));
            if (!force && grid.ColumnCount == columns) return;
            grid.SuspendLayout();
            grid.ColumnCount = columns;
            grid.ColumnStyles.Clear();
            for (int i = 0; i < columns; i++) grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / columns));
            for (int i = 0; i < grid.Controls.Count; i++)
            {
                Control card = grid.Controls[i];
                grid.SetCellPosition(card, new TableLayoutPanelCellPosition(i % columns, i / columns));
                card.Margin = EffectCardMargin(i, columns);
            }
            grid.ResumeLayout();
        }

        void UpdateSideSwatches(CustomEffect custom)
        {
            while (swatchRow.Controls.Count > 0) swatchRow.Controls[0].Dispose();
            if (custom == null)
            {
                swatchRow.Visible = false;
                return;
            }
            swatchRow.Visible = true;
            var stops = custom.Stops;
            int size = Dpi.S(30);
            int gap = Dpi.S(6);
            for (int i = 0; i < stops.Length; i++)
            {
                bool linked = custom.UsesPickedColor && i == 0;
                Color c = linked ? DisplaySettings.Color : stops[i];
                var sw = new LumosButton
                {
                    Swatch = c,
                    Text = "",
                    AccessibleName = linked ? "Lighting color stop 1" : "Edit color stop " + (i + 1),
                    Bounds = new Rectangle(i * (size + gap), Dpi.S(2), size, size)
                };
                sw.Click += delegate { EditCustom(custom, false); };
                swatchRow.Controls.Add(sw);
            }
        }

        void UpdateLightingControls()
        {
            int devCount = lighting.Devices.Count;
            if (deviceCountLabel != null)
                deviceCountLabel.Text = devCount == 0 ? "No devices connected" :
                    devCount == 1 ? "1 device connected" : devCount + " devices connected";

            string id = DisplaySettings.SoftwareEffect;
            string activeId = settings.SoftwareEffect;
            foreach (var entry in effectCards)
            {
                entry.Value.Active = IsEffect(entry.Key, activeId);
                entry.Value.Selected = IsEffect(entry.Key, id);
                entry.Value.SyncMoreFill();
                entry.Value.Invalidate();
            }

            var effect = draft == null ? activeEffect : softwareEffects.Find(e => IsEffect(e.Id, id));
            var custom = effect as CustomEffect;
            showColor = custom != null ? custom.UsesPickedColor : !IsEffect(id, "rainbow-sync") && !IsEffect(id, "color-cycle") && !IsEffect(id, "gpu-temperature");
            bool hasSpeed = id.Length != 0 && !IsEffect(id, "gpu-temperature");

            UpdateSideSwatches(custom);
            colorControls.Visible = showColor;
            colorControls.Enabled = showColor;
            colorsLabel.Enabled = showColor || custom != null;
            speedControls.Enabled = hasSpeed;
            brightness.Enabled = true;

            powerButton.Text = DisplaySettings.Off ? "Off" : "On";
            powerButton.Selected = !DisplaySettings.Off;

            string name = effect == null ? "Static" : effect.Name;
            sideEffectName.Text = name;
            previewState.Text = draft == null ? "Active on your devices" : "Preview only, not applied";
            previewState.ForeColor = draft == null ? LumosTheme.Muted : LumosTheme.Accent;
            applyPreview.Enabled = draft != null;
            cancelPreview.Enabled = draft != null;
            hexApply.Text = draft == null ? "Apply" : "Set";

            // The hint describes committed output, even when a draft has different values.
            brightnessHint.Text = settings.Off ? "Lights are currently off" :
                settings.Brightness < 100 ? "Preview shows full brightness" : "";

            LayoutLightingTop(lightingTop);
            lastCardUpdateSeconds = -1;
            preview.UpdateEffect(effect, DisplaySettings.Color, DisplaySettings.Speed,
                draft == null ? lighting.EffectClock : null, draft != null);
        }

        static bool IsEffect(string id, string expected) { return string.Equals(id, expected, StringComparison.OrdinalIgnoreCase); }

        void ToggleMaximized(object sender, EventArgs e)
        {
            WindowState = WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized;
        }

        [DllImport("user32.dll")] static extern bool ReleaseCapture();
        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);

        void DragWindow(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left || WindowState == FormWindowState.Maximized) return;
            ReleaseCapture();
            SendMessage(Handle, 0xA1 /* WM_NCLBUTTONDOWN */, new IntPtr(2) /* HTCAPTION */, IntPtr.Zero);
        }

        void CaptionMenu(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Right) return;
            Point p = ((Control)sender).PointToScreen(e.Location);
            SendMessage(Handle, 0xA5 /* WM_NCRBUTTONUP */, new IntPtr(2) /* HTCAPTION */,
                new IntPtr((p.Y << 16) | (p.X & 0xffff)));
        }

        [StructLayout(LayoutKind.Sequential)]
        struct MinMaxInfo
        {
            public Point Reserved, MaxSize, MaxPosition, MinTrackSize, MaxTrackSize;
        }

        protected override void WndProc(ref Message message)
        {
            // The main window receives these broadcasts even when hidden in the tray.
            // Keep the form and tray alive until Windows confirms the session end.
            if (message.Msg == 0x11 /* WM_QUERYENDSESSION */)
            {
                if (settings.OffOnPowerDown) lighting.PowerDown("Session ending");
                message.Result = new IntPtr(1);
                return;
            }
            if (message.Msg == 0x16 /* WM_ENDSESSION */ && message.WParam == IntPtr.Zero)
            {
                if (lighting.PoweringDown)
                {
                    lighting.Resume();
                    BeginInvoke(new Action(delegate
                    {
                        if (!IsDisposed && !Disposing && !lighting.PoweringDown)
                            ShowApplyResult(lighting.Apply(settings));
                    }));
                }
                message.Result = IntPtr.Zero;
                return;
            }
            // Retain shell commands but give the custom title bar the entire window.
            if (message.Msg == 0x83 /* WM_NCCALCSIZE */)
            {
                message.Result = IntPtr.Zero;
                return;
            }
            // The window keeps WS_THICKFRAME only for resizing and the shell commands. Windows would
            // still paint its classic sizing border over the edges of our content for it, so
            // frame painting is switched off.
            if (message.Msg == 0x85 /* WM_NCPAINT */)
            {
                message.Result = IntPtr.Zero;
                return;
            }
            if (message.Msg == 0x86 /* WM_NCACTIVATE */)
            {
                message.LParam = new IntPtr(-1); // do not repaint the frame
                base.WndProc(ref message);
                return;
            }
            if (message.Msg == 0x47 /* WM_WINDOWPOSCHANGED */)
            {
                bool previous = processingPositionChange;
                processingPositionChange = true;
                try { base.WndProc(ref message); }
                finally { processingPositionChange = previous; }
                return;
            }
            base.WndProc(ref message);
            if (message.Msg == 0x24 /* WM_GETMINMAXINFO */)
            {
                // Without a native border, Windows' usual maximized overhang
                // would clip the edges. Use monitor-relative work area coordinates.
                var screen = Screen.FromHandle(message.HWnd);
                Rectangle work = screen.WorkingArea;
                var bounds = (MinMaxInfo)Marshal.PtrToStructure(message.LParam, typeof(MinMaxInfo));
                bounds.MaxPosition = new Point(work.X - screen.Bounds.X, work.Y - screen.Bounds.Y);
                bounds.MaxSize = new Point(work.Width, work.Height);
                Marshal.StructureToPtr(bounds, message.LParam, false);
                return;
            }
            if (message.Msg != 0x84 /* WM_NCHITTEST */ || message.Result.ToInt32() != 1 || WindowState != FormWindowState.Normal) return;
            long location = message.LParam.ToInt64();
            Point point = PointToClient(new Point((short)location, (short)(location >> 16)));
            int edge = Dpi.S(6);
            bool left = point.X < edge, right = point.X >= ClientSize.Width - edge;
            if (point.Y < edge) message.Result = new IntPtr(left ? 13 : right ? 14 : 12);
            else if (point.Y >= ClientSize.Height - edge) message.Result = new IntPtr(left ? 16 : right ? 17 : 15);
            else if (left || right) message.Result = new IntPtr(left ? 10 : 11);
        }
    }
}
