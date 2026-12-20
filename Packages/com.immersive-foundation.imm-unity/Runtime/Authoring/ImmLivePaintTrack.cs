using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ImmPlayer.Exporter;
using UnityEngine;

namespace ImmPlayer.Authoring
{
    /// <summary>One generated paint document whose frame clock and editable stroke data belong to the host.
    /// Call all instance methods on the Unity main thread. The host owns camera registration.</summary>
    public sealed class ImmLivePaintTrack : IDisposable
    {
        internal enum TailEdit { None, Append, Remove }

        public sealed class Drawing
        {
            public long Id { get; }
            public long Revision { get; }
            public ImmLiveDrawingEdits.Stroke[] Strokes { get; }
            public float BiggestStroke { get; }
            internal int[] RecoloredStrokes { get; }
            internal long RevisionBeforeRecolor { get; }
            internal TailEdit TailChange { get; private set; }
            internal long RevisionBeforeTailChange { get; private set; }
            internal int? SectionEditIndex { get; private set; }
            internal long RevisionBeforeSectionEdit { get; private set; }
            internal bool SectionInsertion { get; private set; }
            internal int[] SectionIndices { get; private set; }
            internal int[] SpliceRemovals { get; private set; }
            internal int[] ReplacedStrokes { get; private set; }

            /// <summary>Append a stroke to this drawing's existing ordered stroke list.</summary>
            public static Drawing WithAppendedStroke(Drawing previous, long revision,
                ImmLiveDrawingEdits.Stroke stroke, float biggestStroke)
            {
                if (previous == null) throw new ArgumentNullException(nameof(previous));
                var strokes = new ImmLiveDrawingEdits.Stroke[previous.Strokes.Length + 1];
                Array.Copy(previous.Strokes, strokes, previous.Strokes.Length);
                strokes[strokes.Length - 1] = stroke;
                return new Drawing(previous.Id, revision, strokes, biggestStroke)
                {
                    TailChange = TailEdit.Append, RevisionBeforeTailChange = previous.Revision,
                };
            }

            /// <summary>Remove the last stroke, retaining all preceding strokes in order.</summary>
            public static Drawing WithoutLastStroke(Drawing previous, long revision, float biggestStroke)
            {
                if (previous == null) throw new ArgumentNullException(nameof(previous));
                if (previous.Strokes.Length == 0) throw new ArgumentException("Drawing has no strokes.", nameof(previous));
                var strokes = new ImmLiveDrawingEdits.Stroke[previous.Strokes.Length - 1];
                Array.Copy(previous.Strokes, strokes, strokes.Length);
                return new Drawing(previous.Id, revision, strokes, biggestStroke)
                {
                    TailChange = TailEdit.Remove, RevisionBeforeTailChange = previous.Revision,
                };
            }

            /// <summary>Insert one stroke at its position in the drawing's existing order.</summary>
            public static Drawing WithInsertedStroke(Drawing previous, long revision, int index,
                ImmLiveDrawingEdits.Stroke stroke, float biggestStroke)
            {
                if (previous == null) throw new ArgumentNullException(nameof(previous));
                if (index < 0 || index > previous.Strokes.Length) throw new ArgumentOutOfRangeException(nameof(index));
                var strokes = new ImmLiveDrawingEdits.Stroke[previous.Strokes.Length + 1];
                Array.Copy(previous.Strokes, strokes, index);
                Array.Copy(previous.Strokes, index, strokes, index + 1, previous.Strokes.Length - index);
                strokes[index] = stroke;
                return new Drawing(previous.Id, revision, strokes, biggestStroke)
                {
                    SectionEditIndex = index, RevisionBeforeSectionEdit = previous.Revision, SectionInsertion = true,
                };
            }

            /// <summary>Erase one stroke by index, retaining the order of the other strokes.</summary>
            public static Drawing WithoutStroke(Drawing previous, long revision, int index, float biggestStroke)
            {
                if (previous == null) throw new ArgumentNullException(nameof(previous));
                if (index < 0 || index >= previous.Strokes.Length) throw new ArgumentOutOfRangeException(nameof(index));
                var strokes = new ImmLiveDrawingEdits.Stroke[previous.Strokes.Length - 1];
                Array.Copy(previous.Strokes, strokes, index);
                Array.Copy(previous.Strokes, index + 1, strokes, index, strokes.Length - index);
                return new Drawing(previous.Id, revision, strokes, biggestStroke)
                {
                    SectionEditIndex = index, RevisionBeforeSectionEdit = previous.Revision,
                };
            }

            /// <summary>Insert strokes at strictly increasing positions in the resulting drawing.</summary>
            public static Drawing WithInsertedStrokes(Drawing previous, long revision, int[] indices,
                ImmLiveDrawingEdits.Stroke[] inserted, float biggestStroke)
            {
                if (inserted == null) throw new ArgumentNullException(nameof(inserted));
                return EditSections(previous, revision, Array.Empty<int>(), indices, inserted, biggestStroke);
            }

            /// <summary>Remove strokes at strictly increasing positions in the original drawing.</summary>
            public static Drawing WithoutStrokes(Drawing previous, long revision, int[] indices, float biggestStroke)
                => EditSections(previous, revision, indices, Array.Empty<int>(), null, biggestStroke);

            /// <summary>Remove source strokes and insert geometry at final indices in one revision.</summary>
            public static Drawing WithSplicedStrokes(Drawing previous, long revision, int[] removed, int[] positions,
                ImmLiveDrawingEdits.Stroke[] inserted, float biggestStroke)
            {
                if (removed == null || removed.Length == 0 || inserted == null || inserted.Length == 0)
                    throw new ArgumentException("A splice requires both removals and insertions.");
                return EditSections(previous, revision, removed, positions, inserted, biggestStroke);
            }

            private static void CheckIndices(int[] indices, int length)
            {
                for (int i = 0; i < indices.Length; ++i)
                    if (indices[i] < 0 || indices[i] >= length || (i > 0 && indices[i - 1] >= indices[i]))
                        throw new ArgumentOutOfRangeException(nameof(indices));
            }

