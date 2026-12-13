using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace Prism
{
    static class Updates
    {
        const string Endpoint = "https://api.github.com/repos/ShadowStudioApps/Lumos/releases";
        const int Limit = 4 * 1024 * 1024;
        static readonly Regex Tag = new Regex(
            @"\Av?([0-9]+)\.([0-9]+)\.([0-9]+)(?:-([0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?(?:\+[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?\z");

        static bool Numeric(string part)
        {
            foreach (char c in part) if (c < '0' || c > '9') return false;
            return true;
        }

        // Numeric identifiers have no leading zeroes. Comparing length first
        // avoids integer overflow even for very large version components.
        static string[] Parts(string tag)
        {
            if (string.IsNullOrEmpty(tag) || tag.Length > 256) return null;
            var match = Tag.Match(tag);
            if (!match.Success) return null;
            var parts = new List<string> { match.Groups[1].Value, match.Groups[2].Value, match.Groups[3].Value };
            if (match.Groups[4].Success) parts.AddRange(match.Groups[4].Value.Split('.'));
            foreach (string part in parts)
                if (part.Length > 1 && part[0] == '0' && Numeric(part)) return null;
            return parts.ToArray();
        }

        internal static int Compare(string left, string right)
        {
            var a = Parts(left);
            var b = Parts(right);
            if (a == null || b == null) throw new FormatException("Invalid release version.");
            for (int i = 0; i < Math.Min(a.Length, b.Length); i++)
            {
                if (a[i] == b[i]) continue;
                bool x = Numeric(a[i]), y = Numeric(b[i]);
                if (x != y) return x ? -1 : 1;
                if (x && a[i].Length != b[i].Length) return a[i].Length.CompareTo(b[i].Length);
                return string.CompareOrdinal(a[i], b[i]);
            }
            // A final release outranks any prerelease of the same version.
            if (a.Length == 3 || b.Length == 3) return b.Length.CompareTo(a.Length);
            return a.Length.CompareTo(b.Length);
        }

        internal static string Latest(string json)
        {
            var releases = new JavaScriptSerializer { MaxJsonLength = Limit }.DeserializeObject(json) as object[];
            if (releases == null) throw new InvalidDataException("Unexpected GitHub response.");
            string best = null;
            foreach (var item in releases)
            {
                var release = item as Dictionary<string, object>;
                object draft, value;
                if (release == null || !release.TryGetValue("draft", out draft) || !false.Equals(draft)
                    || !release.TryGetValue("tag_name", out value)) continue;
                string tag = value as string;
                if (Parts(tag) != null && (best == null || Compare(tag, best) > 0)) best = tag;
            }
            if (best == null) throw new InvalidDataException("No published Lumos versions found.");
            return Compare(best, AppVersion.Display) > 0 ? best : null;
        }

        internal static bool Due(Settings settings, long now)
        {
            return settings.AutoUpdates && now - settings.LastUpdateCheckUtcTicks >= TimeSpan.TicksPerDay;
        }

        public static async Task<string> CheckAsync()
        {
            var request = (HttpWebRequest)WebRequest.Create(Endpoint);
            request.UserAgent = "Lumos";
            request.AllowAutoRedirect = false;
            request.Timeout = request.ReadWriteTimeout = 10000;
            var check = Task.Run(delegate
            {
                // Older Framework targets may default to TLS 1.0. Leave OS defaults intact.
                if (ServicePointManager.SecurityProtocol != 0)
                    ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                using (var response = (HttpWebResponse)request.GetResponse())
                using (var reader = new StreamReader(response.GetResponseStream()))
                {
                    if (response.StatusCode != HttpStatusCode.OK) throw new IOException("Unexpected GitHub status: " + response.StatusCode);
                    var text = new System.Text.StringBuilder();
                    var buffer = new char[8192];
                    int count;
                    while ((count = reader.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        if (text.Length + count > Limit) throw new InvalidDataException("GitHub response too large.");
                        text.Append(buffer, 0, count);
                    }
                    return Latest(text.ToString());
                }
            });
            if (await Task.WhenAny(check, Task.Delay(12000)).ConfigureAwait(false) != check)
            {
                request.Abort();
                ObserveTimeout(check);
                throw new TimeoutException("GitHub did not respond in time.");
            }
            return await check.ConfigureAwait(false);
        }

        static async void ObserveTimeout(Task check)
        {
            try { await check.ConfigureAwait(false); }
            catch (Exception) { } // Caller already received the timeout.
        }
    }
}
