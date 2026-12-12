using System;
using Prism;

// GPU probe: lists NVIDIA GPUs, then sends only the identification query (10 01) to the
// Gigabyte RGB controller at 0x75 and prints the 4-byte reply. It changes no colors.
static class GpuProbe
{
    static void Main()
    {
        foreach (var gpu in NvI2c.EnumerateGpus())
        {
            Console.WriteLine("GPU " + gpu);
            if (gpu.Vendor != 0x10DE || gpu.SubVendor != 0x1458) continue;
            var q = new byte[64];
            q[0] = 0x10; q[1] = 0x01;
            NvI2c.Write(gpu, 0x75, q);
            byte[] r = NvI2c.Read(gpu, 0x75, 4);
            Console.WriteLine("Reply at 0x75: " + BitConverter.ToString(r));
            bool ok = r[0] == 0x01 && (r[1] == 0x01 || r[1] == 0x02) && r[2] == 0x01;
            Console.WriteLine(ok ? "Gigabyte RGB Fusion 2 (RTX 50) controller confirmed." : "Unexpected reply: controller not confirmed.");
        }
    }
}
