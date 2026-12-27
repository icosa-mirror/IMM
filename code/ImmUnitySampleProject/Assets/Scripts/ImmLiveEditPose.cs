using System;
using UnityEngine;
using UnityEngine.UIElements;
using N = ImmPlayer.ImmLiveEditNative;

namespace ImmPlayer
{
    public sealed partial class ImmLiveEditPanel
    {
        private sealed partial class TimelinePanel
        {
            private int poseLayer = -1;
            private int transformLayer = -1;
            private Button resetTransform;
            private enum AutoTarget { None, Layer, Group }
            private AutoTarget autoTransform;
            private bool temporaryTarget;
            private Matrix4x4 worldToParent, startWorld, startLocal, previewLocal;
            private ImmWorkspaceNavigation layerGrip;

            private static void PaintTransform(MeshGenerationContext context)
            {
                var button = context.visualElement;
                var pen = context.painter2D;
                pen.strokeColor = button.ClassListContains("primary") ? Color.black : new Color32(188, 207, 221, 255);
                pen.lineWidth = 2;
                var center = button.contentRect.center;
                pen.BeginPath();
                for (int i = 0; i < 4; ++i)
                {
                    Vector2 axis = i == 0 ? Vector2.left : i == 1 ? Vector2.right : i == 2 ? Vector2.up : Vector2.down;
                    Vector2 side = Vector2.Perpendicular(axis) * 3;
                    pen.MoveTo(center);
                    pen.LineTo(center + axis * 10);
                    pen.MoveTo(center + axis * 6 + side);
                    pen.LineTo(center + axis * 10);
                    pen.LineTo(center + axis * 6 - side);
                }
                pen.Stroke();
            }

            private void SetTransformTarget(int id)
            {
                lastLayerMotion = null;
                transformLayer = id;
                temporaryTarget = false;
                title.style.display = id < 0 ? DisplayStyle.Flex : DisplayStyle.None;
                resetTransform.style.display = id < 0 ? DisplayStyle.None : DisplayStyle.Flex;
                keyTick = -1;
                list.RefreshItems();
            }

            private void FollowTransformTarget(LayerNode node)
            {
                if (transformLayer < 0 || transformLayer == owner.selected) return;
                if (temporaryTarget || node?.Parent == null || Locked(node))
                {
                    SetTransformTarget(-1);
                    return;
                }
                lastLayerMotion = null;
                transformLayer = node.Info.Id;
                keyTick = -1;
            }

            private void ToggleTransform(LayerNode node)
            {
                if (!Ready || Locked(node) || node.Parent == null) return;
                if (node.Info.Id == transformLayer)
                {
                    SetTransformTarget(-1);
                    Notice(SelectionTargetActive ? "Grip away from the selection to navigate." : "Grips navigate the scene");
                    return;
                }
                Select(node);
                SetTransformTarget(owner.selected);
                Notice(SelectionTargetActive ? $"Grip away from the selection to move {node.Info.Name}" : $"Grip to transform {node.Info.Name}");
            }

            private bool HasPoseKeys() => owner.timelineData.TryGetValue(owner.selected, out var data) &&
                data.Keys.TryGetValue((int)KeyChannel.Transform, out var keys) && keys.Length > 0;

            private bool poseChanged, posePending;
            private bool duplicateLayerGrip;
            private bool movingDuringPlayback;

            private Matrix4x4 ReadLocalPose(int layer, out Matrix4x4 parentFromWorld)
            {
                var parent = owner.treeNodes[layer].Parent;
                if (parent == null)
                    parentFromWorld = Matrix4x4.Scale(new Vector3(1, 1, -1)) * owner.navigation.View.inverse;
                else if (!TryWorldToInk(parent.Info.Id, out parentFromWorld))
                    throw new InvalidOperationException("The parent has zero scale.");
                if (!TryWorldToInk(layer, out var layerFromWorld))
                    throw new InvalidOperationException("The layer has zero scale.");
                return parentFromWorld * layerFromWorld.inverse;
            }

            private static void SetPoseKey(ref N.Key key, Matrix4x4 local)
            {
                // Match the native matrix decomposition. A reflection is carried on X.
                Quaternion rotation = Quaternion.LookRotation(local.GetColumn(2), local.GetColumn(1));
                key.tx = local.m03; key.ty = local.m13; key.tz = local.m23;
                key.qx = rotation.x; key.qy = rotation.y; key.qz = rotation.z; key.qw = rotation.w;
                key.scale = local.GetColumn(0).magnitude;
                key.flip = local.determinant < 0 ? 1 : 0;
            }

