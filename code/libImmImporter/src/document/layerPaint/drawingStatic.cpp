#include <new>
#include <utility>

#include "libImmCore/src/libBasics/piDebug.h"
#include "libImmCore/src/libBasics/piFile.h"
#include "libImmCore/src/libBasics/piStr.h"
#include "libImmCore/src/libBasics/piColor.h"
#include "libImmCore/src/libCompression/basic/piQuantize.h"

#include "drawingStatic.h"
#include <algorithm>
#include <new>

using namespace ImmCore;

namespace ImmImporter
{
    static constexpr int kNumBrushTypes = static_cast<int>(Element::BrushSectionType::Count);
    static constexpr int kMaxVertsPerBatch = 65536;
    static const int sectionsLUT[kNumBrushTypes] = { 2, 2, 7, 7, 4 };

    static inline uint32_t buildGeometry_GetIndices(int numPoints, const Element::BrushSectionType brushID)
    {
        if (brushID == Element::BrushSectionType::Point)
        {
            return numPoints * 2 + 2;
        }
        else if (brushID == Element::BrushSectionType::Segment)
        {
            return numPoints * 2 + 2;
        }
        else
        {
            return sectionsLUT[static_cast<int>(brushID)] * (numPoints * 2 + 2);
        }
    }

    static uint32_t encodeUnitVector(const vec3 & n)
    {
        vec2 xy = n.xy() / (fabsf(n.x) + fabsf(n.y) + fabsf(n.z));
        if( n.z<0.0f ) xy =(1.0f - abs(xy.yx()))*sign(xy.xy());
        xy = round( (1.0f+xy.xy())*32767.5f );
        uint32_t x = clamp(uint32_t(xy.x),0,65535);
        uint32_t y = clamp(uint32_t(xy.y),0,65535);
        return (x) | (y<<16);
    }

    static vec3 iConvert( const  vec3 & col )
    {
       // iq-TODO: create a 3rd color space, ColorSpace::SRGB, and use that in the Android host
       // so we don't have to harcode OS-dependent stuff here
       #if defined(ANDROID)
       return linear2srgb(col);
       #else
       return pow(col, 0.4545f);
       #endif
    }

    void DrawingStatic::SetVertexColor(MyVertexFormat &vertex, const vec3 &rgb, uint8_t alpha, ColorSpace colorSpace)
    {
        const vec3 col = colorSpace == ColorSpace::Gamma ? iConvert(rgb) : sqrt(rgb);
        vertex.mCol[0] = uint8_t(255.0f * col.x);
        vertex.mCol[1] = uint8_t(255.0f * col.y);
        vertex.mCol[2] = uint8_t(255.0f * col.z);
        vertex.mAlp = alpha;
    }

    bool DrawingStatic::SetGripMask(const uint32_t * strokes, uint32_t count)
    {
        std::shared_ptr<Geometry::GripMask> mask;
        if (count)
        {
            if (!strokes || !EnsureStrokeRanges() || count > mStrokeRanges.size()) return false;
            mask = std::make_shared<Geometry::GripMask>();
            for (uint32_t i = 0; i < count; ++i)
            {
                const auto * stroke = GetStrokeRange(strokes[i]);
                if (!stroke) return false;
                const auto length = buildGeometry_GetIndices(stroke->count, static_cast<Element::BrushSectionType>(stroke->brush));
                mask->hidden[stroke->brush].push_back({stroke->indexOffset, stroke->indexOffset + length,
                    stroke->polygons, stroke->chunkStart});
            }
            for (auto & ranges : mask->hidden)
            {
                std::sort(ranges.begin(), ranges.end(), [](auto a, auto b) { return a.begin < b.begin; });
                size_t kept = 0;
                for (auto range : ranges)
                {
                    if (kept && ranges[kept - 1].end > range.begin) return false;
                    if (kept && !range.chunkStart && ranges[kept - 1].end == range.begin)
                    {
                        ranges[kept - 1].end = range.end;
                        ranges[kept - 1].polygons += range.polygons;
                    }
                    else ranges[kept++] = range;
                }
                ranges.resize(kept);
            }
        }
        std::atomic_store(&mGeometry.gripMask, std::shared_ptr<const Geometry::GripMask>(std::move(mask)));
        return true;
    }

    const DrawingStatic::StrokeRange *DrawingStatic::GetStrokeRange(uint32_t index) const
    {
        if (index >= mGeometry.mNumStrokes || !EnsureStrokeRanges()) return nullptr;
        return index < mStrokeRanges.size() ? &mStrokeRanges[index] : nullptr;
    }

    uint64_t DrawingStatic::GetStrokeStorageBytes() const
    {
        uint64_t bytes = sizeof(StrokeRange) * mStrokeRanges.capacity() + mStrokeTree.StorageBytes();
        bytes += sizeof(StrokeBoundary) * mBoundaryCapacity;
        if (mSources)
        {
            bytes += sizeof(Sources) + sizeof(Sources::value_type) * mSources->capacity();
            for (const auto & source : *mSources)
                if (source) bytes += sizeof(*source) + source->mPoints.capacity() * sizeof(source->mPoints[0]);
        }
        return bytes;
    }

    void DrawingStatic::PublishStrokeColors(const StrokeRange &range, const MyVertexFormat *vertices)
    {
        auto *first = mGeometry.mBuffers[range.brush].mPoints.GetAddress(range.start);
        std::copy_n(vertices, range.count, first);
    }

