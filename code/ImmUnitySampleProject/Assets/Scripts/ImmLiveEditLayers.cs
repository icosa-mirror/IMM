using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;
using UnityEngine.UIElements;
using ImmPlayer.Authoring;
using Stroke = ImmPlayer.Authoring.ImmLiveDrawingEdits.Stroke;
using N = ImmPlayer.ImmLiveEditNative;

namespace ImmPlayer
{
    public sealed partial class ImmLiveEditPanel
    {
        private const int LayerNameProperty = -5;
        private (int id, Action<int> created, bool transferTarget)? pendingNewLayer;
        private (int source, int destination, int parent, string operation, ulong? emptyRevision,
            TimelineEdit selection)? pendingLayerCopy;

        private void WatchLayerCopy(int source, int destination, int parent, string operation, TimelineEdit selection = null)
        {
            // Transfers fill a blank layer in one commit. Bake and Flatten publish
            // intermediate revisions before their final drawing table is ready.
            pendingLayerCopy = (source, destination, parent, operation, selection == null ? null : historyPresented, selection);
        }

        private void CleanUpEmptyLayer()
        {
            if (pendingLayerCopy is not { } pair || awaitingCommit || pending != 0) return;
            pendingLayerCopy = null;
            // A successful flatten removes the source. A successful bake clears the guard
            // when the new frame table is published. Never remove an edited destination.
            if (pair.emptyRevision.HasValue && pair.emptyRevision.Value != historyPresented) return;
            if (!treeNodes.TryGetValue(pair.source, out var source) ||
                !treeNodes.TryGetValue(pair.destination, out var replacement) ||
                replacement.Parent?.Info.Id != pair.parent || (source != replacement.Parent && source.Parent != replacement.Parent) ||
                !timelineData.TryGetValue(pair.destination, out var data) ||
                data.Drawings.Length != 1) return;
            var current = HistoryRevisions();
            if (!HistoryReady(current) || current.Presented != historyPresented ||
                ImmLiveDrawingEdits.GetDrawingInfo(Doc, pair.destination, data.Drawings[0],
                    current.Presented, out var info) != 0 || info.StrokeCount != 0) return;
            Submit($"Remove incomplete {pair.operation}", () =>
            {
                N.Check(N.ImmAuthoring_LayerDestroy(Doc, pair.destination));
                continueDrawingCopy = revision =>
                {
                    selected = pair.source;
                    Refresh();
                    artistPanel?.FocusLayer(selected, $"{pair.operation} cancelled");
                    if (pair.selection != null)
                        Run(() => artistPanel?.RestoreStrokeSelection(pair.selection, true, revision));
                };
                return 0;
            });
        }

        private int QueueLayerName(int layer, string name)
        {
            var bytes = Encoding.UTF8.GetBytes(name);
            return N.ImmAuthoring_LayerSetName(Doc, layer, bytes, (uint)bytes.Length);
        }

        private int InsertionIndex(int parentId) =>
            treeNodes.TryGetValue(selected, out var active) && active.Parent?.Info.Id == parentId
                ? active.Parent.Children.IndexOf(active) : -1;

        private void AddWorkspaceLayer(int parentId, int type, string name, Action<int> created = null,
            bool append = false, bool transferTarget = false)
        {
            var bytes = Encoding.UTF8.GetBytes(name);
            int index = append ? -1 : InsertionIndex(parentId);
            QueueLayerCreation("Create layer", Create, created, transferTarget);

            int Create(out int id)
            {
                if (index >= 0)
                {
                    try { return N.ImmAuthoring_LayerCreateAt(Doc, parentId, type, index, bytes, (uint)bytes.Length, out id); }
                    catch (EntryPointNotFoundException) { /* Older plugins append. */ }
                }
                return N.ImmAuthoring_LayerCreate(Doc, parentId, type, bytes, (uint)bytes.Length, out id);
            }
        }

        private delegate int CreateLayerOperation(out int id);

        private void RememberAddedLayer(int layer, int previous, string label, Matrix4x4? motion = null)
        {
            if (!SupportsPaintLayerHistory(layer)) return;
            // Old plugins only retain a single paint layer. Probe the finished
            // subtree, after all children and their drawings have published.
            if (N.ImmAuthoring_GetPaintLayerHistoryBytes(Doc, layer, out ulong bytes) != 0) return;
            var edit = new TimelineEdit
            {
                Label = label, Property = AnimatedPaintProperty, LayerMotion = motion,
                Layer = layer, FallbackLayer = previous, Passes = Array.Empty<DrawingPass>(),
                Before = new TimelineState(), BatchBytes = checked((long)bytes)
            };
            edit.After = CaptureTimelineState(edit);
            StoreTimelineEdit(edit);
        }

        private void QueueLayerCreation(string label, CreateLayerOperation create, Action<int> created = null,
            bool transferTarget = false)
        {
            Submit(label, () =>
            {
                if (HistoryRevisions().Presented != historyPresented) ClearTimelineHistory();
                int result = create(out int id);
                if (result == 0) pendingNewLayer = (id, created, transferTarget);
                return result;
            });
        }

