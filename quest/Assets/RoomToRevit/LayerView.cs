// The three layers you can switch on and off in the headset, drawn over your real room:
//   Revit model  - walls (blue), doors (orange) and windows (cyan) from the room scan
//   Mesh         - surface built on the headset from the walk-around scan, wearing the camera photos
//   Point cloud  - the coloured dots of the walk-around scan
// Also writes the export files (OBJ mesh, PLY points, raw scan) to the headset storage.
using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Meta.XR.MRUtilityKit;
using UnityEngine;
using UnityEngine.Rendering;

namespace RoomToRevit
{
    public class LayerView : MonoBehaviour
    {
        public enum Layer { Model, Mesh, PointCloud }

        [Tooltip("Mesh detail on the headset, in metres. Smaller = finer but slower.")]
        public float meshVoxel = 0.03f;

        static readonly Color WallColor = new Color(0.35f, 0.65f, 1f, 0.35f);
        static readonly Color DoorColor = new Color(1f, 0.6f, 0.15f, 0.6f);
        static readonly Color WindowColor = new Color(0.3f, 0.95f, 0.95f, 0.5f);
        static readonly Color FloorColor = new Color(0.6f, 0.6f, 0.65f, 0.25f);

        private bool _model, _mesh, _cloud = true;
        private Transform _modelRoot;
        private GameObject _meshGo;
        private int _meshBuiltFromCount = -1;
        private volatile bool _meshBusy;
        private ScanCapture _scan;
        private RoomScanSender _sender;

        public bool MeshBusy => _meshBusy;
        public bool IsOn(Layer l) => l == Layer.Model ? _model : l == Layer.Mesh ? _mesh : _cloud;

        private void Start()
        {
            _scan = FindFirstObjectByType<ScanCapture>();
            _sender = FindFirstObjectByType<RoomScanSender>();
            MRUK.Instance.RegisterSceneLoadedCallback(() => { if (_model) BuildModel(); });
        }

        public void Toggle(Layer l)
        {
            switch (l)
            {
                case Layer.Model:
                    _model = !_model;
                    if (_model) BuildModel();
                    if (_modelRoot != null) _modelRoot.gameObject.SetActive(_model);
                    break;
                case Layer.Mesh:
                    _mesh = !_mesh;
                    if (_mesh) RebuildMeshIfNeeded();
                    if (_meshGo != null) _meshGo.SetActive(_mesh);
                    break;
                case Layer.PointCloud:
                    _cloud = !_cloud;
                    break;
            }
        }

        private void Update()
        {
            if (_scan != null && _scan.PreviewRenderer != null) _scan.PreviewRenderer.enabled = _cloud;
            // While the mesh layer is on, refresh it now and then as the scan grows.
            if (_mesh && !_meshBusy && _scan != null && _scan.CellCount > _meshBuiltFromCount * 1.15f + 2000)
                RebuildMeshIfNeeded();
        }

        // ---------- Revit model layer ----------

        private void BuildModel()
        {
            if (_modelRoot != null) Destroy(_modelRoot.gameObject);
            _modelRoot = new GameObject("Layer: Revit model").transform;
            var room = MRUK.Instance != null ? MRUK.Instance.GetCurrentRoom() : null;
            if (room == null) return;

            foreach (var w in room.WallAnchors)
            {
                if (w == null || !w.PlaneRect.HasValue) continue;
                var r = w.PlaneRect.Value;
                // A 10 cm thick wall sitting behind the scanned interior face.
                Box(w.transform, r, 0.10f, -0.05f, WallColor);
            }
            foreach (var a in room.Anchors)
            {
                if (a == null || !a.PlaneRect.HasValue) continue;
                bool door = (a.Label & MRUKAnchor.SceneLabels.DOOR_FRAME) != 0;
                bool window = (a.Label & MRUKAnchor.SceneLabels.WINDOW_FRAME) != 0;
                if (door) Box(a.transform, a.PlaneRect.Value, 0.12f, -0.05f, DoorColor);
                else if (window) Box(a.transform, a.PlaneRect.Value, 0.12f, -0.05f, WindowColor);
            }
            if (room.FloorAnchor != null && room.FloorAnchor.PlaneRect.HasValue)
                Box(room.FloorAnchor.transform, room.FloorAnchor.PlaneRect.Value, 0.01f, 0f, FloorColor);
            _modelRoot.gameObject.SetActive(_model);
        }

