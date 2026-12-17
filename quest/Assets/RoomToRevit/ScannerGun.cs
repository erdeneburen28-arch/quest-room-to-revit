// Point cloud mode "scanner gun": the right controller projects a square onto your walls and
// furniture. Hold the trigger and only what is inside the square is captured, so you choose
// exactly what goes into the point cloud.
//   Square colour: green = the headset can measure there, orange = partly, red = nothing
//   Right stick left / right = smaller / bigger square
//   Right stick forward / back = more / fewer points (density)
// Numbers next to the controller: density, distance to the surface, size of the square.
// With bare hands: pinch thumb + index to capture; change density with the menu button.
// The menu button "Scanner gun" switches it off; then Start scan captures everything in view.
using UnityEngine;
using Meta.XR;

namespace RoomToRevit
{
    public class ScannerGun : MonoBehaviour
    {
        const string EnabledKey = "r2r_scanner_gun";
        static readonly Color Good = new Color(0.25f, 1f, 0.45f, 0.95f);
        static readonly Color Partly = new Color(1f, 0.7f, 0.2f, 0.95f);
        static readonly Color None = new Color(1f, 0.3f, 0.3f, 0.95f);
        static readonly Color EraseColor = new Color(1f, 0.25f, 0.25f, 0.95f); // red: delete gun
        static readonly Color MeshColor = new Color(0.3f, 0.85f, 1f, 0.95f);  // cyan: mesh gun

        [Tooltip("Half the square's opening angle, in degrees.")]
        public float halfAngle = 8f;
        public float minHalfAngle = 2f, maxHalfAngle = 30f;
        public float maxDistance = 4f;

        public bool Enabled { get; private set; } = true;
        /// <summary>Delete gun: the trigger removes points instead of adding them.</summary>
        public bool Erasing { get; private set; }
        public void ToggleErase() { Erasing = !Erasing; XrPointer.Buzz(0.2f); }
        /// <summary>A = spray, B = delete (point cloud mode). Also switches the gun on.</summary>
        public void SetErase(bool erase)
        {
            if (!Enabled) Toggle();
            Erasing = erase;
            XrPointer.Buzz(0.2f);
        }
        /// <summary>Mesh mode: the gun lays mesh on the dots instead of adding dots.</summary>
        public bool MeshGun => RoomModel.Mode == ScanMode.Mesh && !MeshLayer.Live;
        private bool EraseNow => Erasing && RoomModel.Mode == ScanMode.PointCloud;

        /// <summary>How far a point is along the aim (metres).</summary>
        public float DepthAlongAim(Vector3 p) => Vector3.Dot(p - _origin, _rot * Vector3.forward);
        /// <summary>On, in point cloud mode, with a controller.</summary>
        public bool Active { get; private set; }
        /// <summary>Trigger held while aiming at the room (not at the menu).</summary>
        public bool IsFiring { get; private set; }
        /// <summary>Where the square's corners land (for choosing which camera pixels to look at).</summary>
        public readonly Vector3[] Corners = new Vector3[4];

        private EnvironmentRaycastManager _raycaster;
        private LineRenderer _square, _cross;
        private TextMesh _label;
        private Transform _labelBack;
        private ScanCapture _scan;
        private bool _stickWasCentred = true;
        private Vector3 _origin;
        private Quaternion _rot = Quaternion.identity;

        private void Start()
        {
            Enabled = PlayerPrefs.GetInt(EnabledKey, 1) == 1;
            _square = MakeLine("Scanner square", 5, 0.004f);
            _cross = MakeLine("Scanner centre", 2, 0.003f);
            var go = new GameObject("Scanner density");
            _label = go.AddComponent<TextMesh>();
            var font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            _label.font = font;
            _label.fontSize = 64;
            _label.characterSize = 0.0012f;
            _label.anchor = TextAnchor.LowerCenter;
            _label.alignment = TextAlignment.Center;
            var mr = go.GetComponent<MeshRenderer>();
            mr.sharedMaterial = font.material;
            mr.sortingOrder = 2;
            _label.anchor = TextAnchor.MiddleCenter;
            _label.alignment = TextAlignment.Left;
            // Dark rounded card behind the numbers, so they read on any background.
            var back = GameObject.CreatePrimitive(PrimitiveType.Quad);
            Destroy(back.GetComponent<Collider>());
            back.name = "Scanner readout card";
            var br = back.GetComponent<Renderer>();
            br.material = new Material(HudMenu.Mat()) { color = new Color(0.08f, 0.08f, 0.1f, 0.85f) };
            br.sortingOrder = 1;
            _labelBack = back.transform;
            back.SetActive(false);
            go.SetActive(false);
        }

