// Object edit (3D modeling mode): reshape walls, doors, windows and furniture right on the boxes,
// a bit like SketchUp.
//
// The laser is a pointer. On an element it finds what you point at:
//   corner  a node appears there (bigger after half a second)
//   edge    the edge lights up (thicker after half a second)
//   face    the face lights up after half a second
// Hold the trigger to grab it, move the controller, let go:
//   face            push / pull that face (the opposite face stays put)
//   corner          stretch the box towards that corner (opposite corner stays put)
//   upright edge    turn furniture round its middle (snaps to right angles); on walls, stretch
//   level edge      stretch in the two directions across the edge
// Walls: pushing the wall's face moves the whole wall; walls joined to it follow, and its doors
// and windows move with it. Doors and windows stay in their wall.
// Grip still grabs and moves the whole element. "Undo" (or Y) puts back the last change.
// Like other VR modelling apps: sizes go in whole centimetres, and a face you push or pull
// snaps to the faces of other elements (a wall, a table top...) when it comes within 3 cm.
using System.Collections.Generic;
using UnityEngine;

namespace RoomToRevit
{
    public class ObjectEditTool : MonoBehaviour
    {
        public bool On { get; private set; }

        /// <summary>Edit tab tools (picked on the A tool wheel): what the trigger grabs.</summary>
        public enum Tool { Move, PushPull, Edge, Corner }
        public Tool Current { get; set; } = Tool.PushPull;
        public static readonly string[] ToolNames = { "Move", "Push / pull", "Move edge", "Move corner" };

        private enum Kind { None, Corner, Edge, Face, Move }

        private struct Feature
        {
            public Kind Kind;
            public Vector3Int S;  // corner: signs on x, y, z; edge: 0 on its own axis; face: one non-zero
            public int Axis;      // edge: the axis it runs along; face: its normal axis
            public bool Same(Feature o) => Kind == o.Kind && S == o.S && Axis == o.Axis;
        }

        private RoomModel _model;
        private ModelEditor _editor;
        private string _hoverId;
        private Feature _hover;
        private float _hoverTime;

        // Dragging
        private bool _dragging;
        private string _dragId;
        private Feature _drag;
        private Vector3 _c0, _size0, _p0;
        private Quaternion _r0;
        private float _dist0;
        private string _undo;          // the whole model before the last change
        private Vector3 _wallN0;       // wall: normal at the start of the drag

        // Drawing
        private Transform _node;
        private LineRenderer _edgeLine, _faceLine;
        private TextMesh _readout;

        private void Start()
        {
            _model = FindFirstObjectByType<RoomModel>();
            _editor = FindFirstObjectByType<ModelEditor>();
            var node = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            Destroy(node.GetComponent<Collider>());
            node.GetComponent<Renderer>().material = new Material(HudMenu.Mat()) { color = new Color(1f, 0.85f, 0.2f, 0.95f) };
            _node = node.transform;
            _edgeLine = Line(new Color(1f, 0.85f, 0.2f, 0.95f));
            _faceLine = Line(new Color(0.3f, 0.9f, 1f, 0.9f));
            _faceLine.loop = true;
            var t = new GameObject("Object edit readout").AddComponent<TextMesh>();
            var font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            t.font = font; t.fontSize = 64; t.characterSize = 0.0016f;
            t.anchor = TextAnchor.LowerCenter; t.alignment = TextAlignment.Center;
            t.GetComponent<MeshRenderer>().sharedMaterial = font.material;
            _readout = t;
            HideAll();
        }

        private static LineRenderer Line(Color c)
        {
            var lr = new GameObject("Object edit line").AddComponent<LineRenderer>();
            lr.material = new Material(HudMenu.Mat()) { color = c };
            lr.startColor = lr.endColor = c;
            lr.useWorldSpace = true;
            lr.positionCount = 0;
            return lr;
        }

        public void Toggle()
        {
            On = !On;
            if (!On) { _dragging = false; HideAll(); }
        }

        public void Off() { if (On) Toggle(); }

