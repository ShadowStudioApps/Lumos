using System;
using System.Text.RegularExpressions;

namespace Prism
{
    static class ProblemReport
    {
        internal static string Create(string deviceReport)
        {
            string text = "Windows build " + Program.WindowsBuild() + "\r\n" + deviceReport +
                "\r\n[Recent log]\r\n" + Log.RecentLines(200);
            return Sanitize(text, Environment.UserName, Environment.MachineName);
        }

        internal static string Sanitize(string text, string user, string machine)
        {
            const RegexOptions options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
            // Cover other users' profiles too, including spaces and escaped slashes.
            text = Regex.Replace(text, @"[a-z]:[\\/]+Users[\\/]+[^\r\n""<>|]*", "[profile path]", options);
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
