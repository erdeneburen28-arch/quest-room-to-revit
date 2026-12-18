// Shows the Revit model (walls, doors, windows, furniture) over your real room and lets you fix it
// with the controller, the way objects work elsewhere on Quest:
// (With bare hands: pinch thumb + index = trigger, pinch thumb + middle = grip; no stick, so use
//  the menu's Lower / Taller / Turn buttons and the size buttons.)
//   Point + trigger           select an element (point at empty space + trigger = deselect)
//   Point + hold grip         grab it and move it; twist your wrist to turn furniture
//     while grabbing: stick up/down pushes it away / pulls it closer, stick left/right turns it
//   Stick (not grabbing)      resize the selected element: left/right = width,
//                             up/down = height (walls, doors, windows) or depth (furniture)
// The menu's EDIT section has: change type, delete, height -/+, turn 90 degrees, done.
//
// Moves are kept sensible: walls slide along their facing direction, doors and windows slide
// along their wall (windows also up and down), furniture slides on the floor.
using System.Collections.Generic;
using UnityEngine;

namespace RoomToRevit
{
    public class ModelPick : MonoBehaviour
    {
        public string Id;
    }

    public class ModelEditor : MonoBehaviour
    {
        static readonly Color WallColor = new Color(0.35f, 0.65f, 1f, 0.35f);
        static readonly Color DoorColor = new Color(1f, 0.6f, 0.15f, 0.6f);
        static readonly Color WindowColor = new Color(0.3f, 0.95f, 0.95f, 0.5f);
        static readonly Color FurnitureColor = new Color(0.75f, 0.5f, 1f, 0.45f);
        static readonly Color SuggestedColor = new Color(0.85f, 0.85f, 0.85f, 0.25f); // AI find, not kept yet
        static readonly Color AiGuessColor = new Color(0.25f, 0.85f, 1f, 0.45f);    // AI guess, on the AI scan sub-tab
        static readonly Color SelectedColor = new Color(1f, 0.85f, 0.2f, 0.65f);
        const float WallThickness = 0.10f;
        const float ResizeSpeed = 0.4f; // metres per second at full stick

        private RoomModel _model;
        private Transform _root;
        private readonly Dictionary<string, GameObject> _items = new Dictionary<string, GameObject>();
        private bool _visible;

        private string _selected, _hover;
        private bool _grabbing;
        private float _grabDist, _grabYaw0;
        private Vector3 _grabPoint0;
        private string _snapshot; // JSON of the element when the grab started

        public string Selected => _selected;
        /// <summary>The element under the laser (null when none).</summary>
        public string Hover => _hover;
        /// <summary>Redraw the colours (e.g. after switching to the AI scan sub-tab).</summary>
        public void Repaint() => RefreshColours();
        public bool IsGrabbing => _grabbing;
        public bool Visible => _visible;

        private void Start()
        {
            _model = FindFirstObjectByType<RoomModel>();
            if (_model != null) _model.Changed += Rebuild;
            Rebuild();
        }

        public void SetVisible(bool on)
        {
            _visible = on;
            if (_root != null) _root.gameObject.SetActive(on);
            if (!on) { _grabbing = false; }
        }

        // ---------- Drawing ----------

        public void Rebuild()
        {
            if (_root != null) Destroy(_root.gameObject);
            _items.Clear();
            _root = new GameObject("Layer: Revit model").transform;
            _root.gameObject.SetActive(_visible);
            var d = _model != null ? _model.Data : null;
            if (d == null) { _selected = null; return; }
            foreach (var w in d.walls) Make(w.id);
            foreach (var o in d.openings) Make(o.id);
            foreach (var f in d.furniture ?? new FurnitureData[0]) Make(f.id);
            if (_selected != null && !_items.ContainsKey(_selected)) _selected = null;
            RefreshColours();
        }

