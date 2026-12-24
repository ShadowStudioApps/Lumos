using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace Prism
{
    internal sealed class SmbusBusyException : TimeoutException
    {
        public SmbusBusyException() : base("SMBus is busy") { }
    }

    // SMBus access on AMD chipsets (FCH, PIIX4-compatible) through the PawnIO driver and its
    // signed SmbusPIIX4 module. Every transfer holds the system-wide SMBus mutex that other
    // hardware tools also use, so two programs never talk on the bus at the same time.
    public sealed class PawnSmbus : IDisposable
    {
        public const int ProtoQuick = 0, ProtoByte = 1, ProtoByteData = 2, ProtoWordData = 3;
        const string MutexName = @"Global\Access_SMBUS.HTP.Method";
        const uint LoadLibrarySearchDllLoadDir = 0x00000100u;
        const uint LoadLibrarySearchSystem32 = 0x00000800u;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr LoadLibraryEx(string lpFileName, IntPtr hFile, uint dwFlags);

        [DllImport("kernel32.dll", CharSet = CharSet.Ansi, SetLastError = true)]
        static extern IntPtr GetProcAddress(IntPtr hModule, string procName);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern uint GetModuleFileName(IntPtr hModule, StringBuilder lpFilename, int nSize);

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        delegate int PawnOpenFn(out IntPtr handle);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        delegate int PawnLoadFn(IntPtr handle, byte[] blob, UIntPtr size);
        [UnmanagedFunctionPointer(CallingConvention.Winapi, CharSet = CharSet.Ansi)]
        delegate int PawnExecuteFn(IntPtr handle, string name, ulong[] input, UIntPtr inSize,
            [Out] ulong[] output, UIntPtr outSize, out UIntPtr returnSize);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        delegate int PawnCloseFn(IntPtr handle);

        static readonly object loadSync = new object();
        static IntPtr libraryHandle;
        static string loadedLibraryPath;
        static PawnOpenFn fnOpen;
        static PawnLoadFn fnLoad;
        static PawnExecuteFn fnExecute;
        static PawnCloseFn fnClose;

        // Shared across probes and replacement connections. Standalone diagnostic
        // tools also compile this file, without the application logger.
        internal static Action<string> Report { get; set; }
        internal static string LoadedLibraryPath { get { lock (loadSync) return loadedLibraryPath; } }
        static int timeouts;
        readonly object lifetime = new object();
        bool disposed;
        readonly IntPtr handle;
        readonly Mutex busMutex;
        int currentPort = -1;

        public string Identity { get; private set; }

        PawnSmbus(IntPtr handle, Mutex busMutex)
        {
            this.handle = handle;
            this.busMutex = busMutex;
        }

        static string ProgramFilesDir()
        {
            return Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        }

        static string ReadInstallLocation()
        {
            try
            {
                using (var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO"))
                    return k == null ? null : k.GetValue("InstallLocation") as string;
            }
            catch { return null; }
        }

        internal static bool TryValidateInstallDir(string rawPath, string programFilesDir, out string normalized, out string reason)
        {
            normalized = null;
            if (string.IsNullOrWhiteSpace(rawPath))
            {
                reason = "PawnIO install path is empty.";
                return false;
            }
            if (string.IsNullOrWhiteSpace(programFilesDir))
            {
                reason = "Program Files directory is unavailable.";
                return false;
            }

            string trimmed = rawPath.Trim();
            if (trimmed.Length >= 2 && trimmed[0] == '"' && trimmed[trimmed.Length - 1] == '"')
                trimmed = trimmed.Substring(1, trimmed.Length - 2).Trim();
            if (string.IsNullOrEmpty(trimmed))
            {
                reason = "PawnIO install path is empty.";
                return false;
            }
            // Reject UNC paths and require a drive-rooted local path (e.g. C:\...).
            if (trimmed.StartsWith(@"\\", StringComparison.Ordinal) || trimmed.StartsWith("//", StringComparison.Ordinal))
            {
                reason = "PawnIO install path cannot be a network path.";
                return false;
            }
            if (trimmed.Length < 3 || !char.IsLetter(trimmed[0]) || trimmed[1] != ':' || (trimmed[2] != '\\' && trimmed[2] != '/'))
            {
                reason = "PawnIO install path must be a rooted local path.";
                return false;
            }

            string full;
            string pfFull;
            try
            {
                full = Path.GetFullPath(trimmed).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                pfFull = Path.GetFullPath(programFilesDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }
            catch
            {
                reason = "PawnIO install path is invalid.";
                return false;
            }

            string pfPrefix = pfFull + Path.DirectorySeparatorChar;
            if (!full.StartsWith(pfPrefix, StringComparison.OrdinalIgnoreCase))
            {
                reason = "PawnIO install path must be inside " + pfFull + ".";
                return false;
            }

            normalized = full;
            reason = null;
            return true;
        }

        internal static bool HasReparsePointInSubtree(string dir, string programFilesDir)
        {
            string current = Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string pf = Path.GetFullPath(programFilesDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            while (current.Length > pf.Length && current.StartsWith(pf, StringComparison.OrdinalIgnoreCase))
            {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    return true;
                string parent = Path.GetDirectoryName(current);
                if (string.IsNullOrEmpty(parent) || string.Equals(parent, current, StringComparison.OrdinalIgnoreCase))
                    break;
                current = parent.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }
            return false;
        }

        internal static bool TryResolveDllPath(string rawInstallLocation, string programFilesDir, out string dllPath, out string reason)
        {
            dllPath = null;
            string candidate = string.IsNullOrWhiteSpace(rawInstallLocation)
                ? Path.Combine(programFilesDir, "PawnIO")
                : rawInstallLocation;

            string dir;
            if (!TryValidateInstallDir(candidate, programFilesDir, out dir, out reason))
                return false;
            if (!Directory.Exists(dir))
            {
                reason = "PawnIO folder does not exist: " + dir;
                return false;
            }
            try
            {
                if (HasReparsePointInSubtree(dir, programFilesDir))
                {
                    reason = "PawnIO folder cannot be a linked path (reparse point): " + dir;
                    return false;
                }
                string file = Path.Combine(dir, "PawnIOLib.dll");
                if (!File.Exists(file))
                {
                    reason = "PawnIOLib.dll was not found in " + dir;
                    return false;
                }
                if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0)
                {
                    reason = "PawnIOLib.dll cannot be a linked file (reparse point): " + file;
                    return false;
                }
                dllPath = file;
                reason = null;
                return true;
            }
            catch (Exception ex)
            {
                reason = "Could not verify PawnIO folder: " + ex.Message;
                return false;
            }
        }

        public static bool IsInstalled()
        {
            string dllPath, reason;
            return TryResolveDllPath(ReadInstallLocation(), ProgramFilesDir(), out dllPath, out reason);
        }

        static T Bind<T>(IntPtr module, string exportName) where T : class
        {
            IntPtr proc = GetProcAddress(module, exportName);
            if (proc == IntPtr.Zero)
                throw new EntryPointNotFoundException("PawnIOLib.dll export not found: " + exportName);
            return Marshal.GetDelegateForFunctionPointer(proc, typeof(T)) as T;
        }

        static string GetLoadedPath(IntPtr module, string fallback)
        {
            var sb = new StringBuilder(1024);
            uint len = GetModuleFileName(module, sb, sb.Capacity);
            return len > 0 ? sb.ToString() : fallback;
        }

        static void EnsureLoaded()
        {
            lock (loadSync)
            {
                if (libraryHandle != IntPtr.Zero) return;

                string dllPath, reason;
                if (!TryResolveDllPath(ReadInstallLocation(), ProgramFilesDir(), out dllPath, out reason))
                    throw new InvalidOperationException(reason);

                IntPtr mod = LoadLibraryEx(dllPath, IntPtr.Zero, LoadLibrarySearchDllLoadDir | LoadLibrarySearchSystem32);
                if (mod == IntPtr.Zero)
                {
                    int err = Marshal.GetLastWin32Error();
                    throw new Win32Exception(err, "Failed to load PawnIOLib.dll from " + dllPath + " (Win32 error " + err + ").");
                }

                PawnOpenFn open = Bind<PawnOpenFn>(mod, "pawnio_open");
                PawnLoadFn load = Bind<PawnLoadFn>(mod, "pawnio_load");
                PawnExecuteFn execute = Bind<PawnExecuteFn>(mod, "pawnio_execute");
                PawnCloseFn close = Bind<PawnCloseFn>(mod, "pawnio_close");

                fnOpen = open;
                fnLoad = load;
                fnExecute = execute;
                fnClose = close;
                loadedLibraryPath = GetLoadedPath(mod, dllPath);
                libraryHandle = mod;

                if (Report != null) Report("Loaded PawnIOLib.dll from " + loadedLibraryPath);
            }
        }

        // modulePath: the signed SmbusPIIX4.bin. The PawnIO driver verifies its signature on load.
        public static PawnSmbus Open(string modulePath)
        {
            return Open(File.ReadAllBytes(modulePath));
        }

        // blob: signed SmbusPIIX4.bin bytes loaded directly from memory or disk.
        public static PawnSmbus Open(byte[] blob)
        {
            if (blob == null || blob.Length == 0) throw new ArgumentException("PawnIO module data is empty.", "blob");
            EnsureLoaded();
            IntPtr h;
            Mutex m = null;
            Check(fnOpen(out h), "pawnio_open");
            try
            {
                Check(fnLoad(h, blob, (UIntPtr)blob.Length), "pawnio_load");
                bool created;
                m = new Mutex(false, MutexName, out created);
                var bus = new PawnSmbus(h, m);
                ulong[] id = bus.Execute("ioctl_identity", new ulong[0], 3);
                bus.Identity = string.Format("I/O base 0x{0:X}, PCI {1:X8}", id[1], id[2]);
                return bus;
            }
            catch
            {
                if (m != null) m.Dispose();
                fnClose(h);
                throw;
            }
        }

        static void Check(int hr, string what)
        {
            if (hr < 0) throw new InvalidOperationException(string.Format("{0} failed: 0x{1:X8}", what, hr));
        }

        ulong[] Execute(string name, ulong[] input, int outCount)
        {
            var output = new ulong[Math.Max(outCount, 1)];
            UIntPtr returned;
            Check(fnExecute(handle, name, input, (UIntPtr)input.Length, output, (UIntPtr)outCount, out returned), name);
            return output;
        }

        // Runs one SMBus transfer on the given PIIX4 port, holding the shared bus mutex.
        // Returns the module's output cells; throws on bus errors (no device, timeout...).
        public ulong[] Transfer(int port, byte address, bool read, byte command, int protocol, params byte[] data)
        {
            if (address > 0x7F) throw new ArgumentOutOfRangeException("address");
            lock (lifetime)
            {
                if (disposed) throw new ObjectDisposedException("PawnSmbus");
                return TransferLocked(port, address, read, command, protocol, data);
            }
        }

        ulong[] TransferLocked(int port, byte address, bool read, byte command, int protocol, byte[] data)
        {
            // An abandoned wait grants ownership too. Always pair it with ReleaseMutex.
            bool acquired;
            try { acquired = busMutex.WaitOne(100); }
            catch (AbandonedMutexException) { acquired = true; }
            if (!acquired)
            {
                if (Interlocked.Increment(ref timeouts) == 1 && Report != null)
                    Report("SMBus is busy; backing off");
                throw new SmbusBusyException();
            }
            try
            {
                if (port != currentPort)
                {
                    Execute("ioctl_piix4_port_sel", new ulong[] { (ulong)port }, 1);
                    currentPort = port;
                }
                var input = new ulong[9];
                input[0] = address;
                input[1] = read ? 1UL : 0UL;
                input[2] = command;
                input[3] = (ulong)protocol;
                // Data bytes are packed little-endian into the ULONG64 cells after the header.
                for (int i = 0; i < data.Length && i < 40; i++)
                    input[4 + i / 8] |= (ulong)data[i] << (8 * (i % 8));
                return Execute("ioctl_smbus_xfer", input, 5);
            }
            finally
            {
                busMutex.ReleaseMutex();
            }
        }

        // Only a completed lighting update proves recovery, not an address probe.
        internal void WriteCompleted()
        {
            int recovered = Interlocked.Exchange(ref timeouts, 0);
            if (recovered > 0 && Report != null)
                Report("SMBus recovered after " + recovered + " timed-out waits; RAM update completed");
        }

        public void Dispose()
        {
            lock (lifetime)
            {
                if (disposed) return;
                disposed = true;
                try { fnClose(handle); }
                finally { busMutex.Dispose(); }
            }
        }
    }
}
