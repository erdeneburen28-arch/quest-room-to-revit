// The app's own room builder, instead of Meta's room setup. Three ways (3D modeling mode, ROOM row):
//
//   Tap walls   You point and pull the trigger: the floor, the ceiling, then each wall in turn
//               going round the room. Each tap measures the real surface (depth rays plus your
//               scanned dots nearby, best-fit plane), so a wall is exact even if you point
//               anywhere on it. Corners are worked out where neighbouring walls meet. Then doors
//               and windows: point at one corner, then the opposite corner.
//   Auto + fix  Walls, doors and windows are found in your point cloud (RoomFromScan) and shown
//               as grey guesses. Keep / Delete / move them in EDIT.
//   Full auto   Scans everything you look at (dots + AI furniture scan) until you press Finish,
//               then builds the room, keeps everything and sends it to Revit.
using System.Collections.Generic;
using System.Threading.Tasks;
using Meta.XR;
using UnityEngine;

namespace RoomToRevit
{
    public class RoomBuilderTool : MonoBehaviour
    {
        public enum Step { Off, Floor, Ceiling, Walls, Openings, FullScan }

        public Step Current { get; private set; } = Step.Off;
        public bool Active => Current != Step.Off;
        public bool DoorNext { get; private set; } = true; // door or window for the next opening
        public string Status { get; private set; } = "";
        public bool Busy => _auto != null;

        private RoomModel _model;
        private ScanCapture _scan;
        private ObjectDetector _ai;
        private RoomScanSender _sender;
        private EnvironmentRaycastManager _raycaster;

        // Tapping
        private float? _floorY, _ceilY;
        private readonly List<WallLine> _lines = new List<WallLine>();
        private Vector3? _openA;
        private readonly List<string> _added = new List<string>(); // opening ids, for Undo

        // Drawing
        private LineRenderer _outline, _aimRing;
        private Transform _cornerA;

        // Automatic
        private Task<AutoRoom> _auto;
        private bool _autoKeep, _autoSend;
        private float _autoFloorY;

        private void Start()
        {
            _model = FindFirstObjectByType<RoomModel>();
            _scan = FindFirstObjectByType<ScanCapture>();
            _ai = FindFirstObjectByType<ObjectDetector>();
            _sender = FindFirstObjectByType<RoomScanSender>();
            _outline = MakeLine("Room builder outline", new Color(0.3f, 0.9f, 1f), 0.008f);
            _aimRing = MakeLine("Room builder aim", Color.white, 0.004f);
            _aimRing.loop = true;
            var dot = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            Destroy(dot.GetComponent<Collider>());
            dot.GetComponent<Renderer>().material = new Material(HudMenu.Mat()) { color = new Color(1f, 0.85f, 0.2f, 0.9f) };
            dot.transform.localScale = Vector3.one * 0.03f;
            _cornerA = dot.transform;
            _cornerA.gameObject.SetActive(false);
        }

        private static LineRenderer MakeLine(string name, Color c, float width)
        {
            var lr = new GameObject(name).AddComponent<LineRenderer>();
            lr.material = new Material(HudMenu.Mat()) { color = c };
            lr.startColor = lr.endColor = c;
            lr.widthMultiplier = width;
            lr.positionCount = 0;
            lr.useWorldSpace = true;
            return lr;
        }

        // ---------- Starting and stopping ----------

        /// <summary>Tap walls: start over from the floor.</summary>
        public void StartTap()
        {
            Cancel();
            Current = Step.Floor;
            _floorY = _ceilY = null;
            _lines.Clear(); _added.Clear(); _openA = null;
            Status = "Tap walls 1/4: point at the FLOOR and pull the trigger.";
        }

        /// <summary>Auto + fix (keep = false) from the dots you have scanned.</summary>
        public void RunAuto() => StartAuto(keep: false, send: false);

        /// <summary>Full auto: press once to start scanning, again (or Finish) to build and send.</summary>
        public void FullAuto()
        {
            if (Current == Step.FullScan) { FinishFullScan(); return; }
            Cancel();
            Current = Step.FullScan;
            if (RoomModel.Mode != ScanMode.Model) RoomModel.SetMode(ScanMode.Model);
            _scan?.StartScanningAnyMode();
            _ai?.StartScan(float.PositiveInfinity);
            Status = "Full auto: walk around and look at every wall, floor to ceiling, and the furniture. Press Finish when done.";
        }

        private void FinishFullScan()
        {
            _scan?.Pause();
            _ai?.StopScan();
            Current = Step.Off;
            StartAuto(keep: true, send: true);
        }

