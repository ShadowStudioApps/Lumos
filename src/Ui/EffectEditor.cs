using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace Prism
{
    sealed class EffectEditor : Form
    {
        static readonly string[] Titles = { "Gradient wave", "Comet", "Pulse", "Sparkle", "Color fade", "Scanner",
            "Meteor rain", "Color wipe", "Collide", "Twinkle" };
        readonly Panel body = new Panel { BackColor = LumosTheme.Background };
        readonly Label zoneHint = LumosLayout.TextLabel("", LumosTheme.Muted, 9, false);
        readonly LumosPreview preview = new LumosPreview();
        readonly TextBox nameBox = new TextBox { AccessibleName = "Effect name", MaxLength = 1024,
            BorderStyle = BorderStyle.None, BackColor = LumosTheme.Field, ForeColor = LumosTheme.Text };
        readonly LumosButton[] types = new LumosButton[CustomEffect.Types.Length];
        readonly LumosButton[] swatches = new LumosButton[5];
        readonly LumosButton picked = new LumosButton { Switch = true, Text = "Use Lighting color first" };
        readonly LumosButton forward = new LumosButton { Text = "Forward" };
        readonly LumosButton backward = new LumosButton { Text = "Backward" };
        readonly LumosButton add = new LumosButton { Text = "+ Add" };
        readonly LumosButton remove = new LumosButton { Text = "Remove last" };
        readonly LumosSlider size = new LumosSlider("Wave size", 90);
        readonly LumosSlider speed = new LumosSlider("Speed", 75);
        readonly List<Color> colors;
        readonly Color demoColor;
        readonly int demoSpeed;
        readonly string path;
        readonly Label error = LumosLayout.MakeBanner();
        readonly HashSet<string> names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool automaticName;
        readonly int contentWidth;
        readonly bool compact;
        int type;
        public readonly string EffectId;

        public EffectEditor(Settings settings, CustomEffect source, bool duplicate, IEnumerable<IEffect> existing, List<IDevice> devices, Settings configuration)
        {
            bool edit = source != null && !duplicate;
            foreach (var effect in existing) names.Add(effect.Name.Trim());
            type = source == null ? 0 : Array.IndexOf(CustomEffect.Types, source.Type);
            automaticName = !edit;
            EffectId = edit ? source.Id : Guid.NewGuid().ToString();
            path = edit ? source.FilePath : null;
            demoColor = settings.Color;
            demoSpeed = settings.Speed;
            preview.Configure(devices, configuration);
            colors = new List<Color>(source == null ? new[] { Color.FromArgb(31, 218, 231),
                Color.FromArgb(101, 80, 255), Color.FromArgb(239, 83, 181) } : source.Stops);
            Text = edit ? "Edit effect" : duplicate ? "Duplicate effect" : "New effect";
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            Font = new Font("Segoe UI", 10);
            BackColor = LumosTheme.Border;
            ForeColor = LumosTheme.Text;
            Padding = new Padding(1);
            Rectangle screen = Screen.FromPoint(Cursor.Position).WorkingArea;
            ClientSize = new Size(Math.Min(Dpi.S(634), screen.Width), Math.Min(Dpi.S(699), screen.Height));
            var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = LumosTheme.Background };
            DarkChrome.Scrollbars(scroll);
            DarkChrome.Window(this);
            // Reserve a vertical scrollbar even before the form has a handle.
            contentWidth = Math.Max(354, Math.Min(566, (int)(ClientSize.Width / Dpi.Scale) - 68));
            compact = contentWidth < 562;
            int columns = compact ? (contentWidth >= 454 ? 4 : 3) : 5;
            int typeRows = (types.Length + columns - 1) / columns;
            int extra = (typeRows - 1) * 42;
            int controlsY = 402 + extra;
            int directionY = 503 + extra + (compact ? 88 : 0);
            int buttonsY = directionY + (compact ? 164 : 126);
            body.Size = new Size(Dpi.S(contentWidth + 46), Dpi.S(buttonsY + 60));
            scroll.Controls.Add(body);
            Controls.Add(scroll);
            error.Dock = DockStyle.Top;
            error.UseMnemonic = false;
            error.Visible = false;
            Controls.Add(error);

            Put(LumosLayout.TextLabel(Text, LumosTheme.Text, 18, true), 24, 16, 240, 36);
            Put(LumosLayout.TextLabel("Preview shows full brightness", LumosTheme.Muted, 9, false),
                compact ? 24 : 408, compact ? 52 : 27, 182, 22);
            Put(preview, 24, compact ? 78 : 63, contentWidth, compact ? 183 : 198);
            zoneHint.MaximumSize = new Size(Dpi.S(contentWidth), 0);
            Put(zoneHint, 24, 263, contentWidth, 36);
            LabelAt("Name", 24, 309);
            var field = new LumosCard { BackColor = LumosTheme.Field };
            Put(field, 108, 300, contentWidth - 84, 36);
            nameBox.SetBounds(Dpi.S(10), Dpi.S(8), Dpi.S(contentWidth - 104), Dpi.S(22));
            field.Controls.Add(nameBox);
            nameBox.Text = edit ? source.Name : DefaultName();
            nameBox.TextChanged += NameChangedByUser;

            // Give the first column extra space for Gradient wave.
            int cell = (contentWidth + 6 - 20) / columns;
            for (int i = 0; i < types.Length; i++)
            {
                int index = i;
                types[i] = new LumosButton { Text = Titles[i] };
                int column = i % columns;
                int left = column * cell + (column == 0 ? 0 : 20);
                int right = column == columns - 1 ? contentWidth : (column + 1) * cell + 14;
                Put(types[i], 24 + left, 348 + (i / columns) * 42, right - left, 36);
                types[i].Click += delegate
                {
                    type = index;
                    if (colors.Count == 1 && CustomEffect.Types[type] != "twinkle")
                        colors.Add(colors[0]);
                    if (automaticName)
                    {
                        nameBox.TextChanged -= NameChangedByUser;
                        nameBox.Text = DefaultName();
                        nameBox.TextChanged += NameChangedByUser;
                    }
                    UpdatePreview();
                };
            }
            LabelAt("Color stops", 24, controlsY + 7);
            Put(add, 130, controlsY, 73, 32);
            Put(remove, 210, controlsY, 112, 32);
            Put(picked, compact ? 24 : 360, controlsY + (compact ? 38 : -3), 226, 38);
            picked.Selected = source != null && source.UsesPickedColor;
            picked.Click += delegate { picked.Selected = !picked.Selected; UpdatePreview(); };
            add.Click += delegate { Pick(colors.Count); };
            remove.Click += delegate { colors.RemoveAt(colors.Count - 1); UpdatePreview(); };
            for (int i = 0; i < swatches.Length; i++)
            {
                int index = i;
                swatches[i] = new LumosButton();
                swatches[i].Click += delegate { Pick(index); };
                int perRow = compact ? 3 : 5;
                int step = (contentWidth + 8) / perRow;
                Put(swatches[i], 24 + step * (i % perRow), controlsY + (compact ? 82 : 42) + 48 * (i / perRow), step - 8, 40);
            }

            LabelAt("Direction", 24, directionY + 9);
            Put(forward, 121, directionY, 110, 36);
            Put(backward, 238, directionY, 110, 36);
            backward.Selected = source != null && source.Backward;
            forward.Click += delegate { backward.Selected = false; UpdatePreview(); };
            backward.Click += delegate { backward.Selected = true; UpdatePreview(); };
            Put(size, 24, directionY + 54, compact ? contentWidth : 262, 40);
            Put(speed, 24, directionY + (compact ? 102 : 54), contentWidth, 40);
            size.FormatValue = n => (n + 10) + "%";
            speed.FormatValue = n => ((n + 5) / 20.0).ToString("0.00") + "\u00d7";
            size.Value = source == null ? 90 : (int)Math.Round(source.Size * 100) - 10;
            speed.Value = source == null ? 15 : (int)Math.Round(source.SpeedFactor * 20) - 5;
            size.ValueChanged += delegate { UpdatePreview(); };
            speed.ValueChanged += delegate { UpdatePreview(); };

            var cancel = new LumosButton { Text = "Cancel", DialogResult = DialogResult.Cancel };
            var save = new LumosButton { Text = "Save effect", Selected = true };
            Put(cancel, contentWidth - 238, buttonsY, 110, 40);
            Put(save, contentWidth - 118, buttonsY, 142, 40);
            AcceptButton = save;
            CancelButton = cancel;
            save.Click += delegate { SaveEffect(); };
            UpdatePreview();
            ActiveControl = nameBox;
        }

        void Put(Control control, int x, int y, int width, int height)
        {
            control.SetBounds(Dpi.S(x), Dpi.S(y), Dpi.S(width), Dpi.S(height));
            body.Controls.Add(control);
        }

        void LabelAt(string text, int x, int y)
        {
            Put(LumosLayout.TextLabel(text, LumosTheme.Text, 10, true), x, y, 100, 24);
        }

        void Pick(int index)
        {
            using (var dialog = new ColorDialog { FullOpen = true, Color = index == colors.Count ? Color.White : colors[index] })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                if (index == colors.Count) colors.Add(dialog.Color);
                else colors[index] = dialog.Color;
            }
            UpdatePreview();
        }

        void NameChangedByUser(object sender, EventArgs args)
        {
            automaticName = false;
            UpdatePreview();
        }

        string DefaultName()
        {
            string prefix = Titles[type] + " ";
            int number = 1;
            while (names.Contains(prefix + number)) number++;
            return prefix + number;
        }

        string EffectName()
        {
            string value = nameBox.Text.Trim();
            // Keep pasted control characters and incomplete Unicode pairs out of saved JSON.
            var result = new System.Text.StringBuilder(40);
            for (int i = 0; i < value.Length && result.Length < 40; i++)
            {
                if (char.IsSurrogatePair(value, i))
                {
                    if (result.Length == 39) break;
                    result.Append(value[i++]);
                    result.Append(value[i]);
                }
                else if (!char.IsSurrogate(value[i]))
                    result.Append(char.IsControl(value[i]) ? ' ' : value[i]);
            }
            string name = result.ToString().Trim();
            return name.Length == 0 ? DefaultName() : name;
        }

        CustomEffect Snapshot()
        {
            return new CustomEffect(EffectId, EffectName(), CustomEffect.Types[type], colors.ToArray(),
                backward.Selected, (size.Value + 10) / 100.0, (speed.Value + 5) / 20.0, picked.Selected, path);
        }

        void UpdatePreview()
        {
            for (int i = 0; i < types.Length; i++) types[i].Selected = type == i;
            forward.Selected = !backward.Selected;
            string kind = CustomEffect.Types[type];
            bool hasSize = kind != "pulse" && kind != "sparkle" && kind != "fade";
            size.Visible = hasSize;
            bool split = hasSize && !compact;
            speed.Left = Dpi.S(split ? 321 : 24);
            speed.Width = Dpi.S(split ? contentWidth - 297 : contentWidth);
            speed.Top = size.Top + Dpi.S(compact && hasSize ? 48 : 0);
            size.Text = kind == "gradient" ? "Wave size" : kind == "wipe" ? "Edge softness" :
                kind == "collide" ? "Burst width" : kind == "twinkle" ? "Star duration" : "Tail length";
            switch (kind)
            {
                case "meteor": zoneHint.Text = "Single-zone devices follow the lead meteor."; break;
                case "wipe": zoneHint.Text = "Single-zone devices fade between wipe colors."; break;
                case "collide": zoneHint.Text = "Single-zone devices brighten as the heads meet."; break;
                case "twinkle": zoneHint.Text = "Single-zone devices show one twinkling star."; break;
                case "scanner": zoneHint.Text = "Single-zone devices such as the GPU follow the scanner head color."; break;
                default: zoneHint.Text = "Single-zone devices such as the GPU use the middle of the strip."; break;
            }
            add.Enabled = colors.Count < 5;
            remove.Enabled = colors.Count > (kind == "twinkle" ? 1 : 2);
            for (int i = 0; i < swatches.Length; i++)
            {
                var button = swatches[i];
                button.Visible = i < colors.Count;
                if (i >= colors.Count) continue;
                bool linked = picked.Selected && i == 0;
                button.Enabled = !linked;
                button.Swatch = linked ? demoColor : colors[i];
                button.Text = linked ? "Lighting" : CustomFiles.Hex(colors[i]);
                button.Invalidate();
            }
            var effect = Snapshot();
            preview.UpdateEffect(effect, demoColor, demoSpeed, null);
        }

        void SaveEffect()
        {
            var effect = Snapshot();
            try { CustomFiles.Save(effect); }
            catch (Exception ex)
            {
                Log.Problem("Save custom effect", ex.Message);
                LumosLayout.SetBanner(error, "Could not save the effect. " + ex.Message);
                return;
            }
            DialogResult = DialogResult.OK;
        }
    }
}
