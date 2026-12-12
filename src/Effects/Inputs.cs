using System;

namespace Prism
{
    // Samples GPU temperature once per second for effects that request it.
    sealed class EffectInputSampler : IDisposable
    {
        readonly EffectInputs wanted;
        DateTime nextTemp = DateTime.MinValue;
        float temperature = float.NaN;
        NvGpu gpu;
        bool gpuLooked;

        public EffectInputSampler(EffectInputs wanted)
        {
            this.wanted = wanted;
        }

        public void Fill(EffectFrame f)
        {
            DateTime now = DateTime.UtcNow;
            if ((wanted & EffectInputs.GpuTemperature) != 0 && now >= nextTemp)
            {
                nextTemp = now.AddSeconds(1);
                temperature = ReadGpuTemperature();
            }
            f.GpuTemperature = temperature;
        }

        float ReadGpuTemperature()
        {
            try
            {
                if (!gpuLooked)
                {
                    gpuLooked = true;
                    var list = NvI2c.EnumerateGpus();
                    gpu = list.Count > 0 ? list[0] : null;
                }
                return gpu == null ? float.NaN : NvI2c.Temperature(gpu);
            }
            catch
            {
                return float.NaN; // no NVIDIA driver
            }
        }

        public void Dispose() { }
    }
}
