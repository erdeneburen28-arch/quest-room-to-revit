// Quest-style floating menu: a dark panel you point at with the controller laser (or touch
// with your finger) and click with the trigger.
//
// Top: title, Files (Send to Revit, Save on headset, Export files, Import last saved).
// Mode row: Point cloud, Mesh, 3D modeling, Measure. Under each mode, an eye: show / hide
// that layer. Below: the buttons of the current mode.
// Bottom left: the pin, which cycles how the menu stays:
//   Fixed in room - it stays where you put it.
//   Follows me    - same height and distance from you as you walk (does not turn with your head).
//   Handheld      - it sits above your left hand / left controller, like a palm menu.
// Bottom right: resize (drag it with the trigger).
// Move it: point anywhere on it and hold the grip (or the trigger on the top bar / an empty part).
// Left controller Menu button (≡) brings it in front of you, or hides it.
// Controller buttons per mode (tags show above them): see ControllerTags.cs.
using System;
using System.Collections.Generic;
using UnityEngine;

namespace RoomToRevit
{
    public class HudMenu : MonoBehaviour
    {
        // Quest-like colours
        static readonly Color PanelColor = new Color(0.11f, 0.12f, 0.14f, 0.94f);
        static readonly Color OverlayColor = new Color(0.14f, 0.15f, 0.18f, 1f);
        static readonly Color ButtonColor = new Color(0.22f, 0.23f, 0.26f, 1f);
        static readonly Color OnColor = new Color(0.09f, 0.47f, 0.95f, 1f);   // blue accent
        static readonly Color DangerColor = new Color(0.78f, 0.19f, 0.19f, 1f); // red: deletes
        static readonly Color TextColor = new Color(0.95f, 0.95f, 0.97f, 1f);
        static readonly Color SubTextColor = new Color(0.68f, 0.70f, 0.74f, 1f);
        static readonly Color HandleColor = new Color(0.55f, 0.57f, 0.62f, 0.9f);

        const float PanelW = 0.46f, PanelH = 0.62f;
        const string ScaleKey = "r2r_menu_scale";
        const string PlaceKey = "r2r_menu_place";
        const float MinScale = 0.5f, MaxScale = 2.5f;
        const float HandheldScale = 0.55f;

        public enum Placement { Fixed, Follow, Handheld }

        private RoomScanSender _sender;
        private ScanCapture _scan;
        private LayerView _layers;
        private ModelEditor _editor;
        private MeshLayer _mesh;

        private Transform _panel, _content;
        private TextMesh _status;
        private LineRenderer _laser;
        private Transform _dot;
        private readonly List<HudButton> _buttons = new List<HudButton>();
        private HudButton _hover;

        private HudButton _handle, _corner, _pinBtn, _filesBtn;
        private HudButton _cloudTab, _meshTab, _modelTab, _measureTab;
        private HudButton _cloudEye, _meshEye, _modelEye, _measureEye;
        private GameObject _cloudGroup, _meshGroup, _modelGroup, _measureGroup;
        private GameObject _filesGroup, _confirmGroup;
        private TextMesh _confirmText;
        private HudButton _confirmYes;
        private Action _confirmAction;
        private GameObject _tip;
        private TextMesh _tipText;
        private float _hoverSince;

        // Point cloud
        private HudButton _autoScanBtn, _rayGunBtn, _densityBtn;
        private HudSlider _sizeSlider, _activeSlider;
        private TextMesh _cloudInfo;
        // Mesh
        private HudButton _sprayMeshBtn, _liveMeshBtn, _genMeshBtn;
        private TextMesh _meshInfo;
        // 3D modeling
        private RoomBuilderTool _builder;
        private ObjectEditTool _objEdit;
        private ObjectDetector _ai;
        private HudButton _wallsAutoBtn, _tapBtn, _aiBtn, _selectBtn, _shapeBtn, _objUndoBtn;
        private HudButton _keepBtn, _typeBtn, _copyBtn, _deleteBtn;
        private GameObject _toolsGroup, _buildGroup, _aiGroup;
        private HudButton _editTab, _aiTab, _aiScanBtn, _aiKeepAllBtn;
        private readonly TextMesh[] _aiRows = new TextMesh[4];
        private TextMesh _aiInfo;
        /// <summary>3D modeling is on its AI scan sub-tab: A keeps / B deletes the guess under the laser.</summary>
        public static bool AiTab { get; private set; }
        private TextMesh _editInfo, _buildInfo;
        private HudButton _nextBtn, _doorBtn, _windowBtn;
        // Measure
        private MeasureTool _measure;
        private HudButton _lengthBtn, _areaBtn, _volumeBtn, _measureStateBtn, _measureEditBtn, _unitsBtn, _measureDelBtn;
        private readonly HudButton[] _listBtns = new HudButton[4];
        private TextMesh _measureInfo;
        private ScannerGun _gun;
        private RoomModel _model2 => _roomModel != null ? _roomModel : (_roomModel = FindFirstObjectByType<RoomModel>());
        private RoomModel _roomModel;

        // Moving and resizing
        private float _scale = 1f;
        private bool _dragging, _resizing, _dragWithGrip;
        private float _dragDist;
        private Vector3 _dragGrabLocal;   // grabbed point, in the panel's own coordinates
        private float _resizeStartScale, _resizeStartDist;
        private Placement _place;
        private bool _follow => _place == Placement.Follow;
        private Vector3 _followOffset;   // from your head to the menu, in room directions

        /// <summary>The laser is on the menu (or moving it): the trigger belongs to the menu.</summary>
        public static bool PointerOverUi { get; private set; }

        private static Material _mat;
        private static readonly Dictionary<long, Texture2D> _roundTex = new Dictionary<long, Texture2D>();

        private void Awake()
        {
            // The model and its editor live next to the menu.
            if (FindFirstObjectByType<RoomModel>() == null) gameObject.AddComponent<RoomModel>();
            if (FindFirstObjectByType<ModelEditor>() == null) gameObject.AddComponent<ModelEditor>();
            if (FindFirstObjectByType<ScannerGun>() == null) gameObject.AddComponent<ScannerGun>();
            if (FindFirstObjectByType<ObjectDetector>() == null) gameObject.AddComponent<ObjectDetector>();
            if (FindFirstObjectByType<MeasureTool>() == null) gameObject.AddComponent<MeasureTool>();
            if (FindFirstObjectByType<RoomBuilderTool>() == null) gameObject.AddComponent<RoomBuilderTool>();
            if (FindFirstObjectByType<ObjectEditTool>() == null) gameObject.AddComponent<ObjectEditTool>();
            if (FindFirstObjectByType<MeshLayer>() == null) gameObject.AddComponent<MeshLayer>();
            if (FindFirstObjectByType<ControllerTags>() == null) gameObject.AddComponent<ControllerTags>();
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
            _builder = FindFirstObjectByType<RoomBuilderTool>();
            _objEdit = FindFirstObjectByType<ObjectEditTool>();
            _mesh = FindFirstObjectByType<MeshLayer>();
            _scale = Mathf.Clamp(PlayerPrefs.GetFloat(ScaleKey, 1f), MinScale, MaxScale);
            _place = (Placement)Mathf.Clamp(PlayerPrefs.GetInt(PlaceKey, 0), 0, 2);
            BuildPanel();
            ApplyScale();
            BuildLaser();
            RoomModel.ModeChanged += ApplyModeUi;
            ApplyModeUi();
            Invoke(nameof(PlaceInFront), 0.5f); // wait for head tracking
        }

