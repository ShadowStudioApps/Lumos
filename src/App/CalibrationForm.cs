using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace Prism
{
    // Color calibration wizard. For each connected part it lights only that part with our
    // red channel, then our green channel, and the user clicks the color they see.
    // Two answers give the part's channel order; it is saved and used for every later color.
    sealed class CalibrationForm : Form
    {
        readonly LightingService lighting;
        readonly Settings settings;
        readonly List<IDevice> parts;
        readonly Label prompt = new Label { AutoSize = false, Dock = DockStyle.Top, TextAlign = ContentAlignment.MiddleLeft };
        readonly Label progress = new Label { AutoSize = true, ForeColor = Color.Gray };
        readonly FlowLayoutPanel answers = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Top };
        readonly Dictionary<IDevice, string> found = new Dictionary<IDevice, string>();
        readonly List<string> skipped = new List<string>();

        int partIndex;
        int step;          // 0: showing our red channel, 1: showing our green channel
        char firstAnswer;

        static string PartName(IDevice d)
        {
            switch (d.Entry.Category)
            {
                case "motherboard": return d.Name + " (fans, strips and motherboard LEDs)";
                default: return d.Name;
            }
        }

        public CalibrationForm(LightingService lighting, Settings settings)
        {
            this.lighting = lighting;
            this.settings = settings;
            parts = lighting.Devices;

            Text = "Lumos - color calibration";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            Padding = new Padding(Dpi.S(16));
            ClientSize = new Size(Dpi.S(560), Dpi.S(230));
            prompt.Height = Dpi.S(90);
            prompt.Font = new Font(Font.FontFamily, Font.Size * 1.2f);

            AddAnswer("Red", 'R', Color.Firebrick);
            AddAnswer("Green", 'G', Color.SeaGreen);
            AddAnswer("Blue", 'B', Color.RoyalBlue);
            AddAnswer("Didn't change", 'X', Color.Gray);

            var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true };
            bottom.Controls.Add(progress);
            Controls.Add(bottom);
            Controls.Add(answers);
            Controls.Add(prompt);

            Shown += delegate { Next(); };
            FormClosed += delegate { lighting.Apply(settings); };
        }

        void AddAnswer(string text, char value, Color color)
        {
            var b = new Button
            {
                Text = text, Width = Dpi.S(120), Height = Dpi.S(44), FlatStyle = FlatStyle.Flat,
                BackColor = color, ForeColor = Color.White, Tag = value,
            };
            b.Click += delegate { Answer((char)b.Tag); };
            answers.Controls.Add(b);
        }

        void Next()
        {
            if (partIndex >= parts.Count) { Finish(); return; }
            IDevice p = parts[partIndex];
            progress.Text = string.Format("Part {0} of {1}", partIndex + 1, parts.Count);
            prompt.Text = string.Format("Look at the {0} only (everything else is off).\n\nWhat color is it showing now?", PartName(p));
            answers.Enabled = false;
            Cursor = Cursors.WaitCursor;
            try
            {
                if (step == 0) lighting.ShowRaw(p, 255, 0, 0);
                else lighting.ShowRaw(p, 0, 255, 0);
            }
            finally
            {
                Cursor = Cursors.Default;
                answers.Enabled = true;
            }
        }

        void Answer(char seen)
        {
            IDevice p = parts[partIndex];
            if (seen == 'X' || (step == 1 && seen == firstAnswer))
            {
                skipped.Add(PartName(p));
                partIndex++; step = 0;
                Next();
                return;
            }
            if (step == 0)
            {
                firstAnswer = seen;
                step = 1;
                Next();
                return;
            }
            char third = "RGB".Replace(firstAnswer.ToString(), "").Replace(seen.ToString(), "")[0];
            found[p] = new string(new[] { firstAnswer, seen, third });
            partIndex++; step = 0;
            Next();
        }

        void Finish()
        {
            foreach (var kv in found) settings.Orders[kv.Key.Key] = kv.Value;
            try { settings.Save(); } catch { }

            var lines = new List<string>();
            foreach (var kv in found)
                lines.Add(PartName(kv.Key) + ": " + (kv.Value == "RGB" ? "colors were already correct" : "corrected (" + kv.Value + ")"));
            if (skipped.Count > 0)
                lines.Add("Not calibrated (the light did not follow Lumos, another program may control it): " + string.Join(", ", skipped));
            if (lines.Count == 0) lines.Add("Nothing to calibrate.");
            MessageBox.Show(this, string.Join("\n", lines), "Calibration finished", MessageBoxButtons.OK, MessageBoxIcon.Information);
            Close();
        }
    }
}
