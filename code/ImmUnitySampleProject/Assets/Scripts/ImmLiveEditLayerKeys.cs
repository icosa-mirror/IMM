using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;
using N = ImmPlayer.ImmLiveEditNative;

namespace ImmPlayer
{
    public sealed partial class ImmLiveEditPanel
    {
        // Indexed by the native interpolation value. Imported Spline and Auto
        // values are preserved but play as linear in the current renderer.
        private static readonly string[] CurveNames = { "Step", "Linear", "Ease in & out", "Ease in", "Ease out" };

        private sealed partial class TimelinePanel
        {
            private enum KeyChannel { Visibility = 0, Opacity = 1, DrawIn = 5, Action = 6, Transform = 9 }
            private KeyChannel channel;
            private bool showLayer;
            private bool RootActions => !editingKeys && !rangeOpen && owner.IsRootScope &&
                owner.ScopeNode?.Info.Id == owner.selected;
            private int KeyProperty => RootActions ? (int)KeyChannel.Action : (int)channel;
            private bool LayerTargetActive => transformLayer >= 0 && transformLayer == owner.selected &&
                (page == null || movingSound);
            // A retained selection still masks point tools. Only Selection can transform it.
            private bool SelectionTargetActive => !movingSound && owner.paintTool == PaintTool.Selection && visibleSelectionCount > 0;
            private bool Posing => LayerTargetActive && !SelectionTargetActive;
            private bool KeyingPose => editingKeys && channel == KeyChannel.Transform && !layersOnly;
            private Label poseHint;
            private readonly Button[] curves = new Button[CurveNames.Length];
            private VisualElement frameTools, keyTools, curveTools, fadeFill;
            private VisualElement keyModes;
            private Button previousKey, nextKey;
            private Button framesMode, opacityMode, visibilityMode, poseMode, visibleValue, setKey, deleteKey;
            private Button allKeys, childKeys, reverseKeys, stampChildren, copyKeys, pasteKeys;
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
                keyTick = owner.timelineClockValid ? PlayheadTick : -1;
                bool exact = SequenceKeyAt(track, KeyProperty, keyTick, out var key, out _) &&
                    SequenceTick(key.seconds) == keyTick;
                actionTools.SetEnabled(keyTick >= 0 && !Playing && CanWriteKey() &&
                    (!exact || owner.CanEditTimelineKey(owner.selected, key)));
                startAction.EnableInClassList("primary", exact && key.ticks == 1);
                stopAction.EnableInClassList("primary", exact && key.ticks == 0);
                loopAction.EnableInClassList("primary", exact && key.ticks == 2);
                deleteAction.SetEnabled(exact);
                deleteAction.text = MultipleKeysAtPlayhead ? $"Delete {keySelection.Count} keys" : "Delete key";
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
                    ProjectLayerKeys(pen, node, root, start, end, pixels, KeyChannel.Action);
            }

            private void ToggleKeys()
            {
                keySelection.Clear();
                editingKeys = !editingKeys;
                if (editingKeys && Playing && !recordArmed) owner.document.Pause();
                UpdateKeyModes();
                previousDrawing.style.display = nextDrawing.style.display = editingKeys ? DisplayStyle.None : DisplayStyle.Flex;
                keyTools.style.display = editingKeys ? DisplayStyle.Flex : DisplayStyle.None;
                frameTools.style.display = editingKeys ? DisplayStyle.None : DisplayStyle.Flex;
                keyTick = -1;
                list.RefreshItems();
            }

            private void BuildKeyBar()
            {
                keyModes = Element(exposureBar, "bar");
                keyModes.AddToClassList("key-tools");
                framesMode = LayerButton("Return to drawing frames", LayerIcon.Frames, ToggleKeys, keyModes);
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
                visibilityMode = LayerButton("Show visibility keys", LayerIcon.Visibility,
                    () => SelectKeyTrack(KeyChannel.Visibility), keyTools);
                allKeys = LayerButton("Select all keys on this track", LayerIcon.AllKeys, SelectAllKeys, keyTools);
                childKeys = LayerButton("Select keys in child layers", LayerIcon.ChildKeys, SelectChildKeys, keyTools);
                reverseKeys = LayerButton("Reverse selected keys", LayerIcon.Reverse, ReverseSelectedKeys, keyTools);
                previousKey = Control(keyTools, "‹", () => SeekLayerKey(-1));
                previousKey.tooltip = "Previous key";
                setKey = LayerButton("Add key", LayerIcon.AddKey, () => SetLayerKey(), keyTools);
                setKey.AddToClassList("primary");
                deleteKey = LayerButton("Delete key", LayerIcon.Trash, () => EditExistingKeys(null), keyTools);
                stampChildren = LayerButton("Add missing keys on child layers", LayerIcon.AddChildKeys, StampChildKeys, keyTools);
                copyKeys = LayerButton("Copy selected keys", LayerIcon.Duplicate, CopySelectedKeys, keyTools);
                pasteKeys = LayerButton("Paste keys at the playhead", LayerIcon.Paste, PasteSelectedKeys, keyTools);
                nextKey = Control(keyTools, "›", () => SeekLayerKey(1));
                nextKey.tooltip = "Next key";
                poseHint = new Label();
                poseHint.AddToClassList("file-path");
                transport.Insert(transport.IndexOf(previousDrawing), poseHint);
                visibleValue = Control(keyTools, "", () => SetVisibleValue(!showLayer));
                visibleValue.style.flexGrow = 1;
                visibleValue.AddToClassList("visibility-value");
                curveTools = Element(keyTools, "bar");
                curveTools.AddToClassList("key-tools");
                foreach (int choice in new[] { 0, 1, 3, 4, 2 })
                {
                    var button = curves[choice] = Control(curveTools, "", () => ChooseCurve(choice));
                    button.tooltip = CurveNames[choice];
                    button.generateVisualContent += context => DrawCurve(context, choice);
                }
                SelectKeyTrack(KeyChannel.Opacity);
            }

            private static void DrawCurve(MeshGenerationContext context, int choice)
            {
                var pen = context.painter2D;
                var center = context.visualElement.contentRect.center;
                pen.strokeColor = context.visualElement.resolvedStyle.color;
                pen.lineWidth = 2.5f;
                pen.BeginPath();
                pen.MoveTo(center + new Vector2(-11, 9));
                if (choice == 0) pen.LineTo(center + new Vector2(11, 9));
                else for (int i = 1; i < 12; i++)
                {
                    float t = i / 12f, u = 1 - t;
                    float value = choice switch
                    {
                        2 => t * t * (3 - 2 * t),
                        3 => t * t * t,
                        4 => 1 - u * u * u,
                        _ => t
                    };
                    pen.LineTo(center + new Vector2(22 * t - 11, 9 - 18 * value));
                }
                pen.LineTo(center + new Vector2(11, -9));
                pen.Stroke();
            }

