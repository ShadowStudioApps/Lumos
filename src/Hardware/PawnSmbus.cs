using System;
using System.IO;
using System.Runtime.InteropServices;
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

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool SetDllDirectory(string path);

        [DllImport("PawnIOLib.dll")] static extern int pawnio_version(out uint version);
        [DllImport("PawnIOLib.dll")] static extern int pawnio_open(out IntPtr handle);
        [DllImport("PawnIOLib.dll")] static extern int pawnio_load(IntPtr handle, byte[] blob, UIntPtr size);
        [DllImport("PawnIOLib.dll", CharSet = CharSet.Ansi)]
        static extern int pawnio_execute(IntPtr handle, string name, ulong[] input, UIntPtr inSize,
            [Out] ulong[] output, UIntPtr outSize, out UIntPtr returnSize);
        [DllImport("PawnIOLib.dll")] static extern int pawnio_close(IntPtr handle);

        // Shared across probes and replacement connections. Standalone diagnostic
        // tools also compile this file, without the application logger.
        internal static Action<string> Report { get; set; }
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

        static string InstallDir()
        {
            using (var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO"))
            {
                var loc = k == null ? null : k.GetValue("InstallLocation") as string;
                if (!string.IsNullOrEmpty(loc) && Directory.Exists(loc)) return loc;
            }
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PawnIO");
        }

        public static bool IsInstalled()
        {
            return File.Exists(Path.Combine(InstallDir(), "PawnIOLib.dll"));
        }

        // modulePath: the signed SmbusPIIX4.bin. The PawnIO driver verifies its signature on load.
        public static PawnSmbus Open(string modulePath)
        {
            if (!IsInstalled()) throw new InvalidOperationException("PawnIO is not installed");
            SetDllDirectory(InstallDir());
            byte[] blob = File.ReadAllBytes(modulePath);
            IntPtr h;
            Mutex m = null;
            Check(pawnio_open(out h), "pawnio_open");
            try
            {
                Check(pawnio_load(h, blob, (UIntPtr)blob.Length), "pawnio_load");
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
                pawnio_close(h);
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
            Check(pawnio_execute(handle, name, input, (UIntPtr)input.Length, output, (UIntPtr)outCount, out returned), name);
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
                try { pawnio_close(handle); }
                finally { busMutex.Dispose(); }
            }
        }
    }
}