    static void iPackDirection(DrawingStatic::FullVertex &vertex, const vec3 &dir)
    {
        vertex.mDir[0] = int(127.5f + 127.5f*dir.x);
        vertex.mDir[1] = int(127.5f + 127.5f*dir.y);
        vertex.mDir[2] = int(127.5f + 127.5f*dir.z);
    }

    static void iPackStrokeVertices(DrawingStatic::MyVertexFormat *verts, const Element *ele,
        uint32_t strokeID, Drawing::ColorSpace colorSpace)
    {
        piAssert( verts != nullptr );
        const int numPoints = ele->GetNumPoints();
        const Point *points = ((Element*)ele)->GetPoints();
        const Element::VisibilityType visibleMode = ele->GetVisibleMode();

        // Generate vertices
        for (int j = 0; j < numPoints; j++)
        {
            const Point *p = points + j;

            vec3 tan, bU, bV; ele->ComputeBasis(j, &tan, &bU, &bV);
            vec3 pos = p->mPos;

            if (j == 0 && equal(points[0].mPos, points[1].mPos))
            {
                pos -= 0.0001f*tan;
            }
            else if (j == numPoints-1 && equal(points[numPoints-1].mPos, points[numPoints-2].mPos))
            {
                pos += 0.0001f*tan;
            }

            // add the vertex data
            verts[j].mPos = pos;
            DrawingStatic::SetVertexColor(verts[j], p->mCol, p->mTra, colorSpace);
            verts[j].mAxU = encodeUnitVector(bU);
            verts[j].mAxV = encodeUnitVector(bV);
            piAssert(verts[j].mAxU  != verts[j].mAxV);
#if ST_VERTEX_FORMAT == 1
            verts[j].mWidInfo = (p->mWid << 8u) | ((uint8_t) ((static_cast<uint32_t>(visibleMode) << 7u) + (strokeID & 127u)));
#else
            verts[j].mWid = p->mWid;
            iPackDirection(verts[j], visibleMode == Element::VisibilityType::Always ? vec3(0.0f) : p->mDir);
            verts[j].mInfo = (static_cast<uint32_t>(visibleMode) << 7) + (strokeID & 127);
            verts[j].mTim = p->mTim;
#endif
        }

    }

    static void iBuildStrokeIndices(int vertexBase, uint16_t *index, int numPoints,
        Element::BrushSectionType brushID, int numIndices, bool flipped)
    {
        piAssert(index != nullptr);
        const int sectionNumPoints = sectionsLUT[static_cast<int>(brushID)];
        if (brushID == Element::BrushSectionType::Segment || brushID == Element::BrushSectionType::Point)
        {
            if(numIndices>0) index[-1] = vertexBase + ((flipped) ? 1 : 0);

            int off = vertexBase;
            if (flipped)
            {
                for (int j = 0; j < numPoints; j++)
                {
                    index[2 * j + 1] = off + 0;
                    index[2 * j + 0] = off + 1;
                    off += sectionNumPoints;
                }
                index[2 * numPoints + 0] = index[2 * numPoints - 1];
                index[2 * numPoints + 1] = index[2 * numPoints + 0];
            }
            else
            {
                for (int j = 0; j < numPoints; j++)
                {
                    index[2 * j + 0] = off + 0;
                    index[2 * j + 1] = off + 1;
                    off += sectionNumPoints;
                }
                index[2 * numPoints + 0] = index[2 * numPoints - 1];
                index[2 * numPoints + 1] = index[2 * numPoints + 0];
            }
        }
        else
        {
            int nf = 0;
            for (int k = 0; k < sectionNumPoints; k++)
            {
                const int kp1 = (k + 1) % sectionNumPoints;
                
                if (numIndices>0 || k>0 ) index[nf-1] = vertexBase + ((flipped) ? kp1 : k);

                int off = vertexBase;
                if (flipped)
                {
                    for (int j = 0; j < numPoints; j++)
                    {
                        index[nf + 1] = off + k;
                        index[nf + 0] = off + kp1;
                        nf += 2;
                        off += sectionNumPoints;
                    }
                    index[nf] = index[nf - 1]; nf++;
                    index[nf] = index[nf - 1]; nf++;
                }
                else
                {
                    for (int j = 0; j < numPoints; j++)
                    {
                        index[nf + 0] = off + k;
                        index[nf + 1] = off + kp1;
                        nf += 2;
                        off += sectionNumPoints;
                    }
                    index[nf] = index[nf - 1]; nf++;
                    index[nf] = index[nf - 1]; nf++;
                }
            }
        }
    }

    //----------------------------------------------------------

    bool DrawingStatic::Init(uint32_t numElements)
    {
        mGpuId = -1;
        mGeometry.mNumStrokes = 0;
        mLoaded = false;

        for (int i = 0; i < kNumBrushTypes; i++)
        {
            if (!mGeometry.mBuffers[i].mPoints.Init(32, false) ||
                !mGeometry.mBuffers[i].mIndices.Init(32, false) ||
                !mGeometry.mBuffers[i].mChunks.Init(4, false))
            {
                Deinit();
                return false;
            }
        }
        return true;
    }

    void DrawingStatic::Deinit(void)
    {
        for (int i = 0; i < kNumBrushTypes; i++)
        {
            if (mGeometry.mBuffers[i].mChunks.IsInitialized()) mGeometry.mBuffers[i].mChunks.End();
            if (mGeometry.mBuffers[i].mPoints.IsInitialized()) mGeometry.mBuffers[i].mPoints.End();
            if (mGeometry.mBuffers[i].mIndices.IsInitialized()) mGeometry.mBuffers[i].mIndices.End();
        }
    }

