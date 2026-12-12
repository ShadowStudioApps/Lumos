using System;
using Prism;
static class InfoDump
{
    static void Main()
    {
        foreach (var info in HidDevice.Enumerate(0x048D, 0x5711))
        {
            if (info.UsagePage != 0xFF89 || info.Usage != 0xCC) continue;
            using (var d = HidDevice.Open(info))
            {
                var p = new byte[64]; p[0] = 0xCC; p[1] = 0x60;
                d.SetFeature(p);
                byte[] r = d.GetFeature(0xCC);
                Console.WriteLine(BitConverter.ToString(r));
            }
        }
    }
}
