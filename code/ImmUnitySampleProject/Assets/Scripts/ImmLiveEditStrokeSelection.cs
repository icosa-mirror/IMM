using System;
using System.Collections.Generic;
using System.Linq;
using ImmPlayer.Authoring;
using UnityEngine;
using UnityEngine.UIElements;
using Stroke = ImmPlayer.Authoring.ImmLiveDrawingEdits.Stroke;

namespace ImmPlayer
{
    public sealed partial class ImmLiveEditPanel
    {
        private sealed partial class TimelinePanel
        {
            // Linked exposures share a handle. Only the visible drawing gets a ghost.
            private sealed class DrawingHits : SortedList<int, Stroke>
            {
                internal int Layer;
                internal bool Visible, Dirty = true;
                internal Matrix4x4 Placement;
                internal float GripOpacity = 1;
                private Matrix4x4 boundsPlacement;
                private Bounds? pivotBounds;

                internal void MarkChanged()
                {
                    Dirty = true;
                    pivotBounds = null;
                }

                // Transform the actual points, not the corners of a local box.
                // A rotated asymmetric drawing can otherwise shift the pivot.
                internal Bounds PivotBounds(Matrix4x4 placement)
                {
                    if (pivotBounds.HasValue && boundsPlacement.Equals(placement)) return pivotBounds.Value;
                    var bounds = new Bounds(placement.MultiplyPoint3x4(Values[0].Points[0].Position), Vector3.zero);
                    for (int i = 0; i < Count; ++i)
                        foreach (var point in Values[i].Points)
                            bounds.Encapsulate(placement.MultiplyPoint3x4(point.Position));
                    boundsPlacement = placement;
                    pivotBounds = bounds;
                    return bounds;
                }
            }
            private readonly Dictionary<ulong, DrawingHits> selectedDrawings = new();
            private bool allLayers, allFrames, acrossLayers;
            private int visibleSelectionCount;
            private readonly List<(ulong drawing, DrawingHits source, StrokeGhost ghost)> selectionPreviews = new();
            private readonly Dictionary<int, (ulong drawing, Matrix4x4 worldToDrawing, float opacity)> selectionExposures = new();
            private bool sweeping;
            private int selectedCount;
            private int selectionLayer, selectionSlot;
            private ulong selectionRevision;
            private Button clearSelection, deleteSelection, subdivideSelection;
            private Label selectionCountLabel;
            private ulong selectionDrawing;

            private void SelectAllStrokes()
            {
                if (!Ready) return;
                ClearSelection();
                try
                {
                    StartSelection();
                    CollectHits(default, true);
                    if (selectedCount == 0) Notice("No visible strokes to select.");
                }
                catch (Exception error)
                {
                    ClearSelection();
                    Notice(error.Message);
                }
                finally { sweepTargets.Clear(); }
            }

            private void DeleteSelectedStrokes()
            {
                if (!Ready || !SelectionCurrent() || selectedCount == 0) return;
                long bytes = StrokeHistoryBytes(selectedDrawings.Values.SelectMany(hits => hits.Values));
                if (!SelectionFitsHistory(bytes, selectedCount)) return;
                owner.Submit($"Delete {selectedCount} strokes", () =>
                {
                    var edit = RecordSelectedDrawings(AnimatedPaintProperty);
                    edit.Erased = true;
                    edit.KeepPlaybackOnPublish = Playing;
                    // The removal passes already hold the strokes and original indices
                    // for Undo. Clear the selection only once the deletion publishes.
                    edit.SelectionBeforeEdit = edit.SelectionAfterEdit = Array.Empty<DrawingPass>();
                    edit.BatchBytes = bytes + selectedCount * (long)sizeof(int);
                    return owner.QueuePass(edit, edit.Before, undo: false);
                });
            }

            private DrawingPass[] SelectedPasses(bool includeStrokes)
            {
                var passes = new DrawingPass[selectedDrawings.Count];
                int i = 0;
                foreach (var pair in selectedDrawings)
                {
                    var hits = pair.Value;
                    var pass = new DrawingPass { Layer = hits.Layer, Drawing = pair.Key, Indices = new int[hits.Count] };
                    hits.Keys.CopyTo(pass.Indices, 0);
                    if (includeStrokes)
                    {
                        pass.Strokes = new Stroke[hits.Count];
                        hits.Values.CopyTo(pass.Strokes, 0);
                    }
                    passes[i++] = pass;
                }
                return passes;
            }

            private void RememberCopySource(TimelineEdit edit)
            {
                // Undo restores the original drawing handles. Only their selected
                // indices and the custom pivot need to travel with the edit.
                edit.SelectionBeforeEdit = SelectedPasses(false);
                edit.PreviousSelectionPivot = selectionPivot;
                edit.BatchBytes += selectedCount * (long)sizeof(int);
            }

            internal void RetainSelectionOnAppend(TimelineEdit edit, AppendSelectionMode mode = AppendSelectionMode.Preserve)
            {
                // Append-only edits keep the original indices valid in both directions.
                if (selectedCount == 0 || !SelectionCurrent() || selectionRevision != edit.Before.Revision) return;
                RememberCopySource(edit);
                edit.SelectionAfterEdit = mode == AppendSelectionMode.RestoreOnUndo
                    ? Array.Empty<DrawingPass>() : edit.SelectionBeforeEdit;
                if (mode == AppendSelectionMode.Preserve) edit.SelectionPivot = selectionPivot;
            }

