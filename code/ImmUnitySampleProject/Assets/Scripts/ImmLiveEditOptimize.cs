using System;
using System.Collections.Generic;
using ImmPlayer.Authoring;
using ImmPlayer.Exporter;
using UnityEngine;
using Stroke = ImmPlayer.Authoring.ImmLiveDrawingEdits.Stroke;
using N = ImmPlayer.ImmLiveEditNative;

namespace ImmPlayer
{
    public sealed partial class ImmLiveEditPanel
    {
        private sealed partial class TimelinePanel
        {
            // Keep every original sample, even if the stroke only has room for
            // some extra points. Distribute the available splits along its length.
            private static PaintPoint[] Subdivide(IReadOnlyList<PaintPoint> source, int factor)
            {
                int segments = source.Count - 1;
                int count = Math.Min(ImmStrokePreview.MaxPoints - 1, segments * factor);
                var result = new PaintPoint[count + 1];
                result[0] = source[0];
                int written = 0;
                for (int i = 1; i <= segments; ++i)
                {
                    var a = source[i - 1];
                    var b = source[i];
                    int steps = i * count / segments - written;
                    for (int j = 1; j < steps; ++j)
                    {
                        float t = j / (float)steps;
                        var point = BlendPoint(a, b, t);
                        point.Color = Color.Lerp(a.Color, b.Color, t);
                        point.Direction = Vector3.Slerp(a.Direction, b.Direction, t);
                        point.Length = Mathf.Lerp(a.Length, b.Length, t);
                        point.Time = Mathf.Lerp(a.Time, b.Time, t);
                        result[++written] = point;
                    }
                    result[++written] = b;
                }
                return result;
            }

            private void SubdivideSelected()
            {
                if (!Ready || pointTargets.Count > 0 || ink.Count > 0 || selectedCount == 0 || !SelectionCurrent()) return;
                if (Playing) owner.document.Pause();
                sweepTool = PaintTool.Optimize;
                erasing = false;
                maskedSweep = true;
                inkLayer = owner.selected;
                inkRevision = selectionRevision;
                try
                {
                    long bytes = 0;
                    foreach (var drawing in selectedDrawings)
                    {
                        var target = new PointTarget { Layer = drawing.Value.Layer, Source = new SweepTarget { Drawing = drawing.Key } };
                        foreach (var pair in drawing.Value)
                        {
                            var stroke = pair.Value;
                            int n = stroke.Points.Length;
                            if (n < 2 || n >= ImmStrokePreview.MaxPoints) continue;
                            bytes += (n + Math.Min(n * 2 - 1, ImmStrokePreview.MaxPoints)) * 80L;
                            if (bytes > HistoryByteLimit) throw new InvalidOperationException("Too large to undo. Select fewer strokes.");
                            target.Changes.Add(pair.Key, new Stroke(stroke.Brush, stroke.Visibility, Subdivide(stroke.Points, 2)));
                        }
                        if (target.Changes.Count > 0) pointTargets.Add(target);
                    }
                    if (pointTargets.Count == 0) Notice("No selected strokes can take more points.");
                    else CommitPointSweep(subdividing: true);
                }
                catch (Exception error) { Notice(error.Message); }
                finally { ClearPointSweep(); }
            }

            // Split at the largest interpolation error, measuring distances relative
            // to the local stroke width. Untouched points partition a spot edit.
            private static Stroke SimplifyStroke(Stroke stroke, float threshold, float[] touched = null)
            {
                var points = stroke.Points;
                if (threshold <= 0 || points.Length < 3) return stroke;
                var keep = new bool[points.Length];
                var spans = new Stack<(int first, int last)>();
                int previous = 0;
                keep[0] = true;
                for (int i = 1; i < points.Length; i++)
                {
                    // Keep the rim beside a flat cap even when the centreline is straight.
                    bool rim = (i == 1 && points[0].Width == 0 && points[0].Position.Equals(points[i].Position)) ||
                        (i == points.Length - 2 && points[i + 1].Width == 0 && points[i + 1].Position.Equals(points[i].Position));
                    if (!rim && i < points.Length - 1 && (touched == null || touched[i] > 0)) continue;
                    keep[i] = true;
                    if (i > previous + 1) spans.Push((previous, i));
                    previous = i;
                }

                while (spans.Count > 0)
                {
                    var (first, last) = spans.Pop();
                    var a = points[first];
                    var b = points[last];
                    var segment = b.Position - a.Position;
                    float length2 = segment.sqrMagnitude;
                    float worst = threshold * threshold;
                    int split = -1;
                    for (int i = first + 1; i < last; i++)
                    {
                        var p = points[i];
                        float t = length2 > 0
                            ? Mathf.Clamp01(Vector3.Dot(p.Position - a.Position, segment) / length2)
                            : (i - first) / (float)(last - first);
                        float width = Mathf.Lerp(a.Width, b.Width, t);
                        float radius = Mathf.Max(1e-7f, Mathf.Max(width, p.Width));
                        float error = (p.Position - (a.Position + t * segment)).sqrMagnitude;
                        float dw = width - p.Width;
                        error = (error + dw * dw) * 4 / (radius * radius);
                        // Preserve ribbon twists, colour transitions, erasures and draw timing.
                        float alpha = p.Alpha - Mathf.Lerp(a.Alpha, b.Alpha, t);
                        Vector4 rgb = p.Color - Color.Lerp(a.Color, b.Color, t);
                        float time = p.Time - Mathf.Lerp(a.Time, b.Time, t);
                        error = Mathf.Max(error, 16 * (rgb.sqrMagnitude + alpha * alpha));
                        error = Mathf.Max(error, 4 * (p.Normal - Vector3.Lerp(a.Normal, b.Normal, t)).sqrMagnitude);
                        error = Mathf.Max(error, 4 * (p.Direction - Vector3.Lerp(a.Direction, b.Direction, t)).sqrMagnitude);
                        error = Mathf.Max(error, 400 * time * time);
                        if (error <= worst) continue;
                        worst = error;
                        split = i;
                    }
                    if (split < 0) continue;
                    keep[split] = true;
                    if (split > first + 1) spans.Push((first, split));
                    if (last > split + 1) spans.Push((split, last));
                }

                int count = 0;
                foreach (bool retained in keep) if (retained) count++;
                if (count == points.Length) return stroke;
                var result = new PaintPoint[count];
                int next = 0;
                for (int i = 0; i < points.Length; i++)
                    if (keep[i]) result[next++] = points[i];
                return new Stroke(stroke.Brush, stroke.Visibility, result);
            }

