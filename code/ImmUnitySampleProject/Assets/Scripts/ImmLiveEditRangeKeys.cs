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
            private void ShiftKeys(int layer, KeyChannel property, List<N.Key> selectedKeys,
                long delta, bool copy, ulong revision, double origin = 0, double? grabbedTime = null)
            {
                owner.Submit(copy ? "Copy keys" : "Move keys", () =>
                {
                    owner.RecordTimelineBefore(layer, (int)property);
                    var edit = owner.historyRecording;
                    if (edit.Before.Revision != revision)
                        throw new InvalidOperationException("Select keys again after changing the layer.");
                    double anchor = grabbedTime ?? selectedKeys[0].seconds;
                    edit.OriginalKeyTime = anchor + origin;
                    edit.ResultKeyTime = (SequenceTick(anchor) + delta) / (double)SequenceTicksPerSecond + origin;
                    if (grabbedTime.HasValue) RetainKeySelection(delta);
                    if (!copy)
                        foreach (var key in selectedKeys)
                            N.Check(N.ImmAuthoring_KeyRemove(owner.Doc, layer, (int)property, key.seconds));
                    foreach (var source in selectedKeys)
                    {
                        var key = source;
                        key.seconds = (SequenceTick(source.seconds) + delta) / (double)SequenceTicksPerSecond;
                        N.Check(N.ImmAuthoring_KeySet(owner.Doc, layer, ref key));
                    }
                    return 0;
                });
            }

            private void OpenRangeKeys()
            {
                int layer = owner.selected;
                if (SelectionLocked) { Notice("Unlock this layer first"); return; }
                if (!Ready || !owner.IsRootScope || !owner.timelineData.TryGetValue(layer, out var track) ||
                    !owner.treeNodes.TryGetValue(layer, out var node)) return;
                if (!KeyTime(node, rangeIn, out long first, out long origin) ||
                    !KeyTime(node, rangeOut - 1, out _, out long endOrigin) || endOrigin != origin)
                {
                    Notice("Place the range inside one parent clip");
                    return;
                }
                if (!BeginPage()) return;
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
                var reveal = Element(page, "bar");
                long last = rangeOut - origin - SequenceTicksPerSecond / owner.timelineFrameRate;
                bool canReveal = track.Drawings.Length > 0 && last > first &&
                    owner.CanEditTimelineChannel(layer, (int)KeyChannel.DrawIn);
                Control(reveal, "Draw in", () => Reveal(false, false)).SetEnabled(canReveal);
                Control(reveal, "Draw out", () => Reveal(true, false)).SetEnabled(canReveal);
                var clear = Control(reveal, "Clear draw-in keys", () => Reveal(false, true));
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
                if (track.Drawings.Length > 0)
                    choices[KeyChannel.DrawIn] = Control(tracks, "Draw in", () => { property = KeyChannel.DrawIn; Refresh(); });
                Refresh();

                void Reveal(bool backwards, bool remove)
                {
                    if (layer != owner.selected || SelectionLocked || !Ready || (!remove && !canReveal)) return;
                    ClosePage();
                    const int id = (int)KeyChannel.DrawIn;
                    owner.Submit(remove ? "Remove draw-in keys" : backwards ? "Draw out" : "Draw in", () =>
                    {
                        owner.RecordTimelineBefore(layer, id);
                        var edit = owner.historyRecording;
                        if (edit.Before.Revision != revision)
                            throw new InvalidOperationException("Reopen Range after changing the layer.");
                        foreach (var key in selectedKeys)
                            N.Check(N.ImmAuthoring_KeyRemove(owner.Doc, layer, id, key.seconds));
                        if (remove) return 0;
                        edit.OriginalKeyTime = owner.timelinePlayTime;
                        edit.ResultKeyTime = rangeIn / (double)SequenceTicksPerSecond;
                        var start = new N.Key { size = 80, version = 1, property = id,
                            seconds = first / (double)SequenceTicksPerSecond, interpolation = 1, doubleValue = backwards ? 1 : 0 };
                        var end = start;
                        end.seconds = last / (double)SequenceTicksPerSecond;
                        end.doubleValue = backwards ? 0 : 1;
                        N.Check(N.ImmAuthoring_KeySet(owner.Doc, layer, ref start));
                        return N.ImmAuthoring_KeySet(owner.Doc, layer, ref end);
                    });
                }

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
                            bool inside = tick >= first && tick < rangeOut - origin;
                            if (inside) selectedKeys.Add(key);
                            if (!inside || copy) occupiedTimes.Add(tick);
                        }
                    string count = selectedKeys.Count == 1 ? "1 key" : $"{selectedKeys.Count} keys";
                    info.text = $"{count} in the range    /    {owner.timelineFrameRate} fps";
                    reveal.style.display = property == KeyChannel.DrawIn ? DisplayStyle.Flex : DisplayStyle.None;
                    clear.SetEnabled(selectedKeys.Count > 0 && owner.CanEditTimelineChannel(layer, (int)property));
                    if (property == KeyChannel.DrawIn)
                        info.text = canReveal
                            ? $"{count} in range. Draw in or out replaces these keys and animates all strokes on this layer."
                            : "Select a writable paint layer and a range of at least two frames.";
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
                        if (tick < 0 || tick + origin < 0) return "Before the start of the timeline";
                        if (owner.timelineClock.duration > 0 && tick + origin >= owner.timelineClock.duration)
                            return "Past the end of the timeline";
                        if (!KeyTime(node, tick + origin, out _, out long targetOrigin) || targetOrigin != origin)
                            return "Outside the parent clip";
                        if (occupiedTimes.Contains(tick)) return "A key already occupies that time";
                    }
                    return "";
                }

                void Apply()
                {
                    if (!Ready || SelectionLocked || layer != owner.selected || CheckDestination().Length != 0) return;
                    ClosePage();
                    ShiftKeys(layer, property, selectedKeys, delta, copy, revision, origin / (double)SequenceTicksPerSecond);
                }
            }
        }
    }
}
