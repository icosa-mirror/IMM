using System;
using System.Text;
using UnityEngine;
using UnityEngine.UIElements;
using N = ImmPlayer.ImmLiveEditNative;

namespace ImmPlayer
{
    public sealed partial class ImmLiveEditPanel
    {
        private const int LayerNameProperty = -5;
        private int pendingNewLayer = -1;
        private Action<int> onLayerCreated;

        private int QueueLayerName(int layer, string name)
        {
            var bytes = Encoding.UTF8.GetBytes(name);
            return N.ImmAuthoring_LayerSetName(Doc, layer, bytes, (uint)bytes.Length);
        }

        private void AddWorkspaceLayer(int parentId, int type, string name, Action<int> created = null)
        {
            var bytes = Encoding.UTF8.GetBytes(name);
            QueueLayerCreation("Create layer", (out int id) =>
                N.ImmAuthoring_LayerCreate(Doc, parentId, type, bytes, (uint)bytes.Length, out id), created);
        }

        private delegate int CreateLayerOperation(out int id);

        private void QueueLayerCreation(string label, CreateLayerOperation create, Action<int> created = null)
        {
            Submit(label, () =>
            {
                if (HistoryRevisions().Presented != historyPresented) ClearTimelineHistory();
                int result = create(out int id);
                if (result == 0)
                {
                    pendingNewLayer = id;
                    onLayerCreated = created;
                }
                return result;
            });
        }

