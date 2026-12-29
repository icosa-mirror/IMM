using System;
using ImmPlayer.Authoring;
using SoundWaveform = ImmPlayer.Authoring.ImmLiveDrawingEdits.SoundWaveform;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;
using N = ImmPlayer.ImmLiveEditNative;

namespace ImmPlayer
{
    public sealed partial class ImmLiveEditPanel
    {
        // Source audio is immutable across timeline edits, including clip moves.
        private readonly Dictionary<int, SoundWaveform> soundWaves = new Dictionary<int, SoundWaveform>();

        private SoundWaveform WaveformFor(int layer)
        {
            if (soundWaves.TryGetValue(layer, out var wave)) return wave;
            int result = ImmLiveDrawingEdits.GetSoundWaveform(Doc, layer, out wave);
            // Cache unsupported formats, but let a still-loading layer retry.
            if (result == 0 || result == -3) soundWaves[layer] = wave;
            return wave;
        }

        private const int ClipProperty = -10;
        private static readonly int[] ClipChannels = { 0, 8, 7, 1, 9, 5 };
        private enum ClipHandle { Start, Body, End }

        // Clip times are in the parent timeline. An open end has no authored stop key.
        private readonly struct ClipSpan
        {
            internal readonly long Start, End;
            internal ClipSpan(long start, long end) { Start = start; End = end; }
            internal bool Contains(long tick) => tick >= Start && tick < End;
        }

        private static bool ActiveClip(TimelineData data, long tick, out ClipSpan span, out long next)
        {
            bool found = SequenceKeyAt(data, 0, tick, out var key, out next);
            span = new ClipSpan(found ? SequenceTick(key.seconds) : 0, next);
            return found ? key.boolean != 0 : next == long.MaxValue && data.CanonicalVisible;
        }

        private N.Key[] ReadClipKeys(int layer)
        {
            var keys = new List<N.Key>();
            foreach (int property in ClipChannels)
            {
                N.Check(N.ImmAuthoring_KeyGetCount(Doc, layer, property, out uint count));
                for (uint i = 0; i < count; i++)
                {
                    var key = new N.Key { size = 80, version = 1 };
                    N.Check(N.ImmAuthoring_KeyGet(Doc, layer, property, i, ref key));
                    keys.Add(key);
                }
            }
            return keys.ToArray();
        }

        private static N.Key Boundary(long tick, bool visible) => new N.Key
        {
            size = 80, version = 1, property = 0, boolean = visible ? 1 : 0,
            seconds = tick / (double)SequenceTicksPerSecond
        };

        private static bool HasClipPlayback(LayerNode node, TimelineData data) =>
            node.Info.Type == ImmDocument.LayerType.Sound || data.IsTimeline || data.Drawings.Length > 1;

