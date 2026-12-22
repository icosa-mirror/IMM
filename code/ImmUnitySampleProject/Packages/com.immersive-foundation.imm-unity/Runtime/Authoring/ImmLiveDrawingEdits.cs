using System;
using System.Runtime.InteropServices;
using System.IO;
using ImmPlayer.Exporter;

namespace ImmPlayer.Authoring
{
    /// <summary>
    /// Edits the live player document identified by ImmDocument.DocumentId. Methods return
    /// native ImmAuthoringResult codes (zero on success). One writer owns the pending batch.
    /// Geometry edits on distinct existing drawings across paint layers can share a commit.
    /// Queue one geometry edit per drawing at the same presented revision. Creation and
    /// colour-only batches remain separate.
    /// Queue edits, then Commit once. On a queueing failure, DiscardPending before retrying.
    /// Poll GetCommitStatus until Presented or Rejected before recording undo or issuing more edits.
    /// Drawing handles belong to a paint layer and expire when editing detaches or the document unloads.
    /// </summary>
    public static class ImmLiveDrawingEdits
    {
#if UNITY_IOS && !UNITY_EDITOR
        private const string Library = "__Internal";
#else
        private const string Library = "ImmUnityPlugin";
#endif
        private const int InvalidArgument = -2;
        private const int Unsupported = -3;

        [DllImport(Library)]
        internal static extern int ImmAuthoring_PaintSetFrameRates(int document,
            [In] int[] layers, [In] uint[] frameRates, uint count);

        [DllImport(Library)]
        private static extern int ImmAuthoring_SetCameraTrackV1(int doc, int defaultLayer,
            [In] ImmCameraLens[] cameras, uint count, [In] ImmCameraCut[] cuts, uint cutCount);

        /// <summary>
        /// Queue a replacement camera track as a standalone edit, then Commit. Names and animated
        /// transforms come from the referenced groups. Use -1 and empty arrays to clear the track.
        /// </summary>
        public static int SetCameraTrack(int document, int defaultLayer, ImmCameraLens[] cameras, ImmCameraCut[] cuts)
        {
            if (cameras == null || cuts == null) return InvalidArgument;
            try
            {
                return ImmAuthoring_SetCameraTrackV1(document, defaultLayer, cameras, (uint)cameras.Length,
                    cuts, (uint)cuts.Length);
            }
            catch (EntryPointNotFoundException) { return Unsupported; }
        }

        /// <summary>Canonical IMM layer coordinates. Read before editing to retain volume and movement constraints.</summary>
        [StructLayout(LayoutKind.Sequential)]
        public struct SpawnArea
        {
            internal uint size, version;
            public int VolumeType, TrackingLevel;
            public uint TranslationMask;
            private uint reserved;
            public float SphereX, SphereY, SphereZ, SphereRadius;
            public float BoxMinX, BoxMinY, BoxMinZ, BoxMaxX, BoxMaxY, BoxMaxZ;
            public float X, Y, Z, Qx, Qy, Qz, Qw, Scale;
            private uint reserved1, reserved2, reserved3, reserved4;
            public bool FloorLevel { get => TrackingLevel == 0; set => TrackingLevel = value ? 0 : 1; }
        }

        [DllImport(Library)]
        private static extern int ImmAuthoring_SpawnAreaGet(int doc, int layer, ref SpawnArea area);
        [DllImport(Library)]
        private static extern int ImmAuthoring_SpawnAreaSet(int doc, int layer, in SpawnArea area);
        [DllImport(Library)]
        private static extern int ImmAuthoring_SetInitialSpawnArea(int doc, int layer);
        [DllImport(Library)]
        private static extern int ImmAuthoring_GetSpawnAreaLayerId(int doc, int index);
        [DllImport(Library)]
        private static extern int ImmAuthoring_SpawnAreaSetThumbnail(int doc, int layer, byte[] png, uint size);

        /// <summary>Resolve a playback index, or -1 for the authored initial view. Refresh after hierarchy edits.
        /// Returns a layer ID, -1 if absent or -3 for a plugin without this query.</summary>
        public static int GetSpawnAreaLayerId(int doc, int index)
        {
            try { return ImmAuthoring_GetSpawnAreaLayerId(doc, index); }
            catch (EntryPointNotFoundException) { return Unsupported; }
        }

        public static int GetSpawnArea(int doc, int layer, out SpawnArea area)
        {
            area = new SpawnArea { size = 112, version = 1 };
            try { return ImmAuthoring_SpawnAreaGet(doc, layer, ref area); }
            catch (EntryPointNotFoundException) { return Unsupported; }
        }

        public static int SetSpawnArea(int doc, int layer, SpawnArea area)
        {
            area.size = 112;
            area.version = 1;
            try { return ImmAuthoring_SpawnAreaSet(doc, layer, in area); }
            catch (EntryPointNotFoundException) { return Unsupported; }
        }

        public static int SetInitialSpawnArea(int doc, int layer)
        {
            try { return ImmAuthoring_SetInitialSpawnArea(doc, layer); }
            catch (EntryPointNotFoundException) { return Unsupported; }
        }

        /// <summary>Queue a standalone PNG replacement. Commit separately from pose and tracking edits.</summary>
        public static int SetSpawnAreaThumbnail(int doc, int layer, byte[] png)
        {
            if (png == null || png.Length == 0) return InvalidArgument;
            try { return ImmAuthoring_SpawnAreaSetThumbnail(doc, layer, png, (uint)png.Length); }
            catch (EntryPointNotFoundException) { return Unsupported; }
        }

        [DllImport(Library)]
        private static extern int ImmAuthoring_GetSoundSourceInfo(int document, int layer, out ulong version,
            out ulong bytes, out int channels);
        [DllImport(Library)]
        private static extern int ImmAuthoring_CreateSoundSwap(int document, int layer, int rate,
            int channels, byte[] pcm, int bytes, out IntPtr handle);
        [DllImport(Library)]
        private static extern int ImmAuthoring_QueueSoundSwap(int document, int layer, ulong version, IntPtr handle);
        [DllImport(Library)]
        private static extern void ImmAuthoring_ReleaseSoundSwap(IntPtr handle);

        public static int GetSoundSourceInfo(int document, int layer, out ulong version, out ulong bytes, out int channels)
        {
            version = bytes = 0;
            channels = 0;
            try { return ImmAuthoring_GetSoundSourceInfo(document, layer, out version, out bytes, out channels); }
            catch (EntryPointNotFoundException) { return Unsupported; }
        }

        /// <summary>Retains the inactive source for one layer. Dispose when dropping undo history
        /// or unloading the document. Queue and dispose on the authoring thread.</summary>
        public sealed class SoundSwap : SafeHandle
        {
            internal SoundSwap(IntPtr value) : base(IntPtr.Zero, true) => SetHandle(value);
            public override bool IsInvalid => handle == IntPtr.Zero;
            protected override bool ReleaseHandle()
            {
                ImmAuthoring_ReleaseSoundSwap(handle);
                return true;
            }