        private void PopulatePaintLayer(int id, int sourceId, TimelineData source,
            N.Properties properties, N.Pivot pivot, N.Key[] keys)
        {
            if (selected != id || !timelineData.TryGetValue(id, out var target))
                throw new InvalidOperationException("The new layer is unavailable.");
            var defaults = ReadClipKeys(id);
            bool copyKeys = defaults.Length != keys.Length;
            for (int i = 0; !copyKeys && i < keys.Length; i++)
                copyKeys = !SameTimelineKey(defaults[i], keys[i]);

            Submit("Copy paint layer properties", () =>
            {
                properties.mask = target.Canonical.visible == properties.visible ? 6u : 7u;
                N.Check(N.ImmAuthoring_LayerSetProperties(Doc, id, ref properties));
                N.Check(N.ImmAuthoring_LayerSetPivot(Doc, id, ref pivot));
                if (target.Repeat != source.Repeat)
                    N.Check(N.ImmAuthoring_PaintSetMaxRepeatCount(Doc, id, source.Repeat));
                continueDrawingCopy = CopyTracks;
                return 0;
            });

            void CopyTracks(ulong revision)
            {
                if (!copyKeys) { CopyDrawings(revision); return; }
                Submit("Copy paint layer keys", () =>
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
                CopyFrameSequence((sourceId, source.Drawings), null, false, revision);
            }
        }

        private sealed partial class TimelinePanel
        {
            private enum LayerAction { Paint, Group, Rename }
            private bool startAtPlayhead;

            private void OpenLayerPage()
            {
                if (!Ready || !owner.treeNodes.TryGetValue(owner.selected, out var selected))
                { Notice("Select a layer in the main timeline."); return; }
                var parent = selected.Info.Type == ImmDocument.LayerType.Group ? selected : selected.Parent;
                if (parent == null || !BeginPage()) return;

                var top = Element(page, "bar");
                var action = LayerAction.Paint;
                Button paint = null, group = null, rename = null, apply = null;
                Label context = null, name = null;
                paint = Control(top, "New paint", () => ChooseAction(LayerAction.Paint));
                group = Control(top, "New group", () => ChooseAction(LayerAction.Group));
                rename = Control(top, "Rename", () => ChooseAction(LayerAction.Rename));
                Control(top, "Sound...", () =>
                {
                    ClosePage();
                    OpenFiles(false, parent.Info.Id);
                }).SetEnabled(owner.canSavePaint && !Locked(parent));
                paint.SetEnabled(!Locked(parent));
                group.SetEnabled(!Locked(parent));
                rename.SetEnabled(!Locked(selected));
                if (selected.Info.Type == ImmDocument.LayerType.Paint)
                    Control(top, "Duplicate", () =>
                    {
                        ClosePage();
                        DuplicatePaintLayer(selected, Matrix4x4.identity);
                    }).SetEnabled(CanDuplicatePaint(selected));
                Control(top, "Move…", () => OpenMovePage(selected))
                    .SetEnabled(!Locked(selected) && selected.Parent != null && selected != owner.ScopeNode);
                Control(top, "Delete…", () => ConfirmDeletion(selected))
                    .SetEnabled(selected.Parent != null && selected != owner.ScopeNode && CanDelete(selected));
                context = new Label { enableRichText = false };
                context.AddToClassList("file-path");
                top.Add(context);
                Control(top, "Cancel", ClosePage);

                var bottom = Element(page, "bar");
                name = new Label { enableRichText = false };
                name.AddToClassList("title");
                name.AddToClassList("file-path");
                bottom.Add(name);
                apply = Control(bottom, "Create", Apply);
                apply.AddToClassList("primary");
                AddKeyboard(UpdateName);
                ChooseAction(action);

                void ChooseAction(LayerAction next)
                {
                    action = next;
                    paint.EnableInClassList("primary", action == LayerAction.Paint);
                    group.EnableInClassList("primary", action == LayerAction.Group);
                    rename.EnableInClassList("primary", action == LayerAction.Rename);
                    bool renaming = action == LayerAction.Rename;
                    apply.text = renaming ? "Rename" : startAtPlayhead ? "Create at playhead" : "Create";
                    context.text = renaming ? $"Selected  /  {selected.Info.Name}" : $"Inside  /  {parent.Info.Name}";
                    inputText = renaming ? selected.Info.Name : NextLayerName(parent, action.ToString());
                    UpdateName();
                }

                void UpdateName()
                {
                    name.text = string.IsNullOrWhiteSpace(inputText) ? "Enter a layer name" : inputText;
                    apply.SetEnabled(!Locked(action == LayerAction.Rename ? selected : parent) &&
                        !string.IsNullOrWhiteSpace(inputText) &&
                        (action != LayerAction.Rename || inputText.Trim() != selected.Info.Name));
                }

                void Apply()
                {
                    if (!Ready || owner.selected != selected.Info.Id) return;
                    string value = inputText.Trim();
                    if (Playing) owner.document.Pause();
                    if (action == LayerAction.Rename)
                    {
                        owner.layerName = value;
                        owner.RenameSelected();
                    }
                    else
                    {
                        long tick = 0;
                        if (startAtPlayhead && (!owner.timelineClockValid ||
                            !owner.MapToParentTime(parent, SequenceTick(owner.SnapTime(owner.timelinePlayTime)),
                                out tick, out _, out bool frozen) || frozen))
                        {
                            name.text = "Move the playhead inside the parent clip.";
                            return;
                        }
                        owner.AddWorkspaceLayer(parent.Info.Id, action == LayerAction.Paint ? 1 : 0, value,
                            tick > 0 ? id => owner.PositionNewClip(id, tick) : null);
                    }
                    if (owner.awaitingCommit || owner.pending != 0) ClosePage();
                    else name.text = owner.status;
                }
            }

            private bool CanDuplicatePaint(LayerNode node) =>
                owner.canSavePaint && node.Parent != null && !Locked(node) &&
                node.Info.Type == ImmDocument.LayerType.Paint &&
                owner.timelineData.TryGetValue(node.Info.Id, out var data) && data.Drawings.Length > 0;

            private void DuplicatePaintLayer(LayerNode node, Matrix4x4 motion)
            {
                if (!Ready || !CanDuplicatePaint(node)) return;
                if (Playing) owner.document.Pause();
                int sourceId = node.Info.Id;
                var source = owner.timelineData[sourceId];
                var properties = source.Canonical;
                var pivot = owner.ReadPivot(sourceId);
                var keys = owner.ReadClipKeys(sourceId);
                if (motion != Matrix4x4.identity)
                {
                    var pose = new N.Key();
                    SetPoseKey(ref pose, motion * PoseMatrix(properties.tx, properties.ty, properties.tz,
                        properties.qx, properties.qy, properties.qz, properties.qw, properties.scale, properties.flip));
                    properties.tx = pose.tx;
                    properties.ty = pose.ty;
                    properties.tz = pose.tz;
                    properties.qx = pose.qx;
                    properties.qy = pose.qy;
                    properties.qz = pose.qz;
                    properties.qw = pose.qw;
                    properties.scale = pose.scale;
                    properties.flip = pose.flip;
                    for (int i = 0; i < keys.Length; i++)
                    {
                        ref var key = ref keys[i];
                        if (key.property != (int)KeyChannel.Transform) continue;
                        var local = PoseMatrix(key.tx, key.ty, key.tz, key.qx, key.qy, key.qz, key.qw, key.scale, key.flip);
                        SetPoseKey(ref key, motion * local);
                    }
                }
                string name = NextLayerName(node.Parent, $"{node.Info.Name} copy");
                owner.AddWorkspaceLayer(node.Parent.Info.Id, 1, name,
                    id => owner.PopulatePaintLayer(id, sourceId, source, properties, pivot, keys));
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

            private bool CanDelete(LayerNode node)
            {
                if (node.Info.IsTimeline || Locked(node)) return false;
                if (node.Info.Type == ImmDocument.LayerType.Group)
                    return node.Children.TrueForAll(CanDelete);
                return node.Info.Type == ImmDocument.LayerType.Paint ||
                    node.Info.Type == ImmDocument.LayerType.SpawnArea;
            }

            private void ConfirmDeletion(LayerNode node)
            {
                if (!Ready || !CanDelete(node)) return;
                ClosePage();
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
