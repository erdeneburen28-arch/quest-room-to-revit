// Quest-style floating menu: a dark rounded panel you point at with the controller laser
// and click with the trigger.
//
// The menu stays where you put it in the room. To move it: point anywhere on it and hold the
// grip (or hold the trigger on an empty part / the top bar), then move the controller. While
// holding: stick up/down = push away / pull closer, stick left/right = smaller / bigger.
// To resize: drag the corner handle (bottom right) with the trigger.
// Left controller Menu button (≡) brings it in front of you, or hides it.
// The "Fixed in room" / "Follows me" button (top right) switches how it stays:
//   Fixed in room - it stays where you put it.
//   Follows me    - it keeps the same height and distance from you as you walk, but does not
//                   turn with your head: turn around and it stays on its side.
//
// Two modes (tabs at the top):
//   Revit model - walls, doors, windows, furniture; edit them with the controller (ModelEditor)
//   Point cloud - walk-around scan of coloured dots + camera photos (for the mesh texture)
// The old button shortcuts still work (A, B, X, Y).
using System;
using System.Collections.Generic;
using UnityEngine;

namespace RoomToRevit
{
    public class HudMenu : MonoBehaviour
    {
        // Quest-like colours
        static readonly Color PanelColor = new Color(0.11f, 0.12f, 0.14f, 0.92f);
        static readonly Color ButtonColor = new Color(0.22f, 0.23f, 0.26f, 1f);
        static readonly Color OnColor = new Color(0.09f, 0.47f, 0.95f, 1f);   // blue accent
        static readonly Color TextColor = new Color(0.95f, 0.95f, 0.97f, 1f);
        static readonly Color SubTextColor = new Color(0.68f, 0.70f, 0.74f, 1f);
        static readonly Color HandleColor = new Color(0.55f, 0.57f, 0.62f, 0.9f);

        const float PanelW = 0.46f, PanelH = 0.60f;
        const string ScaleKey = "r2r_menu_scale";
        const string FollowKey = "r2r_menu_follow";
        const float MinScale = 0.5f, MaxScale = 2.5f;

        private RoomScanSender _sender;
        private ScanCapture _scan;
        private LayerView _layers;
        private ModelEditor _editor;

        private Transform _panel;
        private TextMesh _status, _editInfo, _editHint;
        private LineRenderer _laser;
        private Transform _dot;
        private readonly List<HudButton> _buttons = new List<HudButton>();
        private HudButton _hover;

        private HudButton _scanBtn, _modelBtn, _meshBtn, _cloudBtn, _modelTab, _cloudTab, _handle, _corner;
        private HudButton _typeBtn, _turnBtn, _keepBtn;
        private GameObject _modelGroup, _cloudGroup, _editGroup;

        // Moving and resizing
        private float _scale = 1f;
        private bool _dragging, _resizing, _dragWithGrip;
        private float _dragDist;
        private Vector3 _dragGrabLocal;   // grabbed point, in the panel's own coordinates
        private float _resizeStartScale, _resizeStartDist;
        private bool _follow;
        private Vector3 _followOffset;   // from your head to the menu, in room directions
        private HudButton _pinBtn;

        /// <summary>The laser is on the menu (or moving it): the trigger belongs to the menu.</summary>
        public static bool PointerOverUi { get; private set; }

        private MeasureTool _measure;
        private HudButton _measureTab, _measureStateBtn, _measureEditBtn, _unitsBtn, _measureLayerBtn;
        private GameObject _measureGroup, _measureEdit;
        private TextMesh _measureInfo;
        private ScannerGun _gun;
        private RoomModel _model2 => _roomModel != null ? _roomModel : (_roomModel = FindFirstObjectByType<RoomModel>());
        private RoomModel _roomModel;
        private ObjectDetector _ai;
        private HudButton _aiBtn;
        private HudButton _gunBtn, _densityBtn;
        private HudSlider _sizeSlider, _activeSlider;
        private GameObject _pointsGroup;
        private static Material _mat;
        private static Texture2D _rounded;

        private void Awake()
        {
            // The model and its editor live next to the menu.
            if (FindFirstObjectByType<RoomModel>() == null) gameObject.AddComponent<RoomModel>();
            if (FindFirstObjectByType<ModelEditor>() == null) gameObject.AddComponent<ModelEditor>();
            if (FindFirstObjectByType<ScannerGun>() == null) gameObject.AddComponent<ScannerGun>();
            if (FindFirstObjectByType<ObjectDetector>() == null) gameObject.AddComponent<ObjectDetector>();
            if (FindFirstObjectByType<MeasureTool>() == null) gameObject.AddComponent<MeasureTool>();
        }

