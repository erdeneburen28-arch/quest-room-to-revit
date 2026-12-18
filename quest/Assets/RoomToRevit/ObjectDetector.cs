// Live AI object finder, fully on the headset (no internet).
//
// A few times a second a small vision model looks at the passthrough camera picture. It is
// YOLOv9-tiny retrained on Burnee (see training/) to know 103 types: COCO's 80 everyday things plus
// 23 room items (doors, windows, sockets, wardrobes, desks, appliances...). For the furniture-like
// things it recognises (chairs, sofas, beds, tables, desks, cabinets, appliances...) it measures
// where they are with the headset's
// depth, shows a floating label, and once it has seen the same thing a few times it adds it to
// the Revit model as furniture (unless the room setup already has something there).
// You can then fix it like any other element (ModelEditor), or delete it.
//
// 3D modeling > AI scan sub-tab: it keeps looking while the sub-tab is open. Each thing it has seen
// a few times is placed as a glowing guess with its name and size; point the laser at it and press
// A to keep it (it goes to Revit) or B to delete it. Before a guess is placed or kept, its box is
// snapped to the scanned dots around it (FitToPoints), so the sizes follow the real object.
// Wall and ceiling items (doors, windows, sockets...) only get a blue label.
// "Fully automatic" room building runs it for the whole scan.
using System.Collections;
using System.Collections.Generic;
using Meta.XR;
using Unity.InferenceEngine;
using UnityEngine;

namespace RoomToRevit
{
    public class ObjectDetector : MonoBehaviour
    {
        [Tooltip("Lowest confidence (0..1) to count a detection.")]
        public float minScore = 0.35f;
        public float iouThreshold = 0.6f;
        [Tooltip("Seconds between two looks (the model takes time; this keeps the headset smooth).")]
        public float interval = 0.4f;
        [Tooltip("Sightings needed before something is added to the model.")]
        public int confirmAfter = 3;

        /// <summary>Model class name -> our furniture kind, typical depth (m) when only the front is visible.</summary>
        static readonly Dictionary<string, (string kind, float depth)> Wanted = new Dictionary<string, (string, float)>
        {
            ["chair"] = ("chair", 0.5f),
            ["sofa"] = ("sofa", 0.9f),
            ["bed"] = ("bed", 2.0f),
            ["diningtable"] = ("table", 0.8f),
            ["tvmonitor"] = ("screen", 0.1f),
            ["pottedplant"] = ("plant", 0.4f),
            ["toilet"] = ("toilet", 0.7f),
            ["sink"] = ("sink", 0.5f),
            ["refrigerator"] = ("fridge", 0.7f),
            ["oven"] = ("appliance", 0.6f),
            ["microwave"] = ("appliance", 0.4f),
            ["bench"] = ("other", 0.4f),
            // Room items the retrained model added (training/classes.py).
            ["desk"] = ("desk", 0.7f),
            ["cabinet"] = ("storage", 0.5f),
            ["wardrobe"] = ("storage", 0.6f),
            ["drawers"] = ("storage", 0.5f),
            ["shelf"] = ("storage", 0.35f),
            ["lamp"] = ("lamp", 0.4f),
            ["washing machine"] = ("appliance", 0.6f),
            ["dishwasher"] = ("appliance", 0.6f),
            ["stove"] = ("appliance", 0.6f),
            ["bathtub"] = ("other", 0.75f),
            ["fireplace"] = ("other", 0.5f),
        };

        /// <summary>Things on or in walls / ceilings: shown with a label only, not added to the model (yet).</summary>
        static readonly Dictionary<string, string> LabelOnly = new Dictionary<string, string>
        {
            ["door"] = "door", ["window"] = "window", ["socket"] = "socket", ["light switch"] = "light switch",
            ["radiator"] = "radiator", ["mirror"] = "mirror", ["curtain"] = "curtain", ["blind"] = "blind",
            ["ceiling fan"] = "ceiling fan", ["stairs"] = "stairs", ["shower"] = "shower", ["countertop"] = "countertop",
        };
        const string LabelId = "label"; // ModelId of label-only finds