        private static N.Key[] PlanClip(N.Key[] original, ClipSpan from, ClipSpan to, ClipHandle handle, bool playback)
        {
            var result = new List<N.Key>();
            long delta = to.Start - from.Start;
            bool previousActive = false;
            long nextStart = long.MaxValue, previousEnd = 0;
            foreach (var key in original)
            {
                long tick = SequenceTick(key.seconds);
                if (key.property != 0) continue;
                if (tick < from.Start)
                {
                    if (previousActive && key.boolean == 0) previousEnd = tick;
                    previousActive = key.boolean != 0;
                }
                if (tick >= from.End && key.boolean != 0) nextStart = Math.Min(tick, nextStart);
                if (tick >= from.End && tick < to.End && key.boolean != 0)
                    throw new InvalidOperationException("Clips cannot overlap.");
                if (tick == from.Start || tick == from.End && key.boolean == 0 || to.Contains(tick) || tick == to.End && key.boolean == 0)
                    continue;
                result.Add(key);
            }
            if (to.Start < previousEnd || previousActive && to.Start < from.Start)
                throw new InvalidOperationException("The previous clip ends here.");
            if (previousActive && to.Start > from.Start) result.Add(Boundary(from.Start, false));
            result.Add(Boundary(to.Start, true));
            if (to.End != long.MaxValue && to.End != nextStart)
                result.Add(Boundary(to.End, false));

            foreach (int property in ClipChannels)
            {
                if (property == 0) continue;
                var track = new SortedDictionary<long, N.Key>();
                foreach (var source in original)
                {
                    if (source.property != property) continue;
                    var key = source;
                    long tick = SequenceTick(key.seconds);
                    if (handle == ClipHandle.Body && from.Contains(tick))
                    {
                        tick = checked(tick + delta);
                        key.seconds = tick / (double)SequenceTicksPerSecond;
                    }
                    else if (handle == ClipHandle.Body && to.Contains(tick))
                        throw new InvalidOperationException("The destination contains animation keys.");
                    if (property == 8 && playback && handle == ClipHandle.Start && from.Contains(tick))
                    {
                        if (tick <= to.Start || tick == from.Start) continue;
                        key.ticks = checked((uint)(key.ticks + delta));
                    }
                    if (track.ContainsKey(tick)) throw new InvalidOperationException("That time already has a key.");
                    track.Add(tick, key);
                }
                if (property == 8 && playback && handle == ClipHandle.Body)
                {
                    // Crossing an offset key in a gap must not change either clip's source.
                    PreserveOffset(from.Start, to.Start);
                    if (nextStart != long.MaxValue) PreserveOffset(nextStart, nextStart);

                    void PreserveOffset(long before, long after)
                    {
                        if (track.ContainsKey(after)) return;
                        uint expected = 0, inherited = 0;
                        foreach (var key in original)
                            if (key.property == 8 && SequenceTick(key.seconds) <= before) expected = key.ticks;
                        foreach (var pair in track)
                        {
                            if (pair.Key > after) break;
                            inherited = pair.Value.ticks;
                        }
                        if (expected == inherited) return;
                        var offset = Boundary(after, false);
                        offset.property = 8;
                        offset.ticks = expected;
                        track.Add(after, offset);
                    }
                }
                if (property == 8 && playback && handle == ClipHandle.Start)
                {
                    var offset = Boundary(to.Start, false);
                    offset.property = 8;
                    long current = 0;
                    foreach (var key in original)
                        if (key.property == 8 && SequenceTick(key.seconds) <= Math.Max(to.Start, from.Start))
                            current = key.ticks;
                    if (current + delta < 0) throw new InvalidOperationException("The clip is at the start of its content.");
                    offset.ticks = checked((uint)(current + delta));
                    track[to.Start] = offset;
                    // A later clip must keep its original inherited offset.
                    if (nextStart != long.MaxValue && !track.ContainsKey(nextStart))
                    {
                        offset.seconds = nextStart / (double)SequenceTicksPerSecond;
                        offset.ticks = 0;
                        foreach (var key in original)
                            if (key.property == 8 && SequenceTick(key.seconds) < nextStart) offset.ticks = key.ticks;
                        track[nextStart] = offset;
                    }
                }
                result.AddRange(track.Values);
            }
            return result.ToArray();
        }

        private static N.Key[] RemoveClip(N.Key[] before, ClipSpan span)
        {
            var result = new List<N.Key>(before.Length);
            long nextStart = long.MaxValue;
            bool previousActive = false, anyVisibility = false;
            foreach (var key in before)
            {
                long tick = SequenceTick(key.seconds);
                if (span.Contains(tick)) continue;
                if (key.property == 0)
                {
                    if (tick == span.End && key.boolean == 0) continue;
                    if (tick < span.Start) previousActive = key.boolean != 0;
                    else if (key.boolean != 0) nextStart = Math.Min(nextStart, tick);
                    anyVisibility = true;
                }
                result.Add(key);
            }
            // Adjacent clips share a boundary. With no visibility keys the layer
            // would instead revert to its canonical visibility for the entire scene.
            if (previousActive) result.Add(Boundary(span.Start, false));
            else if (!anyVisibility) result.Add(Boundary(0, false));

            if (nextStart != long.MaxValue)
            {
                foreach (int property in ClipChannels)
                {
                    if (property == 0) continue;
                    N.Key inherited = default;
                    long last = -1;
                    foreach (var key in before)
                    {
                        if (key.property != property) continue;
                        long tick = SequenceTick(key.seconds);
                        if (tick <= nextStart && tick > last) { inherited = key; last = tick; }
                    }
                    // Preserve a value carried into the next clip unless it has its own key.
                    if (!span.Contains(last)) continue;
                    inherited.seconds = nextStart / (double)SequenceTicksPerSecond;
                    result.Add(inherited);
                }
            }
            return result.ToArray();
        }