    const bound3& DrawingStatic::GetBBox(void) const
    {
        return mBBox;
    }

    void DrawingStatic::iAppendChunk(const uint32_t vbase, const uint32_t ibase, const uint32_t pbase, const uint32_t numPointsv, uint32_t numIndices, uint32_t numPolygons, const bound3 & bbox, const uint32_t type, const float biggestStroke)
    {
        Geometry::Chunk *chunk = mGeometry.mBuffers[type].mChunks.Alloc(1, true);
        piAssert(chunk != nullptr);
        chunk->mNumVertices = numPointsv;
        chunk->mNumIndices = numIndices;
        chunk->mNumPolygons = numPolygons;
        chunk->mBBox = bbox;
        chunk->mType = type;
        chunk->mVertexOffset = vbase;
        chunk->mIndexOffset = ibase;
        chunk->mPointsOffset = pbase;
        chunk->mChunkIndex = mGeometry.mBuffers[type].mChunks.GetLength() - 1;
        chunk->mBiggestStroke = biggestStroke;
    }

    bool DrawingStatic::StartAdding(float biggestStroke)
    {
        mStrokeTree = {};
        mStrokeRanges.clear();
        mBoundaries.reset();
        mBoundaryCapacity = 0;
        mSources.reset();
        mAppendHistory.clear();
        mGeometry.mBiggestStroke = biggestStroke;
        mBBox = bound3(1e20f);
        for (int i = 0; i < kNumBrushTypes; i++)
        {
            Builder *builder = mBuilders + i;
            builder->mPointsBase = 0;
            builder->mVerticesBase = 0;
            builder->mIndexBase = 0;
            builder->mNumPoints = 0;
            builder->mNumVertices = 0;
            builder->mNumIndices = 0;
            builder->mNumPolygons = 0;
            builder->lbox = bound3(1e20f);
        }

        mGeometry.mNumStrokes = 0;

        return true;
    }

    
    static void iSetStrokeOrdinal(DrawingStatic::MyVertexFormat *vertices, uint32_t count, uint32_t ordinal)
    {
        for (uint32_t i = 0; i < count; ++i)
        {
#if ST_VERTEX_FORMAT == 1
            vertices[i].mWidInfo = (vertices[i].mWidInfo & ~127u) | (ordinal & 127u);
#else
            vertices[i].mInfo = (vertices[i].mInfo & ~127u) | (ordinal & 127u);
#endif
        }
    }

    bool DrawingStatic::UsePlaybackBoundaries(uint32_t strokeCount)
    {
        if (mGeometry.mNumStrokes || mBoundaries) return false;
        if (!strokeCount) return true;
        mBoundaries.reset(new (std::nothrow) StrokeBoundary[strokeCount]);
        if (!mBoundaries) return false;
        mBoundaryCapacity = strokeCount;
        return true;
    }

    bool DrawingStatic::EnsureStrokeRanges() const
    {
        if (!mBoundaries || !mStrokeRanges.empty()) return true;
        // A non-retained drawing can still be picked or edited. Recreate
        // offsets and bounds once, in the same order as iAddStroke.
        std::vector<StrokeRange> ranges;
        try { ranges.reserve(mGeometry.mNumStrokes); }
        catch (const std::bad_alloc &) { return false; }
        uint32_t points[kNumBrushTypes] = {}, indices[kNumBrushTypes] = {};
        for (uint32_t i = 0; i < mGeometry.mNumStrokes; ++i)
        {
            const auto &b = mBoundaries[i];
            const auto brush = static_cast<Element::BrushSectionType>(b.brush);
            const uint32_t start = points[b.brush];
            const auto &vertices = mGeometry.mBuffers[b.brush].mPoints;
            if (start + b.count > vertices.GetLength()) return false;
            bound3 bounds(1e20f);
            for (uint32_t j = 0; j < b.count; ++j)
            {
                const auto &v = *vertices.GetAddress(start + j);
#if ST_VERTEX_FORMAT == 1
                const uint32_t width = v.mWidInfo >> 8;
#else
                const uint32_t width = v.mWid;
#endif
                const vec3 radius(piQuantize::ibits15(width) * (1.7f * mGeometry.mBiggestStroke));
                bounds = include(bounds, v.mPos - radius);
                bounds = include(bounds, v.mPos + radius);
            }
            ranges.push_back({b.brush, start, b.count, b.gamma ? ColorSpace::Gamma : ColorSpace::Linear,
                              bounds, Element::PolygonCount(brush, b.count), bool(b.flipped),
                              bool(b.chunkStart), indices[b.brush]});
            points[b.brush] += b.count;
            indices[b.brush] += buildGeometry_GetIndices(b.count, brush);
        }
        mStrokeRanges.swap(ranges);
        return true;
    }

    bool DrawingStatic::iRecordStroke(const StrokeRange &stroke)
    {
        if (mBoundaries)
        {
            if (mGeometry.mNumStrokes >= mBoundaryCapacity || stroke.count > UINT16_MAX) return false;
            mBoundaries[mGeometry.mNumStrokes] = {uint16_t(stroke.count), uint8_t(stroke.brush),
                stroke.colorSpace == ColorSpace::Gamma, stroke.flipped, stroke.chunkStart};
        }
        else
        {
            try { mStrokeRanges.push_back(stroke); }
            catch (const std::bad_alloc &) { return false; }
        }
        mBBox = mGeometry.mNumStrokes == 0 ? stroke.bounds : include(mBBox, stroke.bounds);
        ++mGeometry.mNumStrokes;
        return true;
    }

