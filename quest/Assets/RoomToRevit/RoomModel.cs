// The editable Revit model of the room: walls, doors, windows and furniture.
// It is read from the headset's room setup (Meta MR Utility Kit) and then changed by your
// edits in the headset (ModelEditor). "Send to Revit" in 3D modeling mode sends this.
//
// Also holds which scan mode is active:
//   Revit model - walls, doors, windows, furniture (from the room setup, plus your edits)
//   Point cloud - the coloured dots and camera photos of the walk-around scan
using System;
using System.Collections.Generic;
using Meta.XR.MRUtilityKit;
using UnityEngine;

namespace RoomToRevit
{
    public enum ScanMode { Model, PointCloud, Measure, Mesh }

    public class RoomModel : MonoBehaviour
    {
        public static ScanMode Mode = ScanMode.Model;
        public static event Action ModeChanged;

        public static void SetMode(ScanMode m)
        {
            if (Mode == m) return;
            Mode = m;
            ModeChanged?.Invoke();
        }

        public static readonly string[] FurnitureKinds =
            { "desk", "table", "chair", "sofa", "storage", "bed", "screen", "lamp", "plant", "toilet", "sink", "fridge", "appliance", "other" };
        public static readonly string[] OpeningKinds = { "door", "window" };

        /// <summary>Current model in Revit axes (metres), or null before the room is loaded.</summary>
        public RoomData Data { get; private set; }
        /// <summary>Height of the scanned floor in Unity coordinates.</summary>
        public float FloorY { get; private set; }
        public bool Edited { get; private set; }
        /// <summary>Raised when elements are added, removed or replaced (not during a drag).</summary>
        public event Action Changed;

        private void Start()
        {
            // The app builds the room itself (RoomBuilderTool); Meta's room setup is not used.
            EnsureData();
        }

        /// <summary>Reads the room setup again, dropping your edits.</summary>
        public void ResetFromRoom()
        {
            var room = MRUK.Instance != null ? MRUK.Instance.GetCurrentRoom() : null;
            if (room == null) { Data = null; FloorY = 0; }
            else
            {
                FloorY = room.FloorAnchor != null ? room.FloorAnchor.transform.position.y : 0f;
                Data = Build(room, FloorY);
            }
            Edited = false;
            _rejected.Clear();
            Changed?.Invoke();
        }

        /// <summary>Ids of every wall, door, window and piece of furniture.</summary>
        public List<string> AllIds()
        {
            var ids = new List<string>();
            if (Data == null) return ids;
            foreach (var w in Data.walls ?? new WallData[0]) ids.Add(w.id);
            foreach (var o in Data.openings ?? new OpeningData[0]) ids.Add(o.id);
            foreach (var f in Data.furniture ?? new FurnitureData[0]) ids.Add(f.id);
            return ids;
        }

        /// <summary>The whole model as text (for undo).</summary>
        public string DataJson() => Data == null ? null : JsonUtility.ToJson(Data);

        // ---------- Undo / redo (3D modeling: Edit tab stick left / right, Y) ----------

        private readonly List<string> _undo = new List<string>(), _redo = new List<string>();
        public bool CanUndo => _undo.Count > 0;
        public bool CanRedo => _redo.Count > 0;

        /// <summary>Call just before a change, so it can be undone.</summary>
        public void Remember()
        {
            EnsureData();
            _undo.Add(DataJson());
            if (_undo.Count > 50) _undo.RemoveAt(0);
            _redo.Clear();
        }

        public bool Undo()
        {
            if (_undo.Count == 0) return false;
            _redo.Add(DataJson());
            string j = _undo[_undo.Count - 1]; _undo.RemoveAt(_undo.Count - 1);
            SetDataJson(j);
            return true;
        }

        public bool Redo()
        {
            if (_redo.Count == 0) return false;
            _undo.Add(DataJson());
            string j = _redo[_redo.Count - 1]; _redo.RemoveAt(_redo.Count - 1);
            SetDataJson(j);
            return true;
        }

