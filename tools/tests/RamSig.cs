using System;
using System.IO;
using Prism;

// Prints the raw FURY signature words at 0x61 and 0x63 (begin, reads of regs 1-4 and 6, end).
static class RamSig
{
    static void Main()
    {
        string module = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"..\modules\SmbusPIIX4.bin");
        using (var ram = RamFury.Open(module))
        {
            if (ram == null) Console.WriteLine("Open: none confirmed");
            else foreach (byte a in ram.Addresses) Console.WriteLine("Open confirmed 0x{0:X2}", a);
            if (ram == null) return;
            foreach (byte a in new byte[] { 0x61, 0x63 })
                for (int t = 0; t < 3; t++)
                    Console.WriteLine("0x{0:X2} try {1}: sig={2}", a, t + 1, ram.Signature(a) ?? "(read error)");
        }
    }
}