            private TimelineEdit RecordSelectedDrawings(int property)
            {
                owner.RecordTimelineBefore(selectionLayer, property, passes: SelectedPasses(property != MoveStrokeProperty));
                var edit = owner.historyRecording;
                edit.AcrossLayers = acrossLayers;
                if (edit.Before.Revision != selectionRevision)
                    throw new InvalidOperationException("The selected drawings changed.");
                return edit;
            }

            private bool subtractSweep;
            private sealed class SweepTarget
            {
                internal ulong Drawing;
                internal long? SelectionTick;
                internal Vector3 Previous;
                internal int Layer;
                internal ulong Revision;
                internal Dictionary<int, (Stroke stroke, Bounds bounds)> Strokes = new();
            }
            private readonly Dictionary<int, List<SweepTarget>> sweepTargets = new();

            private void StartSelection()
            {
                selectionLayer = owner.selected;
                selectionRevision = owner.HistoryRevisions().Presented;
            }

            private void SweepInput(Pose aim, bool start)
            {
                if (start)
                {
                    CancelPaint();
                    if (!Ready || page != null) return;
                    if (!allLayers && !ResolvePaintTarget(running: true)) return;
                    // Latch the mode once so easing off ALT during a sweep
                    // cannot turn a subtraction into an addition.
                    float alt = pointer.AlternatePressure;
                    if (!SelectionCurrent() || alt <= 0.70f)
                        ClearSelection();
                    StartSelection();
                    subtractSweep = alt > 0.95f;
                    sweeping = true;
                }
                if (!sweeping) return;
                if (!SelectionCurrent()) { CancelPaint(); return; }
                if (!Ready) { sweepTargets.Clear(); return; }
                CollectHits(TipPosition(aim), false);
            }

            private bool VisibleDrawing(int layer, out ulong drawing, out Matrix4x4 inverse)
                => VisibleDrawing(layer, out drawing, out inverse, out _);

            private bool VisibleDrawing(int layer, out ulong drawing, out Matrix4x4 inverse, out float opacity)
            {
                opacity = 0;
                drawing = 0;
                inverse = default;
                if (!owner.timelineData.TryGetValue(layer, out var data) || data.Drawings.Length == 0 ||
                    !owner.treeNodes.TryGetValue(layer, out var node) || Locked(node) ||
                    Hidden(node) ||
                    !owner.TrySampleSequence(node, data, SequenceTick(owner.timelinePlayTime), out int slot,
                        out _, out _)) return false;
                var state = owner.document.GetLayerDiagnostics(layer);
                if (!state.HasValue || !state.Value.IsWorldVisible || state.Value.WorldOpacity <= 0 ||
                    !TryWorldToInk(layer, out inverse)) return false;
                drawing = data.Drawings[slot];
                opacity = state.Value.WorldOpacity;
                return true;
            }

            private void CollectHits(Vector3 worldTip, bool selectAll)
            {
                bool changed = false;
                if (allLayers)
                {
                    foreach (var layer in owner.timelineData.Keys)
                        changed |= CollectLayer(layer, worldTip, selectAll);
                }
                else changed = CollectLayer(selectionLayer, worldTip, selectAll);
                if (!changed) return;
                // Scope limits new hits. Existing hits from earlier sweeps can still
                // require document coordinates after switching back to Active layer.
                acrossLayers = HasOtherLayers(selectionLayer);
                UpdateSelectionMesh();
            }

            private bool HasOtherLayers(int activeLayer)
            {
                foreach (var hits in selectedDrawings.Values)
                    if (hits.Layer != activeLayer) return true;
                return false;
            }

            private void FollowSelectionLayer()
            {
                // The active row determines where new hits and frame copies go.
                // Existing hits retain their original layer and drawing handles.
                if (selectedCount == 0 || selectionLayer == owner.selected ||
                    selectionRevision != owner.revisions.Presented || !Ready) return;
                bool combined = HasOtherLayers(owner.selected);
                if (combined != acrossLayers)
                {
                    if (!SelectionInverse(out var oldInverse)) { ClearSelection(); return; }
                    acrossLayers = combined;
                    selectionLayer = owner.selected;
                    if (!SelectionInverse(out var newInverse)) { ClearSelection(); return; }
                    var change = newInverse * oldInverse.inverse;
                    selectionPivot = PlacePivot(change, selectionPivot);
                    if (copyTransform.HasValue) copyTransform = change * copyTransform.Value * change.inverse;
                }
                else selectionLayer = owner.selected;
                if (!SelectionCurrent()) { ClearSelection(); return; }
                SyncSelectionDrawing(true);
            }

            private SweepTarget ReadSweepTarget(int layer, ulong drawing, ulong revision, Vector3 tip,
                SortedList<int, Stroke> edits = null)
            {
                var target = new SweepTarget { Drawing = drawing, Previous = tip, Layer = layer, Revision = revision };
                if (edits != null)
                    foreach (var pair in edits) CacheStroke(target, pair.Key, pair.Value);
                return target;
            }

            private static void CacheStroke(SweepTarget target, int index, Stroke stroke)
            {
                var bounds = new Bounds(stroke.Points[0].Position, Vector3.zero);
                float width = 0;
                foreach (var point in stroke.Points)
                {
                    bounds.Encapsulate(point.Position);
                    width = Mathf.Max(width, point.Width);
                }
                bounds.Expand(2 * 1.415f * width);
                target.Strokes[index] = (stroke, bounds);
            }

            private (Stroke stroke, Bounds bounds) SweepStroke(SweepTarget target, int index)
            {
                if (target.Strokes.TryGetValue(index, out var cached)) return cached;
                ImmLiveEditNative.Check(ImmLiveDrawingEdits.ReadStroke(owner.Doc, target.Layer, target.Drawing,
                    target.Revision, index, out var stroke, out _));
                CacheStroke(target, index, stroke);
                return target.Strokes[index];
            }

