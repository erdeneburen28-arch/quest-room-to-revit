// Small tags floating just above the controller buttons, so you can see what A, B and X do in
// the current mode (an icon and a word, no connector lines). The active one is coloured.
//   Point cloud: A = Spray (blue when on), B = Delete (red when on)
//   3D modeling: A = Select, B = Edit shape   (AI scan sub-tab: A = Keep, B = Delete)
//   Measure:     A = Measure, B = Edit; X (left controller) = Screenshot
// Shown only while you hold controllers (not with bare hands).
// The button spots are in each controller's own axes (metres); tune them here if a tag sits off.
using UnityEngine;

namespace RoomToRevit
{
    public class ControllerTags : MonoBehaviour
    {
        // Spots measured from a headset screenshot (2026-12-18): the first version sat 1.5-2.5 cm too
        // far towards the ring and a little left, was 2-3x too big, and the two tags overlapped.
        // A is near the middle of the face; B is about 1.4 cm diagonally up and right of A.
        public Vector3 aSpot = new Vector3(-0.007f, 0.006f, -0.014f);
        public Vector3 bSpot = new Vector3(0.002f, 0.008f, -0.003f);
        // X sits like A, mirrored, on the left controller.
        public Vector3 xSpot = new Vector3(0.007f, 0.006f, -0.014f);
        [Tooltip("How far the tag floats off the controller face, towards you (metres).")]
        public float lift = 0.008f;
        [Tooltip("Tag height (metres).")]
        public float tagHeight = 0.0072f;

        static readonly Color Back = new Color(0.10f, 0.11f, 0.13f, 0.92f);
        static readonly Color Blue = new Color(0.09f, 0.47f, 0.95f, 1f);
        static readonly Color Red = new Color(0.86f, 0.2f, 0.2f, 1f);

        private class Tag
        {
            public GameObject Go;
            public Renderer Bg;
            public TextMesh Icon, Text;
        }

        private Transform _root;
        private Tag _a, _b, _x;
        private ScannerGun _gun;
        private ObjectEditTool _objEdit;
        private MeasureTool _measure;
        private ModelEditor _editor;
        private RoomModel _model;

        private void Start()
        {
            _root = new GameObject("Controller tags").transform;
            _a = Make(); _b = Make(); _x = Make();
        }

        private Tag Make()
        {
            var t = new Tag { Go = GameObject.CreatePrimitive(PrimitiveType.Quad) };
            Destroy(t.Go.GetComponent<Collider>());
            t.Go.name = "Tag";
            t.Go.transform.SetParent(_root, false);
            t.Bg = t.Go.GetComponent<Renderer>();
            t.Bg.material = new Material(HudMenu.Mat()) { mainTexture = HudMenu.RoundedTex(0.05f, 0.016f, 0.008f), color = Back };
            t.Icon = HudMenu.MakeText(t.Go.transform, "", new Vector3(-0.32f, 0, -0.001f), 0.0008f, Color.white, TextAnchor.MiddleCenter, FontStyle.Normal);
            if (Icon.Font != null) { t.Icon.font = Icon.Font; t.Icon.GetComponent<MeshRenderer>().sharedMaterial = Icon.Font.material; }
            t.Text = HudMenu.MakeText(t.Go.transform, "", new Vector3(0.12f, 0, -0.001f), 0.0006f, Color.white, TextAnchor.MiddleCenter, FontStyle.Bold);
            return t;
        }

