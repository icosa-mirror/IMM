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

        private void FocusEditedSlot(int layer, int slot, int? activeRow = null, bool seekStart = false,
            int previousCount = 0, long? editTick = null, bool firstPass = false)
        {
            if (slot < 0 || artistPanel == null || selected != (activeRow ?? layer) ||
                !treeNodes.TryGetValue(layer, out var node) || !timelineData.TryGetValue(layer, out var data) ||
                slot >= data.Drawings.Length || data.FrameRate == 0 || SequenceTicksPerSecond % data.FrameRate != 0) return;
            if (selected == layer) frame = slot.ToString(CultureInfo.InvariantCulture);
            long current = SequenceTick(timelinePlayTime);
            long now = editTick ?? current;
            // A hold split can keep the same frame, including in a later loop.
            if (previousCount <= 0) previousCount = data.Drawings.Length;
            if (!seekStart && SampleExposure(node, data, now, out int active, out _, out _, out var phase) &&
                active == slot && (previousCount == data.Drawings.Length || (!editTick.HasValue && phase == ExposurePhase.Tail)))
            {
                if (current != now) PauseAndSeekTimeline(now / (double)SequenceTicksPerSecond);
                return;
            }
            if (MapToParentTime(node.Parent, now, out long localNow, out _, out _, out long parentRepeat, out long sampleRoot) &&
                sampleRoot >= 0 && SequenceKeyAt(data, 0, localNow, out var start, out _))
            {
                long offset = SequenceKeyAt(data, 8, localNow, out var key, out _) ? key.ticks : 0;
                long step = SequenceTicksPerSecond / data.FrameRate;
                uint repeat = SequenceKeyAt(data, 7, localNow, out var loop, out _)
                    ? (loop.boolean != 0 ? 0u : 1u) : data.Repeat;
                if (firstPass)
                {
                    // Previous on a repeat seeks the authored drawing key.
                    if (parentRepeat > sampleRoot) return;
                    sampleRoot -= parentRepeat;
                    repeat = 1;
                }
                if (TryFocusDrawingTick(sampleRoot, localNow, SequenceTick(start.seconds), offset,
                        step, data.Drawings.Length, previousCount, repeat, slot, out long target) &&
                    TrySampleSequence(node, data, target, out int mapped, out _, out _) && mapped == slot)
                {
                    if (current != target) PauseAndSeekTimeline(target / (double)SequenceTicksPerSecond);
                    return;
                }
            }
            artistPanel.Notice("Frame outside the active clip.");
        }

        private void TogglePaintLoop()
        {
            var data = timelineData[selected];
            if (!treeNodes.TryGetValue(selected, out var node) ||
                !MapToParentTime(node.Parent, SequenceTick(timelinePlayTime), out long tick, out _, out _)) return;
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

                historyRecording.FrameOrigin = FrameEditOrigin();
                historyRecording.OriginalSlot = historyRecording.ResultSlot = index;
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

            return CreatePaintDrawing(selected, strokes, info.BiggestStroke, info.ColorSpace != 0, info.Flipped != 0);
        }

        // Publish geometry and exposure mapping together. Redo reuses the same handle.
        private ulong CreatePaintDrawing(int layer, ImmLiveDrawingEdits.Stroke[] strokes, float width, bool gamma, bool flipped)
        {
            if (boundProject != null)
                for (int i = 0; i < strokes.Length; ++i) strokes[i] = NewProjectStroke(strokes[i]);
            N.Check(ImmLiveDrawingEdits.CreateDrawing(Doc, layer, out ulong copy));
            N.Check(ImmLiveDrawingEdits.SetDrawingGeometry(Doc, layer, copy, strokes, width, gamma, flipped));
            return copy;
        }

        private const int GroupTimingProperty = -9;

        private sealed partial class TimelinePanel
        {
            private VisualElement groupTools;
            private Button sequenceToggle, sequenceLoop, sequenceBake;
            private Label sequenceStatus;

            private void EditSequence(bool changeLoop)
            {
                int layer = owner.selected;
                if (!Ready || SelectionLocked || !owner.timelineClockValid ||
                    !owner.treeNodes.TryGetValue(layer, out var node) || node.Parent == null ||
                    !IsLayerGroup(node) ||
                    !owner.timelineData.TryGetValue(layer, out var data)) return;
                if (Playing) owner.document.Pause();
                bool enabled = changeLoop || !data.IsTimeline;
                bool loop = changeLoop && data.IsTimeline && !(data.Duration > 0 && data.Repeat == 0);
                long duration = 0;
                if (loop && (!owner.MapToParentTime(node, PlayheadTick, out duration,
                        out _, out bool frozen, beforeRepeat: true) || frozen))
                { Notice("Move the playhead inside the sequence clip"); return; }
                if (loop && duration <= 0) { Notice("Move the playhead to the loop end"); return; }
                string action = changeLoop ? loop ? "Set sequence loop" : "Clear sequence loop" :
                    enabled ? "Convert to sequence" : "Convert to group";
                owner.Submit(action, () =>
                {
                    owner.RecordTimelineBefore(layer, GroupTimingProperty);
                    return ImmLiveDrawingEdits.SetGroupTimeline(owner.Doc, layer, enabled, duration, loop ? 0u : 1u);
                });
                if (!owner.awaitingCommit && owner.pending == 0) Notice(owner.status);
            }

            private void UpdateGroupTools(TimelineData data, bool editable)
            {
                bool looping = data.Duration > 0 && data.Repeat == 0;
                sequenceToggle.SetEnabled(editable);
                sequenceToggle.EnableInClassList("primary", data.IsTimeline);
                sequenceLoop.style.display = data.IsTimeline ? DisplayStyle.Flex : DisplayStyle.None;
                sequenceLoop.SetEnabled(editable);
                sequenceLoop.EnableInClassList("primary", looping);
                sequenceBake.style.display = data.IsTimeline && looping ? DisplayStyle.Flex : DisplayStyle.None;
                sequenceBake.SetEnabled(editable && !Playing && owner.canSavePaint && owner.IsRootScope);
                sequenceStatus.text = !data.IsTimeline ? "Group" : looping ?
                    $"Loop every {data.Duration:0.###} s" : data.Duration > 0 ?
                    $"{data.Duration:0.###} s × {data.Repeat}" : "Set loop end at the playhead";
            }

            private VisualElement exposureBar, drawingBar;
            private Button blank, holdBefore, hold, duplicate, unique, loop, removeKey, remove, undo, redo;
            private Button exposure;
            private Button copyToFrame, copyToAll;
            private TimelineData paintTrack;
            private readonly Dictionary<ulong, int> usage = new();
            private int shownSlot = -1;
            private bool shownTail, shownLocked;
            private int lastChange;

            private void StepDrawing(int direction)
            {
                int slot = CurrentSlot(out bool tail, out bool repeated, out _);
                if (!Ready || slot < 0) return;
                var frames = owner.timelineData[owner.selected].Drawings;
                // From a hold the most recent key starts the current drawing.
                int target = direction < 0 ? (tail || repeated ? slot : slot - 1) : AdjacentDrawing(frames, slot, 1);
                if (target < 0) return;
                // Land on the first exposure, even when stepping back over a long hold.
                while (target > 0 && frames[target - 1] == frames[target]) target--;
                owner.Run(() => owner.FocusEditedSlot(owner.selected, target, seekStart: true, firstPass: direction < 0 && repeated));
            }
            private readonly Button rateLabel;
            private bool rateUnavailable, hasPaint;
            private bool CanChangeRate => Ready && hasPaint && !Playing && !rateUnavailable &&
                !recordingPose && opacityLayer < 0 && transformLayer < 0;

            private void ChangeRate(int direction)
            {
                if (!CanChangeRate) return;
                int fps = owner.timelineFrameRate;
                do
                {
                    fps += direction;
                    if (fps < 1 || fps >= 512) return;
                } while (SequenceTicksPerSecond % fps != 0);

                owner.Submit($"Set all paint layers to {fps} fps", () =>
                {
                    owner.RecordTimelineBefore(owner.selected, FrameRateProperty);
                    var ids = owner.historyRecording.RateLayers;
                    var rates = new uint[ids.Length];
                    Array.Fill(rates, (uint)fps);
                    try { return N.ImmAuthoring_PaintSetFrameRates(owner.Doc, ids, rates, (uint)ids.Length); }
                    catch (EntryPointNotFoundException)
                    {
                        rateUnavailable = true;
                        Notice("Changing FPS requires an updated IMM plugin.");
                        throw new InvalidOperationException(feedback.text);
                    }
                });
            }

            private float noticeUntil;
            private Label feedback;
            private int displayedRate;
            private bool displayedDirty;

            private void UpdateFeedback()
            {
                rateLabel.SetEnabled(hasPaint && !Playing && !rateUnavailable);
                if (displayedRate != owner.timelineFrameRate)
                {
                    displayedRate = owner.timelineFrameRate;
                    rateLabel.text = $"{displayedRate} fps";
                    lastFrame = -1;
                }
                if (Time.unscaledTime < noticeUntil) return;
                bool dirty = owner.HasUnsavedEdits;
                if (noticeUntil == 0 && displayedDirty == dirty && !string.IsNullOrEmpty(feedback.text)) return;
                noticeUntil = 0;
                displayedDirty = dirty;
                feedback.EnableInClassList("notice", false);
                string name = System.IO.Path.GetFileName(owner.file);
                feedback.text = $"{(dirty ? "Unsaved edits    /    " : "")}Source    {name}";
            }

            private const float FrameStickThreshold = 0.85f;
            private bool frameStickHeld = true, frameClickHeld = true;
            private int shuttleDirection;
            private bool fastShuttle;
            private float nextShuttle;
            private TimelineEdit repeatingFrame;
            private FrameAction repeatAction;

            // Showing transform or opacity keys does not change what the panel
            // stick edits. Only a gesture already using the drawing blocks it.
            private bool FrameInsertionBlocked => sweeping || rangeOpen || recordingPose || opacityLayer >= 0 ||
                draggedTrack != null || clipTrack != null || selectionGrip != null || layerGrip != null ||
                pointTargets.Count > 0;

            private void ResetFrameStick()
            {
                repeatingFrame = null;
                shuttleDirection = 0;
                frameStickHeld = frameClickHeld = true;
            }

            private void UpdateFrameStick(Vector2 axis, bool click, bool alternate, bool available)
            {
                // Mode changes latch both inputs until the stick and click are released.
                if (layersOnly) return;
                bool play = click && !frameClickHeld;
                frameClickHeld = click;
                if (repeatingFrame != null)
                {
                    int sign = repeatAction == FrameAction.Blank ? 1 : -1;
                    if (!available || click || alternate || page != null || FrameInsertionBlocked ||
                        ink.Count > 0 || owner.loading || !owner.timelineClockValid || owner.selected != repeatingFrame.Layer ||
                        axis.y * sign < FrameStickThreshold || Mathf.Abs(axis.x) >= Mathf.Abs(axis.y))
                        repeatingFrame = null;
                    else
                    {
                        // Wait for both the drawing table and the seek to its new slot.
                        if (!Ready || Time.unscaledTime < nextShuttle) return;
                        var last = repeatingFrame;
                        repeatingFrame = null;
                        if (last.After?.Revision == owner.revisions.Presented && CurrentSlot() == last.ResultSlot &&
                            !Playing && !SelectionLocked)
                            InsertFromStick(repeatAction, 0.1f);
                        return;
                    }
                }
                if (!available || page != null || pendingLineRelease ||
                    (ink.Count > 0 && !DrawingLine && !(play && pass?.Released == true)) || !owner.timelineClockValid ||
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
                bool horizontal = Mathf.Abs(axis.x) > Mathf.Abs(axis.y);
                if (click || Mathf.Max(Mathf.Abs(axis.x), Mathf.Abs(axis.y)) < FrameStickThreshold)
                {
                    frameStickHeld = click;
                    shuttleDirection = 0;
                    return;
                }
                // A fast reversal can cross the centre between samples.
                if (horizontal && axis.x * shuttleDirection < 0 && alternate == fastShuttle)
                    frameStickHeld = false;
                if (alternate != fastShuttle || !horizontal) shuttleDirection = 0;
                if (!frameStickHeld)
                {
                    frameStickHeld = true;
                    if (horizontal)
                    {
                        shuttleDirection = axis.x > 0 ? 1 : -1;
                        fastShuttle = alternate;
                        if (!fastShuttle)
                        {
                            Step(shuttleDirection);
                            nextShuttle = Time.unscaledTime + 0.5f;
                            return;
                        }
                        nextShuttle = 0;
                    }
                    else
                    {
                        if (DrawingLine || FrameInsertionBlocked) return;
                        if (!Ready || CurrentSlot() < 0) { Notice("Select an active paint frame."); return; }
                        FrameAction action = axis.y > 0
                            ? (alternate ? FrameAction.Duplicate : FrameAction.Blank)
                            : (alternate ? FrameAction.Remove : FrameAction.Hold);
                        if (action == FrameAction.Duplicate && !owner.canSavePaint) return;
                        if (alternate) owner.Run(() => EditFrame(action));
                        else InsertFromStick(action, 0.5f);
                    }
                }
                if (shuttleDirection != 0 && Time.unscaledTime >= nextShuttle &&
                    owner.timelineSeekRequest == 0 && !owner.queuedTimelineSeekTicks.HasValue)
                {
                    int frames = fastShuttle ? Math.Max(1, owner.timelineFrameRate / 4) : 1;
                    Step(shuttleDirection * frames);
                    nextShuttle = Time.unscaledTime + 0.1f;
                }
            }

            private void InsertFromStick(FrameAction action, float delay)
            {
                owner.Run(() => EditFrame(action));
                repeatingFrame = owner.historyRecording;
                repeatAction = action;
                nextShuttle = Time.unscaledTime + delay;
            }

            private void BuildExposureBar()
            {
                drawingBar = Element(timelineBody, "bar");
                drawingBar.style.display = DisplayStyle.None;
                exposureBar = Element(timelineBody, "bar");
                BuildKeyBar();
                frameTools = Element(exposureBar, "bar");
                frameTools.AddToClassList("frame-tools");
                frameTools.style.flexGrow = 1;
                exposure = Control(frameTools, "", OpenTiming);
                exposure.AddToClassList("title");
                exposure.AddToClassList("file-path");
                blank = Control(frameTools, "+ Blank", () => EditFrame(FrameAction.Blank));
                holdBefore = Control(frameTools, "‹ Hold", () => EditFrame(FrameAction.HoldBefore));
                holdBefore.tooltip = "Insert a hold before this frame";
                hold = Control(frameTools, "Hold ›", () => EditFrame(FrameAction.Hold));
                hold.tooltip = "Insert a hold after this frame";
                duplicate = LayerButton("Duplicate drawing", LayerIcon.Duplicate,
                    () => EditFrame(FrameAction.Duplicate), frameTools);
                copyToFrame = Control(frameTools, "To frame", () => CopyToFrames(false));
                copyToFrame.tooltip = "Copy selected strokes to the drawing at the playhead";
                copyToAll = Control(frameTools, "To all", () => CopyToFrames(true));
                copyToAll.tooltip = "Copy selected strokes to every other drawing on this layer";
                unique = Control(frameTools, "Unique", () => EditFrame((index, _) => owner.MakeFrameUnique(index), requiresStoredFrame: true));
                unique.tooltip = "Make this frame independent of the other frames using its drawing";
                removeKey = Control(frameTools, "− Key", () => EditFrame(FrameAction.RemoveKey));
                removeKey.tooltip = "Remove the drawing key without shortening the sequence";
                remove = Control(frameTools, "− Frame", () => EditFrame(FrameAction.Remove));
                remove.tooltip = "Remove one frame and shift later frames earlier";
                loop = Control(frameTools, "Loop", () => EditFrame((_, _) => owner.TogglePaintLoop()));
                groupTools = Element(exposureBar, "bar");
                groupTools.style.flexGrow = 1;
                groupTools.style.display = DisplayStyle.None;
                sequenceToggle = Control(groupTools, "Sequence", () => EditSequence(false));
                sequenceLoop = Control(groupTools, "Loop", () => EditSequence(true));
                sequenceBake = Control(groupTools, "Bake", BakeSequence);
                sequenceBake.tooltip = "Bake one loop to editable paint frames";
                sequenceStatus = new Label();
                sequenceStatus.AddToClassList("title");
                groupTools.Add(sequenceStatus);
                BuildActionBar();
                undo = Control(exposureBar, "Undo", () => owner.ReplayTimelineHistory(true));
                redo = Control(exposureBar, "Redo", () => owner.ReplayTimelineHistory(false));
            }

            internal void RefreshDocument()
            {
                RefreshCameraLayers();
                if (noticeUntil == 0) feedback.text = "";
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

            private int CurrentSlot() => CurrentSlot(out _, out _, out _);

            private int CurrentSlot(out bool tail, out bool repeated, out bool openHold)
            {
                tail = repeated = openHold = false;
                if (!owner.timelineClockValid || !owner.treeNodes.TryGetValue(owner.selected, out var node) ||
                    !owner.timelineData.TryGetValue(owner.selected, out var data) || data.Drawings.Length == 0)
                    return -1;
                if (!owner.SampleExposure(node, data, SequenceTick(owner.timelinePlayTime), out int slot,
                    out _, out _, out var phase, out repeated, out openHold)) return -1;
                tail = phase == ExposurePhase.Tail;
                return slot;
            }

            private bool SeekingFrame => owner.queuedTimelineSeekTicks.HasValue || owner.timelineSeekRequest != 0;
            private bool Ready => !owner.loading && !owner.awaitingCommit && owner.pending == 0 &&
                !owner.TimelinePreviewActive && !SeekingFrame;

            private void EditFrame(FrameAction action) =>
                EditFrame((_, keepTime) => owner.ChangeFrameTable(action, atPlayhead: true, keepTime: keepTime),
                    deleting: action is FrameAction.Remove or FrameAction.RemoveKey);

            private static bool CanRemoveFrame(TimelineData track, bool tail, bool openHold) =>
                (!tail || openHold) && track.Drawings.Length > 1;

            private void EditFrame(Action<int, bool> edit, bool requiresStoredFrame = false, bool deleting = false)
            {
                int index = CurrentSlot(out bool tail, out _, out bool openHold);
                if (!Ready || index < 0 || SelectionLocked || (tail && requiresStoredFrame)) return;
                // ALT + stick down bypasses the toolbar, so check the same limits here.
                if (deleting && !CanRemoveFrame(owner.timelineData[owner.selected], tail, openHold)) return;
                owner.frame = index.ToString(CultureInfo.InvariantCulture);
                if (Playing) owner.document.Pause();
                edit(index, deleting && openHold);
                if (!owner.awaitingCommit && owner.pending == 0) Notice(owner.status);
            }

            private void LayoutDrawingBar(bool separate)
            {
                // The compact inspector only has room for one row.
                var parent = separate ? drawingBar : exposureBar;
                if (frameTools.parent == parent) return;
                drawingBar.style.display = separate ? DisplayStyle.Flex : DisplayStyle.None;
                if (separate)
                {
                    drawingBar.Add(frameTools);
                    drawingBar.Add(groupTools);
                }
                else
                {
                    int index = exposureBar.IndexOf(actionTools);
                    exposureBar.Insert(index, frameTools);
                    exposureBar.Insert(index + 1, groupTools);
                }
            }

            private void UpdateExposureBar()
            {
                owner.timelineData.TryGetValue(owner.selected, out var track);
                bool changed = track != paintTrack;
                if (changed)
                {
                    paintTrack = track;
                    if (selectedKeyData != track) keySelection.Clear();
                    usage.Clear();
                    if (track != null && track.Drawings.Length > 0)
                    {
                        lastChange = AdjacentDrawing(track.Drawings, track.Drawings.Length - 1, -1);
                    }
                    if (track != null)
                        foreach (ulong drawing in track.Drawings)
                        {
                            usage.TryGetValue(drawing, out int count);
                            usage[drawing] = count + 1;
                        }
                }

                int index = CurrentSlot(out bool tail, out bool repeated, out bool openHold);
                int links = index >= 0 ? usage[track.Drawings[index]] : 0;
                bool ready = Ready;
                bool locked = SelectionLocked;
                bool editable = ready && !locked && index >= 0 && owner.PreviewCanEditSelected;
                undo.SetEnabled(ready && owner.timelineUndo.Count > 0);
                redo.SetEnabled(ready && owner.timelineRedo.Count > 0);
                bool group = track != null && owner.treeNodes.TryGetValue(owner.selected, out var node) &&
                    node.Parent != null && IsLayerGroup(node);
                bool separate = editingKeys && IsSpatial && !rangeOpen && (group || track?.Drawings.Length > 0);
                LayoutDrawingBar(separate);
                bool showTools = !rangeOpen && (!editingKeys || separate);
                groupTools.style.display = group && showTools ? DisplayStyle.Flex : DisplayStyle.None;
                bool root = RootActions && track != null;
                actionTools.style.display = root ? DisplayStyle.Flex : DisplayStyle.None;
                frameTools.style.display = !group && !root && showTools ? DisplayStyle.Flex : DisplayStyle.None;
                if (editingKeys)
                {
                    UpdateKeyBar(track);
                    if (!separate) return;
                    editable &= !FrameInsertionBlocked;
                }
                if (root)
                {
                    previousDrawing.SetEnabled(false);
                    nextDrawing.SetEnabled(false);
                    UpdateActionBar(track);
                    return;
                }
                if (group)
                {
                    if (!editingKeys)
                    {
                        previousDrawing.SetEnabled(false);
                        nextDrawing.SetEnabled(false);
                    }
                    if (!rangeOpen) UpdateGroupTools(track, ready && !locked && owner.timelineClockValid && !FrameInsertionBlocked);
                    return;
                }
                if (!editingKeys)
                {
                    previousDrawing.SetEnabled(ready && index >= 0 && (index > 0 || tail || repeated));
                    nextDrawing.SetEnabled(ready && index >= 0 && index <= lastChange);
                }
                exposure.SetEnabled(editable);
                blank.SetEnabled(editable);
                holdBefore.SetEnabled(editable);
                hold.SetEnabled(editable);
                duplicate.SetEnabled(editable && owner.canSavePaint);
                // A stroke selection can outlive the tool that created it.
                bool showCopy = IsSpatial && track?.Drawings.Length > 0;
                copyToFrame.style.display = copyToAll.style.display = showCopy ? DisplayStyle.Flex : DisplayStyle.None;
                bool pasteAll = UseFrameClipboard;
                string copyLabel = pasteAll ? "Paste all" : "To all";
                if (copyToAll.text != copyLabel)
                {
                    copyToAll.text = copyLabel;
                    copyToAll.tooltip = pasteAll ? "Paste copied strokes to other drawings on this layer"
                        : "Copy selected strokes to every other drawing on this layer";
                }
                bool canCopy = showCopy && editable && owner.canSavePaint;
                bool fromSelection = canCopy && selectedCount > 0 && SelectionCurrent();
                copyToFrame.SetEnabled(fromSelection);
                copyToAll.SetEnabled(canCopy && (selectedCount > 0
                    ? fromSelection && (usage.Count > 1 || selectedDrawings.Count > 1 || !selectedDrawings.ContainsKey(track.Drawings[index]))
                    : pasteAll && (usage.Count > 1 || clipboardLayer != owner.selected || clipboardDrawing != track.Drawings[index])));
                unique.SetEnabled(editable && !tail && links > 1 && owner.canSavePaint);
                bool canRemove = editable && CanRemoveFrame(track, tail, openHold);
                removeKey.SetEnabled(canRemove && index > 0 && !IsHeldFrame(track.Drawings, index));
                remove.SetEnabled(canRemove);
                bool canLoop = editable;
                bool looping = index >= 0 && track.Repeat == 0;
                if (index >= 0 && track.Keys.TryGetValue(7, out var loopKeys) && loopKeys.Length > 0 &&
                    owner.treeNodes.TryGetValue(owner.selected, out var paint) &&
                    owner.MapToParentTime(paint.Parent, SequenceTick(owner.timelinePlayTime), out long tick, out _, out _) &&
                    SequenceKeyAt(track, 7, tick, out var key, out _))
                {
                    looping = key.boolean != 0;
                    canLoop &= owner.CanEditTimelineKey(owner.selected, key);
                }
                loop.SetEnabled(canLoop);
                loop.EnableInClassList("primary", looping);

                if (!changed && shownSlot == index && shownTail == tail && shownLocked == locked &&
                    !string.IsNullOrEmpty(exposure.text)) return;
                shownLocked = locked;
                shownSlot = index;
                shownTail = tail;
                bool held = tail || (index >= 0 && IsHeldFrame(track.Drawings, index));
                blank.text = held ? "Blank" : "+ Blank";
                blank.tooltip = held ? "Start a blank drawing here and keep the remaining holds" :
                    "Insert a blank drawing after this frame";
                duplicate.tooltip = held ? "Start an independent copy here and keep the remaining holds" :
                    "Insert an independent copy after this frame";
                exposure.tooltip = links > 1 ? $"Editing this drawing changes all {links} frames that use it" : "Edit drawing timing";
                exposure.text = locked ? "Layer locked" : index < 0 ? "Select a paint frame" :
                    tail ? "Timing…   Hold" :
                    $"Timing…   {(held ? "Hold" : "Key")} {index + 1}/{track.Drawings.Length}{(links > 1 ? $"   ×{links}" : "")}";
            }
        }
    }
}
