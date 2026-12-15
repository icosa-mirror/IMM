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
            private Button recordPose;
            private bool recordArmed, recordingPose;
            private long lastRecordTick;
            private ulong recordRevision;
            private readonly List<N.Key> poseSamples = new();

            private void ArmPose(bool armed)
            {
                recordArmed = armed;
                recordPose.EnableInClassList("primary", armed);
                keyTick = -1;
                if (armed) Notice("Hold the drawing trigger to record motion. Release to finish.");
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
                poseSamples.Clear();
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
                if (poseSamples.Count > 0 && poseSamples[poseSamples.Count - 1].seconds == seconds) return;
                poseSamples.Add(key);
                poseHint.text = $"REC    F{frame}";
            }

            private void StopPoseRecording()
            {
                recordingPose = false;
                owner.document?.Pause();
                ArmPose(false);
            }

            private void FinishPoseRecording()
            {
                StopPoseRecording();
                if (!poseChanged) { ClearPosePreview(); return; }
                int layer = poseLayer;
                int property = (int)KeyChannel.Transform;
                owner.Submit("Record transform", () =>
                {
                    owner.RecordTimelineBefore(layer, property);
                    var edit = owner.historyRecording;
                    if (edit.Before.Revision != recordRevision)
                        throw new InvalidOperationException("Layer changed while recording motion.");
                    edit.OriginalKeyTime = poseSamples[0].seconds;
                    edit.ResultKeyTime = poseSamples[poseSamples.Count - 1].seconds;
                    foreach (var sample in poseSamples)
                    {
                        var key = sample;
                        N.Check(N.ImmAuthoring_KeySet(owner.Doc, layer, ref key));
                    }
                    return 0;
                });
                posePending = owner.pending != 0 || owner.awaitingCommit;
                if (!posePending) ClearPosePreview();
            }
        }
    }
}