        /// <summary>True while an AI scan is running.</summary>
        public bool Enabled { get; private set; }
        public float SecondsLeft => Enabled && !float.IsInfinity(_until) ? Mathf.Max(0, _until - Time.time) : 0;
        private float _until;
        public string Status { get; private set; } = "";

        private class Found
        {
            public string Kind, Name;
            public Vector3 Centre;   // middle of the footprint, on the floor (Unity)
            public float Width, Depth, Height, Yaw; // yaw: direction of the width side (degrees, Unity)
            public int Seen;
            public float LastSeen;
            public string ModelId;   // id in RoomModel once added
            public TextMesh Label;
        }

        private readonly List<Found> _found = new List<Found>();
        private PassthroughCameraAccess _camera;
        private EnvironmentRaycastManager _raycaster;
        private RoomModel _model;
        private Worker _worker;
        private Vector2Int _inputSize;
        private string[] _classes;
        private bool _failed;
        private bool _labelsOn, _startedDots;
        private ScanCapture _scan;

        private IEnumerator Start()
        {
            _model = FindFirstObjectByType<RoomModel>();
            try
            {
                var asset = Resources.Load<ModelAsset>("AI/yolov9");
                var classes = Resources.Load<TextAsset>("AI/yolo_classes");
                if (asset == null || classes == null) throw new System.Exception("AI model files are missing from the app.");
                _classes = classes.text.Split('\n');
                for (int i = 0; i < _classes.Length; i++) _classes[i] = _classes[i].Trim();
                var model = ModelLoader.Load(asset);
                var shape = model.inputs[0].shape;
                _inputSize = new Vector2Int(shape.Get(3), shape.Get(2));
                _worker = new Worker(model, BackendType.CPU);
            }
            catch (System.Exception e)
            {
                _failed = true;
                Status = "AI off: " + e.Message;
                yield break;
            }

            while (true)
            {
                yield return new WaitForSeconds(interval);
                if (!Enabled) continue;
                if (Time.time >= _until) { StopScan(); continue; }
                ShowLabels(true);
                if (_scan == null) _scan = FindFirstObjectByType<ScanCapture>();
                // The AI uses the dots you already scanned. Only with "AI scan + add dots" does it capture new ones.
                if (AddDots && _scan != null && !_scan.IsScanning) { _scan.StartScanningAnyMode(); _startedDots = true; }
                else if (!AddDots && _startedDots) { _scan?.Pause(); _startedDots = false; }
                yield return LookOnce();
            }
        }

        /// <summary>Off (default): the AI only looks, and fits its guesses to dots already scanned.
        /// On: it also captures new dots of everything in view while it scans.</summary>
        public bool AddDots { get; private set; }
        public void SetAddDots(bool on)
        {
            AddDots = on;
            if (!on && _startedDots) { _scan?.Pause(); _startedDots = false; }
        }

        /// <summary>The AI scan button: starts a 20-second scan, or finishes the running one early.</summary>
        public void Toggle()
        {
            if (Enabled) StopScan(); else StartScan(20f);
        }

        /// <summary>Start an AI scan for this many seconds (infinity: until StopScan).</summary>
        public void StartScan(float seconds)
        {
            if (_failed) return;
            _model?.EnsureData();
            Enabled = true;
            _until = Time.time + seconds;
            Status = "AI scan: look slowly around the room...";
        }

        /// <summary>Ends the scan and places everything seen at least twice as grey guesses.</summary>
        public void StopScan()
        {
            if (!Enabled) return;
            Enabled = false;
            if (_startedDots) { _scan?.Pause(); _startedDots = false; }
            int added = 0;
            foreach (var f in _found)
                if (f.ModelId == null && f.Seen >= 2 && AddToModel(f)) added++;
            foreach (var f in _found) UpdateLabel(f);
            int total = 0;
            foreach (var f in _found) if (f.ModelId != null && f.ModelId != "skip" && f.ModelId != LabelId) total++;
            Status = $"AI scan paused: {total} piece(s) of furniture placed. Point at a guess: A = Keep, B = Delete.";
            ShowLabels(_labelsOn);
            XrPointer.Buzz(0.3f);
        }

