#pragma once
#include <atomic>
#include "spawnAreaState.h"

#include <deque>
#include <memory>
#include <mutex>
#include <string>
#include <vector>

#include "libImmCore/src/libBasics/piMutex.h"

#include "layerRenderers/layerRendererPaint/layerRendererPaint.h"
#include "layerRenderers/layerRendererPicture/layerRendererPicture.h"
#include "layerRenderers/layerRendererSound/layerRendererSound.h"
#include "layerRenderers/layerRendererModel/layerRendererModel.h"
#include "mngrPlayer.h"
#include "renderMode.h"

#include "../../libImmImporter/src/document/sequence.h"
#include "../../libImmImporter/src/document/layerSpawnArea.h"
#include "../../libImmImporter/src/document/layerSound.h"
#include "../../libImmImporter/src/document/layerModel3d.h"
#include "../../libImmImporter/src/document/layerPaintStatic.h"

namespace ImmPlayer {

    enum class KeyBatchMode { SingleTrack, Clip, LayerGroup };

    // Solid preserves the native player's original treatment of model layers.
    enum class ModelPlayback : uint8_t { Solid, Disabled, Authored };

    // Applied before a document enters the asynchronous load/render pipeline.
    struct LoadOptions
    {
        bool initiallyHidden = false;
        bool suppress360Backdrops = false;
        bool retainStrokePoints = false;
        ModelPlayback models = ModelPlayback::Solid;
    };

    class Document
    {
    public:
        Document();
        ~Document();

        enum class LoadingState : int
        {
            LoadingPending = 0,
            LoadingCPU = 1,
            LoadingSPU = 7,
            LoadingGPU = 2,
            LoadingComplete = 10,
            Loaded = 3, // playing
            UnloadingGPU = 4,
            UnloadingSPU = 11,
            UnloadingCPU = 5,
            UnloadingCompleted = 12,
            StopingLoadingAsync = 13,
        };

        enum class ErrorState : int
        {
            NoError = 0,
            FailedCPU = 1,
            FailedSPU = 2,
            FailedGPU = 3
        };

        enum class PlaybackState : int
        {
            Playing = 0,		// playing (any case not below)
            Paused = 1,			// paused as requested per user, all animations and sounds stopped
            PausedAndHidden = 2,
            Waiting = 3,		// story waiting for input to proceed, but animations and sounds still playing
            Finished = 4		// story reached the end
        };

        enum class ImportType : int
        {
            IMM_disk = 1,
            IMM_memory = 2,
            EditablePaint = 3
        };

        // Owned by the load job. Geometry is submitted through the existing
        // revisioned drawing APIs while the new document is hidden.
        struct PaintLayout
        {
            struct Key
            {
                ImmImporter::Layer::AnimProperty channel;
                ImmImporter::Layer::AnimKey key;
            };
            struct Node
            {
                uint32_t parent = UINT32_MAX;
                struct Viewpoint
                {
                    ImmImporter::LayerSpawnArea::Volume volume{};
                    ImmImporter::LayerSpawnArea::TrackingLevel tracking{};
                    std::shared_ptr<const ImmImporter::LayerSpawnArea::Thumbnail> preview;
                    bool initial = false;
                };
                std::shared_ptr<Viewpoint> viewpoint;
                std::shared_ptr<ImmImporter::LayerModel::Replacement> model;
                uint32_t modelFlags = 0;
                struct Audio
                {
                    ImmImporter::LayerSound::SourceSwap source;
                    ImmImporter::LayerSound::Spatial spatial;
                    float gain = 1;
                    bool loop = false, play = false;
                };
                std::shared_ptr<Audio> audio;
                std::shared_ptr<std::vector<uint8_t>> picture;
                int pictureProjection = 0;
                bool viewerLocked = false;
                ImmImporter::Layer::Type type = ImmImporter::Layer::Type::Group;
                std::wstring name;
                bool visible = true, timeline = false;
                float opacity = 1.0f;
                ImmCore::trans3d transform = ImmCore::trans3d::identity(), pivot = ImmCore::trans3d::identity();
                ImmCore::piTick duration = ImmCore::piTick(0);
                uint32_t repeats = 1, paintRepeats = 1, drawingCount = 0;
                std::vector<uint32_t> frames;
                std::vector<Key> keys;
            };
            uint32_t frameRate = 0;
            ImmCore::vec3 background;
            std::vector<Node> nodes;
        };

        struct SpawnAreaInfo
        {
            const wchar_t *mName;
            int mVersion;
            bool mIsFloorLevel;
            ImmCore::trans3d mSpawnAreaToWorld;
            ImmImporter::LayerSpawnArea::Volume mVolume;
            bool mAnimated = false;
            int mLayerId = -1;
        };

        struct Command
        {
            enum class Type : int
            {
                None = 0,
                Load = 1,
                Unload = 2,
                SkipForward = 3,
                SkipBack = 4,
                Hide = 5,
                Show = 6,
                Pause = 7,
                Resume = 8,
                Restart = 9,
                Continue = 10,
                SetChapter = 11,
                AuthoringCommit = 12,
                RequestSetChapter = 13,
                RequestSetTime = 14
            }mType;
            const uint8_t* mMemoryData = nullptr;
            uint64_t mMemorySize = 0;
            uint64_t mEvaluationRequest = 0;
            int64_t mSeekStartTicks = 0;
            int64_t mSeekStopTicks = 0;
            ImmCore::piString mStrArg;
            uint64_t mIntArg;
            ImportType mFileType;
        };

