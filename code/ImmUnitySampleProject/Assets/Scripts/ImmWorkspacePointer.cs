using System;
using UnityEngine;
using UnityEngine.UIElements;
using UnityEngine.XR;

namespace ImmPlayer
{
    // A tracked ray targets the same controls as the mouse. Actions in userData
    // are either presses (Action) or a horizontal drag fraction (Action<float>).
    internal sealed class ImmWorkspacePointer
    {
        private readonly Transform rig, surface;
        private readonly VisualElement panel;
        private readonly ScrollView scrollView;

        internal ImmWorkspacePointer(Transform rig, Transform surface, VisualElement panel, ScrollView scrollView)
        {
            this.rig = rig;
            this.surface = surface;
            this.panel = panel;
            this.scrollView = scrollView;
            panel.style.visibility = Visibility.Hidden;
        }

        internal void Update()
        {
            if (waitingForHead) PlaceInFrontOfHead();
            if (!waitingForHead) UpdatePointer();
        }

        private static readonly InputFeatureUsage<Vector3> AimPosition = new("PointerPosition");
        private static readonly InputFeatureUsage<Quaternion> AimRotation = new("PointerRotation");
        private bool waitingForHead = true;

        private void PlaceInFrontOfHead()
        {
            // Loading can complete before the tracked pose driver has moved the camera.
            var head = InputDevices.GetDeviceAtXRNode(XRNode.CenterEye);
            if (!head.TryGetFeatureValue(CommonUsages.isTracked, out bool tracked) || !tracked ||
                !head.TryGetFeatureValue(CommonUsages.centerEyePosition, out Vector3 position) ||
                !head.TryGetFeatureValue(CommonUsages.centerEyeRotation, out Quaternion rotation)) return;
            if (rig != null)
            {
                position = rig.TransformPoint(position);
                rotation = rig.rotation * rotation;
            }
            surface.SetPositionAndRotation(position + rotation * new Vector3(0, -0.18f, 0.9f),
                rotation * Quaternion.Euler(12, 0, 0));
            waitingForHead = false;
            panel.style.visibility = Visibility.Visible;
        }

        private VisualElement cursor, hovered, drag;
        private bool pressed, gripping;
        private Vector3 grabOffset;
        private Quaternion grabRotation;

        // Use the same button actions and normalised scrub positions as desktop pointer events.
        // Work in UIDocument space so the ray also follows a moved or scaled panel.
        private void UpdatePointer()
        {
            var device = InputDevices.GetDeviceAtXRNode(XRNode.RightHand);
            if (!device.TryGetFeatureValue(AimPosition, out Vector3 origin) ||
                !device.TryGetFeatureValue(AimRotation, out Quaternion rotation) ||
                !device.TryGetFeatureValue(CommonUsages.triggerButton, out bool trigger))
            {
                PointerExit();
                pressed = false;
                return;
            }

            if (rig != null)
            {
                origin = rig.TransformPoint(origin);
                rotation = rig.rotation * rotation;
            }
            device.TryGetFeatureValue(CommonUsages.gripButton, out bool grip);
            if (grip && gripping)
            {
                surface.SetPositionAndRotation(origin + rotation * grabOffset, rotation * grabRotation);
                pressed = trigger;
                return;
            }
            gripping = false;
            var ray = new Ray(origin, rotation * Vector3.forward);
            var plane = new Plane(surface.forward, surface.position);
            if (!plane.Raycast(ray, out float distance)) { PointerExit(); pressed = trigger; return; }
            device.TryGetFeatureValue(CommonUsages.primary2DAxis, out Vector2 stick);
            Vector3 point = surface.InverseTransformPoint(ray.GetPoint(distance));
            if (grip && !pressed && Inside(panel, point))
            {
                PointerExit();
                gripping = true;
                Quaternion inverse = Quaternion.Inverse(rotation);
                grabOffset = inverse * (surface.position - origin);
                grabRotation = inverse * surface.rotation;
                return;
            }
            PointAt(point, trigger, stick.y);
        }

        internal void PointerExit()
        {
            hovered?.RemoveFromClassList("aim");
            hovered = drag = null;
            gripping = false;
            if (cursor != null) cursor.style.display = DisplayStyle.None;
        }

        private static Vector2 Local(VisualElement element, Vector3 point) =>
            element.worldTransform.inverse.MultiplyPoint3x4(point);

        private static bool Inside(VisualElement element, Vector3 point) =>
            new Rect(Vector2.zero, element.layout.size).Contains(Local(element, point));

        private static VisualElement Hit(VisualElement element, Vector3 point)
        {
            if (!element.visible || element.resolvedStyle.display == DisplayStyle.None ||
                !element.enabledInHierarchy || !Inside(element, point)) return null;
            if (element.userData is Action || element.userData is Action<float>) return element;
            for (int i = 0; i < element.hierarchy.childCount; i++)
            {
                var hit = Hit(element.hierarchy[i], point);
                if (hit != null) return hit;
            }
            return null;
        }

        private void PointAt(Vector3 point, bool trigger, float scroll)
        {
            bool down = trigger && !pressed;
            pressed = trigger;
            if (!trigger) drag = null;
            Vector2 local = Local(panel, point);
            if (!new Rect(Vector2.zero, panel.layout.size).Contains(local) && drag == null) { PointerExit(); return; }
            if (cursor == null)
            {
                cursor = new VisualElement();
                cursor.AddToClassList("cursor");
                panel.Add(cursor);
                cursor.pickingMode = PickingMode.Ignore;
            }
            cursor.style.display = DisplayStyle.Flex;
            cursor.style.left = local.x - 6;
            cursor.style.top = local.y - 6;
            VisualElement target = drag ?? Hit(panel, point);
            if (hovered != target)
            {
                hovered?.RemoveFromClassList("aim");
                hovered = target;
                hovered?.AddToClassList("aim");
            }
            if (down && target?.userData is Action activate) { activate(); return; }
            if (down && target?.userData is Action<float>) drag = target;
            if (drag?.userData is Action<float> scrub) scrub(Local(drag, point).x / drag.layout.width);
            if (drag == null && Mathf.Abs(scroll) > 0.2f)
                scrollView.scrollOffset -= Vector2.up * (scroll * 500 * Time.unscaledDeltaTime);
        }
    }
}
