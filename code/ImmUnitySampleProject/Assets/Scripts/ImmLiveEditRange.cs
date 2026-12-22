using System;
using ImmPlayer.Authoring;
using UnityEngine;
using UnityEngine.UIElements;

namespace ImmPlayer
{
    public sealed partial class ImmLiveEditPanel
    {
        private sealed partial class TimelinePanel
        {
            // Exclusive end in native ticks. Changing the selected layer's frame rate
            // must not move a work range already set on the document timeline.
            private long rangeIn, rangeOut;
            private bool rangeOpen, loopRange;
            private Button rangeButton, rangeLoop;
            private Label rangeLabel;
            private VisualElement rangeBar, rangeBand;
            private Label inHandle, outHandle;
            private int rangeEdge;
            private long previewIn, previewOut, rangeGrabOffset;

            private void BuildRange()
            {
                if (owner.boundProject != null)
                {
                    var saved = owner.boundProject.ExportRange;
                    if (saved.Start >= 0 && saved.End > saved.Start)
                        (rangeIn, rangeOut) = saved;
                }
                rangeBand = Element(ruler, "work-range");
                rangeBand.pickingMode = PickingMode.Ignore;
                inHandle = Handle("[");
                outHandle = Handle("]");
                Label Handle(string text)
                {
                    var handle = new Label(text) { pickingMode = PickingMode.Ignore };
                    handle.AddToClassList("range-handle");
                    ruler.Add(handle);
                    return handle;
                }
                rangeBar = Element(exposureBar, "bar");
                rangeBar.AddToClassList("frame-tools");
                rangeBar.style.flexGrow = 1;
                rangeBar.style.display = DisplayStyle.None;
                rangeLabel = new Label();
                rangeLabel.AddToClassList("title");
                rangeBar.Add(rangeLabel);
                Control(rangeBar, "Set in", () => SetRange(PlayheadTick, rangeOut));
                Control(rangeBar, "Set out", () => SetRange(rangeIn, PlayheadTick));
                Control(rangeBar, "All", () => SetRange(0, SequenceTick(MeasureTimeline()))).tooltip = "Use the whole timeline";
                Control(rangeBar, "Clip", UseClipRange).tooltip = "Use the selected clip or the clip at the playhead";
                Control(rangeBar, "Use view", UseViewRange);
                rangeLoop = Control(rangeBar, "Loop range", () =>
                {
                    if (!ApplyLoop(!loopRange, rangeIn, rangeOut)) return;
                    RefreshRange();
                });
                Control(rangeBar, "Clear", () =>
                {
                    if (loopRange && !ApplyLoop(false, 0, 0)) return;
                    StoreRange(0, 0);
                    ToggleRange();
                });
                Control(rangeBar, "Keys…", OpenRangeKeys);
                Control(rangeBar, "Done", ToggleRange, dismiss: true);
            }

            private void UseClipRange()
            {
                if (!owner.timelineClockValid || !owner.IsRootScope ||
                    !owner.treeNodes.TryGetValue(owner.selected, out var node) || node == owner.ScopeNode)
                { Notice("Select a layer with a clip"); return; }

                long now = owner.timelineClock.local;
                // The ruler can move independently of the picked clip. Recheck
                // its occurrence because a parent edit can retime or hide it.
                if (clipLayer == node.Info.Id && clipOccurrence >= 0 &&
                    owner.timelineData.TryGetValue(clipLayer, out var selectedClip) &&
                    owner.MapToParentTime(node.Parent, clipOccurrence, out long picked, out _, out bool held) &&
                    !held && ActiveClip(selectedClip, picked, out var selectedSpan, out _) &&
                    selectedSpan.Start == clipStart)
                    now = clipOccurrence;
                long start = 0, end = long.MaxValue;
                // Intersect the clip with this occurrence of each enclosing group.
                // A nested loop or trimmed parent can hide part of the source span.
                for (var current = node; current != owner.ScopeNode; current = current.Parent)
                {
                    if (current == null || !owner.timelineData.TryGetValue(current.Info.Id, out var data) ||
                        !owner.MapToParentTime(current.Parent, now, out long local, out long next, out bool frozen) ||
                        frozen || !ActiveClip(data, local, out var span, out _))
                    { Notice("Move the playhead inside the clip"); return; }
                    start = Math.Max(start, now - (local - span.Start));
                    end = Math.Min(end, Math.Min(next, ProjectChange(now, local, span.End)));
                    if (current != node && data.IsTimeline)
                    {
                        if (SequenceKeyAt(data, 8, local, out var offset, out _))
                            start = Math.Max(start, now - (local - SequenceTick(offset.seconds)));
                        if (SequenceKeyAt(data, 7, local, out var repeat, out _))
                            start = Math.Max(start, now - (local - SequenceTick(repeat.seconds)));
                    }
                }
                if (end == long.MaxValue) end = SequenceTick(fullRange);
                SetRange(start, end);
            }

            private void ToggleRange()
            {
                if (editingKeys) ToggleKeys();
                rangeOpen = !rangeOpen;
                if (rangeOpen && Playing) owner.document.Pause();
                rangeBar.style.display = rangeOpen ? DisplayStyle.Flex : DisplayStyle.None;
                keyModes.style.display = frameTools.style.display = undo.style.display = redo.style.display =
                    rangeOpen ? DisplayStyle.None : DisplayStyle.Flex;
                if (rangeOpen && rangeOut == 0) UseViewRange();
                else RefreshRange();
            }

