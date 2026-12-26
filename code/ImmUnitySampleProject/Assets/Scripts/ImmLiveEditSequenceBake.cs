using System;
using System.Collections.Generic;
using ImmPlayer.Authoring;
using UnityEngine;
using N = ImmPlayer.ImmLiveEditNative;
using Stroke = ImmPlayer.Authoring.ImmLiveDrawingEdits.Stroke;

namespace ImmPlayer
{
    public sealed partial class ImmLiveEditPanel
    {
        private sealed partial class TimelinePanel
        {
            private readonly struct BakeSample
            {
                internal readonly int Layer;
                internal readonly ulong Drawing;
                internal readonly Matrix4x4 Transform;
                internal readonly float Scale, Opacity;

                internal BakeSample(int layer, ulong drawing, N.Pivot pose, float opacity)
                {
                    Layer = layer;
                    Drawing = drawing;
                    Transform = PoseMatrix(pose.tx, pose.ty, pose.tz, pose.qx, pose.qy, pose.qz, pose.qw, pose.scale, pose.flip);
                    Scale = Mathf.Abs(pose.scale);
                    Opacity = opacity;
                }
            }

            private void BakeSequence()
            {
                int source = owner.selected;
                if (!Ready || Playing || !owner.canSavePaint || !owner.IsRootScope ||
                    !owner.treeNodes.TryGetValue(source, out var group) || group.Parent == null ||
                    !owner.timelineData.TryGetValue(source, out var data) || !data.IsTimeline ||
                    data.Repeat != 0 || data.Duration <= 0) return;
                if (!CanDuplicateLayer(group) || !owner.SupportsPaintLayerHistory(source))
                {
                    Notice("Bake requires unlocked paint layers and groups without actions.");
                    return;
                }

                var leaves = new List<LayerNode>();
                void Visit(LayerNode node)
                {
                    if (IsCamera(node.Info.Id))
                        throw new InvalidOperationException("Move cameras out of the sequence before baking paint.");
                    if (IsLayerGroup(node))
                    {
                        foreach (var child in node.Children) Visit(child);
                        return;
                    }
                    if (node.Info.Type != ImmDocument.LayerType.Paint)
                        throw new InvalidOperationException("Move reference and sound layers out of the sequence before baking paint.");
                    if (owner.timelineData[node.Info.Id].Keys[(int)KeyChannel.DrawIn].Length != 0)
                        throw new InvalidOperationException("Bake does not support draw-in keys.");
                    leaves.Add(node);
                }
                Visit(group);
                if (leaves.Count == 0) { Notice("The sequence contains no paint."); return; }
                var revision = owner.HistoryRevisions();
                if (!owner.HistoryReady(revision) || revision.Presented != owner.revisions.Presented)
                { Notice("Wait for pending changes before baking."); return; }
                int rate = owner.timelineFrameRate;
                if (rate <= 0 || SequenceTicksPerSecond % rate != 0)
                { Notice("Choose a supported timeline frame rate before baking."); return; }
                long step = SequenceTicksPerSecond / rate;
                long duration = SequenceTick(data.Duration);
                if (duration < step || duration % step != 0)
                { Notice("Set the loop end on a frame at the current FPS."); return; }
                if (duration / step > 1_000_000) { Notice("Too many frames to bake."); return; }
                int count = (int)(duration / step);
                var samples = SampleLoop(source, leaves, 0, count, step);
                var pivot = owner.ReadPivot(source);
                var keys = owner.ReadClipKeys(source);
                // A paint layer without a visibility start stays on its first drawing.
                if (data.CanonicalVisible && data.Keys[(int)KeyChannel.Visibility].Length == 0)
                {
                    Array.Resize(ref keys, keys.Length + 1);
                    keys[^1] = Boundary(0, true);
                }
                string name = NextLayerName(group.Parent, $"{group.Info.Name}_baked");
                owner.AddWorkspaceLayer(group.Parent.Info.Id, (int)NewLayer.Paint, name, id =>
                {
                    owner.WatchLayerCopy(source, id, group.Parent.Info.Id, "Bake");
                    owner.PopulateLayer(id, source, data, data.Canonical, pivot, keys,
                        revision => PublishLoop(source, id, leaves, samples, count, step, revision), bakeRate: (uint)rate);
                });
                if (owner.awaitingCommit || owner.pending != 0) Notice($"Baking {count} frames");
                else Notice(owner.status);
            }