        private static N.Key[] AddClipBoundary(N.Key[] before, long tick, bool start, bool playback)
        {
            var result = new List<N.Key>(before.Length + 3);
            long nextClip = long.MaxValue;
            bool keyed = false;
            foreach (var key in before)
            {
                long time = SequenceTick(key.seconds);
                if (key.property == 0)
                {
                    keyed = true;
                    if (time == tick) continue;
                    if (time > tick && key.boolean != 0) nextClip = Math.Min(time, nextClip);
                }
                result.Add(key);
            }
            // A keyless visible layer has an implicit start. Preserve it when adding its first stop.
            if (!start && !keyed) result.Add(Boundary(0, true));
            result.Add(Boundary(tick, start));
            if (start && playback)
            {
                // A new clip starts at the beginning of its source, even after a trimmed clip.
                // Respect any explicit offset at this tick or later in the gap.
                N.Key inherited = default;
                bool restore = nextClip != long.MaxValue;
                foreach (var key in before)
                {
                    if (key.property != 8) continue;
                    long time = SequenceTick(key.seconds);
                    if (time == tick) return result.ToArray();
                    if (time < tick) inherited = key;
                    else if (time <= nextClip) restore = false;
                }
                if (inherited.ticks != 0)
                {
                    var reset = Boundary(tick, false);
                    reset.property = 8;
                    result.Add(reset);
                    if (restore)
                    {
                        inherited.seconds = nextClip / (double)SequenceTicksPerSecond;
                        result.Add(inherited);
                    }
                }
            }
            return result.ToArray();
        }

        private bool queuedClipTracks;

        private void PositionNewClip(int layer, long tick)
        {
            // Creation presents the default open clip first. Move its initial keys together.
            Submit("Start new clip at playhead", () =>
            {
                if (selected != layer || !CanEditTimelineChannel(layer, 0))
                    throw new InvalidOperationException("The new clip could not be moved from the beginning.");
                RecordTimelineBefore(layer, ClipProperty);
                historyRecording.InitialClipPlacement = true;
                var before = historyRecording.Before;
                var after = PlanClip(before.Keys, new ClipSpan(0, long.MaxValue),
                    new ClipSpan(tick, long.MaxValue), ClipHandle.Body, false);
                return QueueClip(layer, before.Keys, after);
            });
        }

        private int QueueClip(int layer, N.Key[] before, N.Key[] after)
        {
            // Diff per channel, visibility first. Do not re-author unchanged imported keys.
            foreach (int property in ClipChannels)
            {
                var oldKeys = new Dictionary<long, N.Key>();
                var newKeys = new Dictionary<long, N.Key>();
                foreach (var key in before) if (key.property == property) oldKeys.Add(SequenceTick(key.seconds), key);
                foreach (var key in after) if (key.property == property) newKeys.Add(SequenceTick(key.seconds), key);
                foreach (var pair in oldKeys)
                    if (!newKeys.ContainsKey(pair.Key))
                    {
                        queuedClipTracks |= property != 0;
                        N.Check(N.ImmAuthoring_KeyRemove(Doc, layer, property, pair.Value.seconds));
                    }
                foreach (var pair in newKeys)
                {
                    var key = pair.Value;
                    if (!oldKeys.TryGetValue(pair.Key, out var old) || !SameTimelineKey(key, old))
                    {
                        queuedClipTracks |= property != 0;
                        N.Check(N.ImmAuthoring_KeySet(Doc, layer, ref key));
                    }
                }
            }
            return 0;
        }

        private sealed partial class TimelinePanel
        {
            private enum ClipAction { None, Start, End }

            private ClipAction ClipAtPlayhead(LayerNode node, out long local)
            {
                local = 0;
                if (node == null || node.Info.Id == owner.timelineScope || !owner.timelineClockValid ||
                    !Ready || Playing || Locked(node) || !owner.CanEditTimelineChannel(node.Info.Id, 0) ||
                    !owner.timelineData.TryGetValue(node.Info.Id, out var data) ||
                    !owner.MapToParentTime(node.Parent, PlayheadTick,
                        out local, out _, out bool frozen) || frozen) return ClipAction.None;
                if (!ActiveClip(data, local, out var span, out _)) return ClipAction.Start;
                return span.Start < local && span.End == long.MaxValue ? ClipAction.End : ClipAction.None;
            }

