using System;
using System.Collections.Generic;
using UnityEngine.UIElements;
using N = ImmPlayer.ImmLiveEditNative;

namespace ImmPlayer
{
    public sealed partial class ImmLiveEditPanel
    {
        private const int PlacementProperty = -6;

        private sealed partial class TimelinePanel
        {
            private enum Placement { Above, Below, Inside }

            private bool Movable(LayerNode node) => Ready && node?.Parent != null &&
                node != owner.ScopeNode && !Locked(node) && layerGrip == null && opacityLayer < 0;

            private void UpdateLayerArrows()
            {
                bool canMove = owner.treeNodes.TryGetValue(owner.selected, out var node) && Movable(node);
                centreLayer.SetEnabled(node != null && owner.view != null && owner.document != null);
                bool group = canMove && IsLayerGroup(node);
                bool paint = canMove && node.Info.Type == ImmDocument.LayerType.Paint;
                duplicateLayer.SetEnabled(canMove && owner.canSavePaint && (paint || group || IsCamera(node.Info.Id) || IsReference(node)));
                mergeLayer.SetEnabled(owner.canSavePaint && (group || (paint && node.Parent.Children[^1] != node)));
                mergeLayer.tooltip = group ? "Flatten group" : "Merge selected layer with the layer below";
                deleteLayer.SetEnabled(canMove &&
                    node.Info.Type is ImmDocument.LayerType.Paint or ImmDocument.LayerType.Group or
                        ImmDocument.LayerType.SpawnArea or ImmDocument.LayerType.Picture or ImmDocument.LayerType.Model);
                bool canExit = canMove && node.Parent != owner.ScopeNode && node.Parent.Parent != null;
                layerUp.SetEnabled(canExit || (canMove && node.Parent.Children[0] != node));
                layerDown.SetEnabled(canExit || (canMove && node.Parent.Children[^1] != node));
            }

            private void StepLayer(int direction)
            {
                if (!owner.treeNodes.TryGetValue(owner.selected, out var source) || !Movable(source)) return;
                var parent = source.Parent;
                int next = parent.Children.IndexOf(source) + direction;
                if (next < 0 || next >= parent.Children.Count)
                {
                    if (parent == owner.ScopeNode || parent.Parent == null) return;
                    int index = parent.Parent.Children.IndexOf(parent);
                    MoveLayer(source, parent.Parent, direction < 0 ? index : index + 1);
                    return;
                }
                var neighbour = parent.Children[next];
                if (IsLayerGroup(neighbour) && !folded.Contains(neighbour.Info.Id))
                    MoveLayer(source, neighbour, direction < 0 ? neighbour.Children.Count : 0);
                else MoveLayer(source, parent, next);
            }

            private void MoveLayer(LayerNode source, LayerNode parent, int position)
            {
                if (parent == null || !IsLayerGroup(parent) || !Movable(source) ||
                    !owner.treeNodes.TryGetValue(source.Info.Id, out var current) || current != source) return;
                if (page != null) ClosePage();
                if (Locked(parent)) { Notice("Destination group is locked."); return; }
                if (source.Parent != parent && parent.Children.Exists(child =>
                    string.Equals(child.Info.Name, source.Info.Name, StringComparison.OrdinalIgnoreCase)))
                { Notice("That group already has a layer with this name."); return; }
                owner.Submit("Move layer", () =>
                {
                    owner.RecordTimelineBefore(source.Info.Id, PlacementProperty);
                    return N.ImmAuthoring_LayerReparent(owner.Doc, source.Info.Id, parent.Info.Id, position);
                });
            }

            private void OpenMovePage(LayerNode source)
            {
                if (!Ready || source.Parent == null || owner.ScopeNode == null) return;
                ClosePage();
                if (!BeginPage()) return;

                var top = Element(page, "bar");
                var title = new Label($"Move    /    {source.Info.Name}") { enableRichText = false };
                title.AddToClassList("title");
                title.AddToClassList("file-path");
                top.Add(title);
                Control(top, "Cancel", ClosePage);

                var targets = new List<(LayerNode node, int depth, int index)>();
                int origin = source.Parent.Children.IndexOf(source);
                int focus = 0;
                void Walk(LayerNode node, int depth, int index)
                {
                    targets.Add((node, depth, index));
                    if (node == source)
                    {
                        focus = targets.Count - 1;
                        return; // A layer cannot become a child of its own subtree.
                    }
                    for (int i = 0; i < node.Children.Count; i++)
                        Walk(node.Children[i], depth + 1, i);
                }
                Walk(owner.ScopeNode, 0, -1);
                var choices = new ListView(targets, 44, MakeRow, BindTarget) { selectionType = SelectionType.None };
                choices.style.flexGrow = 1;
                page.Add(choices);
                if (pointer != null) pointer.ScrollTarget = choices.Q<ScrollView>();
                choices.schedule.Execute(() => choices.ScrollToItem(focus));
                var note = Element(page, "bar");
                note.Add(new Label("Inside places the layer last in a group. Moving between groups keeps the local transform."));

                VisualElement MakeRow()
                {
                    var row = new VisualElement();
                    row.AddToClassList("layer");
                    var label = new Label { enableRichText = false };
                    label.AddToClassList("file-path");
                    row.Add(label);
                    Control(row, "Above", () => Move((int)row.userData, Placement.Above));
                    Control(row, "Below", () => Move((int)row.userData, Placement.Below));
                    Control(row, "Inside", () => Move((int)row.userData, Placement.Inside));
                    return row;
                }

                void BindTarget(VisualElement row, int index)
                {
                    var (node, depth, _) = targets[index];
                    row.userData = index;
                    row.EnableInClassList("chosen", node == source);
                    row[0].style.marginLeft = Math.Min(112, depth * 18);
                    ((Label)row[0]).text = node.Info.Name;
                    for (int i = 1; i <= 3; i++)
                        row[i].SetEnabled(Destination(index, (Placement)(i - 1)).parent != null);
                }

                (LayerNode parent, int index) Destination(int index, Placement placement)
                {
                    var (target, _, sibling) = targets[index];
                    if (target == source) return default;
                    bool inside = placement == Placement.Inside;
                    var parent = inside ? target : target.Parent;
                    if (parent == null || Locked(parent) || !IsLayerGroup(parent) ||
                        (!inside && sibling < 0)) return default;
                    int position = inside ? parent.Children.Count : sibling + (placement == Placement.Below ? 1 : 0);
                    // Native indices refer to the list after removing the moving child.
                    if (parent == source.Parent)
                    {
                        if (position > origin) position--;
                        if (position == origin) return default;
                    }
                    return (parent, position);
                }

                void Move(int index, Placement placement)
                {
                    var (parent, position) = Destination(index, placement);
                    MoveLayer(source, parent, position);
                }
            }
        }
    }
}
