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
                if (selectedCount > 0)
                {
                    DeleteSelectedStrokes();
                    return;
                }
                try
                {
                    if (!TryGrabStroke(aim, PickRadius, out ulong drawing, out var hit)) return;

                    EraseStroke(drawing, hit);
                    if (!owner.awaitingCommit && owner.pending == 0) Notice(owner.status);
                }
                catch (System.Exception error) { Notice(error.Message); }
            }

            private void EraseStroke(ulong drawing, StrokeHit hit)
            {
                owner.Submit("Erase stroke", () =>
                {
                    owner.RecordTimelineBefore(inkLayer, PaintStrokeProperty, drawing, hit.Index);
                    var entry = owner.historyRecording;
                    entry.KeepPlaybackOnPublish = Playing;
                    if (entry.Before.Revision != inkRevision)
                        throw new System.InvalidOperationException("Drawing changed before editing the stroke.");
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
                if (!ResolvePaintTarget(running: true)) return false;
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

            private void PickColour(Pose aim)
            {
                if (page != null || ink.Count != 0 || !Ready || !owner.timelineClockValid) return;
                try
                {
                    var point = TipPosition(aim);
                    var hit = PickPaint(point);
                    if (hit.DistanceSquared > 0) PickPicture(point, ref hit);
                    if (!hit.Found) { Notice("No paint or picture near tip"); return; }
                    var color = hit.Color.gamma;
                    color.a = 1;
                    SetInk(color);
                    Notice($"Picked #{ColorUtility.ToHtmlStringRGB(color)}");
                }
                catch (System.Exception error) { Notice(error.Message); }
            }

            private void PickPicture(Vector3 point, ref StrokeHit hit)
            {
                foreach (var node in owner.treeNodes.Values)
                {
                    if (node.Info.Type != ImmDocument.LayerType.Picture || Hidden(node)) continue;
                    int layer = node.Info.Id;
                    var state = owner.document.GetLayerDiagnostics(layer);
                    if (!state.HasValue || !state.Value.IsWorldVisible || state.Value.WorldOpacity <= 0 ||
                        !TryWorldToInk(layer, out var inverse)) continue;
                    Vector3 local = inverse.MultiplyPoint3x4(point);
                    float distance = local.z * local.z / inverse.MultiplyVector(Vector3.forward).sqrMagnitude;
                    if (distance >= hit.DistanceSquared ||
                        !owner.document.TrySamplePicture2D(layer, local, out var pixel) || pixel.a == 0) continue;
                    hit = new StrokeHit { Found = true, Layer = layer, DistanceSquared = distance,
                        Color = ((Color)pixel).linear };
                    if (distance == 0) break;
                }
            }

            private StrokeHit PickPaint(Vector3 point)
            {
                var hit = new StrokeHit { DistanceSquared = PickRadius * PickRadius };
                long time = SequenceTick(owner.timelinePlayTime);
                ulong revision = owner.HistoryRevisions().Presented;
                foreach (var pair in owner.timelineData)
                {
                    int layer = pair.Key;
                    var data = pair.Value;
                    if (data.Drawings.Length == 0 ||
                        !owner.treeNodes.TryGetValue(layer, out var node) || Hidden(node) ||
                        !owner.TrySampleSequence(node, data, time, out int slot, out _, out _)) continue;
                    var state = owner.document.GetLayerDiagnostics(layer);
                    if (!state.HasValue || !state.Value.IsWorldVisible || state.Value.WorldOpacity <= 0 ||
                        !TryWorldToInk(layer, out var inverse)) continue;
                    FindStroke(layer, data.Drawings[slot], revision, inverse, point, true, ref hit);
                    if (hit.DistanceSquared == 0) break;
                }
                return hit;
            }

            private void FindStroke(int layer, ulong drawing, ulong revision, Matrix4x4 inverse,
                Vector3 position, bool picking, ref StrokeHit hit)
            {
                int doc = owner.Doc;
                N.Check(ImmLiveDrawingEdits.GetDrawingInfo(doc, layer, drawing, revision, out var info));
                Vector3 tip = inverse.MultiplyPoint3x4(position);
                float scaleSquared = inverse.MultiplyVector(Vector3.right).sqrMagnitude;
                DrawingHits mask = null;
                if (!picking && selectedCount > 0 && SelectionCurrent() &&
                    !selectedDrawings.TryGetValue(drawing, out mask)) return;
                // Compare in metres across layers. Prefer newer strokes within a layer on a tie.
                for (int i = (int)info.StrokeCount - 1; i >= 0 && hit.DistanceSquared > 0; i--)
                {
                    if (mask != null && !mask.ContainsKey(i)) continue;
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