        /// <summary>The element under the laser (for B = delete in the Edit tab).</summary>
        public string HoverId => _hoverId;
        public bool Dragging => _dragging;
        public bool CanUndo => _model != null && _model.CanUndo;
        public bool CanRedo => _model != null && _model.CanRedo;

        public void Undo() { if (!_dragging) _model?.Undo(); }
        public void Redo() { if (!_dragging) _model?.Redo(); }

        private void HideAll()
        {
            if (_node != null) _node.gameObject.SetActive(false);
            if (_edgeLine != null) _edgeLine.positionCount = 0;
            if (_faceLine != null) _faceLine.positionCount = 0;
            if (_readout != null) _readout.gameObject.SetActive(false);
        }

        // ---------- Every frame (from the menu, in 3D modeling mode with Object edit on) ----------

        /// <summary>Returns the laser length when on an element.</summary>
        public float? HandlePointer(Ray ray, bool overUi)
        {
            if (_model?.Data == null || _editor == null || !_editor.Visible) { HideAll(); return null; }
            if (!_dragging && OVRInput.GetDown(OVRInput.Button.Four)) { Undo(); XrPointer.Buzz(0.2f); } // Y

            if (_dragging)
            {
                if (!XrPointer.Trigger) { EndDrag(); return null; }
                Vector2 stick = XrPointer.Stick;
                if (Mathf.Abs(stick.y) > 0.25f) _dist0 = Mathf.Clamp(_dist0 + stick.y * 1.5f * Time.deltaTime, 0.2f, 8f);
                DragTo(ray);
                return _dist0;
            }

            if (overUi) { HideAll(); _hoverId = null; return null; }

            // What is the laser on?
            string id = null; RaycastHit hit = default; float best = float.MaxValue;
            foreach (var h in Physics.RaycastAll(ray, 10f))
            {
                var pick = h.collider.GetComponent<ModelPick>();
                if (pick == null || h.distance >= best) continue;
                best = h.distance; id = pick.Id; hit = h;
            }
            if (id == null) { HideAll(); _hoverId = null; return null; }

            var t = _editor.ItemTransform(id);
            var f = Current == Tool.Move ? new Feature { Kind = Kind.Move } : FeatureAt(t, hit.point, hit.distance, id);
            if (id != _hoverId || !f.Same(_hover)) { _hoverId = id; _hover = f; _hoverTime = Time.time; }
            bool held = Time.time - _hoverTime >= 0.5f;
            Show(t, f, held);

            if (XrPointer.TriggerDown)
            {
                StartDrag(id, t, f, hit.point, hit.distance);
                XrPointer.Buzz(0.2f);
            }
            return hit.distance;
        }

        // ---------- Finding the corner, edge or face ----------

