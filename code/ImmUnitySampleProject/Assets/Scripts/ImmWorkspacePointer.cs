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
        internal ScrollView ScrollTarget { get; set; }

        private readonly XRNode toolHand, panelHand;
        private static readonly InputFeatureUsage<Vector3> AimPosition = new("PointerPosition");
        private static readonly InputFeatureUsage<Quaternion> AimRotation = new("PointerRotation");
        private Pose mount;
        private readonly ImmWorkspaceControllers controllers;

        internal ImmWorkspacePointer(Transform rig, Transform surface, VisualElement panel, ScrollView scrollView,
            XRNode toolHand)
        {
            this.rig = rig;
            this.surface = surface;
            this.panel = panel;
            ScrollTarget = scrollView;
            this.toolHand = toolHand;
            panelHand = toolHand == XRNode.RightHand ? XRNode.LeftHand : XRNode.RightHand;
            controllers = new ImmWorkspaceControllers(toolHand);
            mount = new Pose(new Vector3(0, 0.025f, 0.055f), Quaternion.Euler(10, 0, 0));
            panel.style.visibility = Visibility.Hidden;
        }

        internal void Dispose() => controllers.Dispose();

        internal void Update()
        {
            var device = InputDevices.GetDeviceAtXRNode(toolHand);
            bool mounted = Track(panelHand, InputDevices.GetDeviceAtXRNode(panelHand), out Pose hand, out _);
            bool pointing = Track(toolHand, device, out _, out Pose aim);
            if (!mounted)
            {
                PointerExit();
                panel.style.visibility = Visibility.Hidden;
                return;
            }

            panel.style.visibility = Visibility.Visible;
            Pose pose = mount.GetTransformedBy(hand);
            surface.SetPositionAndRotation(pose.position, pose.rotation);
            if (pointing) UpdatePointer(hand, device, aim);
            else { PointerExit(); pressed = false; }
        }

        private bool Track(XRNode node, InputDevice device, out Pose grip, out Pose aim)
        {
            grip = aim = Pose.identity;
            if (!device.TryGetFeatureValue(CommonUsages.isTracked, out bool tracked) || !tracked ||
                !device.TryGetFeatureValue(CommonUsages.devicePosition, out Vector3 position) ||
                !device.TryGetFeatureValue(AimRotation, out Quaternion rotation))
            {
                controllers.Track(node, false, grip);
                return false;
            }
            if (!device.TryGetFeatureValue(AimPosition, out Vector3 origin)) origin = position;
            grip = new Pose(position, rotation);
            aim = new Pose(origin, rotation);
            if (rig != null)
            {
                grip = grip.GetTransformedBy(rig);
                aim = aim.GetTransformedBy(rig);
            }
            controllers.Track(node, true, grip);
            return true;
        }

        private VisualElement cursor, hovered, drag;
        private bool pressed, gripping;
        private Vector3 grabOffset;
        private Quaternion grabRotation;

        // Use the same button actions and normalised scrub positions as desktop pointer events.
        // Work in UIDocument space so the ray also follows a moved or scaled panel.
        private void UpdatePointer(Pose hand, InputDevice device, Pose aim)
        {
            if (!device.TryGetFeatureValue(CommonUsages.triggerButton, out bool trigger))
            {
                PointerExit();
                pressed = false;
                return;
            }

            Vector3 origin = aim.position;
            Quaternion rotation = aim.rotation;
            device.TryGetFeatureValue(CommonUsages.gripButton, out bool grip);
            if (grip && gripping)
            {
                // Grip adjusts the mount relative to the supporting hand, even when both hands move.
                surface.SetPositionAndRotation(origin + rotation * grabOffset, rotation * grabRotation);
                Quaternion toHand = Quaternion.Inverse(hand.rotation);
                mount = new Pose(toHand * (surface.position - hand.position), toHand * surface.rotation);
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
            if (Inside(panel, point)) controllers.Point(ray, distance);
            else controllers.HideRay();
            PointAt(point, trigger, stick.y);
        }

        internal void PointerExit()
        {
            controllers.HideRay();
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
                ScrollTarget.scrollOffset -= Vector2.up * (scroll * 500 * Time.unscaledDeltaTime);
        }
    }
}
