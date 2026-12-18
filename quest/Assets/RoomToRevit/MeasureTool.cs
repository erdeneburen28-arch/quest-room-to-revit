// Measurement mode: a tape measure in the controller (or your hand).
//
// Three kinds (TYPE row on the menu):
//   Length - trigger on the first point, trigger on the second: the distance shows on the line.
//   Area   - trigger on each corner, then on the first corner again to close (snaps within 5 cm):
//            m² in the middle, filled yellowish, see-through and hatched.
//   Volume - like Area for the base, then point at the top (e.g. the ceiling) and pull the
//            trigger: m³ shows. The shape is drawn as an outline with bluish see-through hatched faces.
// Measurements behind the mesh or the 3D model still show through it, highlighted.
// Two states (A / B on the right controller, or the menu):
//   Measuring - make new measurements. Grip = cancel the one you are making.
//   Editing   - point at a line or an end dot; trigger = select. Hold the trigger on a dot and
//               drag to move that corner. The menu lists every measurement; tap one to select it.
// X (left controller) = screenshot: a camera photo of the room with the measurements drawn on,
// saved on the headset next to the exported files.
// The measurements are their own layer (the eye under "Measure"), shown in every mode.
using System;
using System.Collections.Generic;
using System.IO;
using Meta.XR;
using UnityEngine;

namespace RoomToRevit
{
    public class MeasureTool : MonoBehaviour
    {
        public enum State { Measure, Edit }
        public enum Kind { Length, Area, Volume }
        public enum Units { Metres, Centimetres, Millimetres, FeetInches }

        static readonly Color LineColor = new Color(1f, 0.85f, 0.2f, 1f);
        static readonly Color SelectedColor = new Color(0.25f, 0.6f, 1f, 1f);
        // Both: a see-through plain colour with diagonal hatch lines on it. Area yellowish, volume bluish.
        static readonly Color AreaFill = new Color(1f, 0.85f, 0.2f, 0.20f);
        static readonly Color VolumeFill = new Color(0.25f, 0.55f, 1f, 0.20f);
        const float SnapDistance = 0.03f;
        const float CloseDistance = 0.05f;

        public State Mode { get; private set; } = State.Measure;
        public Kind Tool { get; private set; } = Kind.Length;
        public Units Unit { get; private set; } = Units.Centimetres;
        public bool Visible { get; private set; } = true;
        public int Count => _items.Count;
        public bool HasSelection => _selected != null;
        public int SelectedIndex => _selected == null ? -1 : _items.IndexOf(_selected);
        public string Status { get; private set; } = "";

        private class Item
        {
            public Kind K;
            public List<Vector3> P = new List<Vector3>();
            public Vector3 Dir = Vector3.up;  // volume: which way the height goes
            public float H;                   // volume: height
            public GameObject Root;
            public readonly List<LineRenderer> Lines = new List<LineRenderer>();
            public readonly List<Transform> Dots = new List<Transform>();
            public TextMesh Label;
            public MeshFilter Fill;
        }

        private readonly List<Item> _items = new List<Item>();
        private Transform _root;
        private EnvironmentRaycastManager _raycaster;
        private Transform _cursor;
        private Item _draft;           // the measurement being made (drawn like a finished one)
        private bool _draftHeight;     // volume: base closed, now choosing the height
        private Item _selected;
        private Item _dragItem; private int _dragIndex;

        private void Start()
        {
            _root = new GameObject("Layer: Measurements").transform;
            Unit = (Units)Mathf.Clamp(PlayerPrefs.GetInt("r2r_units", (int)Units.Centimetres), 0, 3);
            _cursor = Dot(null, 0.012f, LineColor);
            _cursor.gameObject.SetActive(false);
        }

        private void Update()
        {
            // Screenshot button (left controller), in every mode.
            if (OVRInput.GetDown(ShotButton)) TakeScreenshot();
        }

        // ---------- Menu actions ----------

        public void SetState(State s) { Mode = s; CancelDraft(); Select(null); }
        public void SetTool(Kind k) { Tool = k; Mode = State.Measure; CancelDraft(); Select(null); }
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
            _selected = null;
            CancelDraft();
        }

