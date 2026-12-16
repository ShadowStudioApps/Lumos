using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace Prism
{
    sealed class PowerOffCheck : IDriver
    {
        public string Id { get { return "power-test"; } }
        public string Description { get { return "Test only"; } }
        public bool NeedsAdministrator { get { return false; } }

        sealed class Fake : IDevice
        {
            public DeviceEntry Entry { get; set; }
            public string Name { get { return Entry.Id; } }
            public string Key { get { return Name; } }
            public string Detail { get { return "fake"; } }
            public int MaxFps { get { return 30; } }
            public volatile bool Wrote, Closed, LateWrite, Writing;
            public int OffCalls;
            public ManualResetEvent Gate;

            public void Set(Effect effect, byte r, byte g, byte b, byte brightness, int speed)
            {
                SetColor(r, g, b);
            }

            public void SetColor(byte r, byte g, byte b)
            {
                Writing = true;
                Wrote = true;
                if (Name == "writer") Gate.WaitOne(6000);
                if (OffCalls != 0 || Closed) LateWrite = true;
                Writing = false;
            }

            public void Off()
            {
                Interlocked.Increment(ref OffCalls);
                if (Writing || Closed) LateWrite = true;
                if (Name == "fail") throw new IOException("fake failure");
                if (Name == "hang") Gate.WaitOne(6000);
            }

            public void Dispose() { Closed = true; }
        }

        readonly Dictionary<string, Fake> found = new Dictionary<string, Fake>();
        readonly ManualResetEvent release = new ManualResetEvent(false);

        public IEnumerable<IDevice> Detect(DeviceEntry entry, DetectContext context)
        {
            var fake = new Fake { Entry = entry, Gate = release };
            found[entry.Id] = fake;
            yield return fake;
        }

        public static void Run(Action<bool, string> check)
        {
            if (!LumosData.IsTest) throw new InvalidOperationException("Isolated profile required");
            var settings = Settings.Load();
            settings.OffOnPowerDown = false;
            settings.Save();
            check(!Settings.Load().OffOnPowerDown, "shutdown switch persists disabled");
            settings.OffOnPowerDown = true;
            settings.SoftwareEffect = "color-cycle";
            settings.Brightness = 43;
            settings.Save();
            check(Settings.Load().OffOnPowerDown, "shutdown switch persists enabled");

            var driver = new PowerOffCheck();
            string[] entries = Array.ConvertAll(new[] { "hang", "fail", "writer", "ok" }, id =>
                "{\"id\":\"" + id + "\",\"driver\":\"power-test\",\"status\":\"verified\"}");
            File.WriteAllText(DeviceDatabase.UserFile, "{\"devices\":[" + string.Join(",", entries) + "]}");
            using (var lighting = new LightingService(false))
            {
                lighting.Plugins.Drivers.Clear();
                lighting.Plugins.Drivers.Add(driver.Id, driver);
                lighting.Apply(settings);
                var ok = driver.found["ok"];
                var fail = driver.found["fail"];
                var hang = driver.found["hang"];
                var writer = driver.found["writer"];
                try
                {
                    check(SpinWait.SpinUntil(() => ok.Wrote && writer.Wrote, 2000), "off sequence starts with active writers");
                    var timer = Stopwatch.StartNew();
                    lighting.PowerDown("Test shutdown");
                    timer.Stop();
                    check(timer.ElapsedMilliseconds < 2700 && hang.OffCalls == 1 && !hang.Closed,
                        "shutdown bounded with hanging Off and writer (" + timer.ElapsedMilliseconds + " ms)");
                    check(ok.OffCalls == 1 && ok.Closed && fail.OffCalls == 1 && fail.Closed,
                        "off sequence isolates failures and timeouts");
                    check(!ok.LateWrite && writer.OffCalls == 0 && !writer.Closed, "off sequence waits for each writer");
                    check(!lighting.Apply(settings) && lighting.Devices.Count == 0, "shutdown blocks reapply");
                    string log = Log.RecentLines(1);
                    check(log.Contains("hang: timed out") && log.Contains("fail: failed: fake failure") &&
                        log.Contains("ok: off") && log.Contains("writer: timed out"), "shutdown logs outcomes together");
                    lighting.Resume();
                    lighting.Apply(settings);
                    var restored = driver.found["ok"];
                    check(restored != ok && SpinWait.SpinUntil(() => restored.Wrote, 1500) &&
                        driver.found["hang"] == hang && driver.found["writer"] == writer,
                        "cancelled shutdown restores healthy devices while blocked connections stay isolated");
                }
                finally { driver.release.Set(); }
                check(SpinWait.SpinUntil(() => writer.Closed && hang.Closed, 1500) &&
                    writer.OffCalls == 1 && !writer.LateWrite && !ok.LateWrite, "off sequence finishes safely after blocked writer");
                check(SpinWait.SpinUntil(delegate
                {
                    lighting.Redetect();
                    lighting.Apply(settings);
                    return driver.found["hang"] != hang && driver.found["writer"] != writer;
                }, 1500), "shutdown timeouts reconnect after workers exit");
                var saved = Settings.Load();
                check(!saved.Off && saved.SoftwareEffect == "color-cycle" && saved.Brightness == 43 &&
                    !settings.Off && settings.Brightness == 43, "shutdown preserves saved and active lighting");

                settings.SoftwareEffect = "";
                settings.ExcludedDevices.AddRange(new[] { "hang", "fail", "writer" });
                lighting.Redetect();
                lighting.Apply(settings);
                var single = driver.found["ok"];
                lighting.PowerDown("Test sleep");
                lighting.PowerDown("Duplicate notification");
                check(single.Wrote && single.Closed && single.OffCalls == 1 && !single.LateWrite,
                    "off sequence darkens static devices exactly once");
                lighting.Resume();
                lighting.Apply(settings);
                check(driver.found["ok"] != single && driver.found["ok"].Wrote,
                    "static lighting returns after sleep");
            }
            driver.release.Dispose();
        }
    }
}
