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
                Control(rangeBar, "Set in", () => SetRange(AtFrame(0), rangeOut));
                Control(rangeBar, "Set out", () => SetRange(rangeIn, AtFrame(1)));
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

            private long AtFrame(int offset) => SequenceTick(
                (FrameAt(owner.timelinePlayTime) + offset) / (double)owner.timelineFrameRate);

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
                rangeLabel.text = $"Work range    F{Math.Round(rangeIn * rate)} – F{Math.Round(rangeOut * rate) - 1}";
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
