using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Prism
{
    // Local log at %APPDATA%\Lumos\logs\prism.log. Keep the filenames for log history.
    // It records starts, detected devices, errors and crashes. Nothing leaves the PC.
    // Repeated identical problems are written once until they change or clear.
    static class Log
    {
        public static readonly string Folder = Path.Combine(LumosData.Folder, "logs");
        static readonly string FilePath = Path.Combine(Folder, "prism.log");
        const long MaxBytes = 1024 * 1024;
        static readonly object sync = new object();
        static readonly Dictionary<string, string> lastByKey = new Dictionary<string, string>();

        public static void Info(string message) { Write("INFO ", message); }
        public static void Warn(string message) { Write("WARN ", message); }
        public static void Error(string message) { Write("ERROR", message); }

        public static void Error(string message, Exception ex)
        {
            Write("ERROR", message + Environment.NewLine + ex);
        }

        // Writes only when this key's message differs from the last one written for it.
        public static void Problem(string key, string message)
        {
            lock (sync)
            {
                string last;
                if (lastByKey.TryGetValue(key, out last) && last == message) return;
                lastByKey[key] = message;
            }
            Write("ERROR", key + ": " + message);
        }

        // Informational state (such as the device list), written only when it changes.
        public static void Changed(string key, string message)
        {
            lock (sync)
            {
                string last;
                if (lastByKey.TryGetValue("state:" + key, out last) && last == message) return;
                lastByKey["state:" + key] = message;
            }
            Write("INFO ", key + ": " + message);
        }

        // Marks a problem as gone (logged once), so it is written again if it comes back.
        public static void Resolved(string key)
        {
            lock (sync)
            {
                if (!lastByKey.Remove(key)) return;
            }
            Write("INFO ", key + ": recovered");
        }

        internal static string RecentLines(int count)
        {
            lock (sync)
            {
                return UserFiles.Run(delegate
                {
                    var current = File.Exists(FilePath) ? File.ReadAllLines(FilePath) : new string[0];
                    var result = new StringBuilder();
                    string previous = Path.Combine(Folder, "prism.1.log");
                    if (current.Length < count && File.Exists(previous))
                    {
                        var older = File.ReadAllLines(previous);
                        for (int i = Math.Max(0, older.Length - (count - current.Length)); i < older.Length; i++)
                            result.AppendLine(older[i]);
                    }
                    for (int i = Math.Max(0, current.Length - count); i < current.Length; i++)
                        result.AppendLine(current[i]);
                    return result.ToString();
                });
            }
        }

        static void Write(string level, string message)
        {
            try
            {
                lock (sync)
                {
                    UserFiles.Run(delegate
                    {
                        Directory.CreateDirectory(Folder);
                        var file = new FileInfo(FilePath);
                        if (file.Exists && file.Length > MaxBytes)
                        {
                            string old = Path.Combine(Folder, "prism.1.log");
                            if (File.Exists(old)) File.Delete(old);
                            File.Move(FilePath, old);
                        }
                        File.AppendAllText(FilePath,
                            DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " " + level + " " + message + Environment.NewLine,
                            Encoding.UTF8);
                    });
                }
            }
            catch
            {
                // Logging must never break lighting.
            }
        }
    }
}
