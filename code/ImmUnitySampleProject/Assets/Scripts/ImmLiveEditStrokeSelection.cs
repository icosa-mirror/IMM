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
                copySelection?.SetEnabled(false);
            }

            private void UpdateSelectionMesh()
            {
                if (selection.Count == 0) { ClearSelection(); return; }
                movedGhost.SetSelection(selection.Values);
                clearSelection.text = $"Clear ({selection.Count})";
                clearSelection.SetEnabled(true);
                deleteSelection.SetEnabled(true);
                copySelection.SetEnabled(true);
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

            private Button copySelection, pasteSelection;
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

            private void PasteSelection()
            {
                if (clipboard == null || !ResolvePaintTarget()) return;
                ImmLiveEditNative.Check(ImmLiveDrawingEdits.GetFrameDrawing(owner.Doc, inkLayer, inkSlot, out var drawing));
                // Within one animated layer, preserve its local coordinates. Across
                // layers, preserve canvas placement even after grip navigation.
                var local = clipboardLayer == inkLayer ? Matrix4x4.identity :
                    worldToInk * owner.navigation.View * clipboardToDocument;
                AppendSelection("Paste", drawing, clipboard, local, local.MultiplyVector(Vector3.right).magnitude);
            }

            private void AppendSelection(string action, ulong drawing, IList<Stroke> source,
                Matrix4x4 local, float scale = 1)
            {
                owner.Submit($"{action} {source.Count} strokes", () =>
                {
                    owner.RecordTimelineBefore(inkLayer, PaintStrokeProperty, drawing);
                    var edit = owner.historyRecording;
                    if (edit.Before.Revision != inkRevision || !(scale > 0) || !float.IsFinite(scale))
                        throw new InvalidOperationException("Check the drawing and destination layer scale.");
                    var info = edit.Before.Geometry;
                    int count = checked((int)info.StrokeCount);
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
                var indices = new int[selection.Count];
                selection.Keys.CopyTo(indices, 0);
                if (copyStroke)
                {
                    AppendSelection("Copy", grabbedDrawing, selection.Values, local);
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