            private int StrokeCount(SweepTarget target)
            {
                ImmLiveEditNative.Check(ImmLiveDrawingEdits.GetDrawingInfo(owner.Doc, target.Layer, target.Drawing,
                    target.Revision, out var info));
                return checked((int)info.StrokeCount);
            }

            private bool CollectLayer(int layer, Vector3 worldTip, bool selectAll)
            {
                if (!VisibleDrawing(layer, out var drawing, out var inverse))
                {
                    sweepTargets.Remove(layer);
                    return false;
                }
                var tip = inverse.MultiplyPoint3x4(worldTip);
                float radius = owner.brushWidth * inverse.MultiplyVector(Vector3.right).magnitude;
                long now = SequenceTick(owner.timelinePlayTime);
                bool changed = false;
                if (sweepTargets.TryGetValue(layer, out var targets) && !allFrames && !selectAll && Playing &&
                    targets[0].SelectionTick is long previous && now > previous)
                {
                    // Split the tip path when playback crosses more than one drawing between samples.
                    var data = owner.timelineData[layer];
                    var from = targets[0].Previous;
                    if (!VisitExposures(owner.treeNodes[layer], data, previous, now, (slot, tick) =>
                    {
                        ulong next = data.Drawings[slot];
                        if (next == targets[0].Drawing) return;
                        var edge = Vector3.Lerp(from, tip, (tick - previous) / (float)(now - previous));
                        changed |= CollectDrawing(layer, targets[0], edge, radius, false);
                        targets[0] = ReadSweepTarget(layer, next, selectionRevision, edge);
                    })) targets = null;
                }
                if (targets == null || (!allFrames && targets[0].Drawing != drawing))
                {
                    targets = new List<SweepTarget>();
                    if (allFrames)
                    {
                        // Read each shared drawing once per gesture, even across holds and loops.
                        foreach (ulong handle in new HashSet<ulong>(owner.timelineData[layer].Drawings))
                            targets.Add(ReadSweepTarget(layer, handle, selectionRevision, tip));
                    }
                    else targets.Add(ReadSweepTarget(layer, drawing, selectionRevision, tip));
                    sweepTargets[layer] = targets;
                }
                if (!allFrames) targets[0].SelectionTick = Playing ? now : null;
                foreach (var target in targets)
                    changed |= CollectDrawing(layer, target, tip, radius, selectAll);
                return changed;
            }

            private bool CollectDrawing(int layer, SweepTarget target, Vector3 tip, float radius, bool selectAll)
            {
                ulong drawing = target.Drawing;
                var path = new Bounds(target.Previous, Vector3.zero);
                path.Encapsulate(tip);
                path.Expand(2 * radius);
                bool changed = false;
                selectedDrawings.TryGetValue(drawing, out var hits);
                bool remove = !selectAll && subtractSweep;
                // VisitExposures already resolved the drawing, including crossed and held frames.
                int count = -1;
                if (!selectAll && TryWorldToInk(layer, out var inverse))
                    count = QueryHits(layer, drawing, target.Revision, new ImmLiveDrawingEdits.StrokeQuery
                    {
                        Shape = ImmLiveDrawingEdits.QueryShape.SweptSphere,
                        From = target.Previous, To = tip, Radius = radius,
                        Flags = ImmLiveDrawingEdits.QueryFlags.Eye,
                        Eye = inverse.MultiplyPoint3x4(owner.view.transform.position)
                    });
                bool scan = count < 0;
                if (scan) count = StrokeCount(target);
                for (int k = 0; k < count; ++k)
                {
                    int i = scan ? k : (int)queryHits[k].Ordinal;
                    if ((hits?.ContainsKey(i) == true) != remove) continue;
                    var (stroke, bounds) = remove && !scan ? default : SweepStroke(target, i);
                    if (scan && !selectAll && (!bounds.Intersects(path) ||
                        !TouchesPath(stroke, target.Previous, tip, radius))) continue;
                    hits ??= selectedDrawings[drawing] = new DrawingHits { Layer = layer };
                    hits.MarkChanged();
                    if (remove) hits.Remove(i);
                    else hits.Add(i, stroke);
                    changed = true;
                }
                if (hits?.Count == 0) selectedDrawings.Remove(drawing);
                target.Previous = tip;
                return changed;
            }

            private static bool TouchesPath(Stroke stroke, Vector3 from, Vector3 to, float radius)
            {
                // Test the closest point along the sweep so fast motion cannot skip a thin line.
                Vector3 travel = to - from;
                float length = travel.sqrMagnitude;
                for (int j = 1; j < stroke.Points.Length; j++)
                {
                    var a = stroke.Points[j - 1];
                    var b = stroke.Points[j];
                    Vector3 edge = b.Position - a.Position;
                    Vector3 offset = a.Position - from;
                    float along = Vector3.Dot(edge, travel);
                    float projection = Vector3.Dot(offset, travel);
                    float det = length * edge.sqrMagnitude - along * along;
                    float t = det > 0 ? Mathf.Clamp01((along * projection - length * Vector3.Dot(offset, edge)) / det) : 0;
                    float s = length > 0 ? Mathf.Clamp01((projection + t * along) / length) : 0;
                    if (DistanceSquared(from + s * travel, a, b, stroke.Brush, out _) <= radius * radius)
                        return true;
                }
                return false;
            }

            private bool SelectionCurrent()
            {
                if (owner.selected != selectionLayer || owner.revisions.Presented != selectionRevision) return false;
                foreach (int layer in selectedLayers)
                    if (!owner.treeNodes.TryGetValue(layer, out var node) ||
                        Hidden(node) || Locked(node)) return false;
                return true;
            }

