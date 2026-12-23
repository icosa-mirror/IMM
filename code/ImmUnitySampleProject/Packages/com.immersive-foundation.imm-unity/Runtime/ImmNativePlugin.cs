using System;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;

namespace ImmPlayer
{
    /// <summary>
    /// Native P/Invoke declarations for the ImmUnityPlugin DLL
    /// </summary>
    public static class ImmNativePlugin
    {
#if UNITY_IOS && !UNITY_EDITOR
        private const string DllName = "__Internal";
#else
        private const string DllName = "ImmUnityPlugin";
#endif

        static ImmNativePlugin() => ImmNativeLogging.Register("IMM", GetNativeLogMessage);

        internal static void InitializeDiagnostics() { }

        [DllImport(DllName)]
        public static extern int GetEditableLayerStates(int docId, [Out] EditableLayerState[] states, int capacity);

        [DllImport(DllName, EntryPoint = "GetPaintLayerCosts")]
        private static extern int ReadPaintLayerCosts(int docId, [Out] PaintLayerCost[] costs, int capacity);
        private static bool missingLayerCosts;

        /// <summary>Visible, loaded paint layers at the evaluated playhead. Returns the required
        /// capacity (only the supplied prefix is written), or -1 if unavailable. Pass null to size.</summary>
        public static int GetPaintLayerCosts(int docId, PaintLayerCost[] costs)
        {
            if (missingLayerCosts) return -1;
            try { return ReadPaintLayerCosts(docId, costs, costs?.Length ?? 0); }
            catch (EntryPointNotFoundException)
            {
                missingLayerCosts = true;
                return -1;
            }
        }

        [DllImport(DllName)]
        private static extern int GetNativeLogMessage([Out] byte[] buffer, int capacity, out int severity);

        #region Unity Plugin Callbacks

        [DllImport(DllName)]
        public static extern IntPtr GetRenderEventFunc();

        [DllImport(DllName)]
        public static extern IntPtr GetRenderEventAndDataFunc();

        [DllImport(DllName)]
        public static extern int ConfigureVulkanRenderEvent(int eventId);

        [DllImport(DllName)]
        public static extern void Debug();

        [DllImport(DllName)]
        public static extern int IsReadyForDocumentLoad();

        [DllImport(DllName)]
        public static extern void SetVulkanDedicatedQueueAllowed(int allowed);

        /// <summary>
        /// Turn native render-measurement collection on or off (off by default).
        /// </summary>
        [DllImport(DllName)]
        public static extern void SetPerformanceMeasurementEnabled(int enabled);

        /// <summary>
        /// Render counters for the last rendered frame; see <see cref="PerformanceInfoNative"/>.
        /// </summary>
        [DllImport(DllName)]
        public static extern void GetPerformanceInfo(out PerformanceInfoNative info);

#if UNITY_IOS && !UNITY_EDITOR
        [DllImport(DllName)]
        public static extern void ImmUnityRegisterRenderingPlugin();
#endif

        #endregion

        #region Initialization and Cleanup

        /// <summary>
        /// Initialize the IMM player
        /// </summary>
        /// <param name="colorSpace">0 = linear, 1 = gamma</param>
        /// <param name="antialiasing">Anti-aliasing level (e.g., 8)</param>
        /// <param name="logFileName">Path to log file</param>
        /// <param name="tmpFolderName">Path to temporary folder (use Application.temporaryCachePath)</param>
        /// <returns>0 on success, negative on error</returns>
        [DllImport(DllName)]
        public static extern int Init(int colorSpace, int antialiasing, [MarshalAs(UnmanagedType.LPUTF8Str)] string logFileName, string tmpFolderName);

        [DllImport(DllName)]
        public static extern void End();

        #endregion

        #region Frame Updates

        /// <summary>
        /// Global work to be done once per frame
        /// </summary>
        /// <param name="enabled">1 to enable, 0 to disable</param>
        [DllImport(DllName)]
        public static extern void GlobalWork(int enabled);

        /// <summary>
        /// Global work with an explicit time budget for this call.
        /// </summary>
        /// <param name="enabled">1 to enable, 0 to disable</param>
        /// <param name="budgetMicroseconds">Microseconds of work the native state machine may spend (negative values are clamped to 0)</param>
        [DllImport(DllName)]
        public static extern void GlobalWorkEx(int enabled, int budgetMicroseconds);

