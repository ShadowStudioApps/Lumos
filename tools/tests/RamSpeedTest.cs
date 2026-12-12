using System;
using System.Threading;
using Prism;

// RAM speed calibration: runs the memory's built-in rainbow at raw speeds 12, 16, 24 and 32 for
// 12 s each, with a 2 s dark gap before each, then restores Prism's setting (speed 1, 15%).
static class RamSpeedTest
{
    static void Main()
    {
        RamFury ram = RamFury.Open(AppDomain.CurrentDomain.BaseDirectory + "SmbusPIIX4.bin");
        if (ram == null) { Console.WriteLine("no FURY"); return; }
        using (ram)
        {
            foreach (byte sp in new byte[] { 12, 16, 24, 32 })
            {
                ram.Off();
                Thread.Sleep(2000);
                ram.Set(Effect.Wave, 255, 255, 255, 38, sp, 0x02);
                Console.WriteLine("speed " + sp + " at " + DateTime.Now.ToString("HH:mm:ss"));
                Thread.Sleep(12000);
            }
            ram.Set(Effect.Wave, 255, 255, 255, 38, 1);
            Console.WriteLine("restored");
        }
    }
}

