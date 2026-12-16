// Point cloud mode "scanner gun": the right controller projects a square onto your walls and
// furniture. Hold the trigger and only what is inside the square is captured, so you choose
// exactly what goes into the point cloud.
//   Square colour: green = the headset can measure there, orange = partly, red = nothing
//   Right stick left / right = smaller / bigger square
//   Right stick forward / back = more / fewer points (density), shown next to the square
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

        [Tooltip("Half the square's opening angle, in degrees.")]
        public float halfAngle = 8f;
        public float minHalfAngle = 2f, maxHalfAngle = 30f;
        public float maxDistance = 4f;

        public bool Enabled { get; private set; } = true;
        /// <summary>On, in point cloud mode, with a controller.</summary>
        public bool Active { get; private set; }
        /// <summary>Trigger held while aiming at the room (not at the menu).</summary>
        public bool IsFiring { get; private set; }
        /// <summary>Where the square's corners land (for choosing which camera pixels to look at).</summary>
        public readonly Vector3[] Corners = new Vector3[4];

        private EnvironmentRaycastManager _raycaster;
        private LineRenderer _square, _cross;
        private TextMesh _label;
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
            go.GetComponent<MeshRenderer>().sharedMaterial = font.material;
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

        private void Update()
        {
            var rig = FindFirstObjectByType<OVRCameraRig>();
            var ctrl = OVRInput.Controller.RTouch;
            if (!OVRInput.IsControllerConnected(ctrl)) ctrl = OVRInput.Controller.LTouch;
            Active = Enabled && RoomModel.Mode == ScanMode.PointCloud && rig != null && OVRInput.IsControllerConnected(ctrl);
            if (!Active) { _square.enabled = _cross.enabled = false; _label.gameObject.SetActive(false); IsFiring = false; return; }
            if (_scan == null) _scan = FindFirstObjectByType<ScanCapture>();
            if (_raycaster == null) _raycaster = FindFirstObjectByType<EnvironmentRaycastManager>();

            Transform ts = rig.trackingSpace;
            _origin = ts.TransformPoint(OVRInput.GetLocalControllerPosition(ctrl));
            _rot = ts.rotation * OVRInput.GetLocalControllerRotation(ctrl);

            bool overUi = HudMenu.PointerOverUi;
            if (!overUi)
            {
                Vector2 stick = OVRInput.Get(OVRInput.Axis2D.PrimaryThumbstick, ctrl);
                if (Mathf.Abs(stick.x) > 0.25f && Mathf.Abs(stick.x) > Mathf.Abs(stick.y))
                    halfAngle = Mathf.Clamp(halfAngle * (1f + stick.x * 1.2f * Time.deltaTime), minHalfAngle, maxHalfAngle);
                // Flick forward / back: one density step per flick, with a little buzz.
                if (_stickWasCentred && Mathf.Abs(stick.y) > 0.7f && Mathf.Abs(stick.y) > Mathf.Abs(stick.x) && _scan != null)
                {
                    int before = _scan.Density;
                    _scan.SetDensity(before + (stick.y > 0 ? 1 : -1));
                    if (_scan.Density != before) { OVRInput.SetControllerVibration(0.2f, 0.15f, ctrl); Invoke(nameof(StopBuzz), 0.04f); }
                    _stickWasCentred = false;
                }
                if (stick.magnitude < 0.3f) _stickWasCentred = true;
            }
            IsFiring = !overUi && OVRInput.Get(OVRInput.Button.PrimaryIndexTrigger, ctrl);

            // Shoot the four corners and the centre onto the room.
            float t = Mathf.Tan(halfAngle * Mathf.Deg2Rad);
            var dirs = new[] { new Vector3(-t, -t, 1), new Vector3(t, -t, 1), new Vector3(t, t, 1), new Vector3(-t, t, 1) };
            int hits = 0;
            for (int i = 0; i < 4; i++)
            {
                Vector3 d = (_rot * dirs[i]).normalized;
                if (Cast(new Ray(_origin, d), out Vector3 p)) { Corners[i] = p; hits++; }
                else Corners[i] = _origin + d * 1.5f;
            }
            Vector3 fwd = _rot * Vector3.forward;
            bool centreHit = Cast(new Ray(_origin, fwd), out Vector3 centre);
            if (!centreHit) centre = _origin + fwd * 1.5f;
            if (centreHit) hits++;

            Color c = hits == 5 ? Good : hits > 0 ? Partly : None;
            if (IsFiring) c = Color.Lerp(c, Color.white, 0.35f);
            float w = IsFiring ? 0.007f : 0.004f;
            _square.enabled = true;
            _square.startColor = _square.endColor = c;
            _square.widthMultiplier = w;
            for (int i = 0; i < 5; i++) _square.SetPosition(i, Corners[i % 4]);
            _cross.enabled = true;
            _cross.startColor = _cross.endColor = c;
            _cross.SetPosition(0, _origin);
            _cross.SetPosition(1, centre);

            // Density, written just above the square, facing you.
            if (_scan != null)
            {
                var cam = Camera.main;
                float top = Mathf.Max(Corners[2].y, Corners[3].y);
                Vector3 at = new Vector3(centre.x, top + 0.03f, centre.z);
                if (cam != null) at = Vector3.Lerp(at, cam.transform.position, 0.05f);
                _label.gameObject.SetActive(true);
                _label.transform.position = at;
                if (cam != null) _label.transform.rotation = Quaternion.LookRotation(at - cam.transform.position, Vector3.up);
                float dist = cam != null ? Vector3.Distance(cam.transform.position, at) : 1f;
                _label.characterSize = 0.0012f * Mathf.Max(1f, dist);
                _label.color = c;
                _label.text = _scan.DensityLabel;
            }
        }

        private void StopBuzz()
        {
            OVRInput.SetControllerVibration(0, 0, OVRInput.Controller.RTouch);
            OVRInput.SetControllerVibration(0, 0, OVRInput.Controller.LTouch);
        }

        private bool Cast(Ray ray, out Vector3 point)
        {
            point = default;
            if (_raycaster == null || !EnvironmentRaycastManager.IsSupported) return false;
            if (!_raycaster.Raycast(ray, out EnvironmentRaycastHit hit, maxDistance)) return false;
            if (hit.status != EnvironmentRaycastHitStatus.Hit) return false;
            point = hit.point;
            return true;
        }
    }
}