        /// <summary>The Next / Finish button.</summary>
        public void Next()
        {
            switch (Current)
            {
                case Step.Floor:
                    Status = "Point at the floor first (Tap walls needs the floor height).";
                    break;
                case Step.Ceiling:
                    _ceilY = _floorY + 2.7f;
                    Current = Step.Walls;
                    Status = "No ceiling tapped: 2.7 m used.\nTap walls 3/4: point at each WALL in turn, going round the room. Press Next after the last wall.";
                    break;
                case Step.Walls:
                    if (_lines.Count < 3) { Status = $"{_lines.Count} wall(s) so far: tap at least 3 walls, going round the room."; break; }
                    BuildTappedRoom();
                    Current = Step.Openings;
                    Status = "Tap walls 4/4: doors and windows. Point at one corner of a " + (DoorNext ? "DOOR" : "WINDOW") + ", pull the trigger, then the opposite corner. Done when finished.";
                    break;
                case Step.Openings: Done(); break;
                case Step.FullScan: FinishFullScan(); break;
            }
        }

        public void SetOpeningKind(bool door)
        {
            DoorNext = door;
            if (Current == Step.Walls && _lines.Count >= 3) Next();
            if (Current == Step.Openings)
                Status = "Point at one corner of a " + (door ? "DOOR" : "WINDOW") + ", pull the trigger, then the opposite corner.";
        }

        public void Undo()
        {
            switch (Current)
            {
                case Step.Ceiling: Current = Step.Floor; _floorY = null; Status = "Point at the FLOOR and pull the trigger."; break;
                case Step.Walls:
                    if (_lines.Count > 0) { _lines.RemoveAt(_lines.Count - 1); Status = $"Last wall removed. {_lines.Count} wall(s)."; }
                    else { Current = Step.Ceiling; _ceilY = null; Status = "Point at the CEILING and pull the trigger (Next: skip, 2.7 m)."; }
                    break;
                case Step.Openings:
                    if (_openA.HasValue) { _openA = null; _cornerA.gameObject.SetActive(false); break; }
                    if (_added.Count > 0) { _model.Delete(_added[_added.Count - 1]); _added.RemoveAt(_added.Count - 1); Status = "Last door/window removed."; }
                    else { Current = Step.Walls; Status = "Back to walls: tap more walls, or Next."; }
                    break;
            }
            DrawOutline();
        }

        public void Done()
        {
            Current = Step.Off;
            _openA = null;
            _cornerA.gameObject.SetActive(false);
            _outline.positionCount = 0; _aimRing.positionCount = 0;
            Status = "Room built. Fix anything with Select or Edit shape, then Files > Send to Revit.";
        }

        public void Cancel()
        {
            if (Current == Step.FullScan) { _scan?.Pause(); _ai?.StopScan(); }
            Current = Step.Off;
            _openA = null;
            if (_cornerA != null) _cornerA.gameObject.SetActive(false);
            if (_outline != null) _outline.positionCount = 0;
            if (_aimRing != null) _aimRing.positionCount = 0;
        }

        // ---------- Pointer (called by the menu in 3D modeling mode while building) ----------

        /// <summary>Returns the laser length when it hits a surface.</summary>
        public float? HandlePointer(Ray ray, bool overUi)
        {
            if (Current == Step.Off || Current == Step.FullScan || overUi) { _aimRing.positionCount = 0; return null; }
            if (!Cast(ray, out var hit, out var normal)) { _aimRing.positionCount = 0; return null; }
            DrawRing(hit, normal);
            if (Current == Step.Openings && _openA.HasValue) DrawOpeningPreview(_openA.Value, hit);
            if (XrPointer.TriggerDown) { Tap(ray, hit); XrPointer.Buzz(); }
            return Vector3.Distance(ray.origin, hit);
        }