            private void UseViewRange() =>
                SetRange(SequenceTick(shownStart), SequenceTick(shownStart + shownRange));

            private void SetRange(long start, long end)
            {
                if (owner.timelineClock.duration > 0) end = Math.Min(end, owner.timelineClock.duration);
                if (end <= start)
                {
                    rangeLabel.text = "Out must follow in";
                    return;
                }
                if (owner.boundProject != null && (start < 0 || end > int.MaxValue))
                {
                    rangeLabel.text = "Outside project range";
                    return;
                }
                if (loopRange && !ApplyLoop(true, start, end)) return;
                StoreRange(start, end);
                RefreshRange();
            }

            private void StoreRange(long start, long end)
            {
                if (start == rangeIn && end == rangeOut) return;
                rangeIn = start;
                rangeOut = end;
                if (owner.boundProject == null) return;
                owner.boundProject.ExportRange = (checked((int)start), checked((int)end));
                owner.projectFlagsChanged = true;
            }

            private bool GrabRange(float fraction)
            {
                if (!Ready || !owner.IsRootScope || !owner.timelineClockValid || rangeOut <= rangeIn ||
                    ruler.layout.width <= 0 || shownRange <= 0) return false;
                long tick = TrackTime(fraction);
                float Distance(Label handle) => handle.style.display.value == DisplayStyle.None
                    ? float.PositiveInfinity : Mathf.Abs(handle.layout.center.x - fraction * ruler.layout.width);
                float left = Distance(inHandle), right = Distance(outHandle);
                if (!(Mathf.Min(left, right) <= 14)) return false;
                previewIn = rangeIn;
                previewOut = rangeOut;
                rangeEdge = left < right ? -1 : 1;
                rangeGrabOffset = (rangeEdge < 0 ? rangeIn : rangeOut) - tick;
                RefreshRange();
                return true;
            }

            private void DragRange(float fraction)
            {
                double seconds = (TrackTime(fraction) + rangeGrabOffset) / (double)SequenceTicksPerSecond;
                long tick = SequenceTick(owner.SnapTime(seconds));
                if (owner.timelineClock.duration > 0) tick = Math.Min(tick, owner.timelineClock.duration);
                if (rangeEdge < 0 && tick < previewOut) previewIn = tick;
                if (rangeEdge > 0 && tick > previewIn) previewOut = tick;
                RefreshRange();
            }

            private void FinishRange(bool commit)
            {
                if (rangeEdge == 0) return;
                rangeEdge = 0;
                RefreshRange();
                if (commit && Ready && owner.IsRootScope && (previewIn != rangeIn || previewOut != rangeOut))
                    SetRange(previewIn, previewOut);
            }

            private void RefreshRange()
            {
                if (rangeBand == null) return;
                rangeButton.EnableInClassList("primary", rangeOpen || loopRange);
                rangeLoop.EnableInClassList("primary", loopRange);
                long start = rangeEdge == 0 ? rangeIn : previewIn;
                long end = rangeEdge == 0 ? rangeOut : previewOut;
                double rate = owner.timelineFrameRate / (double)SequenceTicksPerSecond;
                rangeLabel.text = $"Work range    F{Math.Floor(start * rate)} – F{Math.Floor((end - 1) * rate)}";
                double left = (start / (double)SequenceTicksPerSecond - shownStart) / shownRange;
                double right = (end / (double)SequenceTicksPerSecond - shownStart) / shownRange;
                bool visible = owner.IsRootScope && end > start;
                Position(inHandle, left, rangeEdge < 0);
                Position(outHandle, right, rangeEdge > 0);
                rangeBand.style.display = visible && left < 1 && right > 0
                    ? DisplayStyle.Flex : DisplayStyle.None;
                rangeBand.style.left = Length.Percent(100 * Mathf.Clamp01((float)left));
                rangeBand.style.right = Length.Percent(100 * Mathf.Clamp01((float)(1 - right)));

                void Position(Label handle, double fraction, bool active)
                {
                    handle.style.display = visible && fraction >= 0 && fraction <= 1
                        ? DisplayStyle.Flex : DisplayStyle.None;
                    handle.style.left = Length.Percent(100 * Mathf.Clamp01((float)fraction));
                    float width = ruler.layout.width;
                    if (width >= 22 && fraction >= 0 && fraction <= 1)
                    {
                        float x = (float)fraction * width;
                        float shift = (right - left) * width >= 22 ? -11 : handle == inHandle ? -22 : 0;
                        handle.style.marginLeft = Mathf.Clamp(shift, -x, width - 22 - x);
                    }
                    handle.EnableInClassList("held", active);
                }
            }

            private bool ApplyLoop(bool enabled, long start, long end)
            {
                int status = ImmLiveDrawingEdits.SetPlaybackRange(owner.Doc, enabled ? start : 0, enabled ? end : 0);
                if (status != 0)
                {
                    rangeLabel.text = status == -3 ? "Update native plugin" : $"Range unavailable ({status})";
                    return false;
                }
                loopRange = enabled;
                return true;
            }
        }
    }
}
