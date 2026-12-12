using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Prism
{
    // Geometry and case artwork are rebuilt only when the layout or topology changes.
    sealed class LumosPreview : Control
    {
        sealed class Zone
        {
            public int Device, Count, Header;
            public string Kind;
        }

        struct Pixel
        {
            public int Device, Index;
            public RectangleF Bounds;
            public bool Round;
        }

        readonly List<Zone> zones = new List<Zone>();
        readonly List<Pixel> pixels = new List<Pixel>();
        readonly SolidBrush light = new SolidBrush(Color.White);
        readonly Font caption = new Font("Segoe UI", 8.5f, FontStyle.Bold);
        readonly Font small = new Font("Segoe UI", 8f);
        // 31 ms avoids rounding up to three 15.6 ms Windows timer ticks.
        readonly Timer timer = new Timer { Interval = 31 };
        readonly Stopwatch localClock = Stopwatch.StartNew();
        readonly EffectFrame frame = new EffectFrame { GpuTemperature = float.NaN };
        readonly EffectInputSampler gpu = new EffectInputSampler(EffectInputs.GpuTemperature);
        Stopwatch clock;
        Bitmap background;
        IEffect effect;
        Color[] mains = new Color[0];
        int longest;
        bool paused, failed;

        public LumosPreview()
        {
            AccessibleName = "PC lighting preview";
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            timer.Tick += delegate { if (Visible && !paused) Invalidate(); };
        }

        public void Configure(List<IDevice> devices, Settings configuration)
        {
            zones.Clear();
            longest = 1;
            bool sample = devices.Count == 0;
            mains = new Color[sample ? 3 : devices.Count];
            if (sample)
            {
                for (int h = 0; h < 4; h++) Add(0, "fan", 32, h);
                Add(1, "gpu", 0, 0);
                for (int i = 0; i < 2; i++) Add(2, "ram", 12, i);
            }
            for (int i = 0; i < devices.Count; i++)
            {
                var device = devices[i];
                string kind = device.Entry.Category;
                int[] counts = configuration.StripCounts(device);
                for (int h = 0; h < counts.Length; h++)
                    if (counts[h] > 0) Add(i, kind == "ram" ? "ram" : "fan", counts[h], h);
                if (kind != "ram") Add(i, kind == "motherboard" ? "board" : kind, 0, 0);
            }
            ResetArtwork();
        }

        void Add(int device, string kind, int count, int header)
        {
            zones.Add(new Zone { Device = device, Kind = kind, Count = count, Header = header });
            longest = Math.Max(longest, count);
        }

        public void UpdateEffect(IEffect next, Color baseColor, int speed, Stopwatch activeClock)
        {
            if (effect != next)
            {
                if (effect == null || next == null || effect.Id != next.Id) localClock.Restart();
                failed = false;
                effect = next;
            }
            // At startup with the lights off the engine clock has never started.
            clock = activeClock != null && activeClock.IsRunning ? activeClock : localClock;
            frame.Speed = speed;
            frame.BaseColor = baseColor;
            UpdateTimer();
            Invalidate();
        }

        public void SetPaused(bool value)
        {
            paused = value;
            UpdateTimer();
            if (!paused) Invalidate();
        }

        void UpdateTimer()
        {
            timer.Enabled = Visible && Enabled && !paused && !failed && effect != null;
        }

        protected override void OnVisibleChanged(EventArgs e) { base.OnVisibleChanged(e); UpdateTimer(); }
        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); UpdateTimer(); }
        protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); ResetArtwork(); }

        void ResetArtwork()
        {
            if (background != null) background.Dispose();
            background = null;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (Width < Dpi.S(160) || Height < Dpi.S(120) || clock == null) return;
            if (background == null) BuildArtwork();
            Graphics g = e.Graphics;
            g.CompositingMode = CompositingMode.SourceCopy;
            g.DrawImageUnscaled(background, 0, 0);
            g.CompositingMode = CompositingMode.SourceOver;
            if (failed || paused || !Visible) return;
            try
            {
                frame.Seconds = clock.Elapsed.TotalSeconds;
                if (effect != null && (effect.Inputs & EffectInputs.GpuTemperature) != 0) gpu.Fill(frame);
                var strip = effect as ILedEffect;
                for (int i = 0; i < mains.Length; i++)
                    mains[i] = effect == null ? frame.BaseColor : effect.ColorFor(frame, i, mains.Length);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                foreach (var pixel in pixels)
                {
                    Color c = strip != null && pixel.Index >= 0
                        ? strip.ColorAt(frame, pixel.Device, mains.Length, pixel.Index / (double)longest)
                        : mains[pixel.Device];
                    DrawLight(g, pixel, c);
                }
            }
            catch (Exception ex)
            {
                failed = true;
                UpdateTimer();
                Log.Problem("Effect preview", ex.Message);
            }
        }

        void DrawLight(Graphics g, Pixel pixel, Color color)
        {
            if ((color.ToArgb() & 0xffffff) == 0) return;
            RectangleF r = pixel.Bounds;
            // Reuse the same brush for two translucent halos and the unscaled LED core.
            float halo = Math.Min(Dpi.S(6), Math.Min(r.Width, r.Height));
            for (int i = 2; i >= 0; i--)
            {
                light.Color = i == 0 ? color : Color.FromArgb(i == 1 ? 53 : 18, color);
                RectangleF face = RectangleF.Inflate(r, halo * i * .65f, halo * i * .65f);
                if (pixel.Round) g.FillEllipse(light, face);
                else g.FillRectangle(light, face);
            }
        }

        void BuildArtwork()
        {
            pixels.Clear();
            background = new Bitmap(Width, Height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            using (var g = Graphics.FromImage(background))
            {
                g.Clear(LumosTheme.Background);
                LumosTheme.Rounded(g, ClientRectangle, Dpi.S(13), LumosTheme.Surface, LumosTheme.Border);
                var chassis = Rectangle.Inflate(ClientRectangle, -Dpi.S(11), -Dpi.S(11));
                LumosTheme.Rounded(g, chassis, Dpi.S(9), Color.FromArgb(12, 14, 21), LumosTheme.Border);
                int fans = zones.FindAll(z => z.Kind == "fan").Count;
                int sticks = zones.FindAll(z => z.Kind == "ram").Count;
                int bars = zones.Count - fans - sticks;
                int pad = Dpi.S(23);
                int ramWidth = sticks == 0 ? 0 : Math.Min(Width / 3, Dpi.S(42 + 22 * sticks));
                int width = Width - pad * 2 - ramWidth;
                int barHeight = bars == 0 ? 0 : Dpi.S(49);
                int topHeight = Height - pad * 2 - barHeight;
                int fan = 0, stick = 0, bar = 0;
                foreach (var z in zones)
                {
                    if (z.Kind == "fan")
                    {
                        int cell = width / fans;
                        int diameter = Math.Min(topHeight - Dpi.S(26), cell - Dpi.S(12));
                        int cx = pad + cell * fan++ + cell / 2;
                        int cy = pad + (topHeight - Dpi.S(20)) / 2;
                        DrawFan(g, z, cx, cy, diameter);
                        Label(g, "D_LED" + (z.Header + 1) + "  ·  " + z.Count,
                            new Rectangle(cx - cell / 2, cy + diameter / 2 + Dpi.S(4), cell, Dpi.S(19)), small);
                    }
                    else if (z.Kind == "ram")
                    {
                        int cell = (ramWidth - Dpi.S(20)) / sticks;
                        int x = Width - pad - ramWidth + Dpi.S(16) + cell * stick++ + cell / 2;
                        int w = Math.Min(Dpi.S(17), cell - Dpi.S(4));
                        int height = Height - pad * 2 - Dpi.S(24);
                        LumosTheme.Rounded(g, new Rectangle(x - w / 2, pad, w, height), Dpi.S(4), LumosTheme.Surface, LumosTheme.Border);
                        float pitch = (height - Dpi.S(8)) / (float)z.Count;
                        // Match SetLeds: physical slot zero sits at the bottom.
                        for (int slot = 0; slot < z.Count; slot++)
                        {
                            int index = z.Count - 1 - slot;
                            float y = pad + height - Dpi.S(4) - (slot + 1) * pitch;
                            pixels.Add(new Pixel { Device = z.Device, Index = index,
                                Bounds = new RectangleF(x - w * .31f, y, w * .62f, pitch * .82f) });
                        }
                    }
                    else
                    {
                        int cell = width / bars;
                        int y = fans == 0 ? Height / 2 - Dpi.S(19) : Height - pad - Dpi.S(38);
                        DrawZone(g, z, new Rectangle(pad + cell * bar++ + Dpi.S(4), y, cell - Dpi.S(8), Dpi.S(38)));
                    }
                }
                if (sticks > 0)
                    Label(g, "RAM", new Rectangle(Width - pad - ramWidth, Height - pad - Dpi.S(19), ramWidth + Dpi.S(10), Dpi.S(19)), caption);
            }
        }

        void DrawFan(Graphics g, Zone zone, int x, int y, int diameter)
        {
            float radius = diameter * .5f;
            if (radius <= 0) return;
            light.Color = Color.FromArgb(25, 28, 40);
            g.FillEllipse(light, x - radius, y - radius, diameter, diameter);
            var state = g.Save();
            g.TranslateTransform(x, y);
            using (var blade = new GraphicsPath())
            {
                blade.AddBezier(0, 0, radius * .15f, -radius * .5f, radius * .65f, -radius * .45f, radius * .77f, -radius * .12f);
                blade.AddBezier(radius * .77f, -radius * .12f, radius * .5f, -radius * .2f, radius * .3f, radius * .15f, 0, 0);
                light.Color = Color.FromArgb(48, 52, 70);
                for (int i = 0; i < 9; i++) { g.FillPath(light, blade); g.RotateTransform(40); }
            }
            g.Restore(state);
            light.Color = LumosTheme.Background;
            g.FillEllipse(light, x - radius * .23f, y - radius * .23f, radius * .46f, radius * .46f);
            light.Color = LumosTheme.Border;
            g.FillEllipse(light, x - radius * .14f, y - radius * .14f, radius * .28f, radius * .28f);
            radius *= .91f;
            // Keep the configured count in the coordinate math even when several
            // LEDs share a screen pixel on a long header.
            int cells = Math.Min(zone.Count, Math.Max(1, (int)(2 * Math.PI * radius / Dpi.S(3))));
            float size = Math.Min(radius * .17f, (float)(Math.PI * 2 * radius * .93 / cells));
            for (int i = 0; i < cells; i++)
            {
                int index = i * zone.Count / cells;
                double angle = Math.PI * 2 * index / zone.Count;
                float left = x + radius * (float)Math.Sin(angle) - size / 2;
                float top = y - radius * (float)Math.Cos(angle) - size / 2;
                pixels.Add(new Pixel { Device = zone.Device, Index = index, Round = true,
                    Bounds = new RectangleF(left, top, size, size) });
            }
        }

        void DrawZone(Graphics g, Zone zone, Rectangle rect)
        {
            LumosTheme.Rounded(g, rect, Dpi.S(6), LumosTheme.Surface, LumosTheme.Border);
            bool board = zone.Kind == "board";
            string text = board ? "Board" : zone.Kind == "gpu" ? "GPU" : "Zone";
            int label = Dpi.S(59);
            Label(g, text, new Rectangle(rect.X, rect.Y, label, rect.Height), caption);
            int w = board ? Math.Min(Dpi.S(36), rect.Width - label - Dpi.S(12)) : rect.Width - label - Dpi.S(14);
            int h = Dpi.S(board ? 16 : 7);
            if (w <= 0) return;
            pixels.Add(new Pixel { Device = zone.Device, Index = -1,
                Bounds = new RectangleF(rect.X + label, rect.Y + (rect.Height - h) / 2, w, h) });
            if (board)
            {
                light.Color = LumosTheme.Border;
                for (int x = rect.X + label + w + Dpi.S(12); x < rect.Right - Dpi.S(9); x += Dpi.S(6))
                    g.FillRectangle(light, x, rect.Y + Dpi.S(11), Dpi.S(2), Dpi.S(16));
            }
        }

        static void Label(Graphics g, string text, Rectangle bounds, Font font)
        {
            TextRenderer.DrawText(g, text, font, bounds, LumosTheme.Muted, TextFormatFlags.HorizontalCenter |
                TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                timer.Dispose();
                if (background != null) background.Dispose();
                light.Dispose();
                caption.Dispose();
                small.Dispose();
                gpu.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