        private void Make(string id)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cube); // keeps its collider, so the laser can hit it
            go.name = id;
            go.transform.SetParent(_root, false);
            go.AddComponent<ModelPick>().Id = id;
            go.GetComponent<Renderer>().material = new Material(HudMenu.Mat());
            _items[id] = go;
            Place(id);
        }

        /// <summary>Puts the element's box where the data says.</summary>
        private void Place(string id)
        {
            if (!_items.TryGetValue(id, out var go)) return;
            var t = go.transform;
            var w = _model.Wall(id);
            if (w != null)
            {
                Vector3 a = _model.ToUnity(w.start, w.baseZ), b = _model.ToUnity(w.end, w.baseZ);
                Vector3 right = b - a; float len = right.magnitude;
                if (len < 1e-3f) return;
                right /= len;
                Vector3 n = RoomModel.Dir(w.normal).normalized;
                t.position = (a + b) / 2 + Vector3.up * (w.height / 2) - n * (WallThickness / 2);
                t.rotation = Quaternion.LookRotation(Vector3.Cross(right, Vector3.up), Vector3.up);
                t.localScale = new Vector3(len, w.height, WallThickness);
                return;
            }
            var o = _model.Opening(id);
            if (o != null)
            {
                Vector3 right = WallRight(o);
                t.position = _model.ToUnity(o.center);
                t.rotation = Quaternion.LookRotation(Vector3.Cross(right, Vector3.up), Vector3.up);
                t.localScale = new Vector3(o.width, o.height, WallThickness + 0.04f);
                return;
            }
            var f = _model.Furniture(id);
            if (f != null)
            {
                float a = f.angle * Mathf.Deg2Rad;
                // Revit direction (cos, sin) is Unity (cos, 0, sin).
                Vector3 right = new Vector3(Mathf.Cos(a), 0, Mathf.Sin(a));
                t.position = _model.ToUnity(f.center) + Vector3.up * (f.height / 2);
                t.rotation = Quaternion.LookRotation(Vector3.Cross(right, Vector3.up), Vector3.up);
                t.localScale = new Vector3(f.width, f.height, f.depth);
            }
        }

        private Vector3 WallRight(OpeningData o)
        {
            var w = _model.Wall(o.wallId) ?? NearestWall(o.center);
            if (w == null) return Vector3.right;
            Vector3 r = new Vector3(w.end.x - w.start.x, 0, w.end.y - w.start.y);
            return r.sqrMagnitude > 1e-6f ? r.normalized : Vector3.right;
        }

        private WallData NearestWall(Pt3 c)
        {
            WallData best = null; float bd = float.MaxValue;
            foreach (var w in _model.Data.walls)
            {
                var a = new Vector2(w.start.x, w.start.y); var b = new Vector2(w.end.x, w.end.y); var p = new Vector2(c.x, c.y);
                var ab = b - a; float t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / Mathf.Max(ab.sqrMagnitude, 1e-6f));
                float dd = (a + ab * t - p).sqrMagnitude;
                if (dd < bd) { bd = dd; best = w; }
            }
            return best;
        }

        private void RefreshColours()
        {
            foreach (var kv in _items)
            {
                Color c = BaseColour(kv.Key);
                if (kv.Key == _selected) c = SelectedColor;
                else if (kv.Key == _hover) c = Color.Lerp(c, Color.white, 0.35f);
                kv.Value.GetComponent<Renderer>().material.color = c;
            }
        }

        private Color BaseColour(string id)
        {
            if (_model.IsSuggested(id)) return HudMenu.AiTab && _model.Furniture(id) != null ? AiGuessColor : SuggestedColor;
            if (_model.Wall(id) != null) return WallColor;
            var o = _model.Opening(id);
            if (o != null) return o.kind == "door" ? DoorColor : WindowColor;
            return FurnitureColor;
        }

        // ---------- For the object edit tool ----------

        /// <summary>The box drawn for an element (its collider), or null.</summary>
        public Transform ItemTransform(string id) => id != null && _items.TryGetValue(id, out var go) ? go.transform : null;
        /// <summary>Redraws one element after its data changed (during a drag).</summary>
        public void Refresh(string id) { if (id != null) Place(id); }
        public const float Thickness = WallThickness;

        // ---------- Controller ----------

        /// <summary>Called by the menu every frame in 3D modeling mode. Returns the laser length while grabbing.</summary>
        public float? HandlePointer(Ray ray, ModelPick hit, float hitDist, bool overUi, Quaternion ctrlRot)
        {
            if (_model == null || _model.Data == null || !_visible) return null;
            string hoverId = overUi || hit == null ? null : hit.Id;
            if (hoverId != _hover) { _hover = hoverId; RefreshColours(); }

            if (_grabbing)
            {
                if (!XrPointer.Grip) { _grabbing = false; _model.MarkEdited(false); return null; }
                Vector2 stick = XrPointer.Stick;
                if (Mathf.Abs(stick.y) > 0.25f) _grabDist = Mathf.Clamp(_grabDist + stick.y * 1.5f * Time.deltaTime, 0.2f, 8f);
                float extraTurn = Mathf.Abs(stick.x) > 0.25f ? stick.x * 90f * Time.deltaTime : 0f;
                DragTo(ray.GetPoint(_grabDist), ctrlRot.eulerAngles.y, extraTurn);
                return _grabDist;
            }

            if (!overUi && XrPointer.TriggerDown)
            {
                Select(hoverId);
                XrPointer.Buzz();
            }
            if (!overUi && hoverId != null && XrPointer.GripDown)
            {
                Select(hoverId);
                StartGrab(ray.GetPoint(hitDist), hitDist, ctrlRot.eulerAngles.y);
                XrPointer.Buzz();
                return hitDist;
            }
            if (_selected != null) Resize(XrPointer.Stick);
            return null;
        }


        public void Select(string id)
        {
            _selected = id;
            RefreshColours();
        }

        private void StartGrab(Vector3 point, float dist, float yaw)
        {
            _grabbing = true;
            _grabPoint0 = point;
            _grabDist = dist;
            _grabYaw0 = yaw;
            _snapshot = Snapshot(_selected);
        }

        private string Snapshot(string id)
        {
            object e = (object)_model.Wall(id) ?? (object)_model.Opening(id) ?? _model.Furniture(id);
            return e == null ? null : JsonUtility.ToJson(e);
        }

        private void DragTo(Vector3 point, float yaw, float extraTurn)
        {
            if (_snapshot == null) return;
            Vector3 delta = point - _grabPoint0;
            string id = _selected;

            var w = _model.Wall(id);
            if (w != null)
            {
                var start = JsonUtility.FromJson<WallData>(_snapshot);
                Vector3 n = RoomModel.Dir(start.normal).normalized;
                float d = Vector3.Dot(delta, n);
                float dx = w.start.x, dy = w.start.y;
                w.start = new Pt2(start.start.x + n.x * d, start.start.y + n.z * d);
                w.end = new Pt2(start.end.x + n.x * d, start.end.y + n.z * d);
                // Doors and windows in this wall move with it.
                dx = w.start.x - dx; dy = w.start.y - dy;
                foreach (var o in _model.Data.openings)
                    if (o.wallId == id) { o.center = new Pt3(o.center.x + dx, o.center.y + dy, o.center.z); Place(o.id); }
                _model.Data.floorOutline = new Pt2[0];
                Place(id);
                return;
            }
            var op = _model.Opening(id);
            if (op != null)
            {
                var start = JsonUtility.FromJson<OpeningData>(_snapshot);
                Vector3 right = WallRight(op);
                float along = Vector3.Dot(delta, right);
                float up = op.kind == "window" ? delta.y : 0f;
                op.center = new Pt3(start.center.x + right.x * along, start.center.y + right.z * along,
                                    Mathf.Max(op.height / 2, start.center.z + up));
                Place(id);
                return;
            }
            var f = _model.Furniture(id);
            if (f != null)
            {
                var start = JsonUtility.FromJson<FurnitureData>(_snapshot);
                f.center = new Pt3(start.center.x + delta.x, start.center.y + delta.z, start.center.z);
                // Turning right in Unity is clockwise seen from above, which lowers the Revit angle.
                float turn = Mathf.DeltaAngle(_grabYaw0, yaw);
                if (extraTurn != 0) { _grabYaw0 -= extraTurn; turn = Mathf.DeltaAngle(_grabYaw0, yaw); }
                f.angle = start.angle - turn;
                Place(id);
            }
        }

        private void Resize(Vector2 stick)
        {
            float sx = Mathf.Abs(stick.x) > 0.25f ? stick.x : 0f, sy = Mathf.Abs(stick.y) > 0.25f ? stick.y : 0f;
            if (sx == 0 && sy == 0) return;
            float r = ResizeSpeed * Time.deltaTime;
            string id = _selected;

            var w = _model.Wall(id);
            if (w != null)
            {
                w.height = Mathf.Max(0.3f, w.height + sy * r);
                if (sx != 0)
                {
                    var dir = new Vector2(w.end.x - w.start.x, w.end.y - w.start.y);
                    float len = dir.magnitude;
                    if (len > 1e-3f)
                    {
                        dir /= len;
                        float grow = Mathf.Max(0.2f, len + sx * r) - len;
                        w.start = new Pt2(w.start.x - dir.x * grow / 2, w.start.y - dir.y * grow / 2);
                        w.end = new Pt2(w.end.x + dir.x * grow / 2, w.end.y + dir.y * grow / 2);
                    }
                }
                _model.Data.floorOutline = new Pt2[0];
            }
            var o = _model.Opening(id);
            if (o != null)
            {
                o.width = Mathf.Max(0.2f, o.width + sx * r);
                float h = Mathf.Max(0.2f, o.height + sy * r);
                if (o.kind == "door") o.center = new Pt3(o.center.x, o.center.y, o.center.z + (h - o.height) / 2); // bottom stays on the floor
                o.height = h;
            }
            var f = _model.Furniture(id);
            if (f != null)
            {
                f.width = Mathf.Max(0.1f, f.width + sx * r);
                f.depth = Mathf.Max(0.1f, f.depth + sy * r);
            }
            _model.MarkEdited(false);
            Place(id);
        }

        // ---------- Menu actions ----------

        public void ChangeType() { if (_selected != null) { _model.CycleKind(_selected); } }
        public void DeleteSelected() { if (_selected != null) { var id = _selected; _selected = null; _model.Delete(id); } }
        public void Deselect() => Select(null);

        public void AdjustHeight(float metres)
        {
            if (_selected == null) return;
            var w = _model.Wall(_selected); if (w != null) w.height = Mathf.Max(0.3f, w.height + metres);
            var o = _model.Opening(_selected);
            if (o != null)
            {
                float h = Mathf.Max(0.2f, o.height + metres);
                if (o.kind == "door") o.center = new Pt3(o.center.x, o.center.y, o.center.z + (h - o.height) / 2);
                o.height = h;
            }
            var f = _model.Furniture(_selected); if (f != null) f.height = Mathf.Max(0.05f, f.height + metres);
            _model.MarkEdited(false);
            Place(_selected);
        }

        public void Turn90()
        {
            var f = _selected != null ? _model.Furniture(_selected) : null;
            if (f == null) return;
            f.angle = (f.angle + 90f) % 360f;
            _model.MarkEdited(false);
            Place(_selected);
        }

        /// <summary>One line describing the selected element, for the menu.</summary>
        public string Describe()
        {
            if (_selected == null || _model?.Data == null) return "";
            var w = _model.Wall(_selected);
            if (w != null)
            {
                float len = new Vector2(w.end.x - w.start.x, w.end.y - w.start.y).magnitude;
                return $"Wall {w.id}: {Cm(len)} long, {Cm(w.height)} high" + (w.suggested ? "  (guess: Keep sends it to Revit)" : "");
            }
            var o = _model.Opening(_selected);
            if (o != null) return $"{Title(o.kind)}: {Cm(o.width)} x {Cm(o.height)}" + (o.suggested ? "  (guess: Keep sends it to Revit)" : "");
            var f = _model.Furniture(_selected);
            if (f != null) return $"{Title(f.kind)}: {Cm(f.width)} x {Cm(f.depth)}, {Cm(f.height)} high"
                                  + (f.suggested ? "  (guess: Keep sends it to Revit)" : "");
            return "";
        }

        public bool SelectedIsSuggestion => _selected != null && _model != null && _model.IsSuggested(_selected);
        public void KeepSelected() { if (_selected != null) _model.Keep(_selected); }

        public bool SelectedIsFurniture => _selected != null && _model?.Furniture(_selected) != null;
        public bool SelectedHasType => _selected != null && (_model?.Furniture(_selected) != null || _model?.Opening(_selected) != null);

        private static string Cm(float m) => $"{Mathf.RoundToInt(m * 100)} cm";
        private static string Title(string s) => string.IsNullOrEmpty(s) ? "" : char.ToUpper(s[0]) + s.Substring(1);
    }
}