        private void OnDestroy()
        {
            _worker?.Dispose();
        }

        // ---------- One look ----------

        private IEnumerator LookOnce()
        {
            if (_camera == null) _camera = FindFirstObjectByType<PassthroughCameraAccess>();
            if (_raycaster == null) _raycaster = FindFirstObjectByType<EnvironmentRaycastManager>();
            if (_camera == null || !_camera.IsPlaying || _raycaster == null || !EnvironmentRaycastManager.IsSupported) yield break;

            Pose pose = _camera.GetCameraPose();
            Texture tex = _camera.GetTexture();
            if (tex == null) yield break;

            using var input = new Tensor<float>(new TensorShape(1, 3, _inputSize.y, _inputSize.x));
            TextureConverter.ToTensor(tex, input, new TextureTransform().SetDimensions(tex.width, tex.height, 3)); // same as Meta's sample
            _worker.Schedule(input);

            var boxesA = (_worker.PeekOutput(0) as Tensor<float>).ReadbackAndCloneAsync().GetAwaiter();
            while (!boxesA.IsCompleted) yield return null;
            using var boxes = boxesA.GetResult();
            var idsA = (_worker.PeekOutput(1) as Tensor<int>).ReadbackAndCloneAsync().GetAwaiter();
            while (!idsA.IsCompleted) yield return null;
            using var ids = idsA.GetResult();
            var scoresA = (_worker.PeekOutput(2) as Tensor<float>).ReadbackAndCloneAsync().GetAwaiter();
            while (!scoresA.IsCompleted) yield return null;
            using var scores = scoresA.GetResult();

            int n = scores.shape[0];
            if (n == 0 || boxes.shape[0] == 0 || ids.shape[0] == 0) { UpdateStatus(); yield break; }

            // Best boxes first, drop overlapping ones (non-max suppression).
            var order = new List<int>();
            for (int i = 0; i < n; i++)
            {
                if (scores[i] < minScore) continue;
                int c = ids[i];
                if (c < 0 || c >= _classes.Length) continue;
                if (!Wanted.ContainsKey(_classes[c]) && !LabelOnly.ContainsKey(_classes[c])) continue;
                order.Add(i);
            }
            order.Sort((a, b) => scores[b].CompareTo(scores[a]));
            var kept = new List<Rect>();
            foreach (int i in order)
            {
                var r = Rect.MinMaxRect(boxes[i, 0], boxes[i, 1], boxes[i, 2], boxes[i, 3]);
                bool overlap = false;
                foreach (var k in kept) if (IoU(r, k) > iouThreshold) { overlap = true; break; }
                if (overlap) continue;
                kept.Add(r);
                Measure(_classes[ids[i]], r, pose);
                if (kept.Count >= 8) break;
            }
            UpdateStatus();
        }

        private static float IoU(Rect a, Rect b)
        {
            float x1 = Mathf.Max(a.xMin, b.xMin), y1 = Mathf.Max(a.yMin, b.yMin);
            float x2 = Mathf.Min(a.xMax, b.xMax), y2 = Mathf.Min(a.yMax, b.yMax);
            float inter = Mathf.Max(0, x2 - x1) * Mathf.Max(0, y2 - y1);
            float uni = a.width * a.height + b.width * b.height - inter;
            return uni <= 0 ? 0 : inter / uni;
        }

        // ---------- From a 2D box to a 3D piece of furniture ----------

