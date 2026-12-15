using System;
using System.Collections.Generic;
using ImmPlayer.Authoring;
using ImmPlayer.Exporter;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UIElements;
using N = ImmPlayer.ImmLiveEditNative;

namespace ImmPlayer
{
    public sealed partial class ImmLiveEditPanel
    {
        private bool onionEnabled;

        private sealed partial class TimelinePanel
        {
            private Button onion;
            private StrokeGhost ghosts;

            private void ToggleOnion()
            {
                owner.onionEnabled = !owner.onionEnabled;
                onion.EnableInClassList("primary", owner.onionEnabled);
                if (!owner.onionEnabled) ReleaseOnion();
                else Notice("Previous in coral · Next in blue");
            }

            private void ReleaseOnion()
            {
                ghosts?.Dispose();
                ghosts = null;
            }

            private void DrawOnion()
            {
                if (!owner.onionEnabled || Playing || !Ready || page != null) return;
                int slot = CurrentSlot();
                int layer = owner.selected;
                if (slot < 0 || owner.workspaceHidden.Contains(layer)) return;
                var track = owner.timelineData[layer];
                if (track.Drawings.Length < 2) return;
                var state = owner.document.GetLayerDiagnostics(layer);
                if (!state.HasValue || !state.Value.IsWorldVisible || state.Value.WorldOpacity <= 0) return;
                try
                {
                    if (!TryWorldToInk(layer, out var inverse)) return;
                    ghosts ??= new StrokeGhost();
                    ghosts.Draw(owner.Doc, layer, track.Drawings, slot, owner.revisions.Presented,
                        inverse.inverse, owner.view);
                }
                catch (Exception error)
                {
                    ToggleOnion();
                    Notice($"Onion skin unavailable: {error.Message}");
                }
            }
        }

        // Keep neighbours in the active layer's local space. Moving the document
        // only updates placement, and holding a frame does not duplicate a ghost.
        private sealed class StrokeGhost : IDisposable
        {
            private readonly Mesh mesh = new Mesh { name = "Stroke ghost" };
            private readonly Material material;
            private int cachedLayer = -1, cachedSlot = -1;
            private ulong cachedRevision;

            internal StrokeGhost()
            {
                material = new Material(Resources.Load<Shader>("ImmStrokePreview"));
                material.SetInt("_ZWrite", 0);
                material.SetInt("_Cull", (int)CullMode.Off);
            }

            internal void Draw(int doc, int layer, ulong[] frames, int slot, ulong revision,
                Matrix4x4 placement, Camera view)
            {
                if (cachedLayer != layer || cachedSlot != slot || cachedRevision != revision)
                {
                    Rebuild(doc, layer, frames, slot, revision);
                    cachedLayer = layer;
                    cachedSlot = slot;
                    cachedRevision = revision;
                }
                Render(placement, view);
            }

            internal void Render(Matrix4x4 placement, Camera view)
            {
                if (mesh.vertexCount == 0) return;
                var parameters = new RenderParams(material) { camera = view, shadowCastingMode = ShadowCastingMode.Off };
                Graphics.RenderMesh(parameters, mesh, 0, placement);
            }

            private void Rebuild(int doc, int layer, ulong[] frames, int slot, ulong revision)
            {
                var geometry = new Geometry();
                int previous = AdjacentDrawing(frames, slot, -1);
                int next = AdjacentDrawing(frames, slot, 1);
                if (previous >= 0) AddDrawing(frames[previous], new Color(1, 0.13f, 0.09f));
                if (next >= 0 && (previous < 0 || frames[previous] != frames[next]))
                    AddDrawing(frames[next], new Color(0.06f, 0.54f, 1));
                geometry.Apply(mesh);

                void AddDrawing(ulong drawing, Color tint)
                {
                    N.Check(ImmLiveDrawingEdits.GetDrawingInfo(doc, layer, drawing, revision, out var info));
                    for (int i = 0; i < info.StrokeCount; i++)
                    {
                        N.Check(ImmLiveDrawingEdits.ReadStroke(doc, layer, drawing, revision, i, out var stroke, out _));
                        geometry.Add(stroke, tint);
                    }
                }
            }

            private readonly Geometry previewGeometry = new();

            internal void SetStroke(ImmLiveDrawingEdits.Stroke stroke, bool pointColors = false, PaintPoint[] erasedFrom = null)
            {
                var geometry = previewGeometry;
                geometry.Clear();
                geometry.Add(stroke, new Color(0.2f, 0.94f, 1), pointColors ? 1 : 0.65f, pointColors, erasedFrom);
                geometry.Apply(mesh);
            }

            private sealed class Geometry
            {
                private readonly List<Vector3> vertices = new();
                private readonly List<Color32> colors = new();
                private readonly List<int> indices = new();
                private readonly Vector2[] section = new Vector2[7];

                internal void Clear()
                {
                    vertices.Clear();
                    colors.Clear();
                    indices.Clear();
                }

                internal void Apply(Mesh mesh)
                {
                    mesh.Clear();
                    if (vertices.Count == 0) return;
                    mesh.indexFormat = vertices.Count > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16;
                    mesh.SetVertices(vertices);
                    mesh.SetColors(colors);
                    mesh.SetTriangles(indices, 0);
                }

                internal void Add(ImmLiveDrawingEdits.Stroke stroke, Color tint, float? alpha = null, bool pointColors = false, PaintPoint[] erasedFrom = null)
                {
                    var points = stroke.Points;
                    int sides = ImmStrokePreview.FillSection(stroke.Brush, section);
                    for (int j = 0; j < points.Length; j++)
                    {
                        var point = points[j];
                        ImmStrokePreview.Basis(points, j, out _, out var u, out var v);
                        if (pointColors) tint = point.Color;
                        tint.a = point.Alpha * (alpha ?? (sides == 2 ? 0.32f : 0.18f));
                        if (erasedFrom != null)
                            tint = new Color(1, 0.15f, 0.05f, erasedFrom[j].Alpha - point.Alpha);
                        int start = vertices.Count;
                        for (int k = 0; k < sides; k++)
                        {
                            var offset = section[k] * point.Width;
                            vertices.Add(point.Position + u * offset.x + v * offset.y);
                            colors.Add(tint);
                            if (j == 0 || (sides == 2 && k > 0)) continue;
                            int a = start + k, b = start + (k + 1) % sides;
                            indices.Add(a - sides); indices.Add(b - sides); indices.Add(a);
                            indices.Add(b - sides); indices.Add(b); indices.Add(a);
                        }
                    }
                }
            }

            public void Dispose()
            {
                UnityEngine.Object.Destroy(mesh);
                UnityEngine.Object.Destroy(material);
            }
        }
    }
}
