using ImmPlayer.Exporter;
using UnityEngine;
using Stroke = ImmPlayer.Authoring.ImmLiveDrawingEdits.Stroke;

namespace ImmPlayer
{
    public sealed partial class ImmLiveEditPanel
    {
        private sealed partial class TimelinePanel
        {
            private float grabCore, colourCore;
            private bool paintOpacity;

            private static float SweepFalloff(Vector3 position, Vector3 from, Vector3 delta,
                float lengthSquared, float reach)
            {
                Vector3 offset = position - from;
                float t = lengthSquared > 0 ? Mathf.Clamp01(Vector3.Dot(offset, delta) / lengthSquared) : 0;
                return reach > 0 ? 1 - (offset - delta * t).sqrMagnitude / (reach * reach) : 0;
            }

            private static PaintPoint[] EditablePoints(PointTarget target, int index)
            {
                if (!target.Changes.TryGetValue(index, out var stroke))
                {
                    var original = target.Source.Strokes[index].stroke;
                    stroke = new Stroke(original.Brush, original.Visibility, (PaintPoint[])original.Points.Clone());
                    target.Changes.Add(index, stroke);
                }
                return stroke.Points;
            }

            private static void PreviewSculpt(PointTarget target, Camera view)
            {
                if (target.VisibleAtStart != target.Source.Drawing || target.Changes.Count == 0) return;
                target.Preview ??= new StrokeGhost();
                target.Preview.SetSelection(target.Changes.Values);
                target.Preview.Render(target.Inverse.inverse, view);
            }

            private void SweepThickness(PointTarget target, Vector3 tip, float pressure)
            {
                var source = target.Source;
                Vector3 from = source.Previous;
                source.Previous = tip;
                Vector3 delta = tip - from;
                float lengthSquared = delta.sqrMagnitude;
                float radius = owner.brushWidth * target.Inverse.MultiplyVector(Vector3.right).magnitude;
                var path = new Bounds(from, Vector3.zero);
                path.Encapsulate(tip);
                path.Expand(2 * radius);
                // Integrate time under the tool, including when held still. Limit a hitch
                // to one short step so a stalled frame cannot inflate the drawing.
                float step = radius * 0.35f * pressure * Mathf.Min(Time.unscaledDeltaTime, 0.05f);
                if (pointer.Alternate) step = -step;
                for (int index = 0; index < source.Strokes.Length; index++)
                {
                    var (stroke, bounds) = source.Strokes[index];
                    if (!bounds.Intersects(path) || (target.Mask != null && !target.Mask.ContainsKey(index))) continue;
                    var points = target.Changes.TryGetValue(index, out var changed) ? changed.Points : stroke.Points;
                    for (int i = 0; i < points.Length; i++)
                    {
                        float reach = radius + stroke.Points[i].Width;
                        float falloff = SweepFalloff(points[i].Position, from, delta, lengthSquared, reach);
                        if (falloff <= 0) continue;
                        // Approximate the fraction of a fast sample spent inside the sphere.
                        float fraction = lengthSquared > 0
                            ? Mathf.Min(1, 2 * reach * Mathf.Sqrt(falloff / lengthSquared)) : 1;
                        float minimum = Mathf.Min(stroke.Points[i].Width, radius * 0.001f);
                        float width = Mathf.Max(minimum, points[i].Width + step * fraction * falloff);
                        if (width == points[i].Width) continue;
                        points = EditablePoints(target, index);
                        points[i].Width = width;
                    }
                }
                PreviewSculpt(target, owner.view);
            }

            // Grab binds points once. Passing through another stroke while pulling
            // must not acquire new points or change the original falloff.
            private void BindGrab(PointTarget target)
            {
                var source = target.Source;
                float radius = owner.brushWidth * target.Inverse.MultiplyVector(Vector3.right).magnitude;
                float inner = radius * grabCore;
                for (int index = 0; index < source.Strokes.Length; index++)
                {
                    var (stroke, bounds) = source.Strokes[index];
                    if (bounds.SqrDistance(source.Previous) > radius * radius ||
                        (target.Mask != null && !target.Mask.ContainsKey(index))) continue;
                    float[] weights = null;
                    for (int i = 0; i < stroke.Points.Length; i++)
                    {
                        float distance = Vector3.Distance(source.Previous, stroke.Points[i].Position);
                        if (distance >= radius) continue;
                        float weight = distance <= inner ? 1 : (radius - distance) / (radius - inner);
                        weights ??= new float[stroke.Points.Length];
                        weights[i] = Mathf.SmoothStep(0, 1, weight);
                    }
                    if (weights != null) target.Strength.Add(index, weights);
                }
            }

            private void PullGrab(PointTarget target, Vector3 tip, float pressure)
            {
                Vector3 delta = tip - target.Source.Previous;
                target.Source.Previous = tip;
                if (delta.sqrMagnitude > 0)
                {
                    foreach (var pair in target.Strength)
                    {
                        var points = EditablePoints(target, pair.Key);
                        for (int i = 0; i < points.Length; i++)
                            points[i].Position += delta * (pressure * pair.Value[i]);
                    }
                }
                PreviewSculpt(target, owner.view);
            }

            private static void UpdateGrabLengths(PointTarget target)
            {
                foreach (var stroke in target.Changes.Values)
                {
                    var points = stroke.Points;
                    float length = 0;
                    for (int i = 1; i < points.Length; i++)
                    {
                        length += Vector3.Distance(points[i - 1].Position, points[i].Position);
                        points[i].Length = length;
                    }
                }
            }
        }
    }
}
