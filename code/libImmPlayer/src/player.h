#pragma once

#include <chrono>
#include <mutex>

#include "libImmCore/src/libBasics/piLog.h"
#include "libImmCore/src/libRender/piRenderer.h"
#include "libImmCore/src/libSound/piSound.h"
#include "libImmCore/src/libBasics/piVecTypes.h"
#include "libImmCore/src/libBasics/piString.h"
#include "libImmCore/src/libBasics/piTick.h"
#include "libImmCore/src/libBasics/piTimer.h"
#include "libImmCore/src/libBasics/piMutex.h"
#include "libImmCore/src/libBasics/piPool.h"

#include "layerRenderers/layerRendererPaint/layerRendererPaint.h"

#include "document.h"
#include "renderPerformanceSnapshot.h"
#include "libImmImporter/src/document/layer.h"

namespace ImmPlayer {

    class Player
    {
    public:
        Player();
        ~Player();

        struct Configuration
        {
            ImmImporter::Drawing::ColorSpace  colorSpace;
            int         multisamplingLevel;
            DepthBuffer depthBuffer;
            ClipSpaceDepth clipDepth;
            ClipSpaceDepth projectionMatrix;
            bool           frontIsCCW;
            ImmImporter::Drawing::PaintRenderingTechnique paintRenderingTechnique = Drawing::Static;
        };

        bool Init(ImmCore::piRenderer* renderer, ImmCore::piSoundEngine* sound, ImmCore::piLog* log, ImmCore::piTimer *timer, const Configuration * configuration);
        void Deinit(void);
        ImmImporter::Drawing::PaintRenderingTechnique GetPaintRenderingTechnique() const { return mPaintRenderingTechnique; }

        // call this only once per frame
        void GlobalWork( bool enabled, uint32_t microsecondsBudget);

        // Render-thread loading/unloading work; requires a graphics command context, no camera or targets.
        void MaintainGPU();

        // call this ones per frame and per camera
        void GlobalRender(const ImmCore::trans3d & vr_to_head, const ImmCore::trans3d & world_to_head, const ImmCore::mat4x4 & projection, const StereoMode & stereoMode);

        // Render entry points below run on the render thread. Other operations
        // run on the main thread, except GetLayerCount/GetLayerInfoByIndex which
        // copy individual snapshots under the scene-publication lock. Stop all
        // readers before synchronous shutdown/Deinit.
        // call this ones per frame and per camera, if in mono or two pass stereo
        void RenderMono(const ImmCore::ivec2 & pixelResolutionIncludingSupersampling, int eyeID);
        // call this ones per frame and per camera, if in single pass stereo
        void RenderStereoMultiPass(const ImmCore::ivec2 & pixelResolutionIncludingSupersampling, int eyeID, const ImmCore::mat4x4d & vr_to_eye, const ImmCore::mat4x4 & projection);
        // call this ones per frame and per camera, if in single pass stereo
        void RenderStereoSinglePass(const ImmCore::ivec2 & pixelResolutionIncludingSupersampling, const ImmCore::mat4x4d & vr_to_lEye, const ImmCore::mat4x4 & lProjection, const ImmCore::mat4x4d & vr_to_rEye, const ImmCore::mat4x4 & rProjection);
        //===============================


        struct PlayerInfo
        {
            struct
            {
                float mRed;
                float mGreen;
                float mBlue;
            }mBackgrundColor;
        };
        int  Load(const wchar_t* name, const LoadOptions & options = {});
        int  Load(const uint8_t* data, uint64_t size, const wchar_t* name, const LoadOptions & options = {});
        int  LoadPaint(std::unique_ptr<Document::PaintLayout> layout);
        // Render-thread diagnostic. No model GPU resources exist until the first displayed model.
        bool HasModelResources() const { return mLayerRenderModel.Ready(); }
        bool IsDocumentActive(int id) const;

        void Unload(int id);
        void UnloadAll();
        void UnloadAllSync();

