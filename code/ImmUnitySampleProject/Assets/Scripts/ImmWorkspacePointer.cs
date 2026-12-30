using System;
using UnityEngine;
using UnityEngine.UIElements;
using UnityEngine.XR;

namespace ImmPlayer
{
    // A tracked ray targets the same controls as the mouse. Actions in userData
    // accept button presses, slider fractions or two-dimensional pad input.
    internal sealed class ImmWorkspacePointer
    {
        private readonly Transform rig, surface;
        internal sealed class Surface
        {
            internal Transform Pose;
            internal VisualElement Panel, GripHandle;
            internal bool ToolReady, SupportReady;
        }
        private readonly System.Collections.Generic.List<Surface> surfaces = new();
        private readonly Surface main;
        private Surface active, grabbed;
        private VisualElement panel => active.Panel;
        private Func<Surface> liftPage;
        internal void SetPageHandle(VisualElement handle, Func<Surface> detach)
        {
            main.GripHandle = handle;
            liftPage = detach;
        }
        internal Action LayoutChanged;

        internal Surface Register(Transform pose, VisualElement root)
        {
            var item = new Surface { Pose = pose, Panel = root };
            surfaces.Add(item);
            return item;
        }

        internal void Unregister(Surface item)
        {
            if (item == active)
            {
                contact = null;
                Focus(main);
            }
            surfaces.Remove(item);
        }

        private void Focus(Surface item)
        {
            if (item == active) return;
            PointerExit();
            active = item;
            if (cursor != null) panel.Add(cursor);
            if (hint != null) panel.Add(hint);
        }
        internal ScrollView ScrollTarget { get; set; }

        private XRNode toolHand, panelHand;
        private bool waitForNeutral;
        internal bool Haptics { get; set; }

        internal void SetToolHand(XRNode hand)
        {
            CancelGesture();
            handSampleFrame = -1;
            toolHand = hand;
            panelHand = hand == XRNode.RightHand ? XRNode.LeftHand : XRNode.RightHand;
            ToolAim = supportAim = BrushPose = null;
            Alternate = ToolTrigger = false;
            AlternatePressure = 0;
            waitForNeutral = true;
        }
        private static readonly InputFeatureUsage<Vector3> AimPosition = new("PointerPosition");
        private static readonly InputFeatureUsage<Quaternion> AimRotation = new("PointerRotation");
        private Pose mount;
        internal static readonly Vector2 ReadoutSize = new Vector2(220, 72);
        private Pose readoutMount;
        private readonly ImmWorkspaceControllers controllers;

        internal ImmWorkspacePointer(Transform rig, Transform surface, VisualElement panel, ScrollView scrollView,
            XRNode toolHand)
        {
            this.rig = rig;
            this.surface = surface;
            main = active = Register(surface, panel);
            ScrollTarget = scrollView;
            this.toolHand = toolHand;
            panelHand = toolHand == XRNode.RightHand ? XRNode.LeftHand : XRNode.RightHand;
            controllers = new ImmWorkspaceControllers();
            SetMountHeight(surface.GetComponent<UIDocument>().worldSpaceSize.y);
            panel.style.visibility = Visibility.Hidden;
        }

        internal void SetMountHeight(float height)
        {
            float scale = surface.localScale.y;
            readoutMount = HandMount(ReadoutSize.y, scale, 0.055f);
            mount = HandMount(height, scale, 0.055f, ReadoutSize.y + 8);
        }

        private static Pose HandMount(float height, float scale, float bottom = 0.075f, float gap = 0)
        {
            // Place the main palette above the fixed readout. Playback uses the hand alone.
            var tilt = Quaternion.Euler(10, 0, 0);
            float centre = (gap + height / 2) * scale / 100f;
            return new Pose(new Vector3(0, bottom, 0.01f) + tilt * (Vector3.up * centre), tilt);
        }

        internal void Dispose() => controllers.Dispose();

        internal void SuspendForPlayback()
        {
            ClearProximity();
            SetToolHand(toolHand);
            controllers.Track(toolHand, false, Pose.identity);
            controllers.Track(panelHand, false, Pose.identity);
            foreach (var item in surfaces) item.Panel.style.display = DisplayStyle.None;
        }