            /// <summary>Queue against the current source version, then commit separately.
            /// After presentation the same handle can restore the previous source.</summary>
            public int Queue(int document, int layer, ulong version)
            {
                if (IsClosed || IsInvalid) return InvalidArgument;
                try { return ImmAuthoring_QueueSoundSwap(document, layer, version, handle); }
                finally { GC.KeepAlive(this); }
            }
        }

        public static int CreateSoundSwap(int document, int layer, ImmAuthoringAudio audio, out SoundSwap swap)
        {
            swap = null;
            if (audio == null || audio.Encoding != ImmAuthoringAudioEncoding.Pcm16) return InvalidArgument;
            try
            {
                int result = ImmAuthoring_CreateSoundSwap(document, layer, audio.SampleRate, audio.Channels,
                    audio.NativeInput, audio.ByteCount, out var handle);
                if (result == 0) swap = new SoundSwap(handle);
                return result;
            }
            catch (EntryPointNotFoundException) { return Unsupported; }
        }

        /// <summary>Local distances, angles in radians from the sound axis and outside gain in [0,1].</summary>
        [StructLayout(LayoutKind.Sequential)]
        public struct SoundSpatial
        {
            public enum Falloff { None, Linear, Logarithmic }
            public enum Shape { None, Cone, Frustum }
            private int type;
            public Falloff Attenuation;
            public Shape Modifier;
            public float Near, Far, AngleX, AngleY, Band, Outside;
            public bool Positional { get => type == 2; set => type = value ? 2 : 0; }
        }

        [DllImport(Library)]
        private static extern int ImmAuthoring_GetSoundSpatial(int document, int layer, out SoundSpatial settings);
        [DllImport(Library)]
        private static extern int ImmAuthoring_QueueSoundSpatial(int document, int layer, ref SoundSpatial settings);

        public static int GetSoundSpatial(int document, int layer, out SoundSpatial settings)
        {
            settings = default;
            try { return ImmAuthoring_GetSoundSpatial(document, layer, out settings); }
            catch (EntryPointNotFoundException) { return Unsupported; }
        }

        public static int SetSoundSpatial(int document, int layer, SoundSpatial settings)
        {
            try { return ImmAuthoring_QueueSoundSpatial(document, layer, ref settings); }
            catch (EntryPointNotFoundException) { return Unsupported; }
        }

        public readonly struct SoundMix
        {
            public readonly float Gain;
            public readonly bool Loop, Muted, Solo;

            internal SoundMix(float gain, int loop, int muted, int solo)
            {
                Gain = gain;
                Loop = loop != 0;
                Muted = muted != 0;
                Solo = solo != 0;
            }
        }

        [DllImport(Library)]
        private static extern int ImmAuthoring_GetSoundMix(int document, int layerId,
            out float gain, out int loop, out int muted, out int solo);
        [DllImport(Library)]
        private static extern int ImmAuthoring_QueueSoundMix(int document, int layerId, float gain, int loop);
        [DllImport(Library)]
        private static extern int ImmAuthoring_SetSoundMonitor(int document, int layerId,
            int muted, int solo, float previewGain);

        public static int GetSoundMix(int document, int layerId, out SoundMix mix)
        {
            mix = default;
            try
            {
                int result = ImmAuthoring_GetSoundMix(document, layerId, out float gain, out int loop,
                    out int muted, out int solo);
                if (result == 0) mix = new SoundMix(gain, loop, muted, solo);
                return result;
            }
            catch (EntryPointNotFoundException) { return Unsupported; }
        }

        /// <summary>Queue gain (0 to 1) and looping. Commit separately.</summary>
        public static int SetSoundMix(int document, int layerId, float gain, bool loop)
        {
            try { return ImmAuthoring_QueueSoundMix(document, layerId, gain, loop ? 1 : 0); }
            catch (EntryPointNotFoundException) { return Unsupported; }
        }

        /// <summary>Immediate session-only monitoring. Omit previewGain to return to authored gain.</summary>
        public static int SetSoundMonitor(int document, int layerId, bool muted, bool solo, float previewGain = -1)
        {
            try { return ImmAuthoring_SetSoundMonitor(document, layerId, muted ? 1 : 0, solo ? 1 : 0, previewGain); }
            catch (EntryPointNotFoundException) { return Unsupported; }
        }

        [DllImport(Library)]
        private static extern int ImmAuthoring_SoundGetPeaks(int document, int layerId,
            [Out] uint[] info, uint bins, [Out] float[] peaks, uint capacity);

        /// <summary>Interleaved absolute peaks, sampled uniformly over the entire PCM source.</summary>
        public sealed class SoundWaveform
        {
            public int Channels { get; }
            public double DurationSeconds { get; }
            public bool Looping { get; private set; }

            public SoundWaveform WithLooping(bool looping)
            {
                if (Looping == looping) return this;
                var updated = (SoundWaveform)MemberwiseClone();
                updated.Looping = looping;
                return updated;
            }
            public int BinCount => Peaks.Length / Channels;
            public float[] Peaks { get; }

            internal SoundWaveform(uint[] info, float[] peaks)
            {
                DurationSeconds = info[0] / (double)info[1];
                Channels = (int)info[2];
                Looping = info[3] != 0;
                Peaks = peaks;
            }
        }

        /// <summary>Read a sound layer once per source. Encoded audio returns Unsupported.</summary>
        public static int GetSoundWaveform(int document, int layerId, out SoundWaveform waveform)
        {
            waveform = null;
            var info = new uint[4];
            try
            {
                int result = ImmAuthoring_SoundGetPeaks(document, layerId, info, 0, null, 0);
                if (result != 0) return result;
                // About four milliseconds per bin, with a bounded allocation for long recordings.
                uint bins = (uint)Math.Min(65536, Math.Ceiling(info[0] * 256.0 / info[1]));
                var peaks = new float[bins * info[2]];
                result = ImmAuthoring_SoundGetPeaks(document, layerId, info, bins, peaks, (uint)peaks.Length);
                if (result == 0) waveform = new SoundWaveform(info, peaks);
                return result;
            }
            catch (EntryPointNotFoundException) { return Unsupported; }
        }

        [DllImport(Library)]
        private static extern int ImmAuthoring_PictureCreate2D(int document, int parentLayerId, int childIndex,
            byte[] nameUtf8, uint nameLength, [In] byte[] encoded, uint byteCount, out int layerId);

        public enum PictureProjection { Plane, Equirectangular, Stereo, CubeCross, CubeStrip }

        [DllImport(Library)]
        internal static extern int ImmAuthoring_CopyPicturePixelsV1(int document, int layer, ulong revision,
            uint channels, [Out] byte[] pixels, ulong byteCount);

        [DllImport(Library)]
        private static extern int ImmAuthoring_GetPictureSettings(int document, int layer, out PictureProjection projection,
            out int locked, out int width, out int height);
        [DllImport(Library)]
        private static extern int ImmAuthoring_QueuePictureSettings(int document, int layer, PictureProjection projection, int locked);