        private void OnDestroy() { RoomModel.ModeChanged -= ApplyModeUi; }

        // ---------- Layout ----------

        const float Row1 = 0.055f, Row2 = -0.04f, Row3 = -0.135f, RowH = 0.05f;

        private void BuildPanel()
        {
            _panel = new GameObject("Room2Revit Menu").transform;
            Quad(_panel, "Background", new Vector2(PanelW, PanelH), Vector3.zero, PanelColor, 0.014f);

            // Drag bar on top (Quest style)
            _handle = Button(_panel, "", 0f, PanelH / 2 - 0.014f, 0.12f, 0.010f, null);
            _handle.Init(_handle.GetComponent<Renderer>(), HandleColor, null);

            float top = PanelH / 2 - 0.035f;
            Text(_panel, "Room to Revit", new Vector3(-PanelW / 2 + 0.025f, top + 0.006f, -0.001f), 0.0016f * 1.3f, TextColor, TextAnchor.UpperLeft, FontStyle.Bold);
            _filesBtn = Button(_panel, "Files", PanelW / 2 - 0.025f - 0.045f, top - 0.008f, 0.09f, 0.032f, () => ShowFiles(!_filesGroup.activeSelf), withText: true);
            _status = Text(_panel, "", new Vector3(-PanelW / 2 + 0.025f, top - 0.03f, -0.001f), 0.0011f, SubTextColor, TextAnchor.UpperLeft, FontStyle.Normal);

            _content = new GameObject("Content").transform;
            _content.SetParent(_panel, false);

            // Mode row, then the eye (show / hide layer) under each mode
            float y = 0.168f;
            _cloudTab = Button(_content, "Point cloud", Col(0, 4), y, ColW(4), 0.045f, () => SetMode(ScanMode.PointCloud), withText: true);
            _meshTab = Button(_content, "Mesh", Col(1, 4), y, ColW(4), 0.045f, () => SetMode(ScanMode.Mesh), withText: true);
            _modelTab = Button(_content, "3D modeling", Col(2, 4), y, ColW(4), 0.045f, () => SetMode(ScanMode.Model), withText: true);
            _measureTab = Button(_content, "Measure", Col(3, 4), y, ColW(4), 0.045f, () => SetMode(ScanMode.Measure), withText: true);
            y = 0.128f;
            _cloudEye = Button(_content, "Show / hide", Col(0, 4), y, ColW(4), 0.024f, () => _layers?.Toggle(LayerView.Layer.PointCloud));
            _meshEye = Button(_content, "Show / hide", Col(1, 4), y, ColW(4), 0.024f, () => _layers?.Toggle(LayerView.Layer.Mesh));
            _modelEye = Button(_content, "Show / hide", Col(2, 4), y, ColW(4), 0.024f, () => _layers?.Toggle(LayerView.Layer.Model));
            _measureEye = Button(_content, "Show / hide", Col(3, 4), y, ColW(4), 0.024f, () => _measure?.SetVisible(!_measure.Visible));
            _cloudEye.SetLabel("Show / hide the point cloud");
            _meshEye.SetLabel("Show / hide the mesh");
            _modelEye.SetLabel("Show / hide the 3D model");
            _measureEye.SetLabel("Show / hide the measurements");

            BuildPointCloud();
            BuildMesh();
            BuildModel();
            BuildMeasure();
            BuildFiles();
            BuildConfirm();

            // Round pin (bottom left) and resize (bottom right) buttons, the same size.
            float c = 0.034f, cy = -PanelH / 2 + 0.027f;
            _pinBtn = Button(_panel, "Fixed in room", -PanelW / 2 + 0.027f, cy, c, c, CyclePlacement, round: true);
            _corner = Button(_panel, "Resize", PanelW / 2 - 0.027f, cy, c, c, null, round: true);
            _corner.SetLabel("Resize (hold the trigger and drag)");
            Text(_panel, "Grip anywhere: move.   ≡: bring here / hide", new Vector3(0, cy, -0.001f), 0.0009f, SubTextColor, TextAnchor.MiddleCenter, FontStyle.Normal);
        }

        private void BuildPointCloud()
        {
            _cloudGroup = Group("Point cloud buttons");
            var g = _cloudGroup.transform;
            Section(g, "SCAN", Row1 + 0.035f);
            _autoScanBtn = Button(g, "Auto scan", Col(0, 3), Row1, ColW(3), RowH, () => { _scan?.ToggleScanning(); }, withText: true);
            _rayGunBtn = Button(g, "Ray gun", Col(1, 3), Row1, ColW(3), RowH, () => _gun?.Toggle(), withText: true);
            Button(g, "Delete all points", Col(2, 3), Row1, ColW(3), RowH,
                () => Confirm("Delete all points?\nThe dots and photos are removed. This can't be undone.", "Delete all", () => _scan?.Clear()),
                withText: true, color: DangerColor);

            Section(g, "POINTS", Row2 + 0.035f);
            _densityBtn = Button(g, "Density 1.5 cm", Col(0, 3), Row2, ColW(3), RowH, () => _scan?.CycleDensity());
            _sizeSlider = Slider(g, (Col(1, 3) + Col(2, 3)) / 2, Row2, ColW(3) * 2 + 0.01f,
                0.003f, 0.04f, _scan != null ? _scan.PointSize : 0.015f, v => { if (_scan != null) _scan.PointSize = v; },
                v => $"Dot size: {v * 1000:0} mm");
            _cloudInfo = Text(g, "", new Vector3(-PanelW / 2 + 0.025f, Row3 + 0.03f, -0.001f), 0.0010f, SubTextColor, TextAnchor.UpperLeft, FontStyle.Normal);
        }

