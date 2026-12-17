// The Mesh layer: a surface laid over the point cloud dots, wearing the camera photos.
//
// Mesh is never made by itself. It only appears where you ask for it:
//   Spray mesh                 - the mesh gun (Mesh mode): hold the trigger and mesh appears under
//                                the square, from the dots already there (no new dots). A camera
//                                photo is kept while you spray, and pasted on.
//   Point cloud spray meshing  - switch it on and the gun adds dots AND meshes them as they come.
//   Generate from all points   - meshes every dot you have.
//   Clear all mesh             - removes the mesh (the dots stay).
//
// How: the room is cut into 1 m pieces. Every 10 cm spot you mesh is remembered; a piece is
// rebuilt (on a background thread) from the dots in its remembered spots, so only the pieces
// you touch are rebuilt, and the mesh grows while you spray.
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Rendering;

namespace RoomToRevit
{
    public class MeshLayer : MonoBehaviour
    {
        const float Piece = 1.0f;   // metres per piece
        const float Spot = 0.10f;   // metres per remembered spot
        const int MaxBuilding = 2;  // pieces built at the same time

        [Tooltip("Mesh detail, in metres. Smaller = finer but slower.")]
        public float voxel = 0.025f;

        /// <summary>"Point cloud spray meshing": new dots are meshed as they are added.</summary>
        public static bool Live { get; private set; }
        public bool Visible { get; private set; }
        public int PieceCount => _pieces.Count;
        public int Building => _building;
        public int Waiting { get { int n = 0; foreach (var p in _pieces.Values) if (p.Dirty) n++; return n; } }
        public string Status { get; private set; } = "";

        private class PieceGo
        {
            public GameObject Go;
            public Texture2D Tex;
            public bool Dirty, Busy;
            public float NotBefore;
            public int Version;
        }

        private readonly Dictionary<Vector3Int, PieceGo> _pieces = new Dictionary<Vector3Int, PieceGo>();
        private readonly HashSet<long> _spots = new HashSet<long>();
        private readonly HashSet<Vector3Int> _recent = new HashSet<Vector3Int>();
        private float _refreshRecentAt = -1;
        private int _building;
        private ScanCapture _scan;
        private ScannerGun _gun;
        private Transform _root;
        private Material _texMat, _colMat;
        private float _nextSpray;

        private void Start()
        {
            _scan = FindFirstObjectByType<ScanCapture>();
            _gun = FindFirstObjectByType<ScannerGun>();
            _root = new GameObject("Layer: Mesh").transform;
            var sh = Resources.Load<Shader>("ScanUnlit");
            _texMat = sh != null ? new Material(sh) : new Material(HudMenu.Mat()) { color = Color.white };
            _colMat = sh != null ? new Material(sh) : new Material(HudMenu.Mat()) { color = Color.white };
            ScanCapture.PointAdded += OnPointAdded;
            SetVisible(false);
        }

        private void OnDestroy() { ScanCapture.PointAdded -= OnPointAdded; }

        // ---------- Menu actions ----------

        public void SetVisible(bool on)
        {
            Visible = on;
            if (_root != null) _root.gameObject.SetActive(on);
        }

        public void SetLive(bool on)
        {
            Live = on;
            if (on) SetVisible(true);
        }

        /// <summary>Generate from all points.</summary>
        public void GenerateAll()
        {
            if (_scan == null || _scan.CellCount == 0) { Status = "No dots yet. Scan in Point cloud mode first."; return; }
            _scan.ForEachPoint(p => Mark(p));
            SetVisible(true);
            Status = $"Meshing all {_scan.CellCount:N0} dots...";
        }

        public void ClearAll()
        {
            foreach (var p in _pieces.Values)
            {
                p.Version++;
                if (p.Go != null) Destroy(p.Go);
                if (p.Tex != null) Destroy(p.Tex);
            }
            _pieces.Clear();
            _spots.Clear();
            _recent.Clear();
            Status = "Mesh cleared. The dots are still there.";
        }

        // ---------- Marking spots ----------

        private static long SpotKey(Vector3 p)
        {
            long x = Mathf.FloorToInt(p.x / Spot) + (1 << 20), y = Mathf.FloorToInt(p.y / Spot) + (1 << 20), z = Mathf.FloorToInt(p.z / Spot) + (1 << 20);
            return (x << 42) | (y << 21) | z;
        }

