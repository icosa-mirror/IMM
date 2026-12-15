using System;
using System.Collections.Generic;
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
            private Button clearSelection;
            private bool multiMove, wasSelected;

            private void BeginSelection()
            {
                if (!SelectionCurrent()) ClearSelection();
                selectionLayer = inkLayer;
                selectionSlot = inkSlot;
                selectionRevision = inkRevision;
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
            }

            private void UpdateSelectionMesh()
            {
                if (selection.Count == 0) { ClearSelection(); return; }
                movedGhost.SetSelection(selection.Values);
                clearSelection.text = $"Clear ({selection.Count})";
                clearSelection.SetEnabled(true);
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
