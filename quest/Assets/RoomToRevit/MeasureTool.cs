// Measurement mode: a tape measure in the controller (or your hand).
//
// Two states, switched on the menu:
//   Measure - point at a surface; trigger = first point, trigger again = second point and the
//             distance appears on the line. A dot follows the laser; it snaps to the ends of
//             earlier measurements so you can chain them.
//   Edit    - point at a line or one of its end dots; trigger = select it.
//             Hold the trigger (or grip) on an end dot and drag to move that end onto another spot.
//             Menu: Delete, Clear all, Units (m, cm, mm, ft-in).
// The measurements are their own layer ("Measure" on the LAYERS row), shown in every mode.
using System.Collections.Generic;
using Meta.XR;
using UnityEngine;

namespace RoomToRevit
{
    public class MeasureTool : MonoBehaviour
    {
        public enum State { Measure, Edit }
        public enum Units { Metres, Centimetres, Millimetres, FeetInches }

        static readonly Color LineColor = new Color(1f, 0.85f, 0.2f, 1f);
        static readonly Color SelectedColor = new Color(0.25f, 0.6f, 1f, 1f);
        const float SnapDistance = 0.03f;

        public State Mode { get; private set; } = State.Measure;
        public Units Unit { get; private set; } = Units.Centimetres;
        public bool Visible { get; private set; } = true;
        public int Count => _items.Count;
        public bool HasSelection => _selected != null;

        private class Item
        {
            public Vector3 A, B;
            public GameObject Root;
            public LineRenderer Line;
            public Transform DotA, DotB;
            public TextMesh Label;
        }

        private readonly List<Item> _items = new List<Item>();
        private Transform _root;
        private EnvironmentRaycastManager _raycaster;
        private Transform _cursor;
        private LineRenderer _preview;
        private TextMesh _previewLabel;
        private Vector3? _first;
        private Item _selected;
        private Item _dragItem; private bool _dragEndB;

        private void Start()
        {
            _root = new GameObject("Layer: Measurements").transform;
            Unit = (Units)Mathf.Clamp(PlayerPrefs.GetInt("r2r_units", (int)Units.Centimetres), 0, 3);
            _cursor = Dot(null, 0.012f, LineColor);
            _cursor.gameObject.SetActive(false);
            _preview = NewLine(null, LineColor);
            _preview.enabled = false;
            _previewLabel = NewLabel(null);
            _previewLabel.gameObject.SetActive(false);
        }

        // ---------- Menu actions ----------

        public void SetState(State s) { Mode = s; _first = null; Select(null); }
        public void CycleUnits()
        {
            Unit = (Units)(((int)Unit + 1) % 4);
            PlayerPrefs.SetInt("r2r_units", (int)Unit);
            foreach (var it in _items) Refresh(it);
        }
        public string UnitLabel => Unit == Units.Metres ? "m" : Unit == Units.Centimetres ? "cm" : Unit == Units.Millimetres ? "mm" : "ft-in";
        public void SetVisible(bool on) { Visible = on; if (_root != null) _root.gameObject.SetActive(on); }
        public void DeleteSelected()
        {
            if (_selected == null) return;
            Destroy(_selected.Root);
            _items.Remove(_selected);
            _selected = null;
        }
        public void ClearAll()
        {
            foreach (var it in _items) Destroy(it.Root);
            _items.Clear();
            _selected = null; _first = null;
        }

        public string Describe()
        {
            if (Mode == State.Measure)
                return _first == null ? "Point at a spot and pull the trigger for the first point." : "Pull the trigger on the second point.";
            return _selected == null ? "Point at a measurement and pull the trigger to select it."
                : $"Selected: {Format(Vector3.Distance(_selected.A, _selected.B))}. Drag an end dot to move it, or Delete.";
        }

        /// <summary>Hides the cursor and preview when the mode is left.</summary>
        public void Leave()
        {
            _first = null;
            _dragItem = null;
            _cursor.gameObject.SetActive(false);
            _preview.enabled = false;
            _previewLabel.gameObject.SetActive(false);
        }

        // ---------- Pointer (called by the menu in measurement mode) ----------