        /// <summary>Adds a raised / lowered floor or ceiling area (Tap walls with Levels).</summary>
        public void AddLevelArea(string kind, List<Vector3> corners)
        {
            EnsureData();
            if (corners == null || corners.Count < 3) return;
            Remember();
            float y = 0; foreach (var c in corners) y += c.y; y /= corners.Count;
            var pts = new Pt2[corners.Count];
            for (int i = 0; i < corners.Count; i++) pts[i] = ToRevit2(corners[i]);
            var a = new LevelAreaData { kind = kind, points = pts, z = y - FloorY };
            Data.levelAreas = new List<LevelAreaData>(Data.levelAreas ?? new LevelAreaData[0]) { a }.ToArray();
            MarkEdited(true);
        }

        public void SetDataJson(string json)
        {
            if (string.IsNullOrEmpty(json)) return;
            Data = JsonUtility.FromJson<RoomData>(json);
            Edited = true;
            Changed?.Invoke();
        }

        /// <summary>Start over: no walls, doors, windows or furniture.</summary>
        public void Clear()
        {
            Data = null;
            EnsureData();
            Edited = false;
            _rejected.Clear();
            Changed?.Invoke();
        }

        /// <summary>Makes an empty model (no walls yet) so things can be added before a room exists.</summary>
        public void EnsureData()
        {
            if (Data != null) return;
            Data = new RoomData { floorOutline = new Pt2[0], walls = new WallData[0], openings = new OpeningData[0], furniture = new FurnitureData[0], ceilingHeight = 2.7f };
            FloorY = 0f; // floor-level tracking: Unity y = 0 is the floor
            Changed?.Invoke();
        }

        /// <summary>
        /// Replaces walls, doors and windows with ones built by the app (tapping or from the scan).
        /// Furniture is kept, moved to the new floor height.
        /// </summary>
        public void SetBuilt(RoomData built, float floorY)
        {
            var old = Data?.furniture ?? new FurnitureData[0];
            float shift = Data != null ? FloorY - floorY : 0f;
            foreach (var f in old) f.center.z += shift;
            built.furniture = old;
            built.floorOutline ??= new Pt2[0];
            Data = built;
            FloorY = floorY;
            Edited = true;
            Changed?.Invoke();
        }

        /// <summary>Loads a model saved on the headset (Files > Import last saved).</summary>
        public void LoadSaved(RoomData d, float floorY)
        {
            d.floorOutline ??= new Pt2[0];
            d.walls ??= new WallData[0];
            d.openings ??= new OpeningData[0];
            d.furniture ??= new FurnitureData[0];
            Data = d;
            FloorY = floorY;
            Edited = true;
            _rejected.Clear();
            Changed?.Invoke();
        }

        public void MarkEdited(bool structural)
        {
            Edited = true;
            if (structural) Changed?.Invoke();
        }

        /// <summary>A copy to send, so later edits don't change a message being sent.</summary>
        /// <summary>A copy to send to Revit: AI suggestions you haven't kept are left out.</summary>
        public RoomData CopyForSending()
        {
            if (Data == null) return null;
            return KeptOnly(JsonUtility.FromJson<RoomData>(JsonUtility.ToJson(Data)));
        }

        /// <summary>A full copy for saving on the headset: grey guesses stay in, still as guesses.</summary>
        public RoomData CopyAll() => Data == null ? null : JsonUtility.FromJson<RoomData>(JsonUtility.ToJson(Data));

        /// <summary>Drops the grey guesses (they never go to Revit).</summary>
        public static RoomData KeptOnly(RoomData copy)
        {
            copy.walls = Array.FindAll(copy.walls ?? new WallData[0], w => !w.suggested);
            var wallIds = new HashSet<string>();
            foreach (var w in copy.walls) wallIds.Add(w.id);
            copy.openings = Array.FindAll(copy.openings ?? new OpeningData[0],
                o => !o.suggested && (string.IsNullOrEmpty(o.wallId) || wallIds.Contains(o.wallId)));
            copy.furniture = Array.FindAll(copy.furniture ?? new FurnitureData[0], f => !f.suggested);
            return copy;
        }

