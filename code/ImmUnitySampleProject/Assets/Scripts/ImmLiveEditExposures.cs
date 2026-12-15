using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using UnityEngine.UIElements;
using ImmPlayer.Authoring;
using N = ImmPlayer.ImmLiveEditNative;

namespace ImmPlayer
{
    public sealed partial class ImmLiveEditPanel
    {
        private void MakeFrameUnique(int index)
        {
            Submit("Make unique", () =>
            {
                RecordTimelineBefore(selected, -1);
                var before = historyRecording.Before;
                ulong source = before.Frames[index];
                if (Array.IndexOf(before.Frames, source) == Array.LastIndexOf(before.Frames, source))
                    throw new InvalidOperationException("This drawing is already independent.");

                N.Check(ImmLiveDrawingEdits.GetDrawingInfo(Doc, selected, source, before.Revision, out var info));
                if (info.StrokeCount == 0)
                    throw new InvalidOperationException("Add a stroke before splitting a blank drawing.");
                var strokes = new ImmLiveDrawingEdits.Stroke[info.StrokeCount];
                for (int i = 0; i < strokes.Length; i++)
                    N.Check(ImmLiveDrawingEdits.ReadStroke(Doc, selected, source, before.Revision, i, out strokes[i], out _));

                // Publish the copy and this one remapping together. History stores the
                // frame handles, so redo can reuse the same drawing without copying again.
                N.Check(ImmLiveDrawingEdits.CreateDrawing(Doc, selected, out ulong copy));
                N.Check(ImmLiveDrawingEdits.SetDrawingGeometry(Doc, selected, copy, strokes,
                    info.BiggestStroke, info.ColorSpace != 0, info.Flipped != 0));
                return ImmLiveDrawingEdits.SetFrameDrawing(Doc, selected, index, copy);
            });
        }

        private sealed partial class TimelinePanel
        {
            private VisualElement exposureBar;
            private Button hold, unique, remove, undo, redo;
            private Label exposure;
            private TimelineData paintTrack;
            private readonly Dictionary<ulong, int> usage = new();
            private int shownSlot = -1;
            private float noticeUntil;

            private void BuildExposureBar()
            {
                exposureBar = Element(panel, "bar");
                exposure = new Label();
                exposure.AddToClassList("title");
                exposure.AddToClassList("file-path");
                exposureBar.Add(exposure);
                hold = Control(exposureBar, "+ Hold", () => EditFrame(index => owner.ChangeFrameTable(true)));
                unique = Control(exposureBar, "Make unique", () => EditFrame(owner.MakeFrameUnique));
                remove = Control(exposureBar, "Remove frame", () => EditFrame(index => owner.ChangeFrameTable(false)));
                undo = Control(exposureBar, "Undo", () => owner.ReplayTimelineHistory(true));
                redo = Control(exposureBar, "Redo", () => owner.ReplayTimelineHistory(false));
            }

            internal void RefreshDocument()
            {
                RefreshRows();
                fullRange = MeasureTimeline();
                SetWindow(owner.timelineStart, owner.timelineRange);
                list.RefreshItems();
                noticeUntil = 0;
            }

            internal void Notice(string message)
            {
                exposure.text = message;
                exposure.tooltip = message;
                noticeUntil = Time.unscaledTime + 3;
            }

            private int CurrentSlot()
            {
                if (!owner.timelineClockValid || !owner.treeNodes.TryGetValue(owner.selected, out var node) ||
                    !owner.timelineData.TryGetValue(owner.selected, out var data) || data.Drawings.Length == 0)
                    return -1;
                return owner.TrySampleSequence(node, data, SequenceTick(owner.timelinePlayTime), out int slot,
                    out _, out _) ? slot : -1;
            }

            private bool Ready => !owner.loading && !owner.awaitingCommit && owner.pending == 0 &&
                !owner.TimelinePreviewActive && !owner.queuedTimelineSeekTicks.HasValue && owner.timelineSeekRequest == 0;

            private void EditFrame(Action<int> edit)
            {
                int index = CurrentSlot();
                if (!Ready || index < 0) return;
                owner.frame = index.ToString(CultureInfo.InvariantCulture);
                if (Playing) owner.document.Pause();
                edit(index);
                if (!owner.awaitingCommit && owner.pending == 0) Notice(owner.status);
            }

            private void UpdateExposureBar()
            {
                owner.timelineData.TryGetValue(owner.selected, out var track);
                bool changed = track != paintTrack;
                if (changed)
                {
                    noticeUntil = 0;
                    paintTrack = track;
                    usage.Clear();
                    if (track != null)
                        foreach (ulong drawing in track.Drawings)
                        {
                            usage.TryGetValue(drawing, out int count);
                            usage[drawing] = count + 1;
                        }
                }

                int index = CurrentSlot();
                int links = index >= 0 ? usage[track.Drawings[index]] : 0;
                bool ready = Ready;
                bool editable = ready && index >= 0 && owner.PreviewCanEditSelected;
                hold.SetEnabled(editable);
                unique.SetEnabled(editable && links > 1 && owner.canSavePaint);
                remove.SetEnabled(editable && track.Drawings.Length > 1);
                undo.SetEnabled(ready && owner.timelineUndo.Count > 0);
                redo.SetEnabled(ready && owner.timelineRedo.Count > 0);

                if (noticeUntil > Time.unscaledTime) return;
                if (!changed && shownSlot == index && noticeUntil == 0 && !string.IsNullOrEmpty(exposure.text)) return;
                noticeUntil = 0;
                shownSlot = index;
                exposure.tooltip = "";
                exposure.text = index < 0 ? "Select an active paint frame" :
                    $"Frame {index + 1} of {track.Drawings.Length}   /   {(links > 1 ? $"Linked ×{links}" : "Independent")}";
            }
        }
    }
}
