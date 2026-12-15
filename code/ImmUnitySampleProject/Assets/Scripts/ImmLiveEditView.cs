using UnityEngine.UIElements;

namespace ImmPlayer
{
    public sealed partial class ImmLiveEditPanel
    {
        private sealed partial class TimelinePanel
        {
            private void OpenViewPage()
            {
                if (!BeginPage()) return;
                var header = Element(page, "bar");
                var title = new Label("View") { enableRichText = false };
                title.AddToClassList("title");
                header.Add(title);
                Control(header, "Done", ClosePage);

                var actions = Element(page, "bar");
                var detail = new Label("Bring the scene or the selected layer within reach. Grips still rotate and scale the view.")
                    { enableRichText = false };
                detail.AddToClassList("timing-note");
                page.Add(detail);
                Control(actions, "Fit scene", () => Focus(owner.ScopeNode));
                owner.treeNodes.TryGetValue(owner.selected, out var selected);
                Control(actions, "Focus layer", () => Focus(selected)).SetEnabled(selected != null);
                Control(actions, "Reset view", () =>
                {
                    owner.ResetWorkspaceView();
                    ClosePage();
                });
                if (selected != null) title.text = $"View    /    {selected.Info.Name}";
                title.AddToClassList("file-path");

                var rotation = Element(page, "bar");
                rotation.Add(new Label("Grip rotation    "));
                Button free = null, level = null;
                free = Control(rotation, "Free", () => SetUpright(false));
                level = Control(rotation, "Yaw only", () => SetUpright(true));
                SetUpright(owner.restrictRotationToYaw);

                void SetUpright(bool upright)
                {
                    owner.restrictRotationToYaw = upright;
                    free.EnableInClassList("primary", !upright);
                    level.EnableInClassList("primary", upright);
                }

                void Focus(LayerNode node)
                {
                    if (node == null) return;
                    int id = node.Info.Id;
                    // Read the current bounds, including animated child transforms.
                    int index = System.Array.FindIndex(owner.layers, layer => layer.Id == id);
                    if (index < 0) return;
                    var current = owner.document.GetLayerInfoManaged(index);
                    if (!current.HasValue || current.Value.Id != id || !current.Value.HasBounds ||
                        !TryWorldToInk(id, out var inverse) ||
                        !owner.navigation.Focus(current.Value.Bounds, inverse.inverse, owner.view.transform))
                    {
                        detail.text = $"No drawable bounds for {node.Info.Name}.";
                        return;
                    }
                    owner.document.SetTransform(owner.navigation.View);
                    ClosePage();
                }
            }
        }
    }
}
