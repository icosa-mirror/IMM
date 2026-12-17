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
        private readonly VisualElement panel;
        internal ScrollView ScrollTarget { get; set; }

        private readonly XRNode toolHand, panelHand;
        private static readonly InputFeatureUsage<Vector3> AimPosition = new("PointerPosition");
        private static readonly InputFeatureUsage<Quaternion> AimRotation = new("PointerRotation");
        private readonly Pose mount;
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
            controllers = new ImmWorkspaceControllers();
            // Position the lower edge above the thumb, regardless of panel height.
            Quaternion tilt = Quaternion.Euler(10, 0, 0);
            float halfHeight = surface.GetComponent<UIDocument>().worldSpaceSize.y * surface.localScale.y / 200f;
            mount = new Pose(new Vector3(0, 0.075f, 0.01f) + tilt * (Vector3.up * halfHeight), tilt);
            panel.style.visibility = Visibility.Hidden;
        }

        internal void Dispose() => controllers.Dispose();

        internal System.Action<Pose, float, bool> Paint;
        internal System.Action CancelPaint;
        internal Action<Pose> Erase;
        internal Action<Pose> Pick;
        // A button that just recalled the panel must be released before picking.
        private bool primaryHeld, secondaryHeld = true;
        internal Func<bool> Selecting;
        internal Action<Vector2, bool, bool, bool> FrameStick;
        internal bool Alternate { get; private set; }
        internal float AlternatePressure { get; private set; }
        internal System.Action<Vector2, bool> ToolStick;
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
            toolReady = supportReady = false;
            if (pivotCaptured) CancelPivot?.Invoke();
            pivotCaptured = false;
            ToolStick?.Invoke(default, false);
            primaryHeld = secondaryHeld = true;
            if (drawing) CancelPaint?.Invoke();
            drawing = false;
            PointerExit();
        }

        internal Action ToggleHelp, ToggleSelection;
        private bool hideHeld, helpHeld, selectHeld, hidden;
        internal bool ShowHandReadout { get; private set; }
        internal Pose HandSurface { get; private set; }
        internal bool Pinned { get; private set; }
        internal void SetPinned(bool pinned)
        {
            Pinned = pinned;
            toolReady = supportReady = false;
        }
        internal static Vector3 TipPosition(Pose aim) => aim.position + aim.forward * 0.05f;
        internal bool TouchingPanel => contact.HasValue;
        private bool movingPanel;
        private Pose panelInGrip;
        private XRNode? contact;
        private bool toolReady, supportReady;

        internal bool RoutePanelGrip(bool held, Pose grip, Vector3? toolTip)
        {
            if (movingPanel)
            {
                if (!held) movingPanel = false;
                else
                {
                    var pose = panelInGrip.GetTransformedBy(grip);
                    surface.SetPositionAndRotation(pose.position, pose.rotation);
                }
                return true;
            }
            if (!held || toolTip is not Vector3 tip || hidden || pressed || drawing || drag != null || pivotCaptured ||
                panel.style.display.value == DisplayStyle.None || !panel.visible) return false;
            // A distant ray crossing the panel must not hijack a scene grab.
            float depth = Vector3.Dot(tip - surface.position, surface.forward);
            if (Mathf.Abs(depth) > 0.065f ||
                !Inside(panel, surface.InverseTransformPoint(tip - depth * surface.forward))) return false;
            Quaternion inverse = Quaternion.Inverse(grip.rotation);
            panelInGrip = new Pose(inverse * (surface.position - grip.position), inverse * surface.rotation);
            SetPinned(true);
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
                hidden = false;
                ToggleHelp?.Invoke();
            }
            else if (toggle && !onPage) hidden = !hidden;
            else if (selection && !onPage) ToggleSelection?.Invoke();
        }

        internal void Update(bool navigating, bool onPage)
        {
            BrushPose = null;
            var device = InputDevices.GetDeviceAtXRNode(toolHand);
            var panelDevice = InputDevices.GetDeviceAtXRNode(panelHand);
            bool mounted = Track(panelHand, panelDevice, out Pose hand, out Pose panelAim);
            bool pointing = Track(toolHand, device, out _, out Pose aim);
            panelDevice.TryGetFeatureValue(CommonUsages.triggerButton, out bool alternate);
            Alternate = mounted && alternate;
            AlternatePressure = mounted && panelDevice.TryGetFeatureValue(CommonUsages.trigger, out float pressure)
                ? pressure : Alternate ? 1f : 0f;
            panelDevice.TryGetFeatureValue(CommonUsages.primary2DAxis, out Vector2 axis);
            panelDevice.TryGetFeatureValue(CommonUsages.primary2DAxisClick, out bool click);
            device.TryGetFeatureValue(CommonUsages.triggerButton, out bool toolDown);
            ToolAim = pointing ? aim : null;
            ToolTrigger = toolDown;
            bool idle = mounted && !navigating && !movingPanel && !toolDown && !pressed && !drawing;
            device.TryGetFeatureValue(CommonUsages.primary2DAxisClick, out bool toolClick);
            if (toolClick && !gimbalClick && idle && !onPage) ToggleGimbal?.Invoke();
            gimbalClick = toolClick;
            panelDevice.TryGetFeatureValue(CommonUsages.secondaryButton, out bool hide);
            panelDevice.TryGetFeatureValue(CommonUsages.menuButton, out bool menu);
            device.TryGetFeatureValue(CommonUsages.menuButton, out bool toolMenu);
            panelDevice.TryGetFeatureValue(CommonUsages.primaryButton, out bool select);
            PanelButtons(hide, menu || toolMenu, select, idle, onPage);
            FrameStick?.Invoke(axis, click, Alternate, (idle || (drawing && mounted && !navigating && Selecting?.Invoke() == true)) && !hide && !menu && !toolMenu);
            ShowHandReadout = mounted && (hidden || Pinned);
            if (!mounted && !pointing)
            {
                CancelGesture();
                panel.style.visibility = Visibility.Hidden;
                return;
            }

            bool show = (mounted || Pinned) && !hidden;
            panel.style.visibility = show ? Visibility.Visible : Visibility.Hidden;
            if (mounted)
            {
                HandSurface = mount.GetTransformedBy(new Pose(hand.position, panelAim.rotation));
                if (!Pinned) surface.SetPositionAndRotation(HandSurface.position, HandSurface.rotation);
            }
            if (!show || drawing || pivotCaptured || GrippingControl || toolDown || alternate)
                toolReady = supportReady = false;
            if (!navigating && !movingPanel && Pinned && show && !drawing && !pivotCaptured && !GrippingControl &&
                (contact.HasValue || (!pressed && !toolDown && !alternate)) &&
                (Touch(panelHand, mounted, panelAim, ref supportReady) ||
                 Touch(toolHand, pointing, aim, ref toolReady)))
            {
                Alternate = false;
                AlternatePressure = 0;
                ToolTrigger = false;
                if (!contact.HasValue) pressed = toolDown;
                ToolStick?.Invoke(default, false);
                primaryHeld = secondaryHeld = true;
                return;
            }
            if (contact.HasValue || navigating || movingPanel || !pointing)
            {
                CancelGesture();
                device.TryGetFeatureValue(CommonUsages.triggerButton, out pressed);
            }
            else UpdatePointer(device, aim, show);
        }

        // Require an approach from the front. Pinning or moving the panel
        // across a stationary controller must not press a button.
        private bool Touch(XRNode node, bool tracked, Pose aim, ref bool ready)
        {
            if (contact.HasValue && contact != node) return false;
            if (!tracked) { ready = false; return false; }
            Vector3 tip = TipPosition(aim);
            float gap = Vector3.Dot(surface.position - tip, surface.forward);
            Vector3 point = surface.InverseTransformPoint(tip + gap * surface.forward);
            if (contact == node)
            {
                bool down = gap < 0.018f && gap > -0.08f && (drag != null || Inside(panel, point));
                PointAt(point, down, default);
                if (!down)
                {
                    contact = null;
                    toolReady = supportReady = false;
                    PointerExit();
                }
                return true;
            }
            if (gap > 0.018f) ready = true;
            if (!ready || gap > 0) return false;
            ready = false;
            if (gap < -0.08f || !Inside(panel, point)) return false;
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
        private Vector3 hoverPoint;
        internal bool GrippingControl { get; private set; }
        internal float ControlY { get; private set; }

        internal bool RouteControlGrip(bool held)
        {
            if (GrippingControl)
            {
                if (!held) EndDrag(true);
                return true;
            }
            if (!held || pressed || drawing || drag != null ||
                hovered?.userData is not Slider slider || slider.Grab == null) return false;
            var local = Local(hovered, hoverPoint);
            float fraction = local.x / hovered.layout.width;
            ControlY = local.y;
            GrippingControl = true;
            if (!slider.Grab(fraction)) { GrippingControl = false; return false; }
            drag = hovered;
            return true;
        }
        private bool pressed;

        // Use the same button actions and normalised scrub positions as desktop pointer events.
        // Work in UIDocument space so the ray also follows a moved or scaled panel.
        private void UpdatePointer(InputDevice device, Pose aim, bool mounted)
        {
            if (!device.TryGetFeatureValue(CommonUsages.triggerButton, out bool trigger))
            {
                CancelGesture();
                pressed = true;
                return;
            }

            if (!device.TryGetFeatureValue(CommonUsages.trigger, out float pressure)) pressure = 1;
            RouteTrigger(aim, mounted, trigger, pressure, device);
        }

        private void RouteTrigger(Pose aim, bool mounted, bool trigger, float pressure, InputDevice device)
        {
            Vector3 origin = aim.position;
            Quaternion rotation = aim.rotation;
            var ray = new Ray(origin, rotation * Vector3.forward);
            var plane = new Plane(surface.forward, surface.position);
            bool hit = plane.Raycast(ray, out float distance) && mounted && !hidden;
            Vector3 point = hit ? surface.InverseTransformPoint(ray.GetPoint(distance)) : default;
            bool overPanel = hit && Inside(panel, point);
            device.TryGetFeatureValue(CommonUsages.primary2DAxis, out Vector2 stick);
            device.TryGetFeatureValue(CommonUsages.primaryButton, out bool primary);
            bool available = !GrippingControl && !overPanel && !trigger && !pressed && !drawing;
            device.TryGetFeatureValue(CommonUsages.secondaryButton, out bool secondary);
            RouteButtons(aim, primary, secondary, available);
            ToolStick?.Invoke(stick, available && !primary && !secondary);
            if (GrippingControl)
            {
                if (!hit) { PointerExit(); return; }
                controllers.Point(ray, distance);
                PointAt(point, false, stick);
                return;
            }
            bool start = trigger && !pressed && !overPanel;
            if (pivotCaptured || start)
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
                Paint?.Invoke(aim, trigger ? Mathf.Clamp(pressure, 0.1f, 1f) : 0f, start);
                return;
            }
            if (!hit) { PointerExit(); pressed = trigger; return; }
            if (overPanel) controllers.Point(ray, distance);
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
            internal Func<float, bool> Grab;
            internal Action<float, bool> Sample;
            internal Action<bool> Finish;
        }

        private void EndDrag(bool commit)
        {
            GrippingControl = false;
            var slider = drag?.userData as Slider;
            drag = null;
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
            if (element.userData is Action || element.userData is Slider || element is Pad) return element;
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
            hoverPoint = point;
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
            cursor.style.display = DisplayStyle.Flex;
            cursor.style.left = local.x - 6;
            cursor.style.top = local.y - 6;
            VisualElement target = drag ?? Hit(panel, point);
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
                ControlY = position.y;
                slider.Sample(position.x / drag.layout.width, down);
            }
            if (drag == null && Mathf.Abs(scroll) > 0.2f)
                ScrollTarget.scrollOffset -= Vector2.up * (scroll * 500 * Time.unscaledDeltaTime);
        }
    }
}