        private void Box(Transform anchor, Rect r, float thickness, float offset, Color c)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            Destroy(go.GetComponent<Collider>());
            go.transform.SetParent(_modelRoot, true);
            go.transform.position = anchor.TransformPoint(new Vector3(r.center.x, r.center.y, offset));
            go.transform.rotation = anchor.rotation;
            go.transform.localScale = new Vector3(r.width, r.height, thickness);
            var mat = new Material(HudMenu.Mat()) { color = c };
            go.GetComponent<Renderer>().material = mat;
        }

        // ---------- Mesh layer ----------

        public void RebuildMeshIfNeeded()
        {
            if (_meshBusy || _scan == null) return;
            if (_scan.CellCount < 200) return;
            if (_scan.CellCount == _meshBuiltFromCount && _meshGo != null) return;

            _meshBusy = true;
            var input = _scan.Snapshot();
            var views = _scan.HeadsetViews();
            float voxel = meshVoxel;
            Task.Run<(ScanMesh m, TexturedMesh tm)>(() =>
            {
                var m = SurfaceMesher.Build(input, voxel);
                // Lay the camera photos onto it (falls back to scan colours if there are none).
                TexturedMesh tm = null;
                if (views.Count > 0)
                {
                    try { tm = Texturer.Build(m, views, 2048, 2048, null, 4); }
                    catch (Exception e) { Debug.LogException(e); }
                }
                return (m, tm);
            }).ContinueWith(t =>
            {
                _meshBusy = false;
                if (t.IsFaulted) { Debug.LogException(t.Exception); return; }
                _meshBuiltFromCount = input.Count;
                ApplyMesh(t.Result.m, t.Result.tm);
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        private Texture2D _meshTexture;

        private void ApplyMesh(ScanMesh m, TexturedMesh tm)
        {
            if (_meshGo == null)
            {
                _meshGo = new GameObject("Layer: Mesh");
                _meshGo.AddComponent<MeshFilter>();
                var sh = Resources.Load<Shader>("ScanUnlit");
                _meshGo.AddComponent<MeshRenderer>().material = sh != null ? new Material(sh) : new Material(HudMenu.Mat()) { color = Color.white };
            }
            var mesh = tm != null ? TexturedUnityMesh(m, tm) : ColouredUnityMesh(m);
            var mf = _meshGo.GetComponent<MeshFilter>();
            if (mf.sharedMesh != null) Destroy(mf.sharedMesh);
            mf.sharedMesh = mesh;

            var mat = _meshGo.GetComponent<MeshRenderer>().material;
            if (_meshTexture != null) { Destroy(_meshTexture); _meshTexture = null; }
            if (tm != null)
            {
                _meshTexture = new Texture2D(tm.AtlasSize, tm.AtlasSize, TextureFormat.RGB24, true)
                {
                    wrapMode = TextureWrapMode.Clamp,
                    filterMode = FilterMode.Trilinear,
                    anisoLevel = 4,
                };
                _meshTexture.SetPixelData(tm.Atlas, 0);
                _meshTexture.Apply(true, true); // build smaller copies for distance, then free the CPU copy
            }
            mat.mainTexture = _meshTexture; // null = plain white, so the scan colours show
            _meshGo.SetActive(_mesh);
        }

        private static Mesh ColouredUnityMesh(ScanMesh m)
        {
            var verts = new Vector3[m.VertexCount];
            var cols = new Color32[m.VertexCount];
            for (int i = 0; i < m.VertexCount; i++)
            {
                verts[i] = new Vector3(m.V[3 * i], m.V[3 * i + 1], m.V[3 * i + 2]);
                cols[i] = new Color32(m.C[3 * i], m.C[3 * i + 1], m.C[3 * i + 2], 255);
            }
            var mesh = new Mesh { indexFormat = IndexFormat.UInt32 };
            mesh.vertices = verts;
            mesh.colors32 = cols;
            mesh.SetTriangles(m.T, 0);
            mesh.RecalculateBounds();
            return mesh;
        }

        /// <summary>Each corner needs its own texture spot, so vertices are split where the texture coordinates differ.</summary>
        private static Mesh TexturedUnityMesh(ScanMesh m, TexturedMesh tm)
        {
            var map = new System.Collections.Generic.Dictionary<long, int>();
            var verts = new System.Collections.Generic.List<Vector3>();
            var uvs = new System.Collections.Generic.List<Vector2>();
            var tris = new int[m.T.Count];
            float inv = 1f / tm.AtlasSize;
            for (int c = 0; c < m.T.Count; c++)
            {
                int vi = m.T[c], ux = tm.UV[2 * c], uy = tm.UV[2 * c + 1];
                long key = ((long)vi << 28) | ((long)ux << 14) | (long)uy;
                if (!map.TryGetValue(key, out int id))
                {
                    id = verts.Count;
                    map[key] = id;
                    verts.Add(new Vector3(m.V[3 * vi], m.V[3 * vi + 1], m.V[3 * vi + 2]));
                    uvs.Add(new Vector2(ux * inv, uy * inv));
                }
                tris[c] = id;
            }
            var cols = new Color32[verts.Count];
            for (int i = 0; i < cols.Length; i++) cols[i] = new Color32(255, 255, 255, 255);
            var mesh = new Mesh { indexFormat = IndexFormat.UInt32 };
            mesh.SetVertices(verts);
            mesh.SetUVs(0, uvs);
            mesh.colors32 = cols;
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateBounds();
            return mesh;
        }

        // ---------- Export ----------

        /// <summary>
        /// Saves the scan, a coloured OBJ mesh and a PLY point cloud on the headset, in
        /// Android/data/(app)/files/exports. Copy them to the PC over USB.
        /// </summary>
        public void ExportFiles()
        {
            if (_scan == null || _scan.CellCount == 0) { _sender?.SetStatus("Nothing to export yet. Start a scan first."); return; }
            var input = _scan.Snapshot();
            var views = _scan.HeadsetViews();
            string dir = Path.Combine(Application.persistentDataPath, "exports");
            Directory.CreateDirectory(dir);
            string name = "scan_" + DateTime.Now.ToString("yyyyMMdd_HHmmss");
            _sender?.SetStatus("Exporting...");
            float voxel = 0.02f;
            Task.Run(() =>
            {
                var mesh = SurfaceMesher.Build(input, voxel);
                WriteObj(Path.Combine(dir, name + "_mesh.obj"), mesh);
                if (views.Count > 0)
                {
                    var tm = Texturer.Build(mesh, views, 4096, 4096, null, 4);
                    if (tm != null) WriteTexturedObj(dir, name + "_textured", mesh, tm);
                }
                WritePly(Path.Combine(dir, name + "_points.ply"), input);
                return mesh.TriangleCount;
            }).ContinueWith(t =>
            {
                if (t.IsFaulted) _sender?.SetStatus("Export failed: " + t.Exception?.GetBaseException().Message);
                else
                {
                    _sender?.SaveOnHeadset(); // the raw scan, for Revit's Import Scan File
                    _sender?.SetStatus($"Exported {name}: mesh ({t.Result:N0} triangles) + points.\nOn the PC: Quest 3S > Android > data > ... > files > exports");
                }
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        // Unity is left-handed and Y-up; OBJ is right-handed and Y-up: flip Z (and the triangle order).
        private static void WriteObj(string path, ScanMesh m)
        {
            var ci = CultureInfo.InvariantCulture;
            using var w = new StreamWriter(path, false, new UTF8Encoding(false));
            w.WriteLine("# Room to Revit headset export (metres, Y up), vertex colours");
            for (int i = 0; i < m.VertexCount; i++)
                w.WriteLine(string.Format(ci, "v {0:0.####} {1:0.####} {2:0.####} {3:0.###} {4:0.###} {5:0.###}",
                    m.V[3 * i], m.V[3 * i + 1], -m.V[3 * i + 2], m.C[3 * i] / 255f, m.C[3 * i + 1] / 255f, m.C[3 * i + 2] / 255f));
            for (int t = 0; t < m.TriangleCount; t++)
                w.WriteLine($"f {m.T[3 * t] + 1} {m.T[3 * t + 2] + 1} {m.T[3 * t + 1] + 1}");
        }

        // OBJ + MTL + JPG with the photo texture (headset-quality photos; the PC version is sharper).
        private static void WriteTexturedObj(string dir, string name, ScanMesh m, TexturedMesh tm)
        {
            var ci = CultureInfo.InvariantCulture;
            byte[] jpg = ImageConversion.EncodeArrayToJPG(tm.Atlas, UnityEngine.Experimental.Rendering.GraphicsFormat.R8G8B8_SRGB,
                (uint)tm.AtlasSize, (uint)tm.AtlasSize, 0, 90);
            File.WriteAllBytes(Path.Combine(dir, name + ".jpg"), jpg);
            File.WriteAllText(Path.Combine(dir, name + ".mtl"), $"newmtl scan\nKa 1 1 1\nKd 1 1 1\nKs 0 0 0\nillum 1\nmap_Kd {name}.jpg\n");
            using var w = new StreamWriter(Path.Combine(dir, name + ".obj"), false, new UTF8Encoding(false));
            w.WriteLine("# Room to Revit headset export with photo texture (metres, Y up)");
            w.WriteLine($"mtllib {name}.mtl");
            for (int i = 0; i < m.VertexCount; i++)
                w.WriteLine(string.Format(ci, "v {0:0.####} {1:0.####} {2:0.####}", m.V[3 * i], m.V[3 * i + 1], -m.V[3 * i + 2]));
            float inv = 1f / tm.AtlasSize;
            for (int c = 0; c < m.T.Count; c++)
                w.WriteLine(string.Format(ci, "vt {0:0.######} {1:0.######}", tm.UV[2 * c] * inv, tm.UV[2 * c + 1] * inv));
            w.WriteLine("usemtl scan");
            for (int t = 0; t < m.TriangleCount; t++)
            {
                int a = 3 * t, b = 3 * t + 1, c = 3 * t + 2; // corner numbers = vt numbers
                w.WriteLine($"f {m.T[a] + 1}/{a + 1} {m.T[c] + 1}/{c + 1} {m.T[b] + 1}/{b + 1}");
            }
        }

        // PLY points in Revit-style axes (Z up): Unity (x, y, z) -> (x, z, y).
        private static void WritePly(string path, MeshInput s)
        {
            using var fs = File.Create(path);
            var head = "ply\nformat binary_little_endian 1.0\ncomment Room to Revit headset export, metres, Z up\n" +
                       $"element vertex {s.Count}\nproperty float x\nproperty float y\nproperty float z\n" +
                       "property uchar red\nproperty uchar green\nproperty uchar blue\nend_header\n";
            var hb = Encoding.ASCII.GetBytes(head);
            fs.Write(hb, 0, hb.Length);
            using var w = new BinaryWriter(fs);
            for (int i = 0; i < s.Count; i++)
            {
                w.Write(s.X[i]); w.Write(s.Z[i]); w.Write(s.Y[i]);
                w.Write(s.R[i]); w.Write(s.G[i]); w.Write(s.B[i]);
            }
        }
    }
}