            private static Drawing EditSections(Drawing previous, long revision, int[] removed, int[] positions,
                ImmLiveDrawingEdits.Stroke[] inserted, float biggestStroke)
            {
                if (previous == null) throw new ArgumentNullException(nameof(previous));
                if (removed == null) throw new ArgumentNullException(nameof(removed));
                if (positions == null) throw new ArgumentNullException(nameof(positions));
                int count = previous.Strokes.Length - removed.Length + positions.Length;
                if (count <= 0 || positions.Length != (inserted?.Length ?? 0) ||
                    (inserted == null ? removed.Length == 0 : positions.Length == 0))
                    throw new ArgumentException("Expected a nonempty edit and resulting drawing.");
                CheckIndices(removed, previous.Strokes.Length);
                CheckIndices(positions, count);

                // Copy retained runs directly, even when a join reorders the edited strokes.
                var strokes = new ImmLiveDrawingEdits.Stroke[count];
                int src = 0, dst = 0, erase = 0, add = 0;
                while (dst < count)
                {
                    if (add < positions.Length && positions[add] == dst)
                    {
                        strokes[dst++] = inserted[add++];
                        continue;
                    }
                    if (erase < removed.Length && removed[erase] == src)
                    {
                        ++erase;
                        ++src;
                        continue;
                    }
                    int nextRemoval = erase < removed.Length ? removed[erase] : previous.Strokes.Length;
                    int nextInsertion = add < positions.Length ? positions[add] : count;
                    int retained = Math.Min(nextRemoval - src, nextInsertion - dst);
                    Array.Copy(previous.Strokes, src, strokes, dst, retained);
                    src += retained;
                    dst += retained;
                }
                return new Drawing(previous.Id, revision, strokes, biggestStroke)
                {
                    SectionIndices = (int[])(inserted == null ? removed : positions).Clone(),
                    SectionInsertion = inserted != null,
                    SpliceRemovals = inserted != null && removed.Length != 0 ? (int[])removed.Clone() : null,
                    RevisionBeforeSectionEdit = previous.Revision,
                };
            }

            private Drawing(Drawing previous, long revision, int[] indices, ImmLiveDrawingEdits.Stroke[] strokes)
                : this(previous.Id, revision, strokes, previous.BiggestStroke)
            {
                RecoloredStrokes = indices;
                RevisionBeforeRecolor = previous.Revision;
            }

            /// <summary>Replace one stroke. When its geometry matches, the player can update only its colors.</summary>
            public static Drawing WithRecoloredStroke(Drawing previous, long revision, int index,
                ImmLiveDrawingEdits.Stroke replacement)
            {
                if (previous == null) throw new ArgumentNullException(nameof(previous));
                if (index < 0 || index >= previous.Strokes.Length) throw new ArgumentOutOfRangeException(nameof(index));
                var strokes = (ImmLiveDrawingEdits.Stroke[])previous.Strokes.Clone();
                var old = strokes[index];
                strokes[index] = replacement;
                return SameGeometry(old, replacement)
                    ? new Drawing(previous, revision, new[] { index }, strokes)
                    : new Drawing(previous.Id, revision, strokes, previous.BiggestStroke);
            }

            /// <summary>Replace several strokes. Replacements with matching geometry can be presented as one color edit.</summary>
            public static Drawing WithRecoloredStrokes(Drawing previous, long revision,
                IReadOnlyDictionary<int, ImmLiveDrawingEdits.Stroke> replacements)
            {
                if (previous == null) throw new ArgumentNullException(nameof(previous));
                if (replacements == null) throw new ArgumentNullException(nameof(replacements));
                if (replacements.Count == 0) throw new ArgumentException("Specify at least one stroke.", nameof(replacements));
                var strokes = (ImmLiveDrawingEdits.Stroke[])previous.Strokes.Clone();
                var indices = new int[replacements.Count];
                int count = 0;
                bool colorOnly = true;
                foreach (var replacement in replacements)
                {
                    int index = replacement.Key;
                    if (index < 0 || index >= strokes.Length) throw new ArgumentOutOfRangeException(nameof(replacements));
                    colorOnly &= SameGeometry(strokes[index], replacement.Value);
                    strokes[index] = replacement.Value;
                    indices[count++] = index;
                }
                return colorOnly
                    ? new Drawing(previous, revision, indices, strokes)
                    : new Drawing(previous.Id, revision, strokes, previous.BiggestStroke);
            }

            /// <summary>Replace a selection in one revision. Changed topology or width scale requires a full rebuild.</summary>
            public static Drawing WithTransformedStrokes(Drawing previous, long revision,
                IReadOnlyDictionary<int, ImmLiveDrawingEdits.Stroke> replacements, float biggestStroke)
            {
                if (previous == null) throw new ArgumentNullException(nameof(previous));
                if (replacements == null) throw new ArgumentNullException(nameof(replacements));
                if (replacements.Count == 0) throw new ArgumentException("Specify at least one stroke.", nameof(replacements));
                var strokes = (ImmLiveDrawingEdits.Stroke[])previous.Strokes.Clone();
                var indices = new int[replacements.Count];
                int count = 0;
                bool compatible = previous.BiggestStroke == biggestStroke;
                foreach (var pair in replacements)
                {
                    int index = pair.Key;
                    if (index < 0 || index >= strokes.Length) throw new ArgumentOutOfRangeException(nameof(replacements));
                    var old = strokes[index];
                    compatible &= old.Brush == pair.Value.Brush && old.Visibility == pair.Value.Visibility &&
                        old.Points != null && pair.Value.Points != null && old.Points.Length == pair.Value.Points.Length;
                    strokes[index] = pair.Value;
                    indices[count++] = index;
                }
                var drawing = new Drawing(previous.Id, revision, strokes, biggestStroke);
                if (compatible)
                {
                    Array.Sort(indices);
                    drawing.ReplacedStrokes = indices;
                    drawing.RevisionBeforeSectionEdit = previous.Revision;
                }
                return drawing;
            }

            private static bool SameGeometry(ImmLiveDrawingEdits.Stroke old, ImmLiveDrawingEdits.Stroke replacement)
            {
                if (old.Brush != replacement.Brush || old.Visibility != replacement.Visibility ||
                    old.Points == null || replacement.Points == null || old.Points.Length != replacement.Points.Length)
                    return false;
                for (int i = 0; i < old.Points.Length; ++i)
                {
                    var a = old.Points[i];
                    var b = replacement.Points[i];
                    if (!a.Position.Equals(b.Position) || !a.Normal.Equals(b.Normal) ||
                        !a.Direction.Equals(b.Direction) || a.Width != b.Width || a.Length != b.Length || a.Time != b.Time)
                        return false;
                }
                return true;
            }

            public Drawing(long id, long revision, ImmLiveDrawingEdits.Stroke[] strokes, float biggestStroke)
            {
                Id = id;
                Revision = revision;
                Strokes = strokes ?? throw new ArgumentNullException(nameof(strokes));
                BiggestStroke = biggestStroke;
            }
        }

        /// <summary>One host track in timeline order. Keep its ID stable across edits.
        /// Drawing IDs are local to this layer. Do not mutate the supplied arrays.</summary>
        public sealed class Layer
        {
            internal readonly int Id;
            internal string Name => FormattableString.Invariant($"Paint{Id}");
            internal string GroupName => FormattableString.Invariant($"Track{Id}");
            // Host labels can repeat across tracks and drawings. Use unique names in
            // the generated document to bind each slot without relying on importer order.
            internal string MediaName(int slot) => FormattableString.Invariant($"Media{Id}_{slot}");
            internal readonly Dictionary<long, Drawing> Drawings;
            internal readonly long[] Frames;
            internal readonly (long Drawing, ImmAuthoringLayerProperties Properties)[] Media;

            public Layer(int id, Drawing[] drawings, long[] frames)
                : this(id, drawings, frames, Array.Empty<(long, ImmAuthoringLayerProperties)>()) { }