        void SetDocumentToWorld(int id, const ImmCore::trans3d & m);

        int GetChapterCount(int docId);
        int GetCurrentChapter(int docId);

        int  GetSpawnAreaCount(int docId);
        int  GetSpawnArea(int docId);
        int  GetInitialSpawnArea(int docId);
        int  GetInitialSpawnAreaLayerId(int docId, bool authored = false);
        void SetSpawnArea(int docId, int spawnAreaId);
        bool GetSpawnAreaNeedsUpdate(int docId);
        void SetSpawnAreaNeedsUpdate(int docId, bool state);
        const ImmCore::piImage* GetSpawnAreaScreenshot(int docId, int spawnAreaId);
        bool GetSpawnAreaInfo(Document::SpawnAreaInfo & info, int docId, int spawnAreaId);
        // Numeric values and an optional caller-owned name are copied under the
        // publication lock. Without ownedName, mName is deliberately null.
        bool GetSpawnAreaInfoSnapshot(Document::SpawnAreaInfo & info, int docId, int spawnAreaId,
            std::wstring * ownedName = nullptr);

        bool IsSpawnAreaAvailable(int docId, int spawnAreaId);
        int GetAvailableSpawnAreaIds(int docId, int capacity, int * ids);
        int GetSpawnAreaSnapshot(int docId, SpawnAreaSnapshot & snapshot, int capacity, int * ids);
        bool TrySetActiveSpawnAreaId(int docId, int spawnAreaId,
            uint64_t expectedEvaluationRevision, SpawnAreaPoseState & pose);
        uint64_t RequestSetChapter(int docId, int chapterIndex);
        uint64_t RequestSetTime(int docId, int64_t timeSinceStart, int64_t timeSinceStop);

        // playback control
        void SetTime(int id, ImmCore::piTick timeSinceStart, ImmCore::piTick timeSinceStop);
        void GetTime(int id, ImmCore::piTick* timeSinceStart, ImmCore::piTick* timeSinceStop);

        void Pause(int id);        // pause
        void Pause(int id, uint64_t stopTicks); // pause at stop tick
        void Resume(int id);       // resume
        void Resume(int id, uint64_t startTicks);
        void Hide(int id);        // pause
        void Show(int id);       // resume
        void SkipForward(int id);       // jump to next chapter
        void SkipBack(int id);         // jump to prev chapter
        void SetChapter(int id, int chapterIndex); // jump to chapter index
        void Restart(int id);      // restart the whole comic
        void Continue(int id);       // continue from a stop

        bool GetHasAudio(int id);
        int32_t GetActiveSourceChannels(int docId);
        float GetDocumentVolume(int id) const ; // get master volume in [0.0f, 1.0f]
        void SetDocumentVolume(int id, float volume); // set master volume in [0.0f, 1.0f]

        ImmCore::bound3d GetDocumentBBox(int id) const; // get bounding box from root layer

        // layer edits (runtime)
        bool SetLayerVisible(int docId, int layerId, bool visible);
        bool ClearLayerVisibilityOverride(int docId, int layerId);
        bool ClearLayerOpacityOverride(int docId, int layerId);
        bool SetLayerOpacity(int docId, int layerId, float opacity);
        bool SetLayerTransform(int docId, int layerId, const ImmCore::trans3d & transform);
        bool ClearLayerTransformOverride(int docId, int layerId);

        //----------------------------------------------------------------------
        // Live editing. Additive: a document enters this path only after
        // AttachEditing succeeds. Geometry commits prepare a replacement drawing and
        // renderer slot before presenting either one.
        //----------------------------------------------------------------------

