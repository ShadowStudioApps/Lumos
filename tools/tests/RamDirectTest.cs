using System;
using System.Diagnostics;
using System.Threading;
using Prism;

// RAM per-LED speed test: a moving rainbow along each stick (12 LEDs) for 12 s, streamed
// as fast as the bus allows; prints frames per second and errors. Then Prism takes over.
static class RamDirectTest
{
    static void Main()
    {
        RamFury ram = RamFury.Open(AppDomain.CurrentDomain.BaseDirectory + "SmbusPIIX4.bin");
        if (ram == null) { Console.WriteLine("no FURY"); return; }
        using (ram)
        {
            int frames = 0, errors = 0;
            var clock = Stopwatch.StartNew();
            while (clock.Elapsed.TotalSeconds < 12)
            {
                double t = clock.Elapsed.TotalSeconds / 4.0;
                var sticks = new byte[ram.Addresses.Count][];
                for (int k = 0; k < sticks.Length; k++)
                {
                    sticks[k] = new byte[RamFury.LedsPerStick * 3];
                    for (int i = 0; i < RamFury.LedsPerStick; i++)
                    {
                        var c = ColorMath.FromHsv((i / (double)RamFury.LedsPerStick - t) * 360, 1, 1);
                        sticks[k][i * 3] = c.R; sticks[k][i * 3 + 1] = c.G; sticks[k][i * 3 + 2] = c.B;
                    }
                }
                try { ram.SetDirect(sticks); frames++; }
                catch (Exception ex) { errors++; Console.WriteLine("error: " + ex.Message); Thread.Sleep(200); }
            }
            Console.WriteLine("frames={0} fps={1:0.0} errors={2}", frames, frames / clock.Elapsed.TotalSeconds, errors);
        }
    }
}
