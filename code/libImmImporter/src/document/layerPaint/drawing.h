#pragma once

#include "element.h"

namespace ImmImporter
{
	class Drawing
	{
    public:
        // Zero for live replacements. Nonzero permits byte-preserving save.
        uint64_t mSourceBytes = 0;
        enum class ColorSpace : int
        {
            Linear = 0,
            Gamma = 1
        };

        enum PaintRenderingTechnique : int
        {
            Static = 0,
            Pretessellated = 1,
        };

	public:
		Drawing() = default;
		virtual ~Drawing() = default;

		virtual bool Init(uint32_t numElements) = 0;
		virtual void Deinit(void) = 0;

		virtual bool  StartAdding(float biggestStroke) = 0; // for the deserializer
		virtual bool  Add(const Element * ele, ColorSpace colorSpace, bool flipped) = 0;
		virtual void  StopAdding(void) = 0;

		virtual void  SetGpuId(int id) = 0;
		virtual int   GetGpuId(void) const = 0;

		void SetAuthoringRevision(uint64_t revision) { mAuthoringRevision = revision; }
		uint64_t GetAuthoringRevision(void) const { return mAuthoringRevision; }

        virtual void  SetLoaded(bool loaded) = 0;
        virtual bool  GetLoaded(void) const = 0;

        virtual void     SetFileOffset(uint64_t offset) = 0;
        virtual uint64_t GetFileOffset(void) const = 0;

		virtual const bound3& GetBBox(void) const = 0;
		virtual const uint32_t GetNumStrokes(void) const = 0;
		virtual const uint32_t GetNumGeometryChunks(uint32_t type) const = 0;

		// Live editing: rebuild this drawing's geometry from new elements. The default is to
		// refuse, so representations that cannot be rebuilt in place (pretessellated) report
		// failure instead of silently doing nothing.
		virtual bool ReplaceGeometry(const Element * elements, int numElements, ColorSpace colorSpace, bool flipped, float biggestStroke)
		{
			(void)elements; (void)numElements; (void)colorSpace; (void)flipped; (void)biggestStroke;
			return false;
		}

        // Atomically exchange renderer-independent geometry storage with a compatible
        // replacement drawing. Renderer slot identity is deliberately handled separately.
        virtual bool SwapGeometry(Drawing * replacement)
        {
            (void)replacement;
            return false;
        }

	protected:
		uint64_t mAuthoringRevision = 0;
		virtual void iAppendChunk(const uint32_t vbase, const uint32_t ibase, const uint32_t pbase, const uint32_t numPoints, uint32_t numIndices, uint32_t numPolygons, const bound3 & bbox, const uint32_t type, float biggestStroke) = 0;
	};
}
