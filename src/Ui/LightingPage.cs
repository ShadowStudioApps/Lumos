using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Prism
{
    sealed partial class MainForm
    {
        readonly LumosButton powerButton = new LumosButton { AccessibleName = "Lighting power", AccessibleRole = AccessibleRole.CheckButton, Switch = true };
        readonly Label settingsStatus = LumosLayout.MakeBanner();
        readonly Dictionary<string, LumosButton> effectCards = new Dictionary<string, LumosButton>(StringComparer.OrdinalIgnoreCase);
        readonly List<LumosButton> pageButtons = new List<LumosButton>();
        readonly List<Control> pages = new List<Control>();
        readonly StudioBranding studio = new StudioBranding();
        Panel titleBar;
        Panel pageHost;
        TableLayoutPanel adjustments;
        TableLayoutPanel effectGrid, libraryGrid;
        Panel effectList;
        Control colorControls;
        Control sliderControls;
        Control speedControls;
        LumosPreview preview;
        int pageIndex = -1;
        bool showColor;
        bool compactAdjustments;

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
            Font = new Font("Segoe UI", 10f);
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
            MinimumSize = new Size(Math.Min(Dpi.S(680), screen.Width), Math.Min(Dpi.S(420), screen.Height));
            Size = new Size(Math.Min(Dpi.S(936), screen.Width), Math.Min(Dpi.S(858), screen.Height));

            titleBar = new Panel { Dock = DockStyle.Top, Height = Dpi.S(45), BackColor = LumosTheme.Sidebar };
            var brandSize = new Size(Dpi.S(20), Dpi.S(20));
            Bitmap brandImage;
            using (var brandResource = LumosIcons.Load(brandSize)) brandImage = brandResource.ToBitmap();
            var brandIcon = new PictureBox { Image = brandImage, SizeMode = PictureBoxSizeMode.Zoom, Location = new Point(Dpi.S(20), Dpi.S(12)), Size = brandSize };
            brandIcon.Disposed += delegate { brandImage.Dispose(); };
            var brand = LumosLayout.TextLabel("Lumos", LumosTheme.Text, 11, true);
            brand.Location = new Point(Dpi.S(48), Dpi.S(11));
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

            var sidebar = new Panel { Dock = DockStyle.Left, Width = Dpi.S(160), BackColor = LumosTheme.Sidebar, Padding = new Padding(Dpi.S(12), Dpi.S(22), Dpi.S(12), Dpi.S(12)) };
            var navigation = LumosLayout.Column();
            sidebar.Controls.Add(navigation);
            var studioLink = new StudioLink(studio.Sidebar);
            studioLink.Click += delegate
            {
                ShowPage(2);
                settingsPage.AutoScrollPosition = new Point(0, aboutCard.Bottom + Dpi.S(18));
            };
            sidebar.Controls.Add(studioLink);
            pageHost = new Panel { Dock = DockStyle.Fill };
            var content = new Panel { Dock = DockStyle.Fill, Padding = new Padding(0, Dpi.S(1), 0, 0), BackColor = LumosTheme.Border };
            content.Controls.Add(pageHost);
            content.Controls.Add(sidebar);
            Controls.Add(content);
            Controls.Add(titleBar);

            AddPage(navigation, "Lighting", "\uE706", BuildLightingPage());
            AddPage(navigation, "Devices", "\uE772", devices);
            AddPage(navigation, "Settings", "\uE713", BuildSettingsPage());
            VisibleChanged += delegate { UpdatePlayback(); };
            ShowPage(0);
        }

        LumosButton AddCaptionButton(string glyph, string name, EventHandler click)
        {
            var button = new LumosButton { Text = glyph, AccessibleName = name, Dock = DockStyle.Right, Width = Dpi.S(44), Caption = true };
            button.Click += click;
            titleBar.Controls.Add(button);
            button.BringToFront();
            return button;
        }

        void AddPage(TableLayoutPanel navigation, string name, string glyph, Control page)
        {
            int index = pages.Count;
            var button = new LumosButton { Text = name, Glyph = glyph, Navigation = true, Height = Dpi.S(42), Margin = new Padding(0, 0, 0, Dpi.S(6)) };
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
            var page = new Panel { AutoScroll = true, BackColor = LumosTheme.Background };
            DarkChrome.Scrollbars(page);
            var rows = LumosLayout.Column();
            rows.Padding = new Padding(Dpi.S(30), Dpi.S(22), Dpi.S(30), 0);

            var title = new Panel { Height = Dpi.S(45), Margin = new Padding(0, 0, 0, Dpi.S(14)) };
            var heading = LumosLayout.TextLabel("Lighting", LumosTheme.Text, 25, true);
            heading.Dock = DockStyle.Left;
            powerButton.Dock = DockStyle.Right;
            powerButton.Width = Dpi.S(104);
            title.Controls.Add(heading);
            title.Controls.Add(powerButton);
            LumosLayout.AddBlock(rows, title);
            LumosLayout.AddBlock(rows, status);
            status.Hide();

            preview = new LumosPreview { Height = Dpi.S(208), Margin = Padding.Empty };
            LumosLayout.AddBlock(rows, preview);
            LumosLayout.AddBlock(rows, PreviewActions());
            // Keep the demo and Apply/Cancel visible while browsing lower rows.
            var header = rows;
            effectList = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
            DarkChrome.Scrollbars(effectList);
            rows = LumosLayout.Column();
            rows.Padding = new Padding(Dpi.S(30), 0, Dpi.S(30), Dpi.S(18));
            var effectHeading = new Panel { Height = Dpi.S(35), Margin = new Padding(0, 0, 0, Dpi.S(8)) };
            var import = SettingsButton("Import effect...", "\uE8B5");
            import.Width = Dpi.S(174);
            import.Dock = DockStyle.Right;
            import.Click += delegate { ChooseImport(); };
            var effectsTitle = LumosLayout.SectionHeading("Effects");
            effectsTitle.Top = Dpi.S(5);
            effectHeading.Controls.Add(effectsTitle);
            effectHeading.Controls.Add(import);
            LumosLayout.AddBlock(rows, effectHeading);
            LumosLayout.AddBlock(rows, transferError);
            transferError.UseMnemonic = false;
            transferError.Hide();

            effectGrid = AddGrid(rows);
            LumosLayout.AddBlock(rows, LumosLayout.SectionHeading("Library"));
            libraryGrid = AddGrid(rows);
            BuildEffectCards();

            LumosLayout.AddBlock(rows, LumosLayout.SectionHeading("Adjustments"));
            var panel = new LumosCard { Padding = new Padding(Dpi.S(16), Dpi.S(13), Dpi.S(16), Dpi.S(13)), AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(0, 0, 0, Dpi.S(11)) };
            adjustments = new TableLayoutPanel { Dock = DockStyle.Top, BackColor = LumosTheme.Surface, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 2, RowCount = 2, Margin = Padding.Empty };
            adjustments.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 49));
            adjustments.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 51));
            colorControls = BuildColorControls();
            adjustments.Controls.Add(colorControls, 0, 0);
            var sliders = LumosLayout.Column();
            sliderControls = sliders;
            brightness.Height = Dpi.S(38);
            brightness.Margin = Padding.Empty;
            LumosLayout.AddBlock(sliders, brightness);
            speed.Height = Dpi.S(38);
            speed.Margin = new Padding(0, Dpi.S(5), 0, 0);
            speedControls = speed;
            LumosLayout.AddBlock(sliders, speed);
            adjustments.Controls.Add(sliders, 1, 0);
            adjustments.SizeChanged += delegate { ArrangeAdjustments(); };
            panel.Controls.Add(adjustments);
            LumosLayout.AddBlock(rows, panel);

            LumosLayout.AddScrollableRows(effectList, rows);
            page.Controls.Add(effectList);
            page.Controls.Add(header);
            // On short screens let the entire page scroll instead of leaving
            // just a sliver of the list below the pinned demo.
            Action fitList = delegate
            {
                bool pin = page.ClientSize.Height >= header.Height + Dpi.S(190);
                if (pin && effectList.Dock != DockStyle.Fill)
                {
                    page.AutoScrollPosition = Point.Empty;
                    effectList.Dock = DockStyle.Fill;
                    effectList.AutoScroll = true;
                }
                else if (!pin)
                {
                    effectList.AutoScroll = false;
                    effectList.Dock = DockStyle.Top;
                    effectList.Height = rows.Height;
                }
            };
            page.SizeChanged += delegate { fitList(); };
            header.SizeChanged += delegate { fitList(); };
            rows.SizeChanged += delegate { fitList(); };
            fitList();
            return page;
        }

        Control BuildColorControls()
        {
            var controls = LumosLayout.Column();
            controls.Margin = new Padding(0, 0, Dpi.S(16), 0);
            var label = LumosLayout.TextLabel("Color", LumosTheme.Text, 10, true);
            label.Margin = new Padding(0, 0, 0, Dpi.S(6));
            LumosLayout.AddBlock(controls, label);

            var line = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 3, Margin = Padding.Empty };
            line.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Dpi.S(94)));
            line.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            line.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Dpi.S(60)));
            colorButton.Height = hexApply.Height = Dpi.S(35);
            colorButton.Dock = hexApply.Dock = DockStyle.Fill;
            colorButton.Margin = hexApply.Margin = Padding.Empty;
            var field = new LumosCard { BackColor = LumosTheme.Field, Height = Dpi.S(35), Dock = DockStyle.Fill, Margin = new Padding(Dpi.S(6), 0, Dpi.S(6), 0) };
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
            LumosLayout.AddBlock(controls, line);
            return controls;
        }

        static TableLayoutPanel AddGrid(TableLayoutPanel rows)
        {
            var grid = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 3, Margin = new Padding(0, 0, 0, Dpi.S(14)) };
            for (int i = 0; i < grid.ColumnCount; i++) grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / grid.ColumnCount));
            grid.SizeChanged += delegate { ArrangeEffectGrid(grid); };
            LumosLayout.AddBlock(rows, grid);
            return grid;
        }

        void BuildEffectCards()
        {
            var grids = new[] { effectGrid, libraryGrid };
            foreach (var grid in grids)
            {
                grid.SuspendLayout();
                while (grid.Controls.Count > 0) grid.Controls[0].Dispose();
            }
            effectCards.Clear();
            AddEffect(effectGrid, "", "Static", "\uE915");
            foreach (var effect in softwareEffects)
            {
                if (string.IsNullOrEmpty(effect.Id)) continue;
                var custom = effect as CustomEffect;
                if (custom == null) AddEffect(effectGrid, effect.Id, effect.Name, EffectGlyph(effect));
                else if (custom.IsLibrary) AddEffect(libraryGrid, effect.Id, effect.Name, EffectGlyph(effect), custom);
            }
            foreach (var effect in softwareEffects)
            {
                var custom = effect as CustomEffect;
                if (custom != null && !custom.IsLibrary)
                    AddEffect(libraryGrid, effect.Id, effect.Name, EffectGlyph(effect), custom);
            }
            int index = libraryGrid.Controls.Count;
            var create = new LumosButton { Text = "New effect", Glyph = "\uE710", Height = Dpi.S(54), Dock = DockStyle.Fill,
                Margin = EffectCardMargin(index, libraryGrid.ColumnCount) };
            create.Click += delegate { EditCustom(null, false); };
            libraryGrid.Controls.Add(create, index % libraryGrid.ColumnCount, index / libraryGrid.ColumnCount);
            foreach (var grid in grids) grid.ResumeLayout();
            Guid missing;
            if (!effectCards.ContainsKey(settings.SoftwareEffect) && Guid.TryParse(settings.SoftwareEffect, out missing))
            {
                settings.SoftwareEffect = "";
                settings.Effect = Effect.Static;
            }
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
            var viewport = effectList.AutoScroll ? effectList : (ScrollableControl)effectList.Parent;
            viewport.ScrollControlIntoView(child);
        }

        void DuplicateLibrary(CustomEffect source)
        {
            Transfer("duplicate", delegate
            {
                var copy = new CustomEffect(Guid.NewGuid().ToString(), CopyName(source.Name), source.Type,
                    source.Stops, source.Backward, source.Size, source.SpeedFactor, source.UsesPickedColor, null);
                CustomFiles.Save(copy);
                RefreshCustom(copy.Id);
                RevealEffectControl(effectCards[copy.Id]);
            });
        }

        void AttachMenu(LumosButton card, CustomEffect effect)
        {
            if (effect.IsLibrary) card.Palette = effect.Stops;
            else card.Swatch = effect.Stops[0];
            card.Edited = effect.IsLibrary && effect.IsEdited;
            var more = new LumosButton { Text = "\uE712", Caption = true, AccessibleName = "Options for " + effect.Name,
                Size = new Size(Dpi.S(32), Dpi.S(32)) };
            Action align = delegate {
                more.Location = new Point(card.Width - Dpi.S(37), (card.Height - more.Height) / 2);
                more.BackColor = card.Selected ? LumosTheme.Selection : LumosTheme.Surface;
            };
            card.Controls.Add(more);
            card.Resize += delegate { align(); };
            card.Invalidated += delegate { align(); };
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
                    try { System.IO.File.Delete(effect.FilePath); }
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

        void AddEffect(TableLayoutPanel grid, string id, string name, string glyph, CustomEffect custom = null)
        {
            int index = grid.Controls.Count;
            var card = new LumosButton { Text = name, Glyph = glyph, RainbowGlyph = IsEffect(id, "rainbow-sync"), Height = Dpi.S(54), Dock = DockStyle.Fill, Margin = EffectCardMargin(index, grid.ColumnCount), AccessibleRole = AccessibleRole.RadioButton };
            card.Click += delegate { SelectPreview(id); };
            if (custom != null) AttachMenu(card, custom);
            effectCards.Add(id, card);
            grid.Controls.Add(card, index % grid.ColumnCount, index / grid.ColumnCount);
        }

        static Padding EffectCardMargin(int index, int columns)
        {
            return new Padding(0, 0, (index % columns == columns - 1) ? 0 : Dpi.S(8), Dpi.S(8));
        }

        static void ArrangeEffectGrid(TableLayoutPanel grid)
        {
            int columns = grid.Width < Dpi.S(510) ? 2 : 3;
            if (grid.ColumnCount == columns) return;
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

        void ArrangeAdjustments()
        {
            bool compact = adjustments.Width < Dpi.S(500);
            bool fullWidth = !showColor || compact;
            float leftWidth = compact && showColor ? 100 : fullWidth ? 0 : 49;
            if (adjustments.ColumnStyles[0].Width == leftWidth && compactAdjustments == compact) return;
            compactAdjustments = compact;
            adjustments.SuspendLayout();
            adjustments.ColumnStyles[0].Width = leftWidth;
            adjustments.ColumnStyles[1].Width = 100 - leftWidth;
            adjustments.SetCellPosition(sliderControls, compact && showColor
                ? new TableLayoutPanelCellPosition(0, 1) : new TableLayoutPanelCellPosition(1, 0));
            colorControls.Margin = compact ? new Padding(0, 0, 0, Dpi.S(12)) : new Padding(0, 0, Dpi.S(16), 0);
            adjustments.ResumeLayout();
        }

        void UpdateLightingControls()
        {
            string id = effectCards.ContainsKey(DisplaySettings.SoftwareEffect) ? DisplaySettings.SoftwareEffect : "";
            string active = effectCards.ContainsKey(settings.SoftwareEffect) ? settings.SoftwareEffect : "";
            foreach (var entry in effectCards)
            {
                entry.Value.Active = IsEffect(entry.Key, active);
                entry.Value.Selected = IsEffect(entry.Key, id);
            }
            var effect = draft == null ? activeEffect : softwareEffects.Find(e => IsEffect(e.Id, id));
            var custom = effect as CustomEffect;
            showColor = custom != null ? custom.UsesPickedColor : !IsEffect(id, "rainbow-sync") && !IsEffect(id, "color-cycle") && !IsEffect(id, "gpu-temperature");
            bool hasSpeed = id.Length != 0 && !IsEffect(id, "gpu-temperature");
            colorControls.Visible = showColor;
            ArrangeAdjustments();
            speedControls.Visible = hasSpeed;
            powerButton.Text = DisplaySettings.Off ? "Off" : "On";
            powerButton.Selected = !DisplaySettings.Off;
            string name = effect == null ? "Static" : effect.Name;
            previewState.Text = draft == null ? "Active: " + name : "Previewing: " + name + " - not applied";
            previewState.ForeColor = draft == null ? LumosTheme.Muted : LumosTheme.Accent;
            applyPreview.Visible = cancelPreview.Visible = draft != null;
            hexApply.Text = draft == null ? "Apply" : "Set";
            // The hint describes committed output, even when a draft has different values.
            brightnessHint.Text = "Preview shows full brightness" + (settings.Off ? "  \u00b7  Lights are off" :
                settings.Brightness < 100 ? "  \u00b7  Lights are at " + settings.Brightness + "%" : "");
            preview.UpdateEffect(effect, DisplaySettings.Color, DisplaySettings.Speed, draft == null ? lighting.EffectClock : null);
        }

        static bool IsEffect(string id, string expected) { return string.Equals(id, expected, StringComparison.OrdinalIgnoreCase); }

        static string EffectGlyph(IEffect effect)
        {
            if (effect is BreathingEffect) return "\uE9D9";
            if (effect is FlashEffect) return "\uE945";
            if (effect is ColorCycleEffect) return "\uE895";
            if (effect is RainbowSyncEffect) return "";
            if (effect is GpuTemperatureEffect) return "\uE9CA";
            return "\uE7C1";
        }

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
