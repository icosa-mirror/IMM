using System;
using System.Collections.Generic;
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
            private readonly Dictionary<ulong, SortedList<int, Stroke>> selectedDrawings = new();
            private SortedList<int, Stroke> selection = new();
            private bool sweeping;
            private int selectedCount;
            private int selectionLayer, selectionSlot;
            private ulong selectionRevision;
            private Button clearSelection, deleteSelection;
            private VisualElement palette, selectionActions;
            private ulong selectionDrawing;

            private void ShowSelectionActions(bool show)
            {
                if (show && pickerOpen) SetPickerVisible(false);
                selectionActions.style.display = show ? DisplayStyle.Flex : DisplayStyle.None;
                palette.style.display = show ? DisplayStyle.None : DisplayStyle.Flex;
            }

            private void SelectAllStrokes()
            {
                if (!ResolvePaintTarget()) return;
                ClearSelection();
                try
                {
                    ImmLiveEditNative.Check(ImmLiveDrawingEdits.GetFrameDrawing(owner.Doc, inkLayer, inkSlot, out selectionDrawing));
                    ImmLiveEditNative.Check(ImmLiveDrawingEdits.GetDrawingInfo(owner.Doc, inkLayer, selectionDrawing,
                        inkRevision, out var info));
                    if (info.StrokeCount == 0) { Notice("This drawing is empty"); return; }
                    selectionLayer = inkLayer;
                    selectionSlot = inkSlot;
                    selectionRevision = inkRevision;
                    for (int i = 0; i < info.StrokeCount; i++)
                    {
                        ImmLiveEditNative.Check(ImmLiveDrawingEdits.ReadStroke(owner.Doc, inkLayer, selectionDrawing,
                            inkRevision, i, out var stroke, out _));
                        selection.Add(i, stroke);
                    }
                    selectionGhost ??= new StrokeGhost();
                    UpdateSelectionMesh();
                }
                catch (Exception error)
                {
                    ClearSelection();
                    Notice(error.Message);
                }
            }

            private void DeleteSelectedStrokes()
            {
                if (!Ready || !SelectionCurrent() || selectedCount == 0) return;
                if (Playing) owner.document.Pause();
                owner.Submit($"Delete {selectedCount} strokes", () =>
                {
                    var edit = RecordSelectedDrawings(AnimatedPaintProperty);
                    edit.Erased = true;
                    foreach (var pass in edit.Passes)
                        foreach (var stroke in pass.Strokes) edit.BatchBytes += stroke.Points.LongLength * 80;
                    return owner.QueuePass(edit, edit.Before, true);
                });
            }

            private TimelineEdit RecordSelectedDrawings(int property)
            {
                var passes = new DrawingPass[selectedDrawings.Count];
                int i = 0;
                foreach (var pair in selectedDrawings)
                {
                    var hits = pair.Value;
                    var pass = new DrawingPass { Drawing = pair.Key, Indices = new int[hits.Count] };
                    hits.Keys.CopyTo(pass.Indices, 0);
                    if (property != MoveStrokeProperty)
                    {
                        pass.Strokes = new Stroke[hits.Count];
                        hits.Values.CopyTo(pass.Strokes, 0);
                    }
                    passes[i++] = pass;
                }
                owner.RecordTimelineBefore(selectionLayer, property, passes: passes);
                var edit = owner.historyRecording;
                if (edit.Before.Revision != selectionRevision)
                    throw new InvalidOperationException("The selected drawings changed.");
                return edit;
            }

            private bool subtractSweep;
            private (Stroke stroke, Bounds bounds)[] sweepStrokes;
            private Vector3 previousTip;

            private void SweepInput(Pose aim, bool start)
            {
                if (start)
                {
                    CancelPaint();
                    if (!ResolvePaintTarget(running: true)) return;
                    if (!SelectionCurrent() || pointer.AlternatePressure < 0.15f) ClearSelection();
                    selectionLayer = inkLayer;
                    selectionRevision = inkRevision;
                    subtractSweep = pointer.AlternatePressure >= 0.85f;
                    sweeping = true;
                }
                if (!sweeping) return;
                if (!SelectionCurrent()) { CancelPaint(); return; }
                // Seeking is asynchronous. Resume at the tip on the new drawing,
                // without connecting the two frames with a phantom sweep.
                if (!Ready || !SyncSelectionDrawing())
                {
                    sweepStrokes = null;
                    return;
                }
                if (!TryWorldToInk(selectionLayer, out worldToInk)) return;
                inkWidth = owner.brushWidth * worldToInk.MultiplyVector(Vector3.right).magnitude;
                if (sweepStrokes == null)
                {
                    previousTip = worldToInk.MultiplyPoint3x4(TipPosition(aim));
                    ImmLiveEditNative.Check(ImmLiveDrawingEdits.GetDrawingInfo(owner.Doc, inkLayer, selectionDrawing,
                        inkRevision, out var info));
                    sweepStrokes = new (Stroke, Bounds)[info.StrokeCount];
                    for (int i = 0; i < sweepStrokes.Length; ++i)
                    {
                        ImmLiveEditNative.Check(ImmLiveDrawingEdits.ReadStroke(owner.Doc, inkLayer, selectionDrawing,
                            inkRevision, i, out var stroke, out _));
                        var bounds = new Bounds(stroke.Points[0].Position, Vector3.zero);
                        float width = 0;
                        foreach (var point in stroke.Points)
                        {
                            bounds.Encapsulate(point.Position);
                            width = Mathf.Max(width, point.Width);
                        }
                        bounds.Expand(2 * 1.415f * width);
                        sweepStrokes[i] = (stroke, bounds);
                    }
                    selectionGhost ??= new StrokeGhost();
                }
                var tip = worldToInk.MultiplyPoint3x4(TipPosition(aim));
                var path = new Bounds(previousTip, Vector3.zero);
                path.Encapsulate(tip);
                path.Expand(2 * inkWidth);
                bool changed = false;
                for (int i = 0; i < sweepStrokes.Length; ++i)
                {
                    var (stroke, bounds) = sweepStrokes[i];
                    if (!bounds.Intersects(path) || selection.ContainsKey(i) != subtractSweep) continue;
                    if (!TouchesPath(stroke, previousTip, tip, inkWidth)) continue;
                    if (subtractSweep) selection.Remove(i);
                    else selection.Add(i, stroke);
                    changed = true;
                }
                previousTip = tip;
                if (changed) UpdateSelectionMesh();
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

            private bool SelectionCurrent() =>
                owner.selected == selectionLayer && owner.revisions.Presented == selectionRevision &&
                !SelectionLocked && !owner.workspaceHidden.Contains(selectionLayer);

            private bool SyncSelectionDrawing()
            {
                int slot = CurrentSlot();
                if (slot < 0) return false;
                ulong drawing = owner.timelineData[selectionLayer].Drawings[slot];
                selectionSlot = slot;
                if (drawing == selectionDrawing) return true;
                selectionDrawing = drawing;
                selection = selectedDrawings.TryGetValue(drawing, out var hits) ? hits : new();
                sweepStrokes = null;
                repeatCopy.SetEnabled(false);
                copySelection.SetEnabled(selectedDrawings.Count == 1 && selection.Count > 0);
                copyToLayer.SetEnabled(selectedDrawings.Count == 1 && selection.Count > 0);
                if (selection.Count > 0) selectionGhost.SetSelection(selection.Values);
                return true;
            }

            private void ClearSelection()
            {
                selectedDrawings.Clear();
                selectedCount = 0;
                selection.Clear();
                clearSelection.text = "Clear";
                clearSelection.SetEnabled(false);
                deleteSelection?.SetEnabled(false);
                copySelection?.SetEnabled(false);
                copyToLayer?.SetEnabled(false);
                repeatCopy?.SetEnabled(false);
            }

            private void UpdateSelectionMesh()
            {
                if (selection.Count == 0) selectedDrawings.Remove(selectionDrawing);
                else selectedDrawings[selectionDrawing] = selection;
                selectedCount = 0;
                foreach (var hits in selectedDrawings.Values) selectedCount += hits.Count;
                if (selectedCount == 0) { ClearSelection(); return; }
                repeatCopy.SetEnabled(false);
                CentreSelectionPivot();
                if (selection.Count > 0) selectionGhost.SetSelection(selection.Values);
                clearSelection.text = $"Clear ({selectedCount})";
                clearSelection.SetEnabled(true);
                deleteSelection.SetEnabled(true);
                copySelection.SetEnabled(selectedDrawings.Count == 1 && selection.Count > 0);
                copyToLayer.SetEnabled(selectedDrawings.Count == 1 && selection.Count > 0);
            }

            internal void SelectPresentedStrokes(TimelineEdit edit, bool undo = false, ulong? revision = null)
            {
                if (edit.Passes != null)
                {
                    if (owner.selected != edit.Layer || SelectionLocked) return;
                    ClearSelection();
                    selectionLayer = edit.Layer;
                    selectionRevision = revision ?? edit.After.Revision;
                    var moved = (undo ? edit.Before : edit.After).MovedStrokes;
                    int offset = 0;
                    foreach (var pass in edit.Passes)
                    {
                        var hits = new SortedList<int, Stroke>(pass.Indices.Length);
                        for (int i = 0; i < pass.Indices.Length; i++)
                            hits.Add(pass.Indices[i], pass.Strokes == null ? moved[offset++] : pass.Strokes[i]);
                        selectedDrawings.Add(pass.Drawing, hits);
                    }
                    selectionGhost ??= new StrokeGhost();
                    selectionSlot = CurrentSlot();
                    selectionDrawing = selectionSlot < 0 ? edit.Passes[0].Drawing :
                        owner.timelineData[selectionLayer].Drawings[selectionSlot];
                    selection = selectedDrawings.TryGetValue(selectionDrawing, out var visible) ? visible : new();
                    UpdateSelectionMesh();
                    if ((undo ? edit.PreviousSelectionPivot : edit.SelectionPivot) is Pose restored)
                        selectionPivot = restored;
                    return;
                }
                if (owner.selected != edit.Layer ||
                    CurrentSlot() != edit.SelectionSlot || Playing || SelectionLocked) return;
                var strokes = undo ? edit.Before.MovedStrokes : edit.StrokeBatch ?? edit.After.MovedStrokes;
                if (strokes.Length != edit.StrokeIndices.Length) return;
                ClearSelection();
                selectionLayer = edit.Layer;
                selectionSlot = edit.SelectionSlot.Value;
                selectionRevision = revision ?? edit.After.Revision;
                selectionDrawing = edit.Drawing;
                for (int i = 0; i < strokes.Length; ++i)
                    selection.Add(edit.StrokeIndices[i], strokes[i]);
                selectionGhost ??= new StrokeGhost();
                UpdateSelectionMesh();
                if ((undo ? edit.PreviousSelectionPivot : edit.SelectionPivot) is Pose pivot)
                    selectionPivot = pivot;
                if (edit.CopyTransform.HasValue)
                {
                    copyTransform = edit.CopyTransform.Value;
                    repeatCopy.SetEnabled(true);
                }
            }

            private void DrawSelection()
            {
                if (selectedCount == 0 || grabbedStroke.Found || selectionGrip != null) return;
                if (!SelectionCurrent())
                {
                    ClearSelection();
                    return;
                }
                if (!Ready || !SyncSelectionDrawing() || selection.Count == 0) return;
                if (page == null && TryWorldToInk(selectionLayer, out var inverse))
                    selectionGhost.Render(inverse.inverse, owner.view);
            }

            private Button copySelection, pasteSelection, repeatCopy, copyToLayer;
            private Matrix4x4 copyTransform;

            private void RepeatCopy()
            {
                if (!Ready || !SelectionCurrent() || selection.Count == 0 || !ResolvePaintTarget()) return;
                AppendSelection("Copy", selectionDrawing, selection.Values, copyTransform,
                    copyTransform.MultiplyVector(Vector3.right).magnitude, repeat: true);
            }
            private Stroke[] clipboard;
            private Matrix4x4 clipboardToDocument;
            private int clipboardLayer;

            private void CopySelection()
            {
                if (!Ready || !SelectionCurrent() || selection.Count == 0 ||
                    !TryWorldToInk(selectionLayer, out var inverse)) return;
                clipboard = new Stroke[selection.Count];
                selection.Values.CopyTo(clipboard, 0);
                clipboardLayer = selectionLayer;
                clipboardToDocument = owner.navigation.View.inverse * inverse.inverse;
                pasteSelection.SetEnabled(true);
                Notice($"Copied {clipboard.Length} strokes. Select a frame or layer and press Paste.");
            }

            private void CopySelectionToLayer()
            {
                if (!Ready || !SelectionCurrent() || selection.Count == 0 ||
                    !owner.treeNodes.TryGetValue(selectionLayer, out var node) || node.Parent == null ||
                    Locked(node.Parent) || !TryWorldToInk(selectionLayer, out var inverse)) return;
                var strokes = new Stroke[selection.Count];
                selection.Values.CopyTo(strokes, 0);
                var toDocument = owner.navigation.View.inverse * inverse.inverse;
                owner.AddWorkspaceLayer(node.Parent.Info.Id, 1, NextLayerName(node.Parent, "Selection"), id =>
                {
                    if (owner.selected != id || !ResolvePaintTarget())
                    {
                        Notice("New layer is empty. Copy the selection again when ready.");
                        return;
                    }
                    try
                    {
                        var local = worldToInk * owner.navigation.View * toDocument;
                        PasteStrokes(strokes, local);
                        if (!owner.awaitingCommit && owner.pending == 0) Notice(owner.status);
                    }
                    catch (Exception error) { Notice($"New layer is empty. {error.Message}"); }
                });
            }

            private void PasteSelection()
            {
                if (clipboard == null || !ResolvePaintTarget()) return;
                // Within one animated layer, preserve its local coordinates. Across
                // layers, preserve canvas placement even after grip navigation.
                var local = clipboardLayer == inkLayer ? Matrix4x4.identity :
                    worldToInk * owner.navigation.View * clipboardToDocument;
                PasteStrokes(clipboard, local);
            }

            private void PasteStrokes(Stroke[] strokes, Matrix4x4 local)
            {
                ImmLiveEditNative.Check(ImmLiveDrawingEdits.GetFrameDrawing(owner.Doc, inkLayer, inkSlot, out var drawing));
                AppendSelection("Paste", drawing, strokes, local, local.MultiplyVector(Vector3.right).magnitude);
            }

            private void AppendSelection(string action, ulong drawing, IList<Stroke> source,
                Matrix4x4 local, float scale = 1, bool repeat = false)
            {
                owner.Submit($"{action} {source.Count} strokes", () =>
                {
                    owner.RecordTimelineBefore(inkLayer, PaintStrokeProperty, drawing);
                    var edit = owner.historyRecording;
                    if (edit.Before.Revision != inkRevision || !(scale > 0) || !float.IsFinite(scale))
                        throw new InvalidOperationException("Check the drawing and destination layer scale.");
                    var info = edit.Before.Geometry;
                    int count = checked((int)info.StrokeCount);
                    edit.SelectionSlot = inkSlot;
                    if (repeat)
                    {
                        edit.CopyTransform = local;
                        edit.SelectionPivot = PlacePivot(local, selectionPivot);
                    }
                    edit.StrokeIndices = new int[source.Count];
                    edit.Gamma = info.ColorSpace != 0;
                    edit.Flipped = info.Flipped != 0;
                    edit.StrokeBatch = new Stroke[source.Count];
                    float width = info.BiggestStroke;
                    for (int i = 0; i < source.Count; i++)
                    {
                        var copy = TransformStroke(source[i], local, scale);
                        edit.StrokeBatch[i] = copy;
                        edit.BatchBytes += copy.Points.LongLength * 80;
                        edit.StrokeIndices[i] = count + i;
                        foreach (var point in copy.Points) width = Mathf.Max(width, point.Width);
                    }
                    if (count > 0 && width <= info.BiggestStroke)
                        return owner.QueuePaintStroke(edit, edit.Before, false);

                    var all = new Stroke[count + source.Count];
                    for (int i = 0; i < count; i++)
                        ImmLiveEditNative.Check(ImmLiveDrawingEdits.ReadStroke(owner.Doc, inkLayer, drawing,
                            inkRevision, i, out all[i], out _));
                    Array.Copy(edit.StrokeBatch, 0, all, count, source.Count);
                    return ImmLiveDrawingEdits.SetDrawingGeometry(owner.Doc, inkLayer, drawing, all, width,
                        edit.Gamma, edit.Flipped);
                });
            }

            private void MoveSelection(Matrix4x4 local)
            {
                if (!SelectionCurrent() || selection.Count == 0) return;
                float scale = local.MultiplyVector(Vector3.right).magnitude;
                if (copyStroke && selectedDrawings.Count == 1)
                {
                    AppendSelection("Copy", selectionDrawing, selection.Values, local, scale, repeat: true);
                    return;
                }
                owner.Submit($"{(copyStroke ? "Copy" : "Move")} {selectedCount} strokes", () =>
                {
                    var edit = RecordSelectedDrawings(copyStroke ? AnimatedPaintProperty : MoveStrokeProperty);
                    if (copyStroke)
                    {
                        foreach (var pass in edit.Passes)
                        {
                            pass.Indices = null; // QueuePass allocates the append indices per drawing.
                            pass.Strokes = Array.ConvertAll(pass.Strokes, stroke => TransformStroke(stroke, local, scale));
                            foreach (var stroke in pass.Strokes)
                            {
                                edit.BatchBytes += stroke.Points.LongLength * 80;
                                foreach (var point in stroke.Points) pass.Width = Mathf.Max(pass.Width, point.Width);
                            }
                        }
                        edit.SelectionSlot = selectionSlot;
                        edit.SelectionPivot = PlacePivot(local, selectionPivot);
                        return owner.QueuePass(edit, edit.Before, false);
                    }
                    edit.SelectionSlot = selectionSlot;
                    edit.PreviousSelectionPivot = selectionPivot;
                    edit.SelectionPivot = PlacePivot(local, selectionPivot);
                    var moved = Array.ConvertAll(edit.Before.MovedStrokes, stroke => TransformStroke(stroke, local, scale));
                    return owner.ReplaceMovedStrokes(edit, edit.Before, moved);
                });
            }
        }
    }
}
