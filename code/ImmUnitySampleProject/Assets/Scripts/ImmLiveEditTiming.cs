using System;
using UnityEngine.UIElements;
using ImmPlayer.Authoring;

namespace ImmPlayer
{
    public sealed partial class ImmLiveEditPanel
    {
        private (int layer, ulong drawing)? drawingSource;

        private void InsertFromSource(int slot, bool linked, ulong revision)
        {
            if (!drawingSource.HasValue) return;
            var source = drawingSource.Value;
            if (linked && source.layer != selected) return;
            Submit(linked ? "Insert linked drawing" : "Insert drawing copy", () =>
            {
                RecordTimelineBefore(selected, -1);
                var edit = historyRecording;
                if (edit.Before.Revision != revision)
                    throw new InvalidOperationException("Reopen Timing after editing the layer.");
                ulong drawing = linked ? source.drawing : CopyDrawing(source.drawing, revision, source.layer);
                var frames = edit.Before.Frames;
                var result = new ulong[frames.Length + 1];
                Array.Copy(frames, result, slot + 1);
                result[slot + 1] = drawing;
                Array.Copy(frames, slot + 1, result, slot + 2, frames.Length - slot - 1);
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
            private void BuildReuseRow(int layer, int slot, ulong drawing, ulong revision)
            {
                var row = Element(page, "bar");
                var label = new Label("Choose a source drawing, then insert it after another frame.")
                    { enableRichText = false };
                label.AddToClassList("file-path");
                row.Add(label);
                Control(row, "Set source", () =>
                {
                    owner.drawingSource = (layer, drawing);
                    ClosePage();
                    Notice($"Source slot {slot + 1}");
                });

                var source = owner.drawingSource;
                bool available = false;
                if (source.HasValue && owner.timelineData.TryGetValue(source.Value.layer, out var track))
                {
                    int index = Array.IndexOf(track.Drawings, source.Value.drawing);
                    if (index >= 0)
                    {
                        available = true;
                        string name = owner.treeNodes[source.Value.layer].Info.Name;
                        label.text = $"Source    {name}    /    slot {index + 1}";
                    }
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
                BuildReuseRow(layer, slot, frames[slot], revision);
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
