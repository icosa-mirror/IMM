using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UIElements;

namespace ImmPlayer
{
    public sealed partial class ImmLiveEditPanel
    {
        private sealed partial class TimelinePanel
        {
            private Mesh grid;
            private Material gridMaterial;
            private Button brushGridButton;

            private Button AddFloorGridButton(VisualElement row)
            {
                Button floor = null;
                floor = Control(row, "Floor grid", () =>
                {
                    ToggleGrid();
                    floor.EnableInClassList("primary", grid != null);
                    brushGridButton?.EnableInClassList("primary", grid != null);
                });
                floor.EnableInClassList("primary", grid != null);
                return floor;
            }

            private void ToggleGrid()
            {
                if (grid != null)
                {
                    ReleaseGrid();
                    return;
                }

                // One line mesh in document metres. Grip navigation transforms it
                // alongside the artwork without changing any layer or drawing.
                const int steps = 20;
                const float spacing = 0.1f;
                const float radius = steps * spacing;
                var points = new Vector3[4 * (2 * steps + 1)];
                var colors = new Color[points.Length];
                var indices = new int[points.Length];
                for (int i = -steps; i <= steps; ++i)
                {
                    float at = i * spacing;
                    int j = (i + steps) * 4;
                    points[j] = new Vector3(-radius, 0, at);
                    points[j + 1] = new Vector3(radius, 0, at);
                    points[j + 2] = new Vector3(at, 0, -radius);
                    points[j + 3] = new Vector3(at, 0, radius);
                    var line = new Color(0.55f, 0.7f, 0.8f, i % 5 == 0 ? 0.52f : 0.2f);
                    colors[j] = colors[j + 1] = i == 0 ? new Color(1, 0.4f, 0.3f, 0.8f) : line;
                    colors[j + 2] = colors[j + 3] = i == 0 ? new Color(0.2f, 0.62f, 1, 0.8f) : line;
                }
                for (int i = 0; i < indices.Length; ++i) indices[i] = i;
                gridMaterial = new Material(Resources.Load<Shader>("ImmStrokePreview"));
                gridMaterial.SetInt("_ZWrite", 0);
                grid = new Mesh { name = "Workspace grid", vertices = points, colors = colors };
                grid.SetIndices(indices, MeshTopology.Lines, 0);
            }

            private void DrawGrid()
            {
                if (grid == null || owner.view == null || !owner.attached) return;
                var parameters = new RenderParams(gridMaterial)
                    { camera = owner.view, shadowCastingMode = ShadowCastingMode.Off };
                Graphics.RenderMesh(parameters, grid, 0, owner.navigation.View);
            }

            private void ReleaseGrid()
            {
                if (grid != null) Object.Destroy(grid);
                if (gridMaterial != null) Object.Destroy(gridMaterial);
                grid = null;
                gridMaterial = null;
            }

            private float unmutedVolume = 1;

            private void BuildPlaybackVolume()
            {
                var row = Element(page, "bar");
                var document = owner.document;
                var label = new Label();
                label.style.width = 180;
                row.Add(label);
                Button mute = null, quieter = null, louder = null;
                mute = Control(row, "Mute", () =>
                {
                    float volume = document.GetVolume();
                    if (volume > 0) unmutedVolume = volume;
                    document.SetVolume(volume > 0 ? 0 : unmutedVolume);
                    RefreshVolume();
                });
                quieter = Control(row, "−10%", () => Adjust(-0.1f));
                louder = Control(row, "+10%", () => Adjust(0.1f));
                mute.style.width = 90;
                row.Add(new Label(document.HasAudio() ? "    Playback only" : "    No audio in this document"));
                RefreshVolume();

                void Adjust(float delta)
                {
                    float volume = document.GetVolume();
                    if (volume > 0) unmutedVolume = volume;
                    document.SetVolume(Mathf.Round((volume + delta) * 100) / 100);
                    RefreshVolume();
                }

                void RefreshVolume()
                {
                    float volume = document.GetVolume();
                    label.text = $"Playback volume    {volume * 100:0}%    ";
                    mute.text = volume > 0 ? "Mute" : "Unmute";
                    mute.EnableInClassList("primary", volume == 0);
                    quieter.SetEnabled(volume > 0);
                    louder.SetEnabled(volume < 1);
                }
            }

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
                Control(rotation, "Transform…", () =>
                {
                    ClosePage();
                    OpenTransformPage();
                });
                var guides = Element(page, "bar");
                AddFloorGridButton(guides);
                guides.Add(new Label("    10 cm squares    /    Red X axis    /    Blue Z axis"));

                var timeline = Element(page, "bar");
                timeline.Add(new Label("Timeline    "));
                Button snap = null, start = null;
                snap = Control(timeline, "Snap to frames", () =>
                {
                    owner.snapKeys = !owner.snapKeys;
                    snap.EnableInClassList("primary", owner.snapKeys);
                });
                snap.EnableInClassList("primary", owner.snapKeys);
                start = Control(timeline, "", () =>
                {
                    startAtPlayhead = !startAtPlayhead;
                    RefreshStart();
                });
                RefreshStart();
                void RefreshStart()
                {
                    start.text = startAtPlayhead ? "New clips · Playhead" : "New clips · Beginning";
                    start.EnableInClassList("primary", startAtPlayhead);
                }
                BuildOnionOptions();
                BuildPlaybackVolume();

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
