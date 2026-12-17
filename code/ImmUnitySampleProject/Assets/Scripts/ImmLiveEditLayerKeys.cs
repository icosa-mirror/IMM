using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;
using N = ImmPlayer.ImmLiveEditNative;

namespace ImmPlayer
{
    public sealed partial class ImmLiveEditPanel
    {
        private sealed partial class TimelinePanel
        {
            private enum KeyChannel { Visibility = 0, Opacity = 1, DrawIn = 5, Action = 6, Transform = 9 }
            private KeyChannel channel;
            private bool showLayer;
            private bool RootActions => !editingKeys && !rangeOpen && owner.IsRootScope &&
                owner.ScopeNode?.Info.Id == owner.selected;
            private int KeyProperty => RootActions ? (int)KeyChannel.Action : (int)channel;
            private bool LayerTargetActive => transformLayer >= 0 && transformLayer == owner.selected &&
                page == null && !pickerOpen;
            private bool Posing => LayerTargetActive && selection.Count == 0;
            private bool KeyingPose => editingKeys && channel == KeyChannel.Transform && !layersOnly;
            private Label poseHint;
            private static readonly string[] Curves = { "Step", "Linear", "Smooth", "Ease in", "Ease out", "Spline", "Auto" };
            private VisualElement frameTools, keyTools, curveTools, fadeFill;
            private VisualElement keyModes;
            private Button framesMode, opacityMode, visibilityMode, poseMode, visibleValue, curve, setKey, deleteKey;
            private Button allKeys, reverseKeys;
            private Label fadeLabel;
            private bool editingKeys;
            private TimelineData keyTrack;
            private long keyTick = -1;
            private float fadeAmount;
            private int fadeCurve;

            private VisualElement actionTools;
            private Button startAction, stopAction, loopAction, deleteAction;

            private void BuildActionBar()
            {
                actionTools = Element(exposureBar, "bar");
                actionTools.style.flexGrow = 1;
                actionTools.style.display = DisplayStyle.None;
                startAction = Control(actionTools, "Start", () => SetAction(1));
                stopAction = Control(actionTools, "Stop", () => SetAction(0));
                loopAction = Control(actionTools, "Loop", () => SetAction(2));
                deleteAction = Control(actionTools, "Delete key", () => EditExistingKeys(null));
            }

            private void UpdateActionBar(TimelineData track)
            {
                keyTrack = track;
                keyTick = owner.timelineClockValid ? SequenceTick(owner.timelinePlayTime) : -1;
                bool exact = SequenceKeyAt(track, KeyProperty, keyTick, out var key, out _) &&
                    SequenceTick(key.seconds) == keyTick;
                actionTools.SetEnabled(keyTick >= 0 && !Playing && CanWriteKey() &&
                    (!exact || owner.CanEditTimelineKey(owner.selected, key)));
                startAction.EnableInClassList("primary", exact && key.ticks == 1);
                stopAction.EnableInClassList("primary", exact && key.ticks == 0);
                loopAction.EnableInClassList("primary", exact && key.ticks == 2);
                deleteAction.SetEnabled(exact);
                deleteAction.text = MultipleKeysAtPlayhead ? $"Delete {selectedKeyTicks.Count} keys" : "Delete key";
            }

            private void SetAction(uint value)
            {
                if (!RootActions || Playing || !CanWriteKey()) return;
                int layer = owner.selected;
                var key = new N.Key
                {
                    size = 80, version = 1, property = KeyProperty, ticks = value,
                    seconds = keyTick / (double)SequenceTicksPerSecond
                };
                if (!owner.CanReplaceTimelineKey(layer, key) ||
                    (SequenceKeyAt(keyTrack, KeyProperty, keyTick, out var existing, out _) &&
                     SequenceTick(existing.seconds) == keyTick && existing.ticks == value)) return;
                owner.Submit($"Set {ActionName(value)} key", () =>
                {
                    owner.RecordTimelineBefore(layer, key.property);
                    return N.ImmAuthoring_KeySet(owner.Doc, layer, ref key);
                });
            }

            private static Color32 ActionColor(uint value) => value switch
            {
                0 => new Color32(255, 98, 108, 255),
                1 => new Color32(78, 169, 255, 255),
                2 => new Color32(93, 224, 141, 255),
                _ => new Color32(168, 168, 168, 255)
            };

