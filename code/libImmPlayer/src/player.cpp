#define CUSTOM_ALPHA_TO_COVERAGE 1
//#define UNITY
#include <stdlib.h>
#include <stdexcept>
#include <thread>
#include <chrono>
#include <cwchar>
#include <cstdio>


#include "libImmCore/src/libBasics/piDebug.h"
#include "libImmCore/src/libBasics/piFileName.h"
#include "libImmCore/src/libBasics/piStr.h"


#include "player.h"
#include "libImmImporter/src/document/layerSound.h"
#include "libImmImporter/src/document/layer.h"
#include "libImmImporter/src/document/layerEffect.h"
#include "libImmImporter/src/document/layerInstance.h"
#include "libImmImporter/src/document/layerPaint.h"
#include "libImmImporter/src/document/layerPaintStatic.h"
#include "libImmImporter/src/document/layerPaint/drawing.h"
#include "libImmImporter/src/document/layerPaint/drawingStatic.h"
#include "libImmImporter/src/document/layerPaint/drawingPretessellated.h"
#include "libImmImporter/src/document/sequence.h"
#include "libImmImporter/src/fromImmersive/fromImmersive.h"
#include "layerRenderers/layerRendererPaint/pretessellated/layerRendererPaintPretessellated.h"
#include "layerRenderers/layerRendererPaint/static/layerRendererPaintStatic.h"

#include "blue_noise.h"
#include "document.h"

using namespace ImmCore;
using namespace ImmImporter;

namespace ImmPlayer
{
    static const wchar_t *kRenderingTechniques[] = { L"static", L"pretessellated" };
    static const wchar_t *kNullDocLogPrefix = L"[IMMDBG_NULLDOC_20260211A]";
    static const wchar_t *kBBoxDiagPrefix = L"[IMMDBG_BBOX_20260211D]";
    static int kBBoxDiagCount = 0;

    static bool iEnvFlagEnabled(const char *name)
    {
        const char *value = getenv(name);
        return value != nullptr && value[0] != '\0' && value[0] != '0';
    }

    static bool iGetValidationFixedDt(double *fixedDt)
    {
        const char *value = getenv("IMM_VIEWER_VALIDATE_FIXED_DT");
        if (!value || !value[0])
        {
            value = getenv("IMM_GL_VALIDATE_FIXED_DT");
        }
        if (!value || !value[0])
        {
            return false;
        }
        const double parsed = atof(value);
        if (parsed < 0.0)
        {
            return false;
        }
        if (fixedDt)
        {
            *fixedDt = parsed;
        }
        return true;
    }

    static void iTraceUnityGlobalRender(const char *message)
    {
        if (!iEnvFlagEnabled("IMM_UNITY_TRACE_GLOBAL_RENDER"))
            return;
        std::fprintf(stderr, "IMM_UNITY_TRACE_GLOBAL_RENDER %s\n", message ? message : "");
        std::fflush(stderr);
    }

    static void iCopyWide(wchar_t *dst, size_t dstCount, const wchar_t *src)
    {
        if (!dst || dstCount == 0)
            return;
        if (!src)
        {
            dst[0] = 0;
            return;
        }
#if defined(WINDOWS)
        wcsncpy_s(dst, dstCount, src, _TRUNCATE);
#else
        wcsncpy(dst, src, dstCount - 1);
        dst[dstCount - 1] = 0;
#endif
    }

    Player::Player() {}

    Player::~Player() {}

    bool Player::Init(piRenderer* renderer, piSoundEngine* sound, piLog* log, piTimer *timer, const Configuration * configuration)
    {
        mRenderPerformanceSnapshot.SetEnabled(false);
        mRenderPerformanceSnapshot.SetEnabled(true);
        log->Printf(LT_MESSAGE, L"Player Init...");

#if !defined(ANDROID)
#if defined(__APPLE__)
        if (configuration->multisamplingLevel < 1)
        {
            log->Printf(LT_ERROR, L"Invalid AA level");
            return false;
        }
#else
        if (configuration->multisamplingLevel != 8)
        {
            log->Printf(LT_ERROR, L"We only suport 8xAA");
            return false;
        }
#endif
#endif

        #ifdef RENDER_BUDGET
        mMicrosecondsBudget = 0;
        mMicrosecondsLastFrame = 0;
        mDeltaCapTrigger = 0;
        #endif
        mDeltaCap = 0;

        mRenderer = renderer;
        mSoundEngine = sound;
        mLog = log;
        mTimer = timer;
        mFrame = 0;
        mValidationTimeFrame = 0;
        mEnabled = true;
		mAnyDocToRender = false;
        mDetphBufferMode = configuration->depthBuffer;
        mColorSpace = configuration->colorSpace;
        mClipDepthMode = configuration->clipDepth;
        mProjectionMatricesMode = configuration->projectionMatrix;
        mPaintRenderingTechnique = configuration->paintRenderingTechnique;
        mSeed = 13;

        if (!mDocuments.Init(32, sizeof(Document)))
            return false;
        if (!mCommandList.Init(32, false))
            return false;
        if (!mSynced.Init(32, false))
            return false;
        for (int i = 0; i < mSynced.GetLength(); i++)
        {
            mSynced[i] = false;
        }

        //----------------------------------------------------------------------------------------------------------------------------------------

        mFrameStateShaderConstans = renderer->CreateBuffer(nullptr, sizeof(FrameState), piRenderer::BufferType::Dynamic, piRenderer::BufferUse::Constant);
        if (!mFrameStateShaderConstans) return false;

        mDisplayStateShaderConstans = renderer->CreateBuffer(nullptr, sizeof(DisplayRenderState), piRenderer::BufferType::Dynamic, piRenderer::BufferUse::Constant);
        if (!mDisplayStateShaderConstans) return false;

        mLayerStateShaderConstans = renderer->CreateBuffer(nullptr, sizeof(LayersState), piRenderer::BufferType::Dynamic, piRenderer::BufferUse::Constant);
        if (!mLayerStateShaderConstans) return false;

        mPassStateShaderConstans = renderer->CreateBuffer(nullptr, sizeof(PassState), piRenderer::BufferType::Dynamic, piRenderer::BufferUse::Constant);
        if (!mPassStateShaderConstans) return false;

        mGlobalResourcesConstans = renderer->CreateBuffer(0, sizeof(GlobalResourcesState), piRenderer::BufferType::Dynamic, piRenderer::BufferUse::Constant);
        if (!mGlobalResourcesConstans) return false;


        // Blue noise
        if (renderer->GetAPI() == piRenderer::API::GL)
        {
            const piRenderer::TextureInfo infob = { piRenderer::TextureType::T2D_ARRAY, piRenderer::Format::C1_8_UNORM, 64, 64, 64, 1 };
            mBlueNoise = renderer->CreateTexture(0, &infob, false, piRenderer::TextureFilter::NONE, piRenderer::TextureWrap::REPEAT, 1.0f, (void*)GetBlueNoise_64x64x64());
            if (mBlueNoise == nullptr)
                return false;

            GlobalResourcesState globalResources;
            globalResources.mBlueNoiseTexture = mRenderer->GetTextureHandle(mBlueNoise);
            mRenderer->MakeResident(mBlueNoise);

            mRenderer->UpdateBuffer(mGlobalResourcesConstans, &globalResources, 0, sizeof(GlobalResourcesState));
        }

        //----------------------------------------------------------------------------------------------------------------------------------------

        // render states
        if (renderer->GetAPI() == piRenderer::API::DX || renderer->GetAPI() == piRenderer::API::DX12 || renderer->GetAPI() == piRenderer::API::Metal || renderer->GetAPI() == piRenderer::API::Vulkan)
        {
            mRasterState = renderer->CreateRasterState(false,true, piRenderer::CullMode::NONE, true, false); // note multisample is set to false
            if (!mRasterState) return false;

            mDepthState = renderer->CreateDepthState(true, (mDetphBufferMode==DepthBuffer::Linear01)?true:false); // set the second to true for non-unity DX. I know.
            if (!mDepthState) return false;

            mBackgroundDepthState = renderer->CreateDepthState(false, true);
            if (!mBackgroundDepthState) return false;

#if CUSTOM_ALPHA_TO_COVERAGE==1
            mBlendState = renderer->CreateBlendState(false, false);
#else
            mBlendState = renderer->CreateBlendState(true, false);
#endif
            if (!mBlendState) return false;
        }
        //----------------------------------------------------------------------------------------------------------------------------------------

        switch (configuration->paintRenderingTechnique)
        {
            case Drawing::Pretessellated:
                mLayerPaintRender = new LayerRendererPaintPretessellated();
                break;
            case Drawing::Static:
                mLayerPaintRender = new LayerRendererPaintStatic();
                break;
            default:
                return false;
        }

        if (!mLayerPaintRender->Init(renderer, log, mColorSpace, configuration->frontIsCCW)) { log->Printf(LT_ERROR, L"Could not Init LayerPaintRender");   return false; };
        if (!mLayerRenderPicture.Init(renderer, log, mColorSpace, configuration->frontIsCCW)) { log->Printf(LT_ERROR, L"Could not Init LayerRenderPicture"); return false; };
        if (!mLayerRenderSound.Init(renderer, log, mColorSpace, configuration->frontIsCCW)) { log->Printf(LT_ERROR, L"Could not Init LayerRenderSound"); return false; };
        mModelFrontIsCCW = configuration->frontIsCCW;
        mModelInitFailed = false;

        //----------------------------------------------------------------------------------------------------------------------------------------

        log->Printf(LT_MESSAGE, L"Player Init OK!");

        piAssert( (mPaintRenderingTechnique >=0) && (mPaintRenderingTechnique <= (sizeof(kRenderingTechniques)/sizeof(wchar_t*))));

        if( !mCurrentPerfInfo.paintRenderingStrategy.InitCopyW(kRenderingTechniques[mPaintRenderingTechnique]) )
            return false;

        log->Printf(LT_MESSAGE, L"Player Init OK");
        return true;
    }

    void Player::Deinit(void)
    {
        mRenderPerformanceSnapshot.SetEnabled(false);
        const uint64_t num = mDocuments.GetMaxLength();
        for(uint64_t i=0; i<num; i++)
        {
            if (!mDocuments.IsUsed(i)) continue;
            Document *doc = (Document*)mDocuments.GetAddress(i);

            // Force unload of document CPU resources on deinit.
            // Note that GPU resources will be freed when the GL context is destroyed so we may not
            // need to explicitly free GPU resources if we know the context is going away.
            // Freeing of GPU resources needs to happen on the render thread which may or may not be
            // the same thread as the main thread.
            if(doc->GetLoadingState() == Document::LoadingState::Loaded)
                doc->UnloadCPU(mLayerPaintRender, &mLayerRenderPicture, &mLayerRenderModel, mLog);
            doc->End();

        }
        mDocuments.End();

        mLog->Printf(LT_MESSAGE, L"Player Deinit...");

        mCurrentPerfInfo.paintRenderingStrategy.End();

        mLayerPaintRender->Deinit(mRenderer, mLog);
        delete mLayerPaintRender;
        mLayerRenderPicture.Deinit(mRenderer, mLog);
        mLayerRenderSound.Deinit(mRenderer, mLog);
        mLayerRenderModel.Deinit(mRenderer, mLog);

        if (mRenderer->GetAPI() == piRenderer::API::GL)
        {
            mRenderer->DestroyTexture(mBlueNoise);
        }

        mRenderer->DestroyBuffer(mGlobalResourcesConstans);
        mRenderer->DestroyBuffer(mLayerStateShaderConstans);
        mRenderer->DestroyBuffer(mFrameStateShaderConstans);
        mRenderer->DestroyBuffer(mDisplayStateShaderConstans);
        mRenderer->DestroyBuffer(mPassStateShaderConstans);

        if (mRenderer->GetAPI() == piRenderer::API::DX || mRenderer->GetAPI() == piRenderer::API::DX12 || mRenderer->GetAPI() == piRenderer::API::Metal || mRenderer->GetAPI() == piRenderer::API::Vulkan)
        {
            mRenderer->DestroyRasterState(mRasterState);
            mRasterState = nullptr;
            mRenderer->DestroyBlendState(mBlendState);
            mBlendState = nullptr;
            mRenderer->DestroyDepthState(mDepthState);
            mDepthState = nullptr;
            mRenderer->DestroyDepthState(mBackgroundDepthState);
            mBackgroundDepthState = nullptr;
        }

        for (uint64_t i = 0; i < mCommandList.GetLength(); i++)
            mCommandList[i].mCommand.mStrArg.End();
        mCommandList.End();
        mSynced.End();

        mLog->Printf(LT_MESSAGE, L"Player Deinit OK!");
    }

    // TODO: move it somewhere?
    enum class CapsFlags : uint32_t
    {
        Grabbable = 1 << 0,
        Soundable = 1 << 1,
    };

    #define IS_FLAG_SET(v, f) ((bool)((((v) & ((uint32_t)(f))) == ((uint32_t)(f))) ? 1 : 0))
    #define SET_FLAG(v, f, b) ((bool)(b) ? ((v) = ((v) | (f))) : ((v) = (v) & (~f)))
    uint32_t Player::GetDocumentInfoEx(int id) const
    {
        Document *doc = (Document *)mDocuments.GetAddress(id);
        if (!doc)
        {
            if (mLog) mLog->Printf(LT_ERROR, L"%ls GetDocumentInfoEx null doc id=%d", kNullDocLogPrefix, id);
            return 0;
        }

        // TODO: this should be read from the metadata of the file instead of the sequence
        const Sequence *sq = doc->GetSequence();
        if (!sq)
        {
            if (mLog) mLog->Printf(LT_ERROR, L"%ls GetDocumentInfoEx null sequence id=%d", kNullDocLogPrefix, id);
            return 0;
        }
        const Sequence::Type type = sq->GetType();
        const uint16_t caps = sq->GetCaps();

        uint32_t info = 0;
        SET_FLAG(info, (uint32_t)DocumentInfoFlags::MOVABLE, true);
        SET_FLAG(info, (uint32_t)DocumentInfoFlags::DISPLAYABLE, true);
        SET_FLAG(info, (uint32_t)DocumentInfoFlags::PLAYABLE, ((Sequence::Type::Animated == type) || (Sequence::Type::Comic == type)));
        SET_FLAG(info, (uint32_t)DocumentInfoFlags::NEXTABLE, (Sequence::Type::Comic == type));
        SET_FLAG(info, (uint32_t)DocumentInfoFlags::PREVABLE, (Sequence::Type::Comic == type));
        SET_FLAG(info, (uint32_t)DocumentInfoFlags::TIMEABLE, (Sequence::Type::Comic == type));
        SET_FLAG(info, (uint32_t)DocumentInfoFlags::SOUNDABLE, IS_FLAG_SET(caps, CapsFlags::Soundable));
        SET_FLAG(info, (uint32_t)DocumentInfoFlags::BOUNDABLE, true);
        SET_FLAG(info, (uint32_t)DocumentInfoFlags::GRABBABLE, IS_FLAG_SET(caps, CapsFlags::Grabbable));
        SET_FLAG(info, (uint32_t)DocumentInfoFlags::VIEWABLE, true);
        return info;
    }
    #undef SET_FLAG
    #undef IS_FLAG_SET

    void Player::GetDocumentState(DocumentState & state, int id) const
    {
        Document *doc = (Document *)mDocuments.GetAddress(id);
        if (doc == nullptr) {
            if (mLog) mLog->Printf(LT_ERROR, L"%ls GetDocumentState null doc id=%d", kNullDocLogPrefix, id);
            state.mLoadingState = LoadingState::Failed;
            return;
        }

        Document::ErrorState   est = doc->GetErrorState();
        Document::LoadingState lst = doc->GetLoadingState();

        if (est == Document::ErrorState::NoError)
        {
#ifdef UNITY
            // In Unity, GlobalWork() is running in LateUpdate(), so we need to use mSynced as a flag to force Unity to wait for another frame
            // before can load any new document. This would not change the behavior for standalone player.
            if (lst == Document::LoadingState::LoadingPending || (lst == Document::LoadingState::UnloadingCompleted && mSynced[id]))
            {
                mLog->Printf(LT_DEBUG, L"document %d is unloaded and synced.", id);
                state.mLoadingState = LoadingState::Unloaded;
            }
#else
            if (lst == Document::LoadingState::LoadingPending || (lst == Document::LoadingState::UnloadingCompleted))
            {
                state.mLoadingState = LoadingState::Unloaded;
            }
#endif // UNITY
            else if (lst == Document::LoadingState::LoadingCPU || lst == Document::LoadingState::LoadingSPU || lst == Document::LoadingState::LoadingGPU || lst == Document::LoadingState::LoadingComplete)
            {
                state.mLoadingState = LoadingState::Loading;
            }
            else if (lst == Document::LoadingState::Loaded)
            {
                state.mLoadingState = LoadingState::Loaded;
            }
            else// if (lst == Document::LoadingState::UnloadingCPU || lst == Document::LoadingState::UnloadingSPU || lst == Document::LoadingState::UnloadingGPU)
            {
                state.mLoadingState = LoadingState::Unloading;
            }
        }
        else
        {
            state.mLoadingState = LoadingState::Failed;
        }

        state.mPlaybackState = static_cast<Player::PlaybackState>(doc->GetPlaybackState());
    }

    bool Player::IsSequenceReady(int docId) const
    {
        Document *doc = (Document *)mDocuments.GetAddress(docId);
        if (!doc)
            return false;
        return doc->IsSequenceReady();
    }

    int Player::GetLayerCount(int docId) const
    {
        std::lock_guard<std::mutex> guard(mMutex);
        if (docId < 0 || static_cast<uint64_t>(docId) >= mDocuments.GetMaxLength() || !mDocuments.IsUsed(docId))
            return 0;
        Document *doc = (Document *)mDocuments.GetAddress(docId);
        if (!doc)
            return 0;
        if (doc->GetLoadingState() != Document::LoadingState::Loaded)
            return 0;

        Sequence *sq = doc->GetSequence();
        if (!sq)
            return 0;
        int count = 0;
        sq->Recurse([&count](Layer* layer, int level, int child, bool instance) -> bool
            {
                count++;
                return true;
            }, false, false, false, false);
        return count;
    }

    // One potential draw per packed chunk, before view culling and transient
    // selection masks. Read the same polygon counts used by the paint renderers.
    template<typename T>
    static void CountPaintChunks(const T & drawing, Player::PaintLayerCost & cost)
    {
        if (!cost.strokes) return;
        for (const auto & buffer : drawing.GetGeometry()->mBuffers)
        {
            const uint32_t chunks = static_cast<uint32_t>(buffer.mChunks.GetLength());
            cost.drawCalls += chunks;
            for (uint32_t i = 0; i < chunks; ++i)
                cost.triangles += 2 * buffer.mChunks.GetAddress(i)->mNumPolygons;
        }
    }

