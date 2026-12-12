using System;
using System.Threading;
using Prism;

// Sends a different static color to GPU lighting zones 0-3 (red, green, blue, white) and
// holds 15 s. Mode packets only, no save command.
static class GpuZoneTest
{
    static void Main()
    {
        foreach (var g in NvI2c.EnumerateGpus())
        {
            if (g.Vendor != 0x10DE || g.Device != 0x2C05 || g.SubVendor != 0x1458 || g.SubDevice != 0x4182) continue;
            var q = new byte[64]; q[0] = 0x10; q[1] = 0x01;
            NvI2c.Write(g, 0x75, q);
            byte[] r = NvI2c.Read(g, 0x75, 4);
            Console.WriteLine("detect " + BitConverter.ToString(r));
            if (!(r[0] == 1 && r[2] == 1)) return;
            byte[][] colors = { new byte[] { 255, 0, 0 }, new byte[] { 0, 255, 0 }, new byte[] { 0, 0, 255 }, new byte[] { 255, 255, 255 } };
            for (int z = 0; z < 4; z++)
            {
                var p = new byte[64];
                p[0] = 0x12; p[1] = 0x01; p[2] = 0x01; p[3] = 0x03; p[4] = 10;
                p[5] = colors[z][0]; p[6] = colors[z][1]; p[7] = colors[z][2];
                p[9] = (byte)z;
                try { NvI2c.Write(g, 0x75, p); Console.WriteLine("zone " + z + " ok"); }
                catch (Exception ex) { Console.WriteLine("zone " + z + " failed: " + ex.Message); }
                Thread.Sleep(50);
            }
            Thread.Sleep(15000);
            Console.WriteLine("done");
        }
    }
}
