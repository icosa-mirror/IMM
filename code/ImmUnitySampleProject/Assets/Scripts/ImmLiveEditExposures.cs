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
        private static int AdjacentDrawing(ulong[] frames, int slot, int direction)
        {
            for (int i = slot + direction; i >= 0 && i < frames.Length; i += direction)
                if (frames[i] != frames[slot]) return i;
            return -1;
        }

        private void FocusEditedSlot(int layer, int slot)
        {
            if (slot < 0 || artistPanel == null || selected != layer ||
                !treeNodes.TryGetValue(layer, out var node) || !timelineData.TryGetValue(layer, out var data) ||
                slot >= data.Drawings.Length || data.FrameRate == 0 || SequenceTicksPerSecond % data.FrameRate != 0) return;
            frame = slot.ToString(CultureInfo.InvariantCulture);
            long now = SequenceTick(timelinePlayTime);
            bool alreadyVisible = TrySampleSequence(node, data, now, out int active, out _, out _) && active == slot;
            if (SequenceKeyAt(data, 0, now, out var start, out _))
            {
                long offset = SequenceKeyAt(data, 8, now, out var key, out _) ? key.ticks : 0;
                long step = SequenceTicksPerSecond / data.FrameRate;
                long period = step * data.Drawings.Length;
                long target = SequenceTick(start.seconds) + (slot * step + period - offset % period) % period;
                if (TrySampleSequence(node, data, target, out int mapped, out _, out _) && mapped == slot)
                {
                    if (now != target) PauseAndSeekTimeline(target / (double)SequenceTicksPerSecond);
                    return;
                }
            }
            if (!alreadyVisible) artistPanel.Notice("Frame outside the active clip.");
        }

        private void TogglePaintLoop()
        {
            var data = timelineData[selected];
            long tick = SequenceTick(timelinePlayTime);
            if (SequenceKeyAt(data, 7, tick, out var key, out _))
            {
                if (!CanEditTimelineKey(selected, key)) { Log("This loop key is read-only."); return; }
                Submit("Toggle loop key", () =>
                {
                    RecordTimelineBefore(selected, 7);
                    key.boolean = key.boolean == 0 ? 1 : 0;
                    return N.ImmAuthoring_KeySet(Doc, selected, ref key);
                });
                return;
            }

            Submit("Toggle layer loop", () =>
            {
                RecordTimelineBefore(selected, -2);
                return N.ImmAuthoring_PaintSetMaxRepeatCount(Doc, selected, data.Repeat == 0 ? 1u : 0u);
            });
        }

        private void MakeFrameUnique(int index)
        {
            Submit("Make unique", () =>
            {
                RecordTimelineBefore(selected, -1);
                var before = historyRecording.Before;
                ulong source = before.Frames[index];
                if (Array.IndexOf(before.Frames, source) == Array.LastIndexOf(before.Frames, source))
                    throw new InvalidOperationException("This drawing is already independent.");

                ulong copy = CopyDrawing(source, before.Revision);
                return ImmLiveDrawingEdits.SetFrameDrawing(Doc, selected, index, copy);
            });
        }

        private ulong CopyDrawing(ulong source, ulong revision, int? sourceLayer = null)
        {
            int from = sourceLayer ?? selected;
            N.Check(ImmLiveDrawingEdits.GetDrawingInfo(Doc, from, source, revision, out var info));
            if (info.StrokeCount == 0) return ReserveBlankDrawing();
            var strokes = new ImmLiveDrawingEdits.Stroke[info.StrokeCount];
            for (int i = 0; i < strokes.Length; i++)
                N.Check(ImmLiveDrawingEdits.ReadStroke(Doc, from, source, revision, i, out strokes[i], out _));

            // Publish geometry and exposure mapping together. Redo reuses the same handle.
            N.Check(ImmLiveDrawingEdits.CreateDrawing(Doc, selected, out ulong copy));
            N.Check(ImmLiveDrawingEdits.SetDrawingGeometry(Doc, selected, copy, strokes,
                info.BiggestStroke, info.ColorSpace != 0, info.Flipped != 0));
            return copy;
        }

        private sealed partial class TimelinePanel
        {
            private VisualElement exposureBar;
            private Button blank, hold, duplicate, unique, loop, remove, undo, redo;
            private Button exposure;
            private TimelineData paintTrack;
            private readonly Dictionary<ulong, int> usage = new();
            private int shownSlot = -1;
            private int firstChange, lastChange;

            private void StepDrawing(int direction)
            {
                if (editingKeys) { SeekLayerKey(direction); return; }
                int slot = CurrentSlot();
                if (!Ready || slot < 0) return;
                var frames = owner.timelineData[owner.selected].Drawings;
                int target = AdjacentDrawing(frames, slot, direction);
                if (target < 0) return;
                // Land on the first exposure, even when stepping back over a long hold.
                while (target > 0 && frames[target - 1] == frames[target]) target--;
                owner.Run(() => owner.FocusEditedSlot(owner.selected, target));
            }
            private float noticeUntil;
            private Label feedback;
            private int displayedRate;
            private bool displayedDirty;

            private void UpdateFeedback()
            {
                if (Time.unscaledTime < noticeUntil) return;
                bool dirty = owner.revisions.Presented != owner.savedRevision;
                if (noticeUntil == 0 && displayedRate == owner.timelineFrameRate &&
                    displayedDirty == dirty && !string.IsNullOrEmpty(feedback.text)) return;
                noticeUntil = 0;
                displayedRate = owner.timelineFrameRate;
                displayedDirty = dirty;
                feedback.EnableInClassList("notice", false);
                string name = System.IO.Path.GetFileName(owner.file);
                feedback.text = $"{displayedRate} fps    /    {(dirty ? "Unsaved edits    /    " : "")}Source    {name}";
            }

            private bool frameStickHeld = true, frameClickHeld = true;
            private int shuttleDirection;
            private float nextShuttle;

            private void UpdateFrameStick(Vector2 axis, bool click, bool alternate, bool available)
            {
                bool play = click && !frameClickHeld;
                frameClickHeld = click;
                if (!available || page != null || ink.Count > 0 || !owner.timelineClockValid ||
                    owner.loading || owner.awaitingCommit || owner.pending != 0)
                {
                    frameStickHeld = true;
                    shuttleDirection = 0;
                    return;
                }
                if (play)
                {
                    frameStickHeld = true;
                    shuttleDirection = 0;
                    owner.Run(TogglePlayback);
                    return;
                }
                if (click || axis.sqrMagnitude < 0.25f * 0.25f)
                {
                    frameStickHeld = click;
                    shuttleDirection = 0;
                    return;
                }
                if (!alternate || axis.x * shuttleDirection < 0.6f) shuttleDirection = 0;
                if (!frameStickHeld && Mathf.Max(Mathf.Abs(axis.x), Mathf.Abs(axis.y)) >= 0.75f)
                {
                    frameStickHeld = true;
                    if (Mathf.Abs(axis.x) > Mathf.Abs(axis.y))
                    {
                        int direction = axis.x > 0 ? 1 : -1;
                        if (!alternate) { Step(direction); return; }
                        shuttleDirection = direction;
                        nextShuttle = 0;
                    }
                    else
                    {
                        if (editingKeys || rangeOpen) return;
                        if (!Ready || CurrentSlot() < 0) { Notice("Select an active paint frame."); return; }
                        FrameAction action = axis.y > 0
                            ? (alternate ? FrameAction.Duplicate : FrameAction.Blank)
                            : (alternate ? FrameAction.Remove : FrameAction.Hold);
                        if (action == FrameAction.Duplicate && !owner.canSavePaint) return;
                        owner.Run(() => EditFrame(index => owner.ChangeFrameTable(action)));
                    }
                }
                if (shuttleDirection != 0 && Time.unscaledTime >= nextShuttle &&
                    owner.timelineSeekRequest == 0 && !owner.queuedTimelineSeekTicks.HasValue)
                {
                    Step(shuttleDirection * Math.Max(1, owner.timelineFrameRate / 4));
                    nextShuttle = Time.unscaledTime + 0.1f;
                }
            }

            private void BuildExposureBar()
            {
                exposureBar = Element(panel, "bar");
                BuildKeyBar();
                frameTools = Element(exposureBar, "bar");
                frameTools.style.flexGrow = 1;
                exposure = Control(frameTools, "", OpenTiming);
                exposure.AddToClassList("title");
                exposure.AddToClassList("file-path");
                blank = Control(frameTools, "+ Blank", () => EditFrame(index => owner.ChangeFrameTable(FrameAction.Blank)));
                hold = Control(frameTools, "+ Hold", () => EditFrame(index => owner.ChangeFrameTable(FrameAction.Hold)));
                duplicate = Control(frameTools, "Duplicate", () => EditFrame(index => owner.ChangeFrameTable(FrameAction.Duplicate)));
                unique = Control(frameTools, "Make unique", () => EditFrame(owner.MakeFrameUnique));
                remove = Control(frameTools, "Remove", () => EditFrame(index => owner.ChangeFrameTable(FrameAction.Remove)));
                loop = Control(frameTools, "Loop", () => EditFrame(index => owner.TogglePaintLoop()));
                undo = Control(exposureBar, "Undo", () => owner.ReplayTimelineHistory(true));
                redo = Control(exposureBar, "Redo", () => owner.ReplayTimelineHistory(false));
            }

            internal void RefreshDocument()
            {
                RefreshRows();
                fullRange = MeasureTimeline();
                SetWindow(owner.timelineStart, owner.timelineRange);
                list.RefreshItems();
                displayedRate = -1;
            }

            internal void Notice(string message)
            {
                feedback.text = message;
                feedback.EnableInClassList("notice", true);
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
                if (!Ready || index < 0 || SelectionLocked) return;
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
                    paintTrack = track;
                    usage.Clear();
                    if (track != null && track.Drawings.Length > 0)
                    {
                        firstChange = AdjacentDrawing(track.Drawings, 0, 1);
                        lastChange = AdjacentDrawing(track.Drawings, track.Drawings.Length - 1, -1);
                    }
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
                bool locked = SelectionLocked;
                bool editable = ready && !locked && index >= 0 && owner.PreviewCanEditSelected;
                undo.SetEnabled(ready && owner.timelineUndo.Count > 0);
                redo.SetEnabled(ready && owner.timelineRedo.Count > 0);
                if (editingKeys) { UpdateKeyBar(track); return; }
                previousDrawing.SetEnabled(ready && firstChange >= 0 && index >= firstChange);
                nextDrawing.SetEnabled(ready && index >= 0 && index <= lastChange);
                blank.SetEnabled(editable);
                hold.SetEnabled(editable);
                duplicate.SetEnabled(editable && owner.canSavePaint);
                unique.SetEnabled(editable && links > 1 && owner.canSavePaint);
                remove.SetEnabled(editable && track.Drawings.Length > 1);
                loop.SetEnabled(editable && track.Drawings.Length > 1);
                bool looping = index >= 0 && (SequenceKeyAt(track, 7, SequenceTick(owner.timelinePlayTime),
                    out var key, out _) ? key.boolean != 0 : track.Repeat == 0);
                loop.EnableInClassList("primary", looping);

                if (!changed && shownSlot == index && !string.IsNullOrEmpty(exposure.text)) return;
                shownSlot = index;
                exposure.tooltip = "";
                exposure.text = locked ? "Layer locked" : index < 0 ? "Select a paint frame" :
                    $"Timing…   {index + 1}/{track.Drawings.Length}{(links > 1 ? $"   ×{links}" : "")}";
            }
        }
    }
}
