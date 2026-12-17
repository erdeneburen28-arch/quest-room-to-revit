// Reads the room from Meta's MR Utility Kit and sends it to the Revit add-in on the PC.
//
// The Files menu (top right of the menu): Send to Revit, Save on headset, Export files,
// Import last saved.
//
// The PC is found automatically on the same Wi-Fi. If that fails, type the PC's
// IP address into "Pc Address" in the Inspector.
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Meta.XR.MRUtilityKit;
using UnityEngine;

namespace RoomToRevit
{
    public class RoomScanSender : MonoBehaviour
    {
        public const int DiscoveryPort = 47801;
        public const int DataPort = 47800;

        [Tooltip("Leave empty to find the PC automatically on the same Wi-Fi.")]
        public string pcAddress = "";

        private TextMesh _status;
        private volatile string _statusText = "Waiting for the room scan...";
        private volatile string _discoveredPc = "";
        private volatile string _discoveredPcName = "";
        private volatile bool _sending;
        private UdpClient _udp;
        private Thread _udpThread;
        private bool _sceneLoaded;
        private ScanCapture _scan;
        private RoomModel _model;

        public string StatusText => _statusText;
        public void SetStatus(string s) => _statusText = s;
        public void SendToRevit() => SendRoom(true);
        public void SaveOnHeadset() => SendRoom(false);

        public void ReloadRoom()
        {
            _statusText = "Reloading the room...";
            MRUK.Instance.LoadSceneFromDevice();
        }

        /// <summary>Opens Meta's room setup to scan walls, doors, windows and furniture, then reloads.</summary>
        public async void ScanRoom()
        {
            _statusText = "Room setup: follow the headset's steps, then come back here.";
            try
            {
                bool ok = await OVRScene.RequestSpaceSetup();
                _statusText = ok ? "Room setup done. Loading the room..." : "Room setup was cancelled.";
            }
            catch (Exception e) { _statusText = "Could not open room setup: " + e.Message; }
            MRUK.Instance.LoadSceneFromDevice();
        }

        private void Start()
        {
            // With the floating menu, status shows there instead of a head-locked text.
            if (FindFirstObjectByType<HudMenu>() == null) CreateStatusText();
            StartDiscovery();
            _statusText = "Build the room in 3D modeling mode: Walls from point cloud, or Tap walls.";
        }

        private void OnDestroy()
        {
            try { _udp?.Close(); } catch { }
        }

        private void OnSceneLoaded()
        {
            _sceneLoaded = true;
            var room = MRUK.Instance.GetCurrentRoom();
            if (room == null)
            {
                _statusText = "No room found.\nRun Space Setup in the headset Settings,\nthen press Y.";
                return;
            }
            _statusText = $"Room loaded: {room.WallAnchors.Count} walls. Ready to send.";
        }

        private void Update()
        {
            string pc = TargetPc();
            string pcLine = string.IsNullOrEmpty(pc)
                ? "PC: searching... (open Revit and press Start Live Link)"
                : $"PC: {(_discoveredPcName != "" ? _discoveredPcName : pc)}";
            var scan = _scan != null ? _scan : (_scan = FindFirstObjectByType<ScanCapture>());
            string scanLine = scan == null ? "" : "\n" + (scan.Status != "" ? scan.Status : "X = start walk-around scan");
            if (_status != null) _status.text = _statusText + scanLine + "\n" + pcLine;
        }

        private string TargetPc() => string.IsNullOrWhiteSpace(pcAddress) ? _discoveredPc : pcAddress.Trim();

        // ---------- Building the room data ----------

