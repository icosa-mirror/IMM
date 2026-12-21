using System;
using System.IO;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UIElements;

namespace ImmPlayer
{
    public sealed partial class ImmLiveEditPanel
    {
        private sealed partial class TimelinePanel
        {
            private Button exportFrame, renderCamera;
            private CameraRender renderJob;

            private sealed class CameraRender
            {
                internal Label Status;
                internal Button Cancel;
                internal string Folder;
                internal int Rate, Index, Count;
                internal long Original, Start;
                internal bool Single, Cancelled, AwaitingCamera, Drawn, Resume;
                internal float Deadline;
                internal Task Write;
                internal CameraAudio Audio;
#if UNITY_EDITOR_WIN || UNITY_STANDALONE_WIN
                internal string Encoder;
                internal int Width, Height;
                internal ImmLiveEditCameraVideo Video;
#endif
                internal long End;
                internal string Result;
                internal Texture2D Pixels;
                internal long Tick => Start + (long)Math.Round(Index * (double)SequenceTicksPerSecond / Rate,
                    MidpointRounding.AwayFromZero);
            }

            private void OpenCameraRender(bool single)
            {
                if (!Ready || displayedCamera < 0 || monitorTexture == null || !BeginPage()) return;
                page.AddToClassList("render-camera");
                HideMonitor();
                var folder = Path.Combine(SaveFolder(), "Renders");
                int rate = Math.Max(1, owner.timelineFrameRate);
                long span = Math.Max(0, rangeOut - rangeIn);
                int count = single ? 1 : (int)Math.Ceiling(span * (double)rate / SequenceTicksPerSecond);
                // An out point between ticks can round the last sample onto the boundary.
                if (!single && count > 0 && Math.Round((count - 1) * (double)SequenceTicksPerSecond / rate,
                    MidpointRounding.AwayFromZero) >= span) count--;
                var body = Element(page, "document-home");
                Label Line(string text)
                {
                    var line = new Label(text) { enableRichText = false };
                    line.style.whiteSpace = WhiteSpace.Normal;
                    body.Add(line);
                    return line;
                }
                Line(single ? "Export Current Frame" : "Render Camera").AddToClassList("document-name");
                Line($"{(monitorLayer < 0 ? "Follow cuts" : cameraName.text)}   ·   {monitorPixels} px long edge");
                if (!single) Line(count <= 0 ? "Set In and Out in the main timeline first." :
                    $"In {rangeIn / (double)SequenceTicksPerSecond:0.###} s    Out {rangeOut / (double)SequenceTicksPerSecond:0.###} s    {rate} fps    {count} frames");
                var destination = Line(folder);
                var status = Line("");
                bool withAudio = false;
                if (!single)
                    foreach (var layer in owner.treeNodes.Values)
                        if (layer.Info.Type == ImmDocument.LayerType.Sound) { withAudio = true; break; }
                Button audio = null;
                if (withAudio)
                {
                    audio = Control(Element(body, "bar"), "Include sound", () =>
                    {
                        withAudio = !withAudio;
                        audio.EnableInClassList("primary", withAudio);
                    });
                    audio.EnableInClassList("primary", true);
                }
                var row = Element(body, "bar");
                var cancel = Control(row, "Close", () =>
                {
                    if (renderJob == null) ClosePage();
                    else renderJob.Cancelled = true;
                });
                Button start = null, video = null;
                void StartRender(string encoder)
                {
                    if (!Ready || (!single && !owner.timelineClockValid) || renderJob != null) return;
                    try
                    {
                        string path = Path.Combine(folder, $"Camera-{DateTime.Now:yyyyMMdd-HHmmss-fff}");
                        Directory.CreateDirectory(path);
                        destination.text = path;
                        renderJob = new CameraRender
                        {
#if UNITY_EDITOR_WIN || UNITY_STANDALONE_WIN
                            Encoder = encoder,
#endif
                            Status = status, Cancel = cancel, Folder = path, Single = single,
                            Rate = rate, Count = count, Start = rangeIn, End = rangeOut, Original = owner.timelineClock.local,
                            Resume = !single && Playing
                        };
                        start.style.display = DisplayStyle.None;
                        if (video != null) video.style.display = DisplayStyle.None;
                        audio?.SetEnabled(false);
                        cancel.text = "Cancel";
                        // A still uses the exact texture the artist was looking at.
                        if (single) SaveRenderedFrame(renderJob);
                        else
                        {
                            if (withAudio) renderJob.Audio = new CameraAudio(owner, path, rangeIn, rangeOut);
                            SeekRenderFrame(renderJob);
                        }
                    }
                    catch (Exception error)
                    {
                        if (renderJob != null) FinishCameraRender(error.Message);
                        else status.text = error.Message;
                    }
                }
                start = Control(row, single ? "Save PNG" : "Render PNG sequence", () => StartRender(null));
                start.SetEnabled(count > 0);
#if UNITY_EDITOR_WIN || UNITY_STANDALONE_WIN
                if (!single && count > 0)
                {
                    string ffmpeg = ImmLiveEditCameraVideo.FindEncoder(Application.isEditor
                        ? Path.Combine(Application.dataPath, "..", "Support", "ThirdParty")
                        : Application.streamingAssetsPath);
                    video = Control(row, "Render MP4", () => StartRender(ffmpeg));
                    video.SetEnabled(ffmpeg != null);
                    if (ffmpeg == null) status.text = "Bundled encoder missing. PNG sequence available.";
                }
#endif
            }

