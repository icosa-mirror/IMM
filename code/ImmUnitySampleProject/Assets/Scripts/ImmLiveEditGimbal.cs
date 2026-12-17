using System;
using UnityEngine;
using UnityEngine.UIElements;
using N = ImmPlayer.ImmLiveEditNative;
using Handle = ImmPlayer.ImmTransformGimbal.Handle;

namespace ImmPlayer
{
    public sealed partial class ImmLiveEditPanel
    {
        private const int PivotProperty = -11;

        private N.Pivot ReadPivot(int layer)
        {
            var value = N.Pivot.Empty;
            N.Check(N.ImmAuthoring_LayerGetPivot(Doc, layer, ref value));
            return value;
        }

        private sealed partial class TimelinePanel
        {
            private readonly ImmTransformGimbal gimbal = new();
            private bool showGimbal = true, movingPivot;
            private int snapDegrees = 15;
            private Pose selectionPivot, pivotPreview;
            private Matrix4x4 gimbalMotion, pivotInverse;
            private int pivotLayer;
            private bool pivotForSelection;

            private static Pose TipPose(Pose aim) => new Pose(TipPosition(aim), aim.rotation);

            private void CentreSelectionPivot()
            {
                var bounds = new Bounds();
                bool first = true;
                foreach (var hits in selectedDrawings.Values)
                {
                    var placement = ToSelection(hits.Layer);
                    foreach (var stroke in hits.Values)
                    foreach (var point in stroke.Points)
                    {
                        var position = placement.MultiplyPoint3x4(point.Position);
                        if (first) bounds = new Bounds(position, Vector3.zero);
                        else bounds.Encapsulate(position);
                        first = false;
                    }
                }
                selectionPivot = new Pose(bounds.center, Quaternion.identity);
            }

            // Layer placement includes a handedness change. Reconstruct a proper
            // rotation from two basis vectors instead of extracting a reflected quaternion.
            private static Pose PlacePivot(Matrix4x4 placement, Pose local)
            {
                var x = placement.MultiplyVector(local.right);
                var y = placement.MultiplyVector(local.up);
                return new Pose(placement.MultiplyPoint3x4(local.position),
                    Quaternion.LookRotation(Vector3.Cross(x, y), y));
            }

            private bool GetGimbalFrame(out Pose frame, out Matrix4x4 inverse)
            {
                frame = default;
                inverse = default;
                if (!showGimbal || !IsSpatial || page != null || pickerOpen || !owner.visible ||
                    !Ready || Playing || !owner.timelineClockValid ||
                    (!(acrossLayers && selection.Count > 0) && (SelectionLocked || owner.workspaceHidden.Contains(owner.selected))) || ink.Count != 0 || pointTargets.Count != 0)
                    return false;
                if (selection.Count != 0)
                {
                    if (sweeping || !SelectionCurrent() || !SelectionInverse(out inverse)) return false;
                    frame = PlacePivot(inverse.inverse, selectionPivot);
                    return true;
                }
                if (!Posing || temporaryTarget ||
                    owner.document.GetLayerDiagnostics(transformLayer)?.IsWorldVisible != true ||
                    !TryWorldToInk(transformLayer, out inverse)) return false;
                var p = owner.pivot;
                var local = owner.pivotSupported ?
                    new Pose(new Vector3(p.tx, p.ty, p.tz), new Quaternion(p.qx, p.qy, p.qz, p.qw)) : Pose.identity;
                frame = PlacePivot(inverse.inverse, local);
                return true;
            }

            private void DrawGimbal()
            {
                if (pointer == null || !showGimbal || page != null || pickerOpen) return;
                Pose frame;
                if (gimbal.Active != Handle.None)
                    frame = PlacePivot(gimbalMotion, gimbal.Origin);
                else if (!GetGimbalFrame(out frame, out _)) return;
                var hover = pointer.ToolAim is Pose aim ?
                    ImmTransformGimbal.Pick(frame, TipPosition(aim)) : Handle.None;
                if (hover != Handle.None) ShowTip(null);
                gimbal.Draw(owner.view, frame, hover);
            }

            private void ToggleGimbal()
            {
                if (gimbal.Active != Handle.None) return;
                showGimbal = !showGimbal;
                Notice(showGimbal ? "Gimbal on" : "Gimbal off");
            }

