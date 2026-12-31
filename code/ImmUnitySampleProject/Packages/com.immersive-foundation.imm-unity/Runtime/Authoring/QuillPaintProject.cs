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
    public sealed class QuillPaintProject : IDisposable
    {
        // Scalar float conversions can flush subnormal components in Unity.
        // Both vectors are sequential triples of single-precision coordinates.
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Explicit)]
        internal struct ProjectVector
        {
            [System.Runtime.InteropServices.FieldOffset(0)] public Vector3 Quill;
            [System.Runtime.InteropServices.FieldOffset(0)] public UnityEngine.Vector3 Unity;
        }

        private readonly Sequence _metadata;
        private readonly ImmAuthoringDocument _document;
        private readonly Dictionary<long, Layer> _layers = new Dictionary<long, Layer>();
        private long _loadedPointCount;
        private readonly Dictionary<long, Stroke> _headers = new Dictionary<long, Stroke>();
        private readonly HashSet<long> _edited = new HashSet<long>();
        private uint _highestStrokeId;
        internal LayerCamera SelectedCamera { get; private set; }
        public const string CameraEditsFile = QuillCameraEdits.FileName;
        public const string LayerEditsFile = QuillLayerEdits.FileName;
        public bool StaleCameraEdits { get; private set; }
        public bool StaleLayerEdits { get; private set; }
        private QuillLayerEdits _layerEdits;
        internal QuillCameraEdits CameraEdits { get; private set; }
        internal float CameraAspect
        {
            get
            {
                var size = _metadata.CameraResolution;
                if (size.Width <= 0 || size.Height <= 0)
                    throw new InvalidDataException("Invalid project camera resolution.");
                return (float)size.Width / size.Height;
            }
        }

        internal void SetCameraAspect(float aspect)
        {
            if (aspect == CameraAspect) return;
            // Keep the output height when the selected aspect changes.
            var size = _metadata.CameraResolution;
            int width = checked((int)Math.Round(size.Height * (double)aspect));
            if (width < 1) throw new InvalidDataException("Invalid camera aspect.");
            _metadata.CameraResolution = new Size(width, size.Height);
        }

        // An imported IMM already has a live graph. Only the write-side
        // metadata is needed, and IDs are allocated on the first save.
        internal QuillPaintProject(uint importedRate)
        {
            _metadata = new Sequence
            {
                RootLayer = new LayerGroup("Root"),
                Framerate = importedRate == 0 ? 24 : checked((int)importedRate)
            };
        }

        public static QuillPaintProject CreateBlank(int frameRate, UnityEngine.Color background)
            => new QuillPaintProject(frameRate, background);

        private QuillPaintProject(int frameRate, UnityEngine.Color background)
        {
            _metadata = Sequence.CreateDefault();
            _metadata.Framerate = frameRate;
            _metadata.BackgroundColor = new Color(background.r, background.g, background.b);
            var root = _metadata.RootLayer;
            var view = (LayerViewpoint)root.Children[0];
            view.Name = "Initial viewpoint";
            _metadata.DefaultViewpoint = $"{root.Name}/{view.Name}";
            var paint = new LayerPaint("Paint", true) { Framerate = frameRate, MaxRepeatCount = 1 };
            root.Children.Add(paint);
            _document = Require(ImmAuthoringDocument.Create(ExportSequenceType.Animated, checked((uint)frameRate), background));
            try
            {
                var group = ImmAuthoringLayerProperties.Default(root.Name);
                group.IsTimeline = root.Animation.Timeline;
                group.DurationTicks = (long)root.Animation.Duration;
                var configured = _document.SetRootProperties(group);
                if (!configured.Succeeded) throw new InvalidOperationException(configured.Message);
                var home = ImmAuthoringLayerProperties.Default(view.Name);
                home.SpawnAreaIsDefault = true;
                home.SpawnAreaFloorLevel = true;
                home.SpawnAreaVolumeOffset = new UnityEngine.Vector3(view.Sphere.X, view.Sphere.Y, view.Sphere.Z);
                home.SpawnAreaVolumeExtent = new UnityEngine.Vector3(view.Sphere.W, view.Sphere.W, view.Sphere.W);
                home.SpawnAreaAllowTranslationX = view.AllowTranslationX;
                home.SpawnAreaAllowTranslationY = view.AllowTranslationY;
                home.SpawnAreaAllowTranslationZ = view.AllowTranslationZ;
                long viewpoint = Require(_document.CreateSpawnAreaLayer(0, home));
                RememberLayer(viewpoint, view);
                long layer = Require(_document.CreatePaintLayer(0, ImmAuthoringLayerProperties.Default(paint.Name)));
                RememberLayer(layer, paint);
                // A seek clears evaluated visibility before replaying the keys.
                // Carry the blank Quill layers' defaults into the editable timeline.
                foreach (long id in new[] { viewpoint, layer })
                {
                    Require(_document.CreateAnimationKey(id, ImmAuthoringAnimationProperty.Visibility, 0,
                        ImmAuthoringAnimationValue.FromBool(true), ImmAuthoringInterpolation.None));
                    Require(_document.CreateAnimationKey(id, ImmAuthoringAnimationProperty.Offset, 0,
                        ImmAuthoringAnimationValue.FromUInt(0), ImmAuthoringInterpolation.None));
                }
                var frame = _document.AppendFrame(layer, Require(_document.CreateDrawing(layer)));
                if (!frame.Succeeded) throw new InvalidOperationException(frame.Message);
            }
            catch { _document.Dispose(); throw; }

            static T Require<T>(ImmAuthoringResult<T> result) => result.Succeeded ? result.Value :
                throw new InvalidOperationException(result.Message);
        }

        // Live paint timing requires an integral number of ticks per frame.
        // Older projects can use other rates. Resolve only the playback rate.
        internal static int PlaybackRate(int authored)
        {
            if (authored <= 0) throw new InvalidDataException($"Invalid project frame rate {authored}.");
            if (authored <= 504 && ExportLayerTiming.TicksPerSecond % authored == 0) return authored;
            // Halfway between supported rates, Quill plays the faster one
            // (e.g. legacy 11 and 13 fps layers use 12 and 14 fps).
            int closest = 1;
            for (int rate = 2; rate <= 504; ++rate)
                if (ExportLayerTiming.TicksPerSecond % rate == 0 &&
                    Math.Abs(authored - rate) <= Math.Abs(authored - closest))
                    closest = rate;
            return closest;
        }

        public QuillPaintProject(string folder, ImmAuthoringOperationOptions options = null)
            : this(folder, options, false, out var issues)
        {
            if (_document == null)
                throw new InvalidDataException(string.Join(", ", issues.Select(issue => issue.Message)));
        }

        /// <summary>Open a private working copy and append a Quill project as one root child.
        /// Neither input folder is modified. Only a complete merged document is returned.</summary>
        public static QuillPaintProject OpenWithImport(string currentFolder, string importFolder,
            ImmAuthoringOperationOptions options = null)
        {
            options = options ?? ImmAuthoringOperationOptions.Default;
            long Bytes(string folder) => new FileInfo(Path.Combine(folder, "Quill.json")).Length +
                new FileInfo(Path.Combine(folder, "Quill.qbin")).Length;
            if (Bytes(currentFolder) + Bytes(importFolder) > options.Limits.MaxInputBytes)
                throw new InvalidDataException($"Combined projects exceed the input limit ({options.Limits.MaxInputBytes:N0} bytes).");
            var project = new QuillPaintProject(currentFolder, options);
            try
            {
                options.CancellationToken.ThrowIfCancellationRequested();
                int cameras = project._layers.Values.Count(layer => layer is LayerCamera);
                QuillToImmConverter.AppendProject(project._document, project, importFolder, options,
                    project._headers.Count, project._loadedPointCount);
                int added = project._layers.Values.Count(layer => layer is LayerCamera) - cameras;
                if (added > 0 && project.CameraEdits != null)
                {
                    var edits = project.CameraEdits;
                    project.CameraEdits = new QuillCameraEdits(
                        edits.Aspects.Concat(Enumerable.Repeat(project.CameraAspect, added)).ToArray(), edits.Cuts);
                }
                return project;
            }
            catch
            {
                project.Dispose();
                throw;
            }
        }

        // Keep diagnostics available to the file picker. Only an explicit
        // retry may omit unsupported layers, and must save to a new folder.
        public static QuillPaintProject OpenForEditing(string folder, ImmAuthoringOperationOptions options,
            bool allowOmittedLayers, out IReadOnlyList<QuillToImmIssue> issues)
        {
            var project = new QuillPaintProject(folder, options, allowOmittedLayers, out var diagnostics);
            issues = diagnostics;
            return project._document == null ? null : project;
        }

        private QuillPaintProject(string folder, ImmAuthoringOperationOptions options,
            bool allowOmittedLayers, out List<QuillToImmIssue> issues)
        {
            options = options ?? ImmAuthoringOperationOptions.Default;
            options.CancellationToken.ThrowIfCancellationRequested();
            issues = new List<QuillToImmIssue>();
            _document = QuillToImmConverter.ReadDocument(folder, allowOmittedLayers,
                animated: true, includeProjectContent: true, options,
                issues, this, out _metadata);
            if (_document == null) return;
            _highestStrokeId = Math.Max(_highestStrokeId, _metadata.LastStrokeId);
            // Companion layer indices refer to the complete project.
            if (issues.Any(i => i.Code == "OmittedLayer")) return;
            try
            {
                ReadCameraSettings(folder);
                if (File.Exists(Path.Combine(folder, LayerEditsFile)))
                {
                    _layerEdits = QuillLayerEdits.Read(folder, _metadata.RootLayer, _layers, _document);
                    StaleLayerEdits = _layerEdits == null;
                }
            }
            catch { _document.Dispose(); throw; }
        }

        private void ReadCameraSettings(string folder)
        {
            int cameraCount = _layers.Values.Count(l => l is LayerCamera);
            CameraEdits = QuillCameraEdits.Read(folder, cameraCount);
            StaleCameraEdits = CameraEdits == null && File.Exists(Path.Combine(folder, CameraEditsFile));
            if (cameraCount != 0)
            {
                string state = Path.Combine(folder, "State.json");
                string selected = File.Exists(state)
                    ? (string)Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(state))["Quill"]?["CameraLayer"] : null;
                SelectedCamera = FindCamera(_metadata.RootLayer, selected?.TrimStart('/'));
            }
        }

        private static LayerCamera FindCamera(Layer layer, string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            if (layer is LayerCamera camera && layer.Name == path) return camera;
            if (!(layer is LayerGroup group) || !path.StartsWith($"{layer.Name}/", StringComparison.Ordinal)) return null;
            string tail = path.Substring(layer.Name.Length + 1);
            return group.Children.Select(child => FindCamera(child, tail)).FirstOrDefault(c => c != null);
        }

        internal void RememberLayer(long id, Layer layer) => _layers.Add(id, layer);
        internal Layer SourceLayer(long id) => _layers[id];
        internal Sequence Metadata => _metadata;

        // Some projects store zero even when the drawing already has IDs.
        // Preserve that header until allocating a new ID.
        internal uint AllocateId() => _metadata.LastStrokeId = checked(++_highestStrokeId);

        internal void CopyHeader(uint source, uint target)
        {
            if (!_headers.TryGetValue(source, out var original)) return;
            var copy = original.Clone();
            copy.Id = AllocateId();
            _headers.Add(target, copy);
        }

        internal void RememberStroke(long id, Stroke stroke)
        {
            _highestStrokeId = Math.Max(_highestStrokeId, stroke.Id);
            _loadedPointCount += stroke.Vertices.Count;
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

        // Pre-handoff edits use the same point storage as the converter.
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
                var sources = new Dictionary<LayerPaint, IReadOnlyList<ImmAuthoringDrawingSnapshot>>();
                foreach (var layer in snapshot.Layers)
                {
                    if (layer.Type == ImmAuthoringLayerType.Paint)
                    {
                        var paint = (LayerPaint)_layers[layer.Id];
                        sources.Add(paint, layer.Drawings);
                        SetExposures(paint, layer.Drawings.Select(d => d.Id).ToArray(), layer.FrameDrawingIds, refreshBounds);
                    }
                    else if (_layers[layer.Id] is LayerPicture picture)
                        picture.Data.Pixels = layer.Properties.PictureImage.CopyData();
                    else if (_layers[layer.Id] is LayerSound sound)
                    {
                        var pcm = layer.Properties.SoundAudio;
                        sound.Data = QBinReader.WrapPcm16(pcm.SampleRate, pcm.Channels, pcm.CopyData());
                    }
                }
                QuillSequenceWriter.Write(_metadata, stage, (paint, i) =>
                    PopulateDrawing(paint.Drawings[i], sources[paint][i], refreshBounds));
                CameraEdits?.Write(stage, CameraAspect);
                _layerEdits?.Write(stage, _metadata.RootLayer);
            }
            finally
            {
                foreach (var image in _layers.Values.OfType<LayerPicture>()) image.Data.Pixels = null;
                foreach (var sound in _layers.Values.OfType<LayerSound>()) sound.Data = null;
            }
        }

        internal static void SetExposures(LayerPaint paint, IReadOnlyList<long> drawings,
            IReadOnlyList<long> frames, bool rebuild)
        {
            var indices = new Dictionary<long, int>();
            for (int i = 0; i < drawings.Count; ++i) indices.Add(drawings[i], i);
            paint.Frames = frames.Select(id => indices[id]).ToList();
            if (rebuild) paint.Drawings = drawings.Select(_ => new Drawing()).ToList();
            if (paint.Drawings.Count != drawings.Count) throw new InvalidDataException("Drawing table changed.");
        }

        internal void PopulateDrawing(Drawing drawing, ImmAuthoringDrawingSnapshot snapshot, bool refreshBounds)
        {
            drawing.Data = new DrawingData();
            var drawingBounds = new BoundingBox();
            drawingBounds.Reset();
            bool changed = refreshBounds;
            foreach (var source in snapshot.Strokes)
            {
                if (!_headers.TryGetValue(source.Id, out var header))
                {
                    header = new Stroke { Id = AllocateId() };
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
                    if (edited)
                    {
                        float radius = p.Width;
                        bounds.Expand(new Vector3(position.X - radius, position.Y - radius, position.Z - radius));
                        bounds.Expand(new Vector3(position.X + radius, position.Y + radius, position.Z + radius));
                    }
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

        private static Vector3 Vector(UnityEngine.Vector3 v) => new ProjectVector { Unity = v }.Quill;

        // Retain the Quill headers for subsequent captures after ownership
        // of point storage has moved to the live document.
        internal void ReleaseManagedPoints()
        {
            _document?.Dispose();
            foreach (var model in _layers.Values.OfType<LayerModel>()) model.MeshData = null;
        }
        public void Dispose() => ReleaseManagedPoints();
    }
}