        public void Toggle()
        {
            Enabled = !Enabled;
            PlayerPrefs.SetInt(EnabledKey, Enabled ? 1 : 0);
            PlayerPrefs.Save();
        }

        private static LineRenderer MakeLine(string name, int points, float width)
        {
            var lr = new GameObject(name).AddComponent<LineRenderer>();
            lr.positionCount = points;
            lr.widthMultiplier = width;
            lr.material = HudMenu.Mat();
            lr.enabled = false;
            return lr;
        }

        /// <summary>True if the point is inside the square's beam.</summary>
        public bool Contains(Vector3 p)
        {
            Vector3 l = Quaternion.Inverse(_rot) * (p - _origin);
            if (l.z <= 0.05f) return false;
            float t = Mathf.Tan(halfAngle * Mathf.Deg2Rad);
            return Mathf.Abs(l.x / l.z) <= t && Mathf.Abs(l.y / l.z) <= t;
        }

        // Smoothed state, so the square sits still instead of jittering with depth noise.
        private bool _haveSurface;
        private float _dist = 1.5f;
        private Vector3 _normal = Vector3.back;
        private Vector3 _smoothOrigin;
        private Quaternion _smoothRot = Quaternion.identity;

        public float Distance => _dist;
        /// <summary>Width of the square on the surface, in metres.</summary>
        public float SpraySize => 2f * _dist * Mathf.Tan(halfAngle * Mathf.Deg2Rad);

