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

        public bool Busy => _sending;

        /// <summary>
        /// Everything in one message: the kept walls, doors, windows and furniture, plus the dots
        /// and camera photos. With kept walls Revit builds the model (and the scan layers if there
        /// are dots); without walls it builds only the scan layers. Null (and a status) if empty.
        /// </summary>
        private byte[] BuildPayload(out string summary, bool keepGuesses = false)
        {
            summary = "";
            var model = _model != null ? _model : (_model = FindFirstObjectByType<RoomModel>());
            var scan = _scan != null ? _scan : (_scan = FindFirstObjectByType<ScanCapture>());
            // Link / Export: everything not deleted counts as approved, grey guesses included (they become kept).
            if (!keepGuesses && model != null && model.SuggestionCount > 0) model.KeepAll();
            RoomData data = model == null ? null : model.CopyAll();
            float floorY = model != null && model.Data != null ? model.FloorY : 0f;
            data ??= new RoomData { floorOutline = new Pt2[0], walls = new WallData[0], openings = new OpeningData[0], furniture = new FurnitureData[0] };
            bool hasWalls = data.walls != null && data.walls.Length > 0;
            data.capturedAt = DateTime.UtcNow.ToString("o");
            data.device = SystemInfo.deviceModel;
            data.mode = hasWalls ? "model" : "pointcloud";
            data.headsetFloorY = floorY;
            data.measurements = FindFirstObjectByType<MeasureTool>()?.ExportAll(floorY) ?? new MeasureData[0];

            using var ms = new MemoryStream();
            var points = new MemoryStream();
            var photos = new MemoryStream();
            data.scanPoints = scan != null ? scan.WritePoints(points, floorY) : 0;
            data.keyframes = data.scanPoints > 0 ? scan.WritePhotos(photos, floorY) : 0;
            int guesses = 0;
            foreach (var w in data.walls ?? new WallData[0]) if (w.suggested) guesses++;
            foreach (var o in data.openings ?? new OpeningData[0]) if (o.suggested) guesses++;
            foreach (var f in data.furniture ?? new FurnitureData[0]) if (f.suggested) guesses++;
            bool hasFurniture = data.furniture != null && data.furniture.Length > 0;
            if (!hasWalls && data.scanPoints == 0 && !(keepGuesses && (guesses > 0 || hasFurniture)))
            {
                _statusText = model != null && model.SuggestionCount > 0
                    ? "Nothing kept yet: the walls/furniture are grey guesses. Keep them first (SELECTED > Keep)."
                    : "Nothing to save yet: build the room (3D modeling) or scan dots (Point cloud).";
                return null;
            }
            byte[] head = Encoding.UTF8.GetBytes(JsonUtility.ToJson(data, false) + "\n");
            ms.Write(head, 0, head.Length);
            points.Position = 0; points.CopyTo(ms);
            photos.Position = 0; photos.CopyTo(ms);
            summary = $"{data.walls.Length} walls, {data.openings.Length} doors/windows, {data.furniture?.Length ?? 0} furniture, {data.scanPoints:N0} dots, {data.keyframes} photos"
                      + (guesses > 0 ? $" ({guesses} grey guesses saved as guesses)" : "");
            return ms.ToArray();
        }

        public static string ScansDir => Path.Combine(Application.persistentDataPath, "scans");
        public static string ExportsDir => Path.Combine(Application.persistentDataPath, "exports");

        /// <summary>A file name made safe: letters, digits, - and _ only.</summary>
        public static string CleanName(string name)
        {
            var sb = new StringBuilder();
            foreach (char c in (name ?? "").Trim())
                sb.Append(char.IsLetterOrDigit(c) || c == '-' || c == '_' ? c : c == ' ' ? '_' : '\0');
            string s = sb.ToString().Replace("\0", "");
            return s.Length == 0 ? "room_" + DateTime.Now.ToString("yyyyMMdd_HHmm") : s;
        }

        public static string DefaultName() => "room_" + DateTime.Now.ToString("yyyyMMdd_HHmm");

        /// <summary>Files > Save on headset, with the name you typed. Returns the file, or null.</summary>
        public string SaveAs(string name)
        {
            var payload = BuildPayload(out string summary, keepGuesses: true);
            if (payload == null) return null;
            try
            {
                Directory.CreateDirectory(ScansDir);
                string file = Path.Combine(ScansDir, CleanName(name) + ".r2rscan");
                File.WriteAllBytes(file, payload);
                _statusText = $"Saved \"{Path.GetFileNameWithoutExtension(file)}\": {summary}.";
                return file;
            }
            catch (Exception e) { _statusText = "Couldn't save: " + e.Message; return null; }
        }

        /// <summary>Files > Export as Revit: a .r2rscan in the exports folder (Revit: Room to Revit > Import Scan File),
        /// plus the mesh (OBJ) and dots (PLY).</summary>
        public void ExportAsRevit(string name)
        {
            var payload = BuildPayload(out string summary);
            if (payload == null) return;
            try
            {
                Directory.CreateDirectory(ExportsDir);
                string clean = CleanName(name);
                File.WriteAllBytes(Path.Combine(ExportsDir, clean + ".r2rscan"), payload);
                _statusText = $"Exported \"{clean}.r2rscan\" ({summary}). In Revit: Import Scan File.";
                FindFirstObjectByType<LayerView>()?.ExportFiles(clean);
            }
            catch (Exception e) { _statusText = "Couldn't export: " + e.Message; }
        }

        public class SavedFile { public string Path, Name; public DateTime When; public long Bytes; }

        /// <summary>Files saved on the headset, newest first.</summary>
        public static List<SavedFile> SavedFiles()
        {
            var list = new List<SavedFile>();
            if (!Directory.Exists(ScansDir)) return list;
            foreach (var f in Directory.GetFiles(ScansDir))
            {
                if (!f.EndsWith(".r2rscan") && !f.EndsWith(".json")) continue;
                var fi = new FileInfo(f);
                list.Add(new SavedFile { Path = f, Name = Path.GetFileNameWithoutExtension(f), When = fi.LastWriteTime, Bytes = fi.Length });
            }
            list.Sort((x, y) => y.When.CompareTo(x.When));
            return list;
        }

        /// <summary>Files > Link to Revit: sends the current room (file = null) or a saved file to Revit's Live Link.</summary>
        public void LinkToRevit(string file)
        {
            if (_sending) { _statusText = "Still sending the last one..."; return; }
            byte[] payload; string what;
            if (file == null)
            {
                payload = BuildPayload(out string summary);
                if (payload == null) return;
                what = "the current room (" + summary + ")";
            }
            else
            {
                try { payload = AllApproved(File.ReadAllBytes(file)); }
                catch (Exception e) { _statusText = "Couldn't read the file: " + e.Message; return; }
                if (payload == null) { _statusText = "That file is empty: no walls or dots in it."; return; }
                what = "\"" + Path.GetFileNameWithoutExtension(file) + "\"";
            }
            string pc = TargetPc();
            if (string.IsNullOrEmpty(pc))
            {
                _statusText = "No PC found. In Revit press Live Link (PC and headset on the same Wi-Fi), then try again.";
                return;
            }
            _sending = true;
            _statusText = $"Linking {what} to Revit...";
            Task.Run(() =>
            {
                try
                {
                    using var client = new TcpClient();
                    if (!client.ConnectAsync(pc, DataPort).Wait(5000))
                        throw new Exception("PC did not answer within 5 seconds. Is Live Link on in Revit?");
                    client.SendTimeout = 60000;
                    client.ReceiveTimeout = 120000;
                    using var stream = client.GetStream();
                    stream.Write(payload, 0, payload.Length);
                    stream.Flush();
                    using var reader = new StreamReader(stream, Encoding.UTF8);
                    string reply = reader.ReadLine() ?? "";
                    _statusText = reply.StartsWith("OK") ? $"Linked {what}. Revit is building it." : "Revit replied: " + reply;
                }
                catch (Exception e) { _statusText = "Linking failed: " + e.GetBaseException().Message; }
                finally { _sending = false; }
            });
        }

        /// <summary>A saved file as Revit should get it: grey guesses left out. Null if nothing is left.</summary>
        /// <summary>A saved file for Revit: its grey guesses count as approved (only deleted things are gone).</summary>
        private static byte[] AllApproved(byte[] bytes)
        {
            int nl = Array.IndexOf(bytes, (byte)'\n');
            if (nl < 0) nl = bytes.Length;
            var data = JsonUtility.FromJson<RoomData>(Encoding.UTF8.GetString(bytes, 0, nl));
            if (data == null) return bytes;
            foreach (var w in data.walls ?? new WallData[0]) w.suggested = false;
            foreach (var o in data.openings ?? new OpeningData[0]) o.suggested = false;
            foreach (var f in data.furniture ?? new FurnitureData[0]) f.suggested = false;
            bool hasWalls = data.walls != null && data.walls.Length > 0;
            if (!hasWalls && data.scanPoints == 0) return null;
            data.mode = hasWalls ? "model" : "pointcloud";
            byte[] head = Encoding.UTF8.GetBytes(JsonUtility.ToJson(data, false) + "\n");
            int rest = Math.Max(0, bytes.Length - nl - 1);
            var outBytes = new byte[head.Length + rest];
            Buffer.BlockCopy(head, 0, outBytes, 0, head.Length);
            Buffer.BlockCopy(bytes, nl + 1, outBytes, head.Length, rest);
            return outBytes;
        }

        // Old names, kept for anything still calling them.
        public void SendToRevit() => LinkToRevit(null);
        public void SaveOnHeadset() => SaveAs(DefaultName());

        // ---------- Opening a saved file ----------

        /// <summary>Files > Open files: loads a saved file (model, dots and photos).</summary>
        public void OpenFile(string file)
        {
            if (file == null || !File.Exists(file)) { _statusText = "That file is gone."; return; }
            StartCoroutine(Import(file));
        }

        public void ImportLastSaved()
        {
            var files = SavedFiles();
            if (files.Count == 0) { _statusText = "Nothing saved on the headset yet (Files > Save on headset)."; return; }
            OpenFile(files[0].Path);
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
            if ((data.walls?.Length ?? 0) + (data.openings?.Length ?? 0) + (data.furniture?.Length ?? 0) > 0) model?.LoadSaved(data, floorY); // grey guesses come back as guesses
            FindFirstObjectByType<MeasureTool>()?.ImportAll(data.measurements, floorY);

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