            private bool SelectionInverse(out Matrix4x4 inverse)
            {
                if (!acrossLayers) return TryWorldToInk(selectionLayer, out inverse);
                inverse = Matrix4x4.Scale(new Vector3(1, 1, -1)) * owner.navigation.View.inverse;
                return true;
            }

            private Matrix4x4 ToSelection(int layer)
            {
                if (!acrossLayers) return Matrix4x4.identity;
                if (!TryWorldToInk(layer, out var inverse))
                    throw new InvalidOperationException("Cannot transform a zero-scale layer.");
                SelectionInverse(out var reference);
                return reference * inverse.inverse;
            }

            // Keep geometry in drawing coordinates. Animated poses then change only
            // the render matrix, and a held exposure keeps its mesh.
            private void BindSelectionPreview(int slot, ulong drawing, DrawingHits hits)
            {
                if (slot == selectionPreviews.Count) selectionPreviews.Add((0, null, new StrokeGhost()));
                var preview = selectionPreviews[slot];
                if (preview.source != hits || hits.Dirty)
                {
                    preview.ghost.SetPaint(hits.Values, owner.SupportsViewFade);
                    selectionPreviews[slot] = (drawing, hits, preview.ghost);
                    hits.Dirty = false;
                }
                visibleSelectionCount += hits.Count;
            }

            private void ReleaseSelectionPreviews(int keep)
            {
                while (selectionPreviews.Count > keep)
                {
                    int last = selectionPreviews.Count - 1;
                    selectionPreviews[last].ghost.Dispose();
                    selectionPreviews.RemoveAt(last);
                }
            }

            private void RenderSelectionPreviews(Matrix4x4 placement, bool moving)
            {
                foreach (var preview in selectionPreviews)
                    preview.ghost.RenderSelection(placement * preview.source.Placement, owner.view, moving, preview.source.GripOpacity);
            }

            private void ReadSelectionExposures()
            {
                selectionExposures.Clear();
                foreach (int layer in selectedLayers)
                    if (VisibleDrawing(layer, out ulong drawing, out var inverse, out float opacity))
                        selectionExposures.Add(layer, (drawing, inverse, opacity));
            }

            private bool SyncSelectionDrawing(bool force = false)
            {
                int used = 0;
                if (acrossLayers)
                {
                    SelectionInverse(out var reference);
                    visibleSelectionCount = 0;
                    ReadSelectionExposures();
                    foreach (var pair in selectedDrawings)
                    {
                        var hits = pair.Value;
                        bool visible = selectionExposures.TryGetValue(hits.Layer, out var exposure) &&
                            exposure.drawing == pair.Key;
                        force |= hits.Visible != visible;
                        hits.Visible = visible;
                        if (!visible) continue;
                        hits.Placement = reference * exposure.worldToDrawing.inverse;
                        BindSelectionPreview(used++, pair.Key, hits);
                    }
                    if (!force) return visibleSelectionCount > 0;
                }
                else
                {
                    int slot = CurrentSlot();
                    if (slot < 0)
                    {
                        if (selectionSlot < 0 && !force) return false;
                        selectionSlot = -1;
                        visibleSelectionCount = 0;
                        ReleaseSelectionPreviews(0);
                        repeatCopy.SetEnabled(false);
                        copySelection.SetEnabled(false);
                        return false;
                    }
                    ulong drawing = owner.timelineData[selectionLayer].Drawings[slot];
                    force |= selectionSlot < 0;
                    selectionSlot = slot;
                    if (!force && drawing == selectionDrawing) return true;
                    selectionDrawing = drawing;
                    visibleSelectionCount = 0;
                    if (selectedDrawings.TryGetValue(drawing, out var hits))
                    {
                        hits.Placement = Matrix4x4.identity;
                        BindSelectionPreview(used++, drawing, hits);
                    }
                }
                ReleaseSelectionPreviews(used);
                repeatCopy.SetEnabled(copyTransform.HasValue && visibleSelectionCount > 0);
                copySelection.SetEnabled(!acrossLayers && selectedDrawings.Count == 1 && visibleSelectionCount > 0);
                return true;
            }

            private void ClearSelection()
            {
                selectedDrawings.Clear();
                selectedLayers.Clear();
                selectedCount = 0;
                visibleSelectionCount = 0;
                ReleaseSelectionPreviews(0);
                selectionCountLabel.text = "No selection";
                clearSelection.SetEnabled(false);
                deleteSelection?.SetEnabled(false);
                subdivideSelection?.SetEnabled(false);
                copySelection?.SetEnabled(false);
                copyToLayer?.SetEnabled(false);
                moveToLayer?.SetEnabled(false);
                copyTransform = null;
                repeatCopy?.SetEnabled(false);
            }

            private readonly HashSet<int> selectedLayers = new();

            private void UpdateSelectionMesh()
            {
                selectedCount = 0;
                selectedLayers.Clear();
                foreach (var hits in selectedDrawings.Values)
                {
                    selectedCount += hits.Count;
                    selectedLayers.Add(hits.Layer);
                }
                if (selectedCount == 0) { ClearSelection(); return; }
                copyTransform = null;
                repeatCopy.SetEnabled(false);
                SyncSelectionDrawing(true);
                CentreSelectionPivot();
                selectionCountLabel.text = selectedCount == 1 ? "1 stroke" : $"{selectedCount} strokes";
                clearSelection.SetEnabled(true);
                deleteSelection.SetEnabled(true);
                subdivideSelection.SetEnabled(true);
                copyToLayer.SetEnabled(owner.canSavePaint);
                moveToLayer.SetEnabled(owner.canSavePaint);
            }

