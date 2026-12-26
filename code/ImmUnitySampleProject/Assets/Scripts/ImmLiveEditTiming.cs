using System;
using System.Collections.Generic;
using UnityEngine.UIElements;
using ImmPlayer.Authoring;

namespace ImmPlayer
{
    public sealed partial class ImmLiveEditPanel
    {
        private (int layer, int first, ulong[] frames)? drawingSource;
        private Action<ulong> continueDrawingCopy;

        private int SourceSlot()
        {
            if (!drawingSource.HasValue) return -1;
            var source = drawingSource.Value;
            if (!timelineData.TryGetValue(source.layer, out var track)) return -1;
            // Keep the chosen occurrence inside a hold. Earlier inserts can shift the block.
            var current = track.Drawings.AsSpan();
            if (source.first <= current.Length - source.frames.Length &&
                current.Slice(source.first, source.frames.Length).SequenceEqual(source.frames))
                return source.first;
            return current.IndexOf(source.frames.AsSpan());
        }

        private void InsertFromSource(int slot, bool linked, ulong revision)
        {
            if (!drawingSource.HasValue) return;
            var source = drawingSource.Value;
            if (linked && source.layer != selected) return;
            int destination = selected;
            if (SourceSlot() < 0 || !timelineData.TryGetValue(destination, out var target) ||
                slot < 0 || slot >= target.Drawings.Length)
            {
                artistPanel?.Notice("The sequence changed. Reopen Timing.");
                return;
            }
            int start = InsertionSlot(destination, target, slot) + 1;
            if (Math.Max(target.Drawings.Length, start) + source.frames.Length > 1_000_000)
            {
                artistPanel?.Notice("The destination would exceed one million frames.");
                return;
            }
            CopyFrameSequence((source.layer, source.frames), (slot, start), linked, revision);
        }

        private static ulong[] MakeFrameGap(ulong[] frames, int start, int count)
        {
            var result = new ulong[checked(Math.Max(frames.Length, start) + count)];
            Array.Copy(frames, result, Math.Min(start, frames.Length));
            // Hold the last drawing through the playhead, or shift the remaining
            // exposures together so that their links stay intact.
            if (start > frames.Length) Array.Fill(result, frames[^1], frames.Length, start - frames.Length);
            else if (start < frames.Length) Array.Copy(frames, start, result, start + count, frames.Length - start);
            return result;
        }

