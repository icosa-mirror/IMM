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
            private enum BlendMode
            {
                // State.json uses the Colorize BrushID as a blend mode.
                Normal = 0, Darken = 1, Multiply = 2, Overlay = 3,
                Burn = 4, Lighten = 5, Screen = 6, Add = 7,
                Dodge = 8, Hue = 9, Saturation = 10, Colour = 11,
                Luminosity = 12, Opacity = 13
            }

            private BlendMode colourMode;
            private readonly System.Collections.Generic.Dictionary<PaintTool, float> strengths = new();
            private float Strength(PaintTool tool) => strengths.TryGetValue(tool, out float value) ? value :
                tool == PaintTool.Optimize ? 0.2f : 1;

            // Stroke colours are linear. Evaluate the colour operations in display RGB,
            // then mix by the brush influence in the same linear space as normal paint.
            private static Color BlendColour(Color original, Color paint, BlendMode mode)
            {
                if (mode == BlendMode.Normal) return paint;
                Color dst = original.gamma;
                Color src = paint.gamma;
                if (mode is BlendMode.Hue or BlendMode.Saturation or BlendMode.Colour or BlendMode.Luminosity)
                {
                    Color.RGBToHSV(dst, out float h, out float s, out float v);
                    Color.RGBToHSV(src, out float hue, out float saturation, out float value);
                    if (mode is BlendMode.Hue or BlendMode.Colour) h = hue;
                    if (mode is BlendMode.Saturation or BlendMode.Colour) s = saturation;
                    if (mode == BlendMode.Luminosity) v = value;
                    return Color.HSVToRGB(h, s, v).linear;
                }

                for (int i = 0; i < 3; i++)
                {
                    float a = Mathf.Clamp01(dst[i]), b = Mathf.Clamp01(src[i]);
                    dst[i] = mode switch
                    {
                        BlendMode.Darken => Mathf.Min(a, b),
                        BlendMode.Multiply => a * b,
                        BlendMode.Overlay => a <= 0.5f ? 2 * a * b : 1 - 2 * (1 - a) * (1 - b),
                        BlendMode.Burn => a >= 1 ? 1 : b <= 0 ? 0 : Mathf.Max(0, 1 - (1 - a) / b),
                        BlendMode.Lighten => Mathf.Max(a, b),
                        BlendMode.Screen => 1 - (1 - a) * (1 - b),
                        BlendMode.Add => Mathf.Min(1, a + b),
                        BlendMode.Dodge => a <= 0 ? 0 : b >= 1 ? 1 : Mathf.Min(1, a / (1 - b)),
                        _ => b
                    };
                }
                return dst.linear;
            }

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
                    stroke = original.WithPoints((PaintPoint[])original.Points.Clone());
                    target.Changes.Add(index, stroke);
                }
                return stroke.Points;
            }

            private void PreviewSculpt(PointTarget target, Camera view)
            {
                if (target.VisibleAtStart != target.Source.Drawing || target.Changes.Count == 0) return;
                target.Preview ??= new StrokeGhost();
                target.Preview.SetPaint(target.Changes.Values, owner.SupportsViewFade);
                MaskSweepInk(target);
                target.Preview.Render(target.Inverse.inverse, view, target.Opacity);
            }

            private void SweepSculpt(PointTarget target, Vector3 tip, float pressure, bool preview = true)
            {
                var source = target.Source;
                Vector3 from = source.Previous;
                source.Previous = tip;
                Vector3 delta = tip - from;
                float lengthSquared = delta.sqrMagnitude;
                bool nudge = sweepTool == PaintTool.Nudge;
                if (nudge && lengthSquared == 0)
                {
                    if (preview) PreviewSculpt(target, owner.view);
                    return;
                }
                float radius = owner.brushWidth * target.Inverse.MultiplyVector(Vector3.right).magnitude;
                var path = new Bounds(from, Vector3.zero);
                path.Encapsulate(tip);
                path.Expand(2 * radius);
                // Integrate time under the tool, including when held still. Limit a hitch
                // to one short step so a stalled frame cannot inflate the drawing.
                float step = radius * 0.35f * pressure * Mathf.Min(Time.unscaledDeltaTime, 0.05f);
                if (pointer.Alternate) step = -step;
                foreach (int index in SweepCandidates(target, from, tip, radius))
                {
                    var (stroke, bounds) = SweepStroke(source, index);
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
                        if (nudge)
                        {
                            // Integrating hand velocity over this sample gives its displacement.
                            // Limit the push to the part of the sweep that touched the point.
                            points = EditablePoints(target, index);
                            points[i].Position += delta * (pressure * fraction * falloff);
                            var extent = Vector3.one * points[i].Width;
                            bounds.Encapsulate(points[i].Position - extent);
                            bounds.Encapsulate(points[i].Position + extent);
                            continue;
                        }
                        // Thickening a collapsed end ring would reopen the tip.
                        if ((i == 0 || i == points.Length - 1) && stroke.Points[i].Width == 0) continue;
                        float minimum = Mathf.Min(stroke.Points[i].Width, radius * 0.001f);
                        float width = Mathf.Max(minimum, points[i].Width + step * fraction * falloff);
                        if (width == points[i].Width) continue;
                        points = EditablePoints(target, index);
                        points[i].Width = width;
                    }
                    if (nudge) source.Strokes[index] = (stroke, bounds);
                }
                if (preview) PreviewSculpt(target, owner.view);
            }

            // Grab binds points once per exposure. Passing through another stroke while pulling
            // must not acquire new points or change the original falloff.
            private void BindGrab(PointTarget target)
            {
                var source = target.Source;
                float radius = owner.brushWidth * target.Inverse.MultiplyVector(Vector3.right).magnitude;
                float inner = radius * grabCore;
                foreach (int index in SweepCandidates(target, source.Previous, source.Previous, radius))
                {
                    var (stroke, bounds) = SweepStroke(source, index);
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

            private void PullGrab(PointTarget target, Vector3 tip, float influence, bool preview = true)
            {
                Vector3 delta = tip - target.Source.Previous;
                target.Source.Previous = tip;
                if (delta.sqrMagnitude > 0)
                {
                    foreach (var pair in target.Strength)
                    {
                        var points = EditablePoints(target, pair.Key);
                        for (int i = 0; i < points.Length; i++)
                            // The trigger holds the grab. Only strength and spatial
                            // falloff scale motion, even while easing off the trigger.
                            points[i].Position += delta * (influence * pair.Value[i]);
                    }
                }
                if (preview) PreviewSculpt(target, owner.view);
            }

            private static void UpdateStrokeLengths(PointTarget target)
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