        bool Init(const wchar_t* name, uint32_t id, const LoadOptions & options = {});
        void SetInitialPaint(std::unique_ptr<PaintLayout> layout) { mInitialPaint = std::move(layout); }
        bool GetSuppress360Backdrops() const { return mSuppress360Backdrops; }
        void End(void);

        ImmImporter::Sequence *GetSequence(void);

        ImmCore::trans3d GetDocumentToWorld(void) const;
        void SetDocumentToWorld(const ImmCore::trans3d & m);

        LoadingState  GetLoadingState(void);
        ErrorState    GetErrorState(void);
        PlaybackState GetPlaybackState(void);

        bool UpdateStateCPU(
            LayerRendererSound *layerRenderSound,
            LayerRendererPaint *layerPaintRender,
            LayerRendererPicture *layerRenderPicture,
            LayerRendererModel *layerRendererModel,
            ImmImporter::Drawing::ColorSpace colorSpace,
            ImmImporter::Drawing::PaintRenderingTechnique renderingTechnique,
            ImmCore::piSoundEngine* soundEngine, ImmCore::piLog *log, const ImmCore::piTick time, const Command * command,
            const Command * queuedCommand = nullptr);
        bool UpdateStateGPU(LayerRendererPaint *layerPaintRender, LayerRendererPicture *layerRenderPicture, LayerRendererModel *layerRenderModel,
            ImmCore::piRenderer* renderer, ImmCore::piLog *log, ImmImporter::Drawing::ColorSpace colorSpace,
            LayerRendererSound *sounds = nullptr, ImmCore::piSoundEngine *engine = nullptr);
        void UnloadSync(
            LayerRendererSound *layerRenderSound,
            LayerRendererPaint *layerPaintRender,
            LayerRendererPicture *layerRenderPicture,
            LayerRendererModel *layerRendererModel,
            ImmImporter::Drawing::ColorSpace colorSpace,
            ImmImporter::Drawing::PaintRenderingTechnique renderingTechnique,
            ImmCore::piSoundEngine *soundEngine,
            ImmCore::piRenderer *renderer,
            ImmCore::piLog *log,
            const ImmCore::piTick now);

        int GetChapterCount(void) const;
        int GetCurrentChapter(void) const;

        bool GetHasAudio(void);

        void CancelLoading(void);

        float GetVolume(void) const;
        void SetVolume( float volume, ImmCore::piLog *log );

        ImmCore::bound3d GetBBox(void) const;

        int  GetSpawnAreaCount();
        int  GetSpawnArea();
        int  GetInitialSpawnArea();
        int  GetInitialSpawnAreaLayerId(bool authored = false) const;
        void SetSpawnArea(int spawnAreaId);
        const ImmCore::piImage* GetSpawnAreaScreenshot(int spawnAreaId);
        void GetSpawnAreaInfo(SpawnAreaInfo &info, int spawnAreaId);
        bool GetSpawnAreaNeedsUpdate();
        void SetSpawnAreaNeedsUpdate(bool state);

        bool IsSpawnAreaAvailable(int spawnAreaId);
        int GetAvailableSpawnAreaIds(int capacity, int * ids);
        int GetSpawnAreaSnapshot(SpawnAreaSnapshot & snapshot, int capacity, int * ids);
        bool TrySetActiveSpawnAreaId(int spawnAreaId, uint64_t expectedEvaluationRevision,
            SpawnAreaPoseState & pose);
        bool CanRequestPlaybackEvaluation() const;
        uint64_t BeginPlaybackEvaluationRequest();

        void GetTime(ImmCore::piTick now, ImmCore::piTick* timeSinceStart, ImmCore::piTick* timeSinceStop);
        void SetTime(ImmCore::piTick now, ImmCore::piTick timeSinceStart, ImmCore::piTick timeSinceStop);

        void UnloadCPU(LayerRendererPaint * layerRendererPaint, LayerRendererPicture * layerRendererPicture,
            LayerRendererModel * layerRendererModel, ImmCore::piLog * log);
		bool GetHasPlays(void) const;
        void SetCommandId(int id);
        int  GetCommandId(void);
        bool IsSequenceReady(void) const { return mSequenceReady; }
        // Read only while holding the owning Player's scene/publication mutex.
        ImmCore::piTick GetCompletedCPUTime() const { return mLastCPUTime; }
        int32_t SetPlaybackRange(int64_t start, int64_t end);
        uint64_t GetEvaluationRevision() const { return mEvaluationRevision; }
        // Called only under the Player scene mutex. Preview reuses evaluated
        // objects; canonical child-track/property edits survive returning to main.
        // Structural, drawing-geometry and sound edits require leaving preview.
        int32_t ControlTimelinePreview(ImmImporter::Layer * boundary, int32_t action,
            ImmCore::piTick ticks, ImmCore::piTick now, ImmCore::piLog * log,
            LayerRendererSound * renderer = nullptr, ImmCore::piSoundEngine * sound = nullptr);
        const ImmImporter::Layer::EvaluationContext * GetTimelinePreviewContext() const;
        ImmImporter::Layer * GetTimelinePreviewBoundary() const;
        ImmCore::piTick GetTimelineMainCPUTime() const;
        // Pause original voices without playing, stopping or seeking them. Preview
        // dispatch must bypass their ordinary GlobalWork until the session exits.
        bool PauseTimelinePreviewSounds(LayerRendererSound * renderer, ImmCore::piSoundEngine * sound);
        void GlobalWorkTimelinePreviewAudio(LayerRendererSound * renderer, ImmCore::piSoundEngine * sound,
            ImmCore::piLog * log, float volume, ImmCore::piTick now);
        bool GetTimelinePreviewAudioEnabled() const;
        bool GetTimelinePreviewAudioPending() const;