    bool DrawingStatic::Add(const Element *ele, ColorSpace colorSpace, bool flipped)
    {
        const StrokeRange stroke{static_cast<uint32_t>(ele->GetBrush()), 0,
            static_cast<uint32_t>(ele->GetNumPoints()), colorSpace, ele->GetBBox(),
            static_cast<uint32_t>(ele->GetNumPolygons()), flipped};
        return iAddStroke(stroke, ele, nullptr);
    }

    bool DrawingStatic::iAddStroke(StrokeRange stroke, const Element *element, const MyVertexFormat *packed)
    {
        const auto brushID = static_cast<Element::BrushSectionType>(stroke.brush);
        const auto brushIDint = stroke.brush;
        const uint32_t numPoints = stroke.count;
        const int sectionNumPoints = sectionsLUT[brushIDint];
        const uint32_t numIndices = buildGeometry_GetIndices(numPoints, brushID);
        const uint32_t numVertices = numPoints * sectionNumPoints;

        Builder *builder = mBuilders + brushIDint;
        Geometry::Data *buf = mGeometry.mBuffers + brushIDint;

        // check if next stroke still fits in the current chunk. If not, create a new one, copy the data, and flush builder
        if (builder->mNumVertices + numVertices > kMaxVertsPerBatch)
        {
            iAppendChunk(builder->mVerticesBase, builder->mIndexBase, builder->mPointsBase, builder->mNumPoints, builder->mNumIndices, builder->mNumPolygons, builder->lbox, brushIDint, mGeometry.mBiggestStroke);

            // reset builder
            builder->mPointsBase   += builder->mNumPoints;
            builder->mVerticesBase += builder->mNumVertices;
            builder->mIndexBase    += builder->mNumIndices;
            builder->mNumPoints   = 0;
            builder->mNumVertices = 0;
            builder->mNumIndices  = 0;
            builder->mNumPolygons = 0;
            builder->lbox = bound3(1e20f);
        }

        stroke.start = static_cast<uint32_t>(buf->mPoints.GetLength());
        stroke.indexOffset = static_cast<uint32_t>(buf->mIndices.GetLength());
        stroke.chunkStart = builder->mNumIndices == 0;
        auto *vertices = buf->mPoints.Alloc(numPoints, true);
        auto *indices = buf->mIndices.Alloc(numIndices, true);
        if (!vertices || !indices)
            return false;
        const uint32_t ordinal = mGeometry.mNumStrokes;
        if (!iRecordStroke(stroke))
            return false;
        if (element)
            iPackStrokeVertices(vertices, element, ordinal, stroke.colorSpace);
        else
        {
            std::memcpy(vertices, packed, numPoints * sizeof(MyVertexFormat));
            iSetStrokeOrdinal(vertices, numPoints, ordinal);
        }
        iBuildStrokeIndices(builder->mNumVertices, indices, numPoints, brushID, builder->mNumIndices, stroke.flipped);
        builder->mNumPoints += numPoints;
        builder->mNumVertices += numVertices;
        builder->mNumIndices += numIndices;
        builder->mNumPolygons += stroke.polygons;
        builder->lbox = include(builder->lbox, stroke.bounds);

        return true;
    }

    void DrawingStatic::StopAdding(/*piLog *log*/)
    {
        for (int i = 0; i < kNumBrushTypes; i++)
        {
            // place last remaning geometry
            Builder *builder = mBuilders + i;
            if (builder->mNumVertices > 0)
            {
                iAppendChunk(builder->mVerticesBase, builder->mIndexBase, builder->mPointsBase, builder->mNumPoints, builder->mNumIndices, builder->mNumPolygons, builder->lbox, i, mGeometry.mBiggestStroke);
                builder->mPointsBase   += builder->mNumPoints;
                builder->mVerticesBase += builder->mNumVertices;
                builder->mIndexBase    += builder->mNumIndices;
            }

            piAssert(mBuilders[i].mPointsBase == mGeometry.mBuffers[i].mPoints.GetLength());
        }

        /*
        for (int i = 0; i < kNumBrushTypes; i++)
        {
            totMemory += mGeometry.mBuffers[i].mIndices.GetLength() * sizeof(uint16_t);
            totMemory += mGeometry.mBuffers[i].mVertices.GetLength() * sizeof(MyVertexFormat);
            totMemory += mGeometry.mBuffers[i].mChunks.GetLength() * sizeof(Geometry::Chunk);
        }
        totStrokes += mGeometry.mNumStrokes;
        log->Printf(LT_MESSAGE, L"%d MB, %d strokes", totMemory >> 20L, totStrokes);
        */
    }

