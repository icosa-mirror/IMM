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
                    movedGhost ??= new StrokeGhost();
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
            private bool multiMove, wasSelected;

            private void BeginSelection()
            {
                if (!SelectionCurrent()) ClearSelection();
                selectionLayer = inkLayer;
                selectionSlot = inkSlot;
                selectionRevision = inkRevision;
                selectionDrawing = grabbedDrawing;
                wasSelected = selection.ContainsKey(grabbedStroke.Index);
                if (!wasSelected)
                {
                    selection.Add(grabbedStroke.Index, grabbedStroke.Stroke);
                    UpdateSelectionMesh();
                }
            }

            private bool SelectionCurrent() => multiMove && owner.paintTool == PaintTool.Move &&
                owner.selected == selectionLayer && owner.revisions.Presented == selectionRevision &&
                !Playing && !SelectionLocked && CurrentSlot() == selectionSlot;

            private void ClearSelection()
            {
                selection.Clear();
                clearSelection.text = "Clear";
                clearSelection.SetEnabled(false);
                deleteSelection?.SetEnabled(false);
            }

            private void UpdateSelectionMesh()
            {
                if (selection.Count == 0) { ClearSelection(); return; }
                movedGhost.SetSelection(selection.Values);
                clearSelection.text = $"Clear ({selection.Count})";
                clearSelection.SetEnabled(true);
                deleteSelection.SetEnabled(true);
            }

            private void DrawSelection()
            {
                if (selection.Count == 0 || grabbedStroke.Found) return;
                if (!SelectionCurrent() || owner.workspaceHidden.Contains(selectionLayer))
                {
                    ClearSelection();
                    return;
                }
                if (page == null && TryWorldToInk(selectionLayer, out var inverse))
                    movedGhost.Render(inverse.inverse, owner.view);
            }

            private void MoveSelection(Matrix4x4 local)
            {
                if (!SelectionCurrent() || selection.Count == 0) return;
                var indices = new int[selection.Count];
                selection.Keys.CopyTo(indices, 0);
                if (copyStroke)
                {
                    owner.Submit($"Copy {indices.Length} strokes", () =>
                    {
                        owner.RecordTimelineBefore(inkLayer, PaintStrokeProperty, grabbedDrawing);
                        var edit = owner.historyRecording;
                        if (edit.Before.Revision != selectionRevision)
                            throw new InvalidOperationException("Drawing changed while copying the selection.");
                        var info = edit.Before.Geometry;
                        edit.StrokeIndices = indices;
                        edit.Gamma = info.ColorSpace != 0;
                        edit.Flipped = info.Flipped != 0;
                        edit.StrokeBatch = new Stroke[indices.Length];
                        for (int i = 0; i < indices.Length; i++)
                        {
                            var copy = TransformStroke(selection.Values[i], local);
                            edit.StrokeBatch[i] = copy;
                            edit.BatchBytes += copy.Points.LongLength * 80;
                            indices[i] = checked((int)info.StrokeCount + i);
                        }
                        return owner.QueuePaintStroke(edit, edit.Before, false);
                    });
                    return;
                }
                owner.Submit($"Move {indices.Length} strokes", () =>
                {
                    owner.RecordTimelineBefore(inkLayer, MoveStrokeProperty, grabbedDrawing, indices: indices);
                    var edit = owner.historyRecording;
                    if (edit.Before.Revision != selectionRevision)
                        throw new InvalidOperationException("Drawing changed while moving the selection.");
                    var moved = Array.ConvertAll(edit.Before.MovedStrokes, stroke => TransformStroke(stroke, local));
                    return owner.ReplaceMovedStrokes(edit, edit.Before, moved);
                });
            }
        }
    }
}
