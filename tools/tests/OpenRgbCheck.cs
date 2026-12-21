using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace Prism
{
    static class OpenRgbCheck
    {
        private const uint ControllerId = 712;
        private const string HidPath = @"\\?\hid#vid_048d&pid_5711&mi_01#7&abc&1&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}";
        private static readonly byte[] Magic = Encoding.ASCII.GetBytes("ORGB");

        private sealed class Packet
        {
            internal readonly uint Id, Command;
            internal readonly byte[] Data;
            internal Packet(uint id, uint command, byte[] data) { Id = id; Command = command; Data = data; }
        }

        private sealed class Server : IDisposable
        {
            private readonly TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            private readonly Thread thread;
            internal int Port { get; private set; }
            internal Exception Error;

            internal Server(Action<TcpListener> script)
            {
                listener.Start();
                Port = ((IPEndPoint)listener.LocalEndpoint).Port;
                thread = new Thread(() =>
                {
                    try { script(listener); }
                    catch (Exception ex) { Error = ex; }
                }) { IsBackground = true };
                thread.Start();
            }

            internal bool Finished() { return thread.Join(3000) && Error == null; }

            public void Dispose()
            {
                listener.Stop();
                thread.Join(3000);
            }
        }

        private static BinaryReader Receive(TcpClient client)
        {
            client.ReceiveTimeout = 3000;
            return new BinaryReader(client.GetStream());
        }

        private static Packet Expect(BinaryReader input, uint command, uint id)
        {
            Require(Encoding.ASCII.GetString(input.ReadBytes(4)) == "ORGB", "missing packet magic");
            uint actualId = input.ReadUInt32(), actualCommand = input.ReadUInt32();
            Require(actualId == id && actualCommand == command, "unexpected command or controller");
            int size = input.ReadInt32();
            Require(size >= 0 && size < 1024 * 1024, "invalid outgoing length");
            byte[] data = input.ReadBytes(size);
            Require(data.Length == size, "short outgoing frame");
            return new Packet(actualId, actualCommand, data);
        }

        private static void Send(NetworkStream stream, uint command, uint id, byte[] data, int advertised = -1)
        {
            using (var output = new BinaryWriter(stream, Encoding.UTF8, true))
            {
                output.Write(Magic);
                output.Write(id);
                output.Write(command);
                output.Write(advertised < 0 ? data.Length : advertised);
                output.Write(data);
            }
        }

        private static void Require(bool condition, string error)
        {
            if (!condition) throw new InvalidDataException(error);
        }

        private static byte[] Bytes(Action<BinaryWriter> write)
        {
            using (var buffer = new MemoryStream())
            {
                using (var output = new BinaryWriter(buffer, Encoding.UTF8, true)) write(output);
                return buffer.ToArray();
            }
        }

        private static void StringValue(BinaryWriter output, string text)
        {
            byte[] data = Encoding.UTF8.GetBytes(text + "\0");
            output.Write((ushort)data.Length);
            output.Write(data);
        }

        private static byte[] Controller(bool badMatrix = false, bool badString = false)
        {
            byte[] body = Bytes(output =>
            {
                output.Write(5);
                if (badString)
                {
                    output.Write(ushort.MaxValue);
                    return;
                }
                StringValue(output, "Desk LEDs");
                StringValue(output, "Fixture vendor");
                StringValue(output, "Fixture controller");
                StringValue(output, "1.0");
                StringValue(output, "PRIVATE-SERIAL");
                StringValue(output, "HID: " + HidPath);
                output.Write((ushort)1); // Controller mode count.
                output.Write(0);
                StringValue(output, "Direct");
                for (int i = 0; i < 11; i++) output.Write(i);
                output.Write((ushort)1);
                output.Write(0x00ffffffu);
                output.Write((ushort)1); // Zone count.
                StringValue(output, "Matrix");
                output.Write(2);
                output.Write(2);
                output.Write(2);
                output.Write(2);
                output.Write((ushort)16);
                output.Write(badMatrix ? int.MaxValue : 1);
                output.Write(2);
                output.Write(0);
                output.Write(1);
                output.Write((ushort)1); // Segment.
                StringValue(output, "First LED");
                output.Write(0);
                output.Write(0);
                output.Write(1);
                output.Write((ushort)0); // No segment matrix.
                output.Write(0); // Segment flags.
                output.Write(0); // Zone flags.
                output.Write(-1); // Zone active mode.
                output.Write((ushort)0);
                StringValue(output, "");
                output.Write((ushort)2); // LEDs.
                StringValue(output, "Left");
                StringValue(output, "Right");
                output.Write((ushort)2); // Colors.
                output.Write(0u);
                output.Write(0u);
                output.Write((ushort)2); // Display names.
                StringValue(output, "Left LED");
                StringValue(output, "Right LED");
                output.Write(0u); // Device flags.
                StringValue(output, "Desk controller");
                output.Write(3u);
                output.Write(new byte[] { (byte)'{', (byte)'}', 0 });
            });
            return Bytes(output => { output.Write(body.Length + 4); output.Write(body); });
        }

        private static void Version(BinaryReader input, NetworkStream stream, uint server = 7)
        {
            Require(BitConverter.ToUInt32(Expect(input, 40, 0).Data, 0) == 6, "wrong requested version");
            Send(stream, 40, 0, Bytes(output => output.Write(server)));
            if (server < 6) return;
            Require(Encoding.ASCII.GetString(Expect(input, 50, 0).Data) == "Lumos\0", "client name");
            Require(BitConverter.ToUInt32(Expect(input, 52, 0).Data, 0) == 1, "unexpected client permissions");
            Send(stream, 53, 0, Bytes(output => output.Write(1u)));
        }

        private static void Inventory(BinaryReader input, NetworkStream stream, params uint[] ids)
        {
            Expect(input, 0, 0);
            Send(stream, 0, 0, Bytes(output =>
            {
                output.Write((uint)ids.Length);
                foreach (uint id in ids) output.Write(id);
            }));
        }

        private static void Describe(BinaryReader input, NetworkStream stream, uint id)
        {
            Require(BitConverter.ToUInt32(Expect(input, 1, id).Data, 0) == 6, "client did not negotiate version 6");
            Send(stream, 1, id, Controller());
        }

        private static bool Reject(Action<BinaryReader, NetworkStream> reply, bool negotiateOnly = false)
        {
            using (var server = new Server(listener =>
            {
                using (var client = listener.AcceptTcpClient())
                {
                    var input = Receive(client);
                    if (!negotiateOnly) Version(input, client.GetStream());
                    reply(input, client.GetStream());
                }
            }))
            using (var client = new TcpClient(AddressFamily.InterNetwork))
            {
                var sdk = new OpenRgbSdk(client);
                bool rejected = false;
                try
                {
                    sdk.Connect(server.Port);
                    sdk.Controllers(new OpenRgbController[0]);
                }
                catch (IOException) { rejected = true; }
                catch (InvalidDataException) { rejected = true; }
                return rejected && server.Finished();
            }
        }

        internal static void Run(Action<bool, string> check)
        {
            check(!new Settings().OpenRgbEnabled && new Settings().OpenRgbPort == 6742, "OpenRGB is off by default");
            check(Reject((input, stream) => Version(input, stream, 5), true),
                "OpenRGB rejects indexed protocols before requesting controllers");
            check(Reject((input, stream) =>
            {
                Expect(input, 0, 0);
                Send(stream, 0, 0, new byte[0], int.MaxValue);
            }), "OpenRGB rejects an oversized packet before allocating its payload");
            check(Reject((input, stream) =>
            {
                Expect(input, 0, 0);
                Send(stream, 0, 0, new byte[2], 8);
            }), "OpenRGB rejects truncated TCP payloads");
            check(Reject((input, stream) =>
            {
                Expect(input, 0, 0);
                stream.Write(new byte[] { (byte)'O', (byte)'R' }, 0, 2);
            }), "OpenRGB rejects a truncated TCP header");
            check(Reject((input, stream) =>
            {
                Expect(input, 0, 0);
                Send(stream, 0, 0, Bytes(output => { output.Write(2u); output.Write(ControllerId); output.Write(ControllerId); }));
            }), "OpenRGB rejects duplicate controller IDs");
            check(Reject((input, stream) =>
            {
                Expect(input, 0, 0);
                Send(stream, 0, 0, Bytes(output => output.Write(uint.MaxValue)));
            }), "OpenRGB rejects unbounded controller counts");
            check(Reject((input, stream) => MalformedController(input, stream, Controller(badMatrix: true))),
                "OpenRGB rejects a matrix whose dimensions exceed its declared length");
            check(Reject((input, stream) => MalformedController(input, stream, Controller(badString: true))),
                "OpenRGB rejects a controller with an invalid string length");
            check(Reject((input, stream) => { Expect(input, 40, 0); Thread.Sleep(1100); }, true),
                "OpenRGB times out when the local server stalls");
            CheckBridge(check);
            CheckSavedApprovals(check);
        }

        private static void MalformedController(BinaryReader input, NetworkStream stream, byte[] malformed)
        {
            Expect(input, 0, 0);
            Send(stream, 0, 0, Bytes(output => { output.Write(1u); output.Write(ControllerId); }));
            Expect(input, 1, ControllerId);
            Send(stream, 1, ControllerId, malformed);
        }

        private static void CheckBridge(Action<bool, string> check)
        {
            using (var colorReceived = new ManualResetEventSlim())
            using (var server = new Server(listener =>
            {
                using (var first = listener.AcceptTcpClient())
                {
                    var input = Receive(first);
                    Version(input, first.GetStream());
                    Inventory(input, first.GetStream(), ControllerId);
                    Describe(input, first.GetStream(), ControllerId);
                    Expect(input, 1100, ControllerId);
                    var colors = Expect(input, 1050, ControllerId).Data;
                    Require(BitConverter.ToUInt32(colors, 0) == 14 && BitConverter.ToUInt16(colors, 4) == 2 &&
                        colors[6] == 16 && colors[7] == 32 && colors[8] == 48 && colors[9] == 0 && colors[10] == 16,
                        "incorrect RGBX frame");
                    colorReceived.Set();
                    var black = Expect(input, 1050, ControllerId).Data;
                    for (int i = 6; i < black.Length; i++) Require(black[i] == 0, "power-down left a nonzero channel");
                    Expect(input, 0, 0);
                    Send(first.GetStream(), 0, 0, Bytes(output => { output.Write(1u); output.Write(ControllerId); }));
                    Send(first.GetStream(), 100, 0, new byte[0]);
                    Inventory(input, first.GetStream(), 991);
                    Describe(input, first.GetStream(), 991);
                }
                using (var second = listener.AcceptTcpClient())
                {
                    var input = Receive(second);
                    Version(input, second.GetStream());
                    Inventory(input, second.GetStream(), 999);
                    Describe(input, second.GetStream(), 999);
                    // The worker accepts grants only from the current inventory.
                    Thread.Sleep(350);
                    Require(!second.GetStream().DataAvailable, "reconnected controller received an unapproved update");
                }
            }))
            using (var bridge = new OpenRgbBridge())
            {
                bridge.Configure(true, server.Port);
                bool connected = SpinWait.SpinUntil(() => bridge.Snapshot.Controllers.Length == 1, 3000);
                check(connected, "OpenRGB enumerates a controller on loopback");
                if (!connected) return;
                var controller = bridge.Snapshot.Controllers[0];
                check(controller.Id == ControllerId && controller.Name == "Desk controller" &&
                    controller.Leds == 2 && controller.Direct, "OpenRGB negotiates stable IDs and parses controller metadata");
                check(OpenRgbBridge.DuplicatesNative(controller, new[] { new NativeDevice(HidPath.ToUpperInvariant()) }) &&
                    !OpenRgbBridge.DuplicatesNative(controller, new[] { new NativeDevice(HidPath.Replace("abc", "def")) }),
                    "OpenRGB matches HID-prefixed locations to exact native paths only");
                check(!bridge.Queue(controller, new byte[6]), "OpenRGB discovery starts with controller writes disabled");
                bridge.Allow(new[] { controller });
                var device = new OpenRgbBridge.Device(bridge, controller);
                device.SetColor(16, 32, 48);
                check(colorReceived.Wait(1800), "OpenRGB sends an approved RGBX frame");
                var jobs = PowerOff.Start(new EffectEngine(), new List<IDevice> { device });
                check(PowerOff.Wait(jobs, 1800).Contains(": off"), "OpenRGB power-down flushes black through the normal lighting worker");
                check(SpinWait.SpinUntil(() => Array.Exists(bridge.Snapshot.Controllers, item => item.Id == 999), 5000),
                    "OpenRGB refreshes controller IDs and reconnects after disconnect");
                check(!bridge.Queue(controller, new byte[6]) &&
                    Array.TrueForAll(bridge.Snapshot.Controllers, item => !bridge.Queue(item, new byte[6])),
                    "OpenRGB drops stale controller grants after hotplug and reconnect");
                check(server.Finished(), "fake OpenRGB server verified negotiation, frames and reconnect");
            }
        }

        private static void CheckSavedApprovals(Action<bool, string> check)
        {
            var model = new OpenRgbController(ControllerId, "Display name", HidPath, 2, true, "Test controller");
            var renamed = new OpenRgbController(999, "Renamed", "HID: " + HidPath.ToUpperInvariant(), 2, true, "Test controller");
            check(model.Identity == renamed.Identity &&
                model.Identity != new OpenRgbController(999, "Display name", HidPath, 3, true, "Test controller").Identity &&
                model.Identity != new OpenRgbController(999, "Display name", HidPath + "different", 2, true, "Test controller").Identity &&
                model.Identity != new OpenRgbController(999, "Display name", HidPath, 2, true, "Another model").Identity,
                "OpenRGB approval identity follows model name, normalized location and LED count across SDK IDs");
            var settings = Settings.Load();
            using (var firstFrame = new ManualResetEventSlim())
            using (var server = new Server(listener =>
            {
                using (var first = listener.AcceptTcpClient())
                {
                    var input = Receive(first);
                    var stream = first.GetStream();
                    Version(input, stream);
                    Inventory(input, stream, ControllerId);
                    Describe(input, stream, ControllerId);
                    Expect(input, 1100, ControllerId);
                    Expect(input, 1050, ControllerId);
                    firstFrame.Set();
                    Expect(input, 1050, ControllerId); // Lumos redetect with the saved approval.
                }
                using (var second = listener.AcceptTcpClient())
                {
                    var input = Receive(second);
                    var stream = second.GetStream();
                    Version(input, stream);
                    Inventory(input, stream, 999);
                    Describe(input, stream, 999);
                    Expect(input, 1100, 999);
                    Expect(input, 1050, 999); // Settings reload and reconnect with a different SDK ID.
                    Send(stream, 100, 0, new byte[0]);
                    Inventory(input, stream, 999, 991);
                    Describe(input, stream, 991);
                    Require(input.BaseStream.ReadByte() == -1, "ambiguous inventory received a write");
                }
            }))
            {
                settings.OpenRgbEnabled = true;
                settings.OpenRgbPort = server.Port;
                settings.SoftwareEffect = "";
                using (var lighting = new LightingService(false))
                {
                    lighting.Plugins.Drivers.Clear();
                    lighting.Apply(settings);
                    if (!WaitForInventory(lighting, settings, 1, check)) return;
                    var controller = lighting.OpenRgbCandidates.Single();
                    lighting.ApproveOpenRgb(settings, controller, true);
                    settings.Save();
                    var savedLine = File.ReadLines(Path.Combine(LumosData.Folder, "settings.ini"))
                        .Single(line => line.StartsWith("openRgbApprovals=", StringComparison.Ordinal));
                    check(savedLine == "openRgbApprovals=" + controller.Identity && controller.Identity.Length == 64,
                        "OpenRGB settings persist only the SHA-256 approval hash");
                    lighting.Apply(settings);
                    check(firstFrame.Wait(1800), "OpenRGB sends a frame after saving approval");
                    lighting.Redetect();
                    lighting.Apply(settings);
                    // Wait for the server to close only after it receives both frames.
                    check(SpinWait.SpinUntil(() => lighting.OpenRgbCandidates.Length == 0 &&
                        lighting.OpenRgbStatus.StartsWith("OpenRGB SDK unavailable", StringComparison.Ordinal), 2500),
                        "OpenRGB keeps the saved approval on Lumos redetect");
                }
                settings = Settings.Load().LightingSnapshot();
                using (var lighting = new LightingService(false))
                {
                    lighting.Plugins.Drivers.Clear();
                    var native = new NativeDriver();
                    lighting.Plugins.Drivers.Add(native.Id, native);
                    lighting.Apply(settings);
                    bool connected = SpinWait.SpinUntil(() =>
                    {
                        if (lighting.OpenRgbChanged) lighting.Apply(settings);
                        return lighting.OpenRgbStatus.StartsWith("Connected", StringComparison.Ordinal) && !lighting.OpenRgbChanged;
                    }, 2800);
                    check(connected && lighting.Devices.Any(device => device is NativeDevice) &&
                        !lighting.Devices.OfType<OpenRgbBridge.Device>().Any() && lighting.OpenRgbCandidates.Length == 0,
                        "OpenRGB rechecks native ownership before restoring saved approval");
                    lighting.Plugins.Drivers.Clear();
                    lighting.Redetect();
                    lighting.Apply(settings);
                    check(SpinWait.SpinUntil(() =>
                    {
                        if (lighting.OpenRgbChanged) lighting.Apply(settings);
                        return lighting.Devices.OfType<OpenRgbBridge.Device>().Any(device => device.Controller.Id == 999);
                    }, 2800), "OpenRGB restores the saved approval after restart and reconnect");
                    if (!WaitForInventory(lighting, settings, 2, check)) return;
                    var ambiguous = lighting.OpenRgbCandidates;
                    check(!ambiguous.Any(lighting.IsUniqueOpenRgb) && lighting.Devices.Count == 0 &&
                        settings.OpenRgbApprovals.Contains(ambiguous[0].Identity),
                        "OpenRGB suppresses both controllers when a saved identity becomes ambiguous");
                    lighting.ApproveOpenRgb(settings, ambiguous[0], false);
                    settings.Save();
                    check(Settings.Load().OpenRgbApprovals.Count == 0, "disabling OpenRGB control removes its saved approval");
                }
                check(server.Finished(), "fake OpenRGB server verified saved approval and collision suppression");
            }
        }

        private static bool WaitForInventory(LightingService lighting, Settings settings, int candidates, Action<bool, string> check)
        {
            bool found = SpinWait.SpinUntil(() =>
            {
                if (lighting.OpenRgbChanged) lighting.Apply(settings);
                return lighting.OpenRgbCandidates.Length == candidates;
            }, 2800);
            check(found, "OpenRGB discovers " + candidates + " disabled controller(s)");
            return found;
        }

        private sealed class NativeDriver : IDriver
        {
            public string Id { get { return "gigabyte-fusion2-usb"; } }
            public string Description { get { return "Fake native Fusion 2 driver"; } }
            public bool NeedsAdministrator { get { return false; } }
            public IEnumerable<IDevice> Detect(DeviceEntry entry, DetectContext context)
            {
                yield return new NativeDevice(HidPath, entry);
            }
        }

        private sealed class NativeDevice : IDevice, ILightingDevicePath
        {
            internal NativeDevice(string path, DeviceEntry entry = null) { InterfacePath = path; Entry = entry; }
            public string InterfacePath { get; private set; }
            public DeviceEntry Entry { get; private set; }
            public string Key { get { return "fake"; } }
            public string Name { get { return "Desk controller"; } }
            public string Detail { get { return ""; } }
            public int MaxFps { get { return 30; } }
            public void Set(Effect effect, byte r, byte g, byte b, byte brightness, int speed) { }
            public void SetColor(byte r, byte g, byte b) { }
            public void Off() { }
            public void Dispose() { }
        }
    }
}