        private void Tap(Ray ray, Vector3 hit)
        {
            switch (Current)
            {
                case Step.Floor:
                    if (!Measure(ray, out var c, out var n) || Mathf.Abs(n.y) < 0.8f) { Status = "That isn't flat: point at the floor."; return; }
                    _floorY = c.y;
                    Current = Step.Ceiling;
                    Status = $"Floor set.\nTap walls 2/4: point at the CEILING and pull the trigger (Next: skip, 2.7 m).";
                    break;
                case Step.Ceiling:
                    if (!Measure(ray, out c, out n) || Mathf.Abs(n.y) < 0.8f || c.y < _floorY + 1.5f) { Status = "Point up at the ceiling."; return; }
                    _ceilY = c.y;
                    Current = Step.Walls;
                    Status = $"Ceiling height {(c.y - _floorY.Value) * 100:0} cm.\nTap walls 3/4: point at each WALL in turn, going round the room. Press Next after the last wall.";
                    break;
                case Step.Walls:
                    if (!Measure(ray, out c, out n) || Mathf.Abs(n.y) > 0.4f) { Status = "That isn't a wall: point at an upright surface."; return; }
                    // Normal towards you (into the room).
                    Vector3 toYou = ray.origin - c; toYou.y = 0;
                    if (Vector3.Dot(n, toYou) < 0) n = -n;
                    _lines.Add(WallLine.Through(c.x, c.z, n.x, n.z));
                    Status = $"{_lines.Count} wall(s). Point at the next wall, or press Next after the last one.";
                    break;
                case Step.Openings:
                    if (!_openA.HasValue)
                    {
                        _openA = hit;
                        _cornerA.position = hit; _cornerA.gameObject.SetActive(true);
                        Status = "Now the opposite corner.";
                    }
                    else
                    {
                        AddOpening(_openA.Value, hit);
                        _openA = null; _cornerA.gameObject.SetActive(false);
                        _outline.positionCount = 0;
                    }
                    break;
            }
            DrawOutline();
        }

        // ---------- Measuring a surface ----------

        /// <summary>
        /// Best-fit plane where you point: 13 depth rays around the aim plus your scanned dots
        /// within 25 cm, ignoring stray points.
        /// </summary>
        private bool Measure(Ray ray, out Vector3 centre, out Vector3 normal)
        {
            centre = default; normal = Vector3.up;
            var pts = new List<Vector3>();
            Quaternion look = Quaternion.LookRotation(ray.direction);
            foreach (var off in RayPattern)
            {
                var dir = look * Quaternion.Euler(off.y, off.x, 0) * Vector3.forward;
                if (Cast(new Ray(ray.origin, dir), out var p, out _)) pts.Add(p);
            }
            if (pts.Count < 4) return false;
            var mid = Median(pts);
            _scan?.PointsNear(mid, 0.25f, pts);

            var list = new List<double[]>(pts.Count);
            foreach (var p in pts) list.Add(new double[] { p.x, p.y, p.z });
            if (!RoomFromScan.FitPlane(list, out var c, out var nn)) return false;
            centre = new Vector3((float)c[0], (float)c[1], (float)c[2]);
            normal = new Vector3((float)nn[0], (float)nn[1], (float)nn[2]).normalized;
            if (Mathf.Abs(normal.y) < 0.4f) { normal.y = 0; normal.Normalize(); }       // walls are upright
            else normal = normal.y > 0 ? Vector3.up : Vector3.down;                        // floors are level
            return true;
        }

        private static readonly Vector2[] RayPattern =
        {
            new Vector2(0, 0), new Vector2(2, 0), new Vector2(-2, 0), new Vector2(0, 2), new Vector2(0, -2),
            new Vector2(2, 2), new Vector2(-2, 2), new Vector2(2, -2), new Vector2(-2, -2),
            new Vector2(4, 0), new Vector2(-4, 0), new Vector2(0, 4), new Vector2(0, -4),
        };

        private static Vector3 Median(List<Vector3> pts)
        {
            var xs = new List<float>(); var ys = new List<float>(); var zs = new List<float>();
            foreach (var p in pts) { xs.Add(p.x); ys.Add(p.y); zs.Add(p.z); }
            xs.Sort(); ys.Sort(); zs.Sort();
            int m = pts.Count / 2;
            return new Vector3(xs[m], ys[m], zs[m]);
        }

        private bool Cast(Ray ray, out Vector3 point, out Vector3 normal)
        {
            point = default; normal = -ray.direction;
            if (_raycaster == null) _raycaster = FindFirstObjectByType<EnvironmentRaycastManager>();
            if (_raycaster == null || !EnvironmentRaycastManager.IsSupported) return false;
            if (!_raycaster.Raycast(ray, out EnvironmentRaycastHit hit, 8f)) return false;
            if (hit.status != EnvironmentRaycastHitStatus.Hit) return false;
            point = hit.point;
            if (hit.normalConfidence > 0.1f) normal = hit.normal;
            return true;
        }

        // ---------- Turning taps into the model ----------

