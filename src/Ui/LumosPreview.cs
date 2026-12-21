using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Windows.Forms;

namespace Prism
{
    enum DeviceShape
    {
        Generic,
        Fan,
        Ring,
        Ram,
        Gpu,
        Motherboard,
        Strip,
        Keyboard,
        Mouse
    }

    // Geometry and case artwork are rebuilt only when the layout or topology changes.
    sealed class LumosPreview : Control
    {
        sealed class Tile
        {
            public int DeviceIndex;
            public string Name;
            public DeviceShape Shape;
            public int LedCount;        // 0 or 1 = single-zone device
            public int StickCount = 2;  // Memory modules to draw (defaults to 2 when unknown)
            public bool SingleZone;
            public Rectangle Bounds;
            public Rectangle ArtBounds; // 2:1 drawing area inside the tile
            public Rectangle FooterBounds;
            public float Scale;
            public float OffsetX, OffsetY;
            public Color[] Colors = new Color[40];
            public int[] LastArgb = new int[40];
            public int[] GlowBucket = new int[40];
            public int LastSpinStep = -1;
            public bool HasPainted;
            public bool GlowDirty = true;
            public Bitmap GlowLayer; // Half-res per-tile glow cache, rebuilt only when colors change
        }

        sealed class GlowKey : IEquatable<GlowKey>
        {
            public readonly int ColorKey; // 4-bit per channel RGB (4096 max)
            public readonly int RadiusPx;
            public readonly int AlphaBucket;

            public GlowKey(int colorKey, int radiusPx, int alphaBucket)
            {
                ColorKey = colorKey;
                RadiusPx = radiusPx;
                AlphaBucket = alphaBucket;
            }

            public bool Equals(GlowKey other)
            {
                return other != null && ColorKey == other.ColorKey &&
                    RadiusPx == other.RadiusPx && AlphaBucket == other.AlphaBucket;
            }

            public override bool Equals(object obj) { return Equals(obj as GlowKey); }

            public override int GetHashCode()
            {
                return ((ColorKey * 397) ^ RadiusPx) * 397 ^ AlphaBucket;
            }
        }

        const int VirtualW = 400;
        const int VirtualH = 200;
        const int MaxGlowCache = 256;

        readonly List<Tile> tiles = new List<Tile>();
        readonly Dictionary<GlowKey, Bitmap> glowCache = new Dictionary<GlowKey, Bitmap>();
        readonly ToolTip tileTips = new ToolTip { InitialDelay = 250, AutoPopDelay = 12000 };
        readonly SolidBrush brush = new SolidBrush(Color.White);
        readonly Pen pen = new Pen(Color.White, 1f);
        readonly Font nameFont = new Font("Segoe UI", 9f);
        readonly Font metaFont = new Font("Segoe UI", 8.5f);
        readonly Font emptyTitleFont = new Font("Segoe UI", 12f, FontStyle.Bold);
        readonly Font emptyBodyFont = new Font("Segoe UI", 9.5f);
        readonly GraphicsPath bladePath = BuildBladePath();
        readonly PointF[] stripPoints = BuildStripPoints(28);
        readonly PointF[] stripCurve = BuildStripCurve(51);
        readonly RectangleF[] kbKeyRects = BuildKeyboardRects();
        readonly float[] kbKeyXs = BuildKeyboardXs();

        // Preview runs at ~20 fps (47 ms avoids rounding up to 62.5 ms Windows ticks)
        // to stay responsive and well under 30% of one core even on 4K high-DPI displays.
        readonly Timer timer = new Timer { Interval = 47 };
        readonly Stopwatch localClock = Stopwatch.StartNew();
        readonly EffectFrame frame = new EffectFrame { GpuTemperature = float.NaN };
        readonly EffectInputSampler gpuSampler = new EffectInputSampler(EffectInputs.GpuTemperature);

        readonly LumosButton scanButton = new LumosButton { Text = "Scan again", Glyph = "\uE72C", Visible = false };
        readonly LumosButton reportButton = new LumosButton { Text = "Report or add a device", Glyph = "\uE90A", Visible = false };

        Stopwatch clock;
        Bitmap staticLayer;
        IEffect effect;
        Color[] mains = new Color[0];
        int deviceCount;
        int longest = 1;
        bool paused;
        bool failed;
        bool isPreviewDraft;
        double spinAngle;
        int spinStep;
        double lastSeconds;
        int hoveredTileIndex = -1;
        int lastStatusW;
        string lastStatusText;
        float activeOffX, activeOffY, activeScale = 1f;
        float surfaceDpiX = 96f, surfaceDpiY = 96f;

        public bool ShowSampleWhenEmpty { get; set; }
        public Action OnScanAgain;
        public Action OnReportDevice;
        public event EventHandler FrameAdvanced;

        public LumosPreview()
        {
            AccessibleName = "Device lighting preview";
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            scanButton.Click += delegate { if (OnScanAgain != null) OnScanAgain(); };
            reportButton.Click += delegate { if (OnReportDevice != null) OnReportDevice(); };
            Controls.Add(scanButton);
            Controls.Add(reportButton);
            timer.Tick += OnTimerTick;
        }

        public double CurrentSeconds { get { return frame.Seconds; } }
        public int CurrentSpeed { get { return frame.Speed; } }
        public Color CurrentBaseColor { get { return frame.BaseColor; } }
        public int TileCount { get { return tiles.Count; } }

        public int PreferredHeightForWidth(int width)
        {
            int count = tiles.Count;
            if (count == 0) return Dpi.S(230);
            int cols = ColumnsFor(count, width);
            int rows = (count + cols - 1) / cols;
            int cellW = Math.Max(Dpi.S(120), width / cols);
            int artH = (int)Math.Round(cellW * 0.5);
            int minTile = rows >= 3 ? Dpi.S(108) : Dpi.S(120);
            int tileH = Math.Max(minTile, Math.Min(Dpi.S(220), artH + Dpi.S(34)));
            // Keep 1 to 10+ tiles readable without making the stage overly tall.
            return Math.Min(Dpi.S(520), Math.Max(Dpi.S(190), rows * tileH + 2));
        }

        static int ColumnsFor(int count, int width)
        {
            if (count <= 1) return 1;
            if (count == 2) return 2;
            if (count == 4) return 2;
            if (count >= 7)
            {
                if (width < Dpi.S(460)) return 2;
                if (width < Dpi.S(640)) return 3;
                return 4;
            }
            return width < Dpi.S(520) ? 2 : 3;
        }

