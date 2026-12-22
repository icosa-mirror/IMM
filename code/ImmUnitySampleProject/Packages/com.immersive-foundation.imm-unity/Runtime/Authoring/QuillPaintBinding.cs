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
    public sealed class QuillPaintBinding
    {
        private readonly QuillPaintProject _project;
        private readonly ImmPlayerManager _manager;
        private readonly Dictionary<int, SharpQuill.Layer> _layers = new Dictionary<int, SharpQuill.Layer>();
        private ImmAuthoringSnapshot _layout;
        private ulong _initialRevision;
        public ImmDocument Document { get; }
        private int Id => Document.DocumentId;

        public QuillPaintBinding(ImmPlayerManager manager, string path, QuillPaintProject project)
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
        public void QueueInitialGeometry()
        {
            var native = Document.GetLayersManaged();
            var layers = _layout.Layers;
            if (native.Length != layers.Count + 1)
                throw new InvalidOperationException("Native project hierarchy does not match source.");
            bool queued = false;
            _layers.Add(native[0].Id, _project.Metadata.RootLayer);
            try
            {
                for (int layerIndex = 0; layerIndex < layers.Count; ++layerIndex)
                {
                    var layer = layers[layerIndex];
                    int id = native[layerIndex + 1].Id;
                    _layers.Add(id, _project.SourceLayer(layer.Id));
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
            _layout = null;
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

        public bool IsPresented()
        {
            if (_initialRevision == 0) return true;
            Check(Live.GetCommitStatus(Id, _initialRevision, out var status));
            if (status.State == Live.CommitState.Rejected)
                throw new InvalidOperationException("The native player rejected initial paint geometry.");
            return status.State == Live.CommitState.Presented;
        }

        // Zero denotes an untagged legacy stroke. The high half is reserved
        // for newly authored strokes and never becomes the on-disk Quill ID.
        private uint _nextId = 0x80000000;
        public Live.Stroke NewStroke(Live.Stroke source)
        {
            uint id = checked(_nextId++);
            _project.CopyHeader(source.SourceId, id);
            return new Live.Stroke(source.Brush, source.Visibility, source.Points, id);
        }

        public void WriteToStage(string stage, ulong revision, Action<int, SharpQuill.Layer> captureLayer,
            Color background)
        {
            if (_layout != null || !IsPresented()) throw new InvalidOperationException("Project is still loading.");
            if (System.IO.Directory.EnumerateFileSystemEntries(stage).Any())
                throw new System.IO.IOException("Choose an empty staging folder.");
            CheckRevision(revision);
            var native = Document.GetLayersManaged();
            var sequence = _project.Metadata;
            if (native.Length == 0 || native[0].Type != ImmDocument.LayerType.Group)
                throw new InvalidOperationException("Missing project root.");
            var active = new Dictionary<int, SharpQuill.Layer>();
            var ids = new HashSet<uint>();
            try
            {
                sequence.BackgroundColor = new SharpQuill.Color(background.r, background.g, background.b);
                foreach (var info in native)
                {
                    if (!_layers.TryGetValue(info.Id, out var layer))
                    {
                        layer = info.Type switch
                        {
                            ImmDocument.LayerType.Group => new SharpQuill.LayerGroup(),
                            ImmDocument.LayerType.Paint => new SharpQuill.LayerPaint(),
                            _ => throw new NotSupportedException($"Cannot write a {info.Type} layer to this project.")
                        };
                        _layers.Add(info.Id, layer);
                    }
                    active.Add(info.Id, layer);
                    if (layer is SharpQuill.LayerGroup group) group.Children.Clear();
                    if (info.Id != native[0].Id)
                    {
                        if (!active.TryGetValue(info.ParentId, out var parent) || !(parent is SharpQuill.LayerGroup owner))
                            throw new InvalidOperationException("Invalid project parent.");
                        owner.Children.Add(layer);
                    }
                    captureLayer(info.Id, layer);
                    if (layer is SharpQuill.LayerPaint paint) ReadPaint(info, paint, revision, ids);
                }
                CheckRevision(revision);
                SharpQuill.QuillSequenceWriter.Write(sequence, stage);
            }
            finally
            {
                foreach (var paint in active.Values.OfType<SharpQuill.LayerPaint>())
                    foreach (var drawing in paint.Drawings) drawing.Data = null;
            }
        }

        private void CheckRevision(ulong revision)
        {
            Check(Live.GetRevisions(Id, out var current));
            if (revision != current.Presented || revision != current.Requested)
                throw new InvalidOperationException("Wait for the pending paint edit before saving.");
        }

        private void ReadPaint(ImmDocument.LayerInfo info, SharpQuill.LayerPaint paint,
            ulong revision, HashSet<uint> ids)
        {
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
                drawings[i] = new ImmAuthoringDrawingSnapshot((long)drawing, info.Id, strokes);
            }
            for (int i = 0; i < frames.Length; ++i)
            {
                Check(Live.GetFrameDrawing(Id, info.Id, i, out var drawing));
                frames[i] = (long)drawing;
            }
            _project.Populate(paint, drawings, frames, true);
        }
    }
}