            private void SeekRenderFrame(CameraRender job)
            {
                job.Status.text = $"Rendering {job.Index + 1} / {job.Count}";
                owner.PauseAndSeekTimeline(job.Tick / (double)SequenceTicksPerSecond);
                job.Deadline = Time.unscaledTime + 12;
            }

            private void CameraRendered(ScriptableRenderContext context, Camera camera)
            {
                if (camera != monitorCamera || renderJob == null) return;
                renderJob.Drawn = true;
                RenderPipelineManager.endCameraRendering -= CameraRendered;
            }

            private void UpdateCameraRender()
            {
                var job = renderJob;
                try
                {
                    if (job.Result != null)
                    {
                        if (SeekingFrame && Time.unscaledTime < job.Deadline) return;
                        if (!owner.timelineClockValid || SeekingFrame || owner.timelineClock.local != job.Original)
                            job.Result = $"{job.Result}. Could not restore the playhead.";
                        else if (job.Resume) owner.document.Resume();
                        FinishCameraRender(job.Result);
                        return;
                    }
#if UNITY_EDITOR_WIN || UNITY_STANDALONE_WIN
                    if (job.Video != null)
                    {
                        if (job.Cancelled) FinishCameraRender("MP4 cancelled. Frames retained.");
                        else if (job.Video.Completed()) FinishCameraRender("Saved video.mp4");
                        return;
                    }
#endif
                    if (job.Write != null)
                    {
                        if (!job.Write.IsCompleted) return;
                        job.Write.GetAwaiter().GetResult();
                        job.Write = null;
                        job.Index++;
                        job.Audio?.WriteThrough(job.Index == job.Count ? job.End : job.Tick);
                        if (job.Index == job.Count)
                        {
                            job.Audio?.Finish();
#if UNITY_EDITOR_WIN || UNITY_STANDALONE_WIN
                            if (job.Encoder != null && !job.Cancelled)
                            {
                                job.Status.text = "Encoding MP4…";
                                job.Video = new ImmLiveEditCameraVideo(job.Encoder, job.Folder, job.Rate,
                                    job.Width, job.Height, (job.End - job.Start) / (double)SequenceTicksPerSecond,
                                    job.Audio != null);
                                return;
                            }
#endif
                            string sound = job.Audio?.Path == null ? "" : " + audio.wav";
                            FinishCameraRender(job.Single ? "Frame saved" : $"Saved {job.Count} frames{sound}");
                            return;
                        }
                        if (!job.Cancelled) SeekRenderFrame(job);
                    }
                    if (job.Cancelled)
                    {
                        if (!SeekingFrame) FinishCameraRender($"Cancelled after {job.Index} frames");
                        return;
                    }
                    if (Time.unscaledTime > job.Deadline) throw new TimeoutException($"Frame {job.Index + 1} timed out.");
                    if (SeekingFrame || !owner.timelineClockValid) return;
                    if (owner.timelineClock.local != job.Tick)
                        throw new InvalidOperationException($"Could not seek to frame {job.Index + 1}.");
                    if (job.Drawn)
                    {
                        HideMonitor();
                        job.Drawn = job.AwaitingCamera = false;
                        SaveRenderedFrame(job);
                    }
                    else if (!job.AwaitingCamera)
                    {
                        if (!owner.document.TryEvaluateCamera(out var lens, out var pose, monitorLayer))
                            throw new InvalidOperationException("Camera unavailable.");
                        RenderMonitor(lens, pose);
                        job.AwaitingCamera = true;
                        RenderPipelineManager.endCameraRendering += CameraRendered;
                    }
                }
                catch (Exception error) { FinishCameraRender(error.Message); }
            }