    bool DrawingStatic::ReplaceGeometry(const Element * elements, int numElements, ColorSpace colorSpace, bool flipped, float biggestStroke)
    {
        if (numElements < 0 || (numElements > 0 && elements == nullptr))
            return false;

        // StartAdding/StopAdding append to whatever the buffers already hold, so the previous
        // geometry has to go first. Capacity is kept, the next Add re-grows the lengths.
        for (int i = 0; i < kNumBrushTypes; i++)
        {
            mGeometry.mBuffers[i].mPoints.SetLength(0);
            mGeometry.mBuffers[i].mIndices.SetLength(0);
            mGeometry.mBuffers[i].mChunks.SetLength(0);
        }

        if (numElements == 0)
        {
            return StartAdding(biggestStroke) ? (StopAdding(), true) : false;
        }

        if (!StartAdding(biggestStroke))
            return false;

        for (int i = 0; i < numElements; i++)
        {
            if (!Add(&elements[i], colorSpace, flipped))
                return false;
        }

        StopAdding();
        return true;
    }

    template <typename T>
    static bool iCopyPackedArray(piTArray<T> &destination, const piTArray<T> &input, uint64_t count, uint64_t extra = 0)
    {
        if (!destination.SetMaxLengthNoShrink(count + extra))
            return false;
        if (count != 0)
            destination.CopyToNumNoGrowNoShrink(input.GetAddress(0), count);
        return true;
    }

    bool DrawingStatic::PrepareStrokeAppend(const DrawingStatic &source, const Element &stroke,
        ColorSpace colorSpace, bool flipped, float biggestStroke)
    {
        if (this == &source || mGeometry.mNumStrokes != 0 || source.mGeometry.mNumStrokes == 0 ||
            source.mGeometry.mNumStrokes >= 65536 || biggestStroke != source.mGeometry.mBiggestStroke ||
            !source.EnsureStrokeRanges())
            return false;

        const int brush = static_cast<int>(stroke.GetBrush());
        if (brush <= static_cast<int>(Element::BrushSectionType::Point) ||
            brush >= kNumBrushTypes || stroke.GetNumPoints() < 2 ||
            uint64_t(stroke.GetNumPoints()) * sectionsLUT[brush] > kMaxVertsPerBatch)
            return false;

        uint64_t pointCount = stroke.GetNumPoints();
        for (const auto &buffer : source.mGeometry.mBuffers)
            pointCount += buffer.mPoints.GetLength();
        if (pointCount > 1048576)
            return false;

        StartAdding(biggestStroke);
        try
        {
            mStrokeRanges = source.mStrokeRanges;
            mStrokeRanges.reserve(mStrokeRanges.size() + 1);
            auto first = source.mAppendHistory.begin();
            if (source.mAppendHistory.size() == kMaxAppendUndoDepth) ++first;
            mAppendHistory.assign(first, source.mAppendHistory.end());
            mAppendHistory.emplace_back();
        }
        catch (const std::bad_alloc &) { return false; }

        const auto &oldBrush = source.mGeometry.mBuffers[brush];
        auto &checkpoint = mAppendHistory.back();
        checkpoint.brush = brush;
        checkpoint.points = oldBrush.mPoints.GetLength();
        checkpoint.indices = oldBrush.mIndices.GetLength();
        checkpoint.chunks = oldBrush.mChunks.GetLength();
        checkpoint.bounds = source.mBBox;
        if (checkpoint.indices != 0)
            checkpoint.lastIndex = *oldBrush.mIndices.GetAddress(checkpoint.indices - 1);
        if (checkpoint.chunks != 0)
            checkpoint.lastChunk = *oldBrush.mChunks.GetAddress(checkpoint.chunks - 1);

        for (int i = 0; i < kNumBrushTypes; ++i)
        {
            const auto &input = source.mGeometry.mBuffers[i];
            auto &destination = mGeometry.mBuffers[i];
            const bool affected = i == brush;
            if (!iCopyPackedArray(destination.mPoints, input.mPoints, input.mPoints.GetLength(),
                    affected ? stroke.GetNumPoints() : 0) ||
                !iCopyPackedArray(destination.mIndices, input.mIndices, input.mIndices.GetLength(),
                    affected ? buildGeometry_GetIndices(stroke.GetNumPoints(), stroke.GetBrush()) : 0) ||
                !iCopyPackedArray(destination.mChunks, input.mChunks, input.mChunks.GetLength(), affected ? 1 : 0))
                return false;

            auto &builder = mBuilders[i];
            builder.mPointsBase = static_cast<uint32_t>(input.mPoints.GetLength());
            if (affected && input.mChunks.GetLength() != 0)
            {
                // Reopen the last chunk. Add fixes its strip boundary or closes it again
                // and opens another chunk when the new stroke would exceed the index range.
                const auto &tail = *input.mChunks.GetAddress(input.mChunks.GetLength() - 1);
                destination.mChunks.SetLength(input.mChunks.GetLength() - 1);
                builder.mPointsBase = tail.mPointsOffset;
                builder.mIndexBase = tail.mIndexOffset;
                builder.mVerticesBase = tail.mVertexOffset;
                builder.mNumPoints = tail.mNumVertices;
                builder.mNumVertices = tail.mNumVertices * sectionsLUT[i];
                builder.mNumIndices = tail.mNumIndices;
                builder.mNumPolygons = tail.mNumPolygons;
                builder.lbox = tail.mBBox;
            }
        }

        mBBox = source.mBBox;
        mGeometry.mNumStrokes = source.mGeometry.mNumStrokes;
        if (!Add(&stroke, colorSpace, flipped))
            return false;
        StopAdding();
        return true;
    }

