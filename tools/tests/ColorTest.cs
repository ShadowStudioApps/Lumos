using System;
using System.Threading;
using Prism;

// One-time hardware test: static red for 5 seconds, then static white.
// Nothing is saved to the board's flash; a reboot restores the previous lighting.
static class ColorTest
{
    static int Main()
    {
        using (var ctl = Fusion2.Open())
        {
            if (ctl == null) { Console.WriteLine("No RGB Fusion 2 controller found."); return 1; }
            Console.WriteLine("Controller: {0} (fw {1})", ctl.Name, ctl.Firmware);
            Console.WriteLine("Static red for 5 seconds...");
            ctl.SetAll(Effect.Static, 255, 0, 0, 255, 0);
            Thread.Sleep(5000);
            Console.WriteLine("Static white.");
            ctl.SetAll(Effect.Static, 255, 255, 255, 255, 0);
        }
        return 0;
    }
}