        [DllImport(DllName)]
        public static extern int PrepareCamera(int cameraID);

        /// <summary>
        /// Set camera matrices for rendering
        /// </summary>
        [DllImport(DllName)]
        public static extern void SetMatrices(
            int cameraID,
            int stereoType,
            float[] world2head,
            float[] prjHead,
            float[] world2leye,
            float[] prjLeft,
            float[] world2reye,
            float[] prjRight);

        [DllImport(DllName)]
        public static extern void SetCameraViewport(int cameraID, int width, int height);

        /// <summary>
        /// Set the full camera viewport: origin, sub-rect size, depth range and whether it is forced.
        /// </summary>
        /// <param name="width">Sub-rect width in pixels; &lt;= 0 keeps the size the render path would use</param>
        /// <param name="height">Sub-rect height in pixels; &lt;= 0 keeps the size the render path would use</param>
        /// <remarks>
        /// Vulkan render-buffer paths always keep the bound Unity render buffer's size and only take
        /// the origin, depth range and force flag from this call.
        /// </remarks>
        [DllImport(DllName)]
        public static extern void SetCameraViewportEx(
            int cameraID,
            float x,
            float y,
            int width,
            int height,
            float minDepth,
            float maxDepth,
            int forceViewport);

        /// <summary>
        /// Drop any SetCameraViewportEx override and return the camera to its default viewport.
        /// </summary>
        [DllImport(DllName)]
        public static extern void ClearCameraViewport(int cameraID);

        [DllImport(DllName)]
        public static extern void SetVulkanCameraRenderBuffers(int cameraID, IntPtr colorRenderBuffer, IntPtr depthRenderBuffer, int width, int height, int samples);

        [DllImport(DllName)]
        public static extern void SetVulkanCameraEyeRenderBuffers(int cameraID, int eye, IntPtr colorRenderBuffer, IntPtr depthRenderBuffer, int width, int height, int samples, int depthForSampling);

        #endregion

        #region Document Loading and Unloading

        /// <summary>
        /// Load an IMM document from a file
        /// </summary>
        /// <param name="fileName">Path to the IMM file, marshaled as null-terminated UTF-8.</param>
        /// <returns>Document ID, or negative on error</returns>
        [DllImport(DllName)]
        public static extern int LoadFromFile([MarshalAs(UnmanagedType.LPUTF8Str)] string fileName);

        [DllImport(DllName)]
        internal static extern int LoadEditableFromFile(
            [MarshalAs(UnmanagedType.LPUTF8Str)] string fileName, int initiallyHidden, int suppress360Backdrops);

        [DllImport(DllName)]
        internal static extern int LoadEditableFromMemory(string fileName, int size, IntPtr data,
            int initiallyHidden, int suppress360Backdrops);

        [DllImport(DllName)]
        public static extern int LoadFromFileWithOptions(
            [MarshalAs(UnmanagedType.LPUTF8Str)] string fileName, int initiallyHidden, int suppress360Backdrops);

        /// <summary>
        /// Load an IMM document from memory
        /// </summary>
        /// <param name="fileName">File name for reference</param>
        /// <param name="size">Size of data in bytes</param>
        /// <param name="data">Pointer to data</param>
        /// <returns>Document ID, or negative on error</returns>
        [DllImport(DllName)]
        public static extern int LoadFromMemory(string fileName, int size, IntPtr data);

        [DllImport(DllName)]
        public static extern int LoadFromMemoryWithOptions(string fileName, int size, IntPtr data,
            int initiallyHidden, int suppress360Backdrops);

        [DllImport(DllName)]
        internal static extern int LoadFromFileWithModelPlayback(
            [MarshalAs(UnmanagedType.LPUTF8Str)] string fileName, int initiallyHidden, int suppress360Backdrops,
            ImmModelPlayback models);

        [DllImport(DllName)]
        internal static extern int LoadFromMemoryWithModelPlayback(string fileName, int size, IntPtr data,
            int initiallyHidden, int suppress360Backdrops, ImmModelPlayback models);

