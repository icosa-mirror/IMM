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
            private readonly SortedList<int, Stroke> selection = new();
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
                if (!Ready || !SelectionCurrent() || selection.Count == 0) return;
                owner.Submit($"Delete {selection.Count} strokes", () =>
                {
                    owner.RecordTimelineBefore(selectionLayer, PaintStrokeProperty, selectionDrawing);
                    var edit = owner.historyRecording;
                    if (edit.Before.Revision != selectionRevision)
                        throw new InvalidOperationException("Drawing changed before deleting the selection.");
                    edit.Erased = true;
                    edit.Gamma = edit.Before.Geometry.ColorSpace != 0;
                    edit.Flipped = edit.Before.Geometry.Flipped != 0;
                    edit.StrokeIndices = new int[selection.Count];
                    edit.StrokeBatch = new Stroke[selection.Count];
                    selection.Keys.CopyTo(edit.StrokeIndices, 0);
                    selection.Values.CopyTo(edit.StrokeBatch, 0);
                    foreach (var stroke in edit.StrokeBatch) edit.BatchBytes += stroke.Points.LongLength * 80;
                    return owner.QueuePaintStroke(edit, edit.Before, true);
                });
            }
            private bool subtractSweep;
            private (Stroke stroke, Bounds bounds)[] sweepStrokes;
            private Vector3 previousTip;

            private void SweepInput(Pose aim, bool start)
            {
                if (start)
                {
                    CancelPaint();
                    if (!ResolvePaintTarget()) return;
                    if (!SelectionCurrent() || pointer.AlternatePressure < 0.15f) ClearSelection();
                    selectionLayer = inkLayer;
                    selectionSlot = inkSlot;
                    selectionRevision = inkRevision;
                    subtractSweep = pointer.AlternatePressure >= 0.85f;
                    previousTip = worldToInk.MultiplyPoint3x4(TipPosition(aim));
                    ImmLiveEditNative.Check(ImmLiveDrawingEdits.GetFrameDrawing(owner.Doc, inkLayer, inkSlot, out selectionDrawing));
                    ImmLiveEditNative.Check(ImmLiveDrawingEdits.GetDrawingInfo(owner.Doc, inkLayer, selectionDrawing,
                        inkRevision, out var info));
                    sweepStrokes = new (Stroke, Bounds)[info.StrokeCount];
                    for (int i = 0; i < sweepStrokes.Length; ++i)
                    {
                        if (selection.ContainsKey(i) != subtractSweep) continue;
                        ImmLiveEditNative.Check(ImmLiveDrawingEdits.ReadStroke(owner.Doc, inkLayer, selectionDrawing,
                            inkRevision, i, out var stroke, out _));
                        var bounds = new Bounds(stroke.Points[0].Position, Vector3.zero);
                        float width = 0;
                        foreach (var point in stroke.Points)
                        {
                            bounds.Encapsulate(point.Position);
                            width = Mathf.Max(width, point.Width);
                        }
                        bounds.Expand(2 * (inkWidth + 1.415f * width));
                        sweepStrokes[i] = (stroke, bounds);
                    }
                    selectionGhost ??= new StrokeGhost();
                }
                if (sweepStrokes == null) return;
                if (!Ready || !SelectionCurrent()) { CancelPaint(); return; }
                var tip = worldToInk.MultiplyPoint3x4(TipPosition(aim));
                var path = new Bounds(previousTip, Vector3.zero);
                path.Encapsulate(tip);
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
                !Playing && !SelectionLocked && CurrentSlot() == selectionSlot;

            private void ClearSelection()
            {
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
                if (selection.Count == 0) { ClearSelection(); return; }
                repeatCopy.SetEnabled(false);
                CentreSelectionPivot();
                selectionGhost.SetSelection(selection.Values);
                clearSelection.text = $"Clear ({selection.Count})";
                clearSelection.SetEnabled(true);
                deleteSelection.SetEnabled(true);
                copySelection.SetEnabled(true);
                copyToLayer.SetEnabled(true);
            }

            internal void SelectPresentedStrokes(TimelineEdit edit, bool undo = false, ulong? revision = null)
            {
                if (owner.selected != edit.Layer ||
                    CurrentSlot() != edit.SelectionSlot || Playing || SelectionLocked) return;
                var strokes = undo ? edit.Before.MovedStrokes : edit.StrokeBatch ?? edit.After.MovedStrokes;
                if (strokes.Length != edit.StrokeIndices.Length) return;
                selectionLayer = edit.Layer;
                selectionSlot = edit.SelectionSlot.Value;
                selectionRevision = revision ?? edit.After.Revision;
                selectionDrawing = edit.Drawing;
                selection.Clear();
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
                if (selection.Count == 0 || grabbedStroke.Found || selectionGrip != null) return;
                if (!SelectionCurrent() || owner.workspaceHidden.Contains(selectionLayer))
                {
                    ClearSelection();
                    return;
                }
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
                var indices = new int[selection.Count];
                selection.Keys.CopyTo(indices, 0);
                if (copyStroke)
                {
                    AppendSelection("Copy", selectionDrawing, selection.Values, local, scale, repeat: true);
                    return;
                }
                owner.Submit($"Move {indices.Length} strokes", () =>
                {
                    owner.RecordTimelineBefore(inkLayer, MoveStrokeProperty, selectionDrawing, indices: indices);
                    var edit = owner.historyRecording;
                    if (edit.Before.Revision != selectionRevision)
                        throw new InvalidOperationException("Drawing changed while moving the selection.");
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
