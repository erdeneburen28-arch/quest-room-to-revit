// One pointer for the whole app, from the controllers or from your bare hands.
//   Controller: laser from the controller, trigger = select, grip = grab, thumbstick.
//   Hand:       laser from your hand (like the Quest home screen),
//               pinch thumb + index = select (trigger), pinch thumb + middle = grab (grip).
//               Hands have no thumbstick: use the menu buttons for what the stick does.
// The right hand / controller is used first; the left one if the right is not there.
using UnityEngine;

namespace RoomToRevit
{
    public static class XrPointer
    {
        public static bool Valid { get; private set; }
        public static bool IsHand { get; private set; }
        public static Vector3 Origin { get; private set; }
        public static Quaternion Rotation { get; private set; } = Quaternion.identity;
        public static Ray Ray => new Ray(Origin, Rotation * Vector3.forward);
        public static bool Trigger { get; private set; }
        public static bool TriggerDown { get; private set; }
        public static bool Grip { get; private set; }
        public static bool GripDown { get; private set; }
        public static Vector2 Stick { get; private set; }
        public static OVRInput.Controller Controller { get; private set; } = OVRInput.Controller.RTouch;
        /// <summary>Tip of the pointing hand's index finger (hands only), for touching the menu.</summary>
        public static Vector3? IndexTip { get; private set; }

        private static int _frame = -1;
        private static bool _pinchIndex, _pinchMiddle;

        /// <summary>Reads the controllers / hands once per frame (safe to call many times).</summary>
        public static void Update()
        {
            if (_frame == Time.frameCount) return;
            _frame = Time.frameCount;
            bool prevTrigger = Trigger, prevGrip = Grip;
            Valid = false;
            IndexTip = null;

            var rig = Object.FindFirstObjectByType<OVRCameraRig>();
            if (rig == null) { Trigger = Grip = false; TriggerDown = GripDown = false; return; }
            Transform ts = rig.trackingSpace;

            // Controllers first.
            foreach (var c in new[] { OVRInput.Controller.RTouch, OVRInput.Controller.LTouch })
            {
                if (!OVRInput.IsControllerConnected(c)) continue;
                Controller = c;
                IsHand = false;
                Origin = ts.TransformPoint(OVRInput.GetLocalControllerPosition(c));
                Rotation = ts.rotation * OVRInput.GetLocalControllerRotation(c);
                Trigger = OVRInput.Get(OVRInput.Button.PrimaryIndexTrigger, c);
                Grip = OVRInput.Get(OVRInput.Button.PrimaryHandTrigger, c);
                Stick = OVRInput.Get(OVRInput.Axis2D.PrimaryThumbstick, c);
                Valid = true;
                break;
            }

            // Then hands.
            if (!Valid)
            {
                foreach (var h in new[] { OVRPlugin.Hand.HandRight, OVRPlugin.Hand.HandLeft })
                {
                    var state = new OVRPlugin.HandState();
                    if (!OVRPlugin.GetHandState(OVRPlugin.Step.Render, h, ref state)) continue;
                    if ((state.Status & OVRPlugin.HandStatus.HandTracked) == 0) continue;
                    if ((state.Status & OVRPlugin.HandStatus.InputStateValid) == 0) continue;
                    if ((state.Status & OVRPlugin.HandStatus.SystemGestureInProgress) != 0) continue;
                    OVRPose pose = state.PointerPose.ToOVRPose();
                    Controller = h == OVRPlugin.Hand.HandRight ? OVRInput.Controller.RHand : OVRInput.Controller.LHand;
                    IsHand = true;
                    Origin = ts.TransformPoint(pose.position);
                    Rotation = ts.rotation * pose.orientation;
                    // Pinch with a little hysteresis so it doesn't flicker.
                    float index = state.PinchStrength != null && state.PinchStrength.Length > 1 ? state.PinchStrength[1] : 0f;
                    float middle = state.PinchStrength != null && state.PinchStrength.Length > 2 ? state.PinchStrength[2] : 0f;
                    _pinchIndex = _pinchIndex ? index > 0.5f : index > 0.85f;
                    _pinchMiddle = _pinchMiddle ? middle > 0.5f : middle > 0.85f;
                    Trigger = _pinchIndex;
                    Grip = _pinchMiddle && !_pinchIndex;
                    Stick = Vector2.zero;
                    Valid = true;

                    // Index fingertip, from the hand skeleton (OpenXR: 26 joints, tip = 10; older: 24 bones, tip = 20).
                    var bp = state.BonePositions;
                    if (bp != null && bp.Length >= 24)
                    {
                        Vector3 local = bp[bp.Length >= 26 ? 10 : 20].FromFlippedZVector3f();
                        Vector3 tip = ts.TransformPoint(local);
                        if (Vector3.Distance(tip, Origin) > 0.35f) // given relative to the wrist
                        {
                            OVRPose root = state.RootPose.ToOVRPose();
                            tip = ts.TransformPoint(root.position + root.orientation * local);
                        }
                        if (Vector3.Distance(tip, Origin) < 0.35f) IndexTip = tip;
                    }
                    break;
                }
            }

            if (!Valid) { Trigger = Grip = false; Stick = Vector2.zero; }
            TriggerDown = Trigger && !prevTrigger;
            GripDown = Grip && !prevGrip;
        }

        /// <summary>A short buzz on the controller (hands can't buzz).</summary>
        public static void Buzz(float strength = 0.3f)
        {
            if (!Valid || IsHand) return;
            OVRInput.SetControllerVibration(0.2f, strength, Controller);
            BuzzStopper.Schedule();
        }

        private class BuzzStopper : MonoBehaviour
        {
            private static BuzzStopper _inst;
            private float _stopAt;

            public static void Schedule()
            {
                if (_inst == null) _inst = new GameObject("Buzz stopper").AddComponent<BuzzStopper>();
                _inst._stopAt = Time.time + 0.05f;
                _inst.enabled = true;
            }

            private void Update()
            {
                if (Time.time < _stopAt) return;
                OVRInput.SetControllerVibration(0, 0, OVRInput.Controller.RTouch);
                OVRInput.SetControllerVibration(0, 0, OVRInput.Controller.LTouch);
                enabled = false;
            }
        }
    }
}
