using System;
using System.Collections.Generic;
using UnityEngine.UIElements;
using N = ImmPlayer.ImmLiveEditNative;

namespace ImmPlayer
{
    public sealed partial class ImmLiveEditPanel
    {
        private sealed partial class TimelinePanel
        {
            private void OpenRangeKeys()
            {
                int layer = owner.selected;
                if (SelectionLocked) { Notice("Unlock this layer first"); return; }
                if (!Ready || !owner.IsRootScope || !owner.timelineData.TryGetValue(layer, out var track) ||
                    !BeginPage()) return;
                if (Playing) owner.document.Pause();
                ulong revision = owner.revisions.Presented;
                var selectedKeys = new List<N.Key>();
                var occupiedTimes = new HashSet<long>();
                KeyChannel property = channel;
                bool copy = false;
                int offset = 1;
                long delta = 0;
                var top = Element(page, "bar");
                var title = new Label($"{rangeLabel.text}    /    {owner.treeNodes[layer].Info.Name}") { enableRichText = false };
                title.AddToClassList("file-path");
                title.AddToClassList("title");
                top.Add(title);
                Control(top, "Cancel", ClosePage);

                var tracks = Element(page, "bar");
                var choices = new Dictionary<KeyChannel, Button>();
                var info = new Label();
                info.AddToClassList("timing-note");
                page.Add(info);
                var movement = Element(page, "bar");
                var amount = new Label();
                amount.AddToClassList("title");
                var bottom = Element(page, "bar");
                var reason = new Label();
                reason.AddToClassList("title");
                bottom.Add(reason);
                var apply = Control(bottom, "Apply", Apply);
                apply.AddToClassList("primary");
                Button move = null, duplicate = null;
                move = Control(movement, "Move", () => { copy = false; Refresh(); });
                duplicate = Control(movement, "Copy", () => { copy = true; Refresh(); });
                Control(movement, "−5", () => Change(-5));
                Control(movement, "−1", () => Change(-1));
                movement.Add(amount);
                Control(movement, "+1", () => Change(1));
                Control(movement, "+5", () => Change(5));
                Control(movement, "After range", () =>
                {
                    offset = Math.Max(1, (int)Math.Ceiling((rangeOut - rangeIn) *
                        (double)owner.timelineFrameRate / SequenceTicksPerSecond));
                    Refresh();
                });
                foreach (var key in new[] { KeyChannel.Opacity, KeyChannel.Visibility, KeyChannel.Transform })
                    choices[key] = Control(tracks, key.ToString(), () => { property = key; Refresh(); });
                Refresh();

                void Change(int count)
                {
                    offset += count;
                    Refresh();
                }

                void Refresh()
                {
                    foreach (var pair in choices)
                        pair.Value.EnableInClassList("primary", property == pair.Key);
                    move.EnableInClassList("primary", !copy);
                    duplicate.EnableInClassList("primary", copy);
                    amount.text = $"{offset:+0;-0;0} {(Math.Abs(offset) == 1 ? "frame" : "frames")}";
                    delta = (long)Math.Round(offset * (double)SequenceTicksPerSecond / owner.timelineFrameRate);
                    selectedKeys.Clear();
                    occupiedTimes.Clear();
                    if (track.Keys.TryGetValue((int)property, out var keys))
                        foreach (var key in keys)
                        {
                            long tick = SequenceTick(key.seconds);
                            bool inside = tick >= rangeIn && tick < rangeOut;
                            if (inside) selectedKeys.Add(key);
                            if (!inside || copy) occupiedTimes.Add(tick);
                        }
                    string count = selectedKeys.Count == 1 ? "1 key" : $"{selectedKeys.Count} keys";
                    info.text = $"{count} in the range    /    {owner.timelineFrameRate} fps";
                    reason.text = CheckDestination();
                    apply.SetEnabled(reason.text.Length == 0);
                    apply.text = copy ? "Copy keys" : "Move keys";
                }

                string CheckDestination()
                {
                    if (!owner.CanEditTimelineChannel(layer, (int)property)) return "Read-only channel";
                    if (selectedKeys.Count == 0) return "No keys in this range";
                    if (delta == 0) return "Choose a nonzero offset";
                    foreach (var key in selectedKeys)
                    {
                        long tick = SequenceTick(key.seconds) + delta;
                        if (tick < 0) return "Before the start of the timeline";
                        if (owner.timelineClock.duration > 0 && tick >= owner.timelineClock.duration)
                            return "Past the end of the timeline";
                        if (occupiedTimes.Contains(tick)) return "A key already occupies that time";
                    }
                    return "";
                }

                void Apply()
                {
                    if (!Ready || SelectionLocked || layer != owner.selected || CheckDestination().Length != 0) return;
                    ClosePage();
                    owner.Submit(copy ? "Copy range keys" : "Move range keys", () =>
                    {
                        owner.RecordTimelineBefore(layer, (int)property);
                        var edit = owner.historyRecording;
                        if (edit.Before.Revision != revision)
                            throw new InvalidOperationException("Reopen Range after changing the layer.");
                        edit.OriginalKeyTime = selectedKeys[0].seconds;
                        if (!copy)
                            foreach (var key in selectedKeys)
                                N.Check(N.ImmAuthoring_KeyRemove(owner.Doc, layer, (int)property, key.seconds));
                        foreach (var source in selectedKeys)
                        {
                            var key = source;
                            key.seconds = (SequenceTick(source.seconds) + delta) / (double)SequenceTicksPerSecond;
                            edit.ResultKeyTime ??= key.seconds;
                            N.Check(N.ImmAuthoring_KeySet(owner.Doc, layer, ref key));
                        }
                        return 0;
                    });
                }
            }
        }
    }
}
