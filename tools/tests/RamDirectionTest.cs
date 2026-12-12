using System;
using System.Threading;
using Prism;

// Direction values 0x02 and 0x03 on the memory rainbow, 10 s each after a 2 s dark gap,
// then back to Prism's setting (direction 0x01, speed 1, 15%).
static class RamDirectionTest
{
    static void Main()
    {
        RamFury ram = RamFury.Open(AppDomain.CurrentDomain.BaseDirectory + "SmbusPIIX4.bin");
        if (ram == null) { Console.WriteLine("no FURY"); return; }
        using (ram)
        {
            foreach (byte dir in new byte[] { 0x02, 0x03 })
            {
                ram.Off();
                Thread.Sleep(2000);
                ram.Set(Effect.Wave, 255, 255, 255, 38, 1, dir);
                Console.WriteLine("direction " + dir + " at " + DateTime.Now.ToString("HH:mm:ss"));
                Thread.Sleep(10000);
            }
            ram.Set(Effect.Wave, 255, 255, 255, 38, 1, 0x01);
            Console.WriteLine("restored");
        }
    }
}