    bool DrawingStatic::PrepareStrokeReplacements(const DrawingStatic &source,
        const std::vector<StrokeGeometry> &edits, Element &scratch, ColorSpace colorSpace, bool flipped)
    {
        const uint32_t count = source.GetNumStrokes();
        if (this == &source || mGeometry.mNumStrokes != 0 || edits.empty() || edits.size() > count ||
            !source.EnsureStrokeRanges() || source.mStrokeRanges.size() != count)
            return false;
        // A selection can span brush types and chunks. Validate the entire batch before staging it.
        for (size_t i = 0; i < edits.size(); ++i)
        {
            const auto &edit = edits[i];
            const auto *range = source.GetStrokeRange(edit.mStrokeIndex);
            if (!range || (i && edits[i - 1].mStrokeIndex >= edit.mStrokeIndex) ||
                range->brush != static_cast<uint32_t>(edit.mBrush) || range->count != edit.mPoints.size() ||
                range->flipped != flipped || range->colorSpace != colorSpace)
                return false;
        }

        StartAdding(source.mGeometry.mBiggestStroke);
        try { mStrokeRanges.reserve(count); }
        catch (const std::bad_alloc &) { return false; }
        for (int type = 0; type < kNumBrushTypes; ++type)
        {
            const auto &old = source.mGeometry.mBuffers[type];
            auto &next = mGeometry.mBuffers[type];
            if (!iCopyPackedArray(next.mPoints, old.mPoints, old.mPoints.GetLength()) ||
                !iCopyPackedArray(next.mIndices, old.mIndices, old.mIndices.GetLength()) ||
                !iCopyPackedArray(next.mChunks, old.mChunks, old.mChunks.GetLength()))
                return false;
        }

        // Recompute bounds from the stored per-stroke bounds so moving a boundary stroke
        // inwards can shrink its chunk. No other stroke's control points are evaluated.
        uint32_t chunks[kNumBrushTypes] = {};
        auto edit = edits.begin();
        for (uint32_t i = 0; i < count; ++i)
        {
            auto range = source.mStrokeRanges[i];
            auto &buffer = mGeometry.mBuffers[range.brush];
            if (edit != edits.end() && edit->mStrokeIndex == i)
            {
                if (!scratch.Set(edit->mPoints.data(), static_cast<int>(range.count), edit->mBrush,
                        edit->mVisibility, mGeometry.mBiggestStroke) ||
                    static_cast<uint32_t>(scratch.GetNumPoints()) != range.count)
                    return false;
                iPackStrokeVertices(buffer.mPoints.GetAddress(range.start), &scratch, i, colorSpace);
                range.bounds = scratch.GetBBox();
                ++edit;
            }
            if (!iRecordStroke(range) || !buffer.mChunks.GetLength())
                return false;
            uint32_t &chunk = chunks[range.brush];
            if (chunk + 1 < buffer.mChunks.GetLength() &&
                buffer.mChunks.GetAddress(chunk + 1)->mPointsOffset == range.start)
                ++chunk;
            auto &part = *buffer.mChunks.GetAddress(chunk);
            part.mBBox = range.start == part.mPointsOffset ? range.bounds : include(part.mBBox, range.bounds);
        }
        return true;
    }