        /// <summary>The measurement list on the menu: "Length  2.31 m".</summary>
        public string Line(int i)
        {
            if (i < 0 || i >= _items.Count) return "";
            var it = _items[i];
            return $"{i + 1}.  {it.K}   {Value(it)}";
        }

        public void SelectIndex(int i)
        {
            if (i < 0 || i >= _items.Count) return;
            Mode = State.Edit;
            CancelDraft();
            Select(_items[i] == _selected ? null : _items[i]);
        }

        public string Describe()
        {
            if (Mode == State.Measure)
            {
                if (_draft == null)
                    return Tool == Kind.Length ? "Length: pull the trigger on the first point."
                         : Tool == Kind.Area ? "Area: pull the trigger on each corner, then on the first corner to close."
                         : "Volume: tap the corners of the base, close it on the first corner, then tap the top.";
                if (_draftHeight) return "Now point at the top (e.g. the ceiling) and pull the trigger.";
                if (Tool == Kind.Length) return "Pull the trigger on the second point.  Grip: cancel.";
                return $"{_draft.P.Count} corner(s). Tap the first corner to close.  Grip: cancel.";
            }
            return _selected == null ? "Point at a measurement (or tap it in the list) to select it."
                : $"Selected: {_selected.K} {Value(_selected)}. Drag a dot to move it, or Delete.";
        }

        /// <summary>Hides the cursor and drops a half-made measurement when the mode is left.</summary>
        public void Leave()
        {
            CancelDraft();
            _dragItem = null;
            if (_cursor != null) _cursor.gameObject.SetActive(false);
        }

        private void CancelDraft()
        {
            if (_draft != null) Destroy(_draft.Root);
            _draft = null;
            _draftHeight = false;
        }

        // ---------- Draw box (3D modeling): the same taps as a Volume, but the result becomes an object ----------

        /// <summary>True while 3D modeling's "Draw box" tool is on.</summary>
        public bool BoxActive => _boxDone != null;
        private Action<List<Vector3>, Vector3, float> _boxDone;
        private Transform _boxRoot;

        /// <summary>Tap the base corners, close on the first one, then tap the top; done gets (base, up, height). Stays on for the next box.</summary>
        public void StartBox(Action<List<Vector3>, Vector3, float> done)
        {
            CancelDraft();
            _boxDone = done;
            if (_boxRoot == null) _boxRoot = new GameObject("Draw box").transform;
            _boxRoot.gameObject.SetActive(true);
        }

        public void StopBox()
        {
            if (_boxDone == null) return;
            CancelDraft();
            _boxDone = null;
            if (_cursor != null) _cursor.gameObject.SetActive(false);
        }

        public string BoxHelp()
        {
            if (_draft == null) return "Draw box: tap the corners of its base, tap the first corner again to close, then tap its top.  Grip: cancel.";
            if (_draftHeight) return "Now point at the top of the object and pull the trigger.";
            return $"{_draft.P.Count} corner(s). Tap the first corner to close.  Grip: cancel.";
        }