            private void UpdateClipButton(Button button)
            {
                if (button.parent?.userData is not LayerNode node) return;
                var action = ClipAtPlayhead(node, out _);
                button.text = action == ClipAction.Start ? "[" : "]";
                button.tooltip = action == ClipAction.Start ? "Start clip at playhead" : "End clip at playhead";
                button.SetEnabled(action != ClipAction.None);
            }

            private long lastClipTick = -1;
            private void UpdateClipButtons()
            {
                // Only paused, settled playheads can create a boundary.
                long tick = Ready && owner.timelineClockValid && !Playing ? PlayheadTick : -1;
                if (tick == lastClipTick) return;
                lastClipTick = tick;
                list.Query<Button>("clipBoundary").ForEach(UpdateClipButton);
            }

            private void SetClipBoundary(LayerNode node)
            {
                var action = ClipAtPlayhead(node, out long tick);
                if (action == ClipAction.None) return;
                Select(node);
                int layer = node.Info.Id;
                bool start = action == ClipAction.Start;
                var data = owner.timelineData[layer];
                owner.Submit(start ? "Start clip" : "End clip", () =>
                {
                    owner.RecordTimelineBefore(layer, ClipProperty);
                    var before = owner.historyRecording.Before;
                    if (before.Revision != owner.revisions.Presented)
                        throw new InvalidOperationException("The timeline changed before the clip edit.");
                    var after = AddClipBoundary(before.Keys, tick, start, HasClipPlayback(node, data));
                    return owner.QueueClip(layer, before.Keys, after);
                });
                if (owner.pending == 0 && !owner.awaitingCommit) return;
                clipLayer = layer;
                clipOccurrence = -1;
                clipStart = start ? tick : -1;
                if (!start && ActiveClip(data, tick, out var span, out _)) clipStart = span.Start;
            }

            private Button deleteClip;

            private bool CanDeleteClip(out ClipSpan span)
            {
                span = default;
                return clipLayer >= 0 && clipLayer == owner.selected && clipLayer != owner.timelineScope &&
                    Ready && !Playing && !layersOnly && !editingKeys && !rangeOpen && clipTrack == null &&
                    !SelectionLocked && owner.CanEditTimelineChannel(clipLayer, 0) &&
                    owner.timelineData.TryGetValue(clipLayer, out var data) &&
                    ActiveClip(data, clipStart, out span, out _) && span.Start == clipStart;
            }

            private void DeleteSelectedClip()
            {
                if (!CanDeleteClip(out var span)) return;
                int layer = clipLayer;
                owner.Submit("Delete clip", () =>
                {
                    owner.RecordTimelineBefore(layer, ClipProperty);
                    var before = owner.historyRecording.Before;
                    if (before.Revision != owner.revisions.Presented)
                        throw new InvalidOperationException("The timeline changed. Select the clip again.");
                    return owner.QueueClip(layer, before.Keys, RemoveClip(before.Keys, span));
                });
                if (owner.pending != 0 || owner.awaitingCommit) clipLayer = -1;
                else Notice(owner.status);
            }

            private int clipLayer = -1;
            private long clipStart;
            private long clipOccurrence = -1;
            private VisualElement clipTrack;
            private ClipSpan originalClip, proposedClip;
            private ClipHandle clipHandle;
            private long clipGrabTick, clipOrigin;
            private bool snapToItems;
            private readonly List<long> snapTargets = new();
            private long earliestClipStart, latestClipStart;
            private ulong clipRevision;
            private TimelineData clipData;

            private long TrackTime(float fraction) =>
                SequenceTick(owner.timelineStart + Mathf.Clamp01(fraction) * owner.timelineRange);

