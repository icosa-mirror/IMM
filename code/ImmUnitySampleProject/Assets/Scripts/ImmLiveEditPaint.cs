using System;
using System.Collections.Generic;
using ImmPlayer.Authoring;
using ImmPlayer.Exporter;
using UnityEngine;
using UnityEngine.UIElements;
using N = ImmPlayer.ImmLiveEditNative;
using Stroke = ImmPlayer.Authoring.ImmLiveDrawingEdits.Stroke;

namespace ImmPlayer
{
    public sealed partial class ImmLiveEditPanel
    {
        private const int PaintStrokeProperty = -4;

        private int QueuePaintStroke(TimelineEdit edit, TimelineState current, bool erase)
        {
            var info = current.Geometry;
            bool queued = erase
                ? ImmLiveDrawingEdits.TryEraseStroke(Doc, edit.Layer, edit.Drawing, current.Revision,
                    edit.StrokeIndex, info.BiggestStroke)
                : ImmLiveDrawingEdits.TryInsertStroke(Doc, edit.Layer, edit.Drawing, current.Revision,
                    edit.StrokeIndex, edit.Stroke, info.BiggestStroke, info.ColorSpace != 0, info.Flipped != 0);
            if (!queued) throw new InvalidOperationException("Couldn't edit this stroke.");
            return 0;
        }

        private void AddPaintStroke(int slot, ulong revision, Stroke stroke, float width)
        {
            Submit("Paint stroke", () =>
            {
                N.Check(ImmLiveDrawingEdits.GetFrameDrawing(Doc, selected, slot, out ulong drawing));
                N.Check(ImmLiveDrawingEdits.GetDrawingInfo(Doc, selected, drawing, revision, out var info));
                int count = checked((int)info.StrokeCount);
                if (count == 0)
                {
                    // The native section editor cannot erase the last stroke. Keep the
                    // empty handle for undo and move all linked exposures together.
                    RecordTimelineBefore(selected, -1);
                    var frames = (ulong[])historyRecording.Before.Frames.Clone();
                    N.Check(ImmLiveDrawingEdits.CreateDrawing(Doc, selected, out ulong painted));
                    N.Check(ImmLiveDrawingEdits.SetDrawingGeometry(Doc, selected, painted, new[] { stroke }, width));
                    for (int i = 0; i < frames.Length; i++)
                        if (frames[i] == drawing) frames[i] = painted;
                    return ImmLiveDrawingEdits.SetFrameSequence(Doc, selected, frames);
                }

                RecordTimelineBefore(selected, PaintStrokeProperty, drawing, count);
                historyRecording.Stroke = stroke;
                if (width <= info.BiggestStroke)
                    return QueuePaintStroke(historyRecording, historyRecording.Before, false);

                // Only a wider brush needs to repack the existing drawing.
                var strokes = new Stroke[count + 1];
                for (int i = 0; i < count; i++)
                    N.Check(ImmLiveDrawingEdits.ReadStroke(Doc, selected, drawing, revision, i, out strokes[i], out _));
                strokes[count] = stroke;
                return ImmLiveDrawingEdits.SetDrawingGeometry(Doc, selected, drawing, strokes, width,
                    info.ColorSpace != 0, info.Flipped != 0);
            });
        }

        private sealed partial class TimelinePanel
        {
            private readonly List<PaintPoint> ink = new();
            private LineRenderer inkLine;
            private Material inkMaterial;
            private Matrix4x4 worldToInk;
            private int inkLayer, inkSlot;
            private ulong inkRevision;
            private float inkWidth;
            private float brushWidth = 0.01f;
            private Color brushColor = new Color32(255, 173, 65, 255);

            private VisualElement brushBar;
            private GameObject tipObject;

            private void BuildBrushBar()
            {
                brushBar = Element(panel, "bar");
                brushBar.style.display = DisplayStyle.None;
                var brush = Control(header, "Brush", () => brushBar.style.display =
                    brushBar.style.display.value == DisplayStyle.None ? DisplayStyle.Flex : DisplayStyle.None);
                void SetBrush(Color color, float width)
                {
                    brushWidth = width;
                    brushColor = color;
                    brush.text = $"Brush  {width * 1000:0} mm";
                    brush.style.backgroundColor = color;
                    brush.style.color = color.grayscale > 0.52f ? Color.black : Color.white;
                    if (inkMaterial != null) inkMaterial.color = color;
                }
                SetBrush(brushColor, brushWidth);
                foreach (Color color in new Color32[] {
                    new(246, 246, 243, 255), new(35, 36, 40, 255), new(240, 65, 86, 255), new(255, 173, 65, 255),
                    new(255, 232, 84, 255), new(66, 210, 141, 255), new(64, 157, 241, 255), new(170, 103, 240, 255) })
                {
                    var swatch = Control(brushBar, "", () => SetBrush(color, brushWidth));
                    swatch.style.backgroundColor = color;
                    swatch.style.width = 46;
                }
                foreach (int mm in new[] { 2, 5, 10, 20, 40 })
                    Control(brushBar, $"{mm} mm", () => SetBrush(brushColor, mm * 0.001f));
            }

            private static Vector3 TipPosition(Pose aim) => aim.position + aim.forward * 0.05f;