    int Player::GetPaintLayerCosts(int docId, PaintLayerCost * costs, int capacity) const
    {
        std::lock_guard<std::mutex> guard(mMutex);
        if (capacity < 0 || docId < 0 || static_cast<uint64_t>(docId) >= mDocuments.GetMaxLength() ||
            !mDocuments.IsUsed(docId)) return -1;
        Document * doc = (Document *)mDocuments.GetAddress(docId);
        if (!doc || doc->GetLoadingState() != Document::LoadingState::Loaded) return -1;
        Sequence * sequence = doc->GetSequence();
        if (!sequence) return -1;
        int count = 0;
        sequence->Recurse([&](Layer * layer, int, int, bool instance) {
            if (instance || layer->GetType() != Layer::Type::Paint || !layer->GetLoaded() ||
                !layer->GetWorldVisible() || layer->GetWorldOpacity() <= 0) return true;
            const auto * paint = static_cast<const LayerPaint *>(layer->GetImplementation());
            const Drawing * drawing = paint ? paint->GetCurrentDrawing() : nullptr;
            if (!drawing || !drawing->GetLoaded()) return true;
            if (costs && count < capacity)
            {
                PaintLayerCost cost = { static_cast<int32_t>(layer->GetID()), 0, drawing->GetNumStrokes(), 0 };
                if (const auto * packed = dynamic_cast<const DrawingStatic *>(drawing))
                    CountPaintChunks(*packed, cost);
                else if (const auto * mesh = dynamic_cast<const DrawingPretessellated *>(drawing))
                    CountPaintChunks(*mesh, cost);
                costs[count] = cost;
            }
            ++count;
            return true;
        }, false, false, false, false);
        return count;
    }

    int Player::GetEditableLayerStates(int docId, EditableLayerState * states, int capacity) const
    {
        std::lock_guard<std::mutex> guard(mMutex);
        if (docId < 0 || static_cast<uint64_t>(docId) >= mDocuments.GetMaxLength() || !mDocuments.IsUsed(docId))
            return -1;
        Document * doc = (Document *)mDocuments.GetAddress(docId);
        if (!doc || doc->GetLoadingState() != Document::LoadingState::Loaded) return -1;
        Sequence * sequence = doc->GetSequence();
        if (!sequence) return -1;
        int count = 0;
        bool ready = true;
        sequence->Recurse([&](Layer * layer, int, int, bool instance) {
            if (layer->GetType() != Layer::Type::Paint && layer->GetType() != Layer::Type::Picture) return true;
            // The reader addresses canonical layers by ID. Reject instances until their
            // independently evaluated transforms can be represented without ambiguity.
            if (instance) { ready = false; return false; }
            EditableLayerState state{};
            state.id = static_cast<int>(layer->GetID());
            state.visible = layer->GetWorldVisible() ? 1 : 0;
            state.opacity = static_cast<float>(layer->GetWorldOpacity());
            state.drawing = -1;
            if (state.visible && state.opacity > 0 && !layer->GetLoaded()) { ready = false; return false; }
            if (layer->GetType() == Layer::Type::Paint && layer->GetLoaded())
            {
                const LayerPaint * paint = (LayerPaint *)layer->GetImplementation();
                const Drawing * current = paint->GetCurrentDrawing();
                for (unsigned int i = 0; i < paint->GetNumDrawings(); ++i)
                    if (paint->GetDrawing(i) == current) { state.drawing = static_cast<int>(i); break; }
                if (state.visible && state.opacity > 0 && current && !current->GetLoaded()) { ready = false; return false; }
            }
            const auto transform = layer->GetTransformToWorld();
            state.rotX = static_cast<float>(transform.mRotation.x);
            state.rotY = static_cast<float>(transform.mRotation.y);
            state.rotZ = static_cast<float>(transform.mRotation.z);
            state.rotW = static_cast<float>(transform.mRotation.w);
            state.scale = static_cast<float>(transform.mScale);
            state.flip = static_cast<int>(transform.mFlip);
            state.transX = static_cast<float>(transform.mTranslation.x);
            state.transY = static_cast<float>(transform.mTranslation.y);
            state.transZ = static_cast<float>(transform.mTranslation.z);
            if (states && count < capacity) states[count] = state;
            ++count;
            return true;
        }, false, false, false, false);
        return ready ? count : -1;
    }

    bool Player::GetLayerInfoByIndex(int docId, int index, LayerInfo & info) const
    {
        std::lock_guard<std::mutex> guard(mMutex);
        if (docId < 0 || static_cast<uint64_t>(docId) >= mDocuments.GetMaxLength() || !mDocuments.IsUsed(docId))
            return false;
        Document *doc = (Document *)mDocuments.GetAddress(docId);
        if (!doc || index < 0)
            return false;
        Document::LoadingState lst = doc->GetLoadingState();
        if (lst != Document::LoadingState::Loaded)
            return false;

        Sequence *sq = doc->GetSequence();
        if (!sq)
            return false;
        int current = 0;
        Layer *target = nullptr;
        int targetChildIndex = -1;
        sq->Recurse([&](Layer* layer, int level, int child, bool instance) -> bool
            {
                if (current == index)
                {
                    target = layer;
                    targetChildIndex = child;
                    return false;
                }
                current++;
                return true;
            }, false, false, false, false);

        if (!target)
            return false;

        memset(&info, 0, sizeof(LayerInfo));
        info.id = (int)target->GetID();
        info.type = (int)target->GetType();
        Layer *parent = target->GetParent();
        info.parentId = parent ? (int)parent->GetID() : -1;
        info.childIndex = targetChildIndex;
        info.isTimeline = target->GetIsTimeline() ? 1 : 0;
        info.isLoaded = target->GetLoaded() ? 1 : 0;
        info.isVisible = target->GetWorldVisible() ? 1 : 0;
        info.opacity = target->GetWorldOpacity();
        info.hasBBox = target->HasBBox() ? 1 : 0;
        if (info.hasBBox)
        {
            const ImmCore::bound3d bb = target->GetBBox();
            info.bbox.mMinX = (float)bb.mMinX;
            info.bbox.mMaxX = (float)bb.mMaxX;
            info.bbox.mMinY = (float)bb.mMinY;
            info.bbox.mMaxY = (float)bb.mMaxY;
            info.bbox.mMinZ = (float)bb.mMinZ;
            info.bbox.mMaxZ = (float)bb.mMaxZ;
        }
        info.numChildren = target->GetType() == Layer::Type::Group
                               ? static_cast<int>(target->GetNumChildren())
                               : 0;
        info.assetId = (int)target->GetAssetID();

        iCopyWide(info.name, sizeof(info.name) / sizeof(wchar_t), target->GetName().GetS());
        const ImmCore::piString *fullName = target->GetFullName();
        iCopyWide(info.fullName, sizeof(info.fullName) / sizeof(wchar_t), fullName ? fullName->GetS() : L"");

        if (target->GetType() == Layer::Type::Paint)
        {
            LayerPaint *lp = (LayerPaint *)target->GetImplementation();
            if (lp)
            {
                const unsigned int numDrawings = lp->GetNumDrawings();
                info.paintNumDrawings = (int)numDrawings;
                info.paintNumFrames = (int)lp->GetNumFrames();
                int strokes = 0;
                for (unsigned int i = 0; i < numDrawings; i++)
                {
                    Drawing *dr = lp->GetDrawing((int)i);
                    if (dr && dr->GetLoaded())
                    {
                        strokes += (int)dr->GetNumStrokes();
                    }
                }
                info.paintNumStrokes = strokes;
            }
        }

        return true;
    }

    static Layer *iFindLayerById(Sequence *sq, int layerId)
    {
        if (!sq || layerId < 0)
            return nullptr;

        Layer *target = nullptr;
        sq->Recurse([&](Layer* layer, int level, int child, bool instance) -> bool
        {
            if (layer && (int)layer->GetID() == layerId)
            {
                target = layer;
                return false;
            }
            return true;
        }, false, false, false, false);

        return target;
    }

    bool Player::SetLayerVisible(int docId, int layerId, bool visible)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        Document *doc = (Document *)mDocuments.GetAddress(docId);
        if (!doc)
            return false;
        if (doc->GetLoadingState() != Document::LoadingState::Loaded)
            return false;

        Layer *layer = iFindLayerById(doc->GetSequence(), layerId);
        if (!layer)
            return false;

