using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace Prism
{
    public enum DeviceStatus { Verified, Experimental }

    // One device model in the database: how to recognise it, which driver speaks its
    // protocol, and the driver parameters for this model. Drivers validate every parameter
    // against their own limits, so a bad entry can never make Prism write somewhere unsafe.
    public sealed class DeviceEntry
    {
        public string Id;
        public string Name;
        public string Category;   // motherboard, gpu, ram, other
        public string Driver;
        public DeviceStatus Status;
        public Dictionary<string, object> Match = new Dictionary<string, object>();
        public Dictionary<string, object> Params = new Dictionary<string, object>();
        public string Source;     // file the entry came from

        public Dictionary<string, object> MatchSection(string kind)
        {
            object v;
            return Match.TryGetValue(kind, out v) ? v as Dictionary<string, object> : null;
        }

        public string Param(string key, string fallback)
        {
            object v;
            return Params.TryGetValue(key, out v) && v != null ? Convert.ToString(v, CultureInfo.InvariantCulture) : fallback;
        }

        public int ParamInt(string key, int fallback)
        {
            return ParseInt(Param(key, null), fallback);
        }

        // Accepts decimal or 0x-prefixed / bare hex ("0x75", "75h" is not supported).
        public static int ParseInt(string s, int fallback)
        {
            if (string.IsNullOrEmpty(s)) return fallback;
            s = s.Trim();
            int v;
            if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                return int.TryParse(s.Substring(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out v) ? v : fallback;
            return int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out v) ? v : fallback;
        }

        public static int ParseHex(object o, int fallback)
        {
            string s = o == null ? null : Convert.ToString(o, CultureInfo.InvariantCulture);
            if (string.IsNullOrEmpty(s)) return fallback;
            s = s.Trim();
            if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) s = s.Substring(2);
            int v;
            return int.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out v) ? v : fallback;
        }
    }

    // devices.json next to Lumos.exe (shipped), plus %APPDATA%\Lumos\devices.user.json
    // (local additions; an entry with the same id replaces the shipped one).
    public static class DeviceDatabase
    {
        public static readonly string UserFile = Path.Combine(LumosData.Folder, "devices.user.json");

        public static string ShippedFile
        {
            get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "devices.json"); }
        }

        public static List<DeviceEntry> Load(List<string> problems)
        {
            var byId = new Dictionary<string, DeviceEntry>(StringComparer.OrdinalIgnoreCase);
            var order = new List<string>();
            // The copy beside Lumos.exe wins; otherwise use the built-in copy from memory.
            string shippedPath = ShippedFile;
            string shippedJson = null;
            string shippedSource = shippedPath;
            try
            {
                shippedJson = UserFiles.Run(delegate
                {
                    return File.Exists(shippedPath) ? File.ReadAllText(shippedPath) : null;
                });
            }
            catch (Exception ex)
            {
                problems.Add("devices.json: " + ex.Message);
            }
            if (shippedJson == null)
            {
                byte[] embedded = Embedded.Read("devices.json");
                if (embedded != null)
                {
                    shippedJson = Encoding.UTF8.GetString(embedded);
                    shippedSource = "embedded:devices.json";
                }
                else
                {
                    problems.Add("devices.json not found next to Lumos.exe and not built in");
                }
            }
            if (shippedJson != null)
            {
                try
                {
                    foreach (var e in Parse(shippedJson, shippedSource, problems))
                    {
                        if (!byId.ContainsKey(e.Id)) order.Add(e.Id);
                        byId[e.Id] = e;
                    }
                }
                catch (Exception ex)
                {
                    problems.Add("devices.json: " + ex.Message);
                }
            }

            // Read user overrides under the de-elevated user token.
            string userJson = null;
            try
            {
                userJson = UserFiles.Run(delegate
                {
                    return File.Exists(UserFile) ? File.ReadAllText(UserFile) : null;
                });
            }
            catch (Exception ex)
            {
                problems.Add(Path.GetFileName(UserFile) + ": " + ex.Message);
            }
            if (userJson != null)
            {
                try
                {
                    foreach (var e in Parse(userJson, UserFile, problems))
                    {
                        if (!byId.ContainsKey(e.Id)) order.Add(e.Id);
                        byId[e.Id] = e;
                    }
                }
                catch (Exception ex)
                {
                    problems.Add(Path.GetFileName(UserFile) + ": " + ex.Message);
                }
            }

            var list = new List<DeviceEntry>();
            foreach (string id in order) list.Add(byId[id]);
            return list;
        }

        static List<DeviceEntry> Parse(string json, string source, List<string> problems)
        {
            var root = new JavaScriptSerializer().DeserializeObject(json) as Dictionary<string, object>;
            if (root == null) throw new FormatException("not a JSON object");
            var result = new List<DeviceEntry>();
            object devices;
            if (!root.TryGetValue("devices", out devices) || !(devices is object[])) return result;
            foreach (object o in (object[])devices)
            {
                var d = o as Dictionary<string, object>;
                if (d == null) continue;
                var e = new DeviceEntry
                {
                    Id = Str(d, "id"),
                    Name = Str(d, "name"),
                    Category = (Str(d, "category") ?? "other").ToLowerInvariant(),
                    Driver = Str(d, "driver"),
                    Status = string.Equals(Str(d, "status"), "verified", StringComparison.OrdinalIgnoreCase)
                        ? DeviceStatus.Verified : DeviceStatus.Experimental,
                    Source = source,
                };
                object m, p;
                if (d.TryGetValue("match", out m) && m is Dictionary<string, object>) e.Match = (Dictionary<string, object>)m;
                if (d.TryGetValue("params", out p) && p is Dictionary<string, object>) e.Params = (Dictionary<string, object>)p;
                if (string.IsNullOrEmpty(e.Id) || string.IsNullOrEmpty(e.Driver))
                {
                    problems.Add(Path.GetFileName(source) + ": skipped an entry without id or driver");
                    continue;
                }
                if (string.IsNullOrEmpty(e.Name)) e.Name = e.Id;
                result.Add(e);
            }
            return result;
        }

        static string Str(Dictionary<string, object> d, string key)
        {
            object v;
            return d.TryGetValue(key, out v) && v != null ? Convert.ToString(v, CultureInfo.InvariantCulture) : null;
        }
    }
}