        private void SendRoom(bool toPc)
        {
            if (_sending) return;
            var model = _model != null ? _model : (_model = FindFirstObjectByType<RoomModel>());
            bool cloud = RoomModel.Mode == ScanMode.PointCloud || RoomModel.Mode == ScanMode.Mesh;
            var scan = _scan != null ? _scan : (_scan = FindFirstObjectByType<ScanCapture>());

            // 3D modeling mode: walls, doors, windows, furniture (with your edits), no dots.
            // Point cloud mode: only the dots and photos; Revit leaves the model alone.
            RoomData data = model != null ? model.CopyForSending() : null;
            float floorY = model != null && model.Data != null ? model.FloorY : 0f; // without a room, the tracking floor
            if (data == null)
            {
                if (!cloud) { _statusText = "No room yet. Build it in 3D modeling mode: Walls from point cloud, or Tap walls."; return; }
                data = new RoomData { floorOutline = new Pt2[0], walls = new WallData[0], openings = new OpeningData[0], furniture = new FurnitureData[0] };
            }
            if (!cloud && (data.walls == null || data.walls.Length == 0))
            {
                _statusText = model != null && model.SuggestionCount > 0
                    ? "The walls are still grey guesses: Keep them (SELECTED > Keep all) before sending."
                    : "No walls yet. Build the room: Walls from point cloud, or Tap walls.";
                return;
            }
            data.capturedAt = DateTime.UtcNow.ToString("o");
            data.device = SystemInfo.deviceModel;
            data.mode = cloud ? "pointcloud" : "model";
            data.headsetFloorY = floorY;

            byte[] payload;
            using (var ms = new MemoryStream())
            {
                var points = new MemoryStream();
                var photos = new MemoryStream();
                if (cloud)
                {
                    data.scanPoints = scan != null ? scan.WritePoints(points, floorY) : 0;
                    if (data.scanPoints == 0) { _statusText = "No dots yet. Press Start scan and look around first."; return; }
                    // Camera photos for the texture go after the points.
                    data.keyframes = scan.WritePhotos(photos, floorY);
                }
                string line = JsonUtility.ToJson(data, false) + "\n";
                byte[] head = Encoding.UTF8.GetBytes(line);
                ms.Write(head, 0, head.Length);
                points.Position = 0;
                points.CopyTo(ms);
                photos.Position = 0;
                photos.CopyTo(ms);
                payload = ms.ToArray();
            }

            string file;
            try { file = SaveCopy(payload, data.scanPoints > 0); }
            catch (Exception e) { file = "(not saved: " + e.Message + ")"; }

            if (!toPc)
            {
                _statusText = $"Saved: {Path.GetFileName(file)}";
                return;
            }

            string pc = TargetPc();
            if (string.IsNullOrEmpty(pc))
            {
                _statusText = $"Saved {Path.GetFileName(file)}, but no PC found.\nStart Live Link in Revit, same Wi-Fi.";
                return;
            }

            _sending = true;
            _statusText = cloud
                ? $"Sending {data.scanPoints:N0} dots + {data.keyframes} photos to Revit..."
                : "Sending the Revit model...";
            int walls = data.walls.Length, openings = data.openings.Length, furniture = data.furniture?.Length ?? 0;
            int pts = data.scanPoints, photosSent = data.keyframes;
            Task.Run(() =>
            {
                try
                {
                    using var client = new TcpClient();
                    if (!client.ConnectAsync(pc, DataPort).Wait(5000))
                        throw new Exception("PC did not answer within 5 seconds.");
                    client.SendTimeout = 60000;
                    client.ReceiveTimeout = 60000;
                    using var stream = client.GetStream();
                    stream.Write(payload, 0, payload.Length);
                    stream.Flush();
                    using var reader = new StreamReader(stream, Encoding.UTF8);
                    string reply = reader.ReadLine() ?? "";
                    _statusText = reply.StartsWith("OK")
                        ? (cloud ? $"Sent {pts:N0} dots + {photosSent} photos.\nRevit is building the point cloud and mesh."
                                 : $"Sent {walls} walls, {openings} doors/windows, {furniture} furniture.\nRevit is building the model.")
                        : "Revit replied: " + reply;
                }
                catch (Exception e)
                {
                    _statusText = "Sending failed: " + e.Message;
                }
                finally { _sending = false; }
            });
        }

        // ---------- Loading a saved file back ----------

        /// <summary>Files > Import last saved: loads the newest file saved on the headset (model, dots and photos).</summary>
        public void ImportLastSaved()
        {
            string dir = Path.Combine(Application.persistentDataPath, "scans");
            string newest = null; DateTime when = DateTime.MinValue;
            if (Directory.Exists(dir))
                foreach (var f in Directory.GetFiles(dir))
                {
                    var t = File.GetLastWriteTime(f);
                    if (t > when) { when = t; newest = f; }
                }
            if (newest == null) { _statusText = "Nothing saved on the headset yet (Files > Save on headset)."; return; }
            StartCoroutine(Import(newest));
        }