            internal void SelectPresentedStrokes(TimelineEdit edit, bool undo = false, ulong? revision = null)
            {
                if (edit.Passes != null)
                {
                    int anchor = edit.SelectionAnchor ?? edit.Layer;
                    if (owner.selected != anchor || (!edit.AcrossLayers && SelectionLocked)) return;
                    ClearSelection();
                    selectionLayer = anchor;
                    acrossLayers = edit.AcrossLayers;
                    selectionRevision = revision ?? edit.After.Revision;
                    var moved = (undo ? edit.Before : edit.After).MovedStrokes;
                    int offset = 0;
                    foreach (var pass in edit.Passes)
                    {
                        var hits = new DrawingHits { Layer = pass.Layer };
                        for (int i = 0; i < pass.Indices.Length; i++)
                            hits.Add(pass.Indices[i], pass.Strokes == null ? moved[offset++] : pass.Strokes[i]);
                        selectedDrawings.Add(pass.Drawing, hits);
                    }
                    UpdateSelectionMesh();
                    if ((undo ? edit.PreviousSelectionPivot : edit.SelectionPivot) is Pose restored)
                        selectionPivot = restored;
                    if (edit.CopyTransform is Matrix4x4 transform)
                    {
                        copyTransform = transform;
                        repeatCopy.SetEnabled(visibleSelectionCount > 0);
                    }
                    return;
                }
                // To frame and Paste select the appended strokes by drawing.
                // Scrubbing changes which selection is visible, not what Redo restores.
                if (owner.selected != edit.Layer || Playing || SelectionLocked ||
                    edit.SelectionSlot is not int editedSlot || !owner.timelineData.TryGetValue(edit.Layer, out var track) ||
                    (uint)editedSlot >= (uint)track.Drawings.Length || track.Drawings[editedSlot] != edit.Drawing) return;
                var strokes = undo ? edit.Before.MovedStrokes : edit.StrokeBatch ?? edit.After.MovedStrokes;
                if (strokes.Length != edit.StrokeIndices.Length) return;
                ClearSelection();
                selectionLayer = edit.Layer;
                selectionRevision = revision ?? edit.After.Revision;
                acrossLayers = false;
                var selection = selectedDrawings[edit.Drawing] = new DrawingHits { Layer = edit.Layer };
                for (int i = 0; i < strokes.Length; ++i)
                    selection.Add(edit.StrokeIndices[i], strokes[i]);
                UpdateSelectionMesh();
                if ((undo ? edit.PreviousSelectionPivot : edit.SelectionPivot) is Pose pivot)
                    selectionPivot = pivot;
            }

            internal void FollowSelectionRevision(TimelineEdit edit, ulong previous)
            {
                if (selectedCount == 0 || selectionRevision != previous || selectionLayer != owner.selected) return;
                // A frame table edit changes which drawings are exposed. It does
                // not change the stroke ordinals in the drawings that survive.
                if (edit.Property == -1)
                {
                    if (!owner.timelineData.TryGetValue(edit.Layer, out var track)) return;
                    selectionRevision = owner.revisions.Presented;
                    if (!selectedLayers.Contains(edit.Layer)) return;
                    var exposed = new HashSet<ulong>(track.Drawings);
                    var removed = selectedDrawings.Where(pair => pair.Value.Layer == edit.Layer &&
                        !exposed.Contains(pair.Key)).Select(pair => pair.Key).ToArray();
                    if (removed.Length == 0) return;
                    foreach (ulong drawing in removed) selectedDrawings.Remove(drawing);
                    acrossLayers = HasOtherLayers(selectionLayer);
                    UpdateSelectionMesh();
                }
                else if (edit.Property == BaseLayerProperty || edit.Property == (int)KeyChannel.Transform ||
                    edit.Property == FrameRateProperty)
                    selectionRevision = owner.revisions.Presented;
            }

            private void DrawSelection()
            {
                if (selectedCount == 0 || pointTargets.Count != 0 || selectionGrip != null || layerGrip != null) return;
                if (!SelectionCurrent())
                {
                    ClearSelection();
                    return;
                }
                if (!Ready || !SyncSelectionDrawing() || visibleSelectionCount == 0) return;
                if (page == null && SelectionInverse(out var inverse))
                    RenderSelectionPreviews(inverse.inverse, moving: false);
            }

            private Button copySelection, pasteSelection, repeatCopy, copyToLayer, moveToLayer;
            private bool animateDuplicates;
            private Matrix4x4? copyTransform;

            private void RepeatCopy()
            {
                if (!copyTransform.HasValue || !Ready || !SelectionCurrent() || !SelectionTargetActive ||
                    (!acrossLayers && !ResolvePaintTarget())) return;
                if (Playing) owner.document.Pause();
                MoveSelection(copyTransform.Value, true);
            }
            private Stroke[] clipboard;
            private Matrix4x4 clipboardToDocument;
            private int clipboardLayer;
            private ulong clipboardDrawing;

            private void CopySelection()
            {
                if (!Ready || !SelectionCurrent() || visibleSelectionCount == 0 ||
                    acrossLayers || !selectedDrawings.TryGetValue(selectionDrawing, out var selection) ||
                    !TryWorldToInk(selectionLayer, out var inverse)) return;
                clipboard = new Stroke[visibleSelectionCount];
                selection.Values.CopyTo(clipboard, 0);
                clipboardLayer = selectionLayer;
                clipboardDrawing = selectionDrawing;
                clipboardToDocument = owner.navigation.View.inverse * inverse.inverse;
                pasteSelection.SetEnabled(true);
                Notice($"Copied {clipboard.Length} strokes. Select a frame or layer and press Paste.");
            }

