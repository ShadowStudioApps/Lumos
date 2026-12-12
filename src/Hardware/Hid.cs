using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Prism
{
    // Minimal Win32 HID access: enumerate devices and exchange feature reports.
    // Uses only system DLLs (setupapi, hid, kernel32), so no driver or package is needed.
    public sealed class HidDeviceInfo
    {
        public string Path;
        public ushort VendorId;
        public ushort ProductId;
        public ushort UsagePage;
        public ushort Usage;
        public int FeatureReportLength;
        public int InputReportLength;
        public int OutputReportLength;
        public string Product;

        public override string ToString()
        {
            return string.Format("{0:X4}:{1:X4} page=0x{2:X4} usage=0x{3:X4} feat={4} in={5} out={6} \"{7}\"",
                VendorId, ProductId, UsagePage, Usage, FeatureReportLength, InputReportLength, OutputReportLength, Product);
        }
    }

    public sealed class HidDevice : IDisposable
    {
        private readonly SafeFileHandle handle;
        public readonly HidDeviceInfo Info;

        private HidDevice(SafeFileHandle handle, HidDeviceInfo info)
        {
            this.handle = handle;
            Info = info;
        }

        public static List<HidDeviceInfo> Enumerate(ushort vendorId, ushort productId)
        {
            return EnumerateMatching(delegate(HidDeviceInfo info)
            {
                return info.VendorId == vendorId && (productId == 0 || info.ProductId == productId);
            });
        }

        // Every HID interface on the PC. Attributes are read with access 0, so nothing is sent.
        public static List<HidDeviceInfo> EnumerateAll()
        {
            return EnumerateMatching(delegate { return true; });
        }

        static List<HidDeviceInfo> EnumerateMatching(Predicate<HidDeviceInfo> accept)
        {
            var result = new List<HidDeviceInfo>();
            Guid hidGuid;
            Native.HidD_GetHidGuid(out hidGuid);
            IntPtr set = Native.SetupDiGetClassDevs(ref hidGuid, IntPtr.Zero, IntPtr.Zero,
                Native.DIGCF_PRESENT | Native.DIGCF_DEVICEINTERFACE);
            if (set == new IntPtr(-1)) return result;
            try
            {
                var iface = new Native.SP_DEVICE_INTERFACE_DATA();
                iface.cbSize = Marshal.SizeOf(iface);
                for (int i = 0; Native.SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref hidGuid, i, ref iface); i++)
                {
                    string path = GetPath(set, ref iface);
                    if (path == null) continue;
                    HidDeviceInfo info = Query(path);
                    if (info == null) continue;
                    if (accept(info)) result.Add(info);
                }
            }
            finally
            {
                Native.SetupDiDestroyDeviceInfoList(set);
            }
            return result;
        }

        public static HidDevice Open(HidDeviceInfo info)
        {
            SafeFileHandle h = Native.CreateFile(info.Path, Native.GENERIC_READ | Native.GENERIC_WRITE,
                Native.FILE_SHARE_READ | Native.FILE_SHARE_WRITE, IntPtr.Zero, Native.OPEN_EXISTING, 0, IntPtr.Zero);
            if (h.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error(), "Cannot open HID device");
            return new HidDevice(h, info);
        }

        // buffer[0] must hold the report ID; length should equal Info.FeatureReportLength.
        public void SetFeature(byte[] buffer)
        {
            if (!Native.HidD_SetFeature(handle, buffer, buffer.Length))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "HidD_SetFeature failed");
        }

        public byte[] GetFeature(byte reportId)
        {
            var buffer = new byte[Info.FeatureReportLength];
            buffer[0] = reportId;
            if (!Native.HidD_GetFeature(handle, buffer, buffer.Length))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "HidD_GetFeature failed");
            return buffer;
        }

        public void Dispose()
        {
            handle.Dispose();
        }

        private static string GetPath(IntPtr set, ref Native.SP_DEVICE_INTERFACE_DATA iface)
        {
            int required;
            Native.SetupDiGetDeviceInterfaceDetail(set, ref iface, IntPtr.Zero, 0, out required, IntPtr.Zero);
            if (required <= 0) return null;
            IntPtr detail = Marshal.AllocHGlobal(required);
            try
            {
                // cbSize of SP_DEVICE_INTERFACE_DETAIL_DATA_W: 8 on x64, 6 on x86.
                Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6);
                if (!Native.SetupDiGetDeviceInterfaceDetail(set, ref iface, detail, required, out required, IntPtr.Zero))
                    return null;
                return Marshal.PtrToStringUni(new IntPtr(detail.ToInt64() + 4));
            }
            finally
            {
                Marshal.FreeHGlobal(detail);
            }
        }

        private static HidDeviceInfo Query(string path)
        {
            // Access 0 lets us read attributes even for devices opened exclusively by the system.
            using (SafeFileHandle h = Native.CreateFile(path, 0, Native.FILE_SHARE_READ | Native.FILE_SHARE_WRITE,
                IntPtr.Zero, Native.OPEN_EXISTING, 0, IntPtr.Zero))
            {
                if (h.IsInvalid) return null;
                var attr = new Native.HIDD_ATTRIBUTES();
                attr.Size = Marshal.SizeOf(attr);
                if (!Native.HidD_GetAttributes(h, ref attr)) return null;
                var info = new HidDeviceInfo { Path = path, VendorId = attr.VendorID, ProductId = attr.ProductID };
                IntPtr pre;
                if (Native.HidD_GetPreparsedData(h, out pre))
                {
                    try
                    {
                        Native.HIDP_CAPS caps;
                        if (Native.HidP_GetCaps(pre, out caps) == Native.HIDP_STATUS_SUCCESS)
                        {
                            info.UsagePage = caps.UsagePage;
                            info.Usage = caps.Usage;
                            info.FeatureReportLength = caps.FeatureReportByteLength;
                            info.InputReportLength = caps.InputReportByteLength;
                            info.OutputReportLength = caps.OutputReportByteLength;
                        }
                    }
                    finally
                    {
                        Native.HidD_FreePreparsedData(pre);
                    }
                }
                var sb = new StringBuilder(256);
                if (Native.HidD_GetProductString(h, sb, sb.Capacity * 2)) info.Product = sb.ToString();
                return info;
            }
        }

        private static class Native
        {
            public const int DIGCF_PRESENT = 0x2;
            public const int DIGCF_DEVICEINTERFACE = 0x10;
            public const uint GENERIC_READ = 0x80000000;
            public const uint GENERIC_WRITE = 0x40000000;
            public const uint FILE_SHARE_READ = 1;
            public const uint FILE_SHARE_WRITE = 2;
            public const uint OPEN_EXISTING = 3;
            public const int HIDP_STATUS_SUCCESS = 0x00110000;

            [StructLayout(LayoutKind.Sequential)]
            public struct SP_DEVICE_INTERFACE_DATA
            {
                public int cbSize;
                public Guid InterfaceClassGuid;
                public int Flags;
                public IntPtr Reserved;
            }

            [StructLayout(LayoutKind.Sequential)]
            public struct HIDD_ATTRIBUTES
            {
                public int Size;
                public ushort VendorID;
                public ushort ProductID;
                public ushort VersionNumber;
            }

            [StructLayout(LayoutKind.Sequential)]
            public struct HIDP_CAPS
            {
                public ushort Usage;
                public ushort UsagePage;
                public ushort InputReportByteLength;
                public ushort OutputReportByteLength;
                public ushort FeatureReportByteLength;
                [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)]
                public ushort[] Reserved;
                public ushort NumberLinkCollectionNodes;
                public ushort NumberInputButtonCaps;
                public ushort NumberInputValueCaps;
                public ushort NumberInputDataIndices;
                public ushort NumberOutputButtonCaps;
                public ushort NumberOutputValueCaps;
                public ushort NumberOutputDataIndices;
                public ushort NumberFeatureButtonCaps;
                public ushort NumberFeatureValueCaps;
                public ushort NumberFeatureDataIndices;
            }

            [DllImport("hid.dll")] public static extern void HidD_GetHidGuid(out Guid guid);
            [DllImport("hid.dll", SetLastError = true)] public static extern bool HidD_GetAttributes(SafeFileHandle h, ref HIDD_ATTRIBUTES a);
            [DllImport("hid.dll", SetLastError = true)] public static extern bool HidD_GetPreparsedData(SafeFileHandle h, out IntPtr data);
            [DllImport("hid.dll")] public static extern bool HidD_FreePreparsedData(IntPtr data);
            [DllImport("hid.dll")] public static extern int HidP_GetCaps(IntPtr data, out HIDP_CAPS caps);
            [DllImport("hid.dll", SetLastError = true)] public static extern bool HidD_SetFeature(SafeFileHandle h, byte[] buf, int len);
            [DllImport("hid.dll", SetLastError = true)] public static extern bool HidD_GetFeature(SafeFileHandle h, byte[] buf, int len);
            [DllImport("hid.dll", CharSet = CharSet.Unicode)] public static extern bool HidD_GetProductString(SafeFileHandle h, StringBuilder buf, int len);

            [DllImport("setupapi.dll", SetLastError = true)]
            public static extern IntPtr SetupDiGetClassDevs(ref Guid g, IntPtr enumerator, IntPtr parent, int flags);
            [DllImport("setupapi.dll", SetLastError = true)]
            public static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr devInfo, ref Guid g, int index, ref SP_DEVICE_INTERFACE_DATA data);
            [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
            public static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr set, ref SP_DEVICE_INTERFACE_DATA data, IntPtr detail, int size, out int required, IntPtr devInfo);
            [DllImport("setupapi.dll")] public static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);

            [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
            public static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr sec, uint disp, uint flags, IntPtr template);
        }
    }
}