            private void PaintActionGuides(Painter2D pen, LayerNode node, long start, long end, float pixels)
            {
                if (!owner.IsRootScope || !owner.timelineData.TryGetValue(owner.ScopeNode.Info.Id, out var root) ||
                    !root.Keys.TryGetValue((int)KeyChannel.Action, out var keys)) return;
                foreach (var key in keys)
                {
                    long tick = SequenceTick(key.seconds);
                    if (tick < start) continue;
                    if (tick > end) break;
                    float x = (tick - start) * pixels;
                    var color = ActionColor(key.ticks);
                    color.a = 155;
                    pen.strokeColor = color;
                    pen.lineWidth = 2;
                    pen.BeginPath();
                    pen.MoveTo(new Vector2(x, 0));
                    pen.LineTo(new Vector2(x, 42));
                    pen.Stroke();
                }
                if (node == owner.ScopeNode)
                    PaintLayerKeys(pen, node, root, start, end, pixels, KeyChannel.Action);
            }

            private void ToggleKeys()
            {
                selectedKeyTicks.Clear();
                editingKeys = !editingKeys;
                if (editingKeys && Playing && !recordArmed) owner.document.Pause();
                UpdateKeyModes();
                previousDrawing.text = editingKeys ? "‹ Key" : "‹ Drawing";
                nextDrawing.text = editingKeys ? "Key ›" : "Drawing ›";
                ShowCurveChoices(false);
                frameTools.style.display = editingKeys ? DisplayStyle.None : DisplayStyle.Flex;
                keyTick = -1;
                list.RefreshItems();
            }

            private void BuildKeyBar()
            {
                keyModes = Element(exposureBar, "bar");
                keyModes.AddToClassList("key-tools");
                framesMode = Control(keyModes, "Frames", ToggleKeys);
                poseMode = LayerButton("Show transform keys", LayerIcon.Transform,
                    () => OpenKeyTrack(KeyChannel.Transform), keyModes);
                opacityMode = LayerButton("Show opacity keys", LayerIcon.Opacity,
                    () => OpenKeyTrack(KeyChannel.Opacity), keyModes);
                keyTools = Element(exposureBar, "bar");
                keyTools.style.flexGrow = 1;
                keyTools.style.minWidth = 0;
                keyTools.style.flexBasis = 0;
                keyTools.AddToClassList("key-tools");
                keyTools.style.display = DisplayStyle.None;
                visibilityMode = Control(keyTools, "Visibility", () => SelectKeyTrack(KeyChannel.Visibility));
                allKeys = Control(keyTools, "All keys", SelectAllKeys);
                allKeys.tooltip = "Select all keys on this track and go to the first";
                reverseKeys = Control(keyTools, "Reverse", ReverseSelectedKeys);
                reverseKeys.tooltip = "Reverse selected values and interpolation at the same times";
                poseHint = new Label();
                poseHint.AddToClassList("file-path");
                keyTools.Add(poseHint);
                visibleValue = Control(keyTools, "", () => SetVisibleValue(!showLayer));
                visibleValue.style.flexGrow = 1;
                curve = Control(keyTools, "Linear", () => ShowCurveChoices(true));
                curve.tooltip = "Choose key interpolation";
                setKey = Control(keyTools, "Add key", () => SetLayerKey());
                setKey.AddToClassList("primary");
                deleteKey = Control(keyTools, "Delete key", () => EditExistingKeys(null));
                curveTools = Element(exposureBar, "bar");
                curveTools.style.flexGrow = 1;
                curveTools.AddToClassList("key-tools");
                curveTools.style.display = DisplayStyle.None;
                for (int i = 0; i < Curves.Length; i++)
                {
                    int choice = i;
                    Control(curveTools, Curves[i], () => ChooseCurve(choice));
                }
                Control(curveTools, "Back", () => ShowCurveChoices(false));
                SelectKeyTrack(KeyChannel.Opacity);
            }

            private void ShowCurveChoices(bool show)
            {
                keyTools.style.display = editingKeys && !show ? DisplayStyle.Flex : DisplayStyle.None;
                curveTools.style.display = show ? DisplayStyle.Flex : DisplayStyle.None;
                if (!show) return;
                for (int i = 0; i < Curves.Length; i++)
                    curveTools[i].EnableInClassList("primary", i == fadeCurve);
            }

