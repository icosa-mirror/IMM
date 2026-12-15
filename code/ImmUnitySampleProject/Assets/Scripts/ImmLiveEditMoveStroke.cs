using System;
using UnityEngine;
using ImmPlayer.Authoring;
using ImmPlayer.Exporter;
using Stroke = ImmPlayer.Authoring.ImmLiveDrawingEdits.Stroke;

namespace ImmPlayer
{
    public sealed partial class ImmLiveEditPanel
    {
        private const int MoveStrokeProperty = -7;

        private static bool SameStrokePose(PaintPoint[] a, PaintPoint[] b)
        {
            if (a == b) return true;
            if (a == null || b == null || a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++)
                if (a[i].Position != b[i].Position || a[i].Normal != b[i].Normal ||
                    a[i].Direction != b[i].Direction) return false;
            return true;
        }

        private int ReplaceMovedStroke(TimelineEdit edit, TimelineState state, Stroke replacement)
        {
            var info = state.Geometry;
            return ImmLiveDrawingEdits.ReplaceStrokes(Doc, edit.Layer, edit.Drawing, state.Revision,
                new[] { edit.StrokeIndex }, new[] { replacement }, info.BiggestStroke,
                info.ColorSpace != 0, info.Flipped != 0);
        }

        private sealed partial class TimelinePanel
        {
            private StrokeGhost movedGhost;
            private StrokeHit grabbedStroke;
            private ulong grabbedDrawing;
            private Pose strokeGrabOrigin;
            private bool copyStroke;

            private void MoveStrokeInput(Pose hand, float pressure, bool start)
            {
                if (start)
                {
                    CancelPaint();
                    if (!TryGrabStroke(hand, owner.brushWidth, out grabbedDrawing, out grabbedStroke)) return;
                    strokeGrabOrigin = hand;
                    copyStroke = pointer.Alternate;
                    movedGhost ??= new StrokeGhost();
                    movedGhost.SetStroke(grabbedStroke.Stroke);
                }
                if (!grabbedStroke.Found) return;
                if (!Ready || owner.selected != inkLayer || owner.revisions.Presented != inkRevision)
                {
                    CancelPaint();
                    return;
                }
                Quaternion turn = hand.rotation * Quaternion.Inverse(strokeGrabOrigin.rotation);
                var motion = Matrix4x4.TRS(hand.position - turn * strokeGrabOrigin.position, turn, Vector3.one);
                Matrix4x4 placement = motion * worldToInk.inverse;
                if (pressure > 0)
                {
                    movedGhost.Render(placement, owner.view);
                    return;
                }
                if ((hand.position - strokeGrabOrigin.position).sqrMagnitude < 0.002f * 0.002f &&
                    Quaternion.Angle(hand.rotation, strokeGrabOrigin.rotation) < 0.5f) return;

                var original = grabbedStroke.Stroke;
                var points = (PaintPoint[])original.Points.Clone();
                Matrix4x4 local = worldToInk * placement;
                for (int i = 0; i < points.Length; i++)
                {
                    ref var point = ref points[i];
                    point.Position = local.MultiplyPoint3x4(point.Position);
                    point.Normal = local.MultiplyVector(point.Normal);
                    point.Direction = local.MultiplyVector(point.Direction);
                }
                var moved = new Stroke(original.Brush, original.Visibility, points);
                if (copyStroke)
                {
                    owner.AddPaintStroke(inkSlot, inkRevision, moved, grabbedStroke.Source.BiggestStroke);
                    return;
                }
                owner.Submit("Move stroke", () =>
                {
                    owner.RecordTimelineBefore(inkLayer, MoveStrokeProperty, grabbedDrawing, grabbedStroke.Index);
                    var entry = owner.historyRecording;
                    if (entry.Before.Revision != inkRevision)
                        throw new InvalidOperationException("Drawing changed while moving the stroke.");
                    return owner.ReplaceMovedStroke(entry, entry.Before, moved);
                });
            }
        }
    }
}