        public static int GetPictureSettings(int document, int layer, out PictureProjection projection,
            out bool viewerLocked, out int width, out int height)
        {
            projection = default;
            viewerLocked = false;
            width = height = 0;
            try
            {
                int result = ImmAuthoring_GetPictureSettings(document, layer, out projection, out int locked, out width, out height);
                viewerLocked = result == 0 && locked != 0;
                return result;
            }
            catch (EntryPointNotFoundException) { return Unsupported; }
        }

        public static int SetPictureSettings(int document, int layer, PictureProjection projection, bool viewerLocked)
        {
            try { return ImmAuthoring_QueuePictureSettings(document, layer, projection, viewerLocked ? 1 : 0); }
            catch (EntryPointNotFoundException) { return Unsupported; }
        }

        /// <summary>Queue a world-space PNG or JPEG. Commit and wait for presentation separately.</summary>
        public static int CreatePictureLayer(int document, int parentLayerId, string name,
            byte[] encoded, out int layerId, int childIndex = -1)
        {
            layerId = -1;
            if (string.IsNullOrWhiteSpace(name) || name.IndexOf('\0') >= 0 || childIndex < -1 ||
                encoded == null || encoded.Length < 8 || encoded.Length > 32 * 1024 * 1024)
                return InvalidArgument;
            var bytes = System.Text.Encoding.UTF8.GetBytes(name);
            try
            {
                return ImmAuthoring_PictureCreate2D(document, parentLayerId, childIndex, bytes,
                    (uint)bytes.Length, encoded, (uint)encoded.Length, out layerId);
            }
            catch (EntryPointNotFoundException) { return Unsupported; }
        }

        [DllImport(Library)]
        private static extern int ImmAuthoring_SoundCreatePcm16(int document, int parentLayerId,
            byte[] nameUtf8, uint nameLength, uint sampleRate, uint channels,
            [In] byte[] pcm, uint byteCount, out int layerId);

        /// <summary>Queue one sound layer in the current document. Commit separately.</summary>
        public static int CreateSoundLayer(int document, int parentLayerId, string name,
            ImmAuthoringAudio audio, out int layerId)
        {
            layerId = -1;
            if (string.IsNullOrWhiteSpace(name) || name.IndexOf('\0') >= 0 || audio == null)
                return InvalidArgument;
            if (audio.Encoding != ImmAuthoringAudioEncoding.Pcm16 || audio.Channels > 2)
                return Unsupported;
            var bytes = System.Text.Encoding.UTF8.GetBytes(name);
            try
            {
                return ImmAuthoring_SoundCreatePcm16(document, parentLayerId, bytes, (uint)bytes.Length,
                    (uint)audio.SampleRate, (uint)audio.Channels, audio.NativeInput, (uint)audio.ByteCount, out layerId);
            }
            catch (EntryPointNotFoundException) { return Unsupported; }
        }

        [DllImport(Library)]
        private static extern int ImmAuthoring_SetPlaybackRange(int document, long startTicks, long endTicks);

        /// <summary>Loop root playback in [startTicks, endTicks) at 12600 ticks per second.
        /// Pass zero for both to clear. Does not affect paused seeks or saved data.</summary>
        public static int SetPlaybackRange(int document, long startTicks, long endTicks)
        {
            try { return ImmAuthoring_SetPlaybackRange(document, startTicks, endTicks); }
            catch (EntryPointNotFoundException) { return Unsupported; }
        }

        [DllImport(Library)]
        private static extern int ImmAuthoring_GroupSetTimeline(int document, int layer, int enabled, long durationTicks, uint repeat);

        /// <summary>Queue a non-root group's sequence settings for the next commit.
        /// Duration uses 12600 ticks per second. A positive duration and repeat zero loop indefinitely.</summary>
        public static int SetGroupTimeline(int document, int layer, bool enabled, long durationTicks, uint repeat)
        {
            if (durationTicks < 0 || layer < 0) return InvalidArgument;
            try { return ImmAuthoring_GroupSetTimeline(document, layer, enabled ? 1 : 0, durationTicks, repeat); }
            catch (EntryPointNotFoundException) { return Unsupported; }
        }

        /// <summary>Values match ImmAuthoring_PaintLayerHistory in imm_authoring.h.</summary>
        public enum PaintHistoryAction
        {
            /// <summary>Check only that the plugin exposes the operation.</summary>
            Probe = 0,
            /// <summary>Queue removal while retaining layer IDs, order and drawing handles.</summary>
            Suspend = 1,
            /// <summary>Queue restoration of the hidden ID, exchanging the pair after Flatten.</summary>
            Restore = 2,
            /// <summary>Release a suspended history entry without another commit.</summary>
            Discard = 3,
            /// <summary>After queuing baked geometry on the preceding blank paint sibling,
            /// replace the group and retain it for Undo.</summary>
            Flatten = 4
        }

        [DllImport(Library)]
        private static extern int ImmAuthoring_GetPaintLayerHistoryBytes(int document, int layer, out ulong bytes);

        /// <summary>Check whether this paint subtree can be retained and estimate its CPU payload.
        /// Budget the editor's own undo data separately. A failed estimate returns zero bytes.</summary>
        public static int GetPaintLayerHistoryBytes(int document, int layer, out ulong bytes)
        {
            bytes = 0;
            if (layer < 0) return InvalidArgument;
            try
            {
                int result = ImmAuthoring_GetPaintLayerHistoryBytes(document, layer, out ulong estimate);
                if (result == 0) bytes = estimate;
                return result;
            }
            catch (EntryPointNotFoundException) { return Unsupported; }
        }

        [DllImport(Library)]
        private static extern int ImmAuthoring_PaintLayerHistory(int document, int layer, PaintHistoryAction action);

        /// <summary>Check subtree support with GetPaintLayerHistoryBytes before suspension.
        /// Commit Suspend, Restore and Flatten and wait for presentation before changing history.
        /// Probe and Discard do not require a commit.</summary>
        public static int PaintLayerHistory(int document, int layer, PaintHistoryAction action)
        {
            if (layer < 0 || (uint)action > (uint)PaintHistoryAction.Flatten) return InvalidArgument;
            try { return ImmAuthoring_PaintLayerHistory(document, layer, action); }
            catch (EntryPointNotFoundException) { return Unsupported; }
        }

        // Limits from imm_authoring.h, checked before allocating point buffers.
        private const int MaxStrokes = 65536;
        private const int MaxStrokePoints = 8192;
        private const int MaxDrawingPoints = 1048576;

        public enum CommitState { Unknown, Queued, Preparing, Prepared, Presented, Rejected }

