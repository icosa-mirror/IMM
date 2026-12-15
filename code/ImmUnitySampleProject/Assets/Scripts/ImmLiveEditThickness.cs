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
            private bool thinning, widthChanged;
            private Vector3 lastWidthTip;

            private void ThicknessInput(Pose hand, float pressure, bool start)
            {
                if (start)
                {
                    CancelPaint();
                    if (!TryGrabStroke(hand, owner.brushWidth, out grabbedDrawing, out grabbedStroke)) return;
                    adjustedPoints = (PaintPoint[])grabbedStroke.Stroke.Points.Clone();
                    thinning = pointer.Alternate;
                    widthChanged = false;
                    lastWidthTip = worldToInk.MultiplyPoint3x4(TipPosition(hand));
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
                    if (widthChanged) CommitStrokeChange(thinning ? "Thin stroke" : "Thicken stroke", adjusted);
                    else Notice("Increase size to reach stroke points");
                    return;
                }

                // Sweep between samples. Measure from the original widths so dwelling
                // on a point does not accumulate changes with headset frame rate.
                Vector3 tip = worldToInk.MultiplyPoint3x4(TipPosition(hand));
                Vector3 delta = tip - lastWidthTip;
                float lengthSquared = delta.sqrMagnitude;
                float radius = owner.brushWidth * worldToInk.MultiplyVector(Vector3.right).magnitude;
                bool changed = false;
                for (int i = 0; i < adjustedPoints.Length; i++)
                {
                    var source = original.Points[i];
                    Vector3 offset = source.Position - lastWidthTip;
                    float t = lengthSquared > 0 ? Mathf.Clamp01(Vector3.Dot(offset, delta) / lengthSquared) : 0;
                    float reach = radius + source.Width;
                    float falloff = 1 - (offset - delta * t).sqrMagnitude / (reach * reach);
                    if (falloff <= 0) continue;
                    float width = source.Width * (1 + (thinning ? -0.5f : 0.5f) * pressure * falloff);
                    if (thinning ? width >= adjustedPoints[i].Width : width <= adjustedPoints[i].Width) continue;
                    adjustedPoints[i].Width = width;
                    changed = true;
                }
                lastWidthTip = tip;
                if (changed)
                {
                    movedGhost.SetStroke(adjusted);
                    widthChanged = true;
                }
                if (widthChanged) movedGhost.Render(worldToInk.inverse, owner.view);
            }
        }
    }
}
