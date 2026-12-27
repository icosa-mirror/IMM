#include <stdlib.h>
#include <thread>
#include <chrono>
#include <cmath>
#include <algorithm>
#include <unordered_map>


#include "libImmCore/src/libBasics/piDebug.h"

#include "libImmImporter/src/document/layer.h"
#include "libImmImporter/src/document/layerEffect.h"
#include "libImmImporter/src/document/layerInstance.h"
#include "libImmImporter/src/document/layerPaint.h"
#include "libImmImporter/src/document/layerPaintStatic.h"
#include "libImmImporter/src/document/layerSound.h"
#include "libImmImporter/src/document/layerPicture.h"
#include "libImmCore/src/libMesh/piMeshSerialized.h"
#include "libImmCore/src/libWave/formats/piWaveWAV.h"
#include "libImmImporter/src/document/layerSpawnArea.h"
#include "libImmImporter/src/document/layerPaint/drawingStatic.h"
#include "libImmImporter/src/document/sequence.h"
#include "libImmImporter/src/fromImmersive/fromImmersive.h"
#include "libImmCore/src/libBasics/piFile.h"

#include "document.h"
#include "paintPreview.h"
using namespace ImmCore;
using namespace ImmImporter;


namespace ImmPlayer
{
    enum PreviewEditFields : uint32_t
    {
        PreviewTransform = 1, PreviewOpacity = 2, PreviewVisibility = 4,
        PreviewPaintPlayback = 8, PreviewNavigation = 16, PreviewDrawInTime = 32,
        PreviewTimelinePlayback = 64
    };
    static piTick iActionLocalClock(Layer * layer, piTick now, const Layer::EvaluationContext * context = nullptr)
    {
        Layer * timeline = layer->GetTimeline(context);
        const bool boundary = context && timeline == context->mBoundary;
        const piTick duration = boundary ? context->mBoundaryDuration : timeline->GetDuration();
        const uint32_t repeat = boundary ? context->mBoundaryRepeatCount : timeline->GetEvaluatedMaxRepeatCount();
        const piTick elapsed = timeline->GetTimelineElapsed(now, context);
        return duration > piTick(0) ?
            (repeat && piTick::CastInt(elapsed) / piTick::CastInt(duration) >= repeat ? duration : elapsed % duration) : elapsed;
    }

    static int32_t iValidateTimelineAction(Layer * layer, Layer * root, const Layer::AnimValue * value)
    {
        if (value && value->mInt >= static_cast<uint32_t>(Layer::AnimAction::MAX)) return -2;
        if (layer->GetType() == Layer::Type::SpawnArea)
            return !value || value->mInt == static_cast<uint32_t>(Layer::AnimAction::MakeDefault) ? 0 : -3;
        if (layer->GetType() != Layer::Type::Group || (layer != root && !layer->GetIsTimeline())) return -3;
        if (!value) return 0;
        if (value->mInt == static_cast<uint32_t>(Layer::AnimAction::MakeDefault)) return -3;
        if (layer != root && value->mInt != static_cast<uint32_t>(Layer::AnimAction::Stop)) return -3;
        return 0;
    }

    static size_t iDefaultActionCount(const Layer * layer)
    {
        if (layer->GetType() != Layer::Type::SpawnArea) return 0;
        size_t count = 0;
        for (uint32_t index = 0; index < layer->GetNumAnimKeys(Layer::AnimProperty::Action); ++index)
            if (layer->GetAnimKey(Layer::AnimProperty::Action, index)->mValue.mInt ==
                static_cast<uint32_t>(Layer::AnimAction::MakeDefault)) ++count;
        return count;
    }

    struct Document::TimelinePreviewSession
    {
        struct DeleteVoice
        {
            LayerRendererSound * renderer;
            piSoundEngine * sound;
            void operator()(LayerRendererSound::PreviewVoice * voice) const
            { renderer->DestroyPreviewVoice(sound, voice); }
        };
        struct Voice
        {
            Layer * layer;
            std::unique_ptr<LayerRendererSound::PreviewVoice, DeleteVoice> handle;
            bool restart = true;
        };
        struct SavedLayer
        {
            Layer * layer;
            Layer::PlaybackState state;
            LayerPaintStatic * paint;
            LayerPaintStatic::PlaybackState paintState;
            LayerSound * sound;
            LayerSound::RuntimePlaybackState soundState;
            piTick mainActionClock = piTick(0);
            uint32_t edited = 0;
        };
        Layer::EvaluationContext context;
        std::vector<SavedLayer> saved;
        std::vector<Voice> voices;
        piTick mainCPUTime = piTick(0);
        PlaybackState mainPlayback = PlaybackState::Paused;
        bool playing = false;
        bool exitRequested = false;
        bool mainAudioReady = false;
        bool defaultActionsEdited = false;
        piLog * log = nullptr;
    };

    const Layer::EvaluationContext * Document::GetTimelinePreviewContext() const
    { return mTimelinePreview ? &mTimelinePreview->context : nullptr; }

    Layer * Document::GetTimelinePreviewBoundary() const
    { return mTimelinePreview ? mTimelinePreview->context.mBoundary : nullptr; }

    piTick Document::GetTimelineMainCPUTime() const
    { return mTimelinePreview ? mTimelinePreview->mainCPUTime : mLastCPUTime; }

    bool Document::GetTimelinePreviewAudioEnabled() const
    { return mTimelinePreview && mTimelinePreview->context.mAudioEnabled; }

    bool Document::GetTimelinePreviewAudioPending() const
    { return GetTimelinePreviewAudioEnabled() && !mTimelinePreview->mainAudioReady; }

    void Document::iReconcileActionPublication(Layer * layer, std::vector<Layer::AnimKey> & keys)
    {
        piTick mainClock = iActionLocalClock(layer, mLastCPUTime);
        if (mTimelinePreview)
            for (const auto & saved : mTimelinePreview->saved)
                if (saved.layer == layer) { mainClock = saved.mainActionClock; break; }
        layer->ReconcileActionPlayback(keys, mainClock);
        if (!mTimelinePreview || !mTimelinePreview->context.Contains(layer)) return;
        mTimelinePreview->defaultActionsEdited = true;
        auto & context = mTimelinePreview->context;
        context.ReconcileDefaultActionKeys(layer, keys);
        auto unchanged = [&](piTick time, const Layer::AnimKey * replacement) {
            const auto * old = layer->GetAnimKeyAt(Layer::AnimProperty::Action, time);
            return replacement && old && old->mTime == time && replacement->mTime == time &&
                replacement->mValue.mInt == old->mValue.mInt;
        };
        auto & consumed = context.mConsumedActions;
        consumed.erase(std::remove_if(consumed.begin(), consumed.end(), [&](const Layer::EvaluationContext::ConsumedAction & entry) {
            if (entry.layerId != layer->GetID()) return false;
            const auto key = std::lower_bound(keys.begin(), keys.end(), entry.time,
                [](const Layer::AnimKey & candidate, piTick time) { return candidate.mTime < time; });
            return !unchanged(entry.time, key == keys.end() ? nullptr : &*key);
        }), consumed.end());
        const piTick local = iActionLocalClock(layer, mLastCPUTime, &context);
        for (const auto & key : keys)
            if (!unchanged(key.mTime, &key) && key.mTime < local)
                consumed.push_back({ layer->GetID(), key.mTime });
    }

    bool Document::PauseTimelinePreviewSounds(LayerRendererSound * renderer, piSoundEngine * sound)
    {
        if (!mTimelinePreview || !sound) return true;
        bool ready = true;
        for (const auto & saved : mTimelinePreview->saved)
            if (saved.sound && !renderer->PauseMainVoice(sound, saved.layer)) ready = false;
        return ready;
    }

    void Document::GlobalWorkTimelinePreviewAudio(LayerRendererSound * renderer, piSoundEngine * sound,
        piLog * log, float volume, piTick now)
    {
        if (!mTimelinePreview) return;
        auto & preview = *mTimelinePreview;
        const bool ready = PauseTimelinePreviewSounds(renderer, sound);
        if (!preview.context.mAudioEnabled) return;
        auto & context = preview.context;
        if (ready && !preview.mainAudioReady)
        {
            // Waiting for the original voices must not consume preview time.
            iReanchorTimelinePreviewClock(now);
            preview.mainAudioReady = true;
            context.mHeld = !preview.playing;
            iEvaluateTimelinePreview(now, log);
        }
        else if (!ready)
        {
            preview.mainAudioReady = false;
            context.mHeld = true;
        }
        for (auto & voice : preview.voices)
        {
            bool advancing = preview.playing && ready && !context.mHeld && !context.mActionHeld &&
                voice.layer->GetWorldVisible(&context);
            for (Layer * timeline = voice.layer->GetTimeline(&context); advancing; timeline = timeline->GetTimeline(&context))
            {
                const bool boundary = timeline == context.mBoundary;
                const piTick duration = boundary ? context.mBoundaryDuration : timeline->GetDuration();
                const uint32_t repeat = boundary ? context.mBoundaryRepeatCount : timeline->GetEvaluatedMaxRepeatCount();
                const piTick elapsed = timeline->GetTimelineElapsed(now, &context);
                if ((!boundary && (!timeline->GetPlaying() || timeline->HasStopTime())) ||
                    (duration > piTick(0) && repeat && piTick::CastInt(elapsed) / piTick::CastInt(duration) >= repeat))
                    advancing = false;
                if (boundary) break;
            }
            auto * source = static_cast<LayerSound *>(voice.layer->GetImplementation());
            const trans3d transform = voice.layer->GetTransformToWorld(&context);
            if (renderer->UpdatePreviewVoice(sound, log, voice.layer, voice.handle.get(), volume,
                advancing, voice.restart || source->GetForceRestart(), &transform))
            {
                voice.restart = false;
                source->SetForceRestart(false);
            }
        }
    }

    void Document::iReanchorTimelinePreviewClock(piTick now)
    {
        auto & preview = *mTimelinePreview;
        auto & context = preview.context;
        const piTick shift = now - (context.mBoundaryStartTime + context.mBoundaryElapsed);
        for (auto & saved : preview.saved)
            if (saved.layer != context.mBoundary && context.Contains(saved.layer))
                saved.layer->RestorePlaybackState(saved.layer->CapturePlaybackState(), shift);
        context.mBoundaryStartTime = now - context.mBoundaryElapsed;
    }

    void Document::iEndTimelinePreview(piTick now)
    {
        if (!mTimelinePreview) return;
        // Duplicate decoders borrow the importer payload; release them first.
        mTimelinePreview->voices.clear();
        const piTick shift = now - mTimelinePreview->mainCPUTime;
        for (const auto & saved : mTimelinePreview->saved)
        {
            saved.layer->RestorePlaybackState(saved.state, shift);
            if (saved.paint) saved.paint->RestorePlaybackState(saved.paintState);
            if (saved.sound) saved.sound->RestoreRuntimePlaybackState(saved.soundState);
        }
        mState.mPlaybackState = mTimelinePreview->mainPlayback;
        auto preview = std::move(mTimelinePreview);
        bool volumeChanged = false;
        for (const auto & saved : preview->saved)
        {
            if (saved.edited) iRefreshTimelineEdit(saved.layer, saved.edited, now, preview->log);
            volumeChanged |= (saved.edited & (PreviewOpacity | PreviewVisibility)) != 0;
        }
        if (volumeChanged)
            for (const auto & saved : preview->saved)
                if (saved.sound) saved.layer->ReevaluateOpacityAt(now, preview->log);
        if (preview->defaultActionsEdited) mSequence.ReconcileDefaultActionKeys();
        ++mEvaluationRevision;
    }

    void Document::iEvaluateTimelinePreview(piTick now, piLog * log)
    {
        auto & preview = *mTimelinePreview;
        if (preview.playing && !preview.context.mActionHeld &&
            (!preview.context.mAudioEnabled || preview.mainAudioReady))
            preview.context.mBoundaryElapsed = now - preview.context.mBoundaryStartTime;
        auto evaluate = [&](Layer * layer, int, int, bool) -> bool
        {
            // Keyless sounds retain their authored initial Play intent. On a
            // seek/enable, sample their parent clock once, not on every frame.
            if (preview.context.mAudioEnabled && layer->GetType() == Layer::Type::Sound &&
                layer->GetNumAnimKeys(Layer::AnimProperty::Visibility) == 0)
            {
                auto * source = static_cast<LayerSound *>(layer->GetImplementation());
                if (source->GetForceRestart())
                {
                    Layer * timeline = layer->GetTimeline(&preview.context);
                    const bool boundary = timeline == preview.context.mBoundary;
                    const piTick duration = boundary ? preview.context.mBoundaryDuration : timeline->GetDuration();
                    const uint32_t repeat = boundary ? preview.context.mBoundaryRepeatCount : timeline->GetEvaluatedMaxRepeatCount();
                    const piTick elapsed = timeline->GetTimelineElapsed(now, &preview.context);
                    const piTick local = duration > piTick(0) ?
                        (repeat && piTick::CastInt(elapsed) / piTick::CastInt(duration) >= repeat ? duration : elapsed % duration) : elapsed;
                    source->SetPlaying(source->GetSourcePlaying(), piTick::ToMicroSeconds(local));
                }
            }
            layer->SetStateAt(now, log, &preview.context); return true;
        };
        preview.context.mBoundary->Recurse(evaluate, 0, 0, false, false, false, false, false);
        if (!preview.playing)
            for (auto & saved : preview.saved)
                if (saved.paint && preview.context.Contains(saved.layer)) saved.paint->SetPlaying(false);
        ++mEvaluationRevision;
    }

    int32_t Document::ControlTimelinePreview(Layer * boundary, int32_t action, piTick ticks, piTick now, piLog * log,
        LayerRendererSound * renderer, piSoundEngine * sound)
    {
        if (action < 0 || action > 6 || ticks < piTick(0)) return -2;
        if (mState.mLoadingState != LoadingState::Loaded || !mEditing) return -4;
        if (action == 4)
        {
            if (mTimelinePreview && HasPendingEdits())
            { mTimelinePreview->exitRequested = true; return -7; }
            iEndTimelinePreview(now); return 0;
        }
        if (HasUnpublishedEdits()) return -7;
        if (mHidden) return -4;
        if (!boundary) return -1;
        if (boundary == mSequence.GetRoot() || boundary->GetType() != Layer::Type::Group || !boundary->GetIsTimeline()) return -3;
        if (mTimelinePreview && mTimelinePreview->context.mBoundary != boundary) return -7;
        if (!mTimelinePreview)
        {
            if (action != 0) return -4;
            auto preview = std::make_unique<TimelinePreviewSession>();
            preview->mainCPUTime = mLastCPUTime;
            preview->mainPlayback = mState.mPlaybackState;
            preview->log = log;
            preview->context.mBoundary = boundary;
            preview->context.mBoundaryDuration = boundary->GetDuration();
            preview->context.mBoundaryRepeatCount = boundary->GetMaxRepeatCount();
            size_t actionCapacity = 0;
            size_t defaultActionCapacity = 0;
            auto capture = [&](Layer * layer, int, int, bool) -> bool
            {
                const size_t actions = layer->GetNumAnimKeys(Layer::AnimProperty::Action);
                if (actions > SIZE_MAX - actionCapacity) return false;
                actionCapacity += actions;
                if (preview->context.Contains(layer))
                {
                    const size_t defaults = iDefaultActionCount(layer);
                    if (defaults > SIZE_MAX - defaultActionCapacity) return false;
                    defaultActionCapacity += defaults;
                }
                TimelinePreviewSession::SavedLayer saved{};
                saved.layer = layer; saved.state = layer->CapturePlaybackState();
                saved.mainActionClock = iActionLocalClock(layer, mLastCPUTime);
                if (layer->GetType() == Layer::Type::Paint)
                {
                    saved.paint = dynamic_cast<LayerPaintStatic *>((LayerPaint *)layer->GetImplementation());
                    if (!saved.paint) return false;
                    saved.paintState = saved.paint->CapturePlaybackState();
                }
                if (layer->GetType() == Layer::Type::Sound)
                { saved.sound = (LayerSound *)layer->GetImplementation(); saved.soundState = saved.sound->CaptureRuntimePlaybackState(); }
                preview->saved.push_back(saved); return true;
            };
            if (!mSequence.Recurse(capture, false, false, false, false)) return -3;
            // All action-sidecar allocation precedes the first runtime mutation.
            // Canonical edits are blocked for this session, so this bound stays valid.
            preview->context.mConsumedActions.reserve(actionCapacity);
            if (!preview->context.PrepareDefaultActionCapacity(defaultActionCapacity)) return -5;
            mTimelinePreview = std::move(preview);
            for (auto & saved : mTimelinePreview->saved) if (saved.sound) saved.sound->SetPaused(true);
        }
        auto & preview = *mTimelinePreview;
        auto & context = preview.context;
        if (action == 5)
        {
            if (context.mAudioEnabled) return 0;
            if (!renderer || !sound) return -4;
            // Stage all resources before changing evaluation or runtime intent.
            std::vector<TimelinePreviewSession::Voice> staged;
            for (auto & saved : preview.saved)
                if (saved.sound && context.Contains(saved.layer))
                {
                    std::unique_ptr<LayerRendererSound::PreviewVoice, TimelinePreviewSession::DeleteVoice> handle(
                        renderer->CreatePreviewVoice(sound, log, saved.layer), { renderer, sound });
                    if (!handle) return -5;
                    staged.push_back({ saved.layer, std::move(handle), true });
                }
            if (preview.playing) iEvaluateTimelinePreview(now, log);
            preview.voices.swap(staged);
            preview.mainAudioReady = false;
            context.mAudioEnabled = true;
            context.mHeld = true;
            for (auto & saved : preview.saved)
                if (saved.sound && context.Contains(saved.layer))
                {
                    saved.layer->ResetPlaybackStateForEvaluation();
                    saved.sound->ResetRuntimePlaybackState();
                    saved.sound->SetForceRestart(true);
                }
            iEvaluateTimelinePreview(now, log);
        }
        else if (action == 6)
        {
            if (preview.playing) iEvaluateTimelinePreview(now, log);
            preview.voices.clear();
            iReanchorTimelinePreviewClock(now);
            context.mAudioEnabled = false;
            context.mHeld = !preview.playing;
            preview.mainAudioReady = false;
        }
        else if (action == 0 || action == 1)
        {
            preview.playing = false;
            context.mBoundaryStartTime = now - ticks; context.mBoundaryElapsed = ticks;
            context.mHeld = true; context.mActionsEnabled = false; context.mConsumedActions.clear();
            context.ResetDefaultActionHistory();
            for (auto & saved : preview.saved)
                if (saved.layer != boundary && context.Contains(saved.layer))
                {
                    saved.layer->ResetPlaybackStateForEvaluation();
                    if (saved.sound && context.mAudioEnabled)
                    { saved.sound->ResetRuntimePlaybackState(); saved.sound->SetForceRestart(true); }
                    if (saved.paint)
                    { saved.paint->SetPlaying(false); saved.paint->SetEvaluatedMaxRepeatCount(saved.paint->GetMaxRepeatCount()); saved.paint->SelectFrameAtTime(piTick(0)); }
                }
            for (auto & voice : preview.voices) voice.restart = true;
            iEvaluateTimelinePreview(now, log);
            // Seeking marks earlier actions consumed only in this session. An
            // action at the exact target remains available when playback resumes.
            for (auto & saved : preview.saved)
                if (saved.layer != boundary && context.Contains(saved.layer))
                {
                    Layer * timeline = saved.layer->GetTimeline(&context);
                    const piTick elapsed = timeline->GetTimelineElapsed(now, &context);
                    const piTick duration = timeline == boundary ? context.mBoundaryDuration : timeline->GetDuration();
                    const uint32_t repeat = timeline == boundary ? context.mBoundaryRepeatCount : timeline->GetEvaluatedMaxRepeatCount();
                    const piTick local = duration != piTick(0) ? (repeat && piTick::CastInt(elapsed) / piTick::CastInt(duration) >= repeat ? duration : elapsed % duration) : elapsed;
                    for (uint32_t index = 0; index < saved.layer->GetNumAnimKeys(Layer::AnimProperty::Action); ++index)
                    {
                        const auto * key = saved.layer->GetAnimKey(Layer::AnimProperty::Action, index);
                        if (key->mTime < local) context.mConsumedActions.push_back({saved.layer->GetID(), key->mTime});
                    }
                }
            context.mActionsEnabled = true;
        }
        else if (action == 2)
        {
            if (!preview.playing)
            {
                iReanchorTimelinePreviewClock(now);
            }
            preview.playing = true; context.mHeld = context.mAudioEnabled && !preview.mainAudioReady;
        }
        else if (action == 3)
        {
            if (preview.playing) iEvaluateTimelinePreview(now, log);
            preview.playing = false; context.mHeld = true;
            for (auto & saved : preview.saved) if (saved.paint && context.Contains(saved.layer)) saved.paint->SetPlaying(false);
        }
        mState.mPlaybackState = preview.playing ? PlaybackState::Playing : PlaybackState::Paused;
        return 0;
    }

    // Visibility publication can refresh these descendants without restarting
    // timeline clocks, executing actions or touching media playback lifecycles.
    static bool iCanRefreshStaticVisibility(Layer * layer)
    {
        if (layer->GetType() == Layer::Type::Group)
        {
            if (layer->GetParent() != nullptr && layer->GetIsTimeline()) return false;
            for (uint32_t index = 0; index < layer->GetNumChildren(); ++index)
                if (!iCanRefreshStaticVisibility(layer->GetChild(index))) return false;
            return true;
        }
        if (layer->GetType() == Layer::Type::SpawnArea || layer->GetType() == Layer::Type::Picture ||
            layer->GetType() == Layer::Type::Model) return true;
        return layer->GetType() == Layer::Type::Paint &&
            dynamic_cast<LayerPaintStatic *>((LayerPaint *)layer->GetImplementation()) != nullptr;
    }

    static bool iCanRefreshVisibility(Layer * layer)
    {
        // Root visibility also controls the transport clock. Keep its existing
        // static-only contract until that separate clock behavior is editable.
        if (layer->GetParent() == nullptr) return iCanRefreshStaticVisibility(layer);
        if (layer->GetType() == Layer::Type::Group)
        {
            for (uint32_t index = 0; index < layer->GetNumChildren(); ++index)
                if (!iCanRefreshVisibility(layer->GetChild(index))) return false;
            return true;
        }
        return layer->GetType() == Layer::Type::Sound || iCanRefreshStaticVisibility(layer);
    }

    static int32_t iValidateVisibility(Sequence * sequence, Layer * layer)
    {
        if (layer == nullptr) return -1;
        if (IsLoadingAsync(sequence)) return -7;
        return iCanRefreshVisibility(layer) ? 0 : -3;
    }

    static int32_t iValidateAnimationKeyTarget(Sequence * sequence, Layer * layer,
        Layer::AnimProperty property)
    {
        if (layer == nullptr) return -1;
        if (property == Layer::AnimProperty::Action)
            return iValidateTimelineAction(layer, sequence->GetRoot(), nullptr);
        if (property == Layer::AnimProperty::Visibility)
            return iValidateVisibility(sequence, layer);
        if (property == Layer::AnimProperty::Offset && layer->GetType() == Layer::Type::Sound)
            return iValidateVisibility(sequence, layer);
        if ((property == Layer::AnimProperty::Loop || property == Layer::AnimProperty::Offset) &&
            layer->GetType() == Layer::Type::Group &&
            (layer->GetParent() == nullptr || layer->GetIsTimeline()) &&
            (property == Layer::AnimProperty::Loop || layer->GetParent() != nullptr))
            return IsLoadingAsync(sequence) ? -7 : 0;
        if (property == Layer::AnimProperty::Loop || property == Layer::AnimProperty::Offset ||
            property == Layer::AnimProperty::DrawInTime)
            return layer->GetType() == Layer::Type::Paint &&
                dynamic_cast<LayerPaintStatic *>((LayerPaint *)layer->GetImplementation()) != nullptr ? 0 : -3;
        return property == Layer::AnimProperty::Opacity || property == Layer::AnimProperty::Transform ? 0 : -3;
    }

    static void iRefreshStaticVisibility(Layer * layer, piTick now, piLog * log, Layer::EvaluationContext * context = nullptr)
    {
        if (layer->GetType() == Layer::Type::Paint)
        {
            if (layer->GetNumAnimKeys(Layer::AnimProperty::Visibility) == 0)
                layer->SetCanonicalVisible(layer->GetCanonicalVisible());
            layer->ReevaluatePaintPlaybackAt(now, log, context);
        }
        else layer->ReevaluateVisibilityAt(now, log, context);
        layer->ReevaluateTransformAt(now, log, context);
        layer->ReevaluateOpacityAt(now, log, context);
        if (layer->GetType() == Layer::Type::Group)
            for (uint32_t index = 0; index < layer->GetNumChildren(); ++index)
                iRefreshStaticVisibility(layer->GetChild(index), now, log, context);
    }

    // Instance links can reach into a subtree from outside its parent hierarchy.
    // Reject those deletions until reference retargeting is part of the contract.
    static bool iHasInstanceReferenceToSubtree(Layer * current, Layer * subtree)
    {
        if (current->GetType() == Layer::Type::Instance)
        {
            const auto * instance = static_cast<const LayerInstance *>(current->GetImplementation());
            for (Layer * target = instance != nullptr ? instance->GetInstance() : nullptr;
                target != nullptr; target = target->GetParent())
                if (target == subtree) return true;
        }
        if (current->GetType() == Layer::Type::Group)
            for (uint32_t i = 0; i < current->GetNumChildren(); ++i)
                if (iHasInstanceReferenceToSubtree(current->GetChild(i), subtree)) return true;
        return false;
    }

    static bool iSubtreeHasSpawnArea(Layer * layer)
    {
        if (layer->GetType() == Layer::Type::SpawnArea)
            return true;
        if (layer->GetType() == Layer::Type::Group)
            for (uint32_t index = 0; index < layer->GetNumChildren(); index++)
                if (iSubtreeHasSpawnArea(layer->GetChild(index)))
                    return true;
        return false;
    }

    bool Document::iCanEditTimelinePreview(uint32_t layerId) const
    {
        if (!mTimelinePreview) return true;
        for (const auto & saved : mTimelinePreview->saved)
            if (saved.layer->GetID() == layerId)
                return saved.layer != mTimelinePreview->context.mBoundary &&
                    mTimelinePreview->context.Contains(saved.layer);
        return false;
    }

    void Document::iMarkTimelinePreviewEdit(Layer * layer, uint32_t fields)
    {
        if (!mTimelinePreview) return;
        for (auto & saved : mTimelinePreview->saved)
            if (saved.layer == layer)
            {
                saved.edited |= fields;
                // Eligibility is a conservative render hint. Retained revealing
                // canonical edits must not be hidden by the old runtime capsule.
                saved.state.mPotentiallyVisible |= layer->GetPotentiallyVisible();
                return;
            }
    }

    static void iRefreshPlaybackSubtree(Layer * layer, piTick now, piLog * log, bool transportPaused,
        Layer::EvaluationContext * context)
    {
        layer->ReevaluatePlaybackAt(now, log, transportPaused, context);
        if (layer->GetType() == Layer::Type::Group)
            for (uint32_t index = 0; index < layer->GetNumChildren(); ++index)
                iRefreshPlaybackSubtree(layer->GetChild(index), now, log, transportPaused, context);
    }

    void Document::iRefreshTimelineEdit(Layer * layer, uint32_t fields, piTick now, piLog * log)
    {
        auto * context = mTimelinePreview ? &mTimelinePreview->context : nullptr;
        if (fields & PreviewVisibility)
        {
            if (iCanRefreshStaticVisibility(layer)) iRefreshStaticVisibility(layer, now, log, context);
            else iRefreshPlaybackSubtree(layer, now, log, context == nullptr &&
                (mPlayerManager.GetIsPaused() || !mPlayerManager.GetIsPlaying()), context);
        }
        else
        {
            if (fields & PreviewTransform) layer->ReevaluateTransformAt(now, log, context);
            if (fields & PreviewOpacity) layer->ReevaluateOpacityAt(now, log, context);
        }
        if (fields & PreviewPaintPlayback) layer->ReevaluatePaintPlaybackAt(now, log, context);
        if (fields & PreviewTimelinePlayback)
            iRefreshPlaybackSubtree(layer, now, log, context == nullptr &&
                (mPlayerManager.GetIsPaused() || !mPlayerManager.GetIsPlaying()), context);
        if (fields & PreviewDrawInTime) layer->ReevaluateDrawInTimeAt(now, log, context);
        if (context == nullptr && (fields & (PreviewTransform | PreviewVisibility | PreviewNavigation | PreviewTimelinePlayback)) &&
            iSubtreeHasSpawnArea(layer)) mSequence.SetSpawnAreaNeedsUpdate(true);
        iMarkTimelinePreviewEdit(layer, fields);
    }

    Document::PreparedLayerFullName::~PreparedLayerFullName()
    {
        if (mInitialized)
            mFullName.End();
        if (mHasName)
            mName.End();
    }

    bool Document::PreparedLayerFullName::Init(Layer * layer, const wchar_t * fullName, const wchar_t * name)
    {
        mLayer = layer;
        mInitialized = true;
        if (!mFullName.InitCopyW(fullName)) return false;
        if (name == nullptr) return true;
        mHasName = true;
        return mName.InitCopyW(name);
    }

    void Document::PreparedLayerFullName::Publish(void)
    {
        piAssert(mLayer != nullptr && mInitialized);
        if (mHasName) mLayer->PublishPreparedName(&mName);
        mLayer->PublishPreparedFullName(&mFullName);
        mInitialized = false;
        mHasName = false;
    }

    bool Document::iPrepareLayerFullNames(Layer * layer, const std::wstring & prefix,
        std::vector<std::unique_ptr<PreparedLayerFullName>> & prepared, const wchar_t * newName)
    {
        std::wstring fullName = prefix;
        fullName.push_back(L'/');
        fullName.append(newName != nullptr ? newName : layer->GetName().GetS());
        auto entry = std::make_unique<PreparedLayerFullName>();
        if (!entry->Init(layer, fullName.c_str(), newName)) return false;
        prepared.push_back(std::move(entry));
        if (layer->GetType() == Layer::Type::Group)
            for (uint32_t index = 0; index < layer->GetNumChildren(); ++index)
                if (!iPrepareLayerFullNames(layer->GetChild(index), fullName, prepared)) return false;
        return true;
    }

    static bool iEnvFlagEnabled(const char *name)
    {
        const char *value = getenv(name);
        return value != nullptr && value[0] != '\0' && value[0] != '0';
    }

    // Loaded IMM files may only carry per-paint-layer rates. Prefer a sibling
    // over a layer in another group when the document contains mixed rates.
    static uint32_t iPaintRate(Layer * layer, bool descend)
    {
        if (!layer) return 0;
        if (layer->GetType() == Layer::Type::Paint)
        {
            auto * paint = static_cast<LayerPaint *>(layer->GetImplementation());
            return paint ? paint->GetFrameRate() : 0;
        }
        if (layer->GetType() != Layer::Type::Group) return 0;
        for (uint32_t i = 0; i < layer->GetNumChildren(); ++i)
        {
            Layer * child = layer->GetChild(i);
            if (!descend && child->GetType() != Layer::Type::Paint) continue;
            const uint32_t fps = iPaintRate(child, descend);
            if (fps) return fps;
        }
        return 0;
    }

    static bool iUpdateSoundMonitors(Layer * layer, bool excludeOthers, bool reset)
    {
        if (!layer) return false;
        if (layer->GetType() == Layer::Type::Sound)
        {
            auto * sound = static_cast<LayerSound *>(layer->GetImplementation());
            if (!sound) return false;
            if (reset)
            {
                sound->mMuted = sound->mSolo = false;
                sound->mPreviewGain = -1.0f;
            }
            sound->mExcluded = excludeOthers && !sound->mSolo;
            return sound->mSolo;
        }
        bool solo = false;
        if (layer->GetType() == Layer::Type::Group)
            for (uint32_t i = 0; i < layer->GetNumChildren(); ++i)
                solo |= iUpdateSoundMonitors(layer->GetChild(i), excludeOthers, reset);
        return solo;
    }

    static void iRefreshSoundMonitors(Layer * root)
    {
        if (iUpdateSoundMonitors(root, false, false)) iUpdateSoundMonitors(root, true, false);
    }

    static Layer * iFindAuthoringLayerById(Layer * layer, uint32_t layerId)
    {
        if (layer == nullptr)
            return nullptr;
        if (layer->GetID() == layerId)
            return layer;
        for (uint32_t childIndex = 0; childIndex < layer->GetNumChildren(); childIndex++)
        {
            Layer * result = iFindAuthoringLayerById(layer->GetChild(childIndex), layerId);
            if (result != nullptr)
                return result;
        }
        return nullptr;
    }

    static uint32_t iNextAuthoringLayerId(Layer * layer)
    {
        if (layer == nullptr)
            return 1;
        uint32_t next = layer->GetID() + 1;
        for (uint32_t childIndex = 0; childIndex < layer->GetNumChildren(); childIndex++)
            next = std::max(next, iNextAuthoringLayerId(layer->GetChild(childIndex)));
        return next;
    }

    Document::Document() {}

    Document::~Document() {}

    bool Document::Init(const wchar_t* name, uint32_t id, const LoadOptions & options)
    {
        if (options.models == ModelPlayback::Disabled && options.retainStrokePoints) return false;

        mID = id;

        if (!mState.mMutex.Init())
            return false;

        if (!mFileName.Init(1024))
            return false;

        mState.mLoadingState = LoadingState::UnloadingCompleted;
        mState.mErrorState = ErrorState::NoError;
        mState.mPlaybackState = PlaybackState::Waiting;
        mHidden = options.initiallyHidden;
        mSuppress360Backdrops = options.suppress360Backdrops;
        mModels = options.models;
        mRetainStrokePoints = options.retainStrokePoints;
        mSceneEdited = false;
        mBackgroundEdited = false;
        mWasPaused = false;
        mDocumentToWorld = trans3d::identity();
        mMasterVolume = 1.0f;
        mCmdID = -1;
        mFileType = ImportType::IMM_disk;
        mMemoryData = nullptr;
        mMemorySize = 0;
        mMemoryView = nullptr;
        mSequenceReady = false;
        mEditing = false;
        mRangeStart = mRangeEnd = 0;
        mEvaluationRevision = 0;
        mLastCPUTime = piTick(0);
        mRequestedPlaybackCommand = 0;
        mCompletedPlaybackCommand = 0;
        mPlaybackRequestStatus = PlaybackRequestStatus::None;
        mAdoptedPaint = false;
        mRequestedRevision = 0;
        mPreparedRevision = 0;
        mPresentedRevision = 0;
        mNextDrawingHandle = 1;
        mNextLayerHandle = 1;
        return true;
    }

    void Document::End(void)
    {
        mTimelinePreview.reset();
        mLastCPUTime = piTick(0);
		mOpenDrawingCreations.clear();
        mOpenGeometryEdits.clear();
        mOpenFrameMappings.clear();
        mOpenFrameSequences.clear();
        mOpenDrawingDeletions.clear();
        mOpenLayerPropertyEdits.clear();
        mOpenAnimationKeyEdits.clear();
        mOpenInitialSpawnAreaEdits.clear();
        mOpenSpawnAreaEdits.clear();
        mOpenLayerCreations.clear();
        mOpenLayerDeletions.clear();
        mOpenLayerReparents.clear();
        mSealedBatches.clear();
        mCommitStatuses.clear();
        mDrawingHandles.clear();
        if (mPendingPresentation.mReplacement)
            mPendingPresentation.mReplacement->Deinit();
        if (mPendingPresentation.mCreatedLayer)
            mPendingPresentation.mCreatedLayer->Deinit(nullptr);
        mPendingPresentation = PendingPresentation{};
        delete mMemoryView;
        mMemoryView = nullptr;
        mEditableFile.reset();
        mInitialPaint.reset();
        mFileName.End();
        mState.mMutex.End();
    }

    trans3d Document::GetDocumentToWorld(void)const
    {
        return mDocumentToWorld;
    }

    void Document::SetDocumentToWorld(const trans3d & m)
    {
        mDocumentToWorld = m;
    }


    int Document::GetSpawnAreaCount()
    {
        return mState.mLoadingState == LoadingState::Loaded ? mPlayerManager.GetSpawnAreaCount() : 0;
    }

    int Document::GetSpawnArea()
    {
        return mState.mLoadingState == LoadingState::Loaded ? mPlayerManager.GetSpawnArea() : -1;
    }

    int Document::GetInitialSpawnArea()
    {
        return mState.mLoadingState == LoadingState::Loaded ? mPlayerManager.GetInitialSpawnArea() : -1;
    }

    int Document::GetInitialSpawnAreaLayerId(bool authored) const
    {
        if (mState.mLoadingState != LoadingState::Loaded)
            return -1;
        const Layer * layer = authored ? mSequence.GetInitialSpawnAreaBaseline() : mSequence.GetInitialSpawnArea();
        return layer != nullptr ? static_cast<int>(layer->GetID()) : -1;
    }

    bool Document::IsSpawnAreaAvailable(int spawnAreaId)
    {
        if (mState.mLoadingState != LoadingState::Loaded || mEvaluationRevision == 0 ||
            spawnAreaId < 0 || spawnAreaId >= GetSpawnAreaCount())
            return false;
        const Layer * layer = mPlayerManager.GetSpawnAreaLayer(spawnAreaId);
        return layer != nullptr && layer->GetWorldVisible();
    }

    int Document::GetAvailableSpawnAreaIds(int capacity, int * ids)
    {
        if (capacity < 0 || (capacity > 0 && ids == nullptr) ||
            mState.mLoadingState != LoadingState::Loaded || mEvaluationRevision == 0)
            return -1;
        int required = 0;
        for (int id = 0; id < GetSpawnAreaCount(); ++id)
        {
            if (!IsSpawnAreaAvailable(id)) continue;
            if (required < capacity) ids[required] = id;
            ++required;
        }
        return required;
    }

    void Document::GetSpawnAreaPoseState(int spawnAreaId, SpawnAreaPoseState & pose)
    {
        pose = {};
        if (spawnAreaId < 0 || spawnAreaId >= GetSpawnAreaCount()) return;
        SpawnAreaInfo info;
        GetSpawnAreaInfo(info, spawnAreaId);
        const trans3d & transform = info.mSpawnAreaToWorld;
        pose.posx = static_cast<float>(transform.mTranslation.x);
        pose.posy = static_cast<float>(transform.mTranslation.y);
        pose.posz = static_cast<float>(transform.mTranslation.z);
        pose.rotx = static_cast<float>(transform.mRotation.x);
        pose.roty = static_cast<float>(transform.mRotation.y);
        pose.rotz = static_cast<float>(transform.mRotation.z);
        pose.rotw = static_cast<float>(transform.mRotation.w);
        pose.sca = static_cast<float>(transform.mScale);
        pose.animated = info.mAnimated ? 1 : 0;
        pose.isFloorLevel = info.mIsFloorLevel ? 1 : 0;
        pose.locomotion = (info.mVolume.mAllowTranslationX ? 4 : 0) |
            (info.mVolume.mAllowTranslationY ? 2 : 0) | (info.mVolume.mAllowTranslationZ ? 1 : 0);
    }

    int Document::GetSpawnAreaSnapshot(SpawnAreaSnapshot & snapshot, int capacity, int * ids)
    {
        if (mTimelinePreview) return -4; // Main-scene poses are not evaluated in preview context.
        const int count = GetAvailableSpawnAreaIds(capacity, ids);
        if (count < 0) return -1;
        snapshot = {};
        snapshot.structSize = sizeof(SpawnAreaSnapshot);
        snapshot.structVersion = 1;
        snapshot.evaluationRevision = mEvaluationRevision;
        snapshot.requestedCommand = mRequestedPlaybackCommand;
        snapshot.completedCommand = mCompletedPlaybackCommand;
        snapshot.commandStatus = static_cast<int32_t>(mPlaybackRequestStatus);
        snapshot.chapter = GetCurrentChapter();
        const int active = GetSpawnArea();
        const int preferred = GetInitialSpawnArea();
        snapshot.activeId = active >= 0 && active < GetSpawnAreaCount() ? active : -1;
        snapshot.preferredId = preferred >= 0 && preferred < GetSpawnAreaCount() ? preferred : -1;
        snapshot.availableCount = count;
        snapshot.activeAvailable = IsSpawnAreaAvailable(snapshot.activeId) ? 1 : 0;
        snapshot.preferredAvailable = IsSpawnAreaAvailable(snapshot.preferredId) ? 1 : 0;
        snapshot.needsUpdate = GetSpawnAreaNeedsUpdate() ? 1 : 0;
        GetSpawnAreaPoseState(snapshot.activeId, snapshot.activePose);
        GetSpawnAreaPoseState(snapshot.preferredId, snapshot.preferredPose);
        return count;
    }

    bool Document::TrySetActiveSpawnAreaId(int spawnAreaId, uint64_t expectedEvaluationRevision,
        SpawnAreaPoseState & pose)
    {
        pose = {};
        if (mTimelinePreview || mPlaybackRequestStatus == PlaybackRequestStatus::Pending ||
            (expectedEvaluationRevision != 0 && expectedEvaluationRevision != mEvaluationRevision) ||
            !IsSpawnAreaAvailable(spawnAreaId))
            return false;
        GetSpawnAreaPoseState(spawnAreaId, pose);
        mPlayerManager.SetSpawnArea(spawnAreaId);
        return true;
    }

    bool Document::CanRequestPlaybackEvaluation() const
    {
        return mState.mLoadingState == LoadingState::Loaded && !mHidden &&
            mPlaybackRequestStatus != PlaybackRequestStatus::Pending;
    }

    uint64_t Document::BeginPlaybackEvaluationRequest()
    {
        mPlaybackRequestStatus = PlaybackRequestStatus::Pending;
        return ++mRequestedPlaybackCommand;
    }

    void Document::SetSpawnArea(int spawnAreaId)
    {
        if (spawnAreaId < 0 || spawnAreaId >= GetSpawnAreaCount()) return;
        iEndTimelinePreview(mLastCPUTime);
        mPlayerManager.SetSpawnArea(spawnAreaId);
    }

    const piImage* Document::GetSpawnAreaScreenshot(int spawnAreaId)
    {
        if (mState.mLoadingState != LoadingState::Loaded)
            return nullptr;
        const Layer *layer = mPlayerManager.GetSpawnAreaLayer(spawnAreaId);
        if (layer == nullptr || layer->GetType() != Layer::Type::SpawnArea || layer->GetImplementation() == nullptr)
            return nullptr;
        const LayerSpawnArea* layerSpawnArea = (LayerSpawnArea*)layer->GetImplementation();

        return layerSpawnArea->GetScreenshot();
    }

    void Document::GetSpawnAreaInfo(SpawnAreaInfo& info, int spawnAreaId)
    {
        info = SpawnAreaInfo{};
        if (mState.mLoadingState != LoadingState::Loaded)
            return;
        const Layer *layer = mPlayerManager.GetSpawnAreaLayer(spawnAreaId);
        if (layer == nullptr || layer->GetType() != Layer::Type::SpawnArea || layer->GetImplementation() == nullptr)
            return;
        const LayerSpawnArea* layerSpawnArea = (LayerSpawnArea*)layer->GetImplementation();
        info.mName = layer->GetName().GetS();
        info.mVersion = layerSpawnArea->GetVersion();
        info.mLayerId = static_cast<int>(layer->GetID());
        info.mIsFloorLevel = layerSpawnArea->GetTracking() == LayerSpawnArea::TrackingLevel::Floor;
        info.mSpawnAreaToWorld = layer->GetTransformToWorld();
        info.mVolume = layerSpawnArea->GetVolume();

        const bool isSelfAnimated = layer->GetNumAnimKeys(Layer::AnimProperty::Transform) > 1;
        bool areParentsAnimated = false;
        Layer* parent = layer->GetParent();
        while (parent != nullptr)
        {
            if (parent->GetNumAnimKeys(Layer::AnimProperty::Transform) > 1)
            {
                areParentsAnimated = true;
                break;
            }
            parent = parent->GetParent();
        }
        info.mAnimated = isSelfAnimated || areParentsAnimated;
    }

    bool Document::GetSpawnAreaNeedsUpdate()
    {
        return mSequence.GetSpawnAreaNeedsUpdate();
    }

    void Document::SetSpawnAreaNeedsUpdate(bool state)
    {
        mSequence.SetSpawnAreaNeedsUpdate(state);
    }

    void Document::GetTime(piTick now, piTick * timeSinceStart, piTick * timeSinceStop)
    {
        mPlayerManager.GetTime(mTimelinePreview ? mTimelinePreview->mainCPUTime : now, timeSinceStart, timeSinceStop);
    }

    int32_t Document::SetPlaybackRange(int64_t start, int64_t end)
    {
        if (start < 0 || (end <= start && (start != 0 || end != 0))) return -2;
        if (end != 0)
        {
            if (mState.mLoadingState != LoadingState::Loaded || !mSequence.GetRoot() || !mEvaluationRevision) return -4;
            const int64_t duration = piTick::CastInt(mSequence.GetRoot()->GetDuration());
            if (duration > 0 && end > duration) return -2;
        }
        mRangeStart = start;
        mRangeEnd = end;
        return 0;
    }

    void Document::SetTime(piTick now, piTick timeSinceStart, piTick timeSinceStop)
    {
        if (mState.mLoadingState != LoadingState::Loaded ||
            !mPlayerManager.GetIsPlaying() || mSequence.GetRoot() == nullptr)
            return;
        iEndTimelinePreview(now);
        mPlayerManager.SetTime(now, timeSinceStart, timeSinceStop);
        // A seek resets keyed playback state. Evaluate its requested pose now,
        // before a subsequent queued Pause can suppress the ordinary update.
        // Update also preserves an existing pause, as the tracked seek path does.
        mPlayerManager.Update(now, true);
        mLastCPUTime = now;
        ++mEvaluationRevision;
    }

    //----------------------------------------------------

    Document::PlaybackState Document::GetPlaybackState(void)
    {
        return mState.mPlaybackState;
    }

    Sequence *Document::GetSequence(void)
    {
        return &mSequence;
    }


    Document::LoadingState Document::GetLoadingState(void)
    {
        LoadingState res;
        mState.mMutex.Lock();
        res = mState.mLoadingState;
        mState.mMutex.UnLock();
        return res;
    }

    Document::ErrorState Document::GetErrorState(void)
    {
        ErrorState res;
        mState.mMutex.Lock();
        res = mState.mErrorState;
        mState.mMutex.UnLock();
        return res;
    }

    //----------------------------------------------------

    bool Document::UpdateStateCPU(
        LayerRendererSound *layerRenderSound,
        LayerRendererPaint *layerPaintRender,
        LayerRendererPicture *layerRenderPicture,
        LayerRendererModel *layerRendererModel,
        Drawing::ColorSpace colorSpace,
        Drawing::PaintRenderingTechnique renderingTechnique,
        piSoundEngine* soundEngine, piLog *log, const piTick now,
        const Command * command, const Command * queuedCommand)
    {
        mLastCPUTime = now;
        if (mTimelinePreview && mTimelinePreview->exitRequested && !HasPendingEdits()) iEndTimelinePreview(now);
        // Ordinary host commands explicitly return to main-scene playback.
        if (mTimelinePreview && command != nullptr && command->mType != Command::Type::None &&
            command->mType != Command::Type::AuthoringCommit)
            iEndTimelinePreview(now);
        const bool trackedCommand = mPlaybackRequestStatus == PlaybackRequestStatus::Pending &&
            command != nullptr &&
            (command->mType == Command::Type::RequestSetChapter ||
             command->mType == Command::Type::RequestSetTime) &&
            command->mEvaluationRequest == mRequestedPlaybackCommand;
        bool trackedCommandApplied = false;
        bool pausedInRange = false;
        // The clock advances up to the pause request too. Wrap it before freezing
        // the clock, while still allowing explicit seeks outside the range.
        auto wrapPlayback = [this, now]()
        {
            if (mRangeEnd == 0 || mTimelinePreview) return;
            Layer * root = mSequence.GetRoot();
            if (!root->GetPlaying() || root->HasStopTime()) return;
            const int64_t tick = piTick::CastInt(root->GetTimelineElapsed(now));
            if (tick >= mRangeStart && tick < mRangeEnd) return;
            const int64_t offset = tick < mRangeStart ? 0 :
                (tick - mRangeStart) % (mRangeEnd - mRangeStart);
            mPlayerManager.SetTime(now, piTick(mRangeStart + offset), piTick(0));
        };
        const bool trackedStillQueued = queuedCommand != nullptr &&
            (queuedCommand->mType == Command::Type::RequestSetChapter ||
             queuedCommand->mType == Command::Type::RequestSetTime) &&
            queuedCommand->mEvaluationRequest == mRequestedPlaybackCommand;
        if (mPlaybackRequestStatus == PlaybackRequestStatus::Pending &&
            !trackedCommand && !trackedStillQueued)
        {
            // A legacy command may replace the existing single command slot.
            mCompletedPlaybackCommand = mRequestedPlaybackCommand;
            mPlaybackRequestStatus = PlaybackRequestStatus::Superseded;
        }

        // Authoring work enters through the same per-document command slot as playback and
        // loading commands. ABI mutation calls only copy into the open batch.
        if (mEditing && mState.mLoadingState == LoadingState::Loaded && command != nullptr &&
            command->mType == Command::Type::AuthoringCommit)
            iPrepareAuthoringCommit(layerPaintRender, log);

        //======================================================================
        // 1. process loading commands
        //======================================================================

        if (command != nullptr)
        {
            if (command->mType == Command::Type::Load)
            {
                if (mState.mLoadingState == Document::LoadingState::LoadingPending || mState.mLoadingState == Document::LoadingState::UnloadingCompleted)
                {
                    iInvalidateAuthoringSession();
                    mState.mLoadingState = LoadingState::LoadingPending;
                    mMemoryData = command->mMemoryData;
                    mMemorySize = command->mMemorySize;
                    if (!mFileName.Copy(&command->mStrArg))
                        return false;
                    mFileType = command->mFileType;
                }
            }
            else if (command->mType == Command::Type::Unload)
            {
                if (mState.mLoadingState == Document::LoadingState::Loaded)
                {
                    iInvalidateAuthoringSession();
                    if (IsLoadingAsync(&mSequence))
                    {
                        StopLoadingAsync(&mSequence);
                        mState.mLoadingState = LoadingState::StopingLoadingAsync;
                    }
                    else
                    {
                        mPlayerManager.Exit();
                        mState.mLoadingState = LoadingState::UnloadingGPU;
                    }
                }
            }
        }

        //======================================================================
        // 2. process loading state machine
        //======================================================================

        const LoadingState st = mState.mLoadingState;
        if (st == LoadingState::LoadingPending)
        {
            mState.mLoadingState = LoadingState::LoadingCPU;

            mSequence.GetImportState().continueLoading.store(true);
            auto loadActivity = std::make_shared<ImportActivity>(&mSequence);
            std::thread loadingThread([this, log, soundEngine, layerPaintRender, layerRenderPicture, layerRenderSound, layerRendererModel, colorSpace, renderingTechnique, loadActivity = std::move(loadActivity)]() mutable
            {
                const bool loaded = iLoadCPU(log, soundEngine, layerPaintRender, layerRenderPicture, layerRenderSound, layerRendererModel, colorSpace, renderingTechnique);
                if (!loaded) mState.mErrorState = ErrorState::FailedCPU;
                loadActivity.reset();
                // Publish completion last: unloading can reclaim this Document immediately.
                mState.mLoadingState = loaded ? LoadingState::LoadingSPU : LoadingState::UnloadingCompleted;
            });

            loadingThread.detach();
        }
        else if (st == LoadingState::LoadingCPU)
        {
            // do nothing, keep waiting
        }
        else if (st == LoadingState::LoadingSPU)
        {
            //LoadSPU(&mLayerRenderSound, mSoundEngine, mLog);
            if (!iLoadSPU(layerRenderSound, soundEngine, log))
            {
                mState.mLoadingState = LoadingState::UnloadingCPU;
                mState.mErrorState = ErrorState::FailedSPU;
            }
            else
            {
                mState.mLoadingState = LoadingState::LoadingGPU;
            }
        }
        else if (st == LoadingState::LoadingGPU)
        {
            // do nothing, handled in UpdateStateGPU
        }
        else if (st == LoadingState::LoadingComplete)
        {
            size_t defaults = 0;
            const bool counted = mSequence.Recurse([&](Layer * layer, int, int, bool) {
                const size_t count = iDefaultActionCount(layer);
                if (count > SIZE_MAX - defaults) return false;
                defaults += count; return true;
            }, false, false, false, false);
            if (!counted || !mSequence.PrepareDefaultActionCapacity(defaults))
            {
                log->Printf(LT_ERROR, L"[IMM_ACTION_DEFAULT] Could not prepare initial action history");
                mState.mErrorState = ErrorState::FailedCPU;
                mState.mLoadingState = LoadingState::UnloadingGPU;
                return false;
            }
            // after a new document is loaded
            // update the viewer position in player to rencenter
            // the player needs to save this to do origin calibration when changing spawn areas
            mPlayerManager.Enter(&mSequence, now );
            if (mHidden)
            {
                // Match Hide()/Show(): hold the initial pose while the host places the reference.
                mWasPaused = mPlayerManager.GetIsPaused();
                if (!mWasPaused) mPlayerManager.Pause(now);
            }
            mState.mLoadingState = LoadingState::Loaded;
        }
        else if (st == LoadingState::Loaded)
        {
        }
        else if (st == LoadingState::StopingLoadingAsync)
        {
            // wait for the loading thread to finish
            if (!IsLoadingAsync(&mSequence))
            {
                mPlayerManager.Exit();
                mState.mLoadingState = LoadingState::UnloadingGPU;
            }
        }
        else if (st == LoadingState::UnloadingGPU)
        {
            // do nothing, handled in UpdateStateGPU
        }
        else if (st == LoadingState::UnloadingSPU)
        {
            iUnloadSPU(layerRenderSound, soundEngine, log);
            mState.mLoadingState = LoadingState::UnloadingCPU;
        }
        else if (st == LoadingState::UnloadingCPU)
        {
            iUnloadCPU(log, layerPaintRender, layerRenderPicture, layerRendererModel);
            mState.mLoadingState = LoadingState::UnloadingCompleted;
        }
        else if (st == LoadingState::UnloadingCompleted)
        {
            // do nothing
        }



        //======================================================================
        // 3. process playback commands
        //======================================================================
        if (command != nullptr)
        {
            if (command->mType == Command::Type::SkipForward)
            {
                if (mState.mLoadingState == LoadingState::Loaded)
                {
                    mPlayerManager.SkipForward(now);
                }
            }
            else if (command->mType == Command::Type::SkipBack)
            {
                if (mState.mLoadingState == LoadingState::Loaded)
                {
                    mPlayerManager.SkipBack(now);
                }
            }
            else if (trackedCommand)
            {
                if (mState.mLoadingState == LoadingState::Loaded && !mHidden)
                {
                    if (command->mType == Command::Type::RequestSetChapter)
                        trackedCommandApplied = mPlayerManager.SetChapter(now,
                            static_cast<size_t>(command->mIntArg));
                    else
                    {
                        mPlayerManager.SetTime(now, piTick(command->mSeekStartTicks),
                            piTick(command->mSeekStopTicks));
                        trackedCommandApplied = true;
                    }
                }
            }
            else if (command->mType == Command::Type::SetChapter)
            {
                if (mState.mLoadingState == LoadingState::Loaded)
                {
                    mPlayerManager.SetChapter(now, static_cast<size_t>(command->mIntArg));
                }
            }
            else if (command->mType == Command::Type::Pause)
            {
                if (mState.mLoadingState == LoadingState::Loaded && !mHidden)
                {
                    const bool isPaused = mPlayerManager.GetIsPaused();
                    if (!isPaused)
                    {
                        if (command->mIntArg != 0)
                        {
                            mPlayerManager.Pause(piTick(static_cast<int64_t>(command->mIntArg)));
                        }
                        else
                        {
                            pausedInRange = mRangeEnd > 0 && !mTimelinePreview;
                            if (pausedInRange) wrapPlayback();
                            mPlayerManager.Pause(now);
                        }
                    }
                }
            }
            else if (command->mType == Command::Type::Resume)
            {
                if (mState.mLoadingState == LoadingState::Loaded && !mHidden)
                {
                    const bool isPaused = mPlayerManager.GetIsPaused();
                    if (isPaused)
                    {
                        if (command->mIntArg != 0)
                        {
                            mPlayerManager.Resume(piTick(static_cast<int64_t>(command->mIntArg)));
                        }
                        else
                        {
                            mPlayerManager.Resume(now);
                        }
                    }
                }
            }
            else if (command->mType == Command::Type::Show)
            {
                if (mState.mLoadingState == LoadingState::Loaded)
                {
                    mHidden = false;
                    if( !mWasPaused )
                    {
                        mPlayerManager.Resume(now);
                    }
                }
            }
            else if (command->mType == Command::Type::Hide)
            {
                if (mState.mLoadingState == LoadingState::Loaded)
                {
                    const bool isPaused = mPlayerManager.GetIsPaused();
                    if (!isPaused)
                    {
                        mPlayerManager.Pause(now);
                    }
                    mWasPaused = isPaused;
                    mHidden = true;
                }
            }
            else if (command->mType == Command::Type::Continue)
            {
                if (mState.mLoadingState == LoadingState::Loaded)
                {
                    mPlayerManager.Continue(now);
                }
            }
            else if (command->mType == Command::Type::Restart)
            {
                if (mState.mLoadingState == LoadingState::Loaded)
                {
                    mPlayerManager.Restart(now);
                }
            }
        }


        {
            if (mState.mLoadingState != LoadingState::Loaded) mState.mPlaybackState = PlaybackState::PausedAndHidden;
            else if (mHidden) mState.mPlaybackState = PlaybackState::PausedAndHidden;
            else if (mTimelinePreview) mState.mPlaybackState = mTimelinePreview->playing ? PlaybackState::Playing : PlaybackState::Paused;
            else if (mPlayerManager.GetIsFinished()) mState.mPlaybackState = PlaybackState::Finished;  // story has reached the end, need to check this before waiting!!!
            else if (mPlayerManager.GetIsPaused()) mState.mPlaybackState = PlaybackState::Paused;
            else if (mPlayerManager.GetIsWaiting()) mState.mPlaybackState = PlaybackState::Waiting;   // story driven pause/wait to proceed, still playing
            else
                mState.mPlaybackState = PlaybackState::Playing;
        }

        const bool shouldRender = mState.mLoadingState == Document::LoadingState::Loaded && mState.mPlaybackState != Document::PlaybackState::PausedAndHidden;


        //======================================================================
        // 4. animation
        //======================================================================

        if (shouldRender)
        {
            if (mTimelinePreview)
            {
                if (mTimelinePreview->playing) iEvaluateTimelinePreview(now, log);
            }
            else if (mPlayerManager.GetIsPlaying())
            {
                const bool evaluatePaused = trackedCommandApplied || pausedInRange;
                const bool evaluates = !mPlayerManager.GetIsPaused() || evaluatePaused;
                if (!mPlayerManager.GetIsPaused()) wrapPlayback();
                mPlayerManager.Update(now, evaluatePaused);
                if (evaluates) ++mEvaluationRevision;
            }
        }


        if (trackedCommand)
        {
            mCompletedPlaybackCommand = mRequestedPlaybackCommand;
            mPlaybackRequestStatus = trackedCommandApplied && shouldRender &&
                mPlayerManager.GetIsPlaying() ? PlaybackRequestStatus::Applied :
                PlaybackRequestStatus::Rejected;
        }

        if (!shouldRender && mState.mLoadingState == LoadingState::Loaded && layerRenderSound && soundEngine)
        {
            // Hidden references stay loaded for undo, but no longer reach visible GlobalWork.
            // Reconcile their voices here on every CPU tick, including pending/rejected pauses,
            // without changing authored sound intent or restarting the cursor when shown again.
            mSequence.Recurse([&](Layer * layer, int, int, bool) {
                if (layer->GetType() == Layer::Type::Sound)
                    layerRenderSound->PauseMainVoice(soundEngine, layer);
                return true;
            }, false, false, false, false);
        }

        // should we animate+render?
        return shouldRender;
    }

    bool Document::UpdateStateGPU(LayerRendererPaint *layerPaintRender,  LayerRendererPicture *layerRenderPicture, LayerRendererModel *layerRenderModel,
        piRenderer* renderer, piLog *log, Drawing::ColorSpace colorSpace, LayerRendererSound *sounds, piSoundEngine *engine)
    {
        Document::LoadingState st = mState.mLoadingState;
        if (st == LoadingState::Loaded && !HasPendingEdits() && !mRetainedPaint.empty())
            iReleaseDiscardedPaint(layerPaintRender, layerRenderPicture, layerRenderModel, renderer, log);
        if (mEditing && st == LoadingState::Loaded && mPendingPresentation.mRevision != 0)
        {
#if defined(ANDROID)
            // Stage edits in the same layout used on their first visible frame.
            if (layerPaintRender) layerPaintRender->SetEditorViewFade(EditorViewFade());
#endif
            const uint64_t revision = mPendingPresentation.mRevision;
            AuthoringCommitStatus * status = iFindCommitStatus(revision);
            if ((mPendingPresentation.mIsCreation || mPendingPresentation.mIsDeletion ||
                !mPendingPresentation.mDrawingUpdates.empty() ||
                (mPendingPresentation.mReplacement != nullptr && !mPendingPresentation.mIsLayerCreation)) &&
                IsLoadingAsync(&mSequence))
            {
                iRejectCommit(revision, -7, 0, mPendingPresentation.mObject);
                iDiscardPendingPresentation(layerPaintRender, renderer, log);
                return mState.mPlaybackState != PlaybackState::PausedAndHidden;
            }
            if (mPendingPresentation.mHasFrameSequence && std::getenv("IMM_LIVE_EDIT_HOLD_FRAME_SEQUENCE") != nullptr)
                return mState.mPlaybackState != PlaybackState::PausedAndHidden;
            if (mPendingPresentation.mHasFrameSequence && std::getenv("IMM_LIVE_EDIT_FAIL_PRESENT") != nullptr)
            {
                iRejectCommit(revision, -10, 0, mPendingPresentation.mObject);
                iDiscardPendingPresentation(layerPaintRender, renderer, log);
                return mState.mPlaybackState != PlaybackState::PausedAndHidden;
            }
            if (mPendingPresentation.mHasPreparedSpawnAreas &&
                !mPlayerManager.PrepareSpawnAreaPublication(
                    static_cast<uint32_t>(mPendingPresentation.mPreparedSpawnAreas.size())))
            {
                iRejectCommit(revision, -5, 0, mPendingPresentation.mObject);
                iDiscardPendingPresentation(layerPaintRender, renderer, log);
                return mState.mPlaybackState != PlaybackState::PausedAndHidden;
            }
            if (!mPendingPresentation.mStrokeColors.empty())
            {
                if (std::getenv("IMM_LIVE_EDIT_HOLD_GPU_PREPARED"))
                    return mState.mPlaybackState != PlaybackState::PausedAndHidden;
                if (layerPaintRender == nullptr || !layerPaintRender->PresentStrokeColors(renderer,
                    mPendingPresentation.mActive, mPendingPresentation.mStrokeColors, revision, log))
                    iRejectCommit(revision, -10, 0, mPendingPresentation.mObject);
                else
                {
                    if (mRetainStrokePoints)
                    {
                        auto *drawing = static_cast<DrawingStatic *>(mPendingPresentation.mActive);
                        drawing->mSourceBytes = 0;
                        for (const auto &edit : mPendingPresentation.mStrokeColors)
                        {
                            auto &points = (*drawing->mSources)[edit.strokeIndex]->mPoints;
                            for (size_t i = 0; i < points.size(); ++i)
                            {
                                const float *rgba = edit.rgba.data() + 4 * i;
                                points[i].mCol = vec3(rgba[0], rgba[1], rgba[2]);
                                points[i].mAlpha = rgba[3];
                            }
                        }
                    }
                    mPreparedRevision = mPresentedRevision = revision;
                    if (status != nullptr)
                        iSetCommitState(status, AuthoringCommitState::Presented);
                }
                mPendingPresentation = PendingPresentation{};
            }
            else if (mPendingPresentation.mIsLayerReparent)
            {
                Layer * layer = mPendingPresentation.mLayer;
                Layer * parent = mPendingPresentation.mLayerCreationParent;
                Layer * previousParent = mPendingPresentation.mLayerPreviousParent;
                const uint64_t layerId = mPendingPresentation.mObject;
                bool published = layer != nullptr && parent != nullptr &&
                    previousParent != nullptr;
                if (published && parent == previousParent)
                {
                    published = parent->ReorderPublishedChild(
                        layer, mPendingPresentation.mLayerChildIndex);
                }
                else if (published)
                {
                    const bool removed = previousParent->RemovePublishedChild(layer);
                    published = removed;
                    if (removed)
                    {
                        layer->SetPublishedParent(parent);
                        published = parent->InsertPreparedChild(
                            layer, mPendingPresentation.mLayerChildIndex);
                    }
                    if (!published && removed)
                    {
                        layer->SetPublishedParent(previousParent);
                        previousParent->InsertPreparedChild(
                            layer, mPendingPresentation.mLayerPreviousChildIndex);
                    }
                }
                if (!published)
                {
                    iRejectCommit(revision, -6, 0, layerId);
                    mPendingPresentation = PendingPresentation{};
                }
                else
                {
                    for (const std::unique_ptr<PreparedLayerFullName> & prepared :
                        mPendingPresentation.mPreparedLayerFullNames)
                        prepared->Publish();
                    const bool changedParent = parent != previousParent;
                    iPublishPreparedSpawnAreaCache();
                    mPendingPresentation = PendingPresentation{};
                    if (status != nullptr)
                        iSetCommitState(status, AuthoringCommitState::Presented);
                    mSceneEdited = true;
                    mPresentedRevision = revision;
                    log->Printf(LT_MESSAGE,
                        L"[IMM_LIVE_EDIT] presented revision=%llu %lsLayer=%llu",
                        static_cast<unsigned long long>(revision),
                        changedParent ? L"reparented" : L"reordered",
                        static_cast<unsigned long long>(layerId));
                }
            }
            else if (mPendingPresentation.mIsLayerDeletion)
            {
                Layer * layer = mPendingPresentation.mLayer;
                Layer * parent = mPendingPresentation.mLayerCreationParent;
                const uint64_t layerId = mPendingPresentation.mObject;
                auto & drawings = mPendingPresentation.mDeletedDrawings;
                const bool merging = mPendingPresentation.mReplacement != nullptr;
                if (merging && (mTimelinePreview || !layerPaintRender ||
                    !layerPaintRender->PrepareDrawingReplacementInGPU(renderer, mPendingPresentation.mRendererToken, log)))
                {
                    iRejectCommit(revision, -10, 0, layerId);
                    iDiscardPendingPresentation(layerPaintRender, renderer, log);
                    return mState.mPlaybackState != PlaybackState::PausedAndHidden;
                }
                // Publication is serialized on the render thread. Recheck the
                // complete retirement budget immediately before any ownership change.
                if (!drawings.empty() && (layerPaintRender == nullptr ||
                    !layerPaintRender->PrepareDrawingsDeletion(drawings.data(),
                        static_cast<uint32_t>(drawings.size()), log)))
                {
                    iRejectCommit(revision, -5, 0, layerId);
                    iDiscardPendingPresentation(layerPaintRender, renderer, log);
                    return mState.mPlaybackState != PlaybackState::PausedAndHidden;
                }
                if (merging) drawings.pop_back();
                const auto & retiringLayers = mPendingPresentation.mDeletedLayers;
                const auto retiringCount = static_cast<uint32_t>(retiringLayers.size());
                for (Layer * deleted : retiringLayers)
                {
                    if ((deleted->GetType() == Layer::Type::Picture &&
                        static_cast<LayerPicture *>(deleted->GetImplementation())->GetGpuId() != -1 &&
                        (!layerRenderPicture || !renderer)) ||
                        (deleted->GetType() == Layer::Type::Model &&
                        static_cast<LayerModel *>(deleted->GetImplementation())->GetGpuId() != -1 &&
                        (!layerRenderModel || !renderer)))
                    {
                        iRejectCommit(revision, -10, 0, layerId);
                        iDiscardPendingPresentation(layerPaintRender, renderer, log);
                        return mState.mPlaybackState != PlaybackState::PausedAndHidden;
                    }
                }
                bool removed = layer != nullptr && parent != nullptr &&
                    mSequence.CanRemovePublishedLayers(retiringLayers.data(), retiringCount) &&
                    parent->RemovePublishedChild(layer);
                if (removed && merging && !layerPaintRender->PresentDrawingReplacement(
                    mPendingPresentation.mActive, mPendingPresentation.mReplacement.get(),
                    mPendingPresentation.mRendererToken, revision, log))
                {
                    parent->InsertPreparedChild(
                        layer, mPendingPresentation.mLayerPreviousChildIndex);
                    removed = false;
                }
                if (!removed)
                {
                    iRejectCommit(revision, merging ? -10 : -6, 0, layerId);
                    iDiscardPendingPresentation(layerPaintRender, renderer, log);
                }
                else
                {
                    if (merging) mPendingPresentation.mReplacement.release();
                    mSequence.RemovePreparedLayers(retiringLayers.data(), retiringCount);
                    iPublishPreparedSpawnAreaCache();
                    for (Layer * deleted : mPendingPresentation.mDeletedLayers)
                    {
                        if (deleted->GetType() == Layer::Type::Picture && layerRenderPicture && renderer)
                        {
                            layerRenderPicture->UnloadInGPU(renderer, nullptr, log, deleted);
                            layerRenderPicture->UnloadInCPU(log, deleted);
                        }
                        if (deleted->GetType() == Layer::Type::Model && layerRenderModel && renderer)
                        {
                            layerRenderModel->UnloadInGPU(renderer, nullptr, log, deleted);
                            layerRenderModel->UnloadInCPU(log, deleted);
                        }
                        if (deleted->GetType() == Layer::Type::Paint)
                            static_cast<LayerPaintStatic *>(deleted->GetImplementation())->ReleaseDrawingsForRetirement();
                    }
                    for (Drawing * drawing : drawings)
                        layerPaintRender->PresentDrawingDeletion(drawing, log);
                    for (size_t i = 0; i < mDrawingHandles.size();)
                    {
                        const Layer * owner = mDrawingHandles[i].mLayer;
                        bool deleted = false;
                        for (Layer * candidate : mPendingPresentation.mDeletedLayers)
                            deleted = deleted || candidate == owner;
                        if (deleted) mDrawingHandles.erase(mDrawingHandles.begin() + i);
                        else ++i;
                    }
                    const uint32_t retiredDrawingCount = static_cast<uint32_t>(drawings.size());
                    layer->Deinit(log);
                    const uint32_t deletedLayerCount = static_cast<uint32_t>(
                        mPendingPresentation.mDeletedLayers.size());
                    for (auto deleted = mPendingPresentation.mDeletedLayers.rbegin();
                        deleted != mPendingPresentation.mDeletedLayers.rend(); deleted++)
                        delete *deleted;
                    iRefreshSoundMonitors(mSequence.GetRoot());
                    mPendingPresentation = PendingPresentation{};
                    if (status != nullptr)
                        iSetCommitState(status, AuthoringCommitState::Presented);
                    mSceneEdited = true;
                    mPresentedRevision = revision;
                    log->Printf(LT_MESSAGE,
                        L"[IMM_LIVE_EDIT] presented revision=%llu deletedGroupLayer=%llu subtreeLayers=%u retiredDrawings=%u",
                        static_cast<unsigned long long>(revision),
                        static_cast<unsigned long long>(layerId), deletedLayerCount, retiredDrawingCount);
                }
            }
            else if (mPendingPresentation.mIsLayerCreation)
            {
                Layer * parent = mPendingPresentation.mLayerCreationParent;
                Layer * created = mPendingPresentation.mCreatedLayer.get();
                const uint64_t layerId = mPendingPresentation.mObject;
                const bool paintCreation = mPendingPresentation.mHasPaintCreationRendererToken;
                if (paintCreation && std::getenv("IMM_LIVE_EDIT_HOLD_PAINT_CREATION") != nullptr)
                    return mState.mPlaybackState != PlaybackState::PausedAndHidden;
                if (paintCreation)
                {
                    auto * paint = created != nullptr ?
                        static_cast<LayerPaintStatic *>(created->GetImplementation()) : nullptr;
                    if (paint == nullptr || layerPaintRender == nullptr ||
                        !layerPaintRender->PrepareDrawingReplacementInGPU(renderer, mPendingPresentation.mRendererToken, log))
                    {
                        iRejectCommit(revision, -10, 0, layerId);
                        iDiscardPendingPresentation(layerPaintRender, renderer, log);
                        return mState.mPlaybackState != PlaybackState::PausedAndHidden;
                    }
                    if (status != nullptr)
                        iSetCommitState(status, AuthoringCommitState::Prepared);
                    mPreparedRevision = revision;
                    if (!layerPaintRender->PresentDrawingCreation(paint->GetDrawing(0),
                        mPendingPresentation.mReplacement.get(), mPendingPresentation.mRendererToken, revision, log))
                    {
                        iRejectCommit(revision, -10, 0, layerId);
                        iDiscardPendingPresentation(layerPaintRender, renderer, log);
                        return mState.mPlaybackState != PlaybackState::PausedAndHidden;
                    }
                }
                bool published = parent != nullptr && created != nullptr &&
                    mSequence.PublishPreparedLayer(created);
                const uint32_t index = mPendingPresentation.mLayerChildIndex;
                if (published && !(index == parent->GetNumChildren() ? parent->PublishPreparedChild(created) :
                                  parent->InsertPreparedChild(created, index)))
                {
                    mSequence.RollbackPreparedLayer(created);
                    published = false;
                }
                if (!published)
                {
                    iRejectCommit(revision, -5, 0, layerId);
                    iDiscardPendingPresentation(layerPaintRender, renderer, log);
                }
                else
                {
                    if (paintCreation)
                    {
                        mDrawingHandles.push_back(DrawingHandleEntry{
                            mPendingPresentation.mCreatedPaintDrawingHandle, created, 0 });
                        mPendingPresentation.mReplacement->Deinit();
                    }
                    const bool spawnCreation = created->GetType() == Layer::Type::SpawnArea;
                    const bool soundCreation = created->GetType() == Layer::Type::Sound;
                    const bool pictureCreation = created->GetType() == Layer::Type::Picture;
                    if (soundCreation)
                    {
                        mHasAudio = true;
                        iRefreshSoundMonitors(mSequence.GetRoot());
                    }
                    iPublishPreparedSpawnAreaCache();
                    mPendingPresentation.mCreatedLayer.release();
                    mPendingPresentation = PendingPresentation{};
                    if (status != nullptr)
                        iSetCommitState(status, AuthoringCommitState::Presented);
                    mSceneEdited = true;
                    mPresentedRevision = revision;
                    if (spawnCreation)
                        log->Printf(LT_MESSAGE,
                            L"[IMM_LIVE_EDIT] presented revision=%llu createdSpawnLayer=%llu",
                            static_cast<unsigned long long>(revision), static_cast<unsigned long long>(layerId));
                    else if (soundCreation)
                        log->Printf(LT_MESSAGE, L"[IMM_SOUND_IMPORT] presented revision=%llu createdSoundLayer=%llu",
                            static_cast<unsigned long long>(revision), static_cast<unsigned long long>(layerId));
                    else if (pictureCreation)
                        log->Printf(LT_MESSAGE, L"[IMM_PICTURE_IMPORT] presented revision=%llu createdPictureLayer=%llu",
                            static_cast<unsigned long long>(revision), static_cast<unsigned long long>(layerId));
                    else if (paintCreation)
                        log->Printf(LT_MESSAGE,
                            L"[IMM_LIVE_EDIT] presented revision=%llu createdPaintLayer=%llu",
                            static_cast<unsigned long long>(revision), static_cast<unsigned long long>(layerId));
                    else
                        log->Printf(LT_MESSAGE,
                            L"[IMM_LIVE_EDIT] presented revision=%llu createdGroupLayer=%llu",
                            static_cast<unsigned long long>(revision), static_cast<unsigned long long>(layerId));
                }
            }
            else if (mPendingPresentation.mIsSpawnAreaEdit)
            {
                Layer * layer = mPendingPresentation.mLayer;
                const uint64_t layerId = mPendingPresentation.mObject;
                LayerSpawnArea * spawnArea = layer != nullptr &&
                    layer->GetType() == Layer::Type::SpawnArea ?
                    (LayerSpawnArea *)layer->GetImplementation() : nullptr;
                if (spawnArea == nullptr)
                {
                    iRejectCommit(revision, layer == nullptr ? -1 : -3, 0, layerId);
                    mPendingPresentation = PendingPresentation{};
                }
                else
                {
                    layer->mEditedSpawn = true;
                    if (mPendingPresentation.mSpawnThumbnail)
                        spawnArea->editedThumbnail = std::move(mPendingPresentation.mSpawnThumbnail);
                    else
                    {
                        spawnArea->SetCanonical(mPendingPresentation.mSpawnAreaVolume,
                            mPendingPresentation.mSpawnAreaTracking);
                        layer->SetCanonicalTransform(mPendingPresentation.mSpawnAreaTransform);
                    }
                    mSequence.SetSpawnAreaNeedsUpdate(true);
                    mPendingPresentation = PendingPresentation{};
                    if (status != nullptr)
                        iSetCommitState(status, AuthoringCommitState::Presented);
                    mSceneEdited = true;
                    mPresentedRevision = revision;
                    log->Printf(LT_MESSAGE,
                        L"[IMM_LIVE_EDIT] presented revision=%llu spawnAreaLayer=%llu",
                        static_cast<unsigned long long>(revision),
                        static_cast<unsigned long long>(layerId));
                }
            }
            else if (mPendingPresentation.mIsInitialSpawnAreaEdit)
            {
                Layer * layer = mPendingPresentation.mLayer;
                const uint64_t layerId = mPendingPresentation.mObject;
                if (layer == nullptr || layer->GetType() != Layer::Type::SpawnArea)
                {
                    iRejectCommit(revision, layer == nullptr ? -1 : -3, 0, layerId);
                    mPendingPresentation = PendingPresentation{};
                }
                else
                {
                    mSequence.SetInitialSpawnArea(layer);
                    mSequence.SetSpawnAreaNeedsUpdate(true);
                    mPendingPresentation = PendingPresentation{};
                    if (status != nullptr)
                        iSetCommitState(status, AuthoringCommitState::Presented);
                    mSceneEdited = true;
                    mPresentedRevision = revision;
                    log->Printf(LT_MESSAGE,
                        L"[IMM_LIVE_EDIT] presented revision=%llu initialSpawnAreaLayer=%llu",
                        static_cast<unsigned long long>(revision),
                        static_cast<unsigned long long>(layerId));
                }
            }
            else if (mPendingPresentation.mIsAnimationKeyEdit)
            {
                Layer * layer = mPendingPresentation.mLayer;
                const uint64_t layerId = mPendingPresentation.mObject;
                const Layer::AnimProperty property = mPendingPresentation.mAnimationProperty;
                auto & tracks = mPendingPresentation.mTracks;
                auto & additional = mPendingPresentation.mAdditionalTracks;
                for (const auto & other : additional)
                {
                    const int32_t result = iValidateAnimationKeyTarget(&mSequence, other.layer, property);
                    if (result != 0)
                    {
                        iRejectCommit(revision, result, 0, other.id);
                        mPendingPresentation = PendingPresentation{};
                        return mState.mPlaybackState != PlaybackState::PausedAndHidden;
                    }
                }
                for (unsigned i = 0; i < static_cast<unsigned>(Layer::AnimProperty::MAX); ++i)
                {
                    const auto channel = static_cast<Layer::AnimProperty>(i);
                    if (!tracks.Has(channel)) continue;
                    const int32_t result = iValidateAnimationKeyTarget(&mSequence, layer, channel);
                    if (result != 0)
                    {
                        iRejectCommit(revision, result, 0, layerId);
                        mPendingPresentation = PendingPresentation{};
                        return mState.mPlaybackState != PlaybackState::PausedAndHidden;
                    }
                }
                const bool playbackKey = tracks.Has(Layer::AnimProperty::Loop) || tracks.Has(Layer::AnimProperty::Offset);
                if (playbackKey && std::getenv("IMM_LIVE_EDIT_HOLD_PAINT_PLAYBACK_KEYS") != nullptr)
                    return mState.mPlaybackState != PlaybackState::PausedAndHidden;
                if (playbackKey && std::getenv("IMM_LIVE_EDIT_FAIL_PRESENT") != nullptr)
                {
                    iRejectCommit(revision, -10, 0, layerId);
                    mPendingPresentation = PendingPresentation{};
                    return mState.mPlaybackState != PlaybackState::PausedAndHidden;
                }
                if (layer == nullptr)
                {
                    iRejectCommit(revision, -1, 0, layerId);
                    mPendingPresentation = PendingPresentation{};
                }
                else
                {
                    if (property == Layer::AnimProperty::Action)
                        iReconcileActionPublication(layer, tracks.keys[static_cast<unsigned>(property)]);
                    for (unsigned i = 0; i < static_cast<unsigned>(Layer::AnimProperty::MAX); ++i)
                    {
                        const auto channel = static_cast<Layer::AnimProperty>(i);
                        if (tracks.Has(channel)) layer->ReplaceAnimKeys(channel, std::move(tracks.keys[i]));
                    }
                    layer->mEditedTracks |= tracks.mask;
                    // Swap every detached track before evaluating any parent or child.
                    for (auto & other : additional)
                    {
                        other.layer->ReplaceAnimKeys(property, std::move(other.keys));
                        other.layer->mEditedTracks |= tracks.mask;
                    }
                    if (property == Layer::AnimProperty::Action)
                    {
                        if (!mTimelinePreview) mSequence.ReconcileDefaultActionKeys();
                        if (layer == mSequence.GetRoot()) mPlayerManager.RefreshRootActionMetadata(GetTimelineMainCPUTime());
                        ++mEvaluationRevision;
                    }
                    if (property == Layer::AnimProperty::Transform)
                    {
                        iRefreshTimelineEdit(layer, PreviewTransform, mLastCPUTime, log);
                        ++mEvaluationRevision;
                    }
                    if (property == Layer::AnimProperty::Opacity)
                    {
                        iRefreshTimelineEdit(layer, PreviewOpacity, mLastCPUTime, log);
                        ++mEvaluationRevision;
                    }
                    if (property == Layer::AnimProperty::DrawInTime)
                    {
                        iRefreshTimelineEdit(layer, PreviewDrawInTime, mLastCPUTime, log);
                        ++mEvaluationRevision;
                    }
                    if (property == Layer::AnimProperty::Visibility)
                    {
                        uint32_t fields = PreviewVisibility;
                        if (tracks.Has(Layer::AnimProperty::DrawInTime)) fields |= PreviewDrawInTime;
                        if (tracks.Has(Layer::AnimProperty::Transform)) fields |= PreviewTransform;
                        if (tracks.Has(Layer::AnimProperty::Opacity)) fields |= PreviewOpacity;
                        // Visibility already reevaluates the full sound playback state.
                        if (playbackKey && layer->GetType() != Layer::Type::Sound)
                            fields |= layer->GetType() == Layer::Type::Paint ?
                                PreviewPaintPlayback : PreviewTimelinePlayback;
                        iRefreshTimelineEdit(layer, fields, mLastCPUTime, log);
                        ++mEvaluationRevision;
                    }
                    else if (playbackKey)
                    {
                        iRefreshTimelineEdit(layer, layer->GetType() == Layer::Type::Paint ?
                            PreviewPaintPlayback : PreviewTimelinePlayback, mLastCPUTime, log);
                        ++mEvaluationRevision;
                    }
                    for (const auto & other : additional)
                    {
                        const uint32_t fields = property == Layer::AnimProperty::Transform ? PreviewTransform :
                            property == Layer::AnimProperty::Opacity ? PreviewOpacity : PreviewVisibility;
                        iRefreshTimelineEdit(other.layer, fields, mLastCPUTime, log);
                    }
                    mPendingPresentation = PendingPresentation{};
                    if (status != nullptr)
                        iSetCommitState(status, AuthoringCommitState::Presented);
                    mPresentedRevision = revision;
                    log->Printf(LT_MESSAGE,
                        L"[IMM_LIVE_EDIT] presented revision=%llu layer=%llu animationProperty=%d",
                        static_cast<unsigned long long>(revision),
                        static_cast<unsigned long long>(layerId),
                        static_cast<int>(property));
                }
            }
            else if (mPendingPresentation.mIsLayerPropertyEdit)
            {
                Layer * layer = mPendingPresentation.mLayer;
                const uint64_t layerId = mPendingPresentation.mObject;
                const bool rename = !mPendingPresentation.mPreparedLayerFullNames.empty();
                if (mPendingPresentation.mSetLayerVisibility)
                {
                    const int32_t visibilityResult = iValidateVisibility(&mSequence, layer);
                    if (visibilityResult != 0)
                    {
                        iRejectCommit(revision, visibilityResult, 0, layerId);
                        mPendingPresentation = PendingPresentation{};
                        return mState.mPlaybackState != PlaybackState::PausedAndHidden;
                    }
                }
                if (rename && std::getenv("IMM_LIVE_EDIT_HOLD_LAYER_RENAME") != nullptr)
                    return mState.mPlaybackState != PlaybackState::PausedAndHidden;
                const bool retiming = !mPendingPresentation.mPaintRates.empty();
                if (((mPendingPresentation.mSetGroupTiming || retiming) && mTimelinePreview) ||
                    ((rename || mPendingPresentation.mSetLayerPivot || mPendingPresentation.mSetGroupTiming || retiming) &&
                        IsLoadingAsync(&mSequence)))
                {
                    iRejectCommit(revision, -7, 0, layerId);
                    mPendingPresentation = PendingPresentation{};
                    return mState.mPlaybackState != PlaybackState::PausedAndHidden;
                }
                if (mPendingPresentation.mSetPaintRepeat &&
                    std::getenv("IMM_LIVE_EDIT_HOLD_PAINT_PLAYBACK_KEYS") != nullptr)
                    return mState.mPlaybackState != PlaybackState::PausedAndHidden;
                if ((mPendingPresentation.mSetGroupTiming || mPendingPresentation.mSetPaintRepeat || retiming || rename || mPendingPresentation.mSetLayerPivot) &&
                    std::getenv("IMM_LIVE_EDIT_FAIL_PRESENT") != nullptr)
                {
                    iRejectCommit(revision, -10, 0, layerId);
                    mPendingPresentation = PendingPresentation{};
                    return mState.mPlaybackState != PlaybackState::PausedAndHidden;
                }
                if (layer == nullptr)
                {
                    iRejectCommit(revision, -1, 0, layerId);
                    mPendingPresentation = PendingPresentation{};
                }
                else
                {
                    uint32_t edited = 0;
                    if (mPendingPresentation.mSetCameras)
                    {
                        mSequence.mCameras = std::move(mPendingPresentation.mCameras);
                        mSceneEdited = true;
                        ++mEvaluationRevision;
                    }
                    if (mPendingPresentation.mSetBackground)
                    {
                        mSequence.SetBackgroundColor(mPendingPresentation.mBackground);
                        mBackgroundEdited = true;
                        ++mEvaluationRevision;
                    }
                    if (mPendingPresentation.mSetLayerVisibility)
                    {
                        layer->SetCanonicalVisible(mPendingPresentation.mLayerVisible);
                        edited |= PreviewVisibility;
                    }
                    if (mPendingPresentation.mSetLayerOpacity)
                    {
                        layer->SetCanonicalOpacity(mPendingPresentation.mLayerOpacity);
                        edited |= PreviewOpacity;
                    }
                    if (mPendingPresentation.mSetLayerTransform)
                    {
                        layer->SetCanonicalTransform(mPendingPresentation.mLayerTransform);
                        edited |= PreviewTransform;
                    }
                    if (mPendingPresentation.mSetLayerPivot)
                    {
                        layer->SetPivot(mPendingPresentation.mLayerPivot);
                        edited |= PreviewTransform;
                        ++mEvaluationRevision;
                    }
                    if (rename)
                    {
                        for (const auto & name : mPendingPresentation.mPreparedLayerFullNames) name->Publish();
                        edited |= PreviewNavigation;
                        ++mEvaluationRevision;
                    }
                    if (retiming)
                    {
                        for (const auto & rate : mPendingPresentation.mPaintRates)
                        {
                            auto * paint = static_cast<LayerPaintStatic *>((LayerPaint *)rate.layer->GetImplementation());
                            paint->SetFrameRate(rate.fps);
                            rate.layer->ReevaluatePaintPlaybackAt(mLastCPUTime, log);
                        }
                        mSceneEdited = true;
                        ++mEvaluationRevision;
                    }
                    if (mPendingPresentation.mSetPaintRepeat)
                    {
                        auto * paint = static_cast<LayerPaintStatic *>((LayerPaint *)layer->GetImplementation());
                        paint->SetMaxRepeatCount(mPendingPresentation.mPaintRepeat);
                        edited |= PreviewPaintPlayback;
                        ++mEvaluationRevision;
                    }
                    if (mPendingPresentation.mModel)
                    {
                        static_cast<LayerModel *>(layer->GetImplementation())->SwapMesh(*mPendingPresentation.mModel);
                        mSceneEdited = true;
                        ++mEvaluationRevision;
                    }
                    if (mPendingPresentation.mModelDisplay >= 0)
                    {
                        static_cast<LayerModel *>(layer->GetImplementation())->SetDisplayFlags(mPendingPresentation.mModelDisplay);
                        mSceneEdited = true;
                        ++mEvaluationRevision;
                    }
                    if (mPendingPresentation.mPicture.projection >= 0)
                    {
                        const auto &settings = mPendingPresentation.mPicture;
                        auto *picture = static_cast<LayerPicture *>(layer->GetImplementation());
                        const auto type = static_cast<LayerPicture::ContentType>(settings.projection);
                        picture->SetProjection(type, settings.viewerLocked);
                        mSceneEdited = true;
                        ++mEvaluationRevision;
                    }
                    if (mPendingPresentation.mSetMix)
                    {
                        const auto & mix = mPendingPresentation.mMix;
                        auto *sound = static_cast<LayerSound *>(layer->GetImplementation());
                        if (mix.source) sound->SwapSource(*mix.source);
                        else if (mix.setSpatial) sound->SetSpatial(mix.spatial);
                        else sound->SetMix(mix.gain, mix.loop);
                        mSceneEdited = true;
                        ++mEvaluationRevision;
                    }
                    if (mPendingPresentation.mSetGroupTiming)
                    {
                        const auto & timing = mPendingPresentation.mGroupTiming;
                        layer->SetIsTimeline(timing.enabled);
                        layer->SetDuration(piTick(timing.durationTicks));
                        layer->SetMaxRepeatCount(timing.repeat);
                        iRefreshPlaybackSubtree(layer, mLastCPUTime, log,
                            mPlayerManager.GetIsPaused() || !mPlayerManager.GetIsPlaying(), nullptr);
                        if (iSubtreeHasSpawnArea(layer)) mSequence.SetSpawnAreaNeedsUpdate(true);
                        mSceneEdited = true;
                        ++mEvaluationRevision;
                    }
                    if (rename || mPendingPresentation.mSetLayerVisibility || mPendingPresentation.mSetLayerOpacity ||
                        mPendingPresentation.mSetLayerTransform || mPendingPresentation.mSetLayerPivot)
                        mSceneEdited = true;
                    // Preserve the normal path's base-value semantics. Preview
                    // additionally resamples keyed values in its own clock and
                    // records exactly what main state must reconcile on exit.
                    if (mTimelinePreview) iRefreshTimelineEdit(layer, edited, mLastCPUTime, log);
                    else
                    {
                        if (mPendingPresentation.mSetLayerPivot) layer->ReevaluateTransformAt(mLastCPUTime, log);
                        if (mPendingPresentation.mSetPaintRepeat) layer->ReevaluatePaintPlaybackAt(mLastCPUTime, log);
                        if ((mPendingPresentation.mSetLayerPivot || rename) &&
                            iSubtreeHasSpawnArea(layer)) mSequence.SetSpawnAreaNeedsUpdate(true);
                    }
                    mPendingPresentation = PendingPresentation{};
                    if (status != nullptr)
                        iSetCommitState(status, AuthoringCommitState::Presented);
                    mPresentedRevision = revision;
                    log->Printf(LT_MESSAGE,
                        L"[IMM_LIVE_EDIT] presented revision=%llu layer=%llu canonicalVisible=%d canonicalOpacity=%.3f",
                        static_cast<unsigned long long>(revision),
                        static_cast<unsigned long long>(layerId),
                        layer->GetCanonicalVisible() ? 1 : 0,
                        layer->GetCanonicalOpacity());
                }
            }
            else if (mPendingPresentation.mHasFrameSequence && !mPendingPresentation.mIsCreation &&
                !mPendingPresentation.mIsDeletion)
            {
                auto * paint = mPendingPresentation.mLayer != nullptr ?
                    dynamic_cast<LayerPaintStatic *>((LayerPaint *)mPendingPresentation.mLayer->GetImplementation()) : nullptr;
                if (paint == nullptr || !mPendingPresentation.mPreparedFrameTable ||
                    !paint->PublishFrameTable(*mPendingPresentation.mPreparedFrameTable))
                    iRejectCommit(revision, -6, 0, mPendingPresentation.mObject);
                else
                {
                    if (mTimelinePreview)
                        iRefreshTimelineEdit(mPendingPresentation.mLayer, PreviewPaintPlayback, mLastCPUTime, log);
                    if (status != nullptr)
                        iSetCommitState(status, AuthoringCommitState::Presented);
                    mPresentedRevision = revision;
                    log->Printf(LT_MESSAGE, L"[IMM_LIVE_EDIT] presented revision=%llu frameSequenceLayer=%llu frames=%u",
                        static_cast<unsigned long long>(revision), static_cast<unsigned long long>(mPendingPresentation.mObject),
                        paint->GetNumFrames());
                }
                mPendingPresentation = PendingPresentation{};
            }
            else if (mPendingPresentation.mIsDeletion)
            {
                LayerPaint * paint = mPendingPresentation.mLayer != nullptr ?
                    (LayerPaint *)mPendingPresentation.mLayer->GetImplementation() : nullptr;
                uint32_t * frames = paint != nullptr ? paint->GetFrameBuffer() : nullptr;
                const bool hasValidMapping = !mPendingPresentation.mIsFrameMapping ||
                    (frames != nullptr &&
                        mPendingPresentation.mFrameIndex < paint->GetNumFrames() &&
                        mPendingPresentation.mMappedDrawingIndex < paint->GetNumDrawings());
                const bool retirementReady = hasValidMapping && layerPaintRender != nullptr &&
                    layerPaintRender->PrepareDrawingDeletion(mPendingPresentation.mActive, log);
                if (retirementReady && mPendingPresentation.mIsFrameMapping)
                    frames[mPendingPresentation.mFrameIndex] =
                        mPendingPresentation.mMappedDrawingIndex;
                bool tableReady = !mPendingPresentation.mHasFrameSequence;
                if (retirementReady && mPendingPresentation.mHasFrameSequence)
                {
                    auto * staticPaint = dynamic_cast<LayerPaintStatic *>(paint);
                    tableReady = staticPaint != nullptr && mPendingPresentation.mPreparedFrameTable &&
                        staticPaint->PublishFrameTable(*mPendingPresentation.mPreparedFrameTable);
                }
                Drawing * removed = paint != nullptr && layerPaintRender != nullptr ?
                    (retirementReady && tableReady ? paint->ExtractDrawing(
                        mPendingPresentation.mDrawingIndex) : nullptr) : nullptr;
                if (removed == nullptr)
                {
                    if (mPendingPresentation.mHasFrameSequence && tableReady)
                        static_cast<LayerPaintStatic *>(paint)->PublishFrameTable(*mPendingPresentation.mPreparedFrameTable);
                    if (frames != nullptr && mPendingPresentation.mIsFrameMapping &&
                        mPendingPresentation.mFrameIndex < paint->GetNumFrames())
                        frames[mPendingPresentation.mFrameIndex] =
                            mPendingPresentation.mPreviousFrameDrawingIndex;
                    iRejectCommit(revision, layerPaintRender == nullptr ? -10 :
                        (hasValidMapping && !retirementReady ? -5 : -6), 0,
                        mPendingPresentation.mObject);
                    mPendingPresentation = PendingPresentation{};
                }
                else
                {
                    const uint64_t deletedHandle = mPendingPresentation.mObject;
                    Layer * deletedLayer = mPendingPresentation.mLayer;
                    const uint32_t deletedIndex = mPendingPresentation.mDrawingIndex;
                    const bool presentedMapping = mPendingPresentation.mIsFrameMapping;
                    const uint32_t presentedFrame = mPendingPresentation.mFrameIndex;
                    layerPaintRender->PresentDrawingDeletion(removed, log);
                    for (size_t handleIndex = 0; handleIndex < mDrawingHandles.size();)
                    {
                        DrawingHandleEntry & entry = mDrawingHandles[handleIndex];
                        if (entry.mHandle == deletedHandle)
                        {
                            mDrawingHandles.erase(mDrawingHandles.begin() + handleIndex);
                            continue;
                        }
                        if (entry.mLayer == deletedLayer && entry.mDrawingIndex > deletedIndex)
                            entry.mDrawingIndex--;
                        handleIndex++;
                    }
                    mPendingPresentation = PendingPresentation{};
                    if (status != nullptr)
                        iSetCommitState(status, AuthoringCommitState::Presented);
                    mPresentedRevision = revision;
                    log->Printf(LT_MESSAGE,
                        L"[IMM_LIVE_EDIT] presented revision=%llu deletedDrawing=%llu remappedFrame=%d frame=%u",
                        static_cast<unsigned long long>(revision),
                        static_cast<unsigned long long>(deletedHandle),
                        presentedMapping ? 1 : 0, presentedFrame);
                }
            }
            else if (mPendingPresentation.mIsFrameMapping &&
                !mPendingPresentation.mIsCreation)
            {
                LayerPaint * paint = mPendingPresentation.mLayer != nullptr ?
                    (LayerPaint *)mPendingPresentation.mLayer->GetImplementation() : nullptr;
                uint32_t * frames = paint != nullptr ? paint->GetFrameBuffer() : nullptr;
                if (frames == nullptr || mPendingPresentation.mFrameIndex >= paint->GetNumFrames() ||
                    mPendingPresentation.mDrawingIndex >= paint->GetNumDrawings())
                {
                    iRejectCommit(revision, -6, 0, mPendingPresentation.mObject);
                    mPendingPresentation = PendingPresentation{};
                }
                else
                {
                    frames[mPendingPresentation.mFrameIndex] = mPendingPresentation.mDrawingIndex;
                    if (mTimelinePreview)
                        iRefreshTimelineEdit(mPendingPresentation.mLayer, PreviewPaintPlayback, mLastCPUTime, log);
                    const uint32_t presentedFrame = mPendingPresentation.mFrameIndex;
                    const uint64_t presentedDrawing = mPendingPresentation.mObject;
                    mPendingPresentation = PendingPresentation{};
                    if (status != nullptr)
                        iSetCommitState(status, AuthoringCommitState::Presented);
                    mPresentedRevision = revision;
                    log->Printf(LT_MESSAGE,
                        L"[IMM_LIVE_EDIT] presented revision=%llu frame=%u drawing=%llu",
                        static_cast<unsigned long long>(revision), presentedFrame,
                        static_cast<unsigned long long>(presentedDrawing));
                }
            }
            else if (!mPendingPresentation.mDrawingUpdates.empty() || mPendingPresentation.mSuspendPaint.layer ||
                mPendingPresentation.mRestorePaint != SIZE_MAX)
            {
                auto & pending = mPendingPresentation;
                const uint32_t count = static_cast<uint32_t>(pending.mDrawingUpdates.size());
                while (pending.mStagedUpdates < count)
                {
                    const auto index = pending.mStagedUpdates;
                    auto & update = pending.mDrawingUpdates[index];
                    bool staged = layerPaintRender && layerPaintRender->PrepareDrawingReplacementInCPU(
                        update.replacement, &update.token, log);
                    if (staged) ++pending.mStagedUpdates;
                    if (!staged || !layerPaintRender->PrepareDrawingReplacementInGPU(renderer, update.token, log))
                    {
                        iRejectCommit(revision, -10, index, pending.mObject);
                        iDiscardPendingPresentation(layerPaintRender, renderer, log);
                        return mState.mPlaybackState != PlaybackState::PausedAndHidden;
                    }
                }
                if (!pending.mGPUPrepared)
                {
                    pending.mGPUPrepared = true;
                    if (status) iSetCommitState(status, AuthoringCommitState::Prepared);
                    mPreparedRevision = revision;
                }
                if (std::getenv("IMM_LIVE_EDIT_HOLD_GPU_PREPARED") != nullptr)
                    return mState.mPlaybackState != PlaybackState::PausedAndHidden;
                const bool history = pending.mSuspendPaint.layer || pending.mRestorePaint != SIZE_MAX;
                const bool published = history ? iPresentPaintHistory(layerPaintRender, log, sounds, engine) :
                    layerPaintRender && layerPaintRender->PresentDrawingBatch(pending.mDrawingUpdates.data(), count, revision, log);
                if (!published)
                {
                    iRejectCommit(revision, -10, 0, pending.mObject);
                    iDiscardPendingPresentation(layerPaintRender, renderer, log);
                }
                else
                {
                    for (auto & retired : pending.mBatchGeometry) retired.release();
                    // Change coordinate systems only after every drawing has swapped.
                    if (pending.mSetLayerPivot)
                    {
                        pending.mLayer->SetCanonicalTransform(pending.mLayerTransform);
                        pending.mLayer->SetPivot(pending.mLayerPivot);
                        const auto channel = Layer::AnimProperty::Transform;
                        if (pending.mTracks.Has(channel))
                        {
                            pending.mLayer->ReplaceAnimKeys(channel,
                                std::move(pending.mTracks.keys[static_cast<unsigned>(channel)]));
                            pending.mLayer->mEditedTracks |= pending.mTracks.mask;
                            pending.mLayer->ReevaluateTransformAt(mLastCPUTime, log);
                        }
                        ++mEvaluationRevision;
                        mSceneEdited = true;
                    }
                    pending = PendingPresentation{};
                    if (status) iSetCommitState(status, AuthoringCommitState::Presented);
                    mPresentedRevision = revision;
                    log->Printf(LT_MESSAGE, L"[IMM_LIVE_EDIT] presented revision=%llu drawings=%u",
                        static_cast<unsigned long long>(revision), count);
                }
            }
            else if (layerPaintRender == nullptr ||
                (!mPendingPresentation.mGPUPrepared &&
                    !layerPaintRender->PrepareDrawingReplacementInGPU(
                        renderer, mPendingPresentation.mRendererToken, log)))
            {
                iRejectCommit(revision, -10, 0, mPendingPresentation.mObject);
                iDiscardPendingPresentation(layerPaintRender, renderer, log);
            }
            else
            {
                const bool holdGPUPrepared = std::getenv("IMM_LIVE_EDIT_HOLD_GPU_PREPARED") != nullptr;
                if (!mPendingPresentation.mGPUPrepared)
                {
                    // Upload owns graphics resources already. A diagnostic hold must
                    // retain that slot rather than upload over its handles each frame.
                    mPendingPresentation.mGPUPrepared = true;
                    if (status != nullptr)
                        iSetCommitState(status, AuthoringCommitState::Prepared);
                    mPreparedRevision = revision;
                    if (holdGPUPrepared)
                    {
                        uint64_t points = 0;
                        uint64_t indices = 0;
                        const auto * drawing = dynamic_cast<const DrawingStatic *>(mPendingPresentation.mReplacement.get());
                        const auto * geometry = drawing != nullptr ? drawing->GetGeometry() : nullptr;
                        if (geometry != nullptr)
                            for (const auto & buffer : geometry->mBuffers)
                            {
                                points += buffer.mPoints.GetLength();
                                indices += buffer.mIndices.GetLength();
                            }
                        log->Printf(LT_MESSAGE,
                            L"[IMM_LIVE_GPU_PREPARED] revision=%llu object=%llu token=%llu points=%llu indices=%llu",
                            static_cast<unsigned long long>(revision),
                            static_cast<unsigned long long>(mPendingPresentation.mObject),
                            static_cast<unsigned long long>(mPendingPresentation.mRendererToken),
                            static_cast<unsigned long long>(points),
                            static_cast<unsigned long long>(indices));
                    }
                }
                if (holdGPUPrepared)
                    return mState.mPlaybackState != PlaybackState::PausedAndHidden;

                Drawing * replacement = mPendingPresentation.mReplacement.get();
                Drawing * created = nullptr;
                uint32_t * creationFrames = nullptr;
                if (mPendingPresentation.mIsCreation)
                {
                    LayerPaint * paint = mPendingPresentation.mLayer != nullptr ?
                        (LayerPaint *)mPendingPresentation.mLayer->GetImplementation() : nullptr;
                    creationFrames = paint != nullptr ? paint->GetFrameBuffer() : nullptr;
                    if (mPendingPresentation.mIsFrameMapping &&
                        (creationFrames == nullptr ||
                            mPendingPresentation.mFrameIndex >= paint->GetNumFrames()))
                    {
                        iRejectCommit(revision, -6, 0, mPendingPresentation.mObject);
                        iDiscardPendingPresentation(layerPaintRender, renderer, log);
                        return true;
                    }
                    created = paint != nullptr ? paint->AddDrawing() : nullptr;
                    if (created == nullptr)
                    {
                        iRejectCommit(revision, -5, 0, mPendingPresentation.mObject);
                        iDiscardPendingPresentation(layerPaintRender, renderer, log);
                        return true;
                    }
                }

                bool presented = mPendingPresentation.mIsCreation ?
                    layerPaintRender->PresentDrawingCreation(created, replacement,
                        mPendingPresentation.mRendererToken, revision, log) :
                    layerPaintRender->PresentDrawingReplacement(mPendingPresentation.mActive,
                        replacement, mPendingPresentation.mRendererToken, revision, log);
                if (presented && mPendingPresentation.mHasFrameSequence)
                {
                    auto * paint = dynamic_cast<LayerPaintStatic *>((LayerPaint *)mPendingPresentation.mLayer->GetImplementation());
                    if (paint == nullptr || !mPendingPresentation.mPreparedFrameTable ||
                        !paint->PublishFrameTable(*mPendingPresentation.mPreparedFrameTable))
                    {
                        // Release the renderer slot before destroying the appended drawing.
                        layerPaintRender->CancelDrawingReplacement(renderer, mPendingPresentation.mRendererToken, log);
                        presented = false;
                    }
                }
                if (!presented)
                {
                    if (created != nullptr)
                    {
                        LayerPaint * paint = (LayerPaint *)mPendingPresentation.mLayer->GetImplementation();
                        paint->RemoveLastDrawing(created);
                    }
                    iRejectCommit(revision, -10, 0, mPendingPresentation.mObject);
                    iDiscardPendingPresentation(layerPaintRender, renderer, log);
                }
                else
                {
                    if (mPendingPresentation.mIsCreation)
                    {
                        mDrawingHandles.push_back(DrawingHandleEntry{
                            mPendingPresentation.mObject, mPendingPresentation.mLayer,
                            mPendingPresentation.mDrawingIndex });
                        if (mPendingPresentation.mIsFrameMapping)
                            creationFrames[mPendingPresentation.mFrameIndex] =
                                mPendingPresentation.mDrawingIndex;
                        mPendingPresentation.mReplacement->Deinit();
                    }
                    else
                    {
                        // Replacement presentation owns the object containing the retired
                        // geometry until the renderer retirement policy fires.
                        mPendingPresentation.mReplacement.release();
                    }
                    mPendingPresentation = PendingPresentation{};
                    if (status != nullptr)
                        iSetCommitState(status, AuthoringCommitState::Presented);
                    mPresentedRevision = revision;
                    log->Printf(LT_MESSAGE, L"[IMM_LIVE_EDIT] presented revision=%llu drawing=%llu",
                        static_cast<unsigned long long>(revision),
                        static_cast<unsigned long long>(status != nullptr ? status->mObject : 0));
                }
            }
        }

        if (st == LoadingState::LoadingGPU)
        {
            if (!iLoadGPU(layerPaintRender, layerRenderPicture, layerRenderModel, renderer, log, colorSpace))
            {
                mState.mLoadingState = LoadingState::UnloadingSPU;
                mState.mErrorState = ErrorState::FailedGPU;
            }
            else
            {
                mState.mLoadingState = LoadingState::LoadingComplete;
            }
        }
        else if (st == LoadingState::UnloadingGPU)
        {
            if (mPendingPresentation.mRevision != 0)
            {
                iRejectCommit(mPendingPresentation.mRevision, -9, 0, mPendingPresentation.mObject);
                iDiscardPendingPresentation(layerPaintRender, renderer, log);
            }
            iUnloadGPU(layerPaintRender, layerRenderPicture, layerRenderModel, renderer, log);
            mState.mLoadingState = LoadingState::UnloadingSPU;
        }

        // should we animate+render?
        return (mState.mLoadingState == Document::LoadingState::Loaded && mState.mPlaybackState != Document::PlaybackState::PausedAndHidden);
    }

    //--------------------------------------------------------------------------
    // Live editing
    //--------------------------------------------------------------------------

    bool Document::AttachEditing(void)
    {
        // A partial playback load must never be saved over the original.
        if (!LoadsModels()) return false;
        // A document can be edited once it is either fully loaded or idle (created empty).
        if (mState.mLoadingState != LoadingState::Loaded &&
            mState.mLoadingState != LoadingState::UnloadingCompleted)
            return false;

        if (mEditing)
            return true;

        mDrawingHandles.clear();
        mNextDrawingHandle = 1;
        iBuildDrawingHandleMap(mSequence.GetRoot());
        mNextLayerHandle = iNextAuthoringLayerId(mSequence.GetRoot());
        mEditorModelDisplay = false;
        mEditorViewFade = false;
        mEditing = true;
        return true;
    }

    int32_t Document::AdoptProjectPaint(uint32_t *frameRate)
    {
        // Opt in only for a freshly attached editor. The playback path and
        // hosts that own their geometry retain the original packing policy.
        if (!mEditing || mFileType == ImportType::EditablePaint || !mSequence.GetRoot() ||
            mRequestedRevision || HasUnpublishedEdits() || IsLoadingAsync(&mSequence)) return -4;
        DrawingStatic::Sources empty;
        const auto sources = [&empty](const DrawingHandleEntry &entry) -> DrawingStatic::Sources * {
            auto *paint = static_cast<LayerPaint *>(entry.mLayer->GetImplementation());
            if (!paint || entry.mDrawingIndex >= paint->GetNumDrawings()) return nullptr;
            auto *drawing = dynamic_cast<DrawingStatic *>(paint->GetDrawing(entry.mDrawingIndex));
            if (!drawing) return nullptr;
            if (!drawing->GetNumStrokes()) return &empty;
            return drawing->mSources && drawing->mSources->size() == drawing->GetNumStrokes()
                ? drawing->mSources.get() : nullptr;
        };
        uint64_t total = 0;
        for (const auto &entry : mDrawingHandles)
        {
            auto *strokes = sources(entry);
            if (!strokes || (total += strokes->size()) >= 0x80000000ull) return -3;
        }
        uint32_t id = 0;
        for (const auto &entry : mDrawingHandles)
            for (auto &stroke : *sources(entry))
            {
                // The IMM decoder supplies points but no authoring bounds.
                // The first incremental edit reuses all untouched strokes.
                stroke->mSourceExtent = maxcomp(getsize(PaintPreview::bounds(*stroke)));
                stroke->mSourceId = ++id;
            }
        *frameRate = mSequence.GetFrameRate();
        mAdoptedPaint = true;
        return 0;
    }

    bool Document::DetachEditing(void)
    {
        if (!mEditing || !mOpenDrawingCreations.empty() || !mOpenGeometryEdits.empty() ||
            (!mOpenFrameMappings.empty() || !mOpenFrameSequences.empty()) || !mSealedBatches.empty() ||
            !mOpenDrawingDeletions.empty() ||
            !mOpenLayerPropertyEdits.empty() ||
            !mOpenAnimationKeyEdits.empty() ||
            !mOpenInitialSpawnAreaEdits.empty() ||
            !mOpenSpawnAreaEdits.empty() ||
            !mOpenLayerCreations.empty() ||
            !mOpenLayerDeletions.empty() ||
            !mOpenLayerReparents.empty() ||
            mPendingPresentation.mRevision != 0)
            return false;

        iClearGripMasks();
        mDrawingHandles.clear();
        mCommitStatuses.clear();
        for (auto & entry : mRetainedPaint) entry.discard = true;
        iEndTimelinePreview(mLastCPUTime);
        mSequence.ResetDefaultActionHistory();
        iUpdateSoundMonitors(mSequence.GetRoot(), false, true);
        mEditing = false;
        mEditorModelDisplay = false;
        mEditorViewFade = false;
        mAdoptedPaint = false;
        return true;
    }

    bool Document::DiscardPendingEdits(void)
    {
        if (!mEditing)
            return false;
        mOpenDrawingCreations.clear();
        mOpenGeometryEdits.clear();
        mOpenFrameMappings.clear();
        mOpenFrameSequences.clear();
        mOpenDrawingDeletions.clear();
        mOpenLayerPropertyEdits.clear();
        mOpenAnimationKeyEdits.clear();
        mOpenInitialSpawnAreaEdits.clear();
        mOpenSpawnAreaEdits.clear();
        mOpenLayerCreations.clear();
        mOpenLayerDeletions.clear();
        mOpenLayerReparents.clear();
        return true;
    }

    void Document::iBuildDrawingHandleMap(ImmImporter::Layer * layer)
    {
        if (layer == nullptr)
            return;

        if (layer->GetType() == Layer::Type::Paint)
        {
            LayerPaint * paint = (LayerPaint *)layer->GetImplementation();
            if (paint != nullptr)
            {
                for (uint32_t drawingIndex = 0; drawingIndex < paint->GetNumDrawings(); drawingIndex++)
                {
                    mDrawingHandles.push_back(DrawingHandleEntry{ mNextDrawingHandle++, layer, drawingIndex });
                }
            }
        }

        for (uint32_t childIndex = 0; childIndex < layer->GetNumChildren(); childIndex++)
            iBuildDrawingHandleMap(layer->GetChild(childIndex));
    }

    const Document::DrawingHandleEntry * Document::iFindDrawingHandle(uint32_t layerId, uint64_t drawingId) const
    {
        for (const DrawingHandleEntry & entry : mDrawingHandles)
        {
            if (entry.mHandle == drawingId && entry.mLayer != nullptr && entry.mLayer->GetID() == layerId)
                return &entry;
        }
        return nullptr;
    }

    const Document::DrawingCreation * Document::iFindOpenDrawingCreation(
        uint32_t layerId, uint64_t drawingId) const
    {
        for (const DrawingCreation & creation : mOpenDrawingCreations)
        {
            if (creation.mLayerId == layerId && creation.mDrawingId == drawingId)
                return &creation;
        }
        return nullptr;
    }

    bool Document::HasUnpublishedEdits() const
    {
        return HasPendingEdits() || !mOpenDrawingCreations.empty() || !mOpenGeometryEdits.empty() ||
            !mOpenFrameMappings.empty() || !mOpenFrameSequences.empty() || !mOpenDrawingDeletions.empty() ||
            !mOpenLayerPropertyEdits.empty() || !mOpenAnimationKeyEdits.empty() || !mOpenInitialSpawnAreaEdits.empty() ||
            !mOpenSpawnAreaEdits.empty() || !mOpenLayerCreations.empty() || !mOpenLayerDeletions.empty() || !mOpenLayerReparents.empty();
    }

    int Document::CapturePaintSave(uint64_t revision, PaintSave &out)
    {
        if (!mRetainStrokePoints) return -3;
        const bool project = mFileType == ImportType::EditablePaint;
        if (!mEditing || mPresentedRevision != revision || HasUnpublishedEdits() ||
            IsLoadingAsync(&mSequence) || (!project && (!mMemoryData || !mMemorySize))) return -4;

        // Capture under the player lock. No player-owned pointers survive encoding.
        if (!project) out.source.assign(mMemoryData, mMemoryData + mMemorySize);
        // Publishing remaps every resource and migrates old inline model descriptors.
        const bool rewrite = project || mSceneEdited || out.publish;
        const auto include = [&](const Layer *layer) {
            if (!out.publish) return true;
            if (layer->GetType() == Layer::Type::SpawnArea &&
                std::binary_search(out.excludedViewpoints.begin(), out.excludedViewpoints.end(), layer->GetID()))
                return false;
            if (!project || layer->GetCanonicalVisible()) return true;
            // An initial default key does not make a statically hidden branch visible.
            // Do not silently drop a branch with animated visibility.
            const auto channel = Layer::AnimProperty::Visibility;
            const auto count = layer->GetNumAnimKeys(channel);
            for (uint32_t i = 0; i < count; ++i)
            {
                const auto *key = layer->GetAnimKey(channel, i);
                if (key->mValue.mBool && (count > 1 || piTick::CastInt(key->mTime) != 0 ||
                    key->mInterpolation != Layer::InterpolationType::None)) return true;
            }
            return false;
        };
        if (rewrite && out.includeCameras && !mSequence.GetCameraTrack().Remap(mSequence.GetRoot(), out.cameras,
            CameraTrack::Mapping::File, include))
            return -4;
        out.backgroundEdited = project || mBackgroundEdited;
        if (out.backgroundEdited) out.background = mSequence.GetBackgroundColor();
        const auto *initial = rewrite ? mSequence.GetInitialSpawnAreaBaseline() : nullptr;
        std::vector<Layer *> pending{mSequence.GetRoot()};
        while (!pending.empty())
        {
            auto *layer = pending.back();
            pending.pop_back();
            if (!layer) return -4;
            if (layer == initial) out.initialSpawn = layer->GetFullName()->GetS();
            uint32_t children = 0;
            if (layer->GetType() == Layer::Type::Group)
            {
                for (uint32_t i = layer->GetNumChildren(); i > 0; --i)
                {
                    auto *child = layer->GetChild(i - 1);
                    if (!child) return -4;
                    if (!include(child)) continue;
                    pending.push_back(child);
                    ++children;
                }
            }
            if (rewrite)
            {
                // Layerdes has no base visibility bit. A visibility key cannot
                // safely stand in for it when a separate animated track exists.
                if (!layer->GetCanonicalVisible()) return -3;
                out.nodes.emplace_back();
                auto &node = out.nodes.back();
                node.type = layer->GetType();
                node.children = children;
                node.descriptor = layer->mSourceDescriptor;
                node.timeline = layer->mSourceTimeline;
                node.asset = layer->GetAssetID();
                node.transform = layer->GetCanonicalTransform();
                node.pivot = layer->GetPivot();
                node.opacity = layer->GetCanonicalOpacity();
                node.isTimeline = layer->GetIsTimeline();
                node.duration = piTick::CastInt(layer->GetDuration());
                node.repeat = layer->GetMaxRepeatCount();
                node.name = layer->GetName().GetS();
                node.firstTrack = static_cast<uint32_t>(out.tracks.size());
                if (node.type == Layer::Type::Sound && layer->GetImplementation())
                {
                    auto * sound = static_cast<LayerSound *>(layer->GetImplementation());
                    node.writeMix = sound->MixEdited();
                    node.soundGain = sound->GetGain();
                    node.soundLoop = sound->GetLooping();
                    node.writeSpatial = sound->SpatialEdited();
                    node.soundPlay = sound->GetSourcePlaying();
                    node.soundDuration = sound->GetSourceDuration();
                    node.spatial = sound->GetSpatial();
                }
                if (node.type == Layer::Type::Model && out.includeModels)
                {
                    auto *model = static_cast<LayerModel *>(layer->GetImplementation());
                    if (!model) return -3;
                    node.modelShading = uint32_t(model->GetShadingModel());
                    node.modelWireframe = uint32_t(model->GetRenderWireframe());
                    if (!node.descriptor || model->MeshVersion() != 0)
                    {
                        piTArray<uint8_t> data;
                        if (!data.Init(0, false)) return -5;
                        const bool valid = model->GetMesh()->WriteToMemory(&data) &&
                            data.GetLength() <= 256ull * 1024 * 1024 &&
                            piMeshValidateSerialized(data.GetAddress(0), data.GetLength());
                        if (valid)
                        {
                            auto *start = data.GetAddress(0);
                            try { node.model.assign(start, start + data.GetLength()); }
                            catch (...) { data.End(); throw; }
                        }
                        data.End();
                        if (!valid) return -6;
                    }
                }
                if (node.type == Layer::Type::Picture)
                {
                    auto *picture = static_cast<LayerPicture *>(layer->GetImplementation());
                    if (!picture || (!node.descriptor && !picture->importedImage)) return -3;
                    node.pictureProjection = static_cast<int32_t>(picture->GetType());
                    node.viewerLocked = picture->GetIsViewerLocked();
                    if (!node.descriptor) node.image = picture->importedImage;
                }
                if (node.type == Layer::Type::Sound && (!node.descriptor ||
                    (layer->GetImplementation() && static_cast<LayerSound *>(layer->GetImplementation())->SourceVersion())))
                {
                    auto *sound = static_cast<LayerSound *>(layer->GetImplementation());
                    if (!sound || sound->GetCompressed()) return -3;
                    auto *wave = sound->GetSound();
                    if (!wave->mData || !wave->mDataSize || wave->mDataSize > UINT32_MAX - 44) return -4;
                    node.wav.resize(wave->mDataSize + 44);
                    ImmCore::piTArray<uint8_t> encoded;
                    if (!ImmCore::WriteWAVToMemory(&encoded, wave)) return -5;
                    const bool valid = encoded.GetLength() == node.wav.size();
                    if (valid) memcpy(node.wav.data(), encoded.GetAddress(0), node.wav.size());
                    encoded.End();
                    if (!valid) return -4;
                }
                if (node.type == Layer::Type::SpawnArea)
                {
                    const auto *spawn = (const LayerSpawnArea *)layer->GetImplementation();
                    if (!spawn) return -4;
                    node.writeSpawn = !node.descriptor || layer->mEditedSpawn;
                    node.volume = spawn->GetVolume();
                    node.floor = spawn->GetTracking() == LayerSpawnArea::TrackingLevel::Floor;
                    node.screenshot = spawn->HasDeclaredScreenshot();
                    if (spawn->editedThumbnail)
                        node.image = std::shared_ptr<const std::vector<uint8_t>>(
                            spawn->editedThumbnail, &spawn->editedThumbnail->png);
                }
            }
            for (uint32_t i = 0; i < static_cast<uint32_t>(Layer::AnimProperty::MAX); ++i)
            {
                if (!project && !(layer->mEditedTracks & (1u << i))) continue;
                out.tracks.emplace_back();
                auto &track = out.tracks.back();
                track.property = static_cast<Layer::AnimProperty>(i);
                track.timeline = layer->mSourceTimeline;
                track.start = track.timeline + layer->mTrackOffsets[i];
                track.end = track.timeline + layer->mTrackOffsets[i + 1];
                if (track.timeline && track.end <= track.start) return -3;
                if (!layer->CopyAnimKeys(track.property, track.keys)) return -5;
                for (auto *parent = layer; parent; parent = parent->GetParent())
                    track.descriptors.push_back(parent->mSourceDescriptor);
            }
            if (rewrite)
                out.nodes.back().trackCount = static_cast<uint32_t>(out.tracks.size()) - out.nodes.back().firstTrack;
            if (layer->GetType() != Layer::Type::Paint) continue;
            auto *paint = dynamic_cast<LayerPaintStatic *>((LayerPaint *)layer->GetImplementation());
            if (!paint || (!paint->mSourceHeader && !rewrite)) return -3;
            const auto *asset = layer->GetAssetID() == UINT32_MAX ? nullptr : mSequence.GetAsset(layer->GetAssetID());
            if (!asset && paint->mSourceHeader) return -4;
            if (rewrite)
            {
                out.nodes.back().paint = static_cast<uint32_t>(out.layers.size());
                out.nodes.back().fps = paint->GetFrameRate();
            }
            out.layers.emplace_back();
            auto &copy = out.layers.back();
            copy.header = paint->mSourceHeader;
            copy.asset = layer->GetAssetID();
            copy.offset = asset ? asset->mFileOffset : 0;
            copy.size = asset ? asset->mSize : 0;
            copy.repeat = paint->GetMaxRepeatCount();
            if (paint->GetNumFrames())
            {
                auto *frames = paint->GetFrameBuffer();
                if (!frames) return -4;
                copy.frames.assign(frames, frames + paint->GetNumFrames());
            }
            copy.drawings.resize(paint->GetNumDrawings());
            for (uint32_t i = 0; i < copy.drawings.size(); ++i)
            {
                auto *drawing = dynamic_cast<DrawingStatic *>(paint->GetDrawing(i));
                if (!drawing || !drawing->GetLoaded()) return -4;
                auto &dest = copy.drawings[i];
                if (drawing->mSourceBytes)
                {
                    dest.offset = drawing->GetFileOffset();
                    dest.size = drawing->mSourceBytes;
                    continue;
                }
                // The exporter writes version 1. Never mix codecs in a layer.
                if (paint->GetVersion() != 1) return -3;
                if (!drawing->GetNumStrokes()) continue;
                if (!drawing->mSources || drawing->mSources->size() != drawing->GetNumStrokes()) return -4;
                dest.strokes.reserve(drawing->mSources->size());
                for (const auto &stroke : *drawing->mSources) dest.strokes.push_back(*stroke);
            }
        }
        return 0;
    }

    void Document::iClearGripMasks()
    {
        for (auto * drawing : mMaskedDrawings) drawing->SetGripMask(nullptr, 0);
        mMaskedDrawings.clear();
    }

    int32_t Document::SetGripMask(uint32_t layerId, uint64_t drawingId, uint64_t revision,
        const uint32_t * strokes, uint32_t count)
    {
        if (!count) { iClearGripMasks(); return 0; }
        if (!mEditing || revision != mPresentedRevision || HasUnpublishedEdits()) return -4;
        const auto * entry = iFindDrawingHandle(layerId, drawingId);
        if (!entry) return -1;
        auto * paint = static_cast<LayerPaint *>(entry->mLayer->GetImplementation());
        auto * drawing = dynamic_cast<DrawingStatic *>(paint->GetDrawing(entry->mDrawingIndex));
        if (!drawing || !drawing->GetLoaded()) return -3;
        const bool first = std::find(mMaskedDrawings.begin(), mMaskedDrawings.end(), drawing) == mMaskedDrawings.end();
        if (first) mMaskedDrawings.reserve(mMaskedDrawings.size() + 1);
        if (!drawing->SetGripMask(strokes, count)) return -2;
        if (first) mMaskedDrawings.push_back(drawing);
        return 0;
    }

    int Document::QueryStrokes(uint32_t layerId, uint64_t drawingId, uint64_t revision,
        const ImmStrokeQueryV1 &query, ImmStrokeHitV1 *hits, uint32_t capacity, ImmStrokeQueryStatsV1 &stats)
    {
        if (!mEditing || revision != mPresentedRevision || HasUnpublishedEdits()) return -4;
        const auto *entry = iFindDrawingHandle(layerId, drawingId);
        if (!entry) return -1;
        Layer *layer = entry->mLayer;
        auto *paint = static_cast<LayerPaint *>(layer->GetImplementation());
        auto *drawing = dynamic_cast<DrawingStatic *>(paint->GetDrawing(entry->mDrawingIndex));
        if (!drawing || !drawing->GetLoaded()) return -3;
        float drawTime = 1.e30f;
        if (query.flags & IMM_PICK_CURRENT)
        {
            const auto *context = GetTimelinePreviewContext();
            if ((context && !context->Contains(layer)) || !layer->GetWorldVisible(context) ||
                layer->GetWorldOpacity(context) <= 0 || paint->GetCurrentDrawing() != drawing) return 0;
            drawTime = 2.0f * float(layer->GetDrawInTime()) - float(layer->GetAnimParam(2));
        }
        return drawing->QueryStrokes(query, drawTime, int32_t(layerId), drawingId, hits, capacity, stats);
    }

    int Document::ReadStroke(uint32_t layerId, uint64_t drawingId, uint64_t revision,
        uint32_t index, uint32_t capacity, StrokeSnapshot &out) const
    {
        if (!mRetainStrokePoints) return -3;
        if (!mEditing || revision != mPresentedRevision) return -4;
        const auto *entry = iFindDrawingHandle(layerId, drawingId);
        if (!entry) return -1;
        auto *paint = (LayerPaint *)entry->mLayer->GetImplementation();
        auto *drawing = dynamic_cast<DrawingStatic *>(paint->GetDrawing(entry->mDrawingIndex));
        if (!drawing || !drawing->GetLoaded()) return -4;
        out.strokeCount = drawing->GetNumStrokes();
        out.biggestStroke = drawing->GetGeometry()->mBiggestStroke;
        if (index == UINT32_MAX)
        {
            if (out.strokeCount)
            {
                const auto *first = drawing->GetStrokeRange(0);
                if (!first) return -3;
                out.colorSpace = first->colorSpace;
                out.flipped = first->flipped;
            }
            return 0;
        }
        if (index >= out.strokeCount) return -1;
        auto *range = drawing->GetStrokeRange(index);
        if (!range || !drawing->mSources || drawing->mSources->size() != out.strokeCount) return -3;
        const auto &source = *(*drawing->mSources)[index];
        out.colorSpace = range->colorSpace;
        out.flipped = range->flipped;
        out.geometry.mBrush = source.mBrush;
        out.geometry.mSourceId = source.mSourceId;
        out.geometry.mVisibility = source.mVisibility;
        out.pointCount = static_cast<uint32_t>(source.mPoints.size());
        if (!capacity) return 0;
        if (capacity < out.pointCount) return -2;
        out.geometry.mPoints = source.mPoints;
        return 0;
    }

    bool Document::GetDrawingHandle(uint32_t layerId, uint32_t drawingIndex, uint64_t * drawingIdOut) const
    {
        if (!mEditing || drawingIdOut == nullptr)
            return false;

        for (const DrawingHandleEntry & entry : mDrawingHandles)
        {
            if (entry.mLayer != nullptr && entry.mLayer->GetID() == layerId && entry.mDrawingIndex == drawingIndex)
            {
                *drawingIdOut = entry.mHandle;
                return true;
            }
        }
        return false;
    }

    bool Document::GetFrameDrawingHandle(
        uint32_t layerId, uint32_t frameIndex, uint64_t * drawingIdOut) const
    {
        if (!mEditing || drawingIdOut == nullptr)
            return false;
        Layer * layer = iFindAuthoringLayerById(mSequence.GetRoot(), layerId);
        if (layer == nullptr || layer->GetType() != Layer::Type::Paint)
            return false;
        LayerPaint * paint = (LayerPaint *)layer->GetImplementation();
        if (paint == nullptr || frameIndex >= paint->GetNumFrames())
            return false;
        const uint32_t * frames = paint->GetFrameBuffer();
        if (frames == nullptr)
            return false;
        return GetDrawingHandle(layerId, frames[frameIndex], drawingIdOut);
    }

    int32_t Document::QueueDrawingCreation(uint32_t layerId, uint64_t * drawingIdOut)
    {
        if (!mEditing)
            return -4;
        if (drawingIdOut == nullptr)
            return -2;
        // Async import holds private drawing indices and reads this owning vector.
        if (IsLoadingAsync(&mSequence))
            return -7;
        if (!mOpenDrawingCreations.empty() || !mOpenGeometryEdits.empty() ||
            (!mOpenFrameMappings.empty() || !mOpenFrameSequences.empty()) || !mOpenDrawingDeletions.empty() ||
            !mOpenLayerPropertyEdits.empty() || !mOpenAnimationKeyEdits.empty() ||
            !mOpenInitialSpawnAreaEdits.empty() || !mOpenSpawnAreaEdits.empty() ||
            !mOpenLayerCreations.empty() || !mOpenLayerDeletions.empty() ||
            !mOpenLayerReparents.empty())
            return -7;

        Layer * layer = iFindAuthoringLayerById(mSequence.GetRoot(), layerId);
        if (layer == nullptr)
            return -1;
        if (layer->GetType() != Layer::Type::Paint ||
            dynamic_cast<LayerPaintStatic *>((LayerPaint *)layer->GetImplementation()) == nullptr)
            return -3;

        const uint64_t drawingId = mNextDrawingHandle++;
        mOpenDrawingCreations.push_back(DrawingCreation{ layerId, drawingId });
        *drawingIdOut = drawingId;
        return 0;
    }

    int32_t Document::QueueDrawingDeletion(uint32_t layerId, uint64_t drawingId)
    {
        if (!mEditing)
            return -4;
        if (IsLoadingAsync(&mSequence))
            return -7;
        if (!mOpenDrawingCreations.empty() || !mOpenGeometryEdits.empty() ||
            mOpenFrameMappings.size() > 1 || mOpenFrameSequences.size() > 1 ||
            (!mOpenFrameMappings.empty() && !mOpenFrameSequences.empty()) || !mOpenDrawingDeletions.empty() ||
            !mOpenLayerPropertyEdits.empty() || !mOpenAnimationKeyEdits.empty() ||
            !mOpenInitialSpawnAreaEdits.empty() || !mOpenSpawnAreaEdits.empty() ||
            !mOpenLayerCreations.empty() || !mOpenLayerDeletions.empty() ||
            !mOpenLayerReparents.empty())
            return -7;

        const DrawingHandleEntry * entry = iFindDrawingHandle(layerId, drawingId);
        if (entry == nullptr || entry->mLayer == nullptr)
            return -1;
        LayerPaint * paint = entry->mLayer->GetType() == Layer::Type::Paint ?
            (LayerPaint *)entry->mLayer->GetImplementation() : nullptr;
        if (paint == nullptr || entry->mDrawingIndex >= paint->GetNumDrawings() ||
            dynamic_cast<DrawingStatic *>(
                paint->GetDrawing(static_cast<int>(entry->mDrawingIndex))) == nullptr)
            return -3;
        const FrameMapping * mapping = mOpenFrameMappings.empty() ?
            nullptr : &mOpenFrameMappings[0];
        const DrawingHandleEntry * mappedEntry = mapping != nullptr ?
            iFindDrawingHandle(mapping->mLayerId, mapping->mDrawingId) : nullptr;
        if (mapping != nullptr && (mapping->mLayerId != layerId || mappedEntry == nullptr ||
            mappedEntry->mLayer != entry->mLayer ||
            mappedEntry->mDrawingIndex == entry->mDrawingIndex))
            return -6;
        if (!mOpenFrameSequences.empty())
        {
            const FrameSequence & sequence = mOpenFrameSequences[0];
            if (sequence.mLayerId != layerId)
                return -6;
            for (uint64_t handle : sequence.mDrawingIds)
                if (handle == drawingId)
                    return -6;
        }
        else
        {
            const uint32_t * frames = paint->GetFrameBuffer();
            for (uint32_t frameIndex = 0; frameIndex < paint->GetNumFrames(); frameIndex++)
            {
                const bool remapped = mapping != nullptr && mapping->mFrameIndex == frameIndex;
                if (frames == nullptr || (!remapped && frames[frameIndex] == entry->mDrawingIndex))
                    return -6;
            }
        }

        mOpenDrawingDeletions.push_back(DrawingDeletion{ layerId, drawingId });
        return 0;
    }

    int32_t Document::QueueStrokeColors(uint32_t layerId, uint64_t drawingId,
        uint64_t expectedRevision, std::vector<StrokeColorEdit> edits)
    {
        if (!mEditing || mTimelinePreview || expectedRevision != mPresentedRevision)
            return -4;
        if (HasPendingEdits() || IsLoadingAsync(&mSequence) || !mOpenDrawingCreations.empty() ||
            !mOpenGeometryEdits.empty() || !mOpenFrameMappings.empty() || !mOpenFrameSequences.empty() ||
            !mOpenDrawingDeletions.empty() || !mOpenLayerPropertyEdits.empty() ||
            !mOpenAnimationKeyEdits.empty() || !mOpenInitialSpawnAreaEdits.empty() ||
            !mOpenSpawnAreaEdits.empty() || !mOpenLayerCreations.empty() ||
            !mOpenLayerDeletions.empty() || !mOpenLayerReparents.empty())
            return -7;
        const auto *entry = iFindDrawingHandle(layerId, drawingId);
        if (entry == nullptr)
            return -1;
        auto *paint = static_cast<LayerPaint *>(entry->mLayer->GetImplementation());
        auto *drawing = paint != nullptr ? dynamic_cast<DrawingStatic *>(paint->GetDrawing(entry->mDrawingIndex)) : nullptr;
        if (drawing == nullptr)
            return -3;
        if (mFileType == ImportType::EditablePaint || mAdoptedPaint)
        {
            // The displayed stroke can have fewer points than the source.
            // Reproject edited strokes so alpha changes can restore a point.
            if (!drawing->mSources || edits.empty()) return -6;
            GeometryEdit edit;
            edit.mMode = GeometryEditMode::ReplaceStrokes;
            edit.mLayerId = layerId;
            edit.mDrawingId = drawingId;
            edit.mExpectedRevision = expectedRevision;
            for (const auto &color : edits)
            {
                if (color.strokeIndex >= drawing->mSources->size()) return -6;
                const auto &src = *(*drawing->mSources)[color.strokeIndex];
                if (color.rgba.size() != 4 * src.mPoints.size()) return -6;
                edit.mElements.push_back(src);
                auto &stroke = edit.mElements.back();
                stroke.mStrokeIndex = color.strokeIndex;
                for (size_t i = 0; i < stroke.mPoints.size(); ++i)
                {
                    const auto *rgba = color.rgba.data() + 4 * i;
                    stroke.mPoints[i].mCol = vec3(rgba[0], rgba[1], rgba[2]);
                    stroke.mPoints[i].mAlpha = rgba[3];
                }
            }
            std::sort(edit.mElements.begin(), edit.mElements.end(),
                [](const AuthoringElementGeometry &a, const AuthoringElementGeometry &b) {
                    return a.mStrokeIndex < b.mStrokeIndex;
                });
            mOpenGeometryEdits.push_back(std::move(edit));
            return 0;
        }
        for (const auto &colorEdit : edits)
        {
            const auto *range = drawing->GetStrokeRange(colorEdit.strokeIndex);
            if (range == nullptr || colorEdit.rgba.size() != size_t(range->count) * 4)
                return -6;
        }
        GeometryEdit edit;
        edit.mLayerId = layerId;
        edit.mDrawingId = drawingId;
        edit.mExpectedRevision = expectedRevision;
        edit.mStrokeColors = std::move(edits);
        mOpenGeometryEdits.push_back(std::move(edit));
        return 0;
    }

    int32_t Document::QueueDrawingGeometry(uint32_t layerId, uint64_t drawingId,
        std::vector<AuthoringElementGeometry> elements,
        Drawing::ColorSpace colorSpace, bool flipped, float biggestStroke, GeometryEditMode mode,
        uint64_t expectedRevision, uint32_t strokeIndex, std::vector<uint32_t> removed)
    {
        if (!mEditing)
            return -4;
        const bool removeTail = mode == GeometryEditMode::RemoveAppended;
        const bool appendTail = mode == GeometryEditMode::Append;
        // Only a newly reserved handle can be initialised without geometry.
        // Clearing a published drawing must use the revision-checked erase path.
        const bool blank = mode == GeometryEditMode::Replace && elements.empty() &&
            iFindOpenDrawingCreation(layerId, drawingId) != nullptr;
        if ((removeTail && !elements.empty()) ||
            (!removed.empty() && mode != GeometryEditMode::Section) ||
            (!removeTail && ((!blank && elements.empty() && removed.empty()) || biggestStroke <= 0.0f)) ||
            (appendTail && elements.size() != 1))
            return -2;
        const bool incremental = mode != GeometryEditMode::Replace;
        if (incremental && (mTimelinePreview || expectedRevision != mPresentedRevision))
            return -4;
        if (incremental && (HasPendingEdits() || !mOpenDrawingCreations.empty()))
            return -7;
        // Background ReadDrawing may still be building this drawing's buffers.
        if (IsLoadingAsync(&mSequence))
            return -7;
        if (iFindDrawingHandle(layerId, drawingId) == nullptr &&
            iFindOpenDrawingCreation(layerId, drawingId) == nullptr)
            return -1;
        if ((!mOpenFrameMappings.empty() || !mOpenFrameSequences.empty()) || !mOpenDrawingDeletions.empty() ||
            !mOpenLayerPropertyEdits.empty() || !mOpenAnimationKeyEdits.empty() ||
            !mOpenInitialSpawnAreaEdits.empty() || !mOpenSpawnAreaEdits.empty() ||
            !mOpenLayerCreations.empty() || !mOpenLayerDeletions.empty() ||
            !mOpenLayerReparents.empty())
            return -7;

        // Drawing handles are unique across the document. Existing drawings on
        // different layers can share a publication, but each may be queued once.
        if (!mOpenGeometryEdits.empty())
        {
            if (!mOpenDrawingCreations.empty() || !mOpenGeometryEdits.front().mStrokeColors.empty()) return -7;
            for (const auto & prior : mOpenGeometryEdits)
                if (prior.mDrawingId == drawingId) return -7;
        }

        GeometryEdit edit;
        edit.mLayerId = layerId;
        edit.mDrawingId = drawingId;
        edit.mElements = std::move(elements);
        edit.mMode = mode;
        edit.mStrokeIndex = strokeIndex;
        edit.mRemovedStrokes = std::move(removed);
        edit.mExpectedRevision = expectedRevision;
        edit.mColorSpace = colorSpace;
        edit.mFlipped = flipped;
        edit.mBiggestStroke = biggestStroke;
        mOpenGeometryEdits.push_back(std::move(edit));
        return 0;
    }

    int32_t Document::QueueFrameMapping(
        uint32_t layerId, uint32_t frameIndex, uint64_t drawingId)
    {
        if (!mEditing)
            return -4;
        if ((!mOpenFrameMappings.empty() || !mOpenFrameSequences.empty()) || !mOpenDrawingDeletions.empty() ||
            !mOpenLayerPropertyEdits.empty() || !mOpenAnimationKeyEdits.empty() ||
            !mOpenInitialSpawnAreaEdits.empty() || !mOpenSpawnAreaEdits.empty() ||
            !mOpenLayerCreations.empty() || !mOpenLayerDeletions.empty() ||
            !mOpenLayerReparents.empty())
            return -7;

        if (!mOpenDrawingCreations.empty())
        {
            if (mOpenDrawingCreations.size() != 1 || mOpenGeometryEdits.size() != 1 ||
                mOpenDrawingCreations[0].mLayerId != layerId ||
                mOpenDrawingCreations[0].mDrawingId != drawingId ||
                mOpenGeometryEdits[0].mLayerId != layerId ||
                mOpenGeometryEdits[0].mDrawingId != drawingId)
                return -7;
            Layer * layer = iFindAuthoringLayerById(mSequence.GetRoot(), layerId);
            LayerPaint * paint = layer != nullptr && layer->GetType() == Layer::Type::Paint ?
                (LayerPaint *)layer->GetImplementation() : nullptr;
            if (paint == nullptr)
                return -3;
            if (frameIndex >= paint->GetNumFrames())
                return -2;

            mOpenFrameMappings.push_back(FrameMapping{ layerId, frameIndex, drawingId });
            return 0;
        }
        if (!mOpenGeometryEdits.empty())
            return -7;

        const DrawingHandleEntry * entry = iFindDrawingHandle(layerId, drawingId);
        if (entry == nullptr || entry->mLayer == nullptr)
            return -1;
        LayerPaint * paint = entry->mLayer->GetType() == Layer::Type::Paint ?
            (LayerPaint *)entry->mLayer->GetImplementation() : nullptr;
        if (paint == nullptr || entry->mDrawingIndex >= paint->GetNumDrawings() ||
            dynamic_cast<DrawingStatic *>(
            paint->GetDrawing(static_cast<int>(entry->mDrawingIndex))) == nullptr)
            return -3;
        if (frameIndex >= paint->GetNumFrames())
            return -2;

        mOpenFrameMappings.push_back(FrameMapping{ layerId, frameIndex, drawingId });
        return 0;
    }

    int32_t Document::QueueFrameSequence(uint32_t layerId, std::vector<uint64_t> drawingIds)
    {
        if (!mEditing)
            return -4;
        if (drawingIds.size() > kMaxFrameSequenceLength)
            return -2;
        const bool creationTargetsGeometry = mOpenDrawingCreations.size() == 1 &&
            mOpenGeometryEdits.size() == 1 && mOpenDrawingCreations[0].mLayerId == layerId &&
            mOpenGeometryEdits[0].mLayerId == layerId &&
            mOpenDrawingCreations[0].mDrawingId == mOpenGeometryEdits[0].mDrawingId;
        if (!mOpenFrameMappings.empty() || !mOpenFrameSequences.empty() ||
            !mOpenLayerPropertyEdits.empty() || !mOpenAnimationKeyEdits.empty() ||
            !mOpenInitialSpawnAreaEdits.empty() || !mOpenSpawnAreaEdits.empty() ||
            !mOpenLayerCreations.empty() || !mOpenLayerDeletions.empty() || !mOpenLayerReparents.empty() ||
            ((!mOpenDrawingCreations.empty() || !mOpenGeometryEdits.empty()) && !creationTargetsGeometry) ||
            mOpenDrawingDeletions.size() > 1 || (creationTargetsGeometry && !mOpenDrawingDeletions.empty()))
            return -7;
        Layer * layer = iFindAuthoringLayerById(mSequence.GetRoot(), layerId);
        if (layer == nullptr)
            return -1;
        if (layer->GetType() != Layer::Type::Paint ||
            dynamic_cast<LayerPaintStatic *>((LayerPaint *)layer->GetImplementation()) == nullptr)
            return -3;
        if (!mOpenDrawingDeletions.empty() && mOpenDrawingDeletions[0].mLayerId != layerId)
            return -6;
        try
        {
            // Tables may contain one million held frames. Resolve each handle once
            // instead of scanning every drawing for every repeated frame.
            std::unordered_map<uint64_t, uint32_t> indices;
            const auto * paint = static_cast<LayerPaintStatic *>(layer->GetImplementation());
            indices.reserve(static_cast<size_t>(paint->GetNumDrawings()) + 1);
            for (const DrawingHandleEntry & entry : mDrawingHandles)
                if (entry.mLayer == layer && entry.mDrawingIndex < paint->GetNumDrawings())
                    indices.emplace(entry.mHandle, entry.mDrawingIndex);
            if (creationTargetsGeometry)
                indices.emplace(mOpenDrawingCreations[0].mDrawingId, paint->GetNumDrawings());
            for (uint64_t handle : drawingIds)
            {
                if (handle == 0 || indices.find(handle) == indices.end())
                    return -1;
                if (!mOpenDrawingDeletions.empty() && handle == mOpenDrawingDeletions[0].mDrawingId)
                    return -6;
            }
            mOpenFrameSequences.push_back(FrameSequence{layerId, std::move(drawingIds)});
            return 0;
        }
        catch (const std::bad_alloc &)
        {
            return -5;
        }
    }

    int32_t Document::iCheckPropertyQueue(uint32_t layerId, bool allowGeometry)
    {
        if (!mEditing)
            return -4;
        if (!mOpenDrawingCreations.empty() || (!allowGeometry && !mOpenGeometryEdits.empty()) ||
            (!mOpenFrameMappings.empty() || !mOpenFrameSequences.empty()) || !mOpenDrawingDeletions.empty() ||
            (!mOpenLayerPropertyEdits.empty() && (mOpenLayerPropertyEdits[0].mLayerId != layerId ||
                mOpenLayerPropertyEdits[0].mSetCameras || mOpenLayerPropertyEdits[0].mSetBackground || !mOpenLayerPropertyEdits[0].mPaintRates.empty())) ||
            !mOpenAnimationKeyEdits.empty() ||
            !mOpenInitialSpawnAreaEdits.empty() || !mOpenSpawnAreaEdits.empty() ||
            !mOpenLayerCreations.empty() || !mOpenLayerDeletions.empty() ||
            !mOpenLayerReparents.empty())
            return -7;
        return 0;
    }

    int32_t Document::iResolvePaintRates(std::vector<PaintRate> & rates)
    {
        if (mTimelinePreview || IsLoadingAsync(&mSequence)) return -7;
        for (auto & rate : rates)
        {
            rate.layer = iFindAuthoringLayerById(mSequence.GetRoot(), rate.id);
            if (!rate.layer) return -1;
            if (rate.layer->GetType() != Layer::Type::Paint || !rate.layer->GetLoaded() ||
                !dynamic_cast<LayerPaintStatic *>((LayerPaint *)rate.layer->GetImplementation())) return -3;
        }
        return 0;
    }

    int32_t Document::QueueCameraTrack(const CameraTrack &track)
    {
        if (!mEditing || !mSequence.GetRoot()) return -4;
        LayerPropertyEdit edit{};
        edit.mLayerId = mSequence.GetRoot()->GetID();
        const int status = iCheckPropertyQueue(edit.mLayerId);
        if (status) return status;
        if (!mOpenLayerPropertyEdits.empty() || mTimelinePreview) return -7;
        CameraTrack mapped;
        if (!track.Remap(mSequence.GetRoot(), mapped, ImmCore::CameraTrack::Mapping::Validate)) return -2;
        edit.mSetCameras = true;
        edit.mCameras = track;
        mOpenLayerPropertyEdits.push_back(std::move(edit));
        return 0;
    }

    int32_t Document::QueueBackgroundColor(const vec3 & color)
    {
        if (!mEditing || !mSequence.GetRoot()) return -4;
        const auto valid = [](float v) { return std::isfinite(v) && v >= 0.0f && v <= 1.0f; };
        if (!valid(color.x) || !valid(color.y) || !valid(color.z)) return -2;
        LayerPropertyEdit edit{};
        edit.mLayerId = mSequence.GetRoot()->GetID();
        const int status = iCheckPropertyQueue(edit.mLayerId);
        if (status) return status;
        if (!mOpenLayerPropertyEdits.empty() || mTimelinePreview) return -7;
        edit.mSetBackground = true;
        edit.mBackground = color;
        mOpenLayerPropertyEdits.push_back(std::move(edit));
        return 0;
    }

    int32_t Document::QueuePaintFrameRates(const int32_t * ids, const uint32_t * rates, uint32_t count)
    {
        if (!ids || !rates || !count) return -2;
        const int32_t status = iCheckPropertyQueue(ids[0]);
        if (status) return status;
        if (!mOpenLayerPropertyEdits.empty()) return -7;
        LayerPropertyEdit edit{};
        edit.mLayerId = ids[0];
        for (uint32_t i = 0; i < count; ++i)
        {
            // piTick asserts for rates outside its table.
            if (ids[i] < 0 || !rates[i] || rates[i] > 504 || !piTick::IsFramerateAllowed(rates[i])) return -2;
            const uint32_t id = static_cast<uint32_t>(ids[i]);
            for (const auto & rate : edit.mPaintRates)
                if (rate.id == id) return -2;
            edit.mPaintRates.push_back({id, rates[i], nullptr});
        }
        const int32_t result = iResolvePaintRates(edit.mPaintRates);
        if (result) return result;
        mOpenLayerPropertyEdits.push_back(std::move(edit));
        return 0;
    }

    int32_t Document::QueueLayerProperties(uint32_t layerId,
        bool setVisibility, bool visible, bool setOpacity, float opacity,
        bool setTransform, const trans3d & transform, bool setPaintRepeat, uint32_t paintRepeat,
        const wchar_t * newName, const trans3d * newPivot, const GroupTiming * timing, const SoundMix * mix)
    {
        const bool rebase = !mOpenGeometryEdits.empty() && !mTimelinePreview &&
            (setTransform || newPivot) && !setVisibility && !setOpacity && !setPaintRepeat &&
            !newName && !timing && !mix;
        const int32_t status = iCheckPropertyQueue(layerId, rebase);
        if (status) return status;
        Layer * layer = iFindAuthoringLayerById(mSequence.GetRoot(), layerId);
        if (layer == nullptr)
            return -1;
        if (rebase)
        {
            if (layer->GetType() != Layer::Type::Paint) return -3;
            for (const auto & edit : mOpenGeometryEdits)
                if (edit.mLayerId != layerId) return -7;
        }
        if (!setVisibility && !setOpacity && !setTransform && !setPaintRepeat && newName == nullptr && newPivot == nullptr && timing == nullptr && !mix)
            return -2;
        if (mix)
        {
            if (layer->GetType() != Layer::Type::Sound || !layer->GetImplementation()) return -3;
            if (!mOpenLayerPropertyEdits.empty() && mOpenLayerPropertyEdits[0].mSetMix &&
                (mix->source || mix->setSpatial || mOpenLayerPropertyEdits[0].mMix.source ||
                    mOpenLayerPropertyEdits[0].mMix.setSpatial)) return -7;
            if (!std::isfinite(mix->gain) || mix->gain < 0 || mix->gain > 1) return -2;
        }
        if (timing)
        {
            if (layer->GetParent() == nullptr || layer->GetType() != Layer::Type::Group) return -3;
            if (mTimelinePreview || IsLoadingAsync(&mSequence)) return -7;
            if (timing->durationTicks < 0) return -2;
        }
        if (setVisibility)
        {
            const int32_t result = iValidateVisibility(&mSequence, layer);
            if (result != 0) return result;
        }
        if (newPivot != nullptr)
        {
            if (layer->GetParent() == nullptr || (layer->GetType() != Layer::Type::Group &&
                layer->GetType() != Layer::Type::Paint && layer->GetType() != Layer::Type::SpawnArea)) return -3;
            if (IsLoadingAsync(&mSequence)) return -7;
            const trans3d & p = *newPivot;
            const double q2 = p.mRotation.x * p.mRotation.x + p.mRotation.y * p.mRotation.y +
                p.mRotation.z * p.mRotation.z + p.mRotation.w * p.mRotation.w;
            if (!std::isfinite(p.mTranslation.x) || !std::isfinite(p.mTranslation.y) ||
                !std::isfinite(p.mTranslation.z) || !std::isfinite(p.mRotation.x) ||
                !std::isfinite(p.mRotation.y) || !std::isfinite(p.mRotation.z) ||
                !std::isfinite(p.mRotation.w) || !std::isfinite(p.mScale) || p.mScale <= 0.0 ||
                std::fabs(q2 - 1.0) > 0.001 || p.mFlip < flip3::N || p.mFlip > flip3::Z) return -2;
        }
        if (newName != nullptr)
        {
            if (*newName == 0) return -2;
            if (layer->GetParent() == nullptr || (layer->GetType() != Layer::Type::Group &&
                layer->GetType() != Layer::Type::Paint && layer->GetType() != Layer::Type::SpawnArea)) return -3;
            if (IsLoadingAsync(&mSequence)) return -7;
        }
        if (setPaintRepeat && (layer->GetType() != Layer::Type::Paint ||
            dynamic_cast<LayerPaintStatic *>((LayerPaint *)layer->GetImplementation()) == nullptr))
            return -3;
        if (setOpacity && (!std::isfinite(opacity) || opacity < 0.0f || opacity > 1.0f))
            return -2;
        if (setTransform)
        {
            const double quaternionLengthSquared =
                transform.mRotation.x * transform.mRotation.x +
                transform.mRotation.y * transform.mRotation.y +
                transform.mRotation.z * transform.mRotation.z +
                transform.mRotation.w * transform.mRotation.w;
            if (!std::isfinite(transform.mTranslation.x) ||
                !std::isfinite(transform.mTranslation.y) ||
                !std::isfinite(transform.mTranslation.z) ||
                !std::isfinite(transform.mRotation.x) ||
                !std::isfinite(transform.mRotation.y) ||
                !std::isfinite(transform.mRotation.z) ||
                !std::isfinite(transform.mRotation.w) ||
                !std::isfinite(transform.mScale) || transform.mScale <= 0.0 ||
                std::fabs(quaternionLengthSquared - 1.0) > 0.001 ||
                transform.mFlip < flip3::N || transform.mFlip > flip3::Z)
                return -2;
        }
        // Build privately so a failed name allocation cannot partially change
        // an earlier accepted command. Repeated fields use the last value.
        LayerPropertyEdit edit = mOpenLayerPropertyEdits.empty() ? LayerPropertyEdit{} : mOpenLayerPropertyEdits[0];
        edit.mLayerId = layerId;
        if (setVisibility) { edit.mSetVisibility = true; edit.mVisible = visible; }
        if (setOpacity) { edit.mSetOpacity = true; edit.mOpacity = opacity; }
        if (setTransform) { edit.mSetTransform = true; edit.mTransform = transform; }
        if (setPaintRepeat) { edit.mSetPaintRepeat = true; edit.mPaintRepeat = paintRepeat; }
        if (mix) { edit.mSetMix = true; edit.mMix = *mix; }
        if (timing) { edit.mSetGroupTiming = true; edit.mGroupTiming = *timing; }
        if (newName != nullptr) edit.mName = newName;
        if (newPivot != nullptr) { edit.mSetPivot = true; edit.mPivot = *newPivot; }
        if (mOpenLayerPropertyEdits.empty()) mOpenLayerPropertyEdits.push_back(std::move(edit));
        else mOpenLayerPropertyEdits[0] = std::move(edit);
        return 0;
    }

    int32_t Document::GetAnimationKeyEditability(uint32_t layerId, Layer::AnimProperty property)
    {
        if (!mEditing) return -4;
        if (IsLoadingAsync(&mSequence)) return -7;
        return iValidateAnimationKeyTarget(&mSequence,
            iFindAuthoringLayerById(mSequence.GetRoot(), layerId), property);
    }

    int32_t Document::QueueAnimationKey(uint32_t layerId, Layer::AnimProperty property,
        piTick time, const Layer::AnimValue & value, Layer::InterpolationType interpolation)
    {
        if (!mEditing)
            return -4;
        if (!mOpenDrawingCreations.empty() || !mOpenGeometryEdits.empty() ||
            (!mOpenFrameMappings.empty() || !mOpenFrameSequences.empty()) || !mOpenDrawingDeletions.empty() ||
            !mOpenLayerPropertyEdits.empty() ||
            !mOpenInitialSpawnAreaEdits.empty() || !mOpenSpawnAreaEdits.empty() ||
            !mOpenLayerCreations.empty() || !mOpenLayerDeletions.empty() ||
            !mOpenLayerReparents.empty())
            return -7;
        Layer * layer = iFindAuthoringLayerById(mSequence.GetRoot(), layerId);
        if (layer == nullptr)
            return -1;
        const int32_t targetResult = iValidateAnimationKeyTarget(&mSequence, layer, property);
        if (targetResult != 0) return targetResult;
        const bool actionKey = property == Layer::AnimProperty::Action;
        if (actionKey)
        {
            const int32_t result = iValidateTimelineAction(layer, mSequence.GetRoot(), &value);
            if (result != 0) return result;
        }
        const bool playbackKey = property == Layer::AnimProperty::Loop || property == Layer::AnimProperty::Offset;
        if (time < piTick(0))
            return -2;
        if (interpolation < Layer::InterpolationType::None ||
            interpolation >= Layer::InterpolationType::MAX)
            return -2;
        if ((playbackKey || actionKey) && interpolation != Layer::InterpolationType::None)
            return -2;
        if (property == Layer::AnimProperty::Opacity &&
            (!std::isfinite(value.mFloat) || value.mFloat < 0.0f || value.mFloat > 1.0f))
            return -2;
        if (property == Layer::AnimProperty::DrawInTime &&
            (!std::isfinite(value.mDouble) || value.mDouble < 0.0))
            return -2;
        if (property == Layer::AnimProperty::Transform)
        {
            const trans3d & transform = value.mTransform;
            const double quaternionLengthSquared =
                transform.mRotation.x * transform.mRotation.x +
                transform.mRotation.y * transform.mRotation.y +
                transform.mRotation.z * transform.mRotation.z +
                transform.mRotation.w * transform.mRotation.w;
            if (!std::isfinite(transform.mTranslation.x) ||
                !std::isfinite(transform.mTranslation.y) ||
                !std::isfinite(transform.mTranslation.z) ||
                !std::isfinite(transform.mRotation.x) ||
                !std::isfinite(transform.mRotation.y) ||
                !std::isfinite(transform.mRotation.z) ||
                !std::isfinite(transform.mRotation.w) ||
                !std::isfinite(transform.mScale) || transform.mScale <= 0.0 ||
                std::fabs(quaternionLengthSquared - 1.0) > 0.001 ||
                transform.mFlip < flip3::N || transform.mFlip > flip3::Z)
                return -2;
        }
        mOpenAnimationKeyEdits.push_back(AnimationKeyEdit{
            layerId, property, time, value, interpolation, false });
        return 0;
    }

    int32_t Document::QueueAnimationKeyRemoval(uint32_t layerId,
        Layer::AnimProperty property, piTick time)
    {
        if (!mEditing)
            return -4;
        if (!mOpenDrawingCreations.empty() || !mOpenGeometryEdits.empty() ||
            (!mOpenFrameMappings.empty() || !mOpenFrameSequences.empty()) || !mOpenDrawingDeletions.empty() ||
            !mOpenLayerPropertyEdits.empty() ||
            !mOpenInitialSpawnAreaEdits.empty() || !mOpenSpawnAreaEdits.empty() ||
            !mOpenLayerCreations.empty() || !mOpenLayerDeletions.empty() ||
            !mOpenLayerReparents.empty())
            return -7;
        Layer * layer = iFindAuthoringLayerById(mSequence.GetRoot(), layerId);
        if (layer == nullptr)
            return -1;
        const int32_t targetResult = iValidateAnimationKeyTarget(&mSequence, layer, property);
        if (targetResult != 0) return targetResult;
        if (time < piTick(0))
            return -2;
        Layer::AnimValue value;
        value.init();
        mOpenAnimationKeyEdits.push_back(AnimationKeyEdit{
            layerId, property, time, value, Layer::InterpolationType::None, true });
        return 0;
    }

    int32_t Document::QueueInitialSpawnArea(uint32_t layerId)
    {
        if (!mEditing)
            return -4;
        if (!mOpenDrawingCreations.empty() || !mOpenGeometryEdits.empty() ||
            (!mOpenFrameMappings.empty() || !mOpenFrameSequences.empty()) || !mOpenDrawingDeletions.empty() ||
            !mOpenLayerPropertyEdits.empty() || !mOpenAnimationKeyEdits.empty() ||
            !mOpenInitialSpawnAreaEdits.empty() || !mOpenSpawnAreaEdits.empty() ||
            !mOpenLayerCreations.empty() || !mOpenLayerDeletions.empty() ||
            !mOpenLayerReparents.empty())
            return -7;
        Layer * layer = iFindAuthoringLayerById(mSequence.GetRoot(), layerId);
        if (layer == nullptr)
            return -1;
        if (layer->GetType() != Layer::Type::SpawnArea)
            return -3;
        mOpenInitialSpawnAreaEdits.push_back(InitialSpawnAreaEdit{ layerId });
        return 0;
    }

    int32_t Document::QueueSpawnArea(uint32_t layerId,
        const LayerSpawnArea::Volume & volume, LayerSpawnArea::TrackingLevel tracking,
        const trans3d & transform, std::shared_ptr<const LayerSpawnArea::Thumbnail> thumbnail)
    {
        if (!mEditing)
            return -4;
        if (!mOpenDrawingCreations.empty() || !mOpenGeometryEdits.empty() ||
            (!mOpenFrameMappings.empty() || !mOpenFrameSequences.empty()) || !mOpenDrawingDeletions.empty() ||
            !mOpenLayerPropertyEdits.empty() || !mOpenAnimationKeyEdits.empty() ||
            !mOpenInitialSpawnAreaEdits.empty() || !mOpenSpawnAreaEdits.empty() ||
            !mOpenLayerCreations.empty() || !mOpenLayerDeletions.empty() ||
            !mOpenLayerReparents.empty())
            return -7;
        Layer * layer = iFindAuthoringLayerById(mSequence.GetRoot(), layerId);
        if (layer == nullptr)
            return -1;
        if (layer->GetType() != Layer::Type::SpawnArea || layer->GetImplementation() == nullptr)
            return -3;
        if (thumbnail)
        {
            SpawnAreaEdit edit{};
            edit.mLayerId = layerId;
            edit.mThumbnail = std::move(thumbnail);
            mOpenSpawnAreaEdits.push_back(std::move(edit));
            return 0;
        }
        if (tracking != LayerSpawnArea::TrackingLevel::Floor &&
            tracking != LayerSpawnArea::TrackingLevel::Eye)
            return -2;
        if (volume.mType == LayerSpawnArea::Volume::Type::Sphere)
        {
            const vec4 & sphere = volume.mShape.mSphere;
            if (!std::isfinite(sphere.x) || !std::isfinite(sphere.y) ||
                !std::isfinite(sphere.z) || !std::isfinite(sphere.w) || sphere.w <= 0.0f)
                return -2;
        }
        else if (volume.mType == LayerSpawnArea::Volume::Type::Box)
        {
            const bound3 & box = volume.mShape.mBox;
            if (!std::isfinite(box.mMinX) || !std::isfinite(box.mMinY) ||
                !std::isfinite(box.mMinZ) || !std::isfinite(box.mMaxX) ||
                !std::isfinite(box.mMaxY) || !std::isfinite(box.mMaxZ) ||
                box.mMinX >= box.mMaxX || box.mMinY >= box.mMaxY ||
                box.mMinZ >= box.mMaxZ)
                return -2;
        }
        else
        {
            return -2;
        }
        const double quaternionLengthSquared =
            transform.mRotation.x * transform.mRotation.x +
            transform.mRotation.y * transform.mRotation.y +
            transform.mRotation.z * transform.mRotation.z +
            transform.mRotation.w * transform.mRotation.w;
        if (!std::isfinite(transform.mTranslation.x) ||
            !std::isfinite(transform.mTranslation.y) ||
            !std::isfinite(transform.mTranslation.z) ||
            !std::isfinite(transform.mRotation.x) ||
            !std::isfinite(transform.mRotation.y) ||
            !std::isfinite(transform.mRotation.z) ||
            !std::isfinite(transform.mRotation.w) ||
            !std::isfinite(transform.mScale) || transform.mScale <= 0.0 ||
            std::fabs(quaternionLengthSquared - 1.0) > 0.001 ||
            transform.mFlip != flip3::N)
            return -2;
        mOpenSpawnAreaEdits.push_back(SpawnAreaEdit{ layerId, volume, tracking, transform, nullptr });
        return 0;
    }

    int32_t Document::QueueGroupLayerCreation(uint32_t parentLayerId,
        std::wstring name, uint32_t * layerIdOut, int32_t childIndex, bool sequence)
    {
        const int result = iQueueLayerCreation(parentLayerId, std::move(name), Layer::Type::Group, layerIdOut, childIndex);
        if (!result) mOpenLayerCreations.back().mSequence = sequence;
        return result;
    }

    int32_t Document::QueuePaintLayerCreation(uint32_t parentLayerId,
        std::wstring name, uint32_t * layerIdOut, int32_t childIndex)
    {
        return iQueueLayerCreation(parentLayerId, std::move(name), Layer::Type::Paint, layerIdOut, childIndex);
    }

    int32_t Document::GetSoundMix(uint32_t layerId, float * gain, int32_t * loop, int32_t * muted, int32_t * solo)
    {
        if (!mEditing) return -4;
        Layer * layer = iFindAuthoringLayerById(mSequence.GetRoot(), layerId);
        if (!layer || layer->GetType() != Layer::Type::Sound || !layer->GetImplementation()) return -3;
        auto * sound = static_cast<LayerSound *>(layer->GetImplementation());
        if (!gain || !loop || !muted || !solo) return -2;
        *gain = sound->GetGain();
        *loop = sound->GetLooping();
        *muted = sound->mMuted;
        *solo = sound->mSolo;
        return 0;
    }

    int32_t Document::GetSoundSourceInfo(uint32_t layerId, uint64_t *version, uint64_t *bytes, int32_t *channels)
    {
        if (!version || !bytes || !channels) return -2;
        if (!mEditing || IsLoadingAsync(&mSequence)) return -4;
        auto *layer = iFindAuthoringLayerById(mSequence.GetRoot(), layerId);
        if (!layer || layer->GetType() != Layer::Type::Sound || !layer->GetLoaded()) return -3;
        auto *sound = static_cast<LayerSound *>(layer->GetImplementation());
        if (!sound || !sound->GetSound()->mData) return -3;
        *version = sound->SourceVersion();
        *bytes = sound->GetSound()->mDataSize + sound->GetEncodedSound().size();
        *channels = sound->GetSound()->mNumChannels;
        return 0;
    }

    int32_t Document::GetSoundSpatial(uint32_t layerId, SoundSpatial &spatial)
    {
        uint64_t version, bytes;
        int32_t channels;
        int result = GetSoundSourceInfo(layerId, &version, &bytes, &channels);
        if (result) return result;
        auto *layer = iFindAuthoringLayerById(mSequence.GetRoot(), layerId);
        auto *sound = static_cast<LayerSound *>(layer->GetImplementation());
        if (channels != 1 || sound->GetType() == LayerSound::Type::Ambisonic) return -3;
        spatial = sound->GetSpatial();
        return 0;
    }

    int32_t Document::QueueSoundSpatial(uint32_t layerId, const SoundSpatial &s)
    {
        SoundSpatial current;
        int result = GetSoundSpatial(layerId, current);
        if (result) return result;
        const float limit = s.modifier == 2 ? 1.5707963f : 3.1415927f;
        if ((s.type != 0 && s.type != 2) || s.attenuation < 0 || s.attenuation > 2 ||
            s.modifier < 0 || s.modifier > 2 || !std::isfinite(s.nearDistance) || !std::isfinite(s.farDistance) ||
            s.nearDistance < 0 || s.farDistance < 0 ||
            (s.attenuation && s.nearDistance >= s.farDistance) ||
            !(s.angleX >= 0 && s.angleY >= 0 && s.band >= 0 && s.outside >= 0 && s.outside <= 1) ||
            s.angleX + s.band > limit || s.angleY + s.band > limit) return -2;
        SoundMix mix;
        mix.setSpatial = true;
        mix.spatial = s;
        return QueueLayerProperties(layerId, false, false, false, 1.0f, false, trans3d::identity(),
            false, 0, nullptr, nullptr, nullptr, &mix);
    }

    int32_t Document::QueueSoundSwap(uint32_t layerId, uint64_t version, const SoundSwap &swap)
    {
        uint64_t current, bytes;
        int32_t channels;
        int result = GetSoundSourceInfo(layerId, &current, &bytes, &channels);
        if (result) return result;
        if (!swap || !swap->wave.mData) return -2;
        if (current != version || swap->version == current) return -4;
        auto *layer = iFindAuthoringLayerById(mSequence.GetRoot(), layerId);
        auto *sound = static_cast<LayerSound *>(layer->GetImplementation());
        if (sound->GetType() == LayerSound::Type::Ambisonic ||
            (sound->GetType() == LayerSound::Type::Positional && swap->wave.mNumChannels != 1)) return -3;
        SoundMix mix;
        mix.source = swap;
        return QueueLayerProperties(layerId, false, false, false, 1.0f, false, trans3d::identity(),
            false, 0, nullptr, nullptr, nullptr, &mix);
    }

    int32_t Document::QueueSoundMix(uint32_t layerId, float gain, int32_t loop)
    {
        SoundMix mix;
        mix.gain = gain;
        mix.loop = loop != 0;
        return QueueLayerProperties(layerId, false, false, false, 1.0f, false, trans3d::identity(),
            false, 0, nullptr, nullptr, nullptr, &mix);
    }

    int32_t Document::SetSoundMonitor(uint32_t layerId, int32_t muted, int32_t solo, float previewGain)
    {
        if (!mEditing) return -4;
        Layer * layer = iFindAuthoringLayerById(mSequence.GetRoot(), layerId);
        if (!layer || layer->GetType() != Layer::Type::Sound || !layer->GetImplementation()) return -3;
        auto * sound = static_cast<LayerSound *>(layer->GetImplementation());
        if (!std::isfinite(previewGain) || (previewGain != -1 && (previewGain < 0 || previewGain > 1))) return -2;
        sound->mPreviewGain = previewGain;
        sound->mMuted = muted != 0;
        if (sound->mSolo != (solo != 0))
        {
            sound->mSolo = solo != 0;
            iRefreshSoundMonitors(mSequence.GetRoot());
        }
        return 0;
    }

    int32_t Document::GetSoundPeaks(uint32_t layerId, uint32_t * info, uint32_t bins, float * peaks, uint32_t capacity)
    {
        if (!mEditing || !info || (bins && !peaks)) return -2;
        Layer * layer = iFindAuthoringLayerById(mSequence.GetRoot(), layerId);
        if (!layer || layer->GetType() != Layer::Type::Sound || !layer->GetLoaded()) return -4;
        auto * sound = static_cast<LayerSound *>(layer->GetImplementation());
        if (!sound || sound->GetCompressed()) return -3;
        const auto * wave = sound->GetSound();
        const int channels = wave->mNumChannels;
        if (!wave->mData || wave->mBits != 16 || wave->mRate <= 0 ||
            (channels != 1 && channels != 2 && channels != 4)) return -3;
        const uint64_t frames = wave->mDataSize / (2 * channels);
        if (!frames || frames > UINT32_MAX || bins > frames || bins > 65536 || bins * channels > capacity) return -2;
        info[0] = static_cast<uint32_t>(frames);
        info[1] = wave->mRate;
        info[2] = channels;
        info[3] = sound->GetLooping() ? 1u : 0u;
        const auto * samples = static_cast<const int16_t *>(wave->mData);
        for (uint32_t bin = 0; bin < bins; ++bin)
        {
            const uint64_t end = frames * (bin + 1) / bins;
            int maxima[4] = {};
            for (uint64_t frame = frames * bin / bins; frame < end; ++frame)
                for (int c = 0; c < channels; ++c)
                {
                    const int value = samples[frame * channels + c];
                    const int magnitude = value < 0 ? -value : value;
                    if (magnitude > maxima[c]) maxima[c] = magnitude;
                }
            for (int c = 0; c < channels; ++c)
                peaks[bin * channels + c] = maxima[c] / 32768.0f;
        }
        return 0;
    }

    int32_t Document::CaptureModel(uint32_t layerId, uint64_t revision, const uint8_t **bytes, uint64_t *size, uint32_t *flags)
    {
        if (!mEditing || IsLoadingAsync(&mSequence)) return -4;
        if (revision != mPresentedRevision || revision != mRequestedRevision) return -7;
        auto *layer = iFindAuthoringLayerById(mSequence.GetRoot(), layerId);
        if (!layer || layer->GetType() != Layer::Type::Model || !layer->GetLoaded()) return -3;
        auto *model = static_cast<LayerModel *>(layer->GetImplementation());
        if (!model) return -3;
        piTArray<uint8_t> data;
        if (!data.Init(0, false)) return -5;
        const bool valid = model->GetMesh()->WriteToMemory(&data) && data.GetLength() <= 256ull * 1024 * 1024 &&
            piMeshValidateSerialized(data.GetAddress(0), data.GetLength());
        auto *copy = valid ? new (std::nothrow) uint8_t[data.GetLength()] : nullptr;
        if (copy)
        {
            memcpy(copy, data.GetAddress(0), data.GetLength());
            *bytes = copy;
            *size = data.GetLength();
            *flags = uint32_t(model->GetShadingModel()) | (model->GetRenderWireframe() ? 2u : 0u);
        }
        data.End();
        return copy ? 0 : valid ? -5 : -6;
    }

    int32_t Document::GetModelInfo(uint32_t layerId, uint64_t *version, uint64_t *bytes, int32_t *vertices, int32_t *faces)
    {
        if (!version || !bytes || !vertices || !faces) return -2;
        if (!mEditing || IsLoadingAsync(&mSequence)) return -4;
        auto *layer = iFindAuthoringLayerById(mSequence.GetRoot(), layerId);
        if (!layer || layer->GetType() != Layer::Type::Model || !layer->GetLoaded()) return -3;
        auto *model = static_cast<LayerModel *>(layer->GetImplementation());
        if (!model) return -3;
        *version = model->MeshVersion();
        auto *mesh = model->GetMesh();
        *vertices = mesh->mVertexData.mVertexArray[0].mNum;
        *bytes = 0;
        *faces = 0;
        for (int i = 0; i < mesh->mVertexData.mNumVertexArrays; ++i)
        {
            const auto &stream = mesh->mVertexData.mVertexArray[i];
            *bytes += uint64_t(stream.mNum) * stream.mFormat.mStride;
        }
        for (int i = 0; i < mesh->mFaceData.mNumIndexArrays; ++i)
            *faces += mesh->mFaceData.mIndexArray[i].mNum;
        *bytes += uint64_t(*faces) * sizeof(piMesh::Face32);
        return 0;
    }

    int32_t Document::QueueModelSwap(uint32_t layerId, uint64_t version, const ModelSwap &asset)
    {
        int result = iCheckPropertyQueue(layerId, false);
        if (result) return result;
        if (mTimelinePreview || !mOpenLayerPropertyEdits.empty()) return -7;
        uint64_t current, bytes;
        int32_t vertices, faces;
        result = GetModelInfo(layerId, &current, &bytes, &vertices, &faces);
        if (result) return result;
        if (!asset || current != version || current == asset->version) return -4;
        mOpenLayerPropertyEdits.emplace_back();
        auto &edit = mOpenLayerPropertyEdits.front();
        edit.mLayerId = layerId;
        edit.mModel = asset;
        return 0;
    }

    int32_t Document::QueueReferenceCopy(uint32_t source, uint32_t parent, std::wstring name, int32_t index, uint32_t *id)
    {
        if (!mEditing || HasUnpublishedEdits() || IsLoadingAsync(&mSequence) || mTimelinePreview) return -7;
        Layer *layer = iFindAuthoringLayerById(mSequence.GetRoot(), source);
        if (!layer || !layer->GetLoaded() || !layer->GetImplementation()) return -3;
        const auto type = layer->GetType();
        if (type != Layer::Type::SpawnArea && type != Layer::Type::Model &&
            type != Layer::Type::Picture && type != Layer::Type::Sound) return -3;
        if (type == Layer::Type::Sound && !static_cast<LayerSound *>(layer->GetImplementation())->GetSound()->mData)
            return -3;
        if (type == Layer::Type::Picture && !static_cast<LayerPicture *>(layer->GetImplementation())->GetImage()->GetData(0))
            return -3;
        // Check the loaded source before creating a group. Source actions are
        // deliberately excluded from the copy and from the undo estimate.
        if (!id) return 0;
        const int result = iQueueLayerCreation(parent, std::move(name), type, id, index);
        if (!result) mOpenLayerCreations.back().mReferenceSource = source;
        return result;
    }

    int32_t Document::QueueModelLayer(uint32_t parentId, std::wstring name, int32_t index,
        const ModelSwap &asset, uint32_t *id)
    {
        if (!asset || asset->version != UINT64_MAX) return -2;
        const int result = iQueueLayerCreation(parentId, std::move(name), Layer::Type::Model, id, index);
        if (!result) mOpenLayerCreations.back().mModel = asset;
        return result;
    }

    int32_t Document::CopyPicturePixels(uint32_t layerId, uint64_t revision, uint32_t channels,
        uint8_t *pixels, uint64_t size)
    {
        if (!pixels || (channels != 3 && channels != 4)) return -2;
        if (!mEditing || mPresentedRevision != revision || IsLoadingAsync(&mSequence)) return -4;
        auto *layer = iFindAuthoringLayerById(mSequence.GetRoot(), layerId);
        if (!layer || layer->GetType() != Layer::Type::Picture || !layer->GetLoaded()) return -3;
        auto *picture = static_cast<LayerPicture *>(layer->GetImplementation());
        auto *image = picture ? picture->GetImage() : nullptr;
        if (!image || image->GetFormat(0) != piImage::FORMAT_I_RGBA || !image->GetData(0)) return -3;
        const uint64_t count = uint64_t(image->GetXRes()) * image->GetYRes();
        if (!count || count > SIZE_MAX / 4 || count * channels != size) return -2;
        const auto *source = static_cast<const uint8_t *>(image->GetData(0));
        if (channels == 4) memcpy(pixels, source, size_t(size));
        else for (size_t i = 0; i < count; ++i) memcpy(pixels + 3 * i, source + 4 * i, 3);
        return 0;
    }

    int32_t Document::GetPictureSettings(uint32_t layerId, int32_t *projection, int32_t *locked, int32_t *width, int32_t *height)
    {
        if (!projection || !locked || !width || !height) return -2;
        if (!mEditing || IsLoadingAsync(&mSequence)) return -4;
        auto *layer = iFindAuthoringLayerById(mSequence.GetRoot(), layerId);
        if (!layer || layer->GetType() != Layer::Type::Picture || !layer->GetLoaded()) return -3;
        auto *picture = static_cast<LayerPicture *>(layer->GetImplementation());
        if (!picture) return -3;
        *projection = static_cast<int32_t>(picture->GetType());
        *locked = picture->GetIsViewerLocked();
        *width = picture->GetImage()->GetXRes();
        *height = picture->GetImage()->GetYRes();
        return 0;
    }

    int32_t Document::ModelDisplay(uint32_t layerId, int32_t *display, bool write)
    {
        if (!display) return -2;
        if (!mEditing || IsLoadingAsync(&mSequence)) return -4;
        auto *layer = iFindAuthoringLayerById(mSequence.GetRoot(), layerId);
        if (!layer || layer->GetType() != Layer::Type::Model || !layer->GetImplementation()) return -3;
        if (!write)
        {
            *display = static_cast<LayerModel *>(layer->GetImplementation())->DisplayFlags();
            return 0;
        }
        if (*display < 0 || *display > 3) return -2;
        int result = iCheckPropertyQueue(layerId, false);
        if (result) return result;
        if (mTimelinePreview) return -7;
        if (mOpenLayerPropertyEdits.empty()) mOpenLayerPropertyEdits.emplace_back();
        auto &edit = mOpenLayerPropertyEdits.front();
        edit.mLayerId = layerId;
        edit.mModelDisplay = *display;
        return 0;
    }

    int32_t Document::QueuePictureSettings(uint32_t layerId, int32_t projection, int32_t locked)
    {
        int result = iCheckPropertyQueue(layerId, false);
        if (result) return result;
        if (mTimelinePreview) return -7;
        int32_t previous, wasLocked, width, height;
        result = GetPictureSettings(layerId, &previous, &wasLocked, &width, &height);
        if (result) return result;
        if (projection < 0 || projection > LayerPicture::Image360CubemapVstripMono ||
            (locked != 0 && locked != 1) ||
            !LayerPicture::Fits(static_cast<LayerPicture::ContentType>(projection), width, height)) return -2;
        if (mOpenLayerPropertyEdits.empty()) mOpenLayerPropertyEdits.emplace_back();
        auto &edit = mOpenLayerPropertyEdits.front();
        edit.mLayerId = layerId;
        edit.mPicture = { projection, locked != 0 };
        return 0;
    }

    int32_t Document::QueuePictureLayerCreation(uint32_t parentLayerId, std::wstring name,
        int32_t childIndex, std::shared_ptr<const std::vector<uint8_t>> image, uint32_t * layerIdOut)
    {
        if (!image || image->size() < 8 || image->size() > 32u * 1024 * 1024 ||
            ((*image)[0] != 0x89 && ((*image)[0] != 0xff || (*image)[1] != 0xd8))) return -2;
        const int result = iQueueLayerCreation(parentLayerId, std::move(name), Layer::Type::Picture,
            layerIdOut, childIndex);
        if (!result) mOpenLayerCreations.back().mImage = std::move(image);
        return result;
    }

    int32_t Document::QueueSoundLayerCreation(uint32_t parentLayerId, std::wstring name,
        uint32_t rate, uint32_t channels, std::vector<uint8_t> pcm, uint32_t * layerIdOut)
    {
        if ((channels != 1 && channels != 2) || rate < 8000 || rate > 192000 ||
            pcm.empty() || pcm.size() > UINT32_MAX - 44 || pcm.size() % (channels * 2)) return -2;
        const int result = iQueueLayerCreation(parentLayerId, std::move(name), Layer::Type::Sound, layerIdOut);
        if (result) return result;
        auto &creation = mOpenLayerCreations.back();
        creation.mRate = rate;
        creation.mChannels = channels;
        creation.mPcm = std::move(pcm);
        return 0;
    }

    int32_t Document::QueueSpawnLayerCreation(uint32_t parentLayerId,
        std::wstring name, uint32_t * layerIdOut)
    {
        return iQueueLayerCreation(parentLayerId, std::move(name), Layer::Type::SpawnArea, layerIdOut);
    }

    int32_t Document::iQueueLayerCreation(uint32_t parentLayerId,
        std::wstring name, Layer::Type type, uint32_t * layerIdOut, int32_t childIndex)
    {
        if (!mEditing)
            return -4;
        if (layerIdOut == nullptr || name.empty())
            return -2;
        if (!mOpenDrawingCreations.empty() || !mOpenGeometryEdits.empty() ||
            (!mOpenFrameMappings.empty() || !mOpenFrameSequences.empty()) || !mOpenDrawingDeletions.empty() ||
            !mOpenLayerPropertyEdits.empty() || !mOpenAnimationKeyEdits.empty() ||
            !mOpenInitialSpawnAreaEdits.empty() || !mOpenSpawnAreaEdits.empty() ||
            !mOpenLayerCreations.empty() || !mOpenLayerDeletions.empty() ||
            !mOpenLayerReparents.empty())
            return -7;
        Layer * parent = iFindAuthoringLayerById(mSequence.GetRoot(), parentLayerId);
        if (parent == nullptr)
            return -1;
        if (parent->GetType() != Layer::Type::Group)
            return -3;
        const uint32_t index = childIndex < 0 ? parent->GetNumChildren() : static_cast<uint32_t>(childIndex);
        if (childIndex < -1 || index > parent->GetNumChildren()) return -2;
        if (mNextLayerHandle > static_cast<uint32_t>(INT32_MAX))
            return -5;
        const uint32_t layerId = mNextLayerHandle;
        mOpenLayerCreations.push_back(LayerCreation{
            layerId, parentLayerId, std::move(name), type, index });
        mNextLayerHandle++;
        *layerIdOut = layerId;
        return 0;
    }

    DrawingStatic * Document::iMergeTarget(const GeometryEdit & edit, Layer * lower)
    {
        if (mTimelinePreview || edit.mMode != GeometryEditMode::Replace || !edit.mStrokeColors.empty())
            return nullptr;
        auto * entry = iFindDrawingHandle(edit.mLayerId, edit.mDrawingId);
        Layer * upper = entry ? entry->mLayer : nullptr;
        Layer * parent = lower->GetParent();
        if (!upper || !parent || upper->GetParent() != parent ||
            upper->GetIsTimeline() || lower->GetIsTimeline()) return nullptr;
        uint32_t index = 1;
        while (index < parent->GetNumChildren() && parent->GetChild(index) != lower) ++index;
        if (index >= parent->GetNumChildren() || parent->GetChild(index - 1) != upper) return nullptr;
        auto drawing = [](Layer * layer) -> DrawingStatic *
        {
            if (layer->GetType() != Layer::Type::Paint || !layer->GetLoaded()) return nullptr;
            auto * paint = dynamic_cast<LayerPaintStatic *>((LayerPaint *)layer->GetImplementation());
            if (!paint || paint->GetNumFrames() != 1 || paint->GetNumDrawings() != 1) return nullptr;
            return dynamic_cast<DrawingStatic *>(paint->GetDrawing(0));
        };
        DrawingStatic * a = drawing(upper);
        if (!a || !a->GetLoaded() || entry->mDrawingIndex != 0) return nullptr;
        if (lower->GetType() == Layer::Type::Group)
        {
            // Flatten only into a blank sibling. Count every descendant again
            // at preparation so the queued replacement cannot omit a layer.
            if (a->GetNumStrokes() != 0 || edit.mElements.empty()) return nullptr;
            size_t remaining = edit.mElements.size();
            const auto consume = [&](const auto & self, Layer * node) -> bool
            {
                if (node->GetIsTimeline()) return false;
                if (node->GetType() == Layer::Type::Group)
                {
                    for (uint32_t i = 0; i < node->GetNumChildren(); ++i)
                        if (!self(self, node->GetChild(i))) return false;
                    return true;
                }
                DrawingStatic * source = drawing(node);
                if (!source || !source->GetLoaded() || source->GetNumStrokes() > remaining) return false;
                remaining -= source->GetNumStrokes();
                return true;
            };
            return consume(consume, lower) && remaining == 0 ? a : nullptr;
        }
        DrawingStatic * b = drawing(lower);
        if (!b || !b->GetLoaded() ||
            edit.mElements.size() != static_cast<size_t>(a->GetNumStrokes()) + b->GetNumStrokes()) return nullptr;
        return a;
    }

    int32_t Document::QueueLayerDeletion(uint32_t layerId, int32_t mergeInto, bool flatten)
    {
        if (!mEditing)
            return -4;
        const bool merging = mergeInto >= 0;
        if (!mOpenDrawingCreations.empty() || mOpenGeometryEdits.size() != (merging ? 1u : 0u) ||
            (!mOpenFrameMappings.empty() || !mOpenFrameSequences.empty()) || !mOpenDrawingDeletions.empty() ||
            !mOpenLayerPropertyEdits.empty() || !mOpenAnimationKeyEdits.empty() ||
            !mOpenInitialSpawnAreaEdits.empty() || !mOpenSpawnAreaEdits.empty() ||
            !mOpenLayerCreations.empty() || !mOpenLayerDeletions.empty() ||
            !mOpenLayerReparents.empty())
            return -7;
        Layer * layer = iFindAuthoringLayerById(mSequence.GetRoot(), layerId);
        if (layer == nullptr)
            return -1;
        if (layer == mSequence.GetRoot() || layer->GetParent() == nullptr)
            return -3;
        if (IsLoadingAsync(&mSequence)) return -7;
        if (iHasInstanceReferenceToSubtree(mSequence.GetRoot(), layer)) return -6;
        std::function<bool(Layer *)> isDeletableGroupSubtree;
        isDeletableGroupSubtree = [&](Layer * current)
        {
            if ((current->GetType() == Layer::Type::SpawnArea || current->GetType() == Layer::Type::Picture ||
                current->GetType() == Layer::Type::Model) &&
                !current->GetIsTimeline())
                return current->GetImplementation() != nullptr;
            if (current->GetType() == Layer::Type::Paint && !current->GetIsTimeline())
                return dynamic_cast<LayerPaintStatic *>(
                    static_cast<LayerPaint *>(current->GetImplementation())) != nullptr;
            if (current->GetType() != Layer::Type::Group || current->GetIsTimeline())
                return false;
            for (uint32_t index = 0; index < current->GetNumChildren(); index++)
            {
                if (!isDeletableGroupSubtree(current->GetChild(index)))
                    return false;
            }
            return true;
        };
        if (!isDeletableGroupSubtree(layer))
            return -3;
        if (merging && (layer->GetType() != (flatten ? Layer::Type::Group : Layer::Type::Paint) ||
            mOpenGeometryEdits[0].mLayerId != static_cast<uint32_t>(mergeInto) ||
            !iMergeTarget(mOpenGeometryEdits[0], layer))) return -3;
        mOpenLayerDeletions.emplace_back();
        auto & deletion = mOpenLayerDeletions.back();
        deletion.mLayerId = layerId;
        if (merging)
        {
            deletion.mMerge = std::move(mOpenGeometryEdits[0]);
            deletion.mMerge.mExpectedRevision = mPresentedRevision;
            mOpenGeometryEdits.clear();
        }
        return 0;
    }

    int32_t Document::GetPaintLayerHistoryBytes(uint32_t layerId, uint64_t & bytes)
    {
        if (!mEditing || HasUnpublishedEdits() || mTimelinePreview || IsLoadingAsync(&mSequence)) return -7;
        auto * layer = iFindAuthoringLayerById(mSequence.GetRoot(), layerId);
        if (!layer || !layer->GetParent()) return -3;
        bytes = 0;
        return iCollectPaintHistory(layer, bytes, nullptr);
    }

    int32_t Document::iCollectPaintHistory(Layer * layer, uint64_t & bytes, RetainedPaint * saved)
    {
        // A paint-only clock can be sampled again at restore time. Action
        // execution history and media playback are not part of this snapshot.
        if ((layer->GetIsTimeline() && layer->GetType() != Layer::Type::Group) ||
            layer->GetNumAnimKeys(Layer::AnimProperty::Action) != 0) return -3;
        if (saved) saved->layers.push_back(layer);
        bytes += sizeof(Layer);
        for (uint32_t i = 0; i < static_cast<uint32_t>(Layer::AnimProperty::MAX); ++i)
            bytes += sizeof(Layer::AnimKey) * layer->GetNumAnimKeys(static_cast<Layer::AnimProperty>(i));
        if (layer->GetType() == Layer::Type::Group)
        {
            for (uint32_t i = 0; i < layer->GetNumChildren(); ++i)
            {
                const int32_t result = iCollectPaintHistory(layer->GetChild(i), bytes, saved);
                if (result != 0) return result;
            }
            return 0;
        }
        if (!layer->GetImplementation()) return -3;
        if (layer->GetType() == Layer::Type::SpawnArea)
        {
            auto *area = static_cast<LayerSpawnArea *>(layer->GetImplementation());
            bytes += sizeof(LayerSpawnArea);
            if (auto *image = area->GetScreenshot()) bytes += 4ull * image->GetXRes() * image->GetYRes();
            if (area->editedThumbnail) bytes += area->editedThumbnail->png.size();
            return 0;
        }
        if (layer->GetType() == Layer::Type::Picture)
        {
            auto *picture = static_cast<LayerPicture *>(layer->GetImplementation());
            bytes += sizeof(LayerPicture) + 4ull * picture->GetImage()->GetXRes() * picture->GetImage()->GetYRes();
            if (picture->importedImage) bytes += picture->importedImage->size();
            return 0;
        }
        if (layer->GetType() == Layer::Type::Model)
        {
            uint64_t version, size;
            int32_t vertices, faces;
            int result = GetModelInfo(layer->GetID(), &version, &size, &vertices, &faces);
            if (result) return result;
            bytes += sizeof(LayerModel) + size;
            return 0;
        }
        if (layer->GetType() == Layer::Type::Sound)
        {
            auto *sound = static_cast<LayerSound *>(layer->GetImplementation());
            if (!sound->GetSound()->mData) return -3;
            bytes += sizeof(LayerSound) + sound->GetSound()->mDataSize + sound->GetEncodedSound().size();
            return 0;
        }
        if (layer->GetType() != Layer::Type::Paint || !layer->GetLoaded()) return -3;
        auto * paint = dynamic_cast<LayerPaintStatic *>(static_cast<LayerPaint *>(layer->GetImplementation()));
        if (!paint) return -3;
        // Estimate the payload retained by undo without copying any stroke data.
        bytes += sizeof(LayerPaintStatic) + sizeof(uint32_t) * paint->GetNumFrames();
        for (uint32_t i = 0; i < paint->GetNumDrawings(); ++i)
        {
            auto * drawing = dynamic_cast<DrawingStatic *>(paint->GetDrawing(i));
            if (!drawing || !drawing->GetLoaded()) return -4;
            if (saved) saved->drawings.push_back(drawing);
            bytes += sizeof(DrawingStatic) + sizeof(DrawingHandleEntry);
            for (const auto & buffer : drawing->GetGeometry()->mBuffers)
            {
                bytes += buffer.mChunks.GetMaxLength() * sizeof(*buffer.mChunks.GetAddress(0));
                bytes += buffer.mPoints.GetMaxLength() * sizeof(*buffer.mPoints.GetAddress(0));
                bytes += buffer.mIndices.GetMaxLength() * sizeof(*buffer.mIndices.GetAddress(0));
            }
            bytes += drawing->GetStrokeStorageBytes();
        }
        return 0;
    }

    int32_t Document::PaintLayerHistory(uint32_t layerId, int32_t action)
    {
        if (!mEditing) return -4;
        if (action == 3)
        {
            for (auto & entry : mRetainedPaint)
                if (!entry.discard && entry.layer->GetID() == layerId)
                {
                    if (HasPendingEdits() || !mOpenLayerReparents.empty()) return -7;
                    entry.discard = true;
                    return 0;
                }
            return -1;
        }
        if (action != 1 && action != 2 && action != 4) return -2;
        if (mTimelinePreview || IsLoadingAsync(&mSequence) || HasPendingEdits() ||
            !mOpenDrawingCreations.empty() || !mOpenFrameMappings.empty() || !mOpenFrameSequences.empty() ||
            !mOpenDrawingDeletions.empty() || !mOpenLayerPropertyEdits.empty() || !mOpenAnimationKeyEdits.empty() ||
            !mOpenInitialSpawnAreaEdits.empty() || !mOpenSpawnAreaEdits.empty() ||
            !mOpenLayerCreations.empty() || !mOpenLayerDeletions.empty() || !mOpenLayerReparents.empty()) return -7;
        for (const auto & geometry : mOpenGeometryEdits)
            for (auto * p = iFindAuthoringLayerById(mSequence.GetRoot(), geometry.mLayerId); p; p = p->GetParent())
                if (p->GetID() == layerId) return -7;
        LayerReparent edit{};
        edit.mLayerId = layerId;
        edit.mHistoryAction = action;
        if (action == 4)
        {
            auto * group = iFindAuthoringLayerById(mSequence.GetRoot(), layerId);
            if (!group || group->GetType() != Layer::Type::Group || mOpenGeometryEdits.size() != 1 ||
                !iMergeTarget(mOpenGeometryEdits.front(), group)) return -3;
            edit.mParentLayerId = mOpenGeometryEdits.front().mLayerId;
        }
        if (action == 2 && !mOpenGeometryEdits.empty())
            for (const auto & entry : mRetainedPaint)
                if (entry.layer->GetID() == layerId && entry.exchangeId >= 0) return -7;
        mOpenLayerReparents.push_back(edit);
        return 0;
    }

    int32_t Document::iPreparePaintHistory(PendingPresentation & pending, const LayerReparent & edit)
    {
        if (mTimelinePreview || IsLoadingAsync(&mSequence)) return -7;
        auto * root = mSequence.GetRoot();
        Layer * layer = iFindAuthoringLayerById(root, edit.mLayerId);
        try
        {
            if (edit.mHistoryAction == 2)
            {
                if (layer) return -4;
                for (size_t i = 0; i < mRetainedPaint.size(); ++i)
                {
                    auto & saved = mRetainedPaint[i];
                    if (saved.discard || saved.layer->GetID() != edit.mLayerId) continue;
                    Layer * parent = iFindAuthoringLayerById(root, saved.parentId);
                    if (!parent || parent != saved.layer->GetParent() || saved.index > parent->GetNumChildren()) return -4;
                    if (!mSequence.PrepareLayerPublication(static_cast<uint32_t>(saved.layers.size())) ||
                        !parent->PrepareChildPublication()) return -5;
                    mDrawingHandles.reserve(mDrawingHandles.size() + saved.handles.size());
                    if (iSubtreeHasSpawnArea(saved.layer))
                    {
                        if (!iPrepareSpawnAreaCache(nullptr, saved.layer, parent, saved.index, pending.mPreparedSpawnAreas))
                            return -5;
                        pending.mHasPreparedSpawnAreas = true;
                    }
                    pending.mRestorePaint = i;
                    if (saved.exchangeId >= 0)
                    {
                        // Restore the hidden side and retain its visible sibling in one publication.
                        LayerReparent suspend{};
                        suspend.mHistoryAction = 1;
                        suspend.mLayerId = static_cast<uint32_t>(saved.exchangeId);
                        const auto result = iPreparePaintHistory(pending, suspend);
                        if (result != 0) return result;
                        if (pending.mSuspendPaint.parentId != saved.parentId ||
                            pending.mSuspendPaint.index != saved.index) return -4;
                        pending.mSuspendPaint.exchangeId = edit.mLayerId;
                    }
                    return 0;
                }
                return -1;
            }
            if (!layer) return -1;
            Layer * parent = layer->GetParent();
            if (!parent) return -3;
            if (iHasInstanceReferenceToSubtree(root, layer)) return -6;
            auto & saved = pending.mSuspendPaint;
            uint64_t bytes = 0;
            const int32_t result = iCollectPaintHistory(layer, bytes, &saved);
            if (result != 0) return result;
            if (!mSequence.CanRemovePublishedLayers(saved.layers.data(), static_cast<uint32_t>(saved.layers.size())))
                return -3;
            saved.layer = layer;
            saved.parentId = parent->GetID();
            while (saved.index < parent->GetNumChildren() && parent->GetChild(saved.index) != layer) ++saved.index;
            if (saved.index == parent->GetNumChildren()) return -4;
            if (iSubtreeHasSpawnArea(layer))
            {
                if (edit.mHistoryAction == 4 || pending.mRestorePaint != SIZE_MAX) return -3;
                if (!iPrepareSpawnAreaCache(layer, nullptr, nullptr, 0, pending.mPreparedSpawnAreas)) return -5;
                pending.mHasPreparedSpawnAreas = true;
            }
            if (edit.mHistoryAction == 4)
            {
                if (!saved.index || parent->GetChild(saved.index - 1)->GetID() != edit.mParentLayerId) return -4;
                saved.exchangeId = edit.mParentLayerId;
            }
            for (const auto & handle : mDrawingHandles)
                for (auto * p = handle.mLayer; p; p = p->GetParent())
                    if (p == layer) { saved.handles.push_back(handle); break; }
            if (pending.mRestorePaint == SIZE_MAX) mRetainedPaint.reserve(mRetainedPaint.size() + 1);
            return 0;
        }
        catch (const std::bad_alloc &) { return -5; }
    }

    bool Document::iPresentPaintHistory(LayerRendererPaint * paint, piLog * log, LayerRendererSound *sounds, piSoundEngine *engine)
    {
        auto & pending = mPendingPresentation;
        const bool restore = pending.mRestorePaint != SIZE_MAX;
        auto & outgoing = pending.mSuspendPaint;
        auto & saved = restore ? mRetainedPaint[pending.mRestorePaint] : pending.mSuspendPaint;
        Layer * layer = saved.layer;
        Layer * parent = iFindAuthoringLayerById(mSequence.GetRoot(), saved.parentId);
        if (mTimelinePreview || !parent || layer->GetParent() != parent) return false;
        size_t published = 0;
        auto rollback = [&]()
        {
            while (published) mSequence.RollbackPreparedLayer(saved.layers[--published]);
        };
        if (restore)
        {
            for (auto * member : saved.layers)
            {
                if (!mSequence.PublishPreparedLayer(member)) { rollback(); return false; }
                ++published;
            }
            if (!parent->InsertPreparedChild(layer, saved.index))
            {
                rollback();
                return false;
            }
        }
        if (outgoing.layer && !parent->RemovePublishedChild(outgoing.layer))
        {
            if (restore) { parent->RemovePublishedChild(layer); rollback(); }
            return false;
        }

        // A move also updates the source drawings. Roll the tree back if their swap fails.
        if (!pending.mDrawingUpdates.empty() && (!paint || !paint->PresentDrawingBatch(
            pending.mDrawingUpdates.data(), static_cast<uint32_t>(pending.mDrawingUpdates.size()), pending.mRevision, log)))
        {
            if (restore)
            {
                parent->RemovePublishedChild(layer);
                rollback();
            }
            if (outgoing.layer) parent->InsertPreparedChild(outgoing.layer, outgoing.index);
            return false;
        }
        if (outgoing.layer)
        {
            for (auto *member : outgoing.layers)
            {
                if (member->GetType() != Layer::Type::Sound) continue;
                if (sounds) sounds->UnloadInSPU(engine, member);
                static_cast<LayerSound *>(member->GetImplementation())->InvalidateVoice();
            }
            mSequence.RemovePreparedLayers(outgoing.layers.data(), static_cast<uint32_t>(outgoing.layers.size()));
            size_t kept = 0;
            for (const auto & handle : mDrawingHandles)
            {
                auto * p = handle.mLayer;
                while (p && p != outgoing.layer) p = p->GetParent();
                if (!p) mDrawingHandles[kept++] = handle;
            }
            mDrawingHandles.resize(kept);
        }
        if (restore)
        {
            for (const auto & handle : saved.handles) mDrawingHandles.push_back(handle);
            // The parent may have advanced or been scrubbed while this subtree
            // was detached. Refresh only the restored layers, even when paused.
            iRefreshPlaybackSubtree(layer, mLastCPUTime, log,
                mPlayerManager.GetIsPaused() || !mPlayerManager.GetIsPlaying(), nullptr);
            mRetainedPaint.erase(mRetainedPaint.begin() + pending.mRestorePaint);
        }
        if (outgoing.layer)
        {
            // The initial flatten used the preceding sibling. Subsequent swaps
            // exchange that single slot without shifting the following layers.
            if (!restore && outgoing.exchangeId >= 0) --outgoing.index;
            mRetainedPaint.push_back(std::move(outgoing));
        }
        iPublishPreparedSpawnAreaCache();
        if (mHasAudio) iRefreshSoundMonitors(mSequence.GetRoot());
        ++mEvaluationRevision;
        mSceneEdited = true;
        return true;
    }

    void Document::iReleaseDiscardedPaint(LayerRendererPaint * paint, LayerRendererPicture * pictures, LayerRendererModel * models, piRenderer * renderer, piLog * log)
    {
        for (size_t i = mRetainedPaint.size(); i > 0; --i)
        {
            auto & saved = mRetainedPaint[i - 1];
            if (!saved.discard) continue;
            if (!saved.drawings.empty() && (!paint || !paint->PrepareDrawingsDeletion(
                saved.drawings.data(), static_cast<uint32_t>(saved.drawings.size()), log))) continue;
            for (auto * member : saved.layers)
            {
                if (member->GetType() == Layer::Type::Paint)
                    static_cast<LayerPaintStatic *>(member->GetImplementation())->ReleaseDrawingsForRetirement();
                if (member->GetType() == Layer::Type::Picture && pictures && renderer)
                {
                    pictures->UnloadInGPU(renderer, nullptr, log, member);
                    pictures->UnloadInCPU(log, member);
                }
                if (member->GetType() == Layer::Type::Model && models && renderer)
                {
                    models->UnloadInGPU(renderer, nullptr, log, member);
                    models->UnloadInCPU(log, member);
                }
            }
            for (auto * drawing : saved.drawings) paint->PresentDrawingDeletion(drawing, log);
            saved.layer->Deinit(log);
            for (auto it = saved.layers.rbegin(); it != saved.layers.rend(); ++it) delete *it;
            mRetainedPaint.erase(mRetainedPaint.begin() + i - 1);
        }
    }

    int32_t Document::QueueLayerReparent(uint32_t layerId, uint32_t parentLayerId,
        uint32_t childIndex)
    {
        if (!mEditing)
            return -4;
        if (!mOpenDrawingCreations.empty() || !mOpenGeometryEdits.empty() ||
            (!mOpenFrameMappings.empty() || !mOpenFrameSequences.empty()) || !mOpenDrawingDeletions.empty() ||
            !mOpenLayerPropertyEdits.empty() || !mOpenAnimationKeyEdits.empty() ||
            !mOpenInitialSpawnAreaEdits.empty() || !mOpenSpawnAreaEdits.empty() ||
            !mOpenLayerCreations.empty() || !mOpenLayerDeletions.empty() ||
            !mOpenLayerReparents.empty())
            return -7;
        Layer * layer = iFindAuthoringLayerById(mSequence.GetRoot(), layerId);
        Layer * parent = iFindAuthoringLayerById(mSequence.GetRoot(), parentLayerId);
        if (layer == nullptr || parent == nullptr)
            return -1;
        if (layer == mSequence.GetRoot() || parent->GetType() != Layer::Type::Group)
            return -3;
        for (Layer * ancestor = parent; ancestor != nullptr; ancestor = ancestor->GetParent())
        {
            if (ancestor == layer)
                return -3;
        }
        const bool sameParent = layer->GetParent() == parent;
        if ((sameParent && childIndex >= parent->GetNumChildren()) ||
            (!sameParent && childIndex > parent->GetNumChildren()))
            return -2;
        mOpenLayerReparents.push_back(LayerReparent{ layerId, parentLayerId, childIndex });
        return 0;
    }

    bool Document::GetAuthoringRevisions(AuthoringRevisions * revisionsOut) const
    {
        if (!mEditing || revisionsOut == nullptr)
            return false;
        revisionsOut->mRequested = mRequestedRevision;
        revisionsOut->mPrepared = mPreparedRevision;
        revisionsOut->mPresented = mPresentedRevision;
        return true;
    }

    bool Document::GetAuthoringCommitStatus(uint64_t revision, AuthoringCommitStatus * statusOut) const
    {
        if (!mEditing || statusOut == nullptr)
            return false;
        for (const AuthoringCommitStatus & status : mCommitStatuses)
        {
            if (status.mRevision == revision)
            {
                *statusOut = status;
                return true;
            }
        }
        return false;
    }

    Document::AuthoringCommitStatus * Document::iFindCommitStatus(uint64_t revision)
    {
        for (AuthoringCommitStatus & status : mCommitStatuses)
        {
            if (status.mRevision == revision)
                return &status;
        }
        return nullptr;
    }

    static uint64_t iAuthoringClockNs()
    {
        return static_cast<uint64_t>(std::chrono::duration_cast<std::chrono::nanoseconds>(
            std::chrono::steady_clock::now().time_since_epoch()).count());
    }

    void Document::iSetCommitState(AuthoringCommitStatus * status, AuthoringCommitState state)
    {
        if (status == nullptr) return;
        status->mState = state;
        const uint64_t now = iAuthoringClockNs();
        // Keep the first observation of a transition if preparation spans frames.
        switch (state)
        {
        case AuthoringCommitState::Preparing: if (status->mPreparingNs == 0) status->mPreparingNs = now; break;
        case AuthoringCommitState::Prepared: if (status->mPreparedNs == 0) status->mPreparedNs = now; break;
        case AuthoringCommitState::Presented: if (status->mPresentedNs == 0) status->mPresentedNs = now; break;
        case AuthoringCommitState::Rejected: if (status->mRejectedNs == 0) status->mRejectedNs = now; break;
        default: break;
        }
    }

    void Document::iRejectCommit(uint64_t revision, int32_t result, uint32_t failingCommand, uint64_t object)
    {
        AuthoringCommitStatus * status = iFindCommitStatus(revision);
        if (status == nullptr)
            return;
        iSetCommitState(status, AuthoringCommitState::Rejected);
        status->mResult = result;
        status->mFailingCommand = failingCommand;
        status->mObject = object;
    }

    void Document::iInvalidateAuthoringSession(void)
    {
        if (!mEditing)
            return;

        iClearGripMasks();
        mOpenDrawingCreations.clear();
        mOpenGeometryEdits.clear();
        mOpenFrameMappings.clear();
        mOpenFrameSequences.clear();
        mOpenDrawingDeletions.clear();
        mOpenLayerPropertyEdits.clear();
        mOpenAnimationKeyEdits.clear();
        mOpenInitialSpawnAreaEdits.clear();
        mOpenSpawnAreaEdits.clear();
        mOpenLayerCreations.clear();
        mOpenLayerDeletions.clear();
        mOpenLayerReparents.clear();
        mSealedBatches.clear();
        mCommitStatuses.clear();
        mDrawingHandles.clear();
        mEditing = false;
    }

    bool Document::iPrepareSpawnAreaCache(Layer * removed, Layer * inserted,
        Layer * insertionParent, uint32_t insertionIndex, std::vector<Layer *> & prepared)
    {
        try
        {
            prepared.reserve(static_cast<size_t>(mPlayerManager.GetSpawnAreaCount()) + (inserted != nullptr ? 1 : 0));
            bool insertionVisited = inserted == nullptr;
            std::function<bool(Layer *, bool)> visit;
            visit = [&](Layer * current, bool isInserted)
            {
                if (current == removed && !isInserted)
                    return true;
                if (current->GetType() == Layer::Type::SpawnArea)
                {
                    if (current->GetImplementation() == nullptr)
                        return false;
                    prepared.push_back(current);
                }
                if (current->GetType() != Layer::Type::Group)
                    return true;
                uint32_t finalIndex = 0;
                const auto insertHere = [&]()
                {
                    if (current != insertionParent || finalIndex != insertionIndex || insertionVisited)
                        return true;
                    insertionVisited = true;
                    finalIndex++;
                    return visit(inserted, true);
                };
                for (uint32_t index = 0; index < current->GetNumChildren(); index++)
                {
                    Layer * child = current->GetChild(index);
                    if (child == removed)
                        continue;
                    if (!insertHere() || !visit(child, false))
                        return false;
                    finalIndex++;
                }
                return insertHere();
            };
            if (!visit(mSequence.GetRoot(), false) || !insertionVisited || prepared.size() > UINT32_MAX)
                return false;
            return mPlayerManager.PrepareSpawnAreaPublication(static_cast<uint32_t>(prepared.size()));
        }
        catch (const std::bad_alloc &)
        {
            return false;
        }
    }

    void Document::iPublishPreparedSpawnAreaCache(void)
    {
        if (!mPendingPresentation.mHasPreparedSpawnAreas)
            return;
        const Layer * active = mPlayerManager.GetSpawnAreaLayer(mPlayerManager.GetSpawnArea());
        mSequence.ReconcileDefaultActionTargets(mPendingPresentation.mPreparedSpawnAreas.data(),
            mPendingPresentation.mPreparedSpawnAreas.size());
        mPlayerManager.PublishPreparedSpawnAreas(mPendingPresentation.mPreparedSpawnAreas.data(),
            static_cast<uint32_t>(mPendingPresentation.mPreparedSpawnAreas.size()), active);
        mSequence.SetSpawnAreaNeedsUpdate(true);
        // Structural ordinal changes invalidate checked selection even while paused.
        ++mEvaluationRevision;
    }

    int32_t Document::iPrepareFrameSequence(const FrameSequence & sequence,
        const DrawingCreation * creation, uint64_t deletedDrawing,
        std::unique_ptr<LayerPaintStatic::PreparedFrameTable> & table, Layer ** layerOut)
    {
        if (std::getenv("IMM_LIVE_EDIT_FAIL_PREPARE_CPU") != nullptr)
            return -10;
        if (sequence.mDrawingIds.size() > kMaxFrameSequenceLength)
            return -2;
        Layer * layer = iFindAuthoringLayerById(mSequence.GetRoot(), sequence.mLayerId);
        if (layer == nullptr)
            return -1;
        auto * paint = layer->GetType() == Layer::Type::Paint ?
            dynamic_cast<LayerPaintStatic *>((LayerPaint *)layer->GetImplementation()) : nullptr;
        if (paint == nullptr)
            return -3;
        if (creation != nullptr && (creation->mLayerId != sequence.mLayerId || paint->GetNumDrawings() == UINT32_MAX))
            return -6;
        try
        {
            std::unordered_map<uint64_t, uint32_t> drawingIndices;
            drawingIndices.reserve(static_cast<size_t>(paint->GetNumDrawings()) + 1);
            for (const DrawingHandleEntry & entry : mDrawingHandles)
                if (entry.mLayer == layer && entry.mDrawingIndex < paint->GetNumDrawings())
                    drawingIndices.emplace(entry.mHandle, entry.mDrawingIndex);
            if (creation != nullptr)
                drawingIndices.emplace(creation->mDrawingId, paint->GetNumDrawings());
            std::vector<uint32_t> indices;
            indices.reserve(sequence.mDrawingIds.size());
            for (uint64_t handle : sequence.mDrawingIds)
            {
                if (handle == 0)
                    return -1;
                if (handle == deletedDrawing)
                    return -6;
                const auto found = drawingIndices.find(handle);
                if (found == drawingIndices.end())
                    return -1;
                indices.push_back(found->second);
            }
            table = LayerPaintStatic::PrepareFrameTable(std::move(indices),
                paint->GetNumDrawings() + (creation != nullptr ? 1 : 0));
            if (!table)
                return -5;
            *layerOut = layer;
            return 0;
        }
        catch (const std::bad_alloc &)
        {
            return -5;
        }
    }

    int32_t Document::iBuildProjectGeometry(GeometryEdit &edit, DrawingStatic *active,
        std::unique_ptr<DrawingStatic> &replacement)
    {
        using Mode = GeometryEditMode;
        const bool incremental = edit.mMode != Mode::Replace;
        const auto *old = incremental && active ? active->mSources.get() : nullptr;
        if (incremental && (!old || old->size() != active->GetNumStrokes())) return -4;
        try
        {
            auto sources = std::make_unique<DrawingStatic::Sources>();
            auto &next = *sources;
            const auto &removed = edit.mRemovedStrokes;
            const size_t priorCount = old ? old->size() : 0;
            if (removed.size() > priorCount) return -6;
            if (old && priorCount)
            {
                const auto *range = active->GetStrokeRange(0);
                if (!range) return -4;
                edit.mColorSpace = range->colorSpace;
                edit.mFlipped = range->flipped;
            }
            size_t count = priorCount + edit.mElements.size() - removed.size();
            if (edit.mMode == Mode::ReplaceStrokes) count = priorCount;
            if (edit.mMode == Mode::RemoveAppended)
            {
                if (priorCount < 2 || edit.mStrokeIndex != priorCount - 1) return -6;
                count = priorCount - 1;
            }
            if (count > 65536) return -6;
            next.reserve(count);
            std::vector<size_t> changed;
            const bool patch = edit.mMode == Mode::Section || edit.mMode == Mode::ReplaceStrokes;
            if (patch) changed.reserve(edit.mElements.size());
            size_t add = 0, remove = 0, prior = 0;
            size_t pointCount = 0;
            float scale = 0;
            for (size_t i = 0; i < count; ++i)
            {
                while (remove < removed.size() && removed[remove] == prior) { ++remove; ++prior; }
                if (add < edit.mElements.size() && (!incremental ||
                    (edit.mMode == Mode::Append ? i == count - 1 : edit.mElements[add].mStrokeIndex == i)))
                {
                    auto stroke = std::make_shared<AuthoringElementGeometry>(std::move(edit.mElements[add++]));
                    if (edit.mMode == Mode::ReplaceStrokes && prior < priorCount)
                        stroke->mSourceId = (*old)[prior]->mSourceId;
                    if (stroke->mPoints.size() < 2 || stroke->mPoints.size() > Element::kMaxPoints) return -6;
                    stroke->mSourceExtent = maxcomp(getsize(PaintPreview::bounds(*stroke)));
                    if (!std::isfinite(stroke->mSourceExtent)) return -6;
                    if (patch) changed.push_back(i);
                    next.push_back(std::move(stroke));
                    if (edit.mMode == Mode::ReplaceStrokes) ++prior;
                }
                else if (old && prior < priorCount) next.push_back((*old)[prior++]);
                else return -6;
                scale = std::max(scale, next.back()->mSourceExtent);
                pointCount += next.back()->mPoints.size();
                if (pointCount > 1048576) return -6;
            }
            while (remove < removed.size() && removed[remove] == prior) { ++remove; ++prior; }
            if (add != edit.mElements.size() || remove != removed.size() ||
                prior != priorCount - (edit.mMode == Mode::RemoveAppended ? 1 : 0)) return -6;
            if (!count) scale = 0.01f;
            if (!(scale > 0)) return -6;

            auto scratch = std::make_unique<Element>();
            AuthoringElementGeometry projected;
            const auto prepare = [&](const AuthoringElementGeometry &stroke) {
                PaintPreview::project(stroke, scale, projected);
                return scratch->Set(projected.mPoints.data(), static_cast<int>(projected.mPoints.size()),
                    stroke.mBrush, stroke.mVisibility, scale);
            };
            bool built = false;
            if (old && scale == active->GetGeometry()->mBiggestStroke)
            {
                replacement = std::make_unique<DrawingStatic>();
                if (!replacement->Init(static_cast<uint32_t>(count))) return -5;
                if (edit.mMode == Mode::Append && priorCount && prepare(*next.back()))
                    built = replacement->PrepareStrokeAppend(*active, *scratch, edit.mColorSpace, edit.mFlipped, scale);
                else if (edit.mMode == Mode::RemoveAppended)
                    built = replacement->PrepareAppendedStrokeRemoval(*active, edit.mStrokeIndex);
                else if (patch)
                {
                    std::vector<AuthoringElementGeometry> changes;
                    changes.reserve(changed.size());
                    for (const auto i : changed)
                    {
                        changes.emplace_back();
                        PaintPreview::project(*next[i], scale, changes.back());
                    }
                    built = edit.mMode == Mode::Section
                        ? replacement->PrepareStrokeSectionEdit(*active, changes, removed, *scratch,
                            edit.mColorSpace, edit.mFlipped, scale)
                        : replacement->PrepareStrokeReplacements(*active, changes, *scratch,
                            edit.mColorSpace, edit.mFlipped);
                }
            }
            if (!built)
            {
                // Rescaling or a change in the number of visible points invalidates
                // packed ranges. Rebuild only this drawing, from its original values.
                if (replacement) replacement->Deinit();
                replacement = std::make_unique<DrawingStatic>();
                if (!replacement->Init(static_cast<uint32_t>(count))) return -5;
                built = replacement->StartAdding(scale);
                for (const auto &stroke : next)
                    if (!built || !prepare(*stroke) || !replacement->Add(scratch.get(), edit.mColorSpace, edit.mFlipped))
                    { built = false; break; }
                if (built) replacement->StopAdding();
            }
            if (!built) { replacement->Deinit(); return -5; }
            replacement->mSources = std::move(sources);
            replacement->SetLoaded(!active || active->GetLoaded());
            return 0;
        }
        catch (const std::bad_alloc &)
        {
            if (replacement) replacement->Deinit();
            return -5;
        }
    }

    int32_t Document::iBuildGeometry(GeometryEdit & edit, DrawingStatic * activeStatic,
        bool remapping, std::unique_ptr<DrawingStatic> & replacement)
    {
        const bool incremental = edit.mMode != GeometryEditMode::Replace;
        if (incremental && (activeStatic == nullptr || edit.mExpectedRevision != mPresentedRevision ||
            remapping ||
            std::getenv("IMM_LIVE_EDIT_FAIL_PREPARE_CPU")))
        {
            return -4;
        }
        if (mFileType == ImportType::EditablePaint || mAdoptedPaint)
            return iBuildProjectGeometry(edit, activeStatic, replacement);
        float packingScale = edit.mBiggestStroke;
        if (incremental && edit.mMode != GeometryEditMode::RemoveAppended)
        {
            // Imported IMM drawings use a scale derived from stroke bounds. Reuse the
            // existing scale so the cached vertices and the new stroke decode together.
            packingScale = activeStatic->GetGeometry()->mBiggestStroke;
            if (!(edit.mBiggestStroke <= packingScale))
            {
                return -6;
            }
        }

        replacement.reset(new (std::nothrow) DrawingStatic());
        if (!replacement || !replacement->Init(static_cast<uint32_t>(edit.mElements.size())) ||
            (!incremental && !replacement->StartAdding(edit.mBiggestStroke)))
        {
            return -5;
        }

        std::unique_ptr<Element> element(new (std::nothrow) Element());
        bool geometryBuilt = element != nullptr;
        if (edit.mMode == GeometryEditMode::RemoveAppended)
            geometryBuilt = replacement->PrepareAppendedStrokeRemoval(*activeStatic, edit.mStrokeIndex);
        else if (edit.mMode == GeometryEditMode::Section)
        {
            geometryBuilt = geometryBuilt && replacement->PrepareStrokeSectionEdit(*activeStatic, edit.mElements,
                edit.mRemovedStrokes, *element, edit.mColorSpace, edit.mFlipped, packingScale);
        }
        else if (edit.mMode == GeometryEditMode::ReplaceStrokes)
        {
            geometryBuilt = geometryBuilt && replacement->PrepareStrokeReplacements(*activeStatic,
                edit.mElements, *element, edit.mColorSpace, edit.mFlipped);
        }
        else
        {
            for (const AuthoringElementGeometry & source : edit.mElements)
            {
                geometryBuilt = geometryBuilt && element->Set(source.mPoints.data(),
                    static_cast<int>(source.mPoints.size()), source.mBrush, source.mVisibility,
                    packingScale);
                if (geometryBuilt && edit.mMode == GeometryEditMode::Append)
                    geometryBuilt = replacement->PrepareStrokeAppend(*activeStatic, *element, edit.mColorSpace,
                        edit.mFlipped, packingScale);
                else if (geometryBuilt)
                    geometryBuilt = replacement->Add(element.get(), edit.mColorSpace, edit.mFlipped);
                if (!geometryBuilt)
                    break;
            }
        }
        if (geometryBuilt && mRetainStrokePoints)
        {
            // Stage sources with the replacement. SwapGeometry publishes both together.
            try
            {
                replacement->mSources.reset(new DrawingStatic::Sources());
                auto &next = *replacement->mSources;
                const auto *old = incremental ? activeStatic->mSources.get() : nullptr;
                const uint32_t count = replacement->GetNumStrokes();
                next.reserve(count);
                size_t add = 0, remove = 0, prior = 0;
                for (uint32_t i = 0; i < count; ++i)
                {
                    while (remove < edit.mRemovedStrokes.size() && edit.mRemovedStrokes[remove] == prior)
                    {
                        ++prior;
                        ++remove;
                    }
                    if (add < edit.mElements.size() && (!incremental ||
                        (edit.mMode == GeometryEditMode::Append ? i == count - 1 : edit.mElements[add].mStrokeIndex == i)))
                    {
                        next.push_back(std::make_shared<AuthoringElementGeometry>(std::move(edit.mElements[add++])));
                        if (edit.mMode == GeometryEditMode::ReplaceStrokes) ++prior;
                    }
                    else if (old && prior < old->size()) next.push_back((*old)[prior++]);
                    else { geometryBuilt = false; break; }
                }
                if (add != edit.mElements.size()) geometryBuilt = false;
            }
            catch (const std::bad_alloc &) { geometryBuilt = false; }
        }
        if (!geometryBuilt)
        {
            replacement->Deinit();
            return -5;
        }
        if (!incremental) replacement->StopAdding();
        replacement->SetLoaded(activeStatic != nullptr ? activeStatic->GetLoaded() : true);

        return 0;
    }

    void Document::iPrepareAuthoringCommit(LayerRendererPaint * layerPaintRender, piLog * log)
    {
        if (mSealedBatches.empty() || mPendingPresentation.mRevision != 0)
            return;

        SealedBatch batch = std::move(mSealedBatches.front());
        mSealedBatches.pop_front();
        AuthoringCommitStatus * status = iFindCommitStatus(batch.mRevision);
        if (status != nullptr)
            iSetCommitState(status, AuthoringCommitState::Preparing);

        // Revalidate sealed drawing-vector/buffer mutations before preparation.
        // Table-only and independent layer creation do not touch imported indices.
        if ((!batch.mDrawingCreations.empty() || !batch.mDrawingDeletions.empty() ||
            !batch.mGeometryEdits.empty()) && IsLoadingAsync(&mSequence))
        {
            const uint64_t object = !batch.mGeometryEdits.empty() ? batch.mGeometryEdits[0].mDrawingId :
                (!batch.mDrawingCreations.empty() ? batch.mDrawingCreations[0].mDrawingId :
                    batch.mDrawingDeletions[0].mDrawingId);
            iRejectCommit(batch.mRevision, -7, 0, object);
            return;
        }

        if (!batch.mFrameSequences.empty() && batch.mGeometryEdits.empty())
        {
            const FrameSequence & sequence = batch.mFrameSequences[0];
            const DrawingDeletion * deletion = batch.mDrawingDeletions.empty() ? nullptr : &batch.mDrawingDeletions[0];
            Layer * layer = nullptr;
            std::unique_ptr<LayerPaintStatic::PreparedFrameTable> table;
            int32_t result = iPrepareFrameSequence(sequence, nullptr,
                deletion != nullptr ? deletion->mDrawingId : 0, table, &layer);
            const DrawingHandleEntry * entry = deletion != nullptr ?
                iFindDrawingHandle(deletion->mLayerId, deletion->mDrawingId) : nullptr;
            if (result == 0 && deletion != nullptr &&
                (deletion->mLayerId != sequence.mLayerId || entry == nullptr || entry->mLayer != layer))
                result = -6;
            Drawing * active = result == 0 && entry != nullptr ?
                ((LayerPaint *)layer->GetImplementation())->GetDrawing(static_cast<int>(entry->mDrawingIndex)) : nullptr;
            if (result == 0 && deletion != nullptr && (layerPaintRender == nullptr ||
                !layerPaintRender->PrepareDrawingDeletion(active, log)))
                result = -10;
            if (result != 0)
            {
                iRejectCommit(batch.mRevision, result, 0, sequence.mLayerId);
                return;
            }
            if (status != nullptr)
            {
                iSetCommitState(status, AuthoringCommitState::Prepared);
                status->mObject = deletion != nullptr ? deletion->mDrawingId : sequence.mLayerId;
            }
            mPreparedRevision = batch.mRevision;
            mPendingPresentation.mRevision = batch.mRevision;
            mPendingPresentation.mObject = deletion != nullptr ? deletion->mDrawingId : sequence.mLayerId;
            mPendingPresentation.mLayer = layer;
            mPendingPresentation.mHasFrameSequence = true;
            mPendingPresentation.mPreparedFrameTable = std::move(table);
            mPendingPresentation.mIsDeletion = deletion != nullptr;
            mPendingPresentation.mActive = active;
            if (entry != nullptr)
                mPendingPresentation.mDrawingIndex = entry->mDrawingIndex;
            return;
        }

        const bool paintHistory = batch.mLayerReparents.size() == 1 &&
            batch.mLayerReparents.front().mHistoryAction != 0;
        if (!paintHistory && batch.mLayerReparents.size() == 1 && batch.mLayerDeletions.empty() &&
            batch.mLayerCreations.empty() && batch.mSpawnAreaEdits.empty() &&
            batch.mInitialSpawnAreaEdits.empty() && batch.mAnimationKeyEdits.empty() &&
            batch.mLayerPropertyEdits.empty() && batch.mDrawingDeletions.empty() &&
            batch.mFrameMappings.empty() && batch.mGeometryEdits.empty() &&
            batch.mDrawingCreations.empty())
        {
            const LayerReparent & reparent = batch.mLayerReparents[0];
            Layer * layer = iFindAuthoringLayerById(mSequence.GetRoot(), reparent.mLayerId);
            Layer * parent = iFindAuthoringLayerById(
                mSequence.GetRoot(), reparent.mParentLayerId);
            if (layer == nullptr || parent == nullptr)
            {
                iRejectCommit(batch.mRevision, -1, 0, reparent.mLayerId);
                return;
            }
            if (layer == mSequence.GetRoot() || parent->GetType() != Layer::Type::Group)
            {
                iRejectCommit(batch.mRevision, -3, 0, reparent.mLayerId);
                return;
            }
            for (Layer * ancestor = parent; ancestor != nullptr;
                ancestor = ancestor->GetParent())
            {
                if (ancestor == layer)
                {
                    iRejectCommit(batch.mRevision, -3, 0, reparent.mLayerId);
                    return;
                }
            }
            Layer * previousParent = layer->GetParent();
            if (previousParent == nullptr)
            {
                iRejectCommit(batch.mRevision, -3, 0, reparent.mLayerId);
                return;
            }
            uint32_t previousChildIndex = UINT32_MAX;
            for (uint32_t index = 0; index < previousParent->GetNumChildren(); index++)
            {
                if (previousParent->GetChild(index) == layer)
                {
                    previousChildIndex = index;
                    break;
                }
            }
            if (previousChildIndex == UINT32_MAX)
            {
                iRejectCommit(batch.mRevision, -6, 0, reparent.mLayerId);
                return;
            }
            const bool sameParent = previousParent == parent;
            if ((sameParent && reparent.mChildIndex >= parent->GetNumChildren()) ||
                (!sameParent && reparent.mChildIndex > parent->GetNumChildren()))
            {
                iRejectCommit(batch.mRevision, -2, 0, reparent.mLayerId);
                return;
            }
            std::vector<std::unique_ptr<PreparedLayerFullName>> preparedFullNames;
            if (!sameParent)
            {
                if (!parent->PrepareChildPublication())
                {
                    iRejectCommit(batch.mRevision, -5, 0, reparent.mLayerId);
                    return;
                }
                try
                {
                    if (!iPrepareLayerFullNames(layer, parent->GetFullName()->GetS(), preparedFullNames))
                    {
                        iRejectCommit(batch.mRevision, -5, 0, reparent.mLayerId);
                        return;
                    }
                }
                catch (const std::bad_alloc &)
                {
                    iRejectCommit(batch.mRevision, -5, 0, reparent.mLayerId);
                    return;
                }
            }
            std::vector<Layer *> preparedSpawnAreas;
            const bool spawnCacheChanged = iSubtreeHasSpawnArea(layer);
            if (spawnCacheChanged && !iPrepareSpawnAreaCache(layer, layer, parent,
                reparent.mChildIndex, preparedSpawnAreas))
            {
                iRejectCommit(batch.mRevision, -5, 0, reparent.mLayerId);
                return;
            }
            mPendingPresentation.mHasPreparedSpawnAreas = spawnCacheChanged;
            mPendingPresentation.mPreparedSpawnAreas = std::move(preparedSpawnAreas);
            if (status != nullptr)
            {
                iSetCommitState(status, AuthoringCommitState::Prepared);
                status->mObject = reparent.mLayerId;
            }
            mPreparedRevision = batch.mRevision;
            mPendingPresentation.mRevision = batch.mRevision;
            mPendingPresentation.mObject = reparent.mLayerId;
            mPendingPresentation.mIsLayerReparent = true;
            mPendingPresentation.mLayer = layer;
            mPendingPresentation.mLayerCreationParent = parent;
            mPendingPresentation.mLayerPreviousParent = previousParent;
            mPendingPresentation.mLayerChildIndex = reparent.mChildIndex;
            mPendingPresentation.mLayerPreviousChildIndex = previousChildIndex;
            mPendingPresentation.mPreparedLayerFullNames = std::move(preparedFullNames);
            return;
        }

        if (batch.mLayerDeletions.size() == 1 && batch.mLayerCreations.empty() &&
            batch.mLayerReparents.empty() &&
            batch.mSpawnAreaEdits.empty() && batch.mInitialSpawnAreaEdits.empty() &&
            batch.mAnimationKeyEdits.empty() && batch.mLayerPropertyEdits.empty() &&
            batch.mDrawingDeletions.empty() && batch.mFrameMappings.empty() &&
            batch.mGeometryEdits.empty() && batch.mDrawingCreations.empty())
        {
            LayerDeletion & deletion = batch.mLayerDeletions[0];
            Layer * layer = iFindAuthoringLayerById(mSequence.GetRoot(), deletion.mLayerId);
            Layer * parent = layer != nullptr ? layer->GetParent() : nullptr;
            if (layer == nullptr)
            {
                iRejectCommit(batch.mRevision, -1, 0, deletion.mLayerId);
                return;
            }
            if (layer == mSequence.GetRoot() || parent == nullptr)
            {
                iRejectCommit(batch.mRevision, -3, 0, deletion.mLayerId);
                return;
            }
            uint32_t previousChildIndex = UINT32_MAX;
            for (uint32_t index = 0; index < parent->GetNumChildren(); index++)
            {
                if (parent->GetChild(index) == layer)
                {
                    previousChildIndex = index;
                    break;
                }
            }
            std::vector<Layer *> deletedLayers;
            std::vector<Drawing *> deletedDrawings;
            try
            {
                std::function<bool(Layer *)> collectSubtree;
                collectSubtree = [&](Layer * current)
                {
                    if (current->GetIsTimeline())
                        return false;
                    if (current->GetType() == Layer::Type::SpawnArea || current->GetType() == Layer::Type::Picture ||
                        current->GetType() == Layer::Type::Model)
                    {
                        if (current->GetImplementation() == nullptr)
                            return false;
                        deletedLayers.push_back(current);
                        return true;
                    }
                    if (current->GetType() == Layer::Type::Paint)
                    {
                        auto * paint = dynamic_cast<LayerPaintStatic *>(
                            static_cast<LayerPaint *>(current->GetImplementation()));
                        if (paint == nullptr) return false;
                        deletedLayers.push_back(current);
                        for (uint32_t i = 0; i < paint->GetNumDrawings(); ++i)
                        {
                            Drawing * drawing = paint->GetDrawing(i);
                            if (dynamic_cast<DrawingStatic *>(drawing) == nullptr) return false;
                            deletedDrawings.push_back(drawing);
                        }
                        return true;
                    }
                    if (current->GetType() != Layer::Type::Group) return false;
                    deletedLayers.push_back(current);
                    for (uint32_t index = 0; index < current->GetNumChildren(); index++)
                    {
                        if (!collectSubtree(current->GetChild(index)))
                            return false;
                    }
                    return true;
                };
                if (IsLoadingAsync(&mSequence))
                {
                    iRejectCommit(batch.mRevision, -7, 0, deletion.mLayerId);
                    return;
                }
                if (iHasInstanceReferenceToSubtree(mSequence.GetRoot(), layer))
                {
                    iRejectCommit(batch.mRevision, -6, 0, deletion.mLayerId);
                    return;
                }
                if (previousChildIndex == UINT32_MAX || !collectSubtree(layer) ||
                    deletedDrawings.size() > UINT32_MAX)
                {
                    iRejectCommit(batch.mRevision, -3, 0, deletion.mLayerId);
                    return;
                }
            }
            catch (const std::bad_alloc &)
            {
                iRejectCommit(batch.mRevision, -5, 0, deletion.mLayerId);
                return;
            }
            std::vector<Layer *> preparedSpawnAreas;
            const bool spawnCacheChanged = iSubtreeHasSpawnArea(layer);
            if (spawnCacheChanged && !iPrepareSpawnAreaCache(layer, nullptr, nullptr, 0, preparedSpawnAreas))
            {
                iRejectCommit(batch.mRevision, -5, 0, deletion.mLayerId);
                return;
            }
            if (deletion.mMerge.mDrawingId != 0)
            {
                auto & edit = deletion.mMerge;
                auto * active = iMergeTarget(edit, layer);
                if (!active || !layerPaintRender || edit.mExpectedRevision != mPresentedRevision)
                {
                    iRejectCommit(batch.mRevision, -4, 0, deletion.mLayerId);
                    return;
                }
                // Preflight the retirement of the previous upper geometry together
                // with the deleted layer. The renderer owns it after replacement.
                try { deletedDrawings.push_back(active); }
                catch (const std::bad_alloc &) { iRejectCommit(batch.mRevision, -5, 0, deletion.mLayerId); return; }
                std::unique_ptr<DrawingStatic> replacement;
                int32_t result = iBuildGeometry(edit, active, false, replacement);
                if (result) { iRejectCommit(batch.mRevision, result, 0, deletion.mLayerId); return; }
                uint64_t token = 0;
                if (!layerPaintRender->PrepareDrawingReplacementInCPU(replacement.get(), &token, log))
                {
                    replacement->Deinit();
                    iRejectCommit(batch.mRevision, -10, 0, deletion.mLayerId);
                    return;
                }
                mPendingPresentation.mRendererToken = token;
                mPendingPresentation.mActive = active;
                mPendingPresentation.mReplacement = std::move(replacement);
            }
            mPendingPresentation.mHasPreparedSpawnAreas = spawnCacheChanged;
            mPendingPresentation.mPreparedSpawnAreas = std::move(preparedSpawnAreas);
            if (status != nullptr)
            {
                iSetCommitState(status, AuthoringCommitState::Prepared);
                status->mObject = deletion.mLayerId;
            }
            mPreparedRevision = batch.mRevision;
            mPendingPresentation.mRevision = batch.mRevision;
            mPendingPresentation.mObject = deletion.mLayerId;
            mPendingPresentation.mIsLayerDeletion = true;
            mPendingPresentation.mLayer = layer;
            mPendingPresentation.mLayerCreationParent = parent;
            mPendingPresentation.mLayerPreviousChildIndex = previousChildIndex;
            mPendingPresentation.mDeletedLayers = std::move(deletedLayers);
            mPendingPresentation.mDeletedDrawings = std::move(deletedDrawings);
            return;
        }

        if (batch.mLayerCreations.size() == 1 && batch.mSpawnAreaEdits.empty() &&
            batch.mLayerDeletions.empty() &&
            batch.mLayerReparents.empty() &&
            batch.mInitialSpawnAreaEdits.empty() && batch.mAnimationKeyEdits.empty() &&
            batch.mLayerPropertyEdits.empty() && batch.mDrawingDeletions.empty() &&
            batch.mFrameMappings.empty() && batch.mGeometryEdits.empty() &&
            batch.mDrawingCreations.empty())
        {
            const LayerCreation & creation = batch.mLayerCreations[0];
            Layer * parent = iFindAuthoringLayerById(
                mSequence.GetRoot(), creation.mParentLayerId);
            if (parent == nullptr)
            {
                iRejectCommit(batch.mRevision, -1, 0, creation.mParentLayerId);
                return;
            }
            if (parent->GetType() != Layer::Type::Group)
            {
                iRejectCommit(batch.mRevision, -3, 0, creation.mParentLayerId);
                return;
            }
            if (!mSequence.PrepareLayerPublication() ||
                !parent->PrepareChildPublication())
            {
                iRejectCommit(batch.mRevision, -5, 0, creation.mLayerId);
                return;
            }
            std::unique_ptr<Layer> layer(new (std::nothrow) Layer(
                &mSequence, parent, creation.mLayerId));
            if (!layer || !layer->Init(creation.mType, creation.mName.c_str(), true,
                trans3d::identity(), trans3d::identity(), 1.0f, creation.mSequence, piTick(0),
                (creation.mSequence || creation.mType == Layer::Type::Paint) ? 1 : 0,
                UINT32_MAX, log, false))
            {
                iRejectCommit(batch.mRevision, -5, 0, creation.mLayerId);
                return;
            }
            std::vector<Layer *> preparedSpawnAreas;
            Layer *reference = nullptr;
            if (creation.mReferenceSource != UINT32_MAX)
            {
                reference = iFindAuthoringLayerById(mSequence.GetRoot(), creation.mReferenceSource);
                if (!reference || reference->GetType() != creation.mType || !reference->GetImplementation())
                {
                    layer->Deinit(log);
                    iRejectCommit(batch.mRevision, -4, 0, creation.mLayerId);
                    return;
                }
                layer->SetPivot(reference->GetPivot());
            }
            const bool spawnCreation = creation.mType == Layer::Type::SpawnArea;
            if (spawnCreation)
            {
                std::unique_ptr<LayerSpawnArea> spawn(new (std::nothrow) LayerSpawnArea());
                LayerSpawnArea::Volume volume = {};
                volume.mType = LayerSpawnArea::Volume::Type::Sphere;
                volume.mShape.mSphere = vec4(0.0f, 0.0f, 0.0f, 0.01f);
                auto *source = reference ? static_cast<LayerSpawnArea *>(reference->GetImplementation()) : nullptr;
                if (!spawn || !(source ? spawn->Init(source->GetVolume(), source->GetTracking(), source->GetVersion())
                                       : spawn->Init(volume, LayerSpawnArea::TrackingLevel::Floor)) ||
                    (source && !spawn->CopyScreenshotFrom(*source)))
                {
                    layer->Deinit(log);
                    iRejectCommit(batch.mRevision, -5, 0, creation.mLayerId);
                    return;
                }
                layer->SetImplementation(spawn.release());
                layer->SetLoaded(true);
                if (!iPrepareSpawnAreaCache(nullptr, layer.get(), parent, creation.mChildIndex, preparedSpawnAreas))
                {
                    layer->Deinit(log);
                    iRejectCommit(batch.mRevision, -5, 0, creation.mLayerId);
                    return;
                }
            }
            std::unique_ptr<DrawingStatic> prepared;
            bool preparedInitialized = false;
            uint64_t rendererToken = 0;
            uint64_t drawingHandle = 0;
            if (creation.mType == Layer::Type::Model)
            {
                auto *model = new (std::nothrow) LayerModel();
                auto *source = reference ? static_cast<LayerModel *>(reference->GetImplementation()) : nullptr;
                if (!model || !model->Init(source && source->GetRenderWireframe(),
                                           source ? source->GetShadingModel() : LayerModel::ShadingModel::Unlit))
                {
                    delete model;
                    layer->Deinit(log);
                    iRejectCommit(batch.mRevision, -5, 0, creation.mLayerId);
                    return;
                }
                if (source)
                {
                    if (!source->GetMesh()->Clone(model->GetMesh()))
                    {
                        model->Deinit();
                        delete model;
                        layer->Deinit(log);
                        iRejectCommit(batch.mRevision, -5, 0, creation.mLayerId);
                        return;
                    }
                }
                else model->SwapMesh(*creation.mModel);
                layer->SetImplementation(model);
                layer->SetLoaded(true);
            }
            if (creation.mType == Layer::Type::Picture && reference)
            {
                auto *source = static_cast<LayerPicture *>(reference->GetImplementation());
                std::unique_ptr<LayerPicture> picture(new (std::nothrow) LayerPicture());
                if (!picture || !picture->Init(source->GetType(), source->GetIsViewerLocked(), log) ||
                    !picture->CopyImageFrom(*source))
                {
                    if (picture) picture->Deinit();
                    layer->Deinit(log);
                    iRejectCommit(batch.mRevision, -5, 0, creation.mLayerId);
                    return;
                }
                layer->SetImplementation(picture.release());
                layer->SetLoaded(true);
            }
            else if (creation.mType == Layer::Type::Picture)
            {
                std::unique_ptr<LayerPicture> picture(new (std::nothrow) LayerPicture());
                piTArray<uint8_t> data;
                const auto &bytes = *creation.mImage;
                if (!picture || !data.Init(bytes.size(), false))
                {
                    layer->Deinit(log);
                    iRejectCommit(batch.mRevision, -5, 0, creation.mLayerId);
                    return;
                }
                data.SetLength(bytes.size());
                memcpy(data.GetAddress(0), bytes.data(), bytes.size());
                picture->Init(LayerPicture::Image2D, false, log);
                const bool decoded = picture->LoadAssetMemory(data, log,
                    bytes[0] == 0x89 ? L"png" : L"jpg", 4096);
                data.End();
                if (!decoded)
                {
                    picture->Deinit();
                    layer->Deinit(log);
                    iRejectCommit(batch.mRevision, -2, 0, creation.mLayerId);
                    return;
                }
                picture->importedImage = creation.mImage;
                layer->SetImplementation(picture.release());
                layer->SetLoaded(true);
            }
            if (creation.mType == Layer::Type::Sound && reference)
            {
                auto *source = static_cast<LayerSound *>(reference->GetImplementation());
                LayerSound::AttenuationParameters attenuation{};
                LayerSound::ModifierParameters modifier{};
                source->GetAttenuation(&attenuation);
                source->GetModifier(&modifier);
                std::unique_ptr<LayerSound> sound(new (std::nothrow) LayerSound());
                if (!sound || !sound->Init(source->GetLooping(), source->GetSourcePlaying(), source->GetGain(),
                    attenuation, modifier, source->GetType(), source->GetSourceDuration(), log) ||
                    !sound->CopyAudioFrom(*source))
                {
                    if (sound) sound->Deinit();
                    layer->Deinit(log);
                    iRejectCommit(batch.mRevision, -5, 0, creation.mLayerId);
                    return;
                }
                sound->SetPaused(mPlayerManager.GetIsPaused() || !mPlayerManager.GetIsPlaying());
                layer->SetImplementation(sound.release());
                layer->SetLoaded(true);
            }
            else if (creation.mType == Layer::Type::Sound)
            {
                const uint64_t frames = creation.mPcm.size() / (2 * creation.mChannels);
                std::unique_ptr<LayerSound> sound(new (std::nothrow) LayerSound());
                if (!sound || !sound->Init(false, true, 1.0f, {}, {}, LayerSound::Type::Flat,
                    static_cast<float>(double(frames) / creation.mRate), log))
                {
                    layer->Deinit(log);
                    iRejectCommit(batch.mRevision, -5, 0, creation.mLayerId);
                    return;
                }
                sound->SetPaused(mPlayerManager.GetIsPaused() || !mPlayerManager.GetIsPlaying());
                auto *wav = sound->GetSound();
                if (!wav->Init(creation.mRate, creation.mChannels, 16, frames))
                {
                    sound->Deinit();
                    layer->Deinit(log);
                    iRejectCommit(batch.mRevision, -5, 0, creation.mLayerId);
                    return;
                }
                memcpy(wav->mData, creation.mPcm.data(), creation.mPcm.size());
                layer->SetImplementation(sound.release());
                layer->SetLoaded(true);
            }
            if (creation.mType == Layer::Type::Paint || creation.mType == Layer::Type::Group ||
                creation.mType == Layer::Type::Picture || creation.mType == Layer::Type::Model || creation.mType == Layer::Type::Sound)
            {
                // Offline import synthesizes this visibility span for an empty
                // visibility track. Live creation bypasses that importer fallback.
                Layer::AnimValue visible;
                visible.init();
                visible.mBool = true;
                if (!layer->AddKey(piTick(0), Layer::AnimProperty::Visibility, visible, Layer::InterpolationType::None))
                {
                    layer->Deinit(log);
                    iRejectCommit(batch.mRevision, -5, 0, creation.mLayerId);
                    return;
                }
            }
            if (creation.mType == Layer::Type::Paint)
            {
                bool initialized = false;
                try
                {
                    std::unique_ptr<LayerPaintStatic> paint(new (std::nothrow) LayerPaintStatic());
                    // Indexed creation places a new drawing track directly before
                    // the active sibling. Preserve that track's timing on duplication.
                    Layer * sibling = creation.mChildIndex < parent->GetNumChildren()
                        ? parent->GetChild(creation.mChildIndex) : nullptr;
                    uint32_t frameRate = sibling && sibling->GetType() == Layer::Type::Paint
                        ? iPaintRate(sibling, false) : 0;
                    if (!frameRate) frameRate = mSequence.GetFrameRate();
                    if (!frameRate) frameRate = iPaintRate(parent, false);
                    if (!frameRate) frameRate = iPaintRate(mSequence.GetRoot(), true);
                    if (!frameRate) frameRate = 30;
                    if (paint && paint->Init(0, 1, 1, frameRate, 1))
                    {
                        layer->SetImplementation(paint.release());
                        layer->SetLoaded(true);
                        auto * implementation = static_cast<LayerPaintStatic *>(layer->GetImplementation());
                        implementation->GetFrameBuffer()[0] = 0;
                        auto * drawing = static_cast<DrawingStatic *>(implementation->AddDrawing());
                        prepared.reset(new (std::nothrow) DrawingStatic());
                        initialized = drawing != nullptr &&
                            drawing->ReplaceGeometry(nullptr, 0, Drawing::ColorSpace::Linear, false, 0.01f) &&
                            prepared && (preparedInitialized = prepared->Init(0)) &&
                            prepared->ReplaceGeometry(nullptr, 0, Drawing::ColorSpace::Linear, false, 0.01f);
                        if (initialized)
                        {
                            drawing->SetLoaded(true);
                            prepared->SetLoaded(true);
                            mDrawingHandles.reserve(mDrawingHandles.size() + 1);
                        }
                    }
                }
                catch (const std::bad_alloc &)
                {
                    initialized = false;
                }
                if (!initialized)
                {
                    if (preparedInitialized)
                        prepared->Deinit();
                    layer->Deinit(log);
                    iRejectCommit(batch.mRevision, -5, 0, creation.mLayerId);
                    return;
                }
                if (layerPaintRender == nullptr ||
                    !layerPaintRender->PrepareDrawingReplacementInCPU(prepared.get(), &rendererToken, log))
                {
                    prepared->Deinit();
                    layer->Deinit(log);
                    iRejectCommit(batch.mRevision, -10, 0, creation.mLayerId);
                    return;
                }
                drawingHandle = mNextDrawingHandle++;
            }
            if (status != nullptr)
            {
                if (creation.mType != Layer::Type::Paint)
                    iSetCommitState(status, AuthoringCommitState::Prepared);
                status->mObject = creation.mLayerId;
            }
            if (creation.mType != Layer::Type::Paint)
                mPreparedRevision = batch.mRevision;
            mPendingPresentation.mHasPreparedSpawnAreas = spawnCreation;
            mPendingPresentation.mPreparedSpawnAreas = std::move(preparedSpawnAreas);
            mPendingPresentation.mHasPaintCreationRendererToken = creation.mType == Layer::Type::Paint;
            mPendingPresentation.mRendererToken = rendererToken;
            mPendingPresentation.mReplacement = std::move(prepared);
            mPendingPresentation.mCreatedPaintDrawingHandle = drawingHandle;
            mPendingPresentation.mRevision = batch.mRevision;
            mPendingPresentation.mObject = creation.mLayerId;
            mPendingPresentation.mIsLayerCreation = true;
            mPendingPresentation.mLayerCreationParent = parent;
            mPendingPresentation.mLayerChildIndex = creation.mChildIndex;
            mPendingPresentation.mCreatedLayer = std::move(layer);
            return;
        }

        if (batch.mSpawnAreaEdits.size() == 1 &&
            batch.mLayerCreations.empty() &&
            batch.mLayerDeletions.empty() &&
            batch.mLayerReparents.empty() &&
            batch.mInitialSpawnAreaEdits.empty() && batch.mAnimationKeyEdits.empty() &&
            batch.mLayerPropertyEdits.empty() && batch.mDrawingDeletions.empty() &&
            batch.mFrameMappings.empty() && batch.mGeometryEdits.empty() &&
            batch.mDrawingCreations.empty())
        {
            const SpawnAreaEdit & edit = batch.mSpawnAreaEdits[0];
            Layer * layer = iFindAuthoringLayerById(mSequence.GetRoot(), edit.mLayerId);
            if (layer == nullptr)
            {
                iRejectCommit(batch.mRevision, -1, 0, edit.mLayerId);
                return;
            }
            if (layer->GetType() != Layer::Type::SpawnArea ||
                layer->GetImplementation() == nullptr)
            {
                iRejectCommit(batch.mRevision, -3, 0, edit.mLayerId);
                return;
            }
            if (status != nullptr)
            {
                iSetCommitState(status, AuthoringCommitState::Prepared);
                status->mObject = edit.mLayerId;
            }
            mPreparedRevision = batch.mRevision;
            mPendingPresentation.mRevision = batch.mRevision;
            mPendingPresentation.mObject = edit.mLayerId;
            mPendingPresentation.mIsSpawnAreaEdit = true;
            mPendingPresentation.mSpawnThumbnail = edit.mThumbnail;
            mPendingPresentation.mSpawnAreaVolume = edit.mVolume;
            mPendingPresentation.mSpawnAreaTracking = edit.mTracking;
            mPendingPresentation.mSpawnAreaTransform = edit.mTransform;
            mPendingPresentation.mLayer = layer;
            return;
        }

        if (batch.mInitialSpawnAreaEdits.size() == 1 &&
            batch.mSpawnAreaEdits.empty() &&
            batch.mLayerCreations.empty() &&
            batch.mLayerDeletions.empty() &&
            batch.mLayerReparents.empty() &&
            batch.mAnimationKeyEdits.empty() && batch.mLayerPropertyEdits.empty() &&
            batch.mDrawingDeletions.empty() && batch.mFrameMappings.empty() &&
            batch.mGeometryEdits.empty() && batch.mDrawingCreations.empty())
        {
            const InitialSpawnAreaEdit & edit = batch.mInitialSpawnAreaEdits[0];
            Layer * layer = iFindAuthoringLayerById(mSequence.GetRoot(), edit.mLayerId);
            if (layer == nullptr)
            {
                iRejectCommit(batch.mRevision, -1, 0, edit.mLayerId);
                return;
            }
            if (layer->GetType() != Layer::Type::SpawnArea)
            {
                iRejectCommit(batch.mRevision, -3, 0, edit.mLayerId);
                return;
            }
            if (status != nullptr)
            {
                iSetCommitState(status, AuthoringCommitState::Prepared);
                status->mObject = edit.mLayerId;
            }
            mPreparedRevision = batch.mRevision;
            mPendingPresentation.mRevision = batch.mRevision;
            mPendingPresentation.mObject = edit.mLayerId;
            mPendingPresentation.mIsInitialSpawnAreaEdit = true;
            mPendingPresentation.mLayer = layer;
            return;
        }

        if (!batch.mAnimationKeyEdits.empty() && batch.mLayerPropertyEdits.empty() &&
            batch.mInitialSpawnAreaEdits.empty() &&
            batch.mSpawnAreaEdits.empty() &&
            batch.mLayerCreations.empty() &&
            batch.mLayerDeletions.empty() &&
            batch.mLayerReparents.empty() &&
            batch.mDrawingDeletions.empty() && batch.mFrameMappings.empty() &&
            batch.mGeometryEdits.empty() && batch.mDrawingCreations.empty())
        {
            const AnimationKeyEdit & edit = batch.mAnimationKeyEdits[0];
            Layer * layer = iFindAuthoringLayerById(mSequence.GetRoot(), edit.mLayerId);
            if (!layer) { iRejectCommit(batch.mRevision, -1, 0, edit.mLayerId); return; }
            // Prepare detached replacements. A clip has visibility first and can carry
            // other channels on the same layer. Ordinary retimes remain single-track.
            PendingPresentation::AnimationTracks tracks;
            std::vector<PendingPresentation::AdditionalTrack> additional;
            std::unordered_map<uint32_t, size_t> trackIndex;
            const bool actionKey = edit.mProperty == Layer::AnimProperty::Action;
            for (const auto & candidate : batch.mAnimationKeyEdits)
            {
                const auto property = candidate.mProperty;
                if (candidate.mLayerId != edit.mLayerId && batch.mKeyMode == KeyBatchMode::LayerGroup)
                {
                    try
                    {
                        const auto added = trackIndex.emplace(candidate.mLayerId, additional.size());
                        if (added.second)
                        {
                            auto * other = iFindAuthoringLayerById(mSequence.GetRoot(), candidate.mLayerId);
                            const int32_t result = iValidateAnimationKeyTarget(&mSequence, other, property);
                            if (result != 0) { iRejectCommit(batch.mRevision, result, 0, candidate.mLayerId); return; }
                            additional.push_back({candidate.mLayerId, other, {}});
                            if (!other->CopyAnimKeys(property, additional.back().keys))
                            { iRejectCommit(batch.mRevision, -5, 0, candidate.mLayerId); return; }
                        }
                        auto & keys = additional[added.first->second].keys;
                        if (candidate.mRemove ? !Layer::RemoveAnimKey(keys, candidate.mTime) :
                            !Layer::SetAnimKey(keys, candidate.mTime, candidate.mValue, candidate.mInterpolation))
                        { iRejectCommit(batch.mRevision, candidate.mRemove ? -1 : -5, 0, candidate.mLayerId); return; }
                    }
                    catch (const std::bad_alloc &)
                    { iRejectCommit(batch.mRevision, -5, 0, candidate.mLayerId); return; }
                    continue;
                }
                if (candidate.mLayerId != edit.mLayerId ||
                    (property != edit.mProperty && (batch.mKeyMode != KeyBatchMode::Clip || property == Layer::AnimProperty::Action)))
                { iRejectCommit(batch.mRevision, -3, 0, candidate.mLayerId); return; }
                if (actionKey)
                {
                    const int32_t result = iValidateTimelineAction(layer, mSequence.GetRoot(),
                        candidate.mRemove ? nullptr : &candidate.mValue);
                    if (result != 0) { iRejectCommit(batch.mRevision, result, 0, edit.mLayerId); return; }
                }
                const bool playback = property == Layer::AnimProperty::Loop || property == Layer::AnimProperty::Offset;
                if ((playback || actionKey) && candidate.mInterpolation != Layer::InterpolationType::None)
                { iRejectCommit(batch.mRevision, -2, 0, edit.mLayerId); return; }
                const auto index = static_cast<unsigned>(property);
                if (!tracks.Has(property))
                {
                    const int32_t result = iValidateAnimationKeyTarget(&mSequence, layer, property);
                    if (result != 0) { iRejectCommit(batch.mRevision, result, 0, edit.mLayerId); return; }
                    if (playback && std::getenv("IMM_LIVE_EDIT_FAIL_PREPARE_CPU") != nullptr)
                    { iRejectCommit(batch.mRevision, -10, 0, edit.mLayerId); return; }
                    if (!layer->CopyAnimKeys(property, tracks.keys[index]))
                    { iRejectCommit(batch.mRevision, -5, 0, edit.mLayerId); return; }
                    tracks.mask |= 1u << index;
                }
                auto & track = tracks.keys[index];
                if (candidate.mRemove ? !Layer::RemoveAnimKey(track, candidate.mTime) :
                    !Layer::SetAnimKey(track, candidate.mTime, candidate.mValue, candidate.mInterpolation))
                { iRejectCommit(batch.mRevision, candidate.mRemove ? -1 : -5, 0, edit.mLayerId); return; }
            }
            const auto & keys = tracks.keys[static_cast<unsigned>(edit.mProperty)];
            if (actionKey && layer->GetType() == Layer::Type::SpawnArea)
            {
                size_t nextTrack = 0, allDefaults = 0, scopedDefaults = 0;
                for (const auto & key : keys)
                    if (key.mValue.mInt == static_cast<uint32_t>(Layer::AnimAction::MakeDefault)) ++nextTrack;
                const bool counted = mSequence.Recurse([&](Layer * candidate, int, int, bool) {
                    const size_t count = iDefaultActionCount(candidate);
                    if (count > SIZE_MAX - allDefaults) return false;
                    allDefaults += count;
                    if (mTimelinePreview && mTimelinePreview->context.Contains(candidate))
                    {
                        if (count > SIZE_MAX - scopedDefaults) return false;
                        scopedDefaults += count;
                    }
                    return true;
                }, false, false, false, false);
                const size_t oldTrack = iDefaultActionCount(layer);
                if (!counted || nextTrack > SIZE_MAX - (allDefaults - oldTrack))
                { iRejectCommit(batch.mRevision, -5, 0, edit.mLayerId); return; }
                const size_t allAfter = allDefaults - oldTrack + nextTrack;
                if (allAfter > SIZE_MAX - allDefaults)
                { iRejectCommit(batch.mRevision, -5, 0, edit.mLayerId); return; }
                // Reserve against all still-unexecuted identities as well as
                // retained execution history. Old keys may execute while this
                // replacement is prepared, then survive as inactive Undo history.
                size_t scopedAdditional = 0;
                if (mTimelinePreview)
                {
                    const size_t scopedAfter = scopedDefaults - oldTrack + nextTrack;
                    if (scopedAfter > SIZE_MAX - scopedDefaults)
                    { iRejectCommit(batch.mRevision, -5, 0, edit.mLayerId); return; }
                    scopedAdditional = scopedDefaults + scopedAfter;
                }
                if (!mSequence.PrepareDefaultActionCapacity(allDefaults + allAfter) ||
                    (mTimelinePreview && !mTimelinePreview->context.PrepareDefaultActionCapacity(scopedAdditional)))
                { iRejectCommit(batch.mRevision, -5, 0, edit.mLayerId); return; }
            }
            if (actionKey && mTimelinePreview)
            {
                // Old actions may be consumed between prepare and publication.
                // Reserve for either full track set before touching authored keys.
                size_t total = 0;
                for (const auto & saved : mTimelinePreview->saved)
                {
                    const size_t count = saved.layer->GetNumAnimKeys(Layer::AnimProperty::Action);
                    if (count > SIZE_MAX - total)
                    { iRejectCommit(batch.mRevision, -5, 0, edit.mLayerId); return; }
                    total += count;
                }
                const size_t other = total - layer->GetNumAnimKeys(Layer::AnimProperty::Action);
                if (keys.size() > SIZE_MAX - other)
                { iRejectCommit(batch.mRevision, -5, 0, edit.mLayerId); return; }
                try { mTimelinePreview->context.mConsumedActions.reserve(std::max(total, other + keys.size())); }
                catch (const std::bad_alloc &)
                { iRejectCommit(batch.mRevision, -5, 0, edit.mLayerId); return; }
                catch (const std::length_error &)
                { iRejectCommit(batch.mRevision, -5, 0, edit.mLayerId); return; }
            }
            if (status != nullptr)
            {
                iSetCommitState(status, AuthoringCommitState::Prepared);
                status->mObject = edit.mLayerId;
            }
            mPreparedRevision = batch.mRevision;
            mPendingPresentation.mRevision = batch.mRevision;
            mPendingPresentation.mObject = edit.mLayerId;
            mPendingPresentation.mIsAnimationKeyEdit = true;
            mPendingPresentation.mAnimationProperty = edit.mProperty;
            mPendingPresentation.mTracks = std::move(tracks);
            mPendingPresentation.mAdditionalTracks = std::move(additional);
            mPendingPresentation.mLayer = layer;
            return;
        }

        if (batch.mLayerPropertyEdits.size() == 1 && batch.mAnimationKeyEdits.empty() &&
            batch.mInitialSpawnAreaEdits.empty() &&
            batch.mSpawnAreaEdits.empty() &&
            batch.mLayerCreations.empty() &&
            batch.mLayerDeletions.empty() &&
            batch.mLayerReparents.empty() &&
            batch.mDrawingDeletions.empty() &&
            batch.mFrameMappings.empty() && batch.mGeometryEdits.empty() &&
            batch.mDrawingCreations.empty())
        {
            LayerPropertyEdit & edit = batch.mLayerPropertyEdits[0];
            if (!edit.mPaintRates.empty())
            {
                const int32_t result = iResolvePaintRates(edit.mPaintRates);
                if (result) { iRejectCommit(batch.mRevision, result, 0, edit.mLayerId); return; }
            }
            Layer * layer = iFindAuthoringLayerById(mSequence.GetRoot(), edit.mLayerId);
            if (layer == nullptr)
            {
                iRejectCommit(batch.mRevision, -1, 0, edit.mLayerId);
                return;
            }
            if (edit.mSetVisibility)
            {
                const int32_t result = iValidateVisibility(&mSequence, layer);
                if (result != 0) { iRejectCommit(batch.mRevision, result, 0, edit.mLayerId); return; }
            }
            if (edit.mSetPivot)
            {
                if (layer->GetParent() == nullptr || (layer->GetType() != Layer::Type::Group &&
                    layer->GetType() != Layer::Type::Paint && layer->GetType() != Layer::Type::SpawnArea))
                { iRejectCommit(batch.mRevision, -3, 0, edit.mLayerId); return; }
                if (IsLoadingAsync(&mSequence))
                { iRejectCommit(batch.mRevision, -7, 0, edit.mLayerId); return; }
            }
            std::vector<std::unique_ptr<PreparedLayerFullName>> preparedNames;
            if (!edit.mName.empty())
            {
                if (layer->GetParent() == nullptr || (layer->GetType() != Layer::Type::Group &&
                    layer->GetType() != Layer::Type::Paint && layer->GetType() != Layer::Type::SpawnArea))
                { iRejectCommit(batch.mRevision, -3, 0, edit.mLayerId); return; }
                if (IsLoadingAsync(&mSequence))
                { iRejectCommit(batch.mRevision, -7, 0, edit.mLayerId); return; }
                try
                {
                    if (!iPrepareLayerFullNames(layer, layer->GetParent()->GetFullName()->GetS(), preparedNames, edit.mName.c_str()))
                    { iRejectCommit(batch.mRevision, -5, 0, edit.mLayerId); return; }
                }
                catch (const std::bad_alloc &)
                { iRejectCommit(batch.mRevision, -5, 0, edit.mLayerId); return; }
            }
            if (edit.mSetPaintRepeat && (layer->GetType() != Layer::Type::Paint ||
                dynamic_cast<LayerPaintStatic *>((LayerPaint *)layer->GetImplementation()) == nullptr))
            {
                iRejectCommit(batch.mRevision, -3, 0, edit.mLayerId);
                return;
            }
            if ((edit.mSetGroupTiming || edit.mSetPaintRepeat || !edit.mPaintRates.empty() || !edit.mName.empty() || edit.mSetPivot) && std::getenv("IMM_LIVE_EDIT_FAIL_PREPARE_CPU") != nullptr)
            {
                iRejectCommit(batch.mRevision, -10, 0, edit.mLayerId);
                return;
            }
            if (status != nullptr)
            {
                iSetCommitState(status, AuthoringCommitState::Prepared);
                status->mObject = edit.mLayerId;
            }
            mPreparedRevision = batch.mRevision;
            mPendingPresentation.mRevision = batch.mRevision;
            mPendingPresentation.mObject = edit.mLayerId;
            mPendingPresentation.mIsLayerPropertyEdit = true;
            mPendingPresentation.mPreparedLayerFullNames = std::move(preparedNames);
            mPendingPresentation.mSetLayerVisibility = edit.mSetVisibility;
            mPendingPresentation.mLayerVisible = edit.mVisible;
            mPendingPresentation.mSetLayerOpacity = edit.mSetOpacity;
            mPendingPresentation.mLayerOpacity = edit.mOpacity;
            mPendingPresentation.mSetCameras = edit.mSetCameras;
            mPendingPresentation.mCameras = std::move(edit.mCameras);
            mPendingPresentation.mSetBackground = edit.mSetBackground;
            mPendingPresentation.mBackground = edit.mBackground;
            mPendingPresentation.mSetLayerTransform = edit.mSetTransform;
            mPendingPresentation.mLayerTransform = edit.mTransform;
            mPendingPresentation.mSetLayerPivot = edit.mSetPivot;
            mPendingPresentation.mLayerPivot = edit.mPivot;
            mPendingPresentation.mModelDisplay = edit.mModelDisplay;
            mPendingPresentation.mPicture = edit.mPicture;
            mPendingPresentation.mModel = edit.mModel;
            mPendingPresentation.mSetMix = edit.mSetMix;
            mPendingPresentation.mMix = edit.mMix;
            mPendingPresentation.mSetGroupTiming = edit.mSetGroupTiming;
            mPendingPresentation.mGroupTiming = edit.mGroupTiming;
            mPendingPresentation.mSetPaintRepeat = edit.mSetPaintRepeat;
            mPendingPresentation.mPaintRepeat = edit.mPaintRepeat;
            mPendingPresentation.mPaintRates = std::move(edit.mPaintRates);
            mPendingPresentation.mLayer = layer;
            return;
        }

        if (batch.mDrawingDeletions.size() == 1 && batch.mFrameMappings.size() <= 1 &&
            batch.mLayerPropertyEdits.empty() && batch.mAnimationKeyEdits.empty() &&
            batch.mInitialSpawnAreaEdits.empty() &&
            batch.mSpawnAreaEdits.empty() &&
            batch.mLayerCreations.empty() &&
            batch.mLayerDeletions.empty() &&
            batch.mLayerReparents.empty() &&
            batch.mGeometryEdits.empty() && batch.mDrawingCreations.empty())
        {
            const DrawingDeletion & deletion = batch.mDrawingDeletions[0];
            const DrawingHandleEntry * entry = iFindDrawingHandle(
                deletion.mLayerId, deletion.mDrawingId);
            LayerPaint * paint = entry != nullptr && entry->mLayer != nullptr &&
                entry->mLayer->GetType() == Layer::Type::Paint ?
                (LayerPaint *)entry->mLayer->GetImplementation() : nullptr;
            Drawing * active = paint != nullptr && entry->mDrawingIndex < paint->GetNumDrawings() ?
                paint->GetDrawing(static_cast<int>(entry->mDrawingIndex)) : nullptr;
            const uint32_t * frames = paint != nullptr ? paint->GetFrameBuffer() : nullptr;
            const FrameMapping * mapping = batch.mFrameMappings.empty() ?
                nullptr : &batch.mFrameMappings[0];
            const DrawingHandleEntry * mappedEntry = mapping != nullptr ?
                iFindDrawingHandle(mapping->mLayerId, mapping->mDrawingId) : nullptr;
            const bool validMapping = mapping == nullptr ||
                (paint != nullptr && mappedEntry != nullptr &&
                    mapping->mLayerId == deletion.mLayerId &&
                    mappedEntry->mLayer == entry->mLayer &&
                    mapping->mFrameIndex < paint->GetNumFrames() &&
                    mappedEntry->mDrawingIndex < paint->GetNumDrawings() &&
                    mappedEntry->mDrawingIndex != entry->mDrawingIndex);
            bool referenced = paint != nullptr && paint->GetNumFrames() != 0 && frames == nullptr;
            for (uint32_t frameIndex = 0;
                paint != nullptr && frameIndex < paint->GetNumFrames(); frameIndex++)
            {
                const bool remapped = validMapping && mapping != nullptr &&
                    mapping->mFrameIndex == frameIndex;
                referenced = referenced ||
                    (!remapped && frames[frameIndex] == entry->mDrawingIndex);
            }
            if (paint == nullptr || !validMapping || referenced || layerPaintRender == nullptr ||
                !layerPaintRender->PrepareDrawingDeletion(active, log))
            {
                iRejectCommit(batch.mRevision,
                    (!validMapping || referenced) ? -6 : -10, 0, deletion.mDrawingId);
                return;
            }

            if (status != nullptr)
            {
                iSetCommitState(status, AuthoringCommitState::Prepared);
                status->mObject = deletion.mDrawingId;
            }
            mPreparedRevision = batch.mRevision;
            mPendingPresentation.mRevision = batch.mRevision;
            mPendingPresentation.mObject = deletion.mDrawingId;
            mPendingPresentation.mIsDeletion = true;
            mPendingPresentation.mIsFrameMapping = mapping != nullptr;
            mPendingPresentation.mLayer = entry->mLayer;
            mPendingPresentation.mDrawingIndex = entry->mDrawingIndex;
            if (mapping != nullptr)
            {
                mPendingPresentation.mFrameIndex = mapping->mFrameIndex;
                mPendingPresentation.mMappedDrawingIndex = mappedEntry->mDrawingIndex;
                mPendingPresentation.mPreviousFrameDrawingIndex =
                    frames[mapping->mFrameIndex];
            }
            mPendingPresentation.mActive = active;
            return;
        }

        if (batch.mFrameMappings.size() == 1 && batch.mDrawingDeletions.empty() &&
            batch.mLayerPropertyEdits.empty() && batch.mAnimationKeyEdits.empty() &&
            batch.mInitialSpawnAreaEdits.empty() &&
            batch.mSpawnAreaEdits.empty() &&
            batch.mLayerCreations.empty() &&
            batch.mLayerDeletions.empty() &&
            batch.mLayerReparents.empty() &&
            batch.mGeometryEdits.empty() && batch.mDrawingCreations.empty())
        {
            const FrameMapping & mapping = batch.mFrameMappings[0];
            const DrawingHandleEntry * entry = iFindDrawingHandle(
                mapping.mLayerId, mapping.mDrawingId);
            LayerPaint * paint = entry != nullptr && entry->mLayer != nullptr &&
                entry->mLayer->GetType() == Layer::Type::Paint ?
                (LayerPaint *)entry->mLayer->GetImplementation() : nullptr;
            if (paint == nullptr || mapping.mFrameIndex >= paint->GetNumFrames() ||
                entry->mDrawingIndex >= paint->GetNumDrawings())
            {
                iRejectCommit(batch.mRevision, -6, 0, mapping.mDrawingId);
                return;
            }

            if (status != nullptr)
            {
                iSetCommitState(status, AuthoringCommitState::Prepared);
                status->mObject = mapping.mDrawingId;
            }
            mPreparedRevision = batch.mRevision;
            mPendingPresentation.mRevision = batch.mRevision;
            mPendingPresentation.mObject = mapping.mDrawingId;
            mPendingPresentation.mIsFrameMapping = true;
            mPendingPresentation.mLayer = entry->mLayer;
            mPendingPresentation.mDrawingIndex = entry->mDrawingIndex;
            mPendingPresentation.mFrameIndex = mapping.mFrameIndex;
            return;
        }

        const bool hasCreationFrameSequence = batch.mFrameSequences.size() == 1 &&
            batch.mDrawingCreations.size() == 1 && batch.mFrameMappings.empty() &&
            batch.mFrameSequences[0].mLayerId == batch.mDrawingCreations[0].mLayerId;
        const bool hasCreationFrameMapping = batch.mFrameMappings.size() == 1 &&
            batch.mDrawingCreations.size() == 1 &&
            batch.mFrameMappings[0].mLayerId == batch.mDrawingCreations[0].mLayerId &&
            batch.mFrameMappings[0].mDrawingId == batch.mDrawingCreations[0].mDrawingId;
        const bool rebase = batch.mLayerPropertyEdits.size() == 1 &&
            batch.mLayerPropertyEdits.front().mSetTransform && batch.mLayerPropertyEdits.front().mSetPivot &&
            batch.mDrawingCreations.empty() && !mTimelinePreview;
        if ((!batch.mLayerPropertyEdits.empty() && !rebase) || !batch.mAnimationKeyEdits.empty() ||
            !batch.mInitialSpawnAreaEdits.empty() ||
            !batch.mSpawnAreaEdits.empty() ||
            !batch.mLayerCreations.empty() ||
            !batch.mLayerDeletions.empty() ||
            (!batch.mLayerReparents.empty() && !paintHistory) ||
            !batch.mDrawingDeletions.empty() ||
            (!batch.mFrameMappings.empty() && !hasCreationFrameMapping) ||
            (!batch.mFrameSequences.empty() && !hasCreationFrameSequence) ||
            (batch.mGeometryEdits.empty() && !paintHistory) ||
            batch.mDrawingCreations.size() > 1 ||
            layerPaintRender == nullptr)
        {
            iRejectCommit(batch.mRevision, -3, 0, 0);
            return;
        }

        if (batch.mGeometryEdits.size() > 1 || rebase || paintHistory)
        {
            PendingPresentation staged;
            if (paintHistory)
            {
                const auto & edit = batch.mLayerReparents.front();
                const int32_t result = iPreparePaintHistory(staged, edit);
                if (result) { iRejectCommit(batch.mRevision, result, 0, edit.mLayerId); return; }
            }
            if (rebase)
            {
                const auto & edit = batch.mLayerPropertyEdits.front();
                staged.mLayer = iFindAuthoringLayerById(mSequence.GetRoot(), edit.mLayerId);
                if (!staged.mLayer || staged.mLayer->GetType() != Layer::Type::Paint)
                {
                    iRejectCommit(batch.mRevision, -3, 0, edit.mLayerId);
                    return;
                }
                const auto channel = Layer::AnimProperty::Transform;
                if (staged.mLayer->GetNumAnimKeys(channel) != 0)
                {
                    const auto oldPivot = staged.mLayer->GetPivot();
                    if (oldPivot.mScale != 1.0 || oldPivot.mFlip != flip3::N ||
                        edit.mPivot.mScale != 1.0 || edit.mPivot.mFlip != flip3::N)
                    {
                        iRejectCommit(batch.mRevision, -3, 0, edit.mLayerId);
                        return;
                    }
                    auto & keys = staged.mTracks.keys[static_cast<unsigned>(channel)];
                    if (!staged.mLayer->CopyAnimKeys(channel, keys))
                    {
                        iRejectCommit(batch.mRevision, -5, 0, edit.mLayerId);
                        return;
                    }
                    // Transform interpolation works on key * pivot. Keep that
                    // product invariant, including when restoring the old pivot.
                    const auto offset = oldPivot * invert(edit.mPivot);
                    for (auto & key : keys)
                        key.mValue.mTransform = key.mValue.mTransform * offset;
                    staged.mTracks.mask = 1u << static_cast<unsigned>(channel);
                }
                staged.mSetLayerPivot = true;
                staged.mLayerPivot = edit.mPivot;
                staged.mLayerTransform = edit.mTransform;
            }
            staged.mRevision = batch.mRevision;
            staged.mObject = paintHistory ? batch.mLayerReparents.front().mLayerId : batch.mGeometryEdits.front().mDrawingId;
            if (status) status->mObject = staged.mObject;
            try
            {
                staged.mDrawingUpdates.reserve(batch.mGeometryEdits.size());
                staged.mBatchGeometry.reserve(batch.mGeometryEdits.size());
            }
            catch (const std::bad_alloc &) { iRejectCommit(batch.mRevision, -5, 0, staged.mObject); return; }
            for (auto & edit : batch.mGeometryEdits)
            {
                auto * entry = iFindDrawingHandle(edit.mLayerId, edit.mDrawingId);
                auto * paint = entry ? (LayerPaint *)entry->mLayer->GetImplementation() : nullptr;
                auto * active = paint ? dynamic_cast<DrawingStatic *>(paint->GetDrawing(static_cast<int>(entry->mDrawingIndex))) : nullptr;
                const uint32_t index = static_cast<uint32_t>(staged.mDrawingUpdates.size());
                if (!active) { iRejectCommit(batch.mRevision, -1, index, edit.mDrawingId); return; }
                std::unique_ptr<DrawingStatic> replacement;
                int32_t result = iBuildGeometry(edit, active, false, replacement);
                if (result != 0) { iRejectCommit(batch.mRevision, result, index, edit.mDrawingId); return; }
                staged.mDrawingUpdates.push_back({ active, replacement.get(), 0 });
                staged.mBatchGeometry.emplace_back(replacement.release());
            }
            mPendingPresentation = std::move(staged);
            return;
        }

        GeometryEdit & edit = batch.mGeometryEdits[0];
        if (status != nullptr)
            status->mObject = edit.mDrawingId;
        const DrawingCreation * creation = nullptr;
        if (!batch.mDrawingCreations.empty() &&
            batch.mDrawingCreations[0].mLayerId == edit.mLayerId &&
            batch.mDrawingCreations[0].mDrawingId == edit.mDrawingId)
            creation = &batch.mDrawingCreations[0];

        const DrawingHandleEntry * entry = iFindDrawingHandle(edit.mLayerId, edit.mDrawingId);
        Layer * layer = creation != nullptr ?
            iFindAuthoringLayerById(mSequence.GetRoot(), creation->mLayerId) :
            (entry != nullptr ? entry->mLayer : nullptr);
        if (layer == nullptr)
        {
            iRejectCommit(batch.mRevision, -1, 0, edit.mDrawingId);
            return;
        }

        LayerPaint * paint = (LayerPaint *)layer->GetImplementation();
        Drawing * active = creation == nullptr && paint != nullptr ?
            paint->GetDrawing(static_cast<int>(entry->mDrawingIndex)) : nullptr;
        DrawingStatic * activeStatic = dynamic_cast<DrawingStatic *>(active);
        const FrameMapping * creationMapping = hasCreationFrameMapping ?
            &batch.mFrameMappings[0] : nullptr;
        if (paint == nullptr || (creation == nullptr && activeStatic == nullptr) ||
            (creationMapping != nullptr && creationMapping->mFrameIndex >= paint->GetNumFrames()))
        {
            iRejectCommit(batch.mRevision,
                creationMapping != nullptr ? -6 : -3, 0, edit.mDrawingId);
            return;
        }

        if (!edit.mStrokeColors.empty())
        {
            if (edit.mExpectedRevision != mPresentedRevision || activeStatic == nullptr ||
                (mRetainStrokePoints && (!activeStatic->mSources ||
                    activeStatic->mSources->size() != activeStatic->GetNumStrokes())) ||
                hasCreationFrameSequence || hasCreationFrameMapping ||
                std::getenv("IMM_LIVE_EDIT_FAIL_PREPARE_CPU"))
            {
                iRejectCommit(batch.mRevision, -4, 0, edit.mDrawingId);
                return;
            }
            mPendingPresentation.mRevision = batch.mRevision;
            mPendingPresentation.mObject = edit.mDrawingId;
            mPendingPresentation.mActive = activeStatic;
            mPendingPresentation.mStrokeColors = std::move(edit.mStrokeColors);
            return;
        }

        std::unique_ptr<LayerPaintStatic::PreparedFrameTable> creationFrameTable;
        if (hasCreationFrameSequence)
        {
            Layer * sequenceLayer = nullptr;
            const int32_t result = iPrepareFrameSequence(batch.mFrameSequences[0], creation, 0,
                creationFrameTable, &sequenceLayer);
            if (result != 0 || sequenceLayer != layer)
            {
                iRejectCommit(batch.mRevision, result != 0 ? result : -6, 0, edit.mDrawingId);
                return;
            }
        }

        std::unique_ptr<DrawingStatic> replacement;
        const int32_t build = iBuildGeometry(edit, activeStatic,
            hasCreationFrameSequence || hasCreationFrameMapping, replacement);
        if (build != 0) { iRejectCommit(batch.mRevision, build, 0, edit.mDrawingId); return; }

        if (creation != nullptr)
        {
            try
            {
                mDrawingHandles.reserve(mDrawingHandles.size() + 1);
            }
            catch (const std::bad_alloc &)
            {
                replacement->Deinit();
                iRejectCommit(batch.mRevision, -5, 0, edit.mDrawingId);
                return;
            }
        }

        uint64_t rendererToken = 0;
        if (!layerPaintRender->PrepareDrawingReplacementInCPU(replacement.get(), &rendererToken, log))
        {
            replacement->Deinit();
            iRejectCommit(batch.mRevision, -10, 0, edit.mDrawingId);
            return;
        }

        mPendingPresentation.mRevision = batch.mRevision;
        mPendingPresentation.mObject = edit.mDrawingId;
        mPendingPresentation.mIsCreation = creation != nullptr;
        mPendingPresentation.mIsFrameMapping = creationMapping != nullptr;
        mPendingPresentation.mHasFrameSequence = hasCreationFrameSequence;
        mPendingPresentation.mPreparedFrameTable = std::move(creationFrameTable);
        mPendingPresentation.mLayer = layer;
        mPendingPresentation.mDrawingIndex = creation != nullptr ? paint->GetNumDrawings() : entry->mDrawingIndex;
        if (creationMapping != nullptr)
            mPendingPresentation.mFrameIndex = creationMapping->mFrameIndex;
        mPendingPresentation.mActive = activeStatic;
        mPendingPresentation.mReplacement = std::move(replacement);
        mPendingPresentation.mRendererToken = rendererToken;
    }

    uint64_t Document::CommitEdits(int32_t * resultOut, KeyBatchMode mode)
    {
        // A commit can retire the drawing or change the meaning of its indices.
        iClearGripMasks();
        if (mTimelinePreview)
        {
            bool allowed = mOpenDrawingCreations.empty() && mOpenGeometryEdits.empty() &&
                mOpenDrawingDeletions.empty() && mOpenInitialSpawnAreaEdits.empty() && mOpenSpawnAreaEdits.empty() &&
                mOpenLayerCreations.empty() && mOpenLayerDeletions.empty() && mOpenLayerReparents.empty();
            for (const auto & edit : mOpenAnimationKeyEdits) allowed &= iCanEditTimelinePreview(edit.mLayerId);
            for (const auto & edit : mOpenLayerPropertyEdits)
            {
                allowed &= iCanEditTimelinePreview(edit.mLayerId);
                if (edit.mSetVisibility)
                {
                    Layer * layer = iFindAuthoringLayerById(mSequence.GetRoot(), edit.mLayerId);
                    allowed &= layer != nullptr && iCanRefreshVisibility(layer);
                }
            }
            for (const auto & edit : mOpenFrameMappings) allowed &= iCanEditTimelinePreview(edit.mLayerId);
            for (const auto & edit : mOpenFrameSequences) allowed &= iCanEditTimelinePreview(edit.mLayerId);
            if (!allowed) { if (resultOut) *resultOut = -3; return 0; }
        }
        const uint64_t commitStartedNs = iAuthoringClockNs();
        if (resultOut != nullptr)
            *resultOut = 0;
        const bool creationTargetsGeometry = mOpenDrawingCreations.size() == 1 &&
            mOpenGeometryEdits.size() == 1 &&
            mOpenDrawingCreations[0].mLayerId == mOpenGeometryEdits[0].mLayerId &&
            mOpenDrawingCreations[0].mDrawingId == mOpenGeometryEdits[0].mDrawingId;
        const bool creationTargetsMapping = mOpenFrameMappings.empty() ||
            (mOpenFrameMappings.size() == 1 && creationTargetsGeometry &&
                mOpenFrameMappings[0].mLayerId == mOpenDrawingCreations[0].mLayerId &&
                mOpenFrameMappings[0].mDrawingId == mOpenDrawingCreations[0].mDrawingId);
        const bool rebase = mOpenLayerPropertyEdits.size() == 1 &&
            mOpenLayerPropertyEdits.front().mSetTransform && mOpenLayerPropertyEdits.front().mSetPivot &&
            mOpenDrawingCreations.empty();
        const bool hasGeometryEdit = !mOpenGeometryEdits.empty() &&
            mOpenDrawingDeletions.empty() && (mOpenLayerPropertyEdits.empty() || rebase) &&
            mOpenAnimationKeyEdits.empty() && mOpenInitialSpawnAreaEdits.empty() &&
            mOpenSpawnAreaEdits.empty() &&
            mOpenLayerCreations.empty() &&
            mOpenLayerDeletions.empty() &&
            mOpenLayerReparents.empty() &&
            (mOpenFrameMappings.empty() || creationTargetsMapping);
        const bool hasFrameMapping = mOpenFrameMappings.size() == 1 &&
            mOpenGeometryEdits.empty() && mOpenDrawingCreations.empty() &&
            mOpenDrawingDeletions.size() <= 1 && mOpenLayerPropertyEdits.empty() &&
            mOpenAnimationKeyEdits.empty() && mOpenInitialSpawnAreaEdits.empty() &&
            mOpenSpawnAreaEdits.empty() && mOpenLayerCreations.empty() &&
            mOpenLayerDeletions.empty() && mOpenLayerReparents.empty();
        const bool hasDrawingDeletion = mOpenDrawingDeletions.size() == 1 &&
            mOpenFrameMappings.empty() && mOpenGeometryEdits.empty() &&
            mOpenDrawingCreations.empty() && mOpenLayerPropertyEdits.empty() &&
            mOpenAnimationKeyEdits.empty() && mOpenInitialSpawnAreaEdits.empty() &&
            mOpenSpawnAreaEdits.empty() && mOpenLayerCreations.empty() &&
            mOpenLayerDeletions.empty() && mOpenLayerReparents.empty();
        const bool hasLayerPropertyEdit = mOpenLayerPropertyEdits.size() == 1 &&
            mOpenDrawingDeletions.empty() && mOpenFrameMappings.empty() &&
            mOpenGeometryEdits.empty() && mOpenDrawingCreations.empty() &&
            mOpenAnimationKeyEdits.empty() && mOpenInitialSpawnAreaEdits.empty() &&
            mOpenSpawnAreaEdits.empty() && mOpenLayerCreations.empty() &&
            mOpenLayerDeletions.empty() && mOpenLayerReparents.empty();
        if (mode == KeyBatchMode::LayerGroup)
        {
            if (mOpenAnimationKeyEdits.empty()) { if (resultOut) *resultOut = -4; return 0; }
            const auto channel = mOpenAnimationKeyEdits.front().mProperty;
            if ((channel != Layer::AnimProperty::Transform && channel != Layer::AnimProperty::Opacity &&
                channel != Layer::AnimProperty::Visibility) ||
                std::any_of(mOpenAnimationKeyEdits.begin(), mOpenAnimationKeyEdits.end(),
                    [channel](const AnimationKeyEdit & key) { return key.mProperty != channel; }))
            { if (resultOut) *resultOut = -3; return 0; }
        }
        if (mode == KeyBatchMode::Clip && (mOpenAnimationKeyEdits.empty() ||
            mOpenAnimationKeyEdits.front().mProperty != Layer::AnimProperty::Visibility))
        { if (resultOut) *resultOut = -3; return 0; }
        const bool hasAnimationKeyEdit = !mOpenAnimationKeyEdits.empty() &&
            mOpenLayerPropertyEdits.empty() && mOpenDrawingDeletions.empty() &&
            mOpenFrameMappings.empty() && mOpenGeometryEdits.empty() &&
            mOpenDrawingCreations.empty() && mOpenInitialSpawnAreaEdits.empty() &&
            mOpenSpawnAreaEdits.empty() && mOpenLayerCreations.empty() &&
            mOpenLayerDeletions.empty() && mOpenLayerReparents.empty();
        const bool hasInitialSpawnAreaEdit = mOpenInitialSpawnAreaEdits.size() == 1 &&
            mOpenAnimationKeyEdits.empty() && mOpenLayerPropertyEdits.empty() &&
            mOpenDrawingDeletions.empty() && mOpenFrameMappings.empty() &&
            mOpenGeometryEdits.empty() && mOpenDrawingCreations.empty() &&
            mOpenSpawnAreaEdits.empty() && mOpenLayerCreations.empty() &&
            mOpenLayerDeletions.empty() && mOpenLayerReparents.empty();
        const bool hasSpawnAreaEdit = mOpenSpawnAreaEdits.size() == 1 &&
            mOpenInitialSpawnAreaEdits.empty() && mOpenAnimationKeyEdits.empty() &&
            mOpenLayerPropertyEdits.empty() && mOpenDrawingDeletions.empty() &&
            mOpenFrameMappings.empty() && mOpenGeometryEdits.empty() &&
            mOpenDrawingCreations.empty() && mOpenLayerCreations.empty() &&
            mOpenLayerDeletions.empty() && mOpenLayerReparents.empty();
        const bool hasLayerCreation = mOpenLayerCreations.size() == 1 &&
            mOpenSpawnAreaEdits.empty() && mOpenInitialSpawnAreaEdits.empty() &&
            mOpenAnimationKeyEdits.empty() && mOpenLayerPropertyEdits.empty() &&
            mOpenDrawingDeletions.empty() && mOpenFrameMappings.empty() &&
            mOpenGeometryEdits.empty() && mOpenDrawingCreations.empty() &&
            mOpenLayerDeletions.empty() && mOpenLayerReparents.empty();
        const bool hasLayerDeletion = mOpenLayerDeletions.size() == 1 &&
            mOpenLayerCreations.empty() && mOpenSpawnAreaEdits.empty() &&
            mOpenInitialSpawnAreaEdits.empty() && mOpenAnimationKeyEdits.empty() &&
            mOpenLayerPropertyEdits.empty() && mOpenDrawingDeletions.empty() &&
            mOpenFrameMappings.empty() && mOpenGeometryEdits.empty() &&
            mOpenDrawingCreations.empty() && mOpenLayerReparents.empty();
        const bool hasLayerReparent = mOpenLayerReparents.size() == 1 &&
            mOpenLayerCreations.empty() && mOpenLayerDeletions.empty() &&
            mOpenSpawnAreaEdits.empty() && mOpenInitialSpawnAreaEdits.empty() &&
            mOpenAnimationKeyEdits.empty() && mOpenLayerPropertyEdits.empty() &&
            mOpenDrawingDeletions.empty() && mOpenFrameMappings.empty() &&
            (mOpenGeometryEdits.empty() || mOpenLayerReparents.front().mHistoryAction != 0) &&
            mOpenDrawingCreations.empty();
        const bool frameSequenceShape = mOpenFrameSequences.size() == 1 && mOpenFrameMappings.empty() &&
            mOpenLayerPropertyEdits.empty() && mOpenAnimationKeyEdits.empty() &&
            mOpenInitialSpawnAreaEdits.empty() && mOpenSpawnAreaEdits.empty() &&
            mOpenLayerCreations.empty() && mOpenLayerDeletions.empty() && mOpenLayerReparents.empty() &&
            ((mOpenDrawingCreations.empty() && mOpenGeometryEdits.empty() && mOpenDrawingDeletions.size() <= 1) ||
                (creationTargetsGeometry && mOpenDrawingDeletions.empty() &&
                    mOpenFrameSequences[0].mLayerId == mOpenDrawingCreations[0].mLayerId));
        const bool legacyShape = hasGeometryEdit || hasFrameMapping || hasDrawingDeletion ||
            hasLayerPropertyEdit || hasAnimationKeyEdit || hasInitialSpawnAreaEdit || hasSpawnAreaEdit ||
            hasLayerCreation || hasLayerDeletion || hasLayerReparent;
        const bool supportedShape = mOpenFrameSequences.empty() ? legacyShape : frameSequenceShape;
        if (!mEditing || !supportedShape ||
            (!mOpenDrawingCreations.empty() &&
                (!creationTargetsGeometry || !creationTargetsMapping)))
        {
            if (resultOut != nullptr)
                *resultOut = -4;
            return 0;
        }
        if (mSealedBatches.size() >= kMaxSealedBatches || mPendingPresentation.mRevision != 0)
        {
            if (resultOut != nullptr)
                *resultOut = -7;
            return 0;
        }

        SealedBatch batch;
        batch.mRevision = ++mRequestedRevision;
        batch.mDrawingCreations.swap(mOpenDrawingCreations);
        batch.mGeometryEdits.swap(mOpenGeometryEdits);
        batch.mFrameMappings.swap(mOpenFrameMappings);
        batch.mFrameSequences.swap(mOpenFrameSequences);
        batch.mDrawingDeletions.swap(mOpenDrawingDeletions);
        batch.mLayerPropertyEdits.swap(mOpenLayerPropertyEdits);
        batch.mKeyMode = mode;
        batch.mAnimationKeyEdits.swap(mOpenAnimationKeyEdits);
        batch.mInitialSpawnAreaEdits.swap(mOpenInitialSpawnAreaEdits);
        batch.mSpawnAreaEdits.swap(mOpenSpawnAreaEdits);
        batch.mLayerCreations.swap(mOpenLayerCreations);
        batch.mLayerDeletions.swap(mOpenLayerDeletions);
        batch.mLayerReparents.swap(mOpenLayerReparents);
        mSealedBatches.push_back(std::move(batch));
        mCommitStatuses.push_back(AuthoringCommitStatus{
            mRequestedRevision, AuthoringCommitState::Queued, 0, 0, 0, commitStartedNs });
        if (mCommitStatuses.size() > 64)
            mCommitStatuses.erase(mCommitStatuses.begin());
        return mRequestedRevision;
    }

    void Document::iDiscardPendingPresentation(LayerRendererPaint * layerPaintRender,
        piRenderer * renderer, piLog * log)
    {
        if (mPendingPresentation.mRevision == 0)
            return;
        if ((mPendingPresentation.mHasPaintCreationRendererToken ||
            (mPendingPresentation.mIsLayerDeletion && mPendingPresentation.mReplacement)) && layerPaintRender != nullptr)
            layerPaintRender->CancelDrawingReplacement(renderer, mPendingPresentation.mRendererToken, log);
        if (layerPaintRender)
            for (uint32_t i = 0; i < mPendingPresentation.mStagedUpdates; ++i)
                layerPaintRender->CancelDrawingReplacement(renderer, mPendingPresentation.mDrawingUpdates[i].token, log);
        if (layerPaintRender != nullptr && mPendingPresentation.mDrawingUpdates.empty() &&
            mPendingPresentation.mStrokeColors.empty() &&
            (!mPendingPresentation.mHasFrameSequence || mPendingPresentation.mIsCreation) &&
            !mPendingPresentation.mIsFrameMapping &&
            !mPendingPresentation.mIsDeletion && !mPendingPresentation.mIsLayerPropertyEdit &&
            !mPendingPresentation.mIsAnimationKeyEdit &&
            !mPendingPresentation.mIsInitialSpawnAreaEdit &&
            !mPendingPresentation.mIsSpawnAreaEdit &&
            !mPendingPresentation.mIsLayerCreation &&
            !mPendingPresentation.mIsLayerDeletion &&
            !mPendingPresentation.mSuspendPaint.layer && mPendingPresentation.mRestorePaint == SIZE_MAX &&
            !mPendingPresentation.mIsLayerReparent)
            layerPaintRender->CancelDrawingReplacement(
                renderer, mPendingPresentation.mRendererToken, log);
        if (mPendingPresentation.mReplacement)
            mPendingPresentation.mReplacement->Deinit();
        if (mPendingPresentation.mCreatedLayer)
            mPendingPresentation.mCreatedLayer->Deinit(log);
        mPendingPresentation = PendingPresentation{};
    }

    void Document::UnloadSync(
        LayerRendererSound *layerRenderSound,
        LayerRendererPaint *layerPaintRender,
        LayerRendererPicture *layerRenderPicture,
        LayerRendererModel *layerRendererModel,
        Drawing::ColorSpace colorSpace,
        Drawing::PaintRenderingTechnique renderingTechnique,
        piSoundEngine *soundEngine,
        piRenderer *renderer,
        piLog *log,
        const piTick now)
    {
        iEndTimelinePreview(now);
        iInvalidateAuthoringSession();
        if (IsLoadingAsync(&mSequence))
        {
            StopLoadingAsync(&mSequence);
        }

        int guard = 0;
        while (mState.mLoadingState != LoadingState::UnloadingCompleted && guard < 256)
        {
            if (mState.mLoadingState == LoadingState::Loaded)
            {
                mPlayerManager.Exit();
                mState.mLoadingState = LoadingState::UnloadingGPU;
            }

            UpdateStateGPU(layerPaintRender, layerRenderPicture, layerRendererModel, renderer, log, colorSpace);
            UpdateStateCPU(layerRenderSound,
                           layerPaintRender,
                           layerRenderPicture,
                           layerRendererModel,
                           colorSpace,
                           renderingTechnique,
                           soundEngine,
                           log,
                           now,
                           nullptr);
            ++guard;
        }

        if (mState.mLoadingState != LoadingState::UnloadingCompleted && log)
        {
            log->Printf(LT_ERROR, L"Document synchronous unload did not complete for id=%d state=%d", mID, static_cast<int>(mState.mLoadingState.load()));
        }
    }

    //===============================================
    bool Document::iLoadSPU(LayerRendererSound *layerRenderSound, piSoundEngine* soundEngine, piLog *log)
    {
        std::chrono::steady_clock::time_point timeStart = std::chrono::steady_clock::now();

        log->Printf(LT_MESSAGE, L"Loading in SPU...");

        auto loadInSPU = [this, log, layerRenderSound, soundEngine](Layer* layer, int level, int child, bool instance) -> bool
        {
            if (layer->GetType() == Layer::Type::Sound)
            {
                if (!mHasAudio)
                    mHasAudio = true;
                if (!layerRenderSound->LoadInCPU(log, layer))
                {
                    log->Printf(LT_ERROR, L"Could not load in CPU Sound layer %s", layer->GetFullName()->GetS());
                    return false;
                }
#ifndef UNLOAD_SOUNDS
                // When voice management is on, we don't preload sounds in the sound engine
                if (!layerRenderSound->LoadInSPU(soundEngine, log, layer))
                {
                    log->Printf(LT_ERROR, L"Could not load in SPU Sound layer %s", layer->GetFullName()->GetS());
                    return false;
                }
#endif
            }
            return true;
        };
        if (!mSequence.Recurse(loadInSPU, false, false, false, false))
        {
            log->Printf(LT_ERROR, L"Error loading in SPU...");
            return false;
        }

        std::chrono::steady_clock::time_point timeEnd = std::chrono::steady_clock::now();

        log->Printf(LT_MESSAGE, L"Loaded in SPU! (%d ms)", static_cast<int>(std::chrono::duration_cast<std::chrono::milliseconds>(timeEnd - timeStart).count()));

        return true;
    }

    bool Document::iUnloadSPU(LayerRendererSound *layerRenderSound, piSoundEngine* soundEngine, piLog *log)
    {
        std::chrono::steady_clock::time_point timeStart = std::chrono::steady_clock::now();

        log->Printf(LT_MESSAGE, L"Unloading SPU [%d]...", mID);

        auto unloadInSPU = [this, log, layerRenderSound, soundEngine](Layer* layer, int level, int child, bool instance) -> bool
        {
            if (layer->GetType() == Layer::Type::Sound)
            {
                if (!layerRenderSound->UnloadInSPU(soundEngine, layer))
                {
                    log->Printf(LT_ERROR, L"Could not unload in SPU Sound layer %s", layer->GetFullName()->GetS());
                    //return false;
                }
            }
            return true;
        };

        if (!mSequence.Recurse(unloadInSPU, false, false, false, false))
        {
            log->Printf(LT_ERROR, L"Error unloading in SPU...");
            return false;
        }

        std::chrono::steady_clock::time_point timeEnd = std::chrono::steady_clock::now();

        log->Printf(LT_MESSAGE, L"Unloaded in SPU! (%d ms)", static_cast<int>(std::chrono::duration_cast<std::chrono::milliseconds>(timeEnd - timeStart).count()));

        return true;
    }

    static bool iCreatePaintDrawings(Sequence &sequence, Layer *layer, const Document::PaintLayout::Node &layout,
        uint32_t frameRate, Drawing::ColorSpace colorSpace)
    {
        auto *paint = new LayerPaintStatic();
        layer->SetImplementation(paint);
        if (!paint->Init(0, static_cast<int>(layout.frames.size()), static_cast<int>(layout.paintRepeats),
            frameRate, 1)) return false;
        for (uint32_t i = 0; i < layout.drawingCount; ++i)
        {
            if (IsStoppedLoading(&sequence)) return false;
            auto *drawing = static_cast<DrawingStatic *>(paint->AddDrawing());
            if (!drawing || !drawing->ReplaceGeometry(nullptr, 0, colorSpace, false, 0.01f)) return false;
            drawing->mSources.reset(new DrawingStatic::Sources());
            drawing->SetLoaded(true);
        }
        std::copy(layout.frames.begin(), layout.frames.end(), paint->GetFrameBuffer());
        return true;
    }

    static bool iCreatePaintSequence(Sequence &sequence, const Document::PaintLayout &layout,
        Drawing::ColorSpace colorSpace, piLog *log)
    {
        if (!sequence.Init(Sequence::Type::Animated, 0, layout.background)) return false;
        sequence.SetFrameRate(layout.frameRate);
        std::vector<Layer *> layers;
        layers.reserve(layout.nodes.size());
        for (const auto &node : layout.nodes)
        {
            if (IsStoppedLoading(&sequence)) return false;
            Layer *layer = layers.empty() ? sequence.GetRoot() : sequence.CreateLayer(layers[node.parent]);
            if (!layer || !layer->Init(node.type, node.name.c_str(), node.visible, node.transform, node.pivot,
                node.opacity, node.timeline, node.duration, node.repeats, UINT32_MAX, log)) return false;
            for (const auto &entry : node.keys)
                if (!layer->AddKey(entry.key.mTime, entry.channel, entry.key.mValue, entry.key.mInterpolation))
                    return false;
            if (node.type == Layer::Type::Paint)
            {
                if (!iCreatePaintDrawings(sequence, layer, node, layout.frameRate, colorSpace)) return false;
            }
            else if (node.type == Layer::Type::Model && node.model)
            {
                auto model = std::make_unique<LayerModel>();
                if (!model->Init((node.modelFlags & 2) != 0, static_cast<LayerModel::ShadingModel>(node.modelFlags & 1)))
                    return false;
                model->SwapMesh(*node.model);
                layer->SetImplementation(model.release());
            }
            else if (node.type == Layer::Type::Sound && node.audio)
            {
                auto &audio = *node.audio;
                auto sound = std::make_unique<LayerSound>();
                if (!sound->Init(audio.loop, audio.play, audio.gain, {}, {},
                    static_cast<LayerSound::Type>(audio.spatial.type), audio.source.duration, log)) return false;
                sound->SetSpatial(audio.spatial);
                std::swap(*sound->GetSound(), audio.source.wave);
                layer->SetImplementation(sound.release());
            }
            else if (node.type == Layer::Type::Picture && node.picture)
            {
                auto picture = std::make_unique<LayerPicture>();
                if (!picture->Init(static_cast<LayerPicture::ContentType>(node.pictureProjection), node.viewerLocked, log))
                    return false;
                piTArray<uint8_t> data;
                data.Init(0, false);
                data.Set(node.picture->data(), node.picture->size());
                data.SetLength(node.picture->size());
                if (!picture->LoadAssetMemory(data, log, L"png"))
                {
                    picture->Deinit();
                    return false;
                }
                picture->importedImage = node.picture;
                layer->SetImplementation(picture.release());
            }
            else if (node.type == Layer::Type::SpawnArea && node.viewpoint)
            {
                const auto &source = *node.viewpoint;
                auto spawn = std::make_unique<LayerSpawnArea>();
                if (!spawn->Init(source.volume, source.tracking)) return false;
                spawn->editedThumbnail = source.preview;
                layer->SetImplementation(spawn.release());
                if (source.initial) sequence.SetInitialSpawnArea(layer);
            }
            else if (node.type != Layer::Type::Group) return false;
            layer->SetLoaded(true);
            layers.push_back(layer);
        }
        return true;
    }

    bool Document::iLoadCPU( piLog *log, piSoundEngine* soundEngine,
        LayerRendererPaint *layerPaintRender,
        LayerRendererPicture *layerRenderPicture,
        LayerRendererSound * layerRendererSound,
        LayerRendererModel *layerRenderModel,
        Drawing::ColorSpace colorSpace,
        Drawing::PaintRenderingTechnique renderingTechnique)
    {
        std::chrono::steady_clock::time_point timeStart = std::chrono::steady_clock::now();

        log->Printf(LT_MESSAGE, L"Loading in CPU...");
        //----------------------
        // sequence
        //----------------------

        // Use the same bytes for import and save, even if the path changes later.
        if (mRetainStrokePoints && mFileType == ImportType::IMM_disk)
        {
            piFile file;
            if (!file.Open(mFileName.GetS(), L"rb")) return false;
            const uint64_t size = file.GetLength();
            if (!size || size > SIZE_MAX / 2) { file.Close(); return false; }
            mEditableFile.reset(new (std::nothrow) uint8_t[static_cast<size_t>(size)]);
            if (!mEditableFile) { file.Close(); return false; }
            const auto bytes = file.Read(mEditableFile.get(), size);
            file.Close();
            if (bytes != size) return false;
            mMemoryData = mEditableFile.get();
            mMemorySize = size;
            mFileType = ImportType::IMM_memory;
        }
        switch (mFileType)
        {
        case ImportType::EditablePaint:
        {
            auto layout = std::move(mInitialPaint);
            if (!layout || renderingTechnique != Drawing::PaintRenderingTechnique::Static) return false;
            bool created = false;
            try { created = iCreatePaintSequence(mSequence, *layout, colorSpace, log); }
            catch (const std::bad_alloc &) {}
            if (!created)
            {
                mSequence.Deinit(log);
                return false;
            }
            break;
        }
        case ImportType::IMM_disk:
        {
            if (!ImportFromDisk(&mSequence, log, mFileName.GetS(), colorSpace, renderingTechnique, nullptr, mRetainStrokePoints, LoadsModels()))
            {
                log->Printf(LT_ERROR, L"Could not load IMM from disk : %s", mFileName.GetS());
                return false;
            }
            break;
        }
        case ImportType::IMM_memory:
        {
            if (mMemoryData == nullptr || mMemorySize == 0)
            {
                log->Printf(LT_ERROR, L"IMM memory source is empty");
                return false;
            }

            delete mMemoryView;
            mMemoryView = new piTArray<uint8_t>();
            if (mMemoryView == nullptr || !mMemoryView->Init(0, false))
                return false;
            mMemoryView->Set(const_cast<uint8_t*>(mMemoryData), mMemorySize);
            if (!ImportFromMemory(mMemoryView, &mSequence, log, colorSpace, renderingTechnique, nullptr, mRetainStrokePoints, LoadsModels()))
            {
                delete mMemoryView;
                mMemoryView = nullptr;
                log->Printf(LT_ERROR, L"Could not load IMM from memory");
                return false;
            }
            break;
        }
        }

        mSequenceReady = true;

        //----------------------
        //
        //----------------------
        if (!mPlayerManager.Init(log))
            return false;

        //----------------------
        // layer renderers
        //----------------------

        if (!mSequence.Recurse(
            [this, log, layerPaintRender, layerRenderPicture](Layer* layer, int level, int child, bool instance) -> bool
            {
                if (IsStoppedLoading(&mSequence)) return false;

                const Layer::Type layerType = layer->GetType();
                bool res = true;
                if (layerType == Layer::Type::Paint)   res = layerPaintRender->LoadInCPU(log, layer);
                if (layerType == Layer::Type::Picture) res = layerRenderPicture->LoadInCPU(log, layer);
                // Model renderer slots are allocated on first display, including for live imports.
                if (!res) log->Printf(LT_ERROR, L"Could not load LayerRenderer [%d] for layer %s", mID, layer->GetFullName()->GetS());
                return res;
            }, false, false, false, false))
                return false;

        //----------------------

        std::chrono::steady_clock::time_point timeEnd = std::chrono::steady_clock::now();

        log->Printf(LT_MESSAGE, L"Loaded in CPU! (%d ms), file: %s", static_cast<int>(std::chrono::duration_cast<std::chrono::milliseconds>(timeEnd - timeStart).count()), mFileName.GetS());

        return true;
    }

    void Document::iUnloadCPU(piLog *log,
        LayerRendererPaint *layerPaintRender,
        LayerRendererPicture *layerRenderPicture, LayerRendererModel *layerRenderModel)
    {
        std::chrono::steady_clock::time_point timeStart = std::chrono::steady_clock::now();

        // rendering relevant CPU data
        mSequence.Recurse(
            [this, log, layerPaintRender, layerRenderPicture, layerRenderModel](Layer* layer, int level, int child, bool instance) -> bool
        {
            const Layer::Type layerType = layer->GetType();
            if (layerType == Layer::Type::Paint)   layerPaintRender->UnloadInCPU(log, layer);
            if (layerType == Layer::Type::Picture) layerRenderPicture->UnloadInCPU(log, layer);
            if (layerType == Layer::Type::Model && layer->GetImplementation()) layerRenderModel->UnloadInCPU(log, layer);
            return true;
        }, false, false, false, false);

        // player
        mPlayerManager.Deinit();

        for (auto & saved : mRetainedPaint)
        {
            for (auto * member : saved.layers)
            {
                if (member->GetType() == Layer::Type::Paint) layerPaintRender->UnloadInCPU(log, member);
                if (member->GetType() == Layer::Type::Picture) layerRenderPicture->UnloadInCPU(log, member);
                if (member->GetType() == Layer::Type::Model) layerRenderModel->UnloadInCPU(log, member);
            }
            saved.layer->Deinit(log);
            for (auto it = saved.layers.rbegin(); it != saved.layers.rend(); ++it) delete *it;
        }
        mRetainedPaint.clear();

        // sequence
        mSequence.Deinit(log);

        std::chrono::steady_clock::time_point timeEnd = std::chrono::steady_clock::now();

        log->Printf(LT_MESSAGE, L"Unloaded in CPU [%d]! (%d ms)", mID, static_cast<int>(std::chrono::duration_cast<std::chrono::milliseconds>(timeEnd - timeStart).count()));
    }


    bool Document::iLoadGPU(LayerRendererPaint *layerPaintRender,
        LayerRendererPicture *layerRenderPicture,
        LayerRendererModel *layerRenderModel,
        piRenderer* renderer,
        piLog *log, Drawing::ColorSpace colorSpace)
    {
        std::chrono::steady_clock::time_point timeStart = std::chrono::steady_clock::now();

        log->Printf(LT_MESSAGE, L"Loading in GPU [%d]...", mID);
        auto loadInGPU = [this, colorSpace, renderer, log, layerPaintRender, layerRenderPicture, layerRenderModel](Layer* layer, int level, int child, bool instance) -> bool {
            const Layer::Type layerType = layer->GetType();
            switch (layerType)
            {
            case Layer::Type::Paint:
                if (iEnvFlagEnabled("IMM_UNITY_SKIP_GPU_LOAD_PAINT"))
                {
                    break;
                }
                if (!layerPaintRender->LoadInGPU(renderer, nullptr, log, layer))
                {
                    log->Printf(LT_ERROR, L"Could not load in GPU [%d] Paint layer %s", mID, layer->GetFullName()->GetS());
                    return false;
                }
                break;
            case Layer::Type::Picture:
                if (iEnvFlagEnabled("IMM_UNITY_SKIP_GPU_LOAD_PICTURE"))
                {
                    break;
                }
                if (!layerRenderPicture->LoadInGPU(renderer, nullptr, log, layer))
                {
                    log->Printf(LT_ERROR, L"Could not load in GPU [%d] Picture layer %s", mID, layer->GetFullName()->GetS());
                    return false;
                }
                break;
            case Layer::Type::Model:
                if (iEnvFlagEnabled("IMM_UNITY_SKIP_GPU_LOAD_MODEL"))
                {
                    break;
                }
                if (!layerRenderModel->LoadInGPU(renderer, nullptr, log, layer))
                {
                    log->Printf(LT_ERROR, L"Could not load in GPU [%d] Model layer %s", mID, layer->GetFullName()->GetS());
                    return false;
                }
                break;
            default:
                break;
            }
            return true;
        };
        if (!mSequence.Recurse(loadInGPU, false, false, false, false))
        {
            log->Printf(LT_ERROR, L"Error loading in GPU [%d]...", mID);
            return false;
        }

        std::chrono::steady_clock::time_point timeEnd = std::chrono::steady_clock::now();

        const int ms = static_cast<int>(std::chrono::duration_cast<std::chrono::milliseconds>(timeEnd - timeStart).count());
        log->Printf(LT_MESSAGE, L"Loaded in GPU [%d]! (%d ms)", mID, ms);

        return true;
    }

    bool Document::iUnloadGPU(LayerRendererPaint *layerPaintRender,
        LayerRendererPicture *layerRenderPicture,
        LayerRendererModel *layerRenderModel,
        piRenderer* renderer, piLog *log)
    {
        std::chrono::steady_clock::time_point timeStart = std::chrono::steady_clock::now();

        log->Printf(LT_MESSAGE, L"Unloading GPU [%d]...", mID);

        auto unloadInGPU = [this, renderer, log, layerPaintRender, layerRenderPicture, layerRenderModel ](Layer* layer, int level, int child, bool instance) -> bool {
            const Layer::Type layerType = layer->GetType();
            switch (layerType)
            {
            case Layer::Type::Paint:
                if (!layerPaintRender->UnloadInGPU(renderer, nullptr, log, layer)) return false;
                break;
            case Layer::Type::Picture:
                if (!layerRenderPicture->UnloadInGPU(renderer, nullptr, log, layer)) return false;
                break;
            case Layer::Type::Model:
                if (!layerRenderModel->UnloadInGPU(renderer, nullptr, log, layer)) return false;
                break;
            default:
                break;
            }
            return true;
        };
        for (auto & saved : mRetainedPaint)
            for (auto * member : saved.layers)
                if (!unloadInGPU(member, 0, 0, false)) return false;
        if (!mSequence.Recurse(unloadInGPU, false, false, false, false))
        {
            log->Printf(LT_ERROR, L"Error unloading in GPU [%d]...", mID);
            return false;
        }



        std::chrono::steady_clock::time_point timeEnd = std::chrono::steady_clock::now();

        log->Printf(LT_MESSAGE, L"Unloaded in GPU [%d]! (%d ms)", mID, static_cast<int>(std::chrono::duration_cast<std::chrono::milliseconds>(timeEnd - timeStart).count()));

        return true;
    }

    int Document::GetChapterCount(void) const
    {
        return static_cast<int>(mPlayerManager.GetChapterCount());
    }

    int Document::GetCurrentChapter(void) const
    {
        return static_cast<int>(mPlayerManager.GetCurrentChapter());
    }

	bool Document::GetHasPlays(void) const
	{
		return mPlayerManager.GetHasPlays();
	}

    bool Document::GetHasAudio(void)
    {
        return mHasAudio;
    }

    void Document::CancelLoading(void)
    {
        StopLoadingAsync(&mSequence);
    }

    float Document::GetVolume(void) const
    {
        return mMasterVolume;
    }

    void Document::SetVolume( float volume, piLog *log )
    {
        // clamp01
        if (volume > 1.0f) volume = 1.0f;
        if (volume < 0.0f) volume = 0.0f;

        mMasterVolume = volume;
    }

    bound3d Document::GetBBox(void) const
    {
        bound3d bbox = mSequence.GetRoot()->GetBBox();
        bbox = btransform(bbox, GetDocumentToWorld());
        return bbox;
    }

    void Document::UnloadCPU(LayerRendererPaint * layerRendererPaint, LayerRendererPicture * layerRendererPicture,
        LayerRendererModel * layerRendererModel, piLog * log)
    {
        iUnloadCPU(log, layerRendererPaint, layerRendererPicture, layerRendererModel);
    }

    void Document::SetCommandId(int id)
    {
        mCmdID = id;
    }

    int Document::GetCommandId(void)
    {
        return mCmdID;
    }
}
