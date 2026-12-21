using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace Prism
{
    internal sealed class OpenRgbController
    {
        internal readonly uint Id;
        internal readonly string Name, Location, Identity;
        internal readonly int Leds;
        internal readonly bool Direct;

        internal OpenRgbController(uint id, string name, string location, int leds, bool direct, string modelName)
        {
            Id = id;
            Name = name;
            Location = location;
            Leds = leds;
            Direct = direct;
            using (var sha = SHA256.Create())
            using (var tuple = new MemoryStream())
            using (var writer = new BinaryWriter(tuple, Encoding.UTF8))
            {
                // BinaryWriter length-prefixes the strings so adjacent fields cannot alias.
                writer.Write(modelName);
                string devicePath = OpenRgbBridge.InterfaceIdentity(location);
                writer.Write(devicePath == null ? location : devicePath.ToUpperInvariant());
                writer.Write(leds);
                writer.Flush();
                Identity = BitConverter.ToString(sha.ComputeHash(tuple.ToArray())).Replace("-", "");
            }
        }
    }

    // Wire format from the published OpenRGB SDK specification. Version 6 introduced
    // controller IDs that stay bound to the same device when the list changes.
    internal sealed class OpenRgbSdk
    {
        internal const int DefaultPort = 6742;
        internal const uint Protocol = 6;
        private const uint Count = 0, Describe = 1, Ack = 10, Version = 40, Name = 50, ServerName = 51,
            ClientFlags = 52, ServerFlags = 53, ListChanged = 100, DetectionStarted = 101,
            DetectionProgress = 102, DetectionEnded = 103, Update = 1050, CustomMode = 1100;
        private const int TimeoutMs = 800, MaxPacket = 1024 * 1024, MaxControllers = 128, MaxLeds = ushort.MaxValue;
        private readonly TcpClient socket;
        private NetworkStream stream;
        private bool listChanged;
        internal bool Detecting { get; private set; }

        internal OpenRgbSdk(TcpClient socket) { this.socket = socket; }

        internal void Connect(int port)
        {
            var result = socket.BeginConnect(IPAddress.Loopback, port, null, null);
            using (var finished = result.AsyncWaitHandle)
            {
                if (!finished.WaitOne(TimeoutMs)) throw new IOException("OpenRGB connection timed out.");
                socket.EndConnect(result);
            }
            socket.NoDelay = true;
            stream = socket.GetStream();
            stream.WriteTimeout = TimeoutMs;
            var response = Request(Version, 0, Number(Protocol));
            uint selected = response.Body.U32();
            response.Body.End();
            if (selected < Protocol) throw new InvalidDataException("OpenRGB SDK protocol 6 or later is required.");
            Send(Name, 0, Encoding.ASCII.GetBytes("Lumos\0"));
            Send(ClientFlags, 0, Number(1)); // RGBController API only.
        }

        internal List<OpenRgbController> Controllers(IEnumerable<OpenRgbController> previous)
        {
            var known = new Dictionary<uint, OpenRgbController>();
            foreach (var item in previous) known.Add(item.Id, item);
            listChanged = false;
            var clock = Stopwatch.StartNew();
            var packet = Request(Count, 0, new byte[0]);
            var ordered = ReadIds(packet.Body);
            var result = new List<OpenRgbController>(ordered.Count);
            foreach (uint id in ordered)
            {
                if (clock.ElapsedMilliseconds > 4000) throw new IOException("OpenRGB controller listing timed out.");
                OpenRgbController item;
                if (!known.TryGetValue(id, out item))
                    item = ReadController(id, Request(Describe, id, Number(Protocol)).Body);
                result.Add(item);
            }
            return result;
        }

        internal bool Poll()
        {
            for (int i = 0; i < 32 && socket.Client.Poll(0, SelectMode.SelectRead); i++)
                Notice(Receive(Stopwatch.StartNew()));
            return listChanged;
        }

        internal void SetDirect(OpenRgbController controller)
        {
            Send(CustomMode, controller.Id, new byte[0]);
        }

        internal void SetColors(OpenRgbController controller, byte[] rgb, bool flush)
        {
            if (rgb.Length != controller.Leds * 3) throw new ArgumentException("Invalid OpenRGB frame size.");
            var body = new byte[6 + controller.Leds * 4];
            Put(body, 0, (uint)body.Length);
            body[4] = (byte)controller.Leds;
            body[5] = (byte)(controller.Leds >> 8);
            for (int i = 0; i < controller.Leds; i++) Array.Copy(rgb, i * 3, body, 6 + i * 4, 3);
            Send(Update, controller.Id, body);
            // A later reply confirms the server drained the preceding TCP frame.
            if (flush && !ReadIds(Request(Count, 0, new byte[0]).Body).Contains(controller.Id))
                throw new IOException("The OpenRGB device disconnected during the black frame.");
        }

        private static List<uint> ReadIds(Cursor body)
        {
            int count = body.Limit(body.U32(), MaxControllers);
            var ids = new HashSet<uint>();
            var result = new List<uint>(count);
            for (int i = 0; i < count; i++)
            {
                uint id = body.U32();
                if (!ids.Add(id)) throw new InvalidDataException("Duplicate OpenRGB controller ID.");
                result.Add(id);
            }
            body.End();
            return result;
        }

        private Packet Request(uint command, uint id, byte[] data)
        {
            Send(command, id, data);
            var deadline = Stopwatch.StartNew();
            while (true)
            {
                Packet packet = Receive(deadline);
                if (packet.Command == command && packet.Id == id) return packet;
                Notice(packet);
            }
        }

        private void Notice(Packet packet)
        {
            var body = packet.Body;
            switch (packet.Command)
            {
                case ListChanged:
                    body.End();
                    listChanged = true;
                    break;
                case DetectionStarted:
                case DetectionEnded:
                    body.End();
                    Detecting = packet.Command == DetectionStarted;
                    if (!Detecting) listChanged = true;
                    break;
                case DetectionProgress:
                    body.CheckSize();
                    body.Limit(body.U32(), 100);
                    body.String();
                    body.End();
                    break;
                case ServerName:
                    body.String((uint)body.Remaining, 4096);
                    body.End();
                    break;
                case ServerFlags:
                    body.U32();
                    body.End();
                    break;
                case Ack:
                    uint command = body.U32(), status = body.U32();
                    body.End();
                    // A hot-unplug can invalidate an update already in flight.
                    if (status != 0 && status != 4)
                        throw new IOException(string.Format("OpenRGB rejected command {0} (status {1}).", command, status));
                    if (status == 4) listChanged = true;
                    break;
                // Unsolicited extensions have bounded envelopes and are never used.
            }
        }

        private void Send(uint command, uint id, byte[] data)
        {
            var message = new byte[16 + data.Length];
            message[0] = (byte)'O'; message[1] = (byte)'R'; message[2] = (byte)'G'; message[3] = (byte)'B';
            Put(message, 4, id);
            Put(message, 8, command);
            Put(message, 12, (uint)data.Length);
            Buffer.BlockCopy(data, 0, message, 16, data.Length);
            stream.Write(message, 0, message.Length);
        }

        private Packet Receive(Stopwatch deadline)
        {
            var header = new Cursor(ReceiveBytes(16, deadline));
            if (header.U32() != 0x4247524f) throw new InvalidDataException("Invalid OpenRGB packet signature.");
            uint id = header.U32(), command = header.U32();
            int size = header.Limit(header.U32(), MaxPacket);
            return new Packet { Id = id, Command = command, Body = new Cursor(ReceiveBytes(size, deadline)) };
        }

        private byte[] ReceiveBytes(int bytes, Stopwatch deadline)
        {
            var buffer = new byte[bytes];
            for (int position = 0; position < bytes;)
            {
                int remaining = TimeoutMs - (int)deadline.ElapsedMilliseconds;
                if (remaining <= 0) throw new IOException("OpenRGB response timed out.");
                stream.ReadTimeout = remaining;
                int received = stream.Read(buffer, position, bytes - position);
                if (received == 0) throw new EndOfStreamException("OpenRGB closed the connection.");
                position += received;
            }
            return buffer;
        }

        private static OpenRgbController ReadController(uint id, Cursor body)
        {
            body.CheckSize();
            body.U32(); // Controller type.
            string name = body.String();
            for (int i = 0; i < 4; i++) body.String(); // Vendor, description, version, serial.
            string location = body.String();
            int modeCount = body.Limit(body.U16(), 512);
            body.U32(); // Active mode or no-mode sentinel.
            bool direct = false;
            for (int i = 0; i < modeCount; i++)
            {
                string mode = ReadMode(body);
                direct |= mode.Equals("Direct", StringComparison.OrdinalIgnoreCase) ||
                    mode.Equals("Custom", StringComparison.OrdinalIgnoreCase);
            }
            int zones = body.Limit(body.U16(), 512);
            for (int zone = 0; zone < zones; zone++) ReadZone(body);
            int leds = body.U16();
            for (int led = 0; led < leds; led++) body.String();
            int colors = body.U16();
            body.Skip(colors * 4);
            int aliases = body.U16();
            for (int i = 0; i < aliases; i++) body.String();
            body.U32(); // Controller flags.
            string displayName = body.String();
            body.String(body.U32(), MaxPacket);
            body.End();
            return new OpenRgbController(id, DisplayName(displayName, name), location, leds, direct && colors == leds, name);
        }

        private static string DisplayName(string preferred, string fallback)
        {
            string name = string.IsNullOrWhiteSpace(preferred) ? fallback : preferred;
            if (string.IsNullOrWhiteSpace(name)) return "Controller";
            var safe = new StringBuilder();
            foreach (char c in name)
            {
                if (!char.IsControl(c)) safe.Append(c);
                if (safe.Length == 160) break;
            }
            return safe.Length == 0 ? "Controller" : safe.ToString();
        }

        private static string ReadMode(Cursor body)
        {
            string name = body.String();
            body.Skip(11 * 4); // Flags, limits and current mode settings.
            body.Skip(body.U16() * 4);
            return name;
        }

        private static void ReadZone(Cursor body)
        {
            body.String();
            body.U32(); // Zone type.
            uint minimum = body.U32(), maximum = body.U32();
            uint leds = body.U32();
            if (minimum > maximum || leds > MaxLeds)
                throw new InvalidDataException("Invalid OpenRGB zone limits.");
            ReadMatrix(body);
            int segments = body.Limit(body.U16(), 512);
            for (int i = 0; i < segments; i++)
            {
                body.String();
                body.U32(); // Segment type.
                uint offset = body.U32(), count = body.U32();
                if ((ulong)offset + count > leds) throw new InvalidDataException("Invalid OpenRGB segment range.");
                ReadMatrix(body);
                body.U32(); // Segment flags.
            }
            body.Skip(8); // Zone flags and active mode.
            int modes = body.Limit(body.U16(), 512);
            for (int i = 0; i < modes; i++) ReadMode(body);
            body.String();
        }

        private static void ReadMatrix(Cursor body)
        {
            int bytes = body.U16();
            if (bytes == 0) return;
            if (bytes < 8) throw new InvalidDataException("Invalid OpenRGB matrix length.");
            uint height = body.U32(), width = body.U32();
            ulong entries = (ulong)height * width;
            if (entries > (ulong)((bytes - 8) / 4) || entries * 4 + 8 != (ulong)bytes)
                throw new InvalidDataException("Invalid OpenRGB matrix dimensions.");
            body.Skip(bytes - 8);
        }

        private static byte[] Number(uint number)
        {
            var data = new byte[4];
            Put(data, 0, number);
            return data;
        }

        private static void Put(byte[] data, int offset, uint number)
        {
            for (int i = 0; i < 4; i++) data[offset + i] = (byte)(number >> (8 * i));
        }

        private sealed class Packet
        {
            internal uint Id, Command;
            internal Cursor Body;
        }

        private sealed class Cursor
        {
            private readonly byte[] data;
            private int position;
            internal int Remaining { get { return data.Length - position; } }
            internal Cursor(byte[] data) { this.data = data; }
            internal int Limit(uint n, int limit)
            {
                if (n > limit) throw new InvalidDataException("OpenRGB length or count exceeds its limit.");
                return (int)n;
            }
            internal void Skip(int count)
            {
                if (count < 0 || count > Remaining) throw new InvalidDataException("Truncated OpenRGB data.");
                position += count;
            }
            internal ushort U16()
            {
                int start = position;
                Skip(2);
                return (ushort)(data[start] | (data[start + 1] << 8));
            }
            internal uint U32()
            {
                int start = position;
                Skip(4);
                return (uint)data[start] | ((uint)data[start + 1] << 8) |
                    ((uint)data[start + 2] << 16) | ((uint)data[start + 3] << 24);
            }
            internal string String() { return String(U16(), 4096); }
            internal string String(uint length, int max)
            {
                int size = Limit(length, max), start = position;
                if (size == 0) return "";
                Skip(size);
                if (data[position - 1] != 0 || Array.IndexOf(data, (byte)0, start, size - 1) >= 0)
                    throw new InvalidDataException("Invalid OpenRGB string terminator.");
                return Encoding.UTF8.GetString(data, start, size - 1);
            }
            internal void CheckSize()
            {
                if (U32() != data.Length) throw new InvalidDataException("Invalid OpenRGB payload size.");
            }
            internal void End()
            {
                if (Remaining != 0) throw new InvalidDataException("Unexpected OpenRGB payload data.");
            }
        }
    }
}
