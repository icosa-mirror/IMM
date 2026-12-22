using System;
using System.Collections.Generic;
using System.Linq;
using ImmPlayer.Exporter;
using UnityEngine;
using Live = ImmPlayer.Authoring.ImmLiveDrawingEdits;

namespace ImmPlayer.Authoring
{
    // The authoring graph and native document use the same preorder.
    // Keep the native document hidden until its initial batch is presented.
    internal sealed class QuillPaintBinding
    {
        private readonly QuillPaintProject _project;
        private readonly ImmPlayerManager _manager;
        private readonly Dictionary<long, int> _layerIds = new Dictionary<long, int>();
        private ImmAuthoringSnapshot _layout;
        private ulong _initialRevision;
        internal ImmDocument Document { get; }
        private int Id => Document.DocumentId;

        internal QuillPaintBinding(ImmPlayerManager manager, string path, QuillPaintProject project)
        {
            _manager = manager;
            _project = project;
            _layout = project.Capture();
            Document = manager.CreateEditableProject(path, _layout);
        }

        private static void Check(int result)
        {
            if (result != 0) throw new InvalidOperationException($"Direct paint operation failed ({result}).");
        }

        // Called after normal document attachment. Use a single revision for
        // all drawings, including drawings referenced by multiple frames.
        internal void QueueInitialGeometry()
        {
            var native = Document.GetLayersManaged();
            var layers = _layout.Layers;
            if (native.Length != layers.Count + 1)
                throw new InvalidOperationException("Native project hierarchy does not match source.");
            bool queued = false;
            try
            {
                for (int layerIndex = 0; layerIndex < layers.Count; ++layerIndex)
                {
                    var layer = layers[layerIndex];
                    int id = native[layerIndex + 1].Id;
                    _layerIds.Add(layer.Id, id);
                    if (layer.Type != ImmAuthoringLayerType.Paint) continue;
                    if (native[layerIndex + 1].Type != ImmDocument.LayerType.Paint)
                        throw new InvalidOperationException("Expected a paint layer at the source index.");
                    queued |= QueueDrawings(id, layer.Drawings);
                }
                if (queued) Check(Live.Commit(Id, out _initialRevision));
            }
            catch
            {
                Live.DiscardPending(Id);
                throw;
            }
            // Native owns the copied points now. Retain IDs and metadata only.
            _layout = WithLayers(_layout, layers.Select(layer => layer.Type == ImmAuthoringLayerType.Paint
                ? WithDrawings(layer, Array.Empty<ImmAuthoringDrawingSnapshot>(), Array.Empty<long>())
                : layer).ToArray());
            _project.ReleaseManagedPoints();
        }

        private bool QueueDrawings(int layer, IReadOnlyList<ImmAuthoringDrawingSnapshot> drawings)
        {
            bool queued = false;
            for (int i = 0; i < drawings.Count; ++i)
            {
                Check(Live.GetDrawing(Id, layer, i, out var handle));
                var source = drawings[i].Strokes;
                if (source.Count == 0) continue;
                var strokes = new Live.Stroke[source.Count];
                float scale = 0;
                for (int s = 0; s < source.Count; ++s)
                {
                    var stroke = source[s];
                    var points = stroke.CopyPoints();
                    scale = Mathf.Max(scale, PreparePoints(points));
                    strokes[s] = new Live.Stroke(stroke.BrushSection, stroke.Visibility, points, checked((uint)stroke.Id));
                }
                Check(Live.SetDrawingGeometry(Id, layer, handle, strokes, scale, _manager.UsesGammaPaint));
                queued = true;
            }
            return queued;
        }

        // Mirrors the exporter's width-expanded bounds. Quill has no stored
        // point length or time, so derive both on the temporary transfer array.
        private static float PreparePoints(PaintPoint[] points)
        {
            if (points.Length < 2) throw new NotSupportedException("A stroke needs at least two points.");
            Vector3 min = points[0].Position, max = min;
            float length = 0;
            for (int i = 0; i < points.Length; ++i)
            {
                var p = points[i].Position;
                var extent = Vector3.one * points[i].Width;
                min = Vector3.Min(min, p - extent);
                max = Vector3.Max(max, p + extent);
                if (i > 0) length += (p - points[i - 1].Position).magnitude;
                points[i].Length = length;
                points[i].Time = 0.5f * ((float)i / points.Length);
            }
            var size = max - min;
            return Mathf.Max(size.x, Mathf.Max(size.y, size.z));
        }

