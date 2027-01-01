#pragma once

#include <vector>

#include "../renderLayer.h"
#include "libImmImporter/src/document/layerPaint/element.h"

namespace ImmPlayer
{
    struct StrokeColorEdit
    {
        uint32_t strokeIndex;
        std::vector<float> rgba;
    };
	class LayerRendererPaint : public LayerRenderer
	{
	public:
#if defined(ANDROID)
        void SetEditorViewFade(bool enabled) { mEditorViewFade = enabled; }
    protected:
        bool mEditorViewFade = false;
    public:
#endif
		LayerRendererPaint() = default;

		virtual ~LayerRendererPaint() = default;

		virtual bool Init(ImmCore::piRenderer *renderer, ImmCore::piLog *log, ImmImporter::Drawing::ColorSpace colorSpace, bool frontIsCCW) override = 0;

		virtual void Deinit(ImmCore::piRenderer *renderer, ImmCore::piLog *log) override = 0;

		virtual bool LoadInCPU(ImmCore::piLog *log, ImmImporter::Layer *la) override = 0;

		virtual void UnloadInCPU(ImmCore::piLog *log, ImmImporter::Layer *la) override = 0;

		virtual bool
		LoadInGPU(ImmCore::piRenderer *renderer, ImmCore::piSoundEngine *sound, ImmCore::piLog *log, ImmImporter::Layer *la) override = 0;

        virtual bool IsLoadedInGPU(ImmImporter::Layer* la) = 0;

		virtual bool
		UnloadInGPU(ImmCore::piRenderer *renderer, ImmCore::piSoundEngine *sound, ImmCore::piLog *log, ImmImporter::Layer *la) override = 0;

        // A null keep releases every drawing in a hidden or retiring layer.
        virtual void UnloadDrawingsExcept(ImmCore::piRenderer* renderer, ImmCore::piLog* log,
                                          ImmImporter::Layer* layer, const ImmImporter::Drawing* keep) = 0;

		virtual void GlobalWork(ImmCore::piRenderer *renderer, ImmCore::piSoundEngine *sound, ImmCore::piLog *log, ImmImporter::Layer *la,
								float masterVolume) override = 0;

		// Live editing replacement lifecycle. CPU and GPU preparation allocate a separate
		// renderer slot. PresentDrawingReplacement swaps geometry and slot identity together;
		// on success the renderer owns replacement, which then contains the retired geometry.
		virtual bool PrepareDrawingReplacementInCPU(ImmImporter::Drawing * replacement,
			uint64_t * tokenOut, ImmCore::piLog * log)
		{
			(void)replacement; (void)tokenOut; (void)log;
			return false;
		}

		virtual bool PrepareDrawingReplacementInGPU(ImmCore::piRenderer * renderer,
			uint64_t token, ImmCore::piLog * log)
		{
			(void)renderer; (void)token; (void)log;
			return false;
		}

        struct DrawingUpdate
        {
            ImmImporter::Drawing * active = nullptr;
            ImmImporter::Drawing * replacement = nullptr;
            uint64_t token = 0;
        };
        virtual bool PresentDrawingBatch(const DrawingUpdate *, uint32_t, uint64_t, ImmCore::piLog *)
        {
            return false;
        }
		virtual bool PresentDrawingReplacement(ImmImporter::Drawing * active,
			ImmImporter::Drawing * replacement, uint64_t token, uint64_t revision,
			ImmCore::piLog * log)
		{
			(void)active; (void)replacement; (void)token; (void)revision; (void)log;
			return false;
		}

        virtual bool PresentStrokeColors(ImmCore::piRenderer *renderer, ImmImporter::Drawing *drawing,
            const std::vector<StrokeColorEdit> &edits, uint64_t revision, ImmCore::piLog *log)
        {
            (void)renderer; (void)drawing; (void)edits; (void)revision; (void)log;
            return false;
        }

		virtual bool PresentDrawingCreation(ImmImporter::Drawing * created,
			ImmImporter::Drawing * prepared, uint64_t token, uint64_t revision,
			ImmCore::piLog * log)
		{
			(void)created; (void)prepared; (void)token; (void)revision; (void)log;
			return false;
		}

        // Preflight the complete batch again on the GPU publication thread before
        // detaching model ownership. Success reserves all retirement entries.
        virtual bool PrepareDrawingsDeletion(ImmImporter::Drawing * const * drawings,
            uint32_t count, ImmCore::piLog * log)
        {
            (void)drawings; (void)count; (void)log;
            return false;
        }

		virtual bool PrepareDrawingDeletion(ImmImporter::Drawing * active,
			ImmCore::piLog * log)
		{
			(void)active; (void)log;
			return false;
		}

		virtual void PresentDrawingDeletion(ImmImporter::Drawing * removed,
			ImmCore::piLog * log)
		{
			(void)removed; (void)log;
		}

		virtual void CancelDrawingReplacement(ImmCore::piRenderer * renderer,
			uint64_t token, ImmCore::piLog * log)
		{
			(void)renderer; (void)token; (void)log;
		}

		virtual void AdvanceDrawingRetirement(ImmCore::piRenderer * renderer, ImmCore::piLog * log)
		{
			(void)renderer; (void)log;
		}

		virtual void PrepareForDisplay(StereoMode stereoMode) override = 0;

		virtual void
		DisplayPreRender(ImmCore::piRenderer *renderer, ImmCore::piSoundEngine *sound, ImmCore::piLog *log, ImmImporter::Layer *la,
						 const ImmCore::frustum3 &frus, const ImmCore::trans3d &layerToViewer,
						 float opacity) override = 0;

		virtual void
		DisplayRender(ImmCore::piRenderer *renderer, ImmCore::piLog *log, ImmCore::piBuffer layerStateShaderConstans,
					  int capDelta) override = 0;

		virtual const DrawCallInfo &GetDrawCallInfo () override = 0;

		// for loading data
		static constexpr int kNumChunkTypes = static_cast<int>(ImmImporter::Element::BrushSectionType::Count);
	};
}
