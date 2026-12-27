using System;
using System.Collections.Generic;
using ImmPlayer.Authoring;
using UnityEngine;
using UnityEngine.UIElements;
using N = ImmPlayer.ImmLiveEditNative;
using Handle = ImmPlayer.ImmTransformGimbal.Handle;

namespace ImmPlayer
{
    public sealed partial class ImmLiveEditPanel
    {
        private const int PivotProperty = -11;
        private const int OriginProperty = -17;

        private int QueueOrigin(TimelineEdit entry, TimelineState current, ImmLiveDrawingEdits.Stroke[] strokes,
            N.Properties properties, N.Pivot pivot)
        {
            N.Check(ReplaceMovedStrokes(entry, current, strokes));
            N.Check(QueueBaseProperties(entry.Layer, current.BaseProperties, properties));
            return N.ImmAuthoring_LayerSetPivot(Doc, entry.Layer, ref pivot);
        }

        private N.Pivot ReadPivot(int layer)
        {
            var value = N.Pivot.Empty;
            N.Check(N.ImmAuthoring_LayerGetPivot(Doc, layer, ref value));
            return value;
        }

        private sealed partial class TimelinePanel
        {
            private readonly ImmTransformGimbal gimbal = new();
            private bool movingPivot;
            private int snapSteps = 12;
            private bool freeTranslate = true, freeRotate = true, freeScale = true;

            private ImmWorkspaceNavigation FreeGrip(Vector3 pivot) =>
                new ImmWorkspaceNavigation(freeTranslate ? (Vector3?)null : pivot, freeRotate, freeScale);
            private Pose selectionPivot, pivotPreview;
            private Matrix4x4 gimbalMotion, pivotInverse;
            private float selectionHandleScale;
            private ImmWorkspaceNavigation joinedGrip;
            private Matrix4x4 handleBase;
            private Pose handleOrigin;
            private int pivotLayer;
            private bool pivotForSelection;

            private static Pose TipPose(Pose aim) => new Pose(TipPosition(aim), aim.rotation);

            private readonly Dictionary<int, Matrix4x4> selectionPlacements = new();

            private void ReadSelectionPlacements()
            {
                // All selected frames of a layer share the current layer pose.
                selectionPlacements.Clear();
                foreach (int layer in selectedLayers) selectionPlacements.Add(layer, ToSelection(layer));
            }

