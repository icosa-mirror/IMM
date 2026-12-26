using System;
using System.Collections.Generic;
using ImmPlayer.Authoring;
using ImmPlayer.Exporter;
using UnityEngine;
using N = ImmPlayer.ImmLiveEditNative;
using Stroke = ImmPlayer.Authoring.ImmLiveDrawingEdits.Stroke;

namespace ImmPlayer
{
    public sealed partial class ImmLiveEditPanel
    {
        private const int PointSweepProperty = -14;

        // Sparse colour edits keep native geometry intact. A sweep that also removes
        // a stroke needs the complete drawing to restore both order and point alpha.
        private void CaptureSweep(TimelineEdit edit, TimelineState state)
        {
            ReadPassInfo(edit, state);
            state.Sweep = new Stroke[edit.Passes.Length][];
            for (int i = 0; i < edit.Passes.Length; i++)
            {
                var pass = edit.Passes[i];
                int count = pass.Indices?.Length ?? checked((int)state.Drawings[i].StrokeCount);
                var strokes = state.Sweep[i] = new Stroke[count];
                for (int j = 0; j < count; j++)
                {
                    int index = pass.Indices == null ? j : pass.Indices[j];
                    N.Check(ImmLiveDrawingEdits.ReadStroke(Doc, pass.Layer, pass.Drawing, state.Revision,
                        index, out strokes[j], out _));
                    state.MovedBytes += strokes[j].Points.LongLength * 80;
                }
            }
        }

        private static bool SameSweep(Stroke[][] a, Stroke[][] b)
        {
            if (a == b) return true;
            if (a == null || b == null || a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++)
            {
                if (a[i].Length != b[i].Length) return false;
                for (int j = 0; j < a[i].Length; j++)
                {
                    var x = a[i][j].Points;
                    var y = b[i][j].Points;
                    if (!SameStrokePose(x, y)) return false;
                    for (int k = 0; k < x.Length; k++)
                        if (!x[k].Color.Equals(y[k].Color) || x[k].Alpha != y[k].Alpha) return false;
                }
            }
            return true;
        }

        private int QueueSweep(TimelineEdit edit, TimelineState current, Stroke[][] target, TimelineState saved = null)
        {
            for (int i = 0; i < edit.Passes.Length; i++)
            {
                var pass = edit.Passes[i];
                var info = (saved ?? current).Drawings[i];
                int result;
                if (pass.Indices == null)
                    result = target[i].Length == 0
                        ? ImmLiveDrawingEdits.SetBlankDrawingGeometry(Doc, pass.Layer, pass.Drawing)
                        : ImmLiveDrawingEdits.SetDrawingGeometry(Doc, pass.Layer, pass.Drawing, target[i],
                            info.BiggestStroke, info.ColorSpace != 0, info.Flipped != 0);
                else if (edit.Passes.Length == 1 && !edit.GeometrySweep)
                    result = ImmLiveDrawingEdits.SetStrokeColorBatch(Doc, pass.Layer, pass.Drawing,
                        current.Revision, pass.Indices, target[i]);
                else
                    result = ReplaceDrawingStrokes(pass.Layer, pass.Drawing, current.Revision,
                        current.Drawings[i], pass.Indices, target[i], info.BiggestStroke,
                        PointCountChanged(current.Sweep[i], target[i]));
                if (result != 0) return result;
            }
            return 0;
        }

        private static bool PointCountChanged(Stroke[] before, Stroke[] after)
        {
            for (int i = 0; i < before.Length; i++)
                if (before[i].Points.Length != after[i].Points.Length) return true;
            return false;
        }

        private sealed partial class TimelinePanel
        {
            private sealed class PointTarget
            {
                internal int Layer;
                internal Matrix4x4 Inverse;
                internal SweepTarget Source;
                internal ulong VisibleAtStart;
                internal float Opacity;
                internal DrawingHits Mask;
                internal readonly SortedList<int, Stroke> Changes = new();
                internal readonly Dictionary<int, float[]> Strength = new();
                internal StrokeGhost Preview;
                internal int MaskedCount;
            }