        /// <summary>True for a grey guess (from the AI or the automatic room builder) not kept yet.</summary>
        public bool IsSuggested(string id) =>
            Wall(id)?.suggested == true || Opening(id)?.suggested == true || Furniture(id)?.suggested == true;

        /// <summary>How many guesses are waiting for Keep or Delete.</summary>
        public int SuggestionCount
        {
            get
            {
                if (Data == null) return 0;
                int n = 0;
                foreach (var w in Data.walls ?? new WallData[0]) if (w.suggested) n++;
                foreach (var o in Data.openings ?? new OpeningData[0]) if (o.suggested) n++;
                foreach (var f in Data.furniture ?? new FurnitureData[0]) if (f.suggested) n++;
                return n;
            }
        }

        /// <summary>Keep a guess: it will be sent to Revit. Keeping a door or window keeps its wall too.</summary>
        public void Keep(string id)
        {
            var w = Wall(id); if (w != null) w.suggested = false;
            var o = Opening(id);
            if (o != null) { o.suggested = false; var host = Wall(o.wallId); if (host != null) host.suggested = false; }
            var f = Furniture(id); if (f != null) f.suggested = false;
            MarkEdited(true);
        }

        /// <summary>Keep every guess at once.</summary>
        public void KeepAll()
        {
            if (Data == null) return;
            foreach (var w in Data.walls ?? new WallData[0]) w.suggested = false;
            foreach (var o in Data.openings ?? new OpeningData[0]) o.suggested = false;
            foreach (var f in Data.furniture ?? new FurnitureData[0]) f.suggested = false;
            MarkEdited(true);
        }

        // AI suggestions you deleted: the AI won't suggest the same thing there again.
        private readonly List<FurnitureData> _rejected = new List<FurnitureData>();

        // ---------- Finding and changing elements ----------

        public WallData Wall(string id) => Array.Find(Data?.walls ?? new WallData[0], w => w.id == id);
        public OpeningData Opening(string id) => Array.Find(Data?.openings ?? new OpeningData[0], o => o.id == id);
        public FurnitureData Furniture(string id) => Array.Find(Data?.furniture ?? new FurnitureData[0], f => f.id == id);

        public void Delete(string id)
        {
            if (Data == null) return;
            Remember();
            bool wall = Wall(id) != null;
            var gone = Furniture(id);
            if (gone != null && gone.suggested) _rejected.Add(gone);
            Data.walls = Array.FindAll(Data.walls, w => w.id != id);
            Data.openings = Array.FindAll(Data.openings, o => o.id != id && (!wall || o.wallId != id));
            Data.furniture = Array.FindAll(Data.furniture, f => f.id != id);
            if (wall) Data.floorOutline = new Pt2[0]; // Revit redraws the floor from the walls
            MarkEdited(true);
        }

        /// <summary>
        /// Adds a piece of furniture found by the AI, unless the room already has one of that
        /// kind there (from room setup or an earlier find). Returns its id, or null if skipped.
        /// </summary>
        public string AddFound(FurnitureData f)
        {
            if (Data == null) return null;
            foreach (var e in _rejected)
                if (e.kind == f.kind && new Vector2(e.center.x - f.center.x, e.center.y - f.center.y).magnitude
                    < Mathf.Max(0.4f, Mathf.Max(e.width, e.depth) * 0.6f)) return null;
            foreach (var e in Data.furniture ?? new FurnitureData[0])
            {
                float d = new Vector2(e.center.x - f.center.x, e.center.y - f.center.y).magnitude;
                float reach = Mathf.Max(0.4f, Mathf.Max(e.width, e.depth) * 0.6f);
                if (d < reach && (e.kind == f.kind || !(e.id ?? "").StartsWith("A"))) return null;
            }
            int n = 1;
            while (Furniture("A" + n) != null) n++;
            f.id = "A" + n;
            f.suggested = true; // goes to Revit only once you press Keep
            var list = new List<FurnitureData>(Data.furniture ?? new FurnitureData[0]) { f };
            Data.furniture = list.ToArray();
            MarkEdited(true);
            return f.id;
        }