            private void CentreSelectionPivot()
            {
                ReadSelectionPlacements();
                var bounds = new Bounds();
                bool first = true;
                foreach (var hits in selectedDrawings.Values)
                {
                    if (hits.Count == 0) continue;
                    var drawingBounds = hits.PivotBounds(selectionPlacements[hits.Layer]);
                    if (first) bounds = drawingBounds;
                    else bounds.Encapsulate(drawingBounds);
                    first = false;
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
                if (!owner.showGimbal || !IsSpatial || (page != null && !movingSound) || !owner.visible ||
                    !Ready || (Playing && (!recordArmed || !Posing)) || !owner.timelineClockValid ||
                    (!(acrossLayers && SelectionTargetActive) && (SelectionLocked || owner.workspaceHidden.Contains(owner.selected))) || ink.Count != 0 || pointTargets.Count != 0)
                    return false;
                if (SelectionTargetActive)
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
                if (pointer == null || !owner.showGimbal || (page != null && !movingSound)) return;
                if (layerGrip != null || selectionGrip != null) return;
                Pose frame;
                if (movingPivot)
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
                owner.showGimbal = !owner.showGimbal;
                Notice(owner.showGimbal ? "Gimbal on" : "Gimbal off");
            }

            private VisualElement transformBody;
            private Action refreshTransform;

            private void BuildTransformPage()
            {
                transformBody = Element(panel, "transform-page");
                transformBody.style.display = DisplayStyle.None;
                var header = Element(transformBody, "bar");
                var title = new Label { enableRichText = false };
                title.AddToClassList("file-path");
                header.Add(title);
                var detail = new Label();
                detail.AddToClassList("timing-note");
                Button flipX = null, flipY = null, flipZ = null, reset = null, resetPivot = null;
                Button automatic = null, origin = null;
                VisualElement pivots = null;
                string previousTarget = null;
                AutoTarget? previousAuto = null;
                automatic = Control(header, "", () =>
                {
                    autoTransform = autoTransform switch
                    {
                        AutoTarget.None => AutoTarget.Layer,
                        AutoTarget.Layer => AutoTarget.Group,
                        _ => AutoTarget.None
                    };
                    if (autoTransform != AutoTarget.None) SetTransformTarget(-1);
                    RefreshTarget();
                    RefreshActions();
                });
                void RefreshTarget()
                {
                    string target = SelectionTargetActive ? "Selection" :
                        owner.treeNodes.TryGetValue(transformLayer, out var node) ? node.Info.Name : "Camera";
                    if (target == previousTarget && previousAuto == autoTransform) return;
                    previousTarget = target;
                    previousAuto = autoTransform;
                    title.text = $"Transform    /    {target}";
                    automatic.text = $"Auto select · {autoTransform}";
                    automatic.EnableInClassList("primary", autoTransform != AutoTarget.None);
                    detail.text = autoTransform switch
                    {
                        AutoTarget.Layer => "Grip a stroke to transform its layer. Grip empty space to navigate.",
                        AutoTarget.Group => "Grip a stroke to transform its parent group. Ungrouped strokes move the view.",
                        _ => "Use the four arrows beside a layer to transform it."
                    };
                }
                var refreshGimbal = BuildGimbalSettings(transformBody);
                var actions = Element(transformBody, "bar");
                flipX = Control(actions, "Flip X", () => Apply(0));
                flipY = Control(actions, "Flip Y", () => Apply(1));
                flipZ = Control(actions, "Flip Z", () => Apply(2));
                reset = Control(actions, "Reset transform", () => Apply(-1));
                pivots = Element(transformBody, "bar");
                resetPivot = Control(pivots, "Reset pivot", () =>
                {
                    if (!CanResetPivot()) return;
                    if (!owner.treeNodes.TryGetValue(transformLayer, out var node) ||
                        !ReadLayerBox(node, out var bounds, out _))
                    {
                        detail.text = "No layer bounds available at this frame.";
                        return;
                    }
                    CommitPivot(transformLayer, new Pose(bounds.center, Quaternion.identity), "Reset pivot");
                });
                resetPivot.tooltip = "Centre the pivot on the layer without moving the artwork";
                origin = Control(pivots, "Make pivot origin", () =>
                {
                    if (!CanMakeOrigin()) return;
                    MakePivotOrigin(transformLayer);
                });
                origin.tooltip = "Use the pivot as the local origin without moving the artwork. Requires a paused paint layer.";
                transformBody.Add(detail);
                refreshTransform = () =>
                {
                    RefreshTarget();
                    RefreshActions();
                    refreshGimbal();
                };

                bool CanResetPivot() => Ready && transformLayer >= 0 && owner.selected == transformLayer &&
                    owner.pivotSupported && !Playing && !SelectionTargetActive && !SelectionLocked &&
                    !movingPivot && !recordingPose && !posePending;

                bool CanMakeOrigin()
                {
                    var p = owner.pivot;
                    return CanResetPivot() && !owner.TimelinePreviewActive &&
                        (!HasPoseKeys() || owner.CanEditTimelineChannel(transformLayer, (int)KeyChannel.Transform)) &&
                        owner.timelineData.TryGetValue(transformLayer, out var data) && data.Drawings.Length > 0 &&
                        p.flip == 0 && p.scale == 1 &&
                        (p.tx != 0 || p.ty != 0 || p.tz != 0 || p.qx != 0 || p.qy != 0 || p.qz != 0);
                }

                void RefreshActions()
                {
                    bool layer = CanChangeTransform();
                    flipX.SetEnabled(layer);
                    flipY.SetEnabled(layer);
                    flipZ.SetEnabled(layer);
                    reset.SetEnabled(layer || (Ready && transformLayer < 0));
                    pivots.style.display = transformLayer >= 0 && !SelectionTargetActive ?
                        DisplayStyle.Flex : DisplayStyle.None;
                    resetPivot.SetEnabled(CanResetPivot());
                    origin.SetEnabled(CanMakeOrigin());
                }

                void Apply(int axis)
                {
                    owner.Run(() => ChangeTransform(axis));
                }
            }

            private Action BuildGimbalSettings(VisualElement parent)
            {
                var constraints = Element(parent, "bar");
                constraints.Add(new Label("Free transform    "));
                Option("Translate", () => freeTranslate, value => freeTranslate = value);
                Option("Rotate", () => freeRotate, value => freeRotate = value);
                Option("Scale", () => freeScale, value => freeScale = value);
                Option("Camera yaw only", () => owner.restrictRotationToYaw, value => owner.restrictRotationToYaw = value)
                    .tooltip = "For comfort, limit camera rotation to the vertical axis. Layer and selection rotation stay free.";

                Button Option(string label, Func<bool> read, Action<bool> write)
                {
                    Button button = null;
                    button = Control(constraints, label, () =>
                    {
                        write(!read());
                        button.EnableInClassList("primary", read());
                    });
                    button.EnableInClassList("primary", read());
                    return button;
                }

                var bar = Element(parent, "bar");
                Button toggle = null;
                toggle = Control(bar, "Show gimbal", () =>
                {
                    ToggleGimbal();
                    toggle.EnableInClassList("primary", owner.showGimbal);
                });
                toggle.EnableInClassList("primary", owner.showGimbal);
                Button animate = null;
                animate = Control(bar, "Animate duplicates", () =>
                {
                    animateDuplicates = !animateDuplicates;
                    animate.EnableInClassList("primary", animateDuplicates);
                });
                animate.tooltip = "ALT grip or Transform again adds a frame for a single drawing. Multiple drawings copy in place.";
                animate.EnableInClassList("primary", animateDuplicates);
                var again = Control(bar, "Transform again", RepeatTransform);

                var snap = Element(parent, "bar");
                snap.Add(new Label("Rotation snapping steps    "));
                var count = new Label();
                count.style.width = 115;
                Control(snap, "−", () => SetSteps(snapSteps - 1));
                snap.Add(count);
                Control(snap, "+", () => SetSteps(snapSteps + 1));
                foreach (int preset in new[] { 4, 8, 12, 24, 72, 360 })
                    Control(snap, $"{preset}", () => SetSteps(preset));
                SetSteps(snapSteps);
                return () =>
                {
                    toggle.EnableInClassList("primary", owner.showGimbal);
                    animate.SetEnabled(!layersOnly);
                    animate.EnableInClassList("primary", !layersOnly && animateDuplicates);
                    again.SetEnabled(CanRepeatTransform());
                };

                void SetSteps(int steps)
                {
                    snapSteps = Mathf.Clamp(steps, 2, 360);
                    count.text = $"{snapSteps}  ({360f / snapSteps:0.##}°)";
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
                    if (!held || Playing || gimbal.Active != Handle.None || !GetGimbalFrame(out var frame, out pivotInverse))
                        return false;
                    var handle = ImmTransformGimbal.Pick(frame, tip.position);
                    if (handle == Handle.None || ImmTransformGimbal.Rotates(handle)) return false;
                    pivotForSelection = SelectionTargetActive;
                    if (!pivotForSelection && !owner.pivotSupported) return false;
                    pivotLayer = owner.selected;
                    gimbal.Begin(handle, frame, tip);
                    gimbalMotion = Matrix4x4.identity;
                    movingPivot = true;
                }
                if (pivotLayer != owner.selected || pivotForSelection != SelectionTargetActive ||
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
                else CommitPivot(pivotLayer, pivotPreview, "Move pivot");
                return true;
            }

            private void MakePivotOrigin(int layer)
            {
                owner.Submit("Make pivot origin", () =>
                {
                    var passes = new List<DrawingPass>();
                    ulong revision = owner.HistoryRevisions().Presented;
                    // Linked exposures share a drawing. Rebase its strokes exactly once.
                    foreach (ulong handle in new HashSet<ulong>(owner.timelineData[layer].Drawings))
                    {
                        N.Check(ImmLiveDrawingEdits.GetDrawingInfo(owner.Doc, layer, handle, revision, out var info));
                        if (info.StrokeCount == 0) continue;
                        var indices = new int[checked((int)info.StrokeCount)];
                        for (int i = 0; i < indices.Length; ++i) indices[i] = i;
                        passes.Add(new DrawingPass { Layer = layer, Drawing = handle, Indices = indices });
                    }
                    if (passes.Count == 0)
                        throw new InvalidOperationException("No painted strokes to rebase.");
                    owner.RecordTimelineBefore(layer, OriginProperty, passes: passes.ToArray());
                    var edit = owner.historyRecording;
                    var before = edit.Before;
                    if (before.Revision != revision) throw new InvalidOperationException("Layer changed during edit.");
                    var b = before.BaseProperties;
                    var p = before.Pivot;
                    var local = PoseMatrix(b.tx, b.ty, b.tz, b.qx, b.qy, b.qz, b.qw, b.scale, b.flip);
                    var offset = PoseMatrix(p.tx, p.ty, p.tz, p.qx, p.qy, p.qz, p.qw, 1, 0);
                    var inverse = offset.inverse;
                    var strokes = Array.ConvertAll(before.MovedStrokes, stroke => TransformStroke(stroke, inverse));
                    var identity = N.Pivot.Empty;
                    identity.qw = identity.scale = 1;
                    return owner.QueueOrigin(edit, before, strokes, WithPose(b, local * offset), identity);
                });
            }

            private void CommitPivot(int layer, Pose pose, string label)
            {
                owner.Submit(label, () =>
                {
                    owner.RecordTimelineBefore(layer, PivotProperty);
                    var value = owner.historyRecording.Before.Pivot;
                    var pos = pose.position;
                    var q = pose.rotation;
                    value.tx = pos.x; value.ty = pos.y; value.tz = pos.z;
                    value.qx = q.x; value.qy = q.y; value.qz = q.z; value.qw = q.w;
                    return N.ImmAuthoring_LayerSetPivot(owner.Doc, layer, ref value);
                });
            }

            internal bool RouteGrip(bool left, Pose a, bool right, Pose b, float stick)
            {
                if (waitForGripRelease && (left || right)) return true;
                waitForGripRelease = false;
                if (pointer?.TouchingPanel == true)
                {
                    waitForGripRelease = left || right;
                    return true;
                }
                pointer?.SampleHands();
                bool tool = owner.leftHanded ? left : right;
                // Retain the grip until release even if the trigger is released
                // first, so finishing a line cannot start dragging the workspace.
                lineGrip = tool && (lineGrip || (straight && ink.Count > 0));
                if (lineGrip) return true;
                if (movingPivot) return true;
                if (layerGrip == null && selectionGrip == null && gimbal.Active == Handle.None && pointer != null &&
                    pointer.RouteWorkspaceGrip(tool, owner.leftHanded ? a : b,
                        owner.leftHanded ? right : left, owner.leftHanded ? b : a)) return true;
                bool centreGrip = false;
                if (tool && pointer?.ToolAim is Pose aim)
                {
                    var tip = TipPose(aim);
                    if (layerGrip == null && selectionGrip == null && gimbal.Active == Handle.None &&
                        GetGimbalFrame(out var frame, out _))
                    {
                        var handle = ImmTransformGimbal.Pick(frame, tip.position);
                        // The centre starts a free grip even when the pivot is off the artwork.
                        centreGrip = handle == Handle.Centre;
                        if (!centreGrip && handle != Handle.None)
                        {
                            handleOrigin = frame;
                            handleBase = gimbalMotion = Matrix4x4.identity;
                            gimbal.Begin(handle, frame, tip);
                            selectionHandleScale = 1f;
                        }
                    }
                    if (gimbal.Active != Handle.None && left && right && pointer.SupportHandFree)
                    {
                        if (joinedGrip == null)
                        {
                            handleBase = gimbalMotion;
                            joinedGrip = FreeGrip(handleBase.MultiplyPoint3x4(handleOrigin.position));
                        }
                        joinedGrip.Apply(left, a, right, b, 0, Time.unscaledDeltaTime, false);
                        gimbalMotion = joinedGrip.View * handleBase;
                    }
                    else if (gimbal.Active != Handle.None)
                    {
                        if (joinedGrip != null)
                        {
                            // Resume the constraint from the current pose, without a jump.
                            joinedGrip = null;
                            handleBase = gimbalMotion;
                            gimbal.Begin(gimbal.Active, PlacePivot(handleBase, handleOrigin), tip);
                            selectionHandleScale = 1f;
                        }
                        gimbalMotion = gimbal.Motion(tip, pointer.ToolTrigger ? 360f / snapSteps : 0);
                        if (selectionGrip != null && freeScale)
                        {
                            // Apply the accumulated scale around the original pivot before moving it.
                            selectionHandleScale = Mathf.Clamp(selectionHandleScale *
                                ImmWorkspaceNavigation.StickScaleFactor(stick, Time.unscaledDeltaTime), 0.001f, 1000f);
                            var pivot = gimbal.Origin.position;
                            gimbalMotion *= Matrix4x4.TRS(pivot, Quaternion.identity, Vector3.one * selectionHandleScale)
                                * Matrix4x4.Translate(-pivot);
                        }
                        gimbalMotion *= handleBase;
                    }
                }
                if (gimbal.Active != Handle.None)
                {
                    left = owner.leftHanded && tool;
                    right = !owner.leftHanded && tool;
                }
                try { return RouteObjectGrip(left, a, right, b, stick, centreGrip); }
                finally
                {
                    if (layerGrip == null && selectionGrip == null)
                    {
                        joinedGrip = null;
                        gimbal.End();
                    }
                }
            }
        }
    }
}