            private static void ReadScenePixels(RenderTexture source, Texture2D pixels)
            {
                var previous = RenderTexture.active;
                var staging = RenderTexture.GetTemporary(source.width, source.height, 0, RenderTextureFormat.ARGB32);
                try
                {
                    // Blit through a Unity-owned target before reading the native Vulkan output.
                    Graphics.Blit(source, staging);
                    RenderTexture.active = staging;
                    pixels.ReadPixels(new Rect(0, 0, source.width, source.height), 0, 0, false);
                }
                finally
                {
                    RenderTexture.active = previous;
                    RenderTexture.ReleaseTemporary(staging);
                }
            }

            private void SaveRenderedFrame(CameraRender job)
            {
                int w = monitorTexture.width, h = monitorTexture.height;
#if UNITY_EDITOR_WIN || UNITY_STANDALONE_WIN
                if (job.Index == 0) { job.Width = w; job.Height = h; }
#endif
                if (job.Pixels == null || job.Pixels.width != w || job.Pixels.height != h)
                {
                    if (job.Pixels != null) UnityEngine.Object.Destroy(job.Pixels);
                    job.Pixels = new Texture2D(w, h, TextureFormat.RGBA32, false);
                }
                ReadScenePixels(monitorTexture, job.Pixels);
                var data = job.Pixels.GetRawTextureData();
                var format = job.Pixels.graphicsFormat;
                var file = Path.Combine(job.Folder, $"frame-{job.Index:D6}.png");
                // Only one frame can be in flight, even on a slow storage device.
                job.Write = Task.Run(() =>
                {
                    var png = ImageConversion.EncodeArrayToPNG(data, format, (uint)w, (uint)h);
                    if (png == null || png.Length == 0) throw new IOException("PNG encoding failed.");
                    using var output = new FileStream(file, FileMode.CreateNew, FileAccess.Write);
                    output.Write(png, 0, png.Length);
                });
            }

            private void FinishCameraRender(string message)
            {
                var job = renderJob;
                HideMonitor();
#if UNITY_EDITOR_WIN || UNITY_STANDALONE_WIN
                job.Video?.Dispose();
                job.Video = null;
#endif
                RenderPipelineManager.endCameraRendering -= CameraRendered;
                if (!job.Single && job.Result == null && owner.attached && owner.timelineClockValid)
                {
                    try
                    {
                        owner.PauseAndSeekTimeline(job.Original / (double)SequenceTicksPerSecond);
                        job.Result = message;
                        job.Deadline = Time.unscaledTime + 12;
                        job.Status.text = "Restoring playhead…";
                        return;
                    }
                    catch (Exception error) { message = $"{message}. {error.Message}"; }
                }
                job.Status.text = message;
                job.Cancel.text = "Close";
                ReleaseCameraRender();
            }

            private void ReleaseCameraRender()
            {
                RenderPipelineManager.endCameraRendering -= CameraRendered;
#if UNITY_EDITOR_WIN || UNITY_STANDALONE_WIN
                renderJob?.Video?.Dispose();
#endif
                try { renderJob?.Audio?.Dispose(); }
                catch (IOException error) { owner.Log($"Camera audio cleanup failed: {error.Message}"); }
                catch (UnauthorizedAccessException error) { owner.Log($"Camera audio cleanup failed: {error.Message}"); }
                if (renderJob?.Pixels != null) UnityEngine.Object.Destroy(renderJob.Pixels);
                renderJob = null;
            }
        }
    }
}
