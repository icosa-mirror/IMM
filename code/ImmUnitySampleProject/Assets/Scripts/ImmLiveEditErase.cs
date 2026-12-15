using UnityEngine;
using ImmPlayer.Authoring;
using ImmPlayer.Exporter;
using N = ImmPlayer.ImmLiveEditNative;
using Stroke = ImmPlayer.Authoring.ImmLiveDrawingEdits.Stroke;

namespace ImmPlayer
{
    public sealed partial class ImmLiveEditPanel
    {
        private sealed partial class TimelinePanel
        {
            private void QuickErase(Pose aim)
            {
                if (page != null || ink.Count != 0) return;
                if (selection.Count > 0)
                {
                    DeleteSelectedStrokes();
                    return;
                }
                EditStroke(aim, false, PickRadius);
            }

            private void EditStroke(Pose aim, bool recolour, float radius)
            {
                if (page != null || ink.Count != 0) return;
                try
                {
                    if (!TryGrabStroke(aim, radius, out ulong drawing, out var hit)) return;

                    CommitWholeStroke(drawing, hit, recolour);
                    if (!owner.awaitingCommit && owner.pending == 0) Notice(owner.status);
                }
                catch (System.Exception error) { Notice(error.Message); }
            }

            private void CommitWholeStroke(ulong drawing, StrokeHit hit, bool recolour)
            {
                owner.Submit(recolour ? "Recolour stroke" : "Erase stroke", () =>
                {
                    int property = recolour ? StrokeColorsProperty : PaintStrokeProperty;
                    owner.RecordTimelineBefore(inkLayer, property, drawing, hit.Index);
                    var entry = owner.historyRecording;
                    if (entry.Before.Revision != inkRevision)
                        throw new System.InvalidOperationException("Drawing changed before editing the stroke.");
                    if (recolour)
                        return owner.RecolourPoints(entry, owner.brushColor.linear, 0, entry.Before.Colors.Length - 1);
                    entry.Stroke = hit.Stroke;
                    entry.Erased = true;
                    entry.Gamma = hit.Source.ColorSpace != 0;
                    entry.Flipped = hit.Source.Flipped != 0;
                    return owner.QueuePaintStroke(entry, entry.Before, true);
                });
            }

            private bool TryGrabStroke(Pose aim, float radius, out ulong drawing, out StrokeHit hit)
            {
                drawing = 0;
                hit = new StrokeHit { DistanceSquared = radius * radius };
                if (!ResolvePaintTarget()) return false;
                N.Check(ImmLiveDrawingEdits.GetFrameDrawing(owner.Doc, inkLayer, inkSlot, out drawing));
                FindStroke(inkLayer, drawing, inkRevision, worldToInk, TipPosition(aim), false, ref hit);
                if (!hit.Found) Notice("No stroke near tip");
                return hit.Found;
            }

            private const float PickRadius = 0.01f;

            private struct StrokeHit
            {
                internal bool Found;
                internal float DistanceSquared;
                internal int Layer, Index;
                internal Stroke Stroke;
                internal ImmLiveDrawingEdits.StrokeInfo Source;
                internal Color Color;
            }

            private void PickFromStroke(Pose aim)
            {
                if (page != null || ink.Count != 0 || !Ready || !owner.timelineClockValid) return;
                try
                {
                    var hit = new StrokeHit { DistanceSquared = PickRadius * PickRadius };
                    long time = SequenceTick(owner.timelinePlayTime);
                    ulong revision = owner.HistoryRevisions().Presented;
                    foreach (var pair in owner.timelineData)
                    {
                        int layer = pair.Key;
                        var data = pair.Value;
                        if (data.Drawings.Length == 0 || owner.workspaceHidden.Contains(layer) ||
                            !owner.treeNodes.TryGetValue(layer, out var node) ||
                            !owner.TrySampleSequence(node, data, time, out int slot, out _, out _)) continue;
                        var state = owner.document.GetLayerDiagnostics(layer);
                        if (!state.HasValue || !state.Value.IsWorldVisible || state.Value.WorldOpacity <= 0 ||
                            !TryWorldToInk(layer, out var inverse)) continue;
                        FindStroke(layer, data.Drawings[slot], revision, inverse, TipPosition(aim), true, ref hit);
                        if (hit.DistanceSquared == 0) break;
                    }
                    if (!hit.Found) { Notice("No paint near tip"); return; }
                    if (pointer.Alternate)
                    {
                        FocusLayer(hit.Layer, "Selected");
                        return;
                    }
                    var color = hit.Color.gamma;
                    color.a = 1;
                    SetInk(color);
                    Notice($"Picked #{ColorUtility.ToHtmlStringRGB(color)}");
                }
                catch (System.Exception error) { Notice(error.Message); }
            }