        private Feature FeatureAt(Transform t, Vector3 p, float dist, string id)
        {
            Vector3 half = t.localScale / 2;
            Vector3 l = Quaternion.Inverse(t.rotation) * (p - t.position); // metres, in the box's axes
            float cornerR = Mathf.Max(0.06f, 0.025f * dist), edgeR = Mathf.Max(0.035f, 0.015f * dist);
            bool opening = _model.Opening(id) != null;

            // Nearness to each side, per axis (in metres).
            var near = new Vector3(half.x - Mathf.Abs(l.x), half.y - Mathf.Abs(l.y), half.z - Mathf.Abs(l.z));
            var sign = new Vector3Int(l.x >= 0 ? 1 : -1, l.y >= 0 ? 1 : -1, l.z >= 0 ? 1 : -1);
            // Doors/windows: only their outline on the wall matters (x and y).
            if (opening) near.z = 0;

            // The tool picked on the wheel decides what the laser grabs.
            if (Current == Tool.Corner)
                return new Feature { Kind = Kind.Corner, S = opening ? new Vector3Int(sign.x, sign.y, 0) : sign };
            if (Current == Tool.Edge && !opening)
            {
                int ea = 0; float bestSum = float.MaxValue;
                for (int a = 0; a < 3; a++) { float sum = near[(a + 1) % 3] + near[(a + 2) % 3]; if (sum < bestSum) { bestSum = sum; ea = a; } }
                var es = sign; es[ea] = 0;
                return new Feature { Kind = Kind.Edge, Axis = ea, S = es };
            }
            if (Current == Tool.PushPull || Current == Tool.Edge)
            {
                int fa = 0;
                for (int a = 1; a < 3; a++) if (near[a] < near[fa]) fa = a;
                if (opening && fa == 2) fa = near.x < near.y ? 0 : 1;
                var ffs = Vector3Int.zero; ffs[fa] = sign[fa];
                return new Feature { Kind = Kind.Face, Axis = fa, S = ffs };
            }

            if (!opening && near.x < cornerR && near.y < cornerR && near.z < cornerR)
                return new Feature { Kind = Kind.Corner, S = sign };
            if (opening && near.x < cornerR && near.y < cornerR)
                return new Feature { Kind = Kind.Corner, S = new Vector3Int(sign.x, sign.y, 0) };

            // Edge: near two sides at once.
            for (int a = 0; a < 3; a++)
            {
                int b = (a + 1) % 3, c = (a + 2) % 3;
                if (opening) break; // doors/windows: corners and sides only
                if (near[b] < edgeR && near[c] < edgeR)
                {
                    var s = sign; s[a] = 0;
                    return new Feature { Kind = Kind.Edge, Axis = a, S = s };
                }
            }

            // Face: the side the laser is nearest to.
            int ax = 0;
            for (int a = 1; a < 3; a++) if (near[a] < near[ax]) ax = a;
            if (opening && ax == 2) ax = near.x < near.y ? 0 : 1;
            var fs = Vector3Int.zero; fs[ax] = sign[ax];
            return new Feature { Kind = Kind.Face, Axis = ax, S = fs };
        }

        // ---------- Highlights ----------

        private void Show(Transform t, Feature f, bool held)
        {
            Vector3 half = t.localScale / 2;
            Vector3 W(Vector3 local) => t.position + t.rotation * local;
            _node.gameObject.SetActive(false);
            _edgeLine.positionCount = 0;
            _faceLine.positionCount = 0;
            switch (f.Kind)
            {
                case Kind.Corner:
                    _node.gameObject.SetActive(true);
                    _node.position = W(Vector3.Scale(half, f.S));
                    _node.localScale = Vector3.one * (held ? 0.06f : 0.03f);
                    break;
                case Kind.Edge:
                {
                    Vector3 a = Vector3.Scale(half, f.S), b = a;
                    a[f.Axis] = -half[f.Axis]; b[f.Axis] = half[f.Axis];
                    _edgeLine.widthMultiplier = held ? 0.025f : 0.01f;
                    _edgeLine.positionCount = 2;
                    _edgeLine.SetPosition(0, W(a)); _edgeLine.SetPosition(1, W(b));
                    break;
                }
                case Kind.Face:
                {
                    if (!held) break;
                    int u = (f.Axis + 1) % 3, v = (f.Axis + 2) % 3;
                    var pts = new Vector3[4];
                    for (int i = 0; i < 4; i++)
                    {
                        Vector3 l = Vector3.zero;
                        l[f.Axis] = half[f.Axis] * f.S[f.Axis];
                        l[u] = half[u] * (i == 0 || i == 3 ? -1 : 1);
                        l[v] = half[v] * (i < 2 ? -1 : 1);
                        pts[i] = W(l * 1.001f);
                    }
                    _faceLine.widthMultiplier = 0.015f;
                    _faceLine.positionCount = 4;
                    _faceLine.SetPositions(pts);
                    break;
                }
                case Kind.Move:
                {
                    // Move tool: outline the bottom of the whole element.
                    var pts = new Vector3[4];
                    for (int i = 0; i < 4; i++)
                        pts[i] = W(new Vector3(half.x * (i == 0 || i == 3 ? -1 : 1), -half.y, half.z * (i < 2 ? -1 : 1)) * 1.001f);
                    _faceLine.widthMultiplier = held ? 0.02f : 0.01f;
                    _faceLine.positionCount = 4;
                    _faceLine.SetPositions(pts);
                    break;
                }
            }
        }