            private void ChooseCurve(int choice)
            {
                ShowCurveChoices(false);
                if (!CanWriteKey() || channel == KeyChannel.Visibility) return;
                if (SequenceKeyAt(keyTrack, KeyProperty, keyTick, out var key, out _) &&
                    SequenceTick(key.seconds) == keyTick)
                {
                    if (MultipleKeysAtPlayhead || key.interpolation != choice) EditExistingKeys(choice);
                    return;
                }
                // Between keys the choice belongs to the next Add key operation.
                fadeCurve = choice;
                curve.text = Curves[choice];
            }

            private void OpenKeyTrack(KeyChannel next)
            {
                if (editingKeys && channel == next) return;
                if (!editingKeys) ToggleKeys();
                else ShowCurveChoices(false);
                SelectKeyTrack(next);
            }

            private void UpdateKeyModes()
            {
                framesMode.style.display = editingKeys ? DisplayStyle.Flex : DisplayStyle.None;
                opacityMode.EnableInClassList("primary", editingKeys && channel == KeyChannel.Opacity);
                visibilityMode.EnableInClassList("primary", editingKeys && channel == KeyChannel.Visibility);
                poseMode.EnableInClassList("primary", editingKeys && channel == KeyChannel.Transform);
            }

            private void SelectKeyTrack(KeyChannel next)
            {
                selectedKeyTicks.Clear();
                channel = next;
                keyTick = -1;
                UpdateKeyModes();
                visibleValue.style.display = channel == KeyChannel.Visibility ? DisplayStyle.Flex : DisplayStyle.None;
                poseHint.style.display = channel == KeyChannel.Transform ? DisplayStyle.Flex : DisplayStyle.None;
                curve.style.display = channel == KeyChannel.Visibility ? DisplayStyle.None : DisplayStyle.Flex;
                allKeys.style.display = reverseKeys.style.display = curve.style.display;
                list.RefreshItems();
            }

            private void SetVisibleValue(bool show)
            {
                showLayer = show;
                visibleValue.text = show ? "Show layer" : "Hide layer";
            }

            private void SetFade(float value)
            {
                fadeAmount = Mathf.Clamp01(value);
                fadeFill.style.width = Length.Percent(100 * fadeAmount);
                fadeLabel.text = $"Opacity  {fadeAmount * 100:0}%";
            }

            // Playback wraps. Authored keys keep their positions beyond a loop
            // so removing that loop can reveal the later part of the track.
            private bool KeyTime(LayerNode node, long root, out long tick, out long origin)
            {
                origin = 0;
                tick = root;
                if (node == null) return false;
                if (node == owner.ScopeNode || node.Parent == owner.ScopeNode) return true;
                if (!owner.MapToParentTime(node.Parent, root, out tick, out _, out bool frozen,
                    out long repeatOffset) || frozen) return false;
                tick += repeatOffset;
                origin = root - tick;
                return true;
            }

            // The last authored key and the start of a repeat can share a
            // ruler position. A clip cut or an offset change is not a wrap.
            private bool WrapsAt(LayerNode node, long root, long previousOffset) =>
                node != owner.ScopeNode && node.Parent != owner.ScopeNode &&
                owner.MapToParentTime(node.Parent, root, out _, out _, out bool frozen, out long offset) &&
                !frozen && offset > previousOffset;

            private bool AuthoredKeyVisible(LayerNode node, long origin, long tick)
            {
                if (node == owner.ScopeNode || node.Parent == owner.ScopeNode) return true;
                long root = origin + tick;
                if (!owner.MapToParentTime(node.Parent, root, out long local, out _, out bool frozen,
                    out long offset) || frozen) return false;
                if (offset == 0) return local == tick;
                return root > 0 && owner.MapToParentTime(node.Parent, root - 1, out long prior,
                    out _, out bool held, out long priorOffset) && !held && priorOffset == 0 && prior + 1 == tick;
            }

            private long CurrentKeyTick(out long origin)
            {
                owner.treeNodes.TryGetValue(owner.selected, out var node);
                return KeyTime(node, SequenceTick(owner.timelinePlayTime), out long tick, out origin) ? tick : -1;
            }

            private long keyOrigin;
            private double RulerTime(double seconds) => seconds + keyOrigin / (double)SequenceTicksPerSecond;