        private void BuildMesh()
        {
            _meshGroup = Group("Mesh buttons");
            var g = _meshGroup.transform;
            Section(g, "MESH", Row1 + 0.035f);
            _sprayMeshBtn = Button(g, "Spray mesh", Col(0, 2), Row1, ColW(2), RowH, () => _mesh?.SetLive(false), withText: true);
            _liveMeshBtn = Button(g, "Point cloud spray meshing", Col(1, 2), Row1, ColW(2), RowH, () => _mesh?.SetLive(!MeshLayer.Live), withText: true);
            float r2 = Row1 - RowH - 0.012f;
            _genMeshBtn = Button(g, "Generate from all points", Col(0, 2), r2, ColW(2), RowH, () => _mesh?.GenerateAll(), withText: true);
            Button(g, "Clear all mesh", Col(1, 2), r2, ColW(2), RowH,
                () => Confirm("Clear all mesh?\nThe dots stay; only the mesh is removed.", "Clear mesh", () => _mesh?.ClearAll()),
                withText: true, color: DangerColor);
            _meshInfo = Text(g, "", new Vector3(-PanelW / 2 + 0.025f, r2 - 0.04f, -0.001f), 0.0010f, SubTextColor, TextAnchor.UpperLeft, FontStyle.Normal);
        }

        private void BuildModel()
        {
            _modelGroup = Group("3D modeling buttons");
            var g = _modelGroup.transform;
            Section(g, "BUILD", Row1 + 0.035f);
            _wallsAutoBtn = Button(g, "Walls from point cloud", Col(0, 4), Row1, ColW(4), RowH, () => { _builder?.Cancel(); _builder?.RunAuto(); });
            _tapBtn = Button(g, "Tap walls", Col(1, 4), Row1, ColW(4), RowH, () => { _objEdit?.Off(); _builder?.StartTap(); });
            _aiBtn = Button(g, "AI furniture scan", Col(2, 4), Row1, ColW(4), RowH, () => SetAiTab(true));
            Button(g, "Start over (empty room)", Col(3, 4), Row1, ColW(4), RowH,
                () => Confirm("Start over?\nAll walls, doors, windows and furniture are removed. The dots stay.", "Start over", () =>
                {
                    _builder?.Cancel(); _ai?.Forget();
                    FindFirstObjectByType<RoomModel>()?.Clear();
                }), color: DangerColor);

            // Sub-tabs on the BUILD line: Edit (Select / Edit shape) | AI scan
            float tabY = Row1 + 0.035f, tabW = 0.085f;
            _editTab = Button(g, "Edit", PanelW / 2 - 0.025f - tabW * 1.5f - 0.004f, tabY, tabW, 0.024f, () => SetAiTab(false), withText: true);
            _aiTab = Button(g, "AI scan", PanelW / 2 - 0.025f - tabW / 2, tabY, tabW, 0.024f, () => SetAiTab(true), withText: true);

            BuildAiScan(g);

            _toolsGroup = new GameObject("Tools"); _toolsGroup.transform.SetParent(g, false);
            var t = _toolsGroup.transform;
            Section(t, "TOOLS", Row2 + 0.035f);
            _selectBtn = Button(t, "Select", Col(0, 3), Row2, ColW(3), RowH, () => { _objEdit?.Off(); }, withText: true);
            _shapeBtn = Button(t, "Edit shape", Col(1, 3), Row2, ColW(3), RowH, () => { if (_objEdit != null && !_objEdit.On) { _objEdit.Toggle(); _editor?.Deselect(); } }, withText: true);
            _objUndoBtn = Button(t, "Undo last change (Y)", Col(2, 3), Row2, ColW(3), RowH, () => _objEdit?.Undo());

            Section(t, "SELECTED", Row3 + 0.035f);
            _keepBtn = Button(t, "Keep", Col(0, 4), Row3, ColW(4), RowH, () =>
            {
                if (_editor == null) return;
                if (_editor.Selected != null) _editor.KeepSelected();
                else FindFirstObjectByType<RoomModel>()?.KeepAll();
            }, color: OnColor);
            _typeBtn = Button(t, "Change type", Col(1, 4), Row3, ColW(4), RowH, () => _editor?.ChangeType());
            _copyBtn = Button(t, "Copy", Col(2, 4), Row3, ColW(4), RowH, () =>
            {
                var id = _model2?.Duplicate(_editor?.Selected);
                if (id != null) _editor?.Select(id);
            });
            _deleteBtn = Button(t, "Delete", Col(3, 4), Row3, ColW(4), RowH, () => _editor?.DeleteSelected());
            _editInfo = Text(t, "", new Vector3(-PanelW / 2 + 0.025f, Row3 - 0.032f, -0.001f), 0.0010f, SubTextColor, TextAnchor.UpperLeft, FontStyle.Normal);

            // Building the room (Tap walls steps): takes the place of TOOLS and SELECTED.
            _buildGroup = new GameObject("Building"); _buildGroup.transform.SetParent(g, false);
            var b = _buildGroup.transform;
            Section(b, "BUILDING", Row2 + 0.035f);
            float bw = ColW(5);
            Button(b, "Undo", Col(0, 5), Row2, bw, RowH, () => _builder?.Undo());
            _nextBtn = Button(b, "Next step", Col(1, 5), Row2, bw, RowH, () => _builder?.Next(), color: OnColor);
            _doorBtn = Button(b, "Door", Col(2, 5), Row2, bw, RowH, () => _builder?.SetOpeningKind(true));
            _windowBtn = Button(b, "Window", Col(3, 5), Row2, bw, RowH, () => _builder?.SetOpeningKind(false));
            Button(b, "Stop", Col(4, 5), Row2, bw, RowH, () => { if (_builder != null && _builder.Current == RoomBuilderTool.Step.Openings) _builder.Done(); else _builder?.Cancel(); });
            _buildInfo = Text(b, "", new Vector3(-PanelW / 2 + 0.025f, Row2 - 0.035f, -0.001f), 0.0010f, TextColor, TextAnchor.UpperLeft, FontStyle.Normal);
            _buildGroup.SetActive(false);
        }

        /// <summary>The AI scan sub-tab: takes the place of TOOLS and SELECTED.</summary>
        private void BuildAiScan(Transform g)
        {
            _aiGroup = new GameObject("AI scan"); _aiGroup.transform.SetParent(g, false);
            var a = _aiGroup.transform;
            Section(a, "AI SCAN", Row2 + 0.035f);
            _aiScanBtn = Button(a, "Scanning", Col(0, 3), Row2, ColW(3), RowH, () =>
            {
                if (_ai == null) return;
                if (_ai.Enabled) _ai.StopScan(); else _ai.StartScan(float.PositiveInfinity);
            }, withText: true);
            _aiKeepAllBtn = Button(a, "Keep all guesses", Col(1, 3), Row2, ColW(3), RowH, () => _ai?.KeepAll(), withText: true);
            Button(a, "Delete all guesses", Col(2, 3), Row2, ColW(3), RowH,
                () => Confirm("Delete all AI guesses?\nKept furniture stays.", "Delete all", () => _ai?.DeleteAllGuesses()),
                withText: true, color: DangerColor);
            float y = Row3 + 0.035f;
            Section(a, "FOUND", y);
            for (int i = 0; i < _aiRows.Length; i++)
                _aiRows[i] = Text(a, "", new Vector3(-PanelW / 2 + 0.03f, y - 0.022f - i * 0.022f, -0.001f), 0.0010f, TextColor, TextAnchor.MiddleLeft, FontStyle.Normal);
            _aiInfo = Text(a, "", new Vector3(-PanelW / 2 + 0.025f, y - 0.022f - _aiRows.Length * 0.022f, -0.001f), 0.0009f, SubTextColor, TextAnchor.UpperLeft, FontStyle.Normal);
            _aiGroup.SetActive(false);
        }