    bool DrawingStatic::PrepareStrokeSectionEdit(const DrawingStatic &source,
        const std::vector<StrokeGeometry> &inserted, const std::vector<uint32_t> &removed,
        Element &scratch, ColorSpace colorSpace, bool flipped, float biggestStroke)
    {
        const uint32_t oldCount = source.GetNumStrokes();
        if (this == &source || mGeometry.mNumStrokes != 0 || !oldCount ||
            (inserted.empty() && removed.empty()) || removed.size() > oldCount ||
            !source.EnsureStrokeRanges() || source.mStrokeRanges.size() != oldCount || biggestStroke != source.mGeometry.mBiggestStroke)
            return false;
        const size_t finalSize = oldCount - removed.size() + inserted.size();
        if (finalSize > 65536)
            return false;

        const auto newCount = static_cast<uint32_t>(finalSize);
        bool affected[kNumBrushTypes]{};
        uint64_t points = 0;
        uint64_t pointCounts[kNumBrushTypes], indexCounts[kNumBrushTypes];
        for (uint32_t type = 0; type < kNumBrushTypes; ++type)
        {
            const auto &buffer = source.mGeometry.mBuffers[type];
            pointCounts[type] = buffer.mPoints.GetLength();
            indexCounts[type] = buffer.mIndices.GetLength();
            points += pointCounts[type];
        }
        for (size_t i = 0; i < removed.size(); ++i)
        {
            const uint32_t index = removed[i];
            if (index >= oldCount || (i && index <= removed[i - 1]))
                return false;
            const auto &stroke = source.mStrokeRanges[index];
            if (stroke.brush <= static_cast<uint32_t>(Element::BrushSectionType::Point) ||
                stroke.brush >= kNumBrushTypes || stroke.count > pointCounts[stroke.brush])
                return false;
            const uint32_t indices = buildGeometry_GetIndices(stroke.count, static_cast<Element::BrushSectionType>(stroke.brush));
            if (indices > indexCounts[stroke.brush])
                return false;
            pointCounts[stroke.brush] -= stroke.count;
            indexCounts[stroke.brush] -= indices;
            affected[stroke.brush] = true;
            points -= stroke.count;
        }
        for (size_t i = 0; i < inserted.size(); ++i)
        {
            const auto &edit = inserted[i];
            const uint32_t brush = static_cast<uint32_t>(edit.mBrush);
            if (edit.mStrokeIndex >= newCount || (i && edit.mStrokeIndex <= inserted[i - 1].mStrokeIndex) ||
                brush <= static_cast<uint32_t>(Element::BrushSectionType::Point) || brush >= kNumBrushTypes ||
                edit.mPoints.size() < 2 || edit.mPoints.size() * sectionsLUT[brush] > kMaxVertsPerBatch)
                return false;
            affected[brush] = true;
            pointCounts[brush] += edit.mPoints.size();
            indexCounts[brush] += buildGeometry_GetIndices(static_cast<int>(edit.mPoints.size()), edit.mBrush);
            points += edit.mPoints.size();
            if (points > 1048576)
                return false;
        }

        // An erase can leave an exposed blank drawing. Keep its packing scale
        // and handle so restoring geometry does not break linked frames.
        if (!StartAdding(biggestStroke)) return false;
        try { mStrokeRanges.reserve(newCount); }
        catch (const std::bad_alloc &) { return false; }

        for (uint32_t type = 0; type < kNumBrushTypes; ++type)
        {
            auto &next = mGeometry.mBuffers[type];
            if (affected[type])
            {
                // Rebuild into the final capacity. Growing these packed buffers stroke by
                // stroke can copy the retained geometry repeatedly during a small erase.
                if (!next.mPoints.SetMaxLengthNoShrink(pointCounts[type]) ||
                    !next.mIndices.SetMaxLengthNoShrink(indexCounts[type]))
                    return false;
                continue;
            }
            const auto &old = source.mGeometry.mBuffers[type];
            if (!iCopyPackedArray(next.mPoints, old.mPoints, old.mPoints.GetLength()) ||
                !iCopyPackedArray(next.mIndices, old.mIndices, old.mIndices.GetLength()) ||
                !iCopyPackedArray(next.mChunks, old.mChunks, old.mChunks.GetLength()))
                return false;
            mBuilders[type].mPointsBase = static_cast<uint32_t>(old.mPoints.GetLength());
        }

        // Removal indices refer to the original order, insertions to the final order.
        // Keep both cursors independent so a join can also move the surviving stroke.
        size_t add = 0, erase = 0;
        uint32_t nextOld = 0;
        for (uint32_t ordinal = 0; ordinal < newCount; ++ordinal)
        {
            if (add < inserted.size() && inserted[add].mStrokeIndex == ordinal)
            {
                const auto &edit = inserted[add++];
                if (!scratch.Set(edit.mPoints.data(), static_cast<int>(edit.mPoints.size()),
                    edit.mBrush, edit.mVisibility, biggestStroke) || !Add(&scratch, colorSpace, flipped))
                    return false;
                continue;
            }

            while (erase < removed.size() && nextOld == removed[erase])
            {
                ++nextOld;
                ++erase;
            }
            if (nextOld >= oldCount)
                return false;
            const uint32_t oldOrdinal = nextOld++;
            const auto &stroke = source.mStrokeRanges[oldOrdinal];
            if (affected[stroke.brush])
            {
                const auto *vertices = source.mGeometry.mBuffers[stroke.brush].mPoints.GetAddress(stroke.start);
                if (!iAddStroke(stroke, nullptr, vertices))
                    return false;
            }
            else
            {
                if (!iRecordStroke(stroke))
                    return false;
                if (ordinal != oldOrdinal)
                {
                    // Packed vertices encode the global stroke ordinal, even in other brush buffers.
                    auto *vertices = mGeometry.mBuffers[stroke.brush].mPoints.GetAddress(stroke.start);
                    iSetStrokeOrdinal(vertices, stroke.count, ordinal);
                }
            }
        }
        StopAdding();
        return true;
    }

    bool DrawingStatic::PrepareAppendedStrokeRemoval(const DrawingStatic &source, uint32_t strokeIndex)
    {
        if (this == &source || mGeometry.mNumStrokes != 0 || source.mGeometry.mNumStrokes < 2 ||
            source.mAppendHistory.empty() || strokeIndex != source.mGeometry.mNumStrokes - 1)
            return false;

        const auto &checkpoint = source.mAppendHistory.back();
        StartAdding(source.mGeometry.mBiggestStroke);
        try
        {
            mStrokeRanges.assign(source.mStrokeRanges.begin(), source.mStrokeRanges.end() - 1);
            mAppendHistory.assign(source.mAppendHistory.begin(), source.mAppendHistory.end() - 1);
        }
        catch (const std::bad_alloc &) { return false; }
        for (int brush = 0; brush < kNumBrushTypes; ++brush)
        {
            const auto &input = source.mGeometry.mBuffers[brush];
            auto &destination = mGeometry.mBuffers[brush];
            const bool affected = brush == checkpoint.brush;
            if (!iCopyPackedArray(destination.mPoints, input.mPoints, affected ? checkpoint.points : input.mPoints.GetLength()) ||
                !iCopyPackedArray(destination.mIndices, input.mIndices, affected ? checkpoint.indices : input.mIndices.GetLength()) ||
                !iCopyPackedArray(destination.mChunks, input.mChunks, affected ? checkpoint.chunks : input.mChunks.GetLength()))
                return false;
            if (!affected) continue;
            if (checkpoint.indices != 0) *destination.mIndices.GetAddress(checkpoint.indices - 1) = checkpoint.lastIndex;
            if (checkpoint.chunks != 0) *destination.mChunks.GetAddress(checkpoint.chunks - 1) = checkpoint.lastChunk;
        }
        mBBox = checkpoint.bounds;
        mGeometry.mNumStrokes = source.mGeometry.mNumStrokes - 1;
        return true;
    }

