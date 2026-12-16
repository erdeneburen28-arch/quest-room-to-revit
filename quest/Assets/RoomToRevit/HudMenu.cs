// Quest-style floating menu: a dark rounded panel you point at with the controller laser
// and click with the trigger.
//
// Left controller Menu button (≡) brings the panel in front of you, or hides it.
// The old button shortcuts still work (A, B, X, Y).
using System;
using System.Collections.Generic;
using Meta.XR.MRUtilityKit;
using UnityEngine;

namespace RoomToRevit
{
    public class HudMenu : MonoBehaviour
    {
        // Quest-like colours
        static readonly Color PanelColor = new Color(0.11f, 0.12f, 0.14f, 0.92f);
        static readonly Color ButtonColor = new Color(0.22f, 0.23f, 0.26f, 1f);
        static readonly Color HoverColor = new Color(0.32f, 0.33f, 0.37f, 1f);
        static readonly Color OnColor = new Color(0.09f, 0.47f, 0.95f, 1f);   // blue accent
        static readonly Color TextColor = new Color(0.95f, 0.95f, 0.97f, 1f);
        static readonly Color SubTextColor = new Color(0.68f, 0.70f, 0.74f, 1f);

        const float PanelW = 0.46f, PanelH = 0.40f;

        private RoomScanSender _sender;
        private ScanCapture _scan;
        private LayerView _layers;

        private Transform _panel;
        private TextMesh _status;
        private LineRenderer _laser;
        private Transform _dot;
        private readonly List<HudButton> _buttons = new List<HudButton>();
        private HudButton _hover;

        private HudButton _scanBtn, _modelBtn, _meshBtn, _cloudBtn;
        private static Material _mat;
        private static Texture2D _rounded;

        private void Start()
        {
            _sender = FindFirstObjectByType<RoomScanSender>();
            _scan = FindFirstObjectByType<ScanCapture>();
            _layers = FindFirstObjectByType<LayerView>();
            BuildPanel();
            BuildLaser();
            Invoke(nameof(PlaceInFront), 0.5f); // wait for head tracking
        }

        // ---------- Layout ----------

        private void BuildPanel()
        {
            _panel = new GameObject("Room2Revit Menu").transform;
            var bg = Quad(_panel, "Background", new Vector2(PanelW, PanelH), Vector3.zero, PanelColor, 0.03f);
            bg.GetComponent<Renderer>().sortingOrder = 0;

            Text(_panel, "Room to Revit", new Vector3(-PanelW / 2 + 0.025f, PanelH / 2 - 0.03f, -0.001f), 0.0016f * 1.3f, TextColor, TextAnchor.UpperLeft, FontStyle.Bold);
            _status = Text(_panel, "", new Vector3(-PanelW / 2 + 0.025f, PanelH / 2 - 0.065f, -0.001f), 0.0011f, SubTextColor, TextAnchor.UpperLeft, FontStyle.Normal);

            float y = 0.03f;
            Section("SCAN", y);
            _scanBtn = Button("Start scan", Col(0, 3), y - 0.035f, () => { _scan?.ToggleScanning(); });
            Button("Clear scan", Col(1, 3), y - 0.035f, () => _scan?.Clear());
            Button("Reload room", Col(2, 3), y - 0.035f, () => MRUK.Instance?.LoadSceneFromDevice());

            y -= 0.095f;
            Section("SEND & SAVE", y);
            Button("Send to Revit", Col(0, 3), y - 0.035f, () => _sender?.SendToRevit(), primary: true);
            Button("Save on headset", Col(1, 3), y - 0.035f, () => _sender?.SaveOnHeadset());
            Button("Export files", Col(2, 3), y - 0.035f, () => _layers?.ExportFiles());

            y -= 0.095f;
            Section("LAYERS", y);
            _modelBtn = Button("Revit model", Col(0, 3), y - 0.035f, () => _layers?.Toggle(LayerView.Layer.Model));
            _meshBtn = Button("Mesh", Col(1, 3), y - 0.035f, () => _layers?.Toggle(LayerView.Layer.Mesh));
            _cloudBtn = Button("Point cloud", Col(2, 3), y - 0.035f, () => _layers?.Toggle(LayerView.Layer.PointCloud));

            Text(_panel, "Point and pull the trigger.  ≡ menu button: show / hide", new Vector3(0, -PanelH / 2 + 0.018f, -0.001f), 0.0009f, SubTextColor, TextAnchor.MiddleCenter, FontStyle.Normal);
        }

        private static float Col(int i, int n)
        {
            float w = (PanelW - 0.05f) / n;
            return -PanelW / 2 + 0.025f + w * (i + 0.5f);
        }

        private void Section(string title, float y) =>
            Text(_panel, title, new Vector3(-PanelW / 2 + 0.025f, y, -0.001f), 0.0009f, SubTextColor, TextAnchor.MiddleLeft, FontStyle.Bold);