        bool AttachEditing(int docId);
        int32_t AdoptProjectPaint(int docId, uint32_t *frameRate);
        bool DetachEditing(int docId);
        bool DiscardPendingEdits(int docId);
        bool IsEditing(int docId);
        bool SetEditorModelDisplay(int docId, bool enabled);
        bool SetEditorViewFade(int docId, bool enabled);
        bool GetEditingState(int docId, bool & editingOut);
        uint64_t CommitEdits(int docId, int32_t * resultOut = nullptr, KeyBatchMode mode = KeyBatchMode::SingleTrack);
        bool GetAuthoringRevisions(int docId, Document::AuthoringRevisions & revisionsOut);
        bool GetAuthoringCommitStatus(int docId, uint64_t revision, Document::AuthoringCommitStatus & statusOut);
        int CapturePaintSave(int docId, uint64_t revision, Document::PaintSave &out);
        int QueryStrokes(int docId, uint32_t layerId, uint64_t drawingId, uint64_t revision,
        const ImmStrokeQueryV1 &query, ImmStrokeHitV1 *hits, uint32_t capacity, ImmStrokeQueryStatsV1 &stats);
        int ReadStroke(int docId, uint32_t layerId, uint64_t drawingId, uint64_t revision,
            uint32_t index, uint32_t capacity, Document::StrokeSnapshot &out);
        bool GetDrawingHandle(int docId, int layerId, int drawingIndex, uint64_t & drawingIdOut);
        bool GetFrameDrawingHandle(int docId, int layerId, int frameIndex, uint64_t & drawingIdOut);
        bool GetDrawingBBox(int docId, int layerId, int drawingIndex, ImmCore::bound3 & bboxOut);

        int32_t QueueDrawingCreation(int docId, uint32_t layerId, uint64_t & drawingIdOut);
        int32_t QueueDrawingDeletion(int docId, uint32_t layerId, uint64_t drawingId);