        /// <summary>Returns the laser length to draw, or null for the default.</summary>
        public float? HandlePointer(Ray ray, bool overUi)
        {
            if (_raycaster == null) _raycaster = FindFirstObjectByType<EnvironmentRaycastManager>();
            if (!Visible) SetVisible(true);

            if (_dragItem != null)
            {
                if (!(XrPointer.Trigger || XrPointer.Grip)) { _dragItem = null; return null; }
                if (Surface(ray, out Vector3 p))
                {
                    if (_dragEndB) _dragItem.B = p; else _dragItem.A = p;
                    Refresh(_dragItem);
                    return Vector3.Distance(ray.origin, p);
                }
                return null;
            }

            if (overUi) { _cursor.gameObject.SetActive(false); return null; }

            if (Mode == State.Measure)
            {
                bool hit = Surface(ray, out Vector3 p);
                if (hit) p = Snap(p);
                _cursor.gameObject.SetActive(hit);
                if (hit) _cursor.position = p;

                if (_first.HasValue && hit)
                {
                    _preview.enabled = true;
                    _preview.SetPosition(0, _first.Value);
                    _preview.SetPosition(1, p);
                    _previewLabel.gameObject.SetActive(true);
                    _previewLabel.text = Format(Vector3.Distance(_first.Value, p));
                    _previewLabel.transform.position = (_first.Value + p) / 2 + Vector3.up * 0.02f;
                }
                else { _preview.enabled = false; _previewLabel.gameObject.SetActive(false); }

                if (hit && XrPointer.TriggerDown)
                {
                    XrPointer.Buzz();
                    if (!_first.HasValue) _first = p;
                    else
                    {
                        if (Vector3.Distance(_first.Value, p) > 0.005f) Add(_first.Value, p);
                        _first = null;
                        _preview.enabled = false; _previewLabel.gameObject.SetActive(false);
                    }
                }
                if (XrPointer.GripDown) _first = null; // grip cancels a half-done measurement
                return hit ? Vector3.Distance(ray.origin, p) : (float?)null;
            }

            // Edit
            _cursor.gameObject.SetActive(false);
            Item near = null; bool endB = false; bool onEnd = false; float best = float.MaxValue; float hitDist = 0;
            foreach (var it in _items)
            {
                foreach (var (pt, isB) in new[] { (it.A, false), (it.B, true) })
                {
                    float d = DistanceToRay(ray, pt, out float t);
                    if (d < 0.04f && t > 0 && d < best) { best = d; near = it; endB = isB; onEnd = true; hitDist = t; }
                }
                float dl = DistanceRaySegment(ray, it.A, it.B, out float tl);
                if (dl < 0.025f && tl > 0 && dl < best && !onEnd) { best = dl; near = it; hitDist = tl; }
            }
            if (XrPointer.TriggerDown || XrPointer.GripDown)
            {
                XrPointer.Buzz();
                Select(near);
                if (near != null && onEnd) { _dragItem = near; _dragEndB = endB; }
            }
            return near != null ? hitDist : (float?)null;
        }

        // ---------- Helpers ----------

        private bool Surface(Ray ray, out Vector3 p)
        {
            p = default;
            // Revit model boxes and the menu are not surfaces; real surfaces come from the depth sensor.
            if (_raycaster == null || !EnvironmentRaycastManager.IsSupported) return false;
            if (!_raycaster.Raycast(ray, out EnvironmentRaycastHit hit, 8f)) return false;
            if (hit.status != EnvironmentRaycastHitStatus.Hit) return false;
            p = hit.point;
            return true;
        }

        private Vector3 Snap(Vector3 p)
        {
            foreach (var it in _items)
            {
                if (Vector3.Distance(p, it.A) < SnapDistance) return it.A;
                if (Vector3.Distance(p, it.B) < SnapDistance) return it.B;
            }
            return p;
        }

        private static float DistanceToRay(Ray r, Vector3 p, out float t)
        {
            t = Vector3.Dot(p - r.origin, r.direction);
            return Vector3.Distance(r.origin + r.direction * t, p);
        }

