using System;
using System.Threading;
using Prism;

// Samples GPU temperature five times and prints a Rainbow wave frame. Read only.
static class InputCheck
{
    static void Main()
    {
        using (var s = new EffectInputSampler(EffectInputs.GpuTemperature))
        {
            for (int i = 0; i < 5; i++)
            {
                var f = new EffectFrame();
                s.Fill(f);
                Console.WriteLine("gpuTemp={0}", f.GpuTemperature);
                Thread.Sleep(1100);
            }
        }
        var fx = new RainbowSyncEffect();
        var fr = new EffectFrame { Seconds = 1.5, Speed = 5 };
        for (int d = 0; d < 3; d++) { var c = fx.ColorFor(fr, d, 3); Console.WriteLine("rainbow dev{0} = #{1:X2}{2:X2}{3:X2}", d, c.R, c.G, c.B); }
    }
}
