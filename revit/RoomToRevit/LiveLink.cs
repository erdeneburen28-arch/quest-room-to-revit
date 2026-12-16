// Listens on the local network for rooms sent by the Quest app, and announces this PC so
// the headset can find it without typing an IP address. Nothing leaves your local network.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace RoomToRevit
{
    public class LiveLink
    {
        public const int DataPort = 47800;
        public const int DiscoveryPort = 47801;
        private const int MaxMessageBytes = 16 * 1024 * 1024; // JSON part only

        private readonly Action<RoomData> _onRoom;
        private TcpListener _listener;
        private Thread _acceptThread, _announceThread;
        private volatile bool _running;

        public bool IsRunning => _running;
        public DateTime? LastReceived { get; private set; }

        public LiveLink(Action<RoomData> onRoom) { _onRoom = onRoom; }

        public void Start()
        {
            if (_running) return;
            _listener = new TcpListener(IPAddress.Any, DataPort);
            _listener.Start();
            _running = true;
            _acceptThread = new Thread(AcceptLoop) { IsBackground = true, Name = "Room2Revit accept" };
            _acceptThread.Start();
            _announceThread = new Thread(AnnounceLoop) { IsBackground = true, Name = "Room2Revit announce" };
            _announceThread.Start();
        }

        public void Stop()
        {
            _running = false;
            try { _listener?.Stop(); } catch { }
        }

        private void AcceptLoop()
        {
            while (_running)
            {
                try
                {
                    using var client = _listener.AcceptTcpClient();
                    client.ReceiveTimeout = 60000;
                    using var stream = client.GetStream();
                    RoomData room = null;
                    string reply;
                    try
                    {
                        room = RoomMessage.Parse(ReadMessage(new BufferedStream(stream, 1 << 16)));
                        LastReceived = DateTime.Now;
                        reply = $"OK {room.walls.Length} walls, {room.scanPoints} points, {room.Scan?.Keyframes.Count ?? 0} photos";
                    }
                    catch (Exception e) { reply = "ERR " + e.Message.Replace('\n', ' '); }
                    byte[] bytes = Encoding.UTF8.GetBytes(reply + "\n");
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush();
                    // Reply first, then do the slow work, so the headset isn't kept waiting.
                    if (room != null) _onRoom(room);
                }
                catch (SocketException) when (!_running) { return; }
                catch (ObjectDisposedException) { return; }
                catch (Exception) { /* one bad connection should not stop the link */ }
            }
        }

        /// <summary>Reads one JSON object, the newline after it, and the binary scan points it announces.</summary>
        private static byte[] ReadMessage(Stream s)
        {
            var head = new MemoryStream();
            int depth = 0; bool inString = false, escape = false, started = false;
            while (true)
            {
                int b = s.ReadByte();
                if (b < 0) throw new EndOfStreamException("Connection closed early.");
                head.WriteByte((byte)b);
                if (head.Length > MaxMessageBytes) throw new InvalidDataException("Message too large.");
                if (inString)
                {
                    if (escape) escape = false;
                    else if (b == '\\') escape = true;
                    else if (b == '"') inString = false;
                    continue;
                }
                if (b == '"') inString = true;
                else if (b == '{') { depth++; started = true; }
                else if (b == '}' && --depth == 0 && started) break;
            }
            byte[] headBytes = head.ToArray();
            var info = RoomData.Parse(Encoding.UTF8.GetString(headBytes));
            int n = info.scanPoints;
            if (n < 0 || n > ScanCloud.MaxPoints) throw new InvalidDataException("Bad point count.");

            // skip to the end of the line
            int c;
            while ((c = s.ReadByte()) >= 0 && c != '\n') { }
            if (n == 0) return headBytes;
            if (c < 0) throw new EndOfStreamException("Scan points missing.");

            var all = new MemoryStream();
            all.Write(headBytes, 0, headBytes.Length);
            all.WriteByte((byte)'\n');
            all.Write(ReadExactly(s, n * ScanCloud.BytesPerPoint, "Scan points cut short."));

            // Camera photos for the texture: fixed header, then the JPEG.
            int k = Math.Clamp(info.keyframes, 0, Keyframe.MaxKeyframes);
            for (int i = 0; i < k; i++)
            {
                byte[] head2 = ReadExactly(s, Keyframe.HeaderBytes, "Camera photos cut short.");
                int len = BitConverter.ToInt32(head2, Keyframe.HeaderBytes - 4);
                if (len < 0 || len > Keyframe.MaxJpegBytes) throw new InvalidDataException("Bad camera photo size.");
                all.Write(head2);
                all.Write(ReadExactly(s, len, "Camera photos cut short."));
            }
            return all.ToArray();
        }

        private static byte[] ReadExactly(Stream s, int count, string error)
        {
            var buf = new byte[count];
            int off = 0;
            while (off < count)
            {
                int r = s.Read(buf, off, count - off);
                if (r <= 0) throw new EndOfStreamException(error);
                off += r;
            }
            return buf;
        }

        private void AnnounceLoop()
        {
            using var udp = new UdpClient();
            udp.EnableBroadcast = true;
            byte[] msg = Encoding.UTF8.GetBytes($"ROOM2REVIT|{Environment.MachineName}|{DataPort}");
            while (_running)
            {
                foreach (var addr in BroadcastAddresses())
                {
                    try { udp.Send(msg, msg.Length, new IPEndPoint(addr, DiscoveryPort)); } catch { }
                }
                Thread.Sleep(2000);
            }
        }

        /// <summary>The broadcast address of every active network, plus the general one.</summary>
        public static List<IPAddress> BroadcastAddresses()
        {
            var list = new List<IPAddress> { IPAddress.Broadcast };
            foreach (var (ip, mask) in LocalAddresses())
            {
                byte[] a = ip.GetAddressBytes(), m = mask.GetAddressBytes(), b = new byte[4];
                for (int i = 0; i < 4; i++) b[i] = (byte)(a[i] | ~m[i]);
                list.Add(new IPAddress(b));
            }
            return list.Distinct().ToList();
        }

        public static List<(IPAddress ip, IPAddress mask)> LocalAddresses()
        {
            var list = new List<(IPAddress, IPAddress)>();
            try
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                        if (ua.Address.AddressFamily == AddressFamily.InterNetwork && ua.IPv4Mask != null)
                            list.Add((ua.Address, ua.IPv4Mask));
                }
            }
            catch { }
            return list;
        }
    }
}
