// Walk-around scan: builds a coloured 3D point cloud of the room while you look around.
//
// How it works: for a grid of pixels in the passthrough colour camera, we shoot a ray
// through that pixel and ask Meta's depth system where it hits the real world
// (EnvironmentRaycastManager). The hit point gets the colour of that pixel.
// Points are merged into 1.5 cm cells, so looking at the same spot twice doesn't
// double the data; it averages it.
//
// While scanning it also keeps sharp camera photos (with where the camera was looking), so the
// mesh can be "wallpapered" with the real photos later (see Texturer.cs).
//
// Controls: left controller X = start / pause auto scan (Point cloud mode).
// The floating menu (HudMenu) has the same actions.
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Meta.XR;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
#if UNITY_ANDROID && !UNITY_EDITOR
using UnityEngine.Android;
#endif

namespace RoomToRevit
{
    public class ScanCapture : MonoBehaviour
    {
        public const string CameraPermission = "horizonos.permission.HEADSET_CAMERA";

        [Tooltip("Size of one merged cell, in metres.")]
        public float cellSize = 0.015f;
        [Tooltip("Rays per camera frame, across x down.")]
        public int raysAcross = 40;
        public int raysDown = 30;
        [Tooltip("Ignore hits further than this (metres). Depth gets noisy far away.")]
        public float maxDistance = 4.0f;
        [Tooltip("Stop adding points after this many cells.")]
        public int maxCells = 3_000_000;
        [Tooltip("How many points the headset preview shows at most.")]
        public int maxPreview = 150_000;

        [Header("Photos for the texture")]
        [Tooltip("Most camera photos kept for the texture.")]
        public int maxPhotos = 120;
        [Tooltip("A new photo needs the camera to have moved this far (metres)...")]
        public float photoMinMove = 0.30f;
        [Tooltip("...or turned this much (degrees) from every photo already kept.")]
        public float photoMinTurn = 20f;
        [Tooltip("Skip photos while the head turns faster than this (degrees per second): they would be blurry.")]
        public float photoMaxTurnSpeed = 30f;
        [Tooltip("The headset's own textured mesh uses photos shrunk by this factor (saves memory).")]
        public int headsetPhotoShrink = 3;

        public bool IsScanning { get; private set; }
        public Renderer PreviewRenderer { get; private set; }

        // ---------- Density and point size ----------

        // Spacing between points (metres) and camera rays per frame, from coarsest to finest.
        static readonly float[] DensityCell = { 0.30f, 0.20f, 0.15f, 0.10f, 0.05f, 0.03f, 0.02f, 0.015f, 0.010f, 0.005f };
        static readonly int[] DensityRaysX = { 20, 20, 24, 24, 28, 32, 36, 40, 56, 80 };
        public const int DensityLevels = 10;
        const int DefaultDensity = 7; // 1.5 cm

        /// <summary>0 = 30 cm (coarsest) ... 9 = 5 mm (finest). The depth sensor's own detail is
        /// coarser than the finest steps, so they mostly help close up, within about 1 m.</summary>
        public int Density { get; private set; } = DefaultDensity;

        public void SetDensity(int level)
        {
            Density = Mathf.Clamp(level, 0, DensityLevels - 1);
            cellSize = DensityCell[Density];
            raysAcross = DensityRaysX[Density];
            raysDown = raysAcross * 3 / 4;
            PlayerPrefs.SetInt("r2r_density3", Density);
        }

        public void CycleDensity() => SetDensity((Density + 1) % DensityLevels);

        public string DensityLabel => DensityCell[Density] < 0.01f ? $"{DensityCell[Density] * 1000:0} mm" : $"{DensityCell[Density] * 100:0.#} cm";

        /// <summary>How big each dot is drawn in the headset, in metres (display only; the data is the same).</summary>
        public float PointSize
        {
            get => _pointSize;
            set { _pointSize = Mathf.Clamp(value, 0.002f, 0.05f); _previewDirty = true; PlayerPrefs.SetFloat("r2r_point_size", _pointSize); }
        }
        private float _pointSize = 0.015f;

        public void ToggleScanning()
        {
            if (!IsScanning && RoomModel.Mode != ScanMode.PointCloud)
            {
                Status = "Switch to Point cloud mode in the menu to scan dots.";
                return;
            }
            IsScanning = !IsScanning;
            if (IsScanning) RequestCameraPermission();
            else Status = $"Paused: {_count:N0} points. X or menu = resume.";
        }
        /// <summary>Start capturing everything in view, in any mode (fully automatic room building).</summary>
        public void StartScanningAnyMode()
        {
            if (IsScanning) return;
            IsScanning = true;
            RequestCameraPermission();
        }