        /// <summary>Switch 3D modeling between its Edit and AI scan sub-tabs.</summary>
        private void SetAiTab(bool on)
        {
            if (on && RoomModel.Mode != ScanMode.Model) SetMode(ScanMode.Model);
            if (AiTab == on) return;
            AiTab = on;
            if (on)
            {
                _objEdit?.Off();
                _editor?.Deselect();
                _ai?.StartScan(float.PositiveInfinity);
            }
            else _ai?.StopScan();
            _ai?.SetLabelsVisible(on);
            _editor?.Repaint();
        }

        private void BuildMeasure()
        {
            _measureGroup = Group("Measure buttons");
            var g = _measureGroup.transform;
            Section(g, "TYPE", Row1 + 0.035f);
            _lengthBtn = Button(g, "Length", Col(0, 3), Row1, ColW(3), RowH, () => _measure?.SetTool(MeasureTool.Kind.Length), withText: true);
            _areaBtn = Button(g, "Area", Col(1, 3), Row1, ColW(3), RowH, () => _measure?.SetTool(MeasureTool.Kind.Area), withText: true);
            _volumeBtn = Button(g, "Volume", Col(2, 3), Row1, ColW(3), RowH, () => _measure?.SetTool(MeasureTool.Kind.Volume), withText: true);

            Section(g, "MODE", Row2 + 0.035f);
            _measureStateBtn = Button(g, "Measuring", Col(0, 3), Row2, ColW(3), RowH, () => _measure?.SetState(MeasureTool.State.Measure), withText: true);
            _measureEditBtn = Button(g, "Editing", Col(1, 3), Row2, ColW(3), RowH, () => _measure?.SetState(MeasureTool.State.Edit), withText: true);
            _unitsBtn = Button(g, "Units: cm", Col(2, 3), Row2, ColW(3), RowH, () => _measure?.CycleUnits(), withText: true);

            float y = Row3 + 0.035f;
            Section(g, "MEASUREMENTS", y);
            _measureDelBtn = Button(g, "Delete", PanelW / 2 - 0.025f - 0.155f, y, 0.085f, 0.026f, () => _measure?.DeleteSelected(), withText: true);
            Button(g, "Clear all", PanelW / 2 - 0.025f - 0.05f, y, 0.1f, 0.026f,
                () => Confirm("Clear all measurements?", "Clear all", () => _measure?.ClearAll()), withText: true, color: DangerColor);
            for (int i = 0; i < _listBtns.Length; i++)
            {
                int k = i;
                _listBtns[i] = Button(g, "List " + i, 0, y - 0.03f - i * 0.026f, PanelW - 0.05f, 0.022f, () => _measure?.SelectIndex(ListIndex(k)));
            }
            _measureInfo = Text(g, "", new Vector3(-PanelW / 2 + 0.025f, y - 0.03f - 4 * 0.026f + 0.004f, -0.001f), 0.0009f, SubTextColor, TextAnchor.UpperLeft, FontStyle.Normal);
        }

        /// <summary>The list shows the newest 4 measurements.</summary>
        private int ListIndex(int row) => Mathf.Max(0, (_measure?.Count ?? 0) - _listBtns.Length) + row;

        private void BuildFiles()
        {
            _filesGroup = Group("Files");
            var g = _filesGroup.transform;
            float top = 0.205f, bottom = -PanelH / 2 + 0.055f;
            Quad(g, "Files background", new Vector2(PanelW - 0.03f, top - bottom), new Vector3(0, (top + bottom) / 2, -0.0015f), OverlayColor, 0.012f);
            Text(g, "FILES", new Vector3(-PanelW / 2 + 0.03f, top - 0.025f, -0.003f), 0.0012f, TextColor, TextAnchor.MiddleLeft, FontStyle.Bold);
            Button(g, "Close", PanelW / 2 - 0.045f, top - 0.025f, 0.03f, 0.03f, () => ShowFiles(false), round: true);
            float h = 0.075f, y1 = top - 0.1f, y2 = y1 - h - 0.015f;
            Button(g, "Send to Revit", Col(0, 2), y1, ColW(2), h, () => { _sender?.SendToRevit(); ShowFiles(false); }, withText: true, color: OnColor);
            Button(g, "Save on headset", Col(1, 2), y1, ColW(2), h, () => { _sender?.SaveOnHeadset(); ShowFiles(false); }, withText: true);
            Button(g, "Export files", Col(0, 2), y2, ColW(2), h, () => { _layers?.ExportFiles(); ShowFiles(false); }, withText: true);
            Button(g, "Import last saved", Col(1, 2), y2, ColW(2), h, () => { _sender?.ImportLastSaved(); ShowFiles(false); }, withText: true);
            Text(g, "Send to Revit: in 3D modeling mode the model goes; in Point cloud or Mesh mode\nthe dots and photos go. Exports and screenshots are saved on the headset in\nAndroid > data > ... > files > exports (copy them to the PC over USB).",
                new Vector3(-PanelW / 2 + 0.03f, y2 - h / 2 - 0.02f, -0.003f), 0.0009f, SubTextColor, TextAnchor.UpperLeft, FontStyle.Normal);
            _filesGroup.SetActive(false);
        }

        private void BuildConfirm()
        {
            _confirmGroup = Group("Are you sure");
            var g = _confirmGroup.transform;
            Quad(g, "Confirm background", new Vector2(PanelW - 0.06f, 0.2f), new Vector3(0, 0.02f, -0.0015f), OverlayColor, 0.012f);
            _confirmText = Text(g, "", new Vector3(0, 0.08f, -0.003f), 0.0012f, TextColor, TextAnchor.UpperCenter, FontStyle.Bold);
            _confirmText.alignment = TextAlignment.Center;
            _confirmYes = Button(g, "Yes", -0.08f, -0.035f, 0.14f, 0.05f, () => { var a = _confirmAction; CloseConfirm(); a?.Invoke(); }, color: DangerColor);
            Button(g, "Cancel", 0.08f, -0.035f, 0.14f, 0.05f, CloseConfirm);
            _confirmGroup.SetActive(false);
        }

        /// <summary>"Are you sure?" before anything that can't be undone.</summary>
        private void Confirm(string question, string yes, Action action)
        {
            _confirmAction = action;
            _confirmText.text = question;
            _confirmYes.SetLabel(yes);
            _filesGroup.SetActive(false);
            _confirmGroup.SetActive(true);
            _content.gameObject.SetActive(false);
        }

