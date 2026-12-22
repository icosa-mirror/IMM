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
        // Live handles survive exposure reordering. Source drawing data is streamed
        // separately and released by the writer after each drawing.
        private readonly Dictionary<(int layer, ulong handle), SharpQuill.Drawing> _drawingHeaders =
            new Dictionary<(int, ulong), SharpQuill.Drawing>();
        private ImmAuthoringSnapshot _layout;
        private ulong _initialRevision;
        private int _initialView;
        private readonly List<int> _rateLayers = new List<int>();
        private readonly List<uint> _rates = new List<uint>();
        private bool _camerasPending;
        public string SelectedCameraPath { get; private set; }
        public ImmDocument Document { get; }

        // Project export bounds are in 12,600 Hz timeline ticks, independent
        // of the selected paint layer's frame rate and the playback loop.
        public (int Start, int End) ExportRange
        {
            get => (_project.Metadata.ExportStart, _project.Metadata.ExportEnd);
            set
            {
                if (value.Start < 0 || value.End < value.Start)
                    throw new ArgumentOutOfRangeException(nameof(value));
                _project.Metadata.ExportStart = value.Start;
                _project.Metadata.ExportEnd = value.End;
            }
        }
        private int Id => Document.DocumentId;

        public QuillPaintBinding(ImmPlayerManager manager, string path, QuillPaintProject project)
        {
            _manager = manager;
            _project = project;
            _layout = project.Capture();
            Document = manager.CreateEditableProject(path, _layout, project);
        }

        public QuillPaintBinding(ImmPlayerManager manager, ImmDocument imported)
        {
            _manager = manager;
            Document = imported;
            Check(Live.AdoptProjectPaint(Id, out uint frameRate));
            _project = new QuillPaintProject(frameRate);
            _initialView = -1;
            _layers.Add(Document.GetLayersManaged()[0].Id, _project.Metadata.RootLayer);
        }

        private static void Check(int result)
        {
            if (result != 0) throw new InvalidOperationException($"Direct paint operation failed ({result}).");
        }

        // Called after normal document attachment. Use a single revision for
        // all drawings, including drawings referenced by multiple frames.
        public void QueueInitialGeometry(Action<int, SharpQuill.Layer> restoreLayer = null)
        {
            var native = Document.GetLayersManaged();
            var layers = _layout.Layers;
            if (native.Length != layers.Count + 1)
                throw new InvalidOperationException("Native project hierarchy does not match source.");
            bool queued = false;
            _layers.Add(native[0].Id, _project.Metadata.RootLayer);
            restoreLayer?.Invoke(native[0].Id, _project.Metadata.RootLayer);
            _initialView = Live.GetSpawnAreaLayerId(Id, -1);
            try
            {
                for (int layerIndex = 0; layerIndex < layers.Count; ++layerIndex)
                {
                    var layer = layers[layerIndex];
                    int id = native[layerIndex + 1].Id;
                    var source = _project.SourceLayer(layer.Id);
                    _layers.Add(id, source);
                    restoreLayer?.Invoke(id, source);
                    if (source is SharpQuill.LayerCamera) _camerasPending = true;
                    if (layer.Type != ImmAuthoringLayerType.Paint) continue;
                    if (native[layerIndex + 1].Type != ImmDocument.LayerType.Paint)
                        throw new InvalidOperationException("Expected a paint layer at the source index.");
                    var paint = (SharpQuill.LayerPaint)source;
                    int rate = QuillPaintProject.PlaybackRate(paint.Framerate);
                    if (rate != _layout.FrameRate)
                    {
                        _rateLayers.Add(id);
                        _rates.Add((uint)rate);
                    }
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
                var headers = ((SharpQuill.LayerPaint)_layers[layer]).Drawings;
                if (i < headers.Count) _drawingHeaders.Add((layer, handle), headers[i]);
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

        public bool TryFinishLoading()
        {
            if (!IsPresented()) return false;
            // Layout creation supplies the sequence rate to every drawing. The
            // property queue requires a separate commit after geometry settles.
            if (_rateLayers.Count != 0)
            {
                try
                {
                    Check(Live.ImmAuthoring_PaintSetFrameRates(Id, _rateLayers.ToArray(), _rates.ToArray(),
                        (uint)_rates.Count));
                    Check(Live.Commit(Id, out _initialRevision));
                    _rateLayers.Clear();
                    _rates.Clear();
                    return false;
                }
                catch
                {
                    Live.DiscardPending(Id);
                    throw;
                }
            }
            if (!_camerasPending) return true;
            var edits = _project.CameraEdits;
            var lenses = Document.GetLayersManaged().Where(info => _layers[info.Id] is SharpQuill.LayerCamera)
                .Select((info, index) => new ImmCameraLens { Layer = info.Id,
                    VerticalFovDegrees = ((SharpQuill.LayerCamera)_layers[info.Id]).FOV,
                    Aspect = edits?.Aspects[index] ?? _project.CameraAspect }).ToArray();
            var cuts = edits == null ? Array.Empty<ImmCameraCut>() :
                Array.ConvertAll(edits.Cuts, cut => new ImmCameraCut { Tick = cut.Tick, Layer = lenses[cut.Camera].Layer });
            int first = Array.FindIndex(lenses, lens => _layers[lens.Layer] == _project.SelectedCamera);
            try
            {
                Check(Live.SetCameraTrack(Id, lenses[Math.Max(0, first)].Layer, lenses, cuts));
                Check(Live.Commit(Id, out _initialRevision));
                _camerasPending = false;
                return false;
            }
            catch
            {
                Live.DiscardPending(Id);
                throw;
            }
        }

        private bool IsPresented()
        {
            if (_initialRevision == 0) return true;
            Check(Live.GetCommitStatus(Id, _initialRevision, out var status));
            if (status.State == Live.CommitState.Rejected)
                throw new InvalidOperationException("The native player rejected project initialization.");
            if (status.State != Live.CommitState.Presented) return false;
            // Native status history retains only the most recent 64 commits.
            // Once presented, initialization must never gate later saves.
            _initialRevision = 0;
            return true;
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

        public int PublishImm(ulong revision, string path, bool cameras, bool models)
        {
            var excluded = _layers.Where(p => p.Value is SharpQuill.LayerViewpoint view && !view.Exporting)
                .Select(p => p.Key).ToArray();
            return Live.SaveCopy(Id, revision, path, (cameras ? 1u : 0u) | (models ? 2u : 0u), excluded);
        }

        public void WriteToStage(string stage, ulong revision, Action<int, SharpQuill.Layer> captureLayer,
            Color background, QuillLayerEdits supplemental = null)
        {
            if (_layout != null || !IsPresented()) throw new InvalidOperationException("Project is still loading.");
            if (System.IO.Directory.EnumerateFileSystemEntries(stage).Any())
                throw new System.IO.IOException("Choose an empty staging folder.");
            CheckRevision(revision);
            var native = Document.GetLayersManaged();
            var sequence = _project.Metadata;
            if (native.Length == 0 || native[0].Type != ImmDocument.LayerType.Group)
                throw new InvalidOperationException("Missing project root.");
            if (!Document.TryGetCameraTrack(out int firstCamera, out var lenses, out var cuts))
                throw new InvalidOperationException("Unable to read the current camera track.");
            var cameras = lenses.ToDictionary(lens => lens.Layer);
            SelectedCameraPath = _layers.Values.Any(layer => layer is SharpQuill.LayerCamera) ? "" : null;
            QuillCameraEdits cameraEdits = null;
            if (lenses.Length > 0)
            {
                float aspect = cameras[firstCamera].Aspect;
                _project.SetCameraAspect(aspect);
                var ordered = native.Where(info => cameras.ContainsKey(info.Id)).Select(info => cameras[info.Id]).ToArray();
                var indices = ordered.Select((lens, i) => (lens.Layer, i)).ToDictionary(pair => pair.Layer, pair => pair.i);
                cameraEdits = new QuillCameraEdits(Array.ConvertAll(ordered, lens => lens.Aspect),
                    Array.ConvertAll(cuts, cut => (cut.Tick, indices[cut.Layer])));
            }
            supplemental ??= new QuillLayerEdits();
            var active = new Dictionary<int, SharpQuill.Layer>();
            int initial = Live.GetSpawnAreaLayerId(Id, -1);
            var views = new Dictionary<int, int>();
            for (int i = 0, count = Document.GetSpawnAreaCount(); i < count; ++i)
                views.Add(Live.GetSpawnAreaLayerId(Id, i), i);
            var paths = new Dictionary<int, string>();
            var cameraPaths = new Dictionary<int, string>();
            var inheritedCameras = new List<int>();
            var ids = new HashSet<uint>();
            var sources = new Dictionary<SharpQuill.LayerPaint, (int Layer, long[] Drawings)>();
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
                            ImmDocument.LayerType.SpawnArea => SharpQuill.LayerViewpoint.CreateDefault(),
                            ImmDocument.LayerType.Picture => new SharpQuill.LayerPicture(),
                            ImmDocument.LayerType.Sound => new SharpQuill.LayerSound(),
                            ImmDocument.LayerType.Model => new SharpQuill.LayerModel { IsModelTopLayer = true },
                            _ => throw new NotSupportedException($"Cannot write a {info.Type} layer to this project.")
                        };
                        _layers.Add(info.Id, layer);
                    }
                    bool hasLens = cameras.TryGetValue(info.Id, out var lens);
                    if (hasLens && info.Type != ImmDocument.LayerType.Group)
                        throw new NotSupportedException("A camera needs a group transform.");
                    // Older IMM tracks can follow the root or a populated group.
                    // An identity camera child inherits that transform without
                    // taking ownership of the group's animation or artwork.
                    bool inherits = hasLens && (info.Id == native[0].Id || info.NumChildren > 0);
                    if (hasLens && !inherits)
                    {
                        var camera = layer as SharpQuill.LayerCamera ?? new SharpQuill.LayerCamera();
                        camera.FOV = lens.VerticalFovDegrees;
                        layer = _layers[info.Id] = camera;
                    }
                    else if (layer is SharpQuill.LayerCamera)
                        layer = _layers[info.Id] = new SharpQuill.LayerGroup();
                    active.Add(info.Id, layer);
                    if (layer is SharpQuill.LayerGroup group) group.Children.Clear();
                    if (info.Id != native[0].Id)
                    {
                        if (!active.TryGetValue(info.ParentId, out var parent) || !(parent is SharpQuill.LayerGroup owner))
                            throw new InvalidOperationException("Invalid project parent.");
                        owner.Children.Add(layer);
                    }
                    int authoredRate = layer is SharpQuill.LayerPaint original ? original.Framerate : 0;
                    captureLayer(info.Id, layer);
                    if (layer is SharpQuill.LayerPaint captured && authoredRate > 0 &&
                        captured.Framerate == QuillPaintProject.PlaybackRate(authoredRate))
                        captured.Framerate = authoredRate;
                    paths.Add(info.Id, info.Id == native[0].Id ? layer.Name : $"{paths[info.ParentId]}/{layer.Name}");
                    if (inherits) inheritedCameras.Add(info.Id);
                    else if (hasLens) cameraPaths.Add(info.Id, paths[info.Id]);
                    if (layer is SharpQuill.LayerPaint paint)
                        sources.Add(paint, (info.Id, ReadExposures(info, paint)));
                    if (layer is SharpQuill.LayerViewpoint view) ReadViewpoint(info.Id, views[info.Id], view, supplemental);
                    if (layer is SharpQuill.LayerPicture picture) ReadPicture(info.Id, picture, revision, supplemental);
                    if (layer is SharpQuill.LayerSound sound) ReadSound(info.Id, sound, revision, supplemental);
                    if (layer is SharpQuill.LayerModel model) Live.ReadModel(Id, info.Id, revision, model);
                }
                foreach (int id in inheritedCameras)
                {
                    var group = (SharpQuill.LayerGroup)active[id];
                    string name = "Camera";
                    for (int suffix = 2; group.Children.Any(c => c.Name == name); ++suffix) name = $"Camera {suffix}";
                    group.Children.Insert(0, new SharpQuill.LayerCamera(name) { FOV = cameras[id].VerticalFovDegrees });
                    cameraPaths.Add(id, $"{paths[id]}/{name}");
                }
                if (lenses.Length > 0) SelectedCameraPath = cameraPaths[firstCamera];
                if (initial < 0) sequence.DefaultViewpoint = "";
                else if (initial != _initialView || !string.IsNullOrEmpty(sequence.DefaultViewpoint))
                {
                    string path = paths[initial];
                    if (views.Keys.Count(id => paths[id] == path) != 1)
                        throw new InvalidOperationException("The default viewpoint needs a unique path.");
                    sequence.DefaultViewpoint = path;
                }
                CheckRevision(revision);
                SharpQuill.QuillSequenceWriter.Write(sequence, stage, (paint, index) =>
                {
                    var source = sources[paint];
                    var snapshot = ReadDrawing(source.Layer, (ulong)source.Drawings[index], revision, ids);
                    _project.PopulateDrawing(paint.Drawings[index], snapshot, true);
                });
                CheckRevision(revision);
                cameraEdits?.Write(stage, _project.CameraAspect);
                supplemental.Write(stage, sequence.RootLayer);
            }
            finally
            {
                foreach (var picture in active.Values.OfType<SharpQuill.LayerPicture>())
                    if (picture.Data != null) picture.Data.Pixels = null;
                foreach (var sound in active.Values.OfType<SharpQuill.LayerSound>()) sound.Data = null;
                foreach (var model in active.Values.OfType<SharpQuill.LayerModel>()) model.MeshData = null;
            }
        }

        private void ReadSound(int id, SharpQuill.LayerSound sound, ulong revision, QuillLayerEdits extras)
        {
            Check(Live.GetSoundMix(Id, id, out var mix));
            Check(ImmSoundSource.Capture(Id, id, revision, int.MaxValue - 44, out var source));
            sound.Data = SharpQuill.QBinReader.WrapPcm16(source.Rate, source.Channels, source.Samples);
            sound.Gain = mix.Gain;
            sound.Loop = mix.Loop;
            // Spatial controls are mono-only. Keep a stereo source's original
            // attenuation settings and give newly imported stereo a flat mix.
            if (source.Channels == 2)
            {
                sound.SoundType = SharpQuill.SoundType.Flat;
                sound.Modifiers.Clear();
                sound.Modifiers.Add(new SharpQuill.SoundModifier { Type = SharpQuill.SoundModifierType.None });
                return;
            }
            Check(Live.GetSoundSpatial(Id, id, out var spatial));
            if (spatial.Modifier == Live.SoundSpatial.Shape.Frustum)
            {
                extras.Frustum(sound, spatial.AngleY);
                spatial.Modifier = Live.SoundSpatial.Shape.Cone;
            }
            sound.SoundType = spatial.Positional ? SharpQuill.SoundType.Positional : SharpQuill.SoundType.Flat;
            sound.Attenuation = new SharpQuill.SoundAttenuation
            {
                Mode = (SharpQuill.SoundAttenuationMode)spatial.Attenuation,
                Minimum = spatial.Near, Maximum = spatial.Far
            };
            sound.Modifiers.Clear();
            sound.Modifiers.Add(new SharpQuill.SoundModifier
            {
                Type = (SharpQuill.SoundModifierType)spatial.Modifier, AngleIn = spatial.AngleX,
                AngleBand = spatial.Band, AttenOut = spatial.Outside
            });
        }

        private void ReadPicture(int id, SharpQuill.LayerPicture picture, ulong revision, QuillLayerEdits extras)
        {
            Check(Live.GetPictureSettings(Id, id, out var type, out bool locked, out int width, out int height));
            picture.ViewerLocked = locked;
            if (type == Live.PictureProjection.CubeCross || type == Live.PictureProjection.CubeStrip)
            {
                // Keep the complete unfolded image available in standard readers.
                extras.Cubemap(picture, type == Live.PictureProjection.CubeCross);
                type = Live.PictureProjection.Plane;
            }
            picture.PictureType = type switch
            {
                Live.PictureProjection.Plane => SharpQuill.PictureType.TwoD,
                Live.PictureProjection.Equirectangular => SharpQuill.PictureType.ThreeSixty_Equirect_Mono,
                Live.PictureProjection.Stereo => SharpQuill.PictureType.ThreeSixty_Equirect_Stereo,
                _ => throw new NotSupportedException($"Unsupported picture projection {type}.")
            };
            bool alpha = picture.Data?.HasAlpha ?? true;
            int channels = alpha ? 4 : 3;
            var pixels = new byte[checked(width * height * channels)];
            Check(Live.ImmAuthoring_CopyPicturePixelsV1(Id, id, revision, (uint)channels, pixels, (ulong)pixels.Length));
            picture.Data = new SharpQuill.PictureData { Width = width, Height = height, HasAlpha = alpha, Pixels = pixels };
        }

        private void ReadViewpoint(int id, int index, SharpQuill.LayerViewpoint view, QuillLayerEdits extras)
        {
            Check(Live.GetSpawnArea(Id, id, out var area));
            if (area.VolumeType == 1)
            {
                var min = new Vector3(area.BoxMinX, area.BoxMinY, area.BoxMinZ);
                var max = new Vector3(area.BoxMaxX, area.BoxMaxY, area.BoxMaxZ);
                var centre = (min + max) * 0.5f;
                var radii = (max - min) * 0.5f;
                extras.ViewBox(view, centre.x, centre.y, centre.z, radii.x, radii.y, radii.z);
                view.Sphere = new SharpQuill.Vector4(centre.x, centre.y, centre.z, radii.magnitude);
            }
            else if (area.VolumeType == 0)
                view.Sphere = new SharpQuill.Vector4(area.SphereX, area.SphereY, area.SphereZ, area.SphereRadius);
            else throw new NotSupportedException($"Unsupported viewpoint volume {area.VolumeType}.");
            view.TypeStr = area.FloorLevel ? "FloorLevel" : "EyeLevel";
            view.AllowTranslationX = (area.TranslationMask & 1) != 0;
            view.AllowTranslationY = (area.TranslationMask & 2) != 0;
            view.AllowTranslationZ = (area.TranslationMask & 4) != 0;
            var info = Document.GetSpawnAreaInfo(index) ?? throw new InvalidOperationException("Viewpoint unavailable.");
            var shot = info.screenshot;
            if (shot.pData == IntPtr.Zero) return;
            int channels = shot.format == 6 ? 3 : shot.format == 7 ? 4 :
                throw new NotSupportedException("Unsupported viewpoint preview format.");
            int width = checked((int)shot.width), height = checked((int)shot.height);
            var pixels = new byte[checked(width * height * channels)];
            System.Runtime.InteropServices.Marshal.Copy(shot.pData, pixels, 0, pixels.Length);
            // The publishing preview uses RGB. Retain source alpha if that
            // preview still matches the original image.
            var prior = view.PreviewData;
            if (channels == 3 && prior?.HasAlpha == true && prior.Width == width && prior.Height == height)
            {
                int i = 0;
                while (i < pixels.Length && pixels[i] == prior.Pixels[i + i / 3]) ++i;
                if (i == pixels.Length) return;
            }
            view.PreviewData = new SharpQuill.PictureData
                { Width = width, Height = height, HasAlpha = channels == 4, Pixels = pixels };
        }

        private void CheckRevision(ulong revision)
        {
            Check(Live.GetRevisions(Id, out var current));
            if (revision != current.Presented || revision != current.Requested)
                throw new InvalidOperationException("Wait for the pending paint edit before saving.");
        }

        private long[] ReadExposures(ImmDocument.LayerInfo info, SharpQuill.LayerPaint paint)
        {
            var drawings = new long[info.PaintNumDrawings];
            var frames = new long[info.PaintNumFrames];
            for (int i = 0; i < drawings.Length; ++i)
            {
                Check(Live.GetDrawing(Id, info.Id, i, out var drawing));
                drawings[i] = (long)drawing;
            }
            for (int i = 0; i < frames.Length; ++i)
            {
                Check(Live.GetFrameDrawing(Id, info.Id, i, out var drawing));
                frames[i] = (long)drawing;
            }
            QuillPaintProject.SetExposures(paint, drawings, frames, true);
            for (int i = 0; i < drawings.Length; ++i)
                if (_drawingHeaders.TryGetValue((info.Id, (ulong)drawings[i]), out var header))
                    paint.Drawings[i] = header;
            return drawings;
        }

        private ImmAuthoringDrawingSnapshot ReadDrawing(int layer, ulong drawing, ulong revision, HashSet<uint> ids)
        {
            Check(Live.GetDrawingInfo(Id, layer, drawing, revision, out var data));
            var strokes = new ImmAuthoringStrokeSnapshot[data.StrokeCount];
            for (int s = 0; s < strokes.Length; ++s)
            {
                Check(Live.ReadStroke(Id, layer, drawing, revision, s, out var stroke, out _));
                if (stroke.SourceId == 0 || !ids.Add(stroke.SourceId))
                    throw new InvalidOperationException("A project stroke is missing a unique source ID.");
                strokes[s] = new ImmAuthoringStrokeSnapshot(stroke.SourceId, (long)drawing,
                    stroke.Brush, stroke.Visibility, stroke.Points);
            }
            return new ImmAuthoringDrawingSnapshot((long)drawing, layer, strokes);
        }
    }
}
