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
                if (files != null || ink.Count != 0) return;
                try
                {
                    if (!ResolvePaintTarget()) return;
                    int doc = owner.Doc;
                    N.Check(ImmLiveDrawingEdits.GetFrameDrawing(doc, inkLayer, inkSlot, out ulong drawing));
                    N.Check(ImmLiveDrawingEdits.GetDrawingInfo(doc, inkLayer, drawing, inkRevision, out var info));
                    Vector3 tip = worldToInk.MultiplyPoint3x4(TipPosition(aim));
                    float reach = worldToInk.MultiplyVector(Vector3.right * 0.01f).magnitude;
                    float best = reach * reach;
                    int hit = -1;
                    Stroke target = default;
                    ImmLiveDrawingEdits.StrokeInfo source = default;

                    // Sample only on the button edge. Prefer the most recent mark on a tie.
                    for (int i = (int)info.StrokeCount - 1; i >= 0 && best > 0; i--)
                    {
                        N.Check(ImmLiveDrawingEdits.ReadStroke(doc, inkLayer, drawing, inkRevision,
                            i, out var stroke, out var metadata));
                        for (int j = 1; j < stroke.Points.Length; j++)
                        {
                            float distance = DistanceSquared(tip, stroke.Points[j - 1], stroke.Points[j], stroke.Brush);
                            if (distance >= best) continue;
                            hit = i;
                            target = stroke;
                            source = metadata;
                            best = distance;
                        }
                    }
                    if (hit < 0) { Notice("No stroke near the tip on this layer."); return; }

                    owner.Submit("Erase stroke", () =>
                    {
                        owner.RecordTimelineBefore(inkLayer, PaintStrokeProperty, drawing, hit);
                        var entry = owner.historyRecording;
                        if (entry.Before.Revision != inkRevision)
                            throw new System.InvalidOperationException("Drawing changed before erase.");
                        entry.Stroke = target;
                        entry.Erased = true;
                        entry.Gamma = source.ColorSpace != 0;
                        entry.Flipped = source.Flipped != 0;
                        return owner.QueuePaintStroke(entry, entry.Before, true);
                    });
                    if (!owner.awaitingCommit && owner.pending == 0) Notice(owner.status);
                }
                catch (System.Exception error) { Notice(error.Message); }
            }

            private static float DistanceSquared(Vector3 tip, PaintPoint a, PaintPoint b, BrushSectionType shape)
            {
                Vector3 segment = b.Position - a.Position;
                float length = segment.sqrMagnitude;
                if (length == 0) return float.PositiveInfinity;
                float t = Mathf.Clamp01(Vector3.Dot(tip - a.Position, segment) / length);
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