        // Only the review panel can receive input. Keep editor panels, drawing,
        // panel detachment and workspace navigation out of the playback path.
        internal void UpdatePlayback(Surface item, float height, bool show, bool interactive)
        {
            var device = InputDevices.GetDeviceAtXRNode(toolHand);
            bool mounted = Track(panelHand, InputDevices.GetDeviceAtXRNode(panelHand), out var hand, out var panelAim);
            bool pointing = Track(toolHand, device, out _, out var aim);
            bool visible = show && mounted;
            item.Panel.style.display = visible ? DisplayStyle.Flex : DisplayStyle.None;
            if (visible)
            {
                var pose = HandMount(height, item.Pose.localScale.y).GetTransformedBy(new Pose(hand.position, panelAim.rotation));
                item.Pose.SetPositionAndRotation(pose.position, pose.rotation);
            }

            device.TryGetFeatureValue(CommonUsages.triggerButton, out bool trigger);
            if (!visible || !interactive || !pointing || (waitForNeutral && trigger))
            {
                contact = null;
                item.ToolReady = false;
                pressed = trigger;
                PointerExit();
                return;
            }
            waitForNeutral = false;
            Focus(item);
            if (Touch(item, toolHand, true, aim, ref item.ToolReady)) return;

            var ray = new Ray(aim.position, aim.forward);
            var plane = new Plane(item.Pose.forward, item.Pose.position);
            if (plane.Raycast(ray, out float distance))
            {
                var point = item.Pose.InverseTransformPoint(ray.GetPoint(distance));
                if (Inside(item.Panel, point))
                {
                    controllers.Point(ray, distance);
                    PointAt(point, trigger, default);
                    return;
                }
            }
            pressed = trigger;
            PointerExit();
        }

        internal System.Action<Pose, float, bool> Paint;
        internal System.Action CancelPaint;
        internal Action<Pose> Erase;
        internal Action<Pose> PreviewErase;
        internal Action<Pose> Pick;
        // A button that just recalled the panel must be released before picking.
        private bool primaryHeld, secondaryHeld = true;
        internal Func<bool> CanScrubDuringGesture;
        internal const float StrokeThreshold = 0.15f;
        internal Func<bool> DrawingTool, PressurePainting;
        internal Action<Vector2, bool, bool, bool> FrameStick;
        internal bool Alternate { get; private set; }
        internal float AlternatePressure { get; private set; }
        // Sample at grip start. Digital-only devices report 0 or 1 here.
        internal bool DuplicateGrip => AlternatePressure > 0.5f;
        internal System.Action<Vector2, bool, bool> ToolStick;
        private bool drawing;
        internal Pose? BrushPose { get; private set; }
        internal Pose? ToolAim { get; private set; }
        internal bool ToolTrigger { get; private set; }
        internal Func<Pose, bool, bool> PivotInput;
        internal Action CancelPivot, ToggleGimbal;
        private bool pivotCaptured, gimbalClick;

        internal void CancelGesture()
        {
            contact = null;
            ResetTouches();
            if (pivotCaptured) CancelPivot?.Invoke();
            pivotCaptured = false;
            ToolStick?.Invoke(default, false, false);
            primaryHeld = secondaryHeld = true;
            if (drawing) CancelPaint?.Invoke();
            drawing = false;
            PointerExit();
        }

        internal Action ToggleHelp, ToggleSelection, PanelHidden;
        private bool hideHeld, helpHeld, selectHeld, hidden;
        internal bool ShowHandReadout { get; private set; }
        internal Pose HandSurface { get; private set; }
        internal bool Pinned { get; private set; }
        internal void SetPinned(bool pinned)
        {
            Pinned = pinned;
            ResetTouches();
        }
        internal static Vector3 TipPosition(Pose aim) => aim.position + aim.forward * 0.05f;
        internal bool TouchingPanel => contact.HasValue;
        internal bool SupportHandFree => hidden || Pinned;
        private bool movingPanel;
        private bool supportGrip;
        private Pose? supportAim;
        private Pose panelInGrip;
        private XRNode? contact;
        private void ResetTouches()
        {
            foreach (var item in surfaces) item.ToolReady = item.SupportReady = false;
        }

        internal bool RouteWorkspaceGrip(bool toolHeld, Pose toolPose, bool supportHeld, Pose supportPose)
        {
            if (GrippingControl)
            {
                if (!(supportGrip ? supportHeld : toolHeld)) EndDrag(true);
                return true;
            }
            if (movingPanel)
                return RoutePanelGrip(supportGrip ? supportHeld : toolHeld, supportGrip ? supportPose : toolPose, null);
            if (toolHeld)
            {
                supportGrip = false;
                return RoutePanelGrip(true, toolPose, ToolAim is Pose aim ? TipPosition(aim) : null);
            }
            if (!supportHeld || supportAim is not Pose hand) return false;
            supportGrip = true;
            return RoutePanelGrip(true, supportPose, TipPosition(hand));
        }

