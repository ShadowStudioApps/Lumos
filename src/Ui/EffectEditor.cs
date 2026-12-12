using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace Prism
{
    sealed class EffectEditor : Form
    {
        static readonly string[] Titles = { "Gradient wave", "Comet", "Pulse", "Sparkle", "Color fade", "Scanner" };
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
            body.Size = new Size(Dpi.S(612), Dpi.S(689));
            scroll.Controls.Add(body);
            Controls.Add(scroll);
            error.Dock = DockStyle.Top;
            error.UseMnemonic = false;
            error.Visible = false;
            Controls.Add(error);

            Put(LumosLayout.TextLabel(Text, LumosTheme.Text, 18, true), 24, 16, 240, 36);
            Put(LumosLayout.TextLabel("Preview shows full brightness", LumosTheme.Muted, 9, false), 408, 27, 182, 22);
            Put(preview, 24, 63, 566, 198);
            Put(zoneHint, 25, 268, 566, 22);
            LabelAt("Name", 24, 309);
            var field = new LumosCard { BackColor = LumosTheme.Field };
            Put(field, 108, 300, 482, 36);
            nameBox.SetBounds(Dpi.S(10), Dpi.S(8), Dpi.S(462), Dpi.S(22));
            field.Controls.Add(nameBox);
            nameBox.Text = edit ? source.Name : DefaultName();
            nameBox.TextChanged += NameChangedByUser;

            int left = 24;
            int[] widths = { 130, 74, 68, 81, 96, 87 };
            for (int i = 0; i < types.Length; i++)
            {
                int index = i;
                types[i] = new LumosButton { Text = Titles[i] };
                Put(types[i], left, 348, widths[i], 36);
                types[i].Click += delegate
                {
                    type = index;
                    if (automaticName)
                    {
                        nameBox.TextChanged -= NameChangedByUser;
                        nameBox.Text = DefaultName();
                        nameBox.TextChanged += NameChangedByUser;
                    }
                    UpdatePreview();
                };
                left += widths[i] + 6;
            }
            LabelAt("Color stops", 24, 409);
            Put(add, 130, 402, 73, 32);
            Put(remove, 210, 402, 112, 32);
            Put(picked, 362, 399, 228, 38);
            picked.Selected = source != null && source.UsesPickedColor;
            picked.Click += delegate { picked.Selected = !picked.Selected; UpdatePreview(); };
            add.Click += delegate { Pick(colors.Count); };
            remove.Click += delegate { colors.RemoveAt(colors.Count - 1); UpdatePreview(); };
            for (int i = 0; i < swatches.Length; i++)
            {
                int index = i;
                swatches[i] = new LumosButton();
                swatches[i].Click += delegate { Pick(index); };
                Put(swatches[i], 24 + 115 * i, 444, 106, 40);
            }

            LabelAt("Direction", 24, 512);
            Put(forward, 121, 503, 110, 36);
            Put(backward, 238, 503, 110, 36);
            backward.Selected = source != null && source.Backward;
            forward.Click += delegate { backward.Selected = false; UpdatePreview(); };
            backward.Click += delegate { backward.Selected = true; UpdatePreview(); };
            Put(size, 24, 557, 262, 40);
            Put(speed, 321, 557, 269, 40);
            size.FormatValue = n => (n + 10) + "%";
            speed.FormatValue = n => ((n + 5) / 20.0).ToString("0.00") + "\u00d7";
            size.Value = source == null ? 90 : (int)Math.Round(source.Size * 100) - 10;
            speed.Value = source == null ? 15 : (int)Math.Round(source.SpeedFactor * 20) - 5;
            size.ValueChanged += delegate { UpdatePreview(); };
            speed.ValueChanged += delegate { UpdatePreview(); };

            var cancel = new LumosButton { Text = "Cancel", DialogResult = DialogResult.Cancel };
            var save = new LumosButton { Text = "Save effect", Selected = true };
            Put(cancel, 328, 629, 110, 40);
            Put(save, 448, 629, 142, 40);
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
            bool hasSize = kind == "gradient" || kind == "comet" || kind == "scanner";
            size.Visible = hasSize;
            speed.Left = Dpi.S(hasSize ? 321 : 24);
            speed.Width = Dpi.S(hasSize ? 269 : 566);
            size.Text = kind == "gradient" ? "Wave size" : "Tail length";
            zoneHint.Text = kind == "scanner"
                ? "Single-zone devices such as the GPU follow the scanner head color."
                : "Single-zone devices such as the GPU use the middle of the strip.";
            add.Enabled = colors.Count < 5;
            remove.Enabled = colors.Count > 2;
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