            private void UpdateKeyBar(TimelineData track)
            {
                if (opacityLayer >= 0) return;
                long tick = CurrentKeyTick(out long origin);
                bool ready = Ready && owner.timelineClockValid && track != null && !Playing && tick >= 0;
                keyTools.SetEnabled(ready);
                if (!ready)
                {
                    ShowCurveChoices(false);
                    keyTick = -1;
                    previousDrawing.SetEnabled(false);
                    nextDrawing.SetEnabled(false);
                    if (recordingPose) return;
                    if (Playing || track == null || tick < 0)
                    {
                        poseHint.text = visibleValue.text = Playing ? "Pause to edit keys" :
                            track == null ? "Select a layer" : "Outside parent clip";
                    }
                    return;
                }
                if (keyTrack == track && keyTick == tick && origin == keyOrigin) return;
                keyOrigin = origin;
                ShowCurveChoices(false);
                keyTrack = track;
                keyTick = tick;
                bool found = SequenceKeyAt(track, KeyProperty, tick, out var key, out long next);
                bool exact = found && SequenceTick(key.seconds) == tick;
                bool writable = !SelectionLocked && owner.CanEditTimelineChannel(owner.selected, KeyProperty);
                allKeys.SetEnabled(writable && track.Keys.TryGetValue(KeyProperty, out var available) && available.Length > 0);
                reverseKeys.SetEnabled(writable && selectedKeyData == track && selectedKeyTicks.Count > 1);
                previousDrawing.SetEnabled(SequenceKeyAt(track, KeyProperty, tick - 1, out _, out _));
                nextDrawing.SetEnabled(next != long.MaxValue);
                setKey.text = SelectionLocked ? "Locked" : !writable ? "Read only" : exact ? "Update key" : "Add key";
                setKey.SetEnabled(writable);
                deleteKey.text = MultipleKeysAtPlayhead ? $"Delete {selectedKeyTicks.Count} keys" : "Delete key";
                deleteKey.SetEnabled(writable && exact);
                if (channel == KeyChannel.Visibility)
                {
                    visibleValue.SetEnabled(writable);
                    bool keyed = track.Keys.TryGetValue(KeyProperty, out var keys) && keys.Length != 0;
                    SetVisibleValue(keyed ? found && key.boolean != 0 : track.CanonicalVisible);
                    return;
                }
                curve.SetEnabled(writable);
                fadeCurve = found ? Mathf.Clamp(key.interpolation, 0, Curves.Length - 1) : 1;
                curve.text = Curves[fadeCurve];
                if (channel == KeyChannel.Transform)
                    poseHint.text = recordArmed ? "Grip to record" : !Posing ? "Current pose" :
                        exact ? "Grip edits key" : HasPoseKeys() ? "Grip moves all keys" : "Grip moves layer";
            }

            private void SeekLayerKey(int direction)
            {
                if (!Ready || keyTrack == null) return;
                long tick = CurrentKeyTick(out keyOrigin);
                if (tick < 0) return;
                if (direction < 0)
                {
                    if (SequenceKeyAt(keyTrack, KeyProperty, tick - 1, out var previous, out _))
                        Seek(RulerTime(previous.seconds), snap: false);
                    return;
                }
                SequenceKeyAt(keyTrack, KeyProperty, tick, out _, out long next);
                if (next != long.MaxValue) Seek((next + keyOrigin) / (double)SequenceTicksPerSecond, snap: false);
            }

            private void SelectAllKeys()
            {
                if (!editingKeys || !CanWriteKey() || !keyTrack.Keys.TryGetValue(KeyProperty, out var keys) ||
                    keys.Length == 0) return;
                selectedKeyData = keyTrack;
                selectedKeyTicks.Clear();
                foreach (var key in keys) selectedKeyTicks.Add(SequenceTick(key.seconds));
                keyTick = -1;
                owner.PauseAndSeekTimeline(RulerTime(keys[0].seconds));
                list.RefreshItems();
            }

            private void ReverseSelectedKeys()
            {
                if (!editingKeys || !CanWriteKey() || keyTrack != selectedKeyData ||
                    !keyTrack.Keys.TryGetValue(KeyProperty, out var keys)) return;
                var items = new List<N.Key>();
                foreach (var key in keys)
                    if (selectedKeyTicks.Contains(SequenceTick(key.seconds))) items.Add(key);
                if (items.Count < 2 || items.Count != selectedKeyTicks.Count) return;
                int layer = owner.selected;
                owner.Submit("Reverse selected keys", () =>
                {
                    owner.RecordTimelineBefore(layer, KeyProperty);
                    RetainKeySelection();
                    for (int i = 0; i < items.Count; ++i)
                    {
                        int source = items.Count - 1 - i;
                        if (source == i) continue;
                        var key = items[source];
                        key.seconds = items[i].seconds;
                        N.Check(N.ImmAuthoring_KeySet(owner.Doc, layer, ref key));
                    }
                    return 0;
                });
            }