        private bool RoutePanelGrip(bool held, Pose grip, Vector3? toolTip)
        {
            if (movingPanel)
            {
                if (!held)
                {
                    movingPanel = false;
                    grabbed = null;
                    LayoutChanged?.Invoke();
                }
                else
                {
                    var pose = panelInGrip.GetTransformedBy(grip);
                    grabbed.Pose.SetPositionAndRotation(pose.position, pose.rotation);
                }
                return true;
            }
            if (!held || toolTip is not Vector3 tip || hidden || pressed || drawing || drag != null || pivotCaptured) return false;
            var target = NearbyPanel(tip, supportGrip, out var projected);
            if (target != null)
            {
                if (TryStartControlGrip(target, projected)) return true;
                return BeginPanelMove(target, grip, OverTitle(target, projected));
            }

            // Range and divider controls can still accept a distant grip.
            if (supportGrip || ToolAim is not Pose aim) return false;
            var ray = new Ray(aim.position, aim.rotation * Vector3.forward);
            target = RayPanel(ray, supportAim.HasValue || Pinned, out projected, out _);
            return target != null && TryStartControlGrip(target, projected, rayHit: true);
        }

        // The hover cue and physical grab use the same controller-tip projection.
        private Surface NearbyPanel(Vector3 tip, bool support, out Vector3 projected)
        {
            float best = 0.065f;
            Surface closest = null;
            projected = default;
            foreach (var item in surfaces)
            {
                if (item == main && support && !Pinned) continue;
                if (item.Panel.style.display.value == DisplayStyle.None || !item.Panel.visible) continue;
                var plane = item.Pose;
                float depth = Vector3.Dot(tip - plane.position, plane.forward);
                if (Mathf.Abs(depth) > best) continue;
                var point = plane.InverseTransformPoint(tip - depth * plane.forward);
                if (!Inside(item.Panel, point)) continue;
                closest = item;
                projected = point;
                best = Mathf.Abs(depth);
            }
            return closest;
        }

        private sealed class Proximity
        {
            internal Surface surface;
            internal Vector3 point;
            private readonly VisualElement dot = new() { pickingMode = PickingMode.Ignore };
            private readonly VisualElement shadow = new() { pickingMode = PickingMode.Ignore };
            private readonly string readyClass;
            private VisualElement title;

            internal Proximity(string readyClass)
            {
                this.readyClass = readyClass;
                dot.AddToClassList("touch-dot");
                shadow.AddToClassList("touch-shadow");
            }

            internal void Show(Surface next, Vector3 position, Vector3 tip, InputDevice hand, bool haptics)
            {
                var handle = next != null && OverTitle(next, position) ? next.GripHandle : null;
                if (title != handle)
                {
                    title?.RemoveFromClassList(readyClass);
                    title = handle;
                    title?.AddToClassList(readyClass);
                    if (title != null && haptics && hand.TryGetHapticCapabilities(out var caps) && caps.supportsImpulse)
                        hand.SendHapticImpulse(0, 0.18f, 0.025f);
                }
                if (surface != next)
                {
                    shadow.RemoveFromHierarchy();
                    dot.RemoveFromHierarchy();
                    surface = next;
                    next?.Panel.Add(shadow);
                    next?.Panel.Add(dot);
                }
                if (next == null) return;
                point = position;
                Vector2 local = Local(next.Panel, position);
                float gap = Mathf.Abs(Vector3.Dot(tip - next.Pose.position, next.Pose.forward));
                dot.style.left = local.x - 6;
                dot.style.top = local.y - 6;
                shadow.style.left = local.x - 7;
                shadow.style.top = local.y - 5 + gap * 160;
            }
        }

        private readonly Proximity toolNear = new("tool-ready"), supportNear = new("support-ready");

        private void ClearProximity()
        {
            toolNear.Show(null, default, default, default, false);
            supportNear.Show(null, default, default, default, false);
        }

        private static bool OverTitle(Surface item, Vector3 point) =>
            item.GripHandle != null && item.GripHandle.resolvedStyle.display != DisplayStyle.None &&
            item.GripHandle.visible && Inside(item.GripHandle, point);

        private bool BeginPanelMove(Surface item, Pose grip, bool title)
        {
            ClearProximity();
            grabbed = item == main && title ? liftPage?.Invoke() ?? main : item;
            Quaternion inverse = Quaternion.Inverse(grip.rotation);
            panelInGrip = new Pose(inverse * (grabbed.Pose.position - grip.position), inverse * grabbed.Pose.rotation);
            if (grabbed == main) SetPinned(true);
            movingPanel = true;
            PointerExit();
            return true;
        }

        private void PanelButtons(bool hide, bool help, bool select, bool available, bool onPage)
        {
            bool requestHelp = help && !helpHeld;
            bool toggle = hide && !hideHeld;
            bool selection = select && !selectHeld;
            selectHeld = select;
            hideHeld = hide;
            helpHeld = help;
            if (!available) return;
            if (requestHelp)
            {
                ToggleHelp?.Invoke();
            }
            else if (toggle && !onPage)
            {
                hidden = !hidden;
                if (hidden) PanelHidden?.Invoke();
            }
            else if (selection && !onPage) ToggleSelection?.Invoke();
        }

