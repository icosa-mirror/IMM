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
        private readonly Dictionary<PaintTool, float> toolWidths = new();
        private PaintTool WidthTool => paintTool == PaintTool.Line ? PaintTool.Brush : paintTool;
        private float brushWidth
        {
            get => toolWidths.TryGetValue(WidthTool, out float width) ? width : 0.01f;
            set => toolWidths[WidthTool] = value;
        }
        private Color brushColor = new Color32(255, 173, 65, 255);
        private float paintOpacity = 1, lineOpacity = 1;
        private float brushOpacity
        {
            get => paintTool == PaintTool.Line ? lineOpacity : paintOpacity;
            set
            {
                if (paintTool == PaintTool.Line) lineOpacity = value;
                else paintOpacity = value;
            }
        }
        private BrushSectionType brushShape = BrushSectionType.Circle;
        private bool roundedEnds;
        private enum PaintTool { Brush, Line, Recolour, Erase, Selection, Grab, Thickness, Nudge, Optimize }
        private PaintTool paintTool;
        private static bool UsesPointSweep(PaintTool tool) =>
            tool is PaintTool.Recolour or PaintTool.Erase or PaintTool.Grab or PaintTool.Thickness or PaintTool.Nudge or PaintTool.Optimize;
        private bool TargetsStroke => paintTool == PaintTool.Selection || UsesPointSweep(paintTool);
        private bool viewFade;
        [Flags]
        private enum Taper { Fixed = 0, Pressure = 1, Auto = 2, Both = Pressure | Auto }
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
                artistPanel?.RetainSelectionOnAppend(historyRecording);
                stroke = NewProjectStroke(stroke);
                historyRecording.Stroke = stroke;
                // Keep headroom for full pressure at the current size. A stroke
                // that was narrowed mid-drag can also contain wider earlier rings.
                foreach (var point in stroke.Points) width = Mathf.Max(width, point.Width);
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
            // Auto taper is recalculated as the tail moves. Preserve the
            // unmodified size and pressure at each point, including interpolated points.
            private const float AutoTaperSeconds = 0.2f;
            private double paintStartTime;
            private float taperReach;
            private readonly List<Vector2> untapered = new();
            private readonly List<PaintPoint> cappedInk = new();
            private float startRadius, previousEndRadius;
            private const int CapSteps = 4;
            private int EndPoints => owner.roundedEnds ? CapSteps : owner.brushShape == BrushSectionType.Segment ? 0 : 1;
            private int SampleLimit => ImmStrokePreview.MaxPoints - 2 * EndPoints;
            private ImmStrokePreview preview;
            private const float PaintSpacing = 0.001f;
            private const int MinimumPaintSamples = 4;
            private int paintSamples;
            private Vector3 lastTip;
            private bool straight;
            private PaintPoint lineStart;
            private Vector3 tapAxis;
            private bool tapCandidate;
            private bool lineGrip, pendingLineRelease;
            private bool DrawingLine => straight && ink.Count > 0;
            private Vector3 lastLineTip;
            private ImmStrokePreview stamp;
            private readonly List<PaintPoint> stampPoints = new(2 * CapSteps + 1);
            private (BrushSectionType shape, bool rounded, Color color, float opacity)? stampStyle;
            private Pose tapPose;
            private Matrix4x4 worldToInk;
            private Matrix4x4 startWorldToInk, startInkView, lastInkView;
            private int inkLayer, inkSlot;
            private ulong inkRevision;
            private float inkWidth;
            private float inkOpacity;
            private long inkOpacityTick;


            private VisualElement brushBar;
            private GameObject tipObject;
            private Mesh outlineMesh;
            private Material outlineMaterial;
            private GameObject toolVolume;
            private Material volumeMaterial;
            private Transform coreTip;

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
                outlineMaterial = new Material(Resources.Load<Material>("ImmToolUnlit")) { color = new Color(0.28f, 1, 0.87f) };
                coreTip = new GameObject("Tool inner radius").transform;
                coreTip.SetParent(tipObject.transform, false);
                coreTip.gameObject.AddComponent<MeshFilter>().sharedMesh = outlineMesh;
                coreTip.gameObject.AddComponent<MeshRenderer>().sharedMaterial = outlineMaterial;
                toolVolume = new GameObject("Tool volume");
                toolVolume.transform.SetParent(tipObject.transform, false);
                toolVolume.AddComponent<MeshFilter>().sharedMesh = Resources.GetBuiltinResource<Mesh>("Sphere.fbx");
                volumeMaterial = new Material(Resources.Load<Shader>("ImmStrokePreview"));
                volumeMaterial.SetInt("_ZWrite", 0);
                volumeMaterial.SetInt("_Cull", (int)UnityEngine.Rendering.CullMode.Back);
                volumeMaterial.SetColor("_SelectionTint", new Color(0.28f, 1, 0.87f, 1));
                volumeMaterial.SetFloat("_PreviewOpacity", 0.32f);
                var volumeRenderer = toolVolume.AddComponent<MeshRenderer>();
                volumeRenderer.sharedMaterial = volumeMaterial;
                volumeRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            }

            private static Vector3 TipPosition(Pose aim) => ImmWorkspacePointer.TipPosition(aim);

            private void ShowTip(Pose? aim)
            {
                bool show = aim.HasValue && ink.Count < 2 && poseLayer < 0;
                bool outline = show && owner.TargetsStroke;
                if (tipObject != null) tipObject.SetActive(outline);
                if (!show || outline) stamp?.Hide();
                if (!show) return;

                var pose = new Pose(TipPosition(aim.Value), aim.Value.rotation);
                if (outline)
                {
                    if (tipObject == null)
                    {
                        tipObject = new GameObject("Stroke tool radius");
                        CreateOutline();
                        tipObject.AddComponent<MeshFilter>().sharedMesh = outlineMesh;
                        tipObject.AddComponent<MeshRenderer>().sharedMaterial = outlineMaterial;
                    }
                    tipObject.transform.SetPositionAndRotation(pose.position, pose.rotation);
                    tipObject.transform.localScale = Vector3.one * (2 * owner.brushWidth);
                    toolVolume.SetActive(owner.paintTool is PaintTool.Grab or PaintTool.Thickness or PaintTool.Recolour);
                    coreTip.gameObject.SetActive(InnerRadius > 0);
                    if (InnerRadius > 0) coreTip.localScale = Vector3.one * InnerRadius;
                    return;
                }

                // Build the same rings as a committed tap, in unit coordinates.
                // Moving or resizing the tool only changes its transform.
                var style = (owner.brushShape, owner.roundedEnds, owner.brushColor, owner.brushOpacity);
                if (!stampStyle.HasValue || !stampStyle.Value.Equals(style))
                {
                    stamp ??= new ImmStrokePreview(2 * CapSteps + 1);
                    stamp.Begin(owner.brushShape, Matrix4x4.identity);
                    FillStamp(stampPoints, new PaintPoint { Normal = Vector3.up, Color = owner.brushColor.linear },
                        Vector3.forward, 1, false);
                    stamp.Append(stampPoints, 0);
                    stampStyle = style;
                }
                bool pendingTap = ink.Count == 1 && pass == null && tapCandidate;
                // The idle brush remains visible even on a transparent layer.
                stamp.SetOpacity(pendingTap ? inkOpacity : 1f);
                stamp.PlaceStamp(pendingTap ? preview.CurrentPose(tapPose) : pose, owner.brushWidth);
            }

            private void CancelPaint()
            {
                pendingLineRelease = false;
                ClearPosePreview();
                sweeping = false;
                sweepTargets.Clear();
                ClearPointSweep();
                ink.Clear();
                paintSamples = 0;
                pass = null;
                showPreviousPass = false;
                preview?.Hide();
            }

            // Hover and press share eligibility checks. A hover must not write
            // to the current stroke or emit notices as the tip crosses layers.
            private float LayerPreviewOpacity(int layer)
            {
                var state = owner.document.GetLayerDiagnostics(layer);
                return state?.IsWorldVisible == true ? state.Value.WorldOpacity : 0;
            }

            private string PaintTargetError(out int slot, out float opacity)
            {
                slot = -1;
                opacity = 0;
                if (SelectionLocked) return "Layer locked";
                slot = CurrentSlot();
                if (slot < 0) return "Select a paint layer and frame.";
                if (!Ready) return "Finish the current edit before painting.";
                var state = owner.document.GetLayerDiagnostics(owner.selected);
                if (owner.workspaceHidden.Contains(owner.selected) || state?.IsWorldVisible != true)
                    return "Show the layer before painting.";
                opacity = state.Value.WorldOpacity;
                return null;
            }

            private bool ResolvePaintTarget(bool running = false)
            {
                if (page != null) return false;
                string error = PaintTargetError(out inkSlot, out inkOpacity);
                if (error != null) { Notice(error); return false; }
                inkLayer = owner.selected;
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
                var placement = LayerPlacement(pose);
                if (placement.determinant == 0) { inverse = default; return false; }
                inverse = placement.inverse;
                return true;
            }

            private Matrix4x4 LayerPlacement(N.Pivot pose)
            {
                var layer = PoseMatrix(pose.tx, pose.ty, pose.tz, pose.qx, pose.qy, pose.qz, pose.qw, pose.scale, pose.flip);
                // The Unity binding applies a Z reflection at document placement.
                return owner.navigation.View * Matrix4x4.Scale(new Vector3(1, 1, -1)) * layer;
            }

            private static Matrix4x4 PoseMatrix(float x, float y, float z, float qx, float qy, float qz,
                float qw, float size, int flip)
            {
                Vector3 scale = Vector3.one * size;
                if (flip >= 1 && flip <= 3) scale[flip - 1] *= -1;
                return Matrix4x4.TRS(new Vector3(x, y, z), new Quaternion(qx, qy, qz, qw), scale);
            }

            private bool BeginPaint()
            {
                straight = owner.paintTool == PaintTool.Line || pointer.Alternate;
                if (!ResolvePaintTarget(straight || StartPass())) { pass = null; return false; }
                preview ??= new ImmStrokePreview();
                startWorldToInk = worldToInk;
                startInkView = lastInkView = owner.navigation.View;
                preview.PlaceStroke(Matrix4x4.identity);
                inkOpacityTick = owner.timelineClock.local;
                preview.SetOpacity(inkOpacity);
                preview.Begin(owner.brushShape, worldToInk.inverse, owner.viewFade, owner.SupportsViewFade);
                return true;
            }

            private void FollowWorkspace()
            {
                var view = owner.navigation.View;
                if (view == lastInkView) return;
                lastInkView = view;
                // Keep the existing preview vertices in their original space.
                // Only new points need the updated world-to-drawing transform.
                var motion = view * startInkView.inverse;
                preview.PlaceStroke(motion);
                worldToInk = startWorldToInk * motion.inverse;
            }

            private void UpdateLine(PaintPoint end, bool snap)
            {
                if (ink.Count == 0)
                {
                    if (owner.viewFade) end.Direction = ViewDirection(end.Position);
                    lineStart = end;
                    lastLineTip = end.Position;
                    ink.Add(end);
                    return;
                }

                if (lineGrip)
                {
                    // Carry the origin with the raw tip. A snapped endpoint can
                    // be off the controller axis and must not feed back into the drag.
                    lineStart.Position += end.Position - lastLineTip;
                    if (owner.viewFade) lineStart.Direction = ViewDirection(lineStart.Position);
                }
                lastLineTip = end.Position;

                // A straight line follows the current wrist angle along its whole span.
                lineStart.Normal = end.Normal;
                lineStart.Width = end.Width;
                ink[0] = lineStart;
                if (snap)
                {
                    // The floor grid follows workspace navigation, independent of
                    // the active layer's rotation and its parent transforms.
                    var gridToInk = worldToInk * owner.navigation.View;
                    var delta = gridToInk.inverse.MultiplyVector(end.Position - lineStart.Position);
                    int axis = Mathf.Abs(delta.x) >= Mathf.Abs(delta.y) ? 0 : 1;
                    if (Mathf.Abs(delta.z) > Mathf.Abs(delta[axis])) axis = 2;
                    var snapped = Vector3.zero;
                    snapped[axis] = delta[axis];
                    end.Position = lineStart.Position + gridToInk.MultiplyVector(snapped);
                }
                float length = Vector3.Distance(end.Position, lineStart.Position);
                if (!(length > 0f) || !float.IsFinite(length))
                {
                    if (ink.Count > 1) ink.RemoveRange(1, ink.Count - 1);
                    preview.Hide();
                    return;
                }
                tapCandidate = false;
                if (ink.Count > 1) ink.RemoveRange(1, ink.Count - 1);
                // Sweep the full brush footprint between the two controller positions.
                // Rounded profiles already add this reach in PreviewInk. Keep the raw
                // start intact for the next drag, grip adjustment or width change.
                var start = lineStart;
                if (!owner.roundedEnds)
                {
                    var reach = (end.Position - start.Position) * (inkWidth / length);
                    start.Position -= reach;
                    end.Position += reach;
                    length += 2 * inkWidth;
                    if (owner.viewFade) start.Direction = ViewDirection(start.Position);
                    ink[0] = start;
                }
                // The editing tools operate on points. Keep the middle of a
                // straight stroke editable even when it was drawn in one step.
                // Point density limits tessellation, never the direction of a short Line.
                float minimumSpacing = worldToInk.MultiplyVector(Vector3.right * 0.002f).magnitude;
                float spacing = Mathf.Max(minimumSpacing, inkWidth);
                int segments = Mathf.CeilToInt(Mathf.Clamp(length / spacing, 1, SampleLimit - 1));
                for (int i = 1; i < segments; ++i)
                {
                    float t = i / (float)segments;
                    var point = start;
                    point.Position = Vector3.Lerp(start.Position, end.Position, t);
                    if (owner.viewFade) point.Direction = ViewDirection(point.Position);
                    ink.Add(point);
                }
                if (owner.viewFade) end.Direction = ViewDirection(end.Position);
                ink.Add(end);
                PreviewInk(0);
            }

            private Vector3 ViewDirection(Vector3 position)
            {
                var eye = owner.view.transform;
                var ray = position - worldToInk.MultiplyPoint3x4(eye.position);
                return ray.sqrMagnitude > 1e-10f ? ray.normalized : worldToInk.MultiplyVector(eye.forward).normalized;
            }

            private void PreviewInk(int first)
            {
                if (ink.Count < 2) return;
                if (!straight && pass == null)
                {
                    if (paintSamples < MinimumPaintSamples) return;
                    if (paintSamples == MinimumPaintSamples) first = 0;
                }
                int steps = EndPoints;
                if (steps == 0)
                {
                    preview.Append(ink, first, keepBrushNormal: pass == null);
                    return;
                }

                // Lines and short animated fragments need explicit end geometry.
                // Longer freehand strokes use the sampled path itself.
                if (!straight && ink.Count >= 4)
                {
                    PreviewFreehand(first);
                    return;
                }

                // Short rounded marks grow from a dot. Keep the original hand
                // path intact so a longer gesture can recover its full length.
                float length = ink[ink.Count - 1].Length;
                float diameter = 2 * inkWidth;
                bool compact = owner.roundedEnds && !straight && (owner.widthTaper & Taper.Auto) == 0 && length > 0 && length < diameter;
                if (compact && owner.widthTaper == Taper.Pressure)
                {
                    diameter = 0;
                    foreach (var sample in ink) diameter = Mathf.Max(diameter, 2 * sample.Width);
                    compact = length < diameter;
                }
                float span = compact ? Mathf.Clamp(length / diameter, 0.1f, 1f) : 1;
                var centre = (ink[0].Position + ink[ink.Count - 1].Position) * 0.5f;

                PaintPoint Profile(int index)
                {
                    var point = ink[index];
                    if (compact)
                    {
                        point.Width = Mathf.Min(point.Width, 0.75f * length);
                        point.Position = Vector3.Lerp(centre, point.Position, span);
                        if (owner.viewFade) point.Direction = ViewDirection(point.Position);
                    }
                    return point;
                }

                cappedInk.Clear();
                AddEnd(0, 1, true);
                for (int i = 0; i < ink.Count; i++) cappedInk.Add(Profile(i));
                AddEnd(ink.Count - 1, ink.Count - 2, false);
                preview.Append(cappedInk, 0, keepBrushNormal: pass == null);

                void AddEnd(int index, int neighbour, bool start)
                {
                    var endpoint = Profile(index);
                    if (!owner.roundedEnds)
                    {
                        // Collapse the final ring at the centre of the cut face.
                        endpoint.Width = 0;
                        cappedInk.Add(endpoint);
                        return;
                    }
                    // Vector3.normalized drops directions shorter than 10 micrometres.
                    var axis = ink[index].Position - ink[neighbour].Position;
                    float axisLength = axis.magnitude;
                    if (axisLength > 0f) axis /= axisLength;
                    for (int j = 1; j <= CapSteps; j++)
                    {
                        float angle = (start ? CapSteps + 1 - j : j) * (Mathf.PI * 0.5f / CapSteps);
                        var point = endpoint;
                        point.Position += axis * (endpoint.Width * Mathf.Sin(angle));
                        point.Width = (start ? j == 1 : j == CapSteps) ? 0 : point.Width * Mathf.Cos(angle);
                        cappedInk.Add(point);
                    }
                }
            }

            private static float RoundedProfile(float distance, float radius)
            {
                if (distance >= radius) return 1f;
                float t = Mathf.Max(0, distance / radius);
                return Mathf.Sqrt(t * (2f - t));
            }

            private void PreviewFreehand(int first)
            {
                int last = ink.Count - 1;
                // Animated trails can grow from a short fragment with explicit caps.
                // Animated Auto taper can insert several samples in one update.
                if (first < 3) first = 0;
                if (owner.roundedEnds && first > 0)
                {
                    // Restore the old tail as it becomes part of the body.
                    float from = Mathf.Min(ink[first].Length - previousEndRadius, ink[last].Length - inkWidth);
                    while (first > 0 && ink[first - 1].Length > from) first--;
                }
                previousEndRadius = inkWidth;
                cappedInk.RemoveRange(first, cappedInk.Count - first);
                for (int i = first; i <= last; ++i)
                {
                    var point = ink[i];
                    if (i == 0 || i == last) point.Width = 0;
                    else if (owner.roundedEnds)
                    {
                        // Both profiles contribute where the ends overlap.
                        point.Width *= RoundedProfile(point.Length, startRadius) *
                            RoundedProfile(ink[last].Length - point.Length, inkWidth);
                    }
                    cappedInk.Add(point);
                }
                preview.Append(cappedInk, first, keepBrushNormal: pass == null);
            }

            private int ApplyTimedTaper(bool size, bool opacity)
            {
                // The head is fixed. Revisit the previous tail, including points
                // that have just moved out of it and need their strength restored.
                int last = ink.Count - 1;
                int first = Mathf.Max(0, last - 1);
                float oldEnd = ink[first].Time;
                while (first > 0 && oldEnd - ink[first - 1].Time < AutoTaperSeconds) first--;
                float end = ink[last].Time;
                for (int i = first; i <= last; ++i)
                {
                    var point = ink[i];
                    float strength = Mathf.Clamp01(point.Time / AutoTaperSeconds) *
                                     Mathf.Clamp01((end - point.Time) / AutoTaperSeconds);
                    if (size) point.Width = untapered[i].x * strength;
                    if (opacity) point.Alpha = untapered[i].y * strength;
                    ink[i] = point;
                }
                return first;
            }

            private void AppendSample(PaintPoint sample)
            {
                if (owner.viewFade) sample.Direction = ViewDirection(sample.Position);
                bool size = !straight && (owner.widthTaper & Taper.Auto) != 0;
                bool opacity = !straight && (owner.opacityTaper & Taper.Auto) != 0;
                if (ink.Count == 0)
                {
                    untapered.Clear();
                    startRadius = inkWidth;
                    taperReach = 10 * inkWidth;
                }
                if (pass == null || (!size && !opacity) || ink.Count == 0)
                {
                    // For rounded strokes the preview computes length on the
                    // capped copy, so accumulate the uncapped path separately.
                    if (owner.roundedEnds)
                    {
                        sample.Length = 0;
                        if (ink.Count > 0)
                        {
                            var last = ink[ink.Count - 1];
                            sample.Length = last.Length + Vector3.Distance(last.Position, sample.Position);
                        }
                    }
                    if (size || opacity) untapered.Add(new Vector2(sample.Width, sample.Alpha));
                    ink.Add(sample);
                    PreviewInk(pass == null && (size || opacity)
                        ? ApplyTimedTaper(size, opacity) : ink.Count - 2);
                    return;
                }

                // Animated trails are reconstructed from a moving window of points.
                int first = ink.Count - 1;
                var previous = ink[first];
                previous.Width = untapered[first].x;
                previous.Alpha = untapered[first].y;
                float gap = Vector3.Distance(previous.Position, sample.Position);
                float length = previous.Length + gap;
                // About five brush diameters per end, capped at half the stroke.
                float reach = taperReach;
                // A single long input step still needs a full-strength centre.
                if (first == 0 || gap > reach)
                {
                    float edge = Mathf.Min(0.5f, reach / gap);
                    if (first == 0) Insert(edge);
                    if (first != 0 || edge < 0.5f) Insert(1 - edge);
                }
                sample.Length = length;
                untapered.Add(new Vector2(sample.Width, sample.Alpha));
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
                    if (size) point.Width = untapered[i].x * Mathf.Max(0.01f, ratio);
                    if (opacity) point.Alpha = untapered[i].y * ratio;
                    ink[i] = point;
                }
                PreviewInk(first);

                void Insert(float t)
                {
                    if (ink.Count >= SampleLimit - 1) return;
                    var point = sample;
                    point.Position = Vector3.Lerp(previous.Position, sample.Position, t);
                    if (owner.viewFade) point.Direction = ViewDirection(point.Position);
                    point.Normal = Vector3.Slerp(previous.Normal, sample.Normal, t);
                    point.Length = previous.Length + t * gap;
                    point.Width = Mathf.Lerp(previous.Width, sample.Width, t);
                    point.Alpha = Mathf.Lerp(previous.Alpha, sample.Alpha, t);
                    untapered.Add(new Vector2(point.Width, point.Alpha));
                    ink.Add(point);
                }
            }

            private void BuildTap()
            {
                // A tap spans one brush diameter, centred on the press. Use ordinary
                // stroke points so the result remains selectable and editable.
                var points = EndPoints > 0 ? cappedInk : ink;
                var centre = ink[0];
                centre.Normal = startWorldToInk.MultiplyVector(tapPose.up).normalized;
                FillStamp(points, centre, tapAxis, inkWidth, owner.viewFade);
                preview.Append(points, 0);
            }

            private void FillStamp(List<PaintPoint> points, PaintPoint centre, Vector3 axis, float width, bool directional)
            {
                points.Clear();
                void Add(float offset, float radius)
                {
                    var point = centre;
                    point.Position += axis * (offset * width);
                    point.Width = radius * width;
                    point.Alpha = owner.brushOpacity;
                    if (directional) point.Direction = ViewDirection(point.Position);
                    points.Add(point);
                }
                if (owner.roundedEnds)
                {
                    // Join two hemispheres at a single full-width ring.
                    for (int i = -CapSteps; i <= CapSteps; ++i)
                    {
                        float angle = i * (Mathf.PI * 0.5f / CapSteps);
                        Add(Mathf.Sin(angle), Mathf.Abs(i) == CapSteps ? 0 : Mathf.Cos(angle));
                    }
                }
                else
                {
                    if (EndPoints > 0) Add(-1, 0);
                    Add(-1, 1);
                    Add(0, 1);
                    Add(1, 1);
                    if (EndPoints > 0) Add(1, 0);
                }
            }

            private int pointDensity = 1;

            private Stroke FinishInk()
            {
                var source = EndPoints > 0 ? cappedInk : ink;
                var points = pointDensity == 1 ? source.ToArray() : Subdivide(source, pointDensity);
                // Match the normalized point timing reconstructed by the IMM reader.
                for (int i = 0; i < points.Length; ++i) points[i].Time = 0.5f * i / points.Length;
                // The last tangent was provisional while previewing the stroke.
                bool oriented = ImmStrokePreview.Basis(points, points.Length - 1, out _, out _, out var normal);
                if (pass != null || !oriented) points[points.Length - 1].Normal = normal;
                var visibility = owner.viewFade ? VisibilityType.FadePow2 : VisibilityType.Always;
                return new Stroke(owner.brushShape, visibility, points);
            }

            internal void CancelLineSeek()
            {
                if (!DrawingLine) return;
                CancelPaint();
                Notice("Frame unavailable. Line cancelled.");
            }

            private static float BrushPressure(float pressure, bool squared)
            {
                // Measure travel beyond the stroke threshold. Squaring leaves
                // room for fine marks near the start of a trigger pull.
                float pull = Mathf.InverseLerp(ImmWorkspacePointer.StrokeThreshold, 1f, pressure);
                return squared ? pull * pull : pull;
            }

            // The brush normal tilts 0.6 radians down from the aim ray in Unity space.
            // Keep the wrist orientation independent of the direction of travel.
            private static readonly Vector3 BrushNormalAxis = new(0, -Mathf.Sin(0.6f), Mathf.Cos(0.6f));

            private void PaintInput(Pose aim, float pressure, bool start)
            {
                if (pendingLineRelease) return;
                try
                {
                    if (poseLayer >= 0 || posePending || recordingPose) return;
                    if (UsesPointSweep(owner.paintTool))
                    {
                        PointToolInput(aim, pressure, start, owner.paintTool);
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
                        tapPose = new Pose(TipPosition(aim), aim.rotation);
                        tapAxis = worldToInk.MultiplyVector(aim.forward).normalized;
                        tapCandidate = straight;
                    }
                    else if (ink.Count == 0) return;

                    if (pressure > 0)
                    {
                        Vector3 tip = TipPosition(aim);
                        // A held Line can cross frames, and animated strokes follow the playing layer.
                        if ((straight || pass != null) && owner.timelineClock.local != inkOpacityTick)
                        {
                            inkOpacityTick = owner.timelineClock.local;
                            inkOpacity = LayerPreviewOpacity(inkLayer);
                            preview.SetOpacity(inkOpacity);
                        }
                        if (pass != null)
                        {
                            if (!TryWorldToInk(inkLayer, out worldToInk))
                                throw new InvalidOperationException("Layer scale reached zero.");
                            preview.Begin(owner.brushShape, worldToInk.inverse, owner.viewFade, owner.SupportsViewFade);
                        }
                        else FollowWorkspace();
                        inkWidth = owner.brushWidth * worldToInk.MultiplyVector(Vector3.right).magnitude;
                        float taper = straight ? 1f : BrushPressure(pressure, squared: true);
                        var sample = new PaintPoint
                        {
                            Position = worldToInk.MultiplyPoint3x4(tip),
                            Normal = worldToInk.MultiplyVector(pass == null
                                ? aim.rotation * BrushNormalAxis : aim.up).normalized,
                            Width = inkWidth * ((owner.widthTaper & Taper.Pressure) != 0 ? taper : 1f),
                            Color = owner.brushColor.linear,
                            Alpha = owner.brushOpacity * ((owner.opacityTaper & Taper.Pressure) != 0 ? taper : 1f)
                        };
                        if (pass != null) { SamplePass(sample); return; }
                        if (straight)
                        {
                            UpdateLine(sample, owner.paintTool == PaintTool.Line && pointer.Alternate);
                            return;
                        }
                        SampleFreehand(sample, tip);
                        return;
                    }

                    if (pass != null) { FinishPass(); return; }
                    // The stick can request a new drawing on the same update as trigger-up.
                    if (DrawingLine && SeekingFrame)
                    {
                        pendingLineRelease = true;
                        return;
                    }
                    PublishInk();
                }
                catch (Exception error) { CancelPaint(); Notice(error.Message); }
                finally { if (pressure == 0 && !posePending && !pendingLineRelease) CancelPaint(); }
            }

            private void PublishReleasedLine()
            {
                try { PublishInk(); }
                catch (Exception error) { Notice(error.Message); }
                finally { CancelPaint(); }
            }

            private void SampleFreehand(PaintPoint sample, Vector3 tip)
            {
                // Measure controller travel before workspace scaling or subdivision.
                if (ink.Count >= SampleLimit || (paintSamples > 0 &&
                    (tip - lastTip).sqrMagnitude < PaintSpacing * PaintSpacing)) return;
                lastTip = tip;
                // FinishInk assigns playback timing separately on the committed copy.
                double now = UnityEngine.Time.unscaledTimeAsDouble;
                if (paintSamples == 0) paintStartTime = now;
                sample.Time = (float)(now - paintStartTime);
                paintSamples++;
                AppendSample(sample);
            }

            private void PublishInk()
            {
                if (!straight && paintSamples < MinimumPaintSamples) return;
                if (ink.Count < 2 && (!tapCandidate || ink.Count == 0)) return;
                if (!Ready || owner.selected != inkLayer || owner.HistoryRevisions().Presented != inkRevision)
                { Notice("The drawing changed. Stroke cancelled."); return; }
                if (ink.Count == 1) BuildTap();
                var stroke = FinishInk();
                if (straight)
                {
                    // The line preview stays in the space where the drag began.
                    // Publish it once in the drawing and layer pose visible at release.
                    inkSlot = CurrentSlot();
                    if (inkSlot < 0 || SelectionLocked || owner.workspaceHidden.Contains(inkLayer) ||
                        owner.document.GetLayerDiagnostics(inkLayer)?.IsWorldVisible != true ||
                        !TryWorldToInk(inkLayer, out var atRelease))
                    { Notice("No editable drawing at line release."); return; }
                    if (atRelease != worldToInk)
                    {
                        var placement = atRelease * worldToInk.inverse;
                        float scale = placement.MultiplyVector(Vector3.right).magnitude;
                        stroke = TransformStroke(stroke, placement, scale);
                        inkWidth *= scale;
                    }
                }
                owner.AddPaintStroke(inkSlot, inkRevision, stroke, inkWidth);
                if (!owner.awaitingCommit && owner.pending == 0) Notice(owner.status);
            }
        }
    }
}