            private void BuildGimbalSettings(VisualElement parent)
            {
                var bar = Element(parent, "bar");
                Button toggle = null;
                toggle = Control(bar, "Show gimbal", () =>
                {
                    ToggleGimbal();
                    toggle.EnableInClassList("primary", showGimbal);
                });
                toggle.EnableInClassList("primary", showGimbal);
                Button animate = null;
                animate = Control(bar, "Animate duplicates", () =>
                {
                    animateDuplicates = !animateDuplicates;
                    animate.EnableInClassList("primary", animateDuplicates);
                });
                animate.tooltip = "ALT grip and Transform again create a new drawing for each copy";
                animate.EnableInClassList("primary", animateDuplicates);
                bar.Add(new Label("    Rotation snap    "));
                var choices = new[] { 1, 5, 15, 30, 45, 90 };
                var buttons = new Button[choices.Length];
                for (int i = 0; i < choices.Length; i++)
                {
                    int step = choices[i];
                    buttons[i] = Control(bar, $"{step}°", () =>
                    {
                        snapDegrees = step;
                        for (int j = 0; j < choices.Length; j++)
                            buttons[j].EnableInClassList("primary", choices[j] == step);
                    });
                    buttons[i].EnableInClassList("primary", step == snapDegrees);
                }
            }

            private void CancelPivot()
            {
                if (!movingPivot) return;
                movingPivot = false;
                gimbal.End();
            }

            private bool PivotInput(Pose aim, bool held)
            {
                var tip = TipPose(aim);
                if (!movingPivot)
                {
                    if (!held || gimbal.Active != Handle.None || !GetGimbalFrame(out var frame, out pivotInverse))
                        return false;
                    var handle = ImmTransformGimbal.Pick(frame, tip.position);
                    if (handle == Handle.None || ImmTransformGimbal.Rotates(handle)) return false;
                    pivotForSelection = selection.Count > 0;
                    if (!pivotForSelection && !owner.pivotSupported) return false;
                    pivotLayer = owner.selected;
                    gimbal.Begin(handle, frame, tip);
                    gimbalMotion = Matrix4x4.identity;
                    movingPivot = true;
                }
                if (pivotLayer != owner.selected || pivotForSelection != (selection.Count > 0) ||
                    !GetGimbalFrame(out _, out _))
                {
                    CancelPivot();
                    return true;
                }
                if (held)
                {
                    gimbalMotion = gimbal.Motion(tip, 0);
                    pivotPreview = PlacePivot(pivotInverse * gimbalMotion, gimbal.Origin);
                    return true;
                }
                CancelPivot();
                if (gimbalMotion == Matrix4x4.identity) return true;
                if (pivotForSelection) selectionPivot = pivotPreview;
                else
                {
                    int layer = pivotLayer;
                    owner.Submit("Move pivot", () =>
                    {
                        owner.RecordTimelineBefore(layer, PivotProperty);
                        var value = owner.historyRecording.Before.Pivot;
                        var pos = pivotPreview.position;
                        var q = pivotPreview.rotation;
                        value.tx = pos.x; value.ty = pos.y; value.tz = pos.z;
                        value.qx = q.x; value.qy = q.y; value.qz = q.z; value.qw = q.w;
                        return N.ImmAuthoring_LayerSetPivot(owner.Doc, layer, ref value);
                    });
                }
                return true;
            }

            internal bool RouteGrip(bool left, Pose a, bool right, Pose b, float stick)
            {
                if (movingPivot) return true;
                if (layerGrip == null && selectionGrip == null && pointer != null &&
                    pointer.RouteKeyGrip(owner.leftHanded ? left : right)) return true;
                bool tool = owner.leftHanded ? left : right;
                if (tool && pointer?.ToolAim is Pose aim)
                {
                    var tip = TipPose(aim);
                    if (layerGrip == null && selectionGrip == null && gimbal.Active == Handle.None &&
                        GetGimbalFrame(out var frame, out _))
                    {
                        var handle = ImmTransformGimbal.Pick(frame, tip.position);
                        if (handle != Handle.None) gimbal.Begin(handle, frame, tip);
                    }
                    if (gimbal.Active != Handle.None)
                        gimbalMotion = gimbal.Motion(tip, pointer.ToolTrigger ? snapDegrees : 0);
                }
                if (gimbal.Active != Handle.None)
                {
                    left = owner.leftHanded && tool;
                    right = !owner.leftHanded && tool;
                }
                try { return RouteObjectGrip(left, a, right, b, stick); }
                finally { if (layerGrip == null && selectionGrip == null) gimbal.End(); }
            }
        }
    }
}