            private void PickClip(LayerNode node, float fraction)
            {
                if (SpatialTransformOrOpacityKeys) keyTick = -1;
                clipLayer = -1;
                if (node.Info.Id != owner.timelineScope &&
                    owner.timelineData.TryGetValue(node.Info.Id, out var data) &&
                    owner.MapToParentTime(node.Parent, TrackTime(fraction), out long tick, out _, out bool frozen) &&
                    !frozen && ActiveClip(data, tick, out var span, out _))
                {
                    clipLayer = node.Info.Id;
                    clipStart = span.Start;
                    clipOccurrence = owner.IsRootScope ? TrackTime(fraction) : -1;
                }
                list.Query<VisualElement>().ForEach(element =>
                {
                    if (element.userData is ImmWorkspacePointer.Slider) element.MarkDirtyRepaint();
                });
            }

            private bool GrabClip(VisualElement track, LayerNode node, float fraction)
            {
                if (!Ready || clipLayer != node.Info.Id || owner.selected != clipLayer || Locked(node) ||
                    !owner.CanEditTimelineChannel(clipLayer, 0) ||
                    !owner.timelineData.TryGetValue(clipLayer, out var data)) return false;
                long root = TrackTime(fraction);
                if (!owner.MapToParentTime(node.Parent, root, out long local, out _, out bool frozen) || frozen ||
                    !ActiveClip(data, clipStart, out var span, out _) || span.Start != clipStart) return false;
                clipOrigin = root - local;
                long right = span.End == long.MaxValue ? TrackTime(1) - clipOrigin : span.End;
                long tolerance = Math.Max(1, (long)(owner.timelineRange * SequenceTicksPerSecond * 10 / Math.Max(1, track.layout.width)));
                tolerance = Math.Min(tolerance, Math.Max(1, (right - span.Start) / 3));
                if (local < span.Start - tolerance || local > right && local - right > tolerance) return false;
                clipHandle = Math.Abs(local - span.Start) <= tolerance ? ClipHandle.Start :
                    Math.Abs(local - right) <= tolerance ? ClipHandle.End : ClipHandle.Body;
                earliestClipStart = 0;
                latestClipStart = long.MaxValue;
                if (node.Info.Type == ImmDocument.LayerType.Sound && clipHandle == ClipHandle.Start)
                {
                    if (!owner.CanEditTimelineChannel(clipLayer, 8))
                    {
                        Notice(owner.TimelineReadOnlyReason(clipLayer, 8));
                        return false;
                    }
                    long offset = SequenceKeyAt(data, 8, span.Start, out var key, out long next) ? key.ticks : 0;
                    earliestClipStart = Math.Max(0, span.Start - offset);
                    if (next < span.End && data.Keys.TryGetValue(8, out var cues))
                        foreach (var cue in cues)
                            if (span.Contains(SequenceTick(cue.seconds)))
                                earliestClipStart = Math.Max(earliestClipStart, span.Start - cue.ticks);
                    // A later source cue may restart a recording partway through this span.
                    var wave = owner.WaveformFor(clipLayer);
                    if (wave != null && !wave.Looping && next >= span.End)
                        latestClipStart = Math.Max(span.Start,
                            span.Start - offset + SequenceTick(wave.DurationSeconds) - 1);
                }
                if (Playing) owner.document.Pause();
                originalClip = proposedClip = span;
                clipRevision = owner.revisions.Presented;
                clipTrack = track;
                clipGrabTick = root;
                clipData = data;
                CollectSnapTargets(track, node, clipOrigin, false);
                return true;
            }

