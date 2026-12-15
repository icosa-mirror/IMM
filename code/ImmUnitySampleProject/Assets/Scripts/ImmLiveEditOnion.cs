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
            private OnionMesh ghosts;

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
                if (!owner.onionEnabled || Playing || !Ready || files != null) return;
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
                    ghosts ??= new OnionMesh();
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
        private sealed class OnionMesh : IDisposable
        {
            private readonly Mesh mesh = new Mesh { name = "Neighbour drawings" };
            private readonly Material material;
            private readonly Vector2[] section = new Vector2[7];
            private int cachedLayer = -1, cachedSlot = -1;
            private ulong cachedRevision;

            internal OnionMesh()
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
                if (mesh.vertexCount == 0) return;
                var parameters = new RenderParams(material) { camera = view, shadowCastingMode = ShadowCastingMode.Off };
                Graphics.RenderMesh(parameters, mesh, 0, placement);
            }

            private void Rebuild(int doc, int layer, ulong[] frames, int slot, ulong revision)
            {
                var vertices = new List<Vector3>();
                var colors = new List<Color32>();
                var indices = new List<int>();
                ulong current = frames[slot], previous = 0;
                for (int i = slot - 1; i >= 0; i--)
                {
                    if (frames[i] == current) continue;
                    previous = frames[i];
                    AddDrawing(previous, new Color(1, 0.13f, 0.09f));
                    break;
                }
                for (int i = slot + 1; i < frames.Length; i++)
                {
                    if (frames[i] == current) continue;
                    if (frames[i] != previous) AddDrawing(frames[i], new Color(0.06f, 0.54f, 1));
                    break;
                }
                mesh.Clear();
                if (vertices.Count == 0) return;
                mesh.indexFormat = vertices.Count > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16;
                mesh.SetVertices(vertices);
                mesh.SetColors(colors);
                mesh.SetTriangles(indices, 0);

                void AddDrawing(ulong drawing, Color tint)
                {
                    N.Check(ImmLiveDrawingEdits.GetDrawingInfo(doc, layer, drawing, revision, out var info));
                    for (int i = 0; i < info.StrokeCount; i++)
                    {
                        N.Check(ImmLiveDrawingEdits.ReadStroke(doc, layer, drawing, revision, i, out var stroke, out _));
                        var points = stroke.Points;
                        int sides = ImmStrokePreview.FillSection(stroke.Brush, section);
                        for (int j = 0; j < points.Length; j++)
                        {
                            var point = points[j];
                            ImmStrokePreview.Basis(points, j, out _, out var u, out var v);
                            tint.a = point.Alpha * (sides == 2 ? 0.32f : 0.18f);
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
            }

            public void Dispose()
            {
                UnityEngine.Object.Destroy(mesh);
                UnityEngine.Object.Destroy(material);
            }
        }
    }
}