        [DllImport(DllName)]
        [return: MarshalAs(UnmanagedType.I1)]
        public static extern bool IsDocumentActive(int id);

        /// <summary>
        /// Unload a document
        /// </summary>
        /// <param name="id">Document ID</param>
        [DllImport(DllName)]
        public static extern void Unload(int id);

        #endregion

        #region Document Transform

        /// <summary>
        /// Set the document-to-world transformation matrix
        /// </summary>
        [DllImport(DllName)]
        public static extern void SetDocumentToWorld(int id, float[] doc2world);

        #endregion

        #region Layer Editing

        [DllImport(DllName)]
        [return: MarshalAs(UnmanagedType.I1)]
        public static extern bool SetLayerVisible(int docId, int layerId, int visible);

        [DllImport(DllName)]
        [return: MarshalAs(UnmanagedType.I1)]
        public static extern bool ClearLayerVisibilityOverride(int docId, int layerId);

        [DllImport(DllName)]
        [return: MarshalAs(UnmanagedType.I1)]
        public static extern bool ClearLayerOpacityOverride(int docId, int layerId);

        [DllImport(DllName)]
        [return: MarshalAs(UnmanagedType.I1)]
        public static extern bool SetLayerOpacity(int docId, int layerId, float opacity);

        [DllImport(DllName)]
        [return: MarshalAs(UnmanagedType.I1)]
        public static extern bool SetLayerTransform(int docId, int layerId, float[] layerToWorld);

        [DllImport(DllName)]
        [return: MarshalAs(UnmanagedType.I1)]
        public static extern bool ClearLayerTransformOverride(int docId, int layerId);

        [DllImport(DllName)]
        [return: MarshalAs(UnmanagedType.I1)]
        public static extern bool GetLayerDiagnostics(int docId, int layerId, out LayerDiagnosticsNative diag);

        [DllImport(DllName)]
        [return: MarshalAs(UnmanagedType.I1)]
        internal static extern bool SamplePicture2D(int docId, int layerId, float x, float y, out uint rgba);

        #endregion

        #region Playback Control

        [DllImport(DllName)]
        public static extern void Pause(int id);

        [DllImport(DllName)]
        public static extern void Resume(int id);

        [DllImport(DllName)]
        public static extern void Hide(int id);

        [DllImport(DllName)]
        public static extern void Show(int id);

        [DllImport(DllName)]
        public static extern void Continue(int id);

        [DllImport(DllName)]
        public static extern void SkipForward(int id);

        [DllImport(DllName)]
        public static extern void SkipBack(int id);

        [DllImport(DllName)]
        public static extern void SetChapter(int id, int chapterIndex);

        [DllImport(DllName)]
        public static extern void Restart(int id);

        #endregion

        #region Chapter Navigation

        [DllImport(DllName)]
        public static extern int GetChapterCount(int id);

        [DllImport(DllName)]
        public static extern int GetCurrentChapter(int id);

        /// <summary>
        /// Chapter count plus per-chapter lengths in ticks and whether chapters come from real Play markers.
        /// </summary>
        /// <param name="chapterLengths">Receives up to maxChapters chapter lengths; may be null</param>
        /// <param name="maxChapters">Capacity of chapterLengths</param>
        /// <param name="hasPlays">Receives 1 when chapters are defined by Play markers, 0 when by Stop markers; may be null</param>
        /// <returns>The document's chapter count, even when chapterLengths is too small</returns>
        [DllImport(DllName)]
        public static extern int GetChapterInfoEx(int id, long[] chapterLengths, int maxChapters, out int hasPlays);

        #endregion

        #region Time Control

        [DllImport(DllName)]
        public static extern void SetTime(int id, long timeSinceStart, long timeSinceStop);

        [DllImport(DllName)]
        public static extern void GetTime(int id, out long timeSinceStart, out long timeSinceStop);

        [DllImport(DllName)]
        public static extern long GetPlayTime(int id);

        #endregion

        #region Document Info and State

        [DllImport(DllName)]
        public static extern void GetPlayerInfo(out PlayerInfo info);

        [DllImport(DllName)]
        public static extern void GetDocumentState(out DocumentState state, int id);

        [DllImport(DllName)]
        public static extern uint GetDocumentInfoEx(int id);

        #endregion

        #region Audio Control

