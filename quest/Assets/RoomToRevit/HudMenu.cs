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
        const string HandScaleKey = "r2r_menu_hand_scale";
        private float _handScale = 0.55f;  // handheld menu size, resized on its own
        private float CurScale => _place == Placement.Handheld ? _handScale : _scale;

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
        // Mesh
        private HudButton _sprayMeshBtn, _liveMeshBtn, _genMeshBtn;
        // 3D modeling: three tabs, Manual | Auto | Edit
        private RoomBuilderTool _builder;
        private ObjectEditTool _objEdit;
        private ObjectDetector _ai;
        private ToolWheel _wheel;
        public enum ModelTab { Manual, Auto, Edit }
        /// <summary>Which 3D modeling tab is open.</summary>
        public static ModelTab Tab { get; private set; } = ModelTab.Manual;
        /// <summary>3D modeling is on its Auto tab: A keeps / B deletes the guess under the laser, guesses show their labels.</summary>
        public static bool AiTab => RoomModel.Mode == ScanMode.Model && Tab == ModelTab.Auto;
        private HudButton _manualTabBtn, _autoTabBtn, _editTabBtn;
        private GameObject _manualGroup, _autoGroup, _editGroup, _tapGroup;
        // Manual
        private HudButton _boxBtn, _tapBtn, _doorBtn, _windowBtn, _quickBtn, _cornersBtn, _nextBtn, _manualUndoBtn;
        private HudButton _floorFlatBtn, _floorLevelsBtn, _ceilFlatBtn, _ceilLevelsBtn;
        private static readonly float[] ThickChoices = { 0.10f, 0.15f, 0.20f, 0.25f, 0.30f };
        private readonly HudButton[] _thickBtns = new HudButton[5];
        private TextMesh _stepLine, _thickLabel;
        // Auto
        private HudButton _autoHaveBtn, _autoAddBtn, _aiKeepAllBtn;
        private readonly TextMesh[] _aiRows = new TextMesh[4];
        // Edit
        private readonly HudButton[] _toolBtns = new HudButton[4];
        private HudButton _editUndoBtn, _redoBtn, _editDeleteBtn, _keepBtn, _typeBtn, _copyBtn;
        private TextMesh _selText;
        private bool _flickLatch;
        // The orange box: what to do now, in every mode, in the same spot above the bottom buttons
        static readonly Color HintBg = new Color(0.30f, 0.19f, 0.06f, 0.95f);
        static readonly Color HintText = new Color(1f, 0.62f, 0.15f, 1f);
        const float HintY = -0.205f, HintH = 0.044f, BottomY = -0.25f, BottomH = 0.032f;
        private TextMesh _hintTitle, _hintBody;

        // Draw box: tap a base and a top like Measure > Volume; it becomes an object you can type, move and send.
        private bool DrawingBox => _measure != null && _measure.BoxActive;

        private void StartDrawBox()
        {
            if (_measure == null) return;
            _objEdit?.Off();
            _editor?.Deselect();
            _measure.StartBox((pts, up, h) =>
            {
                string id = _model2?.AddDrawnBox(pts, up, h);
                XrPointer.Buzz(0.4f);
                if (id != null) { _measure.StopBox(); _editor?.Select(id); }
            });
        }

        private void StopDrawBox() => _measure?.StopBox();
        // Measure
        private MeasureTool _measure;
        private HudButton _lengthBtn, _areaBtn, _volumeBtn, _measureStateBtn, _measureEditBtn, _unitsBtn, _measureDelBtn;
        private readonly HudButton[] _listBtns = new HudButton[3];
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
            _wheel = gameObject.AddComponent<ToolWheel>();
            _scale = Mathf.Clamp(PlayerPrefs.GetFloat(ScaleKey, 1f), MinScale, MaxScale);
            _place = (Placement)Mathf.Clamp(PlayerPrefs.GetInt(PlaceKey, 0), 0, 2);
            _handScale = Mathf.Clamp(PlayerPrefs.GetFloat(HandScaleKey, 0.55f), 0.3f, 1.5f);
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

            // The orange instruction box, the same in every mode
            Quad(_content, "Instructions", new Vector2(PanelW - 0.05f, HintH), new Vector3(0, HintY, -0.0015f), HintBg, 0.008f);
            _hintTitle = Text(_content, "", new Vector3(-PanelW / 2 + 0.035f, HintY + HintH / 2 - 0.006f, -0.002f), 0.0011f, HintText, TextAnchor.UpperLeft, FontStyle.Bold);
            _hintBody = Text(_content, "", new Vector3(-PanelW / 2 + 0.035f, HintY - 0.004f, -0.002f), 0.0009f, HintText, TextAnchor.UpperLeft, FontStyle.Normal);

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
        }

        // 3D modeling rows (under the mode and eye rows): tabs, a title, two rows of tools, then per tab.
        const float MTabs = 0.085f, MSec = 0.035f, MR1 = -0.005f, MR2 = -0.062f;

        private void BuildModel()
        {
            _modelGroup = Group("3D modeling buttons");
            var g = _modelGroup.transform;
            _manualTabBtn = Button(g, "Manual", Col(0, 3), MTabs, ColW(3), 0.034f, () => SetTab(ModelTab.Manual), withText: true);
            _autoTabBtn = Button(g, "Auto", Col(1, 3), MTabs, ColW(3), 0.034f, () => SetTab(ModelTab.Auto), withText: true);
            _editTabBtn = Button(g, "Edit", Col(2, 3), MTabs, ColW(3), 0.034f, () => SetTab(ModelTab.Edit), withText: true);
            BuildManual(g);
            BuildAuto(g);
            BuildEdit(g);
        }

        private void BuildManual(Transform g)
        {
            _manualGroup = new GameObject("Manual"); _manualGroup.transform.SetParent(g, false);
            var m = _manualGroup.transform;
            Section(m, "MANUAL: build it yourself", MSec);
            _boxBtn = Button(m, "Draw box", Col(0, 2), MR1, ColW(2), 0.05f, () =>
            {
                if (DrawingBox) { StopDrawBox(); return; }
                _builder?.Cancel(); StartDrawBox();
            }, withText: true);
            _tapBtn = Button(m, "Tap walls", Col(1, 2), MR1, ColW(2), 0.05f, () =>
            {
                StopDrawBox();
                if (_builder == null) return;
                if (_builder.Active && !_builder.OpeningsOnly) _builder.Cancel(); else _builder.StartTap();
            }, withText: true);
            _doorBtn = Button(m, "Door", Col(0, 4), MR2, ColW(4), 0.04f, () => { StopDrawBox(); _builder?.StartOpenings(true); }, withText: true);
            _windowBtn = Button(m, "Window", Col(1, 4), MR2, ColW(4), 0.04f, () => { StopDrawBox(); _builder?.StartOpenings(false); }, withText: true);
            _quickBtn = Button(m, "Quick (1 tap)", Col(2, 4), MR2, ColW(4), 0.04f, () => { if (_builder != null) _builder.CornersMode = false; }, withText: true);
            _cornersBtn = Button(m, "Corners (3-4)", Col(3, 4), MR2, ColW(4), 0.04f, () => { if (_builder != null) _builder.CornersMode = true; }, withText: true);

            // Tap walls only: the steps, floor / ceiling options and wall thickness.
            _tapGroup = new GameObject("Tap walls"); _tapGroup.transform.SetParent(m, false);
            var t = _tapGroup.transform;
            float left = -PanelW / 2 + 0.025f;
            _stepLine = Text(t, "", new Vector3(left, -0.113f, -0.001f), 0.0010f, SubTextColor, TextAnchor.MiddleLeft, FontStyle.Normal);
            _stepLine.richText = true;
            const float cy = -0.142f, ch = 0.022f, cw = 0.05f;
            Text(t, "Floor:", new Vector3(left, cy, -0.001f), 0.0010f, SubTextColor, TextAnchor.MiddleLeft, FontStyle.Bold);
            _floorFlatBtn = Button(t, "Flat", -0.145f, cy, cw, ch, () => { if (_builder != null) _builder.FloorLevels = false; });
            _floorLevelsBtn = Button(t, "Levels", -0.09f, cy, cw, ch, () => { if (_builder != null) _builder.FloorLevels = true; });
            Text(t, "Ceiling:", new Vector3(-0.005f, cy, -0.001f), 0.0010f, SubTextColor, TextAnchor.MiddleLeft, FontStyle.Bold);
            _ceilFlatBtn = Button(t, "Flat", 0.075f, cy, cw, ch, () => { if (_builder != null) _builder.CeilingLevels = false; });
            _ceilLevelsBtn = Button(t, "Levels", 0.13f, cy, cw, ch, () => { if (_builder != null) _builder.CeilingLevels = true; });
            const float ty = -0.171f;
            _thickLabel = Text(t, "Wall thickness:", new Vector3(left, ty, -0.001f), 0.0010f, SubTextColor, TextAnchor.MiddleLeft, FontStyle.Bold);
            for (int i = 0; i < ThickChoices.Length; i++)
            {
                float v = ThickChoices[i];
                _thickBtns[i] = Button(t, $"{v * 100:0} cm", -0.095f + i * 0.055f, ty, cw, ch, () => { if (_builder != null) _builder.Thickness = v; });
            }

            _nextBtn = Button(m, "Next", Col(0, 4), BottomY, ColW(4), BottomH, () => _builder?.Next(), withText: true, color: OnColor);
            _manualUndoBtn = Button(m, "Undo", Col(1, 4), BottomY, ColW(4), BottomH, () =>
            {
                if (_builder != null && _builder.Active) _builder.Undo();
                else _model2?.Undo();
            }, withText: true);
            Button(m, "Start over", Col(3, 4), BottomY, ColW(4), BottomH,
                () => Confirm("Start over?\nAll walls, doors, windows and furniture are removed. The dots stay.", "Start over", () =>
                {
                    _builder?.Cancel(); _ai?.Forget(); StopDrawBox();
                    var rm = _model2;
                    if (rm != null) { rm.Remember(); rm.Clear(); }
                }), withText: true, color: DangerColor);
        }

        private void BuildAuto(Transform g)
        {
            _autoGroup = new GameObject("Auto"); _autoGroup.transform.SetParent(g, false);
            var a = _autoGroup.transform;
            Section(a, "AUTO: the app finds walls and objects", MSec);
            _autoHaveBtn = Button(a, "Auto scan (dots I have)", Col(0, 2), MR1, ColW(2), 0.05f, () =>
            {
                if (_ai == null || _builder == null) return;
                if (_ai.Enabled && !_builder.Active) { _ai.StopScan(); return; }   // finish: place the guesses
                _builder.Cancel();
                _ai.SetAddDots(false);
                _builder.RunAuto();                       // walls, doors, windows from the dots
                _ai.StartScan(float.PositiveInfinity);    // furniture: look around, press again to finish
            }, withText: true);
            _autoAddBtn = Button(a, "Add dots + auto scan", Col(1, 2), MR1, ColW(2), 0.05f, () =>
            {
                if (_builder == null) return;
                if (_builder.Current != RoomBuilderTool.Step.FullScan) { _ai?.SetAddDots(true); _builder.FullAuto(); }
                else { _builder.Next(); _ai?.SetAddDots(false); }  // stop scanning, then find walls and objects
            }, withText: true);
            _aiKeepAllBtn = Button(a, "Keep all", Col(0, 2), MR2 - 0.003f, ColW(2), 0.045f, () => { _model2?.Remember(); _model2?.KeepAll(); }, withText: true);
            Button(a, "Delete all guesses", Col(1, 2), MR2 - 0.003f, ColW(2), 0.045f,
                () => Confirm("Delete all guesses?\nGrey walls, doors, windows and furniture are removed. Kept ones stay.", "Delete all", () =>
                {
                    var rm = _model2;
                    rm?.Remember();
                    _ai?.DeleteAllGuesses();
                    if (rm?.Data != null) foreach (var id in rm.AllIds()) if (rm.IsSuggested(id)) rm.Delete(id);
                }), withText: true, color: DangerColor);
            float y = -0.105f;
            Section(a, "FOUND", y);
            for (int i = 0; i < _aiRows.Length; i++)
                _aiRows[i] = Text(a, "", new Vector3(-PanelW / 2 + 0.03f, y - 0.02f - i * 0.0165f, -0.001f), 0.0010f, TextColor, TextAnchor.MiddleLeft, FontStyle.Normal);
            _autoGroup.SetActive(false);
        }

        private void BuildEdit(Transform g)
        {
            _editGroup = new GameObject("Edit"); _editGroup.transform.SetParent(g, false);
            var e = _editGroup.transform;
            Section(e, "EDIT: laser gun on the right controller", MSec);
            for (int i = 0; i < 4; i++)
            {
                var tool = (ObjectEditTool.Tool)i;
                float y = i < 2 ? MR1 : MR2 - 0.003f;
                _toolBtns[i] = Button(e, ObjectEditTool.ToolNames[i], Col(i % 2, 2), y, ColW(2), i < 2 ? 0.05f : 0.045f, () => { if (_objEdit != null) _objEdit.Current = tool; }, withText: true);
            }
            const float ry = -0.118f, rh = 0.04f;
            _editUndoBtn = Button(e, "Undo", Col(0, 3), ry, ColW(3), rh, () => _objEdit?.Undo(), withText: true);
            _redoBtn = Button(e, "Redo", Col(1, 3), ry, ColW(3), rh, () => _objEdit?.Redo(), withText: true);
            _editDeleteBtn = Button(e, "Delete", Col(2, 3), ry, ColW(3), rh, () =>
            {
                string id = _editor?.Selected;
                if (id == null || _model2 == null) return;
                _editor.Deselect(); _model2.Delete(id);
            }, withText: true, color: DangerColor);
            const float sy = -0.163f;
            _selText = Text(e, "", new Vector3(-PanelW / 2 + 0.025f, sy, -0.001f), 0.0010f, TextColor, TextAnchor.MiddleLeft, FontStyle.Normal);
            float bx = PanelW / 2 - 0.025f - 0.02f;
            _copyBtn = Button(e, "Copy", bx, sy, 0.034f, 0.026f, () =>
            {
                _model2?.Remember();
                var id = _model2?.Duplicate(_editor?.Selected);
                if (id != null) _editor?.Select(id);
            });
            _typeBtn = Button(e, "Change type", bx - 0.042f, sy, 0.034f, 0.026f, () => { _model2?.Remember(); _editor?.ChangeType(); });
            _keepBtn = Button(e, "Keep", bx - 0.084f, sy, 0.034f, 0.026f, () => { _model2?.Remember(); _editor?.KeepSelected(); }, color: OnColor);
            _editGroup.SetActive(false);
        }

        /// <summary>Switch 3D modeling between its Manual, Auto and Edit tabs.</summary>
        private void SetTab(ModelTab tab)
        {
            if (RoomModel.Mode != ScanMode.Model) SetMode(ScanMode.Model);
            if (Tab == tab) return;
            bool wasAuto = Tab == ModelTab.Auto;
            Tab = tab;
            StopDrawBox();
            _wheel?.Close();
            if (tab != ModelTab.Manual && _builder != null && _builder.Active && _builder.Current != RoomBuilderTool.Step.FullScan) _builder.Cancel();
            if (tab == ModelTab.Edit) { if (_objEdit != null && !_objEdit.On) _objEdit.Toggle(); }
            else _objEdit?.Off();
            if (wasAuto && _ai != null && _ai.Enabled && (_builder == null || _builder.Current != RoomBuilderTool.Step.FullScan)) _ai.StopScan();
            _editor?.Deselect();
            _ai?.SetLabelsVisible(tab == ModelTab.Auto);
            _editor?.Repaint();
        }

        /// <summary>The orange box: a bold first line, then up to two lines of detail.</summary>
        private void Hint(string title, string body = "")
        {
            if (_hintTitle == null) return;
            string t = LastLines(Wrap(title ?? "", 66), 2);
            int tl = t.Split('\n').Length;
            _hintTitle.text = t;
            _hintBody.text = string.IsNullOrEmpty(body) ? "" : FirstLines(Wrap(body, 88), tl > 1 ? 1 : 2);
            var p = _hintBody.transform.localPosition;
            p.y = HintY + HintH / 2 - 0.006f - tl * 0.0125f;
            _hintBody.transform.localPosition = p;
        }

        /// <summary>A status with several lines: the first is the title, the rest the detail.</summary>
        private void HintFrom(string status, string extra = "")
        {
            status = (status ?? "").Trim('\n');
            int nl = status.IndexOf('\n');
            string title = nl < 0 ? status : status.Substring(0, nl);
            string body = nl < 0 ? "" : status.Substring(nl + 1).Replace('\n', ' ');
            if (extra != "") body = body == "" ? extra : body + "  " + extra;
            Hint(title, body);
        }

        private static string FirstLines(string s, int n)
        {
            var lines = s.Split('\n');
            return lines.Length <= n ? s : string.Join("\n", lines, 0, n);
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
                _listBtns[i] = Button(g, "List " + i, 0, y - 0.025f - i * 0.024f, PanelW - 0.05f, 0.021f, () => _measure?.SelectIndex(ListIndex(k)));
            }
        }

        /// <summary>The list shows the newest 3 measurements.</summary>
        private int ListIndex(int row) => Mathf.Max(0, (_measure?.Count ?? 0) - _listBtns.Length) + row;

        // Files: main page (4 buttons), a file chooser (Link to Revit / Open files) and a keyboard (name for Save / Export).
        private GameObject _filesMain, _filesPick, _filesKeys;
        private TextMesh _filesStatus, _pickTitle, _keysTitle, _keysField, _pickPage;
        private readonly HudButton[] _pickRows = new HudButton[5];
        private List<RoomScanSender.SavedFile> _pickFiles = new List<RoomScanSender.SavedFile>();
        private int _pickStart;
        private bool _pickForLink;
        private string _typed = "";
        private Action<string> _keysDone;

        private void BuildFiles()
        {
            _filesGroup = Group("Files");
            var g = _filesGroup.transform;
            float top = 0.205f, bottom = -PanelH / 2 + 0.055f;
            Quad(g, "Files background", new Vector2(PanelW - 0.03f, top - bottom), new Vector3(0, (top + bottom) / 2, -0.0015f), OverlayColor, 0.012f);
            Text(g, "FILES", new Vector3(-PanelW / 2 + 0.03f, top - 0.025f, -0.003f), 0.0012f, TextColor, TextAnchor.MiddleLeft, FontStyle.Bold);
            Button(g, "Close", PanelW / 2 - 0.045f, top - 0.025f, 0.03f, 0.03f, () => ShowFiles(false), round: true);
            // What happened (saving, linking...) shows here, inside the Files menu.
            _filesStatus = Text(g, "", new Vector3(-PanelW / 2 + 0.03f, bottom + 0.05f, -0.003f), 0.0009f, HintText, TextAnchor.UpperLeft, FontStyle.Normal);

            // Main page
            _filesMain = new GameObject("Files main"); _filesMain.transform.SetParent(g, false);
            var m = _filesMain.transform;
            float h = 0.075f, y1 = top - 0.1f, y2 = y1 - h - 0.015f;
            Button(m, "Link to Revit", Col(0, 2), y1, ColW(2), h, () => ShowPicker(true), withText: true, color: OnColor);
            Button(m, "Save on headset", Col(1, 2), y1, ColW(2), h, () => ShowKeyboard("Save on headset: type a name", n => _sender?.SaveAs(n)), withText: true);
            Button(m, "Export as Revit", Col(0, 2), y2, ColW(2), h, () => ShowKeyboard("Export as Revit: type a name", n => _sender?.ExportAsRevit(n)), withText: true);
            Button(m, "Open files", Col(1, 2), y2, ColW(2), h, () => ShowPicker(false), withText: true);
            Button(m, "Quit app", PanelW / 2 - 0.025f - 0.06f, bottom + 0.075f, 0.11f, 0.032f,
                () => Confirm("Quit Room to Revit?\nAnything not saved (Files > Save on headset) is lost.", "Quit", () =>
                {
                    Application.Quit();
                }), withText: true, color: DangerColor);
            Text(m, "Link to Revit: choose the current room or a file saved on the headset; Revit (Live Link)\nbuilds it. Save keeps the model, dots and photos under your name. Export as Revit\nmakes a .r2rscan for Revit's Import Scan File (+ OBJ mesh, PLY dots) in the exports folder.",
                new Vector3(-PanelW / 2 + 0.03f, y2 - h / 2 - 0.02f, -0.003f), 0.0008f, SubTextColor, TextAnchor.UpperLeft, FontStyle.Normal);

            // File chooser
            _filesPick = new GameObject("Files chooser"); _filesPick.transform.SetParent(g, false);
            var p = _filesPick.transform;
            _pickTitle = Text(p, "", new Vector3(-PanelW / 2 + 0.03f, top - 0.06f, -0.003f), 0.0010f, SubTextColor, TextAnchor.MiddleLeft, FontStyle.Bold);
            for (int i = 0; i < _pickRows.Length; i++)
            {
                int k = i;
                _pickRows[i] = Button(p, "Row " + i, 0, top - 0.09f - i * 0.036f, PanelW - 0.07f, 0.031f, () => PickRow(k));
            }
            float py = top - 0.09f - _pickRows.Length * 0.036f;
            Button(p, "< Back", Col(0, 4), py, ColW(4), 0.03f, () => ShowFilesPage(_filesMain));
            Button(p, "Newer", Col(1, 4), py, ColW(4), 0.03f, () => { _pickStart = Mathf.Max(0, _pickStart - PickPerPage); FillPicker(); });
            Button(p, "Older", Col(2, 4), py, ColW(4), 0.03f, () => { if (_pickStart + PickPerPage < PickTotal) _pickStart += PickPerPage; FillPicker(); });
            _pickPage = Text(p, "", new Vector3(Col(3, 4), py, -0.003f), 0.0009f, SubTextColor, TextAnchor.MiddleCenter, FontStyle.Normal);

            // Keyboard
            _filesKeys = new GameObject("Files keyboard"); _filesKeys.transform.SetParent(g, false);
            var k2 = _filesKeys.transform;
            _keysTitle = Text(k2, "", new Vector3(-PanelW / 2 + 0.03f, top - 0.055f, -0.003f), 0.0010f, SubTextColor, TextAnchor.MiddleLeft, FontStyle.Bold);
            Quad(k2, "Name field", new Vector2(PanelW - 0.07f, 0.034f), new Vector3(0, top - 0.088f, -0.002f), ButtonColor, 0.008f);
            _keysField = Text(k2, "", new Vector3(-PanelW / 2 + 0.045f, top - 0.088f, -0.004f), 0.0013f, TextColor, TextAnchor.MiddleLeft, FontStyle.Normal);
            string[] rows = { "1234567890", "qwertyuiop", "asdfghjkl-", "zxcvbnm_" };
            for (int r = 0; r < rows.Length; r++)
                for (int c = 0; c < rows[r].Length; c++)
                {
                    char ch = rows[r][c];
                    Button(k2, ch.ToString(), Col(c, 10), top - 0.135f - r * 0.04f, ColW(10), 0.034f, () => Type(ch));
                }
            float ky = top - 0.135f - 3 * 0.04f;
            Button(k2, "<-", (Col(8, 10) + Col(9, 10)) / 2, ky, ColW(10) * 2 + 0.01f, 0.034f, () => { if (_typed.Length > 0) _typed = _typed.Substring(0, _typed.Length - 1); });
            ky -= 0.045f;
            // The voice key only shows when the offline voice model is in the app.
            bool voice = Resources.Load<TextAsset>("Whisper/vocab") != null;
            int kn = voice ? 5 : 4, ki = 0;
            Button(k2, "Cancel", Col(ki++, kn), ky, ColW(kn), 0.036f, () => { _voice?.Cancel(); ShowFilesPage(_filesMain); });
            if (voice) _voiceBtn = Button(k2, "Voice typing", Col(ki++, kn), ky, ColW(kn), 0.036f, VoiceKey, withText: true);
            Button(k2, "space", Col(ki++, kn), ky, ColW(kn), 0.036f, () => Type(' '));
            Button(k2, "Clear", Col(ki++, kn), ky, ColW(kn), 0.036f, () => _typed = "");
            Button(k2, "OK", Col(ki++, kn), ky, ColW(kn), 0.036f, () =>
            {
                _voice?.Cancel();
                var done = _keysDone; _keysDone = null;
                ShowFilesPage(_filesMain);
                done?.Invoke(_typed);
            }, color: OnColor);

            ShowFilesPage(_filesMain);
            _filesGroup.SetActive(false);
        }

        const int PickPerPage = 5;
        private int PickTotal => _pickFiles.Count + (_pickForLink ? 1 : 0);

        private void ShowFilesPage(GameObject page)
        {
            _filesMain.SetActive(page == _filesMain);
            _filesPick.SetActive(page == _filesPick);
            _filesKeys.SetActive(page == _filesKeys);
        }

        private void Type(char c) { if (_typed.Length < 40) _typed += c; }

        // Voice typing: press once to talk, again to stop; the words are typed into the name (offline, on the headset).
        private VoiceTyper _voice;
        private HudButton _voiceBtn;
        private string _defaultName = "";

        private void VoiceKey()
        {
            if (_voice == null) _voice = gameObject.AddComponent<VoiceTyper>();
            _voice.Toggle(words =>
            {
                string name = SpokenName(words);
                if (name.Length == 0) return;
                // The suggested name is replaced; anything you typed yourself is kept and the words go after it.
                _typed = _typed == _defaultName || _typed.Length == 0 ? name : _typed + "_" + name;
                if (_typed.Length > 40) _typed = _typed.Substring(0, 40);
            });
        }

        /// <summary>"Living room, one." -> "living_room_1": only keys the keyboard has.</summary>
        private static string SpokenName(string words)
        {
            string[] numbers = { "zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten" };
            var parts = new List<string>();
            foreach (var w in words.ToLowerInvariant().Split(new[] { ' ', ',', '.', '!', '?', ';', ':' }, StringSplitOptions.RemoveEmptyEntries))
            {
                int n = Array.IndexOf(numbers, w);
                var clean = new System.Text.StringBuilder();
                foreach (char c in n >= 0 ? n.ToString() : w)
                    if ((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '-' || c == '_') clean.Append(c);
                if (clean.Length > 0) parts.Add(clean.ToString());
            }
            return string.Join("_", parts);
        }

        private void UpdateVoiceKey()
        {
            if (_voiceBtn == null) { _keysTitle.text = _keysTitleBase; return; }
            var st = _voice != null ? _voice.Now : VoiceTyper.State.Idle;
            _voiceBtn.SetOn(st == VoiceTyper.State.Listening);
            _voiceBtn.SetLabel(st == VoiceTyper.State.Listening ? $"Stop ({VoiceTyper.MaxSeconds - _voice.ListenedSeconds:0})"
                : st == VoiceTyper.State.Working ? "Typing..." : "Voice typing");
            string extra = _voice != null && _voice.Status.Length > 0 ? "   " + _voice.Status : "";
            _keysTitle.text = _keysTitleBase + extra;
        }

        private string _keysTitleBase = "";

        private void ShowKeyboard(string title, Action<string> done)
        {
            _keysTitle.text = _keysTitleBase = title;
            _typed = _defaultName = RoomScanSender.DefaultName();
            _keysDone = done;
            ShowFilesPage(_filesKeys);
        }

        private void ShowPicker(bool forLink)
        {
            _pickForLink = forLink;
            _pickTitle.text = forLink ? "LINK TO REVIT: choose what to send" : "OPEN FILES: choose a file saved on the headset";
            _pickFiles = RoomScanSender.SavedFiles();
            _pickStart = 0;
            FillPicker();
            ShowFilesPage(_filesPick);
        }

        private void FillPicker()
        {
            for (int i = 0; i < _pickRows.Length; i++)
            {
                int k = _pickStart + i;
                bool has = k < PickTotal;
                _pickRows[i].gameObject.SetActive(has);
                if (!has) continue;
                if (_pickForLink && k == 0) { _pickRows[i].SetLabel("Current room (what you see now, not saved)"); continue; }
                var f = _pickFiles[k - (_pickForLink ? 1 : 0)];
                _pickRows[i].SetLabel($"{f.Name}     {f.When:yyyy-MM-dd HH:mm}     {f.Bytes / 1048576f:0.0} MB");
            }
            int pages = Mathf.Max(1, (PickTotal + PickPerPage - 1) / PickPerPage);
            _pickPage.text = PickTotal == 0 ? "No saved files" : $"Page {_pickStart / PickPerPage + 1} of {pages}";
        }

        private void PickRow(int row)
        {
            int k = _pickStart + row;
            string file = _pickForLink && k == 0 ? null : _pickFiles[k - (_pickForLink ? 1 : 0)].Path;
            ShowFilesPage(_filesMain);
            if (_pickForLink) _sender?.LinkToRevit(file);
            else _sender?.OpenFile(file);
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
            if (_filesMain != null) ShowFilesPage(_filesMain);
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
            if (hasIcon && withText) b.TextRoom = (0.5f - (-0.5f + (0.012f + glyphs.Length * Mathf.Min(h, 0.05f) * 0.32f) / w + glyphs.Length * Mathf.Min(h, 0.05f) * 0.32f / w)) * w * 0.92f;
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
            if (!model)
            {
                _editor?.Deselect(); StopDrawBox(); _wheel?.Close();
                if (_builder != null && _builder.Active && _builder.Current != RoomBuilderTool.Step.FullScan) _builder.Cancel();
                _objEdit?.Off();
                if (_ai != null && _ai.Enabled && (_builder == null || _builder.Current != RoomBuilderTool.Step.FullScan)) _ai.StopScan();
            }
            else if (Tab == ModelTab.Edit && _objEdit != null && !_objEdit.On) _objEdit.Toggle();
            _ai?.SetLabelsVisible(AiTab);
            _editor?.Repaint();
            if (!cloud) _scan?.Pause();
            if (model && _layers != null && !_layers.IsOn(LayerView.Layer.Model)) _layers.SetModel(true);
            if (cloud && _layers != null && !_layers.IsOn(LayerView.Layer.PointCloud)) _layers.SetPointCloud(true);
            if (mesh && _mesh != null && !_mesh.Visible) _mesh.SetVisible(true);
        }

        /// <summary>A / B on the right controller, by mode (X and Y are handled by their tools).</summary>
        private void ControllerButtons()
        {
            if (RoomModel.Mode == ScanMode.Model) { ModelButtons(); return; }
            bool a = OVRInput.GetDown(OVRInput.RawButton.A), b = OVRInput.GetDown(OVRInput.RawButton.B);
            if (!a && !b) return;
            switch (RoomModel.Mode)
            {
                case ScanMode.PointCloud:
                    _gun?.SetErase(b);
                    break;
                case ScanMode.Measure:
                    _measure?.SetState(a ? MeasureTool.State.Measure : MeasureTool.State.Edit);
                    XrPointer.Buzz(0.2f);
                    break;
            }
        }

        /// <summary>3D modeling: B deletes what the laser points at (all tabs). Auto: A keeps it.
        /// Edit: hold A for the tool wheel; stick left / right = undo / redo.</summary>
        private void ModelButtons()
        {
            if (_model2 == null) return;
            bool busy = DrawingBox || (_builder != null && _builder.Active && _builder.Current != RoomBuilderTool.Step.FullScan);
            bool edit = Tab == ModelTab.Edit;

            if (edit && _wheel != null && _objEdit != null)
            {
                var cam = Camera.main;
                if (OVRInput.GetDown(OVRInput.RawButton.A) && cam != null && !_wheel.IsOpen)
                {
                    _wheel.Open(XrPointer.Origin, cam.transform, (int)_objEdit.Current);
                    XrPointer.Buzz(0.2f);
                }
                if (_wheel.IsOpen)
                {
                    if (OVRInput.Get(OVRInput.RawButton.A)) _wheel.Track(XrPointer.Stick, XrPointer.Origin);
                    else { _objEdit.Current = (ObjectEditTool.Tool)Mathf.Clamp(_wheel.Close(), 0, 3); XrPointer.Buzz(0.3f); }
                    return;
                }
                // Stick flick: left = undo, right = redo (not while dragging, when the stick sets the distance).
                float sx = XrPointer.Stick.x;
                if (Mathf.Abs(sx) < 0.3f) _flickLatch = false;
                else if (!_flickLatch && Mathf.Abs(sx) > 0.75f && !_objEdit.Dragging)
                {
                    _flickLatch = true;
                    if (sx < 0) _objEdit.Undo(); else _objEdit.Redo();
                    XrPointer.Buzz(0.2f);
                }
            }

            bool a = OVRInput.GetDown(OVRInput.RawButton.A), b = OVRInput.GetDown(OVRInput.RawButton.B);
            if ((!a && !b) || busy) return;
            string id = edit ? (_objEdit != null ? _objEdit.HoverId : null) : (_editor != null ? _editor.Hover : null);
            if (id == null) id = _editor != null ? _editor.Selected : null;
            if (id == null) return;
            bool furniture = _model2.Furniture(id) != null;
            if (!furniture && _model2.Wall(id) == null && _model2.Opening(id) == null) return;
            if (b)
            {
                if (_editor.Selected == id) _editor.Deselect();
                _model2.Delete(id);
                XrPointer.Buzz(0.3f);
            }
            else if (Tab == ModelTab.Auto)
            {
                _model2.Remember();
                if (furniture) _ai?.Keep(id); else _model2.Keep(id);
                XrPointer.Buzz(0.3f);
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
            if (_panel != null) _panel.localScale = Vector3.one * CurScale;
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
                    float s = _handScale;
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
            if (_filesGroup.activeSelf)
            {
                if (_filesStatus != null) _filesStatus.text = Wrap(LastLines(_sender != null ? _sender.StatusText : "", 3), 90);
                if (_keysField != null && _filesKeys.activeSelf)
                {
                    _keysField.text = _typed + (Time.time % 1f < 0.5f ? "|" : "");
                    UpdateVoiceKey();
                }
            }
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
            Hint(_scan != null ? (_scan.Status != "" ? _scan.Status.Split('\n')[0] : $"{_scan.CellCount:N0} points, {_scan.PhotoCount} photos.") : "Point cloud",
                 "Auto scan (or Y): captures what you look at.  Ray gun: A spray, B delete, trigger fires; stick left / right = square size, flick up / down = density.  X: screenshot.");
        }

        private void RefreshMesh()
        {
            bool live = MeshLayer.Live;
            _sprayMeshBtn?.SetOn(!live);
            _liveMeshBtn?.SetOn(live);
            _genMeshBtn?.SetOn(_mesh != null && _mesh.Building > 0 && _mesh.Waiting > 0);
            string st = _mesh != null ? _mesh.Status : "";
            if (_mesh != null && (_mesh.Building > 0 || _mesh.Waiting > 0)) st = $"Meshing... {_mesh.Waiting + _mesh.Building} piece(s) to go.";
            if (st == "") st = live ? "Point cloud spray meshing: the gun adds dots and meshes them as they come."
                                    : "Spray mesh: hold the trigger; mesh appears on the dots under the square.";
            Hint(st, (live ? "" : "A photo is taken as you spray; no new dots are added.  ") + "Mesh is only made by these buttons, never by itself.  X: screenshot.");
        }

        private void RefreshModel()
        {
            var tab = Tab;
            _manualTabBtn?.SetOn(tab == ModelTab.Manual);
            _autoTabBtn?.SetOn(tab == ModelTab.Auto);
            _editTabBtn?.SetOn(tab == ModelTab.Edit);
            if (_manualGroup.activeSelf != (tab == ModelTab.Manual)) _manualGroup.SetActive(tab == ModelTab.Manual);
            if (_autoGroup.activeSelf != (tab == ModelTab.Auto)) _autoGroup.SetActive(tab == ModelTab.Auto);
            if (_editGroup.activeSelf != (tab == ModelTab.Edit)) _editGroup.SetActive(tab == ModelTab.Edit);
            switch (tab)
            {
                case ModelTab.Manual: RefreshManual(); break;
                case ModelTab.Auto: RefreshAuto(); break;
                case ModelTab.Edit: RefreshEdit(); break;
            }
        }

        private void RefreshManual()
        {
            var bt = _builder;
            if (bt == null) return;
            int step = bt.StepIndex;
            bool tapping = step >= 0 && !bt.OpeningsOnly, openings = bt.Current == RoomBuilderTool.Step.Openings, box = DrawingBox;
            _boxBtn?.SetOn(box);
            _tapBtn?.SetOn(tapping);
            _doorBtn?.SetOn(openings && bt.DoorNext);
            _windowBtn?.SetOn(openings && !bt.DoorNext);
            _quickBtn?.SetOn(!bt.CornersMode);
            _cornersBtn?.SetOn(bt.CornersMode);
            if (_tapGroup.activeSelf != tapping) _tapGroup.SetActive(tapping);
            if (tapping)
            {
                string[] names = { "Floor", "Ceiling", "Walls", "Doors / windows" };
                var sb = new System.Text.StringBuilder();
                for (int i = 0; i < names.Length; i++)
                {
                    if (i > 0) sb.Append("   >   ");
                    if (i < step) sb.Append("<color=#5BC46A>").Append(names[i]).Append(" (done)</color>");
                    else if (i == step) sb.Append("<color=#FF9E26><b>").Append(names[i]).Append("</b></color>");
                    else sb.Append(names[i]);
                }
                _stepLine.text = sb.ToString();
                _floorFlatBtn.SetOn(!bt.FloorLevels); _floorLevelsBtn.SetOn(bt.FloorLevels);
                _ceilFlatBtn.SetOn(!bt.CeilingLevels); _ceilLevelsBtn.SetOn(bt.CeilingLevels);
                bool thick = bt.CornersMode && step == 2;
                _thickLabel.gameObject.SetActive(thick);
                for (int i = 0; i < _thickBtns.Length; i++)
                {
                    _thickBtns[i].gameObject.SetActive(thick);
                    _thickBtns[i].SetOn(Mathf.Abs(bt.Thickness - ThickChoices[i]) < 0.0025f);
                }
                if (thick) _thickLabel.text = $"Wall thickness: {bt.Thickness * 100:0.#} cm";
            }
            _nextBtn.gameObject.SetActive(bt.Active && bt.Current != RoomBuilderTool.Step.FullScan);
            _nextBtn.SetLabel(openings ? "Finish" : bt.Current == RoomBuilderTool.Step.Walls ? "Next: close the room" : "Next");
            _nextBtn.SetIcon(openings ? Icon.Finish : Icon.Next);
            _manualUndoBtn.gameObject.SetActive(bt.Active || (_model2 != null && _model2.CanUndo));

            if (box) HintFrom(_measure.BoxHelp(), "B: delete what the laser points at.");
            else if (bt.Active && bt.Current != RoomBuilderTool.Step.FullScan)
                HintFrom(bt.Status, bt.SurfacePicked ? "Stick up / down also changes the thickness (5 mm steps)." : "");
            else Hint("Draw box, or Tap walls to build the room step by step.",
                      "Door / Window: tap two opposite corners on a wall.  B: delete what the laser points at.  Fix shapes in the Edit tab.");
        }

        private void RefreshAuto()
        {
            if (_ai == null || _builder == null) return;
            bool full = _builder.Current == RoomBuilderTool.Step.FullScan;
            bool have = !full && (_ai.Enabled || _builder.Busy);
            _autoHaveBtn?.SetOn(have);
            _autoHaveBtn?.SetLabel(have ? "Finish auto scan" : "Auto scan (dots I have)");
            _autoAddBtn?.SetOn(full);
            _autoAddBtn?.SetLabel(full ? "Stop and find walls + objects" : "Add dots + auto scan");
            var rm = _model2;
            int walls = 0, wallGuess = 0, opens = 0, openGuess = 0, guesses = rm != null ? rm.SuggestionCount : 0;
            if (rm?.Data != null)
            {
                foreach (var w in rm.Data.walls ?? new WallData[0]) { walls++; if (w.suggested) wallGuess++; }
                foreach (var o in rm.Data.openings ?? new OpeningData[0]) { opens++; if (o.suggested) openGuess++; }
            }
            _aiKeepAllBtn?.SetLabel($"Keep all ({guesses})");
            _aiKeepAllBtn?.SetValue(guesses > 0 ? guesses.ToString() : "");
            _aiRows[0].text = walls + opens == 0 ? "No walls yet." :
                $"Walls: {walls}" + (wallGuess > 0 ? $" ({wallGuess} guesses)" : "") + $"     Doors / windows: {opens}" + (openGuess > 0 ? $" ({openGuess} guesses)" : "");
            var lines = _ai.FoundLines(_aiRows.Length - 1);
            for (int i = 1; i < _aiRows.Length; i++) _aiRows[i].text = i - 1 < lines.Count ? lines[i - 1] : (i == 1 ? "No furniture yet: look slowly around the room." : "");

            string st = _builder.Busy || full ? _builder.Status : _ai.Status;
            if (!string.IsNullOrEmpty(st)) HintFrom(st, "A: keep, B: delete what the laser points at.");
            else Hint("Point the laser at anything: A keep, B delete.",
                      "Grey = a guess. Link to Revit sends everything you have not deleted.");
        }

        private void RefreshEdit()
        {
            if (_objEdit == null) return;
            if (!_objEdit.On) _objEdit.Toggle();
            for (int i = 0; i < _toolBtns.Length; i++) _toolBtns[i].SetOn((int)_objEdit.Current == i);
            _editUndoBtn?.SetOn(false);
            _editUndoBtn?.gameObject.SetActive(_objEdit.CanUndo);
            _redoBtn?.gameObject.SetActive(_objEdit.CanRedo);
            bool sel = _editor != null && _editor.Selected != null;
            _editDeleteBtn?.gameObject.SetActive(sel);
            _keepBtn.gameObject.SetActive(sel && _editor.SelectedIsSuggestion);
            _typeBtn.gameObject.SetActive(sel && _editor.SelectedHasType);
            _copyBtn.gameObject.SetActive(sel && _editor.SelectedHasType);
            _selText.text = sel ? "Selected: " + _editor.Describe().Replace("  (guess: Keep sends it to Revit)", " (guess)") : "Nothing selected.";
            string tool = ObjectEditTool.ToolNames[(int)_objEdit.Current];
            string what = _objEdit.Current switch
            {
                ObjectEditTool.Tool.Move => "point at something, hold the trigger and move it",
                ObjectEditTool.Tool.PushPull => "point at a face, hold the trigger and push or pull it",
                ObjectEditTool.Tool.Edge => "point at an edge, hold the trigger and drag it",
                _ => "point at a corner, hold the trigger and drag it",
            };
            Hint($"{tool}: {what}.",
                 "Hold A: tool wheel (stick or move the controller, release to pick).  B: delete what the laser points at.  Stick left: undo, right: redo.");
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
            string d = _measure.Describe();
            HintFrom(d != "" ? d : "Measure: pick Length, Area or Volume and tap points.",
                (_measure.Count > _listBtns.Length ? $"Newest {_listBtns.Length} of {_measure.Count} shown.  " : "") + "A = Measure, B = Edit, X = screenshot.");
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
                PlayerPrefs.SetFloat(HandScaleKey, _handScale);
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
            if (overUi && _place == Placement.Handheld && grip)
            {
                // Handheld: the menu stays on your hand, so the grip resizes it instead of moving it.
                XrPointer.Buzz();
                _resizing = true;
                _dragWithGrip = true;
                _dragDist = dist;
                _resizeStartScale = CurScale;
                _resizeStartDist = Mathf.Max(0.05f, Vector3.Distance(ray.GetPoint(dist), _panel.position));
                DrawLaser(origin, dir, dist, true);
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
            if (hitBtn == _corner && click)
            {
                XrPointer.Buzz();
                _resizing = true;
                _dragWithGrip = false;
                _dragDist = dist;
                _resizeStartScale = CurScale;
                _resizeStartDist = Mathf.Max(0.05f, Vector3.Distance(ray.GetPoint(dist), _panel.position));
                DrawLaser(origin, dir, dist, true);
                return;
            }
            if (hitBtn != null && click)
            {
                XrPointer.Buzz();
                hitBtn.Click();
            }

            // 3D modeling, by tab. Manual: Draw box -> Tap walls / Door / Window -> select. Auto: point at things (A keep / B delete). Edit: the laser gun.
            bool building = _builder != null && _builder.Active && _builder.Current != RoomBuilderTool.Step.FullScan;
            if (modelMode && Tab == ModelTab.Edit && _objEdit != null)
            {
                if (_wheel == null || !_wheel.IsOpen)
                {
                    if (!_objEdit.On) _objEdit.Toggle();
                    float? oe = _objEdit.HandlePointer(ray, overUi);
                    if (oe.HasValue) dist = oe.Value;
                }
            }
            else if (modelMode && Tab == ModelTab.Manual && DrawingBox)
            {
                float? bx = _measure.HandleBoxPointer(ray, overUi);
                if (bx.HasValue) dist = bx.Value;
            }
            else if (modelMode && Tab == ModelTab.Manual && building)
            {
                float? bd = _builder.HandlePointer(ray, overUi);
                if (bd.HasValue) dist = bd.Value;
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
            if (_place == Placement.Handheld) _handScale = Mathf.Clamp(s, 0.3f, 1.5f);
            else _scale = Mathf.Clamp(s, MinScale, MaxScale);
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
                if (_text != null && _text.text != s)
                {
                    _text.text = s;
                    // Wide buttons: fit a longer or shorter name in the same space.
                    if (TextRoom > 0) _text.characterSize = Mathf.Min(0.0011f, TextRoom / Mathf.Max(1, s.Length * 5.6f));
                }
                return;
            }
            if (_label != null && _label.text != s) _label.text = s;
        }

        // Icon buttons
        private TextMesh _icon, _value;
        private float _w;
        /// <summary>Name shown when you point at the icon for a second (null: a text button).</summary>
        public string Tooltip { get; private set; }
        /// <summary>Metres of space for the name beside the icon (wide buttons).</summary>
        public float TextRoom { get; set; }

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