        int32_t QueueStrokeColors(int docId, uint32_t layerId, uint64_t drawingId,
            uint64_t expectedRevision, std::vector<StrokeColorEdit> edits);
        int32_t QueueDrawingGeometry(int docId, uint32_t layerId, uint64_t drawingId,
            std::vector<Document::AuthoringElementGeometry> elements,
            ImmImporter::Drawing::ColorSpace colorSpace, bool flipped, float biggestStroke,
            Document::GeometryEditMode mode = Document::GeometryEditMode::Replace, uint64_t expectedRevision = 0,
            uint32_t strokeIndex = 0, std::vector<uint32_t> removed = {});
        int32_t QueueFrameMapping(int docId, uint32_t layerId, uint32_t frameIndex, uint64_t drawingId);
        int32_t QueueFrameSequence(int docId, uint32_t layerId, std::vector<uint64_t> drawingIds);
        int32_t GetBackgroundColor(int docId, ImmCore::vec3 & color);
        int32_t QueueCameraTrack(int docId, const ImmCore::CameraTrack &track);
        int32_t GetCameraTrack(int docId, ImmCore::CameraTrack &track);
        // A negative layer selects the directed shot at the current root clock.
        int32_t EvaluateCamera(int docId, int32_t layer, ImmCore::CameraTrack::Lens &lens,
                               ImmCore::trans3d &world);
        int32_t QueueBackgroundColor(int docId, const ImmCore::vec3 & color);
        int32_t QueuePaintFrameRates(int docId, const int32_t * ids, const uint32_t * rates, uint32_t count);
        int32_t QueueLayerProperties(int docId, uint32_t layerId,
            bool setVisibility, bool visible, bool setOpacity, float opacity,
            bool setTransform, const ImmCore::trans3d & transform);
        int32_t QueuePaintMaxRepeatCount(int docId, uint32_t layerId, uint32_t count);
        int32_t GetPaintMaxRepeatCount(int docId, uint32_t layerId, uint32_t * count);
        int32_t QueueGroupTiming(int docId, uint32_t layerId, bool enabled, int64_t durationTicks, uint32_t repeat);
        int32_t QueueLayerName(int docId, uint32_t layerId, std::wstring name);
        int32_t GetLayerName(int docId, uint32_t layerId, std::wstring & name);
        int32_t QueueLayerPivot(int docId, uint32_t layerId, const ImmCore::trans3d & pivot);
        int32_t GetLayerPivot(int docId, uint32_t layerId, ImmCore::trans3d & pivot);
        int32_t GetLayerWorldTransform(int docId, uint32_t layerId, ImmCore::trans3d & transform,
            ImmCore::bound3d * localBounds = nullptr);
        struct LayerTimeline
        {
            bool isTimeline = false;
            double durationSeconds = 0;
            double startOffsetSeconds = 0;
            uint32_t paintFrameRate = 0;
            uint32_t paintNumFrames = 0;
            uint32_t maxRepeatCount = 0;
        };
        int32_t GetLayerTimeline(int docId, uint32_t layerId, LayerTimeline & timing);
        enum TimelineClockFlags : uint32_t
        {
            TimelineClockRoot = 1u << 0,
            TimelineClockPlaying = 1u << 1,
            TimelineClockWorldVisible = 1u << 2,
            TimelineClockHeld = 1u << 3,
            TimelineClockActionHeld = 1u << 4,
            TimelineClockClamped = 1u << 5,
            TimelineClockActiveSpan = 1u << 6,
            TimelineClockInactive = 1u << 7,
            TimelineClockPreview = 1u << 8,
            TimelineClockPreviewAudio = 1u << 9,
            TimelineClockPreviewAudioPending = 1u << 10
        };
        struct TimelineClock
        {
            int32_t timelineLayerId = -1;
            int32_t parentTimelineLayerId = -1;
            int64_t rootReportedTicks = 0;
            int64_t rootEvaluatedTicks = 0;
            int64_t elapsedTicks = 0;
            int64_t localTicks = 0;
            int64_t durationTicks = 0;
            uint64_t cycleIndex = 0;
            uint32_t canonicalRepeat = 0;
            uint32_t effectiveRepeat = 0;
            uint32_t flags = 0;
            uint32_t reserved = 0;
            uint64_t evaluationRevision = 0;
            uint64_t presentedRevision = 0;
            uint64_t requestedRevision = 0;
        };
        int32_t SetPlaybackRange(int docId, int64_t start, int64_t end);
        int32_t GetTimelineClock(int docId, uint32_t timelineLayerId, TimelineClock & clock);
        int32_t ControlTimelinePreview(int docId, int32_t timelineLayerId, int32_t action, int64_t ticks);
        int32_t GetAnimationKeyEditability(int docId, uint32_t layerId, ImmImporter::Layer::AnimProperty property);
        int32_t GetAnimationKeyCount(int docId, uint32_t layerId,
            ImmImporter::Layer::AnimProperty property, uint32_t & count);
        int32_t GetAnimationKey(int docId, uint32_t layerId,
            ImmImporter::Layer::AnimProperty property, uint32_t index, ImmImporter::Layer::AnimKey & key);
        int32_t QueueAnimationKey(int docId, uint32_t layerId,
            ImmImporter::Layer::AnimProperty property, ImmCore::piTick time,
            const ImmImporter::Layer::AnimValue & value,
            ImmImporter::Layer::InterpolationType interpolation);
        int32_t QueueAnimationKeyRemoval(int docId, uint32_t layerId,
            ImmImporter::Layer::AnimProperty property, ImmCore::piTick time);
        int32_t QueueInitialSpawnArea(int docId, uint32_t layerId);
        int32_t QueueSpawnArea(int docId, uint32_t layerId,
            const ImmImporter::LayerSpawnArea::Volume & volume,
            ImmImporter::LayerSpawnArea::TrackingLevel tracking,
            const ImmCore::trans3d & transform,
            std::shared_ptr<const ImmImporter::LayerSpawnArea::Thumbnail> thumbnail = nullptr);
        int32_t QueueGroupLayerCreation(int docId, uint32_t parentLayerId,
            std::wstring name, uint32_t & layerIdOut, int32_t childIndex = -1, bool sequence = false);
        int32_t QueuePaintLayerCreation(int docId, uint32_t parentLayerId,
            std::wstring name, uint32_t & layerIdOut, int32_t childIndex = -1);
        int32_t GetSoundMix(int docId, uint32_t layerId, float * gain, int32_t * loop, int32_t * muted, int32_t * solo);
        int32_t QueueSoundMix(int docId, uint32_t layerId, float gain, int32_t loop);
        int32_t GetModelInfo(int docId, uint32_t layerId, uint64_t *version, uint64_t *bytes, int32_t *vertices, int32_t *faces);
        int32_t CaptureModel(int docId, uint32_t layerId, uint64_t revision, const uint8_t **bytes, uint64_t *size, uint32_t *flags);
        int32_t QueueModelSwap(int docId, uint32_t layerId, uint64_t version, const Document::ModelSwap &asset);
        int32_t CopyPicturePixels(int docId, uint32_t layer, uint64_t revision, uint32_t channels, uint8_t *pixels, uint64_t size);
        int32_t GetPictureSettings(int docId, uint32_t layerId, int32_t *projection, int32_t *locked, int32_t *width, int32_t *height);
        int32_t ModelDisplay(int docId, uint32_t layerId, int32_t *display, bool write);
        int32_t QueuePictureSettings(int docId, uint32_t layerId, int32_t projection, int32_t locked);
        int32_t GetSoundSpatial(int docId, uint32_t layerId, Document::SoundSpatial &spatial);
        int32_t QueueSoundSpatial(int docId, uint32_t layerId, const Document::SoundSpatial &spatial);
        int32_t GetSoundSourceInfo(int docId, uint32_t layerId, uint64_t *version, uint64_t *bytes, int32_t *channels);
        int32_t QueueSoundSwap(int docId, uint32_t layerId, uint64_t version, const Document::SoundSwap &swap);
        int32_t SetSoundMonitor(int docId, uint32_t layerId, int32_t muted, int32_t solo, float previewGain);
        int32_t GetSoundPeaks(int docId, uint32_t layerId, uint32_t * info, uint32_t bins, float * peaks, uint32_t capacity);
        int32_t CaptureSoundSource(int docId, int layerId, uint64_t revision, int budget, int & rate,
            int & channels, bool & play, std::vector<int16_t> & pcm, std::vector<uint8_t> & opus);
        int32_t QueueReferenceCopy(int docId, uint32_t source, uint32_t parent, std::wstring name, int32_t index, uint32_t *id);
        int32_t QueueModelLayer(int docId, uint32_t parentId, std::wstring name, int32_t index,
            const Document::ModelSwap &asset, uint32_t *id);
        int32_t QueuePictureLayerCreation(int docId, uint32_t parentLayerId, std::wstring name,
            int32_t childIndex, std::shared_ptr<const std::vector<uint8_t>> image, uint32_t & layerIdOut);

