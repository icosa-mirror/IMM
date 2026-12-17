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
        private float brushWidth = 0.01f;
        private Color brushColor = new Color32(255, 173, 65, 255);
        private float brushOpacity = 1;
        private BrushSectionType brushShape = BrushSectionType.Circle;
        private enum PaintTool { Brush, Line, Recolour, Erase, Selection, Thickness, Grab }
        private PaintTool paintTool;
        private bool TargetsStroke => paintTool == PaintTool.Recolour || paintTool == PaintTool.Erase || paintTool == PaintTool.Selection || paintTool == PaintTool.Grab || paintTool == PaintTool.Thickness;
        private bool viewFade;
        private enum Taper { Fixed, Pressure, Auto }
        private Taper widthTaper = Taper.Pressure, opacityTaper;

        private int QueuePaintStroke(TimelineEdit edit, TimelineState current, bool erase)
        {
            var info = current.Geometry;
            if (!erase && info.StrokeCount == 0)
                return ImmLiveDrawingEdits.SetDrawingGeometry(Doc, edit.Layer, edit.Drawing,
                    edit.StrokeBatch ?? new[] { edit.Stroke }, (edit.Erased ? edit.Before : edit.After).Geometry.BiggestStroke,
                    edit.Gamma, edit.Flipped);
            if (edit.StrokeBatch != null)
            {
                if (erase)
                    return ImmLiveDrawingEdits.EraseStrokes(Doc, edit.Layer, edit.Drawing, current.Revision,
                        edit.StrokeIndices, info.BiggestStroke);
                return ImmLiveDrawingEdits.InsertStrokes(Doc, edit.Layer, edit.Drawing, current.Revision,
                    edit.StrokeIndices, edit.StrokeBatch, info.BiggestStroke, edit.Gamma, edit.Flipped);
            }
            bool queued = erase
                ? ImmLiveDrawingEdits.TryEraseStroke(Doc, edit.Layer, edit.Drawing, current.Revision,
                    edit.StrokeIndex, info.BiggestStroke)
                : ImmLiveDrawingEdits.TryInsertStroke(Doc, edit.Layer, edit.Drawing, current.Revision,
                    edit.StrokeIndex, edit.Stroke, info.BiggestStroke, edit.Gamma, edit.Flipped);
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
                RecordTimelineBefore(selected, PaintStrokeProperty, drawing, count);
                historyRecording.Stroke = stroke;
                if (count > 0 && width <= info.BiggestStroke)
                    return QueuePaintStroke(historyRecording, historyRecording.Before, false);

                // First strokes initialise the drawing in place. Only a wider
                // brush needs to repack any existing geometry.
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
            private ImmStrokePreview preview;
            private Vector3 lastTip;
            private bool straight;
            private PaintPoint lineStart;
            private Material inkMaterial;
            private Matrix4x4 worldToInk;
            private int inkLayer, inkSlot;
            private ulong inkRevision;
            private float inkWidth;


            private VisualElement brushBar;
            private GameObject tipObject;
            private MeshFilter tipFilter;
            private MeshRenderer tipRenderer;
            private Mesh outlineMesh;
            private Material outlineMaterial;
            private Transform coreTip;
            private bool outlineShown;
            private BrushSectionType tipShape;

            private void CreateOutline()
            {
                const int steps = 48;
                var points = new Vector3[3 * steps];
                var lines = new int[points.Length * 2];
                for (int plane = 0; plane < 3; plane++)
                for (int i = 0; i < steps; i++)
                {
                    float angle = 2 * Mathf.PI * i / steps;
                    int index = plane * steps + i;
                    points[index][plane] = Mathf.Cos(angle) * 0.5f;
                    points[index][(plane + 1) % 3] = Mathf.Sin(angle) * 0.5f;
                    lines[2 * index] = index;
                    lines[2 * index + 1] = plane * steps + (i + 1) % steps;
                }
                outlineMesh = new Mesh { name = "Stroke tool radius", vertices = points };
                outlineMesh.SetIndices(lines, MeshTopology.Lines, 0);
                outlineMaterial = new Material(InkMaterial) { color = new Color(0.28f, 1, 0.87f) };
                coreTip = new GameObject("Tool inner radius").transform;
                coreTip.SetParent(tipObject.transform, false);
                coreTip.gameObject.AddComponent<MeshFilter>().sharedMesh = outlineMesh;
                coreTip.gameObject.AddComponent<MeshRenderer>().sharedMaterial = outlineMaterial;
            }

            private static Vector3 TipPosition(Pose aim) => aim.position + aim.forward * 0.05f;

            private void ShowTip(Pose? aim)
            {
                if (!aim.HasValue || ink.Count >= 2 || Posing)
                {
                    if (tipObject != null) tipObject.SetActive(false);
                    return;
                }
                if (tipObject == null)
                {
                    tipObject = new GameObject("Brush tip");
                    tipFilter = tipObject.AddComponent<MeshFilter>();
                    tipRenderer = tipObject.AddComponent<MeshRenderer>();
                }
                tipObject.SetActive(true);
                tipObject.transform.position = TipPosition(aim.Value);
                tipObject.transform.rotation = aim.Value.rotation;
                var shape = owner.TargetsStroke ? BrushSectionType.Circle : owner.brushShape;
                bool outline = owner.TargetsStroke;
                if (outline && outlineMesh == null) CreateOutline();
                bool box = shape == BrushSectionType.Square || shape == BrushSectionType.Segment;
                if (tipFilter.sharedMesh == null || shape != tipShape || outline != outlineShown)
                {
                    tipFilter.sharedMesh = outline ? outlineMesh : Resources.GetBuiltinResource<Mesh>(box ? "Cube.fbx" : "Sphere.fbx");
                    tipRenderer.sharedMaterial = outline ? outlineMaterial : InkMaterial;
                    tipShape = shape;
                    outlineShown = outline;
                }
                if (coreTip != null)
                {
                    bool core = InnerRadius > 0;
                    coreTip.gameObject.SetActive(core);
                    if (core) coreTip.localScale = Vector3.one * InnerRadius;
                }
                float height = shape == BrushSectionType.Segment ? 0.05f : shape == BrushSectionType.Ellipse ? 0.3f : 1;
                tipObject.transform.localScale = new Vector3(1, height, box ? 0.2f : 1) * (2 * owner.brushWidth);
            }

            private Material InkMaterial => inkMaterial ??= new Material(
                Resources.Load<Material>("ImmToolUnlit")) { color = owner.brushColor };

            private void CancelPaint()
            {
                ClearPosePreview();
                grabbedStroke = default;
                sweeping = false;
                sweepTargets.Clear();
                adjustedPoints = null;
                ClearColourSweep();
                ink.Clear();
                pass = null;
                showPreviousPass = false;
                preview?.Hide();
            }

            private bool ResolvePaintTarget(bool running = false)
            {
                if (page != null) return false;
                if (SelectionLocked) { Notice("Layer locked"); return false; }
                inkSlot = CurrentSlot();
                if (inkSlot < 0) { Notice("Select a paint layer and frame."); return false; }
                if (!Ready) { Notice("Finish the current edit before painting."); return false; }
                inkLayer = owner.selected;
                if (owner.workspaceHidden.Contains(inkLayer) ||
                    owner.document.GetLayerDiagnostics(inkLayer)?.IsWorldVisible != true)
                { Notice("Show the layer before painting."); return false; }
                if (Playing && !running) owner.document.Pause();
                inkRevision = owner.HistoryRevisions().Presented;
                if (!TryWorldToInk(inkLayer, out worldToInk)) { Notice("Layer scale is zero."); return false; }
                inkWidth = owner.brushWidth * worldToInk.MultiplyVector(Vector3.right).magnitude;
                return true;
            }

            private bool TryWorldToInk(int layerId, out Matrix4x4 inverse)
            {
                var pose = N.Pivot.Empty;
                N.Check(N.ImmAuthoring_LayerGetWorldTransform(owner.Doc, layerId, ref pose));
                Vector3 scale = Vector3.one * pose.scale;
                if (pose.flip >= 1 && pose.flip <= 3) scale[pose.flip - 1] *= -1;
                var layer = Matrix4x4.TRS(new Vector3(pose.tx, pose.ty, pose.tz),
                    new Quaternion(pose.qx, pose.qy, pose.qz, pose.qw), scale);
                // The Unity binding applies a Z reflection at document placement.
                var placement = owner.navigation.View * Matrix4x4.Scale(new Vector3(1, 1, -1)) * layer;
                if (placement.determinant == 0) { inverse = default; return false; }
                inverse = placement.inverse;
                return true;
            }

            private bool BeginPaint()
            {
                if (!ResolvePaintTarget(StartPass())) { pass = null; return false; }
                straight = owner.paintTool == PaintTool.Line || pointer.Alternate;
                preview ??= new ImmStrokePreview();
                preview.Begin(owner.brushShape, worldToInk.inverse);
                return true;
            }

            private void UpdateLine(PaintPoint end, bool snap)
            {
                if (ink.Count == 0)
                {
                    if (owner.viewFade) end.Direction = ViewDirection(end.Position);
                    lineStart = end;
                    ink.Add(end);
                    return;
                }

                // Each preview pass projects the first normal onto the current
                // tangent, so restore the original orientation on every move.
                ink[0] = lineStart;
                Vector3 delta = end.Position - lineStart.Position;
                if (snap)
                {
                    int axis = Mathf.Abs(delta.x) >= Mathf.Abs(delta.y) ? 0 : 1;
                    if (Mathf.Abs(delta.z) > Mathf.Abs(delta[axis])) axis = 2;
                    end.Position = lineStart.Position;
                    end.Position[axis] += delta[axis];
                }
                float minimum = worldToInk.MultiplyVector(Vector3.right * 0.002f).magnitude;
                if ((end.Position - lineStart.Position).sqrMagnitude < minimum * minimum)
                {
                    if (ink.Count > 1) ink.RemoveRange(1, ink.Count - 1);
                    preview.Hide();
                    return;
                }
                if (ink.Count > 1) ink.RemoveRange(1, ink.Count - 1);
                AppendSample(end);
            }

            private Vector3 ViewDirection(Vector3 position)
            {
                var eye = owner.view.transform;
                var ray = position - worldToInk.MultiplyPoint3x4(eye.position);
                return ray.sqrMagnitude > 1e-10f ? ray.normalized : worldToInk.MultiplyVector(eye.forward).normalized;
            }

            private void AppendSample(PaintPoint sample)
            {
                if (owner.viewFade) sample.Direction = ViewDirection(sample.Position);
                bool size = owner.widthTaper == Taper.Auto;
                bool opacity = owner.opacityTaper == Taper.Auto;
                if ((!size && !opacity) || ink.Count == 0)
                {
                    ink.Add(sample);
                    preview.Append(ink, owner.viewFade);
                    return;
                }

                int first = ink.Count - 1;
                var previous = ink[first];
                float gap = Vector3.Distance(previous.Position, sample.Position);
                float length = previous.Length + gap;
                float reach = 3 * inkWidth;
                // A straight line or a single long input step still needs a full-strength centre.
                if (first == 0 || gap > reach)
                {
                    float edge = Mathf.Min(0.5f, reach / gap);
                    if (first == 0) Insert(edge);
                    if (first != 0 || edge < 0.5f) Insert(1 - edge);
                }
                sample.Length = length;
                ink.Add(sample);

                // Once the head is complete only the moving tail can change.
                if (previous.Length < 2 * reach) first = 0;
                else while (first > 0 && ink[first - 1].Length > previous.Length - reach) first--;
                float ramp = Mathf.Min(reach, length * 0.5f);
                for (int i = first; i < ink.Count; i++)
                {
                    var point = ink[i];
                    float distance = Mathf.Min(point.Length, length - point.Length);
                    float ratio = Mathf.Clamp01(distance / ramp);
                    if (size) point.Width = inkWidth * Mathf.Max(0.01f, ratio);
                    if (opacity) point.Alpha = owner.brushOpacity * ratio;
                    ink[i] = point;
                }
                preview.Append(ink, owner.viewFade, first);

                void Insert(float t)
                {
                    if (ink.Count >= ImmStrokePreview.MaxPoints - 1) return;
                    var point = sample;
                    point.Position = Vector3.Lerp(previous.Position, sample.Position, t);
                    if (owner.viewFade) point.Direction = ViewDirection(point.Position);
                    point.Normal = Vector3.Slerp(previous.Normal, sample.Normal, t);
                    point.Length = previous.Length + t * gap;
                    point.Width = Mathf.Lerp(previous.Width, sample.Width, t);
                    point.Alpha = Mathf.Lerp(previous.Alpha, sample.Alpha, t);
                    ink.Add(point);
                }
            }

            private Stroke FinishInk()
            {
                var points = ink.ToArray();
                // Match the normalized point timing reconstructed by the IMM reader.
                for (int i = 0; i < points.Length; ++i) points[i].Time = 0.5f * i / points.Length;
                ref var end = ref points[points.Length - 1];
                ImmStrokePreview.Basis(points, points.Length - 1, out _, out _, out end.Normal);
                var visibility = owner.viewFade ? VisibilityType.FadePow2 : VisibilityType.Always;
                return new Stroke(owner.brushShape, visibility, points);
            }

            private void PaintInput(Pose aim, float pressure, bool start)
            {
                try
                {
                    if (Posing || poseLayer >= 0) return;
                    if (owner.paintTool == PaintTool.Recolour || owner.paintTool == PaintTool.Erase)
                    {
                        ColourInput(aim, pressure, start, owner.paintTool == PaintTool.Erase);
                        return;
                    }
                    if (owner.paintTool == PaintTool.Thickness || owner.paintTool == PaintTool.Grab)
                    {
                        SculptInput(aim, pressure, start, owner.paintTool);
                        return;
                    }
                    if (owner.paintTool == PaintTool.Selection)
                    {
                        SweepInput(aim, start);
                        return;
                    }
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
                        if (pass != null)
                        {
                            if (!TryWorldToInk(inkLayer, out worldToInk))
                                throw new InvalidOperationException("Layer scale reached zero.");
                            inkWidth = owner.brushWidth * worldToInk.MultiplyVector(Vector3.right).magnitude;
                            preview.Begin(owner.brushShape, worldToInk.inverse);
                        }
                        if (pass == null && !straight && (i >= ImmStrokePreview.MaxPoints ||
                            (i > 0 && (tip - lastTip).sqrMagnitude < 0.002f * 0.002f))) return;
                        var sample = new PaintPoint
                        {
                            Position = worldToInk.MultiplyPoint3x4(tip),
                            Normal = worldToInk.MultiplyVector(aim.up).normalized,
                            Width = inkWidth * (owner.widthTaper == Taper.Pressure ? pressure : 1),
                            Color = owner.brushColor.linear,
                            Alpha = owner.brushOpacity * (owner.opacityTaper == Taper.Pressure ? pressure : 1)
                        };
                        if (pass != null) { SamplePass(sample); return; }
                        if (straight)
                        {
                            UpdateLine(sample, owner.paintTool == PaintTool.Line && pointer.Alternate);
                            return;
                        }
                        AppendSample(sample);
                        lastTip = tip;
                        return;
                    }

                    if (pass != null) { FinishPass(); return; }
                    if (ink.Count < 2) return;
                    if (!Ready || owner.selected != inkLayer || owner.HistoryRevisions().Presented != inkRevision)
                    { Notice("The drawing changed. Stroke cancelled."); return; }
                    owner.AddPaintStroke(inkSlot, inkRevision, FinishInk(), inkWidth);
                    if (!owner.awaitingCommit && owner.pending == 0) Notice(owner.status);
                }
                catch (Exception error) { CancelPaint(); Notice(error.Message); }
                finally { if (pressure == 0 && !posePending) CancelPaint(); }
            }
        }
    }
}