        // ---------- Dragging ----------

        private void StartDrag(string id, Transform t, Feature f, Vector3 point, float dist)
        {
            _undo = _model.DataJson();
            _model.Remember();
            _dragging = true;
            _dragId = id; _drag = f;
            _c0 = t.position; _r0 = t.rotation; _size0 = t.localScale;
            _p0 = point; _dist0 = dist;
            var w = _model.Wall(id);
            if (w != null) _wallN0 = RoomModel.Dir(w.normal).normalized;
            _editor.Select(id);
        }

        private void DragTo(Ray ray)
        {
            Vector3 p = ray.GetPoint(_dist0);
            Vector3 d = Quaternion.Inverse(_r0) * (p - _p0); // movement in the box's axes
            Vector3 size = _size0, c = _c0; Quaternion r = _r0;
            bool isWall = _model.Wall(_dragId) != null, isOpening = _model.Opening(_dragId) != null;
            const float min = 0.05f;

            switch (_drag.Kind)
            {
                case Kind.Move:
                {
                    // The whole element follows the laser point: across the floor (furniture, walls), along its wall (doors, windows).
                    Vector3 m = p - _p0;
                    if (isOpening) { Vector3 right = _r0 * Vector3.right; m = right * Vector3.Dot(m, right) + Vector3.up * m.y; }
                    else m.y = 0;
                    m = new Vector3(Mathf.Round(m.x * 100f) / 100f, Mathf.Round(m.y * 100f) / 100f, Mathf.Round(m.z * 100f) / 100f);
                    if (isWall) { MoveWall(_dragId, m); ShowReadout(p, $"Moved {m.magnitude * 100:0} cm"); return; }
                    c = _c0 + m;
                    Apply(c, r, size);
                    ShowReadout(p, $"Moved {m.magnitude * 100:0} cm");
                    return;
                }
                case Kind.Face:
                {
                    int a = _drag.Axis; float s = _drag.S[a];
                    // Push/pull: where the laser comes closest to the line through the face, along its normal.
                    Vector3 n = _r0 * AxisVec(a) * s;
                    float move = Mathf.Round(ClosestAlong(ray, _p0, n) * 100f) / 100f; // whole cm
                    move = SnapFace(_c0 + n * (_size0[a] / 2), n, move);
                    if (isWall && a == 2) { MoveWall(_dragId, n * move); ShowReadout(p, $"Moved {move * 100:0} cm"); return; }
                    float grow = Mathf.Max(min - size[a], move);
                    size[a] += grow;
                    c += n * (grow / 2);
                    break;
                }
                case Kind.Corner:
                    for (int a = 0; a < 3; a++)
                    {
                        if (_drag.S[a] == 0 || (isWall && a == 2)) continue;
                        float grow = Mathf.Max(min - size[a], Mathf.Round(d[a] * _drag.S[a] * 100f) / 100f);
                        size[a] += grow;
                        c += _r0 * AxisVec(a) * (grow / 2 * _drag.S[a]);
                    }
                    break;
                case Kind.Edge:
                    if (_drag.Axis == 1 && !isWall && !isOpening)
                    {
                        // Turn round the middle, like turning a table by its corner.
                        Vector3 a0 = _p0 - _c0, a1 = p - _c0; a0.y = 0; a1.y = 0;
                        float ang = Vector3.SignedAngle(a0, a1, Vector3.up);
                        float yaw = (r.eulerAngles.y + ang);
                        float snapped = Mathf.Round(yaw / 90f) * 90f;
                        if (Mathf.Abs(Mathf.DeltaAngle(yaw, snapped)) < 4f) ang += Mathf.DeltaAngle(yaw, snapped);
                        r = Quaternion.AngleAxis(ang, Vector3.up) * _r0;
                        ShowReadout(p, $"Turned {ang:0}°");
                        Apply(c, r, size);
                        return;
                    }
                    for (int a = 0; a < 3; a++)
                    {
                        if (a == _drag.Axis || _drag.S[a] == 0 || (isWall && a == 2)) continue;
                        float grow = Mathf.Max(min - size[a], Mathf.Round(d[a] * _drag.S[a] * 100f) / 100f);
                        size[a] += grow;
                        c += _r0 * AxisVec(a) * (grow / 2 * _drag.S[a]);
                    }
                    break;
            }
            Apply(c, r, size);
            ShowReadout(p, isOpening ? $"{size.x * 100:0} x {size.y * 100:0} cm"
                       : isWall ? $"{size.x * 100:0} long, {size.y * 100:0} high (cm)"
                       : $"{size.x * 100:0} x {size.z * 100:0} x {size.y * 100:0} cm");
        }

