using System;
using System.Text;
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

        private sealed partial class TimelinePanel
        {
            private enum LayerAction { Paint, Group, Rename }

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
                    apply.text = renaming ? "Rename" : "Create";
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
                    else owner.AddWorkspaceLayer(parent.Info.Id, action == LayerAction.Paint ? 1 : 0, value);
                    if (owner.awaitingCommit || owner.pending != 0) ClosePage();
                    else name.text = owner.status;
                }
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
