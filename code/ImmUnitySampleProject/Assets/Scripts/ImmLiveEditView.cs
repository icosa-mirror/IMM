using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UIElements;
using N = ImmPlayer.ImmLiveEditNative;

namespace ImmPlayer
{
    public sealed partial class ImmLiveEditPanel
    {
        private bool floorGridVisible;

        private sealed partial class TimelinePanel
        {
            private Mesh grid;
            private Material gridMaterial;
            private Button floorGridShortcut;
            private StrokeGhost wireframe;
            private Button wireButton;
            private Label wireDetail;

            private void ReleaseWireframe()
            {
                wireframe?.Dispose();
                wireframe = null;
                wireButton?.EnableInClassList("primary", false);
                if (wireDetail != null) wireDetail.text = "";
            }

            private void DrawWireframe()
            {
                if (wireframe == null || !owner.attached) return;
                try
                {
                    string status = WireframeStatus();
                    if (wireDetail != null && wireDetail.text != status) wireDetail.text = status;
                }
                catch (System.Exception error)
                {
                    ReleaseWireframe();
                    if (wireDetail != null) wireDetail.text = "Wireframe unavailable";
                    Notice($"Wireframe unavailable: {error.Message}");
                }
            }

            private string WireframeStatus()
            {
                if (Playing) return "Pause to inspect geometry";
                if (!Ready || owner.view == null || selectionGrip != null) return "Waiting for drawing";
                int layer = owner.selected;
                int slot = CurrentSlot();
                if (slot < 0) return "Select a paint drawing";
                var state = owner.document.GetLayerDiagnostics(layer);
                if (owner.workspaceHidden.Contains(layer) || !state.HasValue || !state.Value.IsWorldVisible ||
                    state.Value.WorldOpacity <= 0 || !TryWorldToInk(layer, out var inverse))
                    return "Layer hidden";
                return wireframe.DrawWireframe(owner.Doc, layer, owner.timelineData[layer].Drawings[slot],
                    owner.revisions.Presented, inverse.inverse, owner.view);
            }