            private readonly List<PointTarget> pointTargets = new();
            private readonly List<PointTarget> liveTargets = new();
            private long sweepTick;
            private Vector3 lastSweepTip;
            private bool erasing, opacitySweep, maskedSweep;
            private PaintTool sweepTool;
            private BlendMode sweepMode;
            private float sweepStrength;
            private Color pigment;

            private void ClearPointSweep()
            {
                bool masked = false;
                foreach (var target in pointTargets)
                {
                    masked |= target.MaskedCount > 0;
                    target.Preview?.Dispose();
                }
                if (masked) ClearPreviewInk();
                pointTargets.Clear();
                liveTargets.Clear();
            }

            private bool MaskSweepInk(PointTarget target)
            {
                if (owner.TimelinePreviewActive ||
                    target.MaskedCount < 0 || target.Changes.Count == 0) return false;
                if (target.MaskedCount == target.Changes.Count) return true;
                if (!MaskPreviewInk(target.Layer, target.Source.Drawing, inkRevision, target.Changes.Keys))
                {
                    if (target.MaskedCount == 0) target.MaskedCount = -1;
                    return target.MaskedCount > 0;
                }
                target.MaskedCount = target.Changes.Count;
                return true;
            }

            // Clearing a mask affects the whole document. Restore only drawings
            // which still have a visible preview after the change.
            private void RestoreSweepMasks(List<PointTarget> active)
            {
                foreach (var target in active)
                {
                    if (target == null || target.MaskedCount <= 0) continue;
                    target.MaskedCount = 0;
                    MaskSweepInk(target);
                }
            }

            private void BeginPointSweep(Vector3 tip, PaintTool tool)
            {
                CancelPaint();
                if (!Ready || page != null) return;
                sweepTool = tool;
                erasing = tool == PaintTool.Erase;
                sweepMode = colourMode;
                sweepStrength = Strength(tool);
                opacitySweep = tool == PaintTool.Recolour && sweepMode == BlendMode.Opacity;
                pigment = owner.brushColor.linear;
                maskedSweep = selectedCount > 0;
                if (maskedSweep && !SelectionCurrent()) { Notice("Selection changed. Select the strokes again."); return; }
                bool live = tool != PaintTool.Optimize && Playing && owner.timelineClockValid;
                bool CanFollow(int layer) => owner.timelineData.TryGetValue(layer, out var data) &&
                    owner.treeNodes.TryGetValue(layer, out var node) &&
                    owner.SampleExposure(node, data, owner.timelineClock.local, out _, out _, out _, out _);
                if (maskedSweep)
                {
                    inkRevision = selectionRevision;
                    inkLayer = selectionLayer;
                    if (live)
                    {
                        foreach (int layer in selectedLayers)
                        {
                            if (!VisibleDrawing(layer, out ulong handle, out var placement)) continue;
                            if (!CanFollow(layer)) continue;
                            liveTargets.Add(EnterLiveDrawing(layer, handle, placement, placement.MultiplyPoint3x4(tip)));
                        }
                    }
                    if (!live)
                    {
                        if (Playing) owner.document.Pause();
                        ReadSelectionExposures();
                        foreach (var pair in selectedDrawings)
                        {
                            int layer = pair.Value.Layer;
                            if (selectionExposures.TryGetValue(layer, out var exposure) &&
                                (allFrames || exposure.drawing == pair.Key))
                                AddTarget(layer, pair.Key, exposure.drawing, exposure.worldToDrawing, pair.Value, exposure.opacity);
                        }
                    }
                    if (pointTargets.Count == 0) Notice("No selected strokes on this frame.");
                }
                else
                {
                    live = live && CanFollow(owner.selected);
                    if (!ResolvePaintTarget(live)) return;
                    N.Check(ImmLiveDrawingEdits.GetFrameDrawing(owner.Doc, inkLayer, inkSlot, out ulong drawing));
                    if (live)
                        liveTargets.Add(EnterLiveDrawing(inkLayer, drawing, worldToInk, worldToInk.MultiplyPoint3x4(tip)));
                    else AddTarget(inkLayer, drawing, drawing, worldToInk, null, inkOpacity);
                }
                if (live)
                {
                    sweepTick = owner.timelineClock.local;
                    lastSweepTip = tip;
                }

                void AddTarget(int layer, ulong drawing, ulong visible, Matrix4x4 inverse, DrawingHits mask, float opacity)
                {
                    var target = new PointTarget
                    {
                        Layer = layer, Inverse = inverse, Mask = mask, VisibleAtStart = visible, Opacity = opacity,
                        Source = ReadSweepTarget(layer, drawing, inkRevision, inverse.MultiplyPoint3x4(tip))
                    };
                    if (tool == PaintTool.Grab) BindGrab(target);
                    pointTargets.Add(target);
                }
            }