        private void PopulateLayer(int id, int sourceId, TimelineData source,
            N.Properties properties, N.Pivot pivot, N.Key[] keys, Action<ulong> completed,
            Matrix4x4? layerMotion = null, uint bakeRate = 0, bool copiedPivot = false)
        {
            if (selected != id || !timelineData.TryGetValue(id, out var target))
                throw new InvalidOperationException("The new layer is unavailable.");
            var defaults = ReadClipKeys(id);
            bool copyKeys = defaults.Length != keys.Length;
            for (int i = 0; !copyKeys && i < keys.Length; i++)
                copyKeys = !SameTimelineKey(defaults[i], keys[i]);

            bool paint = source.Drawings.Length != 0 || bakeRate != 0;
            uint rate = bakeRate != 0 ? bakeRate : source.FrameRate;
            Submit("Copy layer properties", () =>
            {
                properties.mask = target.Canonical.visible == properties.visible ? 6u : 7u;
                N.Check(N.ImmAuthoring_LayerSetProperties(Doc, id, ref properties));
                if (!copiedPivot) N.Check(N.ImmAuthoring_LayerSetPivot(Doc, id, ref pivot));
                if (paint && target.Repeat != source.Repeat)
                    N.Check(N.ImmAuthoring_PaintSetMaxRepeatCount(Doc, id, source.Repeat));
                if (!paint && source.IsTimeline)
                    N.Check(ImmLiveDrawingEdits.SetGroupTimeline(Doc, id, true, SequenceTick(source.Duration), source.Repeat));
                continueDrawingCopy = paint && rate != target.FrameRate ? CopyRate : CopyTracks;
                return 0;
            });

            void CopyRate(ulong revision)
            {
                Submit("Copy frame rate", () =>
                {
                    if (selected != id || HistoryRevisions().Presented != revision)
                        throw new InvalidOperationException("The destination changed.");
                    continueDrawingCopy = CopyTracks;
                    try { return N.ImmAuthoring_PaintSetFrameRates(Doc, new[] { id }, new[] { rate }, 1); }
                    catch (EntryPointNotFoundException)
                    {
                        throw new InvalidOperationException("Copying between different frame rates requires an updated plugin.");
                    }
                });
            }

            void CopyTracks(ulong revision)
            {
                if (!copyKeys) { CopyDrawings(revision); return; }
                Submit("Copy layer keys", () =>
                {
                    if (selected != id || HistoryRevisions().Presented != revision)
                        throw new InvalidOperationException("The destination changed.");
                    N.Check(QueueClip(id, defaults, keys));
                    continueDrawingCopy = CopyDrawings;
                    return 0;
                });
            }

            void CopyDrawings(ulong revision)
            {
                if (selected != id) throw new InvalidOperationException("The destination changed.");
                if (paint && bakeRate == 0) CopyFrameSequence((sourceId, source.Drawings), null, false, revision, completed, layerMotion);
                else completed(revision);
            }
        }

        private sealed partial class TimelinePanel
        {
            private bool startAtPlayhead;
            private VisualElement layerBar;
            private Button addPaint, addGroup, addSequence, addViewpoint, addPicture, addModel, layerUp, layerDown, deleteLayer, centreLayer;
            private Button duplicateLayer, mergeLayer;

            // ImmAuthoringLayerType values accepted by LayerCreateAt.
            private enum NewLayer { Group = 0, Paint = 1, Sequence = 3 }

            private void BuildLayerBar()
            {
                layerBar = Element(timelineBody, "bar");
                layerBar.AddToClassList("layer-tools");
                layerBar.style.height = 38;
                addPaint = Control(layerBar, "+ Paint", () => CreateLayer(NewLayer.Paint));
                addGroup = LayerButton("Create a group", LayerIcon.Group, () => CreateLayer(NewLayer.Group));
                addSequence = LayerButton("Create a sequence", LayerIcon.Sequence, () => CreateLayer(NewLayer.Sequence));
                addViewpoint = LayerButton("Create a viewpoint here", LayerIcon.AddViewpoint, CreateViewpoint);
                if (!IsSpatial) addViewpoint.style.display = DisplayStyle.None;
                addCamera = LayerButton("Create a camera at the current view", LayerIcon.Camera, CreateCamera);
                if (!IsSpatial) addCamera.style.display = DisplayStyle.None;
                addPicture = LayerButton("Import a picture", LayerIcon.AddPicture, () =>
                {
                    var parent = CreationParent();
                    if (parent == null) return;
                    if (Playing) owner.document.Pause();
                    OpenFiles(false, parent.Info.Id, ImportKind.Picture);
                });
                addModel = LayerButton("Import a reference model", LayerIcon.AddModel, () =>
                {
                    var parent = CreationParent();
                    if (parent == null) return;
                    if (Playing) owner.document.Pause();
                    OpenFiles(false, parent.Info.Id, ImportKind.Model);
                });
                centreLayer = LayerButton("Centre selected layer in view", LayerIcon.Centre, () =>
                {
                    if (owner.treeNodes.TryGetValue(owner.selected, out var node)) CentreView(node);
                });
                Control(layerBar, "Layer…", OpenLayerPage).tooltip = "Rename or edit selected layer";
                layerUp = Control(layerBar, "↑", () => StepLayer(-1));
                layerDown = Control(layerBar, "↓", () => StepLayer(1));
                layerUp.tooltip = "Move selected layer up";
                layerDown.tooltip = "Move selected layer down";
                duplicateLayer = LayerButton("Duplicate selected layer", LayerIcon.Duplicate, () =>
                {
                    if (!owner.treeNodes.TryGetValue(owner.selected, out var node) || !Movable(node)) return;
                    if (!CanDuplicateLayer(node)) { Notice("This layer cannot be duplicated."); return; }
                    DuplicateLayer(node, Matrix4x4.identity);
                });
                mergeLayer = LayerButton("Merge down", LayerIcon.Merge, () =>
                {
                    if (!owner.treeNodes.TryGetValue(owner.selected, out var node) || !Movable(node)) return;
                    if (node.Info.Type == ImmDocument.LayerType.Group)
                    {
                        if (CanFlatten(node)) ConfirmMerge(node, null);
                        else Notice("Flatten requires a group of visible, unlocked static paint layers.");
                    }
                    else if (MergeSibling(node) is LayerNode lower) ConfirmMerge(node, lower);
                    else Notice("Merge down requires two compatible, visible single-frame paint layers.");
                });
                deleteLayer = LayerButton("Delete the selected layer. A confirmation appears if Undo is unavailable.", LayerIcon.Trash, () =>
                {
                    if (owner.treeNodes.TryGetValue(owner.selected, out var selected)) DeleteLayer(selected);
                });
                deleteClip = Control(layerBar, "Delete clip", DeleteSelectedClip);
                deleteClip.tooltip = "Remove the selected clip and its keys, keeping the layer and drawings";
                deleteClip.SetEnabled(false);
                onion = LayerButton("Toggle onion skin", LayerIcon.Onion, ToggleOnion);
                onion.EnableInClassList("primary", owner.onionEnabled);
                onionRange = Control(layerBar, OnionRangeLabel(), CycleOnionRange);
                onionRange.tooltip = "Onion skin range per side: 1, 2, 3 or all drawings";
                BrushSlider(layerBar, DragOpacity, out fadeFill, out fadeLabel, ReleaseOpacity);
                fadeFill.parent.style.flexBasis = IsSpatial ? 118 : 162;
                fadeFill.parent.style.flexGrow = 0;
                fadeFill.parent.SetEnabled(false);
                feedback = new Label { enableRichText = false, pickingMode = PickingMode.Ignore };
                feedback.AddToClassList("feedback");
                feedback.style.flexGrow = 1;
                feedback.style.minWidth = 0;
                feedback.style.flexBasis = 0;
                layerBar.Add(feedback);
            }

