// The three layers you can switch on and off in the headset, drawn over your real room:
//   Revit model  - walls, doors, windows and furniture (drawn and edited by ModelEditor)
//   Mesh         - surface laid on the dots, wearing the camera photos (MeshLayer; only where you mesh)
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

        private bool _model, _cloud = true;
        private ModelEditor _editor;
        private ScanCapture _scan;
        private RoomScanSender _sender;
        private MeshLayer _meshLayer;

        private MeshLayer MeshL => _meshLayer != null ? _meshLayer : (_meshLayer = FindFirstObjectByType<MeshLayer>());
        public bool MeshBusy => MeshL != null && MeshL.Building > 0;
        public bool IsOn(Layer l) => l == Layer.Model ? _model : l == Layer.Mesh ? (MeshL != null && MeshL.Visible) : _cloud;

        private void Awake()
        {
            if (FindFirstObjectByType<MeshLayer>() == null) gameObject.AddComponent<MeshLayer>();
        }

        private void Start()
        {
            _scan = FindFirstObjectByType<ScanCapture>();
            _sender = FindFirstObjectByType<RoomScanSender>();
            _editor = FindFirstObjectByType<ModelEditor>();
            _editor?.SetVisible(_model);
        }

        public void SetModel(bool on)
        {
            _model = on;
            if (_editor == null) _editor = FindFirstObjectByType<ModelEditor>();
            _editor?.SetVisible(on);
        }

        public void Toggle(Layer l)
        {
            switch (l)
            {
                case Layer.Model: SetModel(!_model); break;
                case Layer.Mesh: MeshL?.SetVisible(!MeshL.Visible); break; // only shows or hides: mesh is never built by itself
                case Layer.PointCloud: _cloud = !_cloud; break;
            }
        }

        public void SetPointCloud(bool on) => _cloud = on;

        private void Update()
        {
            if (_scan != null && _scan.PreviewRenderer != null) _scan.PreviewRenderer.enabled = _cloud;
        }

        // ---------- Export ----------

        /// <summary>
        /// Saves the scan, a coloured OBJ mesh and a PLY point cloud on the headset, in
        /// Android/data/(app)/files/exports. Copy them to the PC over USB.
        /// </summary>
        public void ExportFiles(string baseName = null)
        {
            if (_scan == null || _scan.CellCount == 0) { if (baseName == null) _sender?.SetStatus("Nothing to export yet. Start a scan first."); return; }
            string before = _sender != null ? _sender.StatusText : "";
            var input = _scan.Snapshot();
            var views = _scan.HeadsetViews();
            string dir = Path.Combine(Application.persistentDataPath, "exports");
            Directory.CreateDirectory(dir);
            string name = baseName ?? "scan_" + DateTime.Now.ToString("yyyyMMdd_HHmmss");
            _sender?.SetStatus(before + "\nMaking the mesh (OBJ) and dots (PLY) files...");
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
                    _sender?.SetStatus(before + $"\nAlso {name}_mesh.obj ({t.Result:N0} triangles) + {name}_points.ply. On the PC: Quest 3S > Android > data > ... > files > exports");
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