        /// <summary>
        /// A box object you drew yourself (3D modeling > Draw box): base corners + height, as in Measure > Volume.
        /// It becomes the smallest upright box around the shape, kind "other" (Change type picks another), and is kept.
        /// </summary>
        public string AddDrawnBox(List<Vector3> basePts, Vector3 up, float height)
        {
            EnsureData();
            if (basePts == null || basePts.Count < 3 || Mathf.Abs(height) < 0.01f) return null;
            Remember();
            var all = new List<Vector3>(basePts);
            foreach (var b in basePts) all.Add(b + up * height);
            float bottom = float.MaxValue, top = float.MinValue;
            foreach (var v in all) { bottom = Mathf.Min(bottom, v.y); top = Mathf.Max(top, v.y); }

            // Try each side of the base as the box direction; keep the one with the smallest footprint.
            float bestArea = float.MaxValue, bestAngle = 0;
            Vector2 bestMin = Vector2.zero, bestMax = Vector2.zero;
            for (int i = 0; i < basePts.Count; i++)
            {
                Vector3 e = basePts[(i + 1) % basePts.Count] - basePts[i];
                var d = new Vector2(e.x, e.z);
                if (d.sqrMagnitude < 1e-6f) continue;
                d.Normalize();
                var n = new Vector2(-d.y, d.x);
                Vector2 mn = new Vector2(float.MaxValue, float.MaxValue), mx = -mn;
                foreach (var v in all)
                {
                    var q = new Vector2(v.x * d.x + v.z * d.y, v.x * n.x + v.z * n.y);
                    mn = Vector2.Min(mn, q); mx = Vector2.Max(mx, q);
                }
                float area = (mx.x - mn.x) * (mx.y - mn.y);
                if (area < bestArea) { bestArea = area; bestAngle = Mathf.Atan2(d.y, d.x); bestMin = mn; bestMax = mx; }
            }
            if (bestArea == float.MaxValue) return null;
            Vector2 dir = new Vector2(Mathf.Cos(bestAngle), Mathf.Sin(bestAngle)), nrm = new Vector2(-dir.y, dir.x);
            Vector2 c = (bestMin + bestMax) / 2;
            Vector2 centre = dir * c.x + nrm * c.y; // Unity x, z
            int k = 1; while (Furniture("M" + k) != null) k++;
            var f = new FurnitureData
            {
                id = "M" + k,
                kind = "other",
                center = new Pt3(centre.x, centre.y, bottom - FloorY),
                width = bestMax.x - bestMin.x,
                depth = bestMax.y - bestMin.y,
                height = top - bottom,
                angle = bestAngle * Mathf.Rad2Deg, // Unity x/z = Revit x/y, so the angle is the same
                suggested = false,
            };
            Data.furniture = new List<FurnitureData>(Data.furniture ?? new FurnitureData[0]) { f }.ToArray();
            MarkEdited(true);
            return f.id;
        }

        /// <summary>Copies a piece of furniture (or a door/window) a little to the side. Returns the new id.</summary>
        public string Duplicate(string id)
        {
            if (Data == null || id == null) return null;
            var f = Furniture(id);
            if (f != null)
            {
                var c = JsonUtility.FromJson<FurnitureData>(JsonUtility.ToJson(f));
                float a = f.angle * Mathf.Deg2Rad, step = Mathf.Max(f.width, 0.3f) + 0.1f;
                c.center = new Pt3(f.center.x + Mathf.Cos(a) * step, f.center.y + Mathf.Sin(a) * step, f.center.z);
                int n = 1; while (Furniture("C" + n) != null) n++;
                c.id = "C" + n;
                Data.furniture = new List<FurnitureData>(Data.furniture) { c }.ToArray();
                MarkEdited(true);
                return c.id;
            }
            var o = Opening(id);
            if (o != null)
            {
                var c = JsonUtility.FromJson<OpeningData>(JsonUtility.ToJson(o));
                var w = Wall(o.wallId);
                Vector2 dir = w != null ? new Vector2(w.end.x - w.start.x, w.end.y - w.start.y).normalized : Vector2.right;
                float step = o.width + 0.2f;
                c.center = new Pt3(o.center.x + dir.x * step, o.center.y + dir.y * step, o.center.z);
                int n = 1; while (Opening("CO" + n) != null) n++;
                c.id = "CO" + n;
                Data.openings = new List<OpeningData>(Data.openings) { c }.ToArray();
                MarkEdited(true);
                return c.id;
            }
            return null;
        }