        //----------------------------------------------------------------------
        // Live editing. Additive: nothing changes for a document that is only
        // playing, because dirty refreshes run only after AttachEditing and only
        // in the Loaded state.
        //----------------------------------------------------------------------

        bool AttachEditing(void);
        int32_t AdoptProjectPaint(uint32_t *frameRate);
        bool DetachEditing(void);
        bool DiscardPendingEdits(void);
        bool IsEditing(void) const { return mEditing; }
        bool LoadsModels() const { return mModels != ModelPlayback::Disabled; }
        bool UseModelStyles() const { return mEditing ? mEditorModelDisplay : mModels == ModelPlayback::Authored; }
        void SetEditorModelDisplay(bool enabled) { mEditorModelDisplay = enabled; }
        bool EditorViewFade() const { return mEditing && mEditorViewFade; }
        bool SetEditorViewFade(bool enabled)
        {
            if (!mEditing || (enabled && !mRetainStrokePoints)) return false;
            mEditorViewFade = enabled;
            return true;
        }
        uint64_t GetRevision(void) const { return mPresentedRevision; }

        enum class AuthoringCommitState : int32_t
        {
            Unknown = 0,
            Queued = 1,
            Preparing = 2,
            Prepared = 3,
            Presented = 4,
            Rejected = 5
        };

        struct AuthoringRevisions
        {
            uint64_t mRequested = 0;
            uint64_t mPrepared = 0;
            uint64_t mPresented = 0;
        };
        AuthoringRevisions GetTimelineQueryRevisions() const
        { return AuthoringRevisions{mRequestedRevision, mPreparedRevision, mPresentedRevision}; }

        struct AuthoringCommitStatus
        {
            uint64_t mRevision = 0;
            AuthoringCommitState mState = AuthoringCommitState::Unknown;
            int32_t mResult = 0;
            uint32_t mFailingCommand = 0;
            uint64_t mObject = 0;
            // Internal monotonic timestamps, not part of the exported C status ABI.
            uint64_t mCommitStartedNs = 0;
            uint64_t mPreparingNs = 0;
            uint64_t mPreparedNs = 0;
            uint64_t mPresentedNs = 0;
            uint64_t mRejectedNs = 0;
        };

        using AuthoringElementGeometry = ImmImporter::DrawingStatic::StrokeGeometry;