            private enum LayerIcon
            {
                Group, Sequence, AddPicture, Picture, AddModel, Model, Camera, AddViewpoint, Viewpoint, Centre, Duplicate, Merge, Trash, Onion, Transform, Opacity,
                Frames, Visibility, AllKeys, ChildKeys, Reverse, AddKey, AddChildKeys, Paste
            }

            private Button LayerButton(string label, LayerIcon icon, Action action, VisualElement bar = null)
            {
                var button = Control(bar ?? layerBar, "", action);
                if (bar == null) button.style.minWidth = 36;
                button.name = bar == null ? $"Layer{icon}" : $"Track{icon}";
                button.tooltip = label;
                button.generateVisualContent += context => DrawLayerIcon(context, icon);
                return button;
            }

            private static void DrawLayerIcon(MeshGenerationContext context, LayerIcon icon)
            {
                var pen = context.painter2D;
                var centre = context.visualElement.contentRect.center;
                pen.strokeColor = context.visualElement.resolvedStyle.color;
                pen.lineWidth = 1.8f;
                pen.BeginPath();
                void Start(float x, float y) => pen.MoveTo(centre + new Vector2(x, y));
                void To(float x, float y) => pen.LineTo(centre + new Vector2(x, y));
                void Box(float x, float y, float w, float h)
                {
                    Start(x, y); To(x + w, y); To(x + w, y + h); To(x, y + h); pen.ClosePath();
                }
                if (icon is LayerIcon.Group or LayerIcon.Sequence or LayerIcon.AddPicture or LayerIcon.AddModel or LayerIcon.Camera or LayerIcon.AddViewpoint)
                {
                    Start(-13, -6); To(-5, -6);
                    Start(-9, -10); To(-9, -2);
                }
                void Diamond(float x, float y, float radius)
                {
                    Start(x, y - radius); To(x + radius, y); To(x, y + radius); To(x - radius, y); pen.ClosePath();
                }
                switch (icon)
                {
                    case LayerIcon.Frames:
                        Box(-11, -8, 22, 16);
                        Start(-4, -8); To(-4, 8);
                        Start(4, -8); To(4, 8);
                        break;
                    case LayerIcon.Visibility:
                        Start(-12, 0); To(-6, -5); To(0, -7); To(6, -5); To(12, 0);
                        To(6, 5); To(0, 7); To(-6, 5); pen.ClosePath();
                        Diamond(0, 0, 3);
                        break;
                    case LayerIcon.AllKeys:
                        Start(-7, -8); To(-12, -8); To(-12, 8); To(-7, 8);
                        Start(7, -8); To(12, -8); To(12, 8); To(7, 8);
                        Diamond(-4, 0, 3); Diamond(4, 0, 3);
                        break;
                    case LayerIcon.ChildKeys:
                    case LayerIcon.AddChildKeys:
                        Start(-9, -8); To(-9, 7); To(-2, 7);
                        Start(-9, -3); To(-2, -3);
                        if (icon == LayerIcon.ChildKeys)
                        {
                            Diamond(3, -3, 4); Diamond(3, 7, 4);
                        }
                        else
                        {
                            Start(0, 2); To(12, 2); Start(6, -4); To(6, 8);
                        }
                        break;
                    case LayerIcon.Reverse:
                        Start(-10, -4); To(10, -4); To(5, -9);
                        Start(10, 4); To(-10, 4); To(-5, 9);
                        break;
                    case LayerIcon.AddKey:
                        Diamond(0, 0, 12);
                        Start(-5, 0); To(5, 0); Start(0, -5); To(0, 5);
                        break;
                    case LayerIcon.Paste:
                        Start(-4, -8); To(-9, -8); To(-9, 10); To(9, 10); To(9, -8); To(4, -8);
                        Box(-4, -11, 8, 5);
                        Diamond(0, 2, 4);
                        break;
                    case LayerIcon.Group:
                        Start(-9, 1); To(-4, 1); To(-1, -4); To(11, -4); To(11, 9); To(-9, 9); pen.ClosePath();
                        Start(-3, 1); To(11, 1);
                        break;
                    case LayerIcon.Sequence:
                        Box(-3, -8, 15, 16);
                        Start(2, -4); To(8, 0); To(2, 4); pen.ClosePath();
                        break;
                    case LayerIcon.AddViewpoint:
                    case LayerIcon.Viewpoint:
                        float pin = icon == LayerIcon.AddViewpoint ? 4 : 0;
                        Start(pin, 10); To(pin - 6, 0); To(pin - 6, -5); To(pin - 3, -8);
                        To(pin + 3, -8); To(pin + 6, -5); To(pin + 6, 0); pen.ClosePath();
                        Diamond(pin, -2, 2.5f);
                        break;
                    case LayerIcon.Camera:
                        Box(-6, -4, 11, 12);
                        Start(5, 0); To(12, -4); To(12, 8); To(5, 4);
                        break;
                    case LayerIcon.Model:
                    case LayerIcon.AddModel:
                        if (icon == LayerIcon.AddModel) centre.x += 5;
                        Start(0, -10); To(8, -5); To(8, 5); To(0, 10); To(-8, 5); To(-8, -5); pen.ClosePath();
                        Start(-8, -5); To(0, 0); To(8, -5);
                        Start(0, 0); To(0, 10);
                        break;
                    case LayerIcon.Picture:
                        centre.x -= 5;
                        goto case LayerIcon.AddPicture;
                    case LayerIcon.AddPicture:
                        Box(-3, -8, 16, 16);
                        Start(-3, 5); To(3, -1); To(6, 2); To(9, -1); To(13, 3);
                        Start(6, -4); To(9, -4);
                        break;
                    case LayerIcon.Duplicate:
                        Box(-4, -9, 13, 14);
                        Start(-7, -5); To(-9, -5); To(-9, 10); To(4, 10); To(4, 8);
                        break;
                    case LayerIcon.Transform:
                        Start(-10, 0); To(10, 0);
                        Start(0, -10); To(0, 10);
                        Start(-7, -3); To(-10, 0); To(-7, 3);
                        Start(7, -3); To(10, 0); To(7, 3);
                        Start(-3, -7); To(0, -10); To(3, -7);
                        Start(-3, 7); To(0, 10); To(3, 7);
                        break;
                    case LayerIcon.Opacity:
                        Box(-10, -7, 20, 14);
                        for (int x = -8; x <= 0; x += 2) { Start(x, -7); To(x, 7); }
                        break;
                    case LayerIcon.Centre:
                        Start(-10, -4); To(-10, -9); To(-5, -9);
                        Start(10, -4); To(10, -9); To(5, -9);
                        Start(-10, 4); To(-10, 9); To(-5, 9);
                        Start(10, 4); To(10, 9); To(5, 9);
                        Start(-5, 0); To(5, 0);
                        Start(0, -5); To(0, 5);
                        break;
                    case LayerIcon.Merge:
                        Start(-10, -9); To(-10, -3); To(-5, -3);
                        Start(10, -9); To(10, -3); To(5, -3);
                        Start(0, -10); To(0, 2);
                        Start(-4, -2); To(0, 2); To(4, -2);
                        Box(-10, 5, 20, 5);
                        break;
                    case LayerIcon.Trash:
                        Start(-9, -6); To(9, -6);
                        Start(-3, -9); To(3, -9);
                        Start(-7, -4); To(-6, 9); To(6, 9); To(7, -4);
                        Start(-2, -3); To(-2, 6);
                        Start(2, -3); To(2, 6);
                        break;
                    case LayerIcon.Onion:
                        for (int x = -4; x <= 4; x += 8)
                        {
                            Start(x + 8, 0);
                            pen.Arc(centre + new Vector2(x, 0), 8, Angle.Degrees(0), Angle.Degrees(360));
                        }
                        break;
                }
                pen.Stroke();
            }