        [DllImport(DllName)]
        public static extern float GetSound(int id);

        [DllImport(DllName)]
        public static extern void SetSound(int id, float volume);

        /// <summary>
        /// Whether the document contains any audio at all (volume alone cannot tell
        /// "silent" from "muted").
        /// </summary>
        [DllImport(DllName)]
        [return: MarshalAs(UnmanagedType.I1)]
        public static extern bool GetDocumentHasAudio(int id);

        // Active source channels in the evaluated scene, not the device output layout.
        [DllImport(DllName)]
        internal static extern int ImmGetActiveSourceChannels(int docId);

        /// <summary>
        /// Abandon an in-flight document load instead of waiting for it or unloading the document.
        /// </summary>
        [DllImport(DllName)]
        public static extern void CancelDocumentLoad(int id);

        /// <summary>
        /// Time the last document load took, measured inside the player.
        /// </summary>
        [DllImport(DllName)]
        public static extern int GetLoadTimeInMs();

        /// <summary>
        /// Unload every document; pass 1 to wait for the unloads to complete.
        /// </summary>
        [DllImport(DllName)]
        public static extern void UnloadAll(int sync);

        /// <summary>
        /// Pause when playback reaches stopTicks.
        /// </summary>
        [DllImport(DllName)]
        public static extern void PauseAt(int id, long stopTicks);

        /// <summary>
        /// Resume when playback reaches startTicks.
        /// </summary>
        [DllImport(DllName)]
        public static extern void ResumeAt(int id, long startTicks);

        #endregion

        #region Bounding Box

        [DllImport(DllName)]
        public static extern void GetBoundingBox(int id, out Bounds3 bound);

        [DllImport(DllName)]
        public static extern bool IsSequenceReady(int docId);

        [DllImport(DllName)]
        public static extern int GetLayerCount(int docId);

        [DllImport(DllName, CharSet = CharSet.Unicode)]
        public static extern bool GetLayerInfoByIndex(int docId, int index, out LayerInfoNative info);

        #endregion

        #region Spawn Areas

        [DllImport(DllName)]
        public static extern int GetSpawnAreaCount(int docId);

        [DllImport(DllName)]
        public static extern int GetAvailableSpawnAreaIds(int docId, int capacity, [Out] int[] ids);

        [DllImport(DllName)]
        public static extern int IsSpawnAreaAvailable(int docId, int spawnAreaId);

        [DllImport(DllName)]
        public static extern int TrySetActiveSpawnAreaId(int docId, int spawnAreaId,
            ulong expectedEvaluationRevision, out SpawnAreaPose pose);

        [DllImport(DllName)]
        public static extern int GetSpawnAreaSnapshot(int docId, ref SpawnAreaSnapshot snapshot,
            int capacity, [Out] int[] ids);

        [DllImport(DllName)]
        public static extern ulong RequestSetChapter(int docId, int chapterIndex);

        [DllImport(DllName)]
        public static extern ulong RequestSetTime(int docId, long timeSinceStart, long timeSinceStop);


        [DllImport(DllName)]
        public static extern int GetSpawnAreaList(int docId, int spawnAreaIdsSize, int[] pSpawnAreaIds);

        [DllImport(DllName)]
        public static extern int GetActiveSpawnAreaId(int docId);

        [DllImport(DllName)]
        public static extern int GetInitialSpawnAreaId(int docId);

        [DllImport(DllName)]
        public static extern void SetActiveSpawnAreaId(int docId, int activeSpawnAreaId);

        [DllImport(DllName)]
        public static extern bool GetSpawnAreaInfo(int docId, int spawnareaId, out SerializedSpawnArea serializedSpawnArea);

        [DllImport(DllName)]
        internal static extern int ImmGetCameraTrackV1(int doc, out int defaultLayer,
            [Out] ImmCameraLens[] cameras, uint capacity, out uint count,
            [Out] ImmCameraCut[] cuts, uint cutCapacity, out uint cutCount);

        [StructLayout(LayoutKind.Sequential)]
        internal struct CameraTransform
        {
            public uint size, version;
            public float tx, ty, tz, qx, qy, qz, qw, scale;
            public int flip;
            public uint reserved;
        }