            /// <summary>Pictures and sounds share the exposure of their owning drawing, including holds.
            /// Use a distinct empty paint drawing for a media-only exposure.</summary>
            [UnityEngine.Scripting.Preserve]
            public Layer(int id, Drawing[] drawings, long[] frames,
                (long Drawing, ImmAuthoringLayerProperties Properties)[] media)
            {
                Id = id;
                Drawings = drawings.ToDictionary(d => d.Id);
                Frames = frames ?? throw new ArgumentNullException(nameof(frames));
                if (frames.Length == 0 || frames.Any(id => !Drawings.ContainsKey(id)))
                    throw new ArgumentException("A paint track requires frames referencing its drawings.");
                Media = media ?? throw new ArgumentNullException(nameof(media));
                foreach (var entry in Media)
                    if (!Drawings.ContainsKey(entry.Drawing) ||
                        (entry.Properties.PictureImage == null) == (entry.Properties.SoundAudio == null))
                        throw new ArgumentException("Supply one picture or sound per entry and an owning drawing.", nameof(media));
            }

            internal Layer(Layer source, int slot, ImmAuthoringLayerProperties properties)
            {
                Id = source.Id;
                Drawings = source.Drawings;
                Frames = source.Frames;
                Media = (ValueTuple<long, ImmAuthoringLayerProperties>[])source.Media.Clone();
                Media[slot] = (source.Media[slot].Drawing, properties);
            }
        }

        private readonly ImmPlayerManager _manager;
        private readonly uint _fps;
        private readonly CancellationTokenSource _lifetime = new CancellationTokenSource();
        // Native layer IDs and drawing handles expire together on document unload.
        private sealed class Binding
        {
            internal readonly int NativeId;
            internal readonly int PoseId;
            internal ImmAuthoringTransform Pose = ImmAuthoringTransform.Identity;
            internal readonly Dictionary<long, ulong> Handles = new Dictionary<long, ulong>();

            internal readonly int[] MediaIds;
            private ILookup<long, int> _pictures;
            private long? _shownDrawing;

            // The generated visibility keys still describe the original frame table.
            // From the first retime onward, override pictures on exposure boundaries.
            // Never override sound visibility: its keys also drive the source clock.
            internal void UsePictureOverrides(Layer layer)
            {
                if (_pictures != null || MediaIds.Length == 0) return;
                _pictures = Enumerable.Range(0, MediaIds.Length)
                    .Where(i => layer.Media[i].Properties.PictureImage != null)
                    .ToLookup(i => layer.Media[i].Drawing, i => MediaIds[i]);
            }

            internal void PresentPictures(ImmDocument document, long drawing)
            {
                if (_pictures == null || _shownDrawing == drawing) return;
                void SetVisible(IEnumerable<int> ids, bool visible)
                {
                    foreach (int id in ids)
                        if (!document.SetLayerVisible(id, visible))
                            throw new InvalidOperationException($"Could not set picture exposure on layer {id}.");
                }
                if (_shownDrawing.HasValue)
                {
                    SetVisible(_pictures[_shownDrawing.Value], false);
                    SetVisible(_pictures[drawing], true);
                }
                else
                {
                    foreach (var group in _pictures) SetVisible(group, group.Key == drawing);
                }
                _shownDrawing = drawing;
            }

            internal Binding(Layer layer, Dictionary<string, ImmDocument.LayerInfo> native)
            {
                var paint = native[layer.Name];
                if (paint.Type != ImmDocument.LayerType.Paint)
                    throw new InvalidOperationException($"Expected paint layer {layer.Name}.");
                NativeId = PoseId = paint.Id;
                MediaIds = new int[layer.Media.Length];
                if (MediaIds.Length == 0) return;
                var group = native[layer.GroupName];
                if (group.Type != ImmDocument.LayerType.Group || group.Id != paint.ParentId)
                    throw new InvalidOperationException($"Expected track group {layer.GroupName}.");
                PoseId = group.Id;
                for (int slot = 0; slot < MediaIds.Length; ++slot)
                {
                    var entry = native[layer.MediaName(slot)];
                    var type = layer.Media[slot].Properties.SoundAudio != null
                        ? ImmDocument.LayerType.Sound : ImmDocument.LayerType.Picture;
                    if (entry.Type != type || entry.ParentId != PoseId)
                        throw new InvalidOperationException($"Expected {type} layer {entry.Name}.");
                    MediaIds[slot] = entry.Id;
                }
            }
        }

        private Binding[] _bindings;
        private bool _hasAudio, _playingAudio;
        private readonly Dictionary<int, ExportSoundProperties> _pendingLoops = new();
        private ulong _loopCommit;
        private Layer[] _target, _installing, _presented, _committing;
        private struct FrameEdit
        {
            public int Index;
            public Drawing Created;
            public (long Id, ulong Handle)? Removed;
            public bool RetireOnly;
            public bool RetimePictures;
        }

        private Queue<FrameEdit> _remainingRemaps;
        private Task<byte[]> _compile;
        private ImmDocument _document;
        private ulong _commit, _seek, _nativePresented;
        private bool _committingColors, _disableStrokeColors;
        private bool _committingTailEdit, _disableTailEdits;
        private bool _committingSectionEdit, _disableSectionEdits;
        // Match DrawingStatic's bounded history of incremental appends.
        private const int MaxAppendUndoDepth = 16;
        private (int Layer, long Drawing, int Count) _tailUndo, _pendingTailUndo;
        private int _seekFrame = -1, _evaluatedFrame = -1, _maskedFrame = -1;
        private Matrix4x4 _matrix;
        private bool _visible, _disposed;
        public string Error { get; private set; }

        public ImmLivePaintTrack(ImmPlayerManager manager, int framesPerSecond)
        {
            _manager = manager != null ? manager : throw new ArgumentNullException(nameof(manager));
            if (framesPerSecond <= 0 || ExportLayerTiming.TicksPerSecond % framesPerSecond != 0)
                throw new ArgumentOutOfRangeException(nameof(framesPerSecond));
            _fps = (uint)framesPerSecond;
        }

        /// <summary>The caller must leave all supplied arrays unmodified and change a drawing's
        /// revision whenever its contents change. Multiple frames can use the same drawing ID.</summary>
        public void SetTrack(Drawing[] drawings, long[] frames) =>
            SetTracks(new Layer(0, drawings, frames));

