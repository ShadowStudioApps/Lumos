using System;
using System.Collections.Generic;
using System.Threading;

namespace Prism
{
    // Each worker owns its device until Off and Dispose have both returned.
    // Never abort a native call or reuse its connection after a timeout.
    sealed class PowerOff
    {
        readonly IDevice device;
        readonly Thread writer;
        readonly Thread worker;
        volatile string name = "device";
        public volatile string EntryId;
        volatile string status = "timed out";

        PowerOff(IDevice device, Thread writer)
        {
            this.device = device;
            this.writer = writer;
            worker = new Thread(Run) { IsBackground = true };
        }

        public bool Busy { get { return worker.IsAlive; } }
        public string Result { get { return name + ": " + status; } }

        void Run()
        {
            try
            {
                // Even metadata access lives on the worker, never on the shutdown thread.
                try { EntryId = device.Entry.Id; name = device.Name; }
                catch (Exception) { } // A missing label must not prevent Off.
                if (writer != null) writer.Join();
                var openRgb = device as OpenRgbBridge.Device;
                if (openRgb != null) openRgb.Blackout();
                else device.Off();
                status = "off";
            }
            catch (Exception ex) { status = "failed: " + ex.Message; }
            finally
            {
                try
                {
                    var lampArray = device as LampArrayDriver.Device;
                    if (lampArray != null) lampArray.CloseForPowerDown();
                    else device.Dispose();
                }
                catch (Exception ex) { status += ", close failed: " + ex.Message; }
            }
        }

        public static PowerOff[] Start(EffectEngine engine, List<IDevice> devices)
        {
            bool stopped = engine.Stop();
            var jobs = new PowerOff[devices.Count];
            for (int i = 0; i < jobs.Length; i++)
            {
                var device = devices[i];
                jobs[i] = new PowerOff(device, stopped ? null : engine.WriterFor(device));
            }
            devices.Clear();
            foreach (var job in jobs) job.worker.Start();
            return jobs;
        }

        public static string Wait(PowerOff[] jobs, int milliseconds)
        {
            var elapsed = System.Diagnostics.Stopwatch.StartNew();
            var results = new List<string>();
            foreach (var job in jobs)
            {
                job.worker.Join(Math.Max(0, milliseconds - (int)elapsed.ElapsedMilliseconds));
                results.Add(job.Result);
            }
            return jobs.Length == 0 ? "no devices" : string.Join("; ", results).Replace('\r', ' ').Replace('\n', ' ');
        }
    }
}