        private void BuildTappedRoom()
        {
            float floorY = _floorY ?? 0f;
            float h = (_ceilY ?? floorY + 2.7f) - floorY;
            // Centre of the room: average of where you tapped.
            double cx = 0, cz = 0;
            foreach (var l in _lines) { cx += l.Sx; cz += l.Sz; }
            cx /= _lines.Count; cz /= _lines.Count;
            var walls = RoomFromScan.Close(_lines, cx, cz, closed: true);
            var data = new RoomData
            {
                capturedAt = System.DateTime.UtcNow.ToString("o"),
                device = SystemInfo.deviceModel,
                ceilingHeight = h,
                walls = ToWallData(walls, h, suggested: false),
                openings = new OpeningData[0],
            };
            _model.SetBuilt(data, floorY);
        }

        private static WallData[] ToWallData(List<AutoWall> walls, float h, bool suggested)
        {
            var list = new WallData[walls.Count];
            for (int i = 0; i < walls.Count; i++)
            {
                var w = walls[i];
                list[i] = new WallData
                {
                    id = "W" + (i + 1),
                    start = new Pt2((float)w.Sx, (float)w.Sz),
                    end = new Pt2((float)w.Ex, (float)w.Ez),
                    normal = new Pt2((float)w.Nx, (float)w.Nz),
                    baseZ = 0, height = h,
                    suggested = suggested,
                };
            }
            return list;
        }

        private void AddOpening(Vector3 a, Vector3 b)
        {
            var d = _model.Data;
            if (d == null || d.walls.Length == 0) return;
            // Host: the wall nearest to the middle of the two taps.
            Vector3 mid = (a + b) / 2;
            WallData host = null; float best = float.MaxValue;
            foreach (var w in d.walls)
            {
                float dist = DistToWall(w, mid.x, mid.z, out _);
                if (dist < best) { best = dist; host = w; }
            }
            if (host == null || best > 0.6f) { Status = "Not near a wall. Point at the corners of a door or window on a wall."; return; }

            DistToWall(host, a.x, a.z, out float ua);
            DistToWall(host, b.x, b.z, out float ub);
            float za = a.y - _model.FloorY, zb = b.y - _model.FloorY;
            float u0 = Mathf.Min(ua, ub), u1 = Mathf.Max(ua, ub);
            float z0 = DoorNext ? 0f : Mathf.Min(za, zb), z1 = Mathf.Max(za, zb);
            if (u1 - u0 < 0.2f || z1 - z0 < 0.2f) { Status = "Too small: point at opposite corners (one low, one high)."; return; }
            string id = AddOpeningData(host, DoorNext ? "door" : "window", u0, u1, z0, z1, suggested: false);
            _added.Add(id);
            Status = $"{(DoorNext ? "Door" : "Window")} added: {(u1 - u0) * 100:0} x {(z1 - z0) * 100:0} cm. Next corner, or Done.";
        }

        private string AddOpeningData(WallData host, string kind, float u0, float u1, float z0, float z1, bool suggested)
        {
            var d = _model.Data;
            Vector2 s = new Vector2(host.start.x, host.start.y), e = new Vector2(host.end.x, host.end.y);
            Vector2 t = (e - s).normalized;
            Vector2 c = s + t * ((u0 + u1) / 2);
            int n = 1;
            string prefix = kind == "door" ? "D" : "N";
            while (_model.Opening(prefix + n) != null) n++;
            var o = new OpeningData
            {
                id = prefix + n, kind = kind, wallId = host.id,
                center = new Pt3(c.x, c.y, (z0 + z1) / 2),
                width = u1 - u0, height = z1 - z0,
                suggested = suggested,
            };
            var list = new List<OpeningData>(d.openings ?? new OpeningData[0]) { o };
            d.openings = list.ToArray();
            _model.MarkEdited(true);
            return o.id;
        }

        /// <summary>Horizontal distance from (x, z) to the wall's face, and how far along it (from start).</summary>
        private static float DistToWall(WallData w, float x, float z, out float u)
        {
            Vector2 s = new Vector2(w.start.x, w.start.y), e = new Vector2(w.end.x, w.end.y), p = new Vector2(x, z);
            Vector2 t = e - s; float len = t.magnitude; t /= Mathf.Max(len, 1e-4f);
            u = Vector2.Dot(p - s, t);
            float uc = Mathf.Clamp(u, 0, len);
            u = Mathf.Clamp(u, 0, len);
            return Vector2.Distance(p, s + t * uc);
        }

        // ---------- Automatic ----------

        private void StartAuto(bool keep, bool send)
        {
            if (_auto != null) return;
            if (_scan == null || _scan.CellCount < 2000)
            {
                Status = "Not enough dots yet. Scan first in Point cloud mode (Auto scan or Ray gun), every wall floor to ceiling, then press Walls from point cloud again.";
                return;
            }
            var snap = _scan.Snapshot();
            _autoKeep = keep; _autoSend = send;
            Status = "Finding walls, doors and windows in your scan...";
            _auto = Task.Run(() => RoomFromScan.Build(snap));
        }

