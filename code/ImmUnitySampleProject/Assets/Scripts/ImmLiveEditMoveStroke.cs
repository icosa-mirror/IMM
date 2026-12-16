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
            if (edit.Passes == null)
                return ReplaceDrawingStrokes(edit.Layer, edit.Drawing, state.Revision, state.Geometry,
                    edit.StrokeIndices, replacements);

            int offset = 0;
            for (int i = 0; i < edit.Passes.Length; ++i)
            {
                var pass = edit.Passes[i];
                var batch = new Stroke[pass.Indices.Length];
                Array.Copy(replacements, offset, batch, 0, batch.Length);
                offset += batch.Length;
                ImmLiveEditNative.Check(ReplaceDrawingStrokes(pass.Layer, pass.Drawing, state.Revision,
                    state.Drawings[i], pass.Indices, batch));
            }
            return 0;
        }

        private int ReplaceDrawingStrokes(int layer, ulong drawing, ulong revision,
            ImmLiveDrawingEdits.StrokeInfo info, int[] indices, Stroke[] replacements)
        {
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
                    if (next < indices.Length && i == indices[next])
                        strokes[i] = replacements[next++];
                    else ImmLiveEditNative.Check(ImmLiveDrawingEdits.ReadStroke(Doc, layer,
                        drawing, revision, i, out strokes[i], out _));
                }
                return ImmLiveDrawingEdits.SetDrawingGeometry(Doc, layer, drawing,
                    strokes, scale, info.ColorSpace != 0, info.Flipped != 0);
            }
            return ImmLiveDrawingEdits.ReplaceStrokes(Doc, layer, drawing, revision,
                indices, replacements, info.BiggestStroke,
                info.ColorSpace != 0, info.Flipped != 0);
        }

        private sealed partial class TimelinePanel
        {
            private StrokeGhost movedGhost;
            private StrokeHit grabbedStroke;
            private ulong grabbedDrawing;
            private StrokeGhost selectionGhost;
            private ImmWorkspaceNavigation selectionGrip;
            private Matrix4x4 selectionInverse;
            private bool copyStroke;

            internal bool RouteSelectionGrip(bool left, Pose a, bool right, Pose b, float stick)
            {
                if (selectionGrip == null)
                {
                    if ((!left && !right) || Playing || sweeping || selection.Count == 0 || !Ready || page != null ||
                        !owner.visible || !SelectionCurrent() || grabbedStroke.Found || ink.Count > 0 ||
                        !SelectionInverse(out selectionInverse)) return false;
                    if (gimbal.Active == ImmTransformGimbal.Handle.None && !(left && NearSelection(a)) && !(right && NearSelection(b))) return false;
                    selectionGrip = new ImmWorkspaceNavigation();
                    copyStroke = pointer.Alternate;
                }
                if (!Ready || !SelectionCurrent() || page != null || !owner.visible)
                {
                    selectionGrip = null;
                    return true;
                }
                if (left || right)
                {
                    if (gimbal.Active == ImmTransformGimbal.Handle.None)
                        selectionGrip.Apply(left, a, right, b, stick, Time.unscaledDeltaTime, false);
                    var preview = gimbal.Active == ImmTransformGimbal.Handle.None ? selectionGrip.View : gimbalMotion;
                    selectionGhost.Render(preview * selectionInverse.inverse, owner.view);
                    return true;
                }
                var motion = gimbal.Active == ImmTransformGimbal.Handle.None ? selectionGrip.View : gimbalMotion;
                selectionGrip = null;
                if (motion != Matrix4x4.identity && (acrossLayers || ResolvePaintTarget()))
                    MoveSelection(selectionInverse * motion * selectionInverse.inverse);
                return true;
            }

            private bool NearSelection(Pose hand)
            {
                var origin = selectionInverse.MultiplyPoint3x4(hand.position);
                var tip = selectionInverse.MultiplyPoint3x4(TipPosition(hand));
                float radius = owner.brushWidth * selectionInverse.MultiplyVector(Vector3.right).magnitude;
                foreach (var stroke in selection.Values)
                    if (TouchesPath(stroke, origin, tip, radius)) return true;
                return false;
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