            private LayerNode CreationParent()
            {
                if (!Ready || !owner.treeNodes.TryGetValue(owner.selected, out var selected)) return null;
                var parent = IsLayerGroup(selected) ? selected : selected.Parent;
                return parent != null && !Locked(parent) ? parent : null;
            }

            private void CreateLayer(NewLayer type, Action<int, int, long> setupCamera = null)
            {
                var parent = CreationParent();
                if (parent == null) return;
                if (type == NewLayer.Paint && selectedCount > 0)
                {
                    if (owner.canSavePaint) TransferSelectionToLayer(true);
                    return;
                }
                if (Playing) owner.document.Pause();
                long tick = 0;
                if (!layersOnly && startAtPlayhead && (!owner.timelineClockValid ||
                    !owner.MapToParentTime(parent, SequenceTick(owner.SnapTime(owner.timelinePlayTime)),
                        out tick, out _, out bool frozen) || frozen))
                {
                    Notice("Move the playhead inside the parent clip.");
                    return;
                }
                string name = NextLayerName(parent, setupCamera != null ? "Camera" : type.ToString());
                int previous = owner.selected;
                owner.AddWorkspaceLayer(parent.Info.Id, (int)type, name, id =>
                {
                    if (setupCamera != null)
                    {
                        setupCamera(id, previous, tick);
                        return;
                    }
                    owner.RememberAddedLayer(id, previous, type switch
                    {
                        NewLayer.Group => "Create group",
                        NewLayer.Sequence => "Create sequence",
                        _ => "Create paint layer"
                    });
                    if (tick > 0) owner.PositionNewClip(id, tick);
                });
                if (!owner.awaitingCommit && owner.pending == 0) Notice(owner.status);
            }

            private void OpenLayerPage()
            {
                if (!Ready || !owner.treeNodes.TryGetValue(owner.selected, out var selected))
                { Notice("Select a layer in the main timeline."); return; }
                var parent = IsLayerGroup(selected) ? selected : selected.Parent;
                if (parent == null || !BeginPage()) return;
                var top = Element(page, "bar");
                var context = new Label($"Layer    /    {selected.Info.Name}") { enableRichText = false };
                context.AddToClassList("file-path");
                top.Add(context);
                Control(top, "Sound...", () =>
                {
                    ClosePage();
                    OpenFiles(false, parent.Info.Id);
                }).SetEnabled(owner.canSavePaint && !Locked(parent));
                if (selected.Parent != null && (IsReference(selected) ||
                    selected.Info.Type is ImmDocument.LayerType.Paint or ImmDocument.LayerType.Group))
                {
                    var duplicate = Control(top, "Duplicate", () =>
                    {
                        ClosePage();
                        DuplicateLayer(selected, Matrix4x4.identity);
                    });
                    duplicate.SetEnabled(CanDuplicateLayer(selected));
                    duplicate.tooltip = "Duplicate the selected layer and its contents";
                }
                if (MergeSibling(selected) is LayerNode lower)
                    Control(top, "Merge down", () => ConfirmMerge(selected, lower));
                else if (selected.Parent != null && IsLayerGroup(selected))
                {
                    var flatten = Control(top, "Flatten", () => ConfirmMerge(selected, null));
                    flatten.tooltip = "Combine visible, unlocked static paint into one layer";
                    flatten.SetEnabled(CanFlatten(selected));
                }
                Control(top, "Move…", () => OpenMovePage(selected))
                    .SetEnabled(!Locked(selected) && selected.Parent != null && selected != owner.ScopeNode);
                Control(top, "Delete", () => DeleteLayer(selected))
                    .SetEnabled(selected.Parent != null && selected != owner.ScopeNode && CanDelete(selected, retainSequences: true));
                Control(top, "Cancel", ClosePage);
                if (Locked(selected)) return;

                var bottom = Element(page, "bar");
                var name = new Label { enableRichText = false };
                name.AddToClassList("title");
                name.AddToClassList("file-path");
                bottom.Add(name);
                var apply = Control(bottom, "Rename", () =>
                {
                    if (!Ready || owner.selected != selected.Info.Id || Locked(selected)) return;
                    if (Playing) owner.document.Pause();
                    owner.layerName = inputText.Trim();
                    owner.RenameSelected();
                    if (owner.awaitingCommit || owner.pending != 0) ClosePage();
                    else name.text = owner.status;
                });
                apply.AddToClassList("primary");
                inputText = selected.Info.Name;
                AddKeyboard(UpdateName);
                UpdateName();

                void UpdateName()
                {
                    name.text = string.IsNullOrWhiteSpace(inputText) ? "Enter a layer name" : inputText;
                    apply.SetEnabled(!string.IsNullOrWhiteSpace(inputText) && inputText.Trim() != selected.Info.Name);
                }
            }

            private bool CanDuplicatePaint(LayerNode node) =>
                owner.canSavePaint && node.Parent != null && !Locked(node) &&
                node.Info.Type == ImmDocument.LayerType.Paint &&
                owner.timelineData.TryGetValue(node.Info.Id, out var data) && data.Drawings.Length > 0;

