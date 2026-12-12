using System;
using System.IO;
using System.Threading;
using Prism;

// Color check across all parts: red, green, blue for 5 s each at full brightness,
// then the board and GPU go back to orange and the RAM to white.
static class AllColorTest
{
    static int Main()
    {
        string module = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"..\modules\SmbusPIIX4.bin");
        Fusion2 board = null; GpuFusion gpu = null; RamFury ram = null;
        try { board = Fusion2.Open(); } catch (Exception ex) { Console.WriteLine("Board: " + ex.Message); }
        try { gpu = GpuFusion.Open(); } catch (Exception ex) { Console.WriteLine("GPU: " + ex.Message); }
        try { ram = RamFury.Open(module); } catch (Exception ex) { Console.WriteLine("RAM: " + ex.Message); }
        Console.WriteLine("Board={0} GPU={1} RAM={2}", board != null, gpu != null, ram != null ? ram.Addresses.Count + " stick(s)" : "none");

        var steps = new[] { new byte[] { 255, 0, 0 }, new byte[] { 0, 255, 0 }, new byte[] { 0, 0, 255 } };
        var names = new[] { "red", "green", "blue" };
        for (int i = 0; i < steps.Length; i++)
        {
            byte r = steps[i][0], g = steps[i][1], b = steps[i][2];
            Console.WriteLine(DateTime.Now.ToString("HH:mm:ss") + " " + names[i]);
            if (board != null) board.SetAll(Effect.Static, r, g, b, 255, 0);
            if (gpu != null) gpu.Set(Effect.Static, r, g, b, 255, 0);
            if (ram != null) ram.Set(Effect.Static, r, g, b, 255, 0);
            Thread.Sleep(5000);
        }

        // Restore: board and GPU to orange, RAM to white.
        byte sr = 0xFF, sg = 0x80, sb = 0x40; byte sbright = 255;
        Console.WriteLine(DateTime.Now.ToString("HH:mm:ss") + " restore");
        if (board != null) board.SetAll(Effect.Static, sr, sg, sb, sbright, 0);
        if (gpu != null) gpu.Set(Effect.Static, sr, sg, sb, sbright, 0);
        if (ram != null) ram.Set(Effect.Static, 255, 255, 255, 255, 0);
        if (ram != null) ram.Dispose();
        if (board != null) board.Dispose();
        return 0;
    }
}
