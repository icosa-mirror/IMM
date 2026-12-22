using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using ImmPlayer.Authoring;
using UnityEngine;
using N = ImmPlayer.ImmLiveEditNative;

namespace ImmPlayer
{
    public sealed partial class ImmLiveEditPanel
    {
        // Stage the live source points, including unsaved changes. Keep the current
        // document attached until the complete merged hierarchy can be presented.
        private async void ImportIntoScene(string source, TimelinePanel picker)
        {
            using var job = new CancellationTokenSource();
            var token = job.Token;
            var player = manager;
            string stage = Path.Combine(Application.temporaryCachePath, $"imm-import-{Guid.NewGuid():N}");
            bool pickerOpen = true;
            ImmDocument candidate = null;
            QuillPaintProject project = null;
            try
            {
                CheckSave();
                long tick = timelineClockValid ? Math.Max(0, timelineClock.rootEvaluated) : 0;
                var original = document;
                var revision = revisions.Presented;
                quillImport = job;
                loading = true;
                await Task.Yield();
                token.ThrowIfCancellationRequested();
                ImmProjectFiles.SaveStandardCopy(stage, IsQuill(loadedPath) ? Path.GetDirectoryName(loadedPath) : null,
                    WriteProjectStage, () => boundProject.SelectedCameraPath, WriteWorkspace);
                var options = ProjectOptions(token);
                project = await Task.Run(() => QuillPaintProject.OpenWithImport(stage, Path.GetDirectoryName(source), options), token);
                token.ThrowIfCancellationRequested();

                var binding = new QuillPaintBinding(player, loadedPath, project);
                candidate = binding.Document;
                var flags = new List<(int id, SharpQuill.Layer layer)>();
                bool queued = false;
                while (true)
                {
                    token.ThrowIfCancellationRequested();
                    if (candidate.GetStateInfo().Loading == ImmDocument.LoadingState.Failed)
                        throw new InvalidOperationException("Cannot load the combined project.");
                    if (candidate.IsSequenceReady())
                    {
                        if (!queued)
                        {
                            int result = ImmLiveDrawingEdits.Attach(candidate.DocumentId);
                            if (result == -7 || result == -4) { await Task.Yield(); continue; }
                            N.Check(result);
                            binding.QueueInitialGeometry((id, layer) => flags.Add((id, layer)));
                            queued = true;
                        }
                        if (binding.TryFinishLoading()) break;
                    }
                    await Task.Yield();
                }

                ReadRevisions();
                if (document != original || revisions.Presented != revision || awaitingCommit || pending != 0 ||
                    !HistoryReady(revisions))
                    throw new InvalidOperationException("Scene changed during import. Try again.");

                var stamp = projectStamp;
                var placement = navigation;
                quillImport = null;
                pickerOpen = false;
                picker.CloseImport();
                CloseTimelinePanel();
                Unload();
                document = candidate;
                boundProject = binding;
                candidate = null;
                project = null;
                projectStamp = stamp;
                navigation = placement;
                attached = true;
                projectFlagsChanged = true;
                foreach (var (id, layer) in flags) RestoreProjectLayer(id, layer);
                document.Show();
                document.Resume();
                queuedTimelineSeekTicks = tick;
                timelineSeekDeadline = Time.unscaledTime + 5;
                pauseBeforeTimelineSeek = true;
                Run(Refresh);
                Run(() => RestoreWorkspace(stage));
                Run(ShowTimelinePanel);
                Log($"Imported {DocumentStem(source)}.");
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception error)
            {
                if (token.IsCancellationRequested || this == null) return;
                if (pickerOpen) picker.ImportError(error.Message, false, true);
                Log($"Project import failed. {error.Message}");
            }
            finally
            {
                if (quillImport == job) { quillImport = null; loading = false; }
                if (candidate != null && player != null) player.UnloadDocument(candidate);
                project?.Dispose();
                try { if (Directory.Exists(stage)) Directory.Delete(stage, true); }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    Debug.LogWarning($"[IMM_PROJECT_IMPORT] Cannot clear working copy. {e.Message}");
                }
            }
        }
    }
}
