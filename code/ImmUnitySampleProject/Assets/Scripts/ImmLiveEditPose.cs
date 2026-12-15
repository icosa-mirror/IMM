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
                    if (!Ready || Playing || keyTick < 0 || !owner.CanEditTimelineChannel(owner.selected, KeyProperty))
                        return;
                    if (owner.document.GetLayerDiagnostics(owner.selected)?.IsWorldVisible != true)
                    {
                        poseHint.text = "Layer hidden";
                        return;
                    }
                    var local = ReadLocalPose(owner.selected, out worldToParent);
                    startingHand = hand;
                    layerInHand = Matrix4x4.TRS(hand.position, hand.rotation, Vector3.one).inverse *
                        worldToParent.inverse * local;
                    poseLayer = owner.selected;
                    return;
                }
                if (poseLayer < 0) return;
                if (!Posing || !Ready || Playing || owner.selected != poseLayer ||
                    keyTick != SequenceTick(owner.timelinePlayTime))
                {
                    ClearPosePreview();
                    return;
                }
                if (pressure <= 0)
                {
                    if (poseChanged)
                    {
                        EditLayerKey(false, previewLocal);
                        // Keep the override until native playback presents the authored pose.
                        posePending = owner.pending != 0 || owner.awaitingCommit;
                    }
                    return;
                }
                if (!poseChanged && (hand.position - startingHand.position).sqrMagnitude < 0.002f * 0.002f &&
                    Quaternion.Angle(hand.rotation, startingHand.rotation) < 0.5f) return;
                previewLocal = worldToParent * Matrix4x4.TRS(hand.position, hand.rotation, Vector3.one) * layerInHand;
                // The binding appends a Z reflection to the supplied layer matrix.
                if (!owner.document.SetLayerTransform(poseLayer, previewLocal * Matrix4x4.Scale(new Vector3(1, 1, -1))))
                    throw new InvalidOperationException("Could not preview this layer.");
                poseChanged = true;
                poseHint.text = "Release to key";
            }

            private void ClearPosePreview()
            {
                if (poseLayer < 0) return;
                if (poseChanged) owner.document?.ClearLayerTransformOverride(poseLayer);
                poseLayer = -1;
                poseChanged = posePending = false;
                poseHint.text = "Trigger to pose";
            }
        }
    }
}
