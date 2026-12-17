using System;
using System.Collections.Generic;
using UnityEngine.UIElements;
using ImmPlayer.Authoring;

namespace ImmPlayer
{
    public sealed partial class ImmLiveEditPanel
    {
        private (int layer, int first, ulong[] frames)? drawingSource;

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
            Submit(linked ? "Insert linked frames" : "Insert frame copies", () =>
            {
                RecordTimelineBefore(selected, -1);
                var edit = historyRecording;
                if (edit.Before.Revision != revision || SourceSlot() < 0)
                    throw new InvalidOperationException("Reopen Timing after editing the layer.");
                var frames = edit.Before.Frames;
                var result = new ulong[checked(frames.Length + source.frames.Length)];
                Array.Copy(frames, result, slot + 1);
                var copies = new Dictionary<ulong, ulong>();
                for (int i = 0; i < source.frames.Length; i++)
                {
                    ulong original = source.frames[i];
                    if (!linked && !copies.ContainsKey(original))
                        copies.Add(original, CopyDrawing(original, revision, source.layer));
                    result[slot + 1 + i] = linked ? original : copies[original];
                }
                Array.Copy(frames, slot + 1, result, slot + 1 + source.frames.Length, frames.Length - slot - 1);
                edit.OriginalSlot = slot;
                edit.ResultSlot = slot + 1;
                return ImmLiveDrawingEdits.SetFrameSequence(Doc, selected, result);
            });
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
                edit.OriginalSlot = slot;
                ulong[] result;
                if (doubleAll)
                {
                    result = new ulong[checked(source.Length * 2)];
                    for (int i = 0; i < source.Length; i++)
                        result[2 * i] = result[2 * i + 1] = source[i];
                    edit.ResultSlot = slot * 2;
                }
                else
                {
                    result = new ulong[checked(source.Length - (end - start) + length)];
                    Array.Copy(source, result, start);
                    Array.Fill(result, source[slot], start, length);
                    Array.Copy(source, end, result, start + length, source.Length - end);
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
                bool doubleAll = false;

                var top = Element(page, "bar");
                var title = new Label($"Timing    /    {owner.treeNodes[layer].Info.Name}    /    {track.FrameRate} fps")
                    { enableRichText = false };
                title.AddToClassList("title");
                title.AddToClassList("file-path");
                top.Add(title);
                Control(top, "Cancel", ClosePage);

                Button run = null, all = null, minus = null, apply = null;
                Label description = null, duration = null, summary = null;
                VisualElement presets = null, adjustment = null;
                var modes = Element(page, "bar");
                run = Control(modes, "This drawing", () => Choose(false));
                all = Control(modes, "Double all frames", () => Choose(true));
                Control(modes, "Edit frame block…", () => OpenFrameBlock(layer, slot, start, end - 1, revision));
                var deleteFrames = Control(modes, "Delete all frames", () =>
                {
                    if (!Ready || SelectionLocked) return;
                    ClosePage();
                    owner.EditBlock(layer, slot, 0, frames.Length - 1, revision, BlockEdit.Remove);
                });
                deleteFrames.tooltip = "Keep the first drawing as a static layer";
                deleteFrames.SetEnabled(frames.Length > 1);
                description = new Label();
                description.AddToClassList("timing-note");
                page.Add(description);
                presets = Element(page, "bar");
                presets.Add(new Label("Frames    "));
                foreach (int count in new[] { 1, 2, 3, 4, 6, 8, 12, 24 })
                    Control(presets, $"{count}", () => SetLength(count));
                adjustment = Element(page, "bar");
                minus = Control(adjustment, "− 1", () => SetLength(length - 1));
                duration = new Label();
                duration.AddToClassList("title");
                adjustment.Add(duration);
                Control(adjustment, "+ 1", () => SetLength(checked(length + 1)));

                var bottom = Element(page, "bar");
                summary = new Label();
                summary.AddToClassList("title");
                bottom.Add(summary);
                apply = Control(bottom, "Apply", () =>
                {
                    ClosePage();
                    owner.RetimeDrawing(layer, slot, start, end, length, doubleAll, revision);
                });
                apply.AddToClassList("primary");
                BuildReuseRow(layer, slot, revision);
                Choose(false);

                void Choose(bool entireLayer)
                {
                    doubleAll = entireLayer;
                    run.EnableInClassList("primary", !doubleAll);
                    all.EnableInClassList("primary", doubleAll);
                    presets.SetEnabled(!doubleAll);
                    adjustment.SetEnabled(!doubleAll);
                    description.text = doubleAll
                        ? "Every frame on this layer will last twice as long. Other layers and keys stay in place."
                        : $"Set the duration of slots {start + 1}–{end}. Later drawings on this layer shift to follow.";
                    SetLength(length);
                }

                void SetLength(int count)
                {
                    length = Math.Max(1, count);
                    minus.SetEnabled(length > 1);
                    int proposed = doubleAll ? 2 * (end - start) : length;
                    duration.text = $"{proposed} frames    /    {proposed / (double)track.FrameRate:0.###} s";
                    long total = doubleAll ? frames.LongLength * 2 : frames.LongLength - (end - start) + length;
                    summary.text = $"Layer length    {frames.Length} → {total} frames";
                    apply.SetEnabled(total != frames.Length && total <= int.MaxValue);
                }
            }
        }
    }
}