        /// <summary>Supply all compatible tracks in display order, in a shared coordinate system.
        /// The host renders its canvases until TryPresent succeeds for the whole document.</summary>
        public void SetTracks(params Layer[] layers)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(ImmLivePaintTrack));
            ValidateLayers(layers);
            Hide();
            _target = (Layer[])layers.Clone();
            Error = null;
        }

        /// <summary>Query a prepared paint exposure using the exact Layer supplied to SetTracks.
        /// Supply drawing-local coordinates. Returns -4 while the presentation is changing,
        /// -1 for an unknown layer or drawing, otherwise the shared QueryStrokes status.
        /// Consume ordinals against that same layer snapshot only.</summary>
        public int QueryStrokes(int frame, Layer layer, ImmLiveDrawingEdits.StrokeQuery query,
            ImmLiveDrawingEdits.StrokeHit[] hits, out ImmLiveDrawingEdits.StrokeQueryStats stats)
        {
            stats = default;
            if (_disposed || _document == null || _presented == null || _presented != _target ||
                _playingAudio || _seek != 0 || _commit != 0 || _loopCommit != 0 || _pendingLoops.Count != 0 ||
                (uint)frame >= (uint)_presented[0].Frames.Length ||
                (_hasAudio ? _evaluatedFrame != frame : !SameExposure(_presented, _evaluatedFrame, frame)))
                return -4;

            int index = Array.IndexOf(_presented, layer);
            if (index < 0 || !_bindings[index].Handles.TryGetValue(layer.Frames[frame], out ulong handle))
                return -1;
            return ImmLiveDrawingEdits.QueryStrokes(_document.DocumentId, _bindings[index].NativeId,
                handle, _nativePresented, query, hits, out stats);
        }

        /// <summary>After PrepareFrame succeeds, hide selected strokes while the host
        /// draws a grip preview. Supply each original layer once, with increasing stroke
        /// ordinals. Call only when selection changes. On failure use the host canvas.</summary>
        public bool TrySetGripMasks(int frame, params (Layer Layer, int[] Strokes)[] masks)
        {
            if (!ClearGripMasks() || _disposed || _document == null || _presented == null ||
                _presented != _target || _playingAudio || _seek != 0 || _commit != 0 ||
                _loopCommit != 0 || _pendingLoops.Count != 0 || masks == null || masks.Length == 0 ||
                (uint)frame >= (uint)_presented[0].Frames.Length ||
                (_hasAudio ? _evaluatedFrame != frame : !SameExposure(_presented, _evaluatedFrame, frame)))
                return false;

            var seen = new HashSet<Layer>();
            foreach (var mask in masks)
            {
                // An edited/reordered projection can reuse a host ID. Only bind
                // an exact layer from the currently presented snapshot.
                int index = Array.IndexOf(_presented, mask.Layer);
                if (index < 0 || !seen.Add(mask.Layer) ||
                    !_bindings[index].Handles.TryGetValue(mask.Layer.Frames[frame], out ulong handle) ||
                    ImmLiveDrawingEdits.SetGripMask(_document.DocumentId, _bindings[index].NativeId,
                        handle, _nativePresented, mask.Strokes) != 0)
                {
                    // One document can span several tracks. Never leave a partial mask.
                    ClearGripMasks();
                    return false;
                }
                _maskedFrame = frame;
            }
            return true;
        }

        /// <summary>End or cancel the current preview without committing a drawing edit.</summary>
        public bool ClearGripMasks()
        {
            if (_maskedFrame < 0) return true;
            _maskedFrame = -1;
            if (ImmLiveDrawingEdits.ClearGripMasks(_document.DocumentId) == 0) return true;
            // A stale mask would hide real strokes on the next presentation.
            Fail(new InvalidOperationException("Could not clear IMM grip masks."));
            return false;
        }

        /// <summary>Update a picture or speaker in the presented track without seeking or
        /// recompiling. Retain the returned layer for subsequent edits and SetTracks calls.
        /// Supports pose, picture opacity, sound gain and looping. Other changes and stale
        /// layers need normal projection. The host owns the saved mix and Undo.</summary>
        public bool TryUpdateMedia(Layer layer, int slot, long drawing,
            ImmAuthoringLayerProperties properties, out Layer updated)
        {
            updated = layer;
            if (_disposed || _maskedFrame >= 0 || _document == null || _presented == null || _presented != _target ||
                _commit != 0 || layer == null || (uint)slot >= (uint)layer.Media.Length ||
                layer.Media[slot].Drawing != drawing) return false;

            int index = Array.IndexOf(_presented, layer);
            if (index < 0) return false;
            var before = layer.Media[slot].Properties;
            var allowed = before;
            var pose = properties.Transform;
            if (!ValidPose(pose)) return false;
            allowed.Transform = pose;
            if (before.PictureImage != null)
            {
                if (!(properties.Opacity >= 0f && properties.Opacity <= 1f)) return false;
                allowed.Opacity = properties.Opacity;
            }
            else
            {
                if (!(properties.Sound.Gain >= 0f && properties.Sound.Gain <= 1f) ||
                    (uint)properties.Sound.Loop > 1) return false;
                allowed.Sound.Gain = properties.Sound.Gain;
                allowed.Sound.Loop = properties.Sound.Loop;
            }
            if (!allowed.Equals(properties)) return false;
            bool move = !before.Transform.Equals(pose);
            bool fade = before.Opacity != properties.Opacity;
            bool gain = before.Sound.Gain != properties.Sound.Gain;
            bool loop = before.Sound.Loop != properties.Sound.Loop;
            if (!move && !fade && !gain && !loop) return true;

            int id = _bindings[index].MediaIds[slot];
            try
            {
                if (move) SetPose(id, pose);
                // Hidden pictures stay hidden until SetOpacity restores the latest value.
                if (fade && _visible && !_document.SetLayerOpacity(id, properties.Opacity))
                    throw new InvalidOperationException($"Could not fade picture layer {id}.");
                // This generated document is a preview. The host retains the authored
                // gain, so slider samples need no native geometry or history revisions.
                if (gain)
                    Check(ImmLiveDrawingEdits.SetSoundMonitor(_document.DocumentId, id,
                        muted: false, solo: false, previewGain: properties.Sound.Gain));
                if (loop || (gain && _pendingLoops.ContainsKey(id)))
                    _pendingLoops[id] = properties.Sound;
                _presented[index] = updated = new Layer(layer, slot, properties);
                return true;
            }
            catch (Exception ex)
            {
                // Never leave a partially applied edit over the canvas fallback.
                Fail(ex);
                return false;
            }
        }

        internal static void ValidateLayers(Layer[] layers)
        {
            if (layers == null) throw new ArgumentNullException(nameof(layers));
            var ids = new HashSet<int>();
            if (layers.Length == 0 || layers.Any(layer => layer == null ||
                !ids.Add(layer.Id) || layer.Frames.Length != layers[0].Frames.Length))
                throw new ArgumentException("Supply one or more unique paint tracks of equal duration.", nameof(layers));
        }

        internal static bool SameExposure(Layer[] layers, int previous, int frame)
        {
            if (previous < 0) return false;
            foreach (var layer in layers)
                if (layer.Frames[previous] != layer.Frames[frame]) return false;
            return true;
        }

        // Native layer-property commits accept one layer at a time. Coalesce further
        // changes per speaker and keep presenting the current frames while they drain.
        // Paint edits must wait for the last revision before using drawing handles.
        private bool PumpSoundLoops()
        {
            int doc = _document.DocumentId;
            if (_loopCommit != 0)
            {
                Check(ImmLiveDrawingEdits.GetCommitStatus(doc, _loopCommit, out var status));
                if (status.State == ImmLiveDrawingEdits.CommitState.Rejected)
                {
                    Unload();
                    return false;
                }
                if (status.State != ImmLiveDrawingEdits.CommitState.Presented) return false;
                _nativePresented = _loopCommit;
                _loopCommit = 0;
                _tailUndo = default;
            }
            if (_pendingLoops.Count == 0) return true;
            var next = _pendingLoops.First();
            if (ImmLiveDrawingEdits.SetSoundMix(doc, next.Key, next.Value.Gain, next.Value.Loop != 0) != 0 ||
                ImmLiveDrawingEdits.Commit(doc, out _loopCommit) != 0)
            {
                ImmLiveDrawingEdits.DiscardPending(doc);
                // Rebuild from the host's latest snapshot if the native edit failed.
                Unload();
                return false;
            }
            _pendingLoops.Remove(next.Key);
            return false;
        }

        /// <summary>Progress native loading and pending edits, including when the editor owns the canvas.</summary>
        public void Pump()
        {
            if (_disposed || Error != null || _target == null) return;
            try
            {
                if (_presented == null)
                {
                    Install();
                    return;
                }
                if (_seek != 0)
                {
                    if (!_document.TryGetSpawnAreaSnapshot(null, out var snapshot)) return;
                    if (snapshot.IsComplete(_seek))
                        _evaluatedFrame = _seekFrame;
                    else if (snapshot.requestedCommand == _seek &&
                             snapshot.commandStatus == PlaybackRequestStatus.Pending)
                        return;
                    else if (snapshot.completedCommand != _seek && snapshot.requestedCommand == 0)
                        return;
                    _seek = 0;
                }
                if (_commit != 0)
                {
                    Check(ImmLiveDrawingEdits.GetCommitStatus(_document.DocumentId, _commit, out var status));
                    if (status.State == ImmLiveDrawingEdits.CommitState.Rejected)
                    {
                        if (!_committingColors && !_committingTailEdit && !_committingSectionEdit)
                        {
                            // Rebuild from the host snapshot, including any newer edits.
                            Unload();
                            return;
                        }
                        _disableStrokeColors |= _committingColors;
                        _disableTailEdits |= _committingTailEdit;
                        _disableSectionEdits |= _committingSectionEdit;
                    }
                    else
                    {
                        if (status.State != ImmLiveDrawingEdits.CommitState.Presented) return;
                        _nativePresented = _commit;
                        if (_remainingRemaps != null && _remainingRemaps.Count > 0)
                        {
                            // Keep the entire snapshot hidden until its last layer is ready.
                            // A newer SetTracks (including Undo) may already have replaced _target.
                            QueueNextRemap(_committing);
                            return;
                        }
                        _remainingRemaps = null;
                        // Change the loop only when every paint table is ready. Use the
                        // captured length even if Undo has already replaced the target.
                        if (_hasAudio && _presented[0].Frames.Length != _committing[0].Frames.Length &&
                            SetPlaybackRange(_committing) != 0)
                        {
                            Unload();
                            return;
                        }
                        _presented = _committing;
                        _tailUndo = _pendingTailUndo;
                    }
                    _committing = null;
                    _commit = 0;
                    _committingColors = _committingTailEdit = _committingSectionEdit = false;
                }
                if ((_loopCommit != 0 || _pendingLoops.Count != 0) && !PumpSoundLoops()) return;
                if (_presented != _target) UpdateTrack();
            }
            catch (Exception ex)
            {
                Fail(ex);
            }
        }

        /// <summary>Request the host's current frame before the player's LateUpdate processes seeks.
        /// Returns true once its drawing is evaluated at the current track revision.</summary>
        public bool PrepareFrame(int frame)
        {
            if (_maskedFrame >= 0 && frame != _maskedFrame && !ClearGripMasks()) return false;
            Pump();
            if (_disposed || _target == null || _presented != _target || Error != null ||
                frame < 0 || frame >= _target[0].Frames.Length || _seek != 0)
                return false;

            // During continuous sound playback the native clock evaluates every layer.
            // Never seek at a drawing boundary, which would restart a held voice.
            if (_playingAudio && TryGetPlaybackFrame(out float current))
                return SameExposure(_presented, (int)current, frame);

            // A hold on one layer must not freeze another layer that advances.
            if (_hasAudio ? _evaluatedFrame == frame : SameExposure(_presented, _evaluatedFrame, frame))
                return true;

            try
            {
                // Seek inside the frame so native tick rounding cannot select its predecessor.
                long ticks = _hasAudio
                    ? (long)frame * ExportLayerTiming.TicksPerSecond / _fps + 1
                    : (2L * frame + 1) * ExportLayerTiming.TicksPerSecond / (2L * _fps);
                _seek = _document.RequestSetTime(ticks, 0);
                _seekFrame = frame;
                _evaluatedFrame = -1;
            }
            catch (Exception ex)
            {
                Fail(ex);
            }
            return false;
        }

        /// <summary>Show the evaluated drawing, or keep the layer hidden while the host renders its fallback.
        /// A host that only calls this method can still start a seek here.</summary>
        public bool TryPresent(int frame, Matrix4x4 documentToWorld) =>
            TryPresent(frame, documentToWorld, null);

        private static bool ValidPose(ImmAuthoringTransform pose) =>
            pose.IsFinite() && pose.Flip == ImmAuthoringFlip.None &&
            Mathf.Approximately(Quaternion.Dot(pose.Rotation, pose.Rotation), 1f);

        private void SetPose(int id, ImmAuthoringTransform pose)
        {
            // These coordinates are already IMM-local. The Unity bridge multiplies
            // its input by flipZ on the right, so cancel that conversion here.
            if (!_document.SetLayerTransform(id, Matrix4x4.TRS(pose.Position,
                    pose.Rotation, new Vector3(pose.Scale, pose.Scale, -pose.Scale))))
                throw new InvalidOperationException($"Could not move layer {id}.");
        }

        /// <summary>Apply one document-local pose in IMM coordinates per track, in SetTracks
        /// order. Null restores identity poses. A held drawing can move without a new seek.</summary>
        public bool TryPresent(int frame, Matrix4x4 documentToWorld, ImmAuthoringTransform[] poses)
        {
            if (!PrepareFrame(frame) || (poses != null && poses.Length != _bindings.Length))
            {
                Hide();
                return false;
            }
            try
            {
                for (int i = 0; i < _bindings.Length; ++i)
                {
                    var binding = _bindings[i];
                    binding.PresentPictures(_document, _presented[i].Frames[frame]);
                    var pose = poses == null ? ImmAuthoringTransform.Identity : poses[i];
                    if (pose.Scale == binding.Pose.Scale && pose.Position.Equals(binding.Pose.Position) &&
                        pose.Rotation.Equals(binding.Pose.Rotation) && pose.Flip == binding.Pose.Flip) continue;
                    if (!ValidPose(pose))
                    {
                        Hide();
                        return false;
                    }
                    SetPose(binding.PoseId, pose);
                    binding.Pose = pose;
                }
                if (!_visible || _matrix != documentToWorld)
                {
                    _document.SetTransform(documentToWorld);
                    _matrix = documentToWorld;
                }
                if (!_visible)
                {
                    SetOpacity(1f);
                    _visible = true;
                }
                return _visible;
            }
            catch (Exception ex)
            {
                Fail(ex);
                return false;
            }
        }

        /// <summary>Start voices only after the host has silenced its sources. Scrubbing stays paused.</summary>
        public void PlayAudio()
        {
            if (!_hasAudio || _playingAudio || !_visible || _presented != _target) return;
            if (!ClearGripMasks()) return;
            _document.Resume();
            _document.SetVolume(1f);
            _playingAudio = true;
        }

        /// <summary>Read active source channels in the current document, including
        /// all presented tracks. Zero is a valid result. An unavailable counter or
        /// a document being replaced returns false.</summary>
        public bool TryGetActiveSourceChannels(out int channels)
        {
            channels = 0;
            return !_disposed && _document != null && _presented != null && _presented == _target &&
                _document.TryGetActiveSourceChannels(out channels);
        }

        /// <summary>Read the same clock that drives the native voices, including timeline loops.</summary>
        public bool TryGetPlaybackFrame(out float frame)
        {
            frame = 0;
            if (!_playingAudio || !_document.IsPlaying()) return false;
            long ticks = _document.GetPlayTime();
            frame = (float)((double)ticks * _fps / ExportLayerTiming.TicksPerSecond);
            return frame >= 0 && frame < _presented[0].Frames.Length;
        }

        public void Hide()
        {
            // SetTracks and Unload also come through here. A mask may have been
            // installed before the first successful TryPresent.
            if (!ClearGripMasks() || !_visible) return;
            _visible = false;
            try
            {
                if (_playingAudio)
                {
                    _document.SetVolume(0f);
                    _document.Pause();
                    _playingAudio = false;
                    _evaluatedFrame = -1;
                }
                SetOpacity(0f);
            }
            catch (Exception ex)
            {
                // Unload if any layer could still be visible over the host's fallback.
                Fail(ex);
            }
        }

        private void SetOpacity(float opacity)
        {
            foreach (var binding in _bindings)
                if (!_document.SetLayerOpacity(binding.NativeId, opacity))
                    throw new InvalidOperationException($"Could not set opacity on paint layer {binding.NativeId}.");
            // The last live opacity may differ from the value in the original bytes.
            var layers = _presented ?? _installing;
            for (int i = 0; i < _bindings.Length; ++i)
            {
                var media = layers[i].Media;
                for (int slot = 0; slot < media.Length; ++slot)
                {
                    var properties = media[slot].Properties;
                    if (properties.PictureImage == null) continue;
                    int id = _bindings[i].MediaIds[slot];
                    if (!_document.SetLayerOpacity(id, opacity * properties.Opacity))
                        throw new InvalidOperationException($"Could not set opacity on picture layer {id}.");
                }
            }
        }

        private void Install()
        {
            if (_document == null)
            {
                if (_compile == null)
                {
                    _installing = _target;
                    Layer[] source = _installing;
                    var cancellation = _lifetime.Token;
                    _compile = Task.Run(() => Compile(source, _fps, cancellation), cancellation);
                }
                if (!_compile.IsCompleted) return;
                var task = _compile;
                _compile = null;
                byte[] bytes = task.GetAwaiter().GetResult();
                _document = _manager.LoadDocumentFromMemory(bytes, "paint-track.imm",
                    new ImmDocumentLoadOptions { InitiallyHidden = true });
                if (_document == null) throw new InvalidOperationException("IMM could not load the paint track.");
                return;
            }

            var state = _document.GetStateInfo();
            if (state.Loading == ImmDocument.LoadingState.Failed)
                throw new InvalidOperationException("IMM paint track loading failed.");
            if (state.Loading != ImmDocument.LoadingState.Loaded || !_document.IsSequenceReady()) return;
            if (_bindings == null)
            {
                var native = _document.GetLayersManaged();
                var byName = native.Where(l => l.Type == ImmDocument.LayerType.Paint ||
                    l.Type == ImmDocument.LayerType.Sound || l.Type == ImmDocument.LayerType.Picture ||
                    (l.Type == ImmDocument.LayerType.Group && !string.IsNullOrEmpty(l.Name)))
                    .ToDictionary(l => l.Name);
                _bindings = _installing.Select(layer => new Binding(layer, byName)).ToArray();
                _hasAudio = native.Any(l => l.Type == ImmDocument.LayerType.Sound);
                if (_hasAudio) _document.SetVolume(0f);
                SetOpacity(0f);
            }
            // Show and Pause each occupy the player's document command slot. Wait for each
            // state change; use opacity thereafter so hiding paint does not stop frame evaluation.
            if (state.Playback == ImmDocument.PlaybackState.PausedAndHidden)
            {
                _document.Show();
                return;
            }
            if (state.Playback != ImmDocument.PlaybackState.Paused)
            {
                _document.Pause();
                return;
            }
            int doc = _document.DocumentId;
            Check(ImmLiveDrawingEdits.Attach(doc));
            if (_hasAudio) Check(SetPlaybackRange(_installing));
            for (int i = 0; i < _installing.Length; i++)
            {
                var binding = _bindings[i];
                var frames = _installing[i].Frames;
                for (int frame = 0; frame < frames.Length; frame++)
                {
                    long id = frames[frame];
                    if (binding.Handles.ContainsKey(id)) continue;
                    Check(ImmLiveDrawingEdits.GetFrameDrawing(doc, binding.NativeId, frame, out ulong handle));
                    binding.Handles.Add(id, handle);
                }
            }
            _presented = _installing;
            _installing = null;
        }

        internal static byte[] Compile(Layer[] layers, uint fps, CancellationToken token)
        {
            var create = ImmAuthoringDocument.Create(ExportSequenceType.Animated, fps, Color.black);
            using (var graph = Value(create))
            {
                foreach (var track in layers)
                {
                    // Keep the common paint-only case flat. Pictures and sounds need a
                    // shared parent so moving the track preserves their own local edits.
                    long parent = track.Media.Length == 0 ? 0 :
                        Value(graph.CreateGroupLayer(0, ImmAuthoringLayerProperties.Default(track.GroupName)));
                    long layer = Value(graph.CreatePaintLayer(parent, ImmAuthoringLayerProperties.Default(track.Name)));
                    for (int slot = 0; slot < track.Media.Length; ++slot)
                    {
                        token.ThrowIfCancellationRequested();
                        var entry = track.Media[slot];
                        var properties = entry.Properties;
                        properties.Name = track.MediaName(slot);
                        properties.Visible = true;
                        long media = properties.SoundAudio != null
                            ? Value(graph.CreateSoundLayer(parent, properties))
                            : Value(graph.CreatePictureLayer(parent, properties));
                        bool visible = false;
                        for (int frame = 0; frame < track.Frames.Length; ++frame)
                        {
                            bool next = track.Frames[frame] == entry.Drawing;
                            if (frame != 0 && next == visible) continue;
                            visible = next;
                            long ticks = (long)frame * ExportLayerTiming.TicksPerSecond / fps;
                            Value(graph.CreateAnimationKey(media, ImmAuthoringAnimationProperty.Visibility,
                                ticks, ImmAuthoringAnimationValue.FromBool(visible), ImmAuthoringInterpolation.None));
                        }
                    }
                    var ids = new Dictionary<long, long>();
                    foreach (long id in track.Frames)
                    {
                        token.ThrowIfCancellationRequested();
                        if (!ids.TryGetValue(id, out long drawing))
                        {
                            drawing = Value(graph.CreateDrawing(layer));
                            ids.Add(id, drawing);
                            foreach (var stroke in track.Drawings[id].Strokes)
                            {
                                token.ThrowIfCancellationRequested();
                                Value(graph.CreateStroke(drawing, stroke.Brush, stroke.Visibility, stroke.Points));
                            }
                        }
                        var frame = graph.AppendFrame(layer, drawing);
                        if (!frame.Succeeded) throw new InvalidOperationException(frame.Message);
                    }
                }
                var result = ImmAuthoringCompiler.ExportToMemory(graph, cancellationToken: token);
                if (!result.Succeeded) throw new InvalidOperationException(result.Message);
                return result.Data;
            }
        }

        private static T Value<T>(ImmAuthoringResult<T> result)
        {
            if (!result.Succeeded) throw new InvalidOperationException(result.Message);
            return result.Value;
        }

        private int SetPlaybackRange(Layer[] snapshot)
        {
            long end = (long)snapshot[0].Frames.Length * ExportLayerTiming.TicksPerSecond / _fps;
            return ImmLiveDrawingEdits.SetPlaybackRange(_document.DocumentId, 0, end);
        }

        // Native sound visibility keys hold their final value. Compare both sequences
        // through the longer end, so trimming cannot leave a hidden cue that would
        // reappear on a later extension. Paint and picture timing may change freely.
        internal static bool KeepsSoundExposures(Layer before, Layer after)
        {
            if (!after.Media.Any(m => m.Properties.SoundAudio != null)) return true;
            var voices = new HashSet<long>(after.Media.Where(m => m.Properties.SoundAudio != null)
                .Select(m => m.Drawing));
            int length = Math.Max(before.Frames.Length, after.Frames.Length);
            for (int i = 0; i < length; ++i)
            {
                long a = before.Frames[Math.Min(i, before.Frames.Length - 1)];
                long b = after.Frames[Math.Min(i, after.Frames.Length - 1)];
                if (a != b && (voices.Contains(a) || voices.Contains(b))) return false;
            }
            return true;
        }

        private void UpdateTrack()
        {
            if (_target.Length != _presented.Length)
            {
                Unload();
                return;
            }

            // Decide whether the entire gesture can be submitted before queueing anything.
            var edits = new List<(int Index, Drawing Drawing)>();
            Queue<FrameEdit> remaps = null;
            for (int i = 0; i < _target.Length; i++)
            {
                var before = _presented[i];
                var after = _target[i];
                if (before == after) continue;
                if (before.Id != after.Id || !before.Media.SequenceEqual(after.Media))
                {
                    Unload();
                    return;
                }

                var handles = _bindings[i].Handles;
                Drawing created = null;
                (long Id, ulong Handle)? removed = null;
                foreach (var drawing in after.Drawings.Values)
                {
                    if (handles.TryGetValue(drawing.Id, out ulong handle))
                    {
                        var old = before.Drawings[drawing.Id];
                        if (old.Revision == drawing.Revision) continue;
                        if (drawing.Strokes.Length != 0)
                        {
                            edits.Add((i, drawing));
                            continue;
                        }
                        if (old.Strokes.Length == 0) continue;
                        // A media-only drawing retains its logical ID. Native paint can
                        // only be initialized empty on creation. Save the old physical
                        // handle before remapping this ID to the replacement.
                        removed = (drawing.Id, handle);
                    }
                    if (created != null)
                    {
                        Unload();
                        return;
                    }
                    created = drawing;
                }
                foreach (var pair in handles)
                {
                    if (after.Drawings.ContainsKey(pair.Key)) continue;
                    if (removed.HasValue)
                    {
                        Unload();
                        return;
                    }
                    removed = (pair.Key, pair.Value);
                }
                bool retimed = !before.Frames.SequenceEqual(after.Frames);
                if (!retimed)
                {
                    if (created == null && !removed.HasValue) continue;
                    if (created == null || removed?.Id != created.Id)
                    {
                        Unload();
                        return;
                    }
                }
                if (retimed && _hasAudio && !KeepsSoundExposures(before, after))
                {
                    Unload();
                    return;
                }
                remaps ??= new Queue<FrameEdit>();
                // Erasing the last stroke can replace a drawing with a new shared
                // blank. Undo reverses that swap. IMM cannot create and delete in
                // one commit, so retire the old handle only after all its frames move.
                remaps.Enqueue(new FrameEdit
                {
                    Index = i, Created = created, Removed = created == null ? removed : null,
                    RetimePictures = retimed
                });
                if (created != null && removed.HasValue)
                    remaps.Enqueue(new FrameEdit { Index = i, Removed = removed, RetireOnly = true });
            }

            if (remaps != null)
            {
                // Repaint and a timeline edit can reach us in the same tick. The
                // edits here target surviving handles only. Submit them together
                // before the first remap, keeping the snapshot hidden throughout.
                _remainingRemaps = remaps;
                if (edits.Count != 0)
                    QueueGeometryBatch(edits);
                else
                {
                    _pendingTailUndo = _tailUndo;
                    QueueNextRemap(_target);
                }
            }
            else if (edits.Count > 1)
                QueueGeometryBatch(edits);
            else if (edits.Count == 1)
                QueueDrawingEdit(edits[0].Index, edits[0].Drawing);
            else
                _presented = _target;
        }

        private void QueueGeometryBatch(List<(int Index, Drawing Drawing)> edits)
        {
            int doc = _document.DocumentId;
            _pendingTailUndo = default;
            foreach (var (index, drawing) in edits)
            {
                var binding = _bindings[index];
                int result = ImmLiveDrawingEdits.SetDrawingGeometry(doc, binding.NativeId,
                    binding.Handles[drawing.Id], drawing.Strokes, drawing.BiggestStroke, _manager.UsesGammaPaint);
                if (!QueuedOrRebuild(doc, result)) return;
            }
            CommitOrRebuild(doc, _target);
        }

        private bool QueuedOrRebuild(int doc, int result)
        {
            if (result == 0) return true;
            ImmLiveDrawingEdits.DiscardPending(doc);
            Unload();
            return false;
        }

        private void QueueNextRemap(Layer[] snapshot)
        {
            var edit = _remainingRemaps.Dequeue();
            var created = edit.Created;
            var binding = _bindings[edit.Index];
            var handles = binding.Handles;
            var after = snapshot[edit.Index];
            int doc = _document.DocumentId;
            int layer = binding.NativeId;
            if (created != null)
            {
                if (!QueuedOrRebuild(doc, ImmLiveDrawingEdits.CreateDrawing(doc, layer, out ulong handle))) return;
                int result = created.Strokes.Length == 0
                    ? ImmLiveDrawingEdits.InitializeBlankDrawing(doc, layer, handle, _manager.UsesGammaPaint)
                    : ImmLiveDrawingEdits.SetDrawingGeometry(doc, layer, handle, created.Strokes,
                        created.BiggestStroke, _manager.UsesGammaPaint);
                if (!QueuedOrRebuild(doc, result)) return;
                handles[created.Id] = handle;
            }
            if (!edit.RetireOnly)
            {
                var frames = after.Frames.Select(id => handles[id]).ToArray();
                if (!QueuedOrRebuild(doc, ImmLiveDrawingEdits.SetFrameSequence(doc, layer, frames))) return;
                if (edit.RetimePictures) binding.UsePictureOverrides(after);
                _evaluatedFrame = -1;
            }
            if (edit.Removed is { } removed)
            {
                if (!QueuedOrRebuild(doc, ImmLiveDrawingEdits.DestroyDrawing(doc, layer, removed.Handle))) return;
                if (handles[removed.Id] == removed.Handle) handles.Remove(removed.Id);
                if (_pendingTailUndo.Layer == layer && _pendingTailUndo.Drawing == removed.Id)
                    _pendingTailUndo = default;
            }
            CommitOrRebuild(doc, snapshot);
        }

        private void CommitOrRebuild(int doc, Layer[] snapshot)
        {
            if (QueuedOrRebuild(doc, ImmLiveDrawingEdits.Commit(doc, out _commit)))
                _committing = snapshot;
        }

        private void QueueDrawingEdit(int index, Drawing drawing)
        {
            var binding = _bindings[index];
            var before = _presented[index];
            int layer = binding.NativeId;
            int doc = _document.DocumentId;
            _pendingTailUndo = _tailUndo;
            ulong handleToEdit = binding.Handles[drawing.Id];
            int[] strokes = drawing.RecoloredStrokes;
            _committingColors = !_disableStrokeColors && strokes != null &&
                before.Drawings[drawing.Id].Revision == drawing.RevisionBeforeRecolor &&
                (strokes.Length == 1
                    ? ImmLiveDrawingEdits.TrySetStrokeColors(doc, layer, handleToEdit, _nativePresented,
                        strokes[0], drawing.Strokes[strokes[0]].Points)
                    : ImmLiveDrawingEdits.TrySetStrokeColorBatch(doc, layer, handleToEdit, _nativePresented,
                        strokes, drawing.Strokes));
            if (!_committingColors)
            {
                _committingTailEdit = TryQueueTailEdit(doc, layer, handleToEdit, before.Drawings[drawing.Id], drawing);
                _committingSectionEdit = !_committingTailEdit &&
                    TryQueueSectionEdit(doc, layer, handleToEdit, before.Drawings[drawing.Id], drawing);
                if (!_committingTailEdit && !_committingSectionEdit)
                    Check(ImmLiveDrawingEdits.SetDrawingGeometry(doc, layer, handleToEdit,
                        drawing.Strokes, drawing.BiggestStroke, _manager.UsesGammaPaint));

                if (_committingTailEdit && drawing.TailChange == TailEdit.Append)
                {
                    int previousCount = _tailUndo.Layer == layer && _tailUndo.Drawing == drawing.Id ? _tailUndo.Count : 0;
                    _pendingTailUndo = (layer, drawing.Id, Math.Min(previousCount + 1, MaxAppendUndoDepth));
                }
                else if (_tailUndo.Layer == layer && _tailUndo.Drawing == drawing.Id)
                {
                    _pendingTailUndo = _committingTailEdit ? (layer, drawing.Id, _tailUndo.Count - 1) : default;
                }
            }
            CommitOrRebuild(doc, _target);
        }

        private bool TryQueueSectionEdit(int document, int layer, ulong handle, Drawing previous, Drawing next)
        {
            if (_disableSectionEdits ||
                next.RevisionBeforeSectionEdit != previous.Revision || next.BiggestStroke != previous.BiggestStroke)
                return false;

            if (next.SectionIndices != null)
                return ImmLiveDrawingEdits.TryEditSections(document, layer, handle, _nativePresented,
                    next.SectionIndices, next.SectionInsertion ? next.Strokes : null, next.BiggestStroke,
                    _manager.UsesGammaPaint, next.SpliceRemovals);
            if (next.ReplacedStrokes != null)
                return ImmLiveDrawingEdits.TryReplaceStrokes(document, layer, handle, _nativePresented,
                    next.ReplacedStrokes, next.Strokes, next.BiggestStroke, _manager.UsesGammaPaint);
            if (next.SectionEditIndex is not int index) return false;
            return next.SectionInsertion
                ? ImmLiveDrawingEdits.TryInsertStroke(document, layer, handle, _nativePresented, index,
                    next.Strokes[index], next.BiggestStroke, _manager.UsesGammaPaint)
                : ImmLiveDrawingEdits.TryEraseStroke(document, layer, handle, _nativePresented, index,
                    next.BiggestStroke);
        }

        private bool TryQueueTailEdit(int document, int layer, ulong handle, Drawing previous, Drawing next)
        {
            if (_disableTailEdits || next.RevisionBeforeTailChange != previous.Revision ||
                next.BiggestStroke != previous.BiggestStroke)
                return false;

            switch (next.TailChange)
            {
                case TailEdit.Append:
                    return ImmLiveDrawingEdits.TryAppendStroke(document, layer, handle, _nativePresented,
                        next.Strokes[next.Strokes.Length - 1], next.BiggestStroke, _manager.UsesGammaPaint);
                case TailEdit.Remove when _tailUndo.Layer == layer && _tailUndo.Drawing == next.Id && _tailUndo.Count > 0:
                    return ImmLiveDrawingEdits.TryRemoveAppendedStroke(document, layer, handle, _nativePresented,
                        next.Strokes.Length);
                default:
                    return false;
            }
        }

        private static void Check(int result)
        {
            if (result != 0) throw new InvalidOperationException($"IMM live paint edit failed ({result}).");
        }

        private void Fail(Exception ex)
        {
            Error = ex.Message;
            Debug.LogWarning($"[IMM Live Paint Track] {Error}");
            Unload();
        }

        private void Unload()
        {
            Hide();
            if (_document != null && _manager != null)
                _manager.UnloadDocument(_document);
            _document = null;
            _presented = _installing = _committing = null;
            _remainingRemaps = null;
            _bindings = null;
            _hasAudio = _playingAudio = false;
            _loopCommit = 0;
            _pendingLoops.Clear();
            _evaluatedFrame = -1;
            _commit = _seek = _nativePresented = 0;
            _committingColors = _disableStrokeColors = false;
            _committingTailEdit = _disableTailEdits = false;
            _committingSectionEdit = _disableSectionEdits = false;
            _tailUndo = _pendingTailUndo = default;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _lifetime.Cancel();
            _lifetime.Dispose();
            Unload();
            _target = null;
        }
    }
}
