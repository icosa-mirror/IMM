using System;
using System.Collections.Generic;
using System.Linq;
using ImmPlayer.Exporter;
using UnityEngine;
using Live = ImmPlayer.Authoring.ImmLiveDrawingEdits;

namespace ImmPlayer.Authoring
{
    // One paint layer, with immutable drawing layout during point edits.
    // Keep the native document hidden until its initial batch is presented.
    internal sealed class QuillPaintBinding
    {
        private readonly QuillPaintProject _project;
        private readonly ImmPlayerManager _manager;
        private readonly uint[] _frames;
        private readonly ulong[] _handles;
        private ImmAuthoringSnapshot _layout;
        private int _layerId;
        private ulong _initialRevision;
        internal ImmDocument Document { get; }
        private int Id => Document.DocumentId;

        internal QuillPaintBinding(ImmPlayerManager manager, string path, QuillPaintProject project)
        {
            _manager = manager;
            _project = project;
            _layout = project.Capture();
            var layer = _layout.Layers.Single();
            var drawings = layer.Drawings;
            _handles = new ulong[drawings.Count];
            var indices = new Dictionary<long, uint>(drawings.Count);
            for (int i = 0; i < drawings.Count; ++i) indices.Add(drawings[i].Id, (uint)i);
            _frames = layer.FrameDrawingIds.Select(id => indices[id]).ToArray();
            Document = manager.CreateEditablePaint(path, _layout.FrameRate, layer.Properties.PaintMaxRepeatCount,
                (uint)drawings.Count, _frames, _layout.BackgroundColor);
        }

        private static void Check(int result)
        {
            if (result != 0) throw new InvalidOperationException($"Direct paint operation failed ({result}).");
        }

        // Called after normal document attachment. Use a single revision for
        // all drawings, including drawings referenced by multiple frames.
        internal void QueueInitialGeometry()
        {
            _layerId = Document.GetLayersManaged().Single(l => l.Type == ImmDocument.LayerType.Paint).Id;
            var drawings = _layout.Layers.Single().Drawings;
            bool queued = false;
            try
            {
                for (int i = 0; i < drawings.Count; ++i)
                {
                    Check(Live.GetDrawing(Id, _layerId, i, out _handles[i]));
                    var source = drawings[i].Strokes;
                    if (source.Count == 0) continue;
                    var strokes = new Live.Stroke[source.Count];
                    float scale = 0;
                    for (int s = 0; s < source.Count; ++s)
                    {
                        var stroke = source[s];
                        var points = stroke.CopyPoints();
                        scale = Mathf.Max(scale, PreparePoints(points));
                        strokes[s] = new Live.Stroke(stroke.BrushSection, stroke.Visibility, points);
                    }
                    Check(Live.SetDrawingGeometry(Id, _layerId, _handles[i], strokes, scale, _manager.UsesGammaPaint));
                    queued = true;
                }
                if (queued) Check(Live.Commit(Id, out _initialRevision));
            }
            catch
            {
                Live.DiscardPending(Id);
                throw;
            }
            // Native owns the copied points now. Retain IDs and metadata only.
            _layout = MapStrokes(_layout, (d, s, stroke) => Array.Empty<PaintPoint>());
            _project.ReleaseManagedPoints();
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
            var drawings = _layout.Layers.Single().Drawings;
            for (int i = 0; i < drawings.Count; ++i)
            {
                Check(Live.GetDrawing(Id, _layerId, i, out var drawing));
                Check(Live.GetDrawingInfo(Id, _layerId, drawing, revision, out var info));
                if (drawing != _handles[i] || info.StrokeCount != drawings[i].Strokes.Count)
                    throw new NotSupportedException("The drawing structure has changed.");
            }
            for (int i = 0; i < _frames.Length; ++i)
            {
                Check(Live.GetFrameDrawing(Id, _layerId, i, out var drawing));
                if (drawing != _handles[_frames[i]]) throw new NotSupportedException("The exposure map has changed.");
            }
            var snapshot = MapStrokes(_layout, (d, s, expected) =>
            {
                Check(Live.ReadStroke(Id, _layerId, _handles[d], revision, s, out var stroke, out _));
                if (stroke.Brush != expected.BrushSection || stroke.Visibility != expected.Visibility)
                    throw new NotSupportedException("The stroke type has changed.");
                return stroke.Points;
            });
            Check(Live.GetRevisions(Id, out var after));
            if (revision != after.Presented || revision != after.Requested)
                throw new InvalidOperationException("The paint document changed during capture.");
            return snapshot;
        }

        internal void WriteToStage(string stage, ulong revision)
            => _project.WriteToStage(stage, Capture(revision), true);

        private static ImmAuthoringSnapshot MapStrokes(ImmAuthoringSnapshot input,
            Func<int, int, ImmAuthoringStrokeSnapshot, PaintPoint[]> map)
        {
            var layer = input.Layers.Single();
            var drawings = layer.Drawings.Select((drawing, d) =>
                new ImmAuthoringDrawingSnapshot(drawing.Id, layer.Id, drawing.Strokes.Select((stroke, s) =>
                    new ImmAuthoringStrokeSnapshot(stroke.Id, drawing.Id, stroke.BrushSection, stroke.Visibility,
                        map(d, s, stroke))).ToArray())).ToArray();
            var copy = new ImmAuthoringLayerSnapshot(layer.Id, layer.ParentId, layer.Order, layer.Type, layer.Properties,
                layer.ChildIds.ToArray(), drawings, layer.Frames.Select(f => f.Id).ToArray(),
                layer.FrameDrawingIds.ToArray(), layer.AnimationKeys.ToArray());
            return new ImmAuthoringSnapshot(input.DocumentId, input.Revision, input.SequenceType, input.FrameRate,
                input.BackgroundColor, input.Requirements, input.RootLayerIds.ToArray(), new[] { copy },
                input.RootProperties, input.RootAnimationKeys.ToArray());
        }
    }
}