    bool DrawingStatic::SwapGeometry(Drawing * replacement)
    {
        DrawingStatic * replacementStatic = dynamic_cast<DrawingStatic *>(replacement);
        if (replacementStatic == nullptr)
            return false;

        // piTArray owns raw allocations and has an intentionally empty destructor. Swapping
        // the aggregate transfers those allocations without copying or freeing either side.
        UpdateStrokeTree(*replacementStatic);
        replacementStatic->mStrokeTree = {};
        mStrokeRanges.swap(replacementStatic->mStrokeRanges);
        mBoundaries.swap(replacementStatic->mBoundaries);
        std::swap(mBoundaryCapacity, replacementStatic->mBoundaryCapacity);
        mSources.swap(replacementStatic->mSources);
        std::swap(mSourceBytes, replacementStatic->mSourceBytes);
        mAppendHistory.swap(replacementStatic->mAppendHistory);
        std::swap(mGeometry, replacementStatic->mGeometry);
        std::swap(mBBox, replacementStatic->mBBox);
        return true;
    }

    const uint32_t DrawingStatic::GetNumStrokes(void) const
    {
        return mGeometry.mNumStrokes;
    }

    const uint32_t DrawingStatic::GetNumGeometryChunks(uint32_t type) const
    {
        if( mGeometry.mNumStrokes == 0) return 0;
        return static_cast<uint32_t>(mGeometry.mBuffers[type].mChunks.GetLength());
    }
    const DrawingStatic::Geometry::Chunk * DrawingStatic::GetGeometryChunk(uint32_t id, uint32_t type) const
    {
        return mGeometry.mBuffers[type].mChunks.GetAddress(id);
    }
#if ST_VERTEX_FORMAT == 1
    uint32_t DrawingStatic::DirectionalBrushMask() const
    {
        if (!mSources || mSources->size() != mStrokeRanges.size()) return 0;
        uint32_t mask = 0;
        for (const auto &source : *mSources)
            if (source && source->mVisibility == Element::VisibilityType::FadePow2)
                mask |= 1u << static_cast<uint32_t>(source->mBrush);
        return mask;
    }

    bool DrawingStatic::PackDirectional(uint32_t brush, const MyVertexFormat *points, uint32_t count, FullVertex *out) const
    {
        if (!mSources || mSources->size() != mStrokeRanges.size()) return false;
        uint32_t cursor = 0;
        for (size_t ordinal = 0; ordinal < mStrokeRanges.size(); ++ordinal)
        {
            const auto &range = mStrokeRanges[ordinal];
            if (range.brush != brush) continue;
            const auto &source = (*mSources)[ordinal];
            if (range.start != cursor || range.count > count - cursor || !source ||
                source->mPoints.size() != range.count) return false;
            for (uint32_t i = 0; i < range.count; ++i, ++cursor)
            {
                // Edited colours and geometry come from the current buffer. Only
                // the authored direction needs the editor's retained points.
                const auto &v = points[cursor];
                auto &dst = out[cursor];
                dst.mPos = v.mPos;
                dst.mWid = v.mWidInfo >> 8u;
                dst.mInfo = static_cast<uint8_t>(v.mWidInfo);
                memcpy(dst.mCol, v.mCol, sizeof(dst.mCol));
                dst.mAlp = v.mAlp;
                dst.mAxU = v.mAxU;
                dst.mAxV = v.mAxV;
                dst.mTim = Element::DrawInTime(i, range.count);
                iPackDirection(dst, (dst.mInfo & 128u) ? vec3(0.0f) : source->mPoints[i].mDir);
            }
        }
        return cursor == count;
    }

    bool DrawingStatic::PackDrawIn(uint32_t brush, const MyVertexFormat *points, uint32_t count, TimedVertex *out) const
    {
        // Brush buffers interleave strokes in drawing order. Each stroke has its own time origin.
        uint32_t cursor = 0;
        for (uint32_t ordinal = 0; ordinal < mGeometry.mNumStrokes; ++ordinal)
        {
            const uint32_t type = mBoundaries ? mBoundaries[ordinal].brush : mStrokeRanges[ordinal].brush;
            if (type != brush) continue;
            const uint32_t length = mBoundaries ? mBoundaries[ordinal].count : mStrokeRanges[ordinal].count;
            if ((!mBoundaries && mStrokeRanges[ordinal].start != cursor) || length > count - cursor) return false;
            for (uint32_t i = 0; i < length; ++i, ++cursor)
                out[cursor] = {points[cursor], Element::DrawInTime(i, length)};
        }
        return cursor == count;
    }
#endif

    void DrawingStatic::SetGpuId(int id)
    {
        mGpuId = id;
    }
    int DrawingStatic::GetGpuId(void) const
    {
        return mGpuId;
    }

    void DrawingStatic::SetLoaded(bool loaded)
    {
        mLoaded = loaded;
    }

    bool DrawingStatic::GetLoaded(void) const
    {
        return mLoaded;
    }

    void DrawingStatic::SetFileOffset(uint64_t offset)
    {
        mFileOffset = offset;
    }

    uint64_t DrawingStatic::GetFileOffset(void) const
    {
        return mFileOffset;
    }
}

#include "strokeQuery.inl"