        struct PaintSave
        {
            ImmCore::CameraTrack cameras;
            bool publish = false, includeCameras = true, includeModels = true;
            std::vector<uint32_t> excludedViewpoints;
            bool backgroundEdited = false;
            ImmCore::vec3 background = ImmCore::vec3(0.0f);
            struct Drawing
            {
                uint64_t offset = 0, size = 0;
                std::vector<AuthoringElementGeometry> strokes;
            };
            struct Layer
            {
                uint64_t header, offset, size;
                uint32_t asset, repeat;
                std::vector<uint32_t> frames;
                std::vector<Drawing> drawings;
            };
            struct Track
            {
                uint64_t start, end, timeline;
                ImmImporter::Layer::AnimProperty property;
                std::vector<uint64_t> descriptors;
                std::vector<ImmImporter::Layer::AnimKey> keys;
            };
            struct Node
            {
                ImmImporter::Layer::Type type;
                uint64_t descriptor, timeline, duration;
                uint32_t children, repeat, asset, paint = UINT32_MAX;
                uint32_t firstTrack, trackCount, fps = 0;
                bool isTimeline, writeSpawn = false, floor = false, screenshot = false;
                float opacity;
                ImmCore::trans3d transform, pivot;
                std::wstring name;
                std::vector<uint8_t> wav;
                std::vector<uint8_t> model;
                uint32_t modelShading = 0, modelWireframe = 0;
                std::shared_ptr<const std::vector<uint8_t>> image;
                float soundDuration = 0;
                bool writeMix = false;
                float soundGain = 1.0f;
                bool soundLoop = false;
                bool writeSpatial = false, soundPlay = true;
                int32_t pictureProjection = -1;
                bool viewerLocked = false;
                ImmImporter::LayerSound::Spatial spatial;
                ImmImporter::LayerSpawnArea::Volume volume{};
            };
            std::vector<Node> nodes; // preorder, including the root
            std::wstring initialSpawn;
            std::vector<Track> tracks;
            std::vector<uint8_t> source;
            std::vector<Layer> layers;
        };
        int CapturePaintSave(uint64_t revision, PaintSave &out);
        struct StrokeSnapshot
        {
            uint32_t strokeCount = 0, pointCount = 0;
            float biggestStroke = 0;
            bool flipped = false;
            ImmImporter::Drawing::ColorSpace colorSpace{};
            AuthoringElementGeometry geometry;
        };
        int QueryStrokes(uint32_t layerId, uint64_t drawingId, uint64_t revision,
        const ImmStrokeQueryV1 &query, ImmStrokeHitV1 *hits, uint32_t capacity, ImmStrokeQueryStatsV1 &stats);
        int ReadStroke(uint32_t layerId, uint64_t drawingId, uint64_t revision,
            uint32_t index, uint32_t capacity, StrokeSnapshot &out) const;
        bool GetDrawingHandle(uint32_t layerId, uint32_t drawingIndex, uint64_t * drawingIdOut) const;
        bool GetFrameDrawingHandle(uint32_t layerId, uint32_t frameIndex, uint64_t * drawingIdOut) const;
        int32_t QueueDrawingCreation(uint32_t layerId, uint64_t * drawingIdOut);
        int32_t QueueDrawingDeletion(uint32_t layerId, uint64_t drawingId);
        int32_t QueueStrokeColors(uint32_t layerId, uint64_t drawingId,
            uint64_t expectedRevision, std::vector<StrokeColorEdit> edits);
        enum class GeometryEditMode { Replace, Append, RemoveAppended, Section, ReplaceStrokes };
        int32_t QueueDrawingGeometry(uint32_t layerId, uint64_t drawingId,
            std::vector<AuthoringElementGeometry> elements,
            ImmImporter::Drawing::ColorSpace colorSpace, bool flipped, float biggestStroke,
            GeometryEditMode mode = GeometryEditMode::Replace, uint64_t expectedRevision = 0,
            uint32_t strokeIndex = 0, std::vector<uint32_t> removed = {});
        int32_t QueueFrameMapping(uint32_t layerId, uint32_t frameIndex, uint64_t drawingId);
        static constexpr uint32_t kMaxFrameSequenceLength = 1000000; // Managed MaxFrames default and C ABI ceiling.
        int32_t QueueFrameSequence(uint32_t layerId, std::vector<uint64_t> drawingIds);
        using SoundSwap = std::shared_ptr<ImmImporter::LayerSound::SourceSwap>;
        using ModelSwap = std::shared_ptr<ImmImporter::LayerModel::Replacement>;
        int32_t ModelDisplay(uint32_t layerId, int32_t *display, bool write);
        int32_t GetModelInfo(uint32_t layerId, uint64_t *version, uint64_t *bytes, int32_t *vertices, int32_t *faces);
        int32_t CaptureModel(uint32_t layerId, uint64_t revision, const uint8_t **bytes, uint64_t *size, uint32_t *flags);
        int32_t QueueModelSwap(uint32_t layerId, uint64_t version, const ModelSwap &asset);
        int32_t QueueReferenceCopy(uint32_t source, uint32_t parent, std::wstring name, int32_t index, uint32_t *id);
        int32_t QueueModelLayer(uint32_t parentId, std::wstring name, int32_t index, const ModelSwap &asset, uint32_t *id);
        struct PictureSettings
        {
            int32_t projection = -1;
            bool viewerLocked = false;
        };
        int32_t CopyPicturePixels(uint32_t layer, uint64_t revision, uint32_t channels, uint8_t *pixels, uint64_t size);
        int32_t GetPictureSettings(uint32_t layerId, int32_t *projection, int32_t *locked, int32_t *width, int32_t *height);
        int32_t QueuePictureSettings(uint32_t layerId, int32_t projection, int32_t locked);
        using SoundSpatial = ImmImporter::LayerSound::Spatial;
        struct SoundMix
        {
            float gain = 1.0f;
            bool loop = false;
            SoundSwap source;
            bool setSpatial = false;
            SoundSpatial spatial;
        };
        int32_t GetSoundSpatial(uint32_t layerId, SoundSpatial &spatial);
        int32_t QueueSoundSpatial(uint32_t layerId, const SoundSpatial &spatial);
        int32_t GetSoundSourceInfo(uint32_t layerId, uint64_t *version, uint64_t *bytes, int32_t *channels);
        int32_t QueueSoundSwap(uint32_t layerId, uint64_t version, const SoundSwap &swap);
        struct GroupTiming
        {
            bool enabled = false;
            int64_t durationTicks = 0;
            uint32_t repeat = 1;
        };
        int32_t QueueCameraTrack(const ImmCore::CameraTrack &track);
        int32_t QueueBackgroundColor(const ImmCore::vec3 & color);
        int32_t QueuePaintFrameRates(const int32_t * ids, const uint32_t * rates, uint32_t count);
        int32_t QueueLayerProperties(uint32_t layerId, bool setVisibility, bool visible,
            bool setOpacity, float opacity, bool setTransform,
            const ImmCore::trans3d & transform, bool setPaintRepeat = false,
            uint32_t paintRepeat = 0, const wchar_t * newName = nullptr,
            const ImmCore::trans3d * newPivot = nullptr, const GroupTiming * timing = nullptr,
            const SoundMix * mix = nullptr);
        int32_t GetAnimationKeyEditability(uint32_t layerId, ImmImporter::Layer::AnimProperty property);
        int32_t QueueAnimationKey(uint32_t layerId, ImmImporter::Layer::AnimProperty property,
            ImmCore::piTick time, const ImmImporter::Layer::AnimValue & value,
            ImmImporter::Layer::InterpolationType interpolation);
        int32_t QueueAnimationKeyRemoval(uint32_t layerId,
            ImmImporter::Layer::AnimProperty property, ImmCore::piTick time);
        int32_t QueueInitialSpawnArea(uint32_t layerId);
        int32_t QueueSpawnArea(uint32_t layerId,
            const ImmImporter::LayerSpawnArea::Volume & volume,
            ImmImporter::LayerSpawnArea::TrackingLevel tracking,
            const ImmCore::trans3d & transform,
            std::shared_ptr<const ImmImporter::LayerSpawnArea::Thumbnail> thumbnail = nullptr);
        int32_t QueueGroupLayerCreation(uint32_t parentLayerId, std::wstring name,
            uint32_t * layerIdOut, int32_t childIndex = -1, bool sequence = false);
        int32_t QueuePaintLayerCreation(uint32_t parentLayerId, std::wstring name,
            uint32_t * layerIdOut, int32_t childIndex = -1);
        int32_t GetSoundMix(uint32_t layerId, float * gain, int32_t * loop, int32_t * muted, int32_t * solo);
        int32_t QueueSoundMix(uint32_t layerId, float gain, int32_t loop);
        int32_t SetSoundMonitor(uint32_t layerId, int32_t muted, int32_t solo, float previewGain);
        int32_t GetSoundPeaks(uint32_t layerId, uint32_t * info, uint32_t bins, float * peaks, uint32_t capacity);
        int32_t QueuePictureLayerCreation(uint32_t parentLayerId, std::wstring name,
            int32_t childIndex, std::shared_ptr<const std::vector<uint8_t>> image, uint32_t * layerIdOut);