        [DllImport(DllName)]
        internal static extern int ImmEvaluateCameraV1(int doc, int layer, out ImmCameraLens camera,
            ref CameraTransform transform);

        // Timeline-driven spawn-area change signal (Quill MakeDefault keyframes);
        // consume with SetSpawnAreaNeedsUpdate(docId, false) after re-anchoring.
        [DllImport(DllName)]
        public static extern bool GetSpawnAreaNeedsUpdate(int docId);

        [DllImport(DllName)]
        public static extern void SetSpawnAreaNeedsUpdate(int docId, bool state);

        // Pose-only spawn-area query, cheap enough to poll every frame (no name
        // marshaling, no screenshot lookup). Returns the live evaluated
        // transform - animated viewpoint layers move it continuously.
        [DllImport(DllName)]
        public static extern bool GetSpawnAreaPose(int docId, int spawnareaId, out SpawnAreaPose pose);

        // Mirrors a flag-file entry into the native process environment so
        // raw-getenv toggles across the player/renderer libs work on Android
        // (env vars never reach an Android app process otherwise).
        [DllImport(DllName)]
        public static extern void SetRuntimeFlag(string name, string value);

        #endregion
    }

    #region Data Structures

    [StructLayout(LayoutKind.Sequential)]
    public struct PlayerInfo
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct BackgroundColor
        {
            public float red;
            public float green;
            public float blue;
        }

        public BackgroundColor backgroundColor;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct DocumentState
    {
        public int loadingState;
        public int playbackState;
    }

    /// <summary>
    /// An animated group supplies the name and pose. Aspect is width divided by height.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct ImmCameraLens
    {
        public int Layer;
        public float VerticalFovDegrees, Aspect;
    }

    /// <summary>A shot change at a local root timeline tick (12,600 ticks per second).</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct ImmCameraCut
    {
        public long Tick;
        public int Layer;
        private uint reserved;
    }

    /// <summary>
    /// Mirror of the native ImmUnityPerformanceInfo: the numeric subset of
    /// Player::PerformanceInfo, filled after the render call it describes.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct PerformanceInfoNative
    {
        public int cpuLoadTimeMS;
        public int numDrawCalls;
        public int numDrawCallsCulled;
        public int numPaintDrawCalls;
        public int numPictureDrawCalls;
        public int numPicture2DDrawCalls;
        public int numPicture360DrawCalls;
        public int numPicture360EquirectDrawCalls;
        public int numPicture360CubemapDrawCalls;
        public int numModelDrawCalls;
        public int numTriangles;
        public int numTrianglesCulled;
        public float gpuTimeAverageMs;
    }

    public enum PlaybackRequestStatus
    {
        None = 0, Pending = 1, Applied = 2, Rejected = 3, Superseded = 4
    }

    /// <summary>
    /// One evaluated viewpoint snapshot. Poses are in IMM space. IDs are document-local
    /// spawn indices, not layer IDs. A negative ID has no valid pose. Request tokens and
    /// evaluation revisions are scoped to this loaded document; this is not a history.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct SpawnAreaSnapshot
    {
        public uint structSize, structVersion;
        public ulong evaluationRevision, requestedCommand, completedCommand;
        public PlaybackRequestStatus commandStatus;
        public int chapter, activeId, preferredId, availableCount;
        public int activeAvailable, preferredAvailable, needsUpdate;
        public SpawnAreaPose activePose, preferredPose;
        private uint reserved0, reserved1;

        internal static SpawnAreaSnapshot Create() => new SpawnAreaSnapshot
        {
            structSize = 160,
            structVersion = 1
        };

        public bool IsComplete(ulong requestId) => requestId != 0 &&
            requestedCommand == requestId && completedCommand == requestId &&
            commandStatus == PlaybackRequestStatus.Applied;
    }

    // Mirror of the native SerializedSpawnAreaPose (main.cpp): the spawn area's
    // live spawn-area-to-world transform in IMM space plus the flags the
    // per-frame viewpoint driver needs. Blittable - no per-call allocation.
    [StructLayout(LayoutKind.Sequential)]
    public struct SpawnAreaPose
    {
        public float posx, posy, posz;
        public float rotx, roty, rotz, rotw;
        public float sca;
        public int animated;
        public int isFloorLevel;
        public int locomotion; // volume allow-translation mask: X<<2 | Y<<1 | Z