        /// <summary>The next kind in the list (door -> window, desk -> table -> chair ...).</summary>
        public void CycleKind(string id)
        {
            var o = Opening(id);
            if (o != null) { o.kind = Next(OpeningKinds, o.kind); MarkEdited(true); return; }
            var f = Furniture(id);
            if (f != null) { f.kind = Next(FurnitureKinds, f.kind); MarkEdited(true); }
        }

        private static string Next(string[] list, string cur)
        {
            int i = Array.IndexOf(list, cur);
            return list[(i + 1) % list.Length];
        }

        // ---------- Axes ----------

        // Unity: x right, y up, z forward (left-handed). Revit: x, y horizontal, z up. Swap y and z.
        public static Pt3 ToRevit(Vector3 v, float floorY) => new Pt3(v.x, v.z, v.y - floorY);
        public static Pt2 ToRevit2(Vector3 v) => new Pt2(v.x, v.z);
        public Vector3 ToUnity(Pt3 p) => new Vector3(p.x, p.z + FloorY, p.y);
        public Vector3 ToUnity(Pt2 p, float z) => new Vector3(p.x, z + FloorY, p.y);
        /// <summary>Horizontal Revit direction (x, y) as a Unity direction.</summary>
        public static Vector3 Dir(Pt2 d) => new Vector3(d.x, 0, d.y);

        // ---------- Reading the room setup ----------

        private static RoomData Build(MRUKRoom room, float floorY)
        {
            var floor = room.FloorAnchor;
            var data = new RoomData
            {
                capturedAt = DateTime.UtcNow.ToString("o"),
                device = SystemInfo.deviceModel,
                ceilingHeight = room.CeilingAnchor != null ? room.CeilingAnchor.transform.position.y - floorY : 0f,
            };

            // Floor outline
            var outline = new List<Pt2>();
            if (floor != null && floor.PlaneBoundary2D != null)
                foreach (var p in floor.PlaneBoundary2D)
                    outline.Add(ToRevit2(floor.transform.TransformPoint(new Vector3(p.x, p.y, 0f))));
            data.floorOutline = outline.ToArray();

            // Walls
            var walls = new List<WallData>();
            var wallIds = new Dictionary<MRUKAnchor, string>();
            foreach (var w in room.WallAnchors)
            {
                if (w == null || !w.PlaneRect.HasValue) continue;
                Rect r = w.PlaneRect.Value;
                Transform t = w.transform;
                Vector3 bl = t.TransformPoint(new Vector3(r.xMin, r.yMin, 0f));
                Vector3 br = t.TransformPoint(new Vector3(r.xMax, r.yMin, 0f));
                Vector3 tl = t.TransformPoint(new Vector3(r.xMin, r.yMax, 0f));
                Vector3 n = t.forward; n.y = 0f; n.Normalize();

                string id = "W" + (walls.Count + 1);
                wallIds[w] = id;
                walls.Add(new WallData
                {
                    id = id,
                    start = ToRevit2(bl),
                    end = ToRevit2(br),
                    normal = ToRevit2(n),
                    baseZ = bl.y - floorY,
                    height = tl.y - bl.y,
                });
            }
            data.walls = walls.ToArray();

            // Doors, windows and furniture
            var openings = new List<OpeningData>();
            var furniture = new List<FurnitureData>();
            foreach (var a in room.Anchors)
            {
                if (a == null) continue;
                string label = a.Label.ToString().ToUpperInvariant();
                bool isDoor = label.Contains("DOOR");
                bool isWindow = label.Contains("WINDOW");
                if ((isDoor || isWindow) && a.PlaneRect.HasValue)
                {
                    Rect r = a.PlaneRect.Value;
                    Vector3 c = a.transform.TransformPoint(new Vector3(r.center.x, r.center.y, 0f));
                    string wallId = "";
                    if (room.TryGetAnchorParent(a, out var parent) && parent != null && wallIds.TryGetValue(parent, out var pid))
                        wallId = pid;
                    openings.Add(new OpeningData
                    {
                        id = (isDoor ? "D" : "N") + (openings.Count + 1),
                        kind = isDoor ? "door" : "window",
                        wallId = wallId,
                        center = ToRevit(c, floorY),
                        width = r.width,
                        height = r.height,
                    });
                    continue;
                }

                if (!a.VolumeBounds.HasValue) continue;
                if (label.Contains("WALL") || label.Contains("FLOOR") || label.Contains("CEILING") || label.Contains("GLOBAL_MESH")) continue;
                var f = FurnitureFromVolume(a, floorY);
                if (f == null) continue;
                f.id = "F" + (furniture.Count + 1);
                f.kind = KindFromLabel(label);
                furniture.Add(f);
            }
            data.openings = openings.ToArray();
            data.furniture = furniture.ToArray();
            return data;
        }

