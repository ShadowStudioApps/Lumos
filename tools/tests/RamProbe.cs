using System;
using System.IO;
using Prism;

// RAM probe, READ ONLY: on each PIIX4 port, does a plain "receive byte" read (no command,
// nothing written) at the SPD hub addresses 0x50-0x57 and the Kingston RGB addresses 0x60-0x67,
// and reports which addresses answer. It sends no write to any device.
static class RamProbe
{
    static int Main()
    {
        string module = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"..\modules\SmbusPIIX4.bin");
        bool scanKingston = RamFury.CanProbe(RamFury.ReadMemoryManufacturers);
        if (!scanKingston) Console.WriteLine("Skipping Kingston RGB addresses: Windows did not confirm a Kingston module.");
        int[] addressGroups = scanKingston ? new[] { 0x50, 0x60 } : new[] { 0x50 };
        using (var bus = PawnSmbus.Open(module))
        {
            Console.WriteLine("PawnIO SMBus: " + bus.Identity);
            for (int port = 0; port <= 1; port++)
            {
                Console.WriteLine("Port " + port + ":");
                foreach (int start in addressGroups)
                {
                    for (int a = start; a < start + 8; a++)
                    {
                        try
                        {
                            ulong[] r = bus.Transfer(port, (byte)a, true, 0, PawnSmbus.ProtoByte);
                            Console.WriteLine("  0x{0:X2} answers: {1:X} {2:X}", a, r[0], r[1]);
                        }
                        catch (Exception ex)
                        {
                            Console.WriteLine("  0x{0:X2} error: {1}", a, ex.Message);
                        }
                    }
                }
            }
        }
        return 0;
    }
}
