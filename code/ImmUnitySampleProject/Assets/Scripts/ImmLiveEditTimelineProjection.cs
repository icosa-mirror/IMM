using System;
using System.Collections.Generic;
using UnityEngine;
using N = ImmPlayer.ImmLiveEditNative;

namespace ImmPlayer
{
    public sealed partial class ImmLiveEditPanel
    {
        private const long SequenceTicksPerSecond = 12600;

        private static long SequenceTick(double seconds)
        {
            if (double.IsNaN(seconds) || seconds <= 0) return 0;
            double ticks = Math.Round(seconds * SequenceTicksPerSecond, MidpointRounding.AwayFromZero);
            // double(long.MaxValue) is 2^63: reject that cast by saturating first.
            return double.IsInfinity(ticks) || ticks >= (double)long.MaxValue ? long.MaxValue : (long)ticks;
        }

        // Native tracks are ordered by time. Return the last key at/before the
        // sample and the next strictly later key, including when no key is active.
        private static bool SequenceKeyAt(TimelineData data, int property, long tick,
            out N.Key key, out long next)
        {
            key = default;
            next = long.MaxValue;
            if (!data.Keys.TryGetValue(property, out N.Key[] keys) || keys.Length == 0) return false;
            int low = FirstKeyAfter(keys, tick);
            if (low < keys.Length) next = SequenceTick(keys[low].seconds);
            if (low == 0) return false;
            key = keys[low - 1];
            return true;
        }

        private static int FirstKeyAfter(N.Key[] keys, long tick)
        {
            int low = 0, high = keys.Length;
            while (low < high)
            {
                int middle = low + (high - low) / 2;
                if (SequenceTick(keys[middle].seconds) <= tick) low = middle + 1;
                else high = middle;
            }
            return low;
        }

        private enum ExposurePhase { FirstPass, Repeat, Tail }

        private bool TrySampleSequence(LayerNode node, TimelineData data, long tick,
            out int slot, out bool held, out long nextChange) =>
            SampleExposure(node, data, tick, out slot, out held, out nextChange, out _);

        private bool SampleExposure(LayerNode node, TimelineData data, long tick,
            out int slot, out bool held, out long nextChange, out ExposurePhase phase)
        {
            return SampleExposure(node, data, tick, out slot, out held, out nextChange, out phase, out _, out _);
        }

        private bool SampleExposure(LayerNode node, TimelineData data, long tick,
            out int slot, out bool held, out long nextChange, out ExposurePhase phase, out bool repeated, out bool openHold)
        {
            openHold = repeated = false;
            phase = ExposurePhase.FirstPass;
            slot = -1;
            held = false;
            nextChange = long.MaxValue;
            if (node == null || data == null || tick < 0 || data.Drawings.Length == 0) return false;
            if (!MapToParentTime(node.Parent, tick, out long localTick, out nextChange, out bool frozen,
                out long parentRepeat)) return false;
            bool result = SampleDrawing(data, localTick, out slot, out held, out long nextLocal, out phase, out openHold);
            // Previous still returns to the authored pass from a parent's final hold.
            repeated = parentRepeat > 0 || (!frozen && phase == ExposurePhase.Repeat);
            if (!frozen) nextChange = Math.Min(nextChange, ProjectChange(tick, localTick, nextLocal));
            else { held = true; phase = ExposurePhase.Tail; openHold = false; }
            return result;
        }

        private static long ProjectChange(long root, long local, long next)
        {
            if (next == long.MaxValue || next <= local || next - local > long.MaxValue - root) return long.MaxValue;
            return root + (next - local);
        }

        // Walk from the active timeline down to the drawing. Each sequence starts
        // a local clock. Report the next change in the original ruler coordinates.
        private bool MapToParentTime(LayerNode node, long root, out long tick, out long next, out bool frozen,
            bool beforeRepeat = false)
            => MapToParentTime(node, root, out tick, out next, out frozen, out _, out _, beforeRepeat);

        private bool MapToParentTime(LayerNode node, long root, out long tick, out long next, out bool frozen,
            out long repeatOffset, bool beforeRepeat = false, int? scopeId = null)
            => MapToParentTime(node, root, out tick, out next, out frozen, out repeatOffset, out _, beforeRepeat, scopeId);