            private void ShowTip(Pose? aim)
            {
                if (!aim.HasValue)
                {
                    if (tipObject != null) tipObject.SetActive(false);
                    return;
                }
                if (tipObject == null)
                {
                    tipObject = new GameObject("Brush tip");
                    tipObject.AddComponent<MeshFilter>().sharedMesh = Resources.GetBuiltinResource<Mesh>("Sphere.fbx");
                    tipObject.AddComponent<MeshRenderer>().sharedMaterial = InkMaterial;
                }
                tipObject.SetActive(true);
                tipObject.transform.position = TipPosition(aim.Value);
                tipObject.transform.localScale = Vector3.one * brushWidth;
            }

            private Material InkMaterial => inkMaterial ??= new Material(
                Shader.Find("Universal Render Pipeline/Unlit")) { color = brushColor };

            private void CancelPaint()
            {
                ink.Clear();
                if (inkLine != null) inkLine.enabled = false;
            }

            private bool BeginPaint()
            {
                if (files != null) return false;
                inkSlot = CurrentSlot();
                if (inkSlot < 0) { Notice("Select a paint layer and frame."); return false; }
                if (!Ready) { Notice("Finish the current edit before painting."); return false; }
                inkLayer = owner.selected;
                if (owner.workspaceHidden.Contains(inkLayer) ||
                    owner.document.GetLayerDiagnostics(inkLayer)?.IsWorldVisible != true)
                { Notice("Show the layer before painting."); return false; }
                if (Playing) owner.document.Pause();
                inkRevision = owner.HistoryRevisions().Presented;
                var pose = N.Pivot.Empty;
                N.Check(N.ImmAuthoring_LayerGetWorldTransform(owner.Doc, inkLayer, ref pose));
                Vector3 scale = Vector3.one * pose.scale;
                if (pose.flip >= 1 && pose.flip <= 3) scale[pose.flip - 1] *= -1;
                var layer = Matrix4x4.TRS(new Vector3(pose.tx, pose.ty, pose.tz),
                    new Quaternion(pose.qx, pose.qy, pose.qz, pose.qw), scale);
                // The Unity binding applies a Z reflection at document placement.
                var placement = owner.navigation.View * Matrix4x4.Scale(new Vector3(1, 1, -1)) * layer;
                if (placement.determinant == 0) { Notice("Layer scale is zero."); return false; }
                worldToInk = placement.inverse;
                inkWidth = brushWidth * worldToInk.MultiplyVector(Vector3.right).magnitude;
                if (inkLine == null)
                {
                    inkLine = new GameObject("Stroke preview").AddComponent<LineRenderer>();
                    inkLine.sharedMaterial = InkMaterial;
                    inkLine.useWorldSpace = true;
                    inkLine.numCapVertices = inkLine.numCornerVertices = 5;
                }
                inkMaterial.color = brushColor;
                inkLine.widthMultiplier = brushWidth;
                inkLine.positionCount = 0;
                inkLine.enabled = true;
                return true;
            }

            private void PaintInput(Pose aim, float pressure, bool start)
            {
                try
                {
                    if (start)
                    {
                        CancelPaint();
                        if (!BeginPaint()) return;
                    }
                    else if (ink.Count == 0) return;

                    if (pressure > 0)
                    {
                        Vector3 tip = TipPosition(aim);
                        int i = ink.Count;
                        if (i >= 8192 || (i > 0 && (tip - inkLine.GetPosition(i - 1)).sqrMagnitude < 0.002f * 0.002f)) return;
                        ink.Add(new PaintPoint
                        {
                            Position = worldToInk.MultiplyPoint3x4(tip),
                            Normal = worldToInk.MultiplyVector(aim.up).normalized,
                            Width = inkWidth * pressure, Color = brushColor.linear, Alpha = 1
                        });
                        inkLine.positionCount = i + 1;
                        inkLine.SetPosition(i, tip);
                        return;
                    }

                    if (ink.Count < 2) return;
                    if (!Ready || owner.selected != inkLayer || owner.HistoryRevisions().Presented != inkRevision)
                    { Notice("The drawing changed. Stroke cancelled."); return; }
                    var points = ink.ToArray();
                    float length = 0;
                    for (int i = 0; i < points.Length; i++)
                    {
                        Vector3 delta = i == 0 ? points[1].Position - points[0].Position :
                            points[i].Position - points[i - 1].Position;
                        if (i > 0) length += delta.magnitude;
                        Vector3 tangent = delta.normalized;
                        Vector3 normal = Vector3.ProjectOnPlane(i == 0 ? points[i].Normal : points[i - 1].Normal, tangent);
                        if (normal.sqrMagnitude < 0.0001f)
                            normal = Vector3.Cross(tangent, Mathf.Abs(tangent.y) < 0.9f ? Vector3.up : Vector3.right);
                        points[i].Direction = tangent;
                        points[i].Normal = normal.normalized;
                        points[i].Length = length;
                    }
                    owner.AddPaintStroke(inkSlot, inkRevision,
                        new Stroke(BrushSectionType.Circle, VisibilityType.Always, points), inkWidth);
                    if (!owner.awaitingCommit && owner.pending == 0) Notice(owner.status);
                }
                catch (Exception error) { CancelPaint(); Notice(error.Message); }
                finally { if (pressure == 0) CancelPaint(); }
            }
        }
    }
}