        private void CloseConfirm()
        {
            _confirmAction = null;
            _confirmGroup.SetActive(false);
            _content.gameObject.SetActive(!_filesGroup.activeSelf);
        }

        private void ShowFiles(bool on)
        {
            _confirmGroup.SetActive(false);
            _filesGroup.SetActive(on);
            _content.gameObject.SetActive(!on);
        }

        /// <summary>A Quest-style slider: point at it, hold the trigger and slide.</summary>
        private HudSlider Slider(Transform parent, float x, float y, float w, float min, float max, float value,
            Action<float> onChange, Func<float, string> label)
        {
            var track = Quad(parent, "Slider", new Vector2(w, 0.012f), new Vector3(x, y - 0.008f, -0.002f), ButtonColor, 0.006f);
            var col = track.AddComponent<BoxCollider>();
            col.size = new Vector3(1, 5f, 0.01f); // easier to hit than the thin track
            var fill = Quad(track.transform, "Fill", new Vector2(1, 1), Vector3.zero, OnColor, 0f);
            fill.GetComponent<Renderer>().material.mainTexture = RoundedTex(w, 0.012f, 0.006f);
            fill.transform.localPosition = new Vector3(0, 0, -0.001f);
            var knob = Quad(track.transform, "Knob", new Vector2(0.03f / w, 2.2f), new Vector3(0, 0, -0.002f), TextColor, 0f);
            knob.GetComponent<Renderer>().material.mainTexture = RoundedTex(0.026f, 0.026f, 0.013f);
            knob.transform.localScale = new Vector3(0.026f / w, 0.026f / 0.012f, 1);
            var text = Text(parent, "", new Vector3(x, y + 0.012f, -0.001f), 0.0010f, TextColor, TextAnchor.MiddleCenter, FontStyle.Normal);
            var s = track.AddComponent<HudSlider>();
            s.Init(fill.transform, knob.transform, text, min, max, value, onChange, label);
            return s;
        }

        private GameObject Group(string name)
        {
            var g = new GameObject(name);
            g.transform.SetParent(name == "Files" || name == "Are you sure" ? _panel : _content, false);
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

        private HudButton Button(Transform parent, string label, float x, float y, float w, float h, Action onClick,
            bool withText = false, Color? color = null, bool round = false)
        {
            Color baseColor = color ?? ButtonColor;
            var go = Quad(parent, label == "" ? "Handle" : label, new Vector2(w, h), new Vector3(x, y, -0.002f), baseColor, round ? Mathf.Min(w, h) / 2 : Mathf.Min(0.008f, h / 2));
            var col = go.AddComponent<BoxCollider>();
            col.size = new Vector3(1, 1, 0.01f);
            TextMesh icon = null, value = null;
            string glyphs = null;
            if (label != "" && Icon.Font != null)
            {
                if (Icon.Pair.TryGetValue(label, out var pair)) glyphs = pair;
                else if (Icon.For.TryGetValue(label, out char glyph)) glyphs = glyph.ToString();
            }
            bool hasIcon = glyphs != null;
            if (hasIcon)
            {
                // An icon (with its name beside it on wide buttons); the name also shows when you point at it for a second.
                float iconH = Mathf.Min(h, 0.05f);
                float iconX = withText ? -0.5f + (0.012f + glyphs.Length * iconH * 0.32f) / w : 0;
                icon = Text(go.transform, glyphs, new Vector3(iconX, 0, -0.001f), iconH * 0.05f, TextColor, TextAnchor.MiddleCenter, FontStyle.Normal);
                icon.font = Icon.Font; icon.GetComponent<MeshRenderer>().sharedMaterial = Icon.Font.material;
                icon.transform.localScale = new Vector3(1f / w, 1f / h, 1f);
                float textLeft = withText ? iconX + glyphs.Length * iconH * 0.32f / w : 0;
                value = Text(go.transform, "", new Vector3(withText ? (textLeft + 0.5f) / 2 : 0.18f, 0, -0.001f), 0.0009f, TextColor, TextAnchor.MiddleCenter, FontStyle.Normal);
                value.transform.localScale = new Vector3(1f / w, 1f / h, 1f);
                if (withText)
                {
                    value.text = label;
                    float room = (0.5f - textLeft) * w * 0.92f; // metres of text space
                    value.characterSize = Mathf.Min(0.0011f, room / Mathf.Max(1, label.Length * 5.6f));
                }
            }
            else if (label != "")
            {
                var t = Text(go.transform, label, new Vector3(0, 0, -0.001f), 0.0011f, TextColor, TextAnchor.MiddleCenter, FontStyle.Normal);
                t.transform.localScale = new Vector3(1f / w, 1f / h, 1f); // undo the quad's scale
                t.characterSize = Mathf.Min(w < 0.08f ? 0.0009f : 0.0011f, h * 0.04f);
            }
            var b = go.AddComponent<HudButton>();
            b.Init(go.GetComponent<Renderer>(), baseColor, onClick);
            if (hasIcon) b.InitIcon(icon, withText ? null : value, label, w, withText ? value : null);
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
            r.material = new Material(Mat()) { mainTexture = RoundedTex(size.x, size.y, radius) };
            r.material.color = c;
            return go;
        }

        /// <summary>Makes a menu-style text (also used by the controller tags).</summary>
        public static TextMesh MakeText(Transform parent, string s, Vector3 pos, float size, Color c, TextAnchor anchor, FontStyle style) =>
            Text(parent, s, pos, size, c, anchor, style);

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
            t.alignment = anchor == TextAnchor.MiddleCenter || anchor == TextAnchor.UpperCenter ? TextAlignment.Center : TextAlignment.Left;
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

        /// <summary>
        /// White rounded rectangle made for this exact size (so corners stay round and edges crisp,
        /// about 1 texel per 0.6 mm); the quad's material colour tints it. radius = 0: square corners.
        /// </summary>
        public static Texture2D RoundedTex(float w, float h, float radius)
        {
            long key = ((long)Mathf.RoundToInt(w * 2000) << 32) | ((long)Mathf.RoundToInt(h * 2000) << 16) | (long)Mathf.RoundToInt(radius * 2000);
            if (_roundTex.TryGetValue(key, out var tex) && tex != null) return tex;
            float ppm = Mathf.Min(1700f, 1024f / Mathf.Max(w, h)); // texels per metre
            int nx = Mathf.Clamp(Mathf.RoundToInt(w * ppm), 8, 1024), ny = Mathf.Clamp(Mathf.RoundToInt(h * ppm), 8, 1024);
            float sx = nx / w, sy = ny / h, r = radius * Mathf.Min(sx, sy);
            tex = new Texture2D(nx, ny, TextureFormat.RGBA32, true) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Trilinear, mipMapBias = -0.6f, anisoLevel = 4 };
            var px = new Color32[nx * ny];
            for (int y = 0; y < ny; y++)
            for (int x = 0; x < nx; x++)
            {
                float fx = x + 0.5f, fy = y + 0.5f;
                float dx = Mathf.Max(0, Mathf.Max(r - fx, fx - (nx - r)));
                float dy = Mathf.Max(0, Mathf.Max(r - fy, fy - (ny - r)));
                float d = r > 0 ? Mathf.Sqrt(dx * dx + dy * dy) - r : 0;
                // Distance to the straight edges too, for a one-texel soft edge everywhere.
                float edge = Mathf.Min(Mathf.Min(fx, nx - fx), Mathf.Min(fy, ny - fy));
                float a = Mathf.Clamp01(0.5f - d) * Mathf.Clamp01(edge + 0.5f);
                px[y * nx + x] = new Color32(255, 255, 255, (byte)(a * 255));
            }
            tex.SetPixels32(px);
            tex.Apply(true);
            _roundTex[key] = tex;
            return tex;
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
            _dot.SetParent(go.transform, true);
        }