        private HudButton Button(string label, float x, float y, Action onClick, bool primary = false)
        {
            float w = (PanelW - 0.05f) / 3 - 0.01f, h = 0.05f;
            var go = Quad(_panel, label, new Vector2(w, h), new Vector3(x, y, -0.002f), primary ? OnColor : ButtonColor, 0.012f);
            var col = go.AddComponent<BoxCollider>();
            col.size = new Vector3(1, 1, 0.01f);
            var t = Text(go.transform, label, new Vector3(0, 0, -0.001f), 0.0011f, TextColor, TextAnchor.MiddleCenter, FontStyle.Normal);
            t.transform.localScale = new Vector3(1f / w, 1f / h, 1f); // undo the quad's scale
            t.characterSize = 0.0011f;
            var b = go.AddComponent<HudButton>();
            b.Init(go.GetComponent<Renderer>(), primary ? OnColor : ButtonColor, onClick);
            _buttons.Add(b);
            return b;
        }

        private static GameObject Quad(Transform parent, string name, Vector2 size, Vector3 pos, Color c, float radius)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Quad);
            go.name = name;
            Destroy(go.GetComponent<Collider>());
            go.transform.SetParent(parent, false);
            go.transform.localPosition = pos;
            go.transform.localScale = new Vector3(size.x, size.y, 1);
            var r = go.GetComponent<Renderer>();
            r.material = new Material(Mat()) { mainTexture = Rounded() };
            r.material.color = c;
            return go;
        }

        private static TextMesh Text(Transform parent, string s, Vector3 pos, float size, Color c, TextAnchor anchor, FontStyle style)
        {
            var go = new GameObject("Text");
            go.transform.SetParent(parent, false);
            go.transform.localPosition = pos;
            var t = go.AddComponent<TextMesh>();
            var font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            t.font = font;
            t.fontSize = 64;
            t.characterSize = size;
            t.fontStyle = style;
            t.anchor = anchor;
            t.alignment = anchor == TextAnchor.MiddleCenter ? TextAlignment.Center : TextAlignment.Left;
            t.color = c;
            t.text = s;
            var mr = go.GetComponent<MeshRenderer>();
            mr.sharedMaterial = font.material;
            mr.sortingOrder = 2;
            return t;
        }

        public static Material Mat()
        {
            if (_mat == null) _mat = new Material(Shader.Find("Sprites/Default"));
            return _mat;
        }

        /// <summary>White rounded rectangle texture; the quad's material colour tints it.</summary>
        private static Texture2D Rounded()
        {
            if (_rounded != null) return _rounded;
            const int n = 128; const float r = 24f;
            _rounded = new Texture2D(n, n, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
            var px = new Color32[n * n];
            for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                float dx = Mathf.Max(0, Mathf.Max(r - x, x - (n - 1 - r)));
                float dy = Mathf.Max(0, Mathf.Max(r - y, y - (n - 1 - r)));
                float d = Mathf.Sqrt(dx * dx + dy * dy);
                byte a = (byte)(Mathf.Clamp01(r - d + 0.5f) * 255);
                px[y * n + x] = new Color32(255, 255, 255, a);
            }
            _rounded.SetPixels32(px);
            _rounded.Apply();
            return _rounded;
        }

        private void BuildLaser()
        {
            var go = new GameObject("Room2Revit Laser");
            _laser = go.AddComponent<LineRenderer>();
            _laser.positionCount = 2;
            _laser.widthMultiplier = 0.003f;
            _laser.material = Mat();
            _laser.startColor = new Color(1, 1, 1, 0.9f);
            _laser.endColor = new Color(1, 1, 1, 0.1f);
            _dot = GameObject.CreatePrimitive(PrimitiveType.Sphere).transform;
            Destroy(_dot.GetComponent<Collider>());
            _dot.localScale = Vector3.one * 0.008f;
            _dot.GetComponent<Renderer>().material = Mat();
        }

        // ---------- Placement ----------

        public void PlaceInFront()
        {
            var cam = Camera.main;
            if (cam == null || _panel == null) return;
            Vector3 fwd = cam.transform.forward; fwd.y = 0;
            if (fwd.sqrMagnitude < 1e-4f) fwd = Vector3.forward;
            fwd.Normalize();
            _panel.position = cam.transform.position + fwd * 0.55f + Vector3.down * 0.15f;
            _panel.rotation = Quaternion.LookRotation(_panel.position - cam.transform.position, Vector3.up);
            _panel.gameObject.SetActive(true);
        }

        // ---------- Every frame ----------

        private void Update()
        {
            if (OVRInput.GetDown(OVRInput.Button.Start))
            {
                if (_panel.gameObject.activeSelf && IsInView()) _panel.gameObject.SetActive(false);
                else PlaceInFront();
            }

            RefreshLabels();
            UpdatePointer();
        }

        private bool IsInView()
        {
            var cam = Camera.main;
            if (cam == null) return false;
            Vector3 v = cam.WorldToViewportPoint(_panel.position);
            return v.z > 0 && v.x > 0 && v.x < 1 && v.y > 0 && v.y < 1;
        }

        private void RefreshLabels()
        {
            if (_status != null)
            {
                string s = _sender != null ? _sender.StatusText : "";
                if (_scan != null && _scan.Status != "") s += "\n" + _scan.Status;
                _status.text = Wrap(s, 70);
            }
            if (_scanBtn != null && _scan != null)
            {
                _scanBtn.SetLabel(_scan.IsScanning ? "Pause scan" : (_scan.CellCount > 0 ? "Resume scan" : "Start scan"));
                _scanBtn.SetOn(_scan.IsScanning);
            }
            if (_layers != null)
            {
                _modelBtn?.SetOn(_layers.IsOn(LayerView.Layer.Model));
                _meshBtn?.SetOn(_layers.IsOn(LayerView.Layer.Mesh));
                _cloudBtn?.SetOn(_layers.IsOn(LayerView.Layer.PointCloud));
                if (_meshBtn != null) _meshBtn.SetLabel(_layers.MeshBusy ? "Mesh (building)" : "Mesh");
            }
        }

        private static string Wrap(string s, int width)
        {
            var lines = s.Split('\n');
            var sb = new System.Text.StringBuilder();
            foreach (var line in lines)
            {
                int col = 0;
                foreach (var word in line.Split(' '))
                {
                    if (col > 0 && col + word.Length + 1 > width) { sb.Append('\n'); col = 0; }
                    else if (col > 0) { sb.Append(' '); col++; }
                    sb.Append(word); col += word.Length;
                }
                sb.Append('\n');
            }
            return sb.ToString().TrimEnd();
        }

        private void UpdatePointer()
        {
            bool show = _panel.gameObject.activeSelf;
            var ctrl = OVRInput.Controller.RTouch;
            if (!OVRInput.IsControllerConnected(ctrl)) ctrl = OVRInput.Controller.LTouch;
            var rig = FindFirstObjectByType<OVRCameraRig>();
            if (!show || rig == null || !OVRInput.IsControllerConnected(ctrl))
            {
                _laser.enabled = false; _dot.gameObject.SetActive(false); SetHover(null);
                return;
            }

            Transform ts = rig.trackingSpace;
            Vector3 origin = ts.TransformPoint(OVRInput.GetLocalControllerPosition(ctrl));
            Vector3 dir = ts.rotation * OVRInput.GetLocalControllerRotation(ctrl) * Vector3.forward;

            HudButton hit = null; float dist = 1.5f;
            foreach (var h in Physics.RaycastAll(origin, dir, 3f))
            {
                var b = h.collider.GetComponent<HudButton>();
                if (b != null && h.distance < dist) { dist = h.distance; hit = b; }
            }
            // Also stop the laser on the panel itself.
            if (hit == null && new Plane(-_panel.forward, _panel.position).Raycast(new Ray(origin, dir), out float pd)
                && pd < 3f)
            {
                Vector3 local = _panel.InverseTransformPoint(origin + dir * pd);
                if (Mathf.Abs(local.x) < PanelW / 2 && Mathf.Abs(local.y) < PanelH / 2) dist = pd;
            }

            _laser.enabled = true;
            _laser.SetPosition(0, origin);
            _laser.SetPosition(1, origin + dir * dist);
            _dot.gameObject.SetActive(dist < 1.5f);
            _dot.position = origin + dir * dist;
            SetHover(hit);

            if (hit != null && OVRInput.GetDown(OVRInput.Button.PrimaryIndexTrigger, ctrl))
            {
                OVRInput.SetControllerVibration(0.3f, 0.2f, ctrl);
                Invoke(nameof(StopBuzz), 0.05f);
                hit.Click();
            }
        }

        private void StopBuzz()
        {
            OVRInput.SetControllerVibration(0, 0, OVRInput.Controller.RTouch);
            OVRInput.SetControllerVibration(0, 0, OVRInput.Controller.LTouch);
        }

        private void SetHover(HudButton b)
        {
            if (_hover == b) return;
            _hover?.SetHover(false);
            _hover = b;
            _hover?.SetHover(true);
        }
    }

    /// <summary>One menu button: colour states and a click action.</summary>
    public class HudButton : MonoBehaviour
    {
        static readonly Color Hover = new Color(0.32f, 0.33f, 0.37f, 1f);
        static readonly Color On = new Color(0.09f, 0.47f, 0.95f, 1f);
        static readonly Color OnHover = new Color(0.25f, 0.58f, 1f, 1f);

        private Renderer _r;
        private Color _base;
        private Action _click;
        private bool _hover, _on;
        private TextMesh _label;

        public void Init(Renderer r, Color baseColor, Action click)
        {
            _r = r; _base = baseColor; _click = click;
            _label = GetComponentInChildren<TextMesh>();
            Apply();
        }

        public void Click() { try { _click?.Invoke(); } catch (Exception e) { Debug.LogException(e); } }
        public void SetHover(bool h) { if (_hover != h) { _hover = h; Apply(); } }
        public void SetOn(bool on) { if (_on != on) { _on = on; Apply(); } }
        public void SetLabel(string s) { if (_label != null && _label.text != s) _label.text = s; }

        private void Apply()
        {
            if (_r == null) return;
            _r.material.color = _on ? (_hover ? OnHover : On) : (_hover ? Hover : _base);
        }
    }
}