        int32_t QueueSoundLayerCreation(int docId, uint32_t parentLayerId, std::wstring name,
            uint32_t rate, uint32_t channels, std::vector<uint8_t> pcm, uint32_t & layerIdOut);
        int32_t QueueSpawnLayerCreation(int docId, uint32_t parentLayerId,
            std::wstring name, uint32_t & layerIdOut);
        int32_t QueueLayerDeletion(int docId, uint32_t layerId, int32_t mergeInto = -1, bool flatten = false);
        int32_t GetPaintLayerHistoryBytes(int docId, uint32_t layerId, uint64_t & bytes);
        int32_t PaintLayerHistory(int docId, uint32_t layerId, int32_t action);
        int32_t SetGripMask(int docId, uint32_t layerId, uint64_t drawingId, uint64_t revision,
            const uint32_t * strokes, uint32_t count);
        int32_t QueueLayerReparent(int docId, uint32_t layerId,
            uint32_t parentLayerId, uint32_t childIndex);

        struct SpawnAreaDiagnostics
        {
            ImmImporter::LayerSpawnArea::Volume volume = {};
            ImmImporter::LayerSpawnArea::TrackingLevel tracking =
                ImmImporter::LayerSpawnArea::TrackingLevel::Floor;
            ImmCore::trans3d transform = ImmCore::trans3d::identity();
        };
        bool GetSpawnAreaDiagnostics(int docId, int layerId,
            SpawnAreaDiagnostics & diagnosticsOut);