            private bool CanDuplicateLayer(LayerNode node)
            {
                if (!owner.canSavePaint || node.Parent == null || Locked(node) ||
                    !owner.timelineData.TryGetValue(node.Info.Id, out var data) ||
                    data.Keys.Count != owner.channelIds.Length ||
                    (node.Info.Type != ImmDocument.LayerType.SpawnArea &&
                     data.Keys[(int)KeyChannel.Action].Length != 0)) return false;
                // A viewpoint copy must not take over the original's Make default actions.
                if (IsReference(node)) return true;
                if (node.Info.Type == ImmDocument.LayerType.Paint) return CanDuplicatePaint(node);
                if (node.Info.Type != ImmDocument.LayerType.Group) return false;
                foreach (var child in node.Children)
                    if (!CanDuplicateLayer(child)) return false;
                return true;
            }

            private static bool IsReference(LayerNode node) => node.Info.Type is
                ImmDocument.LayerType.SpawnArea or ImmDocument.LayerType.Model or
                ImmDocument.LayerType.Picture or ImmDocument.LayerType.Sound;

            private bool ReferencesReady(LayerNode node)
            {
                // Probe the source before creating any parents, including on older plugins.
                if (IsReference(node))
                {
                    try { return N.ImmAuthoring_CheckReferenceCopy(owner.Doc, node.Info.Id) == 0; }
                    catch (EntryPointNotFoundException) { return false; }
                }
                foreach (var child in node.Children)
                    if (!ReferencesReady(child)) return false;
                return true;
            }

            private Matrix4x4? lastLayerMotion;
            private ulong motionRevision;

            internal void RememberLayerMotion(int id, Matrix4x4 motion)
            {
                if (transformLayer != id || owner.selected != id || motion == Matrix4x4.identity) return;
                lastLayerMotion = motion;
                motionRevision = owner.revisions.Presented;
            }

            private bool CanRepeatTransform() => SelectionTargetActive
                ? copyTransform.HasValue && SelectionCurrent()
                : lastLayerMotion.HasValue && motionRevision == owner.revisions.Presented &&
                  transformLayer >= 0 && transformLayer == owner.selected && !recordArmed &&
                  owner.treeNodes.TryGetValue(transformLayer, out var node) && CanDuplicateLayer(node);

            private void RepeatTransform()
            {
                if (!Ready || !CanRepeatTransform()) return;
                if (SelectionTargetActive) RepeatCopy();
                else DuplicateLayer(owner.treeNodes[transformLayer], lastLayerMotion.Value);
            }

            private void DuplicateLayer(LayerNode node, Matrix4x4 motion)
            {
                if (!Ready || !CanDuplicateLayer(node)) return;
                if (Playing) owner.document.Pause();
                if (!ReferencesReady(node))
                {
                    Notice("Reference copies require a loaded asset and an updated plugin.");
                    return;
                }
                string name = NextLayerName(node.Parent, $"{node.Info.Name} copy");
                if (node.Info.Type == ImmDocument.LayerType.Paint)
                {
                    CopyLayer(node, node.Parent.Info.Id, name, motion, null);
                    return;
                }

                // Each new parent must be presented before its children can be created.
                var pendingChildren = new Queue<(LayerNode source, int parent)>();
                int copyRoot = -1;
                // Cameras share the native group representation. Copy their lenses
                // once all destination layer IDs exist, without redirecting cuts.
                var track = owner.ReadCameraTrack();
                var lenses = new List<ImmCameraLens>();
                bool cameraRoot = false;
                CopyLayer(node, node.Parent.Info.Id, name, motion, Next);

                void Next(LayerNode source, int copy)
                {
                    if (copyRoot < 0) copyRoot = copy;
                    if (track != null)
                    {
                        int index = Array.FindIndex(track.Lenses, lens => lens.Layer == source.Info.Id);
                        if (index >= 0)
                        {
                            var lens = track.Lenses[index];
                            lens.Layer = copy;
                            lenses.Add(lens);
                            cameraRoot |= copy == copyRoot;
                        }
                    }
                    foreach (var child in source.Children) pendingChildren.Enqueue((child, copy));
                    if (pendingChildren.Count > 0)
                    {
                        var next = pendingChildren.Dequeue();
                        CopyLayer(next.source, next.parent, next.source.Info.Name, Matrix4x4.identity, Next, true);
                        return;
                    }
                    if (lenses.Count == 0) { Finish(); return; }
                    owner.Submit("Copy camera lenses", () =>
                    {
                        int first = track.Lenses.Length;
                        Array.Resize(ref track.Lenses, first + lenses.Count);
                        lenses.CopyTo(track.Lenses, first);
                        N.Check(track.Queue(owner.Doc));
                        owner.continueDrawingCopy = _ => Finish();
                        return 0;
                    });
                }

                void Finish()
                {
                    if (cameraRoot) monitorLayer = copyRoot;
                    else if (node.Info.Type == ImmDocument.LayerType.Group) folded.Add(copyRoot);
                    owner.Refresh();
                    FocusLayer(copyRoot, "Duplicated");
                    owner.RememberAddedLayer(copyRoot, node.Info.Id,
                        cameraRoot ? "Duplicate camera" : IsReference(node) ? "Duplicate reference" :
                        node.Info.IsTimeline ? "Duplicate sequence" : "Duplicate group", motion);
                    RememberLayerMotion(copyRoot, motion);
                }
            }

            private void CopyLayer(LayerNode node, int parent, string name, Matrix4x4 motion,
                Action<LayerNode, int> completed, bool append = false)
            {
                int sourceId = node.Info.Id;
                var source = owner.timelineData[sourceId];
                var properties = source.Canonical;
                bool reference = IsReference(node);
                var pivot = reference ? default : owner.ReadPivot(sourceId);
                var keys = owner.ReadClipKeys(sourceId);
                if (motion != Matrix4x4.identity)
                {
                    properties = WithPose(properties, motion * PoseMatrix(properties.tx, properties.ty, properties.tz,
                        properties.qx, properties.qy, properties.qz, properties.qw, properties.scale, properties.flip));
                    for (int i = 0; i < keys.Length; i++)
                    {
                        ref var key = ref keys[i];
                        if (key.property != (int)KeyChannel.Transform) continue;
                        OffsetPoseKey(ref key, motion);
                    }
                }
                if (reference)
                {
                    var bytes = Encoding.UTF8.GetBytes(name);
                    int index = append ? -1 : owner.InsertionIndex(parent);
                    owner.QueueLayerCreation("Copy reference", (out int id) =>
                        N.ImmAuthoring_QueueReferenceCopy(owner.Doc, sourceId, parent, index, bytes, (uint)bytes.Length, out id),
                        id =>
                        {
                            if (owner.modelSources.TryGetValue(sourceId, out var original)) owner.SetModelSource(id, original);
                            owner.PopulateLayer(id, sourceId, source, properties, pivot, keys,
                                _ => completed(node, id), motion, copiedPivot: true);
                        });
                    return;
                }
                int type = node.Info.Type == ImmDocument.LayerType.Paint ? 1 : 0;
                owner.AddWorkspaceLayer(parent, type, name,
                    id => owner.PopulateLayer(id, sourceId, source, properties, pivot, keys,
                        completed == null ? null : _ => completed(node, id), motion), append);
            }

