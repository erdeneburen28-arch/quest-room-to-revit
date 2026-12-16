// Walk-around scan: builds a coloured 3D point cloud of the room while you look around.
//
// How it works: for a grid of pixels in the passthrough colour camera, we shoot a ray
// through that pixel and ask Meta's depth system where it hits the real world
// (EnvironmentRaycastManager). The hit point gets the colour of that pixel.
// Points are merged into 1.5 cm cells, so looking at the same spot twice doesn't
// double the data; it averages it.
//
// Controls: left controller X = start / pause scanning. Left thumbstick click = clear scan.
// The floating menu (HudMenu) has the same actions.
using System;
using System.Collections.Generic;
using System.IO;
using Meta.XR;
using Unity.Collections;
using UnityEngine;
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
        public int maxCells = 1_500_000;
        [Tooltip("How many points the headset preview shows at most.")]
        public int maxPreview = 150_000;

        public bool IsScanning { get; private set; }
        public Renderer PreviewRenderer { get; private set; }

        public void ToggleScanning()
        {
            IsScanning = !IsScanning;
            if (IsScanning) RequestCameraPermission();
            else Status = $"Paused: {_count:N0} points. X or menu = resume.";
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
        private readonly Dictionary<long, int> _index = new Dictionary<long, int>();
        private Vector3[] _posSum = new Vector3[65536];
        private Vector3[] _nrmSum = new Vector3[65536];
        private Vector3[] _colSum = new Vector3[65536];
        private int[] _hits = new int[65536];
        private int _count;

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
            if (OVRInput.GetDown(OVRInput.Button.Three)) // X
                ToggleScanning();
            if (OVRInput.GetDown(OVRInput.Button.PrimaryThumbstick)) // left stick click
                Clear();

            if (IsScanning) Capture();

            if (_previewDirty && Time.time >= _nextPreview)
            {
                UpdatePreview();
                _nextPreview = Time.time + 0.5f;
                _previewDirty = false;
            }
        }

        private void Capture()
        {
            if (!HasCameraPermission()) { Status = "Scanning needs camera permission. Allow it, then press X."; return; }
            if (_raycaster == null || !EnvironmentRaycastManager.IsSupported) { Status = "Depth not available on this headset."; return; }
            if (_camera == null || !_camera.IsPlaying) { Status = "Starting the camera..."; return; }
            if (!_camera.IsUpdatedThisFrame) return;
            if (_count >= maxCells) { Status = "Scan is full. Send it (A) or clear it (left stick click)."; return; }

            NativeArray<Color32> colors = _camera.GetColors();
            Vector2Int res = _camera.CurrentResolution;
            if (!colors.IsCreated || colors.Length < res.x * res.y) return;
            Pose pose = _camera.GetCameraPose();

            int added = 0;
            for (int j = 0; j < raysDown; j++)
            {
                for (int i = 0; i < raysAcross; i++)
                {
                    // Jitter inside each grid cell so repeated frames fill the gaps.
                    float u = (i + (float)_rand.NextDouble()) / raysAcross;
                    float v = (j + (float)_rand.NextDouble()) / raysDown;
                    Ray ray = _camera.ViewportPointToRay(new Vector2(u, v), pose);
                    if (!_raycaster.Raycast(ray, out EnvironmentRaycastHit hit, maxDistance)) continue;
                    if (hit.status != EnvironmentRaycastHitStatus.Hit) continue;

                    int px = Mathf.Clamp((int)(u * res.x), 0, res.x - 1);
                    int py = Mathf.Clamp((int)(v * res.y), 0, res.y - 1);
                    Color32 c = colors[py * res.x + px];
                    Vector3 n = hit.normalConfidence > 0.1f ? hit.normal : -ray.direction;
                    Add(hit.point, n, c);
                    added++;
                }
            }
            if (added > 0) _previewDirty = true;
            Status = $"Scanning: {_count:N0} points. Look slowly at every surface. X = pause";
        }

        private void Add(Vector3 p, Vector3 n, Color32 c)
        {
            long key = Key(p);
            if (!_index.TryGetValue(key, out int k))
            {
                if (_count >= maxCells) return;
                if (_count == _posSum.Length) Grow();
                k = _count++;
                _index[key] = k;
            }
            _posSum[k] += p;
            _nrmSum[k] += n;
            _colSum[k] += new Vector3(c.r, c.g, c.b);
            _hits[k]++;
        }

        private long Key(Vector3 p)
        {
            long x = (long)Mathf.FloorToInt(p.x / cellSize) + (1 << 20);
            long y = (long)Mathf.FloorToInt(p.y / cellSize) + (1 << 20);
            long z = (long)Mathf.FloorToInt(p.z / cellSize) + (1 << 20);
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

        public void Clear()
        {
            _index.Clear();
            _count = 0;
            Array.Clear(_posSum, 0, _posSum.Length);
            Array.Clear(_nrmSum, 0, _nrmSum.Length);
            Array.Clear(_colSum, 0, _colSum.Length);
            Array.Clear(_hits, 0, _hits.Length);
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
            Shader sh = Shader.Find("Universal Render Pipeline/Particles/Unlit")
                        ?? Shader.Find("Particles/Standard Unlit")
                        ?? Shader.Find("Sprites/Default");
            if (sh != null) r.sharedMaterial = new Material(sh);
            r.renderMode = ParticleSystemRenderMode.Billboard;
            r.minParticleSize = 0f;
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
                _particles[n].startSize = cellSize;
                _particles[n].startColor = new Color32((byte)c.x, (byte)c.y, (byte)c.z, 255);
                _particles[n].remainingLifetime = float.MaxValue;
                _particles[n].startLifetime = float.MaxValue;
                n++;
            }
            _preview.SetParticles(_particles, n);
        }
    }
}