            private float SweepInfluence(float pressure)
            {
                // In Opacity mode Strength is the target alpha. Zero is a
                // meaningful target and a light press can still reach it.
                if (opacitySweep) return 1f;
                if (sweepTool == PaintTool.Grab) return sweepStrength;
                if (sweepTool is PaintTool.Thickness or PaintTool.Erase or PaintTool.Recolour)
                {
                    // Colour and erase apply their own curves after falloff.
                    return BrushPressure(pressure, squared: sweepTool == PaintTool.Thickness) * sweepStrength;
                }
                return pressure * sweepStrength;
            }

            private void PointToolInput(Pose hand, float pressure, bool start, PaintTool tool)
            {
                Vector3 tip = TipPosition(hand);
                if (start) BeginPointSweep(tip, tool);
                if (pointTargets.Count == 0) return;
                if (!Ready || owner.selected != inkLayer || owner.revisions.Presented != inkRevision ||
                    sweepTool != tool || (maskedSweep && !SelectionCurrent()))
                {
                    ClearPointSweep();
                    return;
                }
                if (liveTargets.Count != 0)
                {
                    SampleLiveSweep(tip, pressure);
                    return;
                }
                float influence = pressure > 0 ? SweepInfluence(pressure) : 0;
                foreach (var target in pointTargets)
                {
                    // Playback is paused during a static sweep. Recheck the frame before publishing.
                    if (pressure <= 0 && (!VisibleDrawing(target.Layer, out ulong drawing, out _) ||
                        drawing != target.VisibleAtStart))
                    {
                        ClearPointSweep();
                        return;
                    }
                    if (pressure <= 0) continue;
                    Vector3 local = target.Inverse.MultiplyPoint3x4(tip);
                    if (influence <= 0)
                    {
                        // Do not bridge an inactive portion of the path on the next pull.
                        target.Source.Previous = local;
                        continue;
                    }
                    if (tool == PaintTool.Grab) PullGrab(target, local, influence);
                    else if (tool == PaintTool.Optimize) SweepOptimize(target, local);
                    else if (tool is PaintTool.Thickness or PaintTool.Nudge) SweepSculpt(target, local, influence);
                    else SweepColour(target, local, influence);
                }
                if (pressure <= 0) CommitPointSweep();
            }

            private PointTarget EnterLiveDrawing(int layer, ulong drawing, Matrix4x4 inverse, Vector3 edge)
            {
                var liveTarget = pointTargets.Find(target => target.Layer == layer && target.Source.Drawing == drawing);
                if (liveTarget == null)
                {
                    liveTarget = new PointTarget { Layer = layer, VisibleAtStart = drawing };
                    if (maskedSweep) selectedDrawings.TryGetValue(drawing, out liveTarget.Mask);
                    pointTargets.Add(liveTarget);
                }
                liveTarget.Inverse = inverse;
                // An unselected exposure advances the gesture without loading or editing its ink.
                if (maskedSweep && liveTarget.Mask == null)
                {
                    liveTarget.Source = new SweepTarget { Drawing = drawing, Previous = edge };
                    return liveTarget;
                }
                // Colour weights blend from the original, even on revisiting linked drawings.
                liveTarget.Source = ReadSweepTarget(layer, drawing, inkRevision, edge,
                    sweepTool is PaintTool.Nudge or PaintTool.Thickness or PaintTool.Grab ? liveTarget.Changes : null);
                if (sweepTool == PaintTool.Grab)
                {
                    // A loop can bring this drawing back under a different part of the hand path.
                    liveTarget.Strength.Clear();
                    BindGrab(liveTarget);
                }
                return liveTarget;
            }