        struct LayerDiagnostics
        {
            int hasVisibilityKeys = 0;
            int visibilityKeyCount = 0;
            int hasOpacityKeys = 0;
            int isVisible = 0;
            int canonicalVisible = 0;
            float opacity = 0.0f;
            float canonicalOpacity = 0.0f;
            int opacityOverrideEnabled = 0;
            float opacityOverrideValue = 0.0f;
            int isWorldVisible = 0;
            float worldOpacity = 0.0f;
            int parentId = -1;
            int visibilityOverrideEnabled = 0;
            int visibilityOverrideValue = 0;
            int hasTransformKeys = 0;
            int transformOverrideEnabled = 0;
            ImmCore::trans3d transform = ImmCore::trans3d::identity();
            ImmCore::trans3d canonicalTransform = ImmCore::trans3d::identity();
            ImmCore::trans3d transformOverride = ImmCore::trans3d::identity();
        };

        bool GetLayerDiagnostics(int docId, int layerId, LayerDiagnostics & outDiag) const;
        bool SamplePicture2D(int docId, int layerId, float x, float y, uint32_t & rgba) const;

        struct PerformanceInfo
        {
            PerformanceInfo & operator=(const PerformanceInfo& info)
            {
                paintRenderingStrategy.InitCopy(&info.paintRenderingStrategy);
                cpuLoadTimeMS = info.cpuLoadTimeMS;
                numDrawCalls = info.numDrawCalls;
                numDrawCallsCulled = info.numDrawCallsCulled;
                numPaintDrawCalls = info.numPaintDrawCalls;
                numPictureDrawCalls = info.numPictureDrawCalls;
                numPicture2DDrawCalls = info.numPicture2DDrawCalls;
                numPicture360DrawCalls = info.numPicture360DrawCalls;
                numPicture360EquirectDrawCalls = info.numPicture360EquirectDrawCalls;
                numPicture360CubemapDrawCalls = info.numPicture360CubemapDrawCalls;
                numModelDrawCalls = info.numModelDrawCalls;
                numTriangles = info.numTriangles;
                numTrianglesCulled = info.numTrianglesCulled;
                validationTimeFrame = info.validationTimeFrame;
                gpuTimeAverageMs = info.gpuTimeAverageMs;
                return *this;
            }

            ImmCore::piString paintRenderingStrategy;
            int cpuLoadTimeMS = 0;
            int numDrawCalls = 0;
            int numDrawCallsCulled = 0;
            int numPaintDrawCalls = 0;
            int numPictureDrawCalls = 0;
            int numPicture2DDrawCalls = 0;
            int numPicture360DrawCalls = 0;
            int numPicture360EquirectDrawCalls = 0;
            int numPicture360CubemapDrawCalls = 0;
            int numModelDrawCalls = 0;
            int numTriangles = 0;
            int numTrianglesCulled = 0;
            uint64_t validationTimeFrame = 0;
            float gpuTimeAverageMs = 0;

            float totalGPUTimeAcrossFrames = 0;
            int numFramesMeasured = 0;
        };

        // Render-thread-only working stats, populated after Render*(). Other
        // threads must use the completed numeric snapshot returned by value.
        const PerformanceInfo & GetPerformanceInfoForFrame() { return mCurrentPerfInfo; }
        RenderPerformanceSnapshot GetRenderPerformanceSnapshot() const { return mRenderPerformanceSnapshot.Get(); }
        int GetLoadTimeInMs();

        enum class LoadingState : int
        {
            Unloaded = 0,
            Loading = 1,
            Loaded = 2,
            Unloading = 3,
            Failed = 4
        };