            private void SweepOptimize(PointTarget target, Vector3 tip)
            {
                var source = target.Source;
                Vector3 from = source.Previous;
                source.Previous = tip;
                Vector3 delta = tip - from;
                float radius = owner.brushWidth * target.Inverse.MultiplyVector(Vector3.right).magnitude;
                var path = new Bounds(from, Vector3.zero);
                path.Encapsulate(tip);
                path.Expand(2 * radius);
                bool removed = false;
                foreach (int index in SweepCandidates(target, from, tip, radius))
                {
                    var (stroke, bounds) = SweepStroke(source, index);
                    if (!bounds.Intersects(path) || (target.Mask != null && !target.Mask.ContainsKey(index))) continue;
                    target.Strength.TryGetValue(index, out var touched);
                    bool changed = false;
                    var points = stroke.Points;
                    for (int i = 1; i < points.Length - 1; i++)
                    {
                        if (touched != null && touched[i] > 0) continue;
                        if (SweepFalloff(points[i].Position, from, delta, delta.sqrMagnitude, radius + points[i].Width) <= 0)
                            continue;
                        touched ??= target.Strength[index] = new float[points.Length];
                        touched[i] = 1;
                        changed = true;
                    }
                    if (!changed) continue;
                    var simplified = SimplifyStroke(stroke, sweepStrength, touched);
                    if (simplified.Points.Length < points.Length) target.Changes[index] = simplified;
                    else removed |= target.Changes.Remove(index);
                }
                // Extending a simplified span can bring a previously removed
                // point back. The set may change even when its count does not.
                if (removed && target.MaskedCount > 0)
                {
                    ClearPreviewInk();
                    RestoreSweepMasks(pointTargets);
                }
                PreviewSculpt(target, owner.view);
            }

            private void OptimizeLayers(bool all)
            {
                if (!Ready || pointTargets.Count > 0 || ink.Count > 0) return;
                if (Playing) owner.document.Pause();
                sweepTool = PaintTool.Optimize;
                sweepStrength = Strength(sweepTool);
                erasing = maskedSweep = false;
                inkLayer = owner.selected;
                var visited = new HashSet<ulong>();
                try
                {
                    inkRevision = owner.HistoryRevisions().Presented;
                    long bytes = 0;
                    foreach (var pair in owner.timelineData)
                    {
                        int layer = pair.Key;
                        if ((!all && layer != inkLayer) || !owner.treeNodes.TryGetValue(layer, out var node) ||
                            Locked(node)) continue;
                        foreach (ulong drawing in pair.Value.Drawings)
                        {
                            if (!visited.Add(drawing)) continue;
                            N.Check(ImmLiveDrawingEdits.GetDrawingInfo(owner.Doc, layer, drawing, inkRevision, out var info));
                            var target = new PointTarget { Layer = layer, Source = new SweepTarget { Drawing = drawing } };
                            for (int i = 0; i < info.StrokeCount; i++)
                            {
                                N.Check(ImmLiveDrawingEdits.ReadStroke(owner.Doc, layer, drawing, inkRevision, i, out var stroke, out _));
                                var reduced = SimplifyStroke(stroke, sweepStrength);
                                if (reduced.Points.Length == stroke.Points.Length) continue;
                                bytes += (stroke.Points.LongLength + reduced.Points.LongLength) * 80;
                                if (bytes > HistoryByteLimit)
                                    throw new InvalidOperationException("Too large to undo. Optimize a smaller area.");
                                target.Changes.Add(i, reduced);
                            }
                            if (target.Changes.Count > 0) pointTargets.Add(target);
                        }
                    }
                    if (pointTargets.Count == 0) Notice("No points to remove at this threshold.");
                    else CommitPointSweep();
                }
                catch (Exception error) { Notice(error.Message); }
                finally { ClearPointSweep(); }
            }
        }
    }
}