            private static string NextLayerName(LayerNode parent, string stem)
            {
                var names = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var node in parent.Children) names.Add(node.Info.Name);
                if (!names.Contains(stem)) return stem;
                int number = 2;
                while (names.Contains($"{stem} {number}")) number++;
                return $"{stem} {number}";
            }

            private LayerNode MergeSibling(LayerNode upper)
            {
                if (!CanDuplicatePaint(upper) || !CanDelete(upper) || Hidden(upper)) return null;
                var siblings = upper.Parent.Children;
                int index = siblings.IndexOf(upper);
                if (index < 0 || index + 1 >= siblings.Count) return null;
                var lower = siblings[index + 1];
                if (!CanDuplicatePaint(lower) || !CanDelete(lower) || Hidden(lower) ||
                    upper.Info.PaintNumDrawings != 1 || lower.Info.PaintNumDrawings != 1 ||
                    (upper.Info.PaintNumStrokes == 0 && lower.Info.PaintNumStrokes == 0)) return null;
                var a = owner.timelineData[upper.Info.Id];
                var b = owner.timelineData[lower.Info.Id];
                if (a.Drawings.Length != 1 || b.Drawings.Length != 1 || a.Canonical.opacity != b.Canonical.opacity ||
                    a.CanonicalVisible != b.CanonicalVisible || a.Offset != b.Offset || a.Duration != b.Duration) return null;
                // After the merge there is only one set of keys. Never discard a
                // different animation just because both tracks look alike at this frame.
                foreach (int property in owner.channelIds)
                {
                    if (!a.Keys.TryGetValue(property, out var x) || !b.Keys.TryGetValue(property, out var y) ||
                        x.Length != y.Length) return null;
                    for (int i = 0; i < x.Length; ++i)
                        if (!SameTimelineKey(x[i], y[i])) return null;
                }
                return lower;
            }

            private bool CanFlatten(LayerNode group)
            {
                if (IsCamera(group.Info.Id) || group == owner.ScopeNode || group.Info.Type != ImmDocument.LayerType.Group ||
                    !CanDuplicateLayer(group) || !CanDelete(group) || Hidden(group)) return false;
                bool hasInk = false;
                return Visit(group) && hasInk;

                bool Visit(LayerNode parent)
                {
                    foreach (var child in parent.Children)
                    {
                        var data = owner.timelineData[child.Info.Id];
                        if (IsCamera(child.Info.Id) || Hidden(child) || !data.CanonicalVisible ||
                            data.Canonical.opacity != 1) return false;
                        // Time-varying child channels cannot survive as one static drawing.
                        foreach (var track in data.Keys.Values)
                        {
                            if (track.Length == 0) continue;
                            var key = track[0];
                            if (track.Length != 1 || SequenceTick(key.seconds) != 0 ||
                                !(key.property == 0 && key.boolean != 0 || key.property == 1 && key.value == 1 ||
                                  key.property == (int)KeyChannel.Transform)) return false;
                        }
                        if (child.Info.Type == ImmDocument.LayerType.Group)
                        {
                            if (!Visit(child)) return false;
                        }
                        else
                        {
                            if (data.Drawings.Length != 1 || child.Info.PaintNumDrawings != 1) return false;
                            hasInk |= child.Info.PaintNumStrokes > 0;
                        }
                    }
                    return true;
                }
            }

            private void ConfirmMerge(LayerNode upper, LayerNode lower)
            {
                if (page != null) ClosePage();
                if (Playing) owner.document.Pause();
                ulong revision = owner.revisions.Presented;
                // Count both the source and a replacement of comparable size.
                if (lower == null && Ready && owner.selected == upper.Info.Id && CanFlatten(upper) &&
                    owner.SupportsPaintLayerHistory(upper.Info.Id) &&
                    N.ImmAuthoring_GetPaintLayerHistoryBytes(owner.Doc, upper.Info.Id, out ulong groupBytes) == 0 &&
                    groupBytes <= (HistoryByteLimit - 2 * sizeof(uint)) / 2)
                {
                    FlattenGroup(upper, revision, 2 * (long)groupBytes);
                    return;
                }
                // Budget for the retained lower layer and its transformed strokes.
                if (lower != null && Ready && owner.selected == upper.Info.Id && MergeSibling(upper) == lower &&
                    owner.SupportsPaintLayerHistory(lower.Info.Id) &&
                    N.ImmAuthoring_GetPaintLayerHistoryBytes(owner.Doc, lower.Info.Id, out ulong bytes) == 0 &&
                    bytes <= (HistoryByteLimit - 2 * sizeof(uint)) / 2)
                {
                    owner.Submit("Merge down", () => QueueMerge(upper.Info.Id, lower.Info.Id, revision, (long)bytes));
                    if (!owner.awaitingCommit && owner.pending == 0) Notice(owner.status);
                    return;
                }
                if (!BeginPage()) return;
                var top = Element(page, "bar");
                bool flatten = lower == null;
                var title = new Label(flatten ? "Flatten group?" : "Merge down?");
                title.AddToClassList("title");
                top.Add(title);
                Control(top, "Cancel", ClosePage);
                var names = new Label(flatten ? $"Replace {upper.Info.Name} with one paint layer" :
                    $"Keep {upper.Info.Name} and merge in {lower.Info.Name}") { enableRichText = false };
                names.AddToClassList("file-path");
                page.Add(names);
                var warning = new Label(flatten
                    ? "Removes the group and all its children and clears Undo and Redo."
                    : "Removes the lower layer and clears Undo and Redo. Save a copy first if you need the layers separately.");
                warning.AddToClassList("timing-note");
                page.Add(warning);
                var actions = Element(page, "bar");
                Control(actions, "Keep separate", ClosePage);
                Control(actions, flatten ? "Flatten" : "Merge down", () =>
                {
                    ClosePage();
                    if (!Ready || Playing || owner.selected != upper.Info.Id || owner.revisions.Presented != revision ||
                        !owner.treeNodes.TryGetValue(owner.selected, out var current) || current != upper ||
                        (flatten ? !CanFlatten(upper) : MergeSibling(upper) != lower))
                    { Notice("Reopen Layer before merging."); return; }
                    if (flatten)
                    {
                        owner.Run(() => FlattenGroup(upper, revision));
                        return;
                    }
                    owner.Submit("Merge down", () => QueueMerge(upper.Info.Id, lower.Info.Id, revision));
                    if (!owner.awaitingCommit && owner.pending == 0) Notice(owner.status);
                }).AddToClassList("delete-layer");
            }