            private Stroke[] ProjectSelection(DrawingPass[] sources, int targetLayer, Matrix4x4 worldToTarget)
            {
                var placements = new Dictionary<int, Matrix4x4>();
                foreach (var pass in sources)
                {
                    if (placements.ContainsKey(pass.Layer)) continue;
                    if (pass.Layer == targetLayer) placements.Add(pass.Layer, Matrix4x4.identity);
                    else if (TryWorldToInk(pass.Layer, out var inverse)) placements.Add(pass.Layer, worldToTarget * inverse.inverse);
                    else throw new InvalidOperationException("Check the source layer scale.");
                }

                var strokes = new Stroke[selectedCount];
                int index = 0;
                foreach (var pass in sources)
                {
                    var local = placements[pass.Layer];
                    float scale = local.MultiplyVector(Vector3.right).magnitude;
                    if (!(scale > 0) || !float.IsFinite(scale)) throw new InvalidOperationException("Check the layer scale.");
                    foreach (var stroke in pass.Strokes)
                        strokes[index++] = TransformStroke(stroke, local, scale);
                }
                return strokes;
            }

            private void TransferSelectionToLayer(bool move)
            {
                if (!Ready || !SelectionCurrent() || selectedCount == 0 ||
                    !owner.treeNodes.TryGetValue(selectionLayer, out var node)) return;
                var parent = IsLayerGroup(node) ? node : node.Parent;
                if (parent == null || Locked(parent)) return;
                if (Hidden(parent) || owner.document.GetLayerDiagnostics(parent.Info.Id)?.IsWorldVisible == false)
                { Notice("Show the destination group first."); return; }
                // PublishPass counts the new drawing plus the removed originals on
                // a move. Check both before creating a layer or discarding Redo.
                long bytes = StrokeHistoryBytes(selectedDrawings.Values.SelectMany(hits => hits.Values));
                if (!SelectionFitsHistory(move ? 2 * bytes : bytes, 0)) return;
                // New paint layers start at identity under their parent. Project
                // now, before playback can move that parent during layer creation.
                if (!TryWorldToInk(parent.Info.Id, out var worldToParent))
                { Notice("Check the destination layer scale."); return; }
                var sources = SelectedPasses(true);
                var strokes = ProjectSelection(sources, parent.Info.Id, worldToParent);
                if (!ImmLiveDrawingEdits.FitsDrawingLimits(strokes))
                { Notice("Too many strokes or points for a single drawing."); return; }
                int originalLayer = selectionLayer;
                int parentId = parent.Info.Id;
                var pivot = selectionPivot;
                owner.AddWorkspaceLayer(parentId, 1, NextLayerName(parent, "Selection"), id =>
                {
                    owner.WatchLayerCopy(originalLayer, id, parentId, move ? "Move" : "Copy",
                        new TimelineEdit { Layer = originalLayer, SelectionBeforeEdit = sources, PreviousSelectionPivot = pivot });
                    try
                    {
                        // The new layer has one static drawing. Playback may already
                        // have moved past the parent clip by the time it is ready.
                        ImmLiveEditNative.Check(ImmLiveDrawingEdits.GetFrameDrawing(owner.Doc, id, 0, out ulong drawing));
                        var destination = new DrawingPass { Layer = id, Drawing = drawing, Strokes = strokes };
                        var passes = new DrawingPass[move ? sources.Length + 1 : 1];
                        passes[0] = destination;
                        if (move)
                        {
                            foreach (var source in sources) source.RemoveOnApply = true;
                            sources.CopyTo(passes, 1);
                        }
                        owner.PublishPass(id, owner.historyPresented, passes,
                            move ? "Move selection to new layer" : "Copy selection to new layer",
                            createdFrom: originalLayer, moving: move);
                        if (!owner.awaitingCommit && owner.pending == 0) Notice(owner.status);
                    }
                    catch (Exception error) { Notice($"Transfer failed. {error.Message}"); }
                }, transferTarget: true);
            }

            private bool UseFrameClipboard => selectedCount == 0 && clipboard != null && owner.paintTool == PaintTool.Selection;

            private void CopyToFrames(bool all)
            {
                if (!owner.canSavePaint || !ResolvePaintTarget()) return;
                var frames = owner.timelineData[inkLayer].Drawings;
                if (selectedCount > 0)
                {
                    if (!SelectionCurrent()) return;
                    var sources = SelectedPasses(true);
                    Stroke[] Project() => ProjectSelection(sources, inkLayer, worldToInk);
                    if (all) CopyToOtherDrawings(frames, sources, Project);
                    else AppendSelection("Copy to frame", frames[inkSlot], sources.SelectMany(pass => pass.Strokes), Project);
                    return;
                }
                if (!all || !UseFrameClipboard) return;
                var local = ClipboardPlacement();
                float scale = local.MultiplyVector(Vector3.right).magnitude;
                if (!(scale > 0) || !float.IsFinite(scale)) { Notice("Check the destination layer scale."); return; }
                var source = new DrawingPass { Layer = clipboardLayer, Drawing = clipboardDrawing, Strokes = clipboard };
                CopyToOtherDrawings(frames, new[] { source },
                    () => Array.ConvertAll(clipboard, stroke => TransformStroke(stroke, local, scale)));
            }

            private static long StrokeHistoryBytes(IEnumerable<Stroke> strokes)
            {
                long bytes = 0;
                foreach (var stroke in strokes) bytes += stroke.Points.LongLength * 80;
                return bytes;
            }

