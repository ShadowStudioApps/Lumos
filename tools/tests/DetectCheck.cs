using System;
using System.Collections.Generic;
using Prism;

// Detection check: loads the device database and drivers and lists what is found. Sends only
// the identification queries the drivers use; no colors.
static class DetectCheck
{
    static void Main()
    {
        PawnSmbus.Report = Console.WriteLine;
        NvI2c.Report = Console.WriteLine;
        var problems = new List<string>();
        var entries = DeviceDatabase.Load(problems);
        var drivers = DriverRegistry.Load(problems);
        Console.WriteLine("entries={0} drivers={1}", entries.Count, drivers.Count);
        var ctx = new DetectContext();
        Console.WriteLine("admin=" + ctx.IsAdmin);
        foreach (var e in entries)
        {
            if (e.Status == DeviceStatus.Experimental) { Console.WriteLine("skip experimental " + e.Id); continue; }
            IDriver d;
            if (!drivers.TryGetValue(e.Driver, out d)) { Console.WriteLine("no driver " + e.Driver); continue; }
            try
            {
                foreach (var dev in d.Detect(e, ctx)) { Console.WriteLine("FOUND {0} [{1}] {2}", dev.Name, dev.Key, dev.Detail); dev.Dispose(); }
            }
            catch (Exception ex) { Console.WriteLine("ERROR " + e.Id + ": " + ex.Message); }
        }
        foreach (var p in problems) Console.WriteLine("problem: " + p);
    }
}
