using System;
using System.Diagnostics;
using System.Threading;
using Prism;

// Finds which ARGB header the fans are on: each header in turn shows a moving rainbow for
// 7 seconds while the others are dark and the board's own LEDs stay dim white.
static class HeaderTest
{
    static void Main()
    {
        Fusion2 ctl = Fusion2.Open();
        if (ctl == null) { Console.WriteLine("no controller"); return; }
        using (ctl)
        {
            const int n = 48;
            ctl.EnterDirect(new[] { n, n, n, n });
            ctl.SetZonesStatic(40, 40, 40);
            var dark = new byte[n * 3];
            for (int h = 0; h < Fusion2.Headers; h++)
            {
                Console.WriteLine("header " + (h + 1));
                var clock = Stopwatch.StartNew();
                while (clock.Elapsed.TotalSeconds < 7)
                {
                    double t = clock.Elapsed.TotalSeconds / 3.0;
                    var strip = new byte[n * 3];
                    for (int j = 0; j < n; j++)
                    {
                        var c = ColorMath.FromHsv((j / 16.0 - t) * 360, 1, 1);
                        strip[j * 3] = c.R; strip[j * 3 + 1] = c.G; strip[j * 3 + 2] = c.B;
                    }
                    for (int k = 0; k < Fusion2.Headers; k++) ctl.SetStrip(k, k == h ? strip : dark);
                    Thread.Sleep(40);
                }
            }
            ctl.ExitDirect();
        }
    }
}