        private static Vector3Int PieceOf(Vector3 p) =>
            new Vector3Int(Mathf.FloorToInt(p.x / Piece), Mathf.FloorToInt(p.y / Piece), Mathf.FloorToInt(p.z / Piece));

        private void Mark(Vector3 p)
        {
            if (!_spots.Add(SpotKey(p))) return;
            var key = PieceOf(p);
            if (!_pieces.TryGetValue(key, out var piece)) { piece = new PieceGo(); _pieces[key] = piece; }
            piece.Dirty = true;
            // A spot near a piece's edge also changes the neighbour's border.
            Vector3 f = p / Piece - (Vector3)key;
            for (int a = 0; a < 3; a++)
            {
                int d = f[a] < 0.06f ? -1 : f[a] > 0.94f ? 1 : 0;
                if (d == 0) continue;
                var n = key; n[a] += d;
                if (_pieces.TryGetValue(n, out var np)) np.Dirty = true;
            }
            _recent.Add(key);
        }

        private void OnPointAdded(Vector3 p)
        {
            if (Live) Mark(p);
        }

        // ---------- Every frame ----------

        private void Update()
        {
            if (_scan == null) _scan = FindFirstObjectByType<ScanCapture>();
            if (_gun == null) _gun = FindFirstObjectByType<ScannerGun>();

            // Mesh gun: mark the dots inside the square, a few times a second.
            bool spraying = _gun != null && _gun.Active && _gun.IsFiring && _gun.MeshGun;
            if (spraying && Time.time >= _nextSpray && _scan != null)
            {
                _nextSpray = Time.time + 0.15f;
                float reach = _gun.Distance + 0.05f;
                int before = _spots.Count;
                _scan.ForEachPoint(p => { if (_gun.Contains(p) && _gun.DepthAlongAim(p) <= reach) Mark(p); });
                if (!Visible) SetVisible(true);
                if (_scan.CellCount == 0) Status = "No dots here. The mesh gun meshes dots you have scanned (Point cloud mode).";
                else if (_spots.Count == before && _recent.Count == 0) Status = "No dots in the square: scan this spot first, or switch on Point cloud spray meshing.";
                else Status = "Meshing under the square...";
                _refreshRecentAt = Time.time + 1.2f;
            }
            if (Live && _gun != null && _gun.IsFiring) _refreshRecentAt = Time.time + 1.2f;

            // After you stop spraying, rebuild the sprayed pieces once more so the newest photos are on them.
            if (!spraying && _refreshRecentAt > 0 && Time.time >= _refreshRecentAt)
            {
                foreach (var k in _recent) if (_pieces.TryGetValue(k, out var p)) p.Dirty = true;
                _recent.Clear();
                _refreshRecentAt = -1;
            }
            if (spraying) foreach (var k in _recent) if (_pieces.TryGetValue(k, out var p)) p.Dirty = true;

            // Start building dirty pieces (nearest to you first).
            if (_building < MaxBuilding && _scan != null)
            {
                Vector3 head = Camera.main != null ? Camera.main.transform.position : Vector3.zero;
                Vector3Int best = default; float bestD = float.MaxValue; bool found = false;
                foreach (var kv in _pieces)
                {
                    var p = kv.Value;
                    if (!p.Dirty || p.Busy || Time.time < p.NotBefore) continue;
                    float d = ((Vector3)kv.Key * Piece + Vector3.one * (Piece / 2) - head).sqrMagnitude;
                    if (d < bestD) { bestD = d; best = kv.Key; found = true; }
                }
                if (found) Build(best);
            }

            if (_building == 0 && Waiting == 0 && Status.StartsWith("Meshing")) Status = $"Mesh: {_pieces.Count} piece(s).";
        }

        // ---------- Building one piece ----------

