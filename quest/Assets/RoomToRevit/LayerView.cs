// The three layers you can switch on and off in the headset, drawn over your real room:
//   Revit model  - walls (blue), doors (orange) and windows (cyan) from the room scan
//   Mesh         - coloured surface built on the headset from the walk-around scan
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
            float voxel = meshVoxel;
            Task.Run(() => SurfaceMesher.Build(input, voxel)).ContinueWith(t =>
            {
                _meshBusy = false;
                if (t.IsFaulted) { Debug.LogException(t.Exception); return; }
                _meshBuiltFromCount = input.Count;
                ApplyMesh(t.Result);
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        private ScanMesh _lastMesh;

        private void ApplyMesh(ScanMesh m)
        {
            _lastMesh = m;
            if (_meshGo == null)
            {
                _meshGo = new GameObject("Layer: Mesh");
                _meshGo.AddComponent<MeshFilter>();
                _meshGo.AddComponent<MeshRenderer>().material = new Material(HudMenu.Mat()) { color = Color.white };
            }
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
            var mf = _meshGo.GetComponent<MeshFilter>();
            if (mf.sharedMesh != null) Destroy(mf.sharedMesh);
            mf.sharedMesh = mesh;
            _meshGo.SetActive(_mesh);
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
            string dir = Path.Combine(Application.persistentDataPath, "exports");
            Directory.CreateDirectory(dir);
            string name = "scan_" + DateTime.Now.ToString("yyyyMMdd_HHmmss");
            _sender?.SetStatus("Exporting...");
            float voxel = 0.02f;
            Task.Run(() =>
            {
                var mesh = SurfaceMesher.Build(input, voxel);
                WriteObj(Path.Combine(dir, name + "_mesh.obj"), mesh);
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
