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

            private void BuildRange()
            {
                rangeBand = Element(ruler, "work-range");
                rangeBand.pickingMode = PickingMode.Ignore;
                rangeBar = Element(exposureBar, "bar");
                rangeBar.style.flexGrow = 1;
                rangeBar.style.display = DisplayStyle.None;
                rangeLabel = new Label();
                rangeLabel.AddToClassList("title");
                rangeBar.Add(rangeLabel);
                Control(rangeBar, "Set in", () => SetRange(owner.timelineClock.local, rangeOut));
                Control(rangeBar, "Set out", () => SetRange(rangeIn, owner.timelineClock.local));
                Control(rangeBar, "Current span", UseClipRange).tooltip = "Set the range to the clip at the playhead";
                Control(rangeBar, "Use view", UseViewRange);
                rangeLoop = Control(rangeBar, "Loop range", () =>
                {
                    if (!ApplyLoop(!loopRange, rangeIn, rangeOut)) return;
                    RefreshRange();
                });
                Control(rangeBar, "Clear", () =>
                {
                    if (loopRange && !ApplyLoop(false, 0, 0)) return;
                    rangeIn = rangeOut = 0;
                    ToggleRange();
                });
                Control(rangeBar, "Keys…", OpenRangeKeys);
                Control(rangeBar, "Done", ToggleRange);
            }

            private void UseClipRange()
            {
                if (!owner.timelineClockValid || !owner.IsRootScope ||
                    !owner.treeNodes.TryGetValue(owner.selected, out var node) || node == owner.ScopeNode)
                { Notice("Select a layer with a clip"); return; }

                long now = owner.timelineClock.local;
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
                keyMode.style.display = frameTools.style.display = undo.style.display = redo.style.display =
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
                if (loopRange && !ApplyLoop(true, start, end)) return;
                rangeIn = start;
                rangeOut = end;
                RefreshRange();
            }

            private void RefreshRange()
            {
                if (rangeBand == null) return;
                rangeButton.EnableInClassList("primary", rangeOpen || loopRange);
                rangeLoop.EnableInClassList("primary", loopRange);
                double rate = owner.timelineFrameRate / (double)SequenceTicksPerSecond;
                rangeLabel.text = $"Work range    F{Math.Floor(rangeIn * rate)} – F{Math.Floor((rangeOut - 1) * rate)}";
                double left = (rangeIn / (double)SequenceTicksPerSecond - shownStart) / shownRange;
                double right = (rangeOut / (double)SequenceTicksPerSecond - shownStart) / shownRange;
                rangeBand.style.display = (rangeOpen || loopRange) && left < 1 && right > 0
                    ? DisplayStyle.Flex : DisplayStyle.None;
                rangeBand.style.left = Length.Percent(100 * Mathf.Clamp01((float)left));
                rangeBand.style.right = Length.Percent(100 * Mathf.Clamp01((float)(1 - right)));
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