        private void Measure(string cls, Rect box, Pose pose)
        {
            if (LabelOnly.TryGetValue(cls, out string labelKind)) { MarkOnly(labelKind, cls, box, pose); return; }
            var (kind, typicalDepth) = Wanted[cls];
            float floorY = _model != null ? _model.FloorY : 0f;

            // Shoot a 5 x 5 grid of depth rays through the box (model y runs top-down; viewport y bottom-up).
            var pts = new List<Vector3>();
            for (int j = 0; j < 5; j++)
            for (int i = 0; i < 5; i++)
            {
                float px = Mathf.Lerp(box.xMin, box.xMax, (i + 0.5f) / 5f) / _inputSize.x;
                float py = Mathf.Lerp(box.yMin, box.yMax, (j + 0.5f) / 5f) / _inputSize.y;
                Ray ray = _camera.ViewportPointToRay(new Vector2(px, 1f - py), pose);
                if (!_raycaster.Raycast(ray, out EnvironmentRaycastHit hit, 5f)) continue;
                if (hit.status != EnvironmentRaycastHitStatus.Hit) continue;
                if (hit.point.y < floorY + 0.02f) continue; // the floor under/behind it
                pts.Add(hit.point);
            }
            if (pts.Count < 5) return;

            // Width along the camera's right, front face along its forward.
            Vector3 right = pose.rotation * Vector3.right; right.y = 0; right.Normalize();
            Vector3 fwd = Vector3.Cross(right, Vector3.up); // horizontal, away from you
            if (Vector3.Dot(fwd, pose.rotation * Vector3.forward) < 0) fwd = -fwd;
            var along = new List<float>(); var deep = new List<float>(); float top = float.MinValue;
            foreach (var p in pts) { along.Add(Vector3.Dot(p, right)); deep.Add(Vector3.Dot(p, fwd)); top = Mathf.Max(top, p.y); }
            along.Sort(); deep.Sort();
            float a0 = along[along.Count / 10], a1 = along[along.Count - 1 - along.Count / 10]; // ignore stray hits
            float front = deep[deep.Count / 4];
            float width = Mathf.Max(0.2f, a1 - a0 + 0.05f);
            float depth = Mathf.Max(typicalDepth, deep[deep.Count - 1 - deep.Count / 10] - front);
            float height = Mathf.Max(0.1f, top - floorY);
            Vector3 centre = right * ((a0 + a1) / 2) + fwd * (front + depth / 2);
            centre.y = floorY;
            float yaw = Mathf.Atan2(right.z, right.x) * Mathf.Rad2Deg;

            // Same thing seen before? Average it in; else remember a new one.
            Found best = null; float bestD = float.MaxValue;
            foreach (var f in _found)
            {
                if (f.Kind != kind) continue;
                float d = Vector2.Distance(new Vector2(f.Centre.x, f.Centre.z), new Vector2(centre.x, centre.z));
                if (d < Mathf.Max(0.5f, Mathf.Max(f.Width, f.Depth) * 0.6f) && d < bestD) { bestD = d; best = f; }
            }
            if (best == null)
            {
                best = new Found { Kind = kind, Name = cls, Centre = centre, Width = width, Depth = depth, Height = height, Yaw = yaw };
                _found.Add(best);
            }
            else
            {
                float k = 1f / Mathf.Min(best.Seen + 1, 6); // running average, later looks still count
                best.Centre = Vector3.Lerp(best.Centre, centre, k);
                best.Width = Mathf.Lerp(best.Width, width, k);
                best.Depth = Mathf.Lerp(best.Depth, depth, k);
                best.Height = Mathf.Lerp(best.Height, height, k);
            }
            best.Seen++;
            best.LastSeen = Time.time;

            if (best.ModelId == null && best.Seen >= confirmAfter) AddToModel(best);
            UpdateLabel(best);
        }