        private int handSampleFrame = -1;
        private InputDevice sampledTool, sampledPanel;
        private bool hasToolButton;

        // Grip routing runs before UI dispatch. Both must see the same ALT,
        // trigger and aim when the grip starts, including after a hand swap.
        internal void SampleHands()
        {
            if (handSampleFrame == Time.frameCount) return;
            handSampleFrame = Time.frameCount;
            sampledTool = InputDevices.GetDeviceAtXRNode(toolHand);
            sampledPanel = InputDevices.GetDeviceAtXRNode(panelHand);
            bool mounted = Track(panelHand, sampledPanel, out Pose panelGrip, out Pose panelAim);
            if (mounted)
            {
                var anchor = new Pose(panelGrip.position, panelAim.rotation);
                HandSurface = readoutMount.GetTransformedBy(anchor);
                if (!Pinned)
                {
                    var panelPose = mount.GetTransformedBy(anchor);
                    surface.SetPositionAndRotation(panelPose.position, panelPose.rotation);
                }
            }
            supportAim = mounted ? panelAim : null;
            ToolAim = Track(toolHand, sampledTool, out _, out Pose aim) ? aim : null;
            Alternate = mounted && sampledPanel.TryGetFeatureValue(CommonUsages.triggerButton, out bool alt) && alt;
            AlternatePressure = mounted && sampledPanel.TryGetFeatureValue(CommonUsages.trigger, out float pressure)
                ? pressure : Alternate ? 1f : 0f;
            hasToolButton = sampledTool.TryGetFeatureValue(CommonUsages.triggerButton, out bool toolDown);
            ToolTrigger = toolDown;
        }

        internal void Update(bool navigating, bool onPage, bool supportBrush)
        {
            BrushPose = null;
            SampleHands();
            var device = sampledTool;
            var panelDevice = sampledPanel;
            bool mounted = supportAim.HasValue;
            Pose panelAim = supportAim.GetValueOrDefault();
            bool pointing = ToolAim.HasValue;
            Pose aim = ToolAim.GetValueOrDefault();
            panelDevice.TryGetFeatureValue(CommonUsages.primary2DAxis, out Vector2 axis);
            panelDevice.TryGetFeatureValue(CommonUsages.primary2DAxisClick, out bool click);
            bool toolDown = ToolTrigger;
            // Sample even during UI drags and navigation. Leaving a panel with
            // the trigger held must not start a stroke in empty space.
            bool analog = device.TryGetFeatureValue(CommonUsages.trigger, out float toolPressure);
            bool strokeDown = analog && toolPressure > StrokeThreshold;
            bool strokeStart = strokeDown && !strokeHeld;
            strokeHeld = strokeDown;
            if (waitForNeutral)
            {
                if (toolDown || strokeDown || Alternate) return;
                waitForNeutral = false;
                pressed = false;
                hideHeld = selectHeld = helpHeld = gimbalClick = true;
            }
            bool idle = mounted && !navigating && !movingPanel && !GrippingControl && !contact.HasValue &&
                !pivotCaptured && !toolDown && !pressed && !drawing;
            device.TryGetFeatureValue(CommonUsages.primary2DAxisClick, out bool toolClick);
            if (toolClick && !gimbalClick && idle && !onPage) ToggleGimbal?.Invoke();
            gimbalClick = toolClick;
            panelDevice.TryGetFeatureValue(CommonUsages.secondaryButton, out bool hide);
            panelDevice.TryGetFeatureValue(CommonUsages.menuButton, out bool menu);
            device.TryGetFeatureValue(CommonUsages.menuButton, out bool toolMenu);
            panelDevice.TryGetFeatureValue(CommonUsages.primaryButton, out bool select);
            PanelButtons(hide, menu || toolMenu, select, idle, onPage);
            bool scrub = drawing && mounted && !navigating && CanScrubDuringGesture?.Invoke() == true;
            FrameStick?.Invoke(axis, click, Alternate, (idle || scrub) && !hide && !menu && !toolMenu);
            ShowHandReadout = mounted;
            if (!mounted && !pointing)
            {
                ClearProximity();
                CancelGesture();
                foreach (var item in surfaces) item.Panel.style.visibility = Visibility.Hidden;
                return;
            }

            bool show = (mounted || Pinned) && !hidden;
            main.Panel.style.visibility = show ? Visibility.Visible : Visibility.Hidden;
            for (int i = 1; i < surfaces.Count; ++i)
                surfaces[i].Panel.style.visibility = hidden ? Visibility.Hidden : Visibility.Visible;
            if (hidden || navigating || movingPanel || drawing || pivotCaptured || GrippingControl)
                ClearProximity();
            else
            {
                var tip = TipPosition(aim);
                var other = TipPosition(panelAim);
                Vector3 local = default, supportLocal = default;
                var near = pointing ? NearbyPanel(tip, false, out local) : null;
                var support = mounted ? NearbyPanel(other, true, out supportLocal) : null;
                toolNear.Show(near, local, tip, device, Haptics);
                supportNear.Show(support, supportLocal, other, panelDevice, Haptics);
            }
            if (hidden || drawing || pivotCaptured || GrippingControl || toolDown)
                ResetTouches();
            if (!navigating && !movingPanel && !hidden && !drawing && !pivotCaptured && !GrippingControl &&
                (contact.HasValue || (!pressed && !toolDown)) &&
                TouchPanels(mounted, panelAim, pointing, aim))
            {
                ToolTrigger = false;
                if (!contact.HasValue) pressed = toolDown;
                ToolStick?.Invoke(default, false, false);
                primaryHeld = secondaryHeld = true;
                return;
            }
            // Continue a direct row grab with the same tip projection that started it.
            if (GrippingControl && !navigating && !hidden &&
                (supportGrip ? mounted : pointing && drag?.userData is Slider { NearGripOnly: true }))
            {
                var plane = active.Pose;
                var tip = TipPosition(supportGrip ? panelAim : aim);
                float gap = Vector3.Dot(plane.position - tip, plane.forward);
                PointAt(plane.InverseTransformPoint(tip + gap * plane.forward), false, default);
                controllers.HideRay();
                pressed = toolDown;
                return;
            }
            // The support hand can move the scene under a working brush.
            // Frame shortcuts and panel interactions still belong to the grab.
            if (contact.HasValue || (navigating && !supportBrush) || movingPanel || !pointing || !hasToolButton)
            {
                CancelGesture();
                pressed = !hasToolButton || toolDown;
            }
            else UpdatePointer(device, aim, show, toolDown, analog, toolPressure, strokeStart, supportBrush);
        }

