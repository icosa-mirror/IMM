#pragma once

#include <vector>
#include <memory>

#include "libImmCore/src/libBasics/piString.h"
#include "libImmCore/src/libBasics/piTArray.h"

#include "element.h"
#include "strokeQuery.h"
#include "drawing.h"

// 0: 36 bytes (PC/Windows)
// 1: 28 bytes (Quest/Android). Timed and directional buffers expand only at upload.
#if defined(ANDROID)
#define ST_VERTEX_FORMAT 1
#else
#define ST_VERTEX_FORMAT 0 // set 1 to debug Android issues on Windows
#endif

using namespace ImmCore;

namespace ImmImporter
{
	class DrawingStatic : public Drawing
	{
	public:
		DrawingStatic() = default;
		~DrawingStatic() override = default;

		bool Init(uint32_t numElements) override;
		void Deinit(void) override;

		bool  StartAdding(float biggestStroke) override; // for the deserializer
        bool UsePlaybackBoundaries(uint32_t strokeCount);
		bool  Add(const Element * ele, ColorSpace colorSpace, bool flipped) override;
		void  StopAdding(void) override;

		// Live editing: rebuild this drawing's vertices, indices and chunks from new element
		// data. The previous geometry is dropped and the new elements go through the same
		// builder the importer uses, so the result is what an import of the same points would
		// have produced. The caller keeps ownership of the elements.
		bool  ReplaceGeometry(const Element * elements, int numElements, ColorSpace colorSpace, bool flipped, float biggestStroke) override;
		bool  SwapGeometry(Drawing * replacement) override;

        // Build a replacement in a freshly initialized staging drawing. Reuse packed
        // geometry from source and tessellate the appended stroke only.
        bool PrepareStrokeAppend(const DrawingStatic &source, const Element &stroke,
            ColorSpace colorSpace, bool flipped, float biggestStroke);
        struct StrokeGeometry
        {
            ImmImporter::Element::BrushSectionType mBrush = ImmImporter::Element::BrushSectionType::Point;
            ImmImporter::Element::VisibilityType mVisibility = ImmImporter::Element::VisibilityType::Always;
            std::vector<ImmImporter::Element::PointSource> mPoints;
            uint32_t mStrokeIndex = 0;
            // Opaque authoring identity, independent of drawing order and packed geometry.
            uint32_t mSourceId = 0;
            // Used by source-backed edits to find the drawing scale without
            // measuring every unchanged point again. Never part of GPU data.
            float mSourceExtent = 0.0f;
        };

        // Only documents loaded for editing keep decoded points. Unchanged strokes
        // share storage while the renderer prepares a replacement drawing.
        using Sources = std::vector<std::shared_ptr<StrokeGeometry>>;
        std::unique_ptr<Sources> mSources;

        // Increasing indices refer to the final drawing for insertion, the source for erasure.
        bool PrepareStrokeSectionEdit(const DrawingStatic &source, const std::vector<StrokeGeometry> &inserted,
            const std::vector<uint32_t> &removed, Element &scratch, ColorSpace colorSpace, bool flipped, float biggestStroke);

        // Same topology only. Repack edited strokes, preserving the existing indices and chunk layout.
        bool PrepareStrokeReplacements(const DrawingStatic &source, const std::vector<StrokeGeometry> &edits,
            Element &scratch, ColorSpace colorSpace, bool flipped);
        bool PrepareAppendedStrokeRemoval(const DrawingStatic &source, uint32_t strokeIndex);

		void     SetGpuId(int id) override;
		int      GetGpuId(void) const override;

        void  SetLoaded(bool loaded) override;
        bool  GetLoaded(void) const override;

        void  SetFileOffset(uint64_t offset) override;
        uint64_t GetFileOffset(void) const override;

        // GPU vertex format
#if ST_VERTEX_FORMAT == 1
		typedef struct
		{
			vec3      mPos;    // 12  ----> can be 6 bytes is we use "half[3]". chunk data then should have bbox corner
			uint32_t  mWidInfo;//  2 bytes width, 1 byte info, 1 byte unused
			uint8_t   mCol[3]; //  3
			uint8_t   mAlp;    //  1
			uint32_t  mAxU;    //  4
			uint32_t  mAxV;    //  4
		}MyVertexFormat;

        struct TimedVertex
        {
            MyVertexFormat vertex;
            float time;
        };
        static_assert(sizeof(TimedVertex) == 32, "Draw In shader requires a 32-byte stride");
        bool PackDrawIn(uint32_t brush, const MyVertexFormat *points, uint32_t count, TimedVertex *out) const;
#endif
        // Desktop layout, also used for directional editor uploads on Android.
		typedef struct
		{
			vec3     mPos;    // 12  ----> can be 6 bytes is we use "half[3]". chunk data then should have bbox corner
			uint32_t mWid;    //  4  ----> 2 bytes are unused!
			uint8_t  mCol[3]; //  3
			uint8_t  mAlp;    //  1
			uint8_t  mDir[3]; //  3
			uint8_t  mInfo;   //  1
			uint32_t mAxU;    //  4
			uint32_t mAxV;    //  4
			float    mTim;    //  4   ----> not needed, we can recover time from the chunk data and vertex id!
        } FullVertex;
        static_assert(sizeof(FullVertex) == 36, "Directional shader requires a 36-byte stride");
#if ST_VERTEX_FORMAT == 1
        uint32_t DirectionalBrushMask() const;
        bool PackDirectional(uint32_t brush, const MyVertexFormat *points, uint32_t count, FullVertex *out) const;
#else
        using MyVertexFormat = FullVertex;
#endif
        static_assert(sizeof(MyVertexFormat) == (ST_VERTEX_FORMAT == 1 ? 28 : 36),
            "Static paint vertex stride must match shader storage layout");
		struct Geometry
		{
            struct IndexRange { uint32_t begin, end, polygons; bool chunkStart; };
            struct GripMask { std::vector<IndexRange> hidden[5]; };
            // Presentation only. The render thread takes one immutable snapshot per drawing.
            std::shared_ptr<const GripMask> gripMask;
			struct Chunk
			{
				uint32_t      mNumVertices;
				uint32_t      mNumIndices;
				uint32_t      mNumPolygons;
                bound3        mBBox;
				uint32_t      mType;
				uint32_t      mVertexOffset;
				uint32_t      mPointsOffset;
				uint32_t      mIndexOffset;
				uint64_t      mChunkIndex;
                float         mBiggestStroke;
			};