        // A new layer replaces its placeholder frame. Timing inserts after the playhead.
        private void CopyFrameSequence((int layer, ulong[] frames) source, (int slot, int start)? after, bool linked, ulong revision,
            Action<ulong> completed = null, UnityEngine.Matrix4x4? layerMotion = null)
        {
            int destination = selected;
            // A deep copy may take several commits. Keep the position from the initial request.
            int start = after?.start ?? 0;
            var origin = FrameEditOrigin(extendedHold: after.HasValue && start > after.Value.slot + 1);
            var originals = new Queue<ulong>();
            var copies = new Dictionary<ulong, ulong>();
            if (!linked)
            {
                foreach (ulong handle in source.frames)
                    if (copies.TryAdd(handle, 0)) originals.Enqueue(handle);
            }
            InsertNext(revision);

            void InsertNext(ulong expected)
            {
                bool prepare = originals.Count > 1;
                string label = !after.HasValue ? "Duplicate paint layer" :
                    linked ? "Insert linked frames" : "Insert frame copies";
                if (copies.Count > 1)
                    artistPanel?.Notice($"Copy drawing {copies.Count - originals.Count + 1} of {copies.Count}");
                Submit(label, () =>
                {
                    if (selected != destination || HistoryRevisions().Presented != expected)
                        throw new InvalidOperationException("The destination changed. Reopen Timing.");
                    // Native creation accepts one new drawing per commit. Keep intermediate
                    // drawings off the timeline until the final sequence can be published.
                    if (prepare)
                    {
                        if (historyPresented != expected) ClearTimelineHistory();
                        CopyNext(expected);
                        continueDrawingCopy = InsertNext;
                        return 0;
                    }
                    return PublishSequence(expected);
                });
            }

            void CopyNext(ulong expected)
            {
                ulong handle = originals.Dequeue();
                copies[handle] = CopyDrawing(handle, expected, source.layer);
            }

            int PublishSequence(ulong expected)
            {
                // A child of a group copy is a new layer, not a separate frame edit to undo.
                if (completed != null)
                {
                    CopyNext(expected);
                    var sequence = Array.ConvertAll(source.frames, handle => copies[handle]);
                    continueDrawingCopy = completed;
                    return ImmLiveDrawingEdits.SetFrameSequence(Doc, destination, sequence);
                }
                // A standalone duplicate owns its new layer. Keep that layer intact
                // across undo so its linked handles and later edits survive redo.
                ulong retained = 0;
                bool retainLayer = !after.HasValue && SupportsPaintLayerHistory(source.layer) &&
                    ImmLiveEditNative.ImmAuthoring_GetPaintLayerHistoryBytes(Doc, source.layer, out retained) == 0 &&
                    retained <= HistoryByteLimit - 2 * sizeof(uint);
                if (retainLayer)
                {
                    RecordTimelineBefore(destination, AnimatedPaintProperty, passes: Array.Empty<DrawingPass>());
                    historyRecording.FallbackLayer = source.layer;
                    historyRecording.BatchBytes = (long)retained;
                }
                else RecordTimelineBefore(destination, -1);
                var edit = historyRecording;
                if (edit.Before.Revision != expected || (after.HasValue && SourceSlot() < 0))
                    throw new InvalidOperationException("Reopen Timing after editing the layer.");
                edit.LayerMotion = layerMotion;
                if (!linked) CopyNext(expected);
                var frames = after.HasValue ? edit.Before.Frames : Array.Empty<ulong>();
                var result = MakeFrameGap(frames, start, source.frames.Length);
                for (int i = 0; i < source.frames.Length; i++)
                {
                    ulong original = source.frames[i];
                    result[start + i] = linked ? original : copies[original];
                }
                if (after.HasValue)
                {
                    edit.FrameOrigin = origin;
                    edit.OriginalSlot = after.Value.slot;
                    edit.ResultSlot = start;
                }
                return ImmLiveDrawingEdits.SetFrameSequence(Doc, destination, result);
            }
        }

        private void RetimeDrawing(int layer, int slot, int start, int end, int length, bool doubleAll, ulong revision)
        {
            Submit(doubleAll ? "Double exposures" : "Change drawing duration", () =>
            {
                RecordTimelineBefore(layer, -1);
                var edit = historyRecording;
                if (edit.Before.Revision != revision)
                    throw new InvalidOperationException("Reopen Timing after editing the layer.");

                ulong[] source = edit.Before.Frames;
                ulong[] result;
                if (doubleAll)
                {
                    result = new ulong[checked(source.Length * 2)];
                    for (int i = 0; i < source.Length; i++)
                        result[2 * i] = result[2 * i + 1] = source[i];
                }
                else
                {
                    result = new ulong[checked(source.Length - (end - start) + length)];
                    Array.Copy(source, result, start);
                    Array.Fill(result, source[slot], start, length);
                    Array.Copy(source, end, result, start + length, source.Length - end);
                    edit.FrameOrigin = FrameEditOrigin();
                    edit.OriginalSlot = slot;
                    edit.ResultSlot = Math.Min(slot, start + length - 1);
                }
                return ImmLiveDrawingEdits.SetFrameSequence(Doc, layer, result);
            });
        }

        private sealed partial class TimelinePanel
        {
            private void SetFrameSource(int layer, int first, int last, ulong revision)
            {
                if (!Ready || owner.selected != layer || owner.revisions.Presented != revision) return;
                var frames = new ulong[last - first + 1];
                Array.Copy(owner.timelineData[layer].Drawings, first, frames, 0, frames.Length);
                owner.drawingSource = (layer, first, frames);
                ClosePage();
                Notice(first == last ? $"Source slot {first + 1}" : $"Source slots {first + 1}–{last + 1}");
            }