            private bool SelectionFitsHistory(long strokeBytes, int retainedStrokes)
            {
                // The two history states store fixed headers. Restoring the source
                // selection also retains one ordinal per selected stroke.
                long bytes = strokeBytes + retainedStrokes * (long)sizeof(int) + 2 * sizeof(uint);
                if (bytes <= HistoryByteLimit) return true;
                Notice("Too many points to undo. Select fewer strokes.");
                return false;
            }

            private void CopyToOtherDrawings(ulong[] frames, DrawingPass[] sources, Func<Stroke[]> project)
            {
                // ProjectSelection emits contiguous runs in source order. Each target
                // gets the whole selection except the run that already belongs to it.
                var targets = new HashSet<ulong>(frames);
                var skip = new Dictionary<ulong, (int first, int count)>();
                int first = 0;
                long bytes = 0;
                foreach (var source in sources)
                {
                    bool exclude = source.Layer == inkLayer && targets.Contains(source.Drawing);
                    if (exclude) skip.Add(source.Drawing, (first, source.Strokes.Length));
                    int repeats = targets.Count - (exclude ? 1 : 0);
                    bytes += StrokeHistoryBytes(source.Strokes) * repeats;
                    first += source.Strokes.Length;
                }
                if (!SelectionFitsHistory(bytes, selectedCount)) return;

                var strokes = project();
                var passes = new List<DrawingPass>();
                foreach (ulong drawing in targets)
                {
                    var copies = strokes;
                    if (skip.TryGetValue(drawing, out var run))
                    {
                        if (run.count == strokes.Length) continue;
                        copies = new Stroke[strokes.Length - run.count];
                        Array.Copy(strokes, copies, run.first);
                        Array.Copy(strokes, run.first + run.count, copies, run.first, copies.Length - run.first);
                    }
                    passes.Add(new DrawingPass { Layer = inkLayer, Drawing = drawing, Strokes = copies });
                }
                if (passes.Count > 0)
                    owner.PublishPass(inkLayer, inkRevision, passes.ToArray(), "Copy selection to all frames",
                        selectedCount > 0 ? AppendSelectionMode.RestoreOnUndo : AppendSelectionMode.None);
            }

            private Matrix4x4 ClipboardPlacement() => clipboardLayer == inkLayer ? Matrix4x4.identity :
                worldToInk * owner.navigation.View * clipboardToDocument;

            private void PasteSelection()
            {
                if (clipboard == null || !ResolvePaintTarget()) return;
                // Within one animated layer, preserve its local coordinates. Across
                // layers, preserve canvas placement even after grip navigation.
                PasteStrokes(clipboard, ClipboardPlacement());
            }

            private void PasteStrokes(Stroke[] strokes, Matrix4x4 local)
            {
                ImmLiveEditNative.Check(ImmLiveDrawingEdits.GetFrameDrawing(owner.Doc, inkLayer, inkSlot, out var drawing));
                float scale = local.MultiplyVector(Vector3.right).magnitude;
                if (!(scale > 0) || !float.IsFinite(scale)) { Notice("Check the destination layer scale."); return; }
                AppendSelection("Paste", drawing, strokes,
                    () => Array.ConvertAll(strokes, stroke => TransformStroke(stroke, local, scale)));
            }

            private void AppendSelection(string action, ulong drawing, IEnumerable<Stroke> originals, Func<Stroke[]> project)
            {
                bool rememberSource = selectedCount > 0 && SelectionCurrent();
                long bytes = StrokeHistoryBytes(originals);
                if (!SelectionFitsHistory(bytes, rememberSource ? selectedCount : 0)) return;

                var source = project();
                owner.Submit($"{action} {source.Length} strokes", () =>
                {
                    owner.RecordTimelineBefore(inkLayer, PaintStrokeProperty, drawing);
                    var edit = owner.historyRecording;
                    if (edit.Before.Revision != inkRevision)
                        throw new InvalidOperationException("Drawing changed before copying strokes.");
                    var info = edit.Before.Geometry;
                    int count = checked((int)info.StrokeCount);
                    edit.BatchBytes = bytes;
                    if (rememberSource) RememberCopySource(edit);
                    edit.SelectionSlot = inkSlot;
                    edit.StrokeIndices = new int[source.Length];
                    edit.Gamma = info.ColorSpace != 0;
                    edit.Flipped = info.Flipped != 0;
                    edit.StrokeBatch = owner.boundProject == null ? source : Array.ConvertAll(source, owner.NewProjectStroke);
                    float width = info.BiggestStroke;
                    for (int i = 0; i < source.Length; i++)
                    {
                        var copy = source[i];
                        edit.StrokeIndices[i] = count + i;
                        foreach (var point in copy.Points) width = Mathf.Max(width, point.Width);
                    }
                    if (count > 0 && width <= info.BiggestStroke)
                        return owner.QueuePaintStroke(edit, edit.Before, false);

                    var all = new Stroke[count + source.Length];
                    for (int i = 0; i < count; i++)
                        ImmLiveEditNative.Check(ImmLiveDrawingEdits.ReadStroke(owner.Doc, inkLayer, drawing,
                            inkRevision, i, out all[i], out _));
                    Array.Copy(edit.StrokeBatch, 0, all, count, source.Length);
                    return ImmLiveDrawingEdits.SetDrawingGeometry(owner.Doc, inkLayer, drawing, all, width,
                        edit.Gamma, edit.Flipped);
                });
            }