        private static float DistanceRaySegment(Ray r, Vector3 a, Vector3 b, out float tRay)
        {
            // Closest points between the ray and the segment.
            Vector3 u = r.direction, v = b - a, w = r.origin - a;
            float uu = 1, uv = Vector3.Dot(u, v), vv = Vector3.Dot(v, v), uw = Vector3.Dot(u, w), vw = Vector3.Dot(v, w);
            float den = uu * vv - uv * uv;
            float s = den > 1e-8f ? Mathf.Clamp01((uu * vw - uv * uw) / den) : 0f;
            tRay = Vector3.Dot(a + v * s - r.origin, u);
            return Vector3.Distance(r.origin + u * tRay, a + v * s);
        }

        private void Add(Vector3 a, Vector3 b)
        {
            var it = new Item { A = a, B = b, Root = new GameObject("Measurement") };
            it.Root.transform.SetParent(_root, false);
            it.Line = NewLine(it.Root.transform, LineColor);
            it.DotA = Dot(it.Root.transform, 0.012f, LineColor);
            it.DotB = Dot(it.Root.transform, 0.012f, LineColor);
            it.Label = NewLabel(it.Root.transform);
            _items.Add(it);
            Refresh(it);
        }

        private void Refresh(Item it)
        {
            Color c = it == _selected ? SelectedColor : LineColor;
            it.Line.SetPosition(0, it.A); it.Line.SetPosition(1, it.B);
            it.Line.startColor = it.Line.endColor = c;
            it.DotA.position = it.A; it.DotB.position = it.B;
            it.DotA.GetComponent<Renderer>().material.color = c;
            it.DotB.GetComponent<Renderer>().material.color = c;
            it.Label.text = Format(Vector3.Distance(it.A, it.B));
            it.Label.color = c;
            it.Label.transform.position = (it.A + it.B) / 2 + Vector3.up * 0.02f;
        }

        private void Select(Item it)
        {
            var old = _selected;
            _selected = it;
            if (old != null) Refresh(old);
            if (it != null) Refresh(it);
        }

        public string Format(float metres)
        {
            switch (Unit)
            {
                case Units.Metres: return $"{metres:0.000} m";
                case Units.Millimetres: return $"{metres * 1000:0} mm";
                case Units.FeetInches:
                    float inches = metres / 0.0254f;
                    int ft = Mathf.FloorToInt(inches / 12f);
                    float inch = inches - ft * 12f;
                    if (inch >= 11.95f) { ft++; inch = 0; }
                    return $"{ft}' {inch:0.0}\"";
                default: return $"{metres * 100:0.0} cm";
            }
        }

        private static LineRenderer NewLine(Transform parent, Color c)
        {
            var go = new GameObject("Line");
            if (parent != null) go.transform.SetParent(parent, false);
            var lr = go.AddComponent<LineRenderer>();
            lr.positionCount = 2;
            lr.widthMultiplier = 0.004f;
            lr.material = HudMenu.Mat();
            lr.startColor = lr.endColor = c;
            return lr;
        }

        private static Transform Dot(Transform parent, float size, Color c)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            Destroy(go.GetComponent<Collider>());
            if (parent != null) go.transform.SetParent(parent, false);
            go.transform.localScale = Vector3.one * size;
            go.GetComponent<Renderer>().material = new Material(HudMenu.Mat()) { color = c };
            return go.transform;
        }

        private static TextMesh NewLabel(Transform parent)
        {
            var go = new GameObject("Distance");
            if (parent != null) go.transform.SetParent(parent, false);
            var t = go.AddComponent<TextMesh>();
            var font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            t.font = font;
            t.fontSize = 64;
            t.characterSize = 0.0015f;
            t.anchor = TextAnchor.LowerCenter;
            t.alignment = TextAlignment.Center;
            t.fontStyle = FontStyle.Bold;
            var mr = go.GetComponent<MeshRenderer>();
            mr.sharedMaterial = font.material;
            mr.sortingOrder = 2;
            return t;
        }

        private void LateUpdate()
        {
            var cam = Camera.main;
            if (cam == null) return;
            // Labels face you and stay readable at a distance.
            void Face(TextMesh t)
            {
                if (t == null || !t.gameObject.activeInHierarchy) return;
                t.transform.rotation = Quaternion.LookRotation(t.transform.position - cam.transform.position, Vector3.up);
                t.characterSize = 0.0015f * Mathf.Max(1f, Vector3.Distance(cam.transform.position, t.transform.position));
            }
            foreach (var it in _items) Face(it.Label);
            Face(_previewLabel);
        }
    }
}