        public UnityEngine.Vector3 GetPosition() => new UnityEngine.Vector3(posx, posy, posz);
        public UnityEngine.Quaternion GetRotation() => new UnityEngine.Quaternion(rotx, roty, rotz, rotw);
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Bounds3
    {
        public float minX, maxX;
        public float minY, maxY;
        public float minZ, maxZ;

        public UnityEngine.Bounds ToUnityBounds()
        {
            Vector3 min = new Vector3(minX, minY, minZ);
            Vector3 max = new Vector3(maxX, maxY, maxZ);
            Vector3 center = (min + max) * 0.5f;
            Vector3 size = max - min;
            return new UnityEngine.Bounds(center, size);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct LayerBounds3
    {
        public float minX, maxX;
        public float minY, maxY;
        public float minZ, maxZ;

        public UnityEngine.Bounds ToUnityBounds()
        {
            Vector3 min = new Vector3(minX, minY, minZ);
            Vector3 max = new Vector3(maxX, maxY, maxZ);
            Vector3 center = (min + max) * 0.5f;
            Vector3 size = max - min;
            return new UnityEngine.Bounds(center, size);
        }
    }

    /// <summary>One exposed drawing. Draw calls count packed chunks before camera culling
    /// and temporary selection masks. Triangles count both triangles in each packed quad.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct PaintLayerCost
    {
        public int layer;
        public uint drawCalls, strokes, triangles;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct EditableLayerState
    {
        public int id, drawing, visible;
        public float opacity;
        public float rotX, rotY, rotZ, rotW, scale;
        public int flip;
        public float transX, transY, transZ;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct LayerInfoNative
    {
        public int id;
        public int type;
        public int parentId;
        public int isTimeline;
        public int isLoaded;
        public int isVisible;
        public float opacity;
        public int hasBBox;
        public LayerBounds3 bbox;
        public int numChildren;
        public int assetId;
        public int paintNumDrawings;
        public int paintNumFrames;
        public int paintNumStrokes;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string name;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string fullName;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct LayerDiagnosticsNative
    {
        public int hasVisibilityKeys;
        public int hasOpacityKeys;
        public int isVisible;
        public float opacity;
        public int isWorldVisible;
        public float worldOpacity;
        public int parentId;
        public int visibilityOverrideEnabled;
        public int visibilityOverrideValue;
        public int hasTransformKeys;
        public int transformOverrideEnabled;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct SerializedSpawnArea
    {
        public enum Type : uint
        {
            EyeLevel = 0,
            FloorLevel = 1,
        }

        public enum VolumeType
        {
            Sphere = 0,
            Box = 1,
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct Volume
        {
            public VolumeType type;

            [StructLayout(LayoutKind.Sequential)]
            public struct SphereExtent
            {
                public float r;
            }

            [StructLayout(LayoutKind.Sequential)]
            public struct BoxExtent
            {
                public float x, y, z;
            }

            [StructLayout(LayoutKind.Sequential)]
            public struct Offset
            {
                public float x, y, z;
            }

            public SphereExtent sphereExtent;
            public BoxExtent boxExtent;
            public Offset offset;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct Transform
        {
            public float posx;
            public float posy;
            public float posz;
            public float rotx;
            public float roty;
            public float rotz;
            public float rotw;
            public float sca;

            public UnityEngine.Vector3 GetPosition()
            {
                return new UnityEngine.Vector3(posx, posy, posz);
            }

            public UnityEngine.Quaternion GetRotation()
            {
                return new UnityEngine.Quaternion(rotx, roty, rotz, rotw);
            }

            public float GetScale()
            {
                return sca;
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct Screenshot
        {
            public uint format;
            public int width;
            public int height;
            public IntPtr pData;
        }

        public IntPtr mName;
        public int mVersion;
        public Type mType;
        [MarshalAs(UnmanagedType.I1)]
        public bool mAnimated;
        public Volume volume;
        public Transform transform;
        public int locomotion;
        public Screenshot screenshot;

        public string GetName()
        {
            return Marshal.PtrToStringUTF8(mName);
        }
    }

    #endregion
}
