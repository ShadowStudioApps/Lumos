using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Prism
{
    internal interface IHidFeatureDevice : IDisposable
    {
        void SetFeature(byte[] report);
        byte[] GetFeature(byte reportId);
    }

    internal interface IHidFeatureDescriptor : IDisposable
    {
        HidDevice.FeatureValue[] Values { get; }
        HidDevice.FeatureButton[] Buttons { get; }
        bool IsInCollection(ushort index, ushort page, ushort usage);
        byte[] NewReport(byte id);
        long ReadValue(byte[] report, HidDevice.FeatureValue field, ushort usage);
        bool ReadButton(byte[] report, HidDevice.FeatureButton field, ushort usage);
        void WriteValue(byte[] report, HidDevice.FeatureValue field, ushort usage, long value, bool byIndex);
        void WriteButton(byte[] report, HidDevice.FeatureButton field, ushort usage, bool value, bool byIndex);
        void WriteValueArray(byte[] report, HidDevice.FeatureValue field, ushort usage, long[] values);
        int DataPosition(byte reportId, ushort dataIndex, bool button);
    }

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

    public sealed class HidDevice : IDisposable, IHidFeatureDevice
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
            return Open(info, Native.GENERIC_READ | Native.GENERIC_WRITE, Native.FILE_SHARE_READ | Native.FILE_SHARE_WRITE);
        }

        private static HidDevice Open(HidDeviceInfo info, uint access, uint share)
        {
            SafeFileHandle h = Native.CreateFile(info.Path, access, share, IntPtr.Zero, Native.OPEN_EXISTING, 0, IntPtr.Zero);
            if (h.IsInvalid)
            {
                int error = Marshal.GetLastWin32Error();
                h.Dispose();
                throw new Win32Exception(error, "Cannot open HID device");
            }
            return new HidDevice(h, info);
        }

        internal static HidDevice OpenLampArray(HidDeviceInfo info, out bool shared)
        {
            shared = false;
            try { return Open(info, Native.GENERIC_READ | Native.GENERIC_WRITE, Native.FILE_SHARE_READ); }
            catch (Win32Exception ex)
            {
                if (ex.NativeErrorCode != 5 && ex.NativeErrorCode != 32 && ex.NativeErrorCode != 33) throw;
                shared = true;
                return Open(info);
            }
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

        internal static FeatureDescriptor ReadFeatureDescriptor(HidDeviceInfo info)
        {
            using (HidDevice device = Open(info, 0, Native.FILE_SHARE_READ | Native.FILE_SHARE_WRITE))
                return new FeatureDescriptor(device.handle);
        }

        internal FeatureDescriptor GetFeatureDescriptor()
        {
            return new FeatureDescriptor(handle);
        }

        internal sealed class FeatureDescriptor : IHidFeatureDescriptor
        {
            private IntPtr data;
            private readonly Native.HIDP_LINK_COLLECTION_NODE[] collections;
            internal readonly int ReportLength;
            public FeatureValue[] Values { get; private set; }
            public FeatureButton[] Buttons { get; private set; }

            internal FeatureDescriptor(SafeFileHandle handle)
            {
                if (!Native.HidD_GetPreparsedData(handle, out data))
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "HidD_GetPreparsedData failed");
                try
                {
                    Native.HIDP_CAPS caps;
                    Check(Native.HidP_GetCaps(data, out caps), "HidP_GetCaps");
                    ReportLength = caps.FeatureReportByteLength;

                    ushort valueCount = caps.NumberFeatureValueCaps;
                    var values = new FeatureValue[valueCount];
                    if (valueCount != 0)
                        Check(Native.HidP_GetValueCaps(Native.Feature, values, ref valueCount, data), "HidP_GetValueCaps");
                    Array.Resize(ref values, valueCount);
                    Values = values;

                    ushort buttonCount = caps.NumberFeatureButtonCaps;
                    var buttons = new FeatureButton[buttonCount];
                    if (buttonCount != 0)
                        Check(Native.HidP_GetButtonCaps(Native.Feature, buttons, ref buttonCount, data), "HidP_GetButtonCaps");
                    Array.Resize(ref buttons, buttonCount);
                    Buttons = buttons;

                    uint collectionCount = caps.NumberLinkCollectionNodes;
                    collections = new Native.HIDP_LINK_COLLECTION_NODE[collectionCount];
                    Check(Native.HidP_GetLinkCollectionNodes(collections, ref collectionCount, data),
                        "HidP_GetLinkCollectionNodes");
                }
                catch
                {
                    Dispose();
                    throw;
                }
            }

            public bool IsInCollection(ushort index, ushort page, ushort usage)
            {
                while (index != 0)
                {
                    var node = collections[index];
                    if (node.UsagePage == page && node.Usage == usage) return true;
                    index = node.Parent;
                }
                return false;
            }

            public long ReadValue(byte[] report, FeatureValue field, ushort usage)
            {
                if (report[0] != field.ReportId)
                    throw new InvalidOperationException(string.Format(
                        "Usage 0x{0:X2} expected report 0x{1:X2}, received 0x{2:X2}.", usage, field.ReportId, report[0]));
                uint raw;
                Check(Native.HidP_GetUsageValue(Native.Feature, field.UsagePage, field.LinkCollection,
                    usage, out raw, data, report, report.Length), "HidP_GetUsageValue");
                long value = raw;
                if (field.LogicalMin < 0 && (value & (1L << (field.BitSize - 1))) != 0)
                    value -= 1L << field.BitSize;
                ValidateValue(field, value, usage);
                return value;
            }

            internal byte[] BuildValueReport(FeatureValue field, ushort usage, long value)
            {
                byte[] report = NewReport(field.ReportId);
                WriteValue(report, field, usage, value, false);
                return report;
            }

            public byte[] NewReport(byte id)
            {
                var report = new byte[ReportLength];
                Check(Native.HidP_InitializeReportForID(Native.Feature, id, data, report, report.Length),
                    "HidP_InitializeReportForID");
                return report;
            }

            public void WriteValue(byte[] report, FeatureValue field, ushort usage, long value, bool byIndex)
            {
                ValidateValue(field, value, usage);
                if (byIndex)
                {
                    WriteData(report, field.DataIndexFor(usage), unchecked((uint)value));
                    return;
                }
                Check(Native.HidP_SetUsageValue(Native.Feature, field.UsagePage, field.LinkCollection,
                    usage, unchecked((uint)value), data, report, report.Length), "HidP_SetUsageValue");
            }

            public bool ReadButton(byte[] report, FeatureButton field, ushort usage)
            {
                if (report[0] != field.ReportId) throw new InvalidOperationException("Unexpected HID button report ID.");
                uint count = Native.HidP_MaxUsageListLength(Native.Feature, field.UsagePage, data);
                var usages = new ushort[count];
                Check(Native.HidP_GetUsages(Native.Feature, field.UsagePage, field.LinkCollection,
                    usages, ref count, data, report, report.Length), "HidP_GetUsages");
                return Array.IndexOf(usages, usage, 0, (int)count) >= 0;
            }

            public void WriteButton(byte[] report, FeatureButton field, ushort usage, bool value, bool byIndex)
            {
                // An initialized report has all buttons unset.
                if (!value) return;
                if (byIndex)
                {
                    WriteData(report, field.DataIndexFor(usage), 1);
                    return;
                }
                uint count = 1;
                Check(Native.HidP_SetUsages(Native.Feature, field.UsagePage, field.LinkCollection,
                    new[] { usage }, ref count, data, report, report.Length), "HidP_SetUsages");
            }

            public void WriteValueArray(byte[] report, FeatureValue field, ushort usage, long[] values)
            {
                if (field.IsRange != 0 || values.Length != field.ReportCount || field.BitSize == 0 || field.BitSize > 32)
                    throw new InvalidOperationException("Invalid HID usage value array.");
                var packed = new byte[((int)field.BitSize * values.Length + 7) / 8];
                for (int i = 0; i < values.Length; i++)
                {
                    ValidateValue(field, values[i], usage);
                    uint value = unchecked((uint)values[i]);
                    for (int bit = 0; bit < field.BitSize; bit++)
                    {
                        int offset = i * field.BitSize + bit;
                        packed[offset / 8] |= (byte)(((value >> bit) & 1) << (offset % 8));
                    }
                }
                Check(Native.HidP_SetUsageValueArray(Native.Feature, field.UsagePage, field.LinkCollection,
                    usage, packed, checked((ushort)packed.Length), data, report, report.Length), "HidP_SetUsageValueArray");
            }

            private void WriteData(byte[] report, ushort index, uint value)
            {
                uint count = 1;
                var item = new Native.HIDP_DATA { DataIndex = index, RawValue = value };
                Check(Native.HidP_SetData(Native.Feature, ref item, ref count, data, report, report.Length), "HidP_SetData");
            }

            public int DataPosition(byte reportId, ushort index, bool button)
            {
                // HID data indices are identifiers, not packet order. Ask the parser
                // to toggle the indexed field in scratch reports to locate it.
                byte[] clear = NewReport(reportId);
                byte[] set = NewReport(reportId);
                if (!button) WriteData(clear, index, 0);
                WriteData(set, index, 1);
                for (int i = 1; i < clear.Length; i++)
                {
                    int changed = clear[i] ^ set[i];
                    if (changed == 0) continue;
                    int bit = 0;
                    while ((changed & (1 << bit)) == 0) bit++;
                    return i * 8 + bit;
                }
                throw new InvalidOperationException("The HID parser could not locate a repeated feature field.");
            }

            internal static void ValidateValue(FeatureValue field, long value, ushort usage)
            {
                long max = field.Maximum;
                if (value < field.LogicalMin || value > max)
                    throw new InvalidOperationException(string.Format(
                        "Usage 0x{0:X2} value {1} is outside descriptor range {2}..{3}.",
                        usage, value, field.LogicalMin, max));
            }

            private static void Check(int status, string operation)
            {
                if (status != Native.HIDP_STATUS_SUCCESS)
                    throw new InvalidOperationException(string.Format("{0} failed (HID status 0x{1:X8}).", operation, status));
            }

            public void Dispose()
            {
                if (data == IntPtr.Zero) return;
                Native.HidD_FreePreparsedData(data);
                data = IntPtr.Zero;
            }
        }

        // Offsets here are from the Windows HIDP_*_CAPS ABI, not from a device's reports.
        [StructLayout(LayoutKind.Explicit, Size = 72)]
        internal struct FeatureValue
        {
            [FieldOffset(0)] internal ushort UsagePage;
            [FieldOffset(2)] internal byte ReportId;
            [FieldOffset(3)] internal byte IsAlias;
            [FieldOffset(6)] internal ushort LinkCollection;
            [FieldOffset(12)] internal byte IsRange;
            [FieldOffset(18)] internal ushort BitSize;
            [FieldOffset(20)] internal ushort ReportCount;
            [FieldOffset(40)] internal int LogicalMin;
            [FieldOffset(44)] internal int LogicalMax;
            [FieldOffset(56)] internal ushort UsageMin;
            [FieldOffset(58)] internal ushort UsageMax;
            [FieldOffset(68)] internal ushort DataIndex;

            internal long Maximum { get { return LogicalMin < 0 ? LogicalMax : (long)unchecked((uint)LogicalMax); } }
            internal bool HasValidRange
            {
                get
                {
                    if (BitSize < 1 || BitSize > 32 || Maximum < LogicalMin) return false;
                    long magnitude = 1L << (LogicalMin < 0 ? BitSize - 1 : BitSize);
                    return LogicalMin >= -magnitude && Maximum < magnitude;
                }
            }
            internal ushort DataIndexFor(ushort usage) { return (ushort)(DataIndex + (IsRange == 0 ? 0 : usage - UsageMin)); }

            internal bool HasUsage(ushort usage)
            {
                return IsRange == 0 ? usage == UsageMin : usage >= UsageMin && usage <= UsageMax;
            }
        }

        [StructLayout(LayoutKind.Explicit, Size = 72)]
        internal struct FeatureButton
        {
            [FieldOffset(0)] internal ushort UsagePage;
            [FieldOffset(2)] internal byte ReportId;
            [FieldOffset(3)] internal byte IsAlias;
            [FieldOffset(6)] internal ushort LinkCollection;
            [FieldOffset(12)] internal byte IsRange;
            [FieldOffset(16)] internal ushort ReportCount;
            [FieldOffset(56)] internal ushort UsageMin;
            [FieldOffset(58)] internal ushort UsageMax;
            [FieldOffset(68)] internal ushort DataIndex;

            internal bool HasUsage(ushort usage)
            {
                return IsRange == 0 ? usage == UsageMin : usage >= UsageMin && usage <= UsageMax;
            }

            internal ushort DataIndexFor(ushort usage) { return (ushort)(DataIndex + (IsRange == 0 ? 0 : usage - UsageMin)); }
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
            public const int Feature = 2; // HidP_Feature

            [StructLayout(LayoutKind.Sequential)]
            public struct HIDP_DATA
            {
                public ushort DataIndex;
                public ushort Reserved;
                public uint RawValue;
            }

            [StructLayout(LayoutKind.Sequential)]
            public struct HIDP_LINK_COLLECTION_NODE
            {
                public ushort Usage;
                public ushort UsagePage;
                public ushort Parent;
                public ushort NumberOfChildren;
                public ushort NextSibling;
                public ushort FirstChild;
                public uint Flags;
                public IntPtr UserContext;
            }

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
            [DllImport("hid.dll", SetLastError = true)]
            [return: MarshalAs(UnmanagedType.U1)]
            public static extern bool HidD_GetPreparsedData(SafeFileHandle h, out IntPtr data);
            [DllImport("hid.dll")] public static extern bool HidD_FreePreparsedData(IntPtr data);
            [DllImport("hid.dll")] public static extern int HidP_GetCaps(IntPtr data, out HIDP_CAPS caps);
            [DllImport("hid.dll")] public static extern int HidP_GetValueCaps(int type, [Out] FeatureValue[] caps, ref ushort count, IntPtr data);
            [DllImport("hid.dll")] public static extern int HidP_GetButtonCaps(int type, [Out] FeatureButton[] caps, ref ushort count, IntPtr data);
            [DllImport("hid.dll")] public static extern int HidP_GetLinkCollectionNodes([Out] HIDP_LINK_COLLECTION_NODE[] nodes, ref uint count, IntPtr data);
            [DllImport("hid.dll")] public static extern int HidP_InitializeReportForID(int type, byte reportId, IntPtr data, [Out] byte[] report, int length);
            [DllImport("hid.dll")] public static extern int HidP_GetUsageValue(int type, ushort page, ushort collection,
                ushort usage, out uint value, IntPtr data, byte[] report, int length);
            [DllImport("hid.dll")] public static extern int HidP_SetUsageValue(int type, ushort page, ushort collection,
                ushort usage, uint value, IntPtr data, [In, Out] byte[] report, int length);
            [DllImport("hid.dll")] public static extern int HidP_SetUsageValueArray(int type, ushort page, ushort collection,
                ushort usage, byte[] values, ushort valuesLength, IntPtr data, [In, Out] byte[] report, int length);
            [DllImport("hid.dll")] public static extern uint HidP_MaxUsageListLength(int type, ushort page, IntPtr data);
            [DllImport("hid.dll")] public static extern int HidP_GetUsages(int type, ushort page, ushort collection,
                [Out] ushort[] usages, ref uint count, IntPtr data, byte[] report, int length);
            [DllImport("hid.dll")] public static extern int HidP_SetUsages(int type, ushort page, ushort collection,
                ushort[] usages, ref uint count, IntPtr data, [In, Out] byte[] report, int length);
            [DllImport("hid.dll")] public static extern int HidP_SetData(int type, ref HIDP_DATA value, ref uint count,
                IntPtr data, [In, Out] byte[] report, int length);
            [DllImport("hid.dll", SetLastError = true)]
            [return: MarshalAs(UnmanagedType.U1)]
            public static extern bool HidD_SetFeature(SafeFileHandle h, byte[] buf, int len);
            [DllImport("hid.dll", SetLastError = true)]
            [return: MarshalAs(UnmanagedType.U1)]
            public static extern bool HidD_GetFeature(SafeFileHandle h, [In, Out] byte[] buf, int len);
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
