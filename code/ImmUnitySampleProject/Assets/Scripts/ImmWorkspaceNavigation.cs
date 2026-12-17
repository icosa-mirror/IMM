using UnityEngine;
using UnityEngine.XR;

namespace ImmPlayer
{
    // Rebase view and selection transforms at every hand
    // transition so adding, losing or releasing a controller never moves the scene.
    internal sealed class ImmWorkspaceNavigation
    {
        private int held;
        private Pose previous;
        private float previousSpan;
        private Vector3 position;
        private Quaternion rotation = Quaternion.identity;
        private float scale = 1;
        private readonly Vector3? fixedPivot;
        private readonly bool allowRotation, allowScale;

        internal ImmWorkspaceNavigation(Vector3? fixedPivot = null, bool allowRotation = true, bool allowScale = true)
        {
            this.fixedPivot = fixedPivot;
            this.allowRotation = allowRotation;
            this.allowScale = allowScale;
        }

        internal bool Grabbing => held != 0;
        internal Matrix4x4 View => Matrix4x4.TRS(position, rotation, Vector3.one * scale);

        internal bool Focus(Bounds localBounds, Matrix4x4 layerToWorld, Transform viewer)
        {
            // Document placement and IMM layer transforms use uniform scales.
            Vector3 center = layerToWorld.MultiplyPoint3x4(localBounds.center);
            float radius = localBounds.extents.magnitude * layerToWorld.MultiplyVector(Vector3.right).magnitude;
            if (!(radius > 0) || !float.IsFinite(radius) || !float.IsFinite(center.sqrMagnitude)) return false;
            float nextScale = Mathf.Clamp(scale * 0.25f / radius, 0.001f, 1000f);
            Vector3 target = viewer.position + viewer.forward * 0.65f;
            position = target + (position - center) * (nextScale / scale);
            scale = nextScale;
            held = 0;
            return true;
        }

        internal static bool ReadGrip(XRNode node, Transform rig, out Pose pose, out float stick)
        {
            var device = InputDevices.GetDeviceAtXRNode(node);
            pose = Pose.identity;
            stick = 0;
            if (!device.TryGetFeatureValue(CommonUsages.gripButton, out bool down) || !down ||
                !device.TryGetFeatureValue(CommonUsages.isTracked, out bool tracked) || !tracked ||
                !device.TryGetFeatureValue(CommonUsages.devicePosition, out Vector3 p) ||
                !device.TryGetFeatureValue(CommonUsages.deviceRotation, out Quaternion q)) return false;
            pose = new Pose(p, q);
            if (rig != null) pose = pose.GetTransformedBy(rig);
            if (device.TryGetFeatureValue(CommonUsages.primary2DAxis, out Vector2 axis)) stick = axis.y;
            return true;
        }

        internal static float StickScaleFactor(float stick, float dt)
        {
            float amount = Mathf.Sign(stick) * Mathf.InverseLerp(0.2f, 1, Mathf.Abs(stick));
            return Mathf.Pow(2, amount * Mathf.Min(dt, 0.1f) * 2);
        }

        internal bool Apply(bool left, Pose a, bool right, Pose b, float stick, float dt, bool upright)
        {
            int hands = (left ? 1 : 0) | (right ? 2 : 0);
            if (hands == 0) { held = 0; return false; }
            Pose current = left ? a : b;
            float span = 1;
            if (hands == 3)
            {
                Vector3 across = b.position - a.position;
                span = across.magnitude;
                if (span < 0.04f) { held = 0; return false; }
                across /= span;
                Vector3 up = upright ? Vector3.up : (a.up + b.up).normalized;
                Vector3 forward = Vector3.Cross(across, up);
                if (forward.sqrMagnitude < 0.001f) { held = 0; return false; }
                current = new Pose((a.position + b.position) * 0.5f, Quaternion.LookRotation(forward, up));
            }
            if (upright)
            {
                Vector3 forward = Vector3.ProjectOnPlane(current.forward, Vector3.up);
                if (forward.sqrMagnitude < 0.001f) { held = 0; return false; }
                current.rotation = Quaternion.LookRotation(forward);
            }

            bool continuing = held == hands;
            if (continuing)
            {
                float factor = hands == 3 ? span / previousSpan : StickScaleFactor(stick, dt);
                float nextScale = allowScale ? Mathf.Clamp(scale * factor, 0.001f, 1000) : scale;
                Quaternion turn = allowRotation ? current.rotation * Quaternion.Inverse(previous.rotation) : Quaternion.identity;
                Vector3 anchor = fixedPivot ?? previous.position;
                position = (fixedPivot ?? current.position) + turn * ((position - anchor) * (nextScale / scale));
                rotation = (turn * rotation).normalized;
                scale = nextScale;
            }
            held = hands;
            previous = current;
            previousSpan = span;
            return continuing;
        }
    }
}
