#pragma once

#include "libImmCore/src/libBasics/piVecTypes.h"
#include "libImmCore/src/libBasics/piTick.h"
#include "libImmCore/src/libBasics/piArray.h"
#include "libImmCore/src/libBasics/piString.h"
#include "libImmCore/src/libBasics/piLog.h"

#include "layerPaint/element.h"
#include "layerPaint/drawing.h"

#include "layerPaint.h"

#include "layerPaint/drawingStatic.h"

#include <vector>
#include <memory>

namespace ImmImporter
{

	class LayerPaintStatic : public LayerPaint
	{
	public:
		LayerPaintStatic() = default;
		~LayerPaintStatic() override = default;

		bool Init(int numDrawings, int numFrames, int maxRepeatCount, uint32_t frameRate, unsigned int version) override;
		void Deinit(void) override;

		// rendering controlls. Return proper data based on mCurrentFrame
		const ImmCore::bound3& GetBBox(void) const override;
		const bool HasBBox(void) const override;
		const Drawing * GetCurrentDrawing(void) const override;
        bool GetPlaying(void) const override;

		// playback controlls
		void SetTime(ImmCore::piTick time) override; // sets current time during playback
        void SelectFrameAtTime(ImmCore::piTick time) noexcept;
        // Retains intent even with zero/one frame. No frame-table edit starts
        // keyless paint; playback is still driven by the existing visibility keys.
		void SetPlaying(bool playing) override;
        void SetOffset(uint32_t offsetFrames) override;
        void SetMaxRepeatCount(uint32_t count) override;
        void SetEvaluatedMaxRepeatCount(uint32_t count) override;
        struct PlaybackState
        {
            ImmCore::piTick mTime = ImmCore::piTick(0);
            bool mIsPlaying = false;
            uint32_t mEvaluatedMaxRepeatCount = 1;
            uint32_t mOffset = 0; // Transient frame offset, not authored Offset-key ticks.
        };
        PlaybackState CapturePlaybackState() const;
        // Reselects retained time against the CURRENT canonical frame table.
        // Does not restore tables, drawings, frame rate or canonical repeat count.
        void RestorePlaybackState(const PlaybackState & state);


		// for deserializing... (ugly!)
		unsigned int GetNumDrawings(void) const override;
		unsigned int GetNumFrames(void) const override;
		uint32_t *   GetFrameBuffer(void) override;
        unsigned int GetVersion(void) const override;
        unsigned int GetMaxRepeatCount(void) const override;
        unsigned int GetFrameRate(void) const override;
        void SetFrameRate(uint32_t fps) { mFrameRate = fps; }

        // for deserializing... (ugly!)
        Drawing * NewDrawing(void) override;
		// for gpu unloading... (ugly!)
		Drawing * GetDrawing(int drawing) const override;

		// Live editing: append a drawing. Existing drawings keep their indices, so frame
		// mappings pointing at them stay valid.
		Drawing * AddDrawing(void) override;
		bool RemoveLastDrawing(Drawing * expected) override;
		Drawing * ExtractDrawing(uint32_t drawingIndex) override;
        // Detached subtree only: caller already owns a complete drawing pointer list
        // and has reserved renderer retirement. Does not deinitialize any drawing.
        void ReleaseDrawingsForRetirement(void) noexcept;

        struct PreparedFrameTable
        {
            std::vector<uint32_t> mFrames;
        };
        // Indices are private drawing indices, resolved from handles by the
        // authoring caller. resultingDrawingCount may include one pending append.
        static std::unique_ptr<PreparedFrameTable> PrepareFrameTable(
            std::vector<uint32_t> indices, uint32_t resultingDrawingCount);
        // Swaps ownership without allocating. On success table owns the previous
        // frames and can be swapped back before any drawing compaction.
        bool PublishFrameTable(PreparedFrameTable & table) noexcept;


	private:
		// static data
		// Drawings are individually allocated so appending a live-authored drawing cannot move
		// existing objects that are referenced by the player and renderer.
		std::vector<std::unique_ptr<DrawingStatic>> mDrawings;
		std::vector<uint32_t> mFrames;
		uint32_t mFrameRate;	 // in FPS
		uint32_t mMaxRepeatCount; // 0 repeats forever
        uint32_t mVersion;

		// playback state
		bool mIsPlaying;		
        uint32_t mEvaluatedMaxRepeatCount;
        ImmCore::piTick mTime;	
        uint32_t mOffset;        // start offset in frames
		uint32_t mCurrentFrame; // derived from mCurrentTime, and always in synch

        void iSelectFrame(void) noexcept;

	};

}