        /// <summary>
        /// The face (starting at face0, facing n) moved by `move`: if that comes within 3 cm of a
        /// parallel face of another element, land exactly on it.
        /// </summary>
        private float SnapFace(Vector3 face0, Vector3 n, float move)
        {
            float here = Vector3.Dot(face0, n) + move, best = 0.03f, snapped = move;
            foreach (var id in _model.AllIds())
            {
                if (id == _dragId) continue;
                var t = _editor.ItemTransform(id);
                if (t == null) continue;
                for (int a = 0; a < 3; a++)
                {
                    Vector3 ax = t.rotation * AxisVec(a);
                    if (Mathf.Abs(Vector3.Dot(ax, n)) < 0.98f) continue;
                    float centre = Vector3.Dot(t.position, n), half = t.localScale[a] / 2;
                    foreach (float plane in new[] { centre - half, centre + half })
                        if (Mathf.Abs(plane - here) < best) { best = Mathf.Abs(plane - here); snapped = move + plane - here; }
                }
            }
            if (snapped != move && !_snapped) XrPointer.Buzz(0.1f);
            _snapped = snapped != move;
            return snapped;
        }
        private bool _snapped;

        private static Vector3 AxisVec(int a) => a == 0 ? Vector3.right : a == 1 ? Vector3.up : Vector3.forward;

        /// <summary>How far along direction n (from p0) the laser ray comes closest.</summary>
        private static float ClosestAlong(Ray ray, Vector3 p0, Vector3 n)
        {
            Vector3 w = p0 - ray.origin;
            float b = Vector3.Dot(n, ray.direction), dn = Vector3.Dot(n, w), dr = Vector3.Dot(ray.direction, w);
            float den = 1 - b * b;
            if (den < 1e-4f) return 0;
            return (b * dr - dn) / den;
        }

        /// <summary>Writes the new box back into the element's data and redraws it.</summary>
        private void Apply(Vector3 c, Quaternion r, Vector3 size)
        {
            float floorY = _model.FloorY;
            var f = _model.Furniture(_dragId);
            if (f != null)
            {
                Vector3 right = r * Vector3.right;
                f.center = RoomModel.ToRevit(c - Vector3.up * (size.y / 2), floorY);
                f.width = size.x; f.depth = size.z; f.height = size.y;
                f.angle = Mathf.Atan2(right.z, right.x) * Mathf.Rad2Deg;
            }
            var o = _model.Opening(_dragId);
            if (o != null)
            {
                o.center = RoomModel.ToRevit(c, floorY);
                o.width = size.x; o.height = size.y;
            }
            var w = _model.Wall(_dragId);
            if (w != null)
            {
                Vector3 right = r * Vector3.right;
                Vector3 mid = c - Vector3.up * (size.y / 2) + _wallN0 * (ModelEditor.Thickness / 2);
                Vector3 s = mid - right * (size.x / 2), e = mid + right * (size.x / 2);
                Vector2 oldS = new Vector2(w.start.x, w.start.y), oldE = new Vector2(w.end.x, w.end.y);
                w.start = RoomModel.ToRevit2(s); w.end = RoomModel.ToRevit2(e);
                w.baseZ = mid.y - floorY; w.height = size.y;
                // A wall joined at a moved end follows it.
                FollowEnd(w, oldS, new Vector2(w.start.x, w.start.y));
                FollowEnd(w, oldE, new Vector2(w.end.x, w.end.y));
            }
            _editor.Refresh(_dragId);
            _model.MarkEdited(false);
        }