        private bool TouchPanels(bool mounted, Pose panelAim, bool pointing, Pose aim)
        {
            for (int i = surfaces.Count - 1; i >= 0; i--)
            {
                var item = surfaces[i];
                if ((item == main && !Pinned) || (contact.HasValue && active != item)) continue;
                if (Touch(item, panelHand, mounted && (!Alternate || contact == panelHand), panelAim, ref item.SupportReady) ||
                    Touch(item, toolHand, pointing, aim, ref item.ToolReady)) return true;
            }
            return false;
        }

        // Require an approach from the front. Pinning or moving the panel
        // across a stationary controller must not press a button.
        private bool Touch(Surface item, XRNode node, bool tracked, Pose aim, ref bool ready)
        {
            if (contact.HasValue && contact != node) return false;
            if (!tracked) { ready = false; return false; }
            Vector3 tip = TipPosition(aim);
            var plane = item.Pose;
            float gap = Vector3.Dot(plane.position - tip, plane.forward);
            Vector3 point = plane.InverseTransformPoint(tip + gap * plane.forward);
            if (contact == node)
            {
                bool down = gap < 0.018f && gap > -0.08f && (drag != null || Inside(panel, point));
                PointAt(point, down, default);
                if (!down)
                {
                    contact = null;
                    ResetTouches();
                    PointerExit();
                }
                return true;
            }
            if (gap > 0.018f) ready = true;
            if (!ready || gap > 0) return false;
            ready = false;
            if (gap < -0.08f || Hit(item.Panel, point) == null) return false;
            Focus(item);
            contact = node;
            controllers.HideRay();
            PointAt(point, true, default);
            return true;
        }

        private bool Track(XRNode node, InputDevice device, out Pose grip, out Pose aim)
        {
            grip = aim = Pose.identity;
            if (!device.TryGetFeatureValue(CommonUsages.isTracked, out bool tracked) || !tracked ||
                !device.TryGetFeatureValue(CommonUsages.devicePosition, out Vector3 position) ||
                !device.TryGetFeatureValue(CommonUsages.deviceRotation, out Quaternion rotation))
            {
                controllers.Track(node, false, grip);
                return false;
            }
            if (!device.TryGetFeatureValue(AimPosition, out Vector3 origin)) origin = position;
            if (!device.TryGetFeatureValue(AimRotation, out Quaternion direction)) direction = rotation;
            grip = new Pose(position, rotation);
            aim = new Pose(origin, direction);
            if (rig != null)
            {
                grip = grip.GetTransformedBy(rig);
                aim = aim.GetTransformedBy(rig);
            }
            controllers.Track(node, true, grip);
            return true;
        }

        private VisualElement cursor, hovered, drag;
        private VisualElement hint;
        private Label hintText;
        private float hintAt;
        internal bool GrippingControl { get; private set; }
        internal float ControlY { get; private set; }

