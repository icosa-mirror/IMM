using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;
using N = ImmPlayer.ImmLiveEditNative;

namespace ImmPlayer
{
    public sealed partial class ImmLiveEditPanel
    {
        private sealed partial class TimelinePanel
        {
            private Button recordButton;
            private bool recordArmed, recordingPose;
            private long lastRecordTick;
            private ulong recordRevision;
            private readonly List<N.Key> recordedKeys = new();

            private bool CanToggleRecording()
            {
                if (recordingPose || opacityLayer >= 0) return false;
                if (recordArmed) return true;
                if (!Ready || Playing || rangeOpen || layersOnly || SelectionLocked ||
                    !owner.timelineClockValid || !owner.IsRootScope) return false;
                if (editingKeys && channel is KeyChannel.Transform or KeyChannel.Opacity)
                    return CanWriteKey();
                return Posing && owner.CanEditTimelineChannel(owner.selected, (int)KeyChannel.Transform);
            }

            private void ToggleRecording()
            {
                if (!CanToggleRecording()) return;
                if (!recordArmed && (!editingKeys || channel is not (KeyChannel.Transform or KeyChannel.Opacity)))
                {
                    if (!editingKeys) ToggleKeys();
                    SelectKeyTrack(KeyChannel.Transform);
                }
                ArmRecording(!recordArmed);
            }

            private void ArmRecording(bool armed)
            {
                if (armed && channel == KeyChannel.Transform) SetTransformTarget(owner.selected);
                recordArmed = armed;
                recordButton.EnableInClassList("primary", armed);
                recordButton.text = armed ? "REC" : "Rec";
                keyTick = -1;
                if (armed) Notice(channel == KeyChannel.Opacity
                    ? "Drag the opacity slider to record a fade. Release to finish."
                    : "Hold a grip to record motion. Release to finish.");
            }

            private void BeginPoseRecording(Matrix4x4 local)
            {
                if (!owner.IsRootScope || (loopRange &&
                    (owner.timelineClock.local < rangeIn || owner.timelineClock.local >= rangeOut)))
                {
                    Notice("Start inside the work range");
                    poseLayer = -1;
                    return;
                }
                recordRevision = owner.revisions.Presented;
                recordingPose = true;
                recordedKeys.Clear();
                previewLocal = local;
                SamplePose(local);
                owner.document.Resume();
            }

            private void SamplePose(Matrix4x4 local)
            {
                lastRecordTick = owner.timelineClock.local;
                long frame = FrameAt(owner.timelinePlayTime);
                double seconds = frame / (double)owner.timelineFrameRate;
                var key = new N.Key
                {
                    size = 80, version = 1, property = (int)KeyChannel.Transform,
                    seconds = seconds, interpolation = 1
                };
                SetPoseKey(ref key, local);
                // Capture the first pose of each frame, including the exact grab pose.
                if (recordedKeys.Count > 0 && recordedKeys[recordedKeys.Count - 1].seconds == seconds) return;
                recordedKeys.Add(key);
                poseHint.text = $"REC    F{frame}";
            }

            private void StopRecording()
            {
                recordingPose = false;
                owner.document?.Pause();
                ArmRecording(false);
            }

            private int opacityLayer = -1;

            private void DragOpacity(float fraction)
            {
                float amount = Mathf.Round(Mathf.InverseLerp(0.04f, 0.96f, fraction) * 100) / 100;
                SetFade(amount);
                if (!recordArmed) return;
                if (opacityLayer < 0)
                {
                    if (!Ready || Playing || SelectionLocked || !owner.IsRootScope ||
                        !owner.CanEditTimelineChannel(owner.selected, (int)KeyChannel.Opacity)) return;
                    if (loopRange && (owner.timelineClock.local < rangeIn || owner.timelineClock.local >= rangeOut))
                    {
                        Notice("Start inside the work range");
                        return;
                    }
                    // Check support before installing a temporary override.
                    if (!owner.document.ClearLayerOpacityOverride(owner.selected))
                    {
                        ArmRecording(false);
                        Notice("Update native plugin to record opacity");
                        return;
                    }
                    opacityLayer = owner.selected;
                    recordRevision = owner.revisions.Presented;
                    recordedKeys.Clear();
                    lastRecordTick = owner.timelineClock.local;
                    owner.document.Resume();
                }
                if (owner.timelineClock.local < lastRecordTick)
                {
                    FinishOpacityRecording(true);
                    return;
                }
                if (owner.selected != opacityLayer || !Ready ||
                    !owner.document.SetLayerOpacity(opacityLayer, amount))
                {
                    FinishOpacityRecording(false);
                    return;
                }
                lastRecordTick = owner.timelineClock.local;
                long frame = FrameAt(owner.timelinePlayTime);
                double seconds = frame / (double)owner.timelineFrameRate;
                fadeLabel.text = $"REC {amount * 100:0}%";
                if (recordedKeys.Count > 0 && recordedKeys[recordedKeys.Count - 1].seconds == seconds) return;
                recordedKeys.Add(new N.Key
                {
                    size = 80, version = 1, property = (int)KeyChannel.Opacity,
                    seconds = seconds, interpolation = 1, value = amount
                });
            }

            private void FinishOpacityRecording(bool commit)
            {
                if (opacityLayer < 0) return;
                int layer = opacityLayer;
                opacityLayer = -1;
                owner.document?.ClearLayerOpacityOverride(layer);
                StopRecording();
                if (commit && recordedKeys.Count > 0 && owner.selected == layer)
                    SubmitRecording(layer, KeyChannel.Opacity);
            }

            private void SubmitRecording(int layer, KeyChannel track)
            {
                int property = (int)track;
                owner.Submit(track == KeyChannel.Transform ? "Record transform" : "Record opacity", () =>
                {
                    owner.RecordTimelineBefore(layer, property);
                    var edit = owner.historyRecording;
                    if (edit.Before.Revision != recordRevision)
                        throw new InvalidOperationException("Layer changed while recording motion.");
                    edit.OriginalKeyTime = recordedKeys[0].seconds;
                    edit.ResultKeyTime = recordedKeys[recordedKeys.Count - 1].seconds;
                    foreach (var sample in recordedKeys)
                    {
                        var key = sample;
                        N.Check(N.ImmAuthoring_KeySet(owner.Doc, layer, ref key));
                    }
                    return 0;
                });
            }

            private void FinishPoseRecording()
            {
                StopRecording();
                if (!poseChanged) { ClearPosePreview(); return; }
                SubmitRecording(poseLayer, KeyChannel.Transform);
                posePending = owner.pending != 0 || owner.awaitingCommit;
                if (!posePending) ClearPosePreview();
            }
        }
    }
}