            private void RetainKeySelection(long shift = 0)
            {
                var ticks = new long[selectedKeyTicks.Count];
                selectedKeyTicks.CopyTo(ticks);
                owner.historyRecording.RetainedKeyTicks = ticks;
                owner.historyRecording.KeySelectionShift = shift;
            }

            internal void RestoreKeySelection(TimelineEdit edit, bool undo)
            {
                if (!(editingKeys || RootActions) || KeyProperty != edit.Property ||
                    !owner.timelineData.TryGetValue(edit.Layer, out var track)) return;
                selectedKeyData = track;
                selectedKeyTicks.Clear();
                long delta = undo ? 0 : edit.KeySelectionShift;
                foreach (long tick in edit.RetainedKeyTicks) selectedKeyTicks.Add(tick + delta);
                keyTick = -1;
                list.RefreshItems();
            }

            private bool MultipleKeysAtPlayhead => selectedKeyData == keyTrack &&
                selectedKeyTicks.Count > 1 && selectedKeyTicks.Contains(keyTick);

            private bool CanWriteKey() => Ready && !SelectionLocked && keyTrack != null &&
                owner.timelineData.TryGetValue(owner.selected, out var track) && track == keyTrack &&
                owner.CanEditTimelineChannel(owner.selected, KeyProperty) && keyTick >= 0 &&
                keyTick == CurrentKeyTick(out _);

            private void EditExistingKeys(int? interpolation)
            {
                if (!CanWriteKey() || !keyTrack.Keys.TryGetValue(KeyProperty, out var keys)) return;
                bool multiple = MultipleKeysAtPlayhead;
                int layer = owner.selected;
                string action = interpolation.HasValue ? "Set interpolation on" : "Delete";
                owner.Submit(multiple ? $"{action} selected keys" : $"{action} {(KeyChannel)KeyProperty} key", () =>
                {
                    owner.RecordTimelineBefore(layer, KeyProperty);
                    if (multiple && interpolation.HasValue) RetainKeySelection();
                    foreach (var original in keys)
                    {
                        long tick = SequenceTick(original.seconds);
                        if (multiple ? !selectedKeyTicks.Contains(tick) : tick != keyTick) continue;
                        if (!owner.CanEditTimelineKey(layer, original))
                            throw new System.InvalidOperationException("Selection includes a read-only key.");
                        if (interpolation.HasValue)
                        {
                            var key = original;
                            key.interpolation = interpolation.Value;
                            N.Check(N.ImmAuthoring_KeySet(owner.Doc, layer, ref key));
                        }
                        else N.Check(N.ImmAuthoring_KeyRemove(owner.Doc, layer, KeyProperty, original.seconds));
                    }
                    return 0;
                });
            }

            private void SetLayerKey()
            {
                int layer = owner.selected;
                if (!CanWriteKey()) return;
                if (Playing) owner.document.Pause();
                var key = new N.Key
                {
                    size = 80, version = 1, property = KeyProperty, seconds = keyTick / (double)SequenceTicksPerSecond,
                    interpolation = channel == KeyChannel.Visibility ? 0 : fadeCurve,
                    value = channel == KeyChannel.Opacity ? fadeAmount : 0,
                    boolean = channel == KeyChannel.Visibility && showLayer ? 1 : 0
                };
                if (channel == KeyChannel.Transform)
                    SetPoseKey(ref key, ReadLocalPose(layer, out _));
                string label = channel.ToString().ToLowerInvariant();
                owner.Submit($"Set {label} key", () =>
                {
                    owner.RecordTimelineBefore(layer, KeyProperty);
                    return N.ImmAuthoring_KeySet(owner.Doc, layer, ref key);
                });
            }

            private readonly HashSet<long> selectedKeyTicks = new();
            private readonly List<N.Key> movingKeys = new();
            private TimelineData selectedKeyData;
            private ulong dragRevision;
            private VisualElement draggedTrack;
            private TimelineData draggedData;
            private N.Key grabbedKey;
            private float grabbedFraction;
            private double grabbedOrigin;
            private long grabbedOriginTick;
            private double proposedTime;
            private bool occupied, duplicateKey;