        int32_t QueueSoundLayerCreation(uint32_t parentLayerId, std::wstring name,
            uint32_t rate, uint32_t channels, std::vector<uint8_t> pcm, uint32_t * layerIdOut);
        int32_t QueueSpawnLayerCreation(uint32_t parentLayerId, std::wstring name,
            uint32_t * layerIdOut);
        int32_t QueueLayerDeletion(uint32_t layerId, int32_t mergeInto = -1, bool flatten = false);
        int32_t GetPaintLayerHistoryBytes(uint32_t layerId, uint64_t & bytes);
        int32_t PaintLayerHistory(uint32_t layerId, int32_t action);
        int32_t SetGripMask(uint32_t layerId, uint64_t drawingId, uint64_t revision, const uint32_t * strokes, uint32_t count);
        int32_t QueueLayerReparent(uint32_t layerId, uint32_t parentLayerId,
            uint32_t childIndex);
        bool GetAuthoringRevisions(AuthoringRevisions * revisionsOut) const;
        bool GetAuthoringCommitStatus(uint64_t revision, AuthoringCommitStatus * statusOut) const;
        bool HasQueuedAuthoringCommit(void) const { return !mSealedBatches.empty(); }

        bool HasUnpublishedEdits() const;
        bool HasPendingEdits(void) const { return !mSealedBatches.empty() || mPendingPresentation.mRevision != 0; }

        // Publish queued edits. The revision advances once the queues have been applied.
        uint64_t CommitEdits(int32_t * resultOut = nullptr, KeyBatchMode mode = KeyBatchMode::SingleTrack);

    private:
        bool mEditing = false;
        bool mEditorModelDisplay = false;
        bool mEditorViewFade = false;
        bool mAdoptedPaint = false;
        void GetSpawnAreaPoseState(int spawnAreaId, SpawnAreaPoseState & pose);
        int64_t mRangeStart = 0, mRangeEnd = 0;
        uint64_t mEvaluationRevision = 0;
        ImmCore::piTick mLastCPUTime = ImmCore::piTick(0);
        struct TimelinePreviewSession;
        std::unique_ptr<TimelinePreviewSession> mTimelinePreview;
        void iEvaluateTimelinePreview(ImmCore::piTick now, ImmCore::piLog * log);
        void iReanchorTimelinePreviewClock(ImmCore::piTick now);
        void iEndTimelinePreview(ImmCore::piTick now);
        void iReconcileActionPublication(ImmImporter::Layer * layer,
            std::vector<ImmImporter::Layer::AnimKey> & keys);
        bool iCanEditTimelinePreview(uint32_t layerId) const;
        void iMarkTimelinePreviewEdit(ImmImporter::Layer * layer, uint32_t fields);
        void iRefreshTimelineEdit(ImmImporter::Layer * layer, uint32_t fields,
            ImmCore::piTick now, ImmCore::piLog * log);
        uint64_t mRequestedPlaybackCommand = 0;
        uint64_t mCompletedPlaybackCommand = 0;
        PlaybackRequestStatus mPlaybackRequestStatus = PlaybackRequestStatus::None;

        uint64_t mRequestedRevision = 0;
        uint64_t mPreparedRevision = 0;
        uint64_t mPresentedRevision = 0;

        struct DrawingHandleEntry
        {
            uint64_t mHandle = 0;
            ImmImporter::Layer * mLayer = nullptr;
            uint32_t mDrawingIndex = 0;
        };

        struct GeometryEdit
        {
            uint32_t mLayerId = 0;
            uint64_t mDrawingId = 0;
            std::vector<AuthoringElementGeometry> mElements;
            std::vector<uint32_t> mRemovedStrokes;
            std::vector<StrokeColorEdit> mStrokeColors;
            uint64_t mExpectedRevision = 0;
            GeometryEditMode mMode = GeometryEditMode::Replace;
            uint32_t mStrokeIndex = 0;
            ImmImporter::Drawing::ColorSpace mColorSpace = ImmImporter::Drawing::ColorSpace::Linear;
            bool mFlipped = false;
            float mBiggestStroke = 0.0f;
        };

        struct DrawingCreation
        {
            uint32_t mLayerId = 0;
            uint64_t mDrawingId = 0;
        };

        struct FrameMapping
        {
            uint32_t mLayerId = 0;
            uint32_t mFrameIndex = 0;
            uint64_t mDrawingId = 0;
        };

        struct FrameSequence
        {
            uint32_t mLayerId = 0;
            std::vector<uint64_t> mDrawingIds;
        };

        struct DrawingDeletion
        {
            uint32_t mLayerId = 0;
            uint64_t mDrawingId = 0;
        };

        struct PaintRate
        {
            uint32_t id, fps;
            ImmImporter::Layer * layer;
        };
        int32_t iCheckPropertyQueue(uint32_t layerId, bool allowGeometry = false);
        int32_t iResolvePaintRates(std::vector<PaintRate> & rates);