        /// <summary>Wall / ceiling items: find the spot with a few depth rays and show a label there.</summary>
        private void MarkOnly(string kind, string cls, Rect box, Pose pose)
        {
            var pts = new List<Vector3>();
            for (int j = 0; j < 3; j++)
            for (int i = 0; i < 3; i++)
            {
                float px = Mathf.Lerp(box.xMin, box.xMax, (i + 0.5f) / 3f) / _inputSize.x;
                float py = Mathf.Lerp(box.yMin, box.yMax, (j + 0.5f) / 3f) / _inputSize.y;
                Ray ray = _camera.ViewportPointToRay(new Vector2(px, 1f - py), pose);
                if (_raycaster.Raycast(ray, out EnvironmentRaycastHit hit, 6f) && hit.status == EnvironmentRaycastHitStatus.Hit)
                    pts.Add(hit.point);
            }
            if (pts.Count < 3) return;
            pts.Sort((a, b) => Vector3.Dot(a - pose.position, pose.forward).CompareTo(Vector3.Dot(b - pose.position, pose.forward)));
            Vector3 spot = pts[pts.Count / 2]; // middle distance: ignores hits through glass or past the edge
            float top = float.MinValue; foreach (var p in pts) top = Mathf.Max(top, p.y);

            Found best = null; float bestD = float.MaxValue;
            foreach (var f in _found)
            {
                if (f.Kind != kind || f.ModelId != LabelId) continue;
                float d = Vector3.Distance(f.Centre, spot);
                if (d < 0.4f && d < bestD) { bestD = d; best = f; }
            }
            if (best == null)
            {
                best = new Found { Kind = kind, Name = cls, Centre = spot, ModelId = LabelId };
                _found.Add(best);
            }
            else best.Centre = Vector3.Lerp(best.Centre, spot, 1f / Mathf.Min(best.Seen + 1, 6));
            best.Height = Mathf.Max(0.05f, top - best.Centre.y);
            best.Seen++;
            best.LastSeen = Time.time;
            UpdateLabel(best);
        }

        private bool AddToModel(Found f)
        {
            if (_model == null || f.ModelId == LabelId) return false;
            _model.EnsureData();
            var data = new FurnitureData
            {
                kind = f.Kind,
                center = RoomModel.ToRevit(f.Centre, _model.FloorY),
                width = f.Width,
                depth = f.Depth,
                height = f.Height,
                // Unity yaw (x towards z) is the Revit angle (x towards y), since Revit y = Unity z.
                angle = f.Yaw,
            };
            FitToPoints(data);
            f.ModelId = _model.AddFound(data) ?? "skip"; // "skip": already in the model
            return f.ModelId != "skip";
        }

        // ---------- Labels and status ----------

        private void UpdateLabel(Found f)
        {
            if (f.Label == null)
            {
                var go = new GameObject("AI label");
                f.Label = go.AddComponent<TextMesh>();
                var font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
                f.Label.font = font;
                f.Label.fontSize = 64;
                f.Label.characterSize = 0.0018f;
                f.Label.anchor = TextAnchor.LowerCenter;
                f.Label.alignment = TextAlignment.Center;
                go.GetComponent<MeshRenderer>().sharedMaterial = font.material;
            }
            string title = char.ToUpper(f.Kind[0]) + f.Kind.Substring(1);
            if (f.ModelId == LabelId)
            {
                f.Label.text = title;
                f.Label.color = new Color(0.55f, 0.85f, 1f); // blue: label only, not in the Revit model
                f.Label.transform.position = f.Centre + Vector3.up * (f.Height + 0.05f);
                return;
            }
            bool added = f.ModelId != null && f.ModelId != "skip";
            f.Label.text = added ? $"{title}  (placed)" : f.ModelId == "skip" ? $"{title}  (already there)" : $"{title}?";
            f.Label.color = added ? new Color(0.4f, 1f, 0.5f) : new Color(1f, 0.9f, 0.4f);
            f.Label.transform.position = f.Centre + Vector3.up * (f.Height + 0.08f);
        }

        private void LateUpdate()
        {
            var cam = Camera.main;
            if (cam == null) return;
            foreach (var f in _found)
            {
                if (f.Label == null) continue;
                if (f.Label.gameObject.activeSelf) FollowModel(f);
                f.Label.transform.rotation = Quaternion.LookRotation(f.Label.transform.position - cam.transform.position, Vector3.up);
            }
        }

