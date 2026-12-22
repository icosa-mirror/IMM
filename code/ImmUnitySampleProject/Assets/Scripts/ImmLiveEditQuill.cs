using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using ImmPlayer.Authoring;
using UnityEngine;
using N = ImmPlayer.ImmLiveEditNative;
using Q = SharpQuill;

namespace ImmPlayer
{
    public sealed partial class ImmLiveEditPanel
    {
        private CancellationTokenSource quillImport;
        private string importedFile, retiredImport;
        [SerializeField, Tooltip("Use native source points for standard paint projects. Requires the current editor plugin.")]
        private bool directQuillEditing = true;
        private QuillPaintProject openingProject;
        private QuillPaintBinding boundProject;
        private string projectStamp;
        private bool projectFlagsChanged;
        private bool HasUnsavedEdits => projectFlagsChanged || revisions.Presented != savedRevision;

        private void RestoreProjectLayer(int id, Q.Layer layer)
        {
            if (layer.Locked) workspaceLocked.Add(id);
            if (layer.Collapsed) collapsedNodes.Add(id);
            if (layer.BBoxVisible) workspaceBoxes.Add(id);
        }

        private ImmLiveDrawingEdits.Stroke NewProjectStroke(ImmLiveDrawingEdits.Stroke source)
            => boundProject == null ? source : boundProject.NewStroke(source);

        private void WriteProjectStage(string stage)
        {
            N.Check(N.ImmAuthoring_GetBackgroundColor(Doc, out float r, out float g, out float b));
            var supplemental = new QuillLayerEdits();
            boundProject.WriteToStage(stage, revisions.Presented,
                (id, layer) => CaptureProjectLayer(id, layer, supplemental), new Color(r, g, b), supplemental);
        }

        private static Q.Transform ProjectTransform(float x, float y, float z, float qx, float qy, float qz,
            float qw, float scale, int flip) => new Q.Transform(new Q.Quaternion(qx, qy, qz, qw), scale,
                flip switch { 0 => "N", 1 => "X", 2 => "Y", 3 => "Z",
                    _ => throw new InvalidDataException("Invalid transform flip.") }, new Q.Vector3(x, y, z));

        private static long ProjectTicks(double seconds) => checked((long)Math.Round(seconds * 12600));

