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
        private bool onionEnabled = true;
        private bool onionAll;
        private int onionBefore = 3, onionAfter = 3;
        private const float MaxOnionStrength = 1.5f;
        private float onionStrength = 1;

        private sealed partial class TimelinePanel
        {
            private Button onion, onionRange, onionPreviewToggle;
            private StrokeGhost ghosts;

            private void BuildOnionOptions()
            {
                var row = Element(page, "bar");
                onionPreviewToggle = Control(row, "Onion skin", ToggleOnion);
                onionPreviewToggle.EnableInClassList("primary", owner.onionEnabled);
                var strength = Element(page, "bar");
                var earlier = new Button[4];
                var later = new Button[4];
                var levels = new Button[3];
                Counts("    Before    ", true);
                Counts("    After    ", false);
                strength.Add(new Label("Preview strength    "));
                foreach (float value in new[] { 0.5f, 1f, MaxOnionStrength })
                {
                    levels[(int)(value * 2) - 1] = Control(strength, $"{value:P0}", () =>
                    {
                        owner.onionStrength = value;
                        RefreshOptions();
                    });
                }
                RefreshOptions();

                void Counts(string title, bool before)
                {
                    row.Add(new Label(title));
                    for (int i = 0; i <= 3; i++)
                    {
                        int value = i;
                        (before ? earlier : later)[i] = Control(row, $"{i}", () =>
                        {
                            owner.onionAll = false;
                            if (before) owner.onionBefore = value;
                            else owner.onionAfter = value;
                            ReleaseOnion();
                            RefreshOptions();
                        });
                    }
                }

                void RefreshOptions()
                {
                    onionRange.text = OnionRangeLabel();
                    for (int i = 0; i <= 3; i++)
                    {
                        earlier[i].EnableInClassList("primary", !owner.onionAll && owner.onionBefore == i);
                        later[i].EnableInClassList("primary", !owner.onionAll && owner.onionAfter == i);
                    }
                    earlier[0].SetEnabled(owner.onionAfter != 0);
                    later[0].SetEnabled(owner.onionBefore != 0);
                    for (int i = 1; i <= 3; i++)
                        levels[i - 1].EnableInClassList("primary", owner.onionStrength == i * 0.5f);
                }
            }

            private string OnionRangeLabel() => owner.onionAll ? "All" :
                owner.onionBefore == owner.onionAfter ? $"{owner.onionBefore}" :
                $"{owner.onionBefore}/{owner.onionAfter}";

            private void CycleOnionRange()
            {
                int current = owner.onionAll || owner.onionBefore != owner.onionAfter ? 0 : owner.onionBefore;
                owner.onionAll = current == 3;
                if (!owner.onionAll) owner.onionBefore = owner.onionAfter = current + 1;
                onionRange.text = OnionRangeLabel();
                ReleaseOnion();
                DescribeOnionRange();
            }

            private void DescribeOnionRange()
            {
                Notice(owner.onionAll ? "Onion skin    /    All drawings in original colours" :
                    $"Onion skin    /    {owner.onionBefore} before in coral    /    {owner.onionAfter} after in blue");
            }

            private void ToggleOnion()
            {
                owner.onionEnabled = !owner.onionEnabled;
                onion.EnableInClassList("primary", owner.onionEnabled);
                onionPreviewToggle?.EnableInClassList("primary", owner.onionEnabled);
                if (!owner.onionEnabled) ReleaseOnion();
                else DescribeOnionRange();
            }

            private void ReleaseOnion()
            {
                ghosts?.Dispose();
                ghosts = null;
            }

            private void DrawOnion()
            {
                if (!owner.onionEnabled || Playing || !Ready) return;
                // Keep the preview visible while adjusting it in View.
                if (onionPreviewToggle == null && (layersOnly || page != null)) return;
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
                    ghosts ??= new StrokeGhost(owner.onionBefore, owner.onionAfter, owner.onionAll);
                    ghosts.Draw(owner.Doc, layer, track.Drawings, slot, owner.revisions.Presented,
                        inverse.inverse, owner.view, owner.onionStrength);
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
            private int cachedLayer = -1, cachedSlot = -1, cachedDocument = -1;
            private ulong cachedRevision;

            private readonly int beforeCount, afterCount;
            private readonly bool allDrawings;

            internal StrokeGhost(int beforeCount = 1, int afterCount = 1, bool allDrawings = false)
            {
                this.allDrawings = allDrawings;
                this.beforeCount = beforeCount;
                this.afterCount = afterCount;
                material = new Material(Resources.Load<Shader>("ImmStrokePreview"));
                material.SetInt("_ZWrite", 0);
                material.SetInt("_Cull", (int)CullMode.Off);
            }

            internal void Draw(int doc, int layer, ulong[] frames, int slot, ulong revision,
                Matrix4x4 placement, Camera view, float strength)
            {
                if (cachedDocument != doc || cachedLayer != layer || cachedRevision != revision ||
                    !SameOnionExposure(frames, cachedSlot, slot, allDrawings))
                {
                    Rebuild(doc, layer, frames, slot, revision);
                    cachedDocument = doc;
                    cachedLayer = layer;
                    cachedRevision = revision;
                }
                cachedSlot = slot;
                // The mesh carries maximum opacity. Strength changes only update
                // the material, avoiding another read of every neighbouring stroke.
                Render(placement, view, strength / MaxOnionStrength);
            }

            private static bool SameOnionExposure(ulong[] frames, int previous, int slot, bool all)
            {
                if ((uint)previous >= (uint)frames.Length || frames[previous] != frames[slot]) return false;
                // In All mode only the excluded drawing matters. In a numbered
                // range a linked drawing can have different neighbours elsewhere.
                if (all) return true;
                for (int i = Math.Min(previous, slot) + 1; i < Math.Max(previous, slot); ++i)
                    if (frames[i] != frames[slot]) return false;
                return true;
            }

            private static readonly int PreviewOpacity = Shader.PropertyToID("_PreviewOpacity");
            private static readonly int SelectionTint = Shader.PropertyToID("_SelectionTint");

            internal void RenderSelection(Matrix4x4 placement, Camera view, bool moving, float layerOpacity)
            {
                // Keep the paint colours in the mesh so grabbing and releasing
                // only changes the highlight, even for a large selection.
                material.SetVector(SelectionTint, moving ? Vector4.zero : new Vector4(0.2f, 0.94f, 1, 1));
                SetViewFade(moving && previewGeometry.HasDirections);
                float opacity = moving ? layerOpacity : 0.65f * (0.55f + 0.45f * Mathf.Cos(Time.unscaledTime * Mathf.PI));
                Render(placement, view, opacity);
            }

            private float lastPreviewOpacity = 1;

            internal void Render(Matrix4x4 placement, Camera view, float opacity = 1)
            {
                if (mesh.vertexCount == 0 || opacity <= 0) return;
                if (opacity != lastPreviewOpacity)
                {
                    material.SetFloat(PreviewOpacity, opacity);
                    lastPreviewOpacity = opacity;
                }
                var parameters = new RenderParams(material) { camera = view, shadowCastingMode = ShadowCastingMode.Off };
                Graphics.RenderMesh(parameters, mesh, 0, placement);
            }

            private void Rebuild(int doc, int layer, ulong[] frames, int slot, ulong revision)
            {
                var geometry = new Geometry();
                var seen = new HashSet<ulong> { frames[slot] };
                if (allDrawings)
                {
                    foreach (ulong drawing in frames)
                        if (seen.Add(drawing)) AddDrawing(drawing, Color.white, 1);
                    geometry.Apply(mesh);
                    return;
                }
                int previous = slot, next = slot;
                for (int distance = 1; distance <= Math.Max(beforeCount, afterCount); distance++)
                {
                    if (previous >= 0 && distance <= beforeCount)
                        previous = AdjacentDrawing(frames, previous, -1);
                    if (next >= 0 && distance <= afterCount)
                        next = AdjacentDrawing(frames, next, 1);
                    if (distance <= beforeCount && previous >= 0 && seen.Add(frames[previous]))
                        AddDrawing(frames[previous], new Color(1, 0.13f, 0.09f), distance);
                    if (distance <= afterCount && next >= 0 && seen.Add(frames[next]))
                        AddDrawing(frames[next], new Color(0.06f, 0.54f, 1), distance);
                }
                geometry.Apply(mesh);

                void AddDrawing(ulong drawing, Color tint, int distance)
                {
                    N.Check(ImmLiveDrawingEdits.GetDrawingInfo(doc, layer, drawing, revision, out var info));
                    for (int i = 0; i < info.StrokeCount; i++)
                    {
                        N.Check(ImmLiveDrawingEdits.ReadStroke(doc, layer, drawing, revision, i, out var stroke, out _));
                        float opacity = allDrawings ? 0.12f :
                            (stroke.Brush == BrushSectionType.Segment ? 0.32f : 0.18f) / distance;
                        geometry.Add(stroke, tint, opacity * MaxOnionStrength, pointColors: allDrawings);
                    }
                }
            }

            private readonly Geometry previewGeometry = new();

            private ulong wireDrawing;
            private string wireStats;

            internal string DrawWireframe(int doc, int layer, ulong drawing, ulong revision,
                Matrix4x4 placement, Camera view)
            {
                if (cachedLayer != layer || wireDrawing != drawing || cachedRevision != revision)
                {
                    N.Check(ImmLiveDrawingEdits.GetDrawingInfo(doc, layer, drawing, revision, out var info));
                    var geometry = new Geometry { Wireframe = true };
                    var tint = new Color(0.05f, 0.95f, 1f);
                    int points = 0;
                    for (int i = 0; i < info.StrokeCount; ++i)
                    {
                        N.Check(ImmLiveDrawingEdits.ReadStroke(doc, layer, drawing, revision, i, out var stroke, out _));
                        points += stroke.Points.Length;
                        geometry.Add(stroke, tint, 1);
                    }
                    geometry.Apply(mesh);
                    material.SetFloat("_DepthBias", -2);
                    wireStats = $"{info.StrokeCount:N0} strokes   {points:N0} points   {geometry.Triangles:N0} preview triangles";
                    cachedLayer = layer;
                    wireDrawing = drawing;
                    cachedRevision = revision;
                }
                Render(placement, view);
                return wireStats;
            }

            private bool viewFadeEnabled;

            private void SetViewFade(bool fade)
            {
                if (fade == viewFadeEnabled) return;
                viewFadeEnabled = fade;
                if (fade) material.EnableKeyword(ImmStrokePreview.ViewFadeKeyword);
                else material.DisableKeyword(ImmStrokePreview.ViewFadeKeyword);
            }

            internal void SetPaint(IList<ImmLiveDrawingEdits.Stroke> strokes, bool supportsViewFade, bool previousPass = false)
            {
                previewGeometry.Clear();
                foreach (var stroke in strokes)
                    previewGeometry.Add(stroke, Color.white, previousPass ? null : 1f, pointColors: true,
                        viewFade: supportsViewFade && stroke.Visibility == VisibilityType.FadePow2);
                previewGeometry.Apply(mesh);
                SetViewFade(previewGeometry.HasDirections);
            }

            internal void SetEraseTarget(ImmLiveDrawingEdits.Stroke stroke)
            {
                previewGeometry.Clear();
                previewGeometry.Add(stroke, new Color(1f, 0.42f, 0.04f), 1);
                previewGeometry.Apply(mesh);
            }

            internal void SetSweep(SortedList<int, ImmLiveDrawingEdits.Stroke> changes,
                Dictionary<int, (ImmLiveDrawingEdits.Stroke stroke, Bounds bounds)> erasedFrom, bool supportsViewFade)
            {
                previewGeometry.Clear();
                foreach (var pair in changes)
                    previewGeometry.Add(pair.Value, Color.white, 1, true,
                        erasedFrom == null ? null : erasedFrom[pair.Key].stroke.Points,
                        supportsViewFade && pair.Value.Visibility == VisibilityType.FadePow2);
                previewGeometry.Apply(mesh);
                SetViewFade(previewGeometry.HasDirections);
            }

            private sealed class Geometry
            {
                internal bool Wireframe;
                internal int Triangles { get; private set; }
                private readonly List<Vector3> vertices = new();
                private readonly List<Color32> colors = new();
                private List<Vector4> fadeData;
                internal bool HasDirections => fadeData?.Count > 0;
                private readonly List<int> indices = new();
                private readonly Vector2[] section = new Vector2[7];

                internal void Clear()
                {
                    Triangles = 0;
                    vertices.Clear();
                    colors.Clear();
                    fadeData?.Clear();
                    indices.Clear();
                }

                internal void Apply(Mesh mesh)
                {
                    mesh.Clear();
                    if (vertices.Count == 0) return;
                    mesh.indexFormat = vertices.Count > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16;
                    mesh.SetVertices(vertices);
                    mesh.SetColors(colors);
                    if (HasDirections) mesh.SetUVs(0, fadeData);
                    mesh.SetIndices(indices, Wireframe ? MeshTopology.Lines : MeshTopology.Triangles, 0);
                }

                internal void Add(ImmLiveDrawingEdits.Stroke stroke, Color tint, float? alpha = null, bool pointColors = false, PaintPoint[] erasedFrom = null, bool viewFade = false)
                {
                    // Only allocate the stream when the first directional stroke
                    // appears. Zero marks ordinary vertices in a mixed mesh.
                    if (viewFade && !HasDirections)
                    {
                        fadeData ??= new List<Vector4>();
                        while (fadeData.Count < vertices.Count) fadeData.Add(Vector4.zero);
                    }
                    bool writeDirections = viewFade || HasDirections;
                    var points = stroke.Points;
                    int sides = ImmStrokePreview.FillSection(stroke.Brush, section);
                    for (int j = 0; j < points.Length; j++)
                    {
                        var point = points[j];
                        ImmStrokePreview.Basis(points, j, out var tangent, out var u, out var v);
                        var centre = ImmStrokePreview.RingCentre(points, j, tangent);
                        var fade = viewFade ? ImmStrokePreview.FadeData(centre, point.Direction) : Vector4.zero;
                        if (pointColors) tint = point.Color;
                        tint.a = point.Alpha * (alpha ?? (sides == 2 ? 0.32f : 0.18f));
                        if (erasedFrom != null)
                            tint = new Color(1, 0.15f, 0.05f, erasedFrom[j].Alpha - point.Alpha);
                        int start = vertices.Count;
                        for (int k = 0; k < sides; k++)
                        {
                            var offset = section[k] * point.Width;
                            vertices.Add(centre + u * offset.x + v * offset.y);
                            colors.Add(tint);
                            if (writeDirections) fadeData.Add(fade);
                            if (j == 0 || (sides == 2 && k > 0)) continue;
                            int a = start + k, b = start + (k + 1) % sides;
                            if (Wireframe)
                            {
                                // Emit each shared edge once, including the open ribbon's far edge.
                                if (j == 1) { indices.Add(a - sides); indices.Add(b - sides); }
                                indices.Add(a); indices.Add(b);
                                indices.Add(a - sides); indices.Add(a);
                                indices.Add(b - sides); indices.Add(a);
                                if (sides == 2) { indices.Add(b - sides); indices.Add(b); }
                                Triangles += 2;
                                continue;
                            }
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
