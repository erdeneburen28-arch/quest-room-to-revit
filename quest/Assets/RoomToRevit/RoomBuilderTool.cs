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
        private readonly List<float> _lineThick = new List<float>();

        // Tap walls options (Manual tab)
        /// <summary>Corners: pick a wall's surface, then tap its 3-4 corners. Off: one tap per wall (Quick).</summary>
        public bool CornersMode { get => PlayerPrefs.GetInt("r2r_tap_corners", 0) == 1; set => PlayerPrefs.SetInt("r2r_tap_corners", value ? 1 : 0); }
        /// <summary>Floor / ceiling with raised or lowered parts: after the main height, tap the corners of each part.</summary>
        public bool FloorLevels { get; set; }
        public bool CeilingLevels { get; set; }
        /// <summary>Thickness for the next wall (metres).</summary>
        public float Thickness { get => PlayerPrefs.GetFloat("r2r_wall_thick", 0.2f); set => PlayerPrefs.SetFloat("r2r_wall_thick", Mathf.Clamp(value, 0.05f, 0.6f)); }
        /// <summary>0 floor, 1 ceiling, 2 walls, 3 doors / windows; -1 not tapping.</summary>
        public int StepIndex => Current == Step.Floor ? 0 : Current == Step.Ceiling ? 1 : Current == Step.Walls ? 2 : Current == Step.Openings ? 3 : -1;
        /// <summary>Corners mode: a wall surface is picked and its corners are being tapped (thickness can be chosen now).</summary>
        public bool SurfacePicked => Current == Step.Walls && _planeP.HasValue;
        /// <summary>Tapping doors / windows only, on walls the room already has (Door or Window pressed outside Tap walls).</summary>
        public bool OpeningsOnly { get; private set; }
        private bool _stickLatch;

        private readonly List<Vector3> _corners = new List<Vector3>();   // corners being tapped (wall, or a level area)
        private Vector3? _planeP, _planeN;                                 // Corners mode: the wall surface picked
        private struct CornerWall { public Vector2 S, E, N; public float Z0, Z1, Thick; }
        private readonly List<CornerWall> _cornerWalls = new List<CornerWall>();
        private readonly List<LevelAreaData> _levels = new List<LevelAreaData>();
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
            OpeningsOnly = false;
            Current = Step.Floor;
            _floorY = _ceilY = null;
            _lines.Clear(); _lineThick.Clear(); _added.Clear(); _openA = null;
            _corners.Clear(); _cornerWalls.Clear(); _levels.Clear(); _planeP = _planeN = null;
            Status = "Point at the FLOOR and pull the trigger.\nTap walls starts with the floor, then the ceiling, then each wall.";
        }

        /// <summary>Door / Window outside Tap walls: tap doors and windows on the walls the room already has.</summary>
        public void StartOpenings(bool door)
        {
            DoorNext = door;
            if (Current == Step.Openings) { SetOpeningKind(door); return; }
            if (Active && Current != Step.FullScan) { SetOpeningKind(door); return; }
            if (_model?.Data == null || _model.Data.walls == null || _model.Data.walls.Length == 0)
            {
                Status = "No walls yet: build them first with Tap walls or Draw box (or the Auto tab), then add doors and windows.";
                return;
            }
            Cancel();
            OpeningsOnly = true;
            _added.Clear(); _openA = null;
            Current = Step.Openings;
            Status = "Point at one corner of a " + (door ? "DOOR" : "WINDOW") + ", pull the trigger, then the opposite corner.";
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
            StartAuto(keep: false, send: false); // grey guesses: keep or delete them in the Auto tab
        }

        /// <summary>The Next / Finish button.</summary>
        public void Next()
        {
            switch (Current)
            {
                case Step.Floor:
                    if (!_floorY.HasValue) { Status = "Point at the floor first (Tap walls needs the floor height)."; break; }
                    if (_corners.Count >= 3) { FinishLevel("floor"); break; }
                    if (_corners.Count > 0) { Status = "Tap at least 3 corners of that floor part (or Undo)."; break; }
                    Current = Step.Ceiling;
                    Status = "Tap walls 2/4: point at the CEILING and pull the trigger (Next: skip, 2.7 m).";
                    break;
                case Step.Ceiling:
                    if (_ceilY.HasValue && _corners.Count >= 3) { FinishLevel("ceiling"); break; }
                    if (_corners.Count > 0) { Status = "Tap at least 3 corners of that ceiling part (or Undo)."; break; }
                    if (!_ceilY.HasValue) _ceilY = _floorY + 2.7f;
                    Current = Step.Walls;
                    Status = WallsHelp("Ceiling done.");
                    break;
                case Step.Walls:
                    if (_planeP.HasValue)
                    {
                        if (_corners.Count >= 3) { FinishCornerWall(); break; }
                        Status = $"Wall {WallCount + 1}: tap at least 3 corners (or Undo).";
                        break;
                    }
                    if (WallCount < 3) { Status = $"{WallCount} wall(s) so far: tap at least 3 walls, going round the room."; break; }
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
            if (Current == Step.Walls && WallCount >= 3 && !_planeP.HasValue) Next();
            if (Current == Step.Openings)
                Status = "Point at one corner of a " + (door ? "DOOR" : "WINDOW") + ", pull the trigger, then the opposite corner.";
        }

        public void Undo()
        {
            switch (Current)
            {
                case Step.Floor:
                    if (_corners.Count > 0) { _corners.RemoveAt(_corners.Count - 1); Status = $"{_corners.Count} corner(s) of the floor part."; }
                    else if (_levels.Exists(l => l.kind == "floor")) { _levels.RemoveAt(_levels.FindLastIndex(l => l.kind == "floor")); Status = "Last floor part removed."; }
                    else { _floorY = null; Status = "Point at the FLOOR and pull the trigger.\nTap walls starts with the floor, then the ceiling, then each wall."; }
                    break;
                case Step.Ceiling:
                    if (_corners.Count > 0) { _corners.RemoveAt(_corners.Count - 1); Status = $"{_corners.Count} corner(s) of the ceiling part."; }
                    else if (_levels.Exists(l => l.kind == "ceiling")) { _levels.RemoveAt(_levels.FindLastIndex(l => l.kind == "ceiling")); Status = "Last ceiling part removed."; }
                    else if (_ceilY.HasValue) { _ceilY = null; Status = "Point at the CEILING and pull the trigger (Next: skip, 2.7 m)."; }
                    else { Current = Step.Floor; Status = "Back to the floor: tap it again, or Next."; }
                    break;
                case Step.Walls:
                    if (_corners.Count > 0) { _corners.RemoveAt(_corners.Count - 1); Status = $"Wall {WallCount + 1}: {_corners.Count} corner(s)."; }
                    else if (_planeP.HasValue) { _planeP = _planeN = null; Status = WallsHelp("Surface dropped."); }
                    else if (_cornerWalls.Count > 0) { _cornerWalls.RemoveAt(_cornerWalls.Count - 1); Status = $"Last wall removed. {WallCount} wall(s)."; }
                    else if (_lines.Count > 0) { _lines.RemoveAt(_lines.Count - 1); _lineThick.RemoveAt(_lineThick.Count - 1); Status = $"Last wall removed. {WallCount} wall(s)."; }
                    else { Current = Step.Ceiling; _ceilY = null; Status = "Point at the CEILING and pull the trigger (Next: skip, 2.7 m)."; }
                    break;
                case Step.Openings:
                    if (_openA.HasValue) { _openA = null; _cornerA.gameObject.SetActive(false); break; }
                    if (_added.Count > 0) { _model.Delete(_added[_added.Count - 1]); _added.RemoveAt(_added.Count - 1); Status = "Last door/window removed."; }
                    else if (OpeningsOnly) Done();
                    else { Current = Step.Walls; Status = "Back to walls: tap more walls, or Next."; }
                    break;
            }
            DrawOutline();
        }

        public void Done()
        {
            Current = Step.Off;
            OpeningsOnly = false;
            _openA = null;
            _cornerA.gameObject.SetActive(false);
            _outline.positionCount = 0; _aimRing.positionCount = 0;
            Status = "Room built. Fix anything in the Edit tab, then Files > Link to Revit.";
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
            if (Current == Step.Walls && CornersMode)
            {
                // Right stick up / down: wall thickness in 5 mm steps.
                float sy = XrPointer.Stick.y;
                if (Mathf.Abs(sy) < 0.3f) _stickLatch = false;
                else if (!_stickLatch && Mathf.Abs(sy) > 0.7f)
                {
                    _stickLatch = true;
                    Thickness = Mathf.Round((Thickness + Mathf.Sign(sy) * 0.005f) * 1000f) / 1000f;
                    XrPointer.Buzz(0.05f);
                }
            }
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
                    if (_floorY.HasValue && FloorLevels) { AddLevelCorner(hit, "floor"); return; }
                    if (!Measure(ray, out var c, out var n) || Mathf.Abs(n.y) < 0.8f) { Status = "That isn't flat: point at the floor."; return; }
                    _floorY = c.y;
                    if (FloorLevels) { Status = "Floor set. Levels: tap the corners (3-4) of each raised or lowered part of the floor. Next when done."; break; }
                    Current = Step.Ceiling;
                    Status = "Point at the CEILING and pull the trigger.\nFloor set. Next skips the ceiling (2.7 m).";
                    break;
                case Step.Ceiling:
                    if (_ceilY.HasValue && CeilingLevels) { AddLevelCorner(hit, "ceiling"); return; }
                    if (!Measure(ray, out c, out n) || Mathf.Abs(n.y) < 0.8f || c.y < _floorY + 1.5f) { Status = "Point up at the ceiling."; return; }
                    _ceilY = c.y;
                    if (CeilingLevels) { Status = $"Ceiling {(c.y - _floorY.Value) * 100:0} cm. Levels: tap the corners (3-4) of each dropped or raised part. Next when done."; break; }
                    Current = Step.Walls;
                    Status = WallsHelp($"Ceiling height {(c.y - _floorY.Value) * 100:0} cm.");
                    break;
                case Step.Walls:
                    if (CornersMode && _planeP.HasValue)
                    {
                        // A corner of the picked wall: laid onto its surface.
                        Vector3 pn = _planeN.Value, pp = _planeP.Value;
                        _corners.Add(hit - pn * Vector3.Dot(hit - pp, pn));
                        if (_corners.Count >= 4) FinishCornerWall();
                        else Status = $"Wall {WallCount + 1}: corner {_corners.Count} of 4 tapped. Tap corner {_corners.Count + 1}" + (_corners.Count >= 3 ? ", or Next (3 is enough)." : ".");
                        break;
                    }
                    if (!Measure(ray, out c, out n) || Mathf.Abs(n.y) > 0.4f) { Status = "That isn't a wall: point at an upright surface."; return; }
                    // Normal towards you (into the room).
                    Vector3 toYou = ray.origin - c; toYou.y = 0;
                    if (Vector3.Dot(n, toYou) < 0) n = -n;
                    if (CornersMode)
                    {
                        n.y = 0; n.Normalize();
                        _planeP = c; _planeN = n; _corners.Clear();
                        Status = $"Wall {WallCount + 1} surface picked. Choose its thickness ({Thickness * 100:0} cm now), then tap corner 1 of 4.";
                        break;
                    }
                    _lines.Add(WallLine.Through(c.x, c.z, n.x, n.z));
                    _lineThick.Add(Thickness);
                    Status = $"{WallCount} wall(s). Point at the next wall, or press Next after the last one.";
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

        private int WallCount => _lines.Count + _cornerWalls.Count;

        private string WallsHelp(string before) => "Walls: " + (CornersMode
            ? "point at a WALL to pick its surface, then tap its corners (3-4)."
            : "point at each WALL in turn, going round the room.") + "\n" + before + " Press Next after the last wall.";

        private void AddLevelCorner(Vector3 p, string kind)
        {
            _corners.Add(p);
            if (_corners.Count >= 4) { FinishLevel(kind); return; }
            Status = $"{(kind == "floor" ? "Floor" : "Ceiling")} part: corner {_corners.Count} of 4. Tap corner {_corners.Count + 1}" + (_corners.Count >= 3 ? ", or Next (3 is enough)." : ".");
            DrawCorners();
        }

        private void FinishLevel(string kind)
        {
            float y = 0; foreach (var c in _corners) y += c.y; y /= _corners.Count;
            var pts = new Pt2[_corners.Count];
            for (int i = 0; i < _corners.Count; i++) pts[i] = RoomModel.ToRevit2(_corners[i]);
            float z = y - (_floorY ?? 0f);
            _levels.Add(new LevelAreaData { kind = kind, points = pts, z = z });
            _corners.Clear();
            Status = $"{(kind == "floor" ? "Floor" : "Ceiling")} part added at {z * 100:0} cm. Tap corners of another part, or Next.";
        }

        private void FinishCornerWall()
        {
            Vector3 n = _planeN.Value, p0 = _planeP.Value;
            Vector3 t = Vector3.Cross(Vector3.up, n).normalized; // along the wall
            float u0 = float.MaxValue, u1 = float.MinValue, y0 = float.MaxValue, y1 = float.MinValue;
            foreach (var c in _corners)
            {
                float u = Vector3.Dot(c - p0, t);
                u0 = Mathf.Min(u0, u); u1 = Mathf.Max(u1, u);
                y0 = Mathf.Min(y0, c.y); y1 = Mathf.Max(y1, c.y);
            }
            if (u1 - u0 < 0.1f || y1 - y0 < 0.2f) { Status = "Those corners are too close together: tap the wall's real corners."; _corners.Clear(); return; }
            Vector3 s = p0 + t * u0, e = p0 + t * u1;
            float floor = _floorY ?? 0f;
            // Close to the floor / ceiling: snap to them.
            if (y0 - floor < 0.08f) y0 = floor;
            if (_ceilY.HasValue && _ceilY.Value - y1 < 0.08f) y1 = _ceilY.Value;
            _cornerWalls.Add(new CornerWall { S = new Vector2(s.x, s.z), E = new Vector2(e.x, e.z), N = new Vector2(n.x, n.z), Z0 = y0 - floor, Z1 = y1 - floor, Thick = Thickness });
            _corners.Clear(); _planeP = _planeN = null;
            Status = $"Wall {WallCount}: {(u1 - u0) * 100:0} x {(y1 - y0) * 100:0} cm, {Thickness * 100:0} cm thick. Point at the next wall, or Next after the last one.";
        }

        private void DrawCorners()
        {
            if (_corners.Count == 0) return;
            var pts = new List<Vector3>(_corners);
            _outline.positionCount = pts.Count;
            _outline.SetPositions(pts.ToArray());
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
            _model.Remember();
            if (_cornerWalls.Count > 0 && _lines.Count == 0) { BuildCornerRoom(floorY, h); return; }
            // Mixed: corner walls join the one-tap walls as lines (their exact ends are worked out from neighbours).
            foreach (var cw in _cornerWalls)
            {
                var mid = (cw.S + cw.E) / 2;
                _lines.Add(WallLine.Through(mid.x, mid.y, cw.N.x, cw.N.y));
                _lineThick.Add(cw.Thick);
            }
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
                levelAreas = _levels.ToArray(),
            };
            for (int i = 0; i < data.walls.Length; i++)
                data.walls[i].thickness = walls.Count == _lineThick.Count ? _lineThick[i] : Thickness;
            _model.SetBuilt(data, floorY);
        }

        /// <summary>Every wall tapped by its corners: exact ends and heights; neighbours meeting near a corner are joined there.</summary>
        private void BuildCornerRoom(float floorY, float h)
        {
            int n = _cornerWalls.Count;
            var cw = new List<CornerWall>(_cornerWalls);
            for (int i = 0; i < n && n >= 2; i++)
            {
                int j = (i + 1) % n;
                if (j == 0 && n < 3) break;
                var a = cw[i]; var b = cw[j];
                Vector2 da = a.E - a.S, db = b.E - b.S;
                float den = da.x * db.y - da.y * db.x;
                if (Mathf.Abs(den) < 1e-4f) continue; // parallel
                float ta = ((b.S.x - a.S.x) * db.y - (b.S.y - a.S.y) * db.x) / den;
                Vector2 x = a.S + da * ta;
                if (Vector2.Distance(x, a.E) < 0.6f && Vector2.Distance(x, b.S) < 0.6f) { a.E = x; b.S = x; }
                else if (Vector2.Distance(x, a.E) < 0.6f && Vector2.Distance(x, b.E) < 0.6f) { a.E = x; b.E = x; }
                cw[i] = a; cw[j] = b;
            }
            var walls = new WallData[n];
            float top = 0;
            for (int i = 0; i < n; i++)
            {
                var w = cw[i];
                top = Mathf.Max(top, w.Z1);
                walls[i] = new WallData
                {
                    id = "W" + (i + 1),
                    start = new Pt2(w.S.x, w.S.y), end = new Pt2(w.E.x, w.E.y),
                    normal = new Pt2(w.N.x, w.N.y),
                    baseZ = w.Z0, height = w.Z1 - w.Z0, thickness = w.Thick,
                };
            }
            var data = new RoomData
            {
                capturedAt = System.DateTime.UtcNow.ToString("o"),
                device = SystemInfo.deviceModel,
                ceilingHeight = _ceilY.HasValue ? h : top,
                walls = walls,
                openings = new OpeningData[0],
                levelAreas = _levels.ToArray(),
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
                Status = "Not enough dots yet. Scan first in Point cloud mode (Auto scan or Ray gun), every wall floor to ceiling, or use Add dots + auto scan.";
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
            if (_corners.Count > 0) { DrawCorners(); return; }
            if (Current == Step.Walls && _lines.Count == 0 && _cornerWalls.Count > 0)
            {
                var cp = new List<Vector3>();
                foreach (var w in _cornerWalls) { cp.Add(new Vector3(w.S.x, (_floorY ?? 0) + 0.01f, w.S.y)); cp.Add(new Vector3(w.E.x, (_floorY ?? 0) + 0.01f, w.E.y)); }
                _outline.positionCount = cp.Count; _outline.SetPositions(cp.ToArray());
                return;
            }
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