        private void Start()
        {
            _sender = FindFirstObjectByType<RoomScanSender>();
            _scan = FindFirstObjectByType<ScanCapture>();
            _layers = FindFirstObjectByType<LayerView>();
            _editor = FindFirstObjectByType<ModelEditor>();
            _gun = FindFirstObjectByType<ScannerGun>();
            _ai = FindFirstObjectByType<ObjectDetector>();
            _measure = FindFirstObjectByType<MeasureTool>();
            _scale = Mathf.Clamp(PlayerPrefs.GetFloat(ScaleKey, 1f), MinScale, MaxScale);
            _follow = PlayerPrefs.GetInt(FollowKey, 0) == 1;
            BuildPanel();
            _panel.localScale = Vector3.one * _scale;
            BuildLaser();
            SetMode(RoomModel.Mode, true);
            Invoke(nameof(PlaceInFront), 0.5f); // wait for head tracking
        }

        // ---------- Layout ----------

        private void BuildPanel()
        {
            _panel = new GameObject("Room2Revit Menu").transform;
            Quad(_panel, "Background", new Vector2(PanelW, PanelH), Vector3.zero, PanelColor, 0.03f);

            // Drag bar on top (Quest style)
            _handle = Button(_panel, "", 0f, PanelH / 2 - 0.016f, 0.12f, 0.014f, null);
            _handle.Init(_handle.GetComponent<Renderer>(), HandleColor, null);

            float top = PanelH / 2 - 0.04f;
            Text(_panel, "Room to Revit", new Vector3(-PanelW / 2 + 0.025f, top, -0.001f), 0.0016f * 1.3f, TextColor, TextAnchor.UpperLeft, FontStyle.Bold);
            _pinBtn = Button(_panel, "Fixed in room", PanelW / 2 - 0.025f - 0.055f, top - 0.012f, 0.11f, 0.03f, ToggleFollow);
            _aiBtn = Button(_panel, "AI finder", PanelW / 2 - 0.025f - 0.11f - 0.01f - 0.04f, top - 0.012f, 0.08f, 0.03f, () => _ai?.Toggle());
            _status = Text(_panel, "", new Vector3(-PanelW / 2 + 0.025f, top - 0.035f, -0.001f), 0.0011f, SubTextColor, TextAnchor.UpperLeft, FontStyle.Normal);

            // Mode tabs
            float y = 0.155f;
            _modelTab = Button(_panel, "Revit model", Col(0, 3), y, ColW(3), 0.045f, () => SetMode(ScanMode.Model, false));
            _cloudTab = Button(_panel, "Point cloud", Col(1, 3), y, ColW(3), 0.045f, () => SetMode(ScanMode.PointCloud, false));
            _measureTab = Button(_panel, "Measure", Col(2, 3), y, ColW(3), 0.045f, () => SetMode(ScanMode.Measure, false));

            // Mode-specific scan buttons
            y = 0.085f;
            _modelGroup = Group("Model buttons");
            Section(_modelGroup.transform, "ROOM", y);
            Button(_modelGroup.transform, "Scan room", Col(0, 3), y - 0.035f, ColW(3), 0.05f, () => _sender?.ScanRoom());
            Button(_modelGroup.transform, "Reload room", Col(1, 3), y - 0.035f, ColW(3), 0.05f, () => _sender?.ReloadRoom());
            Button(_modelGroup.transform, "Undo all edits", Col(2, 3), y - 0.035f, ColW(3), 0.05f, () => { _ai?.Forget(); FindFirstObjectByType<RoomModel>()?.ResetFromRoom(); });

            _cloudGroup = Group("Point cloud buttons");
            Section(_cloudGroup.transform, "SCAN", y);
            _gunBtn = Button(_cloudGroup.transform, "Scanner gun", Col(0, 3), y - 0.035f, ColW(3), 0.05f, () => { _gun?.Toggle(); _scan?.Pause(); });
            _scanBtn = Button(_cloudGroup.transform, "Start scan", Col(1, 3), y - 0.035f, ColW(3), 0.05f, () => { if (_gun != null && _gun.Enabled) _gun.ToggleErase(); else _scan?.ToggleScanning(); });
            Button(_cloudGroup.transform, "Clear scan", Col(2, 3), y - 0.035f, ColW(3), 0.05f, () => _scan?.Clear());

            _measureGroup = Group("Measure buttons");
            Section(_measureGroup.transform, "MEASURE", y);
            _measureStateBtn = Button(_measureGroup.transform, "Measuring", Col(0, 3), y - 0.035f, ColW(3), 0.05f, () => _measure?.SetState(MeasureTool.State.Measure));
            _measureEditBtn = Button(_measureGroup.transform, "Editing", Col(1, 3), y - 0.035f, ColW(3), 0.05f, () => _measure?.SetState(MeasureTool.State.Edit));
            _unitsBtn = Button(_measureGroup.transform, "Units: cm", Col(2, 3), y - 0.035f, ColW(3), 0.05f, () => _measure?.CycleUnits());

            y -= 0.095f;
            Section(_panel, "SEND & SAVE", y);
            Button(_panel, "Send to Revit", Col(0, 3), y - 0.035f, ColW(3), 0.05f, () => _sender?.SendToRevit(), primary: true);
            Button(_panel, "Save on headset", Col(1, 3), y - 0.035f, ColW(3), 0.05f, () => _sender?.SaveOnHeadset());
            Button(_panel, "Export files", Col(2, 3), y - 0.035f, ColW(3), 0.05f, () => _layers?.ExportFiles());

            y -= 0.095f;
            Section(_panel, "LAYERS", y);
            _modelBtn = Button(_panel, "Revit model", Col(0, 4), y - 0.035f, ColW(4), 0.05f, () => _layers?.Toggle(LayerView.Layer.Model));
            _meshBtn = Button(_panel, "Mesh", Col(1, 4), y - 0.035f, ColW(4), 0.05f, () => _layers?.Toggle(LayerView.Layer.Mesh));
            _cloudBtn = Button(_panel, "Point cloud", Col(2, 4), y - 0.035f, ColW(4), 0.05f, () => _layers?.Toggle(LayerView.Layer.PointCloud));
            _measureLayerBtn = Button(_panel, "Measure", Col(3, 4), y - 0.035f, ColW(4), 0.05f, () => _measure?.SetVisible(!_measure.Visible));

            // Point cloud options (same spot as EDIT, which only shows in Revit model mode)
            y -= 0.095f;
            _pointsGroup = Group("Point options");
            Section(_pointsGroup.transform, "POINTS", y);
            _densityBtn = Button(_pointsGroup.transform, "Density 1.5 cm", Col(0, 3), y - 0.035f, ColW(3), 0.05f, () => _scan?.CycleDensity());
            _sizeSlider = Slider(_pointsGroup.transform, (Col(1, 3) + Col(2, 3)) / 2, y - 0.035f, ColW(3) * 2 + 0.01f,
                0.003f, 0.04f, _scan != null ? _scan.PointSize : 0.015f, v => { if (_scan != null) _scan.PointSize = v; },
                v => $"Dot size: {v * 1000:0} mm");

            // Measurement editing
            _measureEdit = Group("Measure edit");
            Section(_measureEdit.transform, "MEASUREMENTS", y);
            _measureInfo = Text(_measureEdit.transform, "", new Vector3(-PanelW / 2 + 0.025f, y - 0.075f, -0.001f), 0.0009f, SubTextColor, TextAnchor.MiddleLeft, FontStyle.Normal);
            Button(_measureEdit.transform, "Delete", Col(0, 3), y - 0.035f, ColW(3), 0.05f, () => _measure?.DeleteSelected());
            Button(_measureEdit.transform, "Clear all", Col(1, 3), y - 0.035f, ColW(3), 0.05f, () => _measure?.ClearAll());

            // Editing (Revit model mode)
            _editGroup = Group("Edit buttons");
            Section(_editGroup.transform, "EDIT", y);
            _editInfo = Text(_editGroup.transform, "", new Vector3(-PanelW / 2 + 0.07f, y, -0.001f), 0.0010f, TextColor, TextAnchor.MiddleLeft, FontStyle.Normal);
            float bw = ColW(5), bh = 0.042f, by = y - 0.032f;
            _typeBtn = Button(_editGroup.transform, "Change type", Col(0, 5), by, bw, bh, () => _editor?.ChangeType());
            Button(_editGroup.transform, "Lower", Col(1, 5), by, bw, bh, () => _editor?.AdjustHeight(-0.05f));
            Button(_editGroup.transform, "Taller", Col(2, 5), by, bw, bh, () => _editor?.AdjustHeight(0.05f));
            _turnBtn = Button(_editGroup.transform, "Turn 90°", Col(3, 5), by, bw, bh, () => _editor?.Turn90());
            // Same spot as Turn 90°: AI finds are only suggestions until you keep them.
            _keepBtn = Button(_editGroup.transform, "Keep", Col(3, 5), by, bw, bh, () =>
            {
                if (_editor == null) return;
                if (_editor.Selected != null) _editor.KeepSelected();
                else FindFirstObjectByType<RoomModel>()?.KeepAll();
            }, primary: true);
            Button(_editGroup.transform, "Delete", Col(4, 5), by, bw, bh, () => _editor?.DeleteSelected());
            _editHint = Text(_editGroup.transform, "", new Vector3(-PanelW / 2 + 0.025f, by - 0.04f, -0.001f), 0.0009f, SubTextColor, TextAnchor.MiddleLeft, FontStyle.Normal);

            Text(_panel, "Grip (or middle-finger pinch) anywhere: move.  Corner: resize.  ≡: bring here / hide", new Vector3(0, -PanelH / 2 + 0.016f, -0.001f), 0.0009f, SubTextColor, TextAnchor.MiddleCenter, FontStyle.Normal);

            // Resize handle, bottom right corner
            _corner = Button(_panel, "", PanelW / 2 - 0.018f, -PanelH / 2 + 0.018f, 0.022f, 0.022f, null);
            _corner.Init(_corner.GetComponent<Renderer>(), HandleColor, null);
        }