        internal bool IsPresented()
        {
            if (_initialRevision == 0) return true;
            Check(Live.GetCommitStatus(Id, _initialRevision, out var status));
            if (status.State == Live.CommitState.Rejected)
                throw new InvalidOperationException("The native player rejected initial paint geometry.");
            return status.State == Live.CommitState.Presented;
        }

        internal ImmAuthoringSnapshot Capture(ulong revision)
        {
            Check(Live.GetRevisions(Id, out var current));
            if (revision != current.Presented || revision != current.Requested)
                throw new InvalidOperationException("Wait for the pending paint edit before saving.");
            var native = Document.GetLayersManaged();
            if (native.Length != _layout.Layers.Count + 1)
                throw new NotSupportedException("Layer hierarchy changed during point editing.");
            var ids = new HashSet<uint>();
            var layers = _layout.Layers.Select((layer, index) =>
            {
                var info = native[index + 1];
                if (_layerIds[layer.Id] != info.Id)
                    throw new NotSupportedException("Layer order changed during point editing.");
                if (layer.Type != ImmAuthoringLayerType.Paint) return layer;
                var drawings = new ImmAuthoringDrawingSnapshot[info.PaintNumDrawings];
                var frames = new long[info.PaintNumFrames];
                for (int i = 0; i < drawings.Length; ++i)
                {
                    Check(Live.GetDrawing(Id, info.Id, i, out var drawing));
                    Check(Live.GetDrawingInfo(Id, info.Id, drawing, revision, out var data));
                    var strokes = new ImmAuthoringStrokeSnapshot[data.StrokeCount];
                    for (int s = 0; s < strokes.Length; ++s)
                    {
                        Check(Live.ReadStroke(Id, info.Id, drawing, revision, s, out var stroke, out _));
                        if (stroke.SourceId == 0 || !ids.Add(stroke.SourceId))
                            throw new InvalidOperationException("A project stroke is missing a unique source ID.");
                        strokes[s] = new ImmAuthoringStrokeSnapshot(stroke.SourceId, (long)drawing,
                            stroke.Brush, stroke.Visibility, stroke.Points);
                    }
                    drawings[i] = new ImmAuthoringDrawingSnapshot((long)drawing, layer.Id, strokes);
                }
                for (int i = 0; i < frames.Length; ++i)
                {
                    Check(Live.GetFrameDrawing(Id, info.Id, i, out var drawing));
                    frames[i] = (long)drawing;
                }
                return WithDrawings(layer, drawings, frames);
            }).ToArray();
            Check(Live.GetRevisions(Id, out var after));
            if (revision != after.Presented || revision != after.Requested)
                throw new InvalidOperationException("The paint document changed during capture.");
            return WithLayers(_layout, layers);
        }

        internal void WriteToStage(string stage, ulong revision)
            => _project.WriteToStage(stage, Capture(revision), true);

        private static ImmAuthoringLayerSnapshot WithDrawings(ImmAuthoringLayerSnapshot layer,
            ImmAuthoringDrawingSnapshot[] drawings, long[] frames) =>
            new ImmAuthoringLayerSnapshot(layer.Id, layer.ParentId, layer.Order, layer.Type, layer.Properties,
                layer.ChildIds.ToArray(), drawings, Enumerable.Range(1, frames.Length).Select(i => (long)i).ToArray(),
                frames, layer.AnimationKeys.ToArray());

        private static ImmAuthoringSnapshot WithLayers(ImmAuthoringSnapshot input, ImmAuthoringLayerSnapshot[] layers)
            => new ImmAuthoringSnapshot(input.DocumentId, input.Revision, input.SequenceType, input.FrameRate,
                input.BackgroundColor, input.Requirements, input.RootLayerIds.ToArray(), layers,
                input.RootProperties, input.RootAnimationKeys.ToArray());
    }
}