        private static string KindFromLabel(string label)
        {
            if (label.Contains("TABLE")) return "table";
            if (label.Contains("COUCH") || label.Contains("SOFA")) return "sofa";
            if (label.Contains("CHAIR")) return "chair";
            if (label.Contains("STORAGE")) return "storage";
            if (label.Contains("BED")) return "bed";
            if (label.Contains("SCREEN")) return "screen";
            if (label.Contains("LAMP")) return "lamp";
            if (label.Contains("PLANT")) return "plant";
            return "other";
        }

        /// <summary>The anchor's box as footprint centre, width, depth, height and angle.</summary>
        private static FurnitureData FurnitureFromVolume(MRUKAnchor a, float floorY)
        {
            Bounds b = a.VolumeBounds.Value;
            Transform t = a.transform;
            var corners = new Vector3[8];
            for (int i = 0; i < 8; i++)
            {
                var local = new Vector3((i & 1) == 0 ? b.min.x : b.max.x, (i & 2) == 0 ? b.min.y : b.max.y, (i & 4) == 0 ? b.min.z : b.max.z);
                corners[i] = t.TransformPoint(local);
            }

            // The anchor axis that lies flattest is the width direction.
            Vector3 u = Vector3.zero; float best = -1;
            foreach (var axis in new[] { t.right, t.up, t.forward })
            {
                var hz = new Vector3(axis.x, 0, axis.z);
                if (hz.magnitude > best) { best = hz.magnitude; u = hz; }
            }
            if (best < 0.1f) return null;
            u.Normalize();
            Vector3 v = Vector3.Cross(u, Vector3.up);

            float uMin = float.MaxValue, uMax = float.MinValue, vMin = float.MaxValue, vMax = float.MinValue;
            float yMin = float.MaxValue, yMax = float.MinValue;
            foreach (var c in corners)
            {
                float cu = Vector3.Dot(c, u), cv = Vector3.Dot(c, v);
                uMin = Mathf.Min(uMin, cu); uMax = Mathf.Max(uMax, cu);
                vMin = Mathf.Min(vMin, cv); vMax = Mathf.Max(vMax, cv);
                yMin = Mathf.Min(yMin, c.y); yMax = Mathf.Max(yMax, c.y);
            }
            Vector3 centre = u * ((uMin + uMax) / 2) + v * ((vMin + vMax) / 2);
            centre.y = Mathf.Max(yMin, floorY);
            return new FurnitureData
            {
                center = ToRevit(centre, floorY),
                width = uMax - uMin,
                depth = vMax - vMin,
                height = yMax - centre.y,
                angle = Mathf.Atan2(u.z, u.x) * Mathf.Rad2Deg,
            };
        }
    }
}
