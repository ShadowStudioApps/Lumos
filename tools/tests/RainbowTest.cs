using System;
using System.Diagnostics;
using System.Threading;
using Prism;

// 20-second per-LED rainbow on both ARGB headers (32 LEDs each), with the board's own
// zones following the same hue, exactly like the effect engine. Then hands the headers back.
static class RainbowTest
{
    static void Main()
    {
        Fusion2 ctl = Fusion2.Open();
        if (ctl == null) { Console.WriteLine("no controller"); return; }
        using (ctl)
        {
            const int n = 32;
            ctl.EnterDirect(n, n);
            var clock = Stopwatch.StartNew();
            int frames = 0;
            while (clock.Elapsed.TotalSeconds < 20)
            {
                double t = clock.Elapsed.TotalSeconds / 4.0;
                var strip = new byte[n * 3];
                for (int j = 0; j < n; j++)
                {
                    var c = ColorMath.FromHsv((j / (double)n - t) * 360, 1, 1);
                    strip[j * 3] = c.R; strip[j * 3 + 1] = c.G; strip[j * 3 + 2] = c.B;
                }
                var m = ColorMath.FromHsv(-t * 360, 1, 1);
                ctl.SetZonesStatic(m.R, m.G, m.B);
                ctl.SetStrip(0, strip);
                ctl.SetStrip(1, strip);
                frames++;
                Thread.Sleep(33);
            }
            Console.WriteLine("frames=" + frames);
            ctl.ExitDirect();
        }
    }
}
