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
                    a[i].Direction != b[i].Direction || a[i].Width != b[i].Width) return false;
            return true;
        }

        private int ReplaceMovedStrokes(TimelineEdit edit, TimelineState state, Stroke[] replacements)
        {
            var info = state.Geometry;
            float scale = info.BiggestStroke;
            foreach (var replacement in replacements)
                foreach (var point in replacement.Points) scale = Mathf.Max(scale, point.Width);
            if (scale > info.BiggestStroke)
            {
                // The width scale belongs to the entire drawing, not the selected stroke.
                var strokes = new Stroke[info.StrokeCount];
                int next = 0;
                for (int i = 0; i < strokes.Length; i++)
                {
                    if (next < edit.StrokeIndices.Length && i == edit.StrokeIndices[next])
                        strokes[i] = replacements[next++];
                    else ImmLiveEditNative.Check(ImmLiveDrawingEdits.ReadStroke(Doc, edit.Layer,
                        edit.Drawing, state.Revision, i, out strokes[i], out _));
                }
                return ImmLiveDrawingEdits.SetDrawingGeometry(Doc, edit.Layer, edit.Drawing,
                    strokes, scale, info.ColorSpace != 0, info.Flipped != 0);
            }
            return ImmLiveDrawingEdits.ReplaceStrokes(Doc, edit.Layer, edit.Drawing, state.Revision,
                edit.StrokeIndices, replacements, info.BiggestStroke,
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
                    if (multiMove) BeginSelection();
                    else movedGhost.SetStroke(grabbedStroke.Stroke);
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
                    Quaternion.Angle(hand.rotation, strokeGrabOrigin.rotation) < 0.5f)
                {
                    if (multiMove && wasSelected)
                    {
                        selection.Remove(grabbedStroke.Index);
                        UpdateSelectionMesh();
                    }
                    return;
                }
                if (multiMove)
                {
                    MoveSelection(worldToInk * placement);
                    return;
                }

                var moved = TransformStroke(grabbedStroke.Stroke, worldToInk * placement);
                if (copyStroke)
                {
                    owner.AddPaintStroke(inkSlot, inkRevision, moved, grabbedStroke.Source.BiggestStroke);
                    return;
                }
                CommitStrokeChange("Move stroke", moved);
            }

            private static Stroke TransformStroke(Stroke original, Matrix4x4 local, float scale = 1)
            {
                var points = (PaintPoint[])original.Points.Clone();
                for (int i = 0; i < points.Length; i++)
                {
                    ref var point = ref points[i];
                    point.Position = local.MultiplyPoint3x4(point.Position);
                    point.Normal = local.MultiplyVector(point.Normal) / scale;
                    point.Direction = local.MultiplyVector(point.Direction) / scale;
                    point.Width *= scale;
                    point.Length *= scale;
                }
                return new Stroke(original.Brush, original.Visibility, points);
            }

            private void CommitStrokeChange(string label, Stroke moved)
            {
                owner.Submit(label, () =>
                {
                    owner.RecordTimelineBefore(inkLayer, MoveStrokeProperty, grabbedDrawing, grabbedStroke.Index);
                    var entry = owner.historyRecording;
                    if (entry.Before.Revision != inkRevision)
                        throw new InvalidOperationException("Drawing changed while editing the stroke.");
                    return owner.ReplaceMovedStrokes(entry, entry.Before, new[] { moved });
                });
            }
        }
    }
}