            // Project only the displayed rows once per grip. A child can have
            // several occurrences in the viewport when its parent loops.
            private void CollectSnapTargets(VisualElement track, LayerNode moving, long origin, bool movingKey)
            {
                snapTargets.Clear();
                if (!snapToItems || !(track.layout.width > 0)) return;
                long first = TrackTime(0), last = TrackTime(1);
                if (last <= first) return;
                float pixels = track.layout.width / (last - first);
                long stride = Math.Max(1, (long)Math.Ceiling(1 / pixels));
                list.Query<VisualElement>(className: "layer").ForEach(row =>
                {
                    if (row.userData is not LayerNode node || !row.worldBound.Overlaps(list.worldBound) ||
                        !owner.timelineData.TryGetValue(node.Info.Id, out var data)) return;
                    // In VR, both clips and spatial keys align to clip edges.
                    // A visible transform or opacity marker is not a snap target.
                    if (!SpatialTransformOrOpacityKeys && (!movingKey || node != moving) &&
                        (editingKeys || node == owner.ScopeNode && owner.IsRootScope))
                        ProjectLayerKeys(null, node, data, first, last, pixels,
                            editingKeys ? channel : KeyChannel.Action, origin);
                    if (node == owner.ScopeNode || (!movingKey && node == moving)) return;
                    for (long root = first; root <= last;)
                    {
                        bool visible = owner.MapToParentTime(node.Parent, root, out long local,
                            out long change, out bool frozen);
                        if (visible && !frozen)
                        {
                            bool active = ActiveClip(data, local, out var span, out long next);
                            long boundary = ProjectChange(root, local, next);
                            if (active)
                            {
                                long start = root - (local - span.Start);
                                if (start >= first && start >= origin) snapTargets.Add(start - origin);
                                if (boundary <= change && boundary <= last && boundary >= origin)
                                    snapTargets.Add(boundary - origin);
                            }
                            change = Math.Min(change, boundary);
                        }
                        if (change > last) break;
                        root = Math.Max(root + stride, change);
                    }
                });
                snapTargets.Sort();
            }

            private long SnapTimelineTick(long raw, long duration, long tolerance, long fallback)
            {
                long best = tolerance + 1;
                Match(raw, 0);
                if (duration > 0 && raw <= long.MaxValue - duration) Match(raw + duration, duration);
                return fallback;

                void Match(long edge, long offset)
                {
                    int index = snapTargets.BinarySearch(edge);
                    if (index < 0) index = ~index;
                    for (int i = Math.Max(0, index - 1); i <= index && i < snapTargets.Count; i++)
                    {
                        long candidate = snapTargets[i] - offset;
                        if (candidate < 0) continue;
                        long distance = Math.Abs(candidate - raw);
                        if (distance >= best) continue;
                        best = distance;
                        fallback = candidate;
                    }
                }
            }

            private void DragClip(float fraction)
            {
                long delta = TrackTime(fraction) - clipGrabTick;
                var span = originalClip;
                long anchor = clipHandle == ClipHandle.End ?
                    (span.End == long.MaxValue ? clipGrabTick - clipOrigin : span.End) : span.Start;
                double time = owner.SnapTime(Math.Max(0, (anchor + (double)delta) / SequenceTicksPerSecond));
                long tick = SequenceTick(time);
                if (snapTargets.Count > 0)
                {
                    long duration = clipHandle == ClipHandle.Body && span.End != long.MaxValue
                        ? span.End - span.Start : 0;
                    long tolerance = (long)(owner.timelineRange * SequenceTicksPerSecond * 6 /
                        Math.Max(1, clipTrack.layout.width));
                    tick = SnapTimelineTick(Math.Max(0, anchor + delta), duration, tolerance, tick);
                }
                long min = owner.snapKeys ? Math.Max(1, SequenceTicksPerSecond / owner.timelineFrameRate) : 1;
                // Ignore sub-pixel hand jitter, particularly on an open end.
                if (Math.Abs(delta) * clipTrack.layout.width < 2 * owner.timelineRange * SequenceTicksPerSecond)
                    proposedClip = span;
                else if (clipHandle == ClipHandle.End)
                    proposedClip = new ClipSpan(span.Start, Math.Max(span.Start + min, tick));
                else if (clipHandle == ClipHandle.Start)
                    proposedClip = new ClipSpan(Math.Max(earliestClipStart,
                        Math.Min(latestClipStart, Math.Min(Math.Max(0, span.End - min), tick))), span.End);
                else
                    proposedClip = new ClipSpan(tick, span.End == long.MaxValue ? span.End : span.End - span.Start + tick);
                long target = clipHandle == ClipHandle.End ? proposedClip.End : proposedClip.Start;
                if (target != long.MaxValue)
                    clock.text = $"{(clipHandle == ClipHandle.Body ? "Move" : "Trim")} to F{FrameAt((target + clipOrigin) / (double)SequenceTicksPerSecond)}";
                clipTrack.MarkDirtyRepaint();
            }

