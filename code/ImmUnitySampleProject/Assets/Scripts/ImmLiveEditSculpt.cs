using ImmPlayer.Exporter;
using UnityEngine;
using Stroke = ImmPlayer.Authoring.ImmLiveDrawingEdits.Stroke;

namespace ImmPlayer
{
    public sealed partial class ImmLiveEditPanel
    {
        private sealed partial class TimelinePanel
        {
            private PaintPoint[] adjustedPoints;
            private bool thinning, sculptChanged;
            private Vector3 lastSculptTip;
            private float grabCore;

            private bool paintOpacity;
            private float colourCore;

            private static float SweepFalloff(Vector3 position, Vector3 from, Vector3 delta,
                float lengthSquared, float reach)
            {
                Vector3 offset = position - from;
                float t = lengthSquared > 0 ? Mathf.Clamp01(Vector3.Dot(offset, delta) / lengthSquared) : 0;
                return reach > 0 ? 1 - (offset - delta * t).sqrMagnitude / (reach * reach) : 0;
            }

            private void SculptInput(Pose hand, float pressure, bool start, PaintTool tool)
            {
                bool grab = tool == PaintTool.Grab;
                if (start)
                {
                    CancelPaint();
                    if (!TryGrabStroke(hand, owner.brushWidth, out grabbedDrawing, out grabbedStroke)) return;
                    adjustedPoints = (PaintPoint[])grabbedStroke.Stroke.Points.Clone();
                    thinning = pointer.Alternate;
                    sculptChanged = false;
                    lastSculptTip = worldToInk.MultiplyPoint3x4(TipPosition(hand));
                    movedGhost ??= new StrokeGhost();
                }
                if (adjustedPoints == null) return;
                if (!Ready || owner.selected != inkLayer || owner.revisions.Presented != inkRevision)
                {
                    CancelPaint();
                    return;
                }

                var original = grabbedStroke.Stroke;
                var adjusted = new Stroke(original.Brush, original.Visibility, adjustedPoints);
                if (pressure <= 0)
                {
                    if (sculptChanged)
                    {
                        if (grab)
                        {
                            float length = 0;
                            for (int i = 1; i < adjustedPoints.Length; i++)
                            {
                                length += Vector3.Distance(adjustedPoints[i - 1].Position, adjustedPoints[i].Position);
                                adjustedPoints[i].Length = length;
                            }
                        }
                        CommitStrokeChange(grab ? "Grab stroke" : thinning ? "Thin stroke" : "Thicken stroke", adjusted);
                    }
                    else Notice("Increase size to reach stroke points");
                    return;
                }

                // Sweep between samples. Measure from the original widths so dwelling
                // on a point does not accumulate changes with headset frame rate.
                Vector3 tip = worldToInk.MultiplyPoint3x4(TipPosition(hand));
                Vector3 delta = tip - lastSculptTip;
                float lengthSquared = delta.sqrMagnitude;
                float radius = owner.brushWidth * worldToInk.MultiplyVector(Vector3.right).magnitude;
                bool changed = false;
                for (int i = 0; i < adjustedPoints.Length; i++)
                {
                    var source = original.Points[i];
                    float falloff = SweepFalloff(adjustedPoints[i].Position, lastSculptTip, delta,
                        lengthSquared, radius + source.Width);
                    if (falloff <= 0) continue;
                    if (grab)
                    {
                        if (lengthSquared <= 0) continue;
                        float strength = Mathf.Clamp01(falloff / Mathf.Max(0.0001f, 1 - grabCore * grabCore));
                        adjustedPoints[i].Position += delta * (pressure * strength * strength);
                        changed = true;
                        continue;
                    }
                    float width = source.Width * (1 + (thinning ? -0.5f : 0.5f) * pressure * falloff);
                    if (thinning ? width >= adjustedPoints[i].Width : width <= adjustedPoints[i].Width) continue;
                    adjustedPoints[i].Width = width;
                    changed = true;
                }
                lastSculptTip = tip;
                if (changed)
                {
                    movedGhost.SetStroke(adjusted);
                    sculptChanged = true;
                }
                if (sculptChanged) movedGhost.Render(worldToInk.inverse, owner.view);
            }
        }
    }
}
