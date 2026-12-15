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
            private bool thinning, sculptChanged, nudgeStroke;
            private Vector3 lastSculptTip;

            private void CommitLocalColour()
            {
                owner.Submit("Recolour points", () =>
                {
                    owner.RecordTimelineBefore(inkLayer, StrokeColorsProperty, grabbedDrawing, grabbedStroke.Index);
                    var edit = owner.historyRecording;
                    if (edit.Before.Revision != inkRevision)
                        throw new System.InvalidOperationException("Drawing changed while mixing colour.");
                    var colors = new Color[adjustedPoints.Length];
                    for (int i = 0; i < colors.Length; i++)
                    {
                        colors[i] = adjustedPoints[i].Color;
                        colors[i].a = adjustedPoints[i].Alpha;
                    }
                    return owner.QueueStrokeColors(edit, inkRevision, colors);
                });
            }

            private bool recolourLocal;
            private float[] colourStrength;
            private Color pigment;

            private void SculptInput(Pose hand, float pressure, bool start, PaintTool tool)
            {
                bool nudge = tool == PaintTool.Move;
                bool recolour = tool == PaintTool.Recolour;
                if (start)
                {
                    CancelPaint();
                    if (!TryGrabStroke(hand, owner.brushWidth, out grabbedDrawing, out grabbedStroke)) return;
                    adjustedPoints = (PaintPoint[])grabbedStroke.Stroke.Points.Clone();
                    if (recolour)
                    {
                        colourStrength = new float[adjustedPoints.Length];
                        pigment = owner.brushColor.linear;
                    }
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
                        if (recolour)
                        {
                            CommitLocalColour();
                            return;
                        }
                        if (nudge)
                        {
                            float length = 0;
                            for (int i = 1; i < adjustedPoints.Length; i++)
                            {
                                length += Vector3.Distance(adjustedPoints[i - 1].Position, adjustedPoints[i].Position);
                                adjustedPoints[i].Length = length;
                            }
                        }
                        CommitStrokeChange(nudge ? "Nudge stroke" : thinning ? "Thin stroke" : "Thicken stroke", adjusted);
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
                    Vector3 offset = adjustedPoints[i].Position - lastSculptTip;
                    float t = lengthSquared > 0 ? Mathf.Clamp01(Vector3.Dot(offset, delta) / lengthSquared) : 0;
                    float reach = radius + source.Width;
                    float falloff = 1 - (offset - delta * t).sqrMagnitude / (reach * reach);
                    if (falloff <= 0) continue;
                    if (recolour)
                    {
                        float strength = pressure * Mathf.SmoothStep(0, 1, falloff);
                        if (strength <= colourStrength[i]) continue;
                        colourStrength[i] = strength;
                        Color mixed = Color.Lerp(source.Color, pigment, strength);
                        if (mixed == adjustedPoints[i].Color) continue;
                        adjustedPoints[i].Color = mixed;
                        changed = true;
                        continue;
                    }
                    if (nudge)
                    {
                        if (lengthSquared <= 0) continue;
                        adjustedPoints[i].Position += delta * (pressure * falloff * falloff);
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
                    movedGhost.SetStroke(adjusted, recolour);
                    sculptChanged = true;
                }
                if (sculptChanged) movedGhost.Render(worldToInk.inverse, owner.view);
            }
        }
    }
}
