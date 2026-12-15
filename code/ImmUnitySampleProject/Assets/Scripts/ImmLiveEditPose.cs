using System;
using UnityEngine;
using N = ImmPlayer.ImmLiveEditNative;

namespace ImmPlayer
{
    public sealed partial class ImmLiveEditPanel
    {
        private sealed partial class TimelinePanel
        {
            private int poseLayer = -1;
            private Matrix4x4 worldToParent, layerInHand, previewLocal;
            private Pose startingHand;
            private float poseFactor, originalScale;

            private void ScalePose(float stick, float dt)
            {
                if (Mathf.Abs(stick) <= 0.2f) return;
                float factor = poseFactor * ImmWorkspaceNavigation.StickScaleFactor(stick, dt);
                // Keep imported scales outside the normal editing range reachable.
                poseFactor = Mathf.Clamp(factor, Mathf.Min(1, 0.001f / originalScale),
                    Mathf.Max(1, 1000f / originalScale));
            }
            private bool poseChanged, posePending;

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

            private void PoseInput(Pose hand, float pressure, bool start)
            {
                if (start)
                {
                    ClearPosePreview();
                    if (SelectionLocked || !Ready || Playing ||
                        (placeLayer == null && (keyTick < 0 || !owner.CanEditTimelineChannel(owner.selected, KeyProperty))))
                        return;
                    if (owner.document.GetLayerDiagnostics(owner.selected)?.IsWorldVisible != true)
                    {
                        if (placeLayer != null) placementHint.text = "Show the layer before placing it.";
                        else poseHint.text = "Layer hidden";
                        return;
                    }
                    var local = ReadLocalPose(owner.selected, out worldToParent);
                    poseFactor = 1;
                    originalScale = local.GetColumn(0).magnitude;
                    startingHand = hand;
                    layerInHand = Matrix4x4.TRS(hand.position, hand.rotation, Vector3.one).inverse *
                        worldToParent.inverse * local;
                    poseLayer = owner.selected;
                    if (recordArmed) BeginPoseRecording(local);
                    return;
                }
                if (poseLayer < 0 || posePending) return;
                if ((!Posing && placeLayer == null) || !Ready || owner.selected != poseLayer || SelectionLocked ||
                    (!recordingPose && (Playing || (placeLayer == null && keyTick != SequenceTick(owner.timelinePlayTime)))))
                {
                    ClearPosePreview();
                    return;
                }
                if (recordingPose && (pressure <= 0 || owner.timelineClock.local < lastRecordTick))
                {
                    FinishPoseRecording();
                    return;
                }
                if (pressure <= 0)
                {
                    if (poseChanged)
                    {
                        if (placeLayer != null) placeLayer(previewLocal);
                        else EditLayerKey(false, previewLocal);
                        // Keep the override until native playback presents the authored pose.
                        posePending = owner.pending != 0 || owner.awaitingCommit;
                    }
                    return;
                }
                if (!poseChanged && poseFactor == 1 && (hand.position - startingHand.position).sqrMagnitude < 0.002f * 0.002f &&
                    Quaternion.Angle(hand.rotation, startingHand.rotation) < 0.5f)
                {
                    if (recordingPose) SamplePose(previewLocal);
                    return;
                }
                if (recordingPose && owner.treeNodes[poseLayer].Parent is LayerNode parent &&
                    !TryWorldToInk(parent.Info.Id, out worldToParent))
                    throw new InvalidOperationException("Parent scale reached zero.");
                previewLocal = worldToParent * Matrix4x4.TRS(hand.position, hand.rotation,
                    Vector3.one * poseFactor) * layerInHand;
                // The binding appends a Z reflection to the supplied layer matrix.
                if (!owner.document.SetLayerTransform(poseLayer, previewLocal * Matrix4x4.Scale(new Vector3(1, 1, -1))))
                    throw new InvalidOperationException("Could not preview this layer.");
                poseChanged = true;
                if (recordingPose) { SamplePose(previewLocal); return; }
                if (placeLayer != null)
                {
                    placementHint.text = $"Release to apply    /    Scale {originalScale * poseFactor:0.###}×";
                    return;
                }
                poseHint.text = poseFactor == 1 ? "Release to key" : $"Scale {originalScale * poseFactor:0.###}×";
            }

            private void ClearPosePreview()
            {
                if (poseLayer < 0) return;
                if (recordingPose) StopRecording();
                if (poseChanged) owner.document?.ClearLayerTransformOverride(poseLayer);
                poseLayer = -1;
                poseChanged = posePending = false;
                poseHint.text = "Trigger to pose";
            }
        }
    }
}
