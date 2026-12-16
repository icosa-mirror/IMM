using UnityEngine;
using UnityEngine.XR;

namespace ImmPlayer
{
    internal sealed class ImmWorkspaceControllers
    {
        private readonly GameObject root = new GameObject("Workspace controllers");
        private readonly Transform left, right, ray;
        private readonly Material leftShell, rightShell, mint;

        internal ImmWorkspaceControllers()
        {
            left = CreateHand("left", out leftShell);
            right = CreateHand("right", out rightShell);
            mint = new Material(Resources.Load<Material>("ImmToolUnlit")) { color = new Color32(101, 225, 196, 255) };
            ray = new GameObject("Pointer").transform;
            ray.SetParent(root.transform, false);
            ray.gameObject.AddComponent<MeshFilter>().sharedMesh = Resources.GetBuiltinResource<Mesh>("Cylinder.fbx");
            var renderer = ray.gameObject.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = mint;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            ray.gameObject.SetActive(false);
        }

        private Transform CreateHand(string hand, out Material shell)
        {
            string path = $"WorkspaceControllers/{hand}";
            var body = Object.Instantiate(Resources.Load<GameObject>(path), root.transform, false);
            body.name = $"{hand} controller";
            body.SetActive(false);
            shell = new Material(Resources.Load<Material>("ImmControllerShell"));
            shell.SetTexture("_BaseMap", Resources.Load<Texture2D>($"{path}-color"));
            shell.SetFloat("_Smoothness", 0.35f);
            var renderer = body.GetComponentInChildren<MeshRenderer>(true);
            renderer.sharedMaterial = shell;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            return body.transform;
        }

        internal void Track(XRNode hand, bool tracked, Pose pose)
        {
            var model = hand == XRNode.LeftHand ? left : right;
            model.gameObject.SetActive(tracked);
            // FBX import mirrors X. The OpenXR grip coordinate conversion mirrors Z.
            if (tracked) model.SetPositionAndRotation(pose.position, pose.rotation * Quaternion.Euler(0, 180, 0));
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
            Object.Destroy(leftShell);
            Object.Destroy(rightShell);
            Object.Destroy(mint);
        }
    }
}