            private void ShowCurve(int choice)
            {
                fadeCurve = choice;
                int active = choice >= curves.Length ? 1 : choice;
                for (int i = 0; i < curves.Length; i++)
                    curves[i].EnableInClassList("primary", i == active);
            }

            private void ChooseCurve(int choice)
            {
                if (!CanWriteKey() || channel == KeyChannel.Visibility) return;
                if (SequenceKeyAt(keyTrack, KeyProperty, keyTick, out var key, out _) &&
                    SequenceTick(key.seconds) == keyTick)
                {
                    if (MultipleKeysAtPlayhead || key.interpolation != choice) EditExistingKeys(choice);
                    return;
                }
                // Between keys the choice belongs to the next Add key operation.
                ShowCurve(choice);
            }

            private void OpenKeyTrack(KeyChannel next)
            {
                if (editingKeys && channel == next) return;
                if (!editingKeys) ToggleKeys();
                SelectKeyTrack(next);
            }

            private void UpdateKeyModes()
            {
                LayoutKeyActions();
                if (clipSnap != null) clipSnap.tooltip = SpatialTransformOrOpacityKeys
                    ? "Snap to clip edges" : "Snap to clip edges and keys";
                framesMode.style.display = editingKeys ? DisplayStyle.Flex : DisplayStyle.None;
                opacityMode.EnableInClassList("primary", editingKeys && channel == KeyChannel.Opacity);
                visibilityMode.EnableInClassList("primary", editingKeys && channel == KeyChannel.Visibility);
                poseMode.EnableInClassList("primary", editingKeys && channel == KeyChannel.Transform);
            }