        private bool TryStartControlGrip(Surface item, Vector3 point, bool rayHit = false)
        {
            var control = Hit(item.Panel, point);
            if (control?.userData is not Slider slider || slider.Grab == null || (rayHit && slider.NearGripOnly)) return false;
            Focus(item);
            var local = Local(control, point);
            float fraction = local.x / control.layout.width;
            ControlY = local.y;
            GrippingControl = true;
            if (!slider.Grab(fraction)) { GrippingControl = false; return false; }
            drag = control;
            return true;
        }
        private bool pressed, strokeHeld;

        private Surface RayPanel(Ray ray, bool mounted, out Vector3 point, out float distance)
        {
            distance = float.PositiveInfinity;
            point = default;
            Surface target = null;
            foreach (var item in surfaces)
            {
                if (hidden || (item == main && !mounted) || (drag != null && active != item)) continue;
                var plane = new Plane(item.Pose.forward, item.Pose.position);
                if (!plane.Raycast(ray, out float t) || t > distance) continue;
                var candidate = item.Pose.InverseTransformPoint(ray.GetPoint(t));
                if (drag == null && !Inside(item.Panel, candidate)) continue;
                point = candidate;
                distance = t;
                target = item;
            }
            return target;
        }

        // Use the same button actions and normalised scrub positions as desktop pointer events.
        // Work in UIDocument space so the ray also follows a moved or scaled panel.
        private void UpdatePointer(InputDevice device, Pose aim, bool mounted, bool trigger,
            bool analog, float pressure, bool strokeStart, bool supportBrush)
        {
            bool pressureBrush = analog && PressurePainting?.Invoke() == true;
            float strength = analog ? Mathf.Clamp(pressure, pressureBrush ? 0.01f : 0.1f, 1f) : 1f;
            Vector3 origin = aim.position;
            Quaternion rotation = aim.rotation;
            var ray = new Ray(origin, rotation * Vector3.forward);
            Surface target = RayPanel(ray, mounted, out Vector3 point, out float distance);
            if (toolNear.surface != null && drag == null)
            {
                target = toolNear.surface;
                point = toolNear.point;
            }
            bool hit = target != null;
            if (hit) Focus(target);
            bool overPanel = hit && Inside(panel, point);
            if (analog && DrawingTool?.Invoke() == true)
            {
                if (drawing || pivotCaptured)
                    trigger = pressure > (pressureBrush && drawing ? 0.01f : 0.1f);
                else if (!overPanel && !pressed)
                    trigger = strokeStart;
            }
            device.TryGetFeatureValue(CommonUsages.primary2DAxis, out Vector2 stick);
            device.TryGetFeatureValue(CommonUsages.primaryButton, out bool primary);
            bool available = !GrippingControl && !overPanel && !trigger && !pressed && !drawing;
            device.TryGetFeatureValue(CommonUsages.secondaryButton, out bool secondary);
            RouteButtons(aim, primary, secondary, available && !supportBrush);
            if (!supportBrush && available && !primary && !secondary && PreviewErase != null &&
                device.TryGetFeatureValue(CommonUsages.primaryTouch, out bool touching) && touching)
                PreviewErase(aim);
            bool inStroke = !GrippingControl && trigger && (drawing || (!pressed && !overPanel));
            ToolStick?.Invoke(stick, available && !primary && !secondary, inStroke);
            if (GrippingControl)
            {
                if (!hit) { PointerExit(); return; }
                controllers.Point(ray, distance);
                PointAt(point, false, stick);
                return;
            }
            bool start = trigger && !pressed && !overPanel;
            if (pivotCaptured || (start && !supportBrush))
            {
                bool captured = PivotInput?.Invoke(aim, trigger) == true;
                if (pivotCaptured || captured)
                {
                    pivotCaptured = trigger && captured;
                    pressed = trigger;
                    PointerExit();
                    return;
                }
            }
            if (drawing || (!overPanel && (!trigger || start))) BrushPose = aim;
            if (drawing || start)
            {
                PointerExit();
                pressed = drawing = trigger;
                Paint?.Invoke(aim, trigger ? strength : 0f, start);
                return;
            }
            if (!hit || supportBrush) { PointerExit(); pressed = trigger; return; }
            if (overPanel && toolNear.surface == null) controllers.Point(ray, distance);
            else controllers.HideRay();
            PointAt(point, trigger, stick);
        }

        private void RouteButtons(Pose aim, bool primary, bool secondary, bool available)
        {
            bool erase = primary && !primaryHeld && !secondary;
            bool pick = secondary && !secondaryHeld && !primary;
            primaryHeld = primary;
            secondaryHeld = secondary;
            if (!available) return;
            if (erase) Erase?.Invoke(aim);
            if (pick) Pick?.Invoke(aim);
        }