        // Override animated visibility so runtime changes are respected.
        if (doc->GetTimelinePreviewBoundary() && doc->ControlTimelinePreview(nullptr, 4, piTick(0), mTime, mLog) != 0) return false;
        layer->SetVisibilityOverride(true, visible);
        return true;
    }

    //--------------------------------------------------------------------------
    // Live editing
    //--------------------------------------------------------------------------

    bool Player::AttachEditing(int docId)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        Document *doc = (Document *)mDocuments.GetAddress(docId);
        if (!doc)
            return false;
        return doc->AttachEditing();
    }

    int32_t Player::AdoptProjectPaint(int docId, uint32_t *frameRate)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        Document *doc = (Document *)mDocuments.GetAddress(docId);
        return doc ? doc->AdoptProjectPaint(frameRate) : -1;
    }

    bool Player::IsEditing(int docId)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        Document *doc = (Document *)mDocuments.GetAddress(docId);
        return doc != nullptr && doc->IsEditing();
    }

    bool Player::SetEditorViewFade(int docId, bool enabled)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        if (docId < 0 || static_cast<uint64_t>(docId) >= mDocuments.GetMaxLength() || !mDocuments.IsUsed(docId))
            return false;
        Document *doc = static_cast<Document *>(mDocuments.GetAddress(docId));
        return doc && doc->SetEditorViewFade(enabled);
    }

    bool Player::SetEditorModelDisplay(int docId, bool enabled)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        if (docId < 0 || static_cast<uint64_t>(docId) >= mDocuments.GetMaxLength() || !mDocuments.IsUsed(docId))
            return false;
        Document *doc = static_cast<Document *>(mDocuments.GetAddress(docId));
        if (!doc || !doc->IsEditing()) return false;
        doc->SetEditorModelDisplay(enabled);
        return true;
    }

    bool Player::GetEditingState(int docId, bool & editingOut)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        Document *doc = (Document *)mDocuments.GetAddress(docId);
        if (doc == nullptr)
            return false;
        editingOut = doc->IsEditing();
        return true;
    }

    bool Player::DetachEditing(int docId)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        Document *doc = (Document *)mDocuments.GetAddress(docId);
        return doc != nullptr && doc->DetachEditing();
    }

    bool Player::DiscardPendingEdits(int docId)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        Document *doc = (Document *)mDocuments.GetAddress(docId);
        return doc != nullptr && doc->DiscardPendingEdits();
    }

    uint64_t Player::CommitEdits(int docId, int32_t * resultOut, KeyBatchMode mode)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        if (resultOut != nullptr)
            *resultOut = 0;
        Document *doc = (Document *)mDocuments.GetAddress(docId);
        if (!doc || !doc->IsEditing())
        {
            if (resultOut != nullptr)
                *resultOut = -4;
            return 0;
        }

        const int cmdId = doc->GetCommandId();
        if (cmdId < 0 || cmdId >= mCommandList.GetLength())
        {
            if (resultOut != nullptr)
                *resultOut = -4;
            return 0;
        }
        Document::Command & command = mCommandList[cmdId].mCommand;
        if (command.mType != Document::Command::Type::None &&
            command.mType != Document::Command::Type::AuthoringCommit)
        {
            if (resultOut != nullptr)
                *resultOut = -7;
            return 0;
        }

        const uint64_t revision = doc->CommitEdits(resultOut, mode);
        if (revision != 0)
            command.mType = Document::Command::Type::AuthoringCommit;
        return revision;
    }

    bool Player::GetAuthoringRevisions(int docId, Document::AuthoringRevisions & revisionsOut)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        Document *doc = (Document *)mDocuments.GetAddress(docId);
        return doc != nullptr && doc->GetAuthoringRevisions(&revisionsOut);
    }

    bool Player::GetAuthoringCommitStatus(int docId, uint64_t revision, Document::AuthoringCommitStatus & statusOut)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        Document *doc = (Document *)mDocuments.GetAddress(docId);
        return doc != nullptr && doc->GetAuthoringCommitStatus(revision, &statusOut);
    }

    int Player::CapturePaintSave(int docId, uint64_t revision, Document::PaintSave &out)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        Document *doc = (Document *)mDocuments.GetAddress(docId);
        return doc ? doc->CapturePaintSave(revision, out) : -1;
    }

    int Player::QueryStrokes(int docId, uint32_t layerId, uint64_t drawingId, uint64_t revision,
        const ImmStrokeQueryV1 &query, ImmStrokeHitV1 *hits, uint32_t capacity, ImmStrokeQueryStatsV1 &stats)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        if (docId < 0 || uint64_t(docId) >= mDocuments.GetMaxLength() || !mDocuments.IsUsed(docId)) return -1;
        auto *doc = static_cast<Document *>(mDocuments.GetAddress(docId));
        if (doc->GetLoadingState() != Document::LoadingState::Loaded || IsLoadingAsync(doc->GetSequence())) return -4;
        stats = {};
        return doc->QueryStrokes(layerId, drawingId, revision, query, hits, capacity, stats);
    }

    int Player::ReadStroke(int docId, uint32_t layerId, uint64_t drawingId, uint64_t revision,
        uint32_t index, uint32_t capacity, Document::StrokeSnapshot &out)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        Document *doc = (Document *)mDocuments.GetAddress(docId);
        return doc ? doc->ReadStroke(layerId, drawingId, revision, index, capacity, out) : -1;
    }

    bool Player::GetDrawingHandle(int docId, int layerId, int drawingIndex, uint64_t & drawingIdOut)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        Document *doc = (Document *)mDocuments.GetAddress(docId);
        return doc != nullptr && layerId >= 0 && drawingIndex >= 0 &&
            doc->GetDrawingHandle(static_cast<uint32_t>(layerId), static_cast<uint32_t>(drawingIndex), &drawingIdOut);
    }

    bool Player::GetFrameDrawingHandle(int docId, int layerId, int frameIndex, uint64_t & drawingIdOut)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        Document *doc = (Document *)mDocuments.GetAddress(docId);
        return doc != nullptr && layerId >= 0 && frameIndex >= 0 &&
            doc->GetFrameDrawingHandle(static_cast<uint32_t>(layerId),
                static_cast<uint32_t>(frameIndex), &drawingIdOut);
    }

    bool Player::GetDrawingBBox(int docId, int layerId, int drawingIndex, bound3 & bboxOut)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        Document *doc = (Document *)mDocuments.GetAddress(docId);
        if (doc == nullptr || drawingIndex < 0)
            return false;
        Layer *layer = iFindLayerById(doc->GetSequence(), layerId);
        if (layer == nullptr || layer->GetType() != Layer::Type::Paint)
            return false;
        LayerPaint *paint = (LayerPaint *)layer->GetImplementation();
        if (paint == nullptr || static_cast<unsigned int>(drawingIndex) >= paint->GetNumDrawings())
            return false;
        Drawing *drawing = paint->GetDrawing(drawingIndex);
        if (drawing == nullptr)
            return false;
        bboxOut = drawing->GetBBox();
        return true;
    }

    int32_t Player::QueueDrawingCreation(int docId, uint32_t layerId, uint64_t & drawingIdOut)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        Document *doc = (Document *)mDocuments.GetAddress(docId);
        if (doc == nullptr)
            return -1;
        return doc->QueueDrawingCreation(layerId, &drawingIdOut);
    }

    int32_t Player::QueueDrawingDeletion(int docId, uint32_t layerId, uint64_t drawingId)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        Document *doc = (Document *)mDocuments.GetAddress(docId);
        if (doc == nullptr)
            return -1;
        return doc->QueueDrawingDeletion(layerId, drawingId);
    }

    int32_t Player::QueueStrokeColors(int docId, uint32_t layerId, uint64_t drawingId,
        uint64_t expectedRevision, std::vector<StrokeColorEdit> edits)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        auto *doc = static_cast<Document *>(mDocuments.GetAddress(docId));
        return doc == nullptr ? -1 : doc->QueueStrokeColors(layerId, drawingId,
            expectedRevision, std::move(edits));
    }

    int32_t Player::QueueDrawingGeometry(int docId, uint32_t layerId, uint64_t drawingId,
        std::vector<Document::AuthoringElementGeometry> elements,
        Drawing::ColorSpace colorSpace, bool flipped, float biggestStroke, Document::GeometryEditMode mode,
        uint64_t expectedRevision, uint32_t strokeIndex, std::vector<uint32_t> removed)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        Document *doc = (Document *)mDocuments.GetAddress(docId);
        if (doc == nullptr)
            return -1;
        return doc->QueueDrawingGeometry(
            layerId, drawingId, std::move(elements), colorSpace, flipped, biggestStroke, mode, expectedRevision, strokeIndex, std::move(removed));
    }

    int32_t Player::QueueFrameMapping(
        int docId, uint32_t layerId, uint32_t frameIndex, uint64_t drawingId)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        Document *doc = (Document *)mDocuments.GetAddress(docId);
        if (doc == nullptr)
            return -1;
        return doc->QueueFrameMapping(layerId, frameIndex, drawingId);
    }

    int32_t Player::QueueFrameSequence(int docId, uint32_t layerId, std::vector<uint64_t> drawingIds)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        Document * doc = (Document *)mDocuments.GetAddress(docId);
        if (doc == nullptr)
            return -1;
        return doc->QueueFrameSequence(layerId, std::move(drawingIds));
    }

    int32_t Player::GetBackgroundColor(int docId, ImmCore::vec3 & color)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        if (docId < 0 || static_cast<uint64_t>(docId) >= mDocuments.GetMaxLength() || !mDocuments.IsUsed(docId)) return -1;
        auto * doc = (Document *)mDocuments.GetAddress(docId);
        if (doc->GetLoadingState() != Document::LoadingState::Loaded) return -4;
        color = doc->GetSequence()->GetBackgroundColor();
        return 0;
    }

    int32_t Player::QueueCameraTrack(int docId, const CameraTrack &track)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        if (docId < 0 || static_cast<uint64_t>(docId) >= mDocuments.GetMaxLength() || !mDocuments.IsUsed(docId)) return -1;
        auto * doc = (Document *)mDocuments.GetAddress(docId);
        if (doc->GetLoadingState() != Document::LoadingState::Loaded) return -4;
        if (IsLoadingAsync(doc->GetSequence())) return -7;
        return doc->QueueCameraTrack(track);
    }

    int32_t Player::GetCameraTrack(int docId, CameraTrack &track)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        if (docId < 0 || static_cast<uint64_t>(docId) >= mDocuments.GetMaxLength() || !mDocuments.IsUsed(docId)) return -1;
        auto * doc = (Document *)mDocuments.GetAddress(docId);
        if (doc->GetLoadingState() != Document::LoadingState::Loaded) return -4;
        if (IsLoadingAsync(doc->GetSequence())) return -7;
        auto *sequence = doc->GetSequence();
        return sequence->GetCameraTrack().Remap(sequence->GetRoot(), track, CameraTrack::Mapping::Live) ? 0 : -4;
    }

    int32_t Player::EvaluateCamera(int docId, int32_t layerId, CameraTrack::Lens &lens, trans3d &world)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        if (docId < 0 || static_cast<uint64_t>(docId) >= mDocuments.GetMaxLength() || !mDocuments.IsUsed(docId)) return -1;
        auto * doc = (Document *)mDocuments.GetAddress(docId);
        if (doc->GetLoadingState() != Document::LoadingState::Loaded) return -4;
        if (IsLoadingAsync(doc->GetSequence())) return -7;
        auto *sequence = doc->GetSequence();
        if (doc->GetEvaluationRevision() == 0 || !sequence->GetRoot()) return -4;
        auto *root = sequence->GetRoot();
        const auto elapsed = piTick::CastInt(root->GetTimelineElapsed(doc->GetTimelineMainCPUTime()));
        const auto duration = piTick::CastInt(root->GetDuration());
        const auto repeat = root->GetEvaluatedMaxRepeatCount();
        // Match the root timeline clock, including finite repeats and held stops.
        uint64_t tick = elapsed > 0 ? elapsed : 0;
        if (duration > 0)
            tick = repeat && tick / duration >= repeat ? duration : tick % duration;
        auto *layer = sequence->EvaluateCamera(tick, lens, layerId);
        if (!layer) return -1;
        const auto *context = doc->GetTimelinePreviewContext();
        world = layer->GetTransformToWorld(context && context->Contains(layer) ? context : nullptr);
        return 0;
    }

    int32_t Player::QueueBackgroundColor(int docId, const ImmCore::vec3 & color)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        if (docId < 0 || static_cast<uint64_t>(docId) >= mDocuments.GetMaxLength() || !mDocuments.IsUsed(docId)) return -1;
        auto * doc = (Document *)mDocuments.GetAddress(docId);
        if (doc->GetLoadingState() != Document::LoadingState::Loaded) return -4;
        return doc->QueueBackgroundColor(color);
    }

    int32_t Player::QueuePaintFrameRates(int docId, const int32_t * ids, const uint32_t * rates, uint32_t count)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        Document * doc = (Document *)mDocuments.GetAddress(docId);
        return doc ? doc->QueuePaintFrameRates(ids, rates, count) : -1;
    }

    int32_t Player::QueueLayerProperties(int docId, uint32_t layerId,
        bool setVisibility, bool visible, bool setOpacity, float opacity,
        bool setTransform, const ImmCore::trans3d & transform)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        Document * doc = (Document *)mDocuments.GetAddress(docId);
        if (doc == nullptr)
            return -1;
        return doc->QueueLayerProperties(
            layerId, setVisibility, visible, setOpacity, opacity, setTransform, transform);
    }

    int32_t Player::QueueGroupTiming(int docId, uint32_t layerId, bool enabled, int64_t durationTicks, uint32_t repeat)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        if (docId < 0 || static_cast<uint64_t>(docId) >= mDocuments.GetMaxLength() || !mDocuments.IsUsed(docId))
            return -1;
        auto * doc = (Document *)mDocuments.GetAddress(docId);
        Document::GroupTiming timing;
        timing.enabled = enabled;
        timing.durationTicks = durationTicks;
        timing.repeat = repeat;
        return doc->QueueLayerProperties(layerId, false, false, false, 1.0f,
            false, ImmCore::trans3d::identity(), false, 0, nullptr, nullptr, &timing);
    }

    int32_t Player::QueueLayerName(int docId, uint32_t layerId, std::wstring name)
    {
        if (name.empty() || name.find(L'\0') != std::wstring::npos) return -2;
        std::lock_guard<std::mutex> guard(mMutex);
        if (docId < 0 || static_cast<uint64_t>(docId) >= mDocuments.GetMaxLength() || !mDocuments.IsUsed(docId))
            return -1;
        auto * doc = (Document *)mDocuments.GetAddress(docId);
        return doc->QueueLayerProperties(layerId, false, false, false, 1.0f,
            false, ImmCore::trans3d::identity(), false, 0, name.c_str());
    }

    int32_t Player::GetLayerName(int docId, uint32_t layerId, std::wstring & name)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        if (docId < 0 || static_cast<uint64_t>(docId) >= mDocuments.GetMaxLength() || !mDocuments.IsUsed(docId))
            return -1;
        auto * doc = (Document *)mDocuments.GetAddress(docId);
        if (doc->GetLoadingState() != Document::LoadingState::Loaded) return -4;
        Layer * layer = iFindLayerById(doc->GetSequence(), layerId);
        if (layer == nullptr) return -1;
        name.assign(layer->GetName().GetS());
        return 0;
    }

    int32_t Player::QueueLayerPivot(int docId, uint32_t layerId, const ImmCore::trans3d & pivot)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        if (docId < 0 || static_cast<uint64_t>(docId) >= mDocuments.GetMaxLength() || !mDocuments.IsUsed(docId)) return -1;
        auto * doc = (Document *)mDocuments.GetAddress(docId);
        return doc->QueueLayerProperties(layerId, false, false, false, 1.0f,
            false, ImmCore::trans3d::identity(), false, 0, nullptr, &pivot);
    }

    int32_t Player::GetLayerPivot(int docId, uint32_t layerId, ImmCore::trans3d & pivot)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        if (docId < 0 || static_cast<uint64_t>(docId) >= mDocuments.GetMaxLength() || !mDocuments.IsUsed(docId)) return -1;
        auto * doc = (Document *)mDocuments.GetAddress(docId);
        if (doc->GetLoadingState() != Document::LoadingState::Loaded) return -4;
        Layer * layer = iFindLayerById(doc->GetSequence(), layerId);
        if (layer == nullptr) return -1;
        if (layer->GetParent() == nullptr || (layer->GetType() != Layer::Type::Group &&
            layer->GetType() != Layer::Type::Paint && layer->GetType() != Layer::Type::SpawnArea &&
            layer->GetType() != Layer::Type::Model)) return -3;
        if (IsLoadingAsync(doc->GetSequence())) return -7;
        pivot = layer->GetPivot();
        return 0;
    }

    int32_t Player::GetLayerWorldTransform(int docId, uint32_t layerId, trans3d & transform,
        ImmCore::bound3d * localBounds)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        if (docId < 0 || static_cast<uint64_t>(docId) >= mDocuments.GetMaxLength() || !mDocuments.IsUsed(docId)) return -1;
        auto * doc = (Document *)mDocuments.GetAddress(docId);
        if (doc->GetLoadingState() != Document::LoadingState::Loaded) return -4;
        Layer * layer = iFindLayerById(doc->GetSequence(), layerId);
        if (layer == nullptr) return -1;
        if (IsLoadingAsync(doc->GetSequence())) return -7;
        if (localBounds)
        {
            if (!layer->HasBBox()) return -1;
            *localBounds = layer->GetBBox();
        }
        const auto * context = doc->GetTimelinePreviewContext();
        transform = layer->GetTransformToWorld(context && context->Contains(layer) ? context : nullptr);
        return 0;
    }

    int32_t Player::GetLayerTimeline(int docId, uint32_t layerId, LayerTimeline & timing)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        if (docId < 0 || static_cast<uint64_t>(docId) >= mDocuments.GetMaxLength() || !mDocuments.IsUsed(docId)) return -1;
        auto * doc = (Document *)mDocuments.GetAddress(docId);
        if (doc->GetLoadingState() != Document::LoadingState::Loaded) return -4;
        Layer * layer = iFindLayerById(doc->GetSequence(), layerId);
        if (layer == nullptr) return -1;
        if (IsLoadingAsync(doc->GetSequence())) return -7;
        LayerTimeline value;
        value.isTimeline = layer->GetIsTimeline();
        value.durationSeconds = piTick::ToSeconds(layer->GetDuration());
        value.startOffsetSeconds = piTick::ToSeconds(layer->GetStartOffset());
        value.maxRepeatCount = layer->GetMaxRepeatCount();
        if (layer->GetType() == Layer::Type::Paint)
        {
            auto * paint = (LayerPaint *)layer->GetImplementation();
            if (paint == nullptr) return -4;
            value.paintFrameRate = paint->GetFrameRate();
            value.paintNumFrames = paint->GetNumFrames();
            value.maxRepeatCount = paint->GetMaxRepeatCount();
        }
        timing = value;
        return 0;
    }

    int32_t Player::SetPlaybackRange(int docId, int64_t start, int64_t end)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        if (docId < 0 || static_cast<uint64_t>(docId) >= mDocuments.GetMaxLength() || !mDocuments.IsUsed(docId)) return -1;
        auto * doc = (Document *)mDocuments.GetAddress(docId);
        if (end != 0 && doc->GetLoadingState() != Document::LoadingState::Loaded) return -4;
        if (end != 0 && IsLoadingAsync(doc->GetSequence())) return -7;
        return doc->SetPlaybackRange(start, end);
    }

    int32_t Player::GetTimelineClock(int docId, uint32_t timelineLayerId, TimelineClock & clock)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        if (docId < 0 || static_cast<uint64_t>(docId) >= mDocuments.GetMaxLength() || !mDocuments.IsUsed(docId)) return -1;
        auto * doc = (Document *)mDocuments.GetAddress(docId);
        if (doc->GetLoadingState() != Document::LoadingState::Loaded || doc->GetEvaluationRevision() == 0) return -4;
        Sequence * sequence = doc->GetSequence();
        if (IsLoadingAsync(sequence)) return -7;
        Layer * layer = iFindLayerById(sequence, timelineLayerId);
        Layer * root = sequence->GetRoot();
        if (layer == nullptr || root == nullptr) return -1;
        const bool isRoot = layer == root;
        if (!isRoot && (layer->GetType() != Layer::Type::Group || !layer->GetIsTimeline())) return -3;
        const auto * context = doc->GetTimelinePreviewContext();
        const bool preview = context != nullptr && context->Contains(layer);
        if (!preview) context = nullptr;
        const bool boundary = preview && context->mBoundary == layer;
        const piTick now = preview ? doc->GetCompletedCPUTime() : doc->GetTimelineMainCPUTime();
        piTick reported(0), stopped(0);
        doc->GetTime(now, &reported, &stopped);
        const bool worldVisible = layer->GetWorldVisible(context);
        const bool active = isRoot || boundary || (worldVisible && layer->HasEvaluatedVisibilitySpan());
        TimelineClock value;
        value.timelineLayerId = static_cast<int32_t>(layer->GetID());
        value.parentTimelineLayerId = isRoot ? -1 : static_cast<int32_t>(layer->GetTimeline()->GetID());
        value.rootReportedTicks = piTick::CastInt(reported);
        value.rootEvaluatedTicks = piTick::CastInt(root->GetTimelineElapsed(doc->GetTimelineMainCPUTime()));
        value.durationTicks = piTick::CastInt(boundary ? context->mBoundaryDuration : layer->GetDuration());
        value.canonicalRepeat = layer->GetMaxRepeatCount();
        value.effectiveRepeat = boundary ? context->mBoundaryRepeatCount : layer->GetEvaluatedMaxRepeatCount();
        bool held = preview ? context->mHeld || context->mActionHeld : root->HasStopTime();
        bool actionHeld = preview ? context->mActionHeld : root->IsStoppedByAction();
        if (!isRoot && !boundary)
            for (Layer * ancestor = layer->GetTimeline(context); ancestor != nullptr; ancestor = ancestor->GetTimeline(context))
            {
                const bool atBoundary = preview && ancestor == context->mBoundary;
                const piTick duration = atBoundary ? context->mBoundaryDuration : ancestor->GetDuration();
                const uint32_t repeat = atBoundary ? context->mBoundaryRepeatCount : ancestor->GetEvaluatedMaxRepeatCount();
                const piTick elapsed = ancestor->GetTimelineElapsed(now, context);
                held |= (!atBoundary && ancestor->HasStopTime()) ||
                    (duration > piTick(0) && repeat && piTick::CastInt(elapsed) / piTick::CastInt(duration) >= repeat);
                actionHeld |= !atBoundary && ancestor->IsStoppedByAction();
                if (ancestor == root || atBoundary) break;
            }
        value.flags = (isRoot ? TimelineClockRoot : 0u) |
            ((boundary ? !held : layer->GetPlaying()) ? TimelineClockPlaying : 0u) |
            (worldVisible ? TimelineClockWorldVisible : 0u) |
            (((!boundary && layer->HasStopTime()) || held) ? TimelineClockHeld : 0u) |
            (((!boundary && layer->IsStoppedByAction()) || actionHeld) ? TimelineClockActionHeld : 0u) |
            (active ? TimelineClockActiveSpan : TimelineClockInactive) |
            (preview ? TimelineClockPreview : 0u) |
            ((preview && doc->GetTimelinePreviewAudioEnabled()) ? TimelineClockPreviewAudio : 0u) |
            ((preview && doc->GetTimelinePreviewAudioPending()) ? TimelineClockPreviewAudioPending : 0u);
        if (active)
        {
            value.elapsedTicks = piTick::CastInt(layer->GetTimelineElapsed(now, context));
            // Same wrap/clamp decision used by descendants in SetStateAtImpl.
            // cycleIndex is the raw elapsed quotient, even beyond a finite end.
            value.cycleIndex = value.durationTicks != 0 ?
                static_cast<uint64_t>(value.elapsedTicks / value.durationTicks) : 0;
            const bool clamped = value.durationTicks != 0 && value.effectiveRepeat != 0 &&
                value.cycleIndex >= value.effectiveRepeat;
            value.localTicks = clamped ? value.durationTicks : value.durationTicks != 0 ?
                value.elapsedTicks % value.durationTicks : value.elapsedTicks;
            if (clamped) value.flags |= TimelineClockClamped;
        }
        const auto revisions = doc->GetTimelineQueryRevisions();
        value.evaluationRevision = doc->GetEvaluationRevision();
        value.presentedRevision = revisions.mPresented;
        value.requestedRevision = revisions.mRequested;
        clock = value;
        return 0;
    }

    int32_t Player::ControlTimelinePreview(int docId, int32_t timelineLayerId, int32_t action, int64_t ticks)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        if (docId < 0 || static_cast<uint64_t>(docId) >= mDocuments.GetMaxLength() || !mDocuments.IsUsed(docId)) return -1;
        auto * doc = (Document *)mDocuments.GetAddress(docId);
        if (doc->GetLoadingState() != Document::LoadingState::Loaded || doc->GetEvaluationRevision() == 0) return -4;
        if (IsLoadingAsync(doc->GetSequence())) return -7;
        const int command = doc->GetCommandId();
        if (command < 0 || command >= mCommandList.GetLength()) return -4;
        if (mCommandList[command].mCommand.mType != Document::Command::Type::None) return -7;
        Layer * boundary = timelineLayerId >= 0 ? iFindLayerById(doc->GetSequence(), static_cast<uint32_t>(timelineLayerId)) : nullptr;
        try { return doc->ControlTimelinePreview(boundary, action, piTick(ticks), mTime, mLog, &mLayerRenderSound, mSoundEngine); }
        catch (const std::bad_alloc &) { return -5; }
        catch (const std::length_error &) { return -5; }
    }

    int32_t Player::GetAnimationKeyEditability(int docId, uint32_t layerId, Layer::AnimProperty property)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        if (docId < 0 || static_cast<uint64_t>(docId) >= mDocuments.GetMaxLength() || !mDocuments.IsUsed(docId)) return -1;
        auto * doc = (Document *)mDocuments.GetAddress(docId);
        if (doc->GetLoadingState() != Document::LoadingState::Loaded) return -4;
        return doc->GetAnimationKeyEditability(layerId, property);
    }

    int32_t Player::GetAnimationKeyCount(int docId, uint32_t layerId,
        Layer::AnimProperty property, uint32_t & count)
    {
        if (property >= Layer::AnimProperty::MAX) return -3;
        std::lock_guard<std::mutex> guard(mMutex);
        if (docId < 0 || static_cast<uint64_t>(docId) >= mDocuments.GetMaxLength() || !mDocuments.IsUsed(docId)) return -1;
        auto * doc = (Document *)mDocuments.GetAddress(docId);
        if (doc->GetLoadingState() != Document::LoadingState::Loaded) return -4;
        Layer * layer = iFindLayerById(doc->GetSequence(), layerId);
        if (layer == nullptr) return -1;
        if (IsLoadingAsync(doc->GetSequence())) return -7;
        count = layer->GetNumAnimKeys(property);
        return 0;
    }

    int32_t Player::GetAnimationKey(int docId, uint32_t layerId,
        Layer::AnimProperty property, uint32_t index, Layer::AnimKey & key)
    {
        if (property >= Layer::AnimProperty::MAX) return -3;
        std::lock_guard<std::mutex> guard(mMutex);
        if (docId < 0 || static_cast<uint64_t>(docId) >= mDocuments.GetMaxLength() || !mDocuments.IsUsed(docId)) return -1;
        auto * doc = (Document *)mDocuments.GetAddress(docId);
        if (doc->GetLoadingState() != Document::LoadingState::Loaded) return -4;
        Layer * layer = iFindLayerById(doc->GetSequence(), layerId);
        if (layer == nullptr) return -1;
        if (IsLoadingAsync(doc->GetSequence())) return -7;
        if (index >= layer->GetNumAnimKeys(property)) return -1;
        key = *layer->GetAnimKey(property, index);
        return 0;
    }

    int32_t Player::QueuePaintMaxRepeatCount(int docId, uint32_t layerId, uint32_t count)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        if (docId < 0 || static_cast<uint64_t>(docId) >= mDocuments.GetMaxLength() || !mDocuments.IsUsed(docId))
            return -1;
        Document * doc = (Document *)mDocuments.GetAddress(docId);
        if (doc == nullptr)
            return -1;
        return doc->QueueLayerProperties(layerId, false, false, false, 1.0f,
            false, ImmCore::trans3d::identity(), true, count);
    }

    int32_t Player::GetPaintMaxRepeatCount(int docId, uint32_t layerId, uint32_t * count)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        if (count == nullptr)
            return -2;
        if (docId < 0 || static_cast<uint64_t>(docId) >= mDocuments.GetMaxLength() || !mDocuments.IsUsed(docId))
            return -1;
        Document * doc = (Document *)mDocuments.GetAddress(docId);
        if (doc == nullptr)
            return -1;
        if (doc->GetLoadingState() != Document::LoadingState::Loaded)
            return -4;
        Layer * layer = iFindLayerById(doc->GetSequence(), layerId);
        if (layer == nullptr)
            return -1;
        auto * paint = layer->GetType() == Layer::Type::Paint ?
            dynamic_cast<LayerPaintStatic *>((LayerPaint *)layer->GetImplementation()) : nullptr;
        if (paint == nullptr)
            return -3;
        *count = paint->GetMaxRepeatCount();
        return 0;
    }

    int32_t Player::QueueAnimationKey(int docId, uint32_t layerId,
        Layer::AnimProperty property, piTick time, const Layer::AnimValue & value,
        Layer::InterpolationType interpolation)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        Document * doc = (Document *)mDocuments.GetAddress(docId);
        if (doc == nullptr)
            return -1;
        return doc->QueueAnimationKey(layerId, property, time, value, interpolation);
    }

    int32_t Player::QueueAnimationKeyRemoval(int docId, uint32_t layerId,
        Layer::AnimProperty property, piTick time)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        Document * doc = (Document *)mDocuments.GetAddress(docId);
        if (doc == nullptr)
            return -1;
        return doc->QueueAnimationKeyRemoval(layerId, property, time);
    }

    int32_t Player::QueueInitialSpawnArea(int docId, uint32_t layerId)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        Document * doc = (Document *)mDocuments.GetAddress(docId);
        if (doc == nullptr)
            return -1;
        return doc->QueueInitialSpawnArea(layerId);
    }

    int32_t Player::QueueSpawnArea(int docId, uint32_t layerId,
        const LayerSpawnArea::Volume & volume, LayerSpawnArea::TrackingLevel tracking,
        const trans3d & transform, std::shared_ptr<const LayerSpawnArea::Thumbnail> thumbnail)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        Document * doc = (Document *)mDocuments.GetAddress(docId);
        if (doc == nullptr)
            return -1;
        return doc->QueueSpawnArea(layerId, volume, tracking, transform, std::move(thumbnail));
    }

    bool Player::GetSpawnAreaDiagnostics(int docId, int layerId,
        SpawnAreaDiagnostics & diagnosticsOut)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        Document * doc = (Document *)mDocuments.GetAddress(docId);
        Layer * layer = doc != nullptr ? iFindLayerById(doc->GetSequence(), layerId) : nullptr;
        LayerSpawnArea * spawnArea = layer != nullptr &&
            layer->GetType() == Layer::Type::SpawnArea ?
            (LayerSpawnArea *)layer->GetImplementation() : nullptr;
        if (spawnArea == nullptr)
            return false;
        diagnosticsOut.volume = spawnArea->GetVolume();
        diagnosticsOut.tracking = spawnArea->GetTracking();
        diagnosticsOut.transform = layer->GetCanonicalTransform();
        return true;
    }

    int32_t Player::QueueGroupLayerCreation(int docId, uint32_t parentLayerId,
        std::wstring name, uint32_t & layerIdOut, int32_t childIndex, bool sequence)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        Document * doc = (Document *)mDocuments.GetAddress(docId);
        if (doc == nullptr)
            return -1;
        return doc->QueueGroupLayerCreation(
            parentLayerId, std::move(name), &layerIdOut, childIndex, sequence);
    }

    int32_t Player::QueuePaintLayerCreation(int docId, uint32_t parentLayerId,
        std::wstring name, uint32_t & layerIdOut, int32_t childIndex)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        Document * doc = (Document *)mDocuments.GetAddress(docId);
        if (doc == nullptr)
            return -1;
        return doc->QueuePaintLayerCreation(
            parentLayerId, std::move(name), &layerIdOut, childIndex);
    }

    int32_t Player::GetSoundMix(int docId, uint32_t layerId, float * gain, int32_t * loop, int32_t * muted, int32_t * solo)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        Document * doc = (Document *)mDocuments.GetAddress(docId);
        return doc ? doc->GetSoundMix(layerId, gain, loop, muted, solo) : -1;
    }

    int32_t Player::GetSoundSourceInfo(int docId, uint32_t layerId, uint64_t *version, uint64_t *bytes, int32_t *channels)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        Document * doc = (Document *)mDocuments.GetAddress(docId);
        return doc ? doc->GetSoundSourceInfo(layerId, version, bytes, channels) : -1;
    }

    int32_t Player::QueueSoundSwap(int docId, uint32_t layerId, uint64_t version, const Document::SoundSwap &swap)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        Document * doc = (Document *)mDocuments.GetAddress(docId);
        return doc ? doc->QueueSoundSwap(layerId, version, swap) : -1;
    }

    int32_t Player::GetSoundSpatial(int docId, uint32_t layerId, Document::SoundSpatial &spatial)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        Document * doc = (Document *)mDocuments.GetAddress(docId);
        return doc ? doc->GetSoundSpatial(layerId, spatial) : -1;
    }

    int32_t Player::QueueSoundSpatial(int docId, uint32_t layerId, const Document::SoundSpatial &spatial)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        Document * doc = (Document *)mDocuments.GetAddress(docId);
        return doc ? doc->QueueSoundSpatial(layerId, spatial) : -1;
    }

    int32_t Player::CopyPicturePixels(int docId, uint32_t layer, uint64_t revision, uint32_t channels, uint8_t *pixels, uint64_t size)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        if (docId < 0 || uint64_t(docId) >= mDocuments.GetMaxLength() || !mDocuments.IsUsed(docId)) return -1;
        auto *doc = (Document *)mDocuments.GetAddress(docId);
        return doc->CopyPicturePixels(layer, revision, channels, pixels, size);
    }

    int32_t Player::GetPictureSettings(int docId, uint32_t layerId, int32_t *projection, int32_t *locked, int32_t *width, int32_t *height)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        Document * doc = (Document *)mDocuments.GetAddress(docId);
        return doc ? doc->GetPictureSettings(layerId, projection, locked, width, height) : -1;
    }

    int32_t Player::ModelDisplay(int docId, uint32_t layerId, int32_t *display, bool write)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        if (docId < 0 || static_cast<uint64_t>(docId) >= mDocuments.GetMaxLength() || !mDocuments.IsUsed(docId)) return -1;
        auto *doc = static_cast<Document *>(mDocuments.GetAddress(docId));
        return doc ? doc->ModelDisplay(layerId, display, write) : -1;
    }

    int32_t Player::QueuePictureSettings(int docId, uint32_t layerId, int32_t projection, int32_t locked)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        Document * doc = (Document *)mDocuments.GetAddress(docId);
        return doc ? doc->QueuePictureSettings(layerId, projection, locked) : -1;
    }

    int32_t Player::GetModelInfo(int docId, uint32_t layerId, uint64_t *version, uint64_t *bytes, int32_t *vertices, int32_t *faces)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        Document * doc = (Document *)mDocuments.GetAddress(docId);
        return doc ? doc->GetModelInfo(layerId, version, bytes, vertices, faces) : -1;
    }

    int32_t Player::CaptureModel(int docId, uint32_t layerId, uint64_t revision, const uint8_t **bytes, uint64_t *size, uint32_t *flags)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        Document *doc = (Document *)mDocuments.GetAddress(docId);
        return doc ? doc->CaptureModel(layerId, revision, bytes, size, flags) : -1;
    }

    int32_t Player::QueueModelSwap(int docId, uint32_t layerId, uint64_t version, const Document::ModelSwap &asset)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        Document * doc = (Document *)mDocuments.GetAddress(docId);
        return doc ? doc->QueueModelSwap(layerId, version, asset) : -1;
    }

    int32_t Player::QueueSoundMix(int docId, uint32_t layerId, float gain, int32_t loop)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        Document * doc = (Document *)mDocuments.GetAddress(docId);
        return doc ? doc->QueueSoundMix(layerId, gain, loop) : -1;
    }

    int32_t Player::SetSoundMonitor(int docId, uint32_t layerId, int32_t muted, int32_t solo, float previewGain)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        Document * doc = (Document *)mDocuments.GetAddress(docId);
        return doc ? doc->SetSoundMonitor(layerId, muted, solo, previewGain) : -1;
    }

    int32_t Player::CaptureSoundSource(int docId, int layerId, uint64_t revision, int budget, int & rate,
        int & channels, bool & play, std::vector<int16_t> & pcm, std::vector<uint8_t> & opus)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        if (docId < 0 || static_cast<uint64_t>(docId) >= mDocuments.GetMaxLength() || !mDocuments.IsUsed(docId)) return -1;
        auto * doc = (Document *)mDocuments.GetAddress(docId);
        if (!doc->IsEditing() || doc->GetRevision() != revision || doc->HasUnpublishedEdits() ||
            doc->GetLoadingState() != Document::LoadingState::Loaded || IsLoadingAsync(doc->GetSequence())) return -4;
        Layer * layer = iFindLayerById(doc->GetSequence(), layerId);
        if (!layer || layer->GetType() != Layer::Type::Sound || !layer->GetLoaded()) return -4;
        auto * sound = static_cast<LayerSound *>(layer->GetImplementation());
        if (!sound) return -4;
        const auto * wave = sound->GetSound();
        channels = wave->mNumChannels;
        rate = wave->mRate;
        play = sound->GetSourcePlaying();
        if (!wave->mData || !wave->mDataSize || (channels != 1 && channels != 2 && channels != 4)) return -3;
        if (budget <= 0 || wave->mDataSize > static_cast<uint64_t>(budget)) return -5;
        if (sound->GetCompressed())
        {
            // The importer keeps Opus compressed. Decode this copy after releasing the lock.
            const auto * bytes = static_cast<const uint8_t *>(wave->mData);
            opus.assign(bytes, bytes + wave->mDataSize);
        }
        else
        {
            if (rate <= 0 || wave->mBits != 16 || wave->mDataSize % (2 * channels)) return -3;
            pcm.resize(static_cast<size_t>(wave->mDataSize / 2));
            memcpy(pcm.data(), wave->mData, static_cast<size_t>(wave->mDataSize));
        }
        return 0;
    }

    int32_t Player::GetSoundPeaks(int docId, uint32_t layerId, uint32_t * info, uint32_t bins, float * peaks, uint32_t capacity)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        Document * doc = (Document *)mDocuments.GetAddress(docId);
        return doc ? doc->GetSoundPeaks(layerId, info, bins, peaks, capacity) : -1;
    }

    int32_t Player::QueueReferenceCopy(int docId, uint32_t source, uint32_t parent, std::wstring name, int32_t index, uint32_t *id)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        auto *doc = static_cast<Document *>(mDocuments.GetAddress(docId));
        return doc ? doc->QueueReferenceCopy(source, parent, std::move(name), index, id) : -1;
    }

    int32_t Player::QueueModelLayer(int docId, uint32_t parentId, std::wstring name, int32_t index,
        const Document::ModelSwap &asset, uint32_t *id)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        auto *doc = static_cast<Document *>(mDocuments.GetAddress(docId));
        return doc ? doc->QueueModelLayer(parentId, std::move(name), index, asset, id) : -1;
    }

    int32_t Player::QueuePictureLayerCreation(int docId, uint32_t parentLayerId, std::wstring name,
        int32_t childIndex, std::shared_ptr<const std::vector<uint8_t>> image, uint32_t & layerIdOut)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        Document * doc = (Document *)mDocuments.GetAddress(docId);
        if (!doc) return -1;
        return doc->QueuePictureLayerCreation(parentLayerId, std::move(name), childIndex,
            std::move(image), &layerIdOut);
    }

    int32_t Player::QueueSoundLayerCreation(int docId, uint32_t parentLayerId, std::wstring name,
        uint32_t rate, uint32_t channels, std::vector<uint8_t> pcm, uint32_t & layerIdOut)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        Document * doc = (Document *)mDocuments.GetAddress(docId);
        if (!doc) return -1;
        return doc->QueueSoundLayerCreation(parentLayerId, std::move(name), rate, channels,
            std::move(pcm), &layerIdOut);
    }

    int32_t Player::QueueSpawnLayerCreation(int docId, uint32_t parentLayerId,
        std::wstring name, uint32_t & layerIdOut)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        Document * doc = (Document *)mDocuments.GetAddress(docId);
        if (doc == nullptr)
            return -1;
        return doc->QueueSpawnLayerCreation(parentLayerId, std::move(name), &layerIdOut);
    }

    int32_t Player::QueueLayerDeletion(int docId, uint32_t layerId, int32_t mergeInto, bool flatten)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        Document * doc = (Document *)mDocuments.GetAddress(docId);
        if (doc == nullptr)
            return -1;
        return doc->QueueLayerDeletion(layerId, mergeInto, flatten);
    }

    int32_t Player::SetGripMask(int docId, uint32_t layerId, uint64_t drawingId, uint64_t revision,
        const uint32_t * strokes, uint32_t count)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        Document * doc = (Document *)mDocuments.GetAddress(docId);
        return doc ? doc->SetGripMask(layerId, drawingId, revision, strokes, count) : -1;
    }

    int32_t Player::GetPaintLayerHistoryBytes(int docId, uint32_t layerId, uint64_t & bytes)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        Document * doc = (Document *)mDocuments.GetAddress(docId);
        return doc ? doc->GetPaintLayerHistoryBytes(layerId, bytes) : -1;
    }

    int32_t Player::PaintLayerHistory(int docId, uint32_t layerId, int32_t action)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        Document * doc = (Document *)mDocuments.GetAddress(docId);
        return doc ? doc->PaintLayerHistory(layerId, action) : -1;
    }

    int32_t Player::QueueLayerReparent(int docId, uint32_t layerId,
        uint32_t parentLayerId, uint32_t childIndex)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        Document * doc = (Document *)mDocuments.GetAddress(docId);
        if (doc == nullptr)
            return -1;
        return doc->QueueLayerReparent(layerId, parentLayerId, childIndex);
    }

    bool Player::SetLayerOpacity(int docId, int layerId, float opacity)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        Document *doc = (Document *)mDocuments.GetAddress(docId);
        if (!doc)
            return false;
        if (doc->GetLoadingState() != Document::LoadingState::Loaded)
            return false;

        Layer *layer = iFindLayerById(doc->GetSequence(), layerId);
        if (!layer)
            return false;

        if (doc->GetTimelinePreviewBoundary() && doc->ControlTimelinePreview(nullptr, 4, piTick(0), mTime, mLog) != 0) return false;
        layer->SetOpacityOverride(true, opacity);
        return true;
    }

    bool Player::ClearLayerOpacityOverride(int docId, int layerId)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        Document *doc = (Document *)mDocuments.GetAddress(docId);
        if (!doc || doc->GetLoadingState() != Document::LoadingState::Loaded)
            return false;
        Layer *layer = iFindLayerById(doc->GetSequence(), layerId);
        if (!layer) return false;
        layer->SetOpacityOverride(false, layer->GetOpacity());
        return true;
    }

    bool Player::ClearLayerVisibilityOverride(int docId, int layerId)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        Document *doc = (Document *)mDocuments.GetAddress(docId);
        if (!doc)
            return false;
        if (doc->GetLoadingState() != Document::LoadingState::Loaded)
            return false;

        Layer *layer = iFindLayerById(doc->GetSequence(), layerId);
        if (!layer)
            return false;

        if (doc->GetTimelinePreviewBoundary() && doc->ControlTimelinePreview(nullptr, 4, piTick(0), mTime, mLog) != 0) return false;
        layer->SetVisibilityOverride(false, layer->GetVisible());
        return true;
    }

    bool Player::SetLayerTransform(int docId, int layerId, const ImmCore::trans3d & transform)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        Document *doc = (Document *)mDocuments.GetAddress(docId);
        if (!doc)
            return false;
        if (doc->GetLoadingState() != Document::LoadingState::Loaded)
            return false;

        Layer *layer = iFindLayerById(doc->GetSequence(), layerId);
        if (!layer)
            return false;

        if (doc->GetTimelinePreviewBoundary() && doc->ControlTimelinePreview(nullptr, 4, piTick(0), mTime, mLog) != 0) return false;
        layer->SetTransformOverride(true, transform);
        return true;
    }

    bool Player::ClearLayerTransformOverride(int docId, int layerId)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        Document *doc = (Document *)mDocuments.GetAddress(docId);
        if (!doc)
            return false;
        if (doc->GetLoadingState() != Document::LoadingState::Loaded)
            return false;

        Layer *layer = iFindLayerById(doc->GetSequence(), layerId);
        if (!layer)
            return false;

        if (doc->GetTimelinePreviewBoundary() && doc->ControlTimelinePreview(nullptr, 4, piTick(0), mTime, mLog) != 0) return false;
        layer->SetTransformOverride(false, layer->GetTransform());
        return true;
    }

    bool Player::SamplePicture2D(int docId, int layerId, float x, float y, uint32_t & rgba) const
    {
        std::lock_guard<std::mutex> guard(mMutex);
        if (docId < 0 || static_cast<uint64_t>(docId) >= mDocuments.GetMaxLength() || !mDocuments.IsUsed(docId))
            return false;
        Document *doc = (Document *)mDocuments.GetAddress(docId);
        if (!doc || doc->GetLoadingState() != Document::LoadingState::Loaded) return false;
        if (IsLoadingAsync(doc->GetSequence())) return false;
        Layer *layer = iFindLayerById(doc->GetSequence(), layerId);
        if (!layer || layer->GetType() != Layer::Type::Picture || !layer->GetLoaded()) return false;
        auto *picture = static_cast<LayerPicture *>(layer->GetImplementation());
        if (!picture || picture->GetType() != LayerPicture::Image2D || picture->GetIsViewerLocked()) return false;
        auto *image = picture->GetImage();
        const int width = image->GetXRes(), height = image->GetYRes();
        if (width <= 0 || height <= 0 || image->GetFormat(0) != ImmCore::piImage::Format::FORMAT_I_RGBA)
            return false;
        const auto *pixels = static_cast<const uint8_t *>(image->GetData(0));
        if (!pixels) return false;

        // Match the picture quad. Its half-height is one and texture V runs downward.
        const float aspect = float(width) / float(height);
        if (!(x >= -aspect && x <= aspect && y >= -1.0f && y <= 1.0f)) return false;
        const int column = static_cast<int>((0.5f + 0.5f * x / aspect) * width);
        const int row = static_cast<int>((0.5f - 0.5f * y) * height);
        const size_t index = size_t(row >= height ? height - 1 : row) * width + (column >= width ? width - 1 : column);
        const auto *p = pixels + 4 * index;
        rgba = uint32_t(p[0]) | (uint32_t(p[1]) << 8) | (uint32_t(p[2]) << 16) | (uint32_t(p[3]) << 24);
        return true;
    }

    bool Player::GetLayerDiagnostics(int docId, int layerId, LayerDiagnostics & outDiag) const
    {
        std::lock_guard<std::mutex> guard(mMutex);
        if (docId < 0 || static_cast<uint64_t>(docId) >= mDocuments.GetMaxLength() || !mDocuments.IsUsed(docId))
            return false;
        Document *doc = (Document *)mDocuments.GetAddress(docId);
        if (!doc)
            return false;
        if (doc->GetLoadingState() != Document::LoadingState::Loaded)
            return false;

        Sequence *sq = doc->GetSequence();
        Layer *layer = iFindLayerById(sq, layerId);
        if (!layer)
            return false;

        outDiag.hasVisibilityKeys = (layer->GetNumAnimKeys(Layer::AnimProperty::Visibility) > 0) ? 1 : 0;
        outDiag.visibilityKeyCount = static_cast<int>(
            layer->GetNumAnimKeys(Layer::AnimProperty::Visibility));
        outDiag.hasOpacityKeys = (layer->GetNumAnimKeys(Layer::AnimProperty::Opacity) > 0) ? 1 : 0;
        outDiag.isVisible = layer->GetVisible() ? 1 : 0;
        outDiag.canonicalVisible = layer->GetCanonicalVisible() ? 1 : 0;
        outDiag.opacity = layer->GetOpacity();
        outDiag.canonicalOpacity = layer->GetCanonicalOpacity();
        outDiag.opacityOverrideEnabled = layer->GetOpacityOverrideEnabled() ? 1 : 0;
        outDiag.opacityOverrideValue = layer->GetOpacityOverrideValue();
        const auto * context = doc->GetTimelinePreviewContext();
        if (context && !context->Contains(layer)) context = nullptr;
        outDiag.isWorldVisible = layer->GetWorldVisible(context) ? 1 : 0;
        outDiag.worldOpacity = layer->GetWorldOpacity(context);
        Layer *parent = layer->GetParent();
        outDiag.parentId = parent ? (int)parent->GetID() : -1;
        outDiag.visibilityOverrideEnabled = layer->GetVisibilityOverrideEnabled() ? 1 : 0;
        outDiag.visibilityOverrideValue = layer->GetVisibilityOverrideValue() ? 1 : 0;
        outDiag.hasTransformKeys = (layer->GetNumAnimKeys(Layer::AnimProperty::Transform) > 0) ? 1 : 0;
        outDiag.transformOverrideEnabled = layer->GetTransformOverrideEnabled() ? 1 : 0;
        outDiag.transform = layer->GetTransform();
        outDiag.canonicalTransform = layer->GetCanonicalTransform();
        outDiag.transformOverride = layer->GetTransformOverrideValue();
        return true;
    }

    void Player::GetPlayerInfo(PlayerInfo & info) const
    {
        vec3 col = vec3(0.0f, 0.0f, 0.0f);

        const uint64_t num = mDocuments.GetMaxLength();
        for (uint64_t i = 0; i < num; i++)
        {
            if (!mDocuments.IsUsed(i)) continue;
            Document *doc = (Document *)mDocuments.GetAddress(i);
            if (!doc) continue;
            const Document::LoadingState st = doc->GetLoadingState();
            if (st == Document::LoadingState::Loaded )
            {
                col = doc->GetSequence()->GetBackgroundColor();
            }
        }

        if (mColorSpace == Drawing::ColorSpace::Gamma)
        {
            col = pow(col, 1.0f / 2.2f);
        }

        info.mBackgrundColor.mRed = col.x;
        info.mBackgrundColor.mGreen = col.y;
        info.mBackgrundColor.mBlue = col.z;
    }

    void Player::CancelLoading(int id)
    {
        Document *doc = (Document *)mDocuments.GetAddress(id);
        if (!doc)
        {
            if (mLog) mLog->Printf(LT_ERROR, L"%ls CancelLoading null doc id=%d", kNullDocLogPrefix, id);
            return;
        }
        doc->CancelLoading();
    }

	void Player::GetChapterInfo(size_t& numChapters, piTArray<piTick>& chapterLengths, bool& hasPlays, int id)
	{
		Document *doc = (Document *)mDocuments.GetAddress(id);
		if (!doc)
		{
			numChapters = 0;
			hasPlays = false;
			if (mLog) mLog->Printf(LT_ERROR, L"%ls GetChapterInfo null doc id=%d", kNullDocLogPrefix, id);
			return;
		}
		const Sequence *sq = doc->GetSequence();
		if (!sq)
		{
			numChapters = 0;
			hasPlays = false;
			if (mLog) mLog->Printf(LT_ERROR, L"%ls GetChapterInfo null sequence id=%d", kNullDocLogPrefix, id);
			return;
		}
		numChapters = doc->GetChapterCount();
		hasPlays = doc->GetHasPlays();

		Layer* root = sq->GetRoot();
		const unsigned int numActionKeys = root->GetNumAnimKeys(Layer::AnimProperty::Action);
		piTick prev = piTick(0);
		for (unsigned int i = 0; i < numActionKeys; i++)
		{
			Layer::AnimKey* key = (Layer::AnimKey*) root->GetAnimKey(Layer::AnimProperty::Action, i);
			Layer::AnimAction action = static_cast<Layer::AnimAction>(key->mValue.mInt);

			if (hasPlays)
			{
				if (action == Layer::AnimAction::Play)
				{
					piTick* length = chapterLengths.Alloc(1, true);
					*length = key->mTime - prev;
					prev = key->mTime;
				}
			}
			else
			{
				if (action == Layer::AnimAction::Stop)
				{
					piTick* length = chapterLengths.Alloc(1, true);
					*length = key->mTime - prev;
					prev = key->mTime;
				}
			}

		}
		// End
		piTick* length = chapterLengths.Alloc(1, true);
		//if (hasPlays)
		//{
		//	// when using plays to define chapters, if the there is a stop at the end, use that as story end.
		//	Layer::AnimKey* key = (Layer::AnimKey*) root->GetAnimKey(Layer::AnimProperty::Action, numActionKeys - 1);
		//	if (static_cast<Layer::AnimAction>(key->mValue.mInt) == Layer::AnimAction::Stop)
		//	{
		//		*length = key->mTime - prev;
		//		return;
		//	}
		//}
		// default story length 1hr
		*length = piTick(45360000) - prev;
	}

    void Player::SetDocumentToWorld(int id, const trans3d & m)
    {
        Document *doc = (Document *)mDocuments.GetAddress(id);
        if (!doc)
        {
            if (mLog) mLog->Printf(LT_ERROR, L"%ls SetDocumentToWorld null doc id=%d", kNullDocLogPrefix, id);
            return;
        }

        doc->SetDocumentToWorld(m);
    }

    bool Player::IsSpawnAreaAvailable(int docId, int spawnAreaId)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        if (docId < 0 || static_cast<uint64_t>(docId) >= mDocuments.GetMaxLength() ||
            !mDocuments.IsUsed(docId)) return false;
        return static_cast<Document *>(mDocuments.GetAddress(docId))->IsSpawnAreaAvailable(spawnAreaId);
    }

    int Player::GetAvailableSpawnAreaIds(int docId, int capacity, int * ids)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        if (docId < 0 || static_cast<uint64_t>(docId) >= mDocuments.GetMaxLength() ||
            !mDocuments.IsUsed(docId)) return -1;
        return static_cast<Document *>(mDocuments.GetAddress(docId))->GetAvailableSpawnAreaIds(capacity, ids);
    }

    int Player::GetSpawnAreaSnapshot(int docId, SpawnAreaSnapshot & snapshot, int capacity, int * ids)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        if (docId < 0 || static_cast<uint64_t>(docId) >= mDocuments.GetMaxLength() ||
            !mDocuments.IsUsed(docId)) return -1;
        return static_cast<Document *>(mDocuments.GetAddress(docId))->GetSpawnAreaSnapshot(snapshot, capacity, ids);
    }

    bool Player::TrySetActiveSpawnAreaId(int docId, int spawnAreaId,
        uint64_t expectedEvaluationRevision, SpawnAreaPoseState & pose)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        pose = {};
        if (docId < 0 || static_cast<uint64_t>(docId) >= mDocuments.GetMaxLength() ||
            !mDocuments.IsUsed(docId)) return false;
        return static_cast<Document *>(mDocuments.GetAddress(docId))->TrySetActiveSpawnAreaId(
            spawnAreaId, expectedEvaluationRevision, pose);
    }

    uint64_t Player::RequestSetChapter(int docId, int chapterIndex)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        if (docId < 0 || static_cast<uint64_t>(docId) >= mDocuments.GetMaxLength() ||
            !mDocuments.IsUsed(docId)) return 0;
        Document * doc = static_cast<Document *>(mDocuments.GetAddress(docId));
        if (!doc->CanRequestPlaybackEvaluation() || chapterIndex < 0 ||
            chapterIndex >= doc->GetChapterCount()) return 0;
        const int slot = doc->GetCommandId();
        if (slot < 0 || slot >= mCommandList.GetLength() ||
            mCommandList[slot].mCommand.mType != Document::Command::Type::None) return 0;
        const uint64_t request = doc->BeginPlaybackEvaluationRequest();
        Document::Command & command = mCommandList[slot].mCommand;
        command.mType = Document::Command::Type::RequestSetChapter;
        command.mIntArg = static_cast<uint64_t>(chapterIndex);
        command.mEvaluationRequest = request;
        mCommandList[slot].mTarget = docId;
        return request;
    }

    uint64_t Player::RequestSetTime(int docId, int64_t timeSinceStart, int64_t timeSinceStop)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        if (docId < 0 || static_cast<uint64_t>(docId) >= mDocuments.GetMaxLength() ||
            !mDocuments.IsUsed(docId) || timeSinceStart < 0 || timeSinceStop < 0) return 0;
        Document * doc = static_cast<Document *>(mDocuments.GetAddress(docId));
        if (!doc->CanRequestPlaybackEvaluation()) return 0;
        const int slot = doc->GetCommandId();
        if (slot < 0 || slot >= mCommandList.GetLength() ||
            mCommandList[slot].mCommand.mType != Document::Command::Type::None) return 0;
        const uint64_t request = doc->BeginPlaybackEvaluationRequest();
        Document::Command & command = mCommandList[slot].mCommand;
        command.mType = Document::Command::Type::RequestSetTime;
        command.mSeekStartTicks = timeSinceStart;
        command.mSeekStopTicks = timeSinceStop;
        command.mEvaluationRequest = request;
        mCommandList[slot].mTarget = docId;
        return request;
    }

    int Player::GetSpawnAreaCount(int docId)
    {
        Document *doc = (Document *)mDocuments.GetAddress(docId);
        if (!doc)
        {
            if (mLog) mLog->Printf(LT_ERROR, L"%ls GetSpawnAreaCount null doc id=%d", kNullDocLogPrefix, docId);
            return 0;
        }
        return doc->GetSpawnAreaCount();
    }

    int Player::GetSpawnArea(int docId)
    {
        Document *doc = (Document *)mDocuments.GetAddress(docId);
        if (!doc)
        {
            if (mLog) mLog->Printf(LT_ERROR, L"%ls GetSpawnArea null doc id=%d", kNullDocLogPrefix, docId);
            return 0;
        }
        return doc->GetSpawnArea();
    }

    int Player::GetInitialSpawnArea(int docId)
    {
        Document *doc = (Document *)mDocuments.GetAddress(docId);
        if (!doc)
        {
            if (mLog) mLog->Printf(LT_ERROR, L"%ls GetInitialSpawnArea null doc id=%d", kNullDocLogPrefix, docId);
            return 0;
        }
        return doc->GetInitialSpawnArea();
    }

    int Player::GetInitialSpawnAreaLayerId(int docId, bool authored)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        Document * doc = (Document *)mDocuments.GetAddress(docId);
        if (doc == nullptr)
            return -1;
        return doc->GetInitialSpawnAreaLayerId(authored);
    }

    void Player::SetSpawnArea(int docId, int spawnAreaId)
    {
        Document *doc = (Document *)mDocuments.GetAddress(docId);
        if (!doc)
        {
            if (mLog) mLog->Printf(LT_ERROR, L"%ls SetSpawnArea null doc id=%d spawnAreaId=%d", kNullDocLogPrefix, docId, spawnAreaId);
            return;
        }
        doc->SetSpawnArea(spawnAreaId);
    }

    bool Player::GetSpawnAreaNeedsUpdate(int docId)
    {
        Document *doc = (Document *)mDocuments.GetAddress(docId);
        if (!doc)
        {
            if (mLog) mLog->Printf(LT_ERROR, L"%ls GetSpawnAreaNeedsUpdate null doc id=%d", kNullDocLogPrefix, docId);
            return false;
        }
        return doc->GetSpawnAreaNeedsUpdate();
    }

    void Player::SetSpawnAreaNeedsUpdate(int docId, bool state)
    {
        Document *doc = (Document *)mDocuments.GetAddress(docId);
        if (!doc)
        {
            if (mLog) mLog->Printf(LT_ERROR, L"%ls SetSpawnAreaNeedsUpdate null doc id=%d", kNullDocLogPrefix, docId);
            return;
        }
        doc->SetSpawnAreaNeedsUpdate(state);
    }

    const piImage* Player::GetSpawnAreaScreenshot(int docId, int spawnAreaId)
    {
        Document *doc = (Document *)mDocuments.GetAddress(docId);
        if (!doc)
        {
            if (mLog) mLog->Printf(LT_ERROR, L"%ls GetSpawnAreaScreenshot null doc id=%d spawnAreaId=%d", kNullDocLogPrefix, docId, spawnAreaId);
            return nullptr;
        }
        return doc->GetSpawnAreaScreenshot(spawnAreaId);
    }

    bool Player::GetSpawnAreaInfo(Document::SpawnAreaInfo & info, int docId, int spawnAreaId)
    {
        info = Document::SpawnAreaInfo{};
        Document *doc = (Document *)mDocuments.GetAddress(docId);
        if (!doc || spawnAreaId < 0 || spawnAreaId >= doc->GetSpawnAreaCount())
        {
            if (mLog) mLog->Printf(LT_ERROR, L"Invalid document id %d or spawnarea id %d.", docId, spawnAreaId);
            return false;
        }
        doc->GetSpawnAreaInfo(info, spawnAreaId);
        return true;
    }

    bool Player::GetSpawnAreaInfoSnapshot(Document::SpawnAreaInfo & info, int docId, int spawnAreaId,
        std::wstring * ownedName)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        info = Document::SpawnAreaInfo{};
        if (ownedName != nullptr) ownedName->clear();
        if (docId < 0 || static_cast<uint64_t>(docId) >= mDocuments.GetMaxLength() || !mDocuments.IsUsed(docId))
            return false;
        auto * doc = (Document *)mDocuments.GetAddress(docId);
        if (doc->GetLoadingState() != Document::LoadingState::Loaded || spawnAreaId < 0 ||
            spawnAreaId >= doc->GetSpawnAreaCount()) return false;
        doc->GetSpawnAreaInfo(info, spawnAreaId);
        if (ownedName == nullptr)
        {
            info.mName = nullptr;
            return true;
        }
        try
        {
            ownedName->assign(info.mName != nullptr ? info.mName : L"");
            info.mName = ownedName->c_str();
            return true;
        }
        catch (const std::bad_alloc &)
        {
            info = Document::SpawnAreaInfo{};
            return false;
        }
    }

    static const Document::Command cmdHide = { Document::Command::Type::Hide };
    static const Document::Command cmdShow = { Document::Command::Type::Show };

    void Player::GlobalWork( bool enabled, uint32_t microsecondsBudget)
    {
        const uint64_t num = mDocuments.GetMaxLength();

        #ifdef RENDER_BUDGET
        mMicrosecondsBudget = microsecondsBudget;

        if (mMicrosecondsLastFrame < ((microsecondsBudget*95)/100) ) // we underusing our budget, lets start adding more geometry
        {
            mDeltaCap = 0;
            mDeltaCapTrigger++;
            if (mDeltaCapTrigger > 10) // but only with some hysteresis to prevent unstabilities
            {
                mDeltaCap = 1;
                mDeltaCapTrigger = 0;
            }
        }
        else if (mMicrosecondsLastFrame > microsecondsBudget) // we are over budget. Start removing geometry immediatelly
        {
            mDeltaCap = -1;
            mDeltaCapTrigger = 0;
        }
        //mLog->Printf(LT_MESSAGE, L"%d %.1f", mDeltaCap, float(mMicrosecondsLastFrame)/1000.0f);
        #endif

        //-----------------------------
        // set global info
        //-----------------------------
        double validationFixedDt = 0.0;
        piTick frameTime;
        if (iGetValidationFixedDt(&validationFixedDt))
        {
            const uint64_t validationTimeFrame = mAnyDocToRender ? mValidationTimeFrame++ : 0;
            frameTime = piTick::FromSeconds(double(validationTimeFrame) * validationFixedDt);
        }
        else
        {
            frameTime = piTick(int64_t(mTimer->GetTimeTicks()));
        }

        // We lock here to prevent updating the scenegraphs while the renderer is going.
        // Ideally we can do this with double buffering. But we are in a hurry right now
        bool anyDocReady = false;
        mMutex.lock();
        {
            // Queries use this mutex too: publish the clock with the scene
            // update, rather than exposing the next tick with the previous pose.
            mTime = frameTime;
            mFrameState.mTime = static_cast<float>(piTick::ToSeconds(mTime));
            mFrameState.mFrameID = mFrame++;

            // handle global player state
            const bool needDisable = (mEnabled && !enabled);
            const bool needEnable = (!mEnabled && enabled);
            mEnabled = enabled;
            if (needDisable || needEnable)
                mRenderPerformanceSnapshot.SetEnabled(enabled);


            // send commands to documents
            {

                for (uint64_t currDocId = 0; currDocId < num; currDocId++)
                {
                    if (!mDocuments.IsUsed(currDocId)) continue;

                    Document *doc = (Document *)mDocuments.GetAddress(currDocId);
                    int cmdId = doc->GetCommandId();

                    const Document::Command *cmd = nullptr;
                    if (cmdId >= 0 && cmdId < mCommandList.GetLength())
                    {
                        if ((mCommandList[cmdId].mCommand.mType != Document::Command::Type::None) &&
                            (mCommandList[cmdId].mTarget == currDocId))
                        {
                            cmd = &mCommandList[cmdId].mCommand;
                        }
                    }

                    if (doc->GetLoadingState() == Document::LoadingState::UnloadingCompleted)
                    {
                        if (cmd != nullptr && cmd->mType == Document::Command::Type::Load)
                        {
                            // Don't free; allow the load command to be processed below.
                            // mSynced is already false on Load().
                        }
                        else
                        {
                            // free fully unloaded documents
                            mDocuments.Free(currDocId);
                            const int lastCommandId = static_cast<int>(mCommandList.GetLength()) - 1;
                            if (cmdId != lastCommandId)
                            {
                                Player::Command &destination = mCommandList[cmdId];
                                Player::Command &source = mCommandList[lastCommandId];
                                destination.mCommand.mStrArg.End();
                                destination.mCommand.mStrArg.InitMove(&source.mCommand.mStrArg);
                                destination.mCommand.mType = source.mCommand.mType;
                                destination.mCommand.mMemoryData = source.mCommand.mMemoryData;
                                destination.mCommand.mMemorySize = source.mCommand.mMemorySize;
                                destination.mCommand.mIntArg = source.mCommand.mIntArg;
                                destination.mCommand.mFileType = source.mCommand.mFileType;
                                destination.mTarget = source.mTarget;

                                if (destination.mTarget >= 0 && mDocuments.IsUsed(destination.mTarget))
                                {
                                    Document *movedDocument = (Document *)mDocuments.GetAddress(destination.mTarget);
                                    movedDocument->SetCommandId(cmdId);
                                }
                            }
                            else
                            {
                                mCommandList[cmdId].mCommand.mStrArg.End();
                            }
                            mCommandList.RemoveAndShift(lastCommandId);
                            mSynced[currDocId] = true;
                            continue;
                        }

                    }


                    // cmd already resolved above

                    // A global hide/show can temporarily mask, rather than replace, the slot.
                    const Document::Command * queuedCommand = cmd;
                    if (needDisable)
                    {
                        cmd = &cmdHide;
                    }
                    if (needEnable)
                    {
                        cmd = &cmdShow;
                    }

                    const bool shouldResetDocumentCommand = cmd != nullptr &&
                        cmdId >= 0 && cmdId < mCommandList.GetLength() &&
                        cmd == &mCommandList[cmdId].mCommand;

                    // update loading process OR animation scenegraph
                    bool docReady = doc->UpdateStateCPU(&mLayerRenderSound, mLayerPaintRender, &mLayerRenderPicture, &mLayerRenderModel, mColorSpace, mPaintRenderingTechnique, mSoundEngine, mLog, mTime, cmd, queuedCommand);
                    if (docReady)
                    {
                        const bool preview = doc->GetTimelinePreviewBoundary() != nullptr;
                        if (preview) doc->GlobalWorkTimelinePreviewAudio(&mLayerRenderSound, mSoundEngine, mLog, doc->GetVolume(), mTime);
                        iGlobalWorkLayer(doc->GetSequence()->GetRoot(), doc->GetVolume(), preview);
                    }
                    anyDocReady |= docReady;

                    // reset the command
                    if (shouldResetDocumentCommand)
                        mCommandList[cmdId].mCommand.mType = Document::Command::Type::None;
                    //mCommandList[cmdId].mTarget = -1;
                }
            }
        }
        mMutex.unlock();

        if (anyDocReady)
        {
            if (mSoundEngine != nullptr)
            {
                trans3d tmp = mViewerInfo.mHeadToWorld;
                tmp.mScale = 1.0;
                mSoundEngine->SetListener(tmp);

            }
        }
    }

    // this is called once per camera
    void Player::MaintainGPU()
    {
        std::lock_guard<std::mutex> lock(mMutex);
        if (mLayerPaintRender != nullptr)
            mLayerPaintRender->AdvanceDrawingRetirement(mRenderer, mLog);
        for (uint64_t i = 0; i < mDocuments.GetMaxLength(); ++i)
        {
            if (!mDocuments.IsUsed(i)) continue;
            Document* doc = (Document*)mDocuments.GetAddress(i);
            doc->UpdateStateGPU(mLayerPaintRender, &mLayerRenderPicture, &mLayerRenderModel, mRenderer, mLog, mColorSpace, &mLayerRenderSound, mSoundEngine);
        }
    }

    void Player::GlobalRender(const trans3d & vr_to_head, const trans3d & world_to_head, const mat4x4 & projection, const StereoMode & stereoMode)
    {
        if (!mEnabled)
        {
            mRenderPerformanceSnapshot.Clear();
            return;
        }

        iTraceUnityGlobalRender("enter");
        //mLog->Printf(LT_MESSAGE, L"GlobalRender(%d)", mFrameState.mFrameID);

        const uint64_t num = mDocuments.GetMaxLength();

        // ---- setup viewer info -----------------------------------------------
        mViewerInfo.mVRToHead = vr_to_head;
        mViewerInfo.mWorldToHead = world_to_head;// *mViewerInfo.mPlayerCamera;
        mViewerInfo.mHeadToWorld = invert(mViewerInfo.mWorldToHead);
        mViewerInfo.mCamPos = (mViewerInfo.mHeadToWorld * vec4d(0.0f, 0.0f, 0.0f, 1.0f)).xyz();
        mViewerInfo.mCamDir = normalize((mViewerInfo.mHeadToWorld * vec4d(0.0f, 0.0f, -1.0f, 0.0f)).xyz());
        mViewerInfo.mProjection = projection;

        //--- upload global info to the GPU --------------------------------------

        if (!iEnvFlagEnabled("IMM_UNITY_SKIP_FRAME_STATE_UPLOAD"))
        {
            iTraceUnityGlobalRender("before-update-frame-state");
            mRenderer->UpdateBuffer(mFrameStateShaderConstans, &mFrameState, 0, sizeof(FrameState));
            iTraceUnityGlobalRender("after-update-frame-state");
        }
        else
        {
            iTraceUnityGlobalRender("skip-update-frame-state");
        }

        //------------------------------------------------------
        // view independant rendering here
        //------------------------------------------------------

        if (!iEnvFlagEnabled("IMM_UNITY_SKIP_SHADER_CONSTANT_ATTACH"))
        {
            mRenderer->AttachShaderConstants(mFrameStateShaderConstans, 0);
            mRenderer->AttachShaderConstants(mLayerStateShaderConstans, 3);
            mRenderer->AttachShaderConstants(mDisplayStateShaderConstans, 4);
            mRenderer->AttachShaderConstants(mPassStateShaderConstans, 5);
            mRenderer->AttachShaderConstants(mGlobalResourcesConstans, 7);
        }
        else
        {
            iTraceUnityGlobalRender("skip-attach-shader-constants");
        }

        if (!iEnvFlagEnabled("IMM_UNITY_SKIP_LAYER_PREPARE_FOR_DISPLAY"))
        {
            iTraceUnityGlobalRender("before-prepare-display");
            mLayerPaintRender->PrepareForDisplay(stereoMode);
            mLayerRenderPicture.PrepareForDisplay(stereoMode);
            mLayerRenderSound.PrepareForDisplay(stereoMode);
            mLayerRenderModel.ReleaseIfUnused(mRenderer, mLog);
            mLayerRenderModel.PrepareForDisplay(stereoMode);
            iTraceUnityGlobalRender("after-prepare-display");
        }
        else
        {
            iTraceUnityGlobalRender("skip-prepare-display");
        }

        mCurrentPerfInfo.numDrawCalls = 0;
        mCurrentPerfInfo.numDrawCallsCulled = 0;
        mCurrentPerfInfo.numTriangles = 0;
        mCurrentPerfInfo.numTrianglesCulled = 0;

        // this block below, which is per camera, takes the data from the scenegraph (which is updated by the animation manager) and
        // uses it to compile the rendering data that will be needed later. This includes doing the frustum culling but also preparing
        // the actual Layer state and matrices in such a way that the rendering of the frame from this point on will not depend on the scene
        // graph anymore. That allows us to run the scenegraph in parallel to the rendering without further mutex protection
        mMutex.lock();
        {
            iTraceUnityGlobalRender("locked");
            bool anyDocReady = false;
            if (!iEnvFlagEnabled("IMM_UNITY_SKIP_DOC_UPDATE_STATE_GPU") && mLayerPaintRender != nullptr)
                mLayerPaintRender->AdvanceDrawingRetirement(mRenderer, mLog);
            for (uint64_t i = 0; i < num; i++)
            {
                if (!mDocuments.IsUsed(i)) continue;
                Document *doc = (Document *)mDocuments.GetAddress(i);

                // update loading process ideally this happens only for the first camera. We need to have a frameID counter for that to detect changes in frameID
                bool needRender = false;
                if (!iEnvFlagEnabled("IMM_UNITY_SKIP_DOC_UPDATE_STATE_GPU"))
                {
                    iTraceUnityGlobalRender("before-update-state-gpu");
                    needRender = doc->UpdateStateGPU(mLayerPaintRender, &mLayerRenderPicture, &mLayerRenderModel, mRenderer, mLog, mColorSpace, &mLayerRenderSound, mSoundEngine);
                    iTraceUnityGlobalRender(needRender ? "after-update-state-gpu-ready" : "after-update-state-gpu-not-ready");
                }
                else
                {
                    iTraceUnityGlobalRender("skip-update-state-gpu");
                }
                anyDocReady |= needRender;

                if (needRender)
                {
                    if (!iEnvFlagEnabled("IMM_UNITY_SKIP_DISPLAY_PRERENDER"))
                    {
                        iTraceUnityGlobalRender("before-display-prerender-layer");
                        Layer * preview = doc->GetTimelinePreviewBoundary();
                        if (preview != nullptr)
                        {
                            for (uint32_t child = 0; child < preview->GetNumChildren(); ++child)
                                iDisplayPreRenderLayer(preview->GetChild(child), doc->GetDocumentToWorld(), 1.0f,
                                    mViewerInfo.mWorldToHead, *doc);
                        }
                        else iDisplayPreRenderLayer(doc->GetSequence()->GetRoot(), doc->GetDocumentToWorld(), 1.0f, mViewerInfo.mWorldToHead, *doc);
                        iTraceUnityGlobalRender("after-display-prerender-layer");
                    }
                    else
                    {
                        iTraceUnityGlobalRender("skip-display-prerender-layer");
                    }

                    if (!iEnvFlagEnabled("IMM_UNITY_SKIP_UNLOAD_NOT_IN_TIMELINE"))
                    {
                        iTraceUnityGlobalRender("before-unload-not-in-timeline");
                        if (doc->GetTimelinePreviewBoundary() == nullptr)
                            iUnloadNotInTimeline(doc->GetSequence()->GetRoot(), mTime);
                        iTraceUnityGlobalRender("after-unload-not-in-timeline");
                    }
                    else
                    {
                        iTraceUnityGlobalRender("skip-unload-not-in-timeline");
                    }
                }
            }

            if (!mAnyDocToRender && anyDocReady)
            {
                // Records from the initial load request to when the first document is marked as ready to render.
                mCurrentPerfInfo.cpuLoadTimeMS = GetLoadTimeInMs();
            }
            mAnyDocToRender = anyDocReady;
        }
        mMutex.unlock();
        iTraceUnityGlobalRender("exit");
        if (!mAnyDocToRender)
            mRenderPerformanceSnapshot.Clear();

        //log->Printf(LT_MESSAGE, L"Global Done!");
    }

    void Player::iGlobalWorkLayer(Layer* la, float masterVolume, bool skipSound)
    {
        const Layer::Type lt = la->GetType();

        if (lt == Layer::Type::Group)
        {
            const int num = la->GetNumChildren();
            for (int i = 0; i < num; i++)
            {
                Layer* lc = la->GetChild(i);
                iGlobalWorkLayer(lc, masterVolume, skipSound);
            }
            return;
        }

        // we need to process sounds no matter what (so we can stop them)
        // that includes groups that may contain sounds, so we can only
        // early exit after parsing groups
        if (lt == Layer::Type::Sound && skipSound) return;
        if (lt != Layer::Type::Sound && !la->GetVisible()) return;

        LayerRenderer *lr = nullptr;
        if (lt == Layer::Type::Paint)   lr = mLayerPaintRender;
        else if (lt == Layer::Type::Picture) lr = &mLayerRenderPicture;
        else if (lt == Layer::Type::Sound)   lr = &mLayerRenderSound;

        if (lr != nullptr) lr->GlobalWork(mRenderer, mSoundEngine, mLog, la, masterVolume);
    }

    static mat4x4d gl2dx(const mat4x4d & mat)
    {
        return mat4x4d(mat[0], mat[1], mat[2], mat[3],
            mat[4], -mat[5], mat[6], mat[7],
            mat[8], mat[9], -0.5*(1.0 + mat[10]), -0.5*mat[11],
            mat[12], mat[13], mat[14], mat[15]);
    }

    static mat4x4d dx2gl(const mat4x4d & mat)
    {
        // Convert clip depth z in [0,w] to [-w,w] for frustum extraction.
        // Applying z' = 2*z - w to the entire row also handles orthographic,
        // asymmetric and reversed-Z projections; no perspective coefficients are assumed.
        return mat4x4d(mat[0], mat[1], mat[2], mat[3],
            mat[4], mat[5], mat[6], mat[7],
            2.0*mat[8] - mat[12], 2.0*mat[9] - mat[13],
            2.0*mat[10] - mat[14], 2.0*mat[11] - mat[15],
            mat[12], mat[13], mat[14], mat[15]);
    }

    void Player::iDisplayPreRenderLayer(Layer* la, const trans3d & parentToWorld, float parentOpacity, const trans3d & worldToViewer, const Document &document)
    {
        if (!la->GetVisible())
            return;


        if (!la->GetPotentiallyVisible())
        {
            return;
        }

        const trans3d layerToWorld = parentToWorld * la->GetTransform();

        const float laOpacity = parentOpacity * la->GetOpacity();

        if (laOpacity == 0.0f)
        {
            return;
        }
        const Layer::Type lt = la->GetType();

        trans3d layerToViewer = worldToViewer * layerToWorld;

        // we need to do this here so frustum culling is correct with viewer locked images
        if (lt == Layer::Type::Picture)
        {
            LayerPicture * lp = (LayerPicture*) la->GetImplementation();
            if (document.GetSuppress360Backdrops() && lp->GetType() != LayerPicture::Image2D)
                return;
            if (lp->GetIsViewerLocked())
            {
                // layer transform is in VR space
                layerToViewer = mViewerInfo.mVRToHead * la->GetTransform();
                if (lp->GetType() != LayerPicture::Image2D)
                {
                    // 360 snap to viewer / origin
                    layerToViewer.mTranslation = vec3d(0.0);
                }
            }
        }

        // TODO: do group frustum culling here to skip whole sections of the scenegraph

        //const frustum3d dfrus = frustum3d( f2d(mViewerInfo.mProjection) * layerToViewer);

        mat4x4d tmp = f2d(mViewerInfo.mProjection);
        // Frustum extraction expects symmetric clip depth, independent of the drawing API.
        if (mProjectionMatricesMode==ClipSpaceDepth::FromZeroToOne) tmp = dx2gl(tmp);
        const frustum3d dfrus = frustum3d(tmp * toMatrix(layerToViewer));

        const frustum3 frus = d2f(dfrus); // note the conversion to float _once_ we are in viewer space

        LayerRenderer *lr = nullptr;

        if (lt == Layer::Type::Group)
        {
            const int num = la->GetNumChildren();
            for (int i = 0; i < num; i++)
            {
                Layer* lc = la->GetChild(i);
                iDisplayPreRenderLayer(lc, layerToWorld, laOpacity, worldToViewer, document);
            }
            return;
        }
        else if (lt == Layer::Type::Paint)
        {
            lr = mLayerPaintRender;
#if defined(ANDROID)
            if (mLayerPaintRender) mLayerPaintRender->SetEditorViewFade(document.EditorViewFade());
#endif
        }
        else if (lt == Layer::Type::Picture) { lr = &mLayerRenderPicture; }
        else if (lt == Layer::Type::Sound) { lr = &mLayerRenderSound; }
        else if (lt == Layer::Type::Model)
        {
            if (!document.LoadsModels() || !la->GetLoaded() || mModelInitFailed) return;
            // Only the render thread creates GPU resources, including for live imports.
            if (!mLayerRenderModel.Ready() && !mLayerRenderModel.Init(mRenderer, mLog, mColorSpace, mModelFrontIsCCW))
            {
                mModelInitFailed = true;
                mLog->Printf(LT_ERROR, L"Model rendering unavailable. Continuing without models.");
                return;
            }
            mLayerRenderModel.PrepareForDocument(document.UseModelStyles());
            lr = &mLayerRenderModel;
        }

        if (lr == nullptr) return;

        lr->SetOrthographicProjection(mViewerInfo.mProjection[12] == 0.0f && mViewerInfo.mProjection[13] == 0.0f && mViewerInfo.mProjection[14] == 0.0f);
        lr->DisplayPreRender(mRenderer, mSoundEngine, mLog, la, frus, layerToViewer, laOpacity);

#if defined(ANDROID)
        //lr->SetDebugRenderMode(mDebugRenderMode);

        mCurrentPerfInfo.numDrawCallsCulled += lr->GetDrawCallInfo().numDrawCallsCulled;
        mCurrentPerfInfo.numTrianglesCulled += lr->GetDrawCallInfo().numTrianglesCulled;
#endif
    }

    void Player::iUnloadNotInTimeline(Layer * root, piTick now)
    {
        if (!root->GetPlaying()) return;
        piTick rootTime = now - root->GetStartTime();

        auto checkUsage = [this, &rootTime](Layer* layer, int level, int child, bool instance) -> bool
        {
            if (!layer->GetLoaded()) return true;

            bool visible = false;
            piTick offset = piTick(0);
            layer->GetLocalTimeOffsetAndVisiblity(rootTime, &offset, &visible);

            if (layer->GetType() == Layer::Type::Paint)
            {
                LayerPaint* lp = (LayerPaint*)layer->GetImplementation();
                const unsigned int numDrawings = lp->GetNumDrawings();
                const Drawing* currentDrawing = lp->GetCurrentDrawing();
                for (unsigned int i = 0; i < numDrawings; i++)
                {
                    Drawing* dr = lp->GetDrawing(i);
                    if ( ((dr != currentDrawing) || (!visible) ) && dr->GetGpuId() != -1)
                        mLayerPaintRender->UnloadInGPU(mRenderer, mSoundEngine, mLog, layer, i);
                }

            }
            else if (layer->GetType() == Layer::Type::Picture)
            {
                if (!visible)
                    mLayerRenderPicture.UnloadInGPU(mRenderer, mSoundEngine, mLog, layer);
            }
            return true;
        };

        root->Recurse(checkUsage, 0, 0, false, false, false, false, false);
    }

    mat4x4 Player::iConvertProjectionMatrix( const mat4x4 & mat)
    {
        if (mClipDepthMode == ClipSpaceDepth::FromZeroToOne && mProjectionMatricesMode == ClipSpaceDepth::FromNegativeOneToOne)
        {
            // if a DX host is using OpenGL style matrices (the case when the ImmPlayer host is in DX mode)
            static const mat4x4 kk = mat4x4(
                1.0f, 0.0f, 0.0f, 0.0f,
                0.0f, 1.0f, 0.0f, 0.0f,
                0.0f, 0.0f, 0.5f, 0.5f,
                0.0f, 0.0f, 0.0f, 1.0f);
            return kk * mat;
        }
        else if (mClipDepthMode == ClipSpaceDepth::FromNegativeOneToOne && mProjectionMatricesMode == ClipSpaceDepth::FromZeroToOne)
        {
            // could happen if a OpenGL host is using DX-style projection matrices for their maths
            piAssert(false);// not implemented yet
        }
        else
        {
            // nothing to do, host's expceted projection to clip space matches the projectio matrices format
        }

        return mat;
    }

    void Player::PopulateDisplayRenderPerfInfo()
    {
        LayerRenderer::DrawCallInfo paintInfo = mLayerPaintRender->GetDrawCallInfo();
        LayerRenderer::DrawCallInfo pictureInfo = mLayerRenderPicture.GetDrawCallInfo();
        LayerRenderer::DrawCallInfo modelInfo = mLayerRenderModel.GetDrawCallInfo();

        const int totalDrawCalls = paintInfo.numDrawCalls + pictureInfo.numDrawCalls + modelInfo.numDrawCalls;
        const int totalTriangles = paintInfo.numTriangles + pictureInfo.numTriangles + modelInfo.numTriangles;

        mCurrentPerfInfo.numDrawCalls = totalDrawCalls;
        mCurrentPerfInfo.numPaintDrawCalls = paintInfo.numDrawCalls;
        mCurrentPerfInfo.numPictureDrawCalls = pictureInfo.numDrawCalls;
        mCurrentPerfInfo.numPicture2DDrawCalls = pictureInfo.numPicture2DDrawCalls;
        mCurrentPerfInfo.numPicture360DrawCalls = pictureInfo.numPicture360DrawCalls;
        mCurrentPerfInfo.numPicture360EquirectDrawCalls = pictureInfo.numPicture360EquirectDrawCalls;
        mCurrentPerfInfo.numPicture360CubemapDrawCalls = pictureInfo.numPicture360CubemapDrawCalls;
        mCurrentPerfInfo.numModelDrawCalls = modelInfo.numDrawCalls;
        mCurrentPerfInfo.numTriangles = totalTriangles;
        mCurrentPerfInfo.validationTimeFrame = mValidationTimeFrame;

#if defined(RENDER_BUDGET) || defined(MEASURE_GPU_TIME)
        if (mEnablePerformanceMeasurement && mMicrosecondsLastFrame > 0)
        {
            mCurrentPerfInfo.totalGPUTimeAcrossFrames += mMicrosecondsLastFrame;
            ++mCurrentPerfInfo.numFramesMeasured;

            const int numFramesToAverage = 20;
            // Write out an average GPU time every |numFramesToAverage| frames so the value doesn't constantly fluctuate in UI.
            if (mCurrentPerfInfo.numFramesMeasured % numFramesToAverage == 0)
            {
                mCurrentPerfInfo.gpuTimeAverageMs =
                        mCurrentPerfInfo.totalGPUTimeAcrossFrames / (numFramesToAverage * 1000);
                mCurrentPerfInfo.numFramesMeasured = 0;
                mCurrentPerfInfo.totalGPUTimeAcrossFrames = 0;
            }
        }
#endif
        // Publish only complete numeric results. GlobalRender's working resets
        // and draw accumulation must never be exposed to another thread.
        RenderPerformanceSnapshot snapshot;
        snapshot.cpuLoadTimeMS = mCurrentPerfInfo.cpuLoadTimeMS;
        snapshot.numDrawCalls = mCurrentPerfInfo.numDrawCalls;
        snapshot.numDrawCallsCulled = mCurrentPerfInfo.numDrawCallsCulled;
        snapshot.numPaintDrawCalls = mCurrentPerfInfo.numPaintDrawCalls;
        snapshot.numPictureDrawCalls = mCurrentPerfInfo.numPictureDrawCalls;
        snapshot.numPicture2DDrawCalls = mCurrentPerfInfo.numPicture2DDrawCalls;
        snapshot.numPicture360DrawCalls = mCurrentPerfInfo.numPicture360DrawCalls;
        snapshot.numPicture360EquirectDrawCalls = mCurrentPerfInfo.numPicture360EquirectDrawCalls;
        snapshot.numPicture360CubemapDrawCalls = mCurrentPerfInfo.numPicture360CubemapDrawCalls;
        snapshot.numModelDrawCalls = mCurrentPerfInfo.numModelDrawCalls;
        snapshot.numTriangles = mCurrentPerfInfo.numTriangles;
        snapshot.numTrianglesCulled = mCurrentPerfInfo.numTrianglesCulled;
        snapshot.validationTimeFrame = mCurrentPerfInfo.validationTimeFrame;
        snapshot.gpuTimeAverageMs = mCurrentPerfInfo.gpuTimeAverageMs;
        mRenderPerformanceSnapshot.Publish(snapshot);
    }

    //-----------------------------------------------------------------------------------------------------------------
    void Player::RenderMono(const ivec2 & pixelResolutionIncludingSupersampling, int eyeIndex)
    {
        if (!mEnabled) return;
        if (!mAnyDocToRender) return;

        #if defined(RENDER_BUDGET) || defined(MEASURE_GPU_TIME)
        if (mEnablePerformanceMeasurement)
            mRenderer->StartPerformanceMeasure();
        #endif

        mRenderer->AttachShaderConstants(mFrameStateShaderConstans, 0);
        mRenderer->AttachShaderConstants(mLayerStateShaderConstans, 3);
        mRenderer->AttachShaderConstants(mDisplayStateShaderConstans, 4);
        mRenderer->AttachShaderConstants(mPassStateShaderConstans, 5);
        mRenderer->AttachShaderConstants(mGlobalResourcesConstans, 7);

        //mLog->Printf(LT_MESSAGE, L"RenderMono(%d)", mFrame);

        mDisplayRenderState.mEye[0].mViewerToEye_Prj = iConvertProjectionMatrix(mViewerInfo.mProjection);
        mDisplayRenderState.mEye[1].mViewerToEye_Prj = iConvertProjectionMatrix(mViewerInfo.mProjection);
        mDisplayRenderState.mResolution = vec2(float(pixelResolutionIncludingSupersampling.x), float(pixelResolutionIncludingSupersampling.y));
        mDisplayRenderState.mEyeIndex = eyeIndex;

        mRenderer->UpdateBuffer(mDisplayStateShaderConstans, &mDisplayRenderState, 0, sizeof(DisplayRenderState));

        //mPassState.mID = 0;
        //mRenderer->UpdateBuffer(mPassStateShaderConstans, &mPassState, 0, sizeof(PassState));

        //log->Printf(LT_MESSAGE, L"DISPLAY:"); for (int i = 0; i<4; i++) log->Printf(LT_MESSAGE, L"%f %f %f %f", mDisplayRenderState.mEye[0].mMatrix_CamPrj[4 * i + 0], mDisplayRenderState.mEye[0].mMatrix_CamPrj[4 * i + 1], mDisplayRenderState.mEye[0].mMatrix_CamPrj[4 * i + 2], mDisplayRenderState.mEye[0].mMatrix_CamPrj[4 * i + 3]);

        if (mRenderer->GetAPI() == piRenderer::API::GL || mRenderer->GetAPI() == piRenderer::API::GLES)
        {
            mRenderer->SetWriteMask(true, false, false, false, true);
            mRenderer->SetShadingSamples(1);
            mRenderer->SetState(piSTATE_VIEWPORT_FLIPY, false);
            mRenderer->SetState(piSTATE_BLEND, false);
            mRenderer->SetState(piSTATE_DEPTH_TEST, true);
            mRenderer->SetState(piSTATE_DEPTH_CLAMP, true);
            mRenderer->SetState(piSTATE_FRONT_FACE, true);
            mRenderer->SetState(piSTATE_CULL_FACE, true);
#if CUSTOM_ALPHA_TO_COVERAGE!=1
            mRenderer->SetState(piSTATE_ALPHA_TO_COVERAGE, mRenderer->GetAPI() == piRenderer::API::GLES);
#endif
            mRenderer->SetState(piSTATE_DEPTH_TEST, true);
        }
        else
        {
            mRenderer->SetWriteMask(true, false, false, false, true);
            mRenderer->SetState(piSTATE_DEPTH_TEST, true);
            // The standalone Metal resolve pass disables dynamic culling for
            // its full-screen quad. Restore it before applying the paint
            // raster states on the following frame.
            mRenderer->SetState(piSTATE_CULL_FACE, true);
            mRenderer->SetDepthState(mDepthState);
            mRenderer->SetRasterState(mRasterState);
            mRenderer->SetBlendState(mBlendState);
        }

        const bool skipPaint = iEnvFlagEnabled("IMM_RENDER_SKIP_PAINT");
        const bool skipPicture = iEnvFlagEnabled("IMM_RENDER_SKIP_PICTURE");
        const bool skipSound = iEnvFlagEnabled("IMM_RENDER_SKIP_SOUND");
        const bool skipModel = !mLayerRenderModel.HasVisibleLayers() || iEnvFlagEnabled("IMM_RENDER_SKIP_MODEL");

        if (mRenderer->GetAPI() == piRenderer::API::Vulkan)
        {
            if (mRenderer->UsesExternalHostDepth())
            {
                // When Unity supplies the host depth buffer, keep the normal
                // IMM ordering: paint writes depth, then the 360 picture draws
                // as the far background and depth testing keeps it behind paint.
                if (!skipPaint) mLayerPaintRender->DisplayRender(mRenderer, mLog, mLayerStateShaderConstans, mDeltaCap);
                if (!skipPicture) mLayerRenderPicture.DisplayRender(mRenderer, mLog, mLayerStateShaderConstans, mDeltaCap);
            }
            else
            {
                // Without usable host depth, draw the authored 360 picture as
                // a color background before paint. In Unity host render passes,
                // keep depth disabled for both passes so overlay composition
                // does not read or write Unity's depth attachment.
                const bool hostOverlayWithoutDepth = mRenderer->IsExternalHostFrame();
                if (hostOverlayWithoutDepth)
                {
                    mRenderer->SetDepthState(mBackgroundDepthState);
                    mRenderer->SetWriteMask(true, false, false, false, false);
                }
                if (!skipPicture)
                {
                    if (!hostOverlayWithoutDepth)
                    {
                        mRenderer->SetDepthState(mBackgroundDepthState);
                        mRenderer->SetWriteMask(true, false, false, false, false);
                    }
                    mLayerRenderPicture.DisplayRender(mRenderer, mLog, mLayerStateShaderConstans, mDeltaCap);
                    if (!hostOverlayWithoutDepth)
                    {
                        mRenderer->SetDepthState(mDepthState);
                        mRenderer->SetWriteMask(true, false, false, false, true);
                    }
                }
                if (!skipPaint) mLayerPaintRender->DisplayRender(mRenderer, mLog, mLayerStateShaderConstans, mDeltaCap);
                if (hostOverlayWithoutDepth)
                {
                    mRenderer->SetDepthState(mDepthState);
                    mRenderer->SetWriteMask(true, false, false, false, true);
                }
            }
        }
        else
        {
            if (!skipPaint) mLayerPaintRender->DisplayRender(mRenderer, mLog, mLayerStateShaderConstans, mDeltaCap);
            if (!skipPicture) mLayerRenderPicture.DisplayRender(mRenderer, mLog, mLayerStateShaderConstans, mDeltaCap);
        }
        if (!skipSound) mLayerRenderSound.DisplayRender(mRenderer, mLog, mLayerStateShaderConstans, mDeltaCap);
        if (!skipModel) mLayerRenderModel.DisplayRender(mRenderer, mLog, mLayerStateShaderConstans, mDeltaCap);

        if (mRenderer->GetAPI() == piRenderer::API::GL || mRenderer->GetAPI() == piRenderer::API::GLES)
        {
            mRenderer->SetState(piSTATE_BLEND, false);
            mRenderer->SetState(piSTATE_DEPTH_TEST, true);
        }

        PopulateDisplayRenderPerfInfo();

        #if defined(RENDER_BUDGET) || defined(MEASURE_GPU_TIME)
        if (mEnablePerformanceMeasurement)
        {
            mRenderer->EndPerformanceMeasure();
            mMicrosecondsLastFrame = static_cast<uint32_t>(mRenderer->GetPerformanceMeasure() /
                                                           1000ULL);
        }
        #endif
    }

    void Player::RenderStereoMultiPass(const ivec2 & pixelResolutionIncludingSupersampling, int eyeID, const mat4x4d & head_to_eye, const mat4x4 & projection)
    {
        if (!mEnabled) return;
        if (!mAnyDocToRender) return;

        #if defined(RENDER_BUDGET) || defined(MEASURE_GPU_TIME)
        if (mEnablePerformanceMeasurement)
            mRenderer->StartPerformanceMeasure();
        #endif

        mRenderer->AttachShaderConstants(mFrameStateShaderConstans, 0);
        mRenderer->AttachShaderConstants(mLayerStateShaderConstans, 3);
        mRenderer->AttachShaderConstants(mDisplayStateShaderConstans, 4);
        mRenderer->AttachShaderConstants(mPassStateShaderConstans, 5);
        mRenderer->AttachShaderConstants(mGlobalResourcesConstans, 7);


        // Multipass renders one eye per call, so both slots carry the CURRENT
        // eye's matrix: the paint shader indexes mEye[pass.mID] (never written
        // for eye 1 when only slot 0 was updated - right eye lost all strokes
        // on Vulkan), while the Vulkan picture shaders read a pinned mEye[0].
        mDisplayRenderState.mEye[0].mViewerToEye_Prj = iConvertProjectionMatrix(projection) * d2f(head_to_eye);
        mDisplayRenderState.mEye[1].mViewerToEye_Prj = mDisplayRenderState.mEye[0].mViewerToEye_Prj;
        mDisplayRenderState.mResolution = vec2(float(pixelResolutionIncludingSupersampling.x), float(pixelResolutionIncludingSupersampling.y));
        mDisplayRenderState.mEyeIndex = eyeID;

        mRenderer->UpdateBuffer(mDisplayStateShaderConstans, &mDisplayRenderState, 0, sizeof(mDisplayRenderState));

        mPassState.mID = eyeID;
        mRenderer->UpdateBuffer(mPassStateShaderConstans, &mPassState, 0, sizeof(PassState));

        //=======================================================================================================
        // render
        //=======================================================================================================

        if (mRenderer->GetAPI() == piRenderer::API::GL || mRenderer->GetAPI() == piRenderer::API::GLES)
        {
            mRenderer->SetWriteMask(true, false, false, false, true);
            mRenderer->SetShadingSamples(1);
            mRenderer->SetState(piSTATE_VIEWPORT_FLIPY, false);
            mRenderer->SetState(piSTATE_BLEND, false);
            mRenderer->SetState(piSTATE_DEPTH_TEST, true);
            mRenderer->SetState(piSTATE_DEPTH_CLAMP, true);
            mRenderer->SetState(piSTATE_FRONT_FACE, true);
            mRenderer->SetState(piSTATE_CULL_FACE, true);
#if CUSTOM_ALPHA_TO_COVERAGE!=1
            mRenderer->SetState(piSTATE_ALPHA_TO_COVERAGE, mRenderer->GetAPI() == piRenderer::API::GLES);
#endif
            mRenderer->SetWriteMask(true, false, false, false, true);
        }
        else
        {
            mRenderer->SetState(piSTATE_CULL_FACE, true);
            mRenderer->SetDepthState(mDepthState);
            mRenderer->SetRasterState(mRasterState);
            mRenderer->SetBlendState(mBlendState);
        }

        const bool skipPaint = iEnvFlagEnabled("IMM_RENDER_SKIP_PAINT");
        const bool skipPicture = iEnvFlagEnabled("IMM_RENDER_SKIP_PICTURE");
        const bool skipSound = iEnvFlagEnabled("IMM_RENDER_SKIP_SOUND");
        const bool skipModel = !mLayerRenderModel.HasVisibleLayers() || iEnvFlagEnabled("IMM_RENDER_SKIP_MODEL");
        const bool isGles = mRenderer->GetAPI() == piRenderer::API::GLES;
        const bool renderPictureBeforePaint = mRenderer->GetAPI() == piRenderer::API::Vulkan ||
                                              isGles;
        const bool renderPictureColorOnly = isGles;

        if (renderPictureBeforePaint)
        {
            // Unity Android OpenXR/GLES renders the authored 360 picture layer
            // as the scene background. Drawing it after paint hides otherwise
            // valid paint draw calls in the headset, which made validation show
            // only the background despite nonzero paintDrawCalls. Keep GLES on
            // the same background-first path as Vulkan so foreground paint is
            // composed over the sky dome.
            if (!skipPicture)
            {
                if (renderPictureColorOnly)
                {
                    // On Unity Android OpenXR/GLES the 360 picture layer is an
                    // infinite background. Letting that pass test/write depth can
                    // reject all subsequent paint even though paint draw calls are
                    // still issued. Render the background as color-only, then put
                    // depth back for paint/model geometry. If 2D picture depth is
                    // needed on this path later, split 360 and 2D picture passes
                    // rather than removing this state reset.
                    mRenderer->SetState(piSTATE_DEPTH_TEST, false);
                    mRenderer->SetWriteMask(true, false, false, false, false);
                }
                mLayerRenderPicture.DisplayRender(mRenderer, mLog, mLayerStateShaderConstans, mDeltaCap);
                if (renderPictureColorOnly)
                {
                    mRenderer->SetWriteMask(true, false, false, false, true);
                    mRenderer->SetState(piSTATE_DEPTH_TEST, true);
                    mRenderer->Clear(nullptr, nullptr, nullptr, nullptr, true);
                }
            }
            if (isGles)
            {
                // Unity/OpenXR and the background pass both share this GLES
                // context with IMM. Reassert the full paint boundary state here
                // so opaque paint writes depth consistently on Adreno. IMM uses
                // shader-written gl_SampleMask for alpha coverage
                // (CUSTOM_ALPHA_TO_COVERAGE==1), so hardware alpha-to-coverage
                // must stay disabled or opaque/depth behavior can depend on
                // ambient Unity XR state.
                mRenderer->SetWriteMask(true, false, false, false, true);
                mRenderer->SetState(piSTATE_BLEND, false);
                mRenderer->SetState(piSTATE_ALPHA_TO_COVERAGE, false);
                mRenderer->SetState(piSTATE_DEPTH_TEST, true);
                mRenderer->SetState(piSTATE_DEPTH_CLAMP, true);
                mRenderer->SetState(piSTATE_FRONT_FACE, true);
                mRenderer->SetState(piSTATE_CULL_FACE, true);
            }
            if (!skipPaint) mLayerPaintRender->DisplayRender(mRenderer, mLog, mLayerStateShaderConstans, mDeltaCap);
        }
        else
        {
            if (!skipPaint) mLayerPaintRender->DisplayRender(mRenderer, mLog, mLayerStateShaderConstans, mDeltaCap);
            if (!skipPicture) mLayerRenderPicture.DisplayRender(mRenderer, mLog, mLayerStateShaderConstans, mDeltaCap);
        }
        if (!skipSound) mLayerRenderSound.DisplayRender(mRenderer, mLog, mLayerStateShaderConstans, mDeltaCap);
        if (!skipModel) mLayerRenderModel.DisplayRender(mRenderer, mLog, mLayerStateShaderConstans, mDeltaCap);

        if (mRenderer->GetAPI() == piRenderer::API::GL || mRenderer->GetAPI() == piRenderer::API::GLES)
        {
            mRenderer->SetState(piSTATE_BLEND, false);
            mRenderer->SetState(piSTATE_DEPTH_TEST, true);
        }

        #if defined(RENDER_BUDGET) || defined(MEASURE_GPU_TIME)
        if (mEnablePerformanceMeasurement)
        {
            mRenderer->EndPerformanceMeasure();
            mMicrosecondsLastFrame = static_cast<uint32_t>(mRenderer->GetPerformanceMeasure() /
                                                           1000ULL);
        }
        #endif

        PopulateDisplayRenderPerfInfo();
    }

    void Player::RenderStereoSinglePass(const ivec2 & pixelResolutionIncludingSupersampling, const mat4x4d & head_to_lEye, const mat4x4 & lProjection, const mat4x4d & head_to_rEye, const mat4x4 & rProjection)
    {
        if (!mEnabled) return;
        if (!mAnyDocToRender) return;

        #if defined(RENDER_BUDGET) || defined(MEASURE_GPU_TIME)
        if (mEnablePerformanceMeasurement)
            mRenderer->StartPerformanceMeasure();
        #endif

        mRenderer->AttachShaderConstants(mFrameStateShaderConstans, 0);
        mRenderer->AttachShaderConstants(mLayerStateShaderConstans, 3);
        mRenderer->AttachShaderConstants(mDisplayStateShaderConstans, 4);
        mRenderer->AttachShaderConstants(mPassStateShaderConstans, 5);
        mRenderer->AttachShaderConstants(mGlobalResourcesConstans, 7);

        mDisplayRenderState.mEye[0].mViewerToEye_Prj = iConvertProjectionMatrix(lProjection) * d2f(head_to_lEye);
        mDisplayRenderState.mEye[1].mViewerToEye_Prj = iConvertProjectionMatrix(rProjection) * d2f(head_to_rEye);
        mDisplayRenderState.mResolution = vec2(float(pixelResolutionIncludingSupersampling.x), float(pixelResolutionIncludingSupersampling.y));

        mRenderer->UpdateBuffer(mDisplayStateShaderConstans, &mDisplayRenderState, 0, sizeof(mDisplayRenderState));

        //=======================================================================================================
        // render
        //=======================================================================================================

        if (mRenderer->GetAPI() == piRenderer::API::GL || mRenderer->GetAPI() == piRenderer::API::GLES)
        {
            mRenderer->SetWriteMask(true, false, false, false, true);
            mRenderer->SetShadingSamples(1);
            mRenderer->SetState(piSTATE_VIEWPORT_FLIPY, false);
            mRenderer->SetState(piSTATE_BLEND, false);
            mRenderer->SetState(piSTATE_DEPTH_TEST, true);
            mRenderer->SetState(piSTATE_DEPTH_CLAMP, true);
            mRenderer->SetState(piSTATE_FRONT_FACE, true);
            mRenderer->SetState(piSTATE_CULL_FACE, true);
#if CUSTOM_ALPHA_TO_COVERAGE!=1
            mRenderer->SetState(piSTATE_ALPHA_TO_COVERAGE, mRenderer->GetAPI() == piRenderer::API::GLES);
#endif
        }
        else
        {
            mRenderer->SetState(piSTATE_CULL_FACE, true);
            mRenderer->SetDepthState(mDepthState);
            mRenderer->SetRasterState(mRasterState);
            mRenderer->SetBlendState(mBlendState);
        }

        if (mRenderer->GetAPI() == piRenderer::API::Vulkan)
        {
            mLayerRenderPicture.DisplayRender(mRenderer, mLog, mLayerStateShaderConstans, mDeltaCap);
            mLayerPaintRender->DisplayRender(mRenderer, mLog, mLayerStateShaderConstans, mDeltaCap);
        }
        else
        {
            mLayerPaintRender->DisplayRender(mRenderer, mLog, mLayerStateShaderConstans, mDeltaCap);
            mLayerRenderPicture.DisplayRender(mRenderer, mLog, mLayerStateShaderConstans, mDeltaCap);
        }
        mLayerRenderSound.DisplayRender(mRenderer, mLog, mLayerStateShaderConstans, mDeltaCap);
        if (mLayerRenderModel.HasVisibleLayers()) mLayerRenderModel.DisplayRender(mRenderer, mLog, mLayerStateShaderConstans, mDeltaCap);

        if (mRenderer->GetAPI() == piRenderer::API::GL || mRenderer->GetAPI() == piRenderer::API::GLES)
        {
            mRenderer->SetState(piSTATE_BLEND, false);
            mRenderer->SetState(piSTATE_DEPTH_TEST, true);
        }

        #if defined(RENDER_BUDGET) || defined(MEASURE_GPU_TIME)
        if (mEnablePerformanceMeasurement)
        {
            mRenderer->EndPerformanceMeasure();
            mMicrosecondsLastFrame = static_cast<uint32_t>(mRenderer->GetPerformanceMeasure() /
                                                           1000ULL);
        }
        #endif

        PopulateDisplayRenderPerfInfo();
    }

    int Player::Load(const wchar_t* name, const LoadOptions & options)
    {
        if (piwstrlen(name) == 0)
            return -1;
        const wchar_t* ext = piFileName_GetExtension(name);
        if (piwstrcmp(ext, L".imm") != 0)
            return -1;

        mCPULoadStartTimeMS = std::chrono::system_clock::now();

        //mCommand.mArguments.CopyW(name);

        uint64_t id;
        bool isNew;
        Document *doc = (Document *)mDocuments.Alloc(&isNew, &id, true);
        if (!doc)
            return -1;

        new (doc) Document();

        if (!doc->Init(name, static_cast<uint32_t>(id), options) )
            return -1;

        int cmdId = static_cast<int>(mCommandList.GetLength());
        Player::Command* newCommand = mCommandList.New(1, false);
        newCommand->mTarget = static_cast<int>(id);
        newCommand->mCommand.mType = Document::Command::Type::Load;

        newCommand->mCommand.mFileType = Document::ImportType::IMM_disk;
        if (!newCommand->mCommand.mStrArg.InitCopyW(name)) return -1;
        mSynced[id] = false;
        doc->SetCommandId(cmdId);
        return static_cast<int>(id);
    }

    int Player::Load(const uint8_t* data, uint64_t size, const wchar_t* name, const LoadOptions & options)
    {
        if (data == nullptr || size == 0 || name == nullptr || piwstrlen(name) == 0)
            return -1;

        return iQueueLoad(data, size, name, options, nullptr);
    }

    int Player::LoadPaint(std::unique_ptr<Document::PaintLayout> layout)
    {
        if (!layout || !layout->frameRate || 12600 % layout->frameRate || layout->nodes.empty() ||
            layout->nodes[0].type != Layer::Type::Group) return -1;
        for (size_t i = 0; i < layout->nodes.size(); ++i)
        {
            const auto &node = layout->nodes[i];
            if (i && (node.parent >= i || layout->nodes[node.parent].type != Layer::Type::Group)) return -1;
            if (node.type != Layer::Type::Paint) continue;
            if (!node.drawingCount || node.drawingCount > INT32_MAX ||
                node.frames.empty() || node.frames.size() > INT32_MAX || node.paintRepeats > INT32_MAX) return -1;
            for (const auto frame : node.frames)
                if (frame >= node.drawingCount) return -1;
        }
        return iQueueLoad(nullptr, 0, L"Quill.json", {true, false, true}, std::move(layout));
    }

    int Player::iQueueLoad(const uint8_t* data, uint64_t size, const wchar_t* name, const LoadOptions & options,
        std::unique_ptr<Document::PaintLayout> layout)
    {
        mCPULoadStartTimeMS = std::chrono::system_clock::now();

        uint64_t id;
        bool isNew;
        Document *doc = (Document *)mDocuments.Alloc(&isNew, &id, true);
        if (!doc)
            return -1;

        new (doc) Document();

        if (!doc->Init(name, static_cast<uint32_t>(id), options))
        {
            mDocuments.Free(id);
            return -1;
        }
        int cmdId = static_cast<int>(mCommandList.GetLength());
        Player::Command* newCommand = mCommandList.New(1, false);
        if (newCommand == nullptr)
        {
            doc->End();
            mDocuments.Free(id);
            return -1;
        }
        if (!newCommand->mCommand.mStrArg.InitCopyW(name))
        {
            newCommand->mCommand.mStrArg.End();
            mCommandList.RemoveAndShift(cmdId);
            doc->End();
            mDocuments.Free(id);
            return -1;
        }
        newCommand->mTarget = static_cast<int>(id);
        newCommand->mCommand.mType = Document::Command::Type::Load;
        newCommand->mCommand.mMemoryData = data;
        newCommand->mCommand.mMemorySize = size;
        newCommand->mCommand.mFileType = layout ? Document::ImportType::EditablePaint : Document::ImportType::IMM_memory;
        if (layout) doc->SetInitialPaint(std::move(layout));
        mSynced[id] = false;
        doc->SetCommandId(cmdId);
        return static_cast<int>(id);
    }

    bool Player::IsDocumentActive(int id) const
    {
        return id >= 0 &&
               static_cast<uint64_t>(id) < mDocuments.GetMaxLength() &&
               mDocuments.IsUsed(id);
    }

    void Player::Unload(int id)
    {
        Document *doc = (Document *)mDocuments.GetAddress(id);
        if (!doc)
        {
            if (mLog) mLog->Printf(LT_ERROR, L"%ls Unload null doc id=%d", kNullDocLogPrefix, id);
            return;
        }

        mLog->Printf(LT_MESSAGE, L"Unload(%d) received", id);
        int cmdId = doc->GetCommandId();
        mCommandList[cmdId].mCommand.mType = Document::Command::Type::Unload;
        mCommandList[cmdId].mTarget = id;
        mSynced[id] = false;

    }

    void Player::UnloadAll()
    {
        for (int i = 0; i < mDocuments.GetMaxLength(); i++)
        {
            if (!mDocuments.IsUsed(i)) continue;
            Document *doc = (Document *)mDocuments.GetAddress(i);
            if (!doc) continue;
            int cmdId = doc->GetCommandId();
            mCommandList[cmdId].mCommand.mType = Document::Command::Type::Unload;
            mCommandList[cmdId].mTarget = i;
            mSynced[i] = false;
        }
    }

    void Player::UnloadAllSync()
    {
        const uint64_t numDocs = mDocuments.GetMaxLength();
        int numUsed = 0;

        for (int i = 0; i < numDocs; i++)
        {
            if (!mDocuments.IsUsed(i)) continue;
            numUsed++;
            Document *doc = (Document *)mDocuments.GetAddress(i);
            if (!doc) continue;
            int cmdId = doc->GetCommandId();
            mCommandList[cmdId].mCommand.mType = Document::Command::Type::Unload;
            mCommandList[cmdId].mTarget = i;
            mSynced[i] = false;
        }

        if (numUsed == 0) return;

        const piTick now = piTick(static_cast<int64_t>(mTimer->GetTimeTicks()));
        for (int i = 0; i < numDocs; i++)
        {
            if (!mDocuments.IsUsed(i)) continue;
            Document *doc = (Document *)mDocuments.GetAddress(i);
            if (!doc) continue;
            doc->UnloadSync(&mLayerRenderSound,
                            mLayerPaintRender,
                            &mLayerRenderPicture,
                            &mLayerRenderModel,
                            mColorSpace,
                            mPaintRenderingTechnique,
                            mSoundEngine,
                            mRenderer,
                            mLog,
                            now);
        }
        mLayerRenderModel.ReleaseIfUnused(mRenderer, mLog);
    }





    void Player::SetTime(int id, piTick timeSinceStart, piTick timeSinceStop)
    {
        Document *doc = (Document *)mDocuments.GetAddress(id);
        if (!doc)
        {
            if (mLog) mLog->Printf(LT_ERROR, L"%ls SetTime null doc id=%d", kNullDocLogPrefix, id);
            return;
        }
        doc->SetTime(mTime, timeSinceStart, timeSinceStop);
    }

    void Player::GetTime(int id, piTick * timeSinceStart, piTick * timeSinceStop)
    {
        if (timeSinceStart != nullptr) *timeSinceStart = piTick(0);
        if (timeSinceStop != nullptr) *timeSinceStop = piTick(0);
        if (timeSinceStart == nullptr || timeSinceStop == nullptr)
            return;
        std::lock_guard<std::mutex> guard(mMutex);
        if (id < 0 || static_cast<uint64_t>(id) >= mDocuments.GetMaxLength() || !mDocuments.IsUsed(id))
            return;
        Document *doc = (Document *)mDocuments.GetAddress(id);
        if (doc == nullptr || doc->GetLoadingState() != Document::LoadingState::Loaded)
            return;
        doc->GetTime(mTime, timeSinceStart, timeSinceStop);
    }

    int Player::GetLoadTimeInMs()
    {
        auto end = std::chrono::system_clock::now();
        return static_cast<int>(std::chrono::duration_cast<std::chrono::milliseconds>(end - mCPULoadStartTimeMS).count());
    }

    void Player::Pause(int id)
    {
        Document *doc = (Document *)mDocuments.GetAddress(id);
        if (!doc)
        {
            if (mLog) mLog->Printf(LT_ERROR, L"%ls Pause null doc id=%d", kNullDocLogPrefix, id);
            return;
        }
        int cmdId = doc->GetCommandId();
        mCommandList[cmdId].mCommand.mType = Document::Command::Type::Pause;
        mCommandList[cmdId].mTarget = id;
        mCommandList[cmdId].mCommand.mIntArg = 0;
    }

    void Player::Pause(int id, uint64_t stopTicks)
    {
        Document *doc = (Document *)mDocuments.GetAddress(id);
        if (!doc)
        {
            if (mLog) mLog->Printf(LT_ERROR, L"%ls Pause(stop) null doc id=%d", kNullDocLogPrefix, id);
            return;
        }
        int cmdId = doc->GetCommandId();
        mCommandList[cmdId].mCommand.mType = Document::Command::Type::Pause;
        mCommandList[cmdId].mTarget = id;
        mCommandList[cmdId].mCommand.mIntArg = stopTicks;
    }

    void Player::Hide(int id)
    {
        Document *doc = (Document *)mDocuments.GetAddress(id);
        if (!doc)
        {
            if (mLog) mLog->Printf(LT_ERROR, L"%ls Hide null doc id=%d", kNullDocLogPrefix, id);
            return;
        }
        int cmdId = doc->GetCommandId();
        mCommandList[cmdId].mCommand.mType = Document::Command::Type::Hide;
        mCommandList[cmdId].mTarget = id;
    }
    void Player::Show(int id)
    {
        Document *doc = (Document *)mDocuments.GetAddress(id);
        if (!doc)
        {
            if (mLog) mLog->Printf(LT_ERROR, L"%ls Show null doc id=%d", kNullDocLogPrefix, id);
            return;
        }
        int cmdId = doc->GetCommandId();
        mCommandList[cmdId].mCommand.mType = Document::Command::Type::Show;
        mCommandList[cmdId].mTarget = id;
    }
    void Player::Resume(int id)
    {
        Document *doc = (Document *)mDocuments.GetAddress(id);
        if (!doc)
        {
            if (mLog) mLog->Printf(LT_ERROR, L"%ls Resume null doc id=%d", kNullDocLogPrefix, id);
            return;
        }
        int cmdId = doc->GetCommandId();
        mCommandList[cmdId].mCommand.mType = Document::Command::Type::Resume;
        mCommandList[cmdId].mTarget = id;
        mCommandList[cmdId].mCommand.mIntArg = 0;
    }

    void Player::Resume(int id, uint64_t startTicks)
    {
        Document *doc = (Document *)mDocuments.GetAddress(id);
        if (!doc)
        {
            if (mLog) mLog->Printf(LT_ERROR, L"%ls Resume(start) null doc id=%d", kNullDocLogPrefix, id);
            return;
        }
        int cmdId = doc->GetCommandId();
        mCommandList[cmdId].mCommand.mType = Document::Command::Type::Resume;
        mCommandList[cmdId].mTarget = id;
        mCommandList[cmdId].mCommand.mIntArg = startTicks;
    }

    void Player::SkipForward(int id)
    {
        Document *doc = (Document *)mDocuments.GetAddress(id);
        if (!doc)
        {
            if (mLog) mLog->Printf(LT_ERROR, L"%ls SkipForward null doc id=%d", kNullDocLogPrefix, id);
            return;
        }
        int cmdId = doc->GetCommandId();
        mCommandList[cmdId].mCommand.mType = Document::Command::Type::SkipForward;
        mCommandList[cmdId].mTarget = id;
    }
    void Player::SkipBack(int id)
    {
        Document *doc = (Document *)mDocuments.GetAddress(id);
        if (!doc)
        {
            if (mLog) mLog->Printf(LT_ERROR, L"%ls SkipBack null doc id=%d", kNullDocLogPrefix, id);
            return;
        }
        int cmdId = doc->GetCommandId();
        mCommandList[cmdId].mCommand.mType = Document::Command::Type::SkipBack;
        mCommandList[cmdId].mTarget = id;
    }
    void Player::SetChapter(int id, int chapterIndex)
    {
        Document *doc = (Document *)mDocuments.GetAddress(id);
        if (!doc)
        {
            if (mLog) mLog->Printf(LT_ERROR, L"%ls SetChapter null doc id=%d chapterIndex=%d", kNullDocLogPrefix, id, chapterIndex);
            return;
        }
        int cmdId = doc->GetCommandId();
        mCommandList[cmdId].mCommand.mType = Document::Command::Type::SetChapter;
        mCommandList[cmdId].mTarget = id;
        mCommandList[cmdId].mCommand.mIntArg = static_cast<uint64_t>(chapterIndex);
    }
    void Player::Restart(int id)
    {
        Document *doc = (Document *)mDocuments.GetAddress(id);
        if (!doc)
        {
            if (mLog) mLog->Printf(LT_ERROR, L"%ls Restart null doc id=%d", kNullDocLogPrefix, id);
            return;
        }
        int cmdId = doc->GetCommandId();
        mCommandList[cmdId].mCommand.mType = Document::Command::Type::Restart;
        mCommandList[cmdId].mTarget = id;
    }
    void Player::Continue(int id)
    {
        Document *doc = (Document *)mDocuments.GetAddress(id);
        if (!doc)
        {
            if (mLog) mLog->Printf(LT_ERROR, L"%ls Continue null doc id=%d", kNullDocLogPrefix, id);
            return;
        }
        int cmdId = doc->GetCommandId();
        mCommandList[cmdId].mCommand.mType = Document::Command::Type::Continue;
        mCommandList[cmdId].mTarget = id;
    }

    int Player::GetChapterCount(int id)
    {
        Document *doc = (Document *)mDocuments.GetAddress(id);
        if (!doc)
        {
            if (mLog) mLog->Printf(LT_ERROR, L"%ls GetChapterCount null doc id=%d", kNullDocLogPrefix, id);
            return 0;
        }
        return doc->GetChapterCount();
    }

    int Player::GetCurrentChapter(int id)
    {
        Document *doc = (Document *)mDocuments.GetAddress(id);
        if (!doc)
        {
            if (mLog) mLog->Printf(LT_ERROR, L"%ls GetCurrentChapter null doc id=%d", kNullDocLogPrefix, id);
            return 0;
        }
        return doc->GetCurrentChapter();
    }

    // Count source channels requested by the current document, independent
    // of device speaker layout and backend voice allocation.
    int32_t Player::GetActiveSourceChannels(int docId)
    {
        std::lock_guard<std::mutex> guard(mMutex);
        if (docId < 0 || static_cast<uint64_t>(docId) >= mDocuments.GetMaxLength() || !mDocuments.IsUsed(docId)) return -1;
        auto *doc = (Document *)mDocuments.GetAddress(docId);
        if (doc->GetLoadingState() != Document::LoadingState::Loaded) return -4;
        auto *sequence = doc->GetSequence();
        if (IsLoadingAsync(sequence)) return -7;
        const auto *context = doc->GetTimelinePreviewContext();
        if (context && !doc->GetTimelinePreviewAudioEnabled()) return 0;
        int32_t channels = 0;
        sequence->Recurse([&](Layer *layer, int, int, bool) {
            if (layer->GetType() != Layer::Type::Sound || !layer->GetLoaded() ||
                (context && !context->Contains(layer)) || !layer->GetWorldVisible(context)) return true;
            auto *sound = static_cast<LayerSound*>(layer->GetImplementation());
            if (!sound || !sound->GetPlaying() || sound->GetPaused() || sound->MonitorGain() <= 0) return true;
            const uint32_t count = sound->GetCompressed() ? sound->GetEncodedChannels() : sound->GetSound()->mNumChannels;
            if (!count || count > uint32_t(INT32_MAX - channels)) { channels = -3; return false; }
            channels += static_cast<int32_t>(count);
            return true;
        }, false, false, false, false);
        return channels;
    }

    bool Player::GetHasAudio(int id)
    {
        Document *doc = (Document *)mDocuments.GetAddress(id);
        if (!doc)
        {
            if (mLog) mLog->Printf(LT_ERROR, L"%ls GetHasAudio null doc id=%d", kNullDocLogPrefix, id);
            return false;
        }
        return doc->GetHasAudio();
    }

    float Player::GetDocumentVolume(int id) const
    {
        Document *doc = (Document *)mDocuments.GetAddress(id);
        if (!doc)
        {
            if (mLog) mLog->Printf(LT_ERROR, L"%ls GetDocumentVolume null doc id=%d", kNullDocLogPrefix, id);
            return 0.0f;
        }
        return doc->GetVolume();
    }

    void Player::SetDocumentVolume(int id, float volume)
    {
        Document *doc = (Document *)mDocuments.GetAddress(id);
        if (!doc)
        {
            if (mLog) mLog->Printf(LT_ERROR, L"%ls SetDocumentVolume null doc id=%d", kNullDocLogPrefix, id);
            return;
        }
        doc->SetVolume(volume, mLog);
    }

    bound3d Player::GetDocumentBBox(int id) const
    {
        Document *doc = (Document *)mDocuments.GetAddress(id);
        if (!doc)
        {
            if (mLog) mLog->Printf(LT_ERROR, L"%ls GetDocumentBBox null doc id=%d", kNullDocLogPrefix, id);
            return bound3d(1e30);
        }

        const Document::LoadingState loadingState = doc->GetLoadingState();
        if (loadingState != Document::LoadingState::Loaded)
        {
            if (mLog && kBBoxDiagCount < 30)
            {
                mLog->Printf(LT_MESSAGE, L"%ls id=%d loading=%d returning sentinel", kBBoxDiagPrefix, id, int(loadingState));
                kBBoxDiagCount++;
            }
            return bound3d(1e30);
        }

        const bound3d bbox = doc->GetBBox();
        if (mLog && kBBoxDiagCount < 30)
        {
            mLog->Printf(LT_MESSAGE, L"%ls id=%d loading=%d bbox=[min=(%.6f,%.6f,%.6f) max=(%.6f,%.6f,%.6f)]",
                kBBoxDiagPrefix,
                id,
                int(loadingState),
                bbox.mMinX, bbox.mMinY, bbox.mMinZ,
                bbox.mMaxX, bbox.mMaxY, bbox.mMaxZ);
            kBBoxDiagCount++;
        }
        return bbox;
    }
}