            private bool PickLayerKey(LayerNode node, TimelineData data, int property, double time,
                long origin, float width, out N.Key key)
            {
                key = default;
                if (width <= 0 || shownRange <= 0 || !data.Keys.TryGetValue(property, out var keys)) return false;
                const double radius = 12;
                double pixelsPerSecond = width / shownRange;
                long first = SequenceTick(time - radius / pixelsPerSecond);
                double best = radius * radius;
                bool found = false;
                for (int i = FirstKeyAfter(keys, first - 1); i < keys.Length; i++)
                {
                    var candidate = keys[i];
                    double x = (candidate.seconds - time) * pixelsPerSecond;
                    if (x > radius) break;
                    double y = IsSpatial ? pointer.ControlY - KeyHeight(candidate) : 0;
                    double distance = x * x + y * y;
                    if (distance > best || !AuthoredKeyVisible(node, origin, SequenceTick(candidate.seconds))) continue;
                    key = candidate;
                    found = true;
                    best = distance;
                }
                return found;
            }

            private bool DragLayerKey(VisualElement track, LayerNode node, float fraction, bool start)
            {
                if (start)
                {
                    if (!Ready || !owner.timelineData.TryGetValue(node.Info.Id, out var data)) return false;
                    double time = shownStart + fraction * shownRange;
                    if (!KeyTime(node, SequenceTick(time), out _, out long origin)) return false;
                    grabbedOriginTick = origin;
                    grabbedOrigin = origin / (double)SequenceTicksPerSecond;
                    time -= grabbedOrigin;
                    int property = editingKeys ? (int)channel : (int)KeyChannel.Action;
                    if (!PickLayerKey(node, data, property, time, origin, track.layout.width, out var key)) return false;
                    bool grip = pointer?.GrippingControl == true || !IsSpatial;
                    if (grip && Locked(node)) return false;
                    if (Playing) owner.document.Pause();
                    long picked = SequenceTick(key.seconds);
                    if (selectedKeyData != data || (grip ? !selectedKeyTicks.Contains(picked) : pointer?.Alternate != true))
                        selectedKeyTicks.Clear();
                    selectedKeyData = data;
                    if (!selectedKeyTicks.Add(picked) && !grip) selectedKeyTicks.Remove(picked);
                    keyTick = -1;
                    movingKeys.Clear();
                    if (grip)
                        foreach (var candidate in data.Keys[property])
                            if (selectedKeyTicks.Contains(SequenceTick(candidate.seconds))) movingKeys.Add(candidate);
                    dragRevision = owner.revisions.Presented;
                    draggedTrack = track;
                    draggedData = data;
                    grabbedFraction = fraction;
                    grabbedKey = key;
                    duplicateKey = grip && pointer?.Alternate == true;
                    proposedTime = key.seconds;
                    occupied = false;
                    track.MarkDirtyRepaint();
                }
                if (draggedTrack != track) return false;
                // The trigger selects. Only a grip can retime a key in the headset.
                if (IsSpatial && pointer?.GrippingControl != true) return true;
                if (Locked(node) || !owner.CanEditTimelineKey(node.Info.Id, grabbedKey)) return true;
                double delta = fraction - grabbedFraction;
                double target = System.Math.Abs(delta) * track.layout.width < 6 ? grabbedKey.seconds :
                    owner.SnapTime(System.Math.Clamp(grabbedOrigin + grabbedKey.seconds + delta * shownRange, 0, fullRange)) - grabbedOrigin;
                if (target == proposedTime) return true;
                proposedTime = target;
                long shift = SequenceTick(target) - SequenceTick(grabbedKey.seconds);
                occupied = target < 0;
                foreach (var source in movingKeys)
                {
                    long destination = SequenceTick(source.seconds) + shift;
                    if (!owner.CanEditTimelineKey(node.Info.Id, source) || destination < 0 ||
                        destination + grabbedOriginTick < 0 ||
                        (owner.timelineClock.duration > 0 && destination + grabbedOriginTick >= owner.timelineClock.duration) ||
                        (shift != 0 && (duplicateKey || !selectedKeyTicks.Contains(destination)) &&
                         SequenceKeyAt(draggedData, KeyProperty, destination, out var existing, out _) &&
                         SequenceTick(existing.seconds) == destination))
                    { occupied = true; break; }
                }
                string action = duplicateKey ? "Copy" : "Move";
                clock.text = occupied ? "Cannot place keys" : $"{action} to F{FrameAt(grabbedOrigin + target)}";
                track.MarkDirtyRepaint();
                return true;
            }