			struct Data
			{
				piTArray<MyVertexFormat> mPoints;
				piTArray<uint16_t>       mIndices;
				piTArray<Chunk>          mChunks;
			}mBuffers[5];

			uint32_t mNumStrokes;
            float    mBiggestStroke;
		};


		const bound3& GetBBox(void) const override;
		const uint32_t GetNumStrokes(void) const override;
		const uint32_t GetNumGeometryChunks(uint32_t type) const override;
		const Geometry::Chunk * GetGeometryChunk(uint32_t id, uint32_t type) const;
		const Geometry *GetGeometry(void) const { return &mGeometry; }
        int QueryStrokes(const ImmStrokeQueryV1 &query, float drawTime, int32_t layer, uint64_t handle,
            ImmStrokeHitV1 *hits, uint32_t capacity, ImmStrokeQueryStatsV1 &stats);
        struct StrokeRange
        {
            uint32_t brush, start, count;
            ColorSpace colorSpace;
            bound3 bounds;
            uint32_t polygons;
            bool flipped;
            bool chunkStart = false;
            uint32_t indexOffset = 0;
        };
        bool SetGripMask(const uint32_t * strokes, uint32_t count);
        const StrokeRange *GetStrokeRange(uint32_t index) const;
        uint64_t GetStrokeStorageBytes() const;
        static void SetVertexColor(MyVertexFormat &vertex, const vec3 &rgb, uint8_t alpha, ColorSpace colorSpace);
        void PublishStrokeColors(const StrokeRange &range, const MyVertexFormat *vertices);

    private:
        bool iRecordStroke(const StrokeRange &stroke);
        bool iAddStroke(StrokeRange stroke, const Element *element, const MyVertexFormat *packed);
		void iAppendChunk(const uint32_t vbase, const uint32_t ibase, const uint32_t pbase, const uint32_t numPoints, uint32_t numIndices, uint32_t numPolygons, const ImmCore::bound3 & bbox, const uint32_t type, const float biggestStroke) override;

	private:
        bound3   mBBox;
		int      mGpuId;
		Geometry mGeometry;
        // IMM encodes a 16-bit point count per stroke. Keep the boundaries
        // immutable for render uploads even after a query builds the edit cache.
        struct StrokeBoundary
        {
            uint16_t count;
            uint8_t brush;
            uint8_t gamma : 1;
            uint8_t flipped : 1;
            uint8_t chunkStart : 1;
        };
        static_assert(sizeof(StrokeBoundary) == 4, "Playback stroke boundary size");
        std::unique_ptr<StrokeBoundary[]> mBoundaries;
        uint32_t mBoundaryCapacity = 0;
        mutable std::vector<StrokeRange> mStrokeRanges;
        bool EnsureStrokeRanges() const;
        // Heap order, leaves span [count*i/leaves, count*(i+1)/leaves).
        struct StrokeTree
        {
            std::vector<bound3> boxes;
            std::vector<uint32_t> order, leafOf;
            uint32_t leaves = 0;
            uint32_t refits = 0;
            uint64_t StorageBytes() const
            {
                return uint64_t(order.capacity() + leafOf.capacity()) * sizeof(uint32_t) +
                    uint64_t(boxes.capacity()) * sizeof(ImmCore::bound3);
            }
            void Fit(const std::vector<StrokeRange> &ranges, uint32_t node);
            void Build(const std::vector<StrokeRange> &ranges, uint32_t node, uint32_t first, uint32_t end);
        } mStrokeTree;
        void UpdateStrokeTree(const DrawingStatic &next);
        struct AppendCheckpoint
        {
            int brush = -1;
            uint64_t points = 0, indices = 0, chunks = 0;
            uint16_t lastIndex = 0;
            Geometry::Chunk lastChunk{};
            bound3 bounds = bound3(1e20f);
        };
        // Recent append checkpoints contain only bounds and the affected strip metadata.
        static constexpr size_t kMaxAppendUndoDepth = 16;
        std::vector<AppendCheckpoint> mAppendHistory;

	private:
		struct Builder
		{
            uint32_t mPointsBase;
            uint32_t mVerticesBase;
            uint32_t mIndexBase;

            uint32_t mNumPoints;
            uint32_t mNumVertices;
			uint32_t mNumIndices;
			uint32_t mNumPolygons;
            ImmCore::bound3 lbox;
		}mBuilders[5];

        uint64_t mFileOffset;
        bool mLoaded;
	};
}