            private void SampleLiveSweep(Vector3 tip, float pressure)
            {
                if ((!maskedSweep && SelectionLocked) || !owner.timelineClockValid)
                {
                    ClearPointSweep();
                    return;
                }
                long now = owner.timelineClock.local;
                bool active = false;
                if (pressure > 0 && Playing)
                {
                    bool leftMaskedDrawing = false;
                    for (int i = 0; i < liveTargets.Count; i++)
                    {
                        var previous = liveTargets[i];
                        if (previous == null) continue;
                        var current = SampleLiveLayer(previous, now, tip, pressure);
                        liveTargets[i] = current;
                        active |= current != null;
                        if (previous != current && previous.MaskedCount > 0)
                        {
                            // Clear before forgetting the last owner so cancellation
                            // during a later layer's sample cannot strand a mask.
                            if (!leftMaskedDrawing) ClearPreviewInk();
                            previous.MaskedCount = 0;
                            leftMaskedDrawing = true;
                        }
                    }
                    if (leftMaskedDrawing) RestoreSweepMasks(liveTargets);
                }
                lastSweepTip = tip;
                sweepTick = now;
                if (active) return;
                CommitPointSweep();
                ClearPointSweep();
            }

            private PointTarget SampleLiveLayer(PointTarget liveTarget, long now, Vector3 tip, float pressure)
            {
                int layer = liveTarget.Layer;
                if (owner.workspaceHidden.Contains(layer) ||
                    !owner.timelineData.TryGetValue(layer, out var data) ||
                    !owner.treeNodes.TryGetValue(layer, out var node) ||
                    owner.document.GetLayerDiagnostics(layer) is not { IsWorldVisible: true } state ||
                    !TryWorldToInk(layer, out var inverse) ||
                    !owner.SampleExposure(node, data, now, out int slot, out _, out _, out _)) return null;
                // Only hand motion pushes or pulls points. Other brushes also
                // affect artwork passing under a stationary hand.
                bool displace = sweepTool is PaintTool.Nudge or PaintTool.Grab;
                Vector3 from = displace ? inverse.MultiplyPoint3x4(lastSweepTip) : liveTarget.Source.Previous;
                liveTarget.Source.Previous = from;
                liveTarget.Inverse = inverse;
                Vector3 local = inverse.MultiplyPoint3x4(tip);
                float influence = SweepInfluence(pressure);
                float consumed = 0;
                if (!VisitExposures(node, data, sweepTick, now, ChangeDrawing)) return null;
                ChangeDrawing(slot, now);
                Apply(local, true, 1);
                return liveTarget;

                void Apply(Vector3 point, bool preview, float fraction)
                {
                    if (preview) liveTarget.Opacity = state.WorldOpacity;
                    if (influence <= 0 || (maskedSweep && liveTarget.Mask == null))
                    {
                        consumed = fraction;
                        liveTarget.Source.Previous = point;
                        return;
                    }
                    if (sweepTool == PaintTool.Grab) PullGrab(liveTarget, point, influence, preview);
                    else if (sweepTool is PaintTool.Nudge or PaintTool.Thickness)
                    {
                        // Thickness accumulates with elapsed time. Nudge already
                        // receives only the displacement within this exposure.
                        float weight = sweepTool == PaintTool.Thickness ? fraction - consumed : 1;
                        SweepSculpt(liveTarget, point, influence * weight, preview);
                        consumed = fraction;
                    }
                    else
                    {
                        SweepColour(liveTarget, point, influence, preview, fraction - consumed);
                        consumed = fraction;
                    }
                }

                void ChangeDrawing(int nextSlot, long tick)
                {
                    ulong drawing = data.Drawings[nextSlot];
                    if (drawing == liveTarget.Source.Drawing) return;
                    float t = now > sweepTick ? (tick - sweepTick) / (float)(now - sweepTick) : 1;
                    Vector3 edge = Vector3.Lerp(from, local, t);
                    Apply(edge, false, t);
                    liveTarget.Preview?.Dispose();
                    liveTarget.Preview = null;
                    liveTarget.Source.Strokes = null;
                    liveTarget = EnterLiveDrawing(layer, drawing, inverse, edge);
                }
            }

