using System;
using System.Text.RegularExpressions;

namespace Prism
{
    static class ProblemReport
    {
        internal static string Create(string deviceReport, bool includeLog)
        {
            if (includeLog)
                deviceReport = "Windows build " + Program.WindowsBuild() + "\r\n" + deviceReport +
                    "\r\n[Recent log]\r\n" + Log.RecentLines(200);
            return Sanitize(deviceReport, Environment.UserName, Environment.MachineName);
        }

        internal static string Sanitize(string text, string user, string machine)
        {
            const RegexOptions options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
            // Card details and log lines can contain free-form driver or Windows errors.
            const string fields = @"(?:i?serial(?:[ _-]*(?:number|no\.?))?|s/n|sn|(?:user|account|computer|machine)[ _-]*name|user|pnp[ _-]*device[ _-]*id|device[ _-]*(?:instance[ _-]*(?:id|path)|interface[ _-]*path))";
            text = Regex.Replace(text, @"(?<![\p{L}\p{N}_])(" + fields + @"[""']?[ \t]*[:=#][ \t]*)(?:""(?:\\[^\r\n]|[^""\\\r\n])*""|[^\r\n|,;""<>]+)",
                "$1[redacted]", options);
            text = Regex.Replace(text, @"^([ \t]*(?:iSerialNumber|serial[ _-]*number)[ \t]+)[^\s:=#][^\r\n|]*",
                "$1[redacted]", options | RegexOptions.Multiline);

            // Strip the instance portion and interface GUID along with the raw path.
            // The scanner's separate model-level VID/PID and PCI IDs remain in the report.
            text = Regex.Replace(text, @"(?:[\\/]{2,}[?.][\\/]+|[\\/]\?\?[\\/]+)?\b[a-z][a-z0-9_-]*#[^#\s""<>|]+#[^\s""<>|,;\]]+",
                "[device instance]", options);
            const string buses = @"(?:USBSTOR|USB|HID|PCI|ACPI|DISPLAY|MONITOR|BTHENUM|BTHLEDEVICE|BTH|SCSI|STORAGE|ROOT|SWD|HDAUDIO|INTELAUDIO|IDE|UEFI|WPDBUSENUM)";
            text = Regex.Replace(text, @"\b" + buses + @"[\\/]+[^\\/\s""<>|,;]+[\\/]+[^\s""<>|,;\]]+",
                "[device instance]", options);
            // LampArray writer labels can contain a stable hash of the interface path.
            text = Regex.Replace(text, @"(\bLumos writer [^\s:#]+)#[a-f0-9]{32}\b", "$1#[device instance]", options);

            // Redact paths outside C:\Users too, including UNC, file URI and escaped forms.
            const string localRoot = @"(?:(?:file:[\\/]+)?(?:[\\/]{2,}[?.][\\/]+)?[a-z]:[\\/]+|(?:file:[\\/]+)?\\{2,}[^\\/\r\n""<>|]+[\\/]+|file:[\\/]{2,}(?:[^/\r\n""<>|]+/)?|(?<![:/])/(?:home|Users)/)";
            text = Regex.Replace(text, @"(?<![\p{L}\p{N}_])" + localRoot + @"[^\r\n""<>|]*", "[local path]", options);
            foreach (string name in new[] { machine, user })
            {
                if (string.IsNullOrWhiteSpace(name)) continue;
                text = Regex.Replace(text, @"(?<![\p{L}\p{N}])" + Regex.Escape(name) + @"(?![\p{L}\p{N}])",
                    "[redacted]", options);
            }
            return text;
        }
    }
}