            private void BuildReuseRow(int layer, int slot, ulong revision)
            {
                var row = Element(page, "bar");
                var label = new Label("Set a source here or in Edit frame block, then insert after the playhead.")
                    { enableRichText = false };
                label.AddToClassList("file-path");
                row.Add(label);
                Control(row, "Set source", () => SetFrameSource(layer, slot, slot, revision));

                var source = owner.drawingSource;
                int index = owner.SourceSlot();
                bool available = index >= 0;
                if (source.HasValue)
                {
                    if (available)
                    {
                        string name = owner.treeNodes[source.Value.layer].Info.Name;
                        int count = source.Value.frames.Length;
                        label.text = count == 1 ? $"Source    {name}    /    slot {index + 1}" :
                            $"Source    {name}    /    slots {index + 1}–{index + count}";
                    }
                    else label.text = "Source frames changed. Set a new source.";
                }
                Control(row, "Insert link", () => Insert(true)).SetEnabled(available && source?.layer == layer);
                Control(row, "Insert copy", () => Insert(false)).SetEnabled(available && owner.canSavePaint);

                void Insert(bool linked)
                {
                    if (!Ready || SelectionLocked || layer != owner.selected) return;
                    ClosePage();
                    owner.InsertFromSource(slot, linked, revision);
                }
            }

            private void OpenTiming()
            {
                int slot = CurrentSlot();
                if (SelectionLocked || !Ready || slot < 0 || !owner.PreviewCanEditSelected || !BeginPage()) return;
                if (Playing) owner.document.Pause();
                int layer = owner.selected;
                ulong revision = owner.revisions.Presented;
                var track = owner.timelineData[layer];
                var frames = track.Drawings;
                int start = AdjacentDrawing(frames, slot, -1) + 1;
                int end = AdjacentDrawing(frames, slot, 1);
                if (end < 0) end = frames.Length;
                int length = end - start;

                var top = Element(page, "bar");
                var title = new Label($"Timing    /    {owner.treeNodes[layer].Info.Name}    /    {track.FrameRate} fps")
                    { enableRichText = false };
                title.AddToClassList("title");
                title.AddToClassList("file-path");
                top.Add(title);
                Control(top, "Cancel", ClosePage);

                Button minus = null, apply = null;
                Label duration = null, summary = null;
                var modes = Element(page, "bar");
                var twice = Control(modes, "Double all frames", () => Retime(true));
                twice.tooltip = "Hold each frame twice as long without moving the playhead";
                twice.SetEnabled(frames.Length <= int.MaxValue / 2);
                Control(modes, "Reverse all frames", () => WholeLayer(BlockEdit.Reverse)).SetEnabled(frames.Length > 1);
                Control(modes, "Edit frame block…", () => OpenFrameBlock(layer, slot, start, end - 1, revision));
                var deleteFrames = Control(modes, "Delete all frames", () => WholeLayer(BlockEdit.Remove));
                deleteFrames.tooltip = "Keep the first drawing as a static layer";
                deleteFrames.SetEnabled(frames.Length > 1);
                var description = new Label($"Set the duration of slots {start + 1}–{end}. Later drawings on this layer shift to follow.");
                description.AddToClassList("timing-note");
                page.Add(description);
                var presets = Element(page, "bar");
                presets.Add(new Label("Frames    "));
                foreach (int count in new[] { 1, 2, 3, 4, 6, 8, 12, 24 })
                    Control(presets, $"{count}", () => SetLength(count));
                var adjustment = Element(page, "bar");
                minus = Control(adjustment, "− 1", () => SetLength(length - 1));
                duration = new Label();
                duration.AddToClassList("title");
                adjustment.Add(duration);
                Control(adjustment, "+ 1", () => SetLength(checked(length + 1)));

                var bottom = Element(page, "bar");
                summary = new Label();
                summary.AddToClassList("title");
                bottom.Add(summary);
                apply = Control(bottom, "Apply", () => Retime(false));
                apply.AddToClassList("primary");
                BuildReuseRow(layer, slot, revision);
                SetLength(length);

                void Retime(bool doubleAll)
                {
                    if (!Ready || SelectionLocked) return;
                    ClosePage();
                    owner.RetimeDrawing(layer, slot, start, end, length, doubleAll, revision);
                }

                void WholeLayer(BlockEdit action)
                {
                    if (!Ready || SelectionLocked) return;
                    ClosePage();
                    owner.EditBlock(layer, slot, 0, frames.Length - 1, revision, action);
                }

                void SetLength(int count)
                {
                    length = Math.Max(1, count);
                    minus.SetEnabled(length > 1);
                    duration.text = $"{length} frames    /    {length / (double)track.FrameRate:0.###} s";
                    long total = frames.LongLength - (end - start) + length;
                    summary.text = $"Layer length    {frames.Length} → {total} frames";
                    apply.SetEnabled(total != frames.Length && total <= int.MaxValue);
                }
            }
        }
    }
}