        struct LayerPropertyEdit
        {
            bool mSetCameras = false;
            ImmCore::CameraTrack mCameras;
            bool mSetBackground = false;
            ImmCore::vec3 mBackground = ImmCore::vec3(0.0f);
            uint32_t mLayerId = 0;
            int32_t mModelDisplay = -1;
            PictureSettings mPicture;
            ModelSwap mModel;
            bool mSetMix = false;
            SoundMix mMix;
            bool mSetVisibility = false;
            bool mVisible = false;
            bool mSetOpacity = false;
            float mOpacity = 1.0f;
            bool mSetTransform = false;
            ImmCore::trans3d mTransform = ImmCore::trans3d::identity();
            bool mSetGroupTiming = false;
            GroupTiming mGroupTiming;
            bool mSetPaintRepeat = false;
            uint32_t mPaintRepeat = 0;
            std::vector<PaintRate> mPaintRates;
            std::wstring mName;
            bool mSetPivot = false;
            ImmCore::trans3d mPivot = ImmCore::trans3d::identity();
        };

        struct AnimationKeyEdit
        {
            uint32_t mLayerId = 0;
            ImmImporter::Layer::AnimProperty mProperty =
                ImmImporter::Layer::AnimProperty::Visibility;
            ImmCore::piTick mTime = ImmCore::piTick(0);
            ImmImporter::Layer::AnimValue mValue;
            ImmImporter::Layer::InterpolationType mInterpolation =
                ImmImporter::Layer::InterpolationType::None;
            bool mRemove = false;
        };

        struct InitialSpawnAreaEdit
        {
            uint32_t mLayerId = 0;
        };

        struct SpawnAreaEdit
        {
            uint32_t mLayerId = 0;
            ImmImporter::LayerSpawnArea::Volume mVolume = {};
            ImmImporter::LayerSpawnArea::TrackingLevel mTracking =
                ImmImporter::LayerSpawnArea::TrackingLevel::Floor;
            ImmCore::trans3d mTransform = ImmCore::trans3d::identity();
            std::shared_ptr<const ImmImporter::LayerSpawnArea::Thumbnail> mThumbnail;
        };

        struct LayerCreation
        {
            uint32_t mLayerId = 0;
            uint32_t mParentLayerId = 0;
            std::wstring mName;
            ImmImporter::Layer::Type mType = ImmImporter::Layer::Type::Group;
            uint32_t mChildIndex = 0;
            uint32_t mRate = 0, mChannels = 0;
            std::vector<uint8_t> mPcm{};
            std::shared_ptr<const std::vector<uint8_t>> mImage{};
            ModelSwap mModel;
            bool mSequence = false;
            uint32_t mReferenceSource = UINT32_MAX;
        };

        struct LayerDeletion
        {
            uint32_t mLayerId = 0;
            GeometryEdit mMerge;
        };
        ImmImporter::DrawingStatic * iMergeTarget(const GeometryEdit & edit, ImmImporter::Layer * lower);

        struct LayerReparent
        {
            uint32_t mLayerId = 0;
            uint32_t mParentLayerId = 0;
            uint32_t mChildIndex = 0;
            int32_t mHistoryAction = 0;
        };

        struct RetainedPaint
        {
            ImmImporter::Layer * layer = nullptr;
            std::vector<ImmImporter::Layer *> layers;
            uint32_t parentId = 0, index = 0;
            int64_t exchangeId = -1;
            bool discard = false;
            std::vector<DrawingHandleEntry> handles;
            std::vector<ImmImporter::Drawing *> drawings;
        };
        std::vector<RetainedPaint> mRetainedPaint;

        struct PreparedLayerFullName
        {
            ImmImporter::Layer * mLayer = nullptr;
            ImmCore::piString mFullName;
            ImmCore::piString mName;
            bool mInitialized = false;
            bool mHasName = false;

            ~PreparedLayerFullName();
            bool Init(ImmImporter::Layer * layer, const wchar_t * fullName, const wchar_t * name = nullptr);
            void Publish(void);
        };

        static bool iPrepareLayerFullNames(ImmImporter::Layer * layer, const std::wstring & prefix,
            std::vector<std::unique_ptr<PreparedLayerFullName>> & prepared, const wchar_t * newName = nullptr);

        struct SealedBatch
        {
            uint64_t mRevision = 0;
            std::vector<DrawingCreation> mDrawingCreations;
            std::vector<GeometryEdit> mGeometryEdits;
            std::vector<FrameMapping> mFrameMappings;
            std::vector<FrameSequence> mFrameSequences;
            std::vector<DrawingDeletion> mDrawingDeletions;
            std::vector<LayerPropertyEdit> mLayerPropertyEdits;
            std::vector<AnimationKeyEdit> mAnimationKeyEdits;
            KeyBatchMode mKeyMode = KeyBatchMode::SingleTrack;
            std::vector<InitialSpawnAreaEdit> mInitialSpawnAreaEdits;
            std::vector<SpawnAreaEdit> mSpawnAreaEdits;
            std::vector<LayerCreation> mLayerCreations;
            std::vector<LayerDeletion> mLayerDeletions;
            std::vector<LayerReparent> mLayerReparents;
        };

