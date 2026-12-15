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
        private const int MaxMessageBytes = 50 * 1024 * 1024;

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
                    client.ReceiveTimeout = 15000;
                    using var stream = client.GetStream();
                    string json = ReadLine(stream);
                    string reply;
                    try
                    {
                        var room = RoomData.Parse(json);
                        LastReceived = DateTime.Now;
                        _onRoom(room);
                        reply = $"OK {room.walls.Length} walls";
                    }
                    catch (Exception e) { reply = "ERR " + e.Message.Replace('\n', ' '); }
                    byte[] bytes = Encoding.UTF8.GetBytes(reply + "\n");
                    stream.Write(bytes, 0, bytes.Length);
                }
                catch (SocketException) when (!_running) { return; }
                catch (ObjectDisposedException) { return; }
                catch (Exception) { /* one bad connection should not stop the link */ }
            }
        }

        private static string ReadLine(Stream s)
        {
            var buf = new MemoryStream();
            var one = new byte[64 * 1024];
            while (true)
            {
                int n = s.Read(one, 0, one.Length);
                if (n <= 0) break;
                int nl = Array.IndexOf(one, (byte)'\n', 0, n);
                if (nl >= 0) { buf.Write(one, 0, nl); break; }
                buf.Write(one, 0, n);
                if (buf.Length > MaxMessageBytes) throw new InvalidDataException("Message too large.");
            }
            return Encoding.UTF8.GetString(buf.ToArray());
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
