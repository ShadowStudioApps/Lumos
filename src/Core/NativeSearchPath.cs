using System.Runtime.InteropServices;

// Resolve every P/Invoke DLL import strictly from System32 so a DLL planted
// beside a portable executable can never be loaded into the elevated process.
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
