using System;
using System.Collections.Generic;
using ImmPlayer.Authoring;
using UnityEngine.UIElements;

namespace ImmPlayer
{
    public sealed partial class ImmLiveEditPanel
    {
        private enum BlockEdit { Repeat, Reverse, Earlier, Later, Remove }

        private void EditBlock(int layer, int slot, int first, int last, ulong revision, BlockEdit action)
        {
            Submit($"{action} frames", () =>
            {
                RecordTimelineBefore(layer, -1);
                var edit = historyRecording;
                if (edit.Before.Revision != revision || selected != layer)
                    throw new InvalidOperationException("Reopen Timing after editing the layer.");

                var frames = new List<ulong>(edit.Before.Frames);
                if (action == BlockEdit.Remove && first == 0 && last == frames.Count - 1)
                {
                    // Return the layer to its first drawing without seeking the scene.
                    if (frames.Count < 2) throw new InvalidOperationException("This layer has only one frame.");
                    return ImmLiveDrawingEdits.SetFrameSequence(Doc, layer, new[] { frames[0] });
                }
                int count = last - first + 1;
                edit.FrameOrigin = FrameEditOrigin();
                edit.OriginalSlot = slot;
                edit.ResultSlot = first;
                switch (action)
                {
                    case BlockEdit.Repeat:
                        frames.InsertRange(last + 1, frames.GetRange(first, count));
                        edit.ResultSlot = last + 1;
                        break;
                    case BlockEdit.Reverse:
                        frames.Reverse(first, count);
                        if (count == frames.Count) edit.OriginalSlot = edit.ResultSlot = -1;
                        break;
                    case BlockEdit.Earlier:
                        frames.Insert(last + 1, frames[first - 1]);
                        frames.RemoveAt(first - 1);
                        edit.ResultSlot--;
                        break;
                    case BlockEdit.Later:
                        frames.Insert(first, frames[last + 1]);
                        frames.RemoveAt(last + 2);
                        edit.ResultSlot++;
                        break;
                    case BlockEdit.Remove:
                        frames.RemoveRange(first, count);
                        edit.ResultSlot = Math.Min(first, frames.Count - 1);
                        break;
                }
                return ImmLiveDrawingEdits.SetFrameSequence(Doc, layer, frames.ToArray());
            });
        }

        private sealed partial class TimelinePanel
        {
            private void OpenFrameBlock(int layer, int slot, int first, int last, ulong revision)
            {
                ClosePage();
                if (!BeginPage()) return;
                var frames = owner.timelineData[layer].Drawings;
                var top = Element(page, "bar");
                var title = new Label("Sequence frames") { enableRichText = false };
                title.AddToClassList("title");
                top.Add(title);
                Control(top, "Back", () => { ClosePage(); OpenTiming(); }, dismiss: true);
                Control(top, "Cancel", ClosePage);

                const int perPage = 10;
                int offset = slot / perPage * perPage;
                int anchor = -1;
                Button previous = null, next = null, earlier = null, later = null, reverse = null, remove = null;
                var cells = new Button[perPage];
                var hint = new Label();
                var navigation = Element(page, "bar");
                previous = Control(navigation, "‹ 10", () => { offset -= perPage; Refresh(); });
                next = Control(navigation, "10 ›", () => { offset += perPage; Refresh(); });
                Control(navigation, "All frames", () =>
                {
                    first = 0;
                    last = frames.Length - 1;
                    anchor = -1;
                    Refresh();
                });
                hint.AddToClassList("title");
                navigation.Add(hint);

                var strip = Element(page, "bar");
                for (int i = 0; i < perPage; i++)
                {
                    int index = i;
                    cells[i] = Control(strip, "", () =>
                    {
                        int hit = offset + index;
                        if (anchor < 0) anchor = first = last = hit;
                        else
                        {
                            first = Math.Min(anchor, hit);
                            last = Math.Max(anchor, hit);
                            anchor = -1;
                        }
                        Refresh();
                    });
                    cells[i].style.flexGrow = 1;
                    cells[i].style.flexBasis = 0;
                }

                var note = new Label("Numbers refer to frames in this layer before looping. Repeating inserts linked drawings immediately after the selection. Painting on either instance changes both.");
                note.AddToClassList("timing-note");
                page.Add(note);
                var actions = Element(page, "bar");
                Button ActionButton(string label, BlockEdit action) => Control(actions, label, () =>
                {
                    if (!Ready || SelectionLocked) return;
                    ClosePage();
                    owner.EditBlock(layer, slot, first, last, revision, action);
                });
                earlier = ActionButton("Move left", BlockEdit.Earlier);
                later = ActionButton("Move right", BlockEdit.Later);
                reverse = ActionButton("Reverse", BlockEdit.Reverse);
                ActionButton("Repeat linked", BlockEdit.Repeat);
                Control(actions, "Set source", () => SetFrameSource(layer, first, last, revision));
                remove = ActionButton("Remove", BlockEdit.Remove);
                Refresh();

                void Refresh()
                {
                    title.text = $"Sequence    /    Slots {first + 1} – {last + 1}    /    {last - first + 1} of {frames.Length} frames";
                    hint.text = anchor < 0 ? "Choose the first frame" : $"From slot {anchor + 1}    /    Choose the last frame";
                    previous.SetEnabled(offset > 0);
                    next.SetEnabled(offset + perPage < frames.Length);
                    for (int i = 0; i < perPage; i++)
                    {
                        int frame = offset + i;
                        cells[i].text = frame >= frames.Length ? "" :
                            $"{(IsHeldFrame(frames, frame) ? "Hold" : "Key")} {frame + 1}";
                        cells[i].SetEnabled(frame < frames.Length);
                        cells[i].EnableInClassList("primary", frame >= first && frame <= last);
                    }
                    earlier.SetEnabled(first > 0);
                    later.SetEnabled(last < frames.Length - 1);
                    reverse.SetEnabled(first != last);
                    bool entireLayer = first == 0 && last == frames.Length - 1;
                    remove.text = entireLayer ? "Delete all frames" : "Remove";
                    remove.tooltip = entireLayer ? "Keep the first drawing as a static layer" : "Remove the selected frame range";
                    remove.SetEnabled(frames.Length > 1);
                }
            }
        }
    }
}