            private void FinishLayerKeyDrag(VisualElement track, bool commit)
            {
                if (draggedTrack != track) return;
                draggedTrack = null;
                var data = draggedData;
                draggedData = null;
                lastFrame = -1;
                track.MarkDirtyRepaint();
                if (!commit || occupied || !Ready || SelectionLocked || !(editingKeys || RootActions) || KeyProperty != grabbedKey.property ||
                    !owner.timelineData.TryGetValue(owner.selected, out var selected) || selected != data) return;
                owner.Run(() =>
                {
                    long delta = SequenceTick(proposedTime) - SequenceTick(grabbedKey.seconds);
                    if (delta == 0)
                        owner.PauseAndSeekTimeline(grabbedOrigin + grabbedKey.seconds);
                    else if (movingKeys.Count > 0)
                        ShiftKeys(owner.selected, (KeyChannel)KeyProperty, movingKeys, delta, duplicateKey,
                            dragRevision, grabbedOrigin, grabbedKey.seconds);
                });
            }

            private static float KeyHeight(N.Key key)
            {
                float level = (KeyChannel)key.property switch
                {
                    KeyChannel.Visibility => key.boolean,
                    KeyChannel.Opacity => key.value,
                    _ => 0.5f
                };
                return 31 - 20 * Mathf.Clamp01(level);
            }

            private void PaintLayerKeys(Painter2D pen, LayerNode node, TimelineData data, long start, long end,
                float pixels, KeyChannel track)
            {
                if (!data.Keys.TryGetValue((int)track, out var keys) || keys.Length == 0) return;
                long stride = System.Math.Max(1, (long)System.Math.Ceiling(1 / pixels));
                // Include the outgoing clock when the viewport starts on a wrap.
                for (long root = System.Math.Max(0, start - 1); root < end;)
                {
                    long local = root, next = long.MaxValue;
                    bool frozen = false;
                    long repeatOffset = 0;
                    if (node == owner.ScopeNode || node.Parent == owner.ScopeNode ||
                        (owner.MapToParentTime(node.Parent, root, out local,
                        out next, out frozen, out repeatOffset) && !frozen))
                    {
                        long origin = root - local;
                        long first = System.Math.Max(local, start - origin);
                        for (int i = FirstKeyAfter(keys, first - 1); i < keys.Length; ++i)
                        {
                            long tick = SequenceTick(keys[i].seconds);
                            if (origin + tick > end || origin + tick > next) break;
                            if (origin + tick == next && !WrapsAt(node, next, repeatOffset)) break;
                            DrawKey(keys[i], tick, origin, repeatOffset != 0);
                        }
                    }
                    root = System.Math.Max(root + stride, next);
                }

                void DrawKey(N.Key key, long tick, long origin, bool repeated)
                {
                    bool selected = data == selectedKeyData && selectedKeyTicks.Contains(tick);
                    bool moving = selected && data == draggedData && movingKeys.Count > 0;
                    float y = KeyHeight(key);
                    if (clipTrack != null && clipLayer == node.Info.Id && clipHandle == ClipHandle.Body &&
                        originalClip.Contains(tick)) origin += proposedClip.Start - originalClip.Start;
                    if (!moving || duplicateKey)
                        Diamond(origin + tick, y, selected ? Color.white : repeated ? new Color32(173, 188, 206, 210) :
                            track == KeyChannel.Action ? ActionColor(key.ticks) : new Color32(101, 225, 196, 255));
                    if (moving)
                        Diamond(origin + tick + SequenceTick(proposedTime) - SequenceTick(grabbedKey.seconds), y,
                            occupied ? new Color32(255, 94, 98, 255) : new Color32(255, 184, 107, 255));
                }

                void Diamond(long tick, float y, Color32 color)
                {
                    pen.fillColor = color;
                    float x = (tick - start) * pixels;
                    pen.BeginPath();
                    pen.MoveTo(new Vector2(x, y - 7));
                    pen.LineTo(new Vector2(x + 7, y));
                    pen.LineTo(new Vector2(x, y + 7));
                    pen.LineTo(new Vector2(x - 7, y));
                    pen.ClosePath();
                    pen.Fill();
                    pen.lineWidth = 1.5f;
                    pen.strokeColor = new Color32(8, 15, 24, 255);
                    pen.Stroke();
                }
            }
        }
    }
}
