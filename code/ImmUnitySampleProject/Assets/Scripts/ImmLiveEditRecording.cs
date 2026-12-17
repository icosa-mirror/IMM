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
            private N.Key lastRecordSample;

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
                RecordSample(key);
                poseHint.text = $"REC    F{frame}";
            }

            private void RecordSample(N.Key key)
            {
                // Keep the first sample of each frame and remember the actual
                // endpoint so even a gesture within one frame retains its result.
                lastRecordSample = key;
                if (recordedKeys.Count == 0 || recordedKeys[recordedKeys.Count - 1].seconds != key.seconds)
                    recordedKeys.Add(key);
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
                RecordSample(new N.Key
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
                if (recordedKeys.Count == 0) return;
                recordedKeys[recordedKeys.Count - 1] = lastRecordSample;
                int property = (int)track;
                owner.Submit(track == KeyChannel.Transform ? "Record transform" : "Record opacity", () =>
                {
                    owner.RecordTimelineBefore(layer, property);
                    var edit = owner.historyRecording;
                    if (edit.Before.Revision != recordRevision)
                        throw new InvalidOperationException("Layer changed while recording motion.");
                    edit.OriginalKeyTime = recordedKeys[0].seconds;
                    edit.ResultKeyTime = recordedKeys[recordedKeys.Count - 1].seconds;
                    // A dropped sample or a pre-existing subframe key must not
                    // reintroduce the old motion inside this take.
                    long first = SequenceTick(recordedKeys[0].seconds);
                    long last = SequenceTick(lastRecordSample.seconds);
                    var samples = new HashSet<long>();
                    foreach (var sample in recordedKeys) samples.Add(SequenceTick(sample.seconds));
                    foreach (var old in edit.Before.Keys)
                    {
                        long tick = SequenceTick(old.seconds);
                        if (tick >= first && tick <= last && !samples.Contains(tick))
                            N.Check(N.ImmAuthoring_KeyRemove(owner.Doc, layer, property, old.seconds));
                    }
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