            private readonly List<int> candidates = new();

            // Point tools apply their own falloff, even on transparent ink. Only prune by bounds.
            private List<int> SweepCandidates(PointTarget target, Vector3 from, Vector3 tip, float radius)
            {
                var source = target.Source;
                candidates.Clear();
                int count = QueryHits(target.Layer, source.Drawing, source.Revision, new ImmLiveDrawingEdits.StrokeQuery
                {
                    Shape = ImmLiveDrawingEdits.QueryShape.SweptSphere,
                    From = from, To = tip, Radius = radius, Flags = ImmLiveDrawingEdits.QueryFlags.BoundsOnly
                });
                bool scan = count < 0;
                if (scan) count = StrokeCount(source);
                bool moving = !scan && sweepTool is PaintTool.Nudge or PaintTool.Thickness or PaintTool.Grab;
                for (int k = 0; k < count; ++k)
                {
                    int index = scan ? k : (int)queryHits[k].Ordinal;
                    if (target.Mask != null && !target.Mask.ContainsKey(index)) continue;
                    if (!moving || !target.Changes.ContainsKey(index)) candidates.Add(index);
                }
                // In-progress edits can leave the indexed bounds before the gesture commits.
                if (moving)
                    for (int k = 0; k < target.Changes.Count; ++k) candidates.Add(target.Changes.Keys[k]);
                return candidates;
            }

            private void SweepColour(PointTarget target, Vector3 tip, float pressure, bool preview = true,
                float exposureFraction = 1)
            {
                var source = target.Source;
                Vector3 from = source.Previous;
                source.Previous = tip;
                // Calibrate flow at 60 samples per second. A dropped frame should
                // neither flood the drawing nor charge every crossed exposure in full.
                float samples = 60f * Mathf.Min(Time.unscaledDeltaTime, 0.05f) * exposureFraction;
                if (samples <= 0) return;
                Vector3 delta = tip - from;
                float lengthSquared = delta.sqrMagnitude;
                float radius = owner.brushWidth * target.Inverse.MultiplyVector(Vector3.right).magnitude;
                var path = new Bounds(from, Vector3.zero);
                path.Encapsulate(tip);
                path.Expand(2 * radius);
                bool changed = false;
                foreach (int index in SweepCandidates(target, from, tip, radius))
                {
                    var (stroke, bounds) = SweepStroke(source, index);
                    if (!bounds.Intersects(path) || (target.Mask != null && !target.Mask.ContainsKey(index))) continue;
                    target.Strength.TryGetValue(index, out var weights);
                    for (int i = 0; i < stroke.Points.Length; i++)
                    {
                        var point = stroke.Points[i];
                        float falloff = SweepFalloff(point.Position, from, delta, lengthSquared, radius + point.Width);
                        if (falloff <= 0) continue;
                        float blend = falloff / (erasing ? 0.75f : Mathf.Max(0.0001f, 1 - colourCore * colourCore));
                        float flow = Mathf.Clamp01(pressure) * Mathf.SmoothStep(0, 1, blend);
                        float previous = weights == null ? 0 : weights[i];
                        if (flow <= 0 || previous >= 1) continue;
                        float strength;
                        if (erasing || opacitySweep)
                        {
                            // Erase builds up over time. Opacity paints the chosen
                            // value once, using the strongest contact in this pass.
                            strength = erasing ? Mathf.Min(1, previous + samples * flow * flow)
                                : Mathf.Max(previous, flow);
                            if (strength == previous) continue;
                            float alpha = erasing ? Mathf.Max(0, point.Alpha - strength)
                                : Mathf.Lerp(point.Alpha, sweepStrength, strength);
                            if (alpha == point.Alpha) continue;
                            point.Alpha = alpha;
                        }
                        else
                        {
                            // Build up toward one blend result, including on linked holds.
                            strength = 1 - (1 - previous) * Mathf.Pow(1 - flow * flow * flow, samples);
                            Color mixed = Color.Lerp(point.Color, BlendColour(point.Color, pigment, sweepMode), strength);
                            if (mixed == point.Color) continue;
                            point.Color = mixed;
                        }
                        if (weights == null)
                        {
                            weights = new float[stroke.Points.Length];
                            target.Strength.Add(index, weights);
                            target.Changes.Add(index, stroke.WithPoints((PaintPoint[])stroke.Points.Clone()));
                        }
                        weights[i] = strength;
                        target.Changes[index].Points[i] = point;
                        changed = true;
                    }
                }
                if (!preview || target.VisibleAtStart != source.Drawing) return;
                if (changed || (target.Preview == null && target.Changes.Count > 0))
                {
                    target.Preview ??= new StrokeGhost();
                    bool masked = MaskSweepInk(target);
                    if (erasing && !masked)
                        for (int k = 0; k < target.Changes.Count; ++k)
                            SweepStroke(source, target.Changes.Keys[k]);
                    target.Preview.SetSweep(target.Changes, erasing && !masked ? source.Strokes : null, owner.SupportsViewFade);
                }
                target.Preview?.Render(target.Inverse.inverse, owner.view, target.Opacity);
            }

