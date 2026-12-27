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
        private const int AnimatedPaintProperty = -12;

        // Holds and linked frames share a drawing handle. One edit per handle keeps
        // every pass over a loop in the same native transaction.
        private sealed class DrawingPass
        {
            internal int Layer;
            internal ulong Drawing;
            internal Stroke[] Strokes;
            internal int[] Indices;
            // In an eraser pass with removals, the faded strokes survive at new indices.
            internal (int[] indices, Stroke[] strokes)? Faded;
            internal float Width;
            internal bool RemoveOnApply;
        }

        private void ReadPassInfo(TimelineEdit edit, TimelineState state)
        {
            state.Drawings = new ImmLiveDrawingEdits.StrokeInfo[edit.Passes.Length];
            for (int i = 0; i < edit.Passes.Length; ++i)
                N.Check(ImmLiveDrawingEdits.GetDrawingInfo(Doc, edit.Passes[i].Layer, edit.Passes[i].Drawing,
                    state.Revision, out state.Drawings[i]));
        }

        private int QueuePass(TimelineEdit edit, TimelineState state, bool undo)
        {
            for (int i = 0; i < edit.Passes.Length; ++i)
            {
                var pass = edit.Passes[i];
                // A layer transfer appends to the destination and removes from the sources.
                bool removal = edit.Erased || pass.RemoveOnApply;
                bool erase = removal != undo;
                var info = state.Drawings[i];
                int count = checked((int)info.StrokeCount);
                if (pass.Indices == null)
                {
                    pass.Indices = new int[pass.Strokes.Length];
                    for (int j = 0; j < pass.Indices.Length; ++j) pass.Indices[j] = count + j;
                }
                if (!removal && count != pass.Indices[0] + (erase ? pass.Strokes.Length : 0))
                    throw new InvalidOperationException("The animated drawing changed.");
                bool gamma = info.ColorSpace != 0, flipped = info.Flipped != 0;
                if (pass.Faded is { } faded)
                {
                    // Undo removes the survivors and puts every touched original back.
                    var strokes = undo ? pass.Strokes : faded.strokes;
                    if (faded.indices.Length == pass.Indices.Length)
                        N.Check(ImmLiveDrawingEdits.ReplaceStrokes(Doc, pass.Layer, pass.Drawing, state.Revision,
                            pass.Indices, strokes, info.BiggestStroke, gamma, flipped));
                    else
                        N.Check(ImmLiveDrawingEdits.SpliceStrokes(Doc, pass.Layer, pass.Drawing, state.Revision,
                            undo ? faded.indices : pass.Indices, undo ? pass.Indices : faded.indices,
                            strokes, info.BiggestStroke, gamma, flipped));
                }
                else if (erase)
                    N.Check(ImmLiveDrawingEdits.EraseStrokes(Doc, pass.Layer, pass.Drawing, state.Revision,
                        pass.Indices, info.BiggestStroke));
                else if (removal && count == 0)
                {
                    var original = edit.Before.Drawings[i];
                    N.Check(ImmLiveDrawingEdits.SetDrawingGeometry(Doc, pass.Layer, pass.Drawing, pass.Strokes,
                        original.BiggestStroke, original.ColorSpace != 0, original.Flipped != 0));
                }
                else if (count > 0 && (removal || pass.Width <= info.BiggestStroke))
                    N.Check(ImmLiveDrawingEdits.InsertStrokes(Doc, pass.Layer, pass.Drawing, state.Revision,
                        pass.Indices, pass.Strokes, info.BiggestStroke, gamma, flipped));
                else
                {
                    var all = new Stroke[count + pass.Strokes.Length];
                    for (int j = 0; j < count; ++j)
                        N.Check(ImmLiveDrawingEdits.ReadStroke(Doc, pass.Layer, pass.Drawing, state.Revision, j,
                            out all[j], out _));
                    pass.Strokes.CopyTo(all, count);
                    N.Check(ImmLiveDrawingEdits.SetDrawingGeometry(Doc, pass.Layer, pass.Drawing, all,
                        pass.Width, gamma, flipped));
                }
            }
            return 0;
        }

        private void PublishPass(int layer, ulong revision, Dictionary<ulong, List<Stroke>> drawings,
            string action = "Animated brush")
        {
            if (drawings.Count == 0) return;
            var passes = new DrawingPass[drawings.Count];
            int i = 0;
            foreach (var pair in drawings)
                passes[i++] = new DrawingPass { Layer = layer, Drawing = pair.Key, Strokes = pair.Value.ToArray() };
            PublishPass(layer, revision, passes, action, retainSelection: true);
        }

        private void PublishPass(int layer, ulong revision, DrawingPass[] passes, string action,
            bool retainSelection = false, int? createdFrom = null, bool moving = false, bool clearSelectionOnRedo = false)
        {
            Submit(action, () =>
            {
                long bytes = 0;
                foreach (var pass in passes)
                {
                    if (!moving && boundProject != null)
                        pass.Strokes = Array.ConvertAll(pass.Strokes, NewProjectStroke);
                    foreach (var stroke in pass.Strokes)
                    {
                        bytes += stroke.Points.LongLength * 80;
                        foreach (var point in stroke.Points) pass.Width = Mathf.Max(pass.Width, point.Width);
                    }
                }
                RecordTimelineBefore(layer, AnimatedPaintProperty, passes: passes);
                if (historyRecording.Before.Revision != revision)
                    throw new InvalidOperationException("The drawing changed during the edit.");
                historyRecording.BatchBytes = bytes;
                if (retainSelection)
                {
                    artistPanel?.RetainSelectionOnAppend(historyRecording);
                    historyRecording.ClearSelectionOnRedo = clearSelectionOnRedo;
                }
                N.Check(QueuePass(historyRecording, historyRecording.Before, false));
                if (createdFrom.HasValue && SupportsPaintLayerHistory(layer))
                {
                    // The first pass populated the new layer. Its drawings stay with
                    // the retained layer, so only replay edits on the source layers.
                    historyRecording.FallbackLayer = createdFrom;
                    historyRecording.Passes = passes[1..];
                    historyRecording.Before.Drawings = historyRecording.Before.Drawings[1..];
                }
                return 0;
            });
        }

        private bool SupportsPaintLayerHistory(int layer)
        {
            try { return N.ImmAuthoring_PaintLayerHistory(Doc, layer, 0) == 0; }
            catch (EntryPointNotFoundException) { return false; }
        }

        private float animatedDuration = .1f;

        private sealed partial class TimelinePanel
        {
            private sealed class BrushPass
            {
                internal TimelineData Data;
                internal LayerNode Node;
                internal long Root, Elapsed, Step, Duration;
                internal ulong Drawing;
                internal readonly Dictionary<ulong, List<Stroke>> Frames = new();
                internal readonly List<(long arrival, long departure, PaintPoint sample)> Trail = new();
            }

            private BrushPass pass;
            private StrokeGhost previousPass;
            private bool showPreviousPass;
            private VisualElement durationRow, durationFill;
            private Label durationLabel;

            private void BuildAnimatedDuration(VisualElement parent)
            {
                const float shortest = 0.04f, longest = 1.01f;
                durationRow = Element(parent, "bar");
                durationRow.Add(new Label("Animated brush duration"));
                BrushSlider(durationRow, SetDuration, out durationFill, out durationLabel);
                SetDuration(Mathf.InverseLerp(shortest, longest, owner.animatedDuration));

                void SetDuration(float value)
                {
                    owner.animatedDuration = Mathf.Round(Mathf.Lerp(shortest, longest, value) * 100) / 100;
                    durationFill.style.width = Length.Percent(Mathf.InverseLerp(shortest, longest, owner.animatedDuration) * 100);
                    durationLabel.text = $"{owner.animatedDuration:0.0#} s";
                }
            }

            // The timeline draws a tail after the first slot even on static paint.
            // A visible single drawing stays editable for the whole clip.
            private bool StartPass()
            {
                if (!Playing || owner.paintTool != PaintTool.Brush || pointer.Alternate ||
                    !owner.timelineData.TryGetValue(owner.selected, out var data) ||
                    data.Drawings.Length == 0 || data.FrameRate == 0 ||
                    SequenceTicksPerSecond % data.FrameRate != 0) return false;
                var node = owner.treeNodes[owner.selected];
                long root = owner.timelineClock.local;
                // A held final drawing remains editable until its clip actually ends.
                if (!owner.SampleExposure(node, data, root, out int slot, out _, out _, out _)) return false;
                pass = new BrushPass
                {
                    Data = data, Node = node, Root = root, Drawing = data.Drawings[slot],
                    Step = SequenceTicksPerSecond / data.FrameRate,
                    Duration = SequenceTick(owner.animatedDuration)
                };
                return true;
            }

            private static PaintPoint BlendPoint(PaintPoint a, PaintPoint b, float t)
            {
                b.Position = Vector3.Lerp(a.Position, b.Position, t);
                b.Normal = Vector3.Slerp(a.Normal, b.Normal, t).normalized;
                b.Width = Mathf.Lerp(a.Width, b.Width, t);
                b.Alpha = Mathf.Lerp(a.Alpha, b.Alpha, t);
                return b;
            }

            // Report every drawing boundary crossed by a hand sample. The caller
            // handles a root playback wrap by checking the final slot separately.
            private bool VisitExposures(LayerNode node, TimelineData data, long cursor, long now,
                Action<int, long> visit)
            {
                while (cursor < now)
                {
                    if (!owner.SampleExposure(node, data, cursor, out _, out _, out long next, out _))
                        return false;
                    if (next <= cursor || next > now) break;
                    if (!owner.SampleExposure(node, data, next, out int slot, out _, out _, out _)) return false;
                    visit(slot, next);
                    cursor = next;
                }
                return true;
            }

            private void SamplePass(PaintPoint point)
            {
                if (!Ready || owner.selected != inkLayer || SelectionLocked ||
                    owner.revisions.Presented != inkRevision || !owner.timelineClockValid)
                    throw new InvalidOperationException("The layer changed during the stroke.");
                long now = owner.timelineClock.local;
                // A Stop freezes time, not the artist's hand. Keep sampling the
                // exposed drawing until trigger-up, including the last boundary
                // crossed before playback stopped.
                if (!owner.SampleExposure(pass.Node, pass.Data, now, out int slot, out _, out _, out _))
                {
                    FinishPass();
                    return;
                }

                var trail = pass.Trail;
                if (trail.Count > 0)
                {
                    var previous = trail[trail.Count - 1];
                    long start = pass.Elapsed;
                    long elapsed = now >= pass.Root ? now - pass.Root :
                        Math.Max(1, (slot - inkSlot + pass.Data.Drawings.Length) % pass.Data.Drawings.Length) * pass.Step;
                    pass.Elapsed += elapsed;

                    // Split at evaluated exposure boundaries, including skipped frames.
                    // Split in local ink space so the shared endpoint joins both drawings.
                    if (!VisitExposures(pass.Node, pass.Data, pass.Root, now,
                        (index, tick) => ChangeDrawing(index, start + tick - pass.Root)))
                    {
                        FinishPass();
                        return;
                    }
                    // A root playback range may wrap back to an earlier clock tick.
                    ChangeDrawing(slot, pass.Elapsed);

                    void ChangeDrawing(int nextSlot, long tick)
                    {
                        ulong nextDrawing = pass.Data.Drawings[nextSlot];
                        if (nextDrawing == pass.Drawing) return;
                        float t = (tick - start) / (float)Math.Max(1, elapsed);
                        var edge = BlendPoint(previous.sample, point, t);
                        AppendTrail(edge, tick);
                        StoreExposure();
                        pass.Drawing = nextDrawing;
                        TrimTrail(tick);
                        showPreviousPass = pass.Frames.TryGetValue(nextDrawing, out var strokes);
                        if (showPreviousPass)
                        {
                            previousPass ??= new StrokeGhost();
                            previousPass.SetPaint(strokes, owner.SupportsViewFade, previousPass: true);
                        }
                    }
                }
                pass.Root = now;
                inkSlot = slot;
                AppendTrail(point, pass.Elapsed);
                if (showPreviousPass) previousPass.Render(worldToInk.inverse, owner.view, inkOpacity);
            }

            private void AppendTrail(PaintPoint point, long tick)
            {
                var trail = pass.Trail;
                if (trail.Count > 0 && (trail[trail.Count - 1].sample.Position - point.Position).sqrMagnitude < 1e-10f)
                {
                    // A pause has duration but must not add coincident geometry.
                    var last = trail[trail.Count - 1];
                    trail[trail.Count - 1] = (last.arrival, tick, last.sample);
                    return;
                }
                if (ink.Count >= SampleLimit - 2)
                {
                    StoreExposure();
                    TrimTrail(tick, true);
                }
                trail.Add((tick, tick, point));
                AppendSample(point);
            }

            private void StoreExposure()
            {
                if (ink.Count < 2) return;
                if (!pass.Frames.TryGetValue(pass.Drawing, out var strokes))
                    pass.Frames.Add(pass.Drawing, strokes = new List<Stroke>());
                strokes.Add(FinishInk());
            }

            private void TrimTrail(long tick, bool restart = false)
            {
                // Keep only the part still visible at the end of the incoming exposure.
                var trail = pass.Trail;
                long cutoff = restart ? tick : tick + pass.Step - Math.Max(pass.Step, pass.Duration);
                int keep = 0;
                while (keep + 1 < trail.Count && trail[keep + 1].arrival <= cutoff) ++keep;
                if (keep > 0) trail.RemoveRange(0, keep);
                if (trail.Count > 1 && trail[0].departure < cutoff)
                {
                    var a = trail[0]; var b = trail[1];
                    float fraction = (cutoff - a.departure) / (float)(b.arrival - a.departure);
                    trail[0] = (cutoff, cutoff, BlendPoint(a.sample, b.sample, fraction));
                }
                ink.Clear();
                preview.Hide();
                foreach (var sample in trail) AppendSample(sample.sample);
            }

            private void FinishPass()
            {
                StoreExposure();
                var frames = pass.Frames;
                bool single = pass.Data.Drawings.Length == 1;
                CancelPaint();
                if (!Ready || owner.selected != inkLayer || SelectionLocked) return;
                owner.PublishPass(inkLayer, inkRevision, frames, single ? "Paint stroke" : "Animated brush");
            }
        }
    }
}