        // ---------- Modes ----------

        private void SetMode(ScanMode m)
        {
            ShowFiles(false);
            if (RoomModel.Mode == m) ApplyModeUi();
            else RoomModel.SetMode(m); // calls ApplyModeUi
        }

        /// <summary>Shows the buttons of the current mode and gets the layers ready for it.</summary>
        private void ApplyModeUi()
        {
            var m = RoomModel.Mode;
            bool model = m == ScanMode.Model, cloud = m == ScanMode.PointCloud, meas = m == ScanMode.Measure, mesh = m == ScanMode.Mesh;
            _modelGroup.SetActive(model);
            _cloudGroup.SetActive(cloud);
            _meshGroup.SetActive(mesh);
            _measureGroup.SetActive(meas);
            _modelTab.SetOn(model);
            _cloudTab.SetOn(cloud);
            _meshTab.SetOn(mesh);
            _measureTab.SetOn(meas);
            if (!meas) _measure?.Leave();
            if (!model) { _editor?.Deselect(); SetAiTab(false); }
            if (!cloud) _scan?.Pause();
            if (model && _layers != null && !_layers.IsOn(LayerView.Layer.Model)) _layers.SetModel(true);
            if (cloud && _layers != null && !_layers.IsOn(LayerView.Layer.PointCloud)) _layers.SetPointCloud(true);
            if (mesh && _mesh != null && !_mesh.Visible) _mesh.SetVisible(true);
        }