        private void LateUpdate()
        {
            if (_gun == null) _gun = FindFirstObjectByType<ScannerGun>();
            if (_objEdit == null) _objEdit = FindFirstObjectByType<ObjectEditTool>();
            if (_measure == null) _measure = FindFirstObjectByType<MeasureTool>();

            var rig = FindFirstObjectByType<OVRCameraRig>();
            var cam = Camera.main;
            bool right = OVRInput.IsControllerConnected(OVRInput.Controller.RTouch);
            bool left = OVRInput.IsControllerConnected(OVRInput.Controller.LTouch);
            if (rig == null || cam == null) { _root.gameObject.SetActive(false); return; }
            _root.gameObject.SetActive(true);

            string aText = null, bText = null, xText = null; char aIcon = ' ', bIcon = ' ', xIcon = ' ';
            Color? aOn = null, bOn = null;
            switch (RoomModel.Mode)
            {
                case ScanMode.PointCloud:
                    bool gunOn = _gun != null && _gun.Enabled;
                    aText = "Spray"; aIcon = Icon.Spray; bText = "Delete"; bIcon = Icon.Erase;
                    if (gunOn && !_gun.Erasing) aOn = Blue;
                    if (gunOn && _gun.Erasing) bOn = Red;
                    break;
                case ScanMode.Model:
                    if (HudMenu.AiTab)
                    {
                        // A keeps / B deletes the guess under the laser; both light up while you point at one.
                        aText = "Keep"; aIcon = Icon.Keep; bText = "Delete"; bIcon = Icon.Erase;
                        if (_editor == null) _editor = FindFirstObjectByType<ModelEditor>();
                        if (_model == null) _model = FindFirstObjectByType<RoomModel>();
                        var model = _model;
                        string h = _editor != null ? _editor.Hover : null;
                        if (h != null && model != null && (model.Furniture(h) != null || model.Wall(h) != null || model.Opening(h) != null)) { aOn = Blue; bOn = Red; }
                        break;
                    }
                    // Manual: B deletes what you point at. Edit: hold A for the tool wheel, B deletes.
                    if (HudMenu.Tab == HudMenu.ModelTab.Edit) { aText = "Tools"; aIcon = '\ue89f'; }
                    bText = "Delete"; bIcon = Icon.Erase;
                    if (_editor == null) _editor = FindFirstObjectByType<ModelEditor>();
                    string hov = HudMenu.Tab == HudMenu.ModelTab.Edit ? (_objEdit != null ? _objEdit.HoverId : null) : (_editor != null ? _editor.Hover : null);
                    if (hov != null) bOn = Red;
                    break;
                case ScanMode.Measure:
                    bool meas = _measure == null || _measure.Mode == MeasureTool.State.Measure;
                    aText = "Measure"; aIcon = Icon.Ruler; bText = "Edit"; bIcon = Icon.Edit;
                    if (meas) aOn = Blue; else bOn = Blue;
                    break;
            }
            xText = "Screenshot"; xIcon = Icon.Camera; // X takes a screenshot in every mode

            Place(_a, right ? aText : null, aIcon, aOn, rig, OVRInput.Controller.RTouch, aSpot, cam);
            Place(_b, right ? bText : null, bIcon, bOn, rig, OVRInput.Controller.RTouch, bSpot, cam);
            Place(_x, left ? xText : null, xIcon, null, rig, OVRInput.Controller.LTouch, xSpot, cam);
        }

        private void Place(Tag t, string text, char icon, Color? on, OVRCameraRig rig, OVRInput.Controller c, Vector3 spot, Camera cam)
        {
            if (text == null) { t.Go.SetActive(false); return; }
            t.Go.SetActive(true);
            Transform ts = rig.trackingSpace;
            Vector3 pos = ts.TransformPoint(OVRInput.GetLocalControllerPosition(c));
            Quaternion rot = ts.rotation * OVRInput.GetLocalControllerRotation(c);
            Vector3 button = pos + rot * spot;
            // Just off the face, nudged towards your eyes so the tag sits over its button from where you look.
            Vector3 toEye = (cam.transform.position - button).normalized;
            Vector3 at = button + (rot * Vector3.up) * lift * 0.5f + toEye * lift;
            t.Go.transform.position = at;
            t.Go.transform.rotation = Quaternion.LookRotation(at - cam.transform.position, Vector3.up);
            float h = tagHeight, k = h / 0.016f; // sizes below were tuned for a 1.6 cm tag
            float w = (0.016f + text.Length * 0.0045f) * k;
            t.Go.transform.localScale = new Vector3(w, h, 1);
            t.Icon.characterSize = 0.0008f * k;
            t.Text.characterSize = 0.0006f * k;
            t.Icon.transform.localScale = new Vector3(1f / w, 1f / h, 1);
            t.Text.transform.localScale = new Vector3(1f / w, 1f / h, 1);
            t.Icon.transform.localPosition = new Vector3(-0.5f + 0.009f * k / w, 0, -0.001f);
            t.Text.transform.localPosition = new Vector3(0.009f * k / w, 0, -0.001f);
            t.Icon.text = icon.ToString();
            t.Text.text = text;
            t.Bg.material.color = on ?? Back;
        }
    }
}
