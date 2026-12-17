// Live AI object finder, fully on the headset (no internet).
//
// A few times a second a small vision model (YOLOv9, 80 everyday object types) looks at the
// passthrough camera picture. For the furniture-like things it recognises (chairs, sofas, beds,
// tables, TVs, plants, toilets, sinks, fridges...) it measures where they are with the headset's
// depth, shows a floating label, and once it has seen the same thing a few times it adds it to
// the Revit model as furniture (unless the room setup already has something there).
// You can then fix it like any other element (ModelEditor), or delete it.
//
// Switch it on / off with the "AI" button on the menu.
using System.Collections;
using System.Collections.Generic;
using Meta.XR;
using Unity.InferenceEngine;
using UnityEngine;

namespace RoomToRevit
{
    public class ObjectDetector : MonoBehaviour
    {
        const string EnabledKey = "r2r_ai";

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
        };

        public bool Enabled { get; private set; } = true;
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

        private IEnumerator Start()
        {
            Enabled = PlayerPrefs.GetInt(EnabledKey, 1) == 1;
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
                if (!Enabled) { ShowLabels(false); continue; }
                ShowLabels(true);
                yield return LookOnce();
            }
        }

        public void Toggle()
        {
            if (_failed) return;
            Enabled = !Enabled;
            PlayerPrefs.SetInt(EnabledKey, Enabled ? 1 : 0);
            PlayerPrefs.Save();
            Status = Enabled ? "AI: looking for furniture..." : "";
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
                if (c < 0 || c >= _classes.Length || !Wanted.ContainsKey(_classes[c])) continue;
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

            if (best.ModelId == null && best.Seen >= confirmAfter && _model != null && _model.Data != null)
            {
                var data = new FurnitureData
                {
                    kind = best.Kind,
                    center = RoomModel.ToRevit(best.Centre, floorY),
                    width = best.Width,
                    depth = best.Depth,
                    height = best.Height,
                    // Unity yaw (x towards z) is the Revit angle (x towards y), since Revit y = Unity z.
                    angle = best.Yaw,
                };
                best.ModelId = _model.AddFound(data) ?? "skip"; // "skip": room setup already has it
            }
            UpdateLabel(best);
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
            bool added = f.ModelId != null && f.ModelId != "skip";
            string title = char.ToUpper(f.Kind[0]) + f.Kind.Substring(1);
            f.Label.text = added ? $"{title}  (added)" : f.ModelId == "skip" ? $"{title}  (in room setup)" : $"{title}?";
            f.Label.color = added ? new Color(0.4f, 1f, 0.5f) : new Color(1f, 0.9f, 0.4f);
            f.Label.transform.position = f.Centre + Vector3.up * (f.Height + 0.08f);
        }

        private void LateUpdate()
        {
            var cam = Camera.main;
            if (cam == null) return;
            foreach (var f in _found)
                if (f.Label != null)
                    f.Label.transform.rotation = Quaternion.LookRotation(f.Label.transform.position - cam.transform.position, Vector3.up);
        }

        private void ShowLabels(bool on)
        {
            foreach (var f in _found) if (f.Label != null) f.Label.gameObject.SetActive(on);
        }

        private void UpdateStatus()
        {
            int added = 0, pending = 0;
            foreach (var f in _found)
            {
                if (f.ModelId != null && f.ModelId != "skip") added++;
                else if (f.ModelId == null) pending++;
            }
            Status = Enabled ? $"AI: {added} added to the model, {pending} being checked." : "";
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