        private System.Collections.IEnumerator Import(string file)
        {
            _statusText = "Loading " + Path.GetFileName(file) + "...";
            byte[] bytes;
            try { bytes = File.ReadAllBytes(file); }
            catch (Exception e) { _statusText = "Couldn't read the file: " + e.Message; yield break; }
            int nl = Array.IndexOf(bytes, (byte)'\n');
            if (nl < 0) nl = bytes.Length;
            RoomData data;
            try { data = JsonUtility.FromJson<RoomData>(Encoding.UTF8.GetString(bytes, 0, nl)); }
            catch (Exception e) { _statusText = "Couldn't read the file: " + e.Message; yield break; }
            if (data == null) { _statusText = "That file is empty."; yield break; }
            float floorY = data.headsetFloorY;
            var model = _model != null ? _model : (_model = FindFirstObjectByType<RoomModel>());
            if (data.walls != null && data.walls.Length > 0) model?.LoadSaved(data, floorY);

            var scan = _scan != null ? _scan : (_scan = FindFirstObjectByType<ScanCapture>());
            int photos = 0;
            if (scan != null && data.scanPoints > 0)
            {
                scan.Clear();
                using var r = new BinaryReader(new MemoryStream(bytes, nl + 1, bytes.Length - nl - 1));
                for (int i = 0; i < data.scanPoints; i++)
                {
                    float x = r.ReadSingle(), y = r.ReadSingle(), z = r.ReadSingle();
                    float nx = r.ReadSingle(), ny = r.ReadSingle(), nz = r.ReadSingle();
                    byte cr = r.ReadByte(), cg = r.ReadByte(), cb = r.ReadByte(), hits = r.ReadByte();
                    scan.ImportPoint(new Vector3(x, z + floorY, y), new Vector3(nx, nz, ny), new Color32(cr, cg, cb, 255), hits);
                }
                for (int i = 0; i < data.keyframes; i++)
                {
                    Vector3 o, a, b, c; int w, h; byte[] thumb, jpeg;
                    try
                    {
                        float ox = r.ReadSingle(), oy = r.ReadSingle(), oz = r.ReadSingle();
                        o = new Vector3(ox, oz + floorY, oy);
                        Vector3 Dir() { float dx = r.ReadSingle(), dy = r.ReadSingle(), dz = r.ReadSingle(); return new Vector3(dx, dz, dy); }
                        a = Dir(); b = Dir(); c = Dir();
                        w = r.ReadInt32(); h = r.ReadInt32();
                        thumb = r.ReadBytes(16 * 12 * 3);
                        jpeg = r.ReadBytes(r.ReadInt32());
                    }
                    catch (Exception) { break; }
                    if (scan.ImportPhoto(o, a, b, c, w, h, thumb, jpeg)) photos++;
                    _statusText = $"Loading photos {i + 1}/{data.keyframes}...";
                    yield return null; // one photo per frame, so the headset stays smooth
                }
            }
            _statusText = $"Loaded {Path.GetFileName(file)}: {data.walls?.Length ?? 0} walls, {data.furniture?.Length ?? 0} furniture, {data.scanPoints:N0} dots, {photos} photos.";
        }

        private static string SaveCopy(byte[] payload, bool hasScan)
        {
            string dir = Path.Combine(Application.persistentDataPath, "scans");
            Directory.CreateDirectory(dir);
            string ext = hasScan ? "r2rscan" : "json";
            string file = Path.Combine(dir, $"room_{DateTime.Now:yyyyMMdd_HHmmss}.{ext}");
            File.WriteAllBytes(file, payload);
            return file;
        }

        // ---------- Finding the PC ----------

        private void StartDiscovery()
        {
            try
            {
                _udp = new UdpClient();
                _udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                _udp.Client.Bind(new IPEndPoint(IPAddress.Any, DiscoveryPort));
            }
            catch (Exception e)
            {
                Debug.LogWarning("Room2Revit discovery off: " + e.Message);
                return;
            }

            _udpThread = new Thread(() =>
            {
                var from = new IPEndPoint(IPAddress.Any, 0);
                while (true)
                {
                    try
                    {
                        byte[] msg = _udp.Receive(ref from);
                        // Message: ROOM2REVIT|<pc name>|<port>
                        string[] parts = Encoding.UTF8.GetString(msg).Split('|');
                        if (parts.Length >= 2 && parts[0] == "ROOM2REVIT")
                        {
                            _discoveredPc = from.Address.ToString();
                            _discoveredPcName = parts[1];
                        }
                    }
                    catch (ObjectDisposedException) { return; }
                    catch (SocketException) { return; }
                    catch (Exception) { }
                }
            }) { IsBackground = true };
            _udpThread.Start();
        }

        // ---------- Status panel ----------

        private void CreateStatusText()
        {
            var cam = Camera.main;
            var go = new GameObject("Room2Revit Status");
            if (cam != null)
            {
                go.transform.SetParent(cam.transform, false);
                go.transform.localPosition = new Vector3(0f, -0.25f, 1.2f);
            }
            _status = go.AddComponent<TextMesh>();
            _status.fontSize = 48;
            _status.characterSize = 0.006f;
            _status.anchor = TextAnchor.MiddleCenter;
            _status.alignment = TextAlignment.Center;
            _status.color = Color.white;
            var font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            _status.font = font;
            var mr = go.GetComponent<MeshRenderer>();
            if (mr == null) mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = font.material;
        }
    }
}