            private void FlattenGroup(LayerNode group, ulong revision, long retained = -1)
            {
                int source = group.Info.Id;
                // Resolve the optional export before creating anything. A negative
                // destination is rejected by the ABI before queuing an edit.
                try { N.ImmAuthoring_GroupFlatten(owner.Doc, source, -1); }
                catch (EntryPointNotFoundException)
                { Notice("Flatten requires an updated IMM plugin."); return; }
                if (!TryWorldToInk(source, out var toGroup))
                    throw new InvalidOperationException("Invalid group transform.");
                var strokes = new List<Stroke>();
                float width = 0;
                bool gamma = false, flipped = false;
                Collect(group);
                if (strokes.Count == 0) { Notice("No visible strokes to flatten."); return; }
                var geometry = strokes.ToArray();
                if (!ImmLiveDrawingEdits.FitsDrawingLimits(geometry))
                { Notice("Too many strokes or points for a single drawing."); return; }
                var data = owner.timelineData[source];
                var pivot = owner.ReadPivot(source);
                var keys = owner.ReadClipKeys(source);
                owner.AddWorkspaceLayer(group.Parent.Info.Id, 1, group.Info.Name, id =>
                {
                    owner.WatchLayerCopy(source, id, group.Parent.Info.Id, "Flatten");
                    owner.PopulateLayer(id, source, data, data.Canonical, pivot, keys, expected =>
                        owner.Submit("Flatten group", () =>
                        {
                            if (owner.selected != id || owner.HistoryRevisions().Presented != expected)
                                throw new InvalidOperationException("The destination changed.");
                            var handle = owner.timelineData[id].Drawings[0];
                            if (retained >= 0)
                            {
                                owner.RecordTimelineBefore(source, AnimatedPaintProperty, passes: Array.Empty<DrawingPass>());
                                var edit = owner.historyRecording;
                                edit.FallbackLayer = id;
                                edit.FlattenPair = true;
                                edit.Before.LayerPresent = true;
                                edit.BatchBytes = retained;
                            }
                            N.Check(ImmLiveDrawingEdits.SetDrawingGeometry(owner.Doc, id, handle, geometry,
                                width, gamma, flipped));
                            return retained >= 0 ? N.ImmAuthoring_PaintLayerHistory(owner.Doc, source, 4) :
                                N.ImmAuthoring_GroupFlatten(owner.Doc, source, id);
                        }));
                });

                void Collect(LayerNode node)
                {
                    int layer = node.Info.Id;
                    if (owner.document.GetLayerDiagnostics(layer)?.IsWorldVisible != true)
                        throw new InvalidOperationException("Show all layers in the group before flattening.");
                    if (node.Info.Type == ImmDocument.LayerType.Group)
                    {
                        foreach (var child in node.Children) Collect(child);
                        return;
                    }
                    if (!TryWorldToInk(layer, out var toChild))
                        throw new InvalidOperationException("Invalid paint transform.");
                    Matrix4x4 local = toGroup * toChild.inverse;
                    float scale = local.MultiplyVector(Vector3.right).magnitude;
                    if (!(scale > 0) || !float.IsFinite(scale))
                        throw new InvalidOperationException("Invalid layer scale.");
                    ulong drawing = owner.timelineData[layer].Drawings[0];
                    N.Check(ImmLiveDrawingEdits.GetDrawingInfo(owner.Doc, layer, drawing, revision, out var info));
                    if (info.StrokeCount == 0) return;
                    if (strokes.Count == 0) { gamma = info.ColorSpace != 0; flipped = info.Flipped != 0; }
                    width = Mathf.Max(width, info.BiggestStroke * scale);
                    for (int i = 0; i < info.StrokeCount; ++i)
                    {
                        N.Check(ImmLiveDrawingEdits.ReadStroke(owner.Doc, layer, drawing, revision, i, out var stroke, out _));
                        strokes.Add(TransformStroke(stroke, local, scale));
                    }
                }
            }

            private int QueueMerge(int upper, int lower, ulong revision, long retained = -1)
            {
                if (owner.document.GetLayerDiagnostics(upper)?.IsWorldVisible != true ||
                    owner.document.GetLayerDiagnostics(lower)?.IsWorldVisible != true ||
                    !TryWorldToInk(upper, out var toUpper) || !TryWorldToInk(lower, out var toLower))
                    throw new InvalidOperationException("Show both paint layers before merging.");
                var local = toUpper * toLower.inverse;
                float scale = local.MultiplyVector(Vector3.right).magnitude;
                if (!(scale > 0) || !float.IsFinite(scale))
                    throw new InvalidOperationException("Invalid layer scale.");
                ulong first = owner.timelineData[upper].Drawings[0], second = owner.timelineData[lower].Drawings[0];
                N.Check(ImmLiveDrawingEdits.GetDrawingInfo(owner.Doc, upper, first, revision, out var a));
                N.Check(ImmLiveDrawingEdits.GetDrawingInfo(owner.Doc, lower, second, revision, out var b));
                if (retained >= 0)
                {
                    var strokes = new Stroke[checked((int)b.StrokeCount)];
                    var pass = new DrawingPass { Layer = upper, Drawing = first, Strokes = strokes,
                        Width = b.BiggestStroke * scale };
                    for (int i = 0; i < strokes.Length; i++)
                    {
                        N.Check(ImmLiveDrawingEdits.ReadStroke(owner.Doc, lower, second, revision, i, out var stroke, out _));
                        strokes[i] = TransformStroke(stroke, local, scale);
                        retained += stroke.Points.LongLength * 80 + sizeof(int);
                    }
                    owner.RecordTimelineBefore(lower, AnimatedPaintProperty,
                        passes: strokes.Length == 0 ? Array.Empty<DrawingPass>() : new[] { pass });
                    var edit = owner.historyRecording;
                    if (edit.Before.Revision != revision || retained + edit.Before.Bytes * 2 > HistoryByteLimit)
                        throw new InvalidOperationException("Cannot preserve the merge for undo.");
                    edit.Before.LayerPresent = true;
                    edit.FallbackLayer = edit.SelectionAnchor = upper;
                    edit.BatchBytes = retained;
                    N.Check(owner.QueuePass(edit, edit.Before, false));
                    return N.ImmAuthoring_PaintLayerHistory(owner.Doc, lower, 1);
                }
                var merged = new Stroke[checked((int)(a.StrokeCount + b.StrokeCount))];
                int offset = 0;
                for (int i = 0; i < a.StrokeCount; i++)
                    N.Check(ImmLiveDrawingEdits.ReadStroke(owner.Doc, upper, first, revision, i, out merged[offset++], out _));
                for (int i = 0; i < b.StrokeCount; i++)
                {
                    N.Check(ImmLiveDrawingEdits.ReadStroke(owner.Doc, lower, second, revision, i, out var stroke, out _));
                    merged[offset++] = TransformStroke(stroke, local, scale);
                }
                float width = Mathf.Max(a.StrokeCount > 0 ? a.BiggestStroke : 0,
                    b.StrokeCount > 0 ? b.BiggestStroke * scale : 0);
                var format = a.StrokeCount != 0 ? a : b;
                N.Check(ImmLiveDrawingEdits.SetDrawingGeometry(owner.Doc, upper, first, merged, width,
                    format.ColorSpace != 0, format.Flipped != 0));
                try { return N.ImmAuthoring_PaintMergeDown(owner.Doc, upper, lower); }
                catch (EntryPointNotFoundException)
                { throw new InvalidOperationException("Merge down requires an updated IMM plugin."); }
            }