        /// <summary>Placed pieces: the label follows the model (moved, resized, kept or deleted).</summary>
        private void FollowModel(Found f)
        {
            if (_model == null || f.ModelId == null || f.ModelId == "skip" || f.ModelId == LabelId) return;
            var d = _model.Furniture(f.ModelId);
            if (d == null) { f.Label.text = ""; return; } // deleted
            string title = string.IsNullOrEmpty(d.kind) ? "Object" : char.ToUpper(d.kind[0]) + d.kind.Substring(1);
            string size = $"{Mathf.RoundToInt(d.width * 100)} x {Mathf.RoundToInt(d.depth * 100)} x {Mathf.RoundToInt(d.height * 100)} cm";
            f.Label.text = d.suggested ? $"{title}?  {size}" : $"{title}  (kept)  {size}";
            f.Label.color = d.suggested ? new Color(1f, 0.9f, 0.4f) : new Color(0.45f, 0.9f, 0.6f);
            f.Label.transform.position = _model.ToUnity(d.center) + Vector3.up * (d.height + 0.08f);
        }

        private void ShowLabels(bool on)
        {
            foreach (var f in _found) if (f.Label != null) f.Label.gameObject.SetActive(on);
        }

        /// <summary>Labels stay up while the AI scan sub-tab is open, even when scanning is paused.</summary>
        public void SetLabelsVisible(bool on)
        {
            _labelsOn = on;
            ShowLabels(on || Enabled);
        }

        // ---------- Keep / delete (AI scan sub-tab) ----------

        private static bool IsAiGuess(FurnitureData f) => f != null && f.suggested && (f.id ?? "").StartsWith("A");

        public int GuessCount
        {
            get
            {
                int n = 0;
                if (_model?.Data?.furniture != null) foreach (var f in _model.Data.furniture) if (IsAiGuess(f)) n++;
                return n;
            }
        }

        /// <summary>Keep one piece: snap it to the latest dots, then it goes to Revit.</summary>
        public void Keep(string id)
        {
            var f = _model?.Furniture(id);
            if (f == null) return;
            if (f.suggested) FitToPoints(f);
            _model.Keep(id);
        }

        /// <summary>Keep every AI guess (walls and openings from the room builder are left alone).</summary>
        public void KeepAll()
        {
            if (_model?.Data?.furniture == null) return;
            foreach (var f in _model.Data.furniture)
                if (IsAiGuess(f)) { FitToPoints(f); f.suggested = false; }
            _model.MarkEdited(true);
        }

        public void DeleteAllGuesses()
        {
            if (_model?.Data?.furniture == null) return;
            var ids = new List<string>();
            foreach (var f in _model.Data.furniture) if (IsAiGuess(f)) ids.Add(f.id);
            foreach (var id in ids) _model.Delete(id);
        }

        /// <summary>Short lines for the menu's FOUND list: placed pieces first, then label-only items.</summary>
        public List<string> FoundLines(int max)
        {
            var lines = new List<string>();
            if (_model?.Data?.furniture != null)
                foreach (var d in _model.Data.furniture)
                {
                    if (!(d.id ?? "").StartsWith("A")) continue;
                    if (lines.Count >= max - 1) break;
                    string title = string.IsNullOrEmpty(d.kind) ? "Object" : char.ToUpper(d.kind[0]) + d.kind.Substring(1);
                    lines.Add($"{title,-12} {Mathf.RoundToInt(d.width * 100)} x {Mathf.RoundToInt(d.depth * 100)} x {Mathf.RoundToInt(d.height * 100)} cm"
                              + (d.suggested ? "   guess: A keep / B delete" : "   kept"));
                }
            var marks = new Dictionary<string, int>();
            foreach (var f in _found) if (f.ModelId == LabelId) marks[f.Kind] = marks.TryGetValue(f.Kind, out int n) ? n + 1 : 1;
            if (marks.Count > 0)
            {
                var parts = new List<string>();
                foreach (var kv in marks) parts.Add(kv.Value > 1 ? $"{kv.Key} x{kv.Value}" : kv.Key);
                lines.Add("Labels only: " + string.Join(", ", parts));
            }
            return lines;
        }

        // ---------- Snapping to the scanned dots ----------