            private void SelectKeyTrack(KeyChannel next)
            {
                keySelection.Clear();
                channel = next;
                keyTick = -1;
                UpdateKeyModes();
                visibleValue.style.display = channel == KeyChannel.Visibility ? DisplayStyle.Flex : DisplayStyle.None;
                curveTools.style.display = channel == KeyChannel.Visibility ? DisplayStyle.None : DisplayStyle.Flex;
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
            private bool KeyTime(LayerNode node, long root, out long tick, out long origin) =>
                KeyTime(node, root, out tick, out origin, out _);

            private bool KeyTime(LayerNode node, long root, out long tick, out long origin, out long next)
            {
                next = long.MaxValue;
                origin = 0;
                tick = root;
                if (node == null) return false;
                if (node == owner.ScopeNode || node.Parent == owner.ScopeNode) return true;
                if (!owner.MapToParentTime(node.Parent, root, out tick, out next, out bool frozen,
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
                return KeyTime(node, PlayheadTick, out long tick, out origin) ? tick : -1;
            }

            // A regular group can hide an existing key without changing its
            // authored time. Keep recording and new samples on CurrentKeyTick.
            private long KeyNavigationTick(out long origin, out bool hidden)
            {
                long tick = CurrentKeyTick(out origin);
                hidden = false;
                if (tick >= 0 || !SpatialTransformOrOpacityKeys ||
                    !owner.treeNodes.TryGetValue(owner.selected, out var node)) return tick;
                var clock = KeyClockRow(node);
                if (clock == node || !KeyTime(clock, PlayheadTick, out tick, out origin)) return -1;
                hidden = true;
                return tick;
            }

            private string KeyDestinationError(LayerNode node, long tick, long origin, long? source = null)
            {
                if (tick < 0 || tick + origin < 0) return "Before the start of the timeline";
                if (owner.timelineClock.duration > 0 && tick + origin >= owner.timelineClock.duration)
                    return "Past the end of the timeline";
                if (node == owner.ScopeNode || node.Parent == owner.ScopeNode) return null;

                // Two separate clips can have identical offsets. Check the entire
                // move in either direction, allowing the authored loop endpoint.
                long first = origin + System.Math.Min(source ?? tick, tick);
                long last = origin + System.Math.Max(source ?? tick, tick);
                if (!KeyTime(node, first, out _, out long startOrigin, out long next) ||
                    startOrigin != origin || last > next || (last == next && !WrapsAt(node, next, 0)) ||
                    !AuthoredKeyVisible(node, origin, tick))
                    return "Outside the parent clip";
                return null;
            }

            private long keyOrigin;
            private double RulerTime(double seconds) => seconds + keyOrigin / (double)SequenceTicksPerSecond;

            private void LayoutKeyActions()
            {
                exposureBar.EnableInClassList("editing-keys", editingKeys);
                poseHint.style.display = editingKeys && channel == KeyChannel.Transform ? DisplayStyle.Flex : DisplayStyle.None;
            }

            private void UpdateKeyBar(TimelineData track)
            {
                if (opacityLayer >= 0) return;
                long tick = KeyNavigationTick(out long origin, out bool hidden);
                bool ready = Ready && owner.timelineClockValid && track != null && !Playing && tick >= 0;
                keyTools.SetEnabled(ready);
                if (!ready)
                {
                    keyTick = -1;
                    previousKey.SetEnabled(false);
                    nextKey.SetEnabled(false);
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
                keyTrack = track;
                keyTick = tick;
                bool found = SequenceKeyAt(track, KeyProperty, tick, out var key, out long next);
                bool exact = found && SequenceTick(key.seconds) == tick;
                bool editable = !SelectionLocked && owner.CanEditTimelineChannel(owner.selected, KeyProperty);
                bool writable = editable && !hidden;
                allKeys.SetEnabled(writable && track.Keys.TryGetValue(KeyProperty, out var available) && available.Length > 0);
                bool children = !SelectionLocked && owner.treeNodes.TryGetValue(owner.selected, out var group) && group.Children.Count > 0;
                childKeys.SetEnabled(children);
                stampChildren.SetEnabled(children && owner.PreviewCanEditSelected);
                copyKeys.SetEnabled(selectedKeyData == track && keySelection.Count > 0);
                pasteKeys.SetEnabled(!hidden && ClipboardMatches && (multiLayerCopy || writable));
                reverseKeys.SetEnabled(writable && selectedKeyData == track && keySelection.Count > 1);
                previousKey.SetEnabled(SequenceKeyAt(track, KeyProperty, tick - 1, out _, out _));
                nextKey.SetEnabled(next != long.MaxValue);
                setKey.tooltip = SelectionLocked ? "Locked" : !writable ? "Read only" : exact ? "Update key" : "Add key";
                setKey.SetEnabled(writable);
                deleteKey.tooltip = MultipleKeysAtPlayhead ? $"Delete {keySelection.Count} keys" : "Delete key";
                deleteKey.SetEnabled(editable && exact && CanDeleteAtPlayhead(hidden));
                if (channel == KeyChannel.Visibility)
                {
                    visibleValue.SetEnabled(writable);
                    bool keyed = track.Keys.TryGetValue(KeyProperty, out var keys) && keys.Length != 0;
                    SetVisibleValue(keyed ? found && key.boolean != 0 : track.CanonicalVisible);
                    return;
                }
                curveTools.SetEnabled(writable);
                ShowCurve(found && (exact || key.interpolation < curves.Length) ? key.interpolation : 1);
                if (channel == KeyChannel.Transform)
                    poseHint.text = recordArmed ? "Grip to record" : !Posing ? "Current pose" :
                        exact ? "Grip edits key" : HasPoseKeys() ? "Grip moves all keys" : "Grip moves layer";
            }

            private void SeekLayerKey(int direction)
            {
                if (!Ready || keyTrack == null) return;
                long tick = KeyNavigationTick(out keyOrigin, out _);
                if (tick < 0) return;
                long target;
                if (direction < 0)
                {
                    if (!SequenceKeyAt(keyTrack, KeyProperty, tick - 1, out var previous, out _)) return;
                    target = SequenceTick(previous.seconds);
                }
                else
                {
                    SequenceKeyAt(keyTrack, KeyProperty, tick, out _, out target);
                    if (target == long.MaxValue) return;
                }
                Seek((target + keyOrigin) / (double)SequenceTicksPerSecond, snap: false);
                if (!SpatialTransformOrOpacityKeys) return;
                selectedKeyData = keyTrack;
                keySelection[(owner.selected, target)] = keyOrigin;
                keyTick = -1;
                RepaintKeyRows();
            }

            private bool SpatialTransformOrOpacityKeys => IsSpatial && editingKeys &&
                (channel == KeyChannel.Opacity || channel == KeyChannel.Transform);

            private void SelectAllKeys()
            {
                if (!editingKeys || !CanWriteKey() || !keyTrack.Keys.TryGetValue(KeyProperty, out var keys) ||
                    keys.Length == 0) return;
                selectedKeyData = keyTrack;
                keySelection.Clear();
                foreach (var key in keys) keySelection[(owner.selected, SequenceTick(key.seconds))] = keyOrigin;
                keyTick = -1;
                owner.PauseAndSeekTimeline(RulerTime(keys[0].seconds));
                list.RefreshItems();
            }

            private static N.Key ReversedKey(N.Key[] keys, List<int> selected, int i)
            {
                int source = selected.Count - 1 - i;
                var destination = keys[selected[i]];
                var key = keys[selected[source]];
                key.seconds = destination.seconds;
                // Transform and opacity carry their curve with the value, even across gaps.
                if (key.property == (int)KeyChannel.Transform || key.property == (int)KeyChannel.Opacity)
                    return key;

                // Other channels retain the existing interval-based reversal.
                key.interpolation = destination.interpolation;
                if (source > 0 && selected[i + 1] == selected[i] + 1 &&
                    selected[source] == selected[source - 1] + 1)
                {
                    int curve = keys[selected[source - 1]].interpolation;
                    key.interpolation = curve switch { 3 => 4, 4 => 3, _ => curve };
                }
                return key;
            }

            // A key has one authored identity even when the timeline projects several repeats.
            // Keep its parent origin separately to check a drag in the chosen occurrence.
            private readonly Dictionary<(int layer, long tick), long> keySelection = new();

            private sealed class KeyRow
            {
                internal LayerNode Node;
                internal TimelineData Data;
                internal N.Key[] Keys;
                internal readonly List<int> Indices = new();
            }

            private bool SelectedRows(List<KeyRow> result, int property)
            {
                result.Clear();
                var rowsById = new Dictionary<int, KeyRow>();
                foreach (var id in keySelection.Keys)
                {
                    if (!rowsById.TryGetValue(id.layer, out var row))
                    {
                        if (!owner.treeNodes.TryGetValue(id.layer, out var node) || Locked(node) ||
                            !owner.PreviewCanEditLayer(id.layer) ||
                            !owner.timelineData.TryGetValue(id.layer, out var data) ||
                            !data.Keys.TryGetValue(property, out var keys)) return false;
                        row = new KeyRow { Node = node, Data = data, Keys = keys };
                        rowsById.Add(id.layer, row);
                        result.Add(row);
                    }
                    int index = FirstKeyAfter(row.Keys, id.tick - 1);
                    if (index >= row.Keys.Length || SequenceTick(row.Keys[index].seconds) != id.tick ||
                        !owner.CanEditTimelineKey(id.layer, row.Keys[index])) return false;
                    row.Indices.Add(index);
                }
                foreach (var row in result) row.Indices.Sort();
                return result.Count > 0;
            }

            private void RecordKeyRows(List<KeyRow> rows, int property)
            {
                int[] layers = rows.Count > 1 ? rows.ConvertAll(row => row.Node.Info.Id).ToArray() : null;
                if (layers != null)
                {
                    // A copied selection can add one key per selected identity.
                    long bytes = keySelection.Count * (80L + 48L);
                    foreach (var row in rows) bytes += 2L * 80 * row.Keys.LongLength;
                    if (bytes > HistoryByteLimit)
                        throw new System.InvalidOperationException("Too many tracks for undo. Select fewer layers.");
                }
                owner.RecordTimelineBefore(owner.selected, property, keyLayers: layers);
            }

            private void VisitKeyChildren(LayerNode group, System.Action<int, TimelineData, long, long> visit)
            {
                long root = PlayheadTick;
                void Visit(LayerNode node)
                {
                    if (Locked(node)) return;
                    int layer = node.Info.Id;
                    if (owner.PreviewCanEditLayer(layer) && owner.CanEditTimelineChannel(layer, KeyProperty) &&
                        owner.timelineData.TryGetValue(layer, out var data) &&
                        KeyTime(node, root, out long tick, out long origin))
                        visit(layer, data, tick, origin);
                    foreach (var child in node.Children) Visit(child);
                }
                foreach (var child in group.Children) Visit(child);
            }

            private void SelectChildKeys()
            {
                if (!editingKeys || !Ready || SelectionLocked || !owner.treeNodes.TryGetValue(owner.selected, out var group)) return;
                keySelection.Clear();
                VisitKeyChildren(group, (layer, data, _, origin) =>
                {
                    if (!data.Keys.TryGetValue(KeyProperty, out var keys)) return;
                    foreach (var key in keys)
                    {
                        long tick = SequenceTick(key.seconds);
                        if (AuthoredKeyVisible(owner.treeNodes[layer], origin, tick)) keySelection[(layer, tick)] = origin;
                    }
                });
                FocusSelectedKeys();
            }

            private sealed class KeyInsertPlan
            {
                internal readonly List<(int layer, N.Key key)> Values = new();
                internal readonly Dictionary<(int layer, long tick), long> Selection = new();
                internal readonly Dictionary<int, long> Origins = new();
                internal int FirstLayer;
                private long firstTime = long.MaxValue;

                internal bool Add(int layer, long tick, long origin, N.Key key)
                {
                    if (Origins.TryGetValue(layer, out long first) && first != origin ||
                        !Selection.TryAdd((layer, tick), origin)) return false;
                    Origins[layer] = origin;
                    if (origin + tick < firstTime)
                    {
                        FirstLayer = layer;
                        firstTime = origin + tick;
                    }
                    key.seconds = tick / (double)SequenceTicksPerSecond;
                    Values.Add((layer, key));
                    return true;
                }
            }

            private void StampChildKeys()
            {
                if (!editingKeys || !Ready || Playing || SelectionLocked || !owner.PreviewCanEditSelected ||
                    !owner.treeNodes.TryGetValue(owner.selected, out var group)) return;
                var plan = new KeyInsertPlan();
                VisitKeyChildren(group, (layer, data, tick, origin) =>
                {
                    var node = owner.treeNodes[layer];
                    if (KeyDestinationError(node, tick, origin) != null) return;
                    bool found = SequenceKeyAt(data, KeyProperty, tick, out var previous, out _);
                    if (found && SequenceTick(previous.seconds) == tick) return;
                    var key = new N.Key
                    {
                        size = 80, version = 1, property = KeyProperty,
                        interpolation = channel == KeyChannel.Visibility ? 0 : found ? previous.interpolation : fadeCurve
                    };
                    if (channel == KeyChannel.Transform)
                        SetPoseKey(ref key, ReadLocalPose(layer, out _));
                    else if (channel == KeyChannel.Visibility)
                    {
                        bool keyed = data.Keys.TryGetValue(KeyProperty, out var keys) && keys.Length > 0;
                        bool visible = keyed ? found && previous.boolean != 0 : data.CanonicalVisible;
                        key.boolean = visible ? 1 : 0;
                    }
                    else
                        key.value = owner.document.GetLayerDiagnostics(layer)?.Opacity ??
                            throw new System.InvalidOperationException("Child opacity is unavailable.");
                    plan.Add(layer, tick, origin, key);
                });
                if (plan.Values.Count == 0) { Notice("No missing keys on editable children here."); return; }
                InsertKeys(plan, keepGroup: true);
            }

            // Store ruler offsets, not local times. A copied pose can span several parent clips.
            private readonly List<(int layer, long offset, N.Key key)> copiedKeys = new();
            private ImmDocument copyDocument;
            private bool multiLayerCopy;
            private bool ClipboardMatches => copiedKeys.Count > 0 && copyDocument == owner.document &&
                copiedKeys[0].key.property == KeyProperty;

            private void CopySelectedKeys()
            {
                if (!editingKeys || !Ready || Playing || selectedKeyData != keyTrack) return;
                var rows = new List<KeyRow>();
                if (!SelectedRows(rows, KeyProperty)) { Notice("Select editable keys to copy."); return; }
                CaptureKeys(rows);
                keyTick = -1;
                Notice($"Copied {copiedKeys.Count} keys");
            }

            private void CaptureKeys(List<KeyRow> rows)
            {
                long first = long.MaxValue;
                foreach (var pair in keySelection) first = System.Math.Min(first, pair.Key.tick + pair.Value);
                copiedKeys.Clear();
                copyDocument = owner.document;
                multiLayerCopy = rows.Count > 1;
                foreach (var row in rows)
                {
                    int layer = row.Node.Info.Id;
                    foreach (int index in row.Indices)
                    {
                        var key = row.Keys[index];
                        long tick = SequenceTick(key.seconds);
                        copiedKeys.Add((layer, tick + keySelection[(layer, tick)] - first, key));
                    }
                }
            }

            private string PlanKeyPaste(KeyInsertPlan plan, long root)
            {
                foreach (var item in copiedKeys)
                {
                    int layer = multiLayerCopy ? item.layer : owner.selected;
                    if (!owner.treeNodes.TryGetValue(layer, out var node) || Locked(node) ||
                        !owner.PreviewCanEditLayer(layer) || !owner.CanEditTimelineKey(layer, item.key))
                        return "A destination track is unavailable.";
                    if (!KeyTime(node, root + item.offset, out long tick, out long origin) ||
                        KeyDestinationError(node, tick, origin) != null)
                        return "Paste outside an active clip.";
                    if (SequenceKeyAt(owner.timelineData[layer], KeyProperty, tick, out var key, out _) &&
                        SequenceTick(key.seconds) == tick)
                    {
                        if (!SpatialTransformOrOpacityKeys) return "A key already exists there.";
                        if (!owner.CanEditTimelineKey(layer, key)) return "The destination key is read-only.";
                    }
                    if (!plan.Add(layer, tick, origin, item.key)) return "Paste crosses a clip boundary.";
                }
                return null;
            }

            private void PasteSelectedKeys()
            {
                if (!editingKeys || !Ready || Playing || !ClipboardMatches) return;
                var plan = new KeyInsertPlan();
                string error = PlanKeyPaste(plan, PlayheadTick);
                if (error != null) { Notice(error); return; }
                InsertKeys(plan, keepGroup: false);
            }

            private void InsertKeys(KeyInsertPlan plan, bool keepGroup)
            {
                int property = KeyProperty;
                int layer = plan.FirstLayer;
                bool spatialPaste = !keepGroup && SpatialTransformOrOpacityKeys;
                if (!keepGroup) Select(owner.treeNodes[layer]);
                owner.Submit(keepGroup ? "Key children" : "Paste keys", () =>
                {
                    long bytes = plan.Values.Count * (80L + 48L);
                    foreach (int id in plan.Origins.Keys)
                        if (owner.timelineData[id].Keys.TryGetValue(property, out var keys)) bytes += 2L * 80 * keys.LongLength;
                    if (bytes > HistoryByteLimit)
                        throw new System.InvalidOperationException("Too many keys for undo.");
                    int[] layers = plan.Origins.Count > 1 ? new List<int>(plan.Origins.Keys).ToArray() : null;
                    owner.RecordTimelineBefore(layer, property, keyLayers: layers);
                    var edit = owner.historyRecording;
                    if (edit.Before.Revision != owner.revisions.Presented)
                        throw new System.InvalidOperationException("The document changed. Try again.");
                    if (spatialPaste)
                    {
                        // Pasting leaves keys unselected and history keeps the current playhead.
                        edit.RetainedKeys = new();
                    }
                    else
                    {
                        edit.OriginalKeyTime = edit.ResultKeyTime = PlayheadTime;
                        if (keepGroup) edit.SelectionAnchor = owner.selected;
                        else
                        {
                            edit.RetainedKeys = plan.Selection;
                            edit.BatchBytes += plan.Selection.Count * 48L;
                        }
                    }
                    foreach (var item in plan.Values)
                    {
                        var key = item.key;
                        N.Check(N.ImmAuthoring_KeySet(owner.Doc, item.layer, ref key));
                    }
                    return 0;
                });
            }

            private void FocusSelectedKeys()
            {
                keyTick = -1;
                long first = long.MaxValue;
                int layer = -1;
                foreach (var pair in keySelection)
                {
                    long time = pair.Key.tick + pair.Value;
                    if (time >= first) continue;
                    first = time;
                    layer = pair.Key.layer;
                }
                if (layer >= 0)
                {
                    var node = owner.treeNodes[layer];
                    bool expanded = false;
                    for (var parent = node.Parent; parent != null; parent = parent.Parent)
                        expanded |= folded.Remove(parent.Info.Id);
                    Select(node);
                    if (expanded) RefreshRows();
                    selectedKeyData = owner.timelineData[layer];
                    owner.PauseAndSeekTimeline(first / (double)SequenceTicksPerSecond);
                }
                Notice($"{keySelection.Count} keys selected");
                list.RefreshItems();
            }

            private void ReverseSelectedKeys()
            {
                if (!editingKeys || !CanWriteKey() || keyTrack != selectedKeyData) return;
                var rows = new List<KeyRow>();
                if (!SelectedRows(rows, KeyProperty)) { Notice("Selection contains unavailable keys."); return; }
                if (!rows.Exists(row => row.Indices.Count > 1)) { Notice("Select two keys on the same track."); return; }
                owner.Submit("Reverse selected keys", () =>
                {
                    RecordKeyRows(rows, KeyProperty);
                    RetainKeySelection();
                    foreach (var row in rows)
                    {
                        for (int i = 0; i < row.Indices.Count; ++i)
                        {
                            var key = ReversedKey(row.Keys, row.Indices, i);
                            N.Check(N.ImmAuthoring_KeySet(owner.Doc, row.Node.Info.Id, ref key));
                        }
                    }
                    return 0;
                });
            }

            private void RetainKeySelection(long shift = 0, bool followLive = false)
            {
                var edit = owner.historyRecording;
                edit.RetainedKeys = new(keySelection);
                edit.BatchBytes += keySelection.Count * 48L;
                edit.KeySelectionShift = shift;
                edit.FollowLiveKeySelection = followLive;
            }

            private bool StillSelectedAfterMove(TimelineEdit edit)
            {
                if (keySelection.Count != edit.RetainedKeys.Count) return false;
                foreach (var pair in edit.RetainedKeys)
                    if (!keySelection.TryGetValue((pair.Key.layer, pair.Key.tick + edit.KeySelectionShift),
                            out long origin) || origin != pair.Value) return false;
                return true;
            }

            internal void RestoreKeySelection(TimelineEdit edit, bool undo)
            {
                if (!(editingKeys || RootActions) || KeyProperty != edit.Property ||
                    !owner.timelineData.TryGetValue(edit.Layer, out var track)) return;
                selectedKeyData = track;
                if (edit.FollowLiveKeySelection && owner.historyReplay == edit &&
                    (edit.KeySelectionShift == 0 || !undo || !StillSelectedAfterMove(edit)))
                {
                    // Curve edits keep the current selection. A replayed move drops
                    // the departing keys without reselecting them at the destination.
                    if (edit.KeySelectionShift != 0)
                    {
                        long departing = undo ? edit.KeySelectionShift : 0;
                        foreach (var id in edit.RetainedKeys.Keys)
                            keySelection.Remove((id.layer, id.tick + departing));
                    }
                    keyTick = -1;
                    list.RefreshItems();
                    return;
                }
                keySelection.Clear();
                long delta = undo ? 0 : edit.KeySelectionShift;
                foreach (var pair in edit.RetainedKeys)
                {
                    long tick = pair.Key.tick + delta;
                    if (owner.timelineData.TryGetValue(pair.Key.layer, out var data) &&
                        SequenceKeyAt(data, edit.Property, tick, out var key, out _) && SequenceTick(key.seconds) == tick)
                        keySelection[(pair.Key.layer, tick)] = pair.Value;
                }
                keyTick = -1;
                list.RefreshItems();
            }

            private bool MultipleKeysAtPlayhead => selectedKeyData == keyTrack &&
                keySelection.Count > 1 && keySelection.ContainsKey((owner.selected, keyTick));

            // Tapping a dim marker scrubs and clears the picked clip. Stepping
            // with a clip picked, or navigating to the key, still allows Delete.
            private bool CanDeleteAtPlayhead(bool hidden) => !hidden || clipLayer == owner.selected ||
                (selectedKeyData == keyTrack && keySelection.ContainsKey((owner.selected, keyTick)));

            private bool CanWriteKey(bool deleting = false) => Ready && !SelectionLocked && keyTrack != null &&
                owner.timelineData.TryGetValue(owner.selected, out var track) && track == keyTrack &&
                owner.CanEditTimelineChannel(owner.selected, KeyProperty) && keyTick >= 0 &&
                (deleting ? keyTick == KeyNavigationTick(out _, out bool hidden) && CanDeleteAtPlayhead(hidden)
                          : keyTick == CurrentKeyTick(out _));

            private void EditExistingKeys(int? interpolation)
            {
                if (!CanWriteKey(deleting: !interpolation.HasValue) ||
                    !keyTrack.Keys.TryGetValue(KeyProperty, out var keys)) return;
                bool multiple = MultipleKeysAtPlayhead;
                var rows = new List<KeyRow>();
                if (multiple)
                {
                    if (!SelectedRows(rows, KeyProperty)) { Notice("Selection contains unavailable keys."); return; }
                }
                else
                {
                    int index = FirstKeyAfter(keys, keyTick - 1);
                    if (index >= keys.Length || SequenceTick(keys[index].seconds) != keyTick ||
                        !owner.CanEditTimelineKey(owner.selected, keys[index])) return;
                    rows.Add(new KeyRow { Node = owner.treeNodes[owner.selected], Keys = keys, Indices = { index } });
                }
                string action = interpolation.HasValue ? "Set interpolation on" : "Delete";
                owner.Submit(multiple ? $"{action} selected keys" : $"{action} {(KeyChannel)KeyProperty} key", () =>
                {
                    RecordKeyRows(rows, KeyProperty);
                    if (multiple) RetainKeySelection(followLive: interpolation.HasValue && SpatialTransformOrOpacityKeys);
                    foreach (var row in rows)
                    {
                        foreach (int index in row.Indices)
                        {
                            var key = row.Keys[index];
                            if (interpolation.HasValue)
                            {
                                key.interpolation = interpolation.Value;
                                N.Check(N.ImmAuthoring_KeySet(owner.Doc, row.Node.Info.Id, ref key));
                            }
                            else N.Check(N.ImmAuthoring_KeyRemove(owner.Doc, row.Node.Info.Id, KeyProperty, key.seconds));
                        }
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

            private readonly List<KeyRow> movingKeys = new();
            private long minimumKeyShift, maximumKeyShift;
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
                    bool grip = pointer?.GrippingControl == true || !IsSpatial;
                    // Direct touch still scrubs the hidden span. A grip can
                    // retime a key already selected through Previous or Next.
                    var clock = grip && SpatialTransformOrOpacityKeys ? KeyClockRow(node) : node;
                    if (!KeyTime(clock, SequenceTick(time), out _, out long origin)) return false;
                    grabbedOriginTick = origin;
                    grabbedOrigin = origin / (double)SequenceTicksPerSecond;
                    time -= grabbedOrigin;
                    int property = editingKeys ? (int)channel : (int)KeyChannel.Action;
                    if (!PickLayerKey(clock, data, property, time, origin, track.layout.width, out var key)) return false;
                    long picked = SequenceTick(key.seconds);
                    var id = (node.Info.Id, picked);
                    // A grip on an unselected marker belongs to the clip underneath.
                    if (grip && SpatialTransformOrOpacityKeys && !keySelection.ContainsKey(id)) return false;
                    if (Locked(node) || !owner.PreviewCanEditLayer(node.Info.Id) || !owner.CanEditTimelineKey(node.Info.Id, key))
                    {
                        Notice("This key is locked or read-only.");
                        return true;
                    }
                    if (Playing) owner.document.Pause();
                    if (grip ? !keySelection.ContainsKey(id) : pointer?.Alternate != true)
                        keySelection.Clear();
                    selectedKeyData = data;
                    if (!grip && keySelection.ContainsKey(id)) keySelection.Remove(id);
                    else keySelection[id] = origin;
                    keyTick = -1;
                    movingKeys.Clear();
                    if (grip && !SelectedRows(movingKeys, property))
                    {
                        movingKeys.Clear();
                        Notice("Selection contains locked or unavailable keys.");
                        RepaintKeyRows();
                        return true;
                    }
                    dragRevision = owner.revisions.Presented;
                    draggedTrack = track;
                    draggedData = data;
                    grabbedFraction = fraction;
                    grabbedKey = key;
                    // ALT extends a touch selection. Gripping that selection
                    // still retimes it, even if the other trigger stays down.
                    duplicateKey = grip && !SpatialTransformOrOpacityKeys && pointer?.Alternate == true;
                    if (grip && SpatialTransformOrOpacityKeys)
                        FindKeyShiftLimits();
                    if (grip) CollectSnapTargets(track, node, origin, true);
                    proposedTime = key.seconds;
                    occupied = false;
                    RepaintKeyRows();
                }
                if (draggedTrack != track) return false;
                // The trigger selects. Only a grip can retime a key in the headset.
                if (IsSpatial && pointer?.GrippingControl != true) return true;
                if (Locked(node) || !owner.CanEditTimelineKey(node.Info.Id, grabbedKey)) return true;
                double delta = fraction - grabbedFraction;
                double target = grabbedKey.seconds;
                if (System.Math.Abs(delta) * track.layout.width >= 6)
                {
                    double raw = System.Math.Clamp(grabbedOrigin + grabbedKey.seconds + delta * shownRange, 0, fullRange);
                    target = owner.SnapTime(raw) - grabbedOrigin;
                    if (snapTargets.Count > 0 && raw >= grabbedOrigin)
                    {
                        long tolerance = (long)(shownRange * SequenceTicksPerSecond * 6 / track.layout.width);
                        long snapped = SnapTimelineTick(SequenceTick(raw) - grabbedOriginTick, 0, tolerance, -1);
                        if (snapped >= 0) target = snapped / (double)SequenceTicksPerSecond;
                    }
                }
                target = LimitKeyDrag(target);
                if (target == proposedTime) return true;
                proposedTime = target;
                long shift = SequenceTick(target) - SequenceTick(grabbedKey.seconds);
                occupied = target < 0 || !CanShiftKeys(shift);
                string action = duplicateKey ? "Copy" : "Move";
                clock.text = occupied ? "Cannot place keys" : $"{action} to F{FrameAt(grabbedOrigin + target)}";
                RepaintKeyRows();
                return true;
            }

            private void RepaintKeyRows()
            {
                list.Query<VisualElement>(className: "track").ForEach(row => row.MarkDirtyRepaint());
            }

            // A tap in empty track space still seeks. A drag selects the time span
            // on all crossed rows. The ruler is always available for scrubbing.
            private VisualElement keyRangeTrack;
            private Vector2 rangeStartPoint, rangeEndPoint;
            private bool rangeDragged, extendKeyRange;
            private ulong keyRangeRevision;

            private void BeginKeyRange(VisualElement track, float fraction)
            {
                if (Playing) owner.document.Pause();
                keyRangeTrack = track;
                keyRangeRevision = owner.revisions.Presented;
                extendKeyRange = pointer?.Alternate == true;
                rangeDragged = false;
                rangeStartPoint = rangeEndPoint = KeyRangePoint(fraction);
            }

            private Vector2 KeyRangePoint(float fraction)
            {
                var slider = (ImmWorkspacePointer.Slider)keyRangeTrack.userData;
                return new Vector2(Mathf.Clamp01(fraction), keyRangeTrack.worldBound.yMin + slider.LocalY);
            }

            private void UpdateKeyRange(float fraction)
            {
                var point = KeyRangePoint(fraction);
                if (point == rangeEndPoint) return;
                rangeEndPoint = point;
                rangeDragged |= Mathf.Abs(point.x - rangeStartPoint.x) * keyRangeTrack.layout.width >= 6 ||
                    Mathf.Abs(point.y - rangeStartPoint.y) >= 6;
                if (rangeDragged) RepaintKeyRows();
            }

            private bool CrossesRow(VisualElement track)
            {
                var bounds = track.worldBound;
                return bounds.Overlaps(list.worldBound) &&
                    bounds.yMax >= Mathf.Min(rangeStartPoint.y, rangeEndPoint.y) &&
                    bounds.yMin <= Mathf.Max(rangeStartPoint.y, rangeEndPoint.y);
            }

            private void PaintKeyRange(MeshGenerationContext context)
            {
                var track = context.visualElement;
                if (keyRangeTrack == null || !rangeDragged || !CrossesRow(track)) return;
                var pen = context.painter2D;
                float width = track.contentRect.width;
                pen.strokeColor = new Color32(101, 225, 196, 72);
                pen.lineWidth = track.contentRect.height;
                pen.lineCap = LineCap.Butt;
                pen.BeginPath();
                pen.MoveTo(new Vector2(rangeStartPoint.x * width, 21));
                pen.LineTo(new Vector2(rangeEndPoint.x * width, 21));
                pen.Stroke();
            }

            private void FinishKeyRange(bool commit)
            {
                var track = keyRangeTrack;
                keyRangeTrack = null;
                RepaintKeyRows();
                if (!commit || !editingKeys || !Ready || keyRangeRevision != owner.revisions.Presented) return;
                if (!rangeDragged)
                {
                    double time = shownStart + rangeEndPoint.x * shownRange;
                    Seek(owner.snapKeys ? FrameAt(time) / (double)owner.timelineFrameRate : time);
                    return;
                }
                if (!extendKeyRange) keySelection.Clear();
                long first = TrackTime(Mathf.Min(rangeStartPoint.x, rangeEndPoint.x));
                long last = TrackTime(Mathf.Max(rangeStartPoint.x, rangeEndPoint.x));
                float pixels = track.layout.width / (float)System.Math.Max(1, TrackTime(1) - TrackTime(0));
                list.Query<VisualElement>(className: "track").ForEach(row =>
                {
                    if (!CrossesRow(row) || row.parent?.userData is not LayerNode node || Locked(node)) return;
                    int layer = node.Info.Id;
                    if (!owner.PreviewCanEditLayer(layer) || !owner.CanEditTimelineChannel(layer, KeyProperty) ||
                        !owner.timelineData.TryGetValue(layer, out var data)) return;
                    ProjectLayerKeys(null, node, data, first, System.Math.Max(first + 1, last), pixels, channel,
                        collect: (tick, origin) =>
                        {
                            if (tick + origin <= last) keySelection[(layer, tick)] = origin;
                        });
                });
                FocusSelectedKeys();
            }

            // A regular group gates visibility but does not restart its children's
            // clock. A sequence still owns the clock, including its loop endpoint.
            private LayerNode KeyClockRow(LayerNode node)
            {
                while (node != owner.ScopeNode && node.Parent is LayerNode parent && parent != owner.ScopeNode &&
                    owner.timelineData.TryGetValue(parent.Info.Id, out var data) && !data.IsTimeline)
                    node = parent;
                return node;
            }

            private void FindKeyShiftLimits()
            {
                // Move the selection as one unit. Only the ends of each selected
                // run can meet a stationary key. SelectedRows sorts the indices.
                long frame = SequenceTick(1.0 / owner.timelineFrameRate);
                minimumKeyShift = long.MinValue;
                maximumKeyShift = long.MaxValue;
                foreach (var row in movingKeys)
                {
                    var keys = row.Keys;
                    var indices = row.Indices;
                    var clockRow = KeyClockRow(row.Node);
                    for (int i = 0; i < indices.Count; ++i)
                    {
                        int index = indices[i];
                        long tick = SequenceTick(keys[index].seconds);
                        long origin = keySelection[(row.Node.Info.Id, tick)];
                        // The last selected key in a sequence can reach its loop
                        // endpoint, but cannot pull the selection into another pass.
                        if (i == indices.Count - 1 && clockRow != owner.ScopeNode && clockRow.Parent != owner.ScopeNode)
                        {
                            long start = origin + tick;
                            if (WrapsAt(clockRow, start, 0)) maximumKeyShift = 0;
                            else if (KeyTime(clockRow, start, out _, out long mappedOrigin, out long next) &&
                                mappedOrigin == origin && next != long.MaxValue && WrapsAt(clockRow, next, 0))
                                maximumKeyShift = System.Math.Min(maximumKeyShift, next - start);
                        }
                        long earliest = System.Math.Max(0, -origin);
                        if (index > 0 && (i == 0 || indices[i - 1] != index - 1))
                            earliest = System.Math.Max(earliest, SequenceTick(keys[index - 1].seconds) + frame);
                        minimumKeyShift = System.Math.Max(minimumKeyShift, earliest - tick);
                        if (index + 1 < keys.Length && (i + 1 == indices.Count || indices[i + 1] != index + 1))
                        {
                            long latest = SequenceTick(keys[index + 1].seconds) - frame;
                            maximumKeyShift = System.Math.Min(maximumKeyShift, latest - tick);
                        }
                    }
                }
                // Imported keys may already be closer than a frame. Don't push
                // them apart just because the user picked one up.
                minimumKeyShift = System.Math.Min(0, minimumKeyShift);
                maximumKeyShift = System.Math.Max(0, maximumKeyShift);
            }

            private double LimitKeyDrag(double target)
            {
                if (!SpatialTransformOrOpacityKeys) return target;
                long start = SequenceTick(grabbedKey.seconds);
                long shift = System.Math.Clamp(SequenceTick(target) - start, minimumKeyShift, maximumKeyShift);
                return (start + shift) / (double)SequenceTicksPerSecond;
            }

            private bool CanShiftKeys(long shift)
            {
                if (dragRevision != owner.revisions.Presented || movingKeys.Count == 0) return false;
                foreach (var row in movingKeys)
                {
                    int layer = row.Node.Info.Id;
                    if (Locked(row.Node) || !owner.timelineData.TryGetValue(layer, out var data) ||
                        data != row.Data || !owner.PreviewCanEditLayer(layer)) return false;
                    var clockRow = SpatialTransformOrOpacityKeys ? KeyClockRow(row.Node) : row.Node;
                    foreach (int index in row.Indices)
                    {
                        var source = row.Keys[index];
                        long tick = SequenceTick(source.seconds);
                        long destination = tick + shift;
                        if (!keySelection.TryGetValue((layer, tick), out long origin)) return false;
                        if (KeyDestinationError(clockRow, destination, origin, tick) != null) return false;
                        if (shift == 0 || (!duplicateKey && keySelection.ContainsKey((layer, destination)))) continue;
                        int other = FirstKeyAfter(row.Keys, destination - 1);
                        if (other < row.Keys.Length && SequenceTick(row.Keys[other].seconds) == destination) return false;
                    }
                }
                return true;
            }

            private void ShiftSelection(long delta)
            {
                if (!CanShiftKeys(delta)) { Notice("Cannot place keys"); return; }
                owner.Submit(duplicateKey ? "Copy keys" : "Move keys", () =>
                {
                    RecordKeyRows(movingKeys, KeyProperty);
                    var edit = owner.historyRecording;
                    if (edit.Before.Revision != dragRevision)
                        throw new System.InvalidOperationException("Select keys again after changing the layer.");
                    if (!SpatialTransformOrOpacityKeys)
                    {
                        edit.OriginalKeyTime = grabbedOrigin + grabbedKey.seconds;
                        edit.ResultKeyTime = grabbedOrigin + (SequenceTick(grabbedKey.seconds) + delta) / (double)SequenceTicksPerSecond;
                    }
                    RetainKeySelection(delta, followLive: SpatialTransformOrOpacityKeys);
                    foreach (var row in movingKeys)
                    {
                        int layer = row.Node.Info.Id;
                        if (!duplicateKey)
                            foreach (int i in row.Indices)
                                N.Check(N.ImmAuthoring_KeyRemove(owner.Doc, layer, KeyProperty, row.Keys[i].seconds));
                        foreach (int i in row.Indices)
                        {
                            var key = row.Keys[i];
                            key.seconds = (SequenceTick(key.seconds) + delta) / (double)SequenceTicksPerSecond;
                            N.Check(N.ImmAuthoring_KeySet(owner.Doc, layer, ref key));
                        }
                    }
                    return 0;
                });
            }

            private void FinishLayerKeyDrag(VisualElement track, bool commit)
            {
                if (draggedTrack != track) return;
                draggedTrack = null;
                var data = draggedData;
                draggedData = null;
                lastFrame = -1;
                RepaintKeyRows();
                try
                {
                    if (!commit || occupied || !Ready || SelectionLocked || !(editingKeys || RootActions) ||
                        KeyProperty != grabbedKey.property || !owner.timelineData.TryGetValue(owner.selected, out var selected) ||
                        selected != data || dragRevision != owner.revisions.Presented) return;
                    owner.Run(() =>
                    {
                        long delta = SequenceTick(proposedTime) - SequenceTick(grabbedKey.seconds);
                        if (delta == 0)
                        {
                            if (keySelection.Count > 0 && !keySelection.ContainsKey((owner.selected, SequenceTick(grabbedKey.seconds))))
                                FocusSelectedKeys();
                            else owner.PauseAndSeekTimeline(grabbedOrigin + grabbedKey.seconds);
                        }
                        else if (movingKeys.Count > 0)
                            ShiftSelection(delta);
                    });
                }
                finally { movingKeys.Clear(); }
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

            private void ProjectLayerKeys(Painter2D pen, LayerNode node, TimelineData data, long start, long end,
                float pixels, KeyChannel track, long? snapOrigin = null,
                System.Action<long, long> collect = null)
            {
                if (!data.Keys.TryGetValue((int)track, out var keys) || keys.Length == 0) return;
                // A regular group's hidden spans still show its children's keys.
                // Keep hit collection and snapping on the visible projection.
                var clockRow = pen != null && SpatialTransformOrOpacityKeys && track == channel
                    ? KeyClockRow(node) : node;
                long stride = System.Math.Max(1, (long)System.Math.Ceiling(1 / pixels));
                // Include the outgoing clock when the viewport starts on a wrap.
                for (long root = System.Math.Max(0, start - 1); root < end;)
                {
                    long local = root, next = long.MaxValue;
                    bool frozen = false;
                    long repeatOffset = 0;
                    if (clockRow == owner.ScopeNode || clockRow.Parent == owner.ScopeNode ||
                        (owner.MapToParentTime(clockRow.Parent, root, out local,
                        out next, out frozen, out repeatOffset) && !frozen))
                    {
                        long origin = root - local;
                        long first = System.Math.Max(local, start - origin);
                        for (int i = FirstKeyAfter(keys, first - 1); i < keys.Length; ++i)
                        {
                            long tick = SequenceTick(keys[i].seconds);
                            if (origin + tick > end || origin + tick > next) break;
                            if (origin + tick == next && !WrapsAt(clockRow, next, repeatOffset)) break;
                            if (snapOrigin.HasValue)
                            {
                                long destination = origin + tick - snapOrigin.Value;
                                if (destination >= 0 && (draggedTrack == null || !keySelection.ContainsKey((node.Info.Id, tick)))) snapTargets.Add(destination);
                            }
                            else if (collect != null)
                            {
                                if (repeatOffset == 0 && AuthoredKeyVisible(node, origin, tick)) collect(tick, origin);
                            }
                            else DrawKey(keys[i], tick, origin, repeatOffset != 0);
                        }
                    }
                    root = System.Math.Max(root + stride, next);
                }

                void DrawKey(N.Key key, long tick, long origin, bool repeated)
                {
                    bool selected = keySelection.ContainsKey((node.Info.Id, tick));
                    if (!selected && clockRow != node && !repeated && !AuthoredKeyVisible(node, origin, tick))
                    {
                        Diamond(origin + tick, KeyHeight(key), new Color32(173, 188, 206, 110));
                        return;
                    }
                    bool moving = selected && draggedTrack != null && movingKeys.Count > 0;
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