        private void CaptureProjectLayer(int id, Q.Layer layer, QuillLayerEdits supplemental)
        {
            layer.Name = N.ReadName(Doc, id);
            layer.Locked = workspaceLocked.Contains(id);
            layer.Collapsed = collapsedNodes.Contains(id);
            layer.BBoxVisible = workspaceBoxes.Contains(id);
            var p = N.Properties.Empty;
            N.Check(N.ImmAuthoring_LayerGetProperties(Doc, id, ref p));
            // A viewpoint's Visible flag controls its project gizmo. Exporting
            // determines inclusion in the published story.
            if (!(layer is Q.LayerViewpoint)) layer.Visible = p.visible != 0;
            layer.Opacity = p.opacity;
            layer.Transform = ProjectTransform(p.tx, p.ty, p.tz, p.qx, p.qy, p.qz, p.qw, p.scale, p.flip);
            // The root pivot is immutable in the live API. Retain its exact source value.
            if (id != 0 && (layer is Q.LayerPaint || layer is Q.LayerGroup || layer is Q.LayerViewpoint ||
                layer is Q.LayerCamera || layer is Q.LayerModel))
            {
                var pivot = N.Pivot.Empty;
                N.Check(N.ImmAuthoring_LayerGetPivot(Doc, id, ref pivot));
                layer.Pivot = ProjectTransform(pivot.tx, pivot.ty, pivot.tz, pivot.qx, pivot.qy, pivot.qz, pivot.qw,
                    pivot.scale, pivot.flip);
            }
            N.Check(N.ImmAuthoring_LayerGetTimeline(Doc, id, out int timeline, out double duration,
                out double offset, out uint rate, out _, out uint repeat));
            var animation = layer.Animation;
            animation.Timeline = timeline != 0;
            animation.Duration = ProjectTicks(duration);
            animation.StartOffset = ProjectTicks(offset);
            // The timeline getter returns the drawing loop count on paint.
            // Retain the independent timeline repeat from the project.
            if (layer is Q.LayerPaint paint)
            {
                paint.Framerate = checked((int)rate);
                paint.MaxRepeatCount = checked((int)repeat);
            }
            else animation.MaxRepeatCount = repeat;

            var keys = new Q.Keyframes();
            keys.Visibility.Clear();
            keys.Offset.Clear();
            for (int property = 0; property <= 9; ++property)
            {
                N.Check(N.ImmAuthoring_KeyGetCount(Doc, id, property, out uint count));
                for (uint i = 0; i < count; ++i)
                {
                    var key = new N.Key { size = 80, version = 1 };
                    N.Check(N.ImmAuthoring_KeyGet(Doc, id, property, i, ref key));
                    if (property == (int)ImmAuthoringAnimationProperty.DrawInTime ||
                        property == (int)ImmAuthoringAnimationProperty.Loop)
                    {
                        supplemental.Add(layer, (ImmAuthoringAnimationProperty)property,
                            (ImmAuthoringInterpolation)key.interpolation, ProjectTicks(key.seconds),
                            property == (int)ImmAuthoringAnimationProperty.Loop ? key.boolean : key.doubleValue);
                        continue;
                    }
                    var interpolation = key.interpolation switch
                    {
                        0 => Q.Interpolation.None, 1 => Q.Interpolation.Linear, 2 => Q.Interpolation.Smoothstep,
                        3 => Q.Interpolation.EaseIn, 4 => Q.Interpolation.EaseOut,
                        _ => throw new NotSupportedException("Unsupported project key interpolation.")
                    };
                    int time = checked((int)ProjectTicks(key.seconds));
                    switch (property)
                    {
                        case 0: keys.Visibility.Add(new Q.Keyframe<bool>(time, key.boolean != 0, interpolation)); break;
                        case 1: keys.Opacity.Add(new Q.Keyframe<float>(time, key.value, interpolation)); break;
                        case 6: keys.Action.Add(new Q.Keyframe<string>(time, Q.Keyframes.ActionName(key.ticks), interpolation)); break;
                        case 8: keys.Offset.Add(new Q.Keyframe<int>(time, checked((int)key.ticks), interpolation)); break;
                        case 9:
                            var transform = ProjectTransform(key.tx, key.ty, key.tz, key.qx, key.qy,
                                key.qz, key.qw, key.scale, key.flip);
                            keys.Transform.Add(new Q.Keyframe<Q.Transform>(time, transform, interpolation));
                            break;
                        default: throw new NotSupportedException($"Cannot save animation channel {property} on {layer.Name}.");
                    }
                }
            }
            animation.Keys = keys;
        }

        private static bool IsQuill(string path) =>
            string.Equals(Path.GetFileName(path), "Quill.json", StringComparison.OrdinalIgnoreCase);

        private static string DocumentStem(string source) => IsQuill(source)
            ? Path.GetFileName(Path.GetDirectoryName(source)) : Path.GetFileNameWithoutExtension(source);

        private static string SourceFolder(string source) => IsQuill(source)
            ? Path.GetDirectoryName(Path.GetDirectoryName(source)) : Path.GetDirectoryName(source);

        private static void DeleteConversion(string path)
        {
            if (path == null) return;
            try { File.Delete(path); }
            catch (IOException) { /* The native reader may still be retiring. This is a cache file. */ }
            catch (UnauthorizedAccessException) { }
        }

        private void CancelImport()
        {
            if (quillImport == null) return;
            quillImport.Cancel();
            quillImport = null;
            loading = false;
        }