        [StructLayout(LayoutKind.Sequential)]
        public struct Revisions
        {
            internal uint Size, Version;
            public ulong Requested, Prepared, Presented;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct CommitStatus
        {
            internal uint Size, Version;
            public ulong Revision;
            public CommitState State;
            public int Result;
            public uint Command;
            private uint reserved;
            public ulong Target;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct StrokeInfo
        {
            internal uint Size, Version;
            public uint StrokeCount, PointCount;
            public BrushSectionType Brush;
            public VisibilityType Visibility;
            public int ColorSpace, Flipped;
            public float BiggestStroke;
        }

        [DllImport(Library)]
        private static extern int ImmAuthoring_DrawingReadStroke(int document, int layer, ulong drawing,
            ulong revision, uint index, ref StrokeInfo info, uint capacity, [Out] PointNative[] points);

        [DllImport(Library)]
        private static extern int ImmAuthoring_DrawingReadStrokeV2(int document, int layer, ulong drawing,
            ulong revision, uint index, ref StrokeInfo info, uint capacity, [Out] PointNative[] points, out uint sourceId);

        private static bool legacyStrokeReader;

        public enum QueryShape : uint { Nearest, Sphere, SweptSphere, Box }

        [Flags]
        public enum QueryFlags : uint
        {
            None = 0,
            CurrentExposure = 1,
            Eye = 2,
            BoundsOnly = 4
        }

        /// <summary>Drawing-local units. Box axes must be orthonormal. Radius is a surface tolerance.</summary>
        [StructLayout(LayoutKind.Sequential)]
        public struct StrokeQuery
        {
            public QueryShape Shape;
            public QueryFlags Flags;
            public UnityEngine.Vector3 From;
            public float Radius;
            public UnityEngine.Vector3 To, Eye, HalfSize, AxisX, AxisY;

            /// <summary>Convert a world query using an IMM placement inverse (uniform scale, optional reflection).</summary>
            public StrokeQuery ToDrawingSpace(UnityEngine.Matrix4x4 inverse)
            {
                var value = this;
                float scale = inverse.MultiplyVector(UnityEngine.Vector3.right).magnitude;
                value.From = inverse.MultiplyPoint3x4(From);
                value.To = inverse.MultiplyPoint3x4(To);
                value.Eye = inverse.MultiplyPoint3x4(Eye);
                value.Radius *= scale;
                value.HalfSize *= scale;
                if (Shape == QueryShape.Box)
                {
                    value.AxisX = inverse.MultiplyVector(AxisX).normalized;
                    value.AxisY = inverse.MultiplyVector(AxisY).normalized;
                }
                return value;
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct StrokeHit
        {
            public ulong Drawing;
            public uint Ordinal, Segment;
            public float Fraction, DistanceSquared;
            public UnityEngine.Vector3 Position;
            public int Layer;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct StrokeQueryStats
        {
            public uint Count, Candidates, Indexed, IndexBytes, Built, RefitLeaves;
        }

        [DllImport(Library)]
        private static extern int ImmAuthoring_QueryStrokesV1(int document, int layer, ulong drawing, ulong revision,
            ref StrokeQuery query, [Out] StrokeHit[] hits, uint capacity, out StrokeQueryStats stats);

        /// <summary>
        /// Query one attached drawing without point readback. Use the presented revision.
        /// Reuse the hits array. If Count exceeds its length, grow and retry at the same revision.
        /// Nearest returns at most one hit. BoundsOnly returns candidate identities only.
        /// </summary>
        public static int QueryStrokes(int document, int layer, ulong drawing, ulong revision,
            StrokeQuery query, StrokeHit[] hits, out StrokeQueryStats stats)
        {
            try
            {
                return ImmAuthoring_QueryStrokesV1(document, layer, drawing, revision, ref query, hits,
                    (uint)(hits?.Length ?? 0), out stats);
            }
            catch (EntryPointNotFoundException) { stats = default; return Unsupported; }
        }

        /// <summary>Get the stroke count and packing scale, including for empty drawings.</summary>
        public static int GetDrawingInfo(int document, int layer, ulong drawing, ulong revision, out StrokeInfo info)
            => QueryStroke(document, layer, drawing, revision, uint.MaxValue, out info);

        private static int QueryStroke(int document, int layer, ulong drawing, ulong revision, uint index,
            out StrokeInfo info)
        {
            info = new StrokeInfo { Size = (uint)Marshal.SizeOf<StrokeInfo>(), Version = 1 };
            try
            {
                return ImmAuthoring_DrawingReadStroke(document, layer, drawing, revision, index, ref info, 0, null);
            }
            catch (EntryPointNotFoundException) { return Unsupported; }
        }

        /// <summary>Copy a stroke from an attached static drawing loaded with RetainStrokePoints.
        /// A stale presented revision fails without returning any points.</summary>
        public static int ReadStroke(int document, int layer, ulong drawing, ulong revision, int index,
            out Stroke stroke, out StrokeInfo info)
        {
            stroke = default;
            info = default;
            if (index < 0) return InvalidArgument;
            int result = QueryStroke(document, layer, drawing, revision, (uint)index, out info);
            if (result != 0) return result;
            if (info.PointCount > MaxStrokePoints) return Unsupported;
            var source = new PointNative[info.PointCount];
            uint sourceId = 0;
            if (!legacyStrokeReader)
            {
                try
                {
                    result = ImmAuthoring_DrawingReadStrokeV2(document, layer, drawing, revision, (uint)index,
                        ref info, info.PointCount, source, out sourceId);
                }
                catch (EntryPointNotFoundException) { legacyStrokeReader = true; }
            }
            if (legacyStrokeReader)
                result = ImmAuthoring_DrawingReadStroke(document, layer, drawing, revision, (uint)index,
                    ref info, info.PointCount, source);
            if (result != 0) return result;
            var points = new PaintPoint[source.Length];
            for (int i = 0; i < points.Length; ++i)
            {
                var p = source[i];
                points[i] = new PaintPoint
                {
                    Position = new UnityEngine.Vector3(p.Px, p.Py, p.Pz),
                    Normal = new UnityEngine.Vector3(p.Nx, p.Ny, p.Nz),
                    Direction = new UnityEngine.Vector3(p.Dx, p.Dy, p.Dz),
                    Color = new UnityEngine.Color(p.R, p.G, p.B, p.A),
                    Alpha = p.A, Width = p.Width, Length = p.Length, Time = p.Time
                };
            }
            stroke = new Stroke(info.Brush, info.Visibility, points, sourceId);
            return 0;
        }

        [DllImport(Library)]
        private static extern int ImmAuthoring_PaintSaveVersion();

        [DllImport(Library)]
        private static extern int ImmAuthoring_SavePaintToMemory(int document, ulong revision,
            out IntPtr bytes, out ulong size);

        [DllImport(Library)]
        private static extern int ImmAuthoring_PublishImmV1(int document, ulong revision, uint flags,
            out IntPtr bytes, out ulong size);

        [DllImport(Library)]
        private static extern int ImmAuthoring_PublishImmV2(int document, ulong revision, uint flags,
            [In] int[] excluded, uint count, out IntPtr bytes, out ulong size);

        [DllImport(Library)]
        private static extern void ImmAuthoring_ReleasePaintSave(IntPtr bytes);

        public static bool SupportsPaintSave => SaveVersion >= 1;
        public static bool SupportsSceneSave => SaveVersion >= 2;

        private static int SaveVersion
        {
            get
            {
                try { return ImmAuthoring_PaintSaveVersion(); }
                catch (EntryPointNotFoundException) { return 0; }
            }
        }

        /// <summary>Write an independent IMM file from a presented, idle document loaded with
        /// RetainStrokePoints. Supports static drawings, exposures, paint repeats and version 2 timeline keys.
        /// SupportsSceneSave adds hierarchy, layer properties and spawn areas. Restore hidden
        /// base layers before saving. Animated visibility is independent of base visibility.
        /// Returns native result codes. File errors throw. An existing destination is never overwritten.</summary>
        public static int SavePaintCopy(int document, ulong revision, string path)
            => SaveCopy(document, revision, path, null);

        /// <summary>Publish playback content. Optional extensions leave ordinary groups in legacy players.</summary>
        public static int PublishImm(int document, ulong revision, string path, bool cameras = true, bool models = true)
            => SaveCopy(document, revision, path, (cameras ? 1u : 0u) | (models ? 2u : 0u));

        internal static int SaveCopy(int document, ulong revision, string path, uint? publishFlags, int[] excluded = null)
        {
            if (string.IsNullOrWhiteSpace(path)) return InvalidArgument;
            if (!SupportsPaintSave) return Unsupported;
            string destination = Path.GetFullPath(path);
            string temp = Path.Combine(Path.GetDirectoryName(destination), Path.GetRandomFileName());
            IntPtr bytes;
            ulong size;
            int result;
            try
            {
                result = publishFlags.HasValue && excluded?.Length > 0
                    ? ImmAuthoring_PublishImmV2(document, revision, publishFlags.Value, excluded,
                        (uint)excluded.Length, out bytes, out size)
                    : publishFlags.HasValue
                    ? ImmAuthoring_PublishImmV1(document, revision, publishFlags.Value, out bytes, out size)
                    : ImmAuthoring_SavePaintToMemory(document, revision, out bytes, out size);
            }
            catch (EntryPointNotFoundException) { return Unsupported; }
            if (result != 0) return result;
            bool created = false;
            try
            {
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    created = true;
                    var buffer = new byte[65536];
                    IntPtr cursor = bytes;
                    while (size > 0)
                    {
                        int count = (int)Math.Min((ulong)buffer.Length, size);
                        Marshal.Copy(cursor, buffer, 0, count);
                        stream.Write(buffer, 0, count);
                        cursor = IntPtr.Add(cursor, count);
                        size -= (ulong)count;
                    }
                }
                File.Move(temp, destination);
                created = false;
                return 0;
            }
            finally
            {
                ImmAuthoring_ReleasePaintSave(bytes);
                if (created) File.Delete(temp);
            }
        }

        public readonly struct Stroke
        {
            public readonly BrushSectionType Brush;
            public readonly VisibilityType Visibility;
            public readonly PaintPoint[] Points;
            internal readonly uint SourceId;

            public Stroke WithPoints(PaintPoint[] points) => new Stroke(Brush, Visibility, points, SourceId);

            public Stroke(BrushSectionType brush, VisibilityType visibility, PaintPoint[] points)
                : this(brush, visibility, points, 0) { }

            internal Stroke(BrushSectionType brush, VisibilityType visibility, PaintPoint[] points, uint sourceId)
            {
                SourceId = sourceId;
                Brush = brush;
                Visibility = visibility;
                Points = points;
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Element
        {
            public uint Size, Version;
            public BrushSectionType Brush;
            public VisibilityType Visibility;
            public uint Count, Reserved;
            public IntPtr Points;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Geometry
        {
            public uint Size, Version, Count, Reserved;
            public IntPtr Elements;
            public float BiggestStroke;
            public int ColorSpace, Flipped;
            public uint Reserved1;
        }

        [DllImport(Library)]
        private static extern int ImmAuthoring_LoadProjectV1(IntPtr sequence);

        [DllImport(Library)]
        private static extern int ImmAuthoring_ProjectVersion();

        [DllImport(Library, EntryPoint = "ImmAuthoring_AdoptProjectPaintV1")]
        internal static extern int AdoptProjectPaint(int document, out uint frameRate);

        public static bool SupportsProjectEditing
        {
            get
            {
                try { return ImmAuthoring_ProjectVersion() >= 3; }
                catch (EntryPointNotFoundException) { return false; }
                catch (DllNotFoundException) { return false; }
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ProjectModel
        {
            public uint Layer, Flags;
            public ulong Size;
            public IntPtr Data;
        }

        [DllImport(Library)]
        private static extern int ImmAuthoring_LoadProjectV2(IntPtr sequence, [In] ProjectModel[] models, uint count);

        [DllImport(Library)]
        private static extern int ImmAuthoring_CaptureModelV1(int document, int layer, ulong revision,
            out IntPtr bytes, out ulong size, out uint flags);

        internal static void ReadModel(int document, int layer, ulong revision, SharpQuill.LayerModel model)
        {
            int code = ImmAuthoring_CaptureModelV1(document, layer, revision, out var bytes, out ulong size, out uint flags);
            if (code != 0) throw new InvalidOperationException($"Cannot capture model ({code}).");
            try
            {
                model.MeshData = new byte[checked((int)size)];
                Marshal.Copy(bytes, model.MeshData, 0, model.MeshData.Length);
                model.ShadingModel = (SharpQuill.ModelShadingMode)(flags & 1);
                model.RenderWireFrame = (flags & 2) != 0;
            }
            finally { ImmAuthoring_ReleasePaintSave(bytes); }
        }

        internal static int LoadProject(ImmAuthoringSnapshot layout, QuillPaintProject project)
        {
            var result = ImmAuthoringCompiler.CompileLayout(layout);
            if (!result.Succeeded) throw new InvalidOperationException(result.Message);
            using var sequence = result.Value;
            var models = new System.Collections.Generic.List<ProjectModel>();
            var pins = new System.Collections.Generic.List<GCHandle>();
            try
            {
                for (int i = 0; i < layout.Layers.Count; ++i)
                {
                    if (!(project.SourceLayer(layout.Layers[i].Id) is SharpQuill.LayerModel model)) continue;
                    var pin = GCHandle.Alloc(model.MeshData, GCHandleType.Pinned);
                    pins.Add(pin);
                    models.Add(new ProjectModel
                    {
                        Layer = (uint)i + 1, Size = (ulong)model.MeshData.Length, Data = pin.AddrOfPinnedObject(),
                        Flags = (uint)model.ShadingModel | (model.RenderWireFrame ? 2u : 0u)
                    });
                }
                return models.Count == 0 ? ImmAuthoring_LoadProjectV1(sequence.Handle)
                    : ImmAuthoring_LoadProjectV2(sequence.Handle, models.ToArray(), (uint)models.Count);
            }
            catch (EntryPointNotFoundException)
            {
                throw new NotSupportedException("Direct Quill editing requires an updated native IMM plugin.");
            }
            finally { foreach (var pin in pins) pin.Free(); }
        }

        [DllImport(Library, EntryPoint = "ImmAuthoring_Attach")]
        public static extern int Attach(int document);

        [DllImport(Library, EntryPoint = "ImmAuthoring_Detach")]
        public static extern int Detach(int document);

        [DllImport(Library, EntryPoint = "ImmAuthoring_DiscardPending")]
        public static extern int DiscardPending(int document);

        [DllImport(Library, EntryPoint = "ImmAuthoring_Commit")]
        public static extern int Commit(int document, out ulong revision);

        /// <summary>Publish a visibility edit and its associated timing and pose keys on one layer atomically.
        /// Queue visibility first. Action keys require a separate normal commit.</summary>
        [DllImport(Library, EntryPoint = "ImmAuthoring_CommitClip")]
        public static extern int CommitClip(int document, out ulong revision);

        /// <summary>Publish one transform, opacity or visibility channel across layers in one revision.</summary>
        [DllImport(Library, EntryPoint = "ImmAuthoring_CommitKeyGroup")]
        public static extern int CommitKeyGroup(int document, out ulong revision);

        public static int GetCommitStatus(int document, ulong revision, out CommitStatus status)
        {
            status = new CommitStatus { Size = (uint)Marshal.SizeOf<CommitStatus>(), Version = 1 };
            return ImmAuthoring_GetCommitStatus(document, revision, ref status);
        }

        public static int GetRevisions(int document, out Revisions revisions)
        {
            revisions = new Revisions { Size = (uint)Marshal.SizeOf<Revisions>(), Version = 1 };
            return ImmAuthoring_GetRevisions(document, ref revisions);
        }

        [DllImport(Library, EntryPoint = "ImmAuthoring_DrawingGetHandle")]
        public static extern int GetDrawing(int document, int layer, int drawingIndex, out ulong drawing);

        /// <summary>Initialise a freshly reserved handle before mapping it to blank frames in the same commit.</summary>
        public static int SetBlankDrawingGeometry(int document, int layer, ulong drawing)
        {
            var blank = new Geometry { Size = (uint)Marshal.SizeOf<Geometry>(), Version = 1, BiggestStroke = 1 };
            return ImmAuthoring_DrawingSetGeometry(document, layer, drawing, ref blank);
        }

        [DllImport(Library, EntryPoint = "ImmAuthoring_DrawingCreate")]
        public static extern int CreateDrawing(int document, int layer, out ulong drawing);

        [DllImport(Library, EntryPoint = "ImmAuthoring_DrawingDestroy")]
        public static extern int DestroyDrawing(int document, int layer, ulong drawing);

        [DllImport(Library, EntryPoint = "ImmAuthoring_FrameGetDrawingHandle")]
        public static extern int GetFrameDrawing(int document, int layer, int frame, out ulong drawing);

        [DllImport(Library, EntryPoint = "ImmAuthoring_FrameSetHandle")]
        public static extern int SetFrameDrawing(int document, int layer, int frame, ulong drawing);

        /// <summary>Repeated handles hold a drawing. An empty array clears the sequence.</summary>
        public static int SetFrameSequence(int document, int layer, ulong[] drawings)
        {
            if (drawings == null) return InvalidArgument;
            return ImmAuthoring_FrameSequenceSetHandles(document, layer, drawings, (uint)drawings.Length);
        }

        internal static bool TrySetStrokeColors(int document, int layer, ulong drawing, ulong revision,
            int strokeIndex, PaintPoint[] points)
        {
            if (s_StrokeColorsUnavailable) return false;
            var rgba = new float[points.Length * 4];
            WriteStrokeColors(points, rgba, 0);
            try
            {
                return ImmAuthoring_DrawingSetStrokeColors(document, layer, drawing, revision, (uint)strokeIndex,
                    (uint)points.Length, rgba) == 0;
            }
            catch (EntryPointNotFoundException)
            {
                s_StrokeColorsUnavailable = true;
                return false;
            }
        }

        internal static bool TrySetStrokeColorBatch(int document, int layer, ulong drawing, ulong revision,
            int[] indices, Stroke[] strokes)
            => QueueColors(document, layer, drawing, revision, indices, strokes, true) == 0;

        /// <summary>Supply one stroke per target index, in order. Only point colours are used.</summary>
        public static int SetStrokeColorBatch(int document, int layer, ulong drawing, ulong revision,
            int[] indices, Stroke[] strokes)
            => QueueColors(document, layer, drawing, revision, indices, strokes, false);

        private static int QueueColors(int document, int layer, ulong drawing, ulong revision,
            int[] indices, Stroke[] strokes, bool fullDrawing)
        {
            if (s_StrokeColorBatchUnavailable) return Unsupported;
            if (strokes == null || indices == null || indices.Length == 0 || indices.Length > MaxStrokes ||
                (!fullDrawing && indices.Length != strokes.Length))
                return InvalidArgument;
            var edits = new StrokeColorEdit[indices.Length];
            int pointCount = 0;
            for (int i = 0; i < indices.Length; ++i)
            {
                int index = fullDrawing ? indices[i] : i;
                if ((uint)index >= strokes.Length || (uint)indices[i] >= MaxStrokes) return InvalidArgument;
                int count = strokes[index].Points?.Length ?? 0;
                if (count < 2 || count > MaxStrokePoints || count > MaxDrawingPoints - pointCount)
                    return InvalidArgument;
                edits[i] = new StrokeColorEdit { StrokeIndex = (uint)indices[i], PointCount = (uint)count };
                pointCount += count;
            }

            var rgba = new float[pointCount * 4];
            int offset = 0;
            for (int i = 0; i < indices.Length; ++i)
            {
                var points = strokes[fullDrawing ? indices[i] : i].Points;
                WriteStrokeColors(points, rgba, offset);
                offset += points.Length * 4;
            }

            try
            {
                return ImmAuthoring_DrawingSetStrokeColorBatch(document, layer, drawing, revision,
                    (uint)edits.Length, edits, (uint)rgba.Length, rgba);
            }
            catch (EntryPointNotFoundException)
            {
                s_StrokeColorBatchUnavailable = true;
                return Unsupported;
            }
        }

        private static void WriteStrokeColors(PaintPoint[] points, float[] rgba, int offset)
        {
            for (int i = 0; i < points.Length; ++i)
            {
                int start = offset + 4 * i;
                rgba[start] = points[i].Color.r;
                rgba[start + 1] = points[i].Color.g;
                rgba[start + 2] = points[i].Color.b;
                rgba[start + 3] = points[i].Alpha;
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct StrokeColorEdit
        {
            public uint StrokeIndex;
            public uint PointCount;
        }

        [DllImport(Library)]
        private static extern int ImmAuthoring_DrawingSetStrokeColorBatch(int document, int layer, ulong drawing,
            ulong revision, uint editCount, [In] StrokeColorEdit[] edits, uint rgbaCount, [In] float[] rgba);

        private static bool s_StrokeColorsUnavailable;
        private static bool s_StrokeColorBatchUnavailable;

        [DllImport(Library)]
        private static extern int ImmAuthoring_DrawingSetStrokeColors(int document, int layer, ulong drawing,
            ulong revision, uint strokeIndex, uint pointCount, [In] float[] rgba);

        /// <summary>Replace the entire drawing. Native code copies all stroke data before returning.</summary>
        public static int SetDrawingGeometry(int document, int layer, ulong drawing, Stroke[] strokes,
            float biggestStroke, bool gamma = false, bool flipped = false) =>
            QueueDrawingGeometry(document, layer, drawing, strokes, biggestStroke, gamma, flipped, null);

        // Only valid between CreateDrawing and the frame mapping in the same batch.
        // Empty geometry is not an erase operation for a published drawing.
        internal static int InitializeBlankDrawing(int document, int layer, ulong drawing, bool gamma)
        {
            var blank = new Geometry
            {
                Size = (uint)Marshal.SizeOf<Geometry>(), Version = 1,
                BiggestStroke = 1f, ColorSpace = gamma ? 1 : 0
            };
            return ImmAuthoring_DrawingSetGeometry(document, layer, drawing, ref blank);
        }

        internal static bool TryAppendStroke(int document, int layer, ulong drawing, ulong revision, Stroke stroke,
            float biggestStroke, bool gamma)
        {
            if (s_TailEditsUnavailable) return false;
            try
            {
                return QueueDrawingGeometry(document, layer, drawing, new[] { stroke }, biggestStroke,
                    gamma, false, revision) == 0;
            }
            catch (EntryPointNotFoundException)
            {
                s_TailEditsUnavailable = true;
                return false;
            }
        }

        internal static bool TryRemoveAppendedStroke(int document, int layer, ulong drawing, ulong revision, int index)
        {
            if (s_TailEditsUnavailable) return false;
            try
            {
                return ImmAuthoring_DrawingRemoveAppendedStroke(document, layer, drawing, revision, (uint)index) == 0;
            }
            catch (EntryPointNotFoundException)
            {
                s_TailEditsUnavailable = true;
                return false;
            }
        }

        /// <summary>Queue indexed erasure using the existing packing scale, given a width bound that fits it.</summary>
        public static bool TryEraseStroke(int document, int layer, ulong drawing, ulong revision, int index,
            float biggestStroke)
        {
            if (s_SectionEditsUnavailable || index < 0) return false;
            try
            {
                return ImmAuthoring_DrawingEraseStroke(document, layer, drawing, revision, (uint)index,
                    biggestStroke) == 0;
            }
            catch (EntryPointNotFoundException)
            {
                s_SectionEditsUnavailable = true;
                return false;
            }
        }

        /// <summary>Queue indexed insertion using the existing packing scale, given a width bound that fits it.</summary>
        public static bool TryInsertStroke(int document, int layer, ulong drawing, ulong revision, int index,
            Stroke stroke, float biggestStroke, bool gamma = false, bool flipped = false)
        {
            if (s_SectionEditsUnavailable || index < 0) return false;
            try
            {
                return QueueDrawingGeometry(document, layer, drawing, new[] { stroke }, biggestStroke,
                    gamma, flipped, revision, index) == 0;
            }
            catch (EntryPointNotFoundException)
            {
                s_SectionEditsUnavailable = true;
                return false;
            }
        }

        [DllImport(Library)]
        private static extern int ImmAuthoring_SetGripMask(int document, int layer, ulong drawing,
            ulong revision, [In] int[] indices, uint count);

        /// <summary>Temporarily hide increasing stroke ordinals in one static drawing.
        /// Use the presented revision. This does not queue an edit or alter Undo.</summary>
        public static int SetGripMask(int document, int layer, ulong drawing, ulong revision, int[] indices)
        {
            if (!ValidIndices(indices)) return InvalidArgument;
            try
            {
                return ImmAuthoring_SetGripMask(document, layer, drawing, revision, indices, (uint)indices.Length);
            }
            catch (EntryPointNotFoundException) { return Unsupported; }
        }

        /// <summary>Clear every transient stroke mask on this document, including on cancellation.</summary>
        public static int ClearGripMasks(int document)
        {
            try { return ImmAuthoring_SetGripMask(document, 0, 0, 0, null, 0); }
            catch (EntryPointNotFoundException) { return Unsupported; }
        }

        private static bool ValidIndices(int[] indices)
        {
            if (indices == null || indices.Length == 0 || indices.Length > MaxStrokes) return false;
            for (int i = 0; i < indices.Length; ++i)
                if ((uint)indices[i] >= MaxStrokes || (i > 0 && indices[i] <= indices[i - 1])) return false;
            return true;
        }

        /// <summary>Replace one compatible stroke per increasing index, keeping the drawing's packing scale.</summary>
        public static int ReplaceStrokes(int document, int layer, ulong drawing, ulong revision,
            int[] indices, Stroke[] strokes, float biggestStroke, bool gamma = false, bool flipped = false)
        {
            if (!ValidIndices(indices) || strokes?.Length != indices.Length) return InvalidArgument;
            if (s_ReplacementsUnavailable) return Unsupported;
            try
            {
                return QueueDrawingGeometry(document, layer, drawing, strokes, biggestStroke, gamma, flipped,
                    revision, replacementIndices: indices);
            }
            catch (EntryPointNotFoundException)
            {
                s_ReplacementsUnavailable = true;
                return Unsupported;
            }
        }

        /// <summary>Remove original indices and insert one stroke per final index. Both lists must increase.</summary>
        public static int SpliceStrokes(int document, int layer, ulong drawing, ulong revision,
            int[] removed, int[] inserted, Stroke[] strokes, float biggestStroke, bool gamma = false, bool flipped = false)
        {
            if (!ValidIndices(removed) || !ValidIndices(inserted) || strokes?.Length != inserted.Length)
                return InvalidArgument;
            if (s_SpliceUnavailable) return Unsupported;
            try
            {
                return QueueDrawingGeometry(document, layer, drawing, strokes, biggestStroke, gamma, flipped,
                    revision, insertionIndices: inserted, removed: removed);
            }
            catch (EntryPointNotFoundException)
            {
                s_SpliceUnavailable = true;
                return Unsupported;
            }
        }

        internal static bool TryReplaceStrokes(int document, int layer, ulong drawing, ulong revision,
            int[] indices, Stroke[] strokes, float biggestStroke, bool gamma)
        {
            if (s_ReplacementsUnavailable) return false;
            var selected = new Stroke[indices.Length];
            for (int i = 0; i < indices.Length; ++i) selected[i] = strokes[indices[i]];
            return ReplaceStrokes(document, layer, drawing, revision, indices, selected, biggestStroke, gamma) == 0;
        }

        /// <summary>Insert one stroke per increasing final index at the expected revision.</summary>
        public static int InsertStrokes(int document, int layer, ulong drawing, ulong revision,
            int[] indices, Stroke[] strokes, float biggestStroke, bool gamma = false, bool flipped = false)
        {
            if (!ValidIndices(indices) || strokes?.Length != indices.Length) return InvalidArgument;
            if (s_BatchEditsUnavailable) return Unsupported;
            try
            {
                return QueueDrawingGeometry(document, layer, drawing, strokes, biggestStroke, gamma, flipped,
                    revision, insertionIndices: indices);
            }
            catch (EntryPointNotFoundException)
            {
                s_BatchEditsUnavailable = true;
                return Unsupported;
            }
        }

        /// <summary>Remove increasing original indices together at the expected revision.</summary>
        public static int EraseStrokes(int document, int layer, ulong drawing, ulong revision,
            int[] indices, float biggestStroke)
        {
            if (!ValidIndices(indices)) return InvalidArgument;
            if (s_BatchEditsUnavailable) return Unsupported;
            try
            {
                return ImmAuthoring_DrawingEraseStrokes(document, layer, drawing, revision, indices,
                    (uint)indices.Length, biggestStroke);
            }
            catch (EntryPointNotFoundException)
            {
                s_BatchEditsUnavailable = true;
                return Unsupported;
            }
        }

        internal static bool TryEditSections(int document, int layer, ulong drawing, ulong revision,
            int[] indices, Stroke[] resultForInsertion, float biggestStroke, bool gamma, int[] removed)
        {
            if (resultForInsertion == null)
                return EraseStrokes(document, layer, drawing, revision, indices, biggestStroke) == 0;
            var inserted = new Stroke[indices.Length];
            for (int i = 0; i < indices.Length; ++i) inserted[i] = resultForInsertion[indices[i]];
            return removed != null
                ? SpliceStrokes(document, layer, drawing, revision, removed, indices, inserted, biggestStroke, gamma) == 0
                : InsertStrokes(document, layer, drawing, revision, indices, inserted, biggestStroke, gamma) == 0;
        }

        private static bool s_SpliceUnavailable;
        private static bool s_BatchEditsUnavailable;
        private static bool s_ReplacementsUnavailable;
        private static bool s_TailEditsUnavailable;
        private static bool s_SectionEditsUnavailable;

        /// <summary>Check stroke and point counts before allocating a destination drawing.</summary>
        public static bool FitsDrawingLimits(Stroke[] strokes)
        {
            if (strokes == null || strokes.Length == 0 || strokes.Length > MaxStrokes)
                return false;

            int totalPoints = 0;
            foreach (Stroke stroke in strokes)
            {
                int count = stroke.Points?.Length ?? 0;
                if (count < 2 || count > MaxStrokePoints || count > MaxDrawingPoints - totalPoints)
                    return false;
                totalPoints += count;
            }
            return true;
        }

        private static int QueueDrawingGeometry(int document, int layer, ulong drawing, Stroke[] strokes,
            float biggestStroke, bool gamma, bool flipped, ulong? expectedRevision, int? insertionIndex = null,
            int[] replacementIndices = null, int[] insertionIndices = null, int[] removed = null)
        {
            if (!FitsDrawingLimits(strokes)) return InvalidArgument;

            var elements = new Element[strokes.Length];
            var pins = new GCHandle[strokes.Length];
            GCHandle elementPin = default;
            try
            {
                for (int i = 0; i < strokes.Length; i++)
                {
                    Stroke stroke = strokes[i];
                    var points = ImmAuthoringCompiler.ToNative(stroke.Points);
                    pins[i] = GCHandle.Alloc(points, GCHandleType.Pinned);
                    elements[i] = new Element
                    {
                        Size = (uint)Marshal.SizeOf<Element>(), Version = stroke.SourceId == 0 ? 1u : 2u,
                        Reserved = stroke.SourceId,
                        Brush = stroke.Brush, Visibility = stroke.Visibility,
                        Count = (uint)points.Length, Points = pins[i].AddrOfPinnedObject()
                    };
                }
                elementPin = GCHandle.Alloc(elements, GCHandleType.Pinned);
                var geometry = new Geometry
                {
                    Size = (uint)Marshal.SizeOf<Geometry>(), Version = 1,
                    Count = (uint)elements.Length, Elements = elementPin.AddrOfPinnedObject(),
                    BiggestStroke = biggestStroke, ColorSpace = gamma ? 1 : 0, Flipped = flipped ? 1 : 0
                };
                if (removed != null)
                    return ImmAuthoring_DrawingSpliceStrokes(document, layer, drawing, expectedRevision.Value,
                        removed, (uint)removed.Length, insertionIndices, ref geometry);
                if (insertionIndices != null)
                    return ImmAuthoring_DrawingInsertStrokes(document, layer, drawing, expectedRevision.Value,
                        insertionIndices, ref geometry);
                if (replacementIndices != null)
                    return ImmAuthoring_DrawingReplaceStrokes(document, layer, drawing, expectedRevision.Value,
                        replacementIndices, ref geometry);
                if (insertionIndex.HasValue)
                    return ImmAuthoring_DrawingInsertStroke(document, layer, drawing, expectedRevision.Value,
                        (uint)insertionIndex.Value, ref geometry);
                if (expectedRevision.HasValue)
                    return ImmAuthoring_DrawingAppendStroke(document, layer, drawing, expectedRevision.Value, ref geometry);
                return ImmAuthoring_DrawingSetGeometry(document, layer, drawing, ref geometry);
            }
            finally
            {
                if (elementPin.IsAllocated) elementPin.Free();
                foreach (GCHandle pin in pins)
                    if (pin.IsAllocated) pin.Free();
            }
        }

        [DllImport(Library)]
        private static extern int ImmAuthoring_GetCommitStatus(int document, ulong revision, ref CommitStatus status);
        [DllImport(Library)]
        private static extern int ImmAuthoring_GetRevisions(int document, ref Revisions revisions);
        [DllImport(Library)]
        private static extern int ImmAuthoring_FrameSequenceSetHandles(int document, int layer, [In] ulong[] drawings, uint count);
        [DllImport(Library)]
        private static extern int ImmAuthoring_DrawingSetGeometry(int document, int layer, ulong drawing, ref Geometry geometry);
        [DllImport(Library)]
        private static extern int ImmAuthoring_DrawingAppendStroke(int document, int layer, ulong drawing,
            ulong revision, ref Geometry geometry);
        [DllImport(Library)]
        private static extern int ImmAuthoring_DrawingRemoveAppendedStroke(int document, int layer, ulong drawing,
            ulong revision, uint index);
        [DllImport(Library)]
        private static extern int ImmAuthoring_DrawingEraseStroke(int document, int layer, ulong drawing,
            ulong revision, uint index, float biggestStroke);
        [DllImport(Library)]
        private static extern int ImmAuthoring_DrawingInsertStroke(int document, int layer, ulong drawing,
            ulong revision, uint index, ref Geometry geometry);
        [DllImport(Library)]
        private static extern int ImmAuthoring_DrawingEraseStrokes(int document, int layer, ulong drawing,
            ulong revision, [In] int[] indices, uint count, float biggestStroke);
        [DllImport(Library)]
        private static extern int ImmAuthoring_DrawingSpliceStrokes(int document, int layer, ulong drawing,
            ulong revision, [In] int[] removed, uint removedCount, [In] int[] inserted, ref Geometry geometry);
        [DllImport(Library)]
        private static extern int ImmAuthoring_DrawingInsertStrokes(int document, int layer, ulong drawing,
            ulong revision, [In] int[] indices, ref Geometry geometry);
        [DllImport(Library)]
        private static extern int ImmAuthoring_DrawingReplaceStrokes(int document, int layer, ulong drawing,
            ulong revision, [In] int[] indices, ref Geometry geometry);
    }
}
