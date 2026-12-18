// The Edit tab's tool wheel: hold A and a small wheel with four tools appears in front of the
// right controller. Push the thumbstick, or move the controller, towards a tool; let go of A to pick it.
//   up: Move   right: Push / pull   down: Move edge   left: Move corner
using UnityEngine;

namespace RoomToRevit
{
    public class ToolWheel : MonoBehaviour
    {
        static readonly Color Idle = new Color(0.22f, 0.23f, 0.26f, 0.92f);
        static readonly Color Lit = new Color(0.09f, 0.47f, 0.95f, 0.95f);
        static readonly char[] Glyphs = { '\ue89f', '\ue5d7', '\ue922', '\ue837' }; // open_with, unfold_more, timeline, radio_button_checked
        static readonly Vector2[] Dirs = { Vector2.up, Vector2.right, Vector2.down, Vector2.left };

        public bool IsOpen { get; private set; }
        public int Hover { get; private set; } = -1;

        private Transform _root;
        private readonly Renderer[] _segs = new Renderer[4];
        private Vector3 _openPos;

        private void Build()
        {
            _root = new GameObject("Tool wheel").transform;
            for (int i = 0; i < 4; i++)
            {
                var q = GameObject.CreatePrimitive(PrimitiveType.Quad);
                Destroy(q.GetComponent<Collider>());
                q.transform.SetParent(_root, false);
                q.transform.localPosition = (Vector3)(Dirs[i] * 0.055f);
                q.transform.localScale = new Vector3(0.05f, 0.05f, 1);
                var r = q.GetComponent<Renderer>();
                r.material = new Material(HudMenu.Mat()) { color = Idle };
                _segs[i] = r;

                var icon = new GameObject("Icon").AddComponent<TextMesh>();
                icon.transform.SetParent(q.transform, false);
                icon.transform.localPosition = new Vector3(0, 0.12f, -0.01f);
                icon.transform.localScale = Vector3.one * 20f; // undo the quad's 0.05 scale
                icon.characterSize = 0.0016f; icon.fontSize = 64; icon.anchor = TextAnchor.MiddleCenter;
                if (Icon.Font != null) { icon.font = Icon.Font; icon.GetComponent<MeshRenderer>().sharedMaterial = Icon.Font.material; }
                icon.text = Glyphs[i].ToString();

                var label = new GameObject("Label").AddComponent<TextMesh>();
                label.transform.SetParent(q.transform, false);
                label.transform.localPosition = new Vector3(0, -0.28f, -0.01f);
                label.transform.localScale = Vector3.one * 20f;
                label.characterSize = 0.0007f; label.fontSize = 64; label.anchor = TextAnchor.MiddleCenter;
                label.text = ObjectEditTool.ToolNames[i];
            }
            _root.gameObject.SetActive(false);
        }

        /// <summary>Shows the wheel at the controller, facing the eyes; current = the tool in use.</summary>
        public void Open(Vector3 controllerPos, Transform eyes, int current)
        {
            if (_root == null) Build();
            _openPos = controllerPos;
            _root.position = controllerPos + Vector3.up * 0.08f;
            _root.rotation = Quaternion.LookRotation(_root.position - eyes.position, Vector3.up);
            Hover = current;
            IsOpen = true;
            _root.gameObject.SetActive(true);
            Paint();
        }

        /// <summary>Every frame while A is held: the stick, or the controller moved 4 cm, picks a tool.</summary>
        public void Track(Vector2 stick, Vector3 controllerPos)
        {
            if (!IsOpen) return;
            Vector2 d = stick;
            if (d.magnitude < 0.5f)
            {
                Vector3 m = controllerPos - _openPos;
                var local = new Vector2(Vector3.Dot(m, _root.right), Vector3.Dot(m, _root.up));
                d = local.magnitude > 0.04f ? local : Vector2.zero;
            }
            if (d != Vector2.zero)
            {
                int best = 0; float bd = -2;
                for (int i = 0; i < 4; i++) { float dot = Vector2.Dot(d.normalized, Dirs[i]); if (dot > bd) { bd = dot; best = i; } }
                if (best != Hover) { Hover = best; XrPointer.Buzz(0.05f); }
            }
            Paint();
        }

        /// <summary>Hides the wheel; returns the tool picked.</summary>
        public int Close()
        {
            IsOpen = false;
            if (_root != null) _root.gameObject.SetActive(false);
            return Hover;
        }

        private void Paint()
        {
            for (int i = 0; i < 4; i++) _segs[i].material.color = i == Hover ? Lit : Idle;
        }
    }
}