        public void Configure(List<IDevice> devices, Settings configuration)
        {
            tiles.Clear();
            longest = 1;

            bool useSample = (devices == null || devices.Count == 0) && ShowSampleWhenEmpty;
            if (useSample)
            {
                deviceCount = 3;
                mains = new Color[3];
                for (int h = 0; h < 4; h++)
                    AddTile(0, "D_LED" + (h + 1) + "  \u00b7  32", DeviceShape.Fan, 32, false, 1);
                AddTile(1, "GPU", DeviceShape.Gpu, 1, true, 1);
                AddTile(2, "RAM", DeviceShape.Ram, 12, false, 2);
            }
            else if (devices != null && devices.Count > 0)
            {
                deviceCount = devices.Count;
                mains = new Color[devices.Count];
                for (int i = 0; i < devices.Count; i++)
                {
                    var dev = devices[i];
                    var ledDev = dev as ILedDevice;
                    string kind = dev.Entry != null && dev.Entry.Category != null
                        ? dev.Entry.Category.ToLowerInvariant() : "";
                    int[] counts = configuration != null ? configuration.StripCounts(dev) : new int[0];
                    int activeStrips = 0;
                    int firstActive = -1;
                    int maxStrip = 0;
                    for (int h = 0; h < counts.Length; h++)
                    {
                        if (counts[h] > 0)
                        {
                            activeStrips++;
                            if (firstActive < 0) firstActive = h;
                            if (counts[h] > maxStrip) maxStrip = counts[h];
                        }
                    }

                    if (kind == "ram")
                    {
                        int modules = counts.Length > 0 ? counts.Length
                            : (ledDev != null && ledDev.StripNames != null && ledDev.StripNames.Length > 0
                                ? ledDev.StripNames.Length : 2);
                        bool singleZone = maxStrip <= 0;
                        AddTile(i, dev.Name, DeviceShape.Ram, singleZone ? 1 : maxStrip, singleZone, modules);
                        continue;
                    }

                    if (kind == "motherboard")
                    {
                        // One fan tile per configured ARGB header, plus the board's own zone.
                        for (int h = 0; h < counts.Length; h++)
                            if (counts[h] > 0)
                                AddTile(i, "D_LED" + (h + 1) + "  \u00b7  " + counts[h], DeviceShape.Fan, counts[h], false, 1);
                        AddTile(i, "Board", DeviceShape.Motherboard, 1, true, 1);
                        continue;
                    }

                    if (activeStrips > 1)
                    {
                        DeviceShape stripShape = ClassifyDevice(dev);
                        if (stripShape == DeviceShape.Generic) stripShape = DeviceShape.Fan;
                        for (int h = 0; h < counts.Length; h++)
                        {
                            if (counts[h] <= 0) continue;
                            string label = ledDev != null && ledDev.StripNames != null && h < ledDev.StripNames.Length
                                ? ledDev.StripNames[h] + "  \u00b7  " + counts[h]
                                : "Strip " + (h + 1) + "  \u00b7  " + counts[h];
                            AddTile(i, label, stripShape, counts[h], false, 1);
                        }
                        if (kind != "ram") AddTile(i, dev.Name, ClassifyDevice(dev), 1, true, 1);
                    }
                    else if (activeStrips == 1)
                    {
                        AddTile(i, dev.Name, ClassifyDevice(dev), counts[firstActive], false, 1);
                    }
                    else
                    {
                        AddTile(i, dev.Name, ClassifyDevice(dev), 1, true, 1);
                    }
                }
            }
            else
            {
                deviceCount = 0;
                mains = new Color[0];
            }

            bool empty = tiles.Count == 0;
            scanButton.Visible = empty;
            reportButton.Visible = empty;
            LayoutEmptyButtons();
            ResetStaticLayer();
            UpdateTimer();
        }

        void AddTile(int deviceIndex, string name, DeviceShape shape, int ledCount, bool singleZone, int stickCount)
        {
            tiles.Add(new Tile
            {
                DeviceIndex = deviceIndex,
                Name = name,
                Shape = shape,
                LedCount = ledCount,
                SingleZone = singleZone,
                StickCount = Math.Max(1, stickCount)
            });
            if (!singleZone && ledCount > longest) longest = ledCount;
        }

        internal static DeviceShape ClassifyDevice(IDevice dev)
        {
            if (dev == null) return DeviceShape.Generic;
            string cat = dev.Entry != null && dev.Entry.Category != null
                ? dev.Entry.Category.ToLowerInvariant() : "";
            string name = dev.Name != null ? dev.Name.ToLowerInvariant() : "";

            if (cat == "ram" || cat == "memory") return DeviceShape.Ram;
            if (cat == "gpu" || cat == "graphics") return DeviceShape.Gpu;
            if (cat == "motherboard" || cat == "board") return DeviceShape.Motherboard;
            if (cat == "keyboard") return DeviceShape.Keyboard;
            if (cat == "mouse") return DeviceShape.Mouse;
            if (cat == "fan") return DeviceShape.Fan;
            if (cat == "ring" || cat == "cooler") return DeviceShape.Ring;
            if (cat == "strip" || cat == "ledstrip") return DeviceShape.Strip;

            // Infer recognizable silhouette from device name for OpenRGB / LampArray / "other" devices.
            if (name.Contains("keyboard")) return DeviceShape.Keyboard;
            if (name.Contains("mouse")) return DeviceShape.Mouse;
            if (name.Contains("memory") || name.Contains("ddr") || name.Contains("ram") || name.Contains("dimm")) return DeviceShape.Ram;
            if (name.Contains("gpu") || name.Contains("rtx") || name.Contains("radeon") || name.Contains("graphics") || name.Contains("video")) return DeviceShape.Gpu;
            if (name.Contains("motherboard") || name.Contains("mainboard") || name.Contains("fusion 2")) return DeviceShape.Motherboard;
            if (name.Contains("pump") || name.Contains("aio") || name.Contains("ring") || name.Contains("halo")) return DeviceShape.Ring;
            if (name.Contains("fan")) return DeviceShape.Fan;
            if (name.Contains("strip") || name.Contains("lightbar") || name.Contains("led")) return DeviceShape.Strip;
            return DeviceShape.Generic;
        }

        public void UpdateEffect(IEffect next, Color baseColor, int speed, Stopwatch activeClock, bool isDraft = false)
        {
            isPreviewDraft = isDraft;
            if (effect != next)
            {
                if (effect == null || next == null || effect.Id != next.Id) localClock.Restart();
                failed = false;
                effect = next;
                lastSeconds = 0;
            }
            // At startup with the lights off the engine clock has never started.
            clock = activeClock != null && activeClock.IsRunning ? activeClock : localClock;
            frame.Speed = speed;
            frame.BaseColor = baseColor;
            frame.Seconds = clock.Elapsed.TotalSeconds;
            for (int i = 0; i < tiles.Count; i++)
            {
                tiles[i].HasPainted = false;
                tiles[i].GlowDirty = true;
            }
            UpdateTimer();
            if (!paused && Visible) Invalidate();
        }

        public void SetPaused(bool value)
        {
            if (paused == value) return;
            paused = value;
            UpdateTimer();
            if (!paused)
            {
                if (clock != null) lastSeconds = clock.Elapsed.TotalSeconds;
                Invalidate();
            }
        }

        void UpdateTimer()
        {
            bool shouldRun = Visible && Enabled && !paused && !failed && effect != null;
            timer.Enabled = shouldRun;
        }