            private void AnimateDuplicate(Matrix4x4 local, float scale, DrawingHits hits)
            {
                int source = hits.Layer;
                if (!owner.canSavePaint || !owner.treeNodes.TryGetValue(source, out var node) ||
                    !owner.timelineData.TryGetValue(source, out var data) ||
                    !owner.SampleExposure(node, data, SequenceTick(owner.timelinePlayTime), out int slot, out _, out _, out var phase) ||
                    !selectedDrawings.ContainsKey(data.Drawings[slot]))
                {
                    Notice("Select strokes on a visible paint drawing.");
                    return;
                }
                owner.Submit("Animate duplicate", () =>
                {
                    owner.RecordTimelineBefore(source, -1);
                    var edit = owner.historyRecording;
                    edit.SelectionAnchor = selectionLayer;
                    if (edit.Before.Revision != selectionRevision)
                        throw new InvalidOperationException("The selected drawing changed.");
                    RememberCopySource(edit);
                    var frames = edit.Before.Frames;
                    // Open holds do not add stored frames between animated copies.
                    int destination = slot + 1;
                    if (frames.Length >= 1_000_000)
                        throw new InvalidOperationException("The copy would exceed the one-million-frame sequence limit.");
                    edit.FocusOnPublishOnly = true;
                    edit.FrameOrigin = owner.FrameEditOrigin();
                    if (phase == ExposurePhase.Tail)
                    {
                        // A static layer advances once. Further copies extend the
                        // sequence under the stationary playhead until it catches up.
                        if (frames.Length == 1 && data.FrameRate > 0)
                            edit.ResultKeyTime = owner.timelinePlayTime + 1.0 / data.FrameRate;
                        else edit.KeepPlaybackOnPublish = true;
                    }
                    var placement = ToSelection(source);
                    var motion = placement.inverse * local * placement;
                    var strokes = new Stroke[hits.Count];
                    var indices = new int[hits.Count];
                    float width = 0;
                    for (int i = 0; i < strokes.Length; i++)
                    {
                        indices[i] = i;
                        strokes[i] = TransformStroke(hits.Values[i], motion, scale);
                        foreach (var point in strokes[i].Points) width = Mathf.Max(width, point.Width);
                        edit.BatchBytes += strokes[i].Points.LongLength * 80;
                    }
                    ImmLiveEditNative.Check(ImmLiveDrawingEdits.GetDrawingInfo(owner.Doc, source,
                        frames[slot], selectionRevision, out var info));
                    ulong drawing = owner.CreatePaintDrawing(source, strokes, width, info.ColorSpace != 0, info.Flipped != 0);
                    var result = MakeFrameGap(frames, destination, 1);
                    result[destination] = drawing;
                    edit.OriginalSlot = slot;
                    edit.ResultSlot = destination;
                    edit.SelectionSlot = destination;
                    edit.AcrossLayers = acrossLayers;
                    edit.CopyTransform = local;
                    edit.SelectionPivot = PlacePivot(local, selectionPivot);
                    edit.Passes = new[] { new DrawingPass
                        { Layer = source, Drawing = drawing, Strokes = strokes, Indices = indices } };
                    return ImmLiveDrawingEdits.SetFrameSequence(owner.Doc, source, result);
                });
            }

            private void MoveSelection(Matrix4x4 local, bool copyStroke)
            {
                if (!SelectionCurrent() || visibleSelectionCount == 0) return;
                float scale = local.MultiplyVector(Vector3.right).magnitude;
                if (!(scale > 0) || !float.IsFinite(scale)) return;
                // A single drawing can advance on its own timeline. A broader
                // selection duplicates in place on each of its source drawings.
                if (copyStroke && !layersOnly && animateDuplicates && selectedDrawings.Count == 1)
                {
                    AnimateDuplicate(local, scale, selectedDrawings.Values.Single());
                    return;
                }
                owner.Submit($"{(copyStroke ? "Copy" : "Move")} {selectedCount} strokes", () =>
                {
                    var edit = RecordSelectedDrawings(copyStroke ? AnimatedPaintProperty : MoveStrokeProperty);
                    ReadSelectionPlacements();
                    if (copyStroke)
                    {
                        RememberCopySource(edit);
                        foreach (var pass in edit.Passes)
                        {
                            pass.Indices = null; // QueuePass allocates the append indices per drawing.
                            var placement = selectionPlacements[pass.Layer];
                            var motion = placement.inverse * local * placement;
                            pass.Strokes = Array.ConvertAll(pass.Strokes, stroke =>
                                owner.NewProjectStroke(TransformStroke(stroke, motion, scale)));
                            foreach (var stroke in pass.Strokes)
                            {
                                edit.BatchBytes += stroke.Points.LongLength * 80;
                                foreach (var point in stroke.Points) pass.Width = Mathf.Max(pass.Width, point.Width);
                            }
                        }
                        edit.SelectionSlot = selectionSlot;
                        edit.CopyTransform = local;
                        edit.SelectionPivot = PlacePivot(local, selectionPivot);
                        return owner.QueuePass(edit, edit.Before, false);
                    }
                    edit.SelectionSlot = selectionSlot;
                    edit.PreviousSelectionPivot = selectionPivot;
                    edit.SelectionPivot = PlacePivot(local, selectionPivot);
                    var moved = new Stroke[edit.Before.MovedStrokes.Length];
                    int offset = 0;
                    foreach (var pass in edit.Passes)
                    {
                        var placement = selectionPlacements[pass.Layer];
                        var motion = placement.inverse * local * placement;
                        foreach (int index in pass.Indices)
                        {
                            moved[offset] = TransformStroke(edit.Before.MovedStrokes[offset], motion, scale);
                            ++offset;
                        }
                    }
                    return owner.ReplaceMovedStrokes(edit, edit.Before, moved);
                });
            }
        }
    }
}