        private bool MapToParentTime(LayerNode node, long root, out long tick, out long next, out bool frozen,
            out long repeatOffset, out long sampleRoot, bool beforeRepeat = false, int? scopeId = null)
        {
            sampleRoot = root;
            repeatOffset = 0;
            tick = root;
            next = long.MaxValue;
            frozen = false;
            if (node == null || !timelineData.TryGetValue(node.Info.Id, out var data)) return false;
            bool boundary = node.Info.Id == (scopeId ?? timelineScope);
            if (boundary)
            {
                long end = SequenceTick(data.Duration);
                if (end > 0 && tick > end) return false;
                if (end > 0 && end < long.MaxValue) next = end + 1;
                if (node.Parent != null) return true;
            }
            else if (!MapToParentTime(node.Parent, root, out tick, out next, out frozen, out repeatOffset,
                out sampleRoot, scopeId: scopeId)) return false;

            bool active = SequenceKeyAt(data, 0, tick, out var visibility, out long change);
            if (!frozen) next = Math.Min(next, ProjectChange(root, tick, change));
            bool keyed = data.Keys.TryGetValue(0, out var keys) && keys.Length != 0;
            if (keyed ? !active || visibility.boolean == 0 : !data.CanonicalVisible) return false;
            if (boundary || !data.IsTimeline) return true;

            long offset = SequenceKeyAt(data, 8, tick, out var offsetKey, out long nextOffset) ? offsetKey.ticks : 0;
            uint repeat = SequenceKeyAt(data, 7, tick, out var loop, out long nextLoop)
                ? loop.boolean != 0 ? 0u : 1u : data.Repeat;
            if (!frozen) next = Math.Min(next, ProjectChange(root, tick, Math.Min(nextOffset, nextLoop)));
            long elapsed = tick - SequenceTick(visibility.seconds);
            if (offset < 0 || elapsed > long.MaxValue - offset) return false;
            tick = elapsed + offset;
            // A new loop endpoint uses this clip's elapsed time. Ancestors still wrap normally.
            if (beforeRepeat) return true;
            long duration = SequenceTick(data.Duration);
            if (duration == 0) return true;
            if (repeat != 0 && tick / duration >= repeat)
            {
                // sampleRoot stops at the end of the last pass. Count only the
                // preceding passes when mapping that endpoint to the first one.
                repeatOffset += duration * (repeat - 1);
                if (sampleRoot >= 0) sampleRoot -= tick - duration * repeat;
                tick = duration;
                frozen = true;
                return true;
            }
            repeatOffset += tick - tick % duration;
            tick %= duration;
            if (!frozen) next = Math.Min(next, ProjectChange(root, tick, duration));
            return true;
        }

        // Playback clamps an open final hold to its last drawing. An insertion
        // needs the actual frame under the playhead, before that clamp.
        private int InsertionSlot(int layer, TimelineData data, int index)
        {
            if (index != data.Drawings.Length - 1 || !timelineClockValid ||
                !treeNodes.TryGetValue(layer, out var node) ||
                !MapToParentTime(node.Parent, SequenceTick(timelinePlayTime), out long tick, out _, out bool frozen) ||
                frozen || !SampleDrawing(data, tick, out _, out _, out _, out var phase) || phase != ExposurePhase.Tail ||
                !SequenceKeyAt(data, 0, tick, out var visible, out _)) return index;
            long offset = SequenceKeyAt(data, 8, tick, out var key, out _) ? key.ticks : 0;
            long elapsed = checked(tick - SequenceTick(visible.seconds) + offset);
            long slot = elapsed / (SequenceTicksPerSecond / data.FrameRate);
            if (slot >= 1_000_000)
                throw new InvalidOperationException("The playhead is beyond the one-million-frame sequence limit.");
            return Math.Max(index, (int)slot);
        }

