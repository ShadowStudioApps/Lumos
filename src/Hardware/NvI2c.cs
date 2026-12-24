using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Prism
{
    // Raw I2C access to NVIDIA GPUs through nvapi64.dll, which ships with the NVIDIA driver.
    // Runs in user mode: no extra driver and no administrator rights.
    public sealed class NvGpu
    {
        public IntPtr Handle;
        public ushort Vendor, Device, SubVendor, SubDevice;

        public override string ToString()
        {
            return string.Format("{0:X4}:{1:X4} sub {2:X4}:{3:X4}", Vendor, Device, SubVendor, SubDevice);
        }
    }

    public static class NvI2c
    {
        internal static string LightingBlockReason(NvGpu gpu)
        {
            return gpu.Vendor == 0x10DE && gpu.Device == 0x2B85
                ? "RTX 5090 (PCI 10DE:2B85) lighting is blocked because a read at I2C address 0x75 can hang the GPU's I2C engine."
                : null;
        }

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate IntPtr QueryInterfaceFn(uint id);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int InitializeFn();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int EnumGpusFn([Out] IntPtr[] handles, out int count);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int PciIdsFn(IntPtr gpu, out uint deviceId, out uint subSystemId, out uint revision, out uint extDeviceId);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int I2cFn(IntPtr gpu, IntPtr info, out uint unknown);

        [DllImport("nvapi64.dll", EntryPoint = "nvapi_QueryInterface", CallingConvention = CallingConvention.Cdecl)]
        static extern IntPtr NvQueryInterface(uint id);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr GetModuleHandle(string lpModuleName);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern uint GetModuleFileName(IntPtr hModule, System.Text.StringBuilder lpFilename, int nSize);

        internal static Action<string> Report { get; set; }
        static bool loggedPath;

        static readonly object sync = new object();
        static bool ready;
        static EnumGpusFn enumGpus;
        static PciIdsFn pciIds;
        static I2cFn readEx, writeEx;
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int ThermalFn(IntPtr gpu, int sensorIndex, IntPtr settings);
        static ThermalFn thermal;

        // NV_I2C_INFO_V3 on x64: 64 bytes, version = (3 << 16) | 64.
        const int InfoSize = 64;
        const uint InfoVersion = (3u << 16) | InfoSize;

        static T Fn<T>(uint id) where T : class
        {
            IntPtr p = NvQueryInterface(id);
            if (p == IntPtr.Zero) throw new InvalidOperationException(string.Format("NVAPI function 0x{0:X8} unavailable", id));
            return Marshal.GetDelegateForFunctionPointer(p, typeof(T)) as T;
        }

        static void EnsureReady()
        {
            if (ready) return;
            if (IntPtr.Size != 8) throw new PlatformNotSupportedException("Lumos needs a 64-bit process for NVAPI.");
            int status = Fn<InitializeFn>(0x0150E828)();
            if (!loggedPath)
            {
                loggedPath = true;
                IntPtr mod = GetModuleHandle("nvapi64.dll");
                if (mod != IntPtr.Zero && Report != null)
                {
                    var sb = new System.Text.StringBuilder(1024);
                    if (GetModuleFileName(mod, sb, sb.Capacity) > 0)
                        Report("Loaded nvapi64.dll from " + sb.ToString());
                }
            }
            if (status != 0) throw new InvalidOperationException("NvAPI_Initialize failed: " + status);
            enumGpus = Fn<EnumGpusFn>(0xE5AC921F);
            pciIds = Fn<PciIdsFn>(0x2DDFB66E);
            readEx = Fn<I2cFn>(0x4D7B0709);
            writeEx = Fn<I2cFn>(0x283AC65A);
            ready = true;
        }

        public static List<NvGpu> EnumerateGpus()
        {
            lock (sync)
            {
                EnsureReady();
                var handles = new IntPtr[64];
                int count;
                int status = enumGpus(handles, out count);
                if (status != 0) throw new InvalidOperationException("NvAPI_EnumPhysicalGPUs failed: " + status);
                var list = new List<NvGpu>();
                for (int i = 0; i < count; i++)
                {
                    uint dev, sub, rev, ext;
                    if (pciIds(handles[i], out dev, out sub, out rev, out ext) != 0) continue;
                    list.Add(new NvGpu
                    {
                        Handle = handles[i],
                        Vendor = (ushort)(dev & 0xFFFF),
                        Device = (ushort)(dev >> 16),
                        SubVendor = (ushort)(sub & 0xFFFF),
                        SubDevice = (ushort)(sub >> 16),
                    });
                }
                return list;
            }
        }

        // GPU core temperature in degrees C (NvAPI_GPU_GetThermalSettings, struct V2), NaN if unavailable.
        public static float Temperature(NvGpu gpu)
        {
            lock (sync)
            {
                EnsureReady();
                if (thermal == null) thermal = Fn<ThermalFn>(0xE3640A56);
                const int size = 8 + 3 * 20; // version, count, 3 sensors of 5 ints
                IntPtr p = Marshal.AllocHGlobal(size);
                try
                {
                    for (int i = 0; i < size; i++) Marshal.WriteByte(p, i, 0);
                    Marshal.WriteInt32(p, 0, (2 << 16) | size);
                    if (thermal(gpu.Handle, 15 /* all sensors */, p) != 0) return float.NaN;
                    if (Marshal.ReadInt32(p, 4) < 1) return float.NaN;
                    return Marshal.ReadInt32(p, 8 + 12); // sensor[0].currentTemp
                }
                finally
                {
                    Marshal.FreeHGlobal(p);
                }
            }
        }

        // Raw write (no register byte) of data to a 7-bit I2C address.
        public static void Write(NvGpu gpu, byte address, byte[] data)
        {
            Transfer(gpu, address, data, false);
        }

        // Raw read (no register byte) of length bytes.
        public static byte[] Read(NvGpu gpu, byte address, int length)
        {
            var data = new byte[length];
            Transfer(gpu, address, data, true);
            return data;
        }

        static void Transfer(NvGpu gpu, byte address, byte[] data, bool read)
        {
            string blocked = LightingBlockReason(gpu);
            if (blocked != null) throw new InvalidOperationException(blocked);
            lock (sync)
            {
                EnsureReady();
                IntPtr info = Marshal.AllocHGlobal(InfoSize);
                IntPtr buf = Marshal.AllocHGlobal(data.Length);
                try
                {
                    for (int i = 0; i < InfoSize; i++) Marshal.WriteByte(info, i, 0);
                    if (!read) Marshal.Copy(data, 0, buf, data.Length);
                    Marshal.WriteInt32(info, 0, (int)InfoVersion);
                    Marshal.WriteInt32(info, 4, 0);             // display_mask
                    Marshal.WriteByte(info, 8, 0);              // is_ddc_port
                    Marshal.WriteByte(info, 9, (byte)(address << 1));
                    Marshal.WriteIntPtr(info, 16, IntPtr.Zero); // i2c_reg_address
                    Marshal.WriteInt32(info, 24, 0);            // reg_addr_size
                    Marshal.WriteIntPtr(info, 32, buf);         // data
                    Marshal.WriteInt32(info, 40, data.Length);  // size
                    Marshal.WriteInt32(info, 44, 0xFFFF);       // i2c_speed (deprecated field)
                    Marshal.WriteInt32(info, 48, 0);            // i2c_speed_khz = default
                    Marshal.WriteByte(info, 52, 1);             // port_id
                    Marshal.WriteInt32(info, 56, 1);            // is_port_id_set
                    uint unknown;
                    int status = read ? readEx(gpu.Handle, info, out unknown) : writeEx(gpu.Handle, info, out unknown);
                    if (status != 0)
                        throw new Win32Exception(string.Format("NVAPI I2C {0} at 0x{1:X2} failed: {2}", read ? "read" : "write", address, status));
                    if (read) Marshal.Copy(buf, data, 0, data.Length);
                }
                finally
                {
                    Marshal.FreeHGlobal(buf);
                    Marshal.FreeHGlobal(info);
                }
            }
        }
    }
}