        internal sealed class Slider
        {
            internal float LocalY;
            internal Func<float, bool> Grab;
            internal bool NearGripOnly;
            internal Action<float, bool> Sample;
            internal Action<bool> Finish;
        }

        private VisualElement scrollTrack;
        private float scrollStart, scrollValue, scrollTravel;

        private void ScrollAt(Scroller bar, Vector3 point, bool down)
        {
            bool vertical = bar.direction == SliderDirection.Vertical;
            float Axis(Vector2 v) => vertical ? v.y : v.x;
            if (down)
            {
                if (Inside(bar.lowButton, point)) { bar.ScrollPageUp(); return; }
                if (Inside(bar.highButton, point)) { bar.ScrollPageDown(); return; }
                var track = bar.slider.Q(className: BaseSlider<float>.dragContainerUssClassName);
                var thumb = bar.slider.Q(className: BaseSlider<float>.draggerUssClassName);
                if (track == null || thumb == null || !Inside(track, point)) return;
                float length = Axis(thumb.layout.size);
                float travel = Axis(track.contentRect.size) - length;
                if (!(travel > 0) || bar.highValue <= bar.lowValue) return;
                float offset = Axis(Local(thumb, point));
                if (offset < 0 || offset > length)
                {
                    var view = bar.GetFirstAncestorOfType<ScrollView>();
                    float page = view == null ? bar.slider.pageSize : Axis(view.contentViewport.layout.size);
                    bar.value += offset < 0 ? -page : page;
                    return;
                }
                // Capture at the exact point grabbed so the thumb never snaps to its centre.
                scrollTrack = track;
                scrollStart = Axis(Local(track, point));
                scrollValue = bar.value;
                scrollTravel = travel;
                drag = bar;
            }
            if (drag != bar) return;
            float delta = Axis(Local(scrollTrack, point)) - scrollStart;
            bar.value = scrollValue + delta / scrollTravel * (bar.highValue - bar.lowValue);
        }

        private void EndDrag(bool commit)
        {
            GrippingControl = false;
            var slider = drag?.userData as Slider;
            drag = null;
            scrollTrack = null;
            slider?.Finish?.Invoke(commit);
        }

        internal void PointerExit()
        {
            EndDrag(false);
            controllers.HideRay();
            hovered?.RemoveFromClassList("aim");
            hovered = null;
            HideHint();
            if (cursor != null) cursor.style.display = DisplayStyle.None;
        }

        private void HideHint()
        {
            if (hint != null) hint.style.display = DisplayStyle.None;
            hintAt = Time.unscaledTime + 0.6f;
        }

        private void UpdateHint()
        {
            if (pressed || drag != null || hovered == null || string.IsNullOrEmpty(hovered.tooltip))
            {
                HideHint();
                return;
            }
            if (Time.unscaledTime < hintAt) return;
            if (hint == null)
            {
                hint = new VisualElement { pickingMode = PickingMode.Ignore };
                hint.style.position = Position.Absolute;
                hint.style.alignItems = Align.Center;
                hintText = new Label { pickingMode = PickingMode.Ignore };
                hintText.AddToClassList("vr-hint");
                hint.Add(hintText);
                panel.Add(hint);
            }

            // Anchor to the control, not the moving ray. Reposition on scroll.
            var centre = Local(panel, hovered.worldTransform.MultiplyPoint3x4(hovered.layout.size * 0.5f));
            float width = Mathf.Min(420, panel.layout.width - 24);
            hintText.text = hovered.tooltip;
            hint.style.width = width;
            hint.style.left = Mathf.Clamp(centre.x - width / 2, 12, panel.layout.width - width - 12);
            bool above = centre.y >= panel.layout.height / 2;
            float gap = hovered.layout.height / 2 + 6;
            hint.style.top = above ? new StyleLength(StyleKeyword.Auto) : centre.y + gap;
            hint.style.bottom = above ? panel.layout.height - centre.y + gap : new StyleLength(StyleKeyword.Auto);
            hint.style.display = DisplayStyle.Flex;
        }

        private static Vector2 Local(VisualElement element, Vector3 point) =>
            element.worldTransform.inverse.MultiplyPoint3x4(point);

        private static bool Inside(VisualElement element, Vector3 point) =>
            new Rect(Vector2.zero, element.layout.size).Contains(Local(element, point));

        private static VisualElement Hit(VisualElement element, Vector3 point)
        {
            if (!element.visible || element.resolvedStyle.display == DisplayStyle.None ||
                !element.enabledInHierarchy || !Inside(element, point)) return null;
            if (element is Scroller || element.userData is Action || element.userData is Slider || element is Pad) return element;
            for (int i = 0; i < element.hierarchy.childCount; i++)
            {
                var hit = Hit(element.hierarchy[i], point);
                if (hit != null) return hit;
            }
            return null;
        }