        // Resolve a drawing key within the pass under the playhead. A finite
        // sequence holds its final drawing after its last complete pass.
        private static bool TryFocusDrawingTick(long now, long localNow, long start, long offset,
            long step, int count, int previousCount, uint repeat, int slot, out long target)
        {
            target = 0;
            if (count == 1) offset = 0; // Single drawings hold from the visibility key.
            if (offset < 0 || start > localNow || localNow - start > long.MaxValue - offset) return false;
            long elapsed = localNow - start + offset;
            long period = step * count;
            // Inserting or removing frames changes the period. Locate the pass
            // with the old table, then seek within the new one (also on undo).
            long cycle = count == 1 || previousCount == 1 ? 0 : elapsed / (step * previousCount);
            if (repeat != 0 && cycle >= repeat) cycle = repeat - 1;
            if (cycle > (long.MaxValue - slot * step) / period) return false;
            long delta = cycle * period + slot * step - elapsed;
            if (delta < start - localNow || delta < -now || delta > long.MaxValue - now) return false;
            target = now + delta;
            return true;
        }

        private static bool SampleDrawing(TimelineData data, long tick, out int slot, out bool held,
            out long nextChange, out ExposurePhase phase) =>
            SampleDrawing(data, tick, out slot, out held, out nextChange, out phase, out _);

        private static bool SampleDrawing(TimelineData data, long tick, out int slot, out bool held,
            out long nextChange, out ExposurePhase phase, out bool openHold)
        {
            openHold = false;
            phase = ExposurePhase.FirstPass;
            slot = -1;
            held = false;
            nextChange = long.MaxValue;
            bool activeVisibility = SequenceKeyAt(data, 0, tick, out N.Key visibleKey, out long visibilityNext);
            bool hasPaintVisibility = data.Keys.TryGetValue(0, out N.Key[] paintVisibility) && paintVisibility.Length > 0;
            bool activeOffset = SequenceKeyAt(data, 8, tick, out N.Key offsetKey, out long offsetNext);
            bool activeLoop = SequenceKeyAt(data, 7, tick, out N.Key loopKey, out long loopNext);
            nextChange = Math.Min(nextChange, Math.Min(visibilityNext, Math.Min(offsetNext, loopNext)));
            if (hasPaintVisibility ? !activeVisibility || visibleKey.boolean == 0 : !data.CanonicalVisible) return false;
            if (!hasPaintVisibility)
            {
                // Native keyless paint retains local time zero; Offset cannot
                // invent a visibility span or an advancing drawing clock.
                slot = 0; held = true;
                return true;
            }
            if (!activeVisibility || visibleKey.boolean == 0) return false;
            if (data.Drawings.Length == 1)
            {
                slot = 0;
                held = true;
                if (data.FrameRate > 0 && SequenceTicksPerSecond % data.FrameRate == 0)
                {
                    long boundary = SequenceTick(visibleKey.seconds) + SequenceTicksPerSecond / data.FrameRate;
                    if (tick >= boundary) phase = ExposurePhase.Tail;
                    else nextChange = Math.Min(nextChange, boundary);
                }
                return true;
            }
            if (data.FrameRate == 0 || SequenceTicksPerSecond % data.FrameRate != 0) return false;

            long start = SequenceTick(visibleKey.seconds);
            long offset = activeOffset ? offsetKey.ticks : 0;
            long elapsed = tick - start;
            if (elapsed > long.MaxValue - offset) return false;
            long local = elapsed + offset;
            long ticksPerFrame = SequenceTicksPerSecond / data.FrameRate;
            ulong frameNumber = (ulong)(local / ticksPerFrame);
            ulong count = (ulong)data.Drawings.Length;
            uint repeat = activeLoop ? (loopKey.boolean != 0 ? 0u : 1u) : data.Repeat;
            ulong cycle = frameNumber / count;
            bool clamped = repeat != 0 && cycle >= repeat;
            // Only a single non-looping pass exposes its last slot for deletion.
            // A completed finite repeat and a frozen parent are separate cases.
            openHold = clamped && repeat == 1;
            if (clamped) phase = ExposurePhase.Tail;
            else if (cycle > 0) phase = ExposurePhase.Repeat;
            slot = clamped ? data.Drawings.Length - 1 : (int)(frameNumber % count);
            held = clamped || (frameNumber > 0 && data.Drawings[slot] == data.Drawings[(int)((frameNumber - 1) % count)]);
            if (!clamped)
            {
                long step = ticksPerFrame - local % ticksPerFrame;
                long frameBoundary = tick > long.MaxValue - step ? long.MaxValue : tick + step;
                nextChange = Math.Min(nextChange, frameBoundary);
            }
            return true;
        }