            private bool RouteObjectGrip(bool left, Pose a, bool right, Pose b, float stick, bool centreGrip)
            {
                if (temporaryTarget && layerGrip == null && !left && !right) SetTransformTarget(-1);
                // The initial hit owns the grip until release, even when the
                // controller then passes through the selected strokes.
                if (layerGrip == null && RouteSelectionGrip(left, a, right, b, stick, centreGrip)) return true;
                if (!LayerTargetActive && layerGrip == null)
                {
                    if (autoTransform == AutoTarget.None || (!left && !right) || !owner.visible || !Ready || page != null ||
                        !owner.timelineClockValid || ink.Count != 0 || pointTargets.Count != 0 ||
                        SelectionTargetActive) return false;
                    try
                    {
                        var hand = left ? a : b;
                        var hit = PickPaint(TipPosition(hand), autoTransform);
                        if (!hit.Found) hit = PickPaint(hand.position, autoTransform);
                        if (!hit.Found || !owner.treeNodes.TryGetValue(hit.Layer, out var node) ||
                            node.Parent == null || Locked(node)) return false;
                        if (autoTransform == AutoTarget.Group)
                        {
                            node = node.Parent;
                            if (node.Parent == null) return false;
                        }
                        ToggleTransform(node);
                        temporaryTarget = true;
                    }
                    catch (Exception error) { Notice(error.Message); return true; }
                }
                if (layerGrip == null && !left && !right) return false;
                try
                {
                    if (!LayerTargetActive || !Ready || SelectionLocked || !owner.visible || !owner.timelineClockValid ||
                        opacityLayer >= 0 || ink.Count != 0 || pointTargets.Count != 0)
                    {
                        if (!posePending) ClearPosePreview();
                        return true;
                    }
                    if (layerGrip == null)
                    {
                        duplicateLayerGrip = pointer.Alternate && !recordArmed;
                        if (duplicateLayerGrip && !CanDuplicateLayer(owner.treeNodes[transformLayer]))
                        {
                            Notice("This layer cannot be duplicated.");
                            return true;
                        }
                        if (recordArmed)
                        {
                            if (!CanRecord(KeyChannel.Transform)) { Notice("Cannot record this transform."); return true; }
                        }
                        else if (!CanPoseLayer()) { Notice("Transform track unavailable here"); return true; }
                        if (owner.document.GetLayerDiagnostics(transformLayer)?.IsWorldVisible != true)
                        { Notice("Show the layer before moving it"); return true; }
                        var local = ReadLocalPose(transformLayer, out worldToParent);
                        startLocal = local;
                        movingDuringPlayback = Playing && !recordArmed;
                        startWorld = worldToParent.inverse * local;
                        poseLayer = transformLayer;
                        if (recordArmed) BeginPoseRecording(local);
                        if (poseLayer < 0) return true;
                        var pivot = owner.pivot;
                        var center = owner.pivotSupported ? new Vector3(pivot.tx, pivot.ty, pivot.tz) : Vector3.zero;
                        layerGrip = FreeGrip(startWorld.MultiplyPoint3x4(center));
                    }
                    if (recordingPose && TakeEnded())
                    {
                        waitForGripRelease = left || right;
                        layerGrip = null;
                        FinishPoseRecording();
                        return true;
                    }
                    if (!left && !right)
                    {
                        layerGrip = null;
                        if (recordingPose) FinishPoseRecording();
                        else if (poseChanged)
                        {
                            if (duplicateLayerGrip)
                            {
                                var source = owner.treeNodes[poseLayer];
                                var delta = previewLocal * startLocal.inverse;
                                ClearPosePreview();
                                DuplicateLayer(source, delta);
                            }
                            else
                            {
                                CommitPose(poseLayer, startLocal, previewLocal, movingDuringPlayback);
                                posePending = owner.pending != 0 || owner.awaitingCommit;
                            }
                        }
                        if (!posePending) ClearPosePreview();
                        if (temporaryTarget) SetTransformTarget(-1);
                        return true;
                    }
                    if (gimbal.Active == ImmTransformGimbal.Handle.None)
                        layerGrip.Apply(left, a, right, b, stick, Time.unscaledDeltaTime, false);
                    var motion = gimbal.Active == ImmTransformGimbal.Handle.None ? layerGrip.View : gimbalMotion;
                    if (!poseChanged && motion == Matrix4x4.identity)
                    {
                        if (recordingPose) SamplePose(previewLocal);
                        return true;
                    }
                    if ((recordingPose || movingDuringPlayback) && owner.treeNodes[poseLayer].Parent is LayerNode parent &&
                        !TryWorldToInk(parent.Info.Id, out worldToParent))
                        throw new InvalidOperationException("Parent scale reached zero.");
                    if (!TryPreviewPose(motion))
                        throw new InvalidOperationException("Could not preview this layer.");
                    if (recordingPose) SamplePose(previewLocal);
                }
                catch (Exception error) { ClearPosePreview(); Notice(error.Message); }
                return true;
            }

            private bool CanChangeTransform() =>
                Ready && transformLayer >= 0 && transformLayer == owner.selected &&
                !SelectionTargetActive && !SelectionLocked && !recordingPose && !posePending &&
                (recordArmed ? CanRecord(KeyChannel.Transform) : CanPoseLayer());

            private bool CanPoseLayer() => !HasPoseKeys() ||
                (owner.CanEditTimelineChannel(owner.selected, (int)KeyChannel.Transform) && CurrentKeyTick(out _) >= 0);