        enum class PlaybackState : int
        {
            Playing = 0,		 // still, animation, comic:   music is on , animations are on  (if any),     rendering
            Paused = 1,			 // still, animation, comic:   music is off, animations are off (if any),     rendering
            PausedAndHidden = 2, // still, animation, comic:   music is off, animations are off (if any), NOT rendering
            Waiting = 3,		 //                   comic:   music is on,  animations are on          ,     rendering
            Finished = 4		 //                   comic:   ....
        };

        struct DocumentState
        {
            LoadingState  mLoadingState = LoadingState::Unloaded;
            PlaybackState mPlaybackState = PlaybackState::Playing;
        };

        struct LayerInfo
        {
            int id = -1;
            int type = 0;
            int parentId = -1;
            int childIndex = -1;
            int isTimeline = 0;
            int isLoaded = 0;
            int isVisible = 0;
            float opacity = 0.0f;
            int hasBBox = 0;
            ImmCore::bound3 bbox;
            int numChildren = 0;
            int assetId = -1;
            int paintNumDrawings = 0;
            int paintNumFrames = 0;
            int paintNumStrokes = 0;
            wchar_t name[128];
            wchar_t fullName[256];
        };

        enum class DocumentType : int
        {
            Still = 0,
            Animated = 1,
            Comic = 2
        };

        // TODO: this doesn't scale...
        enum class DocumentInfoFlags : uint32_t
        {
            MOVABLE = 1 << 0,
            DISPLAYABLE = 1 << 1,
            PLAYABLE = 1 << 2,
            NEXTABLE = 1 << 3,
            PREVABLE = 1 << 4,
            TIMEABLE = 1 << 5,
            SOUNDABLE = 1 << 6,
            BOUNDABLE = 1 << 7,
            GRABBABLE = 1 << 8,
            VIEWABLE = 1 << 9,
        };

        void GetDocumentState(DocumentState & state, int id) const;
        uint32_t GetDocumentInfoEx(int id) const;
        void GetPlayerInfo(PlayerInfo & info) const;
        void CancelLoading(int id);
        int GetLayerCount(int docId) const;
        bool GetLayerInfoByIndex(int docId, int index, LayerInfo & info) const;
        // A single evaluated frame, in document coordinates. No canonical state changes.
        struct EditableLayerState
        {
            int id, drawing, visible;
            float opacity;
            float rotX, rotY, rotZ, rotW, scale;
            int flip;
            float transX, transY, transZ;
        };
        int GetEditableLayerStates(int docId, EditableLayerState * states, int capacity) const;
        struct PaintLayerCost
        {
            int32_t layer;
            uint32_t drawCalls, strokes, triangles;
        };
        int GetPaintLayerCosts(int docId, PaintLayerCost * costs, int capacity) const;
        bool IsSequenceReady(int docId) const;

        void EnablePerformanceMeasurement(bool enabled) { mEnablePerformanceMeasurement = enabled; }
		void GetChapterInfo(size_t& numChapters, ImmCore::piTArray<ImmCore::piTick>& chapterLengths, bool& hasPlays, int id);

    private:
        int iQueueLoad(const uint8_t* data, uint64_t size, const wchar_t* name, const LoadOptions & options,
            std::unique_ptr<Document::PaintLayout> layout);
        void iGlobalWorkLayer(Layer* la, float masterVolum, bool skipSound = false);
        void iDisplayPreRenderLayer(Layer* la, const ImmCore::trans3d & parentLocation, float parentOpacity, const ImmCore::trans3d & worldToViewer, const Document &document);
        void iUnloadNotInTimeline(Layer* root, ImmCore::piTick now);
        ImmCore::mat4x4 iConvertProjectionMatrix(const ImmCore::mat4x4 & mat);


        void PopulateDisplayRenderPerfInfo();

        //-----------------------------------------------------------------------------------------------------
        // DATA
        //-----------------------------------------------------------------------------------------------------

        typedef struct
        {
            float mTime;
            int mFrameID;
            int mDummy1;
            int mDummy2;
        } FrameState;	// slot 0

