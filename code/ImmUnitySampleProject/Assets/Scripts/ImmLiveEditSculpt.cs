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
            private float nudgeCore;

            private void CommitLocalColour(bool erase)
            {
                if (erase && !restoring && !System.Array.Exists(adjustedPoints, point => point.Alpha > 0))
                {
                    CommitWholeStroke(grabbedDrawing, grabbedStroke, false);
                    return;
                }
                string label = erase ? restoring ? "Restore opacity" : "Erase points" : "Recolour points";
                owner.Submit(label, () =>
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

            private bool recolourLocal, eraseLocal, restoring;
            private float[] colourStrength;
            private Color pigment;

            private void SculptInput(Pose hand, float pressure, bool start, PaintTool tool)
            {
                bool nudge = tool == PaintTool.Move;
                bool erase = tool == PaintTool.Erase;
                bool colourEdit = erase || tool == PaintTool.Recolour;
                if (start)
                {
                    CancelPaint();
                    if (!TryGrabStroke(hand, owner.brushWidth, out grabbedDrawing, out grabbedStroke)) return;
                    adjustedPoints = (PaintPoint[])grabbedStroke.Stroke.Points.Clone();
                    if (colourEdit)
                    {
                        colourStrength = new float[adjustedPoints.Length];
                        pigment = owner.brushColor.linear;
                        restoring = erase && pointer.Alternate;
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
                        if (colourEdit)
                        {
                            CommitLocalColour(erase);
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
                    if (colourEdit)
                    {
                        // Give the eraser a solid centre so an ordinary off-axis
                        // pass can fully clear points, with a soft outer edge.
                        float blend = erase ? falloff / 0.75f : falloff;
                        float strength = pressure * Mathf.SmoothStep(0, 1, blend);
                        if (strength <= colourStrength[i]) continue;
                        colourStrength[i] = strength;
                        if (erase)
                        {
                            float alpha = Mathf.Lerp(source.Alpha, restoring ? 1 : 0, strength);
                            if (alpha == adjustedPoints[i].Alpha) continue;
                            adjustedPoints[i].Alpha = alpha;
                            changed = true;
                            continue;
                        }
                        Color mixed = Color.Lerp(source.Color, pigment, strength);
                        if (mixed == adjustedPoints[i].Color) continue;
                        adjustedPoints[i].Color = mixed;
                        changed = true;
                        continue;
                    }
                    if (nudge)
                    {
                        if (lengthSquared <= 0) continue;
                        float strength = Mathf.Clamp01(falloff / Mathf.Max(0.0001f, 1 - nudgeCore * nudgeCore));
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
                    movedGhost.SetStroke(adjusted, colourEdit, erase && !restoring ? original.Points : null);
                    sculptChanged = true;
                }
                if (sculptChanged) movedGhost.Render(worldToInk.inverse, owner.view);
            }
        }
    }
}