        /// <summary>
        /// Tightens a piece's box to the scanned dots inside it (a little margin around the guess),
        /// leaving out the floor and dots on the walls. Needs at least 30 dots, else it is left as is.
        /// Sizes may change by at most half either way, so a few stray dots can't blow it up.
        /// </summary>
        public void FitToPoints(FurnitureData f)
        {
            if (_scan == null) _scan = FindFirstObjectByType<ScanCapture>();
            if (_scan == null || _scan.CellCount == 0 || _model == null || f == null) return;
            const float margin = 0.15f;
            float a = f.angle * Mathf.Deg2Rad;
            Vector3 right = new Vector3(Mathf.Cos(a), 0, Mathf.Sin(a));
            Vector3 fwd = Vector3.Cross(right, Vector3.up);
            Vector3 c = _model.ToUnity(f.center); // on the floor
            float floorY = _model.FloorY;
            var near = new List<Vector3>();
            float radius = 0.5f * Mathf.Sqrt(f.width * f.width + f.depth * f.depth + f.height * f.height) + margin;
            _scan.PointsNear(c + Vector3.up * (f.height / 2), radius, near, 20000);

            var walls = _model.Data?.walls;
            var us = new List<float>(); var vs = new List<float>(); var ys = new List<float>();
            foreach (var p in near)
            {
                float y = p.y - floorY;
                if (y < 0.03f || y > f.height + 0.3f) continue;
                Vector3 q = p - c;
                float u = Vector3.Dot(q, right), v = Vector3.Dot(q, fwd);
                if (Mathf.Abs(u) > f.width / 2 + margin || Mathf.Abs(v) > f.depth / 2 + margin) continue;
                if (walls != null && NearWall(walls, p, 0.06f)) continue;
                us.Add(u); vs.Add(v); ys.Add(y);
            }
            if (us.Count < 30) return;
            us.Sort(); vs.Sort(); ys.Sort();
            float P(List<float> l, float t) => l[Mathf.Clamp(Mathf.RoundToInt(t * (l.Count - 1)), 0, l.Count - 1)];
            float u0 = P(us, 0.03f), u1 = P(us, 0.97f), v0 = P(vs, 0.03f), v1 = P(vs, 0.97f), top = P(ys, 0.97f);
            float w = Mathf.Clamp(u1 - u0, f.width * 0.5f, f.width * 1.5f);
            float d = Mathf.Clamp(v1 - v0, f.depth * 0.5f, f.depth * 1.5f);
            float h = Mathf.Clamp(top, f.height * 0.5f, f.height * 1.5f);
            Vector3 nc = c + right * ((u0 + u1) / 2) + fwd * ((v0 + v1) / 2);
            nc.y = floorY;
            f.center = RoomModel.ToRevit(nc, floorY);
            f.width = Mathf.Max(0.1f, w);
            f.depth = Mathf.Max(0.1f, d);
            f.height = Mathf.Max(0.05f, h);
        }

        private static bool NearWall(WallData[] walls, Vector3 p, float dist)
        {
            var q = new Vector2(p.x, p.z);
            foreach (var w in walls)
            {
                var a = new Vector2(w.start.x, w.start.y); var b = new Vector2(w.end.x, w.end.y);
                var ab = b - a; float t = Mathf.Clamp01(Vector2.Dot(q - a, ab) / Mathf.Max(ab.sqrMagnitude, 1e-6f));
                if ((a + ab * t - q).magnitude < dist) return true;
            }
            return false;
        }

        private void UpdateStatus()
        {
            int added = 0, pending = 0;
            foreach (var f in _found)
            {
                if (f.ModelId == LabelId) continue;
                if (f.ModelId != null && f.ModelId != "skip") added++;
                else if (f.ModelId == null) pending++;
            }
            if (!Enabled) return;
            string time = float.IsInfinity(_until) ? "" : $" {SecondsLeft:0} s left.";
            Status = $"AI scan:{time} Look slowly around. {added} placed, {pending} being checked.";
        }

        /// <summary>Forget everything found (after Undo all edits or a new room).</summary>
        public void Forget()
        {
            foreach (var f in _found) if (f.Label != null) Destroy(f.Label.gameObject);
            _found.Clear();
            UpdateStatus();
        }
    }
}
