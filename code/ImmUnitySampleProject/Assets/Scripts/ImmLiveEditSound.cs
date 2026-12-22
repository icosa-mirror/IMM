using System;
using ImmPlayer.Authoring;
using UnityEngine;
using UnityEngine.UIElements;
using N = ImmPlayer.ImmLiveEditNative;

namespace ImmPlayer
{
    public sealed partial class ImmLiveEditPanel
    {
        private void ReplaceSound(int layer, ImmAuthoringAudio audio)
        {
            Submit("Reimport sound", () =>
            {
                RecordTimelineBefore(layer, SoundSourceProperty);
                var edit = historyRecording;
                N.Check(ImmLiveDrawingEdits.CreateSoundSwap(Doc, layer, audio, out edit.SoundSwap));
                return edit.SoundSwap.Queue(Doc, layer, edit.Before.SoundVersion);
            });
        }

        private sealed partial class TimelinePanel
        {
            private Action updateSound, cancelSoundPreview;

            private static void PaintSpeaker(MeshGenerationContext context)
            {
                if (!context.visualElement.ClassListContains("speaker")) return;
                var center = context.visualElement.contentRect.center;
                var pen = context.painter2D;
                pen.fillColor = pen.strokeColor = new Color32(255, 211, 149, 255);
                pen.lineWidth = 2;
                pen.BeginPath();
                pen.MoveTo(center + new Vector2(-11, -4));
                pen.LineTo(center + new Vector2(-6, -4));
                pen.LineTo(center + new Vector2(0, -9));
                pen.LineTo(center + new Vector2(0, 9));
                pen.LineTo(center + new Vector2(-6, 4));
                pen.LineTo(center + new Vector2(-11, 4));
                pen.ClosePath();
                pen.Fill();
                pen.BeginPath();
                for (int r = 4; r <= 8; r += 4)
                {
                    pen.MoveTo(center + new Vector2(r - 1, -r));
                    pen.BezierCurveTo(center + new Vector2(r * 1.6f, -r * 0.6f),
                        center + new Vector2(r * 1.6f, r * 0.6f), center + new Vector2(r - 1, r));
                }
                pen.Stroke();
            }

            private void CloseSound()
            {
                updateSound = null;
                cancelSoundPreview?.Invoke();
                cancelSoundPreview = null;
            }