        private struct ProjectedSequenceSegment
        {
            internal long Start, End;
            internal int Slot;
            internal bool Visible, Held;
        }

        private void DrawProjectedSequence(LayerNode node, TimelineData data, float y, float namesWidth, float tracksWidth)
        {
            if (Event.current.type != EventType.Repaint || data.Drawings.Length == 0 ||
                timelineRange <= 0 || tracksWidth <= 0) return;
            long start = SequenceTick(timelineStart), end = SequenceTick(timelineStart + timelineRange);
            if (timelineData.TryGetValue(timelineScope, out TimelineData scope) && scope.Duration > 0)
                end = Math.Min(end, SequenceTick(scope.Duration));
            if (end <= start) return;

            // Collect only a viewport-sized number of exact intervals. No work
            // is proportional to total document frames or repeat count.
            int budget = Math.Max(16, Math.Min(4096, (int)Math.Ceiling(tracksWidth / 3)));
            var segments = new List<ProjectedSequenceSegment>(Math.Min(budget, 128));
            long cursor = start;
            while (cursor < end && segments.Count < budget)
            {
                bool visible = TrySampleSequence(node, data, cursor, out int slot, out bool held, out long next);
                long right = Math.Min(end, next);
                if (right <= cursor) break;
                segments.Add(new ProjectedSequenceSegment { Start = cursor, End = right, Slot = slot, Visible = visible, Held = held });
                cursor = right;
            }
            if (cursor < end)
            {
                DrawDenseSequence(node, data, start, end, y, namesWidth, tracksWidth);
                return;
            }
            foreach (var segment in segments)
            {
                if (!segment.Visible) continue;
                float left = SequenceX(segment.Start, namesWidth, tracksWidth);
                float right = SequenceX(segment.End, namesWidth, tracksWidth);
                Fill(new Rect(left, y + 4, right - left, RowHeight - 8),
                    new Color(0.25f, segment.Held ? 0.44f : 0.57f, 0.65f));
                int previousSlot = -1;
                bool previousVisible = segment.Start > 0 && TrySampleSequence(node, data, segment.Start - 1,
                    out previousSlot, out _, out _);
                bool changesDrawing = !previousVisible || data.Drawings[previousSlot] != data.Drawings[segment.Slot];
                if (changesDrawing && right - left >= 3) Fill(new Rect(left + 1, y + 8, 3, 6), Color.white);
            }
        }

        private float SequenceX(long tick, float namesWidth, float tracksWidth) =>
            namesWidth + (float)((tick / (double)SequenceTicksPerSecond - timelineStart) / timelineRange) * tracksWidth;

        private static long SequenceBinTick(long start, long end, int index, int count)
        {
            long span = end - start;
            // Quotient/remainder avoids overflow from multiplying the full span.
            return start + (span / count) * index + ((span % count) * index) / count;
        }

        private void DrawDenseSequence(LayerNode node, TimelineData data, long start, long end,
            float y, float namesWidth, float tracksWidth)
        {
            int bins = Math.Max(1, Math.Min(4096, (int)Math.Ceiling(tracksWidth)));
            for (int index = 0; index < bins; ++index)
            {
                long a = SequenceBinTick(start, end, index, bins), b = SequenceBinTick(start, end, index + 1, bins);
                if (b <= a) continue;
                bool visible = TrySampleSequence(node, data, a, out _, out _, out long next);
                bool mixed = next < b;
                if (!visible && !mixed) continue;
                float left = SequenceX(a, namesWidth, tracksWidth), right = SequenceX(b, namesWidth, tracksWidth);
                // A hidden sample with an interior event is explicitly unknown
                // at this zoom, rather than a claim of a visible drawing.
                Color color = visible ? new Color(0.25f, mixed ? 0.43f : 0.57f, 0.65f) : new Color(0.35f, 0.35f, 0.39f);
                Fill(new Rect(left, y + 4, right - left, RowHeight - 8), color);
            }
            GUI.Label(new Rect(namesWidth + 6, y + 2, tracksWidth - 12, RowHeight - 4),
                new GUIContent("Aggregate · zoom for frames", "Dense frame or key changes are summarized. Selecting still samples the exact table slot."));
        }
    }
}