        /// <summary>Called by the menu in 3D modeling while Draw box is on.</summary>
        public float? HandleBoxPointer(Ray ray, bool overUi)
        {
            if (_raycaster == null) _raycaster = FindFirstObjectByType<EnvironmentRaycastManager>();
            if (overUi) { _cursor.gameObject.SetActive(false); return null; }
            return MeasurePointer(ray);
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
                    _dragItem.P[_dragIndex] = p;
                    Refresh(_dragItem);
                    return Vector3.Distance(ray.origin, p);
                }
                return null;
            }

            if (overUi) { _cursor.gameObject.SetActive(false); return null; }

            if (Mode == State.Measure) return MeasurePointer(ray);

            // Edit
            _cursor.gameObject.SetActive(false);
            Item near = null; int nearDot = -1; float best = float.MaxValue; float hitDist = 0;
            foreach (var it in _items)
            {
                for (int i = 0; i < it.P.Count; i++)
                {
                    float d = DistanceToRay(ray, it.P[i], out float t);
                    if (d < 0.04f && t > 0 && d < best) { best = d; near = it; nearDot = i; hitDist = t; }
                }
                if (nearDot >= 0) continue;
                foreach (var (a, b) in Segments(it))
                {
                    float dl = DistanceRaySegment(ray, a, b, out float tl);
                    if (dl < 0.025f && tl > 0 && dl < best) { best = dl; near = it; hitDist = tl; }
                }
            }
            if (XrPointer.TriggerDown || XrPointer.GripDown)
            {
                XrPointer.Buzz();
                Select(near);
                if (near != null && nearDot >= 0) { _dragItem = near; _dragIndex = nearDot; }
            }
            return near != null ? hitDist : (float?)null;
        }

        private float? MeasurePointer(Ray ray)
        {
            bool hit = Surface(ray, out Vector3 p);
            bool closing = false;
            if (hit) p = Snap(p);
            // Closing an area: within 5 cm of the first corner (measured across the laser, so it
            // snaps even when the depth reading there is a little off, or misses).
            if (_draft != null && !_draftHeight && (Tool != Kind.Length || BoxActive) && _draft.P.Count >= 3
                && DistanceToRay(ray, _draft.P[0], out float tc) < CloseDistance && tc > 0)
            { p = _draft.P[0]; closing = true; hit = true; }
            _cursor.gameObject.SetActive(hit);
            if (hit) { _cursor.position = p; _cursor.localScale = Vector3.one * (closing ? 0.024f : 0.012f); }

            // Live preview: the draft plus the cursor.
            if (_draft != null && hit)
            {
                if (_draftHeight) { _draft.H = Vector3.Dot(p - _draft.P[0], _draft.Dir); }
                Refresh(_draft, closing || _draftHeight ? (Vector3?)null : p);
            }

            if (hit && XrPointer.TriggerDown)
            {
                XrPointer.Buzz();
                Tap(p, closing);
            }
            if (XrPointer.GripDown && _draft != null) { CancelDraft(); XrPointer.Buzz(0.15f); }
            return hit ? Vector3.Distance(ray.origin, p) : (float?)null;
        }

        private void Tap(Vector3 p, bool closing)
        {
            if (_draft == null)
            {
                _draft = NewItem(BoxActive ? Kind.Volume : Tool);
                _draft.P.Add(p);
                Refresh(_draft, p);
                return;
            }
            if (_draftHeight)
            {
                _draft.H = Vector3.Dot(p - _draft.P[0], _draft.Dir);
                if (Mathf.Abs(_draft.H) < 0.01f) return;
                Finish();
                return;
            }
            if (Tool == Kind.Length && !BoxActive)
            {
                if (Vector3.Distance(_draft.P[0], p) < 0.005f) return;
                _draft.P.Add(p);
                Finish();
                return;
            }
            if (closing)
            {
                if (Tool == Kind.Area && !BoxActive) { Finish(); return; }
                // Volume: height goes straight up for a floor-like base, otherwise out of the base.
                Vector3 n = Normal(_draft.P);
                _draft.Dir = Mathf.Abs(n.y) > 0.7f ? Vector3.up : n;
                _draftHeight = true;
                return;
            }
            if (Vector3.Distance(_draft.P[_draft.P.Count - 1], p) < 0.005f) return;
            _draft.P.Add(p);
        }

        private void Finish()
        {
            var done = _draft;
            _draft = null;          // no longer "being made": the closing side is drawn
            _draftHeight = false;
            if (BoxActive)
            {
                // The box tool hands the shape over and draws nothing itself.
                Destroy(done.Root);
                _boxDone(done.P, done.Dir, done.H);
                return;
            }
            _items.Add(done);
            Refresh(done);
        }

        // ---------- Values ----------

        private static Vector3 Normal(List<Vector3> pts)
        {
            Vector3 n = Vector3.zero;
            for (int i = 0; i < pts.Count; i++) n += Vector3.Cross(pts[i], pts[(i + 1) % pts.Count]);
            return n.sqrMagnitude > 1e-10f ? n.normalized : Vector3.up;
        }

        private static float Area(List<Vector3> pts)
        {
            Vector3 n = Vector3.zero;
            for (int i = 0; i < pts.Count; i++) n += Vector3.Cross(pts[i], pts[(i + 1) % pts.Count]);
            return n.magnitude / 2f;
        }

        /// <summary>Base area seen along the height direction, times the height.</summary>
        private static float Volume(Item it)
        {
            Vector3 n = Vector3.zero;
            for (int i = 0; i < it.P.Count; i++) n += Vector3.Cross(it.P[i], it.P[(i + 1) % it.P.Count]);
            return Mathf.Abs(Vector3.Dot(n, it.Dir)) / 2f * Mathf.Abs(it.H);
        }

        private string Value(Item it)
        {
            switch (it.K)
            {
                case Kind.Length: return it.P.Count >= 2 ? Format(Vector3.Distance(it.P[0], it.P[1])) : "";
                case Kind.Area: return FormatArea(Area(it.P));
                default: return FormatVolume(Volume(it));
            }
        }

        // ---------- Drawing ----------

        private IEnumerable<(Vector3, Vector3)> Segments(Item it, Vector3? cursor = null, bool closed = true)
        {
            var pts = new List<Vector3>(it.P);
            if (cursor.HasValue) pts.Add(cursor.Value);
            for (int i = 0; i + 1 < pts.Count; i++) yield return (pts[i], pts[i + 1]);
            if (it.K == Kind.Length || pts.Count < 3 || !closed) yield break;
            yield return (pts[pts.Count - 1], pts[0]);
            if (it.K == Kind.Volume && Mathf.Abs(it.H) > 0.001f)
            {
                Vector3 up = it.Dir * it.H;
                for (int i = 0; i < it.P.Count; i++)
                {
                    yield return (it.P[i] + up, it.P[(i + 1) % it.P.Count] + up);
                    yield return (it.P[i], it.P[i] + up);
                }
            }
        }

        private Item NewItem(Kind k)
        {
            var it = new Item { K = k, Root = new GameObject("Measurement " + k) };
            it.Root.transform.SetParent(BoxActive ? _boxRoot : _root, false);
            it.Label = NewLabel(it.Root.transform);
            return it;
        }

        /// <summary>Redraws a measurement; cursor = the moving end while it is being made.</summary>
        private void Refresh(Item it, Vector3? cursor = null)
        {
            Color c = it == _selected ? SelectedColor : LineColor;
            bool making = it == _draft;
            var segs = new List<(Vector3, Vector3)>(Segments(it, cursor, !making || _draftHeight));
            while (it.Lines.Count < segs.Count) it.Lines.Add(NewLine(it.Root.transform, c));
            for (int i = 0; i < it.Lines.Count; i++)
            {
                var lr = it.Lines[i];
                lr.enabled = i < segs.Count;
                if (!lr.enabled) continue;
                lr.SetPosition(0, segs[i].Item1); lr.SetPosition(1, segs[i].Item2);
                lr.startColor = lr.endColor = c;
            }
            while (it.Dots.Count < it.P.Count) it.Dots.Add(Dot(it.Root.transform, 0.012f, c));
            for (int i = 0; i < it.Dots.Count; i++)
            {
                it.Dots[i].gameObject.SetActive(i < it.P.Count);
                if (i >= it.P.Count) continue;
                it.Dots[i].position = it.P[i];
                it.Dots[i].GetComponent<Renderer>().material.color = c;
            }

            // The number: on the line for a length, in the middle of the shape otherwise.
            Vector3 mid = Vector3.zero;
            var pts = new List<Vector3>(it.P);
            if (cursor.HasValue) pts.Add(cursor.Value);
            foreach (var p in pts) mid += p;
            mid /= Mathf.Max(1, pts.Count);
            string text;
            if (it.K == Kind.Length) text = pts.Count >= 2 ? Format(Vector3.Distance(pts[0], pts[1])) : "";
            else if (it.K == Kind.Area || (making && !_draftHeight)) text = pts.Count >= 3 ? FormatArea(Area(pts)) : "";
            else
            {
                text = FormatVolume(Volume(it)) + $"\n{FormatArea(Mathf.Abs(Vector3.Dot(Normal(it.P), it.Dir)) * Area(it.P))} x {Format(Mathf.Abs(it.H))}";
                mid += it.Dir * it.H / 2;
            }
            it.Label.text = text;
            it.Label.color = c;
            it.Label.transform.position = mid + Vector3.up * 0.02f;
            UpdateFill(it, pts, it == _selected);
        }

        // ---------- Fills ----------

        private static Material _overlay, _fillMat, _hatchMat;

        /// <summary>Lines, dots and fills: shown through the mesh / 3D model, highlighted, when behind them.</summary>
        private static Material Overlay()
        {
            if (_overlay != null) return _overlay;
            var sh = Shader.Find("RoomToRevit/MeasureOverlay") ?? Resources.Load<Shader>("MeasureOverlay");
            _overlay = sh != null ? new Material(sh) : HudMenu.Mat();
            return _overlay;
        }

        private static Material FillMat(bool hatch)
        {
            if (hatch && _hatchMat != null) return _hatchMat;
            if (!hatch && _fillMat != null) return _fillMat;
            var m = new Material(Overlay());
            if (hatch)
            {
                // Diagonal stripes, 5 cm apart (the fill's texture coordinates are in metres x 20).
                const int n = 32;
                var tex = new Texture2D(n, n, TextureFormat.RGBA32, true) { wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Trilinear };
                var px = new Color32[n * n];
                for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    int d = (x + y) % n;
                    float a = d < n / 4 ? 1f : 0.35f;
                    px[y * n + x] = new Color32(255, 255, 255, (byte)(a * 255));
                }
                tex.SetPixels32(px); tex.Apply(true);
                m.mainTexture = tex;
                _hatchMat = m;
            }
            else _fillMat = m;
            return m;
        }

        /// <summary>Area: a see-through fill. Volume: hatched see-through faces.</summary>
        private void UpdateFill(Item it, List<Vector3> pts, bool selected)
        {
            bool show = it.K != Kind.Length && pts.Count >= 3;
            if (!show) { if (it.Fill != null) it.Fill.gameObject.SetActive(false); return; }
            if (it.Fill == null)
            {
                var go = new GameObject("Fill");
                go.transform.SetParent(it.Root.transform, false);
                it.Fill = go.AddComponent<MeshFilter>();
                var mr = go.AddComponent<MeshRenderer>();
                mr.sharedMaterial = FillMat(true);
                it.Fill.sharedMesh = new Mesh();
            }
            it.Fill.gameObject.SetActive(true);
            Color col = it.K == Kind.Volume ? VolumeFill : AreaFill;
            if (selected) col = new Color(1f, 1f, 1f, col.a + 0.1f) * 0.5f + col * 0.5f; // lighter when selected

            var v = new List<Vector3>(); var uv = new List<Vector2>(); var tris = new List<int>();
            Vector3 n = Normal(pts);
            AddPolygon(pts, n, v, uv, tris);
            bool volume = it.K == Kind.Volume && it.P.Count >= 3 && (it != _draft || _draftHeight) && Mathf.Abs(it.H) > 0.001f;
            if (volume)
            {
                Vector3 up = it.Dir * it.H;
                var top = new List<Vector3>();
                foreach (var q in it.P) top.Add(q + up);
                AddPolygon(top, n, v, uv, tris);
                for (int i = 0; i < it.P.Count; i++)
                {
                    Vector3 a = it.P[i], b = it.P[(i + 1) % it.P.Count];
                    int o = v.Count;
                    float len = Vector3.Distance(a, b), h = Mathf.Abs(it.H);
                    v.Add(a); v.Add(b); v.Add(b + up); v.Add(a + up);
                    uv.Add(Vector2.zero); uv.Add(new Vector2(len * 20, 0)); uv.Add(new Vector2(len * 20, h * 20)); uv.Add(new Vector2(0, h * 20));
                    tris.Add(o); tris.Add(o + 1); tris.Add(o + 2); tris.Add(o); tris.Add(o + 2); tris.Add(o + 3);
                }
            }
            var cols = new Color[v.Count];
            for (int i = 0; i < cols.Length; i++) cols[i] = col;
            var mesh = it.Fill.sharedMesh;
            mesh.Clear();
            mesh.SetVertices(v); mesh.SetUVs(0, uv); mesh.colors = cols; mesh.SetTriangles(tris, 0);
            mesh.RecalculateBounds();
        }

        /// <summary>Adds a flat polygon (any shape, also L-shaped rooms) by cutting off "ears" one by one.</summary>
        private static void AddPolygon(List<Vector3> pts, Vector3 n, List<Vector3> v, List<Vector2> uv, List<int> tris)
        {
            Vector3 ax = (pts[1] - pts[0]).normalized;
            if (ax.sqrMagnitude < 1e-8f) ax = Vector3.Cross(n, Vector3.up).sqrMagnitude > 1e-4f ? Vector3.Cross(n, Vector3.up).normalized : Vector3.right;
            Vector3 ay = Vector3.Cross(n, ax).normalized;
            int o = v.Count;
            var p2 = new List<Vector2>();
            foreach (var q in pts)
            {
                var d = q - pts[0];
                var w = new Vector2(Vector3.Dot(d, ax), Vector3.Dot(d, ay));
                p2.Add(w); v.Add(q); uv.Add(w * 20f);
            }
            var idx = new List<int>();
            for (int i = 0; i < pts.Count; i++) idx.Add(i);
            float area = 0;
            for (int i = 0; i < p2.Count; i++) { var a = p2[i]; var b = p2[(i + 1) % p2.Count]; area += a.x * b.y - b.x * a.y; }
            float sign = area >= 0 ? 1 : -1;
            int guard = 0;
            while (idx.Count > 3 && guard++ < 500)
            {
                bool cut = false;
                for (int i = 0; i < idx.Count; i++)
                {
                    int i0 = idx[(i + idx.Count - 1) % idx.Count], i1 = idx[i], i2 = idx[(i + 1) % idx.Count];
                    Vector2 a = p2[i0], b = p2[i1], c = p2[i2];
                    float cross = ((b.x - a.x) * (c.y - a.y) - (b.y - a.y) * (c.x - a.x)) * sign;
                    if (cross <= 1e-9f) continue; // not a convex corner
                    bool inside = false;
                    foreach (int k in idx)
                    {
                        if (k == i0 || k == i1 || k == i2) continue;
                        if (InTriangle(p2[k], a, b, c)) { inside = true; break; }
                    }
                    if (inside) continue;
                    tris.Add(o + i0); tris.Add(o + i1); tris.Add(o + i2);
                    idx.RemoveAt(i);
                    cut = true;
                    break;
                }
                if (!cut) break; // odd shape (crossing sides): fill the rest as a fan
            }
            for (int i = 1; i + 1 < idx.Count; i++) { tris.Add(o + idx[0]); tris.Add(o + idx[i]); tris.Add(o + idx[i + 1]); }
        }

        private static bool InTriangle(Vector2 p, Vector2 a, Vector2 b, Vector2 c)
        {
            float d1 = (p.x - b.x) * (a.y - b.y) - (a.x - b.x) * (p.y - b.y);
            float d2 = (p.x - c.x) * (b.y - c.y) - (b.x - c.x) * (p.y - c.y);
            float d3 = (p.x - a.x) * (c.y - a.y) - (c.x - a.x) * (p.y - a.y);
            bool neg = d1 < 0 || d2 < 0 || d3 < 0, pos = d1 > 0 || d2 > 0 || d3 > 0;
            return !(neg && pos);
        }

        private void Select(Item it)
        {
            var old = _selected;
            _selected = it;
            if (old != null && _items.Contains(old)) Refresh(old);
            if (it != null) Refresh(it);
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
                foreach (var q in it.P)
                    if (Vector3.Distance(p, q) < SnapDistance) return q;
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

        public string FormatArea(float m2) => Unit == Units.FeetInches ? $"{m2 * 10.7639f:0.0} ft²" : $"{m2:0.00} m²";
        public string FormatVolume(float m3) => Unit == Units.FeetInches ? $"{m3 * 35.3147f:0.0} ft³" : $"{m3:0.00} m³";

        private static LineRenderer NewLine(Transform parent, Color c)
        {
            var go = new GameObject("Line");
            if (parent != null) go.transform.SetParent(parent, false);
            var lr = go.AddComponent<LineRenderer>();
            lr.positionCount = 2;
            lr.widthMultiplier = 0.004f;
            lr.sharedMaterial = Overlay();
            lr.startColor = lr.endColor = c;
            return lr;
        }

        private static Transform Dot(Transform parent, float size, Color c)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            Destroy(go.GetComponent<Collider>());
            if (parent != null) go.transform.SetParent(parent, false);
            go.transform.localScale = Vector3.one * size;
            go.GetComponent<Renderer>().material = new Material(Overlay()) { color = c };
            return go.transform;
        }

        private static TextMesh NewLabel(Transform parent)
        {
            var go = new GameObject("Value");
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
            if (_draft != null) Face(_draft.Label);
        }

        // ---------- Sending / saving ----------

        /// <summary>All finished measurements in Revit axes (metres, from the floor), for Link / Export / Save.</summary>
        public MeasureData[] ExportAll(float floorY)
        {
            var list = new List<MeasureData>();
            foreach (var it in _items)
            {
                var m = new MeasureData
                {
                    kind = it.K == Kind.Length ? "length" : it.K == Kind.Area ? "area" : "volume",
                    points = new Pt3[it.P.Count],
                    up = new Pt3(it.Dir.x, it.Dir.z, it.Dir.y),
                    height = it.H,
                    label = Value(it),
                };
                for (int i = 0; i < it.P.Count; i++) m.points[i] = RoomModel.ToRevit(it.P[i], floorY);
                list.Add(m);
            }
            return list.ToArray();
        }

        /// <summary>Puts saved measurements back (Open files). Replaces the current ones.</summary>
        public void ImportAll(MeasureData[] all, float floorY)
        {
            if (all == null || all.Length == 0) return;
            if (_root == null) return;
            ClearAll();
            foreach (var m in all)
            {
                if (m?.points == null || m.points.Length < 2) continue;
                var k = m.kind == "area" ? Kind.Area : m.kind == "volume" ? Kind.Volume : Kind.Length;
                var it = NewItem(k);
                foreach (var p in m.points) it.P.Add(new Vector3(p.x, p.z + floorY, p.y));
                if (m.up != null) it.Dir = new Vector3(m.up.x, m.up.z, m.up.y);
                it.H = m.height;
                _items.Add(it);
                Refresh(it);
            }
        }

        // ---------- Screenshot ----------

        private AudioSource _shutterSrc;
        private AudioClip _shutter;

        /// <summary>A camera shutter "click-clack", made in code (no sound file needed).</summary>
        private void Shutter()
        {
            if (_shutter == null)
            {
                const int rate = 44100;
                int len = (int)(rate * 0.16f);
                var data = new float[len];
                var rnd = new System.Random(7);
                for (int i = 0; i < len; i++)
                {
                    float t = i / (float)rate, v = 0;
                    // two short noisy clicks: the shutter opening, then closing 70 ms later
                    foreach (float at in new[] { 0f, 0.07f })
                    {
                        float u = t - at;
                        if (u < 0) continue;
                        float env = Mathf.Exp(-u * 160f);
                        v += env * ((float)rnd.NextDouble() * 2 - 1) * 0.6f + env * Mathf.Sin(2 * Mathf.PI * 1800 * u) * 0.35f;
                    }
                    data[i] = Mathf.Clamp(v, -1, 1);
                }
                _shutter = AudioClip.Create("shutter", len, 1, rate, false);
                _shutter.SetData(data, 0);
            }
            if (_shutterSrc == null)
            {
                var head = Camera.main != null ? Camera.main.transform : transform;
                _shutterSrc = head.gameObject.AddComponent<AudioSource>();
                _shutterSrc.spatialBlend = 0; _shutterSrc.playOnAwake = false;
            }
            _shutterSrc.PlayOneShot(_shutter, 0.8f);
        }

        /// <summary>
        /// A photo from the headset camera with the measurements drawn on top, saved as a JPG in
        /// the headset's exports folder (with the exported files). Returns the file, or null.
        /// </summary>
        public const OVRInput.RawButton ShotButton = OVRInput.RawButton.X;

        public string TakeScreenshot()
        {
            var scan = FindFirstObjectByType<ScanCapture>();
            var pc = scan != null ? scan.PassthroughCam : null;
            if (pc == null || !pc.IsPlaying) { Status = "Screenshot needs the camera: allow camera access, then try again."; return null; }
            var colors = pc.GetColors();
            Vector2Int res = pc.CurrentResolution;
            if (!colors.IsCreated || colors.Length < res.x * res.y) { Status = "Camera not ready yet, try again."; return null; }
            Pose pose = pc.GetCameraPose();

            Texture2D bg = null, outTex = null; RenderTexture rt = null; GameObject camGo = null;
            var hidden = new List<GameObject>();
            try
            {
                bg = new Texture2D(res.x, res.y, TextureFormat.RGBA32, false);
                bg.SetPixelData(colors.GetSubArray(0, res.x * res.y), 0);
                bg.Apply(false);

                camGo = new GameObject("Screenshot camera");
                camGo.transform.SetPositionAndRotation(pose.position, pose.rotation);
                var cam = camGo.AddComponent<Camera>();
                cam.enabled = false;
                cam.stereoTargetEye = StereoTargetEyeMask.None;
                cam.clearFlags = CameraClearFlags.Depth;
                // Match the headset camera's view exactly, from its corner rays.
                Quaternion inv = Quaternion.Inverse(pose.rotation);
                Vector3 d0 = inv * pc.ViewportPointToRay(new Vector2(0, 0), pose).direction;
                Vector3 d1 = inv * pc.ViewportPointToRay(new Vector2(1, 1), pose).direction;
                const float n = 0.05f, f = 50f;
                cam.nearClipPlane = n; cam.farClipPlane = f;
                cam.projectionMatrix = Matrix4x4.Frustum(d0.x / d0.z * n, d1.x / d1.z * n, d0.y / d0.z * n, d1.y / d1.z * n, n, f);

                rt = new RenderTexture(res.x, res.y, 24, RenderTextureFormat.ARGB32);
                Graphics.Blit(bg, rt);
                cam.targetTexture = rt;
                // Leave the menu, laser and tags out of the picture.
                // The photo shows the real room: leave out the mesh and dot layers too.
                // In Measure the photo shows the real room, so the mesh and dot layers are left out too;
                // in the other modes the picture shows what you see (dots, mesh or model).
                var leaveOut = new List<string> { "Room2Revit Menu", "Room2Revit Laser", "Controller tags", "Scanner square", "Scanner centre", "Draw box" };
                if (RoomModel.Mode == ScanMode.Measure) leaveOut.AddRange(new[] { "Layer: Mesh", "Scan Preview" });
                foreach (var name in leaveOut)
                {
                    var g = GameObject.Find(name);
                    if (g != null && g.activeSelf) { g.SetActive(false); hidden.Add(g); }
                }
                if (_cursor != null && _cursor.gameObject.activeSelf) { _cursor.gameObject.SetActive(false); hidden.Add(_cursor.gameObject); }
                // Bigger numbers and thicker lines for the photo (they are sized for your eyes in the headset).
                var sizes = new List<(TextMesh, float)>();
                var widths = new List<(LineRenderer, float)>();
                foreach (var t in _root.GetComponentsInChildren<TextMesh>()) { sizes.Add((t, t.characterSize)); t.characterSize *= 2.5f; }
                foreach (var l in _root.GetComponentsInChildren<LineRenderer>()) { widths.Add((l, l.widthMultiplier)); l.widthMultiplier *= 2f; }
                try { cam.Render(); }
                finally
                {
                    foreach (var (t, sz) in sizes) t.characterSize = sz;
                    foreach (var (l, wd) in widths) l.widthMultiplier = wd;
                }

                var prev = RenderTexture.active;
                RenderTexture.active = rt;
                outTex = new Texture2D(res.x, res.y, TextureFormat.RGB24, false);
                outTex.ReadPixels(new Rect(0, 0, res.x, res.y), 0, 0);
                outTex.Apply(false);
                RenderTexture.active = prev;

                string dir = Path.Combine(Application.persistentDataPath, "exports");
                Directory.CreateDirectory(dir);
                string prefix = RoomModel.Mode == ScanMode.Measure ? "measure" : RoomModel.Mode == ScanMode.PointCloud ? "pointcloud"
                    : RoomModel.Mode == ScanMode.Mesh ? "mesh" : "model";
                string file = Path.Combine(dir, prefix + "_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".jpg");
                File.WriteAllBytes(file, outTex.EncodeToJPG(92));
                Shutter();
                Status = "Screenshot saved: " + Path.GetFileName(file);
                XrPointer.Buzz(0.5f);
                return file;
            }
            catch (Exception e)
            {
                Status = "Screenshot failed: " + e.Message;
                return null;
            }
            finally
            {
                foreach (var g in hidden) g.SetActive(true);
                if (camGo != null) Destroy(camGo);
                if (rt != null) { rt.Release(); Destroy(rt); }
                if (bg != null) Destroy(bg);
                if (outTex != null) Destroy(outTex);
            }
        }
    }
}