        /// <summary>Adds the scanned dots within radius of c (Unity coordinates) to list. Returns how many.</summary>
        public int PointsNear(Vector3 c, float radius, List<Vector3> list, int max = 4000)
        {
            float r2 = radius * radius; int added = 0;
            for (int k = 0; k < _count && added < max; k++)
            {
                Vector3 p = _posSum[k] / _hits[k];
                if ((p - c).sqrMagnitude <= r2) { list.Add(p); added++; }
            }
            return added;
        }

        public void Pause()
        {
            if (!IsScanning) return;
            IsScanning = false;
            Status = $"Paused: {_count:N0} points, {PhotoCount} photos.";
        }

        public int CellCount => _count;
        public string Status { get; private set; } = "";

        private EnvironmentRaycastManager _raycaster;
        private PassthroughCameraAccess _camera;
        private ParticleSystem _preview;
        private float _nextPreview;
        private bool _previewDirty;
        private readonly System.Random _rand = new System.Random();

        // Cell storage (struct-of-arrays, grows as needed)
        // One cell grid per density level, so a finer scan adds detail on top of a coarser one.
        private readonly Dictionary<long, int>[] _index = NewIndex();
        private static Dictionary<long, int>[] NewIndex()
        {
            var d = new Dictionary<long, int>[DensityLevels];
            for (int i = 0; i < d.Length; i++) d[i] = new Dictionary<long, int>();
            return d;
        }
        private Vector3[] _posSum = new Vector3[65536];
        private Vector3[] _nrmSum = new Vector3[65536];
        private Vector3[] _colSum = new Vector3[65536];
        private int[] _hits = new int[65536];
        private int _count;

        private void Awake()
        {
            // Saved settings, read early so the menu shows them.
            _pointSize = PlayerPrefs.GetFloat("r2r_point_size", 0.015f);
            SetDensity(PlayerPrefs.GetInt("r2r_density3", DefaultDensity));
        }

        private void Start()
        {
            _raycaster = FindFirstObjectByType<EnvironmentRaycastManager>();
            if (_raycaster == null) _raycaster = gameObject.AddComponent<EnvironmentRaycastManager>();
            _camera = FindFirstObjectByType<PassthroughCameraAccess>();
            if (_camera == null)
            {
                _camera = gameObject.AddComponent<PassthroughCameraAccess>();
                _camera.CameraPosition = PassthroughCameraAccess.CameraPositionType.Left;
            }
            RequestCameraPermission();
            CreatePreview();
        }

        private static void RequestCameraPermission()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (!Permission.HasUserAuthorizedPermission(CameraPermission))
                Permission.RequestUserPermission(CameraPermission);
#endif
        }

