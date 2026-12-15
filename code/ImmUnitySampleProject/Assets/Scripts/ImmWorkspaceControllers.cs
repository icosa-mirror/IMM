using UnityEngine;
using UnityEngine.XR;

namespace ImmPlayer
{
    // The grip locates the body in the hand. OpenXR's aim direction is the
    // forward axis for the button deck and the workspace pointer.
    internal sealed class ImmWorkspaceControllers
    {
        private readonly GameObject root = new GameObject("Workspace controllers");
        private readonly Material shell, trim, mint, amber;
        private readonly Transform left, right, ray;

        internal ImmWorkspaceControllers(XRNode toolHand)
        {
            var lit = Shader.Find("Universal Render Pipeline/Lit");
            var unlit = Shader.Find("Universal Render Pipeline/Unlit");
            shell = new Material(lit) { color = new Color32(203, 217, 225, 255) };
            trim = new Material(lit) { color = new Color32(39, 53, 68, 255) };
            mint = new Material(unlit) { color = new Color32(101, 225, 196, 255) };
            amber = new Material(unlit) { color = new Color32(255, 184, 107, 255) };
            left = CreateHand(XRNode.LeftHand, toolHand);
            right = CreateHand(XRNode.RightHand, toolHand);
            ray = Part(root.transform, "Pointer", "Cylinder", mint, Vector3.zero, Vector3.one);
            ray.gameObject.SetActive(false);
        }

        private Transform CreateHand(XRNode hand, XRNode toolHand)
        {
            var body = new GameObject(hand.ToString()).transform;
            body.SetParent(root.transform, false);
            var accent = hand == toolHand ? mint : amber;
            float sign = hand == XRNode.RightHand ? 1 : -1;
            Part(body, "Grip", "Capsule", shell, new Vector3(0, -22, -6), new Vector3(37, 60, 39), 18);
            Part(body, "Trigger", "Sphere", trim, new Vector3(0, 12, 23), new Vector3(22, 28, 19));
            Part(body, "Housing", "Sphere", shell, new Vector3(0, 29, 0), new Vector3(66, 48, 74));
            Part(body, "Deck", "Cylinder", trim, new Vector3(0, 45, 0), new Vector3(58, 4, 61), 9);
            Part(body, "Stick", "Cylinder", trim, new Vector3(10 * sign, 55, 6), new Vector3(15, 7, 15), 9);
            Part(body, "Stick cap", "Cylinder", accent, new Vector3(10 * sign, 62, 7), new Vector3(18, 2, 18), 9);
            Part(body, "Primary", "Sphere", shell, new Vector3(-6 * sign, 52, -12), new Vector3(11, 8, 11));
            Part(body, "Secondary", "Sphere", accent, new Vector3(-14 * sign, 50, 2), new Vector3(11, 8, 11));
            return body;
        }

        private static Transform Part(Transform parent, string name, string mesh, Material material,
            Vector3 positionMm, Vector3 scaleMm, float pitch = 0)
        {
            var part = new GameObject(name);
            part.transform.SetParent(parent, false);
            part.transform.localPosition = positionMm * 0.001f;
            part.transform.localRotation = Quaternion.Euler(pitch, 0, 0);
            part.transform.localScale = scaleMm * 0.001f;
            part.AddComponent<MeshFilter>().sharedMesh = Resources.GetBuiltinResource<Mesh>($"{mesh}.fbx");
            var renderer = part.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            return part.transform;
        }

        internal void Track(XRNode hand, bool tracked, Pose pose)
        {
            var model = hand == XRNode.LeftHand ? left : right;
            model.gameObject.SetActive(tracked);
            if (tracked) model.SetPositionAndRotation(pose.position, pose.rotation);
        }

        internal void Point(Ray aim, float distance)
        {
            ray.gameObject.SetActive(true);
            ray.SetPositionAndRotation(aim.GetPoint(distance / 2), Quaternion.FromToRotation(Vector3.up, aim.direction));
            ray.localScale = new Vector3(0.0015f, distance / 2, 0.0015f);
        }

        internal void HideRay() => ray.gameObject.SetActive(false);

        internal void Dispose()
        {
            if (root != null) Object.Destroy(root);
            Object.Destroy(shell);
            Object.Destroy(trim);
            Object.Destroy(mint);
            Object.Destroy(amber);
        }
    }
}
