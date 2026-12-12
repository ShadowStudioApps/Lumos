using System;
using System.IO;
using System.Threading;
using Prism;

// RAM diagnostic: prints the raw signature words at every answering 0x60-0x67 address
// (inside begin/end, as the vendor flow does), then cycles red, green, blue, white on the
// confirmed sticks, 4 seconds each.
static class RamColorTest
{
    static int Main()
    {
        string module = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"..\modules\SmbusPIIX4.bin");
        using (var ram = RamFury.Open(module))
        {
            if (ram == null) { Console.WriteLine("No FURY controller confirmed; no colors written."); return 1; }
            foreach (byte a in ram.Addresses) Console.WriteLine("FURY confirmed at 0x{0:X2}", a);
            var steps = new[] { new byte[] { 255, 0, 0 }, new byte[] { 0, 255, 0 }, new byte[] { 0, 0, 255 }, new byte[] { 255, 255, 255 } };
            var names = new[] { "red", "green", "blue", "white" };
            for (int i = 0; i < steps.Length; i++)
            {
                Console.WriteLine(DateTime.Now.ToString("HH:mm:ss") + " " + names[i]);
                ram.Set(Effect.Static, steps[i][0], steps[i][1], steps[i][2], 255, 5);
                if (i < steps.Length - 1) Thread.Sleep(4000);
            }
        }
        return 0;
    }
}