        // Keep the current session attached until a new file has been exported.
        // The source path remains the project, including for Reload and Save Copy.
        private async void ImportProject(string source, TimelinePanel picker, bool allowPartial)
        {
            if (loading || awaitingCommit || pending != 0) return;
            using var job = new CancellationTokenSource();
            quillImport = job;
            loading = true;
            string output = Path.Combine(Application.temporaryCachePath, $"IMM-import-{Guid.NewGuid():N}.imm");
            QuillPaintProject project = null;
            string sourceStamp = null;
            try
            {
                Log($"Importing {DocumentStem(source)}…");
                // Desktop direct loading streams strokes and does not create an
                // intermediate IMM. Keep the default budget on mobile and for conversion.
                var limits = directQuillEditing && !Application.isMobilePlatform
                    ? new ImmAuthoringLimits(maxInputBytes: 512L * 1024 * 1024)
                    : ImmAuthoringLimits.Default;
                var options = new ImmAuthoringOperationOptions(job.Token, limits: limits);
                bool stale = false, restored = false;
                System.Collections.Generic.IReadOnlyList<QuillToImmIssue> diagnostics = Array.Empty<QuillToImmIssue>();
                var result = await Task.Run(() =>
                {
                    string folder = Path.GetDirectoryName(source);
                    restored = ImmProjectFiles.Restore(folder, output, out stale);
                    if (restored && !directQuillEditing) return null;
                    if (stale && !allowPartial && !directQuillEditing) return null;
                    if (directQuillEditing)
                    {
                        if (!ImmLiveDrawingEdits.SupportsProjectEditing)
                            throw new NotSupportedException("Direct Quill editing requires an updated native IMM plugin.");
                        sourceStamp = ImmProjectFiles.ProjectStamp(folder);
                        job.Token.ThrowIfCancellationRequested();
                        project = QuillPaintProject.OpenForEditing(folder, options, allowPartial, out diagnostics);
                        if (project != null) stale |= project.StaleCameraEdits || project.StaleLayerEdits;
                        return null;
                    }
                    return QuillToImmConverter.ConvertProject(folder, output, allowPartial, options);
                }, job.Token);
                if (job.IsCancellationRequested || this == null) return;
                if (stale && !allowPartial && (!directQuillEditing || project != null))
                {
                    const string reason = "Project changed. Open Quill files without editor extras?";
                    picker?.ImportError(reason, true);
                    Log(reason);
                    return;
                }
                int omitted = stale ? 1 : 0;
                string first = null;
                bool failed = false;
                foreach (var issue in result?.Issues ?? diagnostics)
                {
                    bool omission = issue.Code == "OmittedLayer" || issue.Code == "OmittedStartupMetadata" ||
                        issue.Code == "OmittedDefaultViewpoint";
                    if (omission) ++omitted;
                    if (issue.Severity != QuillToImmIssueSeverity.Error) continue;
                    string detail = issue.SourcePath == "/" ? issue.Message : $"{issue.SourcePath} — {issue.Message}";
                    if (!omission && !failed) { failed = true; first = detail; }
                    first ??= detail;
                }
                if (directQuillEditing ? project == null : result != null && !result.Succeeded)
                {
                    bool retry = !failed && omitted > 0 && !allowPartial;
                    string reason = retry ? $"{omitted} unsupported item(s). {first}" :
                        first ?? "Project conversion failed.";
                    picker?.ImportError(reason, retry);
                    Log(reason);
                    return;
                }

                quillImport = null;
                picker?.CloseImport();
                Unload();
                file = source;
                if (project != null)
                {
                    projectStamp = sourceStamp;
                    openingProject = project;
                    project = null;
                }
                if (openingProject == null || (restored && omitted == 0))
                {
                    importedFile = output;
                    output = null;
                }
                load = StartCoroutine(LoadFile(importedFile ?? source, source, omitted));
            }
            catch (OperationCanceledException) when (job.IsCancellationRequested) { }
            catch (Exception error)
            {
                if (job.IsCancellationRequested || this == null) return;
                picker?.ImportError(error.Message, false);
                Log($"Quill import failed. {error.Message}");
            }
            finally
            {
                if (quillImport == job) { quillImport = null; loading = false; }
                project?.Dispose();
                DeleteConversion(output);
            }
        }
    }
}