        private static bool HasCameraPermission()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            return Permission.HasUserAuthorizedPermission(CameraPermission);
#else
            return true;
#endif
        }

        private void Update()
        {
            // X = auto scan on / off, only in Point cloud mode (in Measure mode X takes a screenshot).
            if (OVRInput.GetDown(OVRInput.RawButton.X) && RoomModel.Mode == ScanMode.PointCloud)
                ToggleScanning();

            if (_gun == null) _gun = FindFirstObjectByType<ScannerGun>();
            bool gunFiring = _gun != null && _gun.Active && _gun.IsFiring;
            bool meshOnly = RoomModel.Mode == ScanMode.Mesh && !MeshLayer.Live; // mesh gun: no new dots
            if (gunFiring && meshOnly) TakePhotoOnly();
            else if (gunFiring && _gun.Erasing && RoomModel.Mode == ScanMode.PointCloud) EraseWithGun(_gun);
            else if (gunFiring) Capture(_gun);
            else if (IsScanning) Capture(null);
            else if (_gun != null && _gun.Active && RoomModel.Mode == ScanMode.PointCloud)
                Status = $"{_count:N0} points, {PhotoCount} photos. Aim the square and hold the trigger to scan.";

            if (_previewDirty && Time.time >= _nextPreview)
            {
                UpdatePreview();
                _nextPreview = Time.time + 0.5f;
                _previewDirty = false;
            }
        }

        /// <summary>Mesh gun: keeps camera photos of what you spray (for its texture) without adding dots.</summary>
        private void TakePhotoOnly()
        {
            if (!HasCameraPermission()) { RequestCameraPermission(); return; }
            if (_camera == null || !_camera.IsPlaying || !_camera.IsUpdatedThisFrame) return;
            NativeArray<Color32> colors = _camera.GetColors();
            Vector2Int res = _camera.CurrentResolution;
            if (!colors.IsCreated || colors.Length < res.x * res.y) return;
            TryTakePhoto(colors, res, _camera.GetCameraPose());
        }

        /// <summary>The passthrough camera (for measurement screenshots).</summary>
        public PassthroughCameraAccess PassthroughCam => _camera;

        /// <summary>Called for every new dot (used by "Point cloud spray meshing").</summary>
        public static Action<Vector3> PointAdded;

        /// <summary>Runs f on every dot (Unity coordinates).</summary>
        public void ForEachPoint(Action<Vector3> f)
        {
            for (int k = 0; k < _count; k++) f(_posSum[k] / _hits[k]);
        }

        /// <summary>Copy of the dots the test says yes to, for meshing a part of the room.</summary>
        public MeshInput SnapshotWhere(Func<Vector3, bool> test)
        {
            var idx = new List<int>();
            for (int k = 0; k < _count; k++) if (test(_posSum[k] / _hits[k])) idx.Add(k);
            int n = idx.Count;
            var m = new MeshInput
            {
                Count = n,
                X = new float[n], Y = new float[n], Z = new float[n],
                NX = new float[n], NY = new float[n], NZ = new float[n],
                R = new byte[n], G = new byte[n], B = new byte[n], Hits = new byte[n],
            };
            for (int i = 0; i < n; i++)
            {
                int k = idx[i];
                float h = _hits[k];
                Vector3 p = _posSum[k] / h, nr = _nrmSum[k].normalized, c = _colSum[k] / h;
                m.X[i] = p.x; m.Y[i] = p.y; m.Z[i] = p.z;
                m.NX[i] = nr.x; m.NY[i] = nr.y; m.NZ[i] = nr.z;
                m.R[i] = (byte)Mathf.Clamp(c.x, 0, 255); m.G[i] = (byte)Mathf.Clamp(c.y, 0, 255); m.B[i] = (byte)Mathf.Clamp(c.z, 0, 255);
                m.Hits[i] = (byte)Mathf.Min(_hits[k], 255);
            }
            return m;
        }

        /// <summary>Adds dots read back from a saved scan (Unity coordinates).</summary>
        public void ImportPoint(Vector3 p, Vector3 n, Color32 c, int hits)
        {
            if (_count >= maxCells) return;
            if (_count == _posSum.Length) Grow();
            int k = _count++;
            int level = Density;
            _index[level][Key(p, DensityCell[level])] = k;
            hits = Mathf.Max(1, hits);
            _posSum[k] = p * hits; _nrmSum[k] = n * hits; _colSum[k] = new Vector3(c.r, c.g, c.b) * hits; _hits[k] = hits;
            _previewDirty = true;
        }

        private ScannerGun _gun;

        /// <summary>Captures one camera frame: everything in view, or only inside the scanner gun's square.</summary>
        private void Capture(ScannerGun gun)
        {
            if (!HasCameraPermission()) { Status = "Scanning needs camera permission. Allow it, then press X."; return; }
            if (_raycaster == null || !EnvironmentRaycastManager.IsSupported) { Status = "Depth not available on this headset."; return; }
            if (_camera == null || !_camera.IsPlaying) { Status = "Starting the camera..."; return; }
            if (!_camera.IsUpdatedThisFrame) return;
            if (_count >= maxCells) { Status = "Scan is full. Send it (Files menu) or delete it (Delete all)."; return; }

            NativeArray<Color32> colors = _camera.GetColors();
            Vector2Int res = _camera.CurrentResolution;
            if (!colors.IsCreated || colors.Length < res.x * res.y) return;
            Pose pose = _camera.GetCameraPose();

            // With the scanner gun, only look at the part of the camera image the square covers.
            float u0 = 0, u1 = 1, v0 = 0, v1 = 1;
            if (gun != null && !SquareInImage(gun, pose, out u0, out u1, out v0, out v1))
            {
                Status = "Aim the square at something in front of you.";
                return;
            }

            int added = 0;
            for (int j = 0; j < raysDown; j++)
            {
                for (int i = 0; i < raysAcross; i++)
                {
                    // Jitter inside each grid cell so repeated frames fill the gaps.
                    float u = u0 + (u1 - u0) * (i + (float)_rand.NextDouble()) / raysAcross;
                    float v = v0 + (v1 - v0) * (j + (float)_rand.NextDouble()) / raysDown;
                    Ray ray = _camera.ViewportPointToRay(new Vector2(u, v), pose);
                    if (!_raycaster.Raycast(ray, out EnvironmentRaycastHit hit, maxDistance)) continue;
                    if (hit.status != EnvironmentRaycastHitStatus.Hit) continue;
                    if (gun != null && !gun.Contains(hit.point)) continue;

                    int px = Mathf.Clamp((int)(u * res.x), 0, res.x - 1);
                    int py = Mathf.Clamp((int)(v * res.y), 0, res.y - 1);
                    Color32 c = colors[py * res.x + px];
                    Vector3 n = hit.normalConfidence > 0.1f ? hit.normal : -ray.direction;
                    Add(hit.point, n, c);
                    added++;
                }
            }
            if (added > 0) _previewDirty = true;
            TryTakePhoto(colors, res, pose);
            Status = gun != null
                ? $"Scanning the square: {_count:N0} points, {PhotoCount} photos."
                : $"Scanning: {_count:N0} points, {PhotoCount} photos. Look slowly at every surface. X = pause";
        }

        /// <summary>Which part of the camera image (0..1) holds the scanner gun's square.</summary>
        private bool SquareInImage(ScannerGun gun, Pose pose, out float u0, out float u1, out float v0, out float v1)
        {
            u0 = v0 = 1; u1 = v1 = 0;
            Vector3 f = pose.rotation * Vector3.forward;
            Vector3 Q(float u, float v)
            {
                Vector3 d = _camera.ViewportPointToRay(new Vector2(u, v), pose).direction;
                return d / Vector3.Dot(d, f);
            }
            Vector3 A = Q(0, 0), B = Q(1, 0) - A, C = Q(0, 1) - A;
            float bb = Vector3.Dot(B, B), bc = Vector3.Dot(B, C), cc = Vector3.Dot(C, C), det = bb * cc - bc * bc;
            if (Mathf.Abs(det) < 1e-9f) return false;
            Vector3 Bd = (cc * B - bc * C) / det, Cd = (bb * C - bc * B) / det;
            int inFront = 0;
            foreach (var p in gun.Corners)
            {
                Vector3 w = p - pose.position;
                float depth = Vector3.Dot(w, f);
                if (depth < 0.05f) continue;
                Vector3 q = w / depth - A;
                float u = Vector3.Dot(q, Bd), v = Vector3.Dot(q, Cd);
                u0 = Mathf.Min(u0, u); u1 = Mathf.Max(u1, u); v0 = Mathf.Min(v0, v); v1 = Mathf.Max(v1, v);
                inFront++;
            }
            if (inFront < 4) return false;
            const float margin = 0.02f;
            u0 = Mathf.Clamp01(u0 - margin); u1 = Mathf.Clamp01(u1 + margin);
            v0 = Mathf.Clamp01(v0 - margin); v1 = Mathf.Clamp01(v1 + margin);
            return u1 - u0 > 0.005f && v1 - v0 > 0.005f;
        }

        // ---------- Photos for the texture ----------

        /// <summary>One kept camera photo. Camera model: pixel (u, v), v = 0 at the bottom, looks along A + u*B + v*C from O.</summary>
        public class Photo
        {
            public Vector3 O, A, B, C, Forward;
            public int W, H;
            public byte[] Thumb;          // 16 x 12 RGB, row 0 = bottom
            public byte[] Jpeg;           // full photo, for the PC
            public int SW, SH;
            public byte[] Small;          // shrunk RGB, row 0 = bottom, for the headset
            public volatile bool Ready;
        }

        private readonly List<Photo> _photos = new List<Photo>();
        private Pose _prevPose;
        private float _prevPoseTime = -1;
        private float _lastPhotoTime;
        private int _encoding;

        public int PhotoCount { get { lock (_photos) { int n = 0; foreach (var p in _photos) if (p.Ready) n++; return n; } } }

        private void TryTakePhoto(NativeArray<Color32> colors, Vector2Int res, Pose pose)
        {
            float now = Time.time;
            float dt = now - _prevPoseTime;
            Pose prev = _prevPose;
            _prevPose = pose; _prevPoseTime = now;
            if (dt <= 0 || dt > 0.5f) return;
            float turnSpeed = Quaternion.Angle(prev.rotation, pose.rotation) / dt;
            float moveSpeed = Vector3.Distance(prev.position, pose.position) / dt;
            if (turnSpeed > photoMaxTurnSpeed || moveSpeed > 0.5f) return; // blurry
            if (now - _lastPhotoTime < 0.5f || Volatile.Read(ref _encoding) >= 2) return;

            Vector3 f = pose.rotation * Vector3.forward;
            lock (_photos)
            {
                if (_photos.Count >= maxPhotos) return;
                foreach (var p in _photos)
                    if (Vector3.Distance(p.O, pose.position) < photoMinMove && Vector3.Angle(p.Forward, f) < photoMinTurn)
                        return; // nearly the same view as one we have
            }

            // Pinhole model from three corner rays, scaled to unit depth along the camera's forward.
            Vector3 Q(float u, float v)
            {
                Vector3 d = _camera.ViewportPointToRay(new Vector2(u, v), pose).direction;
                return d / Vector3.Dot(d, f);
            }
            Vector3 q00 = Q(0, 0), q10 = Q(1, 0), q01 = Q(0, 1);
            int w = res.x, h = res.y;
            var photo = new Photo
            {
                O = pose.position, Forward = f, A = q00, B = q10 - q00, C = q01 - q00,
                W = w, H = h, Thumb = new byte[16 * 12 * 3],
            };
            for (int ty = 0; ty < 12; ty++)
            for (int tx = 0; tx < 16; tx++)
            {
                Color32 c = colors[((ty * h + h / 2) / 12) * w + (tx * w + w / 2) / 16];
                int o = (ty * 16 + tx) * 3;
                photo.Thumb[o] = c.r; photo.Thumb[o + 1] = c.g; photo.Thumb[o + 2] = c.b;
            }

            Color32[] copy = colors.GetSubArray(0, w * h).ToArray(); // managed copy: safe to use off the main thread
            int shrink = Mathf.Max(1, headsetPhotoShrink);
            _lastPhotoTime = now;
            Interlocked.Increment(ref _encoding);
            lock (_photos) _photos.Add(photo);
            Task.Run(() =>
            {
                try
                {
                    photo.Jpeg = ImageConversion.EncodeArrayToJPG(copy, GraphicsFormat.R8G8B8A8_SRGB, (uint)w, (uint)h, 0, 85);

                    int sw = w / shrink, sh = h / shrink;
                    var small = new byte[sw * sh * 3];
                    int n = shrink * shrink;
                    for (int y = 0; y < sh; y++)
                    for (int x = 0; x < sw; x++)
                    {
                        int r = 0, g = 0, b = 0;
                        for (int yy = 0; yy < shrink; yy++)
                        {
                            int row = (y * shrink + yy) * w + x * shrink;
                            for (int xx = 0; xx < shrink; xx++) { Color32 c = copy[row + xx]; r += c.r; g += c.g; b += c.b; }
                        }
                        int o = (y * sw + x) * 3;
                        small[o] = (byte)(r / n); small[o + 1] = (byte)(g / n); small[o + 2] = (byte)(b / n);
                    }
                    photo.SW = sw; photo.SH = sh; photo.Small = small;
                    photo.Ready = true;
                }
                catch (Exception e)
                {
                    Debug.LogException(e);
                    lock (_photos) _photos.Remove(photo);
                }
                finally { Interlocked.Decrement(ref _encoding); }
            });
        }

        /// <summary>Adds a photo read back from a saved file. Decodes it here (main thread).</summary>
        public bool ImportPhoto(Vector3 o, Vector3 a, Vector3 b, Vector3 c, int w, int h, byte[] thumb, byte[] jpeg)
        {
            var tex = new Texture2D(2, 2, TextureFormat.RGB24, false);
            try
            {
                if (!tex.LoadImage(jpeg, false) || tex.width != w || tex.height != h) return false;
                Color32[] px = tex.GetPixels32();
                int shrink = Mathf.Max(1, headsetPhotoShrink), sw = w / shrink, sh = h / shrink, n = shrink * shrink;
                var small = new byte[sw * sh * 3];
                for (int y = 0; y < sh; y++)
                for (int x = 0; x < sw; x++)
                {
                    int r = 0, g = 0, bl = 0;
                    for (int yy = 0; yy < shrink; yy++)
                    {
                        int row = (y * shrink + yy) * w + x * shrink;
                        for (int xx = 0; xx < shrink; xx++) { Color32 q = px[row + xx]; r += q.r; g += q.g; bl += q.b; }
                    }
                    int k = (y * sw + x) * 3;
                    small[k] = (byte)(r / n); small[k + 1] = (byte)(g / n); small[k + 2] = (byte)(bl / n);
                }
                var photo = new Photo
                {
                    O = o, A = a, B = b, C = c, Forward = Vector3.Cross(b, c).normalized, W = w, H = h,
                    Thumb = thumb, Jpeg = jpeg, SW = sw, SH = sh, Small = small, Ready = true,
                };
                if (Vector3.Dot(photo.Forward, a) < 0) photo.Forward = -photo.Forward;
                lock (_photos) _photos.Add(photo);
                return true;
            }
            catch (Exception e) { Debug.LogException(e); return false; }
            finally { Destroy(tex); }
        }

        private List<Photo> ReadyPhotos()
        {
            var list = new List<Photo>();
            lock (_photos) foreach (var p in _photos) if (p.Ready) list.Add(p);
            return list;
        }

        /// <summary>The shrunk photos, in Unity coordinates, for texturing on the headset.</summary>
        public List<TexView> HeadsetViews()
        {
            var views = new List<TexView>();
            foreach (var p in ReadyPhotos())
            {
                // The shrunk photo covers w/shrink*shrink pixels; close enough to the full frame.
                views.Add(new TexView
                {
                    O = new[] { p.O.x, p.O.y, p.O.z }, A = new[] { p.A.x, p.A.y, p.A.z },
                    B = new[] { p.B.x, p.B.y, p.B.z }, C = new[] { p.C.x, p.C.y, p.C.z },
                    W = p.SW, H = p.SH, Rgb = p.Small,
                });
            }
            return views;
        }

        /// <summary>Only the photos that look at this spot (for texturing one piece of the mesh).</summary>
        public List<TexView> HeadsetViewsNear(Vector3 c, float reach)
        {
            var views = new List<TexView>();
            foreach (var v in HeadsetViews())
            {
                Vector3 o = new Vector3(v.O[0], v.O[1], v.O[2]);
                Vector3 a = new Vector3(v.A[0], v.A[1], v.A[2]), b = new Vector3(v.B[0], v.B[1], v.B[2]), cc = new Vector3(v.C[0], v.C[1], v.C[2]);
                Vector3 f = Vector3.Cross(b, cc).normalized;
                if (Vector3.Dot(f, a) < 0) f = -f;
                Vector3 w = c - o;
                float depth = Vector3.Dot(w, f), ad = Vector3.Dot(a, f);
                if (depth < -reach || w.magnitude > 6f) continue;
                if (depth > 0.05f)
                {
                    // Where the spot lands in the photo (0..1); keep photos that see it or nearly do.
                    Vector3 q = w * (ad / depth) - a;
                    float bb = Vector3.Dot(b, b), bc = Vector3.Dot(b, cc), c2 = Vector3.Dot(cc, cc), det = bb * c2 - bc * bc;
                    if (Mathf.Abs(det) < 1e-9f) continue;
                    float u = (c2 * Vector3.Dot(q, b) - bc * Vector3.Dot(q, cc)) / det;
                    float vv = (bb * Vector3.Dot(q, cc) - bc * Vector3.Dot(q, b)) / det;
                    float slack = reach / depth * 2f + 0.1f;
                    if (u < -slack || u > 1 + slack || vv < -slack || vv > 1 + slack) continue;
                }
                views.Add(v);
            }
            return views;
        }

        /// <summary>
        /// Writes the photos for the PC, in Revit axes like the points: per photo 12 floats
        /// (O, A, B, C), width, height, 16x12 RGB thumbnail, JPEG length, JPEG bytes.
        /// </summary>
        public int WritePhotos(Stream s, float floorY)
        {
            var w = new BinaryWriter(s);
            int n = 0;
            foreach (var p in ReadyPhotos())
            {
                if (p.Jpeg == null) continue;
                w.Write(p.O.x); w.Write(p.O.z); w.Write(p.O.y - floorY);
                foreach (var d in new[] { p.A, p.B, p.C }) { w.Write(d.x); w.Write(d.z); w.Write(d.y); }
                w.Write(p.W); w.Write(p.H);
                w.Write(p.Thumb);
                w.Write(p.Jpeg.Length);
                w.Write(p.Jpeg);
                n++;
            }
            w.Flush();
            return n;
        }

        /// <summary>
        /// Adds one measured point at the current density.
        ///  - Spot already scanned at this density: averaged into that point (more accurate, no new point).
        ///  - Spot already scanned at a finer density: ignored (it already has more detail).
        ///  - Otherwise (new spot, or only coarser so far): a new point at this density.
        /// So rescanning a wall at the same or lower density adds nothing, and a finer pass adds detail.
        /// </summary>
        private void Add(Vector3 p, Vector3 n, Color32 c)
        {
            int level = Density;
            for (int finer = DensityLevels - 1; finer > level; finer--)
                if (_index[finer].Count > 0 && _index[finer].ContainsKey(Key(p, DensityCell[finer]))) return;

            long key = Key(p, DensityCell[level]);
            if (!_index[level].TryGetValue(key, out int k))
            {
                if (_count >= maxCells) return;
                if (_count == _posSum.Length) Grow();
                k = _count++;
                _index[level][key] = k;
            }
            _posSum[k] += p;
            _nrmSum[k] += n;
            _colSum[k] += new Vector3(c.r, c.g, c.b);
            _hits[k]++;
            PointAdded?.Invoke(p);
        }

        private static long Key(Vector3 p, float cell)
        {
            long x = (long)Mathf.FloorToInt(p.x / cell) + (1 << 20);
            long y = (long)Mathf.FloorToInt(p.y / cell) + (1 << 20);
            long z = (long)Mathf.FloorToInt(p.z / cell) + (1 << 20);
            return (x << 42) | (y << 21) | z;
        }

        private void Grow()
        {
            int n = _posSum.Length * 2;
            Array.Resize(ref _posSum, n);
            Array.Resize(ref _nrmSum, n);
            Array.Resize(ref _colSum, n);
            Array.Resize(ref _hits, n);
        }

        private float _nextErase;

        /// <summary>Delete gun: removes the points inside the square, up to just behind the surface.</summary>
        private void EraseWithGun(ScannerGun gun)
        {
            if (Time.time < _nextErase) return;
            _nextErase = Time.time + 0.1f;
            float reach = gun.Distance + 0.05f;
            int removed = RemoveWhere(p => gun.Contains(p) && gun.DepthAlongAim(p) <= reach);
            if (removed > 0) _previewDirty = true;
            Status = $"Erasing: {_count:N0} points left.";
        }

        /// <summary>Removes every point the test says yes to. Returns how many.</summary>
        public int RemoveWhere(Func<Vector3, bool> test)
        {
            var keep = new int[_count];
            int n = 0;
            for (int k = 0; k < _count; k++)
            {
                Vector3 p = _posSum[k] / _hits[k];
                if (test(p)) { keep[k] = -1; continue; }
                keep[k] = n;
                if (n != k)
                {
                    _posSum[n] = _posSum[k]; _nrmSum[n] = _nrmSum[k]; _colSum[n] = _colSum[k]; _hits[n] = _hits[k];
                }
                n++;
            }
            int removed = _count - n;
            if (removed == 0) return 0;
            for (int k = n; k < _count; k++) { _posSum[k] = _nrmSum[k] = _colSum[k] = Vector3.zero; _hits[k] = 0; }
            _count = n;
            foreach (var d in _index)
            {
                var keys = new List<long>(d.Keys);
                foreach (var key in keys)
                {
                    int nk = keep[d[key]];
                    if (nk < 0) d.Remove(key); else d[key] = nk;
                }
            }
            return removed;
        }

        public void Clear()
        {
            foreach (var d in _index) d.Clear();
            _count = 0;
            Array.Clear(_posSum, 0, _posSum.Length);
            Array.Clear(_nrmSum, 0, _nrmSum.Length);
            Array.Clear(_colSum, 0, _colSum.Length);
            Array.Clear(_hits, 0, _hits.Length);
            lock (_photos) _photos.Clear();
            _previewDirty = true;
            Status = "Scan cleared. Press X to start scanning.";
        }

        // ---------- Export ----------

        /// <summary>Bytes per point in the wire format: x,y,z,nx,ny,nz as float32, then r,g,b,hits as bytes.</summary>
        public const int BytesPerPoint = 28;

        /// <summary>
        /// Writes all points in Revit axes (metres, x/y horizontal, z up from the floor).
        /// Unity (x, y, z) becomes Revit (x, z, y - floorY).
        /// </summary>
        public int WritePoints(Stream s, float floorY)
        {
            var w = new BinaryWriter(s);
            for (int k = 0; k < _count; k++)
            {
                float h = _hits[k];
                Vector3 p = _posSum[k] / h;
                Vector3 n = _nrmSum[k].normalized;
                Vector3 c = _colSum[k] / h;
                w.Write(p.x); w.Write(p.z); w.Write(p.y - floorY);
                w.Write(n.x); w.Write(n.z); w.Write(n.y);
                w.Write((byte)Mathf.Clamp(c.x, 0, 255));
                w.Write((byte)Mathf.Clamp(c.y, 0, 255));
                w.Write((byte)Mathf.Clamp(c.z, 0, 255));
                w.Write((byte)Mathf.Min(_hits[k], 255));
            }
            w.Flush();
            return _count;
        }

        /// <summary>Copy of the merged points in Unity coordinates, for meshing and export.</summary>
        public MeshInput Snapshot()
        {
            int n = _count;
            var m = new MeshInput
            {
                Count = n,
                X = new float[n], Y = new float[n], Z = new float[n],
                NX = new float[n], NY = new float[n], NZ = new float[n],
                R = new byte[n], G = new byte[n], B = new byte[n], Hits = new byte[n],
            };
            for (int k = 0; k < n; k++)
            {
                float h = _hits[k];
                Vector3 p = _posSum[k] / h, nr = _nrmSum[k].normalized, c = _colSum[k] / h;
                m.X[k] = p.x; m.Y[k] = p.y; m.Z[k] = p.z;
                m.NX[k] = nr.x; m.NY[k] = nr.y; m.NZ[k] = nr.z;
                m.R[k] = (byte)Mathf.Clamp(c.x, 0, 255); m.G[k] = (byte)Mathf.Clamp(c.y, 0, 255); m.B[k] = (byte)Mathf.Clamp(c.z, 0, 255);
                m.Hits[k] = (byte)Mathf.Min(_hits[k], 255);
            }
            return m;
        }

        // ---------- Preview ----------

        private void CreatePreview()
        {
            var go = new GameObject("Scan Preview");
            _preview = go.AddComponent<ParticleSystem>();
            _preview.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var main = _preview.main;
            main.loop = false;
            main.playOnAwake = false;
            main.maxParticles = maxPreview;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.startLifetime = float.MaxValue;
            main.startSpeed = 0;
            var emission = _preview.emission;
            emission.enabled = false;
            var shape = _preview.shape;
            shape.enabled = false;

            var r = go.GetComponent<ParticleSystemRenderer>();
            PreviewRenderer = r;
            // Round dots: the same flat quads as before, with a soft-edged circle texture on them,
            // so drawing costs the same as square dots.
            Shader sh = Shader.Find("Sprites/Default") ?? Shader.Find("Particles/Standard Unlit");
            if (sh != null) r.sharedMaterial = new Material(sh) { mainTexture = DotTexture() };
            r.renderMode = ParticleSystemRenderMode.Billboard;
            r.minParticleSize = 0f;
        }

        private static Texture2D DotTexture()
        {
            const int n = 32;
            var tex = new Texture2D(n, n, TextureFormat.RGBA32, true) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
            var px = new Color32[n * n];
            float r = n / 2f;
            for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                float d = Mathf.Sqrt((x + 0.5f - r) * (x + 0.5f - r) + (y + 0.5f - r) * (y + 0.5f - r));
                byte a = (byte)(Mathf.Clamp01(r - d) * 255); // 1-pixel soft edge
                px[y * n + x] = new Color32(255, 255, 255, a);
            }
            tex.SetPixels32(px);
            tex.Apply(true);
            return tex;
        }

        private ParticleSystem.Particle[] _particles;

        private void UpdatePreview()
        {
            if (_preview == null) return;
            int shown = Mathf.Min(_count, maxPreview);
            int step = _count > maxPreview ? Mathf.CeilToInt((float)_count / maxPreview) : 1;
            if (_particles == null || _particles.Length < shown) _particles = new ParticleSystem.Particle[maxPreview];

            int n = 0;
            for (int k = 0; k < _count && n < shown; k += step)
            {
                float h = _hits[k];
                Vector3 c = _colSum[k] / h;
                _particles[n].position = _posSum[k] / h;
                _particles[n].startSize = _pointSize;
                _particles[n].startColor = new Color32((byte)c.x, (byte)c.y, (byte)c.z, 255);
                _particles[n].remainingLifetime = float.MaxValue;
                _particles[n].startLifetime = float.MaxValue;
                n++;
            }
            _preview.SetParticles(_particles, n);
        }
    }
}