            private bool CanDelete(LayerNode node, bool retainSequences = false)
            {
                if (Locked(node) || (node.Info.IsTimeline && !retainSequences)) return false;
                if (node.Info.Type == ImmDocument.LayerType.Group)
                {
                    foreach (var child in node.Children)
                        if (!CanDelete(child, retainSequences)) return false;
                    return true;
                }
                return node.Info.Type == ImmDocument.LayerType.Paint ||
                    node.Info.Type is ImmDocument.LayerType.SpawnArea or ImmDocument.LayerType.Picture or ImmDocument.LayerType.Model;
            }

            private void DeleteLayer(LayerNode node)
            {
                if (!Movable(node) || !CanDelete(node, retainSequences: true) || owner.selected != node.Info.Id) return;
                if (page != null) ClosePage();
                int layer = node.Info.Id;
                bool group = node.Info.Type == ImmDocument.LayerType.Group;
                if ((group || node.Info.Type == ImmDocument.LayerType.Paint) && owner.SupportsPaintLayerHistory(layer))
                {
                    int result = N.ImmAuthoring_GetPaintLayerHistoryBytes(owner.Doc, layer, out ulong bytes);
                    if (result != 0 && !(group && result == -3)) { Notice("Layer unavailable for editing."); return; }
                    if (result == 0 && bytes <= HistoryByteLimit - 2 * sizeof(uint))
                    {
                        var siblings = node.Parent.Children;
                        int index = siblings.IndexOf(node);
                        int fallback = index + 1 < siblings.Count ? siblings[index + 1].Info.Id :
                            index > 0 ? siblings[index - 1].Info.Id : node.Parent.Info.Id;
                        owner.Submit(group ? "Delete group" : "Delete paint layer", () =>
                        {
                            owner.RecordTimelineBefore(layer, AnimatedPaintProperty, passes: Array.Empty<DrawingPass>());
                            var edit = owner.historyRecording;
                            edit.FallbackLayer = fallback;
                            edit.Before.LayerPresent = true;
                            edit.BatchBytes = (long)bytes;
                            return N.ImmAuthoring_PaintLayerHistory(owner.Doc, layer, 1);
                        });
                        return;
                    }
                }
                // Destructive removal cannot detach a timeline clock. Only the
                // retained path above can safely remove a nested sequence.
                if (!CanDelete(node))
                {
                    Notice("Sequence needs undo space, paint-only content and no action keys.");
                    return;
                }
                if (!BeginPage()) return;
                ulong revision = owner.revisions.Presented;
                int total = CountLayers(node);
                var top = Element(page, "bar");
                var title = new Label("Delete layer?") { enableRichText = false };
                title.AddToClassList("title");
                top.Add(title);
                Control(top, "Cancel", ClosePage);

                var path = new Label(node.Info.FullName) { enableRichText = false };
                path.AddToClassList("file-path");
                path.AddToClassList("title");
                page.Add(path);
                string scope = total == 1 ? "This removes the selected layer." :
                    total == 2 ? "This removes the group and its child layer." :
                    $"This removes the group and all {total - 1} layers inside it.";
                var warning = new Label($"{scope} This clears Undo and Redo. Save a copy first if you might need to restore it.");
                warning.AddToClassList("timing-note");
                page.Add(warning);
                var bottom = Element(page, "bar");
                var spacer = new VisualElement();
                spacer.style.flexGrow = 1;
                bottom.Add(spacer);
                Control(bottom, "Keep layer", ClosePage);
                Control(bottom, total == 1 ? "Delete layer" : $"Delete {total} layers", () =>
                {
                    ClosePage();
                    if (!Ready || owner.selected != node.Info.Id || owner.revisions.Presented != revision ||
                        !CanDelete(node) || node.Parent == null || node == owner.ScopeNode)
                    {
                        Notice("Reopen Layer before deleting");
                        return;
                    }
                    owner.Submit("Delete layer", () => N.ImmAuthoring_LayerDestroy(owner.Doc, node.Info.Id));
                }).AddToClassList("delete-layer");

                int CountLayers(LayerNode current)
                {
                    int count = 1;
                    foreach (var child in current.Children) count += CountLayers(child);
                    return count;
                }
            }

            internal void FocusLayer(int id, string action = "Added")
            {
                if (!owner.treeNodes.TryGetValue(id, out var node)) return;
                for (var ancestor = node.Parent; ancestor != null; ancestor = ancestor.Parent)
                    folded.Remove(ancestor.Info.Id);
                Select(node);
                RefreshRows();
                int index = rows.FindIndex(row => row.node.Info.Id == id);
                if (index >= 0) list.ScrollToItem(index);
                Notice($"{action} {node.Info.Name}");
            }
        }
    }
}
