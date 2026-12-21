using System.Reflection;

[assembly: AssemblyVersion(Prism.AppVersion.Number)]
[assembly: AssemblyFileVersion(Prism.AppVersion.Number + ".0")]
[assembly: AssemblyInformationalVersion(Prism.AppVersion.Display)]

namespace Prism
{
    static class AppVersion
    {
        public const string Number = "0.1.5";
        public const string Display = Number + "-beta";
    }
}