        private void Update()
        {
            if (_auto != null && _auto.IsCompleted)
            {
                var task = _auto; _auto = null;
                if (task.IsFaulted) { Status = "Couldn't build the room: " + task.Exception?.GetBaseException().Message; return; }
                ApplyAuto(task.Result);
            }
            if (Current == Step.FullScan && _scan != null)
                Status = $"Full auto: {_scan.CellCount:N0} dots so far. Walk around, look at every wall floor to ceiling and the furniture. Press Finish when done.";
        }

        private void ApplyAuto(AutoRoom r)
        {
            if (r.Walls.Count < 3) { Status = r.Note; return; }
            float floorY = (float)r.FloorY, h = (float)(r.CeilY - r.FloorY);
            var data = new RoomData
            {
                capturedAt = System.DateTime.UtcNow.ToString("o"),
                device = SystemInfo.deviceModel,
                ceilingHeight = h,
                walls = ToWallData(r.Walls, h, suggested: !_autoKeep),
                openings = new OpeningData[0],
            };
            _model.SetBuilt(data, floorY);
            foreach (var o in r.Openings)
                AddOpeningData(data.walls[o.Wall], o.Kind, (float)o.U0, (float)o.U1, (float)o.Z0, (float)o.Z1, suggested: !_autoKeep);
            if (_autoKeep) _model.KeepAll();
            Status = r.Note + (_autoKeep ? "" : "\nGrey = guesses: select one and Keep or Delete, or Keep all.");
            if (_autoSend && _sender != null) { _sender.SendToRevit(); Status = r.Note + " Sent to Revit."; }
        }

        // ---------- Drawing ----------

        private void DrawRing(Vector3 p, Vector3 n)
        {
            const int seg = 24; const float r = 0.08f;
            Vector3 a = Vector3.Cross(n, Mathf.Abs(n.y) > 0.9f ? Vector3.forward : Vector3.up).normalized, b = Vector3.Cross(n, a);
            _aimRing.positionCount = seg;
            for (int i = 0; i < seg; i++)
            {
                float t = i * Mathf.PI * 2 / seg;
                _aimRing.SetPosition(i, p + n * 0.005f + (a * Mathf.Cos(t) + b * Mathf.Sin(t)) * r);
            }
        }

        /// <summary>The walls tapped so far, drawn at floor (and ceiling) height.</summary>
        private void DrawOutline()
        {
            if (Current != Step.Walls || _lines.Count == 0 || !_floorY.HasValue) { if (Current != Step.Openings) _outline.positionCount = 0; return; }
            double cx = 0, cz = 0;
            foreach (var l in _lines) { cx += l.Sx; cz += l.Sz; }
            cx /= _lines.Count; cz /= _lines.Count;
            // Open chain: the first and last walls are drawn 50 cm either side of where you tapped.
            var copy = new List<WallLine>();
            foreach (var l in _lines)
            {
                double tx = -l.Nz, tz = l.Nx;
                copy.Add(new WallLine { Nx = l.Nx, Nz = l.Nz, D = l.D, Sx = l.Sx - tx * 0.5, Sz = l.Sz - tz * 0.5, Ex = l.Ex + tx * 0.5, Ez = l.Ez + tz * 0.5 });
            }
            var walls = RoomFromScan.Close(copy, cx, cz, closed: false);
            var pts = new List<Vector3>();
            float y = _floorY.Value + 0.01f;
            foreach (var w in walls)
            {
                pts.Add(new Vector3((float)w.Sx, y, (float)w.Sz));
                pts.Add(new Vector3((float)w.Ex, y, (float)w.Ez));
            }
            _outline.positionCount = pts.Count;
            _outline.SetPositions(pts.ToArray());
        }

        private void DrawOpeningPreview(Vector3 a, Vector3 b)
        {
            Vector3 up = Vector3.up;
            Vector3 flat = b - a; flat.y = 0;
            float bottom = DoorNext ? _model.FloorY : Mathf.Min(a.y, b.y), top = Mathf.Max(a.y, b.y);
            Vector3 p0 = new Vector3(a.x, bottom, a.z), p1 = p0 + flat;
            _outline.positionCount = 5;
            _outline.SetPositions(new[] { p0, p1, p1 + up * (top - bottom), p0 + up * (top - bottom), p0 });
        }
    }
}
