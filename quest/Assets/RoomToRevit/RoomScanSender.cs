// Reads the room from Meta's MR Utility Kit and sends it to the Revit add-in on the PC.
//
// Controls (right controller):
//   A  = send the room to Revit (and save a copy on the headset)
//   B  = save a copy on the headset only
// Left controller:
//   Y  = reload the room from the headset (after you redo Space Setup)
//   X  = start / pause the walk-around scan (see ScanCapture.cs)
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

        public string StatusText => _statusText;
        public void SetStatus(string s) => _statusText = s;
        public void SendToRevit() => SendRoom(true);
        public void SaveOnHeadset() => SendRoom(false);

        private void Start()
        {
            // With the floating menu, status shows there instead of a head-locked text.
            if (FindFirstObjectByType<HudMenu>() == null) CreateStatusText();
            StartDiscovery();
            MRUK.Instance.RegisterSceneLoadedCallback(OnSceneLoaded);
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
            if (OVRInput.GetDown(OVRInput.Button.One)) SendRoom(true);
            if (OVRInput.GetDown(OVRInput.Button.Two)) SendRoom(false);
            if (OVRInput.GetDown(OVRInput.Button.Four))
            {
                _statusText = "Reloading the room...";
                MRUK.Instance.LoadSceneFromDevice();
            }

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
            var room = _sceneLoaded ? MRUK.Instance.GetCurrentRoom() : null;
            if (room == null)
            {
                _statusText = "No room yet. Run Space Setup, then press Y.";
                return;
            }

            RoomData data;
            try { data = BuildRoomData(room); }
            catch (Exception e)
            {
                _statusText = "Could not read the room:\n" + e.Message;
                return;
            }

            // Walk-around scan points, if any, go after the JSON line as binary data.
            var scan = FindFirstObjectByType<ScanCapture>();
            byte[] payload;
            using (var ms = new MemoryStream())
            {
                float floorY = room.FloorAnchor != null ? room.FloorAnchor.transform.position.y : 0f;
                var points = new MemoryStream();
                data.scanPoints = scan != null ? scan.WritePoints(points, floorY) : 0;
                // Camera photos for the texture go after the points.
                var photos = new MemoryStream();
                data.keyframes = scan != null && data.scanPoints > 0 ? scan.WritePhotos(photos, floorY) : 0;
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
            _statusText = data.scanPoints > 0
                ? $"Sending room + {data.scanPoints:N0} scan points + {data.keyframes} photos to Revit..."
                : "Sending to Revit...";
            int walls = data.walls.Length, openings = data.openings.Length, pts = data.scanPoints;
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
                        ? $"Sent {walls} walls, {openings} openings, {pts:N0} points.\nRevit is building the model."
                        : "Revit replied: " + reply;
                }
                catch (Exception e)
                {
                    _statusText = "Sending failed: " + e.Message;
                }
                finally { _sending = false; }
            });
        }

        // Unity: x right, y up, z forward (left-handed).
        // Revit: x, y horizontal, z up (right-handed). Swapping y and z converts one to the other.
        private static Pt3 ToRevit(Vector3 v, float floorY) => new Pt3(v.x, v.z, v.y - floorY);
        private static Pt2 ToRevit2(Vector3 v) => new Pt2(v.x, v.z);

        private static RoomData BuildRoomData(MRUKRoom room)
        {
            var floor = room.FloorAnchor;
            float floorY = floor != null ? floor.transform.position.y : 0f;

            var data = new RoomData
            {
                capturedAt = DateTime.UtcNow.ToString("o"),
                device = SystemInfo.deviceModel,
                ceilingHeight = room.CeilingAnchor != null ? room.CeilingAnchor.transform.position.y - floorY : 0f,
            };

            // Floor outline
            var outline = new List<Pt2>();
            if (floor != null && floor.PlaneBoundary2D != null)
                foreach (var p in floor.PlaneBoundary2D)
                    outline.Add(ToRevit2(floor.transform.TransformPoint(new Vector3(p.x, p.y, 0f))));
            data.floorOutline = outline.ToArray();

            // Walls
            var walls = new List<WallData>();
            var wallIds = new Dictionary<MRUKAnchor, string>();
            foreach (var w in room.WallAnchors)
            {
                if (w == null || !w.PlaneRect.HasValue) continue;
                Rect r = w.PlaneRect.Value;
                Transform t = w.transform;
                Vector3 bl = t.TransformPoint(new Vector3(r.xMin, r.yMin, 0f));
                Vector3 br = t.TransformPoint(new Vector3(r.xMax, r.yMin, 0f));
                Vector3 tl = t.TransformPoint(new Vector3(r.xMin, r.yMax, 0f));
                Vector3 n = t.forward; n.y = 0f; n.Normalize();

                string id = "W" + (walls.Count + 1);
                wallIds[w] = id;
                walls.Add(new WallData
                {
                    id = id,
                    start = ToRevit2(bl),
                    end = ToRevit2(br),
                    normal = ToRevit2(n),
                    baseZ = bl.y - floorY,
                    height = tl.y - bl.y,
                });
            }
            data.walls = walls.ToArray();

            // Doors and windows
            var openings = new List<OpeningData>();
            foreach (var a in room.Anchors)
            {
                if (a == null || !a.PlaneRect.HasValue) continue;
                bool isDoor = (a.Label & MRUKAnchor.SceneLabels.DOOR_FRAME) != 0;
                bool isWindow = (a.Label & MRUKAnchor.SceneLabels.WINDOW_FRAME) != 0;
                if (!isDoor && !isWindow) continue;

                Rect r = a.PlaneRect.Value;
                Vector3 c = a.transform.TransformPoint(new Vector3(r.center.x, r.center.y, 0f));

                string wallId = "";
                if (room.TryGetAnchorParent(a, out var parent) && parent != null && wallIds.TryGetValue(parent, out var pid))
                    wallId = pid;

                openings.Add(new OpeningData
                {
                    id = (isDoor ? "D" : "N") + (openings.Count + 1),
                    kind = isDoor ? "door" : "window",
                    wallId = wallId,
                    center = ToRevit(c, floorY),
                    width = r.width,
                    height = r.height,
                });
            }
            data.openings = openings.ToArray();
            return data;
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
