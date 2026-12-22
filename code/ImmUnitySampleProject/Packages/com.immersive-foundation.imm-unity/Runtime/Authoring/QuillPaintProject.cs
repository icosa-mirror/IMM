using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ImmPlayer.Exporter;
using SharpQuill;

namespace ImmPlayer.Authoring
{
    // Internal point-editing path. The graph owns the points. Keep only the
    // Quill properties that cannot be reconstructed from a published stroke.
    internal sealed class QuillPaintProject : IDisposable
    {
        private readonly Sequence _metadata;
        private readonly ImmAuthoringDocument _document;
        private readonly Dictionary<long, LayerPaint> _paints = new Dictionary<long, LayerPaint>();
        private readonly Dictionary<long, Stroke> _headers = new Dictionary<long, Stroke>();
        private readonly HashSet<long> _edited = new HashSet<long>();

        internal QuillPaintProject(string folder, ImmAuthoringOperationOptions options = null)
        {
            options = options ?? ImmAuthoringOperationOptions.Default;
            options.CancellationToken.ThrowIfCancellationRequested();
            var issues = new List<QuillToImmIssue>();
            _document = QuillToImmConverter.ReadDocument(folder, allowOmittedLayers: false,
                animated: true, includeProjectContent: true, options,
                issues, this, out _metadata);
            if (_document == null)
                throw new InvalidDataException(string.Join(", ", issues.Select(issue => issue.Message)));
            foreach (var stroke in _headers.Values)
                _metadata.LastStrokeId = Math.Max(_metadata.LastStrokeId, stroke.Id);
            if (_metadata.Gallery?.Pictures.Count > 0)
            {
                _document.Dispose();
                throw new NotSupportedException("Direct point editing does not yet support gallery pictures.");
            }
        }

        internal void RememberPaint(long id, LayerPaint layer) => _paints.Add(id, layer);

        internal void RememberStroke(long id, Stroke stroke)
        {
            _headers.Add(id, new Stroke
            {
                Id = stroke.Id, u2 = stroke.u2, u3 = stroke.u3, BoundingBox = stroke.BoundingBox,
                BrushType = stroke.BrushType, DisableRotationalOpacity = stroke.DisableRotationalOpacity
            });
        }

        internal ImmAuthoringSnapshot Capture()
        {
            var result = _document.CreateSnapshot();
            if (!result.Succeeded) throw new InvalidOperationException(result.Message);
            return result.Value;
        }

        // Restrict edits to point replacement until the project metadata can
        // follow structural operations such as split, reorder and duplicate.
        internal void ReplacePoints(long strokeId, IReadOnlyList<PaintPoint> points)
        {
            var header = _headers[strokeId];
            var result = _document.ReplaceStroke(strokeId, QuillToImmConverter.Brush(header.BrushType),
                header.DisableRotationalOpacity ? VisibilityType.Always : VisibilityType.FadePow2, points);
            if (!result.Succeeded) throw new InvalidOperationException(result.Message);
            _edited.Add(strokeId);
        }

        // The caller owns an empty staging directory. Materialize Quill vertices
        // only for the duration of this write, including always-visible tangents.
        internal void WriteToStage(string stage) => WriteToStage(stage, Capture(), false);

        internal void WriteToStage(string stage, ImmAuthoringSnapshot snapshot, bool refreshBounds)
        {
            if (Directory.EnumerateFileSystemEntries(stage).Any())
                throw new IOException("Choose an empty staging folder.");
            try
            {
                foreach (var layer in snapshot.Layers)
                    if (layer.Type == ImmAuthoringLayerType.Paint)
                        Populate(_paints[layer.Id], layer, refreshBounds);
                QuillSequenceWriter.Write(_metadata, stage);
            }
            finally
            {
                foreach (var paint in _paints.Values)
                    foreach (var drawing in paint.Drawings) drawing.Data = null;
            }
        }

        private void Populate(LayerPaint paint, ImmAuthoringLayerSnapshot layer, bool refreshBounds)
        {
            var drawings = layer.Drawings;
            var indices = new Dictionary<long, int>();
            for (int i = 0; i < drawings.Count; ++i) indices.Add(drawings[i].Id, i);
            paint.Frames = layer.FrameDrawingIds.Select(id => indices[id]).ToList();
            if (refreshBounds)
                paint.Drawings = drawings.Select(_ => new Drawing()).ToList();
            for (int index = 0; index < drawings.Count; ++index)
            {
                var drawing = paint.Drawings[index];
                drawing.Data = new DrawingData();
                var drawingBounds = new BoundingBox();
                drawingBounds.Reset();
                bool changed = refreshBounds;
                foreach (var source in drawings[index].Strokes)
                {
                    if (!_headers.TryGetValue(source.Id, out var header))
                    {
                        header = new Stroke { Id = checked(++_metadata.LastStrokeId) };
                        _headers.Add(source.Id, header);
                    }
                    var stroke = header.Clone();
                    stroke.BrushType = source.BrushSection switch
                    {
                        BrushSectionType.Segment => BrushType.Ribbon,
                        BrushSectionType.Circle => BrushType.Cylinder,
                        BrushSectionType.Ellipse => BrushType.Ellipse,
                        BrushSectionType.Square => BrushType.Cube,
                        _ => throw new NotSupportedException("Unsupported Quill brush shape.")
                    };
                    stroke.DisableRotationalOpacity = source.Visibility == VisibilityType.Always;
                    var bounds = new BoundingBox();
                    bounds.Reset();
                    bool edited = refreshBounds || _edited.Contains(source.Id);
                    foreach (var p in source.Points)
                    {
                        var position = Vector(p.Position);
                        if (edited) bounds.Expand(position);
                        stroke.Vertices.Add(new Vertex(position, Vector(p.Normal), Vector(p.Direction),
                            new Color(p.Color.r, p.Color.g, p.Color.b), p.Alpha, p.Width));
                    }
                    // BoundingBox is a struct. Mutating a copy returned by
                    // the property would leave stale bounds in the project.
                    if (edited) stroke.BoundingBox = bounds;
                    changed |= edited;
                    drawingBounds.Expand(stroke.BoundingBox);
                    drawing.Data.Strokes.Add(stroke);
                }
                if (changed) drawing.BoundingBox = drawing.Data.Strokes.Count == 0 ? new BoundingBox() : drawingBounds;
            }
        }

        private static Vector3 Vector(UnityEngine.Vector3 v) => new Vector3(v.x, v.y, v.z);

        // Retain the Quill headers for subsequent captures after ownership
        // of point storage has moved to the live document.
        internal void ReleaseManagedPoints() => _document.Dispose();
        public void Dispose() => ReleaseManagedPoints();
    }
}