            private void ChangeTransform(int flipAxis)
            {
                if (!Ready) return;
                if (transformLayer < 0)
                {
                    if (flipAxis < 0) owner.ResetWorkspaceView();
                    return;
                }
                if (!CanChangeTransform()) return;
                if (Playing && !recordArmed) owner.document.Pause();
                var local = ReadLocalPose(transformLayer, out _);
                var result = Matrix4x4.identity;
                if (flipAxis >= 0)
                {
                    var p = owner.pivot;
                    var pivot = owner.pivotSupported
                        ? PoseMatrix(p.tx, p.ty, p.tz, p.qx, p.qy, p.qz, p.qw, 1, 0)
                        : Matrix4x4.identity;
                    var reflection = Vector3.one;
                    reflection[flipAxis] = -1;
                    result = local * pivot * Matrix4x4.Scale(reflection) * pivot.inverse;
                }
                if (recordArmed)
                {
                    if (!BeginTake(pausedCommand: !Playing)) return;
                    SamplePose(result);
                    SubmitRecording(transformLayer, KeyChannel.Transform);
                }
                else CommitPose(transformLayer, local, result);
            }

            private static N.Properties WithPose(N.Properties values, Matrix4x4 local)
            {
                var pose = new N.Key();
                SetPoseKey(ref pose, local);
                values.tx = pose.tx;
                values.ty = pose.ty;
                values.tz = pose.tz;
                values.qx = pose.qx;
                values.qy = pose.qy;
                values.qz = pose.qz;
                values.qw = pose.qw;
                values.scale = pose.scale;
                values.flip = pose.flip;
                return values;
            }

            private static void OffsetPoseKey(ref N.Key key, Matrix4x4 motion)
            {
                var local = PoseMatrix(key.tx, key.ty, key.tz, key.qx, key.qy, key.qz, key.qw, key.scale, key.flip);
                SetPoseKey(ref key, motion * local);
            }

            private void CommitPose(int layer, Matrix4x4 start, Matrix4x4 local, bool offsetTrack = false)
            {
                if (HasPoseKeys())
                {
                    const int property = (int)KeyChannel.Transform;
                    long tick = CurrentKeyTick(out _);
                    if ((!offsetTrack && tick < 0) || !owner.CanEditTimelineChannel(layer, property)) return;
                    var data = owner.timelineData[layer];
                    bool exact = SequenceKeyAt(data, property, tick, out var current, out _) &&
                        !offsetTrack && SequenceTick(current.seconds) == tick;
                    var motion = local * start.inverse;
                    owner.Submit(exact ? "Update transform key" : "Move all transform keys", () =>
                    {
                        owner.RecordTimelineBefore(layer, property);
                        owner.historyRecording.KeepPlaybackOnPublish = offsetTrack && Playing;
                        if (exact)
                        {
                            owner.historyRecording.KeepPlaybackOnPublish = true;
                            var key = current;
                            SetPoseKey(ref key, local);
                            return N.ImmAuthoring_KeySet(owner.Doc, layer, ref key);
                        }
                        foreach (var original in data.Keys[property])
                        {
                            var key = original;
                            OffsetPoseKey(ref key, motion);
                            N.Check(N.ImmAuthoring_KeySet(owner.Doc, layer, ref key));
                        }
                        return 0;
                    });
                    return;
                }
                owner.Submit("Transform layer", () =>
                {
                    owner.RecordTimelineBefore(layer, BaseLayerProperty);
                    owner.historyRecording.KeepPlaybackOnPublish = Playing;
                    var original = owner.historyRecording.Before.BaseProperties;
                    return owner.QueueBaseProperties(layer, original, WithPose(original, local));
                });
            }

            private bool TryPreviewPose(Matrix4x4 motion)
            {
                // Moving a playing track must not bake parent animation into the offset.
                previewLocal = worldToParent * motion * (movingDuringPlayback ? worldToParent.inverse * startLocal : startWorld);
                var display = previewLocal;
                if (movingDuringPlayback && HasPoseKeys())
                {
                    // Read this frame without feeding the previous override back into the drag.
                    if (poseChanged) owner.document.ClearLayerTransformOverride(poseLayer);
                    var animated = ReadLocalPose(poseLayer, out _);
                    display = previewLocal * startLocal.inverse * animated;
                }
                // The native binding appends a Z reflection.
                if (!owner.document.SetLayerTransform(poseLayer, display * Matrix4x4.Scale(new Vector3(1, 1, -1))))
                    return false;
                poseChanged = true;
                return true;
            }

            private void ClearPosePreview()
            {
                layerGrip = null;
                movingDuringPlayback = false;
                if (poseLayer < 0) return;
                recordingPose = false;
                if (poseChanged) owner.document?.ClearLayerTransformOverride(poseLayer);
                poseLayer = -1;
                poseChanged = posePending = false;
                if (KeyingPose) keyTick = -1;
            }
        }
    }
}
