using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace Prism
{
    sealed class UsbDeviceInUseException : Win32Exception
    {
        public UsbDeviceInUseException(int error) : base(error, "The device is in use by another program.") { }
    }

    // Minimal WinUSB access for devices that Windows already binds to winusb.sys.
    // It never installs or changes a driver. It only opens the existing device interface,
    // checks the endpoint it was told to use, and writes to it.
    public sealed class WinUsbDevice : IDisposable
    {
        SafeFileHandle file;
        IntPtr iface;
        readonly byte outPipe;

        public string Path { get; private set; }

        WinUsbDevice(SafeFileHandle file, IntPtr iface, byte outPipe, string path)
        {
            this.file = file; this.iface = iface; this.outPipe = outPipe; Path = path;
        }

        // Finds the interface path of the first present WinUSB device with this VID/PID, or null.
        // The interface GUID is read from the device's own registry parameters.
        public static string FindPath(int vid, int pid)
        {
            string hw = string.Format("vid_{0:x4}&pid_{1:x4}", vid, pid);
            string enumKey = string.Format(@"SYSTEM\CurrentControlSet\Enum\USB\VID_{0:X4}&PID_{1:X4}", vid, pid);
            using (RegistryKey root = Registry.LocalMachine.OpenSubKey(enumKey))
            {
                if (root == null) return null;
                foreach (string instance in root.GetSubKeyNames())
                {
                    using (RegistryKey p = root.OpenSubKey(instance + @"\Device Parameters"))
                    {
                        string[] guids = p == null ? null : p.GetValue("DeviceInterfaceGUIDs") as string[];
                        if (guids == null) continue;
                        foreach (string text in guids)
                        {
                            Guid g;
                            try { g = new Guid(text); } catch (FormatException) { continue; }
                            string path = FindInterface(g, hw);
                            if (path != null) return path;
                        }
                    }
                }
            }
            return null;
        }

        static string FindInterface(Guid guid, string hardwareFragment)
        {
            IntPtr set = Native.SetupDiGetClassDevs(ref guid, IntPtr.Zero, IntPtr.Zero, Native.DIGCF_PRESENT | Native.DIGCF_DEVICEINTERFACE);
            if (set == new IntPtr(-1)) return null;
            try
            {
                var data = new Native.SP_DEVICE_INTERFACE_DATA();
                data.cbSize = Marshal.SizeOf(data);
                for (int i = 0; Native.SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref guid, i, ref data); i++)
                {
                    string path = GetPath(set, ref data);
                    if (path != null && path.ToLowerInvariant().Contains(hardwareFragment)) return path;
                }
            }
            finally { Native.SetupDiDestroyDeviceInfoList(set); }
            return null;
        }

        static string GetPath(IntPtr set, ref Native.SP_DEVICE_INTERFACE_DATA data)
        {
            int required;
            Native.SetupDiGetDeviceInterfaceDetail(set, ref data, IntPtr.Zero, 0, out required, IntPtr.Zero);
            if (required <= 0) return null;
            IntPtr detail = Marshal.AllocHGlobal(required);
            try
            {
                Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6);
                if (!Native.SetupDiGetDeviceInterfaceDetail(set, ref data, detail, required, out required, IntPtr.Zero)) return null;
                return Marshal.PtrToStringUni(new IntPtr(detail.ToInt64() + 4));
            }
            finally { Marshal.FreeHGlobal(detail); }
        }

        // Opens the device and requires that endpoint 'endpoint' is a bulk OUT pipe on
        // interface 0. Anything else is refused before a single byte is written.
        public static WinUsbDevice Open(string path, byte endpoint)
        {
            SafeFileHandle h = Native.CreateFile(path, Native.GENERIC_READ | Native.GENERIC_WRITE,
                Native.FILE_SHARE_READ | Native.FILE_SHARE_WRITE, IntPtr.Zero, Native.OPEN_EXISTING, Native.FILE_FLAG_OVERLAPPED, IntPtr.Zero);
            if (h.IsInvalid)
            {
                int err = Marshal.GetLastWin32Error();
                if (err == 5 || err == 32)
                    throw new UsbDeviceInUseException(err);
                throw new Win32Exception(err, "Cannot open the USB device");
            }
            IntPtr iface;
            if (!Native.WinUsb_Initialize(h, out iface))
            {
                int err = Marshal.GetLastWin32Error();
                h.Dispose();
                throw new Win32Exception(err, "WinUSB could not start on this device");
            }
            try
            {
                var desc = new Native.USB_INTERFACE_DESCRIPTOR();
                if (!Native.WinUsb_QueryInterfaceSettings(iface, 0, out desc))
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "Cannot read the USB interface");
                bool found = false;
                for (byte i = 0; i < desc.bNumEndpoints; i++)
                {
                    Native.WINUSB_PIPE_INFORMATION pipe;
                    if (!Native.WinUsb_QueryPipe(iface, 0, i, out pipe)) continue;
                    if (pipe.PipeId == endpoint && pipe.PipeType == Native.UsbdPipeTypeBulk && (pipe.PipeId & 0x80) == 0) { found = true; break; }
                }
                if (!found) throw new InvalidOperationException("the device does not have the expected bulk OUT endpoint");
                uint timeout = 100;
                Native.WinUsb_SetPipePolicy(iface, endpoint, Native.PIPE_TRANSFER_TIMEOUT, 4, ref timeout);
                return new WinUsbDevice(h, iface, endpoint, path);
            }
            catch
            {
                Native.WinUsb_Free(iface);
                h.Dispose();
                throw;
            }
        }

        public void Write(byte[] buffer)
        {
            uint written;
            if (iface == IntPtr.Zero) throw new ObjectDisposedException("WinUsbDevice");
            if (!Native.WinUsb_WritePipe(iface, outPipe, buffer, (uint)buffer.Length, out written, IntPtr.Zero))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "USB write failed");
        }

        public void Dispose()
        {
            if (iface != IntPtr.Zero) { Native.WinUsb_Free(iface); iface = IntPtr.Zero; }
            if (file != null) { file.Dispose(); file = null; }
        }

        static class Native
        {
            public const int DIGCF_PRESENT = 0x2;
            public const int DIGCF_DEVICEINTERFACE = 0x10;
            public const uint GENERIC_READ = 0x80000000;
            public const uint GENERIC_WRITE = 0x40000000;
            public const uint FILE_SHARE_READ = 1;
            public const uint FILE_SHARE_WRITE = 2;
            public const uint OPEN_EXISTING = 3;
            public const uint FILE_FLAG_OVERLAPPED = 0x40000000;
            public const uint PIPE_TRANSFER_TIMEOUT = 0x03;
            public const int UsbdPipeTypeBulk = 2;

            [StructLayout(LayoutKind.Sequential)]
            public struct SP_DEVICE_INTERFACE_DATA
            {
                public int cbSize;
                public Guid InterfaceClassGuid;
                public int Flags;
                public IntPtr Reserved;
            }

            [StructLayout(LayoutKind.Sequential)]
            public struct USB_INTERFACE_DESCRIPTOR
            {
                public byte bLength, bDescriptorType, bInterfaceNumber, bAlternateSetting, bNumEndpoints,
                    bInterfaceClass, bInterfaceSubClass, bInterfaceProtocol, iInterface;
            }

            [StructLayout(LayoutKind.Sequential)]
            public struct WINUSB_PIPE_INFORMATION
            {
                public int PipeType;
                public byte PipeId;
                public ushort MaximumPacketSize;
                public byte Interval;
            }

            [DllImport("setupapi.dll", SetLastError = true)]
            public static extern IntPtr SetupDiGetClassDevs(ref Guid classGuid, IntPtr enumerator, IntPtr hwnd, int flags);
            [DllImport("setupapi.dll", SetLastError = true)]
            public static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr info, ref Guid guid, int index, ref SP_DEVICE_INTERFACE_DATA data);
            [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
            public static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr set, ref SP_DEVICE_INTERFACE_DATA data, IntPtr detail, int size, out int required, IntPtr info);
            [DllImport("setupapi.dll", SetLastError = true)]
            public static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
            [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
            public static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
            [DllImport("winusb.dll", SetLastError = true)]
            public static extern bool WinUsb_Initialize(SafeFileHandle device, out IntPtr iface);
            [DllImport("winusb.dll", SetLastError = true)]
            public static extern bool WinUsb_Free(IntPtr iface);
            [DllImport("winusb.dll", SetLastError = true)]
            public static extern bool WinUsb_QueryInterfaceSettings(IntPtr iface, byte alternate, out USB_INTERFACE_DESCRIPTOR descriptor);
            [DllImport("winusb.dll", SetLastError = true)]
            public static extern bool WinUsb_QueryPipe(IntPtr iface, byte alternate, byte index, out WINUSB_PIPE_INFORMATION info);
            [DllImport("winusb.dll", SetLastError = true)]
            public static extern bool WinUsb_SetPipePolicy(IntPtr iface, byte pipe, uint policy, uint length, ref uint value);
            [DllImport("winusb.dll", SetLastError = true)]
            public static extern bool WinUsb_WritePipe(IntPtr iface, byte pipe, byte[] buffer, uint length, out uint written, IntPtr overlapped);
        }
    }
}