        void OnTimerTick(object sender, EventArgs e)
        {
            if (!Visible || !Enabled || paused || failed || clock == null)
            {
                timer.Stop();
                return;
            }
            double now = clock.Elapsed.TotalSeconds;
            double dt = now - lastSeconds;
            if (dt < 0 || dt > 0.25) dt = 0.047;
            lastSeconds = now;
            frame.Seconds = now;

            // Keep each fan blade step <= 9.6 deg (GPU at 1.25x <= 12.0 deg) so 9-blade
            // fans (40 deg apart) never appear to turn backwards at speed 0.
            double speedMul = 0.5 + (9 - Math.Max(0, Math.Min(9, frame.Speed))) * 0.14;
            double step = Math.Min(9.6, dt * 130.0 * speedMul);
            spinAngle = (spinAngle + step) % 360.0;
            spinStep++;

            if (tiles.Count > 0)
            {
                if (effect != null && (effect.Inputs & EffectInputs.GpuTemperature) != 0) gpuSampler.Fill(frame);
                var strip = effect as ILedEffect;
                for (int i = 0; i < mains.Length; i++)
                    mains[i] = effect == null ? frame.BaseColor : effect.ColorFor(frame, i, deviceCount);

                // Invalidate only the art area of tiles whose colors or fan angle actually changed.
                for (int t = 0; t < tiles.Count; t++)
                {
                    var tile = tiles[t];
                    bool changed = SampleTileColors(tile, strip) || !tile.HasPainted;
                    bool hasBlades = tile.Shape == DeviceShape.Fan || tile.Shape == DeviceShape.Gpu;
                    if (hasBlades && tile.LastSpinStep != spinStep) changed = true;
                    if (changed && !tile.ArtBounds.IsEmpty)
                        Invalidate(tile.ArtBounds);
                }
            }
            if (FrameAdvanced != null) FrameAdvanced(this, EventArgs.Empty);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int found = -1;
            for (int i = 0; i < tiles.Count; i++)
            {
                if (tiles[i].Bounds.Contains(e.Location)) { found = i; break; }
            }
            if (found != hoveredTileIndex)
            {
                hoveredTileIndex = found;
                tileTips.SetToolTip(this, found >= 0 ? tiles[found].Name : "");
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (hoveredTileIndex != -1)
            {
                hoveredTileIndex = -1;
                tileTips.SetToolTip(this, "");
            }
        }

        protected override void OnVisibleChanged(EventArgs e) { base.OnVisibleChanged(e); UpdateTimer(); }
        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); UpdateTimer(); }
        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            LayoutEmptyButtons();
            ResetStaticLayer();
        }

        void LayoutEmptyButtons()
        {
            if (!scanButton.Visible && !reportButton.Visible) return;
            int btnH = Dpi.S(36);
            int scanW = Dpi.S(128);
            int repW = Dpi.S(198);
            int gap = Dpi.S(10);
            int totalW = scanW + gap + repW;
            int y = Height / 2 + Dpi.S(26);
            if (Width >= totalW + Dpi.S(32))
            {
                int x = (Width - totalW) / 2;
                scanButton.SetBounds(x, y, scanW, btnH);
                reportButton.SetBounds(x + scanW + gap, y, repW, btnH);
            }
            else
            {
                int w = Math.Min(repW, Math.Max(Dpi.S(140), Width - Dpi.S(32)));
                int x = (Width - w) / 2;
                scanButton.SetBounds(x, y - Dpi.S(10), w, btnH);
                reportButton.SetBounds(x, y + btnH - Dpi.S(2), w, btnH);
            }
        }

        void ResetStaticLayer()
        {
            if (staticLayer != null) { staticLayer.Dispose(); staticLayer = null; }
            for (int i = 0; i < tiles.Count; i++)
            {
                tiles[i].HasPainted = false;
                tiles[i].GlowDirty = true;
                if (tiles[i].GlowLayer != null) { tiles[i].GlowLayer.Dispose(); tiles[i].GlowLayer = null; }
            }
            ClearGlowCache();
            Invalidate();
        }

        void ClearGlowCache()
        {
            foreach (var bmp in glowCache.Values) bmp.Dispose();
            glowCache.Clear();
        }

        void BuildStaticLayer()
        {
            if (Width < 4 || Height < 4) return;
            staticLayer = new Bitmap(Width, Height, PixelFormat.Format32bppPArgb);
            using (var gDpi = CreateGraphics())
            {
                surfaceDpiX = gDpi.DpiX;
                surfaceDpiY = gDpi.DpiY;
            }
            staticLayer.SetResolution(surfaceDpiX, surfaceDpiY);
            using (var g = Graphics.FromImage(staticLayer))
            {
                g.Clear(LumosTheme.Background);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                LumosTheme.Rounded(g, ClientRectangle, Dpi.S(12), LumosTheme.StageDivider, LumosTheme.Border);

                if (tiles.Count == 0)
                {
                    var inner = Rectangle.Inflate(ClientRectangle, -1, -1);
                    LumosTheme.Rounded(g, inner, Dpi.S(11), LumosTheme.Stage, Color.Empty);
                    var titleRect = new Rectangle(Dpi.S(16), Height / 2 - Dpi.S(46), Math.Max(1, Width - Dpi.S(32)), Dpi.S(30));
                    var descRect = new Rectangle(Dpi.S(24), Height / 2 - Dpi.S(14), Math.Max(1, Width - Dpi.S(48)), Dpi.S(34));
                    TextRenderer.DrawText(g, "No supported lighting devices detected", emptyTitleFont, titleRect,
                        LumosTheme.Text, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
                    TextRenderer.DrawText(g, "Connect a supported device and scan again, or export a report to help add support.",
                        emptyBodyFont, descRect, LumosTheme.Muted,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.Top | TextFormatFlags.WordBreak);
                    return;
                }

                // Clip inner rounded stage for crisp 1px grid dividers like the mockup
                using (var clipPath = LumosTheme.CreateRoundedPath(RectangleF.Inflate(ClientRectangle, -1f, -1f), Dpi.S(22)))
                {
                    g.SetClip(clipPath);
                    g.Clear(LumosTheme.StageDivider);

                    int count = tiles.Count;
                    int cols = ColumnsFor(count, Width);
                    int rows = (count + cols - 1) / cols;
                    int innerW = Width - 2;
                    int innerH = Height - 2;
                    int footerH = Dpi.S(26);
                    int pad = Dpi.S(8);

                    for (int i = 0; i < count; i++)
                    {
                        var tile = tiles[i];
                        int col = i % cols;
                        int row = i / cols;
                        int span = (row == rows - 1 && count % cols != 0 && col == count % cols - 1)
                            ? cols - col : 1;

                        int x0 = 1 + col * innerW / cols;
                        int x1 = 1 + (col + span) * innerW / cols;
                        int y0 = 1 + row * innerH / rows;
                        int y1 = 1 + (row + 1) * innerH / rows;
                        int tx = x0 + (col == 0 ? 0 : 1);
                        int ty = y0 + (row == 0 ? 0 : 1);
                        int tw = Math.Max(1, x1 - tx);
                        int th = Math.Max(1, y1 - ty);

                        tile.Bounds = new Rectangle(tx, ty, tw, th);
                        brush.Color = LumosTheme.Stage;
                        g.FillRectangle(brush, tile.Bounds);

                        int availW = Math.Max(20, tw - pad * 2);
                        int availH = Math.Max(20, th - footerH - pad * 2);
                        float scale = Math.Min(availW / (float)VirtualW, availH / (float)VirtualH);
                        float artW = VirtualW * scale;
                        float artH = VirtualH * scale;
                        tile.Scale = scale;
                        tile.OffsetX = tx + (tw - artW) * 0.5f;
                        tile.OffsetY = ty + pad + (availH - artH) * 0.5f;
                        // Cover the full tile area above the footer so glows never leave stale edges.
                        tile.ArtBounds = new Rectangle(tx, ty, tw, Math.Max(1, th - footerH));
                        tile.FooterBounds = new Rectangle(tx + Dpi.S(10), ty + th - footerH, Math.Max(1, tw - Dpi.S(20)), footerH);

                        var state = g.Save();
                        g.TranslateTransform(tile.OffsetX, tile.OffsetY);
                        g.ScaleTransform(scale, scale);
                        DrawStaticBody(g, tile.Shape, tile.StickCount);
                        g.Restore(state);
                    }
                    g.ResetClip();
                }
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (Width < 4 || Height < 4) return;
            if (staticLayer == null) BuildStaticLayer();
            Graphics g = e.Graphics;
            Rectangle clip = Rectangle.Intersect(ClientRectangle, e.ClipRectangle);
            if (clip.IsEmpty) return;

            // Blit only the invalidated portion of the cached static layer.
            g.CompositingMode = CompositingMode.SourceCopy;
            if (staticLayer != null) g.DrawImage(staticLayer, clip, clip, GraphicsUnit.Pixel);
            g.CompositingMode = CompositingMode.SourceOver;

            if (tiles.Count == 0 || clock == null || failed) return;

            try
            {
                string statusText = isPreviewDraft ? "Preview" : "Active";
                if (statusText != lastStatusText)
                {
                    lastStatusText = statusText;
                    lastStatusW = TextRenderer.MeasureText(statusText, metaFont).Width + Dpi.S(6);
                }

                // Ensure colors are populated before the first paint even before the first timer tick.
                bool anyUnpainted = false;
                for (int t = 0; t < tiles.Count; t++)
                    if (!tiles[t].HasPainted) { anyUnpainted = true; break; }
                if (anyUnpainted)
                {
                    frame.Seconds = clock.Elapsed.TotalSeconds;
                    if (effect != null && (effect.Inputs & EffectInputs.GpuTemperature) != 0) gpuSampler.Fill(frame);
                    var strip = effect as ILedEffect;
                    for (int i = 0; i < mains.Length; i++)
                        mains[i] = effect == null ? frame.BaseColor : effect.ColorFor(frame, i, deviceCount);
                    for (int t = 0; t < tiles.Count; t++)
                        if (!tiles[t].HasPainted) SampleTileColors(tiles[t], strip);
                }

                g.SmoothingMode = SmoothingMode.AntiAlias;
                for (int t = 0; t < tiles.Count; t++)
                {
                    var tile = tiles[t];
                    if (!tile.Bounds.IntersectsWith(clip)) continue;

                    if (tile.ArtBounds.IntersectsWith(clip))
                    {
                        if (tile.GlowDirty || tile.GlowLayer == null) RebuildTileGlowLayer(tile);

                        var savedClip = g.Save();
                        g.SetClip(tile.ArtBounds);
                        g.CompositingQuality = CompositingQuality.HighSpeed;
                        g.InterpolationMode = InterpolationMode.Low;
                        if (tile.GlowLayer != null)
                        {
                            // 1:1 pixel blit (no resampling) for maximum speed at high DPI.
                            g.InterpolationMode = InterpolationMode.NearestNeighbor;
                            g.PixelOffsetMode = PixelOffsetMode.None;
                            g.DrawImage(tile.GlowLayer, tile.ArtBounds,
                                0, 0, tile.GlowLayer.Width, tile.GlowLayer.Height, GraphicsUnit.Pixel);
                        }
                        g.TranslateTransform(tile.OffsetX, tile.OffsetY);
                        g.ScaleTransform(tile.Scale, tile.Scale);
                        DrawDynamicLights(g, tile, false);
                        g.Restore(savedClip);
                        tile.HasPainted = true;
                        tile.LastSpinStep = spinStep;
                    }

                    if (tile.FooterBounds.IntersectsWith(clip))
                    {
                        // Let the device name use all space right up to the measured status width.
                        int statusW = lastStatusW;
                        var nameRect = new Rectangle(tile.FooterBounds.X, tile.FooterBounds.Y,
                            Math.Max(1, tile.FooterBounds.Width - statusW), tile.FooterBounds.Height);
                        var statusRect = new Rectangle(tile.FooterBounds.Right - statusW, tile.FooterBounds.Y,
                            statusW, tile.FooterBounds.Height);
                        TextRenderer.DrawText(g, tile.Name, nameFont, nameRect, LumosTheme.Text,
                            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
                        TextRenderer.DrawText(g, statusText, metaFont, statusRect, LumosTheme.Muted,
                            TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
                    }
                }
            }
            catch (Exception ex)
            {
                failed = true;
                UpdateTimer();
                Log.Problem("Effect preview", ex.Message);
            }
        }

        bool SampleTileColors(Tile tile, ILedEffect strip)
        {
            Color mainColor = tile.DeviceIndex < mains.Length ? mains[tile.DeviceIndex] : frame.BaseColor;
            int samples = tile.Colors.Length;
            bool changed = false;
            bool glowChanged = false;
            if (tile.SingleZone || strip == null || tile.LedCount <= 1)
            {
                int argb = mainColor.ToArgb();
                int bucket = QuantizeColorKey(mainColor);
                for (int i = 0; i < samples; i++)
                {
                    tile.Colors[i] = mainColor;
                    if (tile.LastArgb[i] != argb) { tile.LastArgb[i] = argb; changed = true; }
                    if (tile.GlowBucket[i] != bucket) { tile.GlowBucket[i] = bucket; glowChanged = true; }
                }
                if (glowChanged) tile.GlowDirty = true;
                return changed;
            }
            for (int i = 0; i < samples; i++)
            {
                int ledIdx = i * tile.LedCount / samples;
                Color c = strip.ColorAt(frame, tile.DeviceIndex, deviceCount, ledIdx / (double)longest);
                int argb = c.ToArgb();
                int bucket = QuantizeColorKey(c);
                tile.Colors[i] = c;
                if (tile.LastArgb[i] != argb) { tile.LastArgb[i] = argb; changed = true; }
                if (tile.GlowBucket[i] != bucket) { tile.GlowBucket[i] = bucket; glowChanged = true; }
            }
            if (glowChanged) tile.GlowDirty = true;
            return changed;
        }

        static int QuantizeColorKey(Color c)
        {
            return (((c.R >> 5) << 5) << 16) | (((c.G >> 5) << 5) << 8) | ((c.B >> 5) << 5);
        }

        void RebuildTileGlowLayer(Tile tile)
        {
            tile.GlowDirty = false;
            if (tile.ArtBounds.Width < 2 || tile.ArtBounds.Height < 2) return;
            // Keep the cached glow layer at 1:1 pixel size with ArtBounds so OnPaint never
            // invokes GDI+ software stretching on every frame (80x faster at 240 DPI / 4K).
            int gw = tile.ArtBounds.Width;
            int gh = tile.ArtBounds.Height;
            if (tile.GlowLayer == null || tile.GlowLayer.Width != gw || tile.GlowLayer.Height != gh)
            {
                if (tile.GlowLayer != null) tile.GlowLayer.Dispose();
                tile.GlowLayer = new Bitmap(gw, gh, PixelFormat.Format32bppPArgb);
                tile.GlowLayer.SetResolution(surfaceDpiX, surfaceDpiY);
            }
            activeOffX = tile.OffsetX - tile.ArtBounds.X;
            activeOffY = tile.OffsetY - tile.ArtBounds.Y;
            activeScale = tile.Scale;
            using (var gg = Graphics.FromImage(tile.GlowLayer))
            {
                gg.Clear(Color.Transparent);
                gg.CompositingQuality = CompositingQuality.HighSpeed;
                gg.InterpolationMode = InterpolationMode.NearestNeighbor;
                DrawDynamicLights(gg, tile, true);
            }
        }

        void DrawStaticBody(Graphics g, DeviceShape shape, int stickCount)
        {
            switch (shape)
            {
                case DeviceShape.Fan:
                    FillRounded(g, 108, 8, 184, 184, 20, Color.FromArgb(27, 29, 38), Color.FromArgb(43, 46, 59), 2f);
                    brush.Color = Color.FromArgb(7, 8, 11);
                    g.FillEllipse(brush, 119, 19, 10, 10);
                    g.FillEllipse(brush, 271, 19, 10, 10);
                    g.FillEllipse(brush, 119, 171, 10, 10);
                    g.FillEllipse(brush, 271, 171, 10, 10);
                    brush.Color = Color.FromArgb(9, 10, 15);
                    g.FillEllipse(brush, 118, 18, 164, 164);
                    break;

                case DeviceShape.Ring:
                    brush.Color = Color.FromArgb(22, 24, 33);
                    g.FillEllipse(brush, 114, 14, 172, 172);
                    pen.Color = Color.FromArgb(45, 49, 64);
                    pen.Width = 2f;
                    g.DrawEllipse(pen, 114, 14, 172, 172);
                    brush.Color = Color.FromArgb(10, 11, 17);
                    g.FillEllipse(brush, 134, 34, 132, 132);
                    break;

                case DeviceShape.Ram:
                {
                    int sticks = Math.Max(1, Math.Min(8, stickCount));
                    float topMargin = sticks == 1 ? 62f : sticks == 2 ? 22f : 12f;
                    float avail = VirtualH - topMargin * 2f;
                    float pitch = avail / sticks;
                    float stickH = Math.Min(74f, pitch * 0.84f);
                    for (int s = 0; s < sticks; s++)
                        DrawStaticRamStick(g, topMargin + s * pitch + (pitch - stickH) * 0.5f, stickH);
                    break;
                }

                case DeviceShape.Gpu:
                    FillRounded(g, 24, 40, 352, 118, 14, Color.FromArgb(32, 35, 46), Color.FromArgb(58, 62, 77), 2f);
                    // Three dark circular fan openings
                    brush.Color = Color.FromArgb(9, 10, 15);
                    g.FillEllipse(brush, 48, 60, 88, 88);
                    g.FillEllipse(brush, 156, 60, 88, 88);
                    g.FillEllipse(brush, 264, 60, 88, 88);
                    // Gold PCIe edge connector
                    brush.Color = Color.FromArgb(138, 109, 47);
                    g.FillRectangle(brush, 70, 162, 190, 10);
                    break;

                case DeviceShape.Motherboard:
                    // ATX PCB silhouette
                    FillRounded(g, 82, 10, 236, 180, 10, Color.FromArgb(22, 25, 34), Color.FromArgb(48, 52, 68), 2f);
                    // Rear I/O cover + VRM heatsink
                    FillRounded(g, 90, 18, 36, 84, 4, Color.FromArgb(36, 40, 54), Color.FromArgb(62, 67, 86), 1.5f);
                    FillRounded(g, 134, 18, 84, 22, 4, Color.FromArgb(36, 40, 54), Color.FromArgb(62, 67, 86), 1.5f);
                    // CPU socket
                    FillRounded(g, 146, 52, 56, 56, 6, Color.FromArgb(16, 18, 25), Color.FromArgb(70, 75, 96), 1.5f);
                    // Horizontal DIMM slots
                    brush.Color = Color.FromArgb(12, 13, 19);
                    g.FillRectangle(brush, 220, 52, 76, 10);
                    g.FillRectangle(brush, 220, 68, 76, 10);
                    // PCIe expansion slots
                    g.FillRectangle(brush, 104, 128, 132, 9);
                    g.FillRectangle(brush, 104, 150, 106, 8);
                    // CMOS battery
                    brush.Color = Color.FromArgb(100, 106, 124);
                    g.FillEllipse(brush, 266, 136, 18, 18);
                    break;

                case DeviceShape.Strip:
                    pen.Color = Color.FromArgb(35, 37, 47);
                    pen.Width = 20f;
                    pen.StartCap = LineCap.Round;
                    pen.EndCap = LineCap.Round;
                    pen.LineJoin = LineJoin.Round;
                    g.DrawLines(pen, stripCurve);
                    pen.StartCap = LineCap.Flat;
                    pen.EndCap = LineCap.Flat;
                    break;

                case DeviceShape.Keyboard:
                    FillRounded(g, 18, 34, 364, 134, 14, Color.FromArgb(29, 31, 41), Color.FromArgb(52, 55, 69), 2f);
                    break;

                case DeviceShape.Mouse:
                    brush.Color = Color.FromArgb(32, 35, 46);
                    g.FillEllipse(brush, 144, 14, 112, 172);
                    pen.Color = Color.FromArgb(58, 62, 77);
                    pen.Width = 2f;
                    g.DrawEllipse(pen, 144, 14, 112, 172);
                    g.DrawLine(pen, 200, 16, 200, 80);
                    break;

                default: // Generic controller / fallback
                    FillRounded(g, 42, 48, 316, 104, 14, Color.FromArgb(28, 30, 40), Color.FromArgb(52, 56, 72), 2f);
                    FillRounded(g, 62, 72, 276, 56, 8, Color.FromArgb(14, 15, 22), Color.FromArgb(40, 43, 56), 1f);
                    break;
            }
        }

        void DrawStaticRamStick(Graphics g, float y, float height)
        {
            float barH = Math.Max(8f, height * 0.30f);
            float bodyY = y + barH;
            float fingerH = Math.Max(3f, height * 0.08f);
            float bodyH = Math.Max(10f, height - barH - fingerH);
            // Dark brushed heatspreader below the light bar
            FillRounded(g, 22, bodyY, 356, bodyH, 4, Color.FromArgb(42, 46, 58), Color.FromArgb(69, 74, 91), 1.5f);
            brush.Color = Color.FromArgb(12, 13, 18);
            float finH = Math.Max(4f, bodyH * 0.43f);
            float finY = bodyY + (bodyH - finH) * 0.5f;
            for (int k = 0; k < 7; k++) g.FillRectangle(brush, 44 + k * 46, finY, 32, finH);
            // Gold contact fingers
            brush.Color = Color.FromArgb(138, 109, 47);
            g.FillRectangle(brush, 40, bodyY + bodyH, 150, fingerH);
            g.FillRectangle(brush, 202, bodyY + bodyH, 158, fingerH);
            // Frosted diffuser bezel above heatspreader
            FillRounded(g, 28, y + 1, 344, Math.Max(6f, barH - 1f), 6, Color.FromArgb(22, 24, 33), Color.FromArgb(58, 62, 78), 1f);
        }

        void DrawDynamicLights(Graphics g, Tile tile, bool glowPass)
        {
            switch (tile.Shape)
            {
                case DeviceShape.Fan:
                {
                    // Keep the configured count in the coordinate math even when several
                    // LEDs share a screen pixel on a long header.
                    int count = tile.SingleZone ? 24 : Math.Max(1, tile.LedCount);
                    int cells = Math.Min(count, 32);
                    if (glowPass)
                    {
                        int glowStep = Math.Max(1, cells / 16);
                        for (int i = 0; i < cells; i += glowStep)
                        {
                            int index = i * count / cells;
                            double angle = Math.PI * 2.0 * index / count;
                            Color c = tile.Colors[i * tile.Colors.Length / cells];
                            float gx = 200f + 73f * (float)Math.Sin(angle);
                            float gy = 100f - 73f * (float)Math.Cos(angle);
                            DrawGlow(g, gx, gy, 24f, c, 0.36f);
                        }
                        break;
                    }
                    pen.Width = 9f;
                    float sweep = 360f / cells + 1.5f;
                    for (int i = 0; i < cells; i++)
                    {
                        int index = i * count / cells;
                        Color c = tile.Colors[i * tile.Colors.Length / cells];
                        if ((c.ToArgb() & 0xffffff) == 0) continue;
                        pen.Color = c;
                        g.DrawArc(pen, 127f, 27f, 146f, 146f, -90f + 360f * index / count, sweep);
                    }
                    DrawBlades(g, 200f, 100f, 64f, (float)spinAngle);
                    break;
                }

                case DeviceShape.Ring:
                {
                    // Keep the configured count in the coordinate math even when several
                    // LEDs share a screen pixel on a long header.
                    int count = tile.SingleZone ? 24 : Math.Max(1, tile.LedCount);
                    int cells = Math.Min(count, 32);
                    if (glowPass)
                    {
                        int glowStep = Math.Max(1, cells / 16);
                        for (int i = 0; i < cells; i += glowStep)
                        {
                            int index = i * count / cells;
                            double angle = Math.PI * 2.0 * index / count;
                            Color c = tile.Colors[i * tile.Colors.Length / cells];
                            DrawGlow(g, 200f + 74f * (float)Math.Sin(angle), 100f - 74f * (float)Math.Cos(angle), 24f, c, 0.36f);
                        }
                        break;
                    }
                    pen.Width = 10f;
                    float sweep = 360f / cells + 1.5f;
                    for (int i = 0; i < cells; i++)
                    {
                        int index = i * count / cells;
                        Color c = tile.Colors[i * tile.Colors.Length / cells];
                        if ((c.ToArgb() & 0xffffff) == 0) continue;
                        pen.Color = c;
                        g.DrawArc(pen, 126f, 26f, 148f, 148f, -90f + 360f * index / count, sweep);
                    }
                    brush.Color = Color.FromArgb(24, 26, 36);
                    g.FillEllipse(brush, 162, 62, 76, 76);
                    pen.Color = Color.FromArgb(52, 56, 72);
                    pen.Width = 1.5f;
                    g.DrawEllipse(pen, 162, 62, 76, 76);
                    break;
                }

                case DeviceShape.Ram:
                {
                    int sticks = Math.Max(1, Math.Min(8, tile.StickCount));
                    float topMargin = sticks == 1 ? 62f : sticks == 2 ? 22f : 12f;
                    float avail = VirtualH - topMargin * 2f;
                    float pitch = avail / sticks;
                    float stickH = Math.Min(74f, pitch * 0.84f);
                    float barH = Math.Max(8f, stickH * 0.30f);
                    int segs = tile.SingleZone ? 1 : Math.Min(24, Math.Max(1, tile.LedCount));
                    float segW = 340f / segs;
                    for (int s = 0; s < sticks; s++)
                    {
                        float y = topMargin + s * pitch + (pitch - stickH) * 0.5f;
                        if (glowPass)
                        {
                            // Match SetLeds: physical slot zero sits at the bottom.
                            int glowCount = Math.Min(10, Math.Max(8, segs));
                            float gStep = 340f / glowCount;
                            for (int i = 0; i < glowCount; i++)
                            {
                                int index = glowCount - 1 - i;
                                Color c = tile.Colors[index * tile.Colors.Length / glowCount];
                                DrawGlow(g, 30f + (i + 0.5f) * gStep, y + barH * 0.5f, 32f, c, 0.24f);
                            }
                            continue;
                        }
                        // Match SetLeds: physical slot zero sits at the bottom.
                        for (int slot = 0; slot < segs; slot++)
                        {
                            int index = segs - 1 - slot;
                            Color c = tile.Colors[index * tile.Colors.Length / segs];
                            if ((c.ToArgb() & 0xffffff) == 0) continue;
                            brush.Color = c;
                            g.FillRectangle(brush, 30f + slot * segW, y + 3f, segW + 0.6f, Math.Max(4f, barH - 5f));
                        }
                        // Subtle glass highlight across the diffuser bar
                        pen.Color = Color.FromArgb(40, 255, 255, 255);
                        pen.Width = 1f;
                        g.DrawRectangle(pen, 29f, y + 2f, 342f, Math.Max(5f, barH - 3f));
                    }
                    break;
                }

                case DeviceShape.Gpu:
                {
                    if (glowPass)
                    {
                        // Spread glow evenly along the full light bar even on single-zone GPUs.
                        const int glowCount = 12;
                        float glowStep = 300f / glowCount;
                        for (int i = 0; i < glowCount; i++)
                        {
                            Color gc = tile.Colors[i * tile.Colors.Length / glowCount];
                            DrawGlow(g, 50f + (i + 0.5f) * glowStep, 48f, 32f, gc, 0.24f);
                        }
                        break;
                    }
                    DrawBlades(g, 92f, 104f, 42f, (float)(spinAngle * 1.25));
                    DrawBlades(g, 200f, 104f, 42f, (float)(spinAngle * 1.25 + 20.0));
                    DrawBlades(g, 308f, 104f, 42f, (float)(spinAngle * 1.25 + 40.0));
                    int segs = tile.SingleZone ? 1 : Math.Min(20, Math.Max(1, tile.LedCount));
                    float segW = 300f / segs;
                    for (int i = 0; i < segs; i++)
                    {
                        Color c = tile.Colors[i * tile.Colors.Length / segs];
                        if ((c.ToArgb() & 0xffffff) == 0) continue;
                        brush.Color = c;
                        g.FillRectangle(brush, 50f + i * segW, 45f, segW + 0.6f, 7f);
                    }
                    break;
                }

                case DeviceShape.Motherboard:
                {
                    if (glowPass)
                    {
                        // Spread glow evenly along the full bottom light bar even for single-zone boards.
                        const int glowCount = 9;
                        float glowStep = 204f / glowCount;
                        for (int i = 0; i < glowCount; i++)
                        {
                            Color gc = tile.Colors[i * tile.Colors.Length / glowCount];
                            DrawGlow(g, 98f + (i + 0.5f) * glowStep, 176f, 28f, gc, 0.24f);
                        }
                        // Accent zone on rear I/O heatsink with distributed vertical glow.
                        Color mc = tile.Colors[0];
                        DrawGlow(g, 101f, 41f, 24f, mc, 0.24f);
                        DrawGlow(g, 101f, 56f, 24f, mc, 0.24f);
                        DrawGlow(g, 101f, 71f, 24f, mc, 0.24f);
                        break;
                    }
                    int segs = tile.SingleZone ? 1 : Math.Min(20, Math.Max(1, tile.LedCount));
                    float segW = 204f / segs;
                    for (int i = 0; i < segs; i++)
                    {
                        Color c = tile.Colors[i * tile.Colors.Length / segs];
                        if ((c.ToArgb() & 0xffffff) == 0) continue;
                        brush.Color = c;
                        g.FillRectangle(brush, 98f + i * segW, 173f, segW + 0.6f, 6f);
                    }
                    Color mainC = tile.Colors[0];
                    if ((mainC.ToArgb() & 0xffffff) != 0)
                    {
                        brush.Color = mainC;
                        g.FillRectangle(brush, 98f, 34f, 6f, 44f);
                    }
                    break;
                }

                case DeviceShape.Strip:
                {
                    int segs = stripPoints.Length;
                    if (glowPass)
                    {
                        for (int i = 0; i < segs; i += 2)
                        {
                            Color c = tile.Colors[i * tile.Colors.Length / segs];
                            PointF p = stripPoints[i];
                            DrawGlow(g, p.X, p.Y, 30f, c, 0.40f);
                        }
                        break;
                    }
                    for (int i = 0; i < segs; i++)
                    {
                        Color c = tile.Colors[i * tile.Colors.Length / segs];
                        if ((c.ToArgb() & 0xffffff) == 0) continue;
                        PointF p = stripPoints[i];
                        brush.Color = c;
                        g.FillEllipse(brush, p.X - 5.5f, p.Y - 5.5f, 11f, 11f);
                    }
                    break;
                }

                case DeviceShape.Keyboard:
                {
                    if (glowPass)
                    {
                        for (int gIdx = 0; gIdx < 10; gIdx++)
                        {
                            float gx = 44f + gIdx * 34f;
                            int ci = Math.Min(tile.Colors.Length - 1, gIdx * tile.Colors.Length / 10);
                            DrawGlow(g, gx, 94f, 44f, tile.Colors[ci], 0.24f);
                        }
                        break;
                    }
                    pen.Width = 1.6f;
                    for (int i = 0; i < kbKeyRects.Length; i++)
                    {
                        RectangleF r = kbKeyRects[i];
                        int ci = Math.Min(tile.Colors.Length - 1, Math.Max(0, (int)(kbKeyXs[i] * tile.Colors.Length)));
                        Color c = tile.Colors[ci];
                        brush.Color = Color.FromArgb(26, 28, 38);
                        g.FillRectangle(brush, r);
                        if ((c.ToArgb() & 0xffffff) != 0)
                        {
                            pen.Color = Color.FromArgb(220, c);
                            g.DrawRectangle(pen, r.X, r.Y, r.Width, r.Height);
                        }
                    }
                    break;
                }

                case DeviceShape.Mouse:
                {
                    if (glowPass)
                    {
                        for (int i = 0; i < 12; i++)
                        {
                            double a = (i / 11.0) * Math.PI;
                            Color c = tile.Colors[i * tile.Colors.Length / 12];
                            DrawGlow(g, 200f + 62f * (float)Math.Cos(a), 100f + 72f * (float)Math.Sin(a), 32f, c, 0.36f);
                        }
                        break;
                    }
                    // Redraw top mouse shell edge cleanly over underglow
                    brush.Color = Color.FromArgb(30, 33, 44);
                    g.FillEllipse(brush, 144, 14, 112, 172);
                    pen.Color = Color.FromArgb(62, 66, 82);
                    pen.Width = 2f;
                    g.DrawEllipse(pen, 144, 14, 112, 172);
                    g.DrawLine(pen, 200, 16, 200, 80);

                    Color wheel = tile.Colors[0];
                    Color palm = tile.Colors[tile.Colors.Length / 2];
                    if ((wheel.ToArgb() & 0xffffff) != 0)
                    {
                        brush.Color = wheel;
                        g.FillEllipse(brush, 194, 34, 12, 30);
                    }
                    if ((palm.ToArgb() & 0xffffff) != 0)
                    {
                        brush.Color = palm;
                        g.FillEllipse(brush, 184, 124, 32, 32);
                    }
                    break;
                }

                default:
                {
                    if (glowPass)
                    {
                        const int glowCount = 8;
                        float gStep = 248f / glowCount;
                        for (int i = 0; i < glowCount; i++)
                        {
                            Color gc = tile.Colors[i * tile.Colors.Length / glowCount];
                            DrawGlow(g, 76f + (i + 0.5f) * gStep, 100f, 28f, gc, 0.36f);
                        }
                        break;
                    }
                    int segs = tile.SingleZone ? 1 : Math.Min(24, Math.Max(1, tile.LedCount));
                    float segW = 248f / segs;
                    for (int i = 0; i < segs; i++)
                    {
                        Color c = tile.Colors[i * tile.Colors.Length / segs];
                        if ((c.ToArgb() & 0xffffff) == 0) continue;
                        brush.Color = c;
                        g.FillRectangle(brush, 76f + i * segW, 91f, segW + 0.6f, 18f);
                    }
                    break;
                }
            }
        }

        void DrawBlades(Graphics g, float x, float y, float radius, float angleDeg)
        {
            var state = g.Save();
            g.TranslateTransform(x, y);
            g.RotateTransform(angleDeg);
            float scale = radius / 64f;
            g.ScaleTransform(scale, scale);
            brush.Color = Color.FromArgb(72, 120, 128, 150);
            for (int i = 0; i < 9; i++)
            {
                g.FillPath(brush, bladePath);
                g.RotateTransform(40f);
            }
            g.Restore(state);

            float hub = radius * 0.27f;
            brush.Color = Color.FromArgb(35, 37, 49);
            g.FillEllipse(brush, x - hub, y - hub, hub * 2f, hub * 2f);
        }

        void DrawGlow(Graphics g, float cx, float cy, float radius, Color c, float alpha)
        {
            // Cache pre-scaled soft radial glow bitmaps per quantized color bucket matching
            // the surface DPI, and blit with an explicit pixel destination rectangle so GDI+
            // never rescales or offsets the sprite at high DPI.
            int maxCh = Math.Max(c.R, Math.Max(c.G, c.B));
            if (maxCh < 16 || alpha <= 0.01f) return;

            int rq = (c.R >> 5) << 5;
            int gq = (c.G >> 5) << 5;
            int bq = (c.B >> 5) << 5;
            int colorKey = (rq << 16) | (gq << 8) | bq;
            int screenRadius = Math.Max(4, ((int)Math.Round(radius * activeScale) + 1) / 2 * 2);
            int alphaBucket = Math.Max(1, Math.Min(4, (int)Math.Round(alpha * 10f)));
            var key = new GlowKey(colorKey, screenRadius, alphaBucket);

            Bitmap sprite;
            if (!glowCache.TryGetValue(key, out sprite))
            {
                if (glowCache.Count >= MaxGlowCache) ClearGlowCache();
                sprite = BuildColoredGlowSprite(screenRadius, Color.FromArgb(255, rq, gq, bq), alphaBucket / 10f, surfaceDpiX, surfaceDpiY);
                glowCache[key] = sprite;
            }
            int size = sprite.Width;
            int sx = (int)Math.Round(activeOffX + cx * activeScale) - screenRadius;
            int sy = (int)Math.Round(activeOffY + cy * activeScale) - screenRadius;
            g.DrawImage(sprite, new Rectangle(sx, sy, size, size), 0, 0, size, size, GraphicsUnit.Pixel);
        }

        static Bitmap BuildColoredGlowSprite(int radius, Color c, float alpha, float dpiX, float dpiY)
        {
            int size = radius * 2;
            var bmp = new Bitmap(size, size, PixelFormat.Format32bppPArgb);
            bmp.SetResolution(dpiX, dpiY);
            var rect = new Rectangle(0, 0, size, size);
            BitmapData data = bmp.LockBits(rect, ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
            try
            {
                int stride = data.Stride;
                var pixels = new byte[stride * size];
                float center = (size - 1) * 0.5f;
                float maxAlpha = Math.Min(1f, alpha * 0.85f);
                for (int y = 0; y < size; y++)
                {
                    float dy = (y - center) / radius;
                    float dy2 = dy * dy;
                    int row = y * stride;
                    for (int x = 0; x < size; x++)
                    {
                        float dx = (x - center) / radius;
                        float d2 = dx * dx + dy2;
                        if (d2 >= 1f) continue;
                        float f = 1f - (float)Math.Sqrt(d2);
                        int ai = (int)(maxAlpha * f * f * 255f);
                        if (ai <= 0) continue;
                        int idx = row + x * 4;
                        pixels[idx] = (byte)(c.B * ai / 255);
                        pixels[idx + 1] = (byte)(c.G * ai / 255);
                        pixels[idx + 2] = (byte)(c.R * ai / 255);
                        pixels[idx + 3] = (byte)ai;
                    }
                }
                System.Runtime.InteropServices.Marshal.Copy(pixels, 0, data.Scan0, pixels.Length);
            }
            finally { bmp.UnlockBits(data); }
            return bmp;
        }

        void FillRounded(Graphics g, float x, float y, float w, float h, float r, Color fill, Color stroke, float strokeWidth)
        {
            using (var path = LumosTheme.CreateRoundedPath(new RectangleF(x, y, w, h), r * 2f))
            {
                brush.Color = fill;
                g.FillPath(brush, path);
                if (!stroke.IsEmpty)
                {
                    pen.Color = stroke;
                    pen.Width = strokeWidth;
                    g.DrawPath(pen, path);
                }
            }
        }

        static GraphicsPath BuildBladePath()
        {
            var path = new GraphicsPath();
            float r = 64f;
            path.AddBezier(r * 0.25f, 0f, r * 0.45f, -r * 0.35f, r * 0.72f, -r * 0.45f, r, -r * 0.12f);
            path.AddBezier(r, -r * 0.12f, r * 0.8f, r * 0.08f, r * 0.5f, r * 0.14f, r * 0.28f, r * 0.14f);
            path.CloseFigure();
            return path;
        }

        static PointF[] BuildStripPoints(int count)
        {
            var pts = new PointF[count];
            for (int i = 0; i < count; i++)
            {
                float u = i / (float)(count - 1);
                pts[i] = new PointF(24f + u * 352f, 100f + (float)Math.Sin(u * Math.PI * 2.0) * 48f);
            }
            return pts;
        }

        static PointF[] BuildStripCurve(int count)
        {
            return BuildStripPoints(count);
        }

        static RectangleF[] BuildKeyboardRects()
        {
            var list = new List<RectangleF>();
            int[] rows = { 14, 13, 12, 11 };
            for (int r = 0; r < rows.Length; r++)
            {
                int n = rows[r];
                float w = (336f - r * 14f) / n;
                for (int c = 0; c < n; c++)
                {
                    float x = 32f + r * 7f + c * w;
                    float y = 46f + r * 23f;
                    list.Add(new RectangleF(x + 1.5f, y, w - 3f, 18f));
                }
            }
            // Bottom modifier + spacebar row
            list.Add(new RectangleF(46f, 140f, 40f, 17f));
            list.Add(new RectangleF(92f, 140f, 40f, 17f));
            list.Add(new RectangleF(138f, 140f, 124f, 17f));
            list.Add(new RectangleF(268f, 140f, 40f, 17f));
            list.Add(new RectangleF(314f, 140f, 40f, 17f));
            return list.ToArray();
        }

        static float[] BuildKeyboardXs()
        {
            var rects = BuildKeyboardRects();
            var xs = new float[rects.Length];
            for (int i = 0; i < rects.Length; i++) xs[i] = (rects[i].X + rects[i].Width * 0.5f) / 400f;
            return xs;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                timer.Dispose();
                if (staticLayer != null) staticLayer.Dispose();
                for (int i = 0; i < tiles.Count; i++)
                    if (tiles[i].GlowLayer != null) { tiles[i].GlowLayer.Dispose(); tiles[i].GlowLayer = null; }
                ClearGlowCache();
                tileTips.Dispose();
                bladePath.Dispose();
                brush.Dispose();
                pen.Dispose();
                nameFont.Dispose();
                metaFont.Dispose();
                emptyTitleFont.Dispose();
                emptyBodyFont.Dispose();
                gpuSampler.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