            private List<BakeSample>[] SampleLoop(int source, List<LayerNode> leaves, int first, int remaining, long step)
            {
                // The preview boundary excludes the sequence's own pose and opacity.
                // Those stay editable on the sibling. Restore playback before queuing edits.
                // Bound synchronous evaluation and temporary storage on long or deep sequences.
                int count = Math.Min(remaining, Math.Clamp(256 / leaves.Count, 1, 32));
                var frames = new List<BakeSample>[count];
                N.Check(N.ImmAuthoring_TimelinePreviewControl(owner.Doc, source, 0, first * step));
                try
                {
                    for (int i = 0; i < frames.Length; ++i)
                    {
                        long tick = (first + i) * step;
                        if (i != 0) N.Check(N.ImmAuthoring_TimelinePreviewControl(owner.Doc, source, 1, tick));
                        var frame = frames[i] = new List<BakeSample>();
                        foreach (var node in leaves)
                        {
                            int layer = node.Info.Id;
                            var data = owner.timelineData[layer];
                            var state = owner.document.GetLayerDiagnostics(layer) ??
                                throw new InvalidOperationException("A sequence layer is unavailable.");
                            if (!state.IsWorldVisible || state.WorldOpacity <= 0) continue;
                            if (!owner.MapToParentTime(node.Parent, tick, out long local, out _, out _, out _, scopeId: source) ||
                                !SampleDrawing(data, local, out int slot, out _, out _, out _))
                                throw new InvalidOperationException("Cannot resolve a visible drawing in this sequence.");
                            var pose = N.Pivot.Empty;
                            N.Check(N.ImmAuthoring_LayerGetWorldTransform(owner.Doc, layer, ref pose));
                            if (pose.scale != 0)
                                frame.Add(new BakeSample(layer, data.Drawings[slot], pose, state.WorldOpacity));
                        }
                    }
                }
                finally { N.Check(N.ImmAuthoring_TimelinePreviewControl(owner.Doc, source, 4, 0)); }
                return frames;
            }

            private void PublishLoop(int source, int destination, List<LayerNode> leaves,
                List<BakeSample>[] batch, int count, long step, ulong revision)
            {
                // Native creation accepts one new drawing per publication. Keep every
                // handle off the timeline until the entire loop is ready.
                var handles = new ulong[count];
                int index = 0, first = 0;
                void CheckUndoSpace()
                {
                    N.Check(N.ImmAuthoring_GetPaintLayerHistoryBytes(owner.Doc, destination, out ulong bytes));
                    if (bytes + (ulong)count * sizeof(uint) > HistoryByteLimit)
                    {
                        Notice("Baked loop exceeds undo space. Shorten the loop.");
                        throw new InvalidOperationException("Baked loop exceeds undo space.");
                    }
                }

                void Next(ulong expected)
                {
                    owner.Submit($"Bake frame {index + 1} of {count}", () =>
                    {
                        if (owner.selected != destination || owner.HistoryRevisions().Presented != expected)
                            throw new InvalidOperationException("The destination changed during bake.");
                        if (index == first + batch.Length)
                        {
                            CheckUndoSpace();
                            first = index;
                            batch = SampleLoop(source, leaves, index, count - index, step);
                        }
                        handles[index] = BakeDrawing(destination, batch[index - first], expected);
                        owner.continueDrawingCopy = ++index < handles.Length ? Next : Publish;
                        return 0;
                    });
                }

                void Publish(ulong expected)
                {
                    owner.Submit("Bake sequence", () =>
                    {
                        if (owner.selected != destination || owner.HistoryRevisions().Presented != expected)
                            throw new InvalidOperationException("The destination changed during bake.");
                        CheckUndoSpace();
                        N.Check(ImmLiveDrawingEdits.SetFrameSequence(owner.Doc, destination, handles));
                        owner.continueDrawingCopy = _ =>
                        {
                            owner.pendingLayerCopy = null;
                            owner.Refresh();
                            owner.RememberAddedLayer(destination, source, "Bake sequence");
                            FocusLayer(source, $"Baked {count} frames from");
                        };
                        return 0;
                    });
                }
                Next(revision);
            }

            private ulong BakeDrawing(int destination, List<BakeSample> frame, ulong revision)
            {
                var strokes = new List<Stroke>();
                float width = 0;
                bool gamma = false, flipped = false;
                foreach (var sample in frame)
                {
                    N.Check(ImmLiveDrawingEdits.GetDrawingInfo(owner.Doc, sample.Layer, sample.Drawing, revision, out var info));
                    if (info.StrokeCount == 0) continue;
                    if (strokes.Count == 0) { gamma = info.ColorSpace != 0; flipped = info.Flipped != 0; }
                    else if (gamma != (info.ColorSpace != 0) || flipped != (info.Flipped != 0))
                        throw new InvalidOperationException("Incompatible paint formats in one frame.");
                    width = Mathf.Max(width, info.BiggestStroke * sample.Scale);
                    for (int i = 0; i < info.StrokeCount; ++i)
                    {
                        N.Check(ImmLiveDrawingEdits.ReadStroke(owner.Doc, sample.Layer, sample.Drawing, revision, i,
                            out var stroke, out _));
                        strokes.Add(TransformStroke(stroke, sample.Transform, sample.Scale, sample.Opacity));
                    }
                }
                if (strokes.Count == 0) return owner.ReserveBlankDrawing();
                var result = strokes.ToArray();
                if (!ImmLiveDrawingEdits.FitsDrawingLimits(result))
                    throw new InvalidOperationException("Too much geometry in one baked frame.");
                return owner.CreatePaintDrawing(destination, result, width, gamma, flipped);
            }
        }
    }
}