        std::vector<DrawingHandleEntry> mDrawingHandles;
        std::vector<ImmImporter::DrawingStatic *> mMaskedDrawings;
        void iClearGripMasks();
        uint64_t mNextDrawingHandle = 1;
        uint32_t mNextLayerHandle = 1;
        std::vector<DrawingCreation> mOpenDrawingCreations;
        std::vector<GeometryEdit> mOpenGeometryEdits;
        std::vector<FrameMapping> mOpenFrameMappings;
        std::vector<FrameSequence> mOpenFrameSequences;
        std::vector<DrawingDeletion> mOpenDrawingDeletions;
        std::vector<LayerPropertyEdit> mOpenLayerPropertyEdits;
        std::vector<AnimationKeyEdit> mOpenAnimationKeyEdits;
        std::vector<InitialSpawnAreaEdit> mOpenInitialSpawnAreaEdits;
        std::vector<SpawnAreaEdit> mOpenSpawnAreaEdits;
        std::vector<LayerCreation> mOpenLayerCreations;
        std::vector<LayerDeletion> mOpenLayerDeletions;
        std::vector<LayerReparent> mOpenLayerReparents;
        std::deque<SealedBatch> mSealedBatches;
        std::vector<AuthoringCommitStatus> mCommitStatuses;
        static constexpr size_t kMaxSealedBatches = 1;

        struct PendingPresentation
        {
            uint64_t mRevision = 0;
            uint64_t mObject = 0;
            bool mIsCreation = false;
            bool mIsFrameMapping = false;
            bool mHasFrameSequence = false;
            std::unique_ptr<ImmImporter::LayerPaintStatic::PreparedFrameTable> mPreparedFrameTable;
            bool mIsDeletion = false;
            bool mIsLayerPropertyEdit = false;
            int32_t mModelDisplay = -1;
            PictureSettings mPicture;
            ModelSwap mModel;
            bool mSetMix = false;
            SoundMix mMix;
            bool mIsAnimationKeyEdit = false;
            bool mIsInitialSpawnAreaEdit = false;
            bool mIsSpawnAreaEdit = false;
            bool mIsLayerCreation = false;
            bool mHasPaintCreationRendererToken = false;
            uint64_t mCreatedPaintDrawingHandle = 0;
            bool mIsLayerDeletion = false;
            bool mIsLayerReparent = false;
            RetainedPaint mSuspendPaint;
            size_t mRestorePaint = SIZE_MAX;
            bool mHasPreparedSpawnAreas = false;
            std::vector<ImmImporter::Layer *> mPreparedSpawnAreas;
            ImmImporter::LayerSpawnArea::Volume mSpawnAreaVolume = {};
            ImmImporter::LayerSpawnArea::TrackingLevel mSpawnAreaTracking =
                ImmImporter::LayerSpawnArea::TrackingLevel::Floor;
            ImmCore::trans3d mSpawnAreaTransform = ImmCore::trans3d::identity();
            std::shared_ptr<const ImmImporter::LayerSpawnArea::Thumbnail> mSpawnThumbnail;
            ImmImporter::Layer * mLayerCreationParent = nullptr;
            ImmImporter::Layer * mLayerPreviousParent = nullptr;
            uint32_t mLayerChildIndex = 0;
            uint32_t mLayerPreviousChildIndex = 0;
            std::vector<std::unique_ptr<PreparedLayerFullName>> mPreparedLayerFullNames;
            std::unique_ptr<ImmImporter::Layer> mCreatedLayer;
            ImmImporter::Layer::AnimProperty mAnimationProperty =
                ImmImporter::Layer::AnimProperty::Visibility;
            struct AnimationTracks
            {
                uint32_t mask = 0;
                std::vector<ImmImporter::Layer::AnimKey> keys[static_cast<unsigned>(ImmImporter::Layer::AnimProperty::MAX)];
                bool Has(ImmImporter::Layer::AnimProperty p) const { return (mask & (1u << static_cast<unsigned>(p))) != 0; }
            } mTracks;
            struct AdditionalTrack
            {
                uint32_t id;
                ImmImporter::Layer *layer;
                std::vector<ImmImporter::Layer::AnimKey> keys;
            };
            std::vector<AdditionalTrack> mAdditionalTracks;
            bool mSetLayerVisibility = false;
            bool mLayerVisible = false;
            bool mSetLayerOpacity = false;
            bool mSetCameras = false;
            ImmCore::CameraTrack mCameras;
            bool mSetBackground = false;
            ImmCore::vec3 mBackground = ImmCore::vec3(0.0f);
            float mLayerOpacity = 1.0f;
            bool mSetLayerTransform = false;
            ImmCore::trans3d mLayerTransform = ImmCore::trans3d::identity();
            bool mSetLayerPivot = false;
            ImmCore::trans3d mLayerPivot = ImmCore::trans3d::identity();
            bool mSetGroupTiming = false;
            GroupTiming mGroupTiming;
            bool mSetPaintRepeat = false;
            uint32_t mPaintRepeat = 0;
            std::vector<PaintRate> mPaintRates;
            ImmImporter::Layer * mLayer = nullptr;
            std::vector<ImmImporter::Layer *> mDeletedLayers;
            std::vector<ImmImporter::Drawing *> mDeletedDrawings;
            uint32_t mDrawingIndex = 0;
            uint32_t mFrameIndex = 0;
            uint32_t mMappedDrawingIndex = 0;
            uint32_t mPreviousFrameDrawingIndex = 0;
            ImmImporter::Drawing * mActive = nullptr;
            std::vector<StrokeColorEdit> mStrokeColors;
            std::unique_ptr<ImmImporter::Drawing> mReplacement;
            struct DiscardGeometry
            {
                void operator()(ImmImporter::DrawingStatic * drawing) const { drawing->Deinit(); delete drawing; }
            };
            std::vector<std::unique_ptr<ImmImporter::DrawingStatic, DiscardGeometry>> mBatchGeometry;
            std::vector<LayerRendererPaint::DrawingUpdate> mDrawingUpdates;
            uint32_t mStagedUpdates = 0;
            uint64_t mRendererToken = 0;
            bool mGPUPrepared = false;
        };
        PendingPresentation mPendingPresentation;
        int32_t iCollectPaintHistory(ImmImporter::Layer * layer, uint64_t & bytes, RetainedPaint * saved);
        int32_t iPreparePaintHistory(PendingPresentation & pending, const LayerReparent & edit);
        bool iPresentPaintHistory(LayerRendererPaint * paint, ImmCore::piLog * log, LayerRendererSound *sounds, ImmCore::piSoundEngine *engine);
        void iReleaseDiscardedPaint(LayerRendererPaint * paint, LayerRendererPicture * pictures,
            LayerRendererModel * models, ImmCore::piRenderer * renderer, ImmCore::piLog * log);