        private void Build(Vector3Int key)
        {
            var piece = _pieces[key];
            piece.Dirty = false;
            piece.Busy = true;
            piece.NotBefore = Time.time + 0.25f;
            int version = piece.Version;

            Vector3 min = (Vector3)key * Piece, max = min + Vector3.one * Piece;
            float margin = voxel * 3;
            var lo = min - Vector3.one * margin; var hi = max + Vector3.one * margin;
            var spots = _spots;
            var input = _scan.SnapshotWhere(p =>
                p.x >= lo.x && p.y >= lo.y && p.z >= lo.z && p.x < hi.x && p.y < hi.y && p.z < hi.z && spots.Contains(SpotKey(p)));
            if (input.Count < 20) { piece.Busy = false; return; }
            var views = _scan.HeadsetViewsNear((min + max) / 2, Piece);
            float vox = voxel;
            _building++;
            Task.Run(() =>
            {
                var full = SurfaceMesher.Build(input, vox);
                var m = Clip(full, min, max);
                TexturedMesh tm = null;
                if (views.Count > 0 && m.TriangleCount > 0)
                {
                    try { tm = Texturer.Build(m, views, 256, 1024, null, 4); }
                    catch (Exception e) { Debug.LogException(e); }
                }
                return (m, tm);
            }).ContinueWith(t =>
            {
                _building--;
                piece.Busy = false;
                if (t.IsFaulted) { Debug.LogException(t.Exception); return; }
                if (piece.Version != version || !_pieces.ContainsKey(key)) return; // cleared meanwhile
                Apply(piece, key, t.Result.m, t.Result.tm);
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        /// <summary>Keeps only the triangles whose middle is inside the piece, so pieces meet without overlap.</summary>
        private static ScanMesh Clip(ScanMesh m, Vector3 min, Vector3 max)
        {
            var o = new ScanMesh { VoxelSize = m.VoxelSize };
            var map = new Dictionary<int, int>();
            for (int t = 0; t < m.TriangleCount; t++)
            {
                float cx = 0, cy = 0, cz = 0;
                for (int k = 0; k < 3; k++) { int v = m.T[3 * t + k]; cx += m.V[3 * v]; cy += m.V[3 * v + 1]; cz += m.V[3 * v + 2]; }
                cx /= 3; cy /= 3; cz /= 3;
                if (cx < min.x || cy < min.y || cz < min.z || cx >= max.x || cy >= max.y || cz >= max.z) continue;
                for (int k = 0; k < 3; k++)
                {
                    int v = m.T[3 * t + k];
                    if (!map.TryGetValue(v, out int nv))
                    {
                        nv = o.VertexCount;
                        map[v] = nv;
                        o.V.Add(m.V[3 * v]); o.V.Add(m.V[3 * v + 1]); o.V.Add(m.V[3 * v + 2]);
                        o.C.Add(m.C[3 * v]); o.C.Add(m.C[3 * v + 1]); o.C.Add(m.C[3 * v + 2]);
                    }
                    o.T.Add(nv);
                }
            }
            return o;
        }

        private void Apply(PieceGo piece, Vector3Int key, ScanMesh m, TexturedMesh tm)
        {
            if (piece.Go == null)
            {
                piece.Go = new GameObject($"Mesh piece {key}");
                piece.Go.transform.SetParent(_root, false);
                piece.Go.AddComponent<MeshFilter>();
                piece.Go.AddComponent<MeshRenderer>();
            }
            var mf = piece.Go.GetComponent<MeshFilter>();
            if (mf.sharedMesh != null) Destroy(mf.sharedMesh);
            mf.sharedMesh = m.TriangleCount == 0 ? null : tm != null ? TexturedUnityMesh(m, tm) : ColouredUnityMesh(m);

            var mr = piece.Go.GetComponent<MeshRenderer>();
            if (piece.Tex != null) { Destroy(piece.Tex); piece.Tex = null; }
            if (tm != null)
            {
                piece.Tex = new Texture2D(tm.AtlasSize, tm.AtlasSize, TextureFormat.RGB24, true)
                {
                    wrapMode = TextureWrapMode.Clamp,
                    filterMode = FilterMode.Trilinear,
                    anisoLevel = 4,
                };
                piece.Tex.SetPixelData(tm.Atlas, 0);
                piece.Tex.Apply(true, true);
                mr.material = new Material(_texMat) { mainTexture = piece.Tex };
            }
            else mr.sharedMaterial = _colMat; // no photo yet: the dots' colours
        }

        public static Mesh ColouredUnityMesh(ScanMesh m)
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
        public static Mesh TexturedUnityMesh(ScanMesh m, TexturedMesh tm)
        {
            var map = new Dictionary<long, int>();
            var verts = new List<Vector3>();
            var uvs = new List<Vector2>();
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
    }
}