            private DrawingPass[] SweepSelection(Dictionary<ulong, HashSet<int>> deletions)
            {
                var result = new List<DrawingPass>();
                foreach (var pair in selectedDrawings)
                {
                    var indices = new List<int>();
                    int shift = 0;
                    // Only members of this selection can have been removed.
                    foreach (int index in pair.Value.Keys)
                    {
                        if (deletions != null && deletions.TryGetValue(pair.Key, out var removed) &&
                            removed.Contains(index)) shift++;
                        else indices.Add(index - shift);
                    }
                    if (indices.Count != 0)
                        result.Add(new DrawingPass { Layer = pair.Value.Layer, Drawing = pair.Key, Indices = indices.ToArray() });
                }
                return result.ToArray();
            }

            internal void RestoreStrokeSelection(TimelineEdit edit, bool undo, ulong revision)
            {
                ClearSelection();
                var passes = undo ? edit.SelectionBeforeEdit : edit.SelectionAfterEdit;
                if (passes.Length == 0) return;
                selectionLayer = edit.SelectionAnchor ?? edit.Layer;
                if (owner.selected != selectionLayer) return;
                selectionRevision = revision;
                foreach (var pass in passes)
                {
                    var hits = new DrawingHits { Layer = pass.Layer };
                    foreach (int index in pass.Indices)
                    {
                        N.Check(ImmLiveDrawingEdits.ReadStroke(owner.Doc, pass.Layer, pass.Drawing,
                            revision, index, out var stroke, out _));
                        hits.Add(index, stroke);
                    }
                    selectedDrawings.Add(pass.Drawing, hits);
                }
                acrossLayers = HasOtherLayers(selectionLayer);
                UpdateSelectionMesh();
                if ((undo ? edit.PreviousSelectionPivot : edit.SelectionPivot) is Pose pivot) selectionPivot = pivot;
            }

            private int QueueWholeStrokeErase(TimelineEdit edit, Dictionary<ulong, HashSet<int>> deletions)
            {
                // Live sweeps can revisit a drawing after releasing its point cache.
                // Read only the removed originals from the still-published revision.
                edit.Erased = true;
                foreach (var pass in edit.Passes)
                {
                    var removed = deletions[pass.Drawing];
                    pass.Indices = new int[removed.Count];
                    removed.CopyTo(pass.Indices);
                    Array.Sort(pass.Indices);
                    pass.Strokes = new Stroke[removed.Count];
                    for (int i = 0; i < pass.Indices.Length; i++)
                    {
                        N.Check(ImmLiveDrawingEdits.ReadStroke(owner.Doc, pass.Layer, pass.Drawing,
                            edit.Before.Revision, pass.Indices[i], out pass.Strokes[i], out _));
                        edit.BatchBytes += pass.Strokes[i].Points.LongLength * 80 + sizeof(int);
                        CheckSweepHistory(edit.BatchBytes + 2 * sizeof(uint));
                    }
                }
                return owner.QueuePass(edit, edit.Before, undo: false);
            }

