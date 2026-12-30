using System;
using UnityEngine;
using ImmPlayer.Authoring;
using ImmPlayer.Exporter;
using N = ImmPlayer.ImmLiveEditNative;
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
            ImmLiveDrawingEdits.StrokeInfo info, int[] indices, Stroke[] replacements, float? restoreScale = null,
            bool pointCountChanged = false)
        {
            float scale = restoreScale ?? info.BiggestStroke;
            foreach (var replacement in replacements)
                foreach (var point in replacement.Points) scale = Mathf.Max(scale, point.Width);
            if (pointCountChanged || scale != info.BiggestStroke)
            {
                // Native range replacements require the same point count and packing scale.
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
            private ImmWorkspaceNavigation selectionGrip;
            private Matrix4x4 selectionInverse;
            private bool copyStroke;
            private bool gripMasked;

            private bool MaskPreviewInk(int layer, ulong drawing, ulong revision, System.Collections.Generic.IList<int> keys)
            {
                if (keys.Count == 0) return false;
                var indices = new uint[keys.Count];
                for (int i = 0; i < indices.Length; ++i) indices[i] = (uint)keys[i];
                try
                {
                    return N.ImmAuthoring_SetGripMask(owner.Doc, layer, drawing, revision,
                        indices, (uint)indices.Length) == 0;
                }
                catch (EntryPointNotFoundException) { return false; }
            }

            private void MaskGripSources()
            {
                if (copyStroke || Playing || owner.TimelinePreviewActive || poseLayer >= 0) return;
                foreach (var preview in selectionPreviews)
                {
                    var hits = preview.source;
                    if (!MaskPreviewInk(hits.Layer, preview.drawing, selectionRevision, hits.Keys))
                    {
                        ClearGripMask();
                        return;
                    }
                    gripMasked = true;
                }
            }

            private void ClearGripMask()
            {
                if (!gripMasked) return;
                gripMasked = false;
                ClearPreviewInk();
            }

            private void ClearPreviewInk()
            {
                if (owner.attached && owner.document != null)
                    N.ImmAuthoring_SetGripMask(owner.Doc, 0, 0, 0, null, 0);
            }

            private void BeginDrawingPreview()
            {
                // The timeline is paused. Sample once per visible layer, not per hand update.
                foreach (var preview in selectionPreviews)
                    preview.source.GripOpacity = LayerPreviewOpacity(preview.source.Layer);
                // For a complete drawing the native layer itself can follow the
                // grip. The committed edit still changes only the selected ink.
                if (copyStroke || acrossLayers || owner.TimelinePreviewActive || selectionSlot != CurrentSlot() ||
                    ImmLiveDrawingEdits.GetDrawingInfo(owner.Doc, selectionLayer, selectionDrawing,
                        selectionRevision, out var info) != 0 || info.StrokeCount != visibleSelectionCount) return;
                var parent = owner.treeNodes[selectionLayer].Parent;
                if (parent == null || !TryWorldToInk(parent.Info.Id, out worldToParent)) return;
                startWorld = selectionInverse.inverse;
                poseLayer = selectionLayer;
            }

            private bool needsGripPreview;

            private void EndSelectionGrip()
            {
                needsGripPreview = false;
                selectionGrip = null;
                ClearGripMask();
                ClearPosePreview();
            }

            private bool RouteSelectionGrip(bool left, Pose a, bool right, Pose b, float stick, bool centreGrip)
            {
                if (selectionGrip == null)
                {
                    if ((!left && !right) || sweeping || poseLayer >= 0 || !SelectionTargetActive || !Ready || page != null ||
                        !owner.visible || !SelectionCurrent() || pointTargets.Count != 0 || ink.Count > 0 ||
                        !SelectionInverse(out selectionInverse)) return false;
                    if (!centreGrip && gimbal.Active == ImmTransformGimbal.Handle.None &&
                        !(left && NearSelection(a)) && !(right && NearSelection(b))) return false;
                    selectionGrip = FreeGrip(selectionInverse.inverse.MultiplyPoint3x4(selectionPivot.position));
                    copyStroke = pointer.DuplicateGrip;
                    // Capture the hand pose now. Wait for the paused drawing
                    // before masking or moving native geometry.
                    needsGripPreview = true;
                    if (Playing) owner.document.Pause();
                }
                if (!Ready || !SelectionCurrent() || page != null || !owner.visible)
                {
                    EndSelectionGrip();
                    waitForGripRelease = left || right;
                    return true;
                }
                if (left || right)
                {
                    if (gripMasked && Playing) ClearGripMask();
                    if (gimbal.Active == ImmTransformGimbal.Handle.None)
                        selectionGrip.Apply(left, a, right, b, stick, Time.unscaledDeltaTime, false);
                    if (needsGripPreview && !Playing)
                    {
                        needsGripPreview = false;
                        BeginDrawingPreview();
                        MaskGripSources();
                    }
                    var preview = gimbal.Active == ImmTransformGimbal.Handle.None ? selectionGrip.View : gimbalMotion;
                    if (poseLayer >= 0)
                    {
                        if ((!poseChanged && preview == Matrix4x4.identity) || TryPreviewPose(preview)) return true;
                        ClearPosePreview();
                    }
                    RenderSelectionPreviews(preview * selectionInverse.inverse, moving: true);
                    return true;
                }
                var motion = gimbal.Active == ImmTransformGimbal.Handle.None ? selectionGrip.View : gimbalMotion;
                EndSelectionGrip();
                // A stationary ALT grab leaves the duplicate on top of the original.
                bool moved = motion != Matrix4x4.identity;
                if ((moved || copyStroke) && (acrossLayers || ResolvePaintTarget()))
                    MoveSelection(moved ? selectionInverse * motion * selectionInverse.inverse : Matrix4x4.identity,
                        copyStroke);
                return true;
            }

            private bool NearSelection(Pose hand)
            {
                var sweep = new ImmLiveDrawingEdits.StrokeQuery
                {
                    Shape = ImmLiveDrawingEdits.QueryShape.SweptSphere,
                    Flags = ImmLiveDrawingEdits.QueryFlags.CurrentExposure | ImmLiveDrawingEdits.QueryFlags.Eye,
                    From = hand.position, To = TipPosition(hand), Radius = owner.brushWidth,
                    Eye = owner.view.transform.position
                };
                foreach (var preview in selectionPreviews)
                {
                    var hits = preview.source;
                    // Placement maps this drawing into the shared selection preview.
                    var inverse = acrossLayers ? hits.Placement.inverse * selectionInverse : selectionInverse;
                    var local = sweep.ToDrawingSpace(inverse);
                    int count = QueryHits(hits.Layer, preview.drawing, selectionRevision, local);
                    if (count < 0)
                    {
                        foreach (var stroke in hits.Values)
                            if (TouchesPath(stroke, local.From, local.To, local.Radius)) return true;
                        continue;
                    }
                    // A closer unselected stroke must not obscure a selected one.
                    for (int i = 0; i < count; ++i)
                        if (hits.ContainsKey((int)queryHits[i].Ordinal)) return true;
                }
                return false;
            }

            private static Stroke TransformStroke(Stroke original, Matrix4x4 local, float scale = 1, float opacity = 1)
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
                    point.Alpha *= opacity;
                }
                return original.WithPoints(points);
            }

        }
    }
}