            private Button AddFloorGridButton(VisualElement row)
            {
                Button floor = null;
                floor = Control(row, "Floor grid", () =>
                {
                    ToggleGrid();
                    owner.floorGridVisible = grid != null;
                    floor.EnableInClassList("primary", grid != null);
                    floorGridShortcut?.EnableInClassList("primary", grid != null);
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

            private Mesh boxMesh;
            private Material boxMaterial;
            private bool legacyBounds;

            private static void PaintBox(MeshGenerationContext context)
            {
                var pen = context.painter2D;
                var button = context.visualElement;
                var center = button.contentRect.center;
                pen.strokeColor = button.ClassListContains("primary") ? Color.black : new Color32(156, 175, 195, 255);
                pen.lineWidth = 1.6f;
                pen.BeginPath();
                for (int face = 0; face < 2; face++)
                {
                    var origin = center + new Vector2(-9 + 5 * face, -4 - 5 * face);
                    pen.MoveTo(origin);
                    pen.LineTo(origin + new Vector2(13, 0));
                    pen.LineTo(origin + new Vector2(13, 13));
                    pen.LineTo(origin + new Vector2(0, 13));
                    pen.ClosePath();
                }
                for (int i = 0; i < 4; i++)
                {
                    var point = center + new Vector2((i & 1) == 0 ? -9 : 4, i < 2 ? -4 : 9);
                    pen.MoveTo(point);
                    pen.LineTo(point + new Vector2(5, -5));
                }
                pen.Stroke();
            }

            private bool ReadLayerBox(LayerNode node, out Bounds bounds, out Matrix4x4 placement)
            {
                bounds = default;
                placement = default;
                int id = node.Info.Id;
                var pose = N.Pivot.Empty;
                if (!legacyBounds)
                {
                    try
                    {
                        if (N.ImmAuthoring_LayerGetBounds(owner.Doc, id, ref pose, out var box) != 0) return false;
                        bounds = box.ToUnityBounds();
                    }
                    catch (System.EntryPointNotFoundException) { legacyBounds = true; }
                }
                if (legacyBounds)
                {
                    var current = owner.document.GetLayerInfo(node.Index);
                    if (!current.HasValue || current.Value.id != id || current.Value.hasBBox == 0 ||
                        N.ImmAuthoring_LayerGetWorldTransform(owner.Doc, id, ref pose) != 0) return false;
                    bounds = current.Value.bbox.ToUnityBounds();
                }
                placement = LayerPlacement(pose);
                var size = bounds.size;
                return placement.determinant != 0 && size.x >= 0 && size.y >= 0 && size.z >= 0 &&
                    float.IsFinite(bounds.center.sqrMagnitude + size.sqrMagnitude);
            }

            private void DrawLayerBoxes()
            {
                if (owner.view == null || !owner.attached || owner.workspaceBoxes.Count == 0) return;
                foreach (int id in owner.workspaceBoxes)
                {
                    if (!owner.treeNodes.TryGetValue(id, out var node) || Hidden(node) || !owner.PreviewCanEditLayer(id) ||
                        !ReadLayerBox(node, out var bounds, out var placement)) continue;
                    if (boxMesh == null) BuildBoxMesh();
                    var parameters = new RenderParams(boxMaterial)
                        { camera = owner.view, shadowCastingMode = ShadowCastingMode.Off };
                    var size = Vector3.Max(bounds.size, Vector3.one * 0.00001f);
                    var matrix = placement * Matrix4x4.TRS(bounds.center, Quaternion.identity, size);
                    Graphics.RenderMesh(parameters, boxMesh, 0, matrix);
                    Graphics.RenderMesh(parameters, boxMesh, 1, matrix);
                }
            }

            private void BuildBoxMesh()
            {
                boxMaterial = new Material(Resources.Load<Shader>("ImmStrokePreview"));
                boxMaterial.SetInt("_ZWrite", 0);
                var corners = new Vector3[16];
                var colors = new Color[16];
                var lines = new int[24];
                int edge = 0;
                for (int i = 0; i < 8; i++)
                {
                    corners[i] = corners[i + 8] = new Vector3(i & 1, (i >> 1) & 1, i >> 2) - Vector3.one * 0.5f;
                    colors[i] = new Color(0.1f, 0.7f, 0.9f, 0.07f);
                    colors[i + 8] = new Color(0.1f, 0.9f, 1f, 0.85f);
                    for (int bit = 1; bit <= 4; bit <<= 1)
                    {
                        if ((i & bit) != 0) continue;
                        lines[edge++] = i + 8;
                        lines[edge++] = i + bit + 8;
                    }
                }
                boxMesh = new Mesh { name = "Layer bounds", vertices = corners, colors = colors, subMeshCount = 2 };
                boxMesh.SetIndices(new[]
                {
                    0,2,3, 0,3,1, 4,5,7, 4,7,6, 0,1,5, 0,5,4,
                    2,6,7, 2,7,3, 0,4,6, 0,6,2, 1,3,7, 1,7,5
                }, MeshTopology.Triangles, 0);
                boxMesh.SetIndices(lines, MeshTopology.Lines, 1);
            }

            private float unmutedVolume = 1;
            private ImmDocument volumeDocument;
            private Button playbackMute;

            private void TogglePlaybackMute()
            {
                var document = owner.document;
                if (document == null || !document.IsLoaded) return;
                float volume = document.GetVolume();
                if (volume > 0) unmutedVolume = volume;
                document.SetVolume(volume > 0 ? 0 : unmutedVolume);
                playbackMute.EnableInClassList("primary", document.GetVolume() == 0);
            }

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
                    TogglePlaybackMute();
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
                    playbackMute.EnableInClassList("primary", volume == 0);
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
                Control(actions, "Fit scene", () => CentreView(owner.ScopeNode, detail));
                owner.treeNodes.TryGetValue(owner.selected, out var selected);
                Control(actions, "Focus layer", () => CentreView(selected, detail)).SetEnabled(selected != null);
                Control(actions, "Reset view", () =>
                {
                    owner.ResetWorkspaceView();
                    ClosePage();
                });
                if (selected != null) title.text = $"View    /    {selected.Info.Name}";
                title.AddToClassList("file-path");

                var guides = Element(page, "bar");
                AddFloorGridButton(guides);
                guides.Add(new Label("10 cm squares    /    Red X axis    /    Blue Z axis"));

                BuildOnionOptions();
                BuildPlaybackVolume();
            }

            private void AddWireframeTool(VisualElement guides)
            {
                wireDetail = new Label();
                wireDetail.AddToClassList("file-path");
                wireButton = Control(guides, "Wireframe", () =>
                {
                    if (wireframe == null)
                    {
                        wireframe = new StrokeGhost();
                        wireButton.EnableInClassList("primary", true);
                    }
                    else
                    {
                        ReleaseWireframe();
                    }
                });
                wireButton.tooltip = "Inspect the selected layer’s current drawing while paused";
                wireButton.EnableInClassList("primary", wireframe != null);
                guides.Add(wireDetail);

            }

            private void CentreView(LayerNode node, Label detail = null)
            {
                if (node == null) return;
                if (!ReadLayerBox(node, out var bounds, out var placement) ||
                    !owner.navigation.Focus(bounds, placement, owner.view.transform))
                {
                    string message = $"No drawable bounds for {node.Info.Name}.";
                    if (detail != null) detail.text = message;
                    else Notice(message);
                    return;
                }
                owner.document.SetTransform(owner.navigation.View);
                if (page != null) ClosePage();
            }
        }
    }
}
