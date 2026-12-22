using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using ImmPlayer.Authoring;
using UnityEngine;

namespace ImmPlayer
{
    public sealed partial class ImmLiveEditPanel
    {
        private CancellationTokenSource quillImport;
        private string importedFile, retiredImport;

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
            try
            {
                Log($"Importing {DocumentStem(source)}…");
                var options = new ImmAuthoringOperationOptions(job.Token);
                bool stale = false;
                var result = await Task.Run(() =>
                {
                    string folder = Path.GetDirectoryName(source);
                    if (ImmProjectFiles.Restore(folder, output, out stale)) return null;
                    if (stale && !allowPartial) return null;
                    return QuillToImmConverter.ConvertProject(folder, output, allowPartial, options);
                }, job.Token);
                if (job.IsCancellationRequested || this == null) return;
                if (stale && !allowPartial)
                {
                    const string reason = "Project changed. Open Quill files without editor extras?";
                    picker?.ImportError(reason, true);
                    Log(reason);
                    return;
                }
                int omitted = stale ? 1 : 0;
                string first = null;
                bool failed = false;
                foreach (var issue in result?.Issues ?? Array.Empty<QuillToImmIssue>())
                {
                    bool omission = issue.Code == "OmittedLayer" || issue.Code == "OmittedStartupMetadata" ||
                        issue.Code == "OmittedDefaultViewpoint";
                    if (omission) ++omitted;
                    if (issue.Severity != QuillToImmIssueSeverity.Error) continue;
                    if (!omission && !failed) { failed = true; first = issue.Message; }
                    first ??= issue.Message;
                }
                if (result != null && !result.Succeeded)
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
                importedFile = output;
                output = null;
                load = StartCoroutine(LoadFile(importedFile, source, omitted));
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
                DeleteConversion(output);
            }
        }
    }
}