        /// <summary>A Quest-style slider: point at it, hold the trigger and slide.</summary>
        private HudSlider Slider(Transform parent, float x, float y, float w, float min, float max, float value,
            Action<float> onChange, Func<float, string> label)
        {
            var track = Quad(parent, "Slider", new Vector2(w, 0.012f), new Vector3(x, y - 0.008f, -0.002f), ButtonColor, 0.006f);
            var col = track.AddComponent<BoxCollider>();
            col.size = new Vector3(1, 5f, 0.01f); // easier to hit than the thin track
            var fill = Quad(track.transform, "Fill", new Vector2(1, 1), Vector3.zero, OnColor, 0.006f);
            fill.transform.localPosition = new Vector3(0, 0, -0.001f);
            var knob = Quad(track.transform, "Knob", new Vector2(0.03f / w, 2.2f), new Vector3(0, 0, -0.002f), TextColor, 0.015f);
            var text = Text(parent, "", new Vector3(x, y + 0.012f, -0.001f), 0.0010f, TextColor, TextAnchor.MiddleCenter, FontStyle.Normal);
            var s = track.AddComponent<HudSlider>();
            s.Init(fill.transform, knob.transform, text, min, max, value, onChange, label);
            return s;
        }

        private GameObject Group(string name)
        {
            var g = new GameObject(name);
            g.transform.SetParent(_panel, false);
            return g;
        }

