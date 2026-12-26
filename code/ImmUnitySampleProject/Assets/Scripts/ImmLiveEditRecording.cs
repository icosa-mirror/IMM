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
            private bool waitForGripRelease, waitForOpacityRelease;
            private long firstRecordTick, lastRecordTick;
            private long recordOrigin, recordBoundary;
            private ulong recordRevision, recordCycle;
            private readonly List<N.Key> recordedKeys = new();
            private N.Key lastRecordSample;
            private bool heldOpacityFrame;

            private bool CanToggleRecording()
            {
                if (layerGrip != null || recordingPose || opacityLayer >= 0 || posePending) return false;
                if (recordArmed) return true;
                return Ready && !rangeOpen && !layersOnly && owner.timelineClockValid && owner.IsRootScope;
            }

            private void ToggleRecording()
            {
                if (!CanToggleRecording()) return;
                ArmRecording(!recordArmed);
            }

            private long opacityTick = -1;
            private TimelineData opacityTrack;
            private long opacityEditTick;
            private ulong opacityEditRevision;
            private bool previewOpacity;

            private void ArmRecording(bool armed)
            {
                if (armed == recordArmed) return;
                if (armed && KeyingPose && !SelectionLocked && owner.CanEditTimelineChannel(owner.selected, (int)KeyChannel.Transform))
                {
                    // A selection would intercept the grips needed to record this layer.
                    ClearSelection();
                    SetTransformTarget(owner.selected);
                }
                recordArmed = armed;
                recordButton.EnableInClassList("primary", armed);
                recordButton.text = armed ? "REC" : "Rec";
                opacityTick = keyTick = -1;
                if (armed) Notice("Drag opacity or grip a transform target. Play for continuous recording.");
            }

            private bool CanRecord(KeyChannel property) => recordArmed && Ready && owner.IsRootScope &&
                owner.timelineClockValid && !SelectionLocked && owner.CanEditTimelineChannel(owner.selected, (int)property);

            private void UpdateRecording()
            {
                if (recordArmed && (owner.TimelinePreviewActive || !owner.IsRootScope) &&
                    !recordingPose && opacityLayer < 0) ArmRecording(false);
                if (IsSpatial) recordButton.SetEnabled(CanToggleRecording());
                if (opacityLayer >= 0)
                {
                    if (recordArmed) UpdateOpacityRecording();
                    return;
                }
                bool valid = owner.timelineData.TryGetValue(owner.selected, out var data) &&
                    owner.timelineClockValid && Ready;
                fadeFill.parent.SetEnabled(valid && !recordingPose && (recordArmed ?
                    CanRecord(KeyChannel.Opacity) : CanEditOpacity(out _, out _)));
                if (!valid) { opacityTick = -1; return; }
                bool animated = data.Keys.TryGetValue((int)KeyChannel.Opacity, out var keys) && keys.Length > 0;
                long tick = animated ? PlayheadTick : 0;
                if (opacityTick == tick && opacityTrack == data) return;
                opacityTick = tick;
                opacityTrack = data;
                SetFade(animated ? owner.document.GetLayerDiagnostics(owner.selected)?.Opacity ?? data.Canonical.opacity :
                    data.Canonical.opacity);
            }

            private bool CanEditOpacity(out long tick, out N.Key key)
            {
                key = default;
                tick = -1;
                if (!Ready || Playing || SelectionLocked || !owner.timelineClockValid ||
                    !owner.treeNodes.TryGetValue(owner.selected, out var node) || node.Parent == null ||
                    !owner.timelineData.TryGetValue(owner.selected, out var data)) return false;
                const int property = (int)KeyChannel.Opacity;
                if (!data.Keys.TryGetValue(property, out var keys) || keys.Length == 0) return true;
                tick = CurrentKeyTick(out _);
                return tick >= 0 && owner.CanEditTimelineChannel(owner.selected, property) &&
                    SequenceKeyAt(data, property, tick, out key, out _) && SequenceTick(key.seconds) == tick;
            }

            private bool BeginTake()
            {
                if (!owner.IsRootScope || (loopRange &&
                    (PlayheadTick < rangeIn || PlayheadTick >= rangeOut)))
                {
                    Notice("Start inside the work range");
                    return false;
                }
                // A clip cut or repeat can leave the authored time origin unchanged.
                owner.treeNodes.TryGetValue(owner.selected, out var node);
                if (!KeyTime(node, PlayheadTick, out long tick, out recordOrigin, out recordBoundary) || tick < 0)
                {
                    Notice("Move the playhead inside the parent clip");
                    return false;
                }
                recordRevision = owner.revisions.Presented;
                recordCycle = RootCycle(owner.timelineClock);
                firstRecordTick = lastRecordTick = PlayheadTick;
                recordedKeys.Clear();
                return true;
            }

            // Short loops can wrap between samples and still land at a later local tick.
            private bool TakeEnded() => RootCycle(owner.timelineClock) != recordCycle ||
                PlayheadTick < lastRecordTick || PlayheadTick >= recordBoundary ||
                (loopRange && (PlayheadTick < rangeIn || PlayheadTick >= rangeOut)) ||
                CurrentKeyTick(out long origin) < 0 || origin != recordOrigin;

            private void BeginPoseRecording(Matrix4x4 local)
            {
                if (!BeginTake()) { poseLayer = -1; return; }
                recordingPose = true;
                previewLocal = local;
                SamplePose(local);
            }

            // A paused gesture edits the precise playhead, including a subframe key.
            // During playback sample once per frame, even with a faster headset refresh.
            private double RecordingTime()
            {
                long local = PlayheadTick - recordOrigin;
                double seconds = local / (double)SequenceTicksPerSecond;
                if (!Playing) return seconds;
                // A take can start between frames, including at a trimmed clip
                // or range boundary. Never replace a key before the grip began.
                double start = (firstRecordTick - recordOrigin) / (double)SequenceTicksPerSecond;
                return Math.Max(start, FrameAt(seconds) / (double)owner.timelineFrameRate);
            }

            private void SamplePose(Matrix4x4 local)
            {
                lastRecordTick = PlayheadTick;
                var key = new N.Key
                {
                    size = 80, version = 1, property = (int)KeyChannel.Transform,
                    seconds = RecordingTime(), interpolation = 1
                };
                SetPoseKey(ref key, local);
                RecordSample(key);
                poseHint.text = $"REC    F{FrameAt(PlayheadTime)}";
            }

            private void RecordSample(N.Key key, bool heldOpacity = false)
            {
                // Keep the first sample of each frame and remember the actual
                // endpoint so even a gesture within one frame retains its result.
                lastRecordSample = key;
                int last = recordedKeys.Count - 1;
                if (last < 0 || recordedKeys[last].seconds != key.seconds)
                {
                    recordedKeys.Add(key);
                    heldOpacityFrame = heldOpacity;
                }
                else if (heldOpacityFrame && !heldOpacity)
                {
                    // Pointer events can arrive after the timeline update. The
                    // first real input for this frame supersedes its held value.
                    recordedKeys[last] = key;
                    heldOpacityFrame = false;
                }
            }

            private int opacityLayer = -1;

            private void DragOpacity(float fraction)
            {
                if (waitForOpacityRelease) return;
                float amount = Mathf.Round(Mathf.InverseLerp(0.04f, 0.96f, fraction) * 100) / 100;
                if (!recordArmed)
                {
                    if (opacityLayer < 0)
                    {
                        if (!CanEditOpacity(out opacityEditTick, out _)) return;
                        opacityLayer = owner.selected;
                        opacityEditRevision = owner.revisions.Presented;
                        previewOpacity = owner.document.ClearLayerOpacityOverride(opacityLayer);
                    }
                    SetFade(amount);
                    if (previewOpacity) owner.document.SetLayerOpacity(opacityLayer, amount);
                    return;
                }
                if (opacityLayer < 0)
                {
                    if (recordingPose || !CanRecord(KeyChannel.Opacity)) return;
                    if (!BeginTake()) return;
                    // Check support before installing a temporary override.
                    if (!owner.document.ClearLayerOpacityOverride(owner.selected))
                    {
                        ArmRecording(false);
                        Notice("Update native plugin to record opacity");
                        return;
                    }
                    opacityLayer = owner.selected;
                }
                UpdateOpacityRecording(amount);
            }

            // A stationary slider may receive no move events for many animation frames.
            private void UpdateOpacityRecording(float? input = null)
            {
                bool valid = owner.selected == opacityLayer && Ready && owner.timelineClockValid;
                if (!valid || TakeEnded())
                {
                    waitForOpacityRelease = true;
                    FinishOpacityRecording(valid);
                    return;
                }
                if (!input.HasValue)
                {
                    if (PlayheadTick == lastRecordTick) return;
                    lastRecordTick = PlayheadTick;
                    var held = lastRecordSample;
                    held.seconds = RecordingTime();
                    RecordSample(held, heldOpacity: true);
                    return;
                }
                float amount = input.Value;
                if (!owner.document.SetLayerOpacity(opacityLayer, amount))
                {
                    waitForOpacityRelease = true;
                    FinishOpacityRecording(false);
                    return;
                }
                lastRecordTick = PlayheadTick;
                SetFade(amount);
                fadeLabel.text = $"REC {amount * 100:0}%";
                RecordSample(new N.Key
                {
                    size = 80, version = 1, property = (int)KeyChannel.Opacity,
                    seconds = RecordingTime(), interpolation = 1, value = amount
                });
            }

            private void RememberEditedKeyTime()
            {
                // The key is in its parent's time. Undo and redo seek on the scene ruler.
                var edit = owner.historyRecording;
                edit.OriginalKeyTime = edit.ResultKeyTime = PlayheadTime;
                edit.KeepPlaybackOnPublish = true;
            }

            private void ReleaseOpacity(bool commit)
            {
                if (commit && recordArmed && opacityLayer >= 0) UpdateOpacityRecording();
                waitForOpacityRelease = false;
                if (!recordArmed && opacityLayer >= 0)
                {
                    int layer = opacityLayer;
                    opacityLayer = -1;
                    opacityTick = keyTick = -1;
                    if (previewOpacity) owner.document?.ClearLayerOpacityOverride(layer);
                    if (!commit || owner.selected != layer || owner.revisions.Presented != opacityEditRevision ||
                        !CanEditOpacity(out long tick, out var key) || tick != opacityEditTick) return;
                    float amount = fadeAmount;
                    if (tick >= 0)
                    {
                        if (key.value == amount) return;
                        key.value = amount;
                        owner.Submit("Update opacity key", () =>
                        {
                            owner.RecordTimelineBefore(layer, (int)KeyChannel.Opacity);
                            RememberEditedKeyTime();
                            return N.ImmAuthoring_KeySet(owner.Doc, layer, ref key);
                        });
                    }
                    else if (owner.timelineData[layer].Canonical.opacity != amount)
                    {
                        owner.Submit("Change layer opacity", () =>
                        {
                            owner.RecordTimelineBefore(layer, BaseLayerProperty);
                            var original = owner.historyRecording.Before.BaseProperties;
                            var changed = original;
                            changed.opacity = amount;
                            return owner.QueueBaseProperties(layer, original, changed);
                        });
                    }
                    return;
                }
                FinishOpacityRecording(commit);
            }

            private void FinishOpacityRecording(bool commit)
            {
                if (opacityLayer < 0) return;
                int layer = opacityLayer;
                opacityLayer = -1;
                owner.document?.ClearLayerOpacityOverride(layer);
                opacityTick = -1;
                if (commit && recordedKeys.Count > 0 && owner.selected == layer)
                    SubmitRecording(layer, KeyChannel.Opacity);
            }

            private void SubmitRecording(int layer, KeyChannel track)
            {
                if (recordedKeys.Count == 0) return;
                var endpoint = lastRecordSample;
                long last = SequenceTick(endpoint.seconds);
                // A paused single-key recording uses the same curve choice as
                // Add key. Never take the choice from another layer or channel.
                if (recordedKeys.Count == 1 && !Playing && editingKeys && channel == track &&
                    keyTick == last && keyOrigin == recordOrigin &&
                    owner.timelineData.TryGetValue(layer, out var data) && keyTrack == data)
                    endpoint.interpolation = fadeCurve;
                int property = (int)track;
                owner.Submit(track == KeyChannel.Transform ? "Record transform" : "Record opacity", () =>
                {
                    owner.RecordTimelineBefore(layer, property);
                    var edit = owner.historyRecording;
                    edit.KeepPlaybackOnPublish = true;
                    if (edit.Before.Revision != recordRevision)
                        throw new InvalidOperationException("Layer changed while recording motion.");
                    double origin = recordOrigin / (double)SequenceTicksPerSecond;
                    edit.OriginalKeyTime = recordedKeys[0].seconds + origin;
                    edit.ResultKeyTime = recordedKeys[recordedKeys.Count - 1].seconds + origin;
                    // A dropped sample or a pre-existing subframe key must not
                    // reintroduce the old motion inside this take.
                    long first = SequenceTick(recordedKeys[0].seconds);
                    var samples = new HashSet<long>();
                    foreach (var sample in recordedKeys) samples.Add(SequenceTick(sample.seconds));
                    foreach (var old in edit.Before.Keys)
                    {
                        long tick = SequenceTick(old.seconds);
                        // The outgoing interval belongs to the animation after
                        // the take. Only samples inside the take need linear keys.
                        if (tick == last) endpoint.interpolation = old.interpolation;
                        if (tick >= first && tick <= last && !samples.Contains(tick))
                            N.Check(N.ImmAuthoring_KeyRemove(owner.Doc, layer, property, old.seconds));
                    }
                    recordedKeys[recordedKeys.Count - 1] = endpoint;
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
                recordingPose = false;
                if (!poseChanged) { ClearPosePreview(); return; }
                SubmitRecording(poseLayer, KeyChannel.Transform);
                posePending = owner.pending != 0 || owner.awaitingCommit;
                if (!posePending) ClearPosePreview();
            }
        }
    }
}