            private void CheckSweepHistory(long bytes)
            {
                if (bytes <= HistoryByteLimit) return;
                const string message = "Too large to undo. Edit fewer strokes.";
                Notice(message);
                throw new InvalidOperationException(message);
            }

            private void CommitPointSweep(bool subdividing = false)
            {
                var passes = new List<DrawingPass>();
                var edits = new List<Stroke[]>();
                var deletions = new Dictionary<ulong, HashSet<int>>();
                bool wholeStrokes = erasing;
                foreach (var target in pointTargets)
                {
                    var changes = target.Changes;
                    if (changes.Count == 0) continue;
                    if (sweepTool is PaintTool.Grab or PaintTool.Nudge or PaintTool.Optimize) UpdateStrokeLengths(target);
                    var pass = new DrawingPass { Layer = target.Layer, Drawing = target.Source.Drawing };
                    var removed = new HashSet<int>();
                    if (erasing)
                        foreach (var pair in changes)
                            if (!Array.Exists(pair.Value.Points, point => point.Alpha > 0)) removed.Add(pair.Key);
                    wholeStrokes &= removed.Count == changes.Count;
                    if (removed.Count == 0)
                    {
                        pass.Indices = new int[changes.Count];
                        changes.Keys.CopyTo(pass.Indices, 0);
                        var strokes = new Stroke[changes.Count];
                        changes.Values.CopyTo(strokes, 0);
                        edits.Add(strokes);
                    }
                    else
                    {
                        deletions.Add(pass.Drawing, removed);
                        edits.Add(null); // Rebuild from the undo snapshot after recording the whole drawing.
                    }
                    passes.Add(pass);
                }
                if (passes.Count == 0) return;
                string label = subdividing ? "Subdivide strokes" : sweepTool switch
                {
                    PaintTool.Grab => "Grab points",
                    PaintTool.Thickness => "Adjust thickness",
                    PaintTool.Nudge => "Nudge points",
                    PaintTool.Optimize => "Optimize strokes",
                    PaintTool.Erase => "Erase points",
                    _ => opacitySweep ? "Paint opacity" : "Recolour points"
                };
                owner.Submit(label, () =>
                {
                    owner.RecordTimelineBefore(inkLayer, wholeStrokes ? AnimatedPaintProperty : PointSweepProperty,
                        passes: passes.ToArray());
                    var edit = owner.historyRecording;
                    if (edit.Before.Revision != inkRevision) throw new InvalidOperationException("The drawing changed.");
                    edit.KeepPlaybackOnPublish = liveTargets.Count != 0;
                    if (maskedSweep)
                    {
                        edit.PreviousSelectionPivot = selectionPivot;
                        edit.SelectionBeforeEdit = SweepSelection(null);
                        edit.SelectionAfterEdit = SweepSelection(deletions);
                        edit.BatchBytes = selectedCount * 2L * sizeof(int);
                    }
                    if (wholeStrokes) return QueueWholeStrokeErase(edit, deletions);
                    for (int i = 0; i < edits.Count; i++)
                    {
                        if (edits[i] != null) continue;
                        ulong drawing = passes[i].Drawing;
                        var removed = deletions[drawing];
                        var changes = pointTargets.Find(t => t.Source.Drawing == drawing).Changes;
                        var source = edit.Before.Sweep[i];
                        var remaining = new List<Stroke>(source.Length - removed.Count);
                        for (int j = 0; j < source.Length; j++)
                            if (!removed.Contains(j))
                                remaining.Add(changes.TryGetValue(j, out var replacement) ? replacement : source[j]);
                        edits[i] = remaining.ToArray();
                    }
                    edit.GeometrySweep = sweepTool is PaintTool.Thickness or PaintTool.Grab or PaintTool.Nudge or PaintTool.Optimize;
                    long bytes = edit.Before.Bytes + edit.BatchBytes + sizeof(uint);
                    foreach (var drawing in edits) bytes += StrokeHistoryBytes(drawing);
                    CheckSweepHistory(bytes);
                    return owner.QueueSweep(edit, edit.Before, edits.ToArray());
                });
            }
        }
    }
}
