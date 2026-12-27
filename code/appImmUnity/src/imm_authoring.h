#pragma once

#include <stddef.h>
#include <stdint.h>
#include "../../libImmImporter/src/document/layerPaint/strokeQuery.h"

#if defined(_WIN32)
#define IMM_AUTHORING_CALL __stdcall
#if defined(RENDERINGPLUGIN_EXPORTS)
#define IMM_AUTHORING_EXPORT __declspec(dllexport)
#else
#define IMM_AUTHORING_EXPORT __declspec(dllimport)
#endif
#else
#define IMM_AUTHORING_CALL
#define IMM_AUTHORING_EXPORT __attribute__((visibility("default")))
#endif

#ifdef __cplusplus
extern "C" {
#endif

typedef enum ImmAuthoringResult
{
    IMM_AUTHORING_OK = 0,
    IMM_AUTHORING_NOT_FOUND = -1,
    IMM_AUTHORING_INVALID_ARGUMENT = -2,
    IMM_AUTHORING_UNSUPPORTED = -3,
    IMM_AUTHORING_INVALID_STATE = -4,
    IMM_AUTHORING_OUT_OF_MEMORY = -5,
    IMM_AUTHORING_VALIDATION_FAILED = -6,
    IMM_AUTHORING_QUEUE_FULL = -7,
    IMM_AUTHORING_DEPENDENCY_FAILED = -8,
    IMM_AUTHORING_CANCELLED = -9,
    IMM_AUTHORING_RENDERER_FAILED = -10
} ImmAuthoringResult;

typedef enum ImmAuthoringCommitState
{
    IMM_AUTHORING_COMMIT_UNKNOWN = 0,
    IMM_AUTHORING_COMMIT_QUEUED = 1,
    IMM_AUTHORING_COMMIT_PREPARING = 2,
    IMM_AUTHORING_COMMIT_PREPARED = 3,
    IMM_AUTHORING_COMMIT_PRESENTED = 4,
    IMM_AUTHORING_COMMIT_REJECTED = 5
} ImmAuthoringCommitState;

enum
{
    IMM_AUTHORING_STRUCT_VERSION_1 = 1,
    IMM_AUTHORING_MIN_POINTS_PER_ELEMENT = 2,
    IMM_AUTHORING_MAX_POINTS_PER_ELEMENT = 8192,
    IMM_AUTHORING_MAX_ELEMENTS_PER_DRAWING = 65536,
    IMM_AUTHORING_MAX_POINTS_PER_DRAWING = 1048576,
    IMM_AUTHORING_MAX_FRAMES_PER_SEQUENCE = 1000000
};

typedef enum ImmAuthoringLayerPropertyMask
{
    IMM_AUTHORING_LAYER_PROPERTY_VISIBILITY = 1u << 0,
    IMM_AUTHORING_LAYER_PROPERTY_OPACITY = 1u << 1,
    IMM_AUTHORING_LAYER_PROPERTY_TRANSFORM = 1u << 2
} ImmAuthoringLayerPropertyMask;

typedef enum ImmAuthoringLayerType
{
    IMM_AUTHORING_LAYER_GROUP = 0,
    IMM_AUTHORING_LAYER_PAINT = 1,
    IMM_AUTHORING_LAYER_SPAWN_AREA = 2,
    IMM_AUTHORING_LAYER_SEQUENCE = 3 // Group with its own non-looping timeline
} ImmAuthoringLayerType;

typedef enum ImmAuthoringAnimProperty
{
    IMM_AUTHORING_ANIM_PROPERTY_VISIBILITY = 0,
    IMM_AUTHORING_ANIM_PROPERTY_OPACITY = 1,
    IMM_AUTHORING_ANIM_PROPERTY_DRAW_IN_TIME = 5,
    IMM_AUTHORING_ANIM_PROPERTY_ACTION = 6,
    IMM_AUTHORING_ANIM_PROPERTY_LOOP = 7,
    IMM_AUTHORING_ANIM_PROPERTY_OFFSET = 8,
    IMM_AUTHORING_ANIM_PROPERTY_TRANSFORM = 9
} ImmAuthoringAnimProperty;

typedef enum ImmAuthoringInterpolation
{
    IMM_AUTHORING_INTERPOLATION_NONE = 0,
    IMM_AUTHORING_INTERPOLATION_LINEAR = 1,
    IMM_AUTHORING_INTERPOLATION_SMOOTHSTEP = 2,
    IMM_AUTHORING_INTERPOLATION_EASE_IN = 3,
    IMM_AUTHORING_INTERPOLATION_EASE_OUT = 4,
    IMM_AUTHORING_INTERPOLATION_SPLINE = 5,
    IMM_AUTHORING_INTERPOLATION_AUTO = 6
} ImmAuthoringInterpolation;

typedef enum ImmAuthoringSpawnVolumeType
{
    IMM_AUTHORING_SPAWN_VOLUME_SPHERE = 0,
    IMM_AUTHORING_SPAWN_VOLUME_BOX = 1
} ImmAuthoringSpawnVolumeType;

typedef enum ImmAuthoringSpawnTrackingLevel
{
    IMM_AUTHORING_SPAWN_TRACKING_FLOOR = 0,
    IMM_AUTHORING_SPAWN_TRACKING_EYE = 1
} ImmAuthoringSpawnTrackingLevel;

typedef enum ImmAuthoringSpawnTranslationMask
{
    IMM_AUTHORING_SPAWN_TRANSLATION_X = 1u << 0,
    IMM_AUTHORING_SPAWN_TRANSLATION_Y = 1u << 1,
    IMM_AUTHORING_SPAWN_TRANSLATION_Z = 1u << 2
} ImmAuthoringSpawnTranslationMask;

typedef struct ImmAuthoringPoint
{
    float px, py, pz;
    float nx, ny, nz;
    float dx, dy, dz;
    float r, g, b;
    float alpha;
    float width;
    float length;
    float time;
} ImmAuthoringPoint;

typedef struct ImmAuthoringElementGeometry
{
    uint32_t structSize;
    uint32_t structVersion;
    int32_t brush;
    int32_t visibility;
    uint32_t pointCount;
    uint32_t reserved; // V1 must be zero. V2 carries the host's opaque source ID.
    const ImmAuthoringPoint * points;
} ImmAuthoringElementGeometry;

typedef struct ImmAuthoringDrawingGeometry
{
    uint32_t structSize;
    uint32_t structVersion;
    uint32_t elementCount;
    uint32_t reserved0;
    const ImmAuthoringElementGeometry * elements;
    float biggestStroke;
    int32_t colorSpace;
    int32_t flipped;
    uint32_t reserved1;
} ImmAuthoringDrawingGeometry;

typedef struct ImmAuthoringRevisions
{
    uint32_t structSize;
    uint32_t structVersion;
    uint64_t requested;
    uint64_t prepared;
    uint64_t presented;
} ImmAuthoringRevisions;

typedef struct ImmAuthoringCommitStatus
{
    uint32_t structSize;
    uint32_t structVersion;
    uint64_t revision;
    int32_t state;
    int32_t result;
    uint32_t failingCommand;
    uint32_t reserved;
    uint64_t object;
} ImmAuthoringCommitStatus;

typedef struct ImmAuthoringLayerProperties
{
    uint32_t structSize;
    uint32_t structVersion;
    uint32_t updateMask;
    uint32_t reserved0;
    int32_t visible;
    float opacity;
    float tx, ty, tz;
    float qx, qy, qz, qw;
    float scale;
    int32_t transformFlip; // 0=None, 1=X, 2=Y, 3=Z.
    uint32_t reserved1;
} ImmAuthoringLayerProperties;

// Pivot is independent of canonical and animated transforms. Flip: 0=None, 1=X, 2=Y, 3=Z.
typedef struct ImmAuthoringLayerPivot
{
    uint32_t structSize;
    uint32_t structVersion;
    float tx, ty, tz;
    float qx, qy, qz, qw;
    float scale;
    int32_t flip;
    uint32_t reserved;
} ImmAuthoringLayerPivot;

typedef struct ImmAuthoringKey
{
    uint32_t structSize;
    uint32_t structVersion;
    int32_t property;
    int32_t interpolation;
    double timeSeconds;
    int32_t boolValue;
    float floatValue;
    float tx, ty, tz;
    float qx, qy, qz, qw;
    float scale;
    uint32_t uintValue; // Offset uses exact IMM ticks, never float seconds.
    int32_t transformFlip; // 0=None, 1=X, 2=Y, 3=Z.
    double doubleValue; // DrawInTime preserves its native scalar precision.
} ImmAuthoringKey;

enum
{
    IMM_AUTHORING_TIMELINE_ROOT = 1u << 0,
    IMM_AUTHORING_TIMELINE_PLAYING = 1u << 1, // Logical intent, not proof that the clock advances.
    IMM_AUTHORING_TIMELINE_WORLD_VISIBLE = 1u << 2,
    IMM_AUTHORING_TIMELINE_HELD = 1u << 3, // Own/ancestor hold, including a finite ancestor's end.
    IMM_AUTHORING_TIMELINE_ACTION_HELD = 1u << 4, // This timeline/root is held by an authored action.
    IMM_AUTHORING_TIMELINE_CLAMPED = 1u << 5, // Native finite-repeat end branch is selected.
    IMM_AUTHORING_TIMELINE_ACTIVE_SPAN = 1u << 6,
    IMM_AUTHORING_TIMELINE_INACTIVE = 1u << 7,
    IMM_AUTHORING_TIMELINE_PREVIEW = 1u << 8, // Independent session clock, not main-scene occurrence.
    IMM_AUTHORING_TIMELINE_PREVIEW_AUDIO = 1u << 9,
    IMM_AUTHORING_TIMELINE_PREVIEW_AUDIO_PENDING = 1u << 10
};

// Unversioned, read-only 96-byte snapshot at the completed CPU timestamp.
// Root reported time preserves GetTime's stopped +1 convention; evaluated time
// is GetTimelineElapsed. localTicks uses the native wrap/clamp rule. cycleIndex
// is elapsed/duration, including beyond a finite end (zero for duration zero).
// Nonroot active spans require an established evaluated visibility span and
// world visibility. Inactive snapshots return elapsed/local/cycle zero; those
// zeros are not a newly evaluated clock. Playing and Held may both be set.
// These are observations of the current occurrence, not a root-seek mapping.
// PREVIEW snapshots use the independent evaluation context; its boundary is
// active even when its main-scene occurrence is inactive. Root time fields
// retain the frozen main-scene clock until the session exits.
typedef struct ImmAuthoringTimelineClock
{
    int32_t timelineLayerId, parentTimelineLayerId;
    int64_t rootReportedTicks, rootEvaluatedTicks, elapsedTicks, localTicks, durationTicks;
    uint64_t cycleIndex;
    uint32_t canonicalRepeat, effectiveRepeat, flags, reserved;
    uint64_t evaluationRevision, presentedRevision, requestedRevision;
} ImmAuthoringTimelineClock;

typedef struct ImmAuthoringSpawnArea
{
    uint32_t structSize;
    uint32_t structVersion;
    int32_t volumeType;
    int32_t trackingLevel;
    uint32_t translationMask;
    uint32_t reserved0;
    float sphereX, sphereY, sphereZ, sphereRadius;
    float boxMinX, boxMinY, boxMinZ;
    float boxMaxX, boxMaxY, boxMaxZ;
    float tx, ty, tz;
    float qx, qy, qz, qw;
    float scale;
    uint32_t reserved1[4];
} ImmAuthoringSpawnArea;

#ifdef __cplusplus
// These layouts cross the native-library boundary. Keep the assertions beside the
// public declarations so every C++ target catches an accidental ABI change.
static_assert(sizeof(ImmAuthoringPoint) == 64, "ImmAuthoringPoint ABI changed");
static_assert(offsetof(ImmAuthoringElementGeometry, points) == 24,
    "ImmAuthoringElementGeometry ABI changed");
static_assert(sizeof(ImmAuthoringElementGeometry) == 24 + sizeof(void *),
    "ImmAuthoringElementGeometry ABI changed");
static_assert(offsetof(ImmAuthoringDrawingGeometry, elements) == 16,
    "ImmAuthoringDrawingGeometry ABI changed");
static_assert(offsetof(ImmAuthoringDrawingGeometry, biggestStroke) == 16 + sizeof(void *),
    "ImmAuthoringDrawingGeometry ABI changed");
static_assert(sizeof(ImmAuthoringDrawingGeometry) == 32 + sizeof(void *),
    "ImmAuthoringDrawingGeometry ABI changed");
static_assert(sizeof(ImmAuthoringRevisions) == 32, "ImmAuthoringRevisions ABI changed");
static_assert(sizeof(ImmAuthoringCommitStatus) == 40, "ImmAuthoringCommitStatus ABI changed");
static_assert(sizeof(ImmAuthoringLayerProperties) == 64,
    "ImmAuthoringLayerProperties ABI changed");
static_assert(offsetof(ImmAuthoringLayerProperties, transformFlip) == 56,
    "ImmAuthoringLayerProperties reflection offset changed");
static_assert(sizeof(ImmAuthoringLayerPivot) == 48, "ImmAuthoringLayerPivot ABI changed");
static_assert(sizeof(ImmAuthoringKey) == 80, "ImmAuthoringKey ABI changed");
static_assert(sizeof(ImmAuthoringTimelineClock) == 96, "ImmAuthoringTimelineClock ABI changed");
static_assert(offsetof(ImmAuthoringTimelineClock, timelineLayerId) == 0, "Timeline clock layer offset changed");
static_assert(offsetof(ImmAuthoringTimelineClock, parentTimelineLayerId) == 4, "Timeline clock parent offset changed");
static_assert(offsetof(ImmAuthoringTimelineClock, rootReportedTicks) == 8, "Timeline clock reported offset changed");
static_assert(offsetof(ImmAuthoringTimelineClock, rootEvaluatedTicks) == 16, "Timeline clock evaluated offset changed");
static_assert(offsetof(ImmAuthoringTimelineClock, elapsedTicks) == 24, "Timeline clock elapsed offset changed");
static_assert(offsetof(ImmAuthoringTimelineClock, localTicks) == 32, "Timeline clock local offset changed");
static_assert(offsetof(ImmAuthoringTimelineClock, durationTicks) == 40, "Timeline clock duration offset changed");
static_assert(offsetof(ImmAuthoringTimelineClock, cycleIndex) == 48, "Timeline clock cycle offset changed");
static_assert(offsetof(ImmAuthoringTimelineClock, canonicalRepeat) == 56, "Timeline clock canonical offset changed");
static_assert(offsetof(ImmAuthoringTimelineClock, effectiveRepeat) == 60, "Timeline clock effective offset changed");
static_assert(offsetof(ImmAuthoringTimelineClock, flags) == 64, "Timeline clock flags offset changed");
static_assert(offsetof(ImmAuthoringTimelineClock, reserved) == 68, "Timeline clock reserved offset changed");
static_assert(offsetof(ImmAuthoringTimelineClock, evaluationRevision) == 72, "Timeline clock evaluation offset changed");
static_assert(offsetof(ImmAuthoringTimelineClock, presentedRevision) == 80, "Timeline clock presented offset changed");
static_assert(offsetof(ImmAuthoringTimelineClock, requestedRevision) == 88, "Timeline clock requested offset changed");
static_assert(offsetof(ImmAuthoringKey, uintValue) == 64, "ImmAuthoringKey value offset changed");
static_assert(offsetof(ImmAuthoringKey, transformFlip) == 68, "ImmAuthoringKey reflection offset changed");
static_assert(offsetof(ImmAuthoringKey, doubleValue) == 72, "ImmAuthoringKey double value offset changed");
static_assert(sizeof(ImmAuthoringSpawnArea) == 112, "ImmAuthoringSpawnArea ABI changed");
#endif

// Queue a hidden editable document with one paint layer and independent
// drawing slots. Frame values index those slots and are copied before return.
// Returns a document ID or a negative error. Attach after load and populate
// geometry through the revisioned drawing API before revealing the document.
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_LoadPaintV1(
    uint32_t rate, uint32_t repeatCount, uint32_t drawingCount, uint32_t frameCount,
    const uint32_t *frames, float red, float green, float blue);
// Copy the hierarchy, animation and exposure tables of an in-memory exporter
// sequence. Caller keeps ownership and can release it immediately after return.
// As with LoadPaintV1, submit drawing points separately after attachment.
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_LoadProjectV1(void *sequenceHandle);
// Version 2 binds serialized piMesh records to leaf groups by sequence index.
// flags bit 0 selects smooth shading, bit 1 wireframe. Input is copied on load.
typedef struct ImmAuthoringProjectModel
{
    uint32_t layer, flags;
    uint64_t size;
    const uint8_t *data;
} ImmAuthoringProjectModel;
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_LoadProjectV2(
    void *sequenceHandle, const ImmAuthoringProjectModel *models, uint32_t count);
// On success release the owned buffer once with ImmAuthoring_ReleasePaintSave.
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_CaptureModelV1(
    int32_t docId, int32_t layerId, uint64_t revision, const uint8_t **bytes, uint64_t *size, uint32_t *flags);
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_ProjectVersion(void);
// Opt into tagged source editing for an existing retained IMM before its first edit.
// This cannot recover precision already lost when the IMM was encoded.
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_AdoptProjectPaintV1(int32_t docId, uint32_t *frameRate);
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_Attach(int32_t docId);
// Nonroot group/paint/spawn only. Readback reports the presented pivot.
// With drawing replacements and a base transform on one paint layer, changing
// the pivot rebases all transform keys at publication. Keyed rebases require
// rigid pivots. A standalone pivot change leaves key values untouched.
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_LayerSetPivot(int32_t docId,
    int32_t layerId, const ImmAuthoringLayerPivot * pivot);
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_LayerGetPivot(int32_t docId,
    int32_t layerId, ImmAuthoringLayerPivot * pivotOut);
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_Detach(int32_t docId);
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_IsAttached(int32_t docId, int32_t * attachedOut);
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_DiscardPending(int32_t docId);
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_Commit(int32_t docId, uint64_t * requestedRevisionOut);
// Queue visibility first, then optional timing and pose keys on the same layer.
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_CommitClip(int32_t docId, uint64_t * requestedRevisionOut);
// Atomically edit one channel (transform, opacity or visibility) across layers.
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_CommitKeyGroup(int32_t docId, uint64_t * requestedRevisionOut);
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_GetRevisions(int32_t docId, ImmAuthoringRevisions * revisionsOut);
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_GetCommitStatus(int32_t docId, uint64_t revision,
    ImmAuthoringCommitStatus * statusOut);
// Gain (0..1) and loop are authored. Monitor changes are immediate, session only.
// Pass -1 for previewGain to listen to the authored gain.
// Capture one presented source, independent of playback. info[4] = sample rate, channels,
// interleaved PCM16 sample count, source play flag. Release the returned owner exactly once.
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_CaptureSoundPcm(int32_t docId, int32_t layerId, uint64_t revision, int32_t maxBytes, int32_t *info, const int16_t **samples, void **owner);
IMM_AUTHORING_EXPORT void IMM_AUTHORING_CALL ImmAuthoring_ReleaseSoundPcm(void *owner);
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_GetSoundMix(int32_t docId, int32_t layerId, float * gain, int32_t * loop, int32_t * muted, int32_t * solo);
// The source version is local to a loaded layer. A swap retains the inactive audio for
// undo/redo. Requeue only after presentation, against the same document and layer.
// Release the handle when dropping history. Queued edits retain their own reference.
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_GetSoundSourceInfo(int32_t docId, int32_t layerId, uint64_t *version, uint64_t *bytes, int32_t *channels);
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_CreateSoundSwap(int32_t docId, int32_t layerId, int32_t rate, int32_t channels, const uint8_t *pcm, int32_t bytes, void **handle);
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_QueueSoundSwap(int32_t docId, int32_t layerId, uint64_t version, void *handle);
IMM_AUTHORING_EXPORT void IMM_AUTHORING_CALL ImmAuthoring_ReleaseSoundSwap(void *handle);
// Mono layers only. Type 0/2 = flat/positional, attenuation 0/1/2 = none/linear/log,
// modifier 0/1/2 = none/cone/frustum. Angles and band are radians from the axis.
typedef struct ImmSoundSpatialV1
{
    int32_t type, attenuation, modifier;
    float nearDistance, farDistance, angleX, angleY, band, outside;
} ImmSoundSpatialV1;
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_GetSoundSpatial(int32_t docId, int32_t layerId, ImmSoundSpatialV1 *settings);
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_QueueSoundSpatial(int32_t docId, int32_t layerId, const ImmSoundSpatialV1 *settings);
// Picture projection: plane, mono or stereo equirectangular, cube cross (4:3), vertical strip (1:6).
// The locked flag selects viewer-relative placement. Dimensions report decoded pixels.
// Supply exactly width * height * channels bytes. RGB8 or RGBA8, no colour or orientation changes.
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_CopyPicturePixelsV1(int32_t docId, int32_t layerId,
    uint64_t revision, uint32_t channels, uint8_t *pixels, uint64_t size);
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_GetPictureSettings(int32_t docId, int32_t layerId, int32_t *projection, int32_t *locked, int32_t *width, int32_t *height);
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_QueuePictureSettings(int32_t docId, int32_t layerId, int32_t projection, int32_t locked);
// Prepare copies XYZ + RGBA floats and zero-based triangles without accessing a document.
// Queue once for creation, or swap against a single loaded layer, reusing the inactive
// side for undo. Release after queueing creation or dropping the swap history entry.
// Model display flags match the mesh payload. Bit 0 selects smooth lighting, bit 1 shows edges.
// View only. Off on attach. Does not change saved layer flags or document revisions.
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_SetEditorModelDisplay(int32_t docId, int32_t enabled);
// Opt in to directional visibility on compact Android static paint. Requires
// attached editing with retained strokes. Detach resets the option.
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_SetEditorViewFade(int32_t docId, int32_t enabled);
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_GetModelDisplay(int32_t docId, int32_t layerId, int32_t *flags);
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_QueueModelDisplay(int32_t docId, int32_t layerId, int32_t flags);
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_GetModelInfo(int32_t docId, int32_t layerId, uint64_t *version, uint64_t *bytes, int32_t *vertices, int32_t *faces);
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_PrepareModel(const float *vertices, uint32_t count, const uint32_t *indices, uint32_t triangles, void **handle);
// Validate a loaded source without allocating a layer or changing document state.
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_CheckReferenceCopy(int32_t docId, int32_t source);
// Copies the loaded asset and pivot. The caller supplies layer properties and keys after presentation.
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_QueueReferenceCopy(int32_t docId, int32_t source, int32_t parent, int32_t index, const char *nameUtf8, uint32_t nameLength, uint32_t *id);
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_QueueModelLayer(int32_t docId, int32_t parentId, int32_t index, const char *nameUtf8, uint32_t nameLength, void *handle, uint32_t *id);
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_QueueModelSwap(int32_t docId, int32_t layerId, uint64_t version, void *handle);
IMM_AUTHORING_EXPORT void IMM_AUTHORING_CALL ImmAuthoring_ReleaseModel(void *handle);
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_QueueSoundMix(int32_t docId, int32_t layerId, float gain, int32_t loop);
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_SetSoundMonitor(int32_t docId, int32_t layerId, int32_t muted, int32_t solo, float previewGain);
// info[4] receives frame count, sample rate, channel count and loop flag.
// Query with bins=0 first. Otherwise supply bins * channels floats for
// interleaved absolute peaks, with bins <= min(frame count, 65536).
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_SoundGetPeaks(int32_t docId,
    int32_t layerId, uint32_t * info, uint32_t bins, float * peaks, uint32_t capacity);
// Copy an encoded flat PNG or JPEG (32 MiB, 4096 px per side maximum).
// childIndex = -1 appends. Decode errors reject the commit before publication.
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_PictureCreate2D(
    int32_t docId, int32_t parentLayerId, int32_t childIndex, const char * nameUtf8, uint32_t nameLength,
    const uint8_t * encoded, uint32_t byteCount, int32_t * layerIdOut);
// Copies interleaved little-endian PCM16 (mono/stereo, 8-192 kHz) into the current
// transaction. Commit and wait for presentation before using the new layer.
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_SoundCreatePcm16(int32_t docId,
    int32_t parentLayerId, const char * nameUtf8, uint32_t nameLength, uint32_t sampleRate,
    uint32_t channels, const uint8_t * pcm, uint32_t byteCount, int32_t * layerIdOut);
// Paint starts with one empty drawing and frame zero mapped to it; query its
// handle after publication and use the normal drawing geometry edit operations.
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_LayerCreate(int32_t docId,
    int32_t parentLayerId, int32_t layerType, const char * nameUtf8, uint32_t nameLength,
    int32_t * layerIdOut);
// Insert paint, group or sequence before the zero-based child index. -1 appends as in LayerCreate.
// A paint layer inserted before another paint layer inherits its frame rate.
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_LayerCreateAt(int32_t docId,
    int32_t parentLayerId, int32_t layerType, int32_t childIndex, const char * nameUtf8,
    uint32_t nameLength, int32_t * layerIdOut);
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_LayerDestroy(int32_t docId,
    int32_t layerId);
// Queue exactly one replacement drawing on upper first, containing both sets
// of strokes in upper's local coordinates. Consume it and retire the adjacent
// lower paint layer in the same commit. Discard pending edits on failure.
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_PaintMergeDown(int32_t docId,
    int32_t upper, int32_t lower);
// Queue replacement geometry on an empty single-frame paint layer immediately
// above group, then flatten. Callers bake transforms and check visibility and
// animation. Commit publishes the geometry and group removal together.
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_GroupFlatten(int32_t docId,
    int32_t group, int32_t destination);
// Estimated retained CPU payload, including drawings that have no current exposure.
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_GetPaintLayerHistoryBytes(
    int32_t docId, int32_t layerId, uint64_t * bytes);

// Probe support (0). Suspend (1) or restore (2) a paint, model, picture, sound,
// viewpoint or group layer in the next commit, preserving order and drawing handles.
// Nested sequence groups are supported when the subtree has no action keys.
// Use GetPaintLayerHistoryBytes to check subtree support before suspending a group.
// Discard (3) releases a suspended undo entry without a commit.
// Flatten (4) retains the source group when replacing its preceding blank
// paint sibling's geometry. Restore (2) on the hidden ID exchanges the pair.
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_PaintLayerHistory(int32_t docId,
    int32_t layerId, int32_t action);

IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_LayerReparent(int32_t docId,
    int32_t layerId, int32_t parentLayerId, int32_t childIndex);
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_LayerGetProperties(int32_t docId, int32_t layerId,
    ImmAuthoringLayerProperties * propertiesOut);
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_LayerSetProperties(int32_t docId, int32_t layerId,
    const ImmAuthoringLayerProperties * properties);
// Nonroot group/paint/spawn name edit. UTF-8 bytes are copied when queued.
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_LayerSetName(int32_t docId,
    int32_t layerId, const char * nameUtf8, uint32_t nameLength);
// requiredBytes includes the terminating NUL. Null buffer/capacity zero queries
// size. Insufficient capacity reports requiredBytes and preserves the buffer.
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_LayerGetName(int32_t docId,
    int32_t layerId, char * nameUtf8, uint32_t capacity, uint32_t * requiredBytes);
// Visibility keys refresh ordinary group/static-paint/spawn subtrees. Nonroot
// timeline groups and media/instance/other-resource descendants are unsupported.
// DrawInTime accepts finite nonnegative doubleValue on static paint. Publication
// resamples a held pose; removing its final key restores the layer's base value.
// Draw-in rendering availability is separate from canonical key authoring.
// Action uses uintValue: 0 Stop on timeline groups, 1 Play / 2 Loop on root,
// 3 MakeDefault on viewpoints. MakeDefault tracks actual execution order;
// removal/Undo changes effect membership without replay or active-view selection.
// Step interpolation only; boolValue stays zero, never a consumed-action flag.
// Publication preserves existing holds and unchanged live consumption. New past
// identities are consumed, exact/future identities armed.
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_KeySet(int32_t docId, int32_t layerId,
    const ImmAuthoringKey * key);
// Document background in linear RGB. Set queues one edit, published by Commit.
// Camera track v1. IDs refer to existing groups. The group supplies name and animated pose.
// Ticks use the evaluated root timeline. A default of -1 with empty arrays clears the track.
typedef struct ImmCameraLensV1 { int32_t layer; float verticalFovDegrees, aspect; } ImmCameraLensV1;
typedef struct ImmCameraCutV1 { int64_t tick; int32_t layer; uint32_t reserved; } ImmCameraCutV1;

IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_SetCameraTrackV1(int32_t docId,
    int32_t defaultLayer, const ImmCameraLensV1 *cameras, uint32_t count,
    const ImmCameraCutV1 *cuts, uint32_t cutCount);
// Query sizes with both buffers null. Non-null buffers must hold the entire result.
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmGetCameraTrackV1(int32_t docId,
    int32_t *defaultLayer, ImmCameraLensV1 *cameras, uint32_t capacity, uint32_t *count,
    ImmCameraCutV1 *cuts, uint32_t cutCapacity, uint32_t *cutCount);
// -1 follows cuts. The pose is in IMM document space with local -Z forward and +Y up.
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmEvaluateCameraV1(int32_t docId,
    int32_t layer, ImmCameraLensV1 *lens, ImmAuthoringLayerPivot *pose);

IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_GetBackgroundColor(int32_t docId,
    float * red, float * green, float * blue);
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_SetBackgroundColor(int32_t docId,
    float red, float green, float blue);
// One atomic edit. Each static paint layer must occur once at most.
// Preserve drawing slots and the current clock time when retiming playback.
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_PaintSetFrameRates(int32_t docId,
    const int32_t * layerIds, const uint32_t * rates, uint32_t count);
// Canonical static-paint repeat count; zero repeats indefinitely. Publication
// re-evaluates active Loop keys without replacing the canonical value.
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_PaintSetMaxRepeatCount(int32_t docId,
    int32_t layerId, uint32_t count);
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_PaintGetMaxRepeatCount(int32_t docId,
    int32_t layerId, uint32_t * countOut);
// Non-root groups only. Duration uses 12600 ticks per second. Zero repeat loops indefinitely.
// Queued as one property edit. Get the canonical settings with ImmAuthoring_LayerGetTimeline.
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_GroupSetTimeline(int32_t docId,
    int32_t layerId, int32_t enabled, int64_t durationTicks, uint32_t repeat);
// Read-only evaluated timing. Offset is the currently evaluated Offset key in
// parent-timeline seconds; repeat counts remain canonical (zero means infinite).
// Non-paint layers return zero paint frame rate/frame count.
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_LayerGetTimeline(int32_t docId,
    int32_t layerId, int32_t * isTimelineOut, double * durationSecondsOut,
    double * startOffsetSecondsOut, uint32_t * paintFrameRateOut,
    uint32_t * paintNumFramesOut, uint32_t * maxRepeatCountOut);
// Session-only root playback loop in 12600 Hz ticks, [start, end). Both zero clears it.
// Paused seeks can inspect any time. This does not author a key or change the saved scene.
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_SetPlaybackRange(int32_t docId,
    int64_t start, int64_t end);
// Root or nonroot timeline Group only. Requires at least sizeof(clock) output
// capacity; invalid/not-ready/async-owned queries leave caller memory unchanged.
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_TimelineGetClock(int32_t docId,
    int32_t timelineLayerId, ImmAuthoringTimelineClock * clockOut, uint32_t capacityBytes);
// Independent, initially muted preview of a nested timeline. Actions: 0 begin
// paused, 1 seek (unwrapped ticks, paused), 2 play, 3 pause, 4 exit,
// 5 enable independent audio, 6 mute/release preview voices. Calls publish
// under the scene mutex. Main runtime state is restored on exit; committed
// descendant keys/properties/frame tables remain and resample at the main clock.
// Boundary, sound, structure and drawing-geometry edits are unsupported in preview.
// Visibility edits retain static-subtree restrictions. Exit returns QUEUE_FULL
// while a commit is pending and automatically completes once that commit drains.
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_TimelinePreviewControl(int32_t docId,
    int32_t timelineLayerId, int32_t action, int64_t ticks);
// Accumulated evaluated layer/ancestor transform in document coordinates;
// excludes document placement and viewer/camera transforms. Reuses the 48-byte
// pivot layout as a transform value; initialize its size/version before calling.
// Preview descendants use the active composition boundary's coordinates.
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_LayerGetWorldTransform(int32_t docId,
    int32_t layerId, ImmAuthoringLayerPivot * transformOut);
// Same placement, sampled together with current local bounds (minX, maxX,
// minY, maxY, minZ, maxZ). Returns NOT_FOUND if no drawable bounds exist.
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_LayerGetBounds(int32_t docId,
    int32_t layerId, ImmAuthoringLayerPivot * transformOut, float boundsOut[6]);
// Requires an attached editing session. Channel target eligibility only; key
// values, preview scope and pending edits retain their normal validation.
// Does not queue an edit or change revisions.
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_KeyGetEditability(int32_t docId,
    int32_t layerId, int32_t property);
// Stored key times use the parent timeline's coordinates, before content Offset.
// Keys are indexed in time order. The key output uses the existing 80-byte layout.
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_KeyGetCount(int32_t docId,
    int32_t layerId, int32_t property, uint32_t * countOut);
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_KeyGet(int32_t docId,
    int32_t layerId, int32_t property, uint32_t index, ImmAuthoringKey * keyOut);
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_KeyRemove(int32_t docId, int32_t layerId,
    int32_t property, double timeSeconds);
// Resolve the current playback index to an authoring layer. Pass -1 for the
// initial viewpoint. Returns -1 if absent. Resolve again after hierarchy edits.
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_GetSpawnAreaLayerId(int32_t docId, int32_t index);
// Queue one PNG (up to 1024 x 1024 and 4 MiB) as a standalone edit. The input
// is copied before return. Existing transform, tracking and volume stay intact.
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_SpawnAreaSetThumbnail(
    int32_t docId, int32_t layerId, const uint8_t * png, uint32_t byteCount);
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_SetInitialSpawnArea(int32_t docId,
    int32_t layerId);
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_SpawnAreaSet(int32_t docId,
    int32_t layerId, const ImmAuthoringSpawnArea * spawnArea);
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_SpawnAreaGet(int32_t docId,
    int32_t layerId, ImmAuthoringSpawnArea * spawnAreaOut);
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_PaintSaveVersion(void);

// Capture an attached, idle static paint document at the presented revision.
// Save API v1 supports static paint, exposures, repeats and v2 timeline keys.
// Save API v2 also persists layer hierarchy, names, transforms, pivots, opacity
// and spawn areas. A hidden base layer has no independent field in Layerdes and
// fails with UNSUPPORTED. The caller owns the buffer until ReleasePaintSave.
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_SavePaintToMemory(
    int32_t docId, uint64_t expectedRevision, const uint8_t **bytes, uint64_t *size);
// Explicit playback export. Excluded tracks retain ordinary animated groups,
// without the corresponding extension or mesh bytes. Release with ReleasePaintSave.
enum { IMM_PUBLISH_CAMERAS = 1, IMM_PUBLISH_MODELS = 2 };
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_PublishImmV1(
    int32_t docId, uint64_t expectedRevision, uint32_t flags, const uint8_t **bytes, uint64_t *size);
// Exclude the specified live viewpoint layer IDs only in the published file.
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_PublishImmV2(
    int32_t docId, uint64_t expectedRevision, uint32_t flags, const uint32_t *excludedViewpoints,
    uint32_t count, const uint8_t **bytes, uint64_t *size);
IMM_AUTHORING_EXPORT void IMM_AUTHORING_CALL ImmAuthoring_ReleasePaintSave(const uint8_t *bytes);

// Available on static paint loaded with source retention. UINT32_MAX queries drawing
// metadata alone. A nonempty drawing reports the first stroke's colorSpace and
// flipped as defaults for rebuilding it. Query individual strokes for mixed formats.
// For a stroke, query with zero capacity then supply pointCount points
// at the same presented revision. No borrowed pointers escape the player.
typedef struct ImmAuthoringStrokeInfo
{
    uint32_t structSize, structVersion, strokeCount, pointCount;
    int32_t brush, visibility, colorSpace, flipped;
    float biggestStroke;
} ImmAuthoringStrokeInfo;

// Temporarily hide stroke ordinals during a grip preview. A zero count clears
// all masks in this document. The preview does not alter geometry or revisions.
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_SetGripMask(int32_t docId,
    int32_t layerId, uint64_t drawingId, uint64_t revision, const uint32_t * strokes, uint32_t count);

// Drawing-local query against the presented revision. count is the total number of hits.
// If count exceeds capacity, retry with a larger buffer before consuming any results.
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_QueryStrokesV1(
    int32_t docId, int32_t layerId, uint64_t drawingId, uint64_t revision, const ImmStrokeQueryV1 *query,
    ImmStrokeHitV1 *hits, uint32_t capacity, ImmStrokeQueryStatsV1 *stats);

IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_DrawingReadStroke(
    int32_t docId, int32_t layerId, uint64_t drawingId, uint64_t expectedRevision,
    uint32_t index, ImmAuthoringStrokeInfo *info, uint32_t capacity, ImmAuthoringPoint *points);
// Same revision and capacity rules as DrawingReadStroke. Zero means untagged.
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_DrawingReadStrokeV2(
    int32_t docId, int32_t layerId, uint64_t drawingId, uint64_t expectedRevision,
    uint32_t index, ImmAuthoringStrokeInfo *info, uint32_t capacity, ImmAuthoringPoint *points, uint32_t *sourceId);

IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_DrawingGetHandle(int32_t docId, int32_t layerId,
    int32_t drawingIndex, uint64_t * drawingIdOut);
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_DrawingCreate(int32_t docId, int32_t layerId,
    uint64_t * drawingIdOut);
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_DrawingDestroy(int32_t docId, int32_t layerId,
    uint64_t drawingId);
// Queue the colors of one existing stroke against the document's presented revision.
// rgba contains four linear floats per point and is copied before returning.
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_DrawingSetStrokeColors(int32_t docId,
    int32_t layerId, uint64_t drawingId, uint64_t expectedRevision, uint32_t strokeIndex,
    uint32_t pointCount, const float *rgba);

// Each entry identifies a distinct existing stroke and its point count. The RGBA data
// is tightly packed in entry order, with four linear floats per point.
typedef struct ImmAuthoringStrokeColorEdit
{
    uint32_t strokeIndex;
    uint32_t pointCount;
} ImmAuthoringStrokeColorEdit;

// Queue all edits for one drawing against a single presented revision.
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_DrawingSetStrokeColorBatch(int32_t docId,
    int32_t layerId, uint64_t drawingId, uint64_t expectedRevision, uint32_t editCount,
    const ImmAuthoringStrokeColorEdit *edits, uint32_t rgbaCount, const float *rgba);
// A commit can update distinct existing static drawings across paint layers atomically.
// Queue at most one geometry operation per drawing. Creation and colour-only edits
// remain separate. Use the same presented revision for all incremental operations.
// A newly reserved drawing accepts zero elements with a positive packing scale.
// For a published drawing use revision-checked erase instead.
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_DrawingSetGeometry(int32_t docId, int32_t layerId,
    uint64_t drawingId, const ImmAuthoringDrawingGeometry * geometry);
// Queue exactly one new tail stroke for an existing static drawing. A width bound
// that exceeds the current packing scale requires the full geometry replacement path.
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_DrawingAppendStroke(int32_t docId, int32_t layerId,
    uint64_t drawingId, uint64_t expectedRevision, const ImmAuthoringDrawingGeometry * geometry);
// Undo the most recent incremental append to this drawing. Older checkpoints
// remain available within the bounded append history. A full replacement clears them.
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_DrawingRemoveAppendedStroke(int32_t docId,
    int32_t layerId, uint64_t drawingId, uint64_t expectedRevision, uint32_t strokeIndex);

// Edit one stroke in the current drawing order, against the presented revision.
// Both operations keep the existing packing scale. The supplied width bound
// must fit that scale. Use full geometry replacement to change the scale or
// empty the drawing.
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_DrawingEraseStroke(int32_t docId,
    int32_t layerId, uint64_t drawingId, uint64_t expectedRevision, uint32_t strokeIndex, float widthScale);
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_DrawingInsertStroke(int32_t docId,
    int32_t layerId, uint64_t drawingId, uint64_t expectedRevision, uint32_t strokeIndex,
    const ImmAuthoringDrawingGeometry *geometry);

// Atomic section edits use strictly increasing indices. Erase in source order, leaving at
// least one stroke. Insert in final order, supplying one index per new geometry element.
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_DrawingEraseStrokes(
    int32_t docId, int32_t layerId, uint64_t drawingId, uint64_t expectedRevision,
    const uint32_t *strokeIndices, uint32_t count, float widthScale);
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_DrawingInsertStrokes(
    int32_t docId, int32_t layerId, uint64_t drawingId, uint64_t expectedRevision,
    const uint32_t *strokeIndices, const ImmAuthoringDrawingGeometry *geometry);

// Remove source indices and insert one stroke per geometry element at final indices in one
// revision. Each index list must be nonempty and strictly increasing. Retained order is stable.
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_DrawingSpliceStrokes(
    int32_t docId, int32_t layerId, uint64_t drawingId, uint64_t expectedRevision,
    const uint32_t *removed, uint32_t removedCount, const uint32_t *inserted,
    const ImmAuthoringDrawingGeometry *geometry);

// Replace selected strokes atomically. Supply one strictly increasing drawing index per
// geometry element. Brush, point count, winding and width packing must remain compatible.
// A topology change requires DrawingSetGeometry instead.
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_DrawingReplaceStrokes(
    int32_t docId, int32_t layerId, uint64_t drawingId, uint64_t expectedRevision,
    const uint32_t *strokeIndices, const ImmAuthoringDrawingGeometry *geometry);

// Legacy index-based creation is retained as an unsupported export. New callers reserve a
// stable handle with ImmAuthoring_DrawingCreate and supply geometry in the same open batch.
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_DrawingAdd(int32_t docId, int32_t layerId,
    int32_t brush, int32_t visible, const ImmAuthoringPoint * points, int32_t numPoints,
    float biggestStroke, int32_t colorSpace, int32_t frameIndex, int32_t * drawingIndexOut);
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_FrameSet(int32_t docId, int32_t layerId,
    int32_t frameIndex, int32_t drawingIndex);
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_FrameGetDrawingHandle(int32_t docId,
    int32_t layerId, int32_t frameIndex, uint64_t * drawingIdOut);
// A batch may target a handle reserved by DrawingCreate after DrawingSetGeometry has supplied
// that drawing's contents. Creation, geometry publication, and frame mapping then present as
// one revision.
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_FrameSetHandle(int32_t docId, int32_t layerId,
    int32_t frameIndex, uint64_t drawingId);
// Replace the entire frame table atomically. Zero frames accepts a null pointer and
// renders no drawing. Nonempty tables use stable drawing handles from this layer;
// holds are represented by repeated handles. The input is copied before returning.
IMM_AUTHORING_EXPORT int32_t IMM_AUTHORING_CALL ImmAuthoring_FrameSequenceSetHandles(int32_t docId,
    int32_t layerId, const uint64_t * drawingIds, uint32_t frameCount);

#ifdef __cplusplus
}
#endif

#undef IMM_AUTHORING_CALL
#undef IMM_AUTHORING_EXPORT