            private void FinishClip(VisualElement track, bool commit)
            {
                if (track != clipTrack) return;
                clipTrack = null;
                lastFrame = -1;
                track.MarkDirtyRepaint();
                int layer = clipLayer;
                if (!commit || !Ready || owner.selected != layer ||
                    track.parent?.userData is not LayerNode row || row.Info.Id != layer ||
                    !owner.treeNodes.TryGetValue(layer, out var node) || Locked(node) ||
                    !owner.timelineData.TryGetValue(layer, out var data) || data != clipData ||
                    originalClip.Start == proposedClip.Start && originalClip.End == proposedClip.End) return;
                owner.Submit(clipHandle == ClipHandle.Body ? "Move clip" : "Trim clip", () =>
                {
                    owner.RecordTimelineBefore(layer, ClipProperty);
                    var before = owner.historyRecording.Before;
                    if (before.Revision != clipRevision) throw new InvalidOperationException("The timeline changed during the drag.");
                    var after = PlanClip(before.Keys, originalClip, proposedClip, clipHandle,
                        HasClipPlayback(node, data));
                    return owner.QueueClip(layer, before.Keys, after);
                });
                if (owner.pending != 0 || owner.awaitingCommit)
                {
                    clipStart = proposedClip.Start;
                    clipOccurrence = owner.IsRootScope ? clipOrigin + clipStart : -1;
                }
            }

            private static float PeakBetween(SoundWaveform wave, int channel, double first, double last)
            {
                int count = wave.BinCount;
                if (last <= 0 || (!wave.Looping && first >= count)) return 0;
                first = Math.Max(0, first);
                if (wave.Looping)
                {
                    double length = Math.Min(count, last - first);
                    first %= count;
                    last = first + length;
                }
                else last = Math.Min(last, count);

                float peak = 0;
                int stop = (int)Math.Ceiling(last);
                for (int bin = (int)first; bin < stop; ++bin)
                {
                    int index = (bin >= count ? bin - count : bin) * wave.Channels + channel;
                    peak = Mathf.Max(peak, wave.Peaks[index]);
                }
                return peak;
            }

            private static void PaintSound(Painter2D pen, SoundWaveform wave, TimelineData data,
                long local, long clipStartTick, float left, float right, float pixels)
            {
                if (wave == null || right <= left) return;
                double binsPerTick = wave.BinCount / (wave.DurationSeconds * SequenceTicksPerSecond);
                float height = 18f / wave.Channels;
                pen.lineWidth = 1.6f;
                pen.strokeColor = new Color32(255, 231, 183, 255);
                bool hasPeaks = false;
                // Each column covers an interval so short transients survive zooming out.
                long nextOffset = long.MinValue, offset = 0;
                for (float x = left; x < right; x += 2f)
                {
                    double elapsed = (x - left) / (double)pixels;
                    // Extending a trimmed start uses the original boundary's offset.
                    long tick = Math.Max(clipStartTick, local + (long)elapsed);
                    if (tick >= nextOffset)
                        offset = SequenceKeyAt(data, 8, tick, out var key, out nextOffset) ? key.ticks : 0;
                    double first = (local - clipStartTick + elapsed + offset) * binsPerTick;
                    float column = Math.Min(2f, right - x);
                    double last = first + column / pixels * binsPerTick;
                    for (int c = 0; c < wave.Channels; ++c)
                    {
                        float peak = PeakBetween(wave, c, first, last);
                        if (peak <= 0) continue;
                        if (!hasPeaks) { pen.BeginPath(); hasPeaks = true; }
                        float y = 12f + height * (c + 0.5f);
                        float extent = Mathf.Max(0.5f, peak * (height - 1f) * 0.5f);
                        pen.MoveTo(new Vector2(x + column * 0.5f, y - extent));
                        pen.LineTo(new Vector2(x + column * 0.5f, y + extent));
                    }
                }
                if (hasPeaks) pen.Stroke();
            }