        /// <summary>A / B on the right controller, by mode (X and Y are handled by their tools).</summary>
        private void ControllerButtons()
        {
            bool a = OVRInput.GetDown(OVRInput.RawButton.A), b = OVRInput.GetDown(OVRInput.RawButton.B);
            if (!a && !b) return;
            switch (RoomModel.Mode)
            {
                case ScanMode.PointCloud:
                    _gun?.SetErase(b);
                    break;
                case ScanMode.Model:
                    if (_builder != null && _builder.Active) break;
                    if (AiTab)
                    {
                        // A keeps / B deletes the AI guess (or furniture) under the laser.
                        string id = _editor != null ? _editor.Hover ?? _editor.Selected : null;
                        if (id == null || _model2?.Furniture(id) == null) break;
                        if (a) _ai?.Keep(id); else { if (_editor.Selected == id) _editor.Deselect(); _model2.Delete(id); }
                        XrPointer.Buzz(0.3f);
                        break;
                    }
                    if (a) _objEdit?.Off();
                    else if (_objEdit != null && !_objEdit.On) { _objEdit.Toggle(); _editor?.Deselect(); }
                    XrPointer.Buzz(0.2f);
                    break;
                case ScanMode.Measure:
                    _measure?.SetState(a ? MeasureTool.State.Measure : MeasureTool.State.Edit);
                    XrPointer.Buzz(0.2f);
                    break;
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

        /// <summary>The pin: Fixed in room -> Follows me -> Handheld -> Fixed in room ...</summary>
        private void CyclePlacement()
        {
            _place = (Placement)(((int)_place + 1) % 3);
            PlayerPrefs.SetInt(PlaceKey, (int)_place);
            PlayerPrefs.Save();
            ApplyScale();
            if (_place == Placement.Follow) RememberFollowOffset();
        }

        private void ApplyScale()
        {
            if (_panel != null) _panel.localScale = Vector3.one * (_place == Placement.Handheld ? HandheldScale : _scale);
        }

        private void RememberFollowOffset()
        {
            var cam = Camera.main;
            if (cam != null && _panel != null) _followOffset = _panel.position - cam.transform.position;
        }

        private void LateUpdate()
        {
            if (_panel == null || !_panel.gameObject.activeSelf) return;
            var cam = Camera.main;
            if (cam == null) return;
            if (_place == Placement.Handheld)
            {
                if (LeftHandAnchor(out Vector3 at))
                {
                    // Just above the left hand / controller, facing you, like a palm menu.
                    float s = HandheldScale;
                    _panel.position = at + Vector3.up * (PanelH / 2 * s + 0.05f);
                    FaceHead(cam.transform.position);
                }
                return;
            }
            if (!_follow || _dragging || _resizing) return;
            // Same height and distance from you, same room direction: it does not swing round with your head.
            Vector3 target = cam.transform.position + _followOffset;
            _panel.position = Vector3.Lerp(_panel.position, target, 1f - Mathf.Exp(-8f * Time.deltaTime));
            FaceHead(cam.transform.position);
        }

        /// <summary>Where the left controller is, or the left hand's palm when you use bare hands.</summary>
        private static bool LeftHandAnchor(out Vector3 at)
        {
            at = default;
            var rig = FindFirstObjectByType<OVRCameraRig>();
            if (rig == null) return false;
            Transform ts = rig.trackingSpace;
            if (OVRInput.IsControllerConnected(OVRInput.Controller.LTouch))
            {
                at = ts.TransformPoint(OVRInput.GetLocalControllerPosition(OVRInput.Controller.LTouch));
                return true;
            }
            var state = new OVRPlugin.HandState();
            if (!OVRPlugin.GetHandState(OVRPlugin.Step.Render, OVRPlugin.Hand.HandLeft, ref state)) return false;
            if ((state.Status & OVRPlugin.HandStatus.HandTracked) == 0) return false;
            OVRPose root = state.RootPose.ToOVRPose();
            Vector3 wrist = ts.TransformPoint(root.position);
            at = wrist;
            // Palm centre (OpenXR joint 0); the joints may be given in tracking space or relative to the wrist.
            var bp = state.BonePositions;
            if (bp != null && bp.Length >= 26)
            {
                Vector3 local = bp[0].FromFlippedZVector3f();
                Vector3 palm = ts.TransformPoint(local);
                if (Vector3.Distance(palm, wrist) > 0.25f) palm = ts.TransformPoint(root.position + root.orientation * local);
                if (Vector3.Distance(palm, wrist) < 0.25f) at = palm;
            }
            return true;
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
                else if (_place == Placement.Handheld) _panel.gameObject.SetActive(true);
                else PlaceInFront();
            }

            ControllerButtons();
            RefreshLabels();
            UpdatePointer();
            UpdateTooltip();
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
            var mode = RoomModel.Mode;
            if (_status != null)
            {
                string s = _sender != null ? _sender.StatusText : "";
                if (mode == ScanMode.PointCloud && _scan != null && _scan.Status != "") s += "\n" + _scan.Status;
                if (_ai != null && _ai.Status != "") s += "\n" + _ai.Status;
                if (mode == ScanMode.Model && _builder != null && !_builder.Active && _builder.Status != "") s += "\n" + _builder.Status;
                if (mode == ScanMode.Measure && _measure != null && _measure.Status != "") s += "\n" + _measure.Status;
                _status.text = Wrap(LastLines(s, 3), 72);
            }

            // Pin and eyes
            if (_pinBtn != null)
            {
                _pinBtn.SetLabel(_place == Placement.Fixed ? "Fixed in room" : _place == Placement.Follow ? "Follows me" : "Handheld (left hand)");
                _pinBtn.SetIcon(_place == Placement.Fixed ? Icon.Pin : _place == Placement.Follow ? Icon.Follow : Icon.Handheld);
                _pinBtn.SetOn(_place != Placement.Fixed);
            }
            _filesBtn?.SetOn(_filesGroup.activeSelf);
            if (_layers != null)
            {
                Eye(_cloudEye, _layers.IsOn(LayerView.Layer.PointCloud));
                Eye(_meshEye, _layers.IsOn(LayerView.Layer.Mesh));
                Eye(_modelEye, _layers.IsOn(LayerView.Layer.Model));
            }
            if (_measure != null) Eye(_measureEye, _measure.Visible);

            switch (mode)
            {
                case ScanMode.PointCloud: RefreshPointCloud(); break;
                case ScanMode.Mesh: RefreshMesh(); break;
                case ScanMode.Model: RefreshModel(); break;
                case ScanMode.Measure: RefreshMeasure(); break;
            }
        }

        private static void Eye(HudButton b, bool on)
        {
            if (b == null) return;
            b.SetIcon(on ? Icon.Eye : Icon.EyeOff);
            b.SetOn(on);
        }

        private void RefreshPointCloud()
        {
            bool gunOn = _gun != null && _gun.Enabled;
            _rayGunBtn?.SetOn(gunOn);
            if (_scan != null)
            {
                _autoScanBtn?.SetOn(_scan.IsScanning);
                if (_densityBtn != null) { _densityBtn.SetLabel("Density " + _scan.DensityLabel); _densityBtn.SetValue(_scan.DensityLabel); }
            }
            if (_cloudInfo != null)
                _cloudInfo.text = (_scan != null ? $"{_scan.CellCount:N0} points, {_scan.PhotoCount} photos.\n" : "")
                    + "Auto scan (or X): captures everything you look at.\n"
                    + "Ray gun: A = spray, B = delete. Trigger fires. Right stick: left/right = square size,\n"
                    + "flick up/down = density.";
        }

        private void RefreshMesh()
        {
            bool live = MeshLayer.Live;
            _sprayMeshBtn?.SetOn(!live);
            _liveMeshBtn?.SetOn(live);
            _genMeshBtn?.SetOn(_mesh != null && _mesh.Building > 0 && _mesh.Waiting > 0);
            if (_meshInfo != null)
            {
                string st = _mesh != null ? _mesh.Status : "";
                if (_mesh != null && (_mesh.Building > 0 || _mesh.Waiting > 0)) st = $"Meshing... {_mesh.Waiting + _mesh.Building} piece(s) to go.";
                _meshInfo.text = (st != "" ? st + "\n" : "")
                    + (live ? "Point cloud spray meshing: the gun adds dots and meshes them as they come.\n"
                            : "Spray mesh: hold the trigger; mesh appears on the dots under the square,\nwith a photo taken as you spray. No new dots are added.\n")
                    + "Mesh is only made by these buttons, never by itself.";
            }
        }

        private void RefreshModel()
        {
            bool building = _builder != null && _builder.Active;
            bool tools = !building && !AiTab, ai = !building && AiTab;
            if (_buildGroup.activeSelf != building) _buildGroup.SetActive(building);
            if (_toolsGroup.activeSelf != tools) _toolsGroup.SetActive(tools);
            if (_aiGroup.activeSelf != ai) _aiGroup.SetActive(ai);
            if (building) _objEdit?.Off();
            _tapBtn?.SetOn(building);
            _wallsAutoBtn?.SetOn(_builder != null && _builder.Busy);
            _aiBtn?.SetOn(_ai != null && _ai.Enabled);
            _editTab?.SetOn(!AiTab);
            _aiTab?.SetOn(AiTab);
            if (ai) { RefreshAi(); return; }
            if (building)
            {
                bool openings = _builder.Current == RoomBuilderTool.Step.Openings;
                _doorBtn?.SetOn(openings && _builder.DoorNext);
                _windowBtn?.SetOn(openings && !_builder.DoorNext);
                bool finish = openings;
                _nextBtn?.SetLabel(finish ? "Finish" : _builder.Current == RoomBuilderTool.Step.Walls ? "Next: close the room" : "Next step (skip)");
                _nextBtn?.SetIcon(finish ? Icon.Finish : Icon.Next);
                if (_buildInfo != null) _buildInfo.text = Wrap(_builder.Status, 75);
                return;
            }

            bool shape = _objEdit != null && _objEdit.On;
            _selectBtn?.SetOn(!shape);
            _shapeBtn?.SetOn(shape);
            if (_objUndoBtn != null) _objUndoBtn.gameObject.SetActive(shape && _objEdit.CanUndo);
            if (_editor == null) return;
            bool sel = _editor.Selected != null;
            bool guess = sel && _editor.SelectedIsSuggestion;
            int waiting = _model2 != null ? _model2.SuggestionCount : 0;
            _keepBtn.gameObject.SetActive(guess || (!sel && waiting > 0));
            _keepBtn.SetLabel(guess ? "Keep (send it to Revit)" : $"Keep all guesses ({waiting})");
            _keepBtn.SetIcon(guess ? Icon.Keep : Icon.KeepAll);
            _keepBtn.SetValue(guess ? "" : waiting.ToString());
            _typeBtn.gameObject.SetActive(sel && _editor.SelectedHasType);
            _copyBtn.gameObject.SetActive(sel && _editor.SelectedHasType);
            _deleteBtn.gameObject.SetActive(sel);
            if (_editInfo != null)
                _editInfo.text = shape && !sel ? "Edit shape (B): point at a corner, edge or face, hold the trigger and drag. Y = undo."
                    : sel ? _editor.Describe() + "\nHold grip: move (twist wrist to turn).  Stick: resize.  Trigger on empty space: done."
                    : waiting > 0 ? $"{waiting} guess(es) in grey. Select one: Keep sends it to Revit, Delete drops it."
                    : "Select (A): point at a wall, door, window or furniture and pull the trigger; grip moves it.";
            if (_editInfo != null) _editInfo.text = Wrap(_editInfo.text, 80);
        }

        private void RefreshAi()
        {
            if (_ai == null) return;
            _aiScanBtn?.SetOn(_ai.Enabled);
            _aiScanBtn?.SetLabel(_ai.Enabled ? "Scanning (press to pause)" : "Start scanning");
            int guesses = _ai.GuessCount;
            _aiKeepAllBtn?.SetLabel($"Keep all guesses ({guesses})");
            var lines = _ai.FoundLines(_aiRows.Length);
            for (int i = 0; i < _aiRows.Length; i++) _aiRows[i].text = i < lines.Count ? lines[i] : (i == 0 ? "Nothing yet: look slowly around the room." : "");
            if (_aiInfo != null)
                _aiInfo.text = Wrap("Point the laser at a glowing guess: A = Keep (goes to Revit), B = Delete. "
                                    + "Trigger selects it as usual; grip moves it, stick resizes it. Blue labels (doors, sockets...) are not sent to Revit.", 85);
        }

        private void RefreshMeasure()
        {
            if (_measure == null) return;
            _lengthBtn?.SetOn(_measure.Tool == MeasureTool.Kind.Length);
            _areaBtn?.SetOn(_measure.Tool == MeasureTool.Kind.Area);
            _volumeBtn?.SetOn(_measure.Tool == MeasureTool.Kind.Volume);
            _measureStateBtn?.SetOn(_measure.Mode == MeasureTool.State.Measure);
            _measureEditBtn?.SetOn(_measure.Mode == MeasureTool.State.Edit);
            _unitsBtn?.SetLabel("Units: " + _measure.UnitLabel);
            _measureDelBtn?.gameObject.SetActive(_measure.HasSelection);
            for (int i = 0; i < _listBtns.Length; i++)
            {
                int k = ListIndex(i);
                bool has = k < _measure.Count;
                _listBtns[i].gameObject.SetActive(has);
                if (!has) continue;
                _listBtns[i].SetLabel(_measure.Line(k));
                _listBtns[i].SetOn(k == _measure.SelectedIndex);
            }
            if (_measureInfo != null)
                _measureInfo.text = (_measure.Count == 0 ? "No measurements yet.  " : _measure.Count > 4 ? $"Newest 4 of {_measure.Count}.  " : "")
                    + Wrap(_measure.Describe(), 90) + "\nA = Measure, B = Edit, X = screenshot.";
        }

        private static string LastLines(string s, int n)
        {
            var lines = s.Trim('\n').Split('\n');
            if (lines.Length <= n) return string.Join("\n", lines);
            return string.Join("\n", lines, lines.Length - n, n);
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
            if (overUi && _place != Placement.Handheld && (grip || (click && (hitBtn == null || hitBtn == _handle))))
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
            if (hitBtn == _corner && click && _place != Placement.Handheld)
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

            if (modelMode && _objEdit != null && _objEdit.On && !(_builder != null && _builder.Active) && !(XrPointer.GripDown || _editor.IsGrabbing))
            {
                float? oe = _objEdit.HandlePointer(ray, overUi);
                if (oe.HasValue) dist = oe.Value;
            }
            else if (modelMode && _builder != null && _builder.Active)
            {
                float? b = _builder.HandlePointer(ray, overUi);
                if (b.HasValue) dist = b.Value;
            }
            else if (modelMode)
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
            float depth = -local.z * _panel.localScale.x; // metres in front of the menu (front = towards you)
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
            if ((XrPointer.TriggerDown || XrPointer.GripDown) && btn == null && slider == null && !_touching && _place != Placement.Handheld)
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
            ApplyScale();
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
            _hoverSince = Time.time;
            if (_tip != null) _tip.SetActive(false);
        }

        /// <summary>Point at an icon for a second: its name shows above it.</summary>
        private void UpdateTooltip()
        {
            if (_tip == null)
            {
                _tip = Quad(_panel, "Tooltip", new Vector2(0.1f, 0.03f), Vector3.zero, new Color(0.05f, 0.05f, 0.07f, 0.95f), 0.012f);
                _tipText = Text(_tip.transform, "", new Vector3(0, 0, -0.001f), 0.0011f, TextColor, TextAnchor.MiddleCenter, FontStyle.Normal);
                _tip.SetActive(false);
            }
            bool show = _hover != null && _hover.Tooltip != null && Time.time - _hoverSince > 1f && _hover.gameObject.activeInHierarchy;
            if (!show) { if (_tip.activeSelf) _tip.SetActive(false); return; }
            float w = Mathf.Clamp(_hover.Tooltip.Length * 0.0068f + 0.02f, 0.05f, PanelW);
            Vector3 local = _panel.InverseTransformPoint(_hover.transform.position);
            float h = _hover.transform.lossyScale.y / Mathf.Max(_panel.lossyScale.y, 1e-4f);
            float x = Mathf.Clamp(local.x, -PanelW / 2 + w / 2, PanelW / 2 - w / 2);
            _tip.transform.localPosition = new Vector3(x, local.y + h / 2 + 0.02f, -0.006f);
            _tip.transform.localScale = new Vector3(w, 0.03f, 1);
            _tipText.transform.localScale = new Vector3(1f / w, 1f / 0.03f, 1f);
            _tipText.text = _hover.Tooltip;
            if (!_tip.activeSelf) _tip.SetActive(true);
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
        public void SetLabel(string s)
        {
            if (_icon != null)
            {
                Tooltip = s;
                if (_text != null && _text.text != s) _text.text = s;
                return;
            }
            if (_label != null && _label.text != s) _label.text = s;
        }

        // Icon buttons
        private TextMesh _icon, _value;
        private float _w;
        /// <summary>Name shown when you point at the icon for a second (null: a text button).</summary>
        public string Tooltip { get; private set; }

        private TextMesh _text; // the name beside the icon on wide buttons

        public void InitIcon(TextMesh icon, TextMesh value, string name, float w, TextMesh text = null)
        {
            _icon = icon; _value = value; Tooltip = name; _w = w; _text = text;
        }

        public void SetIcon(char glyph)
        {
            if (_icon != null && (_icon.text.Length != 1 || _icon.text[0] != glyph)) _icon.text = glyph.ToString();
        }

        /// <summary>A short value next to the icon (density, units, count); empty: icon only.</summary>
        public void SetValue(string v)
        {
            if (_value == null || _value.text == v) return;
            _value.text = v;
            var p = _icon.transform.localPosition;
            _icon.transform.localPosition = new Vector3(string.IsNullOrEmpty(v) ? 0 : -0.25f, p.y, p.z);
        }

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