            private void OpenSound(LayerNode node)
            {
                int layer = node.Info.Id, doc = owner.Doc;
                int result = ImmLiveDrawingEdits.GetSoundMix(doc, layer, out var mix);
                if (result != 0) { Notice(N.Result(result)); return; }
                Select(node);
                if (!BeginPage()) return;
                var top = Element(page, "bar");
                var title = new Label(node.Info.Name) { enableRichText = false };
                title.AddToClassList("title");
                top.Add(title);
                var transport = Control(top, "Play", TogglePlayback);
                AudioSource audition = null;

                float gain = mix.Gain;
                bool dragging = false, waiting = false;
                ulong shownRevision = owner.revisions.Presented;
                var controls = Element(page, "bar");
                var level = Element(page, "bar");
                var status = new Label { enableRichText = false };
                int sourceInfo = ImmLiveDrawingEdits.GetSoundSourceInfo(doc, layer, out _, out _, out int channels);
                if (sourceInfo == -3) status.text = "Reimport and spatial settings require an updated IMM plugin.";
                else if (sourceInfo == 0 && channels > 2) status.text = "Ambisonic audio supports timeline playback only.";
                SoundEmitter emitter = null;
                Button test = null;
                test = Control(top, "Test", TestSound);
                Control(top, "Done", ClosePage);
                VisualElement fill = null;
                Label label = null;
                Button mute = null, solo = null, loop = null, reimport = null;
                mute = Control(controls, "Mute", () => Monitor(!mix.Muted, mix.Solo));
                solo = Control(controls, "Solo", () => Monitor(mix.Muted, !mix.Solo));
                loop = Control(controls, "Loop", () => Commit(mix.Gain, !mix.Loop));
                reimport = Control(controls, "Reimport", () =>
                {
                    ClosePage();
                    OpenFiles(false, layer, ImportKind.ReplaceSound);
                });
                BrushSlider(level, value =>
                {
                    if (waiting || !level.enabledInHierarchy) return;
                    int code = ImmLiveDrawingEdits.SetSoundMonitor(doc, layer, mix.Muted, mix.Solo, value);
                    if (code != 0) { status.text = N.Result(code); return; }
                    dragging = true;
                    gain = value;
                    DrawLevel();
                }, out fill, out label, FinishGain);
                if (ImmLiveDrawingEdits.GetSoundSpatial(doc, layer, out var initial) == 0)
                    emitter = new SoundEmitter(this, layer, controls, initial, CommitSpatial);
                page.Add(status);
                cancelSoundPreview = () => { StopTest(); FinishGain(false); emitter?.Dispose(); };
                updateSound = UpdateSound;
                Display();
                UpdateSound();

                void StopTest()
                {
                    if (audition == null) return;
                    audition.Stop();
                    UnityEngine.Object.Destroy(audition.clip);
                    UnityEngine.Object.Destroy(audition);
                    audition = null;
                    test.text = "Test";
                }

                void TestSound()
                {
                    if (audition != null) { StopTest(); return; }
                    if (Playing || waiting || dragging || owner.pending != 0 || owner.awaitingCommit ||
                        owner.document == null || owner.Doc != doc || owner.selected != layer) return;
                    int code = ImmSoundSource.Capture(doc, layer, shownRevision, 32 * 1024 * 1024, out var source);
                    if (code != 0) { status.text = N.Result(code); return; }
                    if (source.Channels > 2) { status.text = "Test requires mono or stereo audio."; return; }

                    // Stream from the captured PCM without a second full-length float buffer.
                    int offset = 0;
                    audition = owner.gameObject.AddComponent<AudioSource>();
                    audition.playOnAwake = false;
                    audition.spatialBlend = 0;
                    audition.volume = gain;
                    audition.clip = AudioClip.Create("IMM Sound Test", source.Frames, source.Channels, source.Rate,
                        true, data =>
                        {
                            int count = Math.Min(data.Length, source.Samples.Length - offset);
                            for (int i = 0; i < count; i++) data[i] = source.Samples[offset++] / 32768f;
                            Array.Clear(data, count, data.Length - count);
                        }, frame => offset = frame * source.Channels);
                    audition.Play();
                    test.text = "Stop";
                    status.text = "";
                }

                void DrawLevel()
                {
                    if (audition != null) audition.volume = gain;
                    fill.style.width = Length.Percent(100 * gain);
                    label.text = $"Gain   {gain:P0}";
                }

                void Display()
                {
                    gain = mix.Gain;
                    DrawLevel();
                    mute.EnableInClassList("primary", mix.Muted);
                    solo.EnableInClassList("primary", mix.Solo);
                    loop.EnableInClassList("primary", mix.Loop);
                }

                void Monitor(bool muted, bool soloed)
                {
                    int code = ImmLiveDrawingEdits.SetSoundMonitor(doc, layer, muted, soloed);
                    if (code == 0) code = ImmLiveDrawingEdits.GetSoundMix(doc, layer, out mix);
                    if (code != 0) { status.text = N.Result(code); return; }
                    Display();
                }

                void FinishGain(bool commit)
                {
                    if (!dragging) return;
                    dragging = false;
                    ImmLiveDrawingEdits.SetSoundMonitor(doc, layer, mix.Muted, mix.Solo);
                    if (commit && gain != mix.Gain) Commit(gain, mix.Loop);
                    else Display();
                }

                void CommitSpatial(ImmLiveDrawingEdits.SoundSpatial settings)
                {
                    owner.Submit("Sound emitter", () =>
                    {
                        owner.RecordTimelineBefore(layer, SoundSpatialProperty);
                        return ImmLiveDrawingEdits.SetSoundSpatial(doc, layer, settings);
                    });
                    waiting = true;
                    UpdateSound();
                }

                void Commit(float value, bool looping)
                {
                    owner.Submit("Sound settings", () =>
                    {
                        owner.RecordTimelineBefore(layer, SoundMixProperty);
                        return ImmLiveDrawingEdits.SetSoundMix(doc, layer, value, looping);
                    });
                    waiting = true;
                    UpdateSound();
                }

                void UpdateSound()
                {
                    if (owner.selected != layer || owner.document == null || owner.Doc != doc)
                    {
                        ClosePage();
                        return;
                    }
                    if (audition != null && (Playing || !audition.isPlaying || owner.awaitingCommit ||
                        owner.pending != 0 || shownRevision != owner.revisions.Presented)) StopTest();
                    if (!dragging && (waiting || shownRevision != owner.revisions.Presented) &&
                        !owner.awaitingCommit && owner.pending == 0)
                    {
                        waiting = false;
                        shownRevision = owner.revisions.Presented;
                        int code = ImmLiveDrawingEdits.GetSoundMix(doc, layer, out mix);
                        if (emitter != null && code == 0)
                        {
                            code = ImmLiveDrawingEdits.GetSoundSpatial(doc, layer, out var spatial);
                            if (code == 0) emitter.Read(spatial);
                        }
                        status.text = code == 0 ? owner.status : N.Result(code);
                        Display();
                    }
                    test.SetEnabled(channels <= 2 && !Playing && !waiting && !dragging && !owner.awaitingCommit && owner.pending == 0);
                    transport.text = Playing ? "Pause" : "Play";
                    transport.SetEnabled(!waiting && !dragging);
                    bool editable = !waiting && !owner.awaitingCommit && owner.pending == 0 &&
                        !Locked(node) && owner.canSavePaint && owner.PreviewCanEditSelected;
                    emitter?.Update(editable && !dragging && !owner.TimelinePreviewActive);
                    editable &= emitter?.Dragging != true;
                    level.SetEnabled(editable);
                    loop.SetEnabled(editable && !dragging);
                    reimport.SetEnabled(sourceInfo == 0 && channels <= 2 && editable && !dragging && !Playing && !owner.TimelinePreviewActive);
                    mute.SetEnabled(!dragging && !waiting);
                    solo.SetEnabled(!dragging && !waiting);
                }
            }
        }
    }
}