            private void PaintClips(Painter2D pen, LayerNode node, TimelineData data, long start, long end, float pixels)
            {
                if (node.Info.Id == owner.timelineScope) return;
                bool group = IsLayerGroup(node);
                float width = (end - start) * pixels;
                long stride = Math.Max(1, (long)Math.Ceiling(1 / pixels));
                for (long root = start; root < end;)
                {
                    bool parent = owner.MapToParentTime(node.Parent, root, out long local, out long change, out bool frozen);
                    bool active = ActiveClip(data, local, out var span, out long next);
                    if (parent && !frozen) change = Math.Min(change, ProjectChange(root, local, next));
                    long phase = 0;
                    if (parent && active && group && data.IsTimeline)
                    {
                        // Use the same clock as the child drawings so dividers follow
                        // offsets, repeated cycles and the held tail of finite playback.
                        owner.MapToParentTime(node, root, out phase, out long cycleEnd, out frozen);
                        change = Math.Min(change, cycleEnd);
                    }
                    long right = Math.Min(end, Math.Max(root + stride, change));
                    if (parent && active)
                    {
                        float leftX = (root - start) * pixels, rightX = (right - start) * pixels;
                        if (group)
                            PaintGroupTrack(pen, data, leftX, rightX, phase, pixels, frozen);
                        else if (data.Drawings.Length == 0)
                        {
                            pen.strokeColor = node.Info.Type switch
                            {
                                ImmDocument.LayerType.Group => new Color32(53, 136, 148, 255), // Camera
                                ImmDocument.LayerType.Picture => new Color32(123, 102, 170, 255),
                                ImmDocument.LayerType.Sound => new Color32(160, 112, 76, 255),
                                ImmDocument.LayerType.Model => new Color32(72, 126, 165, 255),
                                ImmDocument.LayerType.SpawnArea => new Color32(152, 89, 112, 255),
                                ImmDocument.LayerType.Paint => new Color32(46, 94, 93, 255),
                                _ => new Color32(87, 99, 121, 255)
                            };
                            pen.lineWidth = 20;
                            pen.BeginPath();
                            pen.MoveTo(new Vector2(leftX, 21));
                            pen.LineTo(new Vector2(rightX, 21));
                            pen.Stroke();
                            bool draggingHere = clipTrack != null && node.Info.Id == clipLayer &&
                                span.Start == originalClip.Start && root - local == clipOrigin;
                            if (!frozen && !draggingHere && node.Info.Type == ImmDocument.LayerType.Sound)
                                PaintSound(pen, owner.WaveformFor(node.Info.Id), data, local, span.Start, leftX, rightX, pixels);
                        }
                        bool selected = owner.selected == clipLayer && node.Info.Id == clipLayer && span.Start == clipStart;
                        pen.strokeColor = selected ? new Color32(255, 208, 123, 255) : new Color32(104, 153, 197, 255);
                        pen.lineWidth = selected ? 3 : 1;
                        pen.BeginPath();
                        pen.MoveTo(new Vector2(leftX, 7));
                        pen.LineTo(new Vector2(rightX, 7));
                        pen.MoveTo(new Vector2(leftX, 35));
                        pen.LineTo(new Vector2(rightX, 35));
                        if (local == span.Start)
                        {
                            pen.MoveTo(new Vector2(leftX + 1, 7));
                            pen.LineTo(new Vector2(leftX + 1, 35));
                        }
                        if (right - root == span.End - local || selected && span.End == long.MaxValue && right == end)
                        {
                            pen.MoveTo(new Vector2(rightX - 1, 7));
                            pen.LineTo(new Vector2(rightX - 1, 35));
                        }
                        pen.Stroke();
                    }
                    root = right;
                }
                if (clipTrack == null || clipLayer != node.Info.Id) return;
                float x = Mathf.Clamp((proposedClip.Start + clipOrigin - start) * pixels, 0, width);
                float y = proposedClip.End == long.MaxValue ? width :
                    Mathf.Clamp((proposedClip.End + clipOrigin - start) * pixels, 0, width);
                pen.strokeColor = new Color32(255, 212, 127, 220);
                pen.lineWidth = 7;
                pen.BeginPath();
                pen.MoveTo(new Vector2(x, 21));
                pen.LineTo(new Vector2(y, 21));
                pen.Stroke();
                if (node.Info.Type == ImmDocument.LayerType.Sound && y > x)
                {
                    // A trim leaves the source clock fixed. A move translates it with the clip.
                    long move = clipHandle == ClipHandle.Body ? proposedClip.Start - originalClip.Start : 0;
                    long local = Math.Max(proposedClip.Start, start - clipOrigin) - move;
                    PaintSound(pen, owner.WaveformFor(clipLayer), data, local, originalClip.Start, x, y, pixels);
                }
            }
        }
    }
}