        /// <summary>Moves the whole wall along its normal; neighbours stretch to meet it, its doors and windows go with it.</summary>
        private void MoveWall(string id, Vector3 move)
        {
            // Start from the wall as it was when the drag began (the undo copy), so it doesn't drift.
            var before = JsonUtility.FromJson<RoomData>(_undo);
            var w0 = System.Array.Find(before.walls, x => x.id == id);
            var w = _model.Wall(id);
            if (w0 == null || w == null) return;
            Vector2 m = new Vector2(move.x, move.z);
            w.start = new Pt2(w0.start.x + m.x, w0.start.y + m.y);
            w.end = new Pt2(w0.end.x + m.x, w0.end.y + m.y);
            foreach (var o in _model.Data.openings)
            {
                if (o.wallId != id) continue;
                var o0 = System.Array.Find(before.openings, x => x.id == o.id);
                if (o0 != null) o.center = new Pt3(o0.center.x + m.x, o0.center.y + m.y, o0.center.z);
                _editor.Refresh(o.id);
            }
            // Joined walls: their end that met this wall slides along their own line to the new line.
            foreach (var n in _model.Data.walls)
            {
                if (n.id == id) continue;
                var n0 = System.Array.Find(before.walls, x => x.id == n.id);
                if (n0 == null) continue;
                bool changed = false;
                foreach (bool atStart in new[] { true, false })
                {
                    Vector2 q = atStart ? new Vector2(n0.start.x, n0.start.y) : new Vector2(n0.end.x, n0.end.y);
                    if (Vector2.Distance(q, new Vector2(w0.start.x, w0.start.y)) > 0.05f && Vector2.Distance(q, new Vector2(w0.end.x, w0.end.y)) > 0.05f) continue;
                    Vector2 other = atStart ? new Vector2(n0.end.x, n0.end.y) : new Vector2(n0.start.x, n0.start.y);
                    if (!Intersect(other, q - other, new Vector2(w.start.x, w.start.y), new Vector2(w.end.x - w.start.x, w.end.y - w.start.y), out var x)) continue;
                    if (atStart) n.start = new Pt2(x.x, x.y); else n.end = new Pt2(x.x, x.y);
                    changed = true;
                }
                if (changed) _editor.Refresh(n.id);
            }
            _editor.Refresh(id);
            _model.MarkEdited(false);
        }

        private void FollowEnd(WallData w, Vector2 oldEnd, Vector2 newEnd)
        {
            if (Vector2.Distance(oldEnd, newEnd) < 1e-4f) return;
            foreach (var n in _model.Data.walls)
            {
                if (n == w) continue;
                if (Vector2.Distance(new Vector2(n.start.x, n.start.y), oldEnd) < 0.05f) { n.start = new Pt2(newEnd.x, newEnd.y); _editor.Refresh(n.id); }
                if (Vector2.Distance(new Vector2(n.end.x, n.end.y), oldEnd) < 0.05f) { n.end = new Pt2(newEnd.x, newEnd.y); _editor.Refresh(n.id); }
            }
        }

        private static bool Intersect(Vector2 p, Vector2 r, Vector2 q, Vector2 s, out Vector2 x)
        {
            x = default;
            float den = r.x * s.y - r.y * s.x;
            if (Mathf.Abs(den) < 1e-6f) return false;
            float t = ((q.x - p.x) * s.y - (q.y - p.y) * s.x) / den;
            x = p + r * t;
            return true;
        }

        private void EndDrag()
        {
            _dragging = false;
            _readout.gameObject.SetActive(false);
            _model.MarkEdited(true); // redraw everything
            XrPointer.Buzz(0.15f);
        }

        private void ShowReadout(Vector3 p, string text)
        {
            var cam = Camera.main;
            _readout.gameObject.SetActive(true);
            _readout.text = text;
            _readout.transform.position = p + Vector3.up * 0.06f;
            if (cam != null) _readout.transform.rotation = Quaternion.LookRotation(_readout.transform.position - cam.transform.position, Vector3.up);
        }
    }
}
