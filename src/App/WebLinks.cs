using System;
using System.Diagnostics;
using System.IO;

namespace Prism
{
    static class WebLinks
    {
        public const string Repo = "https://github.com/ShadowStudioApps/Lumos";

        internal static Uri Validate(string url)
        {
            Uri uri;
            if (!Uri.TryCreate(url, UriKind.Absolute, out uri) || uri.Scheme != Uri.UriSchemeHttps
                || !uri.IsWellFormedOriginalString() || uri.UserInfo.Length != 0)
                throw new ArgumentException("Only HTTPS links are allowed.");

            return uri;
        }

        public static void Open(string url)
        {
            Uri uri = Validate(url);
            // Ask the desktop shell to open the URL in the user's browser.
            string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            using (Process.Start(new ProcessStartInfo(explorer, "\"" + uri.AbsoluteUri + "\"")
                { UseShellExecute = false })) { }
        }
    }
}