        private static float ColW(int n) => (PanelW - 0.05f) / n - 0.01f;

        private static float Col(int i, int n)
        {
            float w = (PanelW - 0.05f) / n;
            return -PanelW / 2 + 0.025f + w * (i + 0.5f);
        }

        private void Section(Transform parent, string title, float y) =>
            Text(parent, title, new Vector3(-PanelW / 2 + 0.025f, y, -0.001f), 0.0009f, SubTextColor, TextAnchor.MiddleLeft, FontStyle.Bold);

        private HudButton Button(Transform parent, string label, float x, float y, float w, float h, Action onClick, bool primary = false)
        {
            var go = Quad(parent, label == "" ? "Handle" : label, new Vector2(w, h), new Vector3(x, y, -0.002f), primary ? OnColor : ButtonColor, 0.012f);
            var col = go.AddComponent<BoxCollider>();
            col.size = new Vector3(1, 1, 0.01f);
            if (label != "")
            {
                var t = Text(go.transform, label, new Vector3(0, 0, -0.001f), 0.0011f, TextColor, TextAnchor.MiddleCenter, FontStyle.Normal);
                t.transform.localScale = new Vector3(1f / w, 1f / h, 1f); // undo the quad's scale
                t.characterSize = w < 0.08f ? 0.0009f : 0.0011f;
            }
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

        // ---------- Modes ----------

        private void SetMode(ScanMode m, bool initial)
        {
            RoomModel.SetMode(m);
            bool model = m == ScanMode.Model, cloud = m == ScanMode.PointCloud, meas = m == ScanMode.Measure;
            _modelGroup.SetActive(model);
            _cloudGroup.SetActive(cloud);
            _measureGroup.SetActive(meas);
            _editGroup.SetActive(model);
            _pointsGroup.SetActive(cloud);
            _measureEdit.SetActive(meas);
            _modelTab.SetOn(model);
            _cloudTab.SetOn(cloud);
            _measureTab.SetOn(meas);
            if (!meas) _measure?.Leave();
            if (meas)
            {
                _scan?.Pause();
                _editor?.Deselect();
            }
            else if (model)
            {
                _scan?.Pause();
                if (_layers != null && !_layers.IsOn(LayerView.Layer.Model)) _layers.SetModel(true);
            }
            else
            {
                _editor?.Deselect();
                if (!initial && _layers != null && !_layers.IsOn(LayerView.Layer.PointCloud)) _layers.Toggle(LayerView.Layer.PointCloud);
            }
        }

        // ---------- Placing ----------

        /// <summary>Puts the menu in front of you, upright, and leaves it there.</summary>
        public void PlaceInFront()
        {
            var cam = Camera.main;
            if (cam == null || _panel == null) return;
            Vector3 fwd = cam.transform.forward; fwd.y = 0;
            if (fwd.sqrMagnitude < 1e-4f) fwd = Vector3.forward;
            fwd.Normalize();
            _panel.position = cam.transform.position + fwd * 0.6f + Vector3.down * 0.12f;
            FaceHead(cam.transform.position);
            _panel.gameObject.SetActive(true);
            RememberFollowOffset();
        }

        private void ToggleFollow()
        {
            _follow = !_follow;
            PlayerPrefs.SetInt(FollowKey, _follow ? 1 : 0);
            PlayerPrefs.Save();
            RememberFollowOffset();
        }

        private void RememberFollowOffset()
        {
            var cam = Camera.main;
            if (cam != null && _panel != null) _followOffset = _panel.position - cam.transform.position;
        }

        private void LateUpdate()
        {
            if (!_follow || _dragging || _resizing || _panel == null || !_panel.gameObject.activeSelf) return;
            var cam = Camera.main;
            if (cam == null) return;
            // Same height and distance from you, same room direction: it does not swing round with your head.
            Vector3 target = cam.transform.position + _followOffset;
            _panel.position = Vector3.Lerp(_panel.position, target, 1f - Mathf.Exp(-8f * Time.deltaTime));
            FaceHead(cam.transform.position);
        }

        /// <summary>Turns the menu to face you, staying upright.</summary>
        private void FaceHead(Vector3 headPos)
        {
            Vector3 away = _panel.position - headPos;
            away.y = 0;
            if (away.sqrMagnitude > 1e-4f) _panel.rotation = Quaternion.LookRotation(away, Vector3.up);
        }

        // ---------- Every frame ----------

        private void Update()
        {
            if (OVRInput.GetDown(OVRInput.Button.Start))
            {
                // Hidden or out of sight: bring it here. In view: hide it.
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
                if (RoomModel.Mode == ScanMode.PointCloud && _scan != null && _scan.Status != "") s += "\n" + _scan.Status;
                if (_ai != null && _ai.Status != "") s += "\n" + _ai.Status;
                _status.text = Wrap(s, 70);
            }
            _aiBtn?.SetOn(_ai != null && _ai.Enabled);
            if (_measure != null)
            {
                _measureStateBtn?.SetOn(_measure.Mode == MeasureTool.State.Measure);
                _measureEditBtn?.SetOn(_measure.Mode == MeasureTool.State.Edit);
                _unitsBtn?.SetLabel("Units: " + _measure.UnitLabel);
                _measureLayerBtn?.SetOn(_measure.Visible);
                if (_measureInfo != null) _measureInfo.text = $"{_measure.Count} measurement(s).  " + _measure.Describe();
            }
            if (_pinBtn != null)
            {
                _pinBtn.SetLabel(_follow ? "Follows me" : "Fixed in room");
                _pinBtn.SetOn(_follow);
            }
            if (_densityBtn != null && _scan != null) _densityBtn.SetLabel("Density " + _scan.DensityLabel);
            bool gunOn = _gun != null && _gun.Enabled;
            _gunBtn?.SetOn(gunOn);
            if (_scanBtn != null && _scan != null)
            {
                // With the scanner gun on, this button switches the gun between spraying and deleting points.
                _scanBtn.SetLabel(gunOn ? (_gun.Erasing ? "Gun: Delete" : "Gun: Spray") : _scan.IsScanning ? "Pause scan" : (_scan.CellCount > 0 ? "Resume scan" : "Start scan"));
                _scanBtn.SetOn(gunOn ? _gun.Erasing : _scan.IsScanning);
            }
            if (_layers != null)
            {
                _modelBtn?.SetOn(_layers.IsOn(LayerView.Layer.Model));
                _meshBtn?.SetOn(_layers.IsOn(LayerView.Layer.Mesh));
                _cloudBtn?.SetOn(_layers.IsOn(LayerView.Layer.PointCloud));
                if (_meshBtn != null) _meshBtn.SetLabel(_layers.MeshBusy ? "Mesh (building)" : "Mesh");
            }
            if (_editInfo != null && _editor != null)
            {
                bool sel = _editor.Selected != null;
                bool guess = sel && _editor.SelectedIsSuggestion;
                int waiting = _model2 != null ? _model2.SuggestionCount : 0;
                _editInfo.text = sel ? _editor.Describe()
                    : waiting > 0 ? $"{waiting} AI guess(es) in grey. Select one: Keep sends it to Revit, Delete drops it."
                    : "Point at a wall, door, window or furniture and pull the trigger.";
                _editHint.text = sel
                    ? "Hold grip: move (twist wrist to turn).  Stick: resize.  Trigger on empty space: done."
                    : "Furniture shows as purple boxes, AI guesses in grey. Only purple goes to Revit.";
                _typeBtn.gameObject.SetActive(sel && _editor.SelectedHasType);
                _turnBtn.gameObject.SetActive(sel && _editor.SelectedIsFurniture && !guess);
                _keepBtn.gameObject.SetActive(guess || (!sel && waiting > 0));
                _keepBtn.SetLabel(guess ? "Keep" : $"Keep all ({waiting})");
                foreach (Transform t in _editGroup.transform)
                    if (t.GetComponent<HudButton>() != null && t != _typeBtn.transform && t != _turnBtn.transform && t != _keepBtn.transform)
                        t.gameObject.SetActive(sel);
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
            bool panelOn = _panel.gameObject.activeSelf;
            bool modelMode = RoomModel.Mode == ScanMode.Model && _editor != null && _editor.Visible;
            bool measureMode = RoomModel.Mode == ScanMode.Measure && _measure != null;
            XrPointer.Update();
            PointerOverUi = _dragging || _resizing;
            if ((!panelOn && !modelMode && !measureMode) || !XrPointer.Valid)
            {
                _laser.enabled = false; _dot.gameObject.SetActive(false); SetHover(null);
                return;
            }

            if (panelOn && HandleHandDirect()) return;

            Vector3 origin = XrPointer.Origin;
            Quaternion rot = XrPointer.Rotation;
            Vector3 dir = rot * Vector3.forward;
            var ray = new Ray(origin, dir);

            // Sliding a slider
            if (_activeSlider != null)
            {
                PointerOverUi = true;
                if (XrPointer.Trigger)
                {
                    if (new Plane(-_panel.forward, _panel.position).Raycast(ray, out float sd))
                    {
                        _activeSlider.SetFromWorld(ray.GetPoint(sd));
                        DrawLaser(origin, dir, sd, true);
                    }
                    return;
                }
                _activeSlider = null;
            }

            // Moving or resizing the menu
            if (_dragging || _resizing)
            {
                if (_dragWithGrip ? XrPointer.Grip : XrPointer.Trigger)
                {
                    var cam = Camera.main;
                    if (_dragging)
                    {
                        Vector2 stick = XrPointer.Stick;
                        if (Mathf.Abs(stick.y) > 0.25f) _dragDist = Mathf.Clamp(_dragDist + stick.y * Time.deltaTime, 0.25f, 3f);
                        if (Mathf.Abs(stick.x) > 0.25f) SetScale(_scale * (1f + stick.x * Time.deltaTime));
                        if (cam != null) FaceHead(cam.transform.position);
                        // Keep the grabbed spot under the laser.
                        _panel.position += ray.GetPoint(_dragDist) - _panel.TransformPoint(_dragGrabLocal);
                    }
                    else if (new Plane(-_panel.forward, _panel.position).Raycast(ray, out float rd))
                    {
                        float d = Vector3.Distance(ray.GetPoint(rd), _panel.position);
                        SetScale(_resizeStartScale * d / Mathf.Max(_resizeStartDist, 1e-3f));
                        _dragDist = rd;
                    }
                    DrawLaser(origin, dir, _dragDist, true);
                    return;
                }
                _dragging = _resizing = false;
                RememberFollowOffset();
                PlayerPrefs.SetFloat(ScaleKey, _scale);
                PlayerPrefs.Save();
            }

            HudButton hitBtn = null; ModelPick hitPick = null; HudSlider hitSlider = null;
            float btnDist = 3f, pickDist = 8f;
            foreach (var h in Physics.RaycastAll(origin, dir, 8f))
            {
                var sl = panelOn ? h.collider.GetComponent<HudSlider>() : null;
                if (sl != null && sl.gameObject.activeInHierarchy && h.distance < btnDist) { btnDist = h.distance; hitSlider = sl; }
                var b = panelOn ? h.collider.GetComponent<HudButton>() : null;
                if (b != null && b.gameObject.activeInHierarchy && h.distance < btnDist) { btnDist = h.distance; hitBtn = b; }
                var p = h.collider.GetComponent<ModelPick>();
                if (p != null && h.distance < pickDist) { pickDist = h.distance; hitPick = p; }
            }

            // Is the laser on the panel itself?
            float dist = 1.5f; bool overUi = hitBtn != null || hitSlider != null;
            if (overUi) dist = btnDist;
            else if (panelOn && new Plane(-_panel.forward, _panel.position).Raycast(ray, out float pd) && pd < 3f)
            {
                Vector3 local = _panel.InverseTransformPoint(ray.GetPoint(pd));
                if (Mathf.Abs(local.x) < PanelW / 2 && Mathf.Abs(local.y) < PanelH / 2) { dist = pd; overUi = true; }
            }
            if (!overUi && hitPick != null) dist = pickDist;
            PointerOverUi = overUi;

            SetHover(hitBtn);
            bool click = XrPointer.TriggerDown;
            bool grip = XrPointer.GripDown;
            if (hitSlider != null && click)
            {
                XrPointer.Buzz();
                _activeSlider = hitSlider;
                hitSlider.SetFromWorld(ray.GetPoint(btnDist));
                DrawLaser(origin, dir, btnDist, true);
                return;
            }
            if (overUi && (grip || (click && (hitBtn == null || hitBtn == _handle))))
            {
                // Grab the menu: grip anywhere on it, or trigger on the top bar / an empty part.
                XrPointer.Buzz();
                _dragging = true;
                _dragWithGrip = grip;
                _dragDist = dist;
                _dragGrabLocal = _panel.InverseTransformPoint(ray.GetPoint(dist));
                DrawLaser(origin, dir, dist, true);
                return;
            }
            if (hitBtn == _corner && click)
            {
                XrPointer.Buzz();
                _resizing = true;
                _dragWithGrip = false;
                _dragDist = dist;
                _resizeStartScale = _scale;
                _resizeStartDist = Mathf.Max(0.05f, Vector3.Distance(ray.GetPoint(dist), _panel.position));
                DrawLaser(origin, dir, dist, true);
                return;
            }
            if (hitBtn != null && click)
            {
                XrPointer.Buzz();
                hitBtn.Click();
            }

            if (modelMode)
            {
                float? grab = _editor.HandlePointer(ray, hitPick, pickDist, overUi, rot);
                if (grab.HasValue) dist = grab.Value;
            }
            if (measureMode)
            {
                float? m = _measure.HandlePointer(ray, overUi);
                if (m.HasValue) { dist = m.Value; DrawLaser(origin, dir, dist, true); return; }
            }
            DrawLaser(origin, dir, dist, overUi || hitPick != null);
        }

        // ---------- Bare hands right at the menu (like Quest's own menus) ----------

        private bool _touching, _handGrab;
        private Vector3 _handGrabOffset;
        private HudSlider _touchSlider;

        /// <summary>
        /// Index finger close to the menu: touch buttons and sliders directly.
        /// Pinch (or middle-finger pinch) near the menu, not on a button: grab it and move it with your hand.
        /// Returns true when the hand is busy with the menu (then the far laser is not used).
        /// </summary>
        private bool HandleHandDirect()
        {
            if (!XrPointer.IsHand || !XrPointer.IndexTip.HasValue) { _touching = false; _handGrab = false; _touchSlider = null; return false; }
            Vector3 tip = XrPointer.IndexTip.Value;
            var cam = Camera.main;

            if (_handGrab)
            {
                if (XrPointer.Trigger || XrPointer.Grip)
                {
                    _panel.position = tip + _handGrabOffset;
                    if (cam != null) FaceHead(cam.transform.position);
                    PointerOverUi = true;
                    _laser.enabled = false; _dot.gameObject.SetActive(false);
                    return true;
                }
                _handGrab = false;
                RememberFollowOffset();
            }

            Vector3 local = _panel.InverseTransformPoint(tip);
            float depth = -local.z * _scale; // metres in front of the menu (front = towards you)
            bool over = Mathf.Abs(local.x) < PanelW / 2 + 0.02f && Mathf.Abs(local.y) < PanelH / 2 + 0.02f;
            if (!over || depth > 0.10f || depth < -0.05f) { _touching = false; _touchSlider = null; return false; }

            PointerOverUi = true;
            _laser.enabled = false;
            Vector3 onPanel = _panel.TransformPoint(new Vector3(local.x, local.y, 0));
            _dot.gameObject.SetActive(true);
            _dot.position = onPanel;

            // What is under the fingertip?
            HudButton btn = null; HudSlider slider = null;
            foreach (var h in Physics.RaycastAll(onPanel - _panel.forward * 0.05f, _panel.forward, 0.1f))
            {
                var b = h.collider.GetComponent<HudButton>();
                if (b != null && b.gameObject.activeInHierarchy) btn = b;
                var sl = h.collider.GetComponent<HudSlider>();
                if (sl != null && sl.gameObject.activeInHierarchy) slider = sl;
            }
            SetHover(btn);

            // Pinch near the menu but not on a control: grab it.
            if ((XrPointer.TriggerDown || XrPointer.GripDown) && btn == null && slider == null && !_touching)
            {
                _handGrab = true;
                _handGrabOffset = _panel.position - tip;
                return true;
            }

            // Touch: press when the fingertip reaches the surface, release when it comes back.
            if (!_touching && depth < 0.008f)
            {
                _touching = true;
                if (slider != null) _touchSlider = slider;
                else if (btn != null && btn != _handle && btn != _corner) btn.Click();
            }
            else if (_touching && depth > 0.02f) { _touching = false; _touchSlider = null; }
            if (_touchSlider != null) _touchSlider.SetFromWorld(onPanel);
            return true;
        }

        private void DrawLaser(Vector3 origin, Vector3 dir, float dist, bool onSomething)
        {
            _laser.enabled = true;
            _laser.SetPosition(0, origin);
            _laser.SetPosition(1, origin + dir * dist);
            _dot.gameObject.SetActive(onSomething);
            _dot.position = origin + dir * dist;
        }

        private void SetScale(float s)
        {
            _scale = Mathf.Clamp(s, MinScale, MaxScale);
            _panel.localScale = Vector3.one * _scale;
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

    /// <summary>Slider: a track, a blue fill, a knob and a label above it.</summary>
    public class HudSlider : MonoBehaviour
    {
        private Transform _fill, _knob;
        private TextMesh _label;
        private float _min, _max, _value;
        private Action<float> _change;
        private Func<float, string> _format;

        public void Init(Transform fill, Transform knob, TextMesh label, float min, float max, float value,
            Action<float> change, Func<float, string> format)
        {
            _fill = fill; _knob = knob; _label = label; _min = min; _max = max; _change = change; _format = format;
            Set(value, false);
        }

        /// <summary>Moves the knob to the point on the track nearest to a world position.</summary>
        public void SetFromWorld(Vector3 p)
        {
            float t = Mathf.Clamp01(transform.InverseTransformPoint(p).x + 0.5f);
            Set(Mathf.Lerp(_min, _max, t), true);
        }

        private void Set(float v, bool notify)
        {
            _value = Mathf.Clamp(v, _min, _max);
            float t = (_value - _min) / Mathf.Max(_max - _min, 1e-6f);
            _fill.localScale = new Vector3(Mathf.Max(t, 0.001f), 1, 1);
            _fill.localPosition = new Vector3(-0.5f + t / 2, 0, -0.001f);
            _knob.localPosition = new Vector3(t - 0.5f, 0, -0.002f);
            if (_label != null) _label.text = _format != null ? _format(_value) : _value.ToString("0.00");
            if (notify) _change?.Invoke(_value);
        }
    }
}