        struct
        {
            ImmCore::mat4x4  mProjection;
            ImmCore::trans3d mWorldToHead;
            ImmCore::trans3d mHeadToWorld;
            ImmCore::trans3d mVRToHead;

            ImmCore::vec3d   mCamPos; // in world
            ImmCore::vec3d   mCamDir; // in world
        }mViewerInfo;

        typedef struct
        {
            struct
            {
                //mat4x4 mMatrix_Prj;
                //mat4x4 mHeadToEye; // in viewer space (viewer to eye)
                //mat4x4 mMatrix_CamPrj;
                //mat4x4 mInvMatrix_Prj;
                //mat4x4 mEyeToHead;
                //mat4x4 mInvMatrix_CamPrj;
                ImmCore::mat4x4 mViewerToEye_Prj;
            } mEye[2];
            ImmCore::vec2 mResolution;
            uint32_t mEyeIndex;
        } DisplayRenderState; // slot 4


                              // totally useless except for the Fallback StereoMode :(
        typedef struct
        {
            uint32_t mID;
            uint32_t dummy1;
            uint32_t dummy2;
            uint32_t dummy3;
        }PassState;		// slot 5

        typedef struct
        {
            uint64_t mBlueNoiseTexture;
        }GlobalResourcesState;

        ImmCore::piRenderer* mRenderer;
        ImmCore::piSoundEngine* mSoundEngine;
        ImmCore::piLog* mLog;
        ImmCore::piTimer *mTimer;
        uint32_t mFrame;
        uint64_t mValidationTimeFrame;
        bool     mAnyDocToRender;

        FrameState mFrameState;
        DisplayRenderState mDisplayRenderState;
        PassState    mPassState;

        ImmCore::piBuffer mFrameStateShaderConstans;
        ImmCore::piBuffer mDisplayStateShaderConstans;
        ImmCore::piBuffer mLayerStateShaderConstans;
        ImmCore::piBuffer mPassStateShaderConstans;
        ImmCore::piBuffer mGlobalResourcesConstans;
        ImmCore::piTexture mBlueNoise;

        ImmCore::piRasterState mRasterState = nullptr;
        ImmCore::piBlendState  mBlendState = nullptr;
        ImmCore::piDepthState  mDepthState = nullptr;
        ImmCore::piDepthState  mBackgroundDepthState = nullptr;

        // state
        int        mSeed;
        Drawing::ColorSpace mColorSpace;
        DepthBuffer mDetphBufferMode;
        ClipSpaceDepth mClipDepthMode;
        ClipSpaceDepth mProjectionMatricesMode;
        ImmCore::piPool mDocuments;
        ImmCore::piTArray<bool> mSynced;

        struct Command
        {
            Document::Command mCommand;
            int mTarget;
        };
        ImmCore::piTArray<Command> mCommandList;
        //=========================

        LayerRendererPaint * mLayerPaintRender = nullptr;
        LayerRendererPicture mLayerRenderPicture;
        LayerRendererSound mLayerRenderSound;
        LayerRendererModel mLayerRenderModel;
        bool mModelFrontIsCCW = false;
        bool mModelInitFailed = false;

        bool mEnabled;
        mutable std::mutex mMutex; // Synchronizes scene publication with owned query snapshots.
        ImmCore::piTick     mTime;

        #if defined(RENDER_BUDGET) || defined(MEASURE_GPU_TIME)
        uint32_t mMicrosecondsLastFrame;
        #endif

        #ifdef RENDER_BUDGET
        uint32_t mMicrosecondsBudget;
        int     mDeltaCapTrigger;
        #endif
        int     mDeltaCap;

        PerformanceInfo mCurrentPerfInfo;
        RenderPerformanceSnapshotStore mRenderPerformanceSnapshot;
        std::chrono::system_clock::time_point mCPULoadStartTimeMS;

        bool mEnablePerformanceMeasurement = false;

        ImmImporter::Drawing::PaintRenderingTechnique mPaintRenderingTechnique;
    };

}