        internal sealed class Stepper : Button
        {
            private readonly Action<int> step;
            private bool waitForCentre;
            private int direction;
            private float repeatAt;

            internal Stepper(Action<int> step) : base(() => step(1))
            {
                this.step = step;
                userData = (Action)(() => step(1));
                AddToClassList("control");
                RegisterCallback<WheelEvent>(e =>
                {
                    if (e.delta.y == 0) return;
                    step(e.delta.y < 0 ? 1 : -1);
                    e.StopPropagation();
                });
            }

            internal void Enter(float y)
            {
                // A list scroll passing across this control must not retime the scene.
                waitForCentre = Mathf.Abs(y) >= 0.25f;
                direction = 0;
            }

            internal void Stick(float y)
            {
                if (Mathf.Abs(y) < 0.25f) { Enter(y); return; }
                if (waitForCentre || Mathf.Abs(y) < 0.55f) return;
                int sign = y > 0 ? 1 : -1;
                bool held = direction == sign;
                if (held && Time.unscaledTime < repeatAt) return;
                direction = sign;
                repeatAt = Time.unscaledTime + (held ? 0.1f : 0.3f);
                step(sign);
            }
        }

        internal sealed class Pad : VisualElement
        {
            private readonly Action<Vector2> change;
            internal readonly Action<Vector2> Nudge;

            internal Pad(Action<Vector2> change, Action<Vector2> nudge)
            {
                this.change = change;
                Nudge = nudge;
                RegisterCallback<PointerDownEvent>(e =>
                {
                    if (e.button != 0) return;
                    this.CapturePointer(e.pointerId);
                    Sample(e.localPosition);
                });
                RegisterCallback<PointerMoveEvent>(e =>
                {
                    if (this.HasPointerCapture(e.pointerId)) Sample(e.localPosition);
                });
                RegisterCallback<PointerUpEvent>(e => this.ReleasePointer(e.pointerId));
            }

            internal void Sample(Vector2 position) => change(new Vector2(
                Mathf.Clamp01(position.x / layout.width), Mathf.Clamp01(1 - position.y / layout.height)));
        }

        private void PointAt(Vector3 point, bool trigger, Vector2 stick)
        {
            bool down = trigger && !pressed;
            pressed = trigger;
            if (!trigger && drag != null && !GrippingControl) EndDrag(true);
            Vector2 local = Local(panel, point);
            if (!new Rect(Vector2.zero, panel.layout.size).Contains(local) && drag == null) { PointerExit(); return; }
            if (cursor == null)
            {
                cursor = new VisualElement();
                cursor.AddToClassList("cursor");
                panel.Add(cursor);
                cursor.pickingMode = PickingMode.Ignore;
            }
            cursor.style.display = toolNear.surface == active || (contact == panelHand && supportNear.surface == active)
                ? DisplayStyle.None : DisplayStyle.Flex;
            cursor.style.left = local.x - 6;
            cursor.style.top = local.y - 6;
            VisualElement target = drag ?? Hit(panel, point);
            if (Haptics && down && target != null)
            {
                var device = InputDevices.GetDeviceAtXRNode(contact ?? toolHand);
                if (device.TryGetHapticCapabilities(out var capabilities) && capabilities.supportsImpulse)
                    device.SendHapticImpulse(0, 0.25f, 0.02f);
            }
            if (hovered != target)
            {
                hovered?.RemoveFromClassList("aim");
                hovered = target;
                if (target is Stepper field) field.Enter(stick.y);
                hovered?.AddToClassList("aim");
                HideHint();
            }
            UpdateHint();
            if (down && target?.userData is Action activate) { activate(); return; }
            if (target is Stepper stepper)
            {
                if (trigger || GrippingControl) stepper.Enter(stick.y);
                else stepper.Stick(stick.y);
                return;
            }
            if (target is Scroller bar && (down || drag == bar))
            {
                ScrollAt(bar, point, down);
                return;
            }
            if (down && (target?.userData is Slider || target is Pad)) drag = target;
            if (target is Pad pad)
            {
                if (drag == pad) pad.Sample(Local(pad, point));
                else if (!trigger && stick.magnitude > 0.2f)
                    pad.Nudge(stick * (0.35f * Time.unscaledDeltaTime));
                return;
            }
            float scroll = stick.y;
            if (drag?.userData is Slider slider)
            {
                var position = Local(drag, point);
                ControlY = slider.LocalY = position.y;
                slider.Sample(position.x / drag.layout.width, down);
            }
            if (drag == null && Mathf.Abs(scroll) > 0.2f && ScrollTarget != null && panel.Contains(ScrollTarget))
                ScrollTarget.scrollOffset -= Vector2.up * (scroll * 500 * Time.unscaledDeltaTime);
        }
    }
}
