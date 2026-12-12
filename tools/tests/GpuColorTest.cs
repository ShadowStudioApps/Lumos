using System;
using System.Threading;
using Prism;

// One-time GPU test: static red for 5 seconds, then static white. Nothing is saved to the card.
static class GpuColorTest
{
    static int Main()
    {
        var gpu = GpuFusion.Open();
        if (gpu == null) { Console.WriteLine("No supported GPU controller found."); return 1; }
        Console.WriteLine("GPU: " + gpu.Name);
        Console.WriteLine("Static red for 5 seconds...");
        gpu.Set(Effect.Static, 255, 0, 0, 255, 5);
        Thread.Sleep(5000);
        Console.WriteLine("Static white.");
        gpu.Set(Effect.Static, 255, 255, 255, 255, 5);
        return 0;
    }
}
