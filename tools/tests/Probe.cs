using System;
using System.Text;
using Prism;

// Probe: lists the ITE (048D) HID collections, then sends only the info query (CC 60)
// to the lighting collection and prints the reply. It changes no colors or settings.
static class Probe
{
    static void Main()
    {
        var list = HidDevice.Enumerate(0x048D, 0);
        if (list.Count == 0) { Console.WriteLine("No ITE (048D) HID device found."); return; }
        HidDeviceInfo target = null;
        foreach (var d in list)
        {
            Console.WriteLine(d);
            if (d.UsagePage == 0xFF89 && d.Usage == 0xCC) target = d;
        }
        if (target == null) { Console.WriteLine("Lighting collection (FF89/CC) not found."); return; }

        using (var dev = HidDevice.Open(target))
        {
            var q = new byte[64];
            q[0] = 0xCC; q[1] = 0x60;
            dev.SetFeature(q);
            byte[] r = dev.GetFeature(0xCC);
            Console.WriteLine("Raw: " + BitConverter.ToString(r));
            Console.WriteLine("Product byte: 0x{0:X2}  device_num: {1}  strip_detect: {2}", r[1], r[2], r[3]);
            Console.WriteLine("Firmware: {0}.{1}.{2}.{3}", r[4], r[5], r[6], r[7]);
            Console.WriteLine("ARGB count codes: {0:X2} {1:X2} {2:X2}  support flags: 0x{3:X2}", r[8], r[9], r[10], r[11]);
            Console.WriteLine("Name: " + Encoding.ASCII.GetString(r, 12, 28).TrimEnd('\0', ' '));
            Console.WriteLine("Mainboard calibration: " + BitConverter.ToString(r, 52, 4));
            Console.WriteLine("Chip id: 0x{0:X8}", BitConverter.ToUInt32(r, 56));
        }
    }
}