        private void Update()
        {
            XrPointer.Update();
            Active = XrPointer.Valid && ((Enabled && RoomModel.Mode == ScanMode.PointCloud) || RoomModel.Mode == ScanMode.Mesh);
            if (!Active) { _square.enabled = _cross.enabled = false; _label.gameObject.SetActive(false); _labelBack.gameObject.SetActive(false); IsFiring = false; _haveSurface = false; UpdateSound(); return; }
            if (_scan == null) _scan = FindFirstObjectByType<ScanCapture>();
            if (_raycaster == null) _raycaster = FindFirstObjectByType<EnvironmentRaycastManager>();

            // Light smoothing of the hand/controller pose (hands shake more than controllers).
            float kPose = 1f - Mathf.Exp(-(XrPointer.IsHand ? 12f : 25f) * Time.deltaTime);
            if (_smoothRot == Quaternion.identity && _smoothOrigin == Vector3.zero) { _smoothOrigin = XrPointer.Origin; _smoothRot = XrPointer.Rotation; }
            _smoothOrigin = Vector3.Lerp(_smoothOrigin, XrPointer.Origin, kPose);
            _smoothRot = Quaternion.Slerp(_smoothRot, XrPointer.Rotation, kPose);
            _origin = _smoothOrigin;
            _rot = _smoothRot;

            bool overUi = HudMenu.PointerOverUi;
            if (!overUi)
            {
                Vector2 stick = XrPointer.Stick;
                if (Mathf.Abs(stick.x) > 0.25f && Mathf.Abs(stick.x) > Mathf.Abs(stick.y))
                    halfAngle = Mathf.Clamp(halfAngle * (1f + stick.x * 1.2f * Time.deltaTime), minHalfAngle, maxHalfAngle);
                // Flick forward / back: one density step per flick, with a little buzz.
                if (_stickWasCentred && Mathf.Abs(stick.y) > 0.7f && Mathf.Abs(stick.y) > Mathf.Abs(stick.x) && _scan != null)
                {
                    int before = _scan.Density;
                    _scan.SetDensity(before + (stick.y > 0 ? 1 : -1));
                    if (_scan.Density != before) XrPointer.Buzz(0.15f);
                    _stickWasCentred = false;
                }
                if (stick.magnitude < 0.3f) _stickWasCentred = true;
            }
            IsFiring = !overUi && XrPointer.Trigger;
            UpdateSound();

            // Measure the surface with 5 rays inside the square and take the middle value:
            // one noisy ray can't make the square jump.
            float t = Mathf.Tan(halfAngle * Mathf.Deg2Rad);
            Vector3 fwd = _rot * Vector3.forward;
            var samples = new System.Collections.Generic.List<float>(5);
            Vector3 nSum = Vector3.zero;
            foreach (var o in new[] { Vector2.zero, new Vector2(-0.5f, -0.5f), new Vector2(0.5f, -0.5f), new Vector2(0.5f, 0.5f), new Vector2(-0.5f, 0.5f) })
            {
                Vector3 d = (_rot * new Vector3(o.x * t, o.y * t, 1)).normalized;
                if (!Cast(new Ray(_origin, d), out Vector3 p, out Vector3 n)) continue;
                samples.Add(Vector3.Dot(p - _origin, fwd)); // depth along the aim
                nSum += n;
            }
            int hits = samples.Count;
            if (hits > 0)
            {
                samples.Sort();
                float d = samples[samples.Count / 2];
                Vector3 n = nSum.sqrMagnitude > 1e-6f ? nSum.normalized : -fwd;
                if (Vector3.Dot(n, fwd) > 0) n = -n;
                if (!_haveSurface || Mathf.Abs(d - _dist) > 0.5f) { _dist = d; _normal = n; } // jumped to another object: follow at once
                else
                {
                    float k = 1f - Mathf.Exp(-6f * Time.deltaTime);
                    _dist = Mathf.Lerp(_dist, d, k);
                    _normal = Vector3.Slerp(_normal, n, k).normalized;
                }
                _haveSurface = true;
            }
            else _haveSurface = false;
            float dist = _haveSurface ? _dist : 1.5f;

            // Lay the square on that (smoothed) surface.
            Vector3 centre = _origin + fwd * dist;
            var dirs = new[] { new Vector3(-t, -t, 1), new Vector3(t, -t, 1), new Vector3(t, t, 1), new Vector3(-t, t, 1) };
            for (int i = 0; i < 4; i++)
            {
                Vector3 d = (_rot * dirs[i]).normalized;
                float along = dist / Mathf.Max(Vector3.Dot(d, fwd), 0.1f);
                if (_haveSurface)
                {
                    float denom = Vector3.Dot(d, _normal);
                    if (denom < -0.2f) along = Mathf.Min(Vector3.Dot(centre - _origin, _normal) / denom, along * 3f);
                }
                Corners[i] = _origin + d * along;
            }

            Color c = EraseNow ? EraseColor : MeshGun ? MeshColor : hits == 5 ? Good : hits > 0 ? Partly : None;
            if (IsFiring) c = Color.Lerp(c, Color.white, 0.35f);
            _square.enabled = true;
            _square.startColor = _square.endColor = c;
            _square.widthMultiplier = IsFiring ? 0.007f : 0.004f;
            for (int i = 0; i < 5; i++) _square.SetPosition(i, Corners[i % 4]);
            _cross.enabled = true;
            _cross.startColor = _cross.endColor = c;
            _cross.SetPosition(0, _origin);
            _cross.SetPosition(1, centre);

            // Numbers on the controller (or hand), facing you.
            var cam = Camera.main;
            Vector3 at = XrPointer.Origin + Vector3.up * (XrPointer.IsHand ? 0.07f : 0.05f);
            _label.gameObject.SetActive(true);
            _label.transform.position = at;
            if (cam != null) _label.transform.rotation = Quaternion.LookRotation(at - cam.transform.position, Vector3.up);
            _label.characterSize = 0.0009f;
            _label.color = Color.white;
            float spray = SpraySize * 100f;
            _label.text = (EraseNow ? "DELETE GUN\n" : MeshGun ? "MESH GUN\n" : RoomModel.Mode == ScanMode.Mesh ? "DOTS + MESH\n" : "") + (_scan != null ? $"Density   {_scan.DensityLabel}\n" : "")
                        + (_haveSurface ? $"Distance  {_dist:0.00} m\n" : "Distance  --\n")
                        + $"Spray  {spray:0} x {spray:0} cm";

            // Fit the card to the text, a little behind it.
            var tb = _label.GetComponent<MeshRenderer>().bounds;
            Vector3 r = _label.transform.right, u = _label.transform.up;
            float w = 0, h = 0;
            for (int i = 0; i < 8; i++)
            {
                Vector3 corner = tb.center + Vector3.Scale(tb.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
                w = Mathf.Max(w, Mathf.Abs(Vector3.Dot(corner - tb.center, r)));
                h = Mathf.Max(h, Mathf.Abs(Vector3.Dot(corner - tb.center, u)));
            }
            _labelBack.gameObject.SetActive(true);
            _labelBack.rotation = _label.transform.rotation;
            _labelBack.position = tb.center + _label.transform.forward * 0.002f;
            _labelBack.localScale = new Vector3(w * 2 + 0.012f, h * 2 + 0.008f, 1);
        }

        // ---------- Spray sound ----------

        private AudioSource _audio;
        private static AudioClip _spray;

        private void UpdateSound()
        {
            if (_audio == null)
            {
                var go = new GameObject("Scanner sound");
                _audio = go.AddComponent<AudioSource>();
                _audio.clip = SprayClip();
                _audio.loop = true;
                _audio.playOnAwake = false;
                _audio.spatialBlend = 1f;      // comes from the controller
                _audio.minDistance = 0.3f;
                _audio.volume = 0.35f;
            }
            _audio.transform.position = XrPointer.Origin;
            bool on = Active && IsFiring;
            if (on)
            {
                _audio.pitch = EraseNow ? 0.6f : MeshGun ? 0.8f : 1f; // deeper hiss for delete
                if (!_audio.isPlaying) _audio.Play();
            }
            else if (_audio.isPlaying) _audio.Stop();
        }

        /// <summary>A spray-can hiss, made from filtered noise (no sound file needed).</summary>
        private static AudioClip SprayClip()
        {
            if (_spray != null) return _spray;
            const int rate = 44100, len = rate; // 1 s loop
            var data = new float[len];
            var rnd = new System.Random(7);
            float lp = 0, prev = 0;
            for (int i = 0; i < len; i++)
            {
                float white = (float)(rnd.NextDouble() * 2 - 1);
                lp += 0.35f * (white - lp);        // soften the top
                float hp = lp - prev; prev = lp;   // remove the rumble: hiss
                float wobble = 0.85f + 0.15f * Mathf.Sin(2 * Mathf.PI * 7f * i / rate);
                data[i] = hp * 1.6f * wobble;
            }
            // Fade the loop seam.
            for (int i = 0; i < 400; i++) { float t = i / 400f; data[i] *= t; data[len - 1 - i] *= t; }
            _spray = AudioClip.Create("spray", len, 1, rate, false);
            _spray.SetData(data, 0);
            return _spray;
        }

        private void StopBuzz()
        {
            OVRInput.SetControllerVibration(0, 0, OVRInput.Controller.RTouch);
            OVRInput.SetControllerVibration(0, 0, OVRInput.Controller.LTouch);
        }

        private bool Cast(Ray ray, out Vector3 point, out Vector3 normal)
        {
            point = default; normal = -ray.direction;
            if (_raycaster == null || !EnvironmentRaycastManager.IsSupported) return false;
            if (!_raycaster.Raycast(ray, out EnvironmentRaycastHit hit, maxDistance)) return false;
            if (hit.status != EnvironmentRaycastHitStatus.Hit) return false;
            point = hit.point;
            if (hit.normalConfidence > 0.1f) normal = hit.normal;
            return true;
        }
    }
}