            private void FindStroke(int layer, ulong drawing, ulong revision, Matrix4x4 inverse,
                Vector3 position, bool picking, ref StrokeHit hit)
            {
                int doc = owner.Doc;
                N.Check(ImmLiveDrawingEdits.GetDrawingInfo(doc, layer, drawing, revision, out var info));
                Vector3 tip = inverse.MultiplyPoint3x4(position);
                float scaleSquared = inverse.MultiplyVector(Vector3.right).sqrMagnitude;
                // Compare in metres across layers. Prefer newer strokes within a layer on a tie.
                for (int i = (int)info.StrokeCount - 1; i >= 0 && hit.DistanceSquared > 0; i--)
                {
                    if (!picking && selection.Count > 0 && SelectionCurrent() && !selection.ContainsKey(i)) continue;
                    N.Check(ImmLiveDrawingEdits.ReadStroke(doc, layer, drawing, revision,
                        i, out var stroke, out var metadata));
                    for (int j = 1; j < stroke.Points.Length; j++)
                    {
                        var a = stroke.Points[j - 1];
                        var b = stroke.Points[j];
                        float distance = DistanceSquared(tip, a, b, stroke.Brush, out float t) / scaleSquared;
                        if (distance >= hit.DistanceSquared || (picking && Mathf.Lerp(a.Alpha, b.Alpha, t) <= 0)) continue;
                        if (picking && stroke.Visibility == VisibilityType.FadePow2)
                        {
                            var eye = inverse.MultiplyPoint3x4(owner.view.transform.position);
                            var ray = Vector3.Lerp(a.Position, b.Position, t) - eye;
                            if (Vector3.Dot(Vector3.Lerp(a.Direction, b.Direction, t), ray) <= 0) continue;
                        }
                        hit.Found = true;
                        hit.Layer = layer;
                        hit.Index = i;
                        hit.Stroke = stroke;
                        hit.Source = metadata;
                        hit.DistanceSquared = distance;
                        hit.Color = Color.Lerp(a.Color, b.Color, t);
                    }
                }
            }

            private static float DistanceSquared(Vector3 tip, PaintPoint a, PaintPoint b, BrushSectionType shape, out float t)
            {
                Vector3 segment = b.Position - a.Position;
                float length = segment.sqrMagnitude;
                if (length == 0) { t = 0; return float.PositiveInfinity; }
                t = Mathf.Clamp01(Vector3.Dot(tip - a.Position, segment) / length);
                Vector3 delta = tip - (a.Position + t * segment);
                float width = Mathf.Lerp(a.Width, b.Width, t);
                Vector3 tangent = segment.normalized;
                Vector3 u = Vector3.Cross(Vector3.Lerp(a.Normal, b.Normal, t), tangent).normalized;
                Vector3 v = Vector3.Cross(tangent, u);
                float x = Vector3.Dot(delta, u), y = Vector3.Dot(delta, v);
                if (shape == BrushSectionType.Square || shape == BrushSectionType.Segment)
                {
                    x = Mathf.Clamp(x, -width, width);
                    y = shape == BrushSectionType.Segment ? 0 : Mathf.Clamp(y, -width, width);
                }
                else
                {
                    float aspect = shape == BrushSectionType.Ellipse ? 0.3f : 1;
                    float radius = Mathf.Sqrt(x * x + y * y / (aspect * aspect));
                    if (radius > width) { x *= width / radius; y *= width / radius; }
                }
                return (delta - u * x - v * y).sqrMagnitude;
            }
        }
    }
}