        int32_t iQueueLayerCreation(uint32_t parentLayerId, std::wstring name,
            ImmImporter::Layer::Type type, uint32_t * layerIdOut, int32_t childIndex = -1);
        void iBuildDrawingHandleMap(ImmImporter::Layer * layer);
        const DrawingHandleEntry * iFindDrawingHandle(uint32_t layerId, uint64_t drawingId) const;
        const DrawingCreation * iFindOpenDrawingCreation(uint32_t layerId, uint64_t drawingId) const;
        AuthoringCommitStatus * iFindCommitStatus(uint64_t revision);
        void iSetCommitState(AuthoringCommitStatus * status, AuthoringCommitState state);
        void iRejectCommit(uint64_t revision, int32_t result, uint32_t failingCommand, uint64_t object);
        void iInvalidateAuthoringSession(void);
        bool iPrepareSpawnAreaCache(ImmImporter::Layer * removed, ImmImporter::Layer * inserted,
            ImmImporter::Layer * insertionParent, uint32_t insertionIndex,
            std::vector<ImmImporter::Layer *> & prepared);
        void iPublishPreparedSpawnAreaCache(void);
        int32_t iPrepareFrameSequence(const FrameSequence & sequence, const DrawingCreation * creation,
            uint64_t deletedDrawing, std::unique_ptr<ImmImporter::LayerPaintStatic::PreparedFrameTable> & table,
            ImmImporter::Layer ** layerOut);
        int32_t iBuildGeometry(GeometryEdit & edit, ImmImporter::DrawingStatic * activeStatic,
            bool remapping, std::unique_ptr<ImmImporter::DrawingStatic> & replacement);
        int32_t iBuildProjectGeometry(GeometryEdit &edit, ImmImporter::DrawingStatic *active,
            std::unique_ptr<ImmImporter::DrawingStatic> &replacement);
        void iPrepareAuthoringCommit(LayerRendererPaint * layerPaintRender, ImmCore::piLog * log);
        void iDiscardPendingPresentation(LayerRendererPaint * layerPaintRender,
            ImmCore::piRenderer * renderer, ImmCore::piLog * log);

    private:
        bool iLoadCPU(ImmCore::piLog *log, ImmCore::piSoundEngine* soundEngine,
            LayerRendererPaint *layerPaintRender,
            LayerRendererPicture *layerRenderPicture,
            LayerRendererSound * layerRendererSound,
            LayerRendererModel *layerRenderModel,
            ImmImporter::Drawing::ColorSpace colorSpace,
            ImmImporter::Drawing::PaintRenderingTechnique renderingTechnique);
        bool iLoadSPU(LayerRendererSound *layerRenderSound, ImmCore::piSoundEngine* soundEngine, ImmCore::piLog *log);
        bool iLoadGPU(LayerRendererPaint *layerPaintRender, LayerRendererPicture *layerRenderPicture, LayerRendererModel *layerRenderModel, ImmCore::piRenderer* renderer,
            ImmCore::piLog *log, ImmImporter::Drawing::ColorSpace colorSpace);
        void iUnloadCPU(ImmCore::piLog *log, LayerRendererPaint *layerPaintRender,
            LayerRendererPicture *layerRenderPicture, LayerRendererModel *layerRenderModel);
        bool iUnloadSPU(LayerRendererSound *layerRenderSound, ImmCore::piSoundEngine* soundEngine, ImmCore::piLog *log);
        bool iUnloadGPU(LayerRendererPaint *layerPaintRender, LayerRendererPicture *layerRenderPicture, LayerRendererModel *layerRenderModel, ImmCore::piRenderer* renderer, ImmCore::piLog *log);

        ImmCore::trans3d      mDocumentToWorld;
        ImmCore::piString     mFileName;
        ImportType mFileType;
        const uint8_t* mMemoryData;
        uint64_t mMemorySize;
        ImmCore::piTArray<uint8_t>* mMemoryView;
        ImmImporter::Sequence     mSequence;
        MngrPlayer   mPlayerManager;
        float        mMasterVolume;
        bool         mHidden;
        bool         mSuppress360Backdrops;
        bool         mRetainStrokePoints = false;
        ModelPlayback mModels = ModelPlayback::Solid;
        bool         mSceneEdited = false;
        bool         mBackgroundEdited = false;
        std::unique_ptr<uint8_t[]> mEditableFile;
        std::unique_ptr<PaintLayout> mInitialPaint;
        bool         mWasPaused;
        bool         mHasAudio = false;
        int          mID;
        int          mCmdID;
        struct
        {
            std::atomic<ErrorState> mErrorState;
            std::atomic<LoadingState> mLoadingState;
            PlaybackState mPlaybackState;
            ImmCore::piMutex       mMutex;
        }mState;

        bool mSequenceReady = false;
    };

}
