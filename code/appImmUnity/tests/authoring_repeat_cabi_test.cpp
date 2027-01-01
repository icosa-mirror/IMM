// Compile the production export definitions into this owned native host. The
// test initializes their real bridge with a borrowed WARP device, without Unity
// interfaces, camera targets, private-member access or production test hooks.
#include "../src/main.cpp"
#include "libImmPlayer/src/paintPreview.h"
#include <d3d11.h>
#include <chrono>
#include <thread>
#include <cstdio>
#include <cstdlib>
#include <atomic>
#include <limits>

static void requireRepeat(bool condition, const char * message)
{
    if (!condition)
    {
        std::fprintf(stderr, "[IMM_REPEAT_CABI_TEST] %s\n", message);
        std::exit(1);
    }
}

static void checkPreparedStrokeAppend()
{
    using ImmImporter::Drawing;
    using ImmImporter::DrawingStatic;
    using ImmImporter::Element;
    using ImmCore::vec3;
    constexpr float widthScale = 2;
    constexpr uint32_t strokeCount = 1024;
    Element::PointSource points[16]{};
    for (uint32_t i = 0; i < 16; ++i)
    {
        points[i].mPos = vec3(static_cast<float>(i), 0, 0);
        points[i].mNor = vec3(0, 1, 0);
        points[i].mDir = vec3(1, 0, 0);
        points[i].mCol = vec3(1, 0, 0);
        points[i].mAlpha = 1;
        points[i].mWidth = .05f;
        points[i].mLength = static_cast<float>(i);
    }
    auto circle = std::make_unique<Element>();
    auto square = std::make_unique<Element>();
    auto tail = std::make_unique<Element>();
    requireRepeat(circle->Set(points, 16, Element::BrushSectionType::Circle, Element::VisibilityType::Always,
        widthScale) && square->Set(points, 16, Element::BrushSectionType::Square,
        Element::VisibilityType::Always, widthScale), "create mixed brush baseline geometry");
    const std::vector<Element::PointSource> initialPoints(points, points + 16);
    for (auto &point : points)
    {
        point.mPos.y = 1;
        point.mCol = vec3(0, 0, 1);
    }
    requireRepeat(tail->Set(points, 16, Element::BrushSectionType::Circle, Element::VisibilityType::Always,
        widthScale), "create tail geometry");

    using Clock = std::chrono::steady_clock;
    for (uint32_t count : { 2u, 586u, strokeCount })
    {
        DrawingStatic source, appended, rebuilt;
        requireRepeat(source.Init(count) && appended.Init(count + 1) && rebuilt.Init(count + 1) &&
            source.StartAdding(widthScale) && rebuilt.StartAdding(widthScale), "initialize packed drawing fixture");
        for (uint32_t i = 0; i < count; ++i)
        {
            const auto *stroke = i == 0 ? square.get() : circle.get();
            requireRepeat(source.Add(stroke, Drawing::ColorSpace::Linear, false), "prepare source drawing");
        }
        source.StopAdding();
        requireRepeat(!appended.PrepareStrokeAppend(source, *tail, Drawing::ColorSpace::Linear, false,
            widthScale + 1), "reject a changed width packing scale");
        const auto appendStart = Clock::now();
        requireRepeat(appended.PrepareStrokeAppend(source, *tail, Drawing::ColorSpace::Linear, false,
            widthScale), "prepare appended packed drawing");
        const auto appendEnd = Clock::now();
        for (uint32_t i = 0; i < count; ++i)
        {
            const auto *stroke = i == 0 ? square.get() : circle.get();
            requireRepeat(rebuilt.Add(stroke, Drawing::ColorSpace::Linear, false), "prepare rebuilt drawing");
        }
        requireRepeat(rebuilt.Add(tail.get(), Drawing::ColorSpace::Linear, false), "rebuild including appended stroke");
        rebuilt.StopAdding();
        const auto rebuildEnd = Clock::now();

        requireRepeat(appended.GetNumStrokes() == count + 1 && source.GetNumStrokes() == count,
            "staging leaves source stroke membership unchanged");
        for (uint32_t brush = 0; brush < 5; ++brush)
        {
            const auto &actual = appended.GetGeometry()->mBuffers[brush];
            const auto &expected = rebuilt.GetGeometry()->mBuffers[brush];
            requireRepeat(actual.mPoints.GetLength() == expected.mPoints.GetLength() &&
                actual.mIndices.GetLength() == expected.mIndices.GetLength() &&
                actual.mChunks.GetLength() == expected.mChunks.GetLength(), "match full rebuild buffer lengths");
            if (actual.mPoints.GetLength() == 0) continue;
            requireRepeat(std::memcmp(actual.mPoints.GetAddress(0), expected.mPoints.GetAddress(0),
                actual.mPoints.GetLength() * sizeof(DrawingStatic::MyVertexFormat)) == 0 &&
                std::memcmp(actual.mIndices.GetAddress(0), expected.mIndices.GetAddress(0),
                actual.mIndices.GetLength() * sizeof(uint16_t)) == 0, "match full rebuild packed vertices and indices");
            for (uint64_t chunk = 0; chunk < actual.mChunks.GetLength(); ++chunk)
            {
                const auto &a = *actual.mChunks.GetAddress(chunk);
                const auto &b = *expected.mChunks.GetAddress(chunk);
                requireRepeat(a.mNumVertices == b.mNumVertices && a.mNumIndices == b.mNumIndices &&
                    a.mNumPolygons == b.mNumPolygons && a.mVertexOffset == b.mVertexOffset &&
                    a.mIndexOffset == b.mIndexOffset && a.mPointsOffset == b.mPointsOffset,
                    "match full rebuild chunk boundaries");
            }
        }
        DrawingStatic undone;
        requireRepeat(undone.Init(count) && !undone.PrepareAppendedStrokeRemoval(appended, count - 1) &&
            undone.PrepareAppendedStrokeRemoval(appended, count), "undo only the appended tail");
        for (uint32_t brush = 0; brush < 5; ++brush)
        {
            const auto &actual = undone.GetGeometry()->mBuffers[brush];
            const auto &expected = source.GetGeometry()->mBuffers[brush];
            requireRepeat(actual.mPoints.GetLength() == expected.mPoints.GetLength() &&
                actual.mIndices.GetLength() == expected.mIndices.GetLength() &&
                actual.mChunks.GetLength() == expected.mChunks.GetLength(), "restore previous brush buffer lengths");
            if (actual.mPoints.GetLength() == 0) continue;
            requireRepeat(std::memcmp(actual.mPoints.GetAddress(0), expected.mPoints.GetAddress(0),
                actual.mPoints.GetLength() * sizeof(DrawingStatic::MyVertexFormat)) == 0 &&
                std::memcmp(actual.mIndices.GetAddress(0), expected.mIndices.GetAddress(0),
                actual.mIndices.GetLength() * sizeof(uint16_t)) == 0, "restore vertices and strip boundary on undo");
        }

        auto requireSamePackedDrawing = [](const DrawingStatic &actual, const DrawingStatic &expected)
        {
            requireRepeat(actual.GetNumStrokes() == expected.GetNumStrokes(), "same stroke count after section edit");
            requireRepeat(std::memcmp(&actual.GetBBox(), &expected.GetBBox(), sizeof(ImmCore::bound3)) == 0,
                "same drawing bounds after section edit");
            for (uint32_t brush = 0; brush < 5; ++brush)
            {
                const auto &a = actual.GetGeometry()->mBuffers[brush];
                const auto &b = expected.GetGeometry()->mBuffers[brush];
                requireRepeat(a.mPoints.GetLength() == b.mPoints.GetLength() &&
                    a.mIndices.GetLength() == b.mIndices.GetLength() &&
                    a.mChunks.GetLength() == b.mChunks.GetLength(), "same packed brush lengths after section edit");
                if (a.mPoints.GetLength() == 0) continue;
                requireRepeat(std::memcmp(a.mPoints.GetAddress(0), b.mPoints.GetAddress(0),
                    a.mPoints.GetLength() * sizeof(DrawingStatic::MyVertexFormat)) == 0 &&
                    std::memcmp(a.mIndices.GetAddress(0), b.mIndices.GetAddress(0),
                    a.mIndices.GetLength() * sizeof(uint16_t)) == 0, "same packed vertices and indices after section edit");
                for (uint64_t i = 0; i < a.mChunks.GetLength(); ++i)
                {
                    const auto &ac = *a.mChunks.GetAddress(i);
                    const auto &bc = *b.mChunks.GetAddress(i);
                    requireRepeat(ac.mNumVertices == bc.mNumVertices && ac.mNumIndices == bc.mNumIndices &&
                        ac.mNumPolygons == bc.mNumPolygons && ac.mVertexOffset == bc.mVertexOffset &&
                        ac.mIndexOffset == bc.mIndexOffset && ac.mPointsOffset == bc.mPointsOffset &&
                        std::memcmp(&ac.mBBox, &bc.mBBox, sizeof(ac.mBBox)) == 0,
                        "same chunk layout after section edit");
                }
            }
            for (uint32_t i = 0; i < actual.GetNumStrokes(); ++i)
            {
                requireRepeat(actual.GetStrokeRange(i) && expected.GetStrokeRange(i), "available stroke ranges");
                const auto &a = *actual.GetStrokeRange(i);
                const auto &b = *expected.GetStrokeRange(i);
                requireRepeat(a.brush == b.brush && a.start == b.start && a.count == b.count &&
                    a.flipped == b.flipped && a.polygons == b.polygons &&
                    std::memcmp(&a.bounds, &b.bounds, sizeof(a.bounds)) == 0 &&
                    a.colorSpace == b.colorSpace && a.indexOffset == b.indexOffset && a.chunkStart == b.chunkStart,
                    "same ordered stroke ranges after section edit");
            }
        };
        if (count == strokeCount)
        {
            DrawingStatic playback;
            requireRepeat(playback.Init(count) && playback.StartAdding(widthScale) &&
                playback.UsePlaybackBoundaries(count), "initialize playback-only drawing");
            for (uint32_t i = 0; i < count; ++i)
                requireRepeat(playback.Add(i == 0 ? square.get() : circle.get(), Drawing::ColorSpace::Linear, false),
                    "pack playback stroke");
            playback.StopAdding();
            requireRepeat(playback.GetStrokeStorageBytes() == 4 * count, "compact playback boundaries");
#if ST_VERTEX_FORMAT == 1
            for (uint32_t brush = 0; brush < 5; ++brush)
            {
                const auto &points = playback.GetGeometry()->mBuffers[brush].mPoints;
                if (!points.GetLength()) continue;
                std::vector<DrawingStatic::TimedVertex> timed(points.GetLength());
                requireRepeat(playback.PackDrawIn(brush, points.GetAddress(0), uint32_t(timed.size()), timed.data()),
                    "pack compact Draw In timing");
                for (size_t j = 0; j < timed.size(); ++j)
                    requireRepeat(timed[j].time == Element::DrawInTime(uint32_t(j % 16), 16), "restart Draw In per stroke");
            }
            requireRepeat(playback.GetStrokeStorageBytes() == 4 * count, "Draw In keeps compact boundaries");
#endif
            ImmStrokeQueryV1 pick{};
            pick.shape = IMM_PICK_SPHERE;
            pick.from[0] = 2;
            pick.radius = 0.15f;
            ImmStrokeQueryStatsV1 stats{};
            std::vector<ImmStrokeHitV1> hits(count);
            requireRepeat(playback.QueryStrokes(pick, 1.0f, 0, 1, hits.data(), count, stats) == 0 &&
                stats.count == count && hits.back().ordinal == count - 1, "pick compact strokes without source points");
            requireSamePackedDrawing(playback, source);
            playback.Deinit();
        }
        DrawingStatic transformed, reference;
        requireRepeat(transformed.Init(count) && reference.Init(count) && reference.StartAdding(widthScale),
            "initialize selected stroke replacements");
        auto movedSquare = std::make_unique<Element>();
        auto scratch = std::make_unique<Element>();
        requireRepeat(movedSquare->Set(points, 16, Element::BrushSectionType::Square,
            Element::VisibilityType::Always, widthScale), "move square");
        std::vector<DrawingStatic::StrokeGeometry> edits(2);
        for (auto &edit : edits) edit.mPoints.assign(points, points + 16);
        edits[0].mBrush = Element::BrushSectionType::Square;
        edits[1].mBrush = Element::BrushSectionType::Circle;
        edits[1].mStrokeIndex = count - 1;
        requireRepeat(transformed.PrepareStrokeReplacements(source, edits, *scratch,
            Drawing::ColorSpace::Linear, false), "transform sparse mixed-brush selection");
        for (uint32_t i = 0; i < count; ++i)
            requireRepeat(reference.Add(i == 0 ? movedSquare.get() : i == count - 1 ? tail.get() : circle.get(),
                Drawing::ColorSpace::Linear, false), "build transform reference");
        reference.StopAdding();
        requireSamePackedDrawing(transformed, reference);
        requireRepeat(std::memcmp(&transformed.GetBBox(), &reference.GetBBox(), sizeof(ImmCore::bound3)) == 0,
            "transformed drawing bounds match a full rebuild");
        transformed.Deinit();
        reference.Deinit();

        for (const auto &indices : std::vector<std::vector<uint32_t>>{{0}, {count / 2}, {0, count}})
        {
            std::vector<DrawingStatic::StrokeGeometry> section;
            for (uint32_t index : indices)
            {
                section.emplace_back();
                auto &edit = section.back();
                edit.mStrokeIndex = index;
                edit.mBrush = index == 0 ? Element::BrushSectionType::Square : Element::BrushSectionType::Circle;
                if (index == count) edit.mPoints.assign(points, points + 16);
                else edit.mPoints = initialPoints;
            }
            DrawingStatic erased, erasedBaseline, restored;
            requireRepeat(erased.Init(count) && erasedBaseline.Init(count) && restored.Init(count) &&
                erasedBaseline.StartAdding(widthScale), "initialize section edit fixtures");
            for (uint32_t i = 0; i <= count; ++i)
            {
                if (i == indices.front() || i == indices.back()) continue;
                const auto *element = i == 0 ? square.get() : i == count ? tail.get() : circle.get();
                requireRepeat(erasedBaseline.Add(element, Drawing::ColorSpace::Linear, false),
                    "build erased reference drawing");
            }
            erasedBaseline.StopAdding();
            requireRepeat(!erased.PrepareStrokeSectionEdit(appended, {}, indices, *scratch,
                Drawing::ColorSpace::Linear, false, widthScale + 1), "reject section edit when packing scale changes");
            const auto eraseStart = Clock::now();
            requireRepeat(erased.PrepareStrokeSectionEdit(appended, {}, indices, *scratch,
                Drawing::ColorSpace::Linear, false, widthScale), "erase an indexed stroke");
            const auto restoreStart = Clock::now();
            requireRepeat(restored.PrepareStrokeSectionEdit(erased, section, {}, *scratch,
                Drawing::ColorSpace::Linear, false, widthScale), "restore an indexed stroke");
            const auto restoreEnd = Clock::now();
            requireSamePackedDrawing(erased, erasedBaseline);
            requireSamePackedDrawing(restored, appended);
            if (count == 2 && indices.size() == 1 && indices.front() == 0)
            {
                // One splice empties the square buffer and grows the circle buffer.
                DrawingStatic rebrushed, allCircles;
                section.front().mBrush = Element::BrushSectionType::Circle;
                requireRepeat(rebrushed.Init(3) && allCircles.Init(3) && allCircles.StartAdding(widthScale),
                    "initialize rebrush fixtures");
                requireRepeat(rebrushed.PrepareStrokeSectionEdit(appended, section, indices, *scratch,
                    Drawing::ColorSpace::Linear, false, widthScale), "replace the last square with a circle");
                for (const auto *stroke : { circle.get(), circle.get(), tail.get() })
                    requireRepeat(allCircles.Add(stroke, Drawing::ColorSpace::Linear, false), "rebuild circle reference");
                allCircles.StopAdding();
                requireSamePackedDrawing(rebrushed, allCircles);
                requireSamePackedDrawing(appended, rebuilt);
                allCircles.Deinit();
                rebrushed.Deinit();
            }
            if (indices.size() == 2)
            {
                DrawingStatic split, joined;
                requireRepeat(split.Init(count + 1) && joined.Init(count), "initialize splice fixtures");
                requireRepeat(!split.PrepareStrokeSectionEdit(source, section, { count }, *scratch,
                    Drawing::ColorSpace::Linear, false, widthScale), "reject invalid removal before staging");
                requireRepeat(split.PrepareStrokeSectionEdit(source, section, { 0 }, *scratch,
                    Drawing::ColorSpace::Linear, false, widthScale), "split first stroke across the drawing");
                requireSamePackedDrawing(split, appended);
                section.resize(1);
                requireRepeat(joined.PrepareStrokeSectionEdit(split, section, indices, *scratch,
                    Drawing::ColorSpace::Linear, false, widthScale), "join non-adjacent strokes");
                requireSamePackedDrawing(joined, source);
                split.Deinit();
                joined.Deinit();
            }
            std::printf("[IMM_STROKE_SECTION_CPU_TEST] strokes=%u index=%u erase_ms=%.3f restore_ms=%.3f\n",
                count + 1, indices.front(), std::chrono::duration<double, std::milli>(restoreStart - eraseStart).count(),
                std::chrono::duration<double, std::milli>(restoreEnd - restoreStart).count());
            erased.Deinit();
            erasedBaseline.Deinit();
            restored.Deinit();
        }

        const auto *range = appended.GetStrokeRange(count);
        requireRepeat(range && appended.SetGripMask(&count, 1), "preview a grip on the appended stroke");
        const auto &mask = appended.GetGeometry()->gripMask;
        requireRepeat(mask && mask->hidden[range->brush].size() == 1 &&
            mask->hidden[range->brush].front().begin == range->indexOffset &&
            mask->hidden[range->brush].front().end == appended.GetGeometry()->mBuffers[range->brush].mIndices.GetLength(),
            "grip hides exactly the tail of its brush buffer");
        requireRepeat(appended.SetGripMask(nullptr, 0) && !mask, "release restores the original indices");
        requireRepeat(range != nullptr && range->count == 16 &&
            range->brush == static_cast<uint32_t>(Element::BrushSectionType::Circle), "append preserves stroke ordinals");
        std::printf("[IMM_STROKE_APPEND_CPU_TEST] strokes=%u append_ms=%.3f rebuild_ms=%.3f\n", count,
            std::chrono::duration<double, std::milli>(appendEnd - appendStart).count(),
            std::chrono::duration<double, std::milli>(rebuildEnd - appendEnd).count());
        source.Deinit();
        appended.Deinit();
        rebuilt.Deinit();
        undone.Deinit();
    }
}

// Exercise the frame the paused player actually evaluates, in addition to the stored table.
template <typename Wait>
static void checkProjectLayout(const Wait &wait)
{
    requireRepeat(ImmAuthoring_ProjectVersion() >= 3, "direct project capability");
    void *source = ImmExporter_CreateSequence(1, 0, 0.12f, 0.25f, 0.4f, 24, 0, 0, 0, 0);
    ImmExporterTransformC pose{0.5f, 0, -2, 0, 0, 0, 1, 1};
    void *group = ImmExporter_CreateGroupLayer(source, nullptr, "Group", 1, 1, &pose, nullptr, 1, 12600, 2);
    void *paint = ImmExporter_CreatePaintLayer(source, group, "Detail", 0, 0.35f, nullptr, nullptr, 0, 0, 1);
    void *drawing = ImmExporter_CreateDrawing(paint);
    requireRepeat(source && group && paint && drawing && ImmExporter_DrawingInit(drawing, 0, 0),
        "build native project layout without point buffers");
    ImmExporter_DestroyDrawing(drawing);
    ImmExporter_PaintAddFrame(paint, 0);
    requireRepeat(ImmExporter_LayerAddAnimationKey(paint, 1, 525, 1, 0, 0, 0.72f, 0, nullptr),
        "add source opacity key");
    void *view = ImmExporter_CreateSpawnAreaLayer(source, group, "Home", &pose, 1);
    const uint8_t pixels[] = {255,0,0, 0,255,0, 0,0,255, 255,255,255};
    requireRepeat(view && ImmExporter_SpawnAreaSetPreview(view, 2, 2, 3, 0, 2, pixels, sizeof(pixels)),
        "add project viewpoint preview");
    void *picture = ImmExporter_CreatePictureLayer(source, group, "Image", 1, 1, &pose, nullptr, 0, 0, 0, 0, 1);
    const uint8_t rgba[] = {1,2,3,0, 70,80,90,100, 127,24,37,211, 190,202,255,255};
    requireRepeat(picture && ImmExporter_PictureSetImage(picture, 2, 2, 4, 1, rgba, sizeof(rgba)),
        "add project picture");
    ImmExporterSoundPropertiesC mix{2, 0.375f, 1, 1, 1, 5, 1, 0.3f, 0, 0.5f, 0.1f};
    void *audio = ImmExporter_CreateSoundLayer(source, group, "Sound", 1, 1, &pose, nullptr, 0, 0, 0, &mix);
    const int16_t pcm[] = {-32768, 32767, 256, 0, -1, 1, -127, 128};
    requireRepeat(audio && ImmExporter_SoundSetPcm16(audio, 48000, 1,
        reinterpret_cast<const uint8_t *>(pcm), sizeof(pcm)), "add project audio");
    const int doc = ImmAuthoring_LoadProjectV1(source);
    ImmExporter_DestroySequence(source);
    requireRepeat(doc >= 0 && wait([&]() { return ImmAuthoring_Attach(doc) == 0; }),
        "load copied authoring hierarchy after releasing source");
    Player::LayerInfo info{};
    uint32_t keys = 0;
    ImmAuthoringLayerProperties properties{sizeof(ImmAuthoringLayerProperties), 1};
    requireRepeat(iPlayer().GetLayerCount(doc) == 6 && iPlayer().GetLayerInfoByIndex(doc, 2, info) &&
        info.parentId == 1 && std::wcscmp(info.name, L"Detail") == 0 &&
        ImmAuthoring_LayerGetProperties(doc, 1, &properties) == 0 && properties.tx == 0.5f &&
        ImmAuthoring_LayerGetProperties(doc, 2, &properties) == 0 && !properties.visible && properties.opacity == 0.35f &&
        ImmAuthoring_KeyGetCount(doc, 2, IMM_AUTHORING_ANIM_PROPERTY_OPACITY, &keys) == 0 && keys == 1,
        "preserve parenting, layer name, transforms, hidden paint, opacity and animation");
    ImmAuthoringSpawnArea home{sizeof(ImmAuthoringSpawnArea), 1};
    requireRepeat(ImmAuthoring_GetSpawnAreaLayerId(doc, -1) == 3 &&
        ImmAuthoring_SpawnAreaGet(doc, 3, &home) == 0 && iPlayer().GetSpawnAreaCount(doc) == 1,
        "retain default viewpoint after releasing project layout");
    for (int i = 0; i < 4; ++i)
    {
        ImmAuthoringLayerPivot pivot{sizeof(ImmAuthoringLayerPivot), 1};
        uint32_t nameSize = 0, rate, frames, repeats;
        int timeline;
        double duration, offset;
        requireRepeat(ImmAuthoring_LayerGetName(doc, i, nullptr, 0, &nameSize) == 0 && nameSize &&
            (i == 0 || ImmAuthoring_LayerGetPivot(doc, i, &pivot) == 0) &&
            ImmAuthoring_LayerGetProperties(doc, i, &properties) == 0 &&
            ImmAuthoring_LayerGetTimeline(doc, i, &timeline, &duration, &offset, &rate, &frames, &repeats) == 0,
            "read current project metadata including root");
        for (int channel = 0; channel <= 9; ++channel)
            requireRepeat(ImmAuthoring_KeyGetCount(doc, i, channel, &keys) == 0, "read project key counts");
    }
    ImmAuthoringRevisions revision{sizeof(ImmAuthoringRevisions), 1};
    requireRepeat(ImmAuthoring_GetRevisions(doc, &revision) == 0, "read publication revision");
    uint8_t copy[sizeof(rgba)]{};
    requireRepeat(ImmAuthoring_CopyPicturePixelsV1(doc, 4, revision.presented, 4, copy, sizeof(copy)) == 0 &&
        !memcmp(rgba, copy, sizeof(rgba)), "unchanged picture pixels including transparent RGB");
    int32_t audioInfo[4]{};
    const int16_t *samples = nullptr;
    void *lease = nullptr;
    requireRepeat(ImmAuthoring_CaptureSoundPcm(doc, 5, revision.presented, sizeof(pcm), audioInfo, &samples, &lease) == 0 &&
        audioInfo[0] == 48000 && audioInfo[1] == 1 && audioInfo[2] == 8 && !memcmp(pcm, samples, sizeof(pcm)),
        "project sound source retains PCM16 samples");
    ImmAuthoring_ReleaseSoundPcm(lease);
    const uint32_t exclude = 3;
    const uint8_t *included = nullptr, *excluded = nullptr;
    uint64_t includedSize = 0, excludedSize = 0;
    requireRepeat(ImmAuthoring_PublishImmV2(doc, revision.presented, 3, &exclude, 1, &excluded, &excludedSize) == 0 &&
        ImmAuthoring_PublishImmV1(doc, revision.presented, 3, &included, &includedSize) == 0 &&
        includedSize > excludedSize && iPlayer().GetLayerCount(doc) == 6, "publish without changing the project");
    iPlayer().UnloadAllSync();
    for (int views = 0; views <= 1; ++views)
    {
        const auto *data = views ? included : excluded;
        const int loaded = iPlayer().Load(data, views ? includedSize : excludedSize, L"views.imm", {false, false, true});
        requireRepeat(loaded >= 0 && wait([&]() { return ImmAuthoring_Attach(loaded) == 0; }) &&
            iPlayer().GetLayerCount(loaded) == 4 + views && iPlayer().GetSpawnAreaCount(loaded) == views,
            "excluded viewpoints and hidden paint omitted on reload");
        iPlayer().UnloadAllSync();
        ImmAuthoring_ReleasePaintSave(data);
    }
    std::puts("[IMM_DIRECT_PROJECT] hierarchy=1 keys=1 hidden=1 viewpoint=1");
}

template <typename Wait>
static void checkProjectMesh(const Wait &wait)
{
    void *layout = ImmExporter_CreateSequence(1, 0, 0, 0, 0, 24, 0, 0, 0, 0);
    requireRepeat(layout && ImmExporter_CreateGroupLayer(layout, nullptr, "Reference", 1, 1, nullptr, nullptr,
        0, 0, 0), "create project model placement");
    const float vertices[] = {0,0,0, 1,0,0,1, 1,0,0, 0,1,0,1, 0,1,0, 0,0,1,1};
    const uint32_t face[] = {0,1,2};
    void *handle = nullptr;
    ImmCore::piTArray<uint8_t> payload;
    requireRepeat(ImmAuthoring_PrepareModel(vertices, 3, face, 1, &handle) == 0 &&
        payload.Init(0, false) && static_cast<ImmModelHandle *>(handle)->asset->mesh.WriteToMemory(&payload),
        "construct serialized triangle");
    ImmAuthoring_ReleaseModel(handle);
    ImmAuthoringProjectModel model{1, 2, payload.GetLength() - 1, payload.GetAddress(0)};
    requireRepeat(ImmAuthoring_LoadProjectV2(layout, &model, 1) == IMM_AUTHORING_INVALID_ARGUMENT,
        "reject a truncated mesh before creating a document");
    ++model.size;
    const int doc = ImmAuthoring_LoadProjectV2(layout, &model, 1);
    ImmExporter_DestroySequence(layout);
    std::vector<uint8_t> original(model.data, model.data + model.size);
    payload.End();
    requireRepeat(doc >= 0 && wait([&]() { return ImmAuthoring_Attach(doc) == 0; }), "load project model");
    ImmAuthoringRevisions state{sizeof(ImmAuthoringRevisions), 1};
    const uint8_t *bytes = nullptr;
    uint64_t size = 0;
    uint32_t flags = 0;
    requireRepeat(ImmAuthoring_GetRevisions(doc, &state) == 0 &&
        ImmAuthoring_CaptureModelV1(doc, 1, state.presented + 1, &bytes, &size, &flags) != 0 && !bytes &&
        ImmAuthoring_CaptureModelV1(doc, 1, state.presented, &bytes, &size, &flags) == 0 &&
        flags == 2 && size == original.size() && !std::memcmp(bytes, original.data(), size),
        "recover exact mesh and settings at the presented revision");
    ImmAuthoring_ReleasePaintSave(bytes);
    ImmAuthoringLayerPivot pivot{sizeof(ImmAuthoringLayerPivot), 1};
    requireRepeat(ImmAuthoring_LayerGetPivot(doc, 1, &pivot) == 0, "read model pivot");
    iPlayer().UnloadAllSync();
}

template <typename Wait>
static void checkDirectPaint(const Wait &wait)
{
    uint32_t frames[] = {0, 0, 1};
    requireRepeat(ImmAuthoring_LoadPaintV1(24, 1, 1, 3, frames, 0, 0, 0) == IMM_AUTHORING_INVALID_ARGUMENT,
        "reject missing drawing before queuing load");
    const int doc = ImmAuthoring_LoadPaintV1(24, 1, 2, 3, frames, 0.1f, 0.2f, 0.3f);
    frames[1] = 1;
    requireRepeat(doc >= 0 && wait([&]() { return ImmAuthoring_Attach(doc) == 0; }), "attach direct paint");
    requireRepeat(ImmAuthoring_SetEditorViewFade(doc, 2) == IMM_AUTHORING_INVALID_ARGUMENT &&
        ImmAuthoring_SetEditorViewFade(doc, 1) == 0 && ImmAuthoring_SetEditorViewFade(doc, 0) == 0,
        "switch directional rendering on an editable paint document");
    int layer = -1;
    for (int i = 0; i < iPlayer().GetLayerCount(doc); ++i)
    {
        Player::LayerInfo info{};
        requireRepeat(iPlayer().GetLayerInfoByIndex(doc, i, info), "direct paint layer info");
        if (info.parentId >= 0) layer = info.id;
    }
    uint64_t first = 0, hold = 0, second = 0;
    requireRepeat(layer >= 0 && ImmAuthoring_FrameGetDrawingHandle(doc, layer, 0, &first) == 0 &&
        ImmAuthoring_FrameGetDrawingHandle(doc, layer, 1, &hold) == 0 &&
        ImmAuthoring_FrameGetDrawingHandle(doc, layer, 2, &second) == 0 &&
        first && second && first == hold && first != second, "preserve direct paint holds");
    ImmAuthoringPoint points[2]{};
    for (auto &p : points)
    {
        p.ny = 0.8f; p.nz = 0.6f; p.dy = -0.6f; p.dz = 0.8f;
        p.r = 0.13456f; p.g = 0.39287f; p.b = 0.87123f;
        p.alpha = 0.53421f; p.width = 0.00011f;
    }
    points[0].px = 0.01237f; points[1].px = 0.06237f; points[1].length = 0.05f;
    ImmAuthoringElementGeometry element{sizeof(ImmAuthoringElementGeometry), 2, 2, 1, 2, 13, points};
    const ImmAuthoringDrawingGeometry geometry{sizeof(ImmAuthoringDrawingGeometry), 1, 1, 0, &element, 10, 0, 0, 0};
    uint64_t revision = 0;
    const auto present = [&]() {
        requireRepeat(ImmAuthoring_Commit(doc, &revision) == 0 && revision, "submit direct points");
        requireRepeat(wait([&]() {
            ImmAuthoringCommitStatus status{sizeof(ImmAuthoringCommitStatus), 1};
            return ImmAuthoring_GetCommitStatus(doc, revision, &status) == 0 &&
                status.state == IMM_AUTHORING_COMMIT_PRESENTED;
        }), "present direct points");
    };
    for (int pass = 0; pass < 2; ++pass)
    {
        if (pass) points[1].width = 0.00012791f;
        requireRepeat(ImmAuthoring_DrawingSetGeometry(doc, layer, first, &geometry) == 0, "set direct points");
        if (!pass)
            requireRepeat(ImmAuthoring_DrawingSetGeometry(doc, layer, second, &geometry) == 0,
                "queue independent drawing in the same revision");
        present();
        ImmAuthoringStrokeInfo info{sizeof(ImmAuthoringStrokeInfo), 1};
        ImmAuthoringPoint actual[2]{};
        requireRepeat(ImmAuthoring_DrawingReadStroke(doc, layer, hold, revision, 0, &info, 2, actual) == 0 &&
            !std::memcmp(actual, points, sizeof(points)), "exact native source readback through hold");
    }
    const auto scale = [&](uint64_t drawing) {
        ImmAuthoringStrokeInfo info{sizeof(ImmAuthoringStrokeInfo), 1};
        requireRepeat(ImmAuthoring_DrawingReadStroke(doc, layer, drawing, revision, UINT32_MAX, &info, 0, nullptr) == 0,
            "read drawing scale");
        return info.biggestStroke;
    };
    const float fine = scale(first), independent = scale(second);
    requireRepeat(fine > 0.05f && fine < 0.051f, "compute fine stroke bounds including width");
    const auto end = points[1];
    points[1].px = 10.01237f;
    element.reserved = 29;
    requireRepeat(ImmAuthoring_DrawingAppendStroke(doc, layer, first, revision, &geometry) == 0,
        "append larger stroke");
    present();
    requireRepeat(scale(first) > 10 && scale(second) == independent, "only changed drawing becomes coarser");
    const auto picksFirst = [&](uint64_t expected) {
        ImmStrokeQueryV1 query{};
        query.shape = IMM_PICK_SPHERE;
        query.from[0] = 0.04f;
        query.radius = 0.002f;
        ImmStrokeHitV1 hits[2]{};
        ImmStrokeQueryStatsV1 stats{};
        if (ImmAuthoring_QueryStrokesV1(doc, layer, hold, expected, &query, hits, 2, &stats) != 0)
            return false;
        for (uint32_t i = 0; i < stats.count && i < 2; ++i)
            if (hits[i].ordinal == 0 && hits[i].drawing == first) return true;
        return false;
    };
    const auto coarseRevision = revision;
    requireRepeat(ImmCore::piQuantize::bits15(points[0].width / (1.7f * scale(first))) == 0 &&
        picksFirst(revision), "keep a selectable centreline when the grid rounds width to zero");
    const auto identity = [&](uint32_t ordinal) {
        ImmAuthoringStrokeInfo info{sizeof(ImmAuthoringStrokeInfo), 1};
        uint32_t id = 0;
        requireRepeat(ImmAuthoring_DrawingReadStrokeV2(doc, layer, hold, revision, ordinal, &info,
            0, nullptr, &id) == 0, "read stroke identity");
        return id;
    };
    requireRepeat(identity(0) == 13 && identity(1) == 29, "appended stroke keeps its own ID");
    requireRepeat(ImmAuthoring_DrawingEraseStroke(doc, layer, first, revision, 0, 10) == 0, "erase first");
    present();
    requireRepeat(identity(0) == 29, "identity follows ordinal change");
    points[1] = end;
    element.reserved = 13;
    requireRepeat(ImmAuthoring_DrawingInsertStroke(doc, layer, first, revision, 0, &geometry) == 0, "undo erase");
    present();
    requireRepeat(identity(0) == 13 && identity(1) == 29, "undo restores both identities");
    requireRepeat(ImmAuthoring_DrawingEraseStroke(doc, layer, first, revision, 1, 10) == 0,
        "erase largest stroke");
    present();
    points[1] = end;
    requireRepeat(!picksFirst(coarseRevision) && picksFirst(revision),
        "pick the restored fine stroke through its hold and reject stale picks");
    ImmAuthoringStrokeInfo info{sizeof(ImmAuthoringStrokeInfo), 1};
    ImmAuthoringPoint actual[2]{};
    requireRepeat(scale(first) == fine && scale(second) == independent &&
        ImmAuthoring_DrawingReadStroke(doc, layer, first, revision, 0, &info, 2, actual) == 0 &&
        !std::memcmp(actual, points, sizeof(points)), "restore fine scale and preserve source during repacking");
    const uint8_t *bytes = nullptr;
    uint64_t size = 0;
    requireRepeat(ImmAuthoring_PublishImmV1(doc, revision, 3, &bytes, &size) == 0 && bytes && size,
        "publish from sources without an IMM template");
    ImmAuthoring_ReleasePaintSave(bytes);
    requireRepeat(ImmAuthoring_PublishImmV1(doc, revision, 3, &bytes, &size) == 0 && bytes && size,
        "repeat publication of the same direct revision");
    ImmAuthoring_ReleasePaintSave(bytes);

    // Feed each change from live source readback. A round trip through the
    // display grid here would swallow every one of these movements.
    const uint32_t zero = 0;
    const float delta = fine / (8.0f * 32767.0f);
    const auto beforeMoves = revision;
    for (int step = 1; step <= 8; ++step)
    {
        points[1].py = actual[1].py + delta;
        requireRepeat(ImmAuthoring_DrawingReplaceStrokes(doc, layer, first, revision, &zero, &geometry) == 0,
            "apply sub-grid movement");
        present();
        requireRepeat(ImmAuthoring_DrawingReadStroke(doc, layer, hold, revision, 0, &info, 2, actual) == 0 &&
            !std::memcmp(actual, points, sizeof(points)) && identity(0) == 13, "exact accumulated edit");
    }
    requireRepeat(actual[1].py > 7.9f * delta && scale(second) == independent, "accumulate one display step");
    requireRepeat(ImmAuthoring_DrawingReplaceStrokes(doc, layer, first, beforeMoves, &zero, &geometry) != 0,
        "reject stale move");
    const auto moved = points[1];
    points[1] = end;
    requireRepeat(ImmAuthoring_DrawingReplaceStrokes(doc, layer, first, revision, &zero, &geometry) == 0,
        "undo move");
    present();
    requireRepeat(ImmAuthoring_DrawingReadStroke(doc, layer, hold, revision, 0, &info, 2, actual) == 0 &&
        !std::memcmp(actual, points, sizeof(points)), "exact sub-grid undo");
    points[1] = moved;
    requireRepeat(ImmAuthoring_DrawingReplaceStrokes(doc, layer, first, revision, &zero, &geometry) == 0,
        "redo move");
    present();
    requireRepeat(ImmAuthoring_PublishImmV1(doc, revision, 3, &bytes, &size) == 0 && bytes && size,
        "publish again after movement");
    requireRepeat(ImmAuthoring_DrawingReadStroke(doc, layer, first, revision, 0, &info, 2, actual) == 0 &&
        !std::memcmp(actual, points, sizeof(points)), "export does not quantize native sources");
    iPlayer().UnloadAllSync();
    const int loaded = iPlayer().Load(bytes, size, L"published.imm", {false, false, true});
    requireRepeat(loaded >= 0 && wait([&]() { return ImmAuthoring_Attach(loaded) == 0; }),
        "reload published direct document");
    requireRepeat(ImmAuthoring_FrameGetDrawingHandle(loaded, layer, 0, &first) == 0 &&
        ImmAuthoring_FrameGetDrawingHandle(loaded, layer, 1, &hold) == 0 &&
        ImmAuthoring_FrameGetDrawingHandle(loaded, layer, 2, &second) == 0 &&
        first == hold && first != second, "published frame map");
    ImmAuthoringRevisions revisions{sizeof(ImmAuthoringRevisions), 1};
    requireRepeat(ImmAuthoring_GetRevisions(loaded, &revisions) == 0 &&
        ImmAuthoring_DrawingReadStroke(loaded, layer, first, revisions.presented, 0, &info, 2, actual) == 0 &&
        info.biggestStroke == fine && actual[1].width > 0 && actual[1].width != points[1].width,
        "published geometry uses the standard paint scale and codec");
    requireRepeat(actual[1].py > actual[0].py, "accumulated movement reaches the published grid");
    uint32_t importedRate = 0, importedId = 0;
    requireRepeat(ImmAuthoring_AdoptProjectPaintV1(loaded, &importedRate) == 0 &&
        ImmAuthoring_DrawingReadStrokeV2(loaded, layer, first, revisions.presented, 0, &info, 2, actual, &importedId) == 0 &&
        importedId != 0, "assign source identities when adopting an imported IMM");
    ImmPlayer::PaintPreview::Stroke sourceStroke, preview;
    for (const auto &p : points)
        sourceStroke.mPoints.push_back({ImmCore::vec3(p.px, p.py, p.pz), ImmCore::vec3(p.nx, p.ny, p.nz),
            ImmCore::vec3(p.dx, p.dy, p.dz), ImmCore::vec3(p.r, p.g, p.b), p.alpha, p.width, p.length, p.time});
    ImmPlayer::PaintPreview::project(sourceStroke, fine, preview);
    requireRepeat(preview.mPoints.size() == 2, "preserve both projected endpoints");
    for (size_t i = 0; i < preview.mPoints.size(); ++i)
    {
        const auto &p = preview.mPoints[i];
        const auto &decoded = actual[i];
        requireRepeat(p.mPos.x == decoded.px && p.mPos.y == decoded.py && p.mPos.z == decoded.pz,
            "live projected positions match publication");
        requireRepeat(p.mCol.x == decoded.r && p.mCol.y == decoded.g && p.mCol.z == decoded.b,
            "live projected colour matches publication");
        requireRepeat(p.mNor.x == decoded.nx && p.mNor.y == decoded.ny && p.mNor.z == decoded.nz,
            "live projected normals match publication");
        const float extent = 1.7f * fine;
        requireRepeat(ImmCore::piQuantize::bits8(p.mAlpha) / 255.0f == decoded.alpha &&
            ImmCore::piQuantize::ibits15(ImmCore::piQuantize::bits15(p.mWidth / extent)) * extent == decoded.width,
            "live packed opacity and width match publication");
    }
    // A small first append must not shrink the grid below the extent of
    // the original, untouched stroke.
    ImmAuthoringPoint tiny[] = { actual[0], actual[0] };
    tiny[1].px += 0.001f;
    element.points = tiny;
    element.reserved = 0;
    uint64_t appended = 0;
    requireRepeat(ImmAuthoring_DrawingAppendStroke(loaded, layer, first, revisions.presented, &geometry) == 0 &&
        ImmAuthoring_Commit(loaded, &appended) == 0 && wait([&]() {
            return ImmAuthoring_GetRevisions(loaded, &revisions) == 0 && revisions.presented == appended;
        }) && ImmAuthoring_DrawingReadStroke(loaded, layer, first, appended, 0, &info, 2, points) == 0 &&
        info.biggestStroke > 0.049f, "initial imported geometry contributes to incremental scale");
    actual[1].width = 0.000173913f;
    element.points = actual;
    element.reserved = 0;
    requireRepeat(ImmAuthoring_DrawingReplaceStrokes(loaded, layer, first, revisions.presented, &zero, &geometry) == 0,
        "edit an imported stroke");
    uint64_t edited = 0;
    requireRepeat(ImmAuthoring_Commit(loaded, &edited) == 0 && wait([&]() {
        ImmAuthoringCommitStatus status{sizeof(ImmAuthoringCommitStatus), 1};
        return ImmAuthoring_GetCommitStatus(loaded, edited, &status) == 0 && status.state == IMM_AUTHORING_COMMIT_PRESENTED;
    }), "present imported stroke edit");
    uint32_t retainedId = 0;
    requireRepeat(ImmAuthoring_DrawingReadStrokeV2(loaded, layer, hold, edited, 0, &info, 2, points, &retainedId) == 0 &&
        retainedId == importedId && !std::memcmp(actual, points, sizeof(points)), "new edits retain full precision after import");
    iPlayer().UnloadAllSync();
    ImmAuthoring_ReleasePaintSave(bytes);
    std::puts("[IMM_DIRECT_PAINT] exact=1 edits=1 holds=1 rescale=1 publication=1");
}

template <typename Wait>
static void checkSplitHold(const wchar_t * fixture, const Wait & wait)
{
    auto & player = iPlayer();
    const int doc = player.Load(fixture, {false, false, true});
    requireRepeat(doc >= 0 && wait([&]() { return ImmAuthoring_Attach(doc) == IMM_AUTHORING_OK; }),
        "attach to split-hold fixture");
    player.Pause(doc);
    const auto paused = [&]() {
        Player::DocumentState state{};
        player.GetDocumentState(state, doc);
        return state.mPlaybackState == Player::PlaybackState::Paused;
    };
    requireRepeat(wait(paused), "pause split-hold fixture");
    int layer = -1, sceneRoot = -1;
    for (int i = 0; i < player.GetLayerCount(doc); ++i)
    {
        Player::LayerInfo info{};
        requireRepeat(player.GetLayerInfoByIndex(doc, i, info), "read split-hold layer");
        if (info.parentId < 0) sceneRoot = info.id;
        if (std::wcscmp(info.name, L"KeepPaint") == 0) layer = info.id;
    }
    uint64_t original = 0;
    requireRepeat(layer >= 0 && ImmAuthoring_FrameGetDrawingHandle(doc, layer, 0, &original) == IMM_AUTHORING_OK,
        "read original drawing handle");
    const auto present = [&]() {
        uint64_t revision = 0;
        requireRepeat(ImmAuthoring_Commit(doc, &revision) == IMM_AUTHORING_OK && revision, "commit drawing edit");
        requireRepeat(wait([&]() {
            ImmAuthoringCommitStatus status{};
            status.structSize = sizeof(status); status.structVersion = 1;
            const int result = ImmAuthoring_GetCommitStatus(doc, revision, &status);
            if (status.state == IMM_AUTHORING_COMMIT_REJECTED)
                std::fprintf(stderr, "[IMM_REPEAT_CABI_TEST] rejected revision=%llu result=%d object=%llu\n",
                    revision, status.result, status.object);
            requireRepeat(result == IMM_AUTHORING_OK && status.state != IMM_AUTHORING_COMMIT_REJECTED, "drawing edit status");
            return status.state == IMM_AUTHORING_COMMIT_PRESENTED;
        }), "drawing edit reaches the player");
        requireRepeat(paused(), "drawing edit preserves pause");
    };
    const auto evaluatedDrawing = [&]() -> uint64_t {
        const int count = player.GetEditableLayerStates(doc, nullptr, 0);
        requireRepeat(count > 0, "count evaluated paint layers");
        std::vector<Player::EditableLayerState> states(count);
        requireRepeat(player.GetEditableLayerStates(doc, states.data(), count) == count, "read evaluated paint layers");
        for (const auto & state : states)
        {
            if (state.id != layer || !state.visible) continue;
            uint64_t handle = 0;
            requireRepeat(ImmAuthoring_DrawingGetHandle(doc, layer, state.drawing, &handle) == IMM_AUTHORING_OK,
                "read evaluated drawing handle");
            return handle;
        }
        return 0;
    };
    const auto checkFrames = [&](const uint64_t (&table)[4]) {
        for (int frame = 0; frame < 4; ++frame)
        {
            uint64_t mapped = 0;
            requireRepeat(ImmAuthoring_FrameGetDrawingHandle(doc, layer, frame, &mapped) == IMM_AUTHORING_OK &&
                mapped == table[frame], "presented frame mapping");
            // The fixture runs at 30 fps. Seek to each frame's midpoint (12,600 ticks/second).
            const uint64_t request = player.RequestSetTime(doc, frame * 420 + 210, 0);
            requireRepeat(request != 0 && wait([&]() {
                ImmPlayer::SpawnAreaSnapshot snapshot{};
                return player.GetSpawnAreaSnapshot(doc, snapshot, 0, nullptr) >= 0 &&
                    snapshot.completedCommand == request &&
                    snapshot.commandStatus == static_cast<int>(ImmPlayer::PlaybackRequestStatus::Applied);
            }), "tracked paused seek completes");
            requireRepeat(evaluatedDrawing() == table[frame] && paused(), "paused player shows requested drawing");
        }
    };

    ImmAuthoringRevisions initial{sizeof(ImmAuthoringRevisions), 1};
    const uint8_t *unchanged = nullptr;
    uint64_t unchangedSize = 0;
    requireRepeat(ImmAuthoring_GetRevisions(doc, &initial) == 0 &&
        ImmAuthoring_SavePaintToMemory(doc, initial.presented, &unchanged, &unchangedSize) == 0,
        "save unedited document");
    FILE *input = nullptr;
    requireRepeat(_wfopen_s(&input, fixture, L"rb") == 0, "open source fixture");
    std::vector<uint8_t> bytes(unchangedSize);
    requireRepeat(fread(bytes.data(), 1, bytes.size(), input) == bytes.size() && fgetc(input) == EOF &&
        memcmp(bytes.data(), unchanged, bytes.size()) == 0, "unedited save preserves the original bytes");
    fclose(input);
    ImmAuthoring_ReleasePaintSave(unchanged);

    const uint64_t held[] = { original, original, original, original };
    requireRepeat(ImmAuthoring_FrameSequenceSetHandles(doc, layer, held, 4) == IMM_AUTHORING_OK, "queue four-frame hold");
    present();
    checkFrames(held);
    uint64_t blankDrawing = 0;
    requireRepeat(ImmAuthoring_DrawingCreate(doc, layer, &blankDrawing) == 0, "reserve blank drawing");
    ImmAuthoringDrawingGeometry blankGeometry{ sizeof(ImmAuthoringDrawingGeometry), 1, 0, 0, nullptr, 1, 0, 0, 0 };
    requireRepeat(ImmAuthoring_DrawingSetGeometry(doc, layer, blankDrawing, &blankGeometry) == 0,
        "initialise blank drawing for new exposures");
    const uint64_t withBlank[] = { original, blankDrawing, original, original };
    requireRepeat(ImmAuthoring_FrameSequenceSetHandles(doc, layer, withBlank, 4) == 0, "map blank drawing");
    present();
    checkFrames(withBlank);
    ImmAuthoringRevisions blankRevision{ sizeof(ImmAuthoringRevisions), 1 };
    ImmAuthoringStrokeInfo blankInfo{ sizeof(ImmAuthoringStrokeInfo), 1 };
    requireRepeat(ImmAuthoring_GetRevisions(doc, &blankRevision) == 0 &&
        ImmAuthoring_DrawingReadStroke(doc, layer, blankDrawing, blankRevision.presented,
            UINT32_MAX, &blankInfo, 0, nullptr) == 0 && blankInfo.strokeCount == 0, "blank starts empty");
    requireRepeat(ImmAuthoring_DrawingSetGeometry(doc, layer, original, &blankGeometry) == IMM_AUTHORING_INVALID_ARGUMENT,
        "blank initialisation cannot clear a published drawing");

    uint64_t edited = 0;
    requireRepeat(ImmAuthoring_DrawingCreate(doc, layer, &edited) == IMM_AUTHORING_OK &&
        edited != 0 && edited != original, "reserve split drawing");
    ImmAuthoringPoint points[2]{};
    for (auto & point : points)
    {
        point.ny = 1; point.dx = 1; point.r = 1; point.alpha = 1; point.width = 0.05f;
    }
    points[1].px = 1; points[1].length = 1;
    const ImmAuthoringElementGeometry strokes[] = {
        { sizeof(ImmAuthoringElementGeometry), 1, 2, 1, 2, 0, points },
        { sizeof(ImmAuthoringElementGeometry), 1, 4, 1, 2, 0, points },
    };
    ImmAuthoringDrawingGeometry geometry{ sizeof(ImmAuthoringDrawingGeometry), 1, 2, 0, strokes, 2, 0, 0, 0 };
    auto splitGeometry = geometry;
    splitGeometry.colorSpace = 1;
    splitGeometry.flipped = 1;
    requireRepeat(ImmAuthoring_DrawingSetGeometry(doc, layer, edited, &splitGeometry) == IMM_AUTHORING_OK, "queue split stroke");
    const uint64_t split[] = { original, original, edited, edited };
    requireRepeat(ImmAuthoring_FrameSequenceSetHandles(doc, layer, split, 4) == IMM_AUTHORING_OK, "queue split mappings");
    uint64_t beforeCommit = 0;
    requireRepeat(ImmAuthoring_FrameGetDrawingHandle(doc, layer, 3, &beforeCommit) == IMM_AUTHORING_OK &&
        beforeCommit == original, "queued split remains unpublished");
    present();
    requireRepeat(evaluatedDrawing() == edited, "split appears at the paused playhead without seeking");
    const int costCount = GetPaintLayerCosts(doc, nullptr, 0);
    requireRepeat(costCount > 0 && GetPaintLayerCosts(-1, nullptr, 0) < 0, "size paint cost snapshot");
    std::vector<Player::PaintLayerCost> costs(costCount);
    requireRepeat(GetPaintLayerCosts(doc, costs.data(), costCount) == costCount, "read paint cost snapshot");
    bool foundCost = false;
    for (const auto & cost : costs)
        if (cost.layer == layer)
            foundCost = cost.drawCalls == 2 && cost.strokes == 2 && cost.triangles == (7 + 4) * 2;
    requireRepeat(foundCost, "count only the exposed drawing, once per packed brush chunk");
    const auto listed = [&]() {
        const int size = GetPaintLayerCosts(doc, costs.data(), costCount);
        requireRepeat(size >= 0 && size <= costCount, "stable paint layer snapshot capacity");
        for (int i = 0; i < size; ++i) if (costs[i].layer == layer) return true;
        return false;
    };
    requireRepeat(player.SetLayerVisible(doc, layer, false) && wait([&]() { return !listed(); }),
        "hidden layer leaves the cost snapshot");
    requireRepeat(player.ClearLayerVisibilityOverride(doc, layer) && wait(listed),
        "restored layer returns to the cost snapshot");
    checkFrames(split);
    ImmAuthoringRevisions colorRevision{};
    colorRevision.structSize = sizeof(colorRevision);
    colorRevision.structVersion = IMM_AUTHORING_STRUCT_VERSION_1;
    requireRepeat(ImmAuthoring_GetRevisions(doc, &colorRevision) == IMM_AUTHORING_OK &&
        colorRevision.presented > 0, "read the drawing revision before recolor");
    const float colors[] = { 0, 1, 0, 1, 0, 1, 0, 1, 0, 0, 1, 1, 1, 0, 0, 1 };
    ImmAuthoringStrokeInfo readInfo{ sizeof(ImmAuthoringStrokeInfo), 1 };
    ImmAuthoringPoint readPoints[2]{};
    const auto readStroke = [&](uint64_t handle, uint64_t revision, uint32_t index, uint32_t capacity) {
        return ImmAuthoring_DrawingReadStroke(doc, layer, handle, revision, index, &readInfo,
            capacity, capacity ? readPoints : nullptr);
    };
    requireRepeat(readStroke(edited, colorRevision.presented, UINT32_MAX, 0) == 0 &&
        readInfo.colorSpace == 1 && readInfo.flipped == 1 && readInfo.pointCount == 0,
        "drawing metadata retains packing defaults without copying stroke points");
    const uint32_t eraseAll[] = { 0, 1 };
    requireRepeat(ImmAuthoring_DrawingEraseStrokes(doc, layer, edited, colorRevision.presented,
        eraseAll, 2, geometry.biggestStroke) == IMM_AUTHORING_OK, "erase all strokes on linked frames");
    present();
    checkFrames(split);
    requireRepeat(ImmAuthoring_GetRevisions(doc, &colorRevision) == 0 &&
        readStroke(edited, colorRevision.presented, UINT32_MAX, 0) == 0 && readInfo.strokeCount == 0,
        "published blank drawing retains its handle");
    const auto queueAnimation = [&]() {
        requireRepeat(ImmAuthoring_DrawingSetGeometry(doc, layer, edited, &geometry) == 0 &&
            ImmAuthoring_DrawingSetGeometry(doc, layer, blankDrawing, &geometry) == 0, "queue two animated drawings");
    };
    queueAnimation();
    const auto rejectBatch = [&]() {
        uint64_t rejectedAnimation = 0;
        requireRepeat(ImmAuthoring_Commit(doc, &rejectedAnimation) == 0, "seal animated stroke");
        _putenv_s("IMM_LIVE_EDIT_FAIL_PRESENT", "1");
        requireRepeat(wait([&]() {
            ImmAuthoringCommitStatus status{};
            status.structSize = sizeof(status); status.structVersion = 1;
            return ImmAuthoring_GetCommitStatus(doc, rejectedAnimation, &status) == 0 &&
                status.state == IMM_AUTHORING_COMMIT_REJECTED;
        }), "animated stroke fails before publication");
        _putenv_s("IMM_LIVE_EDIT_FAIL_PRESENT", "");
    };
    rejectBatch();
    for (auto id : { edited, blankDrawing })
        requireRepeat(readStroke(id, colorRevision.presented, UINT32_MAX, 0) == 0 &&
            readInfo.strokeCount == 0, "failed animated stroke leaves both frames intact");
    queueAnimation();
    present();
    requireRepeat(ImmAuthoring_GetRevisions(doc, &colorRevision) == 0, "animated stroke revision");
    for (auto id : { edited, blankDrawing })
        requireRepeat(readStroke(id, colorRevision.presented, UINT32_MAX, 0) == 0 &&
            readInfo.strokeCount == 2, "animated drawings visible at the same revision");
    requireRepeat(ImmAuthoring_DrawingEraseStrokes(doc, layer, blankDrawing, colorRevision.presented,
        eraseAll, 2, geometry.biggestStroke) == IMM_AUTHORING_OK, "restore empty drawing");
    std::puts("[IMM_ANIMATED_BRUSH] simultaneous=1 rollback=1");
    present();
    checkFrames(split);
    requireRepeat(ImmAuthoring_GetRevisions(doc, &colorRevision) == 0, "read restored revision");
    const auto beforeColor = colorRevision.presented;
    requireRepeat(readStroke(original, beforeColor, 0, 0) == 0 && readInfo.pointCount >= 2,
        "read imported stroke metadata");
    requireRepeat(readStroke(edited, beforeColor, 0, 1) == IMM_AUTHORING_INVALID_ARGUMENT &&
        readStroke(edited, beforeColor, 0, 2) == 0 && readInfo.strokeCount == 2 &&
        readPoints[0].r == 1 && readPoints[1].px == 1, "read split drawing points with checked capacity");
    const ImmAuthoringStrokeColorEdit colorEdits[] = { { 1, 2 }, { 0, 2 } };
    const ImmAuthoringStrokeColorEdit invalidEdits[] = { { 1, 2 }, { 2, 2 } };
    requireRepeat(ImmAuthoring_DrawingSetStrokeColorBatch(doc, layer, edited, colorRevision.presented - 1,
        2, colorEdits, 16, colors) == IMM_AUTHORING_INVALID_STATE, "reject a stale recolor batch");
    requireRepeat(ImmAuthoring_DrawingSetStrokeColorBatch(doc, layer, edited, colorRevision.presented,
        2, invalidEdits, 16, colors) == IMM_AUTHORING_VALIDATION_FAILED, "reject a partially invalid recolor batch");
    requireRepeat(ImmAuthoring_DrawingSetStrokeColorBatch(doc, layer, edited, colorRevision.presented,
        2, colorEdits, 16, colors) == IMM_AUTHORING_OK, "queue a mixed-brush recolor batch");
    present();
    requireRepeat(evaluatedDrawing() == edited, "recolor preserves the drawing at the paused playhead");
    std::puts("[IMM_COLOR_BATCH_CABI_TEST] pass=1 mixedBrushes=1 staleRejected=1 invalidRangeRejected=1 stableDrawing=1");
    requireRepeat(ImmAuthoring_GetRevisions(doc, &colorRevision) == IMM_AUTHORING_OK, "read revision before append");
    requireRepeat(readStroke(edited, beforeColor, 0, 2) == IMM_AUTHORING_INVALID_STATE &&
        readStroke(edited, colorRevision.presented, 0, 2) == 0 && readPoints[0].b == 1 &&
        readPoints[1].r == 1, "read partial stroke colour at the matching revision");
    const float red[] = { 1, 0, 0, 1, 1, 0, 0, 1 };
    for (const float *replay : { red, colors + 8 })
    {
        requireRepeat(ImmAuthoring_DrawingSetStrokeColorBatch(doc, layer, edited, colorRevision.presented,
            1, colorEdits + 1, 8, replay) == IMM_AUTHORING_OK, "queue single-stroke colour replay");
        present();
        checkFrames(split);
        requireRepeat(ImmAuthoring_GetRevisions(doc, &colorRevision) == 0 &&
            readStroke(edited, colorRevision.presented, 0, 2) == 0 &&
            readPoints[0].r == replay[0] && readPoints[0].b == replay[2] && readPoints[1].r == 1,
            "undo and redo partial colour without changing the hold");
    }
    const uint8_t *saved = nullptr;
    uint64_t savedSize = 0;
    requireRepeat(ImmAuthoring_SavePaintToMemory(doc, beforeColor, &saved, &savedSize) ==
        IMM_AUTHORING_INVALID_STATE && !saved && !savedSize, "reject stale paint save");
    ImmAuthoringKey savedKey{sizeof(ImmAuthoringKey), 1};
    savedKey.property = IMM_AUTHORING_ANIM_PROPERTY_OPACITY;
    savedKey.floatValue = 0.75f;
    requireRepeat(ImmAuthoring_KeySet(doc, layer, &savedKey) == 0, "queue opacity for saving");
    present();
    savedKey.property = IMM_AUTHORING_ANIM_PROPERTY_DRAW_IN_TIME;
    savedKey.doubleValue = 0.123456789012345;
    requireRepeat(ImmAuthoring_KeySet(doc, layer, &savedKey) == 0, "queue draw-in time for saving");
    present();
    requireRepeat(ImmAuthoring_GetRevisions(doc, &colorRevision) == 0, "read keyed revision");
    const auto saveResult = ImmAuthoring_SavePaintToMemory(doc, colorRevision.presented, &saved, &savedSize);
    if (saveResult) std::fprintf(stderr, "paint save result %d\n", saveResult);
    requireRepeat(saveResult == 0 && saved && savedSize, "serialize split hold with changed colours");
    FILE *output = nullptr;
    requireRepeat(_wfopen_s(&output, L"paint-save.imm", L"wb") == 0 &&
        fwrite(saved, 1, savedSize, output) == savedSize && fclose(output) == 0, "write paint save");
    ImmAuthoring_ReleasePaintSave(saved);
    const int reopened = player.Load(L"paint-save.imm", {false, false, true});
    requireRepeat(reopened >= 0 && wait([&]() { return ImmAuthoring_Attach(reopened) == 0; }),
        "reopen saved document");
    uint64_t handles[4]{};
    for (int frame = 0; frame < 4; ++frame)
        requireRepeat(ImmAuthoring_FrameGetDrawingHandle(reopened, layer, frame, &handles[frame]) == 0,
            "read reopened exposure");
    requireRepeat(handles[0] == handles[1] && handles[2] == handles[3] && handles[0] != handles[2],
        "preserve shared drawing identities on both sides of split");
    ImmAuthoringRevisions loadedRevision{sizeof(ImmAuthoringRevisions), 1};
    requireRepeat(ImmAuthoring_GetRevisions(reopened, &loadedRevision) == 0 &&
        ImmAuthoring_DrawingReadStroke(reopened, layer, handles[2], loadedRevision.presented, 0,
            &readInfo, 2, readPoints) == 0 && readInfo.strokeCount == 2 && readPoints[0].b > 0.99f &&
            readPoints[1].r > 0.99f && readPoints[1].px > 0.99f, "reopen edited points and colour");
    ImmAuthoringKey restored{sizeof(ImmAuthoringKey), 1};
    requireRepeat(ImmAuthoring_KeyGet(reopened, layer, IMM_AUTHORING_ANIM_PROPERTY_OPACITY, 0, &restored) == 0 &&
        restored.floatValue == 0.75f && ImmAuthoring_KeyGet(reopened, layer,
        IMM_AUTHORING_ANIM_PROPERTY_DRAW_IN_TIME, 0, &restored) == 0 &&
        restored.doubleValue == savedKey.doubleValue, "reopen both edited key tracks");
    std::puts("[IMM_PAINT_SAVE_TEST] pass=1");
    ImmAuthoringDrawingGeometry append = geometry;
    append.elementCount = 1;
    append.biggestStroke = .05f; // A host can supply its stroke width, not the stored packing scale.
    requireRepeat(ImmAuthoring_DrawingAppendStroke(doc, layer, edited, colorRevision.presented - 1, &append) ==
        IMM_AUTHORING_INVALID_STATE, "reject stale append revision");
    requireRepeat(ImmAuthoring_DrawingAppendStroke(doc, layer, edited, colorRevision.presented, &append) ==
        IMM_AUTHORING_OK, "queue one appended stroke");
    present();
    requireRepeat(evaluatedDrawing() == edited, "append preserves the drawing at the paused playhead");
    checkFrames(split);
    requireRepeat(ImmAuthoring_GetRevisions(doc, &colorRevision) == IMM_AUTHORING_OK &&
        ImmAuthoring_DrawingAppendStroke(doc, layer, edited, colorRevision.presented, &append) == IMM_AUTHORING_OK,
        "queue a second append on the same held drawing");
    present();
    requireRepeat(ImmAuthoring_GetRevisions(doc, &colorRevision) == IMM_AUTHORING_OK &&
        ImmAuthoring_DrawingRemoveAppendedStroke(doc, layer, edited, colorRevision.presented, 3) == IMM_AUTHORING_OK,
        "undo the second append");
    present();
    requireRepeat(ImmAuthoring_GetRevisions(doc, &colorRevision) == IMM_AUTHORING_OK, "read revision before undo append");
    requireRepeat(ImmAuthoring_DrawingRemoveAppendedStroke(doc, layer, edited, colorRevision.presented - 1, 2) ==
        IMM_AUTHORING_INVALID_STATE, "reject stale undo append revision");
    requireRepeat(ImmAuthoring_DrawingRemoveAppendedStroke(doc, layer, edited, colorRevision.presented, 2) ==
        IMM_AUTHORING_OK, "queue removal of the appended stroke");
    present();
    requireRepeat(evaluatedDrawing() == edited, "undo append preserves the paused drawing");
    checkFrames(split);
    std::puts("[IMM_STROKE_APPEND_CABI_TEST] pass=1 stableDrawing=1 hold=1 staleRejected=1 consecutiveUndo=1");
    requireRepeat(ImmAuthoring_GetRevisions(doc, &colorRevision) == IMM_AUTHORING_OK,
        "read revision before indexed erase");
    requireRepeat(ImmAuthoring_DrawingEraseStroke(doc, layer, edited, colorRevision.presented - 1, 0,
        geometry.biggestStroke) == IMM_AUTHORING_INVALID_STATE, "reject stale indexed erase");
    requireRepeat(ImmAuthoring_DrawingEraseStroke(doc, layer, edited, colorRevision.presented, 0,
        append.biggestStroke) == IMM_AUTHORING_OK, "queue indexed erase below the stored packing scale");
    present();
    requireRepeat(evaluatedDrawing() == edited, "indexed erase preserves the paused drawing");
    checkFrames(split);

    requireRepeat(ImmAuthoring_GetRevisions(doc, &colorRevision) == IMM_AUTHORING_OK,
        "read revision before indexed restore");
    ImmAuthoringDrawingGeometry insert = append;
    requireRepeat(ImmAuthoring_DrawingInsertStroke(doc, layer, edited, colorRevision.presented - 1, 0, &insert)
        == IMM_AUTHORING_INVALID_STATE, "reject stale indexed insertion");
    requireRepeat(ImmAuthoring_DrawingInsertStroke(doc, layer, edited, colorRevision.presented, 0, &insert)
        == IMM_AUTHORING_OK, "restore the erased stroke at its original index");
    present();
    requireRepeat(evaluatedDrawing() == edited, "indexed insertion preserves the paused drawing");
    checkFrames(split);
    std::puts("[IMM_STROKE_SECTION_CABI_TEST] pass=1 stableDrawing=1 hold=1 staleRejected=1");
    requireRepeat(ImmAuthoring_GetRevisions(doc, &colorRevision) == IMM_AUTHORING_OK, "revision before transform");
    const uint32_t indices[] = { 0, 1 }, duplicate[] = { 0, 0 };
    points[0].py = points[1].py = 3.0f;
    points[1].px = points[1].length = 2.0f;
    requireRepeat(ImmAuthoring_DrawingReplaceStrokes(doc, layer, edited, colorRevision.presented - 1,
        indices, &geometry) == IMM_AUTHORING_INVALID_STATE, "reject stale transform");
    requireRepeat(ImmAuthoring_DrawingReplaceStrokes(doc, layer, edited, colorRevision.presented,
        duplicate, &geometry) == IMM_AUTHORING_INVALID_ARGUMENT, "reject duplicate transform targets");
    requireRepeat(ImmAuthoring_DrawingReplaceStrokes(doc, layer, edited, colorRevision.presented,
        indices, &geometry) == IMM_AUTHORING_OK, "transform two strokes in one commit");
    ImmAuthoringLayerProperties basePose{sizeof(ImmAuthoringLayerProperties), 1};
    ImmAuthoringLayerPivot origin{sizeof(ImmAuthoringLayerPivot), 1};
    requireRepeat(ImmAuthoring_LayerGetProperties(doc, layer, &basePose) == 0 &&
        ImmAuthoring_LayerGetPivot(doc, layer, &origin) == 0, "read drawing coordinate system");
    auto newPose = basePose;
    auto newPivot = origin;
    newPose.tx += 0.5f;
    newPivot.tx -= 0.5f;
    newPose.updateMask = IMM_AUTHORING_LAYER_PROPERTY_OPACITY;
    requireRepeat(ImmAuthoring_LayerSetProperties(doc, layer, &newPose) != 0, "exclude opacity from drawing batch");
    newPose.updateMask = IMM_AUTHORING_LAYER_PROPERTY_TRANSFORM;
    requireRepeat(ImmAuthoring_LayerSetProperties(doc, layer, &newPose) == 0 &&
        ImmAuthoring_LayerSetPivot(doc, layer, &newPivot) == 0 &&
        ImmAuthoring_LayerGetProperties(doc, layer, &basePose) == 0 && basePose.tx != newPose.tx &&
        ImmAuthoring_LayerGetPivot(doc, layer, &origin) == 0 && origin.tx != newPivot.tx,
        "drawing coordinate change stays private");
    present();
    requireRepeat(ImmAuthoring_LayerGetProperties(doc, layer, &basePose) == 0 && basePose.tx == newPose.tx &&
        ImmAuthoring_LayerGetPivot(doc, layer, &origin) == 0 && origin.tx == newPivot.tx,
        "present drawing coordinate change with geometry");
    requireRepeat(evaluatedDrawing() == edited, "transformed drawing keeps the same handle");

    // Changing a keyed drawing's coordinates must preserve each key * pivot.
    ImmAuthoringKey poseKey{sizeof(ImmAuthoringKey), 1};
    poseKey.property = IMM_AUTHORING_ANIM_PROPERTY_TRANSFORM;
    poseKey.interpolation = IMM_AUTHORING_INTERPOLATION_LINEAR;
    poseKey.qw = poseKey.scale = 1.0f;
    for (int i = 0; i < 2; ++i)
    {
        poseKey.timeSeconds = i;
        poseKey.tx = 1.0f + i;
        requireRepeat(ImmAuthoring_KeySet(doc, layer, &poseKey) == 0, "prepare keyed origin");
    }
    present();
    auto checkOriginKeys = [&](float offset) {
        for (int i = 0; i < 2; ++i)
        {
            ImmAuthoringKey key{sizeof(ImmAuthoringKey), 1};
            requireRepeat(ImmAuthoring_KeyGet(doc, layer, poseKey.property, i, &key) == 0 &&
                key.timeSeconds == i && key.interpolation == poseKey.interpolation &&
                key.tx == 1.0f + i + offset, "keyed origin timing, curve and position");
        }
    };
    for (float shift : {-0.5f, 0.0f})
    {
        auto pose = newPose;
        auto pivot = newPivot;
        pose.tx += shift;
        pivot.tx -= shift;
        requireRepeat(ImmAuthoring_GetRevisions(doc, &colorRevision) == 0 &&
            ImmAuthoring_DrawingReplaceStrokes(doc, layer, edited, colorRevision.presented, indices, &geometry) == 0 &&
            ImmAuthoring_LayerSetProperties(doc, layer, &pose) == 0 &&
            ImmAuthoring_LayerSetPivot(doc, layer, &pivot) == 0, "queue keyed origin and undo");
        checkOriginKeys(-0.5f - shift);
        present();
        checkOriginKeys(shift);
    }
    requireRepeat(ImmAuthoring_KeyRemove(doc, layer, poseKey.property, 0.0) == 0 &&
        ImmAuthoring_KeyRemove(doc, layer, poseKey.property, 1.0) == 0, "remove origin test keys");
    present();
    checkFrames(split);
    std::puts("[IMM_TRANSFORM_CABI_TEST] pass=1 mixedBrushes=1 hold=1 staleRejected=1");

    const uint32_t sparse[] = {0, 3};
    requireRepeat(ImmAuthoring_GetRevisions(doc, &colorRevision) == IMM_AUTHORING_OK, "revision before duplicate");
    requireRepeat(ImmAuthoring_DrawingInsertStrokes(doc, layer, edited, colorRevision.presented,
        duplicate, &geometry) == IMM_AUTHORING_INVALID_ARGUMENT, "reject duplicate insertion targets");
    requireRepeat(ImmAuthoring_DrawingInsertStrokes(doc, layer, edited, colorRevision.presented,
        sparse, &geometry) == IMM_AUTHORING_OK, "insert a selection");
    present();
    requireRepeat(ImmAuthoring_DrawingEraseStrokes(doc, layer, edited, colorRevision.presented,
        sparse, 2, append.biggestStroke) == IMM_AUTHORING_INVALID_STATE, "reject stale selection erase");
    requireRepeat(ImmAuthoring_GetRevisions(doc, &colorRevision) == IMM_AUTHORING_OK, "revision before erase");
    requireRepeat(ImmAuthoring_DrawingEraseStrokes(doc, layer, edited, colorRevision.presented,
        duplicate, 2, append.biggestStroke) == IMM_AUTHORING_INVALID_ARGUMENT, "reject repeated erase indices");
    requireRepeat(ImmAuthoring_DrawingEraseStrokes(doc, layer, edited, colorRevision.presented,
        sparse, 2, append.biggestStroke) == IMM_AUTHORING_OK, "erase a selection");
    present();
    requireRepeat(evaluatedDrawing() == edited, "selection edits preserve the paused drawing");
    checkFrames(split);
    std::puts("[IMM_BATCH_CABI_TEST] pass=1 hold=1 staleRejected=1");

    const uint32_t halves[] = { 0, 2 };
    requireRepeat(ImmAuthoring_DrawingSpliceStrokes(doc, layer, edited, colorRevision.presented,
        indices, 1, halves, &geometry) == IMM_AUTHORING_INVALID_STATE, "reject stale split");
    requireRepeat(ImmAuthoring_GetRevisions(doc, &colorRevision) == IMM_AUTHORING_OK, "revision before split");
    requireRepeat(ImmAuthoring_DrawingSpliceStrokes(doc, layer, edited, colorRevision.presented,
        indices, 1, duplicate, &geometry) == IMM_AUTHORING_INVALID_ARGUMENT, "reject repeated output indices");
    requireRepeat(ImmAuthoring_DrawingSpliceStrokes(doc, layer, edited, colorRevision.presented,
        indices, 1, halves, &geometry) == IMM_AUTHORING_OK, "split one stroke into two");
    present();
    requireRepeat(ImmAuthoring_GetRevisions(doc, &colorRevision) == IMM_AUTHORING_OK, "revision before join");
    requireRepeat(readStroke(edited, colorRevision.presented, 0, 2) == 0 && readInfo.strokeCount == 3 &&
        readInfo.brush == strokes[0].brush && readStroke(edited, colorRevision.presented, 2, 2) == 0 &&
        readInfo.brush == strokes[1].brush, "read split strokes in final drawing order");
    requireRepeat(ImmAuthoring_DrawingSpliceStrokes(doc, layer, edited, colorRevision.presented,
        halves, 2, indices, &append) == IMM_AUTHORING_OK, "join two strokes into one");
    present();
    requireRepeat(evaluatedDrawing() == edited, "splice preserves the paused drawing");
    checkFrames(split);
    std::puts("[IMM_SPLICE_CABI_TEST] pass=1 hold=1 staleRejected=1");

    requireRepeat(ImmAuthoring_FrameSequenceSetHandles(doc, layer, held, 4) == IMM_AUTHORING_OK &&
        ImmAuthoring_DrawingDestroy(doc, layer, edited) == IMM_AUTHORING_OK, "queue undo of split");
    present();
    requireRepeat(evaluatedDrawing() == original, "undo appears at the paused playhead without seeking");
    checkFrames(held);
    std::puts("[IMM_SPLIT_HOLD_CABI_TEST] pausedScrub=12 geometryAndTableAtomic=1 undo=1");
    requireRepeat(ImmAuthoring_LayerSetName(doc, layer, "Changed", 7) == 0, "queue layer rename");
    present();
    ImmAuthoringLayerProperties props{sizeof(ImmAuthoringLayerProperties), 1};
    props.updateMask = IMM_AUTHORING_LAYER_PROPERTY_OPACITY | IMM_AUTHORING_LAYER_PROPERTY_TRANSFORM;
    props.tx = 3.5f;
    props.qw = props.scale = 1;
    props.opacity = 0.375f;
    ImmAuthoringLayerPivot pivot{sizeof(ImmAuthoringLayerPivot), 1};
    pivot.qw = pivot.scale = 1;
    pivot.ty = 0.25f;
    requireRepeat(ImmAuthoring_LayerSetPivot(doc, layer, &pivot) == 0, "edit pivot");
    present();
    requireRepeat(ImmAuthoring_LayerSetProperties(doc, layer, &props) == 0, "edit base opacity");
    present();
    int group = -1, child = -1, spawn = -1, removed = -1;
    requireRepeat(ImmAuthoring_LayerCreate(doc, sceneRoot, IMM_AUTHORING_LAYER_GROUP, "Saved", 5, &group) == 0,
        "create saved group");
    present();
    requireRepeat(ImmAuthoring_LayerReparent(doc, layer, group, 0) == 0, "reparent original paint");
    present();
    requireRepeat(ImmAuthoring_LayerCreate(doc, group, IMM_AUTHORING_LAYER_PAINT, "New", 3, &child) == 0,
        "create saved paint");
    present();
    uint64_t childHandle = 0, restoredHandle = 0;
    uint64_t retainedBytes = 0;
    requireRepeat(ImmAuthoring_GetPaintLayerHistoryBytes(doc, child, &retainedBytes) == 0 && retainedBytes > 0,
        "account for the retained paint layer");
    requireRepeat(ImmAuthoring_FrameGetDrawingHandle(doc, child, 0, &childHandle) == 0 &&
        ImmAuthoring_PaintLayerHistory(doc, child, 1) == 0 &&
        ImmAuthoring_FrameGetDrawingHandle(doc, child, 0, &restoredHandle) == 0 && restoredHandle == childHandle,
        "layer remains published until suspension");
    present();
    requireRepeat(ImmAuthoring_FrameGetDrawingHandle(doc, child, 0, &restoredHandle) != 0 &&
        ImmAuthoring_PaintLayerHistory(doc, child, 2) == 0, "suspended layer is absent from the document");
    present();
    requireRepeat(ImmAuthoring_FrameGetDrawingHandle(doc, child, 0, &restoredHandle) == 0 &&
        restoredHandle == childHandle, "restore original drawing handle");
    uint64_t groupBytes = 0, firstHandle = 0;
    requireRepeat(ImmAuthoring_GetPaintLayerHistoryBytes(doc, group, &groupBytes) == 0 &&
        groupBytes > retainedBytes && ImmAuthoring_FrameGetDrawingHandle(doc, layer, 0, &firstHandle) == 0 &&
        ImmAuthoring_PaintLayerHistory(doc, group, 1) == 0, "suspend group and both paint children");
    present();
    requireRepeat(ImmAuthoring_FrameGetDrawingHandle(doc, layer, 0, &restoredHandle) != 0 &&
        ImmAuthoring_FrameGetDrawingHandle(doc, child, 0, &restoredHandle) != 0 &&
        ImmAuthoring_PaintLayerHistory(doc, group, 2) == 0, "suspended descendants are absent");
    present();
    requireRepeat(ImmAuthoring_FrameGetDrawingHandle(doc, layer, 0, &restoredHandle) == 0 &&
        restoredHandle == firstHandle && ImmAuthoring_FrameGetDrawingHandle(doc, child, 0, &restoredHandle) == 0 &&
        restoredHandle == childHandle, "restore both descendant drawing handles");
    requireRepeat(ImmAuthoring_LayerCreateAt(doc, group, IMM_AUTHORING_LAYER_GROUP, 3, "Deleted", 7, &removed)
        == IMM_AUTHORING_INVALID_ARGUMENT, "reject insertion past the last child");
    requireRepeat(ImmAuthoring_LayerCreateAt(doc, group, IMM_AUTHORING_LAYER_GROUP, 1, "Deleted", 7, &removed) == 0,
        "insert disposable group between the paint layers");
    present();
    int orderedChildren = 0;
    for (int i = 0; i < player.GetLayerCount(doc); ++i)
    {
        Player::LayerInfo item{};
        requireRepeat(player.GetLayerInfoByIndex(doc, i, item), "read inserted hierarchy");
        if (item.parentId != group) continue;
        const int expected[] = { layer, removed, child };
        requireRepeat(orderedChildren < 3 && item.id == expected[orderedChildren], "preserve sibling order");
        ++orderedChildren;
    }
    requireRepeat(orderedChildren == 3, "publish exactly one new child");
    float bgR = 0, bgG = 0, bgB = 0;
    requireRepeat(ImmAuthoring_GetBackgroundColor(doc, &bgR, &bgG, &bgB) == 0, "read document background");
    requireRepeat(ImmAuthoring_SetBackgroundColor(doc, -1, 0, 0) == IMM_AUTHORING_INVALID_ARGUMENT,
        "reject invalid background");
    requireRepeat(ImmAuthoring_SetBackgroundColor(doc, 0.125f, 0.25f, 0.5f) == 0, "queue document background");
    float oldR = 0, oldG = 0, oldB = 0;
    requireRepeat(ImmAuthoring_GetBackgroundColor(doc, &oldR, &oldG, &oldB) == 0 &&
        oldR == bgR && oldG == bgG && oldB == bgB, "hide unpublished background");
    present();
    const auto checkBackground = [&](int id) {
        return ImmAuthoring_GetBackgroundColor(id, &bgR, &bgG, &bgB) == 0 &&
            bgR == 0.125f && bgG == 0.25f && bgB == 0.5f;
    };
    requireRepeat(checkBackground(doc), "publish document background");
    requireRepeat(ImmGetActiveSourceChannels(doc) == 0 && ImmGetActiveSourceChannels(-1) < 0,
        "distinguish a silent scene from an unavailable source count");
    ImmCameraLensV1 lenses[] = {{group, 52, 1.5f}, {sceneRoot, 75, 2}, {removed, 30, 1}};
    ImmCameraCutV1 cuts[] = {{100, sceneRoot, 0}, {200, removed, 0}};
    requireRepeat(ImmAuthoring_SetCameraTrackV1(doc, child, lenses, 3, cuts, 2) == IMM_AUTHORING_INVALID_ARGUMENT,
        "reject missing default camera");
    requireRepeat(ImmAuthoring_SetCameraTrackV1(doc, group, lenses, 3, cuts, 2) == 0, "queue camera track");
    present();
    const int32_t rateLayers[] = {layer, child};
    const uint32_t invalidRates[] = {25, 23};
    const uint32_t paintRates[] = {25, 28};
    requireRepeat(ImmAuthoring_PaintSetFrameRates(doc, rateLayers, invalidRates, 2) == IMM_AUTHORING_INVALID_ARGUMENT,
        "reject an invalid second frame rate before queuing either layer");
    requireRepeat(ImmAuthoring_PaintSetFrameRates(doc, rateLayers, paintRates, 2) == 0,
        "retime imported and newly created paint in one edit");
    present();
    requireRepeat(ImmAuthoring_LayerDestroy(doc, removed) == 0, "delete group before save");
    present();
    requireRepeat(ImmAuthoring_LayerCreate(doc, group, IMM_AUTHORING_LAYER_SPAWN_AREA, "Start", 5, &spawn) == 0,
        "create saved spawn");
    present();
    ImmAuthoringSpawnArea area{sizeof(ImmAuthoringSpawnArea), 1};
    requireRepeat(ImmAuthoring_SpawnAreaGet(doc, spawn, &area) == 0, "read spawn");
    area.translationMask = 5;
    area.tx = 2.5f;
    requireRepeat(ImmAuthoring_SpawnAreaSet(doc, spawn, &area) == 0, "edit spawn");
    present();
    int32_t eyeLayer = -1;
    requireRepeat(ImmAuthoring_LayerCreate(doc, sceneRoot, IMM_AUTHORING_LAYER_SPAWN_AREA,
        "Eye", 3, &eyeLayer) == 0, "create second viewpoint");
    present();
    area.trackingLevel = IMM_AUTHORING_SPAWN_TRACKING_EYE;
    area.tx = -1.5f;
    requireRepeat(ImmAuthoring_SpawnAreaSet(doc, eyeLayer, &area) == 0, "position eye-level viewpoint");
    present();
    // One indexed PNG pixel, palette RGB 11 22 33 and tRNS alpha 80 (hex).
    const uint8_t picturePng[] = {
        137, 80, 78, 71, 13, 10, 26, 10, 0, 0, 0, 13, 73, 72, 68, 82,
        0, 0, 0, 1, 0, 0, 0, 1, 1, 3, 0, 0, 0, 37, 219, 86,
        202, 0, 0, 0, 3, 80, 76, 84, 69, 17, 34, 51, 162, 252, 211, 171,
        0, 0, 0, 1, 116, 82, 78, 83, 128, 173, 94, 91, 70, 0, 0, 0,
        10, 73, 68, 65, 84, 120, 156, 99, 96, 0, 0, 0, 2, 0, 1, 72,
        175, 164, 113, 0, 0, 0, 0, 73, 69, 78, 68, 174, 66, 96, 130,
    };
    auto thumbnailMatches = [&](int id, int layerId) {
        for (int i = 0; i < player.GetSpawnAreaCount(id); ++i)
        {
            if (ImmAuthoring_GetSpawnAreaLayerId(id, i) != layerId) continue;
            auto image = player.GetSpawnAreaScreenshot(id, i);
            if (!image || image->GetXRes() != 1 || image->GetYRes() != 1) return false;
            auto bytes = static_cast<const uint8_t *>(image->GetData(0));
            return bytes && bytes[0] == 17 && bytes[1] == 34 && bytes[2] == 51;
        }
        return false;
    };
    requireRepeat(ImmAuthoring_SpawnAreaSetThumbnail(doc, spawn, picturePng, 8) ==
        IMM_AUTHORING_INVALID_ARGUMENT, "reject truncated thumbnail");
    requireRepeat(ImmAuthoring_SpawnAreaSetThumbnail(doc, spawn, picturePng, sizeof(picturePng)) == 0,
        "queue viewpoint thumbnail");
    present();
    requireRepeat(thumbnailMatches(doc, spawn), "present viewpoint thumbnail");
    int32_t pictureId = -1;
    requireRepeat(ImmAuthoring_PictureCreate2D(doc, sceneRoot, -1, "Reference", 9, picturePng,
        sizeof(picturePng), &pictureId) == 0, "queue indexed reference picture");
    present();
    uint32_t picturePixel = 0;
    requireRepeat(SamplePicture2D(doc, pictureId, 0, 0, &picturePixel) && picturePixel == 0x80332211u,
        "sample imported picture with palette transparency");
    int32_t panorama = -1, projection, locked, width, height;
    requireRepeat(ImmAuthoring_PictureCreate2D(doc, sceneRoot, -1, "Sky", 3, picturePng,
        sizeof(picturePng), &panorama) == 0, "create panorama");
    present();
    requireRepeat(ImmAuthoring_QueuePictureSettings(doc, panorama, 3, 1) == IMM_AUTHORING_INVALID_ARGUMENT &&
        ImmAuthoring_QueuePictureSettings(doc, panorama, 1, 1) == 0 &&
        ImmAuthoring_GetPictureSettings(doc, panorama, &projection, &locked, &width, &height) == 0 &&
        !projection && !locked, "reject mismatched cube faces and defer projection");
    present();
    requireRepeat(!SamplePicture2D(doc, panorama, 0, 0, &picturePixel), "exclude panorama from plane sampling");
    const float meshPositions[] = {
        0,0,0, 1,0,0,1, 1,0,0, 0,1,0,1, 1,1,0, 0,0,1,1, 0,1,0, 1,1,1,1 };
    const uint32_t triangles[] = {0,1,2, 0,2,3};
    void *referenceMesh = nullptr;
    uint32_t modelId;
    requireRepeat(ImmAuthoring_PrepareModel(meshPositions, 3, triangles, 2, &referenceMesh) == IMM_AUTHORING_INVALID_ARGUMENT &&
        ImmAuthoring_PrepareModel(meshPositions, 3, triangles, 1, &referenceMesh) == 0 &&
        ImmAuthoring_QueueModelLayer(doc, sceneRoot, -1, "Guide", 5, referenceMesh, &modelId) == 0, "queue model");
    ImmAuthoring_ReleaseModel(referenceMesh);
    present();
    uint64_t meshVersion, meshBytes;
    int32_t vertexCount, faceCount;
    int32_t copies = -1;
    uint32_t modelCopy, pictureCopy, spawnCopy;
    requireRepeat(ImmAuthoring_LayerCreate(doc, sceneRoot, IMM_AUTHORING_LAYER_GROUP, "Copies", 6, &copies) == 0, "copy group");
    present();
    int32_t modelFlags;
    requireRepeat(ImmAuthoring_QueueModelDisplay(doc, modelId, 4) == IMM_AUTHORING_INVALID_ARGUMENT &&
        ImmAuthoring_QueueModelDisplay(doc, modelId, 3) == 0 &&
        ImmAuthoring_GetModelDisplay(doc, modelId, &modelFlags) == 0 && modelFlags == 0, "stage model display");
    present();
    requireRepeat(ImmAuthoring_QueueReferenceCopy(doc, modelId, copies, -1, "Mesh", 4, &modelCopy) == 0, "copy mesh");
    present();
    requireRepeat(ImmAuthoring_QueueReferenceCopy(doc, panorama, copies, -1, "Sky", 3, &pictureCopy) == 0, "copy image");
    present();
    requireRepeat(ImmAuthoring_CheckReferenceCopy(doc, spawn) == 0 &&
        ImmAuthoring_CheckReferenceCopy(doc, copies) != 0, "check reference sources before copying");
    requireRepeat(ImmAuthoring_QueueReferenceCopy(doc, spawn, copies, 0, "View", 4, &spawnCopy) == 0, "copy viewpoint");
    present();
    const int16_t tone[] = {0, 1000, -1000, 0};
    int32_t audioId;
    uint32_t audioCopy;
    requireRepeat(ImmAuthoring_SoundCreatePcm16(doc, copies, "Tone", 4, 48000, 1,
        reinterpret_cast<const uint8_t *>(tone), sizeof(tone), &audioId) == 0, "create audio source");
    present();
    requireRepeat(ImmAuthoring_QueueReferenceCopy(doc, audioId, copies, -1, "Audio", 5, &audioCopy) == 0, "copy sound");
    present();
    uint64_t copyBytes = 0;
    requireRepeat(thumbnailMatches(doc, spawnCopy) &&
        ImmAuthoring_GetPaintLayerHistoryBytes(doc, copies, &copyBytes) == 0 && copyBytes &&
        ImmAuthoring_PaintLayerHistory(doc, copies, 1) == 0, "retain mixed group");
    present();
    requireRepeat(!thumbnailMatches(doc, spawnCopy) && ImmAuthoring_PaintLayerHistory(doc, copies, 2) == 0,
        "remove suspended viewpoint from playback");
    present();
    uint64_t copyVersion, audioBytes;
    int32_t audioChannels;
    requireRepeat(thumbnailMatches(doc, spawnCopy) &&
        ImmAuthoring_GetSoundSourceInfo(doc, audioCopy, &copyVersion, &audioBytes, &audioChannels) == 0 &&
        audioChannels == 1 && audioBytes == sizeof(tone) &&
        ImmAuthoring_GetModelDisplay(doc, modelCopy, &modelFlags) == 0 && modelFlags == 3 &&
        ImmAuthoring_GetModelInfo(doc, modelCopy, &meshVersion, &meshBytes, &vertexCount, &faceCount) == 0 &&
        vertexCount == 3 && faceCount == 1 &&
        ImmAuthoring_GetPictureSettings(doc, pictureCopy, &projection, &locked, &width, &height) == 0 &&
        projection == 1 && locked, "restore reference geometry, projection and thumbnail");
    requireRepeat(ImmAuthoring_SetEditorModelDisplay(doc, 2) == IMM_AUTHORING_INVALID_ARGUMENT &&
        ImmAuthoring_SetEditorModelDisplay(doc, 1) == 0 &&
        ImmAuthoring_SetEditorModelDisplay(doc, 0) == 0 &&
        ImmAuthoring_GetModelDisplay(doc, modelCopy, &modelFlags) == 0 && modelFlags == 3,
        "switch model rendering without changing authored display flags");
    requireRepeat(ImmAuthoring_PaintLayerHistory(doc, copies, 1) == 0, "suspend copies");
    present();
    requireRepeat(ImmAuthoring_PaintLayerHistory(doc, copies, 3) == 0, "discard copies");

    requireRepeat(ImmAuthoring_QueueModelDisplay(doc, modelId, 0) == 0, "reset model display");
    present();
    requireRepeat(ImmAuthoring_PrepareModel(meshPositions, 4, triangles, 2, &referenceMesh) == 0, "prepare updated mesh");
    for (int i = 0; i < 3; ++i)
    {
        requireRepeat(ImmAuthoring_GetModelInfo(doc, modelId, &meshVersion, &meshBytes, &vertexCount, &faceCount) == 0 &&
            vertexCount == 3 + i % 2 && faceCount == 1 + i % 2 &&
            ImmAuthoring_QueueModelSwap(doc, modelId, meshVersion, referenceMesh) == 0, "reimport model and undo/redo");
        present();
    }
    ImmAuthoring_ReleaseModel(referenceMesh);
    requireRepeat(ImmAuthoring_SetInitialSpawnArea(doc, spawn) == 0, "choose initial spawn");
    present();
    props.updateMask = IMM_AUTHORING_LAYER_PROPERTY_VISIBILITY;
    props.visible = 0;
    requireRepeat(ImmAuthoring_LayerSetProperties(doc, layer, &props) == 0, "hide base layer");
    present();
    requireRepeat(ImmAuthoring_GetRevisions(doc, &colorRevision) == 0 &&
        ImmAuthoring_SavePaintToMemory(doc, colorRevision.presented, &saved, &savedSize) ==
            IMM_AUTHORING_UNSUPPORTED && !saved && !savedSize, "reject lost base visibility");
    props.visible = 1;
    requireRepeat(ImmAuthoring_LayerSetProperties(doc, layer, &props) == 0, "restore base visibility");
    present();
    requireRepeat(ImmAuthoring_GetRevisions(doc, &colorRevision) == 0 &&
        ImmAuthoring_SavePaintToMemory(doc, colorRevision.presented, &saved, &savedSize) == 0, "save scene");
    requireRepeat(_wfopen_s(&output, L"scene-save.imm", L"wb") == 0 &&
        fwrite(saved, 1, savedSize, output) == savedSize && fclose(output) == 0, "write scene");
    ImmAuthoring_ReleasePaintSave(saved);
    uint64_t publishedSizes[4]{};
    for (uint32_t flags = 0; flags < 4; ++flags)
    {
        requireRepeat(ImmAuthoring_PublishImmV1(doc, colorRevision.presented, flags, &saved, &savedSize) == 0,
            "publish selected IMM extensions");
        publishedSizes[flags] = savedSize;
        auto has = [&](const char *s) {
            return std::search(saved, saved + savedSize, s, s + std::strlen(s)) != saved + savedSize;
        };
        requireRepeat(!has("Quill.Model") && has("Models  ") == bool(flags & IMM_PUBLISH_MODELS) &&
            has("Cameras ") == bool(flags & IMM_PUBLISH_CAMERAS), "skippable extension flags and fallback groups");
        const auto file = std::wstring(L"published-") + std::to_wstring(flags) + L".imm";
        requireRepeat(_wfopen_s(&output, file.c_str(), L"wb") == 0 &&
            fwrite(saved, 1, savedSize, output) == savedSize && fclose(output) == 0, "write published fixture");
        ImmAuthoring_ReleasePaintSave(saved);
    }
    requireRepeat(publishedSizes[2] > publishedSizes[0] + meshBytes &&
        publishedSizes[3] - publishedSizes[2] == publishedSizes[1] - publishedSizes[0],
        "excluding meshes removes their payload independently of cameras");
    requireRepeat(ImmAuthoring_LayerDestroy(doc, modelId) == 0, "queue reference removal");
    present();
    requireRepeat(ImmAuthoring_GetRevisions(doc, &colorRevision) == 0 &&
        ImmAuthoring_GetModelInfo(doc, modelId, &meshVersion, &meshBytes, &vertexCount, &faceCount) == IMM_AUTHORING_UNSUPPORTED,
        "retire the removed reference");
    uint64_t first = 0, second = 0;
    requireRepeat(ImmAuthoring_FrameGetDrawingHandle(doc, layer, 0, &first) == 0 &&
        ImmAuthoring_FrameGetDrawingHandle(doc, child, 0, &second) == 0, "resolve two paint layers");
    const auto countAt = [&](int id, uint64_t drawing) {
        ImmAuthoringStrokeInfo info{ sizeof(ImmAuthoringStrokeInfo), 1 };
        requireRepeat(ImmAuthoring_DrawingReadStroke(doc, id, drawing, colorRevision.presented,
            UINT32_MAX, &info, 0, nullptr) == 0, "read layer at shared revision");
        return info.strokeCount;
    };
    const auto queueLayers = [&]() {
        requireRepeat(ImmAuthoring_DrawingSetGeometry(doc, layer, first, &geometry) == 0 &&
            ImmAuthoring_DrawingSetGeometry(doc, child, second, &geometry) == 0, "queue two paint layers");
    };
    const auto firstCount = countAt(layer, first);
    const auto secondCount = countAt(child, second);
    queueLayers();
    rejectBatch();
    requireRepeat(countAt(layer, first) == firstCount && countAt(child, second) == secondCount,
        "rejected cross-layer edit preserves both drawings");
    queueLayers();
    present();
    requireRepeat(ImmAuthoring_GetRevisions(doc, &colorRevision) == 0 &&
        countAt(layer, first) == 2 && countAt(child, second) == 2, "publish both layers together");
    std::puts("[IMM_MULTI_LAYER_SELECTION] atomic=1 rollback=1");
    auto oneStroke = geometry;
    oneStroke.elementCount = 1;
    const auto queueTransferUndo = [&]() {
        requireRepeat(ImmAuthoring_DrawingSetGeometry(doc, layer, first, &oneStroke) == 0 &&
            ImmAuthoring_PaintLayerHistory(doc, child, 1) == 0, "queue source edit with layer suspension");
    };
    queueTransferUndo();
    rejectBatch();
    requireRepeat(countAt(layer, first) == 2 && countAt(child, second) == 2,
        "failed transfer undo keeps both layers intact");
    queueTransferUndo();
    present();
    requireRepeat(ImmAuthoring_GetRevisions(doc, &colorRevision) == 0 && countAt(layer, first) == 1 &&
        ImmAuthoring_FrameGetDrawingHandle(doc, child, 0, &restoredHandle) != 0,
        "source change and suspension publish together");
    requireRepeat(ImmAuthoring_DrawingSetGeometry(doc, layer, first, &geometry) == 0 &&
        ImmAuthoring_PaintLayerHistory(doc, child, 2) == 0, "queue source edit with layer restore");
    present();
    requireRepeat(ImmAuthoring_GetRevisions(doc, &colorRevision) == 0 &&
        countAt(layer, first) == 2 && countAt(child, second) == 2, "redo restores both original handles");
    std::puts("[IMM_PAINT_LAYER_HISTORY] atomic=1 rollback=1 handles=1");
    int below = -1;
    requireRepeat(ImmAuthoring_LayerCreateAt(doc, group, IMM_AUTHORING_LAYER_PAINT, 2, "Below", 5, &below) == 0,
        "insert a paint layer just below the merge target");
    present();
    uint64_t belowDrawing = 0;
    requireRepeat(ImmAuthoring_FrameGetDrawingHandle(doc, below, 0, &belowDrawing) == 0 &&
        ImmAuthoring_DrawingSetGeometry(doc, below, belowDrawing, &geometry) == 0, "populate merge source");
    present();
    requireRepeat(ImmAuthoring_GetRevisions(doc, &colorRevision) == 0, "read pre-merge revision");
    const int beforeMerge = player.GetLayerCount(doc);
    const ImmAuthoringElementGeometry combined[] = { strokes[0], strokes[1], strokes[0], strokes[1] };
    ImmAuthoringDrawingGeometry merged{ sizeof(ImmAuthoringDrawingGeometry), 1, 4, 0, combined, 2, 0, 0, 0 };
    const auto queueMerge = [&]() {
        requireRepeat(ImmAuthoring_DrawingSetGeometry(doc, child, second, &merged) == 0 &&
            ImmAuthoring_PaintMergeDown(doc, child, below) == 0, "queue adjacent merge");
    };
    queueMerge();
    rejectBatch();
    requireRepeat(player.GetLayerCount(doc) == beforeMerge && countAt(child, second) == 2 &&
        countAt(below, belowDrawing) == 2, "failed merge keeps both drawings");
    queueMerge();
    present();
    requireRepeat(ImmAuthoring_GetRevisions(doc, &colorRevision) == 0 &&
        player.GetLayerCount(doc) == beforeMerge - 1 && countAt(child, second) == 4,
        "merge publishes all strokes and removes only the lower layer");
    int flat = -1, folder = -1, nested = -1, leaf = -1;
    const auto addLayer = [&](int parentId, int type, int & id) {
        requireRepeat(ImmAuthoring_LayerCreate(doc, parentId, type, "Test", 4, &id) == 0, "create flatten fixture");
        present();
    };
    addLayer(group, IMM_AUTHORING_LAYER_PAINT, flat);
    addLayer(group, IMM_AUTHORING_LAYER_GROUP, folder);
    addLayer(folder, IMM_AUTHORING_LAYER_GROUP, nested);
    addLayer(nested, IMM_AUTHORING_LAYER_PAINT, leaf);
    uint64_t flatHandle = 0, leafHandle = 0;
    requireRepeat(ImmAuthoring_FrameGetDrawingHandle(doc, flat, 0, &flatHandle) == 0 &&
        ImmAuthoring_FrameGetDrawingHandle(doc, leaf, 0, &leafHandle) == 0 &&
        ImmAuthoring_DrawingSetGeometry(doc, leaf, leafHandle, &geometry) == 0, "populate nested paint");
    present();
    const int beforeFlatten = player.GetLayerCount(doc);
    const auto queueFlatten = [&](bool retain) {
        requireRepeat(ImmAuthoring_DrawingSetGeometry(doc, flat, flatHandle, &geometry) == 0 &&
            ImmAuthoring_PaintMergeDown(doc, flat, folder) == IMM_AUTHORING_UNSUPPORTED &&
            (retain ? ImmAuthoring_PaintLayerHistory(doc, folder, 4) :
                ImmAuthoring_GroupFlatten(doc, folder, flat)) == 0, "only flatten accepts a group");
    };
    queueFlatten(false);
    rejectBatch();
    requireRepeat(player.GetLayerCount(doc) == beforeFlatten &&
        ImmAuthoring_GetRevisions(doc, &colorRevision) == 0 && countAt(leaf, leafHandle) == 2,
        "failed flatten retains nested paint");
    queueFlatten(true);
    rejectBatch();
    requireRepeat(player.GetLayerCount(doc) == beforeFlatten &&
        ImmAuthoring_GetRevisions(doc, &colorRevision) == 0 && countAt(leaf, leafHandle) == 2 &&
        countAt(flat, flatHandle) == 0, "failed retained flatten preserves the source and blank sibling");
    queueFlatten(true);
    present();
    requireRepeat(player.GetLayerCount(doc) == beforeFlatten - 3 &&
        ImmAuthoring_GetRevisions(doc, &colorRevision) == 0 && countAt(flat, flatHandle) == 2,
        "flatten publishes geometry and removes exactly the source subtree");
    requireRepeat(ImmAuthoring_PaintLayerHistory(doc, folder, 2) == 0, "undo flatten");
    present();
    requireRepeat(player.GetLayerCount(doc) == beforeFlatten - 1 &&
        ImmAuthoring_GetRevisions(doc, &colorRevision) == 0 && countAt(leaf, leafHandle) == 2 &&
        ImmAuthoring_FrameGetDrawingHandle(doc, flat, 0, &restoredHandle) != 0,
        "undo exchanges the replacement for the original nested group");
    requireRepeat(ImmAuthoring_PaintLayerHistory(doc, flat, 2) == 0, "redo flatten");
    present();
    requireRepeat(player.GetLayerCount(doc) == beforeFlatten - 3 &&
        ImmAuthoring_GetRevisions(doc, &colorRevision) == 0 && countAt(flat, flatHandle) == 2 &&
        ImmAuthoring_PaintLayerHistory(doc, folder, 3) == 0, "redo recovers the same flattened handle");
    const int scene = player.Load(L"scene-save.imm", {false, false, true});
    requireRepeat(scene >= 0 && wait([&]() { return ImmAuthoring_Attach(scene) == 0; }), "reload saved scene");
    requireRepeat(checkBackground(scene), "preserve edited background in saved scene");
    int parent = -1, moved = -1, newPaint = -1, start = -1, restoredPicture = -1, restoredModel = -1;
    for (int i = 0; i < player.GetLayerCount(scene); ++i)
    {
        Player::LayerInfo info{};
        requireRepeat(player.GetLayerInfoByIndex(scene, i, info), "read restored scene");
        if (!std::wcscmp(info.name, L"Saved")) parent = info.id;
        if (!std::wcscmp(info.name, L"Changed")) { moved = info.id; requireRepeat(info.parentId == parent, "parent"); }
        if (!std::wcscmp(info.name, L"New")) newPaint = info.id;
        if (!std::wcscmp(info.name, L"Start")) start = info.id;
        if (!std::wcscmp(info.name, L"Reference")) restoredPicture = info.id;
        if (!std::wcscmp(info.name, L"Sky")) panorama = info.id;
        if (!std::wcscmp(info.name, L"Guide")) restoredModel = info.id;
        requireRepeat(std::wcscmp(info.name, L"Deleted") != 0, "deleted node stays deleted");
    }
    requireRepeat(parent >= 0 && moved >= 0 && newPaint >= 0 && start >= 0, "restored hierarchy");
    uint32_t cameraCount = 0, cutCount = 0;
    int32_t defaultCamera = -1;
    requireRepeat(ImmGetCameraTrackV1(scene, &defaultCamera, lenses, 3, &cameraCount, cuts, 2, &cutCount) == 0 &&
        cameraCount == 2 && cutCount == 1 && defaultCamera == parent && lenses[0].layer == parent &&
        lenses[0].verticalFovDegrees == 52 && lenses[0].aspect == 1.5f && cuts[0].tick == 100 &&
        cuts[0].layer == lenses[1].layer, "preserve camera bindings and omit removed shots on reload");
    picturePixel = 0;
    requireRepeat(restoredPicture >= 0 && wait([&]() {
        if (ImmAuthoring_GetPictureSettings(scene, panorama, &projection, &locked, &width, &height) != 0 ||
            projection != 1 || !locked) return false;
        return SamplePicture2D(scene, restoredPicture, 0, 0, &picturePixel);
    }) && picturePixel == 0x80332211u, "sample saved reference after reload");
    requireRepeat(ImmAuthoring_GetModelInfo(scene, restoredModel, &meshVersion, &meshBytes, &vertexCount, &faceCount) == 0 &&
        !meshVersion && vertexCount == 4 && faceCount == 2, "reopen updated reference mesh");
    Player::LayerTimeline restoredTiming{};
    requireRepeat(player.GetLayerTimeline(scene, moved, restoredTiming) == 0 && restoredTiming.paintFrameRate == 25 &&
        player.GetLayerTimeline(scene, newPaint, restoredTiming) == 0 && restoredTiming.paintFrameRate == 28,
        "restore the individual frame rates of both layers");
    requireRepeat(ImmAuthoring_GetSpawnAreaLayerId(scene, -1) == start, "restored initial spawn");
    requireRepeat(thumbnailMatches(scene, start), "restore viewpoint thumbnail on the correct layer");
    requireRepeat(ImmAuthoring_LayerGetPivot(scene, moved, &pivot) == 0 && pivot.ty == 0.25f &&
        ImmAuthoring_LayerGetProperties(scene, moved, &props) == 0 && props.opacity == 0.375f && props.tx == 3.5f &&
        ImmAuthoring_FrameGetDrawingHandle(scene, moved, 3, &original) == 0 &&
        ImmAuthoring_FrameGetDrawingHandle(scene, newPaint, 0, &edited) == 0, "restored paint data");
    requireRepeat(ImmAuthoring_SpawnAreaGet(scene, start, &area) == 0 && area.tx == 2.5f &&
        area.translationMask == 5, "restored spawn");
    requireRepeat(area.trackingLevel == IMM_AUTHORING_SPAWN_TRACKING_FLOOR, "restore floor reference");
    int views[2] = {-1, -1};
    ImmPlayer::SpawnAreaSnapshot snapshot{};
    requireRepeat(player.GetSpawnAreaSnapshot(scene, snapshot, 2, views) == 2, "two available viewpoints");
    const int home = ImmAuthoring_GetSpawnAreaLayerId(scene, views[0]) == start ? views[0] : views[1];
    const int alternate = home == views[0] ? views[1] : views[0];
    const int eye = ImmAuthoring_GetSpawnAreaLayerId(scene, alternate);
    requireRepeat(ImmAuthoring_SpawnAreaGet(scene, eye, &area) == 0 && area.tx == -1.5f &&
        area.trackingLevel == IMM_AUTHORING_SPAWN_TRACKING_EYE && !player.GetSpawnAreaScreenshot(scene, alternate),
        "second viewpoint keeps its own reference and image");
    ImmPlayer::SpawnAreaPoseState viewPose{};
    requireRepeat(player.TrySetActiveSpawnAreaId(scene, alternate, snapshot.evaluationRevision, viewPose) &&
        player.GetSpawnArea(scene) == alternate && player.GetSpawnAreaSnapshot(scene, snapshot, 2, views) == 2 &&
        player.TrySetActiveSpawnAreaId(scene, home, snapshot.evaluationRevision, viewPose) &&
        player.GetSpawnArea(scene) == home, "switch viewpoint and return");
    // A future binding version must expose the base scene without interpreting
    // the mesh. Refuse to remap unknown bindings during structural export.
    requireRepeat(ImmAuthoring_GetRevisions(scene, &colorRevision) == 0, "bound model revision");
    const int republished = ImmAuthoring_PublishImmV1(scene, colorRevision.presented, 3, &saved, &savedSize);
    requireRepeat(!republished, "republish an already bound model");
    std::vector<uint8_t> future(saved, saved + savedSize);
    ImmAuthoring_ReleasePaintSave(saved);
    const char tag[] = "Models  ";
    auto chunk = std::search(future.begin(), future.end(), tag, tag + 8);
    requireRepeat(future.end() - chunk >= 40 && chunk[16] == 1, "model binding v1");
    player.UnloadAllSync();
    const int noModels = LoadFromFile("published-0.imm");
    requireRepeat(noModels >= 0 && wait([&]() { return player.GetLayerCount(noModels) > 0; }),
        "load an export with no model extension using the original playback API");
    player.GlobalRender(ImmCore::trans3d::identity(), ImmCore::trans3d::identity(),
        ImmCore::mat4x4::identity(), ImmPlayer::StereoMode::None);
    requireRepeat(!player.HasModelResources(), "model-free playback allocates no model renderer");
    player.UnloadAllSync();

    char modelFile[] = "scene-save.imm";
    requireRepeat(LoadFromFileWithModelPlayback(modelFile, 0, 0, 3) < 0, "reject invalid model mode");
    const struct { int mode; bool disk; } cases[] = {{1, true}, {2, false}, {0, true}, {1, false}};
    for (auto test : cases)
    {
        const int mode = test.mode;
        const int loaded = test.disk ? LoadFromFileWithModelPlayback(modelFile, 0, 0, mode) :
            LoadFromMemoryWithModelPlayback(modelFile, static_cast<int>(future.size()), future.data(), 0, 0, mode);
        requireRepeat(loaded >= 0 && wait([&]() {
            return SamplePicture2D(loaded, restoredPicture, 0, 0, &picturePixel);
        }), "model mode preserves other assets");
        bool found = false;
        for (int i = 0; i < player.GetLayerCount(loaded); ++i)
        {
            Player::LayerInfo info{};
            requireRepeat(player.GetLayerInfoByIndex(loaded, i, info), "query model playback layer");
            if (std::wcscmp(info.name, L"Guide")) continue;
            found = info.type == static_cast<int>(mode == 1 ? ImmImporter::Layer::Type::Group : ImmImporter::Layer::Type::Model);
        }
        requireRepeat(found, "disabled model stays an empty group, enabled model binds");
        if (mode == 1) requireRepeat(ImmAuthoring_Attach(loaded) != 0, "prevent saving a partial document");
        requireRepeat(!player.HasModelResources(), "no model resources before rendering");
        player.GlobalRender(ImmCore::trans3d::identity(), ImmCore::trans3d::identity(),
            ImmCore::mat4x4::identity(), ImmPlayer::StereoMode::None);
        requireRepeat(player.HasModelResources() == (mode != 1), "model resources allocated only when needed");
        player.UnloadAllSync();
        requireRepeat(!player.HasModelResources(), "release model resources on unload");
    }

    chunk[16] = 2;
    requireRepeat(_wfopen_s(&output, L"future-model.imm", L"wb") == 0 &&
        fwrite(future.data(), 1, future.size(), output) == future.size() && fclose(output) == 0,
        "write future model fixture");
    player.UnloadAllSync();
    const int fallback = player.Load(L"future-model.imm", {false, false, true});
    requireRepeat(fallback >= 0 && wait([&]() { return ImmAuthoring_Attach(fallback) == 0; }) &&
        ImmAuthoring_FrameGetDrawingHandle(fallback, moved, 3, &original) == 0 &&
        wait([&]() { return ImmAuthoring_GetModelInfo(fallback, restoredModel, &meshVersion, &meshBytes,
            &vertexCount, &faceCount) == IMM_AUTHORING_UNSUPPORTED; }), "future model version skips geometry only");
    requireRepeat(wait([&]() { return SamplePicture2D(fallback, restoredPicture, 0, 0, &picturePixel); }) &&
        ImmAuthoring_GetRevisions(fallback, &colorRevision) == 0 &&
        ImmAuthoring_PublishImmV1(fallback, colorRevision.presented, 3, &saved, &savedSize) ==
            IMM_AUTHORING_UNSUPPORTED && !saved && !savedSize, "never rewrite future model references");
    std::puts("[IMM_SCENE_SAVE] pass=1");
}

int wmain(int argc, wchar_t ** argv)
{
    requireRepeat(argc == 2 || argc == 3, "fixture and optional scene copy path");
    ID3D11Device * device = nullptr;
    ID3D11DeviceContext * context = nullptr;
    D3D_FEATURE_LEVEL level = D3D_FEATURE_LEVEL_11_0;
    requireRepeat(SUCCEEDED(D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_WARP, nullptr,
        0, &level, 1, D3D11_SDK_VERSION, &device, nullptr, &context)), "create WARP device");
    ImmShared::ImmEngineBridge::InitConfig config{};
    config.rendererApi = piRenderer::API::DX;
    config.graphicsDevice = device;
    config.antialiasing = 8;
    config.enableSound = false;
    config.logFileName = "native-runtime.log";
    config.tmpFolderName = ".";
    requireRepeat(gImmUnityPlugin.mBridge.Init(config), "initialize production bridge");
    auto & player = iPlayer();
    const auto requireEmptyTime = [&](int id) {
        int64_t elapsed = 99, stopped = 99;
        ::GetTime(id, &elapsed, &stopped);
        requireRepeat(elapsed == 0 && stopped == 0 && ::GetPlayTime(id) == 0,
            "unready/invalid playback time is defined and does not dereference root");
    };
    requireEmptyTime(-1);
    requireEmptyTime(INT32_MAX);
    const int doc = player.Load(argv[1], {false, false, argc == 3});
    requireRepeat(doc >= 0, "load fixture");
    requireEmptyTime(doc); // No GlobalWork has initialized the root/player manager yet.
    ImmAuthoringTimelineClock untouchedClock;
    std::memset(&untouchedClock, 0xa5, sizeof(untouchedClock));
    const auto originalClockBytes = untouchedClock;
    requireRepeat(ImmAuthoring_TimelineGetClock(doc, 0, &untouchedClock, sizeof(untouchedClock)) ==
        IMM_AUTHORING_INVALID_STATE && std::memcmp(&untouchedClock, &originalClockBytes, sizeof(untouchedClock)) == 0,
        "clock query before load preserves caller memory");
    const auto tick = [&]() {
        gImmUnityPlugin.mBridge.GlobalWork(true);
        player.MaintainGPU();
    };
    const auto wait = [&](const auto & ready) {
        const auto deadline = std::chrono::steady_clock::now() + std::chrono::seconds(20);
        do
        {
            tick();
            if (ready()) return true;
            std::this_thread::sleep_for(std::chrono::milliseconds(1));
        } while (std::chrono::steady_clock::now() < deadline);
        return false;
    };
    if (argc == 3)
    {
        requireRepeat(wait([&]() { return ImmAuthoring_Attach(doc) == 0; }), "attach original scene");
        const int count = player.GetLayerCount(doc);
        int selected = -1;
        requireRepeat(wait([&]() {
            for (int i = 0; i < count; ++i)
            {
                Player::LayerInfo info{};
                if (!player.GetLayerInfoByIndex(doc, i, info) || info.parentId < 0) continue;
                const int result = ImmAuthoring_LayerSetName(doc, info.id, "RoundTrip", 9);
                if (result == IMM_AUTHORING_QUEUE_FULL) return false; // Streaming assets
                if (!result) { selected = info.id; return true; }
            }
            return false;
        }), "select layer for real rename");
        uint64_t revision = 0;
        requireRepeat(ImmAuthoring_Commit(doc, &revision) == 0, "commit rename in original scene");
        ImmAuthoringRevisions state{sizeof(ImmAuthoringRevisions), 1};
        requireRepeat(wait([&]() { return ImmAuthoring_GetRevisions(doc, &state) == 0 &&
            state.presented == revision; }), "present rename");
        const uint8_t *data = nullptr;
        uint64_t size = 0;
        const auto result = ImmAuthoring_SavePaintToMemory(doc, revision, &data, &size);
        if (result) std::fprintf(stderr, "scene save result %d\n", result);
        requireRepeat(result == 0, "save real scene");
        FILE *file = nullptr;
        requireRepeat(_wfopen_s(&file, argv[2], L"wbx") == 0 && fwrite(data, 1, size, file) == size &&
            fclose(file) == 0, "write real scene copy");
        ImmAuthoring_ReleasePaintSave(data);
        player.UnloadAllSync();
        const int copy = player.Load(argv[2], {false, false, true});
        requireRepeat(copy >= 0 && wait([&]() { return ImmAuthoring_Attach(copy) == 0; }) &&
            player.GetLayerCount(copy) == count, "reload real scene with all layers");
        bool found = false;
        for (int i = 0; i < count; ++i)
        {
            Player::LayerInfo info{};
            if (player.GetLayerInfoByIndex(copy, i, info) && !std::wcscmp(info.name, L"RoundTrip")) found = true;
        }
        requireRepeat(found, "restored real scene rename");
        requireRepeat(wait([&]() {
            return ImmAuthoring_LayerSetName(copy, selected, "Probe", 5) == 0;
        }) && ImmAuthoring_DiscardPending(copy) == 0, "complete asynchronous asset loading");
        player.UnloadAllSync();
        gImmUnityPlugin.mBridge.Shutdown();
        context->Release();
        device->Release();
        std::printf("[IMM_SCENE_SAVE] layers=%d pass=1\n", count);
        return 0;
    }
    requireRepeat(wait([&]() {
        Player::DocumentState state{};
        player.GetDocumentState(state, doc);
        return state.mLoadingState == Player::LoadingState::Loaded;
    }), "fixture reaches loaded state");
    requireRepeat(wait([&]() { return ImmAuthoring_Attach(doc) == IMM_AUTHORING_OK; }), "attach through C export");
    int target = -1;
    int sibling = -1;
    int root = -1;
    for (int index = 0; index < player.GetLayerCount(doc); ++index)
    {
        Player::LayerInfo info{};
        requireRepeat(player.GetLayerInfoByIndex(doc, index, info), "layer query");
        ImmAuthoringLayerPivot placement{sizeof(ImmAuthoringLayerPivot), IMM_AUTHORING_STRUCT_VERSION_1};
        float bounds[6]{};
        const int32_t result = ImmAuthoring_LayerGetBounds(doc, info.id, &placement, bounds);
        if (info.hasBBox)
            requireRepeat(result == IMM_AUTHORING_OK &&
                bounds[0] == info.bbox.mMinX && bounds[1] == info.bbox.mMaxX &&
                bounds[2] == info.bbox.mMinY && bounds[3] == info.bbox.mMaxY &&
                bounds[4] == info.bbox.mMinZ && bounds[5] == info.bbox.mMaxZ, "layer bounds match layer info");
        else requireRepeat(result == IMM_AUTHORING_NOT_FOUND, "empty layer has no bounds");
        if (info.parentId < 0) root = info.id;
        if (std::wcscmp(info.name, L"KeepPaint") == 0) target = info.id;
        if (std::wcscmp(info.name, L"BlueSibling") == 0) sibling = info.id;
    }
    requireRepeat(target >= 0 && sibling >= 0, "paint fixture layers");
    int32_t isTimeline = -1;
    double duration = -1, offset = -1;
    uint32_t frameRate = 0, frameCount = 0, canonicalRepeat = 0;
    requireRepeat(ImmAuthoring_LayerGetTimeline(doc, target, &isTimeline, &duration, &offset,
        &frameRate, &frameCount, &canonicalRepeat) == IMM_AUTHORING_OK &&
        frameRate == 30 && frameCount == 2 && canonicalRepeat == 1 &&
        std::isfinite(duration) && std::isfinite(offset), "paint timeline through C export");
    uint32_t visibilityCount = 0;
    requireRepeat(ImmAuthoring_KeyGetCount(doc, target, IMM_AUTHORING_ANIM_PROPERTY_VISIBILITY,
        &visibilityCount) == IMM_AUTHORING_OK && visibilityCount == 1, "canonical visibility key count");
    ImmAuthoringKey readKey{};
    readKey.structSize = sizeof(readKey); readKey.structVersion = IMM_AUTHORING_STRUCT_VERSION_1;
    requireRepeat(ImmAuthoring_KeyGet(doc, target, IMM_AUTHORING_ANIM_PROPERTY_VISIBILITY, 0, &readKey) ==
        IMM_AUTHORING_OK && readKey.boolValue == 1 && readKey.timeSeconds == 0, "read canonical key");
    requireRepeat(ImmAuthoring_KeyGet(doc, target, IMM_AUTHORING_ANIM_PROPERTY_VISIBILITY, visibilityCount, &readKey) ==
        IMM_AUTHORING_NOT_FOUND, "key query rejects out-of-range index");
    readKey.structSize = sizeof(readKey) - 1;
    requireRepeat(ImmAuthoring_KeyGet(doc, target, IMM_AUTHORING_ANIM_PROPERTY_VISIBILITY, 0, &readKey) ==
        IMM_AUTHORING_INVALID_ARGUMENT, "key query rejects undersized output");
    readKey.structSize = sizeof(readKey);
    readKey.structVersion = 99;
    requireRepeat(ImmAuthoring_KeyGet(doc, target, IMM_AUTHORING_ANIM_PROPERTY_VISIBILITY, 0, &readKey) ==
        IMM_AUTHORING_UNSUPPORTED, "key query rejects unknown output version");
    readKey.structVersion = IMM_AUTHORING_STRUCT_VERSION_1;
    struct GuardedManagedDiagnostics
    {
        SerializedLayerDiagnostics value{};
        unsigned char guard[512];
    } managedDiagnostics;
    std::memset(managedDiagnostics.guard, 0xa5, sizeof(managedDiagnostics.guard));
    Player::LayerDiagnostics internalDiagnostics{};
    requireRepeat(player.GetLayerDiagnostics(doc, target, internalDiagnostics) &&
        ::GetLayerDiagnostics(doc, target, &managedDiagnostics.value), "managed diagnostics export");
    for (unsigned char byte : managedDiagnostics.guard)
        requireRepeat(byte == 0xa5, "managed diagnostics never overwrite the 44-byte caller buffer");
    requireRepeat(managedDiagnostics.value.hasOpacityKeys == internalDiagnostics.hasOpacityKeys &&
        managedDiagnostics.value.hasVisibilityKeys == internalDiagnostics.hasVisibilityKeys &&
        managedDiagnostics.value.isVisible == internalDiagnostics.isVisible &&
        managedDiagnostics.value.opacity == internalDiagnostics.opacity &&
        managedDiagnostics.value.isWorldVisible == internalDiagnostics.isWorldVisible &&
        managedDiagnostics.value.worldOpacity == internalDiagnostics.worldOpacity &&
        managedDiagnostics.value.parentId == internalDiagnostics.parentId &&
        managedDiagnostics.value.visibilityOverrideEnabled == internalDiagnostics.visibilityOverrideEnabled &&
        managedDiagnostics.value.visibilityOverrideValue == internalDiagnostics.visibilityOverrideValue &&
        managedDiagnostics.value.hasTransformKeys == internalDiagnostics.hasTransformKeys &&
        managedDiagnostics.value.transformOverrideEnabled == internalDiagnostics.transformOverrideEnabled,
        "managed diagnostics fields map to the public scalar layout");
    requireRepeat(!::GetLayerDiagnostics(-1, target, &managedDiagnostics.value) &&
        !::GetLayerDiagnostics(doc, target, nullptr), "managed diagnostics invalid arguments reject");
    std::printf("[IMM_MANAGED_DIAGNOSTICS_CABI_TEST] pass=1 exportedBytes=%zu internalBytes=%zu guarded=1\n",
        sizeof(SerializedLayerDiagnostics), sizeof(Player::LayerDiagnostics));
    uint32_t count = 99;
    requireRepeat(root >= 0 && ImmAuthoring_PaintGetMaxRepeatCount(doc, root, &count) == IMM_AUTHORING_UNSUPPORTED && count == 99,
        "non-paint getter preserves caller output");
    requireRepeat(ImmAuthoring_PaintSetMaxRepeatCount(doc, root, 0) == IMM_AUTHORING_UNSUPPORTED,
        "non-paint setter rejected");
    requireRepeat(ImmAuthoring_PaintGetMaxRepeatCount(doc, INT32_MAX, &count) == IMM_AUTHORING_NOT_FOUND && count == 99,
        "unknown layer getter preserves caller output");
    requireRepeat(ImmAuthoring_PaintSetMaxRepeatCount(doc, INT32_MAX, 0) == IMM_AUTHORING_NOT_FOUND,
        "unknown layer setter rejected");
    requireRepeat(ImmAuthoring_PaintGetMaxRepeatCount(doc, target, &count) == IMM_AUTHORING_OK && count == 1,
        "initial canonical count through C export");
    uint32_t previous = count;
    for (uint32_t requested : { 0u, 2u, UINT32_MAX })
    {
        requireRepeat(ImmAuthoring_PaintSetMaxRepeatCount(doc, target, requested) == IMM_AUTHORING_OK,
            "queue count through C export");
        requireRepeat(ImmAuthoring_PaintGetMaxRepeatCount(doc, target, &count) == IMM_AUTHORING_OK && count == previous,
            "queued count remains unpublished");
        uint64_t revision = 0;
        requireRepeat(ImmAuthoring_Commit(doc, &revision) == IMM_AUTHORING_OK && revision != 0,
            "commit through C export");
        requireRepeat(wait([&]() {
            ImmAuthoringCommitStatus status{};
            status.structSize = sizeof(status);
            status.structVersion = IMM_AUTHORING_STRUCT_VERSION_1;
            requireRepeat(ImmAuthoring_GetCommitStatus(doc, revision, &status) == IMM_AUTHORING_OK,
                "commit status through C export");
            requireRepeat(status.state != IMM_AUTHORING_COMMIT_REJECTED, "commit not rejected");
            return status.state == IMM_AUTHORING_COMMIT_PRESENTED;
        }), "C export revision presented");
        requireRepeat(ImmAuthoring_PaintGetMaxRepeatCount(doc, target, &count) == IMM_AUTHORING_OK && count == requested,
            "presented count through C export");
        requireRepeat(ImmAuthoring_PaintGetMaxRepeatCount(doc, sibling, &count) == IMM_AUTHORING_OK && count == 1,
            "sibling canonical count preserved");
        previous = requested;
    }
    requireRepeat(ImmAuthoring_PaintSetMaxRepeatCount(doc, target, 1) == IMM_AUTHORING_OK &&
        ImmAuthoring_DiscardPending(doc) == IMM_AUTHORING_OK, "discard through C export");
    requireRepeat(ImmAuthoring_PaintGetMaxRepeatCount(doc, target, &count) == IMM_AUTHORING_OK && count == UINT32_MAX,
        "discard preserves count");
    Player::LayerInfo invalid{};
    requireRepeat(player.GetLayerCount(-1) == 0 && player.GetLayerCount(INT32_MAX) == 0 &&
        !player.GetLayerInfoByIndex(-1, 0, invalid) && !player.GetLayerInfoByIndex(INT32_MAX, 0, invalid),
        "invalid enumeration document IDs reject safely");
    std::atomic<bool> querying{true};
    std::atomic<bool> validSnapshots{true};
    std::atomic<uint64_t> snapshots{0};
    std::thread reader([&]() {
        while (querying.load())
        {
            const int layers = player.GetLayerCount(doc);
            for (int index = 0; index < layers; ++index)
            {
                Player::LayerInfo info{};
                // Count and info are separate snapshots: a removed index may
                // disappear between calls, but a returned record must be owned.
                if (player.GetLayerInfoByIndex(doc, index, info))
                {
                    if (info.id < 0 || info.parentId < -1 || info.name[0] == 0 || info.fullName[0] == 0)
                        validSnapshots.store(false);
                    snapshots.fetch_add(1);
                }
            }
            std::this_thread::yield();
        }
    });
    const auto presentHierarchyEdit = [&](bool clip = false, bool group = false) {
        uint64_t revision = 0;
        const int32_t result = group ? ImmAuthoring_CommitKeyGroup(doc, &revision) :
            clip ? ImmAuthoring_CommitClip(doc, &revision) : ImmAuthoring_Commit(doc, &revision);
        if (result != IMM_AUTHORING_OK || revision == 0)
            std::fprintf(stderr, "[IMM_REPEAT_CABI_TEST] commit result=%d revision=%llu\n",
                result, static_cast<unsigned long long>(revision));
        requireRepeat(result == IMM_AUTHORING_OK && revision != 0,
            "commit concurrent hierarchy edit");
        requireRepeat(wait([&]() {
            ImmAuthoringCommitStatus status{};
            status.structSize = sizeof(status);
            status.structVersion = IMM_AUTHORING_STRUCT_VERSION_1;
            requireRepeat(ImmAuthoring_GetCommitStatus(doc, revision, &status) == IMM_AUTHORING_OK &&
                status.state != IMM_AUTHORING_COMMIT_REJECTED, "concurrent hierarchy status");
            return status.state == IMM_AUTHORING_COMMIT_PRESENTED;
        }), "concurrent hierarchy edit presented");
    };
    for (int iteration = 0; iteration < 100; ++iteration)
    {
        int32_t created = -1;
        const char name[] = "Snapshot fixture";
        requireRepeat(ImmAuthoring_LayerCreate(doc, root, IMM_AUTHORING_LAYER_GROUP,
            name, sizeof(name) - 1, &created) == IMM_AUTHORING_OK, "queue concurrent group creation");
        presentHierarchyEdit();
        requireRepeat(ImmAuthoring_LayerDestroy(doc, created) == IMM_AUTHORING_OK, "queue concurrent group deletion");
        presentHierarchyEdit();
    }
    querying.store(false);
    reader.join();
    requireRepeat(validSnapshots.load() && snapshots.load() > 0, "owned layer snapshots survive concurrent publication");
    std::printf("[IMM_LAYER_QUERY_SNAPSHOT_TEST] pass=1 publications=200 snapshots=%llu perCallSnapshot=1\n",
        static_cast<unsigned long long>(snapshots.load()));
    const auto readName = [&](int layer) {
        uint32_t bytes = 0;
        requireRepeat(ImmAuthoring_LayerGetName(doc, layer, nullptr, 0, &bytes) == IMM_AUTHORING_OK && bytes > 0,
            "query name buffer size");
        std::vector<char> value(bytes);
        requireRepeat(ImmAuthoring_LayerGetName(doc, layer, value.data(), bytes, &bytes) == IMM_AUTHORING_OK,
            "copy owned UTF-8 name");
        return std::string(value.data());
    };
    const auto layerInfo = [&](int id) {
        Player::LayerInfo result{};
        for (int index = 0; index < player.GetLayerCount(doc); ++index)
            if (player.GetLayerInfoByIndex(doc, index, result) && result.id == id) return result;
        requireRepeat(false, "named layer info exists");
        return result;
    };
    requireRepeat(ImmAuthoring_LayerSetName(doc, root, "Root changed", 12) == IMM_AUTHORING_UNSUPPORTED,
        "root label stays read-only");
    const char badUtf8[] = { char(0xc0), char(0xaf) };
    requireRepeat(ImmAuthoring_LayerSetName(doc, target, badUtf8, sizeof(badUtf8)) == IMM_AUTHORING_INVALID_ARGUMENT &&
        ImmAuthoring_LayerSetName(doc, target, "", 0) == IMM_AUTHORING_INVALID_ARGUMENT,
        "malformed and empty names rejected");
    int32_t group = -1, spawn = -1;
    const char groupName[] = "Rename group";
    requireRepeat(ImmAuthoring_LayerCreate(doc, root, IMM_AUTHORING_LAYER_GROUP, groupName,
        sizeof(groupName) - 1, &group) == IMM_AUTHORING_OK, "create rename group");
    presentHierarchyEdit();
    requireRepeat(ImmAuthoring_LayerReparent(doc, target, group, 0) == IMM_AUTHORING_OK, "move paint into rename group");
    presentHierarchyEdit();
    const char spawnName[] = "Spawn before";
    requireRepeat(ImmAuthoring_LayerCreate(doc, group, IMM_AUTHORING_LAYER_SPAWN_AREA,
        spawnName, sizeof(spawnName) - 1, &spawn) == IMM_AUTHORING_OK, "create rename spawn");
    presentHierarchyEdit();
    const int oldActive = player.GetSpawnArea(doc), oldDefault = player.GetInitialSpawnArea(doc);
    uint64_t drawingBefore = 0, drawingAfter = 0;
    requireRepeat(player.GetDrawingHandle(doc, target, 0, drawingBefore), "drawing handle before rename");
    char paintName[] = "Paint \xc3\x85 \xf0\x9f\x9a\x80";
    const std::string expectedPaint = paintName;
    requireRepeat(ImmAuthoring_LayerSetName(doc, target, paintName, sizeof(paintName) - 1) == IMM_AUTHORING_OK,
        "queue UTF-8 paint rename");
    paintName[0] = 'X';
    requireRepeat(readName(target) == "KeepPaint", "queued name remains unpublished and input is copied");
    _putenv_s("IMM_LIVE_EDIT_HOLD_LAYER_RENAME", "1");
    uint64_t nameRevision = 0;
    requireRepeat(ImmAuthoring_Commit(doc, &nameRevision) == IMM_AUTHORING_OK, "commit held rename");
    requireRepeat(wait([&]() {
        ImmAuthoringCommitStatus status{};
        status.structSize = sizeof(status); status.structVersion = IMM_AUTHORING_STRUCT_VERSION_1;
        requireRepeat(ImmAuthoring_GetCommitStatus(doc, nameRevision, &status) == IMM_AUTHORING_OK,
            "held rename status");
        return status.state == IMM_AUTHORING_COMMIT_PREPARED;
    }), "rename prepared");
    requireRepeat(readName(target) == "KeepPaint", "prepared name remains unpublished");
    _putenv_s("IMM_LIVE_EDIT_HOLD_LAYER_RENAME", "");
    requireRepeat(wait([&]() { return readName(target) == expectedPaint; }), "UTF-8 paint name presented");
    char tooSmall[] = { '!', 0 };
    uint32_t required = 0;
    requireRepeat(ImmAuthoring_LayerGetName(doc, target, tooSmall, sizeof(tooSmall), &required) ==
        IMM_AUTHORING_INVALID_ARGUMENT && tooSmall[0] == '!' && required == expectedPaint.size() + 1,
        "insufficient buffer reports size without truncation");
    const char renamedGroup[] = "Group \xce\xa9";
    player.SetSpawnAreaNeedsUpdate(doc, false);
    requireRepeat(ImmAuthoring_LayerSetName(doc, group, renamedGroup, sizeof(renamedGroup) - 1) == IMM_AUTHORING_OK,
        "queue ancestor rename");
    presentHierarchyEdit();
    const auto paintInfo = layerInfo(target), spawnInfo = layerInfo(spawn);
    const std::wstring prefix = std::wstring(layerInfo(root).fullName) + L"/Group \u03a9/";
    requireRepeat(std::wstring(paintInfo.fullName) == prefix + L"Paint \u00c5 \U0001f680" &&
        std::wstring(spawnInfo.fullName) == prefix + L"Spawn before" &&
        readName(sibling) == "BlueSibling", "ancestor rename updates descendant paths and preserves sibling");
    requireRepeat(player.GetSpawnAreaNeedsUpdate(doc) && player.GetSpawnAreaCount(doc) == 1 &&
        player.GetSpawnArea(doc) == oldActive && player.GetInitialSpawnArea(doc) == oldDefault &&
        player.GetDrawingHandle(doc, target, 0, drawingAfter) && drawingAfter == drawingBefore,
        "rename notifies labels without changing ordinal selection or drawing handles");
    Document::SpawnAreaInfo savedSpawn{};
    std::wstring savedName;
    requireRepeat(player.GetSpawnAreaInfoSnapshot(savedSpawn, doc, 0, &savedName) && savedName == L"Spawn before",
        "owned spawn name snapshot");
    const char renamedSpawn[] = "Spawn \xe6\x97\xa5 \xf0\x9f\x9a\x80";
    requireRepeat(ImmAuthoring_LayerSetName(doc, spawn, renamedSpawn, sizeof(renamedSpawn) - 1) == IMM_AUTHORING_OK,
        "queue Unicode spawn rename");
    presentHierarchyEdit();
    SerializedSpawnArea serialized{};
    requireRepeat(::GetSpawnAreaInfo(doc, 0, serialized) && std::strcmp(serialized.mName, renamedSpawn) == 0 &&
        std::wstring(savedSpawn.mName) == L"Spawn before", "UTF-8 bridge and old owned snapshot survive rename");
    requireRepeat(ImmAuthoring_LayerSetName(doc, group, "Discarded", 9) == IMM_AUTHORING_OK &&
        ImmAuthoring_DiscardPending(doc) == IMM_AUTHORING_OK && readName(group) == renamedGroup,
        "discard preserves name");
    for (const char * failure : { "IMM_LIVE_EDIT_FAIL_PREPARE_CPU", "IMM_LIVE_EDIT_FAIL_PRESENT" })
    {
        requireRepeat(ImmAuthoring_LayerSetName(doc, group, "Rejected", 8) == IMM_AUTHORING_OK,
            "queue rejected rename");
        uint64_t revision = 0;
        requireRepeat(ImmAuthoring_Commit(doc, &revision) == IMM_AUTHORING_OK, "commit rejected rename");
        _putenv_s(failure, "1");
        ImmAuthoringCommitStatus status{};
        requireRepeat(wait([&]() {
            status.structSize = sizeof(status); status.structVersion = IMM_AUTHORING_STRUCT_VERSION_1;
            requireRepeat(ImmAuthoring_GetCommitStatus(doc, revision, &status) == IMM_AUTHORING_OK, "rename rejection status");
            return status.state == IMM_AUTHORING_COMMIT_REJECTED || status.state == IMM_AUTHORING_COMMIT_PRESENTED;
        }), "rename reaches terminal state");
        _putenv_s(failure, "");
        requireRepeat(status.state == IMM_AUTHORING_COMMIT_REJECTED && status.result == -10 &&
            readName(group) == renamedGroup && std::wstring(layerInfo(target).fullName) == paintInfo.fullName,
            "rename failure preserves canonical name and descendant paths");
    }
    ImmAuthoringLayerPivot pivot{};
    pivot.structSize = sizeof(pivot); pivot.structVersion = IMM_AUTHORING_STRUCT_VERSION_1;
    pivot.qw = 1.0f; pivot.scale = 1.0f;
    ImmAuthoringLayerPivot readPivot = pivot;
    requireRepeat(ImmAuthoring_LayerSetPivot(doc, root, &pivot) == IMM_AUTHORING_UNSUPPORTED,
        "root pivot rejected");
    pivot.flip = 4;
    requireRepeat(ImmAuthoring_LayerSetPivot(doc, target, &pivot) == IMM_AUTHORING_INVALID_ARGUMENT,
        "invalid pivot reflection rejected");
    pivot.flip = 0;
    for (int layer : {target, group, spawn})
    {
        for (int flip = 0; flip <= 3; ++flip)
        {
            requireRepeat(ImmAuthoring_LayerGetPivot(doc, layer, &readPivot) == IMM_AUTHORING_OK,
                "read initial presented pivot");
            const auto oldPivot = readPivot;
            pivot.tx = static_cast<float>(flip + 1); pivot.flip = flip; pivot.scale = 1.5f;
            requireRepeat(ImmAuthoring_LayerSetPivot(doc, layer, &pivot) == IMM_AUTHORING_OK &&
                ImmAuthoring_LayerGetPivot(doc, layer, &readPivot) == IMM_AUTHORING_OK &&
                readPivot.tx == oldPivot.tx && readPivot.flip == oldPivot.flip,
                "queued pivot preserves presented state");
            presentHierarchyEdit();
            requireRepeat(ImmAuthoring_LayerGetPivot(doc, layer, &readPivot) == IMM_AUTHORING_OK &&
                readPivot.tx == pivot.tx && readPivot.scale == pivot.scale && readPivot.flip == flip,
                "pivot publishes through production C exports");
        }
    }
    pivot.tx = 99.0f;
    requireRepeat(ImmAuthoring_LayerSetPivot(doc, target, &pivot) == IMM_AUTHORING_OK &&
        ImmAuthoring_DiscardPending(doc) == IMM_AUTHORING_OK &&
        ImmAuthoring_LayerGetPivot(doc, target, &readPivot) == IMM_AUTHORING_OK && readPivot.tx == 4.0f,
        "discard preserves pivot");
    for (const char * failure : {"IMM_LIVE_EDIT_FAIL_PREPARE_CPU", "IMM_LIVE_EDIT_FAIL_PRESENT"})
    {
        requireRepeat(ImmAuthoring_LayerSetPivot(doc, target, &pivot) == IMM_AUTHORING_OK,
            "queue rejected pivot");
        uint64_t revision = 0;
        requireRepeat(ImmAuthoring_Commit(doc, &revision) == IMM_AUTHORING_OK, "commit rejected pivot");
        _putenv_s(failure, "1");
        ImmAuthoringCommitStatus status{};
        requireRepeat(wait([&]() {
            status.structSize = sizeof(status); status.structVersion = IMM_AUTHORING_STRUCT_VERSION_1;
            requireRepeat(ImmAuthoring_GetCommitStatus(doc, revision, &status) == IMM_AUTHORING_OK, "pivot status");
            return status.state == IMM_AUTHORING_COMMIT_REJECTED || status.state == IMM_AUTHORING_COMMIT_PRESENTED;
        }), "pivot reaches terminal state");
        _putenv_s(failure, "");
        requireRepeat(status.state == IMM_AUTHORING_COMMIT_REJECTED && status.result == -10 &&
            ImmAuthoring_LayerGetPivot(doc, target, &readPivot) == IMM_AUTHORING_OK && readPivot.tx == 4.0f,
            "pivot rejection preserves presented state");
    }
    uint64_t pivotDrawing = 0;
    requireRepeat(player.GetDrawingHandle(doc, target, 0, pivotDrawing) && pivotDrawing == drawingBefore &&
        player.GetSpawnArea(doc) == oldActive && player.GetInitialSpawnArea(doc) == oldDefault,
        "pivot preserves drawing handles and spawn selection");
    std::puts("[IMM_LAYER_PIVOT_CABI_TEST] pass=1 groupPaintSpawn=1 allFlips=1 queuedState=1 discardAndRejection=1");
    const std::string batchOldName = readName(target);
    ImmAuthoringLayerProperties batchProperties{};
    batchProperties.structSize = sizeof(batchProperties); batchProperties.structVersion = IMM_AUTHORING_STRUCT_VERSION_1;
    batchProperties.updateMask = IMM_AUTHORING_LAYER_PROPERTY_OPACITY;
    batchProperties.opacity = 0.25f;
    requireRepeat(ImmAuthoring_LayerSetName(doc, target, "First", 5) == IMM_AUTHORING_OK &&
        ImmAuthoring_LayerSetProperties(doc, target, &batchProperties) == IMM_AUTHORING_OK &&
        ImmAuthoring_LayerSetPivot(doc, target, &pivot) == IMM_AUTHORING_OK &&
        ImmAuthoring_PaintSetMaxRepeatCount(doc, target, 7) == IMM_AUTHORING_OK &&
        ImmAuthoring_LayerSetName(doc, target, "Combined", 8) == IMM_AUTHORING_OK &&
        ImmAuthoring_PaintSetMaxRepeatCount(doc, target, 2) == IMM_AUTHORING_OK,
        "same-layer metadata setters accumulate with last value per field");
    requireRepeat(ImmAuthoring_LayerSetName(doc, sibling, "Other", 5) == IMM_AUTHORING_QUEUE_FULL &&
        ImmAuthoring_LayerSetName(doc, target, badUtf8, sizeof(badUtf8)) == IMM_AUTHORING_INVALID_ARGUMENT,
        "cross-layer and invalid subsequent commands preserve accepted metadata");
    requireRepeat(readName(target) == batchOldName &&
        ImmAuthoring_LayerGetPivot(doc, target, &readPivot) == IMM_AUTHORING_OK && readPivot.tx == 4.0f &&
        ImmAuthoring_PaintGetMaxRepeatCount(doc, target, &count) == IMM_AUTHORING_OK && count == UINT32_MAX,
        "combined metadata remains unpublished while queued");
    presentHierarchyEdit();
    ImmAuthoringLayerProperties batchRead{};
    batchRead.structSize = sizeof(batchRead); batchRead.structVersion = IMM_AUTHORING_STRUCT_VERSION_1;
    requireRepeat(readName(target) == "Combined" &&
        ImmAuthoring_LayerGetProperties(doc, target, &batchRead) == IMM_AUTHORING_OK && batchRead.opacity == 0.25f &&
        ImmAuthoring_LayerGetPivot(doc, target, &readPivot) == IMM_AUTHORING_OK && readPivot.tx == 99.0f &&
        ImmAuthoring_PaintGetMaxRepeatCount(doc, target, &count) == IMM_AUTHORING_OK && count == 2,
        "one revision publishes name, opacity, pivot and final repeat count");
    requireRepeat(ImmAuthoring_LayerSetName(doc, target, "Discard", 7) == IMM_AUTHORING_OK &&
        ImmAuthoring_PaintSetMaxRepeatCount(doc, target, 9) == IMM_AUTHORING_OK &&
        ImmAuthoring_DiscardPending(doc) == IMM_AUTHORING_OK && readName(target) == "Combined" &&
        ImmAuthoring_PaintGetMaxRepeatCount(doc, target, &count) == IMM_AUTHORING_OK && count == 2,
        "discard drops all accumulated fields");
    std::puts("[IMM_METADATA_BATCH_CABI_TEST] pass=1 combinedPublication=1 lastValueWins=1 invalidPreservesQueue=1 discard=1");
    ImmAuthoringLayerProperties reflected{};
    reflected.structSize = sizeof(reflected); reflected.structVersion = IMM_AUTHORING_STRUCT_VERSION_1;
    reflected.updateMask = IMM_AUTHORING_LAYER_PROPERTY_TRANSFORM;
    reflected.qw = 1.0f; reflected.scale = 1.0f;
    ImmAuthoringLayerProperties reflectionRead = reflected;
    for (int flip = 0; flip <= 3; ++flip)
    {
        requireRepeat(ImmAuthoring_LayerGetProperties(doc, target, &reflectionRead) == IMM_AUTHORING_OK,
            "read canonical reflection");
        const int oldFlip = reflectionRead.transformFlip;
        reflected.transformFlip = flip; reflected.tx = static_cast<float>(flip);
        requireRepeat(ImmAuthoring_LayerSetProperties(doc, target, &reflected) == IMM_AUTHORING_OK &&
            ImmAuthoring_LayerGetProperties(doc, target, &reflectionRead) == IMM_AUTHORING_OK &&
            reflectionRead.transformFlip == oldFlip, "queued reflection remains unpublished");
        presentHierarchyEdit();
        requireRepeat(ImmAuthoring_LayerGetProperties(doc, target, &reflectionRead) == IMM_AUTHORING_OK &&
            reflectionRead.transformFlip == flip && reflectionRead.tx == reflected.tx,
            "publishes all four transform reflection values");
    }
    reflected.transformFlip = 4;
    requireRepeat(ImmAuthoring_LayerSetProperties(doc, target, &reflected) == IMM_AUTHORING_INVALID_ARGUMENT,
        "invalid reflection rejects");
    reflected.transformFlip = 0; reflected.structSize = sizeof(ImmAuthoringLayerProperties) - 4;
    requireRepeat(ImmAuthoring_LayerSetProperties(doc, target, &reflected) == IMM_AUTHORING_INVALID_ARGUMENT &&
        ImmAuthoring_LayerGetProperties(doc, target, &reflected) == IMM_AUTHORING_INVALID_ARGUMENT,
        "truncated properties reject");
    reflected.structSize = sizeof(reflected);
    requireRepeat(ImmAuthoring_LayerSetProperties(doc, target, &reflected) == IMM_AUTHORING_OK,
        "explicitly clear transform reflection");
    presentHierarchyEdit();
    requireRepeat(ImmAuthoring_LayerGetProperties(doc, target, &reflectionRead) == IMM_AUTHORING_OK &&
        reflectionRead.transformFlip == 0, "explicit None publishes an unreflected transform");
    std::puts("[IMM_REFLECTION_CABI_TEST] pass=1 allFlips=1 queuedState=1 invalidAndTruncated=1 explicitClear=1");
    ImmAuthoringKey offsetKey{};
    offsetKey.structSize = sizeof(offsetKey); offsetKey.structVersion = IMM_AUTHORING_STRUCT_VERSION_1;
    offsetKey.property = IMM_AUTHORING_ANIM_PROPERTY_OFFSET; offsetKey.uintValue = UINT32_MAX;
    requireRepeat(ImmAuthoring_KeySet(doc, target, &offsetKey) == IMM_AUTHORING_OK,
        "direct key layout submits full-width Offset ticks");
    presentHierarchyEdit();
    requireRepeat(ImmAuthoring_KeyGet(doc, target, IMM_AUTHORING_ANIM_PROPERTY_OFFSET, 0, &readKey) ==
        IMM_AUTHORING_OK && readKey.uintValue == UINT32_MAX && readKey.timeSeconds == 0,
        "key query preserves all unsigned Offset bits");
    requireRepeat(ImmAuthoring_KeyRemove(doc, target, IMM_AUTHORING_ANIM_PROPERTY_OFFSET, 0.0) == IMM_AUTHORING_OK,
        "remove published Offset key");
    presentHierarchyEdit();
    player.Pause(doc);
    requireRepeat(wait([&]() {
        Player::DocumentState state{};
        player.GetDocumentState(state, doc);
        return state.mPlaybackState == Player::PlaybackState::Paused;
    }), "hold playback for transform key edits");
    ImmAuthoringKey transformKey{};
    transformKey.structSize = sizeof(transformKey); transformKey.structVersion = IMM_AUTHORING_STRUCT_VERSION_1;
    transformKey.property = IMM_AUTHORING_ANIM_PROPERTY_TRANSFORM;
    transformKey.qw = 1.0f; transformKey.scale = 1.0f; transformKey.tx = 17.0f;
    Player::LayerDiagnostics heldTransform{};
    for (int flip = 0; flip <= 3; ++flip)
    {
        transformKey.transformFlip = flip;
        requireRepeat(ImmAuthoring_KeySet(doc, target, &transformKey) == IMM_AUTHORING_OK, "queue held transform key");
        presentHierarchyEdit();
        requireRepeat(player.GetLayerDiagnostics(doc, target, heldTransform) && heldTransform.transform.mTranslation.x == 17.0 &&
            static_cast<int>(heldTransform.transform.mFlip) == flip,
            "presented transform key changes the held reflected pose");
        requireRepeat(ImmAuthoring_KeyGet(doc, target, IMM_AUTHORING_ANIM_PROPERTY_TRANSFORM, 0, &readKey) ==
            IMM_AUTHORING_OK && readKey.tx == 17.0f && readKey.transformFlip == flip,
            "key query preserves reflected transform fields");
        ImmAuthoringLayerPivot world{};
        world.structSize = sizeof(world); world.structVersion = IMM_AUTHORING_STRUCT_VERSION_1;
        ImmCore::trans3d expectedWorld;
        requireRepeat(player.GetLayerWorldTransform(doc, target, expectedWorld) == IMM_AUTHORING_OK &&
            ImmAuthoring_LayerGetWorldTransform(doc, target, &world) == IMM_AUTHORING_OK &&
            std::fabs(world.tx - expectedWorld.mTranslation.x) < 0.00001 &&
            std::fabs(world.ty - expectedWorld.mTranslation.y) < 0.00001 &&
            std::fabs(world.tz - expectedWorld.mTranslation.z) < 0.00001 &&
            world.flip == static_cast<int32_t>(expectedWorld.mFlip), "evaluated accumulated transform export");
    }
    requireRepeat(ImmAuthoring_KeyRemove(doc, target, IMM_AUTHORING_ANIM_PROPERTY_TRANSFORM, 0.0) == IMM_AUTHORING_OK,
        "remove held transform key");
    presentHierarchyEdit();
    requireRepeat(player.GetLayerDiagnostics(doc, target, heldTransform) &&
        heldTransform.transform.mTranslation.x == heldTransform.canonicalTransform.mTranslation.x,
        "last transform key removal restores canonical held pose");
    ImmAuthoringKey opacityKey{};
    opacityKey.structSize = sizeof(opacityKey); opacityKey.structVersion = IMM_AUTHORING_STRUCT_VERSION_1;
    opacityKey.property = IMM_AUTHORING_ANIM_PROPERTY_OPACITY; opacityKey.floatValue = 0.9f;
    requireRepeat(ImmAuthoring_KeySet(doc, target, &opacityKey) == IMM_AUTHORING_OK, "queue held opacity key");
    presentHierarchyEdit();
    requireRepeat(player.GetLayerDiagnostics(doc, target, heldTransform) && heldTransform.opacity == 0.9f,
        "presented opacity key changes the held opacity");
    requireRepeat(ImmAuthoring_KeyRemove(doc, target, IMM_AUTHORING_ANIM_PROPERTY_OPACITY, 0.0) == IMM_AUTHORING_OK,
        "remove held opacity key");
    presentHierarchyEdit();
    requireRepeat(player.GetLayerDiagnostics(doc, target, heldTransform) && heldTransform.opacity == heldTransform.canonicalOpacity,
        "last opacity key removal restores canonical held opacity");
    ImmAuthoringKey visibilityKey{};
    visibilityKey.structSize = sizeof(visibilityKey); visibilityKey.structVersion = IMM_AUTHORING_STRUCT_VERSION_1;
    visibilityKey.property = IMM_AUTHORING_ANIM_PROPERTY_VISIBILITY;
    requireRepeat(ImmAuthoring_KeySet(doc, target, &visibilityKey) == IMM_AUTHORING_OK, "queue held visibility key");
    presentHierarchyEdit();
    requireRepeat(player.GetLayerDiagnostics(doc, target, heldTransform) && heldTransform.isVisible == 0,
        "presented paint visibility key changes held visibility");
    requireRepeat(ImmAuthoring_KeyRemove(doc, target, IMM_AUTHORING_ANIM_PROPERTY_VISIBILITY, 0.0) == IMM_AUTHORING_OK,
        "remove held visibility key");
    presentHierarchyEdit();
    requireRepeat(player.GetLayerDiagnostics(doc, target, heldTransform) && heldTransform.isVisible == heldTransform.canonicalVisible,
        "last paint visibility key removal restores canonical held visibility");
    requireRepeat(ImmAuthoring_KeySet(doc, group, &visibilityKey) == IMM_AUTHORING_OK, "queue held group visibility key");
    presentHierarchyEdit();
    requireRepeat(player.GetLayerDiagnostics(doc, group, heldTransform) && heldTransform.isVisible == 0 &&
        player.GetLayerDiagnostics(doc, target, heldTransform) && heldTransform.isWorldVisible == 0,
        "presented group visibility refreshes its held subtree");
    requireRepeat(ImmAuthoring_KeyRemove(doc, group, IMM_AUTHORING_ANIM_PROPERTY_VISIBILITY, 0.0) == IMM_AUTHORING_OK,
        "remove held group visibility key");
    presentHierarchyEdit();
    requireRepeat(player.GetLayerDiagnostics(doc, group, heldTransform) &&
        heldTransform.isVisible == heldTransform.canonicalVisible &&
        player.GetLayerDiagnostics(doc, target, heldTransform) && heldTransform.isWorldVisible == 1,
        "group key removal restores canonical held subtree visibility");
    ImmAuthoringKey drawInKey{};
    drawInKey.structSize = sizeof(drawInKey); drawInKey.structVersion = IMM_AUTHORING_STRUCT_VERSION_1;
    drawInKey.property = IMM_AUTHORING_ANIM_PROPERTY_DRAW_IN_TIME;
    drawInKey.doubleValue = 1234567890123456.0;
    requireRepeat(static_cast<double>(static_cast<float>(drawInKey.doubleValue)) != drawInKey.doubleValue,
        "DrawInTime precision fixture cannot fit in float");
    uint32_t drawInCount = 99;
    requireRepeat(ImmAuthoring_KeyGetCount(doc, target, drawInKey.property, &drawInCount) == IMM_AUTHORING_OK && drawInCount == 0,
        "DrawInTime fixture starts with no keys");
    int64_t drawInStart = 0, drawInStop = 0;
    ::GetTime(doc, &drawInStart, &drawInStop);
    requireRepeat(ImmAuthoring_KeySet(doc, target, &drawInKey) == IMM_AUTHORING_OK, "queue paused DrawInTime double key");
    presentHierarchyEdit();
    requireRepeat(ImmAuthoring_KeyGet(doc, target, drawInKey.property, 0, &readKey) == IMM_AUTHORING_OK &&
        readKey.doubleValue == drawInKey.doubleValue && readKey.timeSeconds == 0,
        "published DrawInTime preserves full double precision through C ABI");
    for (double invalid : {-1.0, std::numeric_limits<double>::quiet_NaN(), std::numeric_limits<double>::infinity()})
    {
        drawInKey.doubleValue = invalid;
        requireRepeat(ImmAuthoring_KeySet(doc, target, &drawInKey) == IMM_AUTHORING_INVALID_ARGUMENT,
            "DrawInTime rejects negative and nonfinite values");
    }
    requireRepeat(ImmAuthoring_KeyGet(doc, target, drawInKey.property, 0, &readKey) == IMM_AUTHORING_OK &&
        readKey.doubleValue == 1234567890123456.0, "invalid DrawInTime requests preserve published key");
    requireRepeat(ImmAuthoring_KeyRemove(doc, target, drawInKey.property, 0) == IMM_AUTHORING_OK,
        "remove paused DrawInTime key");
    presentHierarchyEdit();
    int64_t drawInAfterStart = 0, drawInAfterStop = 0;
    ::GetTime(doc, &drawInAfterStart, &drawInAfterStop);
    Player::DocumentState drawInDocumentState{};
    player.GetDocumentState(drawInDocumentState, doc);
    uint64_t drawInDrawing = 0;
    requireRepeat(ImmAuthoring_KeyGetCount(doc, target, drawInKey.property, &drawInCount) == IMM_AUTHORING_OK && drawInCount == 0 &&
        drawInDocumentState.mPlaybackState == Player::PlaybackState::Paused &&
        drawInStart == drawInAfterStart && drawInStop > 0 && drawInAfterStop >= drawInStop &&
        player.GetDrawingHandle(doc, target, 0, drawInDrawing) && drawInDrawing == drawingBefore,
        "DrawInTime publication/removal preserves paused clock and drawing identity");
    std::puts("[IMM_DRAW_IN_TIME_CABI_TEST] pass=1 property5=1 doublePrecision=1 invalidRejected=1 pausedPublicationAndRemoval=1 stableDrawing=1");
    ImmAuthoringKey movedKey{};
    movedKey.structSize = sizeof(movedKey); movedKey.structVersion = IMM_AUTHORING_STRUCT_VERSION_1;
    movedKey.property = IMM_AUTHORING_ANIM_PROPERTY_OPACITY;
    movedKey.timeSeconds = 0.125; movedKey.floatValue = 0.4f;
    requireRepeat(ImmAuthoring_KeySet(doc, target, &movedKey) == IMM_AUTHORING_OK, "seed movable key");
    presentHierarchyEdit();
    movedKey.timeSeconds = 0.25;
    requireRepeat(ImmAuthoring_KeyRemove(doc, target, movedKey.property, 0.125) == IMM_AUTHORING_OK &&
        ImmAuthoring_KeySet(doc, target, &movedKey) == IMM_AUTHORING_OK,
        "queue ordered same-track remove/set");
    requireRepeat(ImmAuthoring_KeyGet(doc, target, movedKey.property, 0, &readKey) == IMM_AUTHORING_OK &&
        readKey.timeSeconds == 0.125, "queued retime preserves complete old track");
    presentHierarchyEdit();
    requireRepeat(ImmAuthoring_KeyGetCount(doc, target, movedKey.property, &visibilityCount) == IMM_AUTHORING_OK &&
        visibilityCount == 1 && ImmAuthoring_KeyGet(doc, target, movedKey.property, 0, &readKey) == IMM_AUTHORING_OK &&
        readKey.timeSeconds == 0.25 && readKey.floatValue == 0.4f, "retime publishes complete replacement once");
    const auto requireRejectedTrackBatch = [&](int32_t expected, bool clip = false, bool group = false) {
        uint64_t revision = 0;
        requireRepeat((group ? ImmAuthoring_CommitKeyGroup(doc, &revision) :
            clip ? ImmAuthoring_CommitClip(doc, &revision) : ImmAuthoring_Commit(doc, &revision)) == IMM_AUTHORING_OK && revision != 0, "seal rejected track batch");
        ImmAuthoringCommitStatus status{};
        requireRepeat(wait([&]() {
            status.structSize = sizeof(status); status.structVersion = IMM_AUTHORING_STRUCT_VERSION_1;
            requireRepeat(ImmAuthoring_GetCommitStatus(doc, revision, &status) == IMM_AUTHORING_OK, "track batch status");
            return status.state == IMM_AUTHORING_COMMIT_REJECTED || status.state == IMM_AUTHORING_COMMIT_PRESENTED;
        }), "track batch terminal status");
        requireRepeat(status.state == IMM_AUTHORING_COMMIT_REJECTED && status.result == expected &&
            ImmAuthoring_KeyGet(doc, target, movedKey.property, 0, &readKey) == IMM_AUTHORING_OK &&
            readKey.timeSeconds == 0.25, "rejected batch preserves entire original track");
    };
    requireRepeat(ImmAuthoring_KeyRemove(doc, target, movedKey.property, 0.25) == IMM_AUTHORING_OK &&
        ImmAuthoring_KeyRemove(doc, target, movedKey.property, 0.75) == IMM_AUTHORING_OK,
        "queue invalid second removal after valid removal");
    requireRejectedTrackBatch(IMM_AUTHORING_NOT_FOUND);
    requireRepeat(ImmAuthoring_KeyRemove(doc, target, movedKey.property, 0.25) == IMM_AUTHORING_OK &&
        ImmAuthoring_KeySet(doc, sibling, &movedKey) == IMM_AUTHORING_OK, "queue mixed layer track batch");
    requireRejectedTrackBatch(IMM_AUTHORING_UNSUPPORTED);
    requireRepeat(ImmAuthoring_KeyGetCount(doc, sibling, movedKey.property, &visibilityCount) == IMM_AUTHORING_OK &&
        visibilityCount == 0, "mixed layer batch preserves sibling track");
    requireRepeat(ImmAuthoring_KeyRemove(doc, target, movedKey.property, 0.25) == IMM_AUTHORING_OK &&
        ImmAuthoring_KeySet(doc, sibling, &movedKey) == IMM_AUTHORING_OK &&
        ImmAuthoring_KeyRemove(doc, sibling, movedKey.property, 0.75) == IMM_AUTHORING_OK, "queue invalid last key in group");
    requireRejectedTrackBatch(IMM_AUTHORING_NOT_FOUND, false, true);
    requireRepeat(ImmAuthoring_KeyGetCount(doc, sibling, movedKey.property, &visibilityCount) == IMM_AUTHORING_OK &&
        visibilityCount == 0, "failed group publishes neither layer");
    requireRepeat(ImmAuthoring_KeyRemove(doc, target, movedKey.property, 0.25) == IMM_AUTHORING_OK &&
        ImmAuthoring_KeySet(doc, sibling, &movedKey) == IMM_AUTHORING_OK, "queue key group");
    presentHierarchyEdit(false, true);
    requireRepeat(ImmAuthoring_KeyGetCount(doc, target, movedKey.property, &visibilityCount) == IMM_AUTHORING_OK &&
        visibilityCount == 0 && ImmAuthoring_KeyGet(doc, sibling, movedKey.property, 0, &readKey) == IMM_AUTHORING_OK &&
        readKey.timeSeconds == 0.25 && readKey.floatValue == 0.4f, "one revision publishes both layers");
    requireRepeat(ImmAuthoring_KeySet(doc, target, &movedKey) == IMM_AUTHORING_OK &&
        ImmAuthoring_KeyRemove(doc, sibling, movedKey.property, 0.25) == IMM_AUTHORING_OK, "restore key group");
    presentHierarchyEdit(false, true);
    requireRepeat(ImmAuthoring_KeyRemove(doc, target, movedKey.property, 0.25) == IMM_AUTHORING_OK &&
        ImmAuthoring_KeySet(doc, target, &offsetKey) == IMM_AUTHORING_OK, "queue mixed channel track batch");
    requireRejectedTrackBatch(IMM_AUTHORING_UNSUPPORTED);
    requireRepeat(ImmAuthoring_KeyGetCount(doc, target, IMM_AUTHORING_ANIM_PROPERTY_OFFSET, &visibilityCount) ==
        IMM_AUTHORING_OK && visibilityCount == 0, "mixed channel batch preserves Offset track");
    visibilityKey.boolValue = 1;
    requireRepeat(ImmAuthoring_KeySet(doc, target, &visibilityKey) == IMM_AUTHORING_OK &&
        ImmAuthoring_KeyRemove(doc, target, movedKey.property, 0.25) == IMM_AUTHORING_OK, "queue invalid clip");
    requireRepeat(ImmAuthoring_KeySet(doc, target, &movedKey) == IMM_AUTHORING_OK, "stage opacity");
    requireRepeat(ImmAuthoring_KeyRemove(doc, target, movedKey.property, 0.75) == IMM_AUTHORING_OK, "invalid last edit");
    requireRejectedTrackBatch(-1, true);
    requireRepeat(ImmAuthoring_KeyGetCount(doc, target, visibilityKey.property, &visibilityCount) == IMM_AUTHORING_OK &&
        visibilityCount == 0, "clip rollback preserves visibility");
    requireRepeat(ImmAuthoring_KeySet(doc, target, &visibilityKey) == IMM_AUTHORING_OK &&
        ImmAuthoring_KeySet(doc, target, &offsetKey) == IMM_AUTHORING_OK, "queue clip start and offset");
    presentHierarchyEdit(true);
    requireRepeat(ImmAuthoring_KeyGet(doc, target, visibilityKey.property, 0, &readKey) == IMM_AUTHORING_OK &&
        readKey.boolValue && ImmAuthoring_KeyGet(doc, target, offsetKey.property, 0, &readKey) == IMM_AUTHORING_OK &&
        readKey.uintValue == offsetKey.uintValue, "both clip tracks presented");
    requireRepeat(ImmAuthoring_KeyRemove(doc, target, visibilityKey.property, 0) == IMM_AUTHORING_OK &&
        ImmAuthoring_KeyRemove(doc, target, offsetKey.property, 0) == IMM_AUTHORING_OK, "reverse clip");
    presentHierarchyEdit(true);
    std::puts("[IMM_CLIP] pass=1 rollback=1 reverse=1");
    requireRepeat(ImmAuthoring_KeyRemove(doc, target, movedKey.property, 0.25) == IMM_AUTHORING_OK, "remove moved key");
    presentHierarchyEdit();
    // 24 fps frame 13 is exactly 6825 native ticks, but its seconds double
    // multiplies back to 6824.999999999999. Exercise the exported round trip.
    Layer::AnimValue exactTickValue;
    exactTickValue.init(); exactTickValue.mFloat = 0.7f;
    requireRepeat(player.QueueAnimationKey(doc, target, Layer::AnimProperty::Opacity,
        piTick(6825), exactTickValue, Layer::InterpolationType::None) == IMM_AUTHORING_OK,
        "seed exact native 24 fps key tick");
    presentHierarchyEdit();
    requireRepeat(ImmAuthoring_KeyGet(doc, target, movedKey.property, 0, &readKey) == IMM_AUTHORING_OK &&
        readKey.timeSeconds == 6825.0 / 12600.0, "read non-binary-exact native key time");
    requireRepeat(ImmAuthoring_KeySet(doc, target, &readKey) == IMM_AUTHORING_OK,
        "write queried native key without moving its tick");
    presentHierarchyEdit();
    Layer::AnimKey exactRead{};
    requireRepeat(ImmAuthoring_KeyGetCount(doc, target, movedKey.property, &visibilityCount) == IMM_AUTHORING_OK &&
        visibilityCount == 1 && player.GetAnimationKey(doc, target, Layer::AnimProperty::Opacity, 0, exactRead) ==
        IMM_AUTHORING_OK && exactRead.mTime == piTick(6825), "get/set round trip preserves exact tick and key count");
    requireRepeat(ImmAuthoring_KeyRemove(doc, target, movedKey.property, readKey.timeSeconds) == IMM_AUTHORING_OK,
        "remove exact native key through queried seconds");
    presentHierarchyEdit();
    requireRepeat(ImmAuthoring_KeyGetCount(doc, target, movedKey.property, &visibilityCount) == IMM_AUTHORING_OK &&
        visibilityCount == 0, "get/remove round trip removes the original native tick");
    for (double invalidTime : { -1.0, std::numeric_limits<double>::infinity(),
        std::numeric_limits<double>::quiet_NaN(), std::numeric_limits<double>::max(),
        static_cast<double>(INT64_MAX) / static_cast<double>(piTick::FromOneSecond()) })
    {
        movedKey.timeSeconds = invalidTime;
        requireRepeat(ImmAuthoring_KeySet(doc, target, &movedKey) == IMM_AUTHORING_INVALID_ARGUMENT &&
            ImmAuthoring_KeyRemove(doc, target, movedKey.property, invalidTime) == IMM_AUTHORING_INVALID_ARGUMENT,
            "authoring key time rejects negative/nonfinite/overflow values before integer conversion");
    }
    requireRepeat(ImmAuthoring_KeyGetCount(doc, target, movedKey.property, &visibilityCount) == IMM_AUTHORING_OK &&
        visibilityCount == 0, "invalid time requests leave canonical key track unchanged");
    std::puts("[IMM_KEY_TIME_QUANTIZATION_TEST] pass=1 exact24fpsTick=6825 getSetRemove=1 invalidTimesRejected=1");
    std::puts("[IMM_TIMELINE_QUERY_RETIME_TEST] pass=1 safeUnreadyTime=1 keyQueries=1 exactOffset=1 reflectedWorldTransform=1 atomicMove=1 invalidRemovalRollback=1 mixedTracksRollback=1");
    requireRepeat(ImmAuthoring_LayerDestroy(doc, group) == IMM_AUTHORING_OK, "remove renamed subtree");
    presentHierarchyEdit();
    requireRepeat(std::wstring(savedSpawn.mName) == L"Spawn before" && player.GetSpawnAreaCount(doc) == 0,
        "owned spawn name survives deletion");
    std::puts("[IMM_LAYER_RENAME_CABI_TEST] pass=1 paintGroupSpawn=1 utf8=1 copiedInput=1 queuedPreparedPreserved=1 descendants=1 stableHandles=1 ownedSpawnName=1 discardAndRejection=1");
    requireRepeat(ImmAuthoring_Detach(doc) == IMM_AUTHORING_OK, "detach through C export");
    count = 123;
    requireRepeat(ImmAuthoring_PaintGetMaxRepeatCount(doc, target, &count) == IMM_AUTHORING_INVALID_STATE && count == 123,
        "detached getter preserves caller output");
    requireRepeat(ImmAuthoring_PaintSetMaxRepeatCount(doc, target, 0) == IMM_AUTHORING_INVALID_STATE,
        "detached setter rejected");
    // A separate group-only document exercises actual nested clocks without
    // touching the paint fixture's authoring session or introducing test hooks.
    void * clockSequence = ImmExporter_CreateSequence(1, 0, 0, 0, 0, 30, 0, 0, 0, 0);
    requireRepeat(clockSequence != nullptr, "create timeline clock fixture");
    ImmExporterTransformC identity{};
    identity.qw = 1.0f; identity.scale = 1.0f;
    requireRepeat(ImmExporter_SetRootLayerProperties(clockSequence, 1, 1.0f, &identity, &identity,
        0, 0, 1, 1000, 0), "clock fixture root timing");
    void * clockRoot = ImmExporter_GetRootLayer(clockSequence);
    void * finiteTimeline = ImmExporter_CreateGroupLayer(clockSequence, nullptr, "FiniteClock", 1, 1.0f,
        &identity, &identity, 1, 100, 2);
    void * infiniteTimeline = ImmExporter_CreateGroupLayer(clockSequence, nullptr, "InfiniteClock", 1, 1.0f,
        &identity, &identity, 1, 100, 0);
    void * inactiveTimeline = ImmExporter_CreateGroupLayer(clockSequence, nullptr, "InactiveClock", 1, 1.0f,
        &identity, &identity, 1, 100, 1);
    requireRepeat(finiteTimeline && infiniteTimeline && inactiveTimeline, "clock fixture timelines");
    void * previewChild = ImmExporter_CreateGroupLayer(clockSequence, finiteTimeline, "PreviewChild", 1, 1.0f,
        &identity, &identity, 0, 0, 1);
    requireRepeat(previewChild && ImmExporter_LayerAddAnimationKey(previewChild, 0, 0, 0, 1, 0, 0, 0, &identity),
        "preview fixture child visibility");
    void * actionBoundary = ImmExporter_CreateGroupLayer(clockSequence, nullptr, "ActionBoundary", 1, 1.0f,
        &identity, &identity, 1, 126000, 1);
    requireRepeat(actionBoundary != nullptr, "Action fixture boundary");
    void * actionChild = ImmExporter_CreateGroupLayer(clockSequence, actionBoundary, "ActionChild", 1, 1.0f,
        &identity, &identity, 1, 0, 1);
    requireRepeat(actionChild && ImmExporter_LayerAddAnimationKey(actionChild, 0, 0, 0, 1, 0, 0, 0, &identity),
        "preview Action fixture timeline");
    void * actionGrandchild = ImmExporter_CreateGroupLayer(clockSequence, actionChild, "ActionGrandchild", 1, 1.0f,
        &identity, &identity, 1, 0, 1);
    requireRepeat(actionGrandchild && ImmExporter_LayerAddAnimationKey(actionGrandchild, 0, 0, 0, 1, 0, 0, 0, &identity),
        "inherited Action clock fixture");
    ImmExporterTransformC laterPlacement = identity;
    laterPlacement.tx = 9;
    requireRepeat(ImmExporter_LayerAddAnimationKey(previewChild, 1, 0, 0, 0, 0, 1.0f, 0, &identity) &&
        ImmExporter_LayerAddAnimationKey(previewChild, 1, 90, 0, 0, 0, 0.75f, 0, &identity) &&
        ImmExporter_LayerAddAnimationKey(previewChild, 9, 0, 0, 0, 0, 0, 0, &identity) &&
        ImmExporter_LayerAddAnimationKey(previewChild, 9, 90, 0, 0, 0, 0, 0, &laterPlacement),
        "preview fixture separates preview-local and held-main key selections");
    void * previewPaint = ImmExporter_CreatePaintLayer(clockSequence, finiteTimeline, "PreviewPaint", 1, 1.0f,
        &identity, &identity, 0, 0, 1);
    requireRepeat(previewPaint != nullptr, "preview fixture paint");
    for (uint32_t drawingIndex = 0; drawingIndex < 2; ++drawingIndex)
    {
        void * drawing = ImmExporter_CreateDrawing(previewPaint);
        requireRepeat(drawing && ImmExporter_DrawingInit(drawing, 1, 0), "preview fixture drawing");
        void * element = ImmExporter_DrawingGetElement(drawing, 0);
        requireRepeat(element && ImmExporter_ElementInit(element, 2, 2, 1), "preview fixture Circle element");
        ImmExporterPointC points[2]{};
        for (uint32_t index = 0; index < 2; ++index)
        {
            points[index].px = -0.5f + drawingIndex * 0.3f + index * 0.2f;
            points[index].py = 1.5f; points[index].ny = 1.0f; points[index].dz = 1.0f;
            points[index].r = 1.0f; points[index].a = 1.0f; points[index].width = 0.03f;
            points[index].length = index * 0.2f; points[index].time = static_cast<float>(index);
        }
        requireRepeat(ImmExporter_ElementSetPoints(element, 0, points, 2), "preview fixture points");
        ImmExporter_ComputeElementBounds(element); ImmExporter_ComputeDrawingBounds(drawing);
        ImmExporter_PaintAddFrame(previewPaint, ImmExporter_GetDrawingIndex(drawing));
        ImmExporter_DestroyDrawing(drawing);
    }
    for (void * layer : {finiteTimeline, infiniteTimeline, inactiveTimeline})
        requireRepeat(ImmExporter_LayerAddAnimationKey(layer, 0, layer == inactiveTimeline ? 500 : 100,
            0, 1, 0, 0, 0, &identity), "clock fixture visibility span");
    requireRepeat(ImmExporter_LayerAddAnimationKey(finiteTimeline, 8, 0, 0, 0, 20, 0, 0, &identity),
        "clock fixture finite offset");
    requireRepeat(ImmExporter_LayerAddAnimationKey(clockRoot, 6, 700, 0, 0,
        static_cast<uint32_t>(Layer::AnimAction::Stop), 0, 0, &identity), "clock fixture Stop action");
    ImmCore::CameraTrack shots;
    shots.defaultLayer = static_cast<ImmExporter::Layer*>(infiniteTimeline)->GetID();
    shots.cameras = {{shots.defaultLayer, 45, 1}, {static_cast<ImmExporter::Layer*>(previewChild)->GetID(), 60, 2}};
    shots.cuts = {{350, shots.cameras[1].layer}};
    requireRepeat(shots.Evaluate(349)->layer == shots.defaultLayer &&
        shots.Evaluate(350)->layer == shots.cameras[1].layer &&
        static_cast<ImmExporter::Sequence*>(clockSequence)->SetCameraTrack(shots), "export camera cut boundary");
    requireRepeat(ImmExporter_ExportToFile(clockSequence, "timeline-clock.imm", 96000, 0), "export timeline clock fixture");
    ImmExporter_DestroySequence(clockSequence);
    const int clockDoc = player.Load(L"timeline-clock.imm");
    requireRepeat(clockDoc >= 0 && wait([&]() {
        Player::DocumentState state{};
        player.GetDocumentState(state, clockDoc);
        return state.mLoadingState == Player::LoadingState::Loaded;
    }), "load timeline clock fixture");
    int clockRootId = -1, finiteId = -1, infiniteId = -1, inactiveId = -1, previewChildId = -1, previewPaintId = -1, actionChildId = -1, actionBoundaryId = -1, actionGrandchildId = -1;
    for (int index = 0; index < player.GetLayerCount(clockDoc); ++index)
    {
        Player::LayerInfo info{};
        requireRepeat(player.GetLayerInfoByIndex(clockDoc, index, info), "clock fixture layer enumeration");
        if (info.parentId < 0) clockRootId = info.id;
        if (std::wcscmp(info.name, L"FiniteClock") == 0) finiteId = info.id;
        if (std::wcscmp(info.name, L"InfiniteClock") == 0) infiniteId = info.id;
        if (std::wcscmp(info.name, L"InactiveClock") == 0) inactiveId = info.id;
        if (std::wcscmp(info.name, L"PreviewChild") == 0) previewChildId = info.id;
        if (std::wcscmp(info.name, L"PreviewPaint") == 0) previewPaintId = info.id;
        if (std::wcscmp(info.name, L"ActionChild") == 0) actionChildId = info.id;
        if (std::wcscmp(info.name, L"ActionBoundary") == 0) actionBoundaryId = info.id;
        if (std::wcscmp(info.name, L"ActionGrandchild") == 0) actionGrandchildId = info.id;
    }
    requireRepeat(clockRootId >= 0 && finiteId >= 0 && infiniteId >= 0 && inactiveId >= 0 && previewChildId >= 0 && previewPaintId >= 0,
        "clock fixture layer IDs");
    requireRepeat(wait([&]() {
        ImmAuthoringTimelineClock ready{};
        return ImmAuthoring_TimelineGetClock(clockDoc, clockRootId, &ready, sizeof(ready)) == IMM_AUTHORING_OK;
    }), "clock fixture CPU evaluation and paint ownership ready");
    player.Pause(clockDoc);
    requireRepeat(wait([&]() {
        Player::DocumentState state{};
        player.GetDocumentState(state, clockDoc);
        return state.mPlaybackState == Player::PlaybackState::Paused;
    }), "pause clock fixture");
    const auto readClock = [&](int layer) {
        ImmAuthoringTimelineClock value{};
        requireRepeat(ImmAuthoring_TimelineGetClock(clockDoc, layer, &value, sizeof(value)) == IMM_AUTHORING_OK &&
            value.reserved == 0 && value.evaluationRevision != 0, "read clock without attaching editing");
        return value;
    };
    requireRepeat(ImmAuthoring_SetPlaybackRange(clockDoc, -1, 20) == IMM_AUTHORING_INVALID_ARGUMENT &&
        ImmAuthoring_SetPlaybackRange(clockDoc, 50, 50) == IMM_AUTHORING_INVALID_ARGUMENT &&
        ImmAuthoring_SetPlaybackRange(clockDoc, 30, 50) == IMM_AUTHORING_OK, "validate work range");
    player.SetTime(clockDoc, piTick(350), piTick(0));
    tick();
    requireRepeat(readClock(clockRootId).localTicks == 350, "paused seek outside work range");
    ImmCameraLensV1 shot{};
    ImmAuthoringLayerPivot shotPose{sizeof(ImmAuthoringLayerPivot), 1};
    requireRepeat(ImmEvaluateCameraV1(clockDoc, -1, &shot, &shotPose) == 0 &&
        shot.layer == previewChildId && shot.verticalFovDegrees == 60 &&
        ImmEvaluateCameraV1(clockDoc, infiniteId, &shot, &shotPose) == 0 && shot.aspect == 1,
        "directed camera follows root clock, explicit monitor camera overrides cut");
    player.Resume(clockDoc);
    requireRepeat(wait([&]() { return (readClock(clockRootId).flags & IMM_AUTHORING_TIMELINE_PLAYING) != 0; }),
        "resume in work range");
    for (int sample = 0; sample < 8; ++sample)
    {
        std::this_thread::sleep_for(std::chrono::milliseconds(3));
        tick();
        const auto clock = readClock(clockRootId);
        requireRepeat(clock.localTicks >= 30 && clock.localTicks < 50, "wrap before evaluating layers");
    }
    player.Pause(clockDoc);
    requireRepeat(wait([&]() { return (readClock(clockRootId).flags & IMM_AUTHORING_TIMELINE_PLAYING) == 0; }),
        "pause work range");
    const auto pinned = readClock(clockRootId);
    requireRepeat(pinned.localTicks >= 30 && pinned.localTicks < 50, "pause inside work range");
    requireRepeat(ImmAuthoring_SetPlaybackRange(clockDoc, 0, 0) == IMM_AUTHORING_OK, "clear work range");
    player.SetTime(clockDoc, piTick(351), piTick(1)); // Evaluated root tick350, reported tick351.
    const auto rootClock = readClock(clockRootId);
    const auto finiteClock = readClock(finiteId);
    const auto infiniteClock = readClock(infiniteId);
    const auto inactiveClock = readClock(inactiveId);
    requireRepeat(rootClock.parentTimelineLayerId == -1 && rootClock.rootReportedTicks == 351 &&
        rootClock.rootEvaluatedTicks == 350 && rootClock.localTicks == 350 &&
        (rootClock.flags & IMM_AUTHORING_TIMELINE_ROOT), "root reported/evaluated clock domains");
    requireRepeat(finiteClock.parentTimelineLayerId == clockRootId && finiteClock.elapsedTicks == 270 &&
        finiteClock.localTicks == 100 && finiteClock.cycleIndex == 2 && finiteClock.canonicalRepeat == 2 &&
        finiteClock.effectiveRepeat == 2 && (finiteClock.flags & IMM_AUTHORING_TIMELINE_CLAMPED) &&
        (finiteClock.flags & IMM_AUTHORING_TIMELINE_HELD), "finite nested span offset and clamp");
    requireRepeat(infiniteClock.elapsedTicks == 250 && infiniteClock.localTicks == 50 &&
        infiniteClock.cycleIndex == 2 && !(infiniteClock.flags & IMM_AUTHORING_TIMELINE_CLAMPED),
        "infinite nested clock wraps at native duration");
    requireRepeat((inactiveClock.flags & IMM_AUTHORING_TIMELINE_INACTIVE) &&
        !(inactiveClock.flags & IMM_AUTHORING_TIMELINE_ACTIVE_SPAN) && inactiveClock.elapsedTicks == 0 &&
        inactiveClock.localTicks == 0 && inactiveClock.cycleIndex == 0, "inactive timeline does not invent a clock");
    const auto unchangedClock = readClock(clockRootId);
    requireRepeat(std::memcmp(&rootClock, &unchangedClock, sizeof(rootClock)) == 0,
        "clock queries preserve playback and all revision fields");
    player.SetTime(clockDoc, piTick(1101), piTick(1));
    const auto wrappedRoot = readClock(clockRootId);
    requireRepeat(wrappedRoot.elapsedTicks == 1100 && wrappedRoot.localTicks == 100 && wrappedRoot.cycleIndex == 1,
        "infinite root uses native wrapping rather than reported-time arithmetic");
    player.SetTime(clockDoc, piTick(700), piTick(0)); // Exactly Stop700 evaluates the authored hold at699.
    const auto actionClock = readClock(clockRootId);
    requireRepeat(actionClock.rootReportedTicks == 700 && actionClock.rootEvaluatedTicks == 699 &&
        (actionClock.flags & IMM_AUTHORING_TIMELINE_ACTION_HELD) && (actionClock.flags & IMM_AUTHORING_TIMELINE_HELD),
        "authored Stop clock keeps native one-tick hold domain");
    untouchedClock = originalClockBytes;
    requireRepeat(ImmAuthoring_TimelineGetClock(clockDoc, finiteId, &untouchedClock, sizeof(untouchedClock) - 1) ==
        IMM_AUTHORING_INVALID_ARGUMENT && ImmAuthoring_TimelineGetClock(-1, finiteId, &untouchedClock, sizeof(untouchedClock)) ==
        IMM_AUTHORING_NOT_FOUND && std::memcmp(&untouchedClock, &originalClockBytes, sizeof(untouchedClock)) == 0,
        "invalid or undersized clock requests preserve caller memory");
    requireRepeat(ImmAuthoring_TimelineGetClock(doc, sibling, &untouchedClock, sizeof(untouchedClock)) ==
        IMM_AUTHORING_UNSUPPORTED && std::memcmp(&untouchedClock, &originalClockBytes, sizeof(untouchedClock)) == 0,
        "paint layers cannot masquerade as timeline clocks");
    std::puts("[IMM_TIMELINE_CLOCK_CABI_TEST] pass=1 rootAndNested=1 finiteClamp=1 infiniteWrap=1 inactive=1 heldAndActions=1 noMutation=1 capacityPreserved=1");
    requireRepeat(ImmAuthoring_Attach(clockDoc) == IMM_AUTHORING_OK, "attach preview fixture");
    const auto mainBeforePreview = readClock(clockRootId);
    const auto finiteBeforePreview = readClock(finiteId);
    Player::LayerDiagnostics previewChildBefore{};
    requireRepeat(player.GetLayerDiagnostics(clockDoc, previewChildId, previewChildBefore) &&
        previewChildBefore.opacity == 0.75f && previewChildBefore.transform.mTranslation.x == 9,
        "held main child starts at finite-local tick100");
    requireRepeat(ImmAuthoring_TimelinePreviewControl(clockDoc, finiteId, 0, 0) == IMM_AUTHORING_OK &&
        ImmAuthoring_TimelinePreviewControl(clockDoc, finiteId, 1, 150) == IMM_AUTHORING_OK,
        "begin and seek independent preview");
    const auto previewClock = readClock(finiteId);
    requireRepeat(ImmAuthoring_TimelinePreviewControl(clockDoc, finiteId, 5, 0) == IMM_AUTHORING_INVALID_STATE &&
        !(readClock(finiteId).flags & (IMM_AUTHORING_TIMELINE_PREVIEW_AUDIO | IMM_AUTHORING_TIMELINE_PREVIEW_AUDIO_PENDING)) &&
        readClock(finiteId).elapsedTicks == previewClock.elapsedTicks,
        "audio-disabled bridge rejects preview audio without changing the held clock");
    requireRepeat(ImmAuthoring_TimelinePreviewControl(clockDoc, finiteId, 6, 0) == IMM_AUTHORING_OK &&
        ImmAuthoring_TimelinePreviewControl(clockDoc, finiteId, 7, 0) == IMM_AUTHORING_INVALID_ARGUMENT,
        "mute is idempotent and unknown preview controls are rejected");
    SpawnAreaSnapshot unavailableMainPose{};
    requireRepeat(player.GetSpawnAreaSnapshot(clockDoc, unavailableMainPose, 0, nullptr) == -4,
        "main viewpoint snapshot cannot mix preview evaluated state");
    requireRepeat((previewClock.flags & IMM_AUTHORING_TIMELINE_PREVIEW) &&
        (previewClock.flags & IMM_AUTHORING_TIMELINE_HELD) && previewClock.elapsedTicks == 150 &&
        previewClock.localTicks == 50 && previewClock.cycleIndex == 1 &&
        readClock(clockRootId).elapsedTicks == mainBeforePreview.elapsedTicks,
        "preview has its own clock and excludes parent-domain Offset/main Stop");
    requireRepeat(ImmAuthoring_TimelinePreviewControl(clockDoc, infiniteId, 0, 0) == IMM_AUTHORING_QUEUE_FULL,
        "another preview cannot replace the active session");
    ImmAuthoringKey blockedKey{};
    blockedKey.structSize = sizeof(blockedKey); blockedKey.structVersion = 1;
    blockedKey.property = IMM_AUTHORING_ANIM_PROPERTY_OPACITY; blockedKey.floatValue = 0.5f;
    blockedKey.scale = 1; blockedKey.qw = 1;
    requireRepeat(ImmAuthoring_KeySet(clockDoc, finiteId, &blockedKey) == IMM_AUTHORING_OK,
        "preview boundary edit may stage for authoritative commit validation");
    uint64_t blockedRevision = 99;
    requireRepeat(ImmAuthoring_Commit(clockDoc, &blockedRevision) == IMM_AUTHORING_UNSUPPORTED && blockedRevision == 99 &&
        ImmAuthoring_DiscardPending(clockDoc) == IMM_AUTHORING_OK, "preview rejects boundary publication without losing ownership");
    const auto requirePreviewPose = [&](float opacity, double x) {
        Player::LayerDiagnostics diagnostics{};
        requireRepeat(player.GetLayerDiagnostics(clockDoc, previewChildId, diagnostics) &&
            diagnostics.opacity == opacity && diagnostics.transform.mTranslation.x == x &&
            (readClock(finiteId).flags & IMM_AUTHORING_TIMELINE_PREVIEW) && readClock(finiteId).localTicks == 50 &&
            readClock(clockRootId).rootEvaluatedTicks == mainBeforePreview.rootEvaluatedTicks,
            "paused descendant edit uses preview-local time and preserves held main clock");
    };
    const auto presentPreviewEdit = [&]() {
        uint64_t revision = 0;
        requireRepeat(ImmAuthoring_Commit(clockDoc, &revision) == IMM_AUTHORING_OK && revision != 0,
            "seal allowed preview descendant edit");
        requireRepeat(wait([&]() {
            ImmAuthoringCommitStatus status{};
            status.structSize = sizeof(status); status.structVersion = IMM_AUTHORING_STRUCT_VERSION_1;
            requireRepeat(ImmAuthoring_GetCommitStatus(clockDoc, revision, &status) == IMM_AUTHORING_OK &&
                status.state != IMM_AUTHORING_COMMIT_REJECTED, "preview descendant commit status");
            return status.state == IMM_AUTHORING_COMMIT_PRESENTED;
        }), "preview descendant edit presents without exiting session");
    };
    ImmAuthoringKey localOpacity{};
    localOpacity.structSize = sizeof(localOpacity); localOpacity.structVersion = IMM_AUTHORING_STRUCT_VERSION_1;
    localOpacity.property = IMM_AUTHORING_ANIM_PROPERTY_OPACITY;
    localOpacity.timeSeconds = 40.0 / 12600.0; localOpacity.floatValue = 0.25f;
    ImmAuthoringKey localTransform{};
    localTransform.structSize = sizeof(localTransform); localTransform.structVersion = IMM_AUTHORING_STRUCT_VERSION_1;
    localTransform.property = IMM_AUTHORING_ANIM_PROPERTY_TRANSFORM;
    localTransform.timeSeconds = localOpacity.timeSeconds;
    localTransform.qw = 1; localTransform.scale = 1; localTransform.tx = 3;
    requirePreviewPose(1.0f, 0);
    requireRepeat(ImmAuthoring_KeySet(clockDoc, previewChildId, &localOpacity) == IMM_AUTHORING_OK,
        "insert paused preview opacity key");
    presentPreviewEdit(); requirePreviewPose(0.25f, 0);
    requireRepeat(ImmAuthoring_KeySet(clockDoc, previewChildId, &localTransform) == IMM_AUTHORING_OK,
        "insert paused preview transform key");
    presentPreviewEdit(); requirePreviewPose(0.25f, 3);
    requireRepeat(ImmEvaluateCameraV1(clockDoc, previewChildId, &shot, &shotPose) == 0 &&
        std::abs(shotPose.tx - 3.0f) < 0.001f, "monitor samples animated preview transform");
    uint64_t paintA = 0, paintB = 0, frameHandle = 0;
    requireRepeat(ImmAuthoring_DrawingGetHandle(clockDoc, previewPaintId, 0, &paintA) == IMM_AUTHORING_OK &&
        ImmAuthoring_DrawingGetHandle(clockDoc, previewPaintId, 1, &paintB) == IMM_AUTHORING_OK && paintA != paintB,
        "scoped frame fixture stable drawing handles");
    requireRepeat(ImmAuthoring_FrameSetHandle(clockDoc, previewPaintId, 0, paintB) == IMM_AUTHORING_OK,
        "queue scoped paint frame mapping");
    presentPreviewEdit();
    requireRepeat(ImmAuthoring_FrameGetDrawingHandle(clockDoc, previewPaintId, 0, &frameHandle) == IMM_AUTHORING_OK &&
        frameHandle == paintB && (readClock(finiteId).flags & IMM_AUTHORING_TIMELINE_PREVIEW), "scoped frame mapping presents in preview");
    const uint64_t editedTable[] = {paintB, paintA, paintB};
    requireRepeat(ImmAuthoring_FrameSequenceSetHandles(clockDoc, previewPaintId, editedTable, 3) == IMM_AUTHORING_OK,
        "queue scoped whole frame table");
    presentPreviewEdit(); requirePreviewPose(0.25f, 3);
    for (int property : {IMM_AUTHORING_ANIM_PROPERTY_OPACITY, IMM_AUTHORING_ANIM_PROPERTY_TRANSFORM})
    {
        requireRepeat(ImmAuthoring_KeyRemove(clockDoc, previewChildId, property, 40.0 / 12600.0) == IMM_AUTHORING_OK,
            "undo inserted preview key by removing original missing-track state");
        presentPreviewEdit();
    }
    requirePreviewPose(1.0f, 0);
    requireRepeat(ImmAuthoring_KeySet(clockDoc, previewChildId, &localOpacity) == IMM_AUTHORING_OK, "redo preview opacity key");
    presentPreviewEdit();
    requireRepeat(ImmAuthoring_KeySet(clockDoc, previewChildId, &localTransform) == IMM_AUTHORING_OK, "redo preview transform key");
    presentPreviewEdit(); requirePreviewPose(0.25f, 3);
    // Change a later key too: main-local100 must use these new values on exit,
    // while preview-local50 retains the inserted values. A blind capsule restore
    // would incorrectly expose the old held-main opacity0.75/translation9.
    localOpacity.timeSeconds = 90.0 / 12600.0; localOpacity.floatValue = 0.5f;
    localTransform.timeSeconds = localOpacity.timeSeconds; localTransform.tx = 5;
    requireRepeat(ImmAuthoring_KeySet(clockDoc, previewChildId, &localOpacity) == IMM_AUTHORING_OK,
        "replace later opacity key while preview remains paused");
    presentPreviewEdit();
    requireRepeat(ImmAuthoring_KeySet(clockDoc, previewChildId, &localTransform) == IMM_AUTHORING_OK,
        "replace later transform key while preview remains paused");
    presentPreviewEdit(); requirePreviewPose(0.25f, 3);
    requireRepeat(ImmAuthoring_TimelinePreviewControl(clockDoc, finiteId, 2, 0) == IMM_AUTHORING_OK &&
        wait([&]() { return readClock(finiteId).elapsedTicks > 150; }), "independent preview advances while main root is held");
    requireRepeat(ImmAuthoring_TimelinePreviewControl(clockDoc, finiteId, 3, 0) == IMM_AUTHORING_OK,
        "pause preview");
    const auto pausedPreview = readClock(finiteId);
    tick(); tick();
    requireRepeat(readClock(finiteId).elapsedTicks == pausedPreview.elapsedTicks &&
        readClock(clockRootId).rootEvaluatedTicks == mainBeforePreview.rootEvaluatedTicks,
        "paused preview and main clock remain fixed");
    requireRepeat(ImmAuthoring_TimelinePreviewControl(clockDoc, finiteId, 4, 0) == IMM_AUTHORING_OK,
        "exit preview");
    const auto mainAfterPreview = readClock(clockRootId);
    const auto finiteAfterPreview = readClock(finiteId);
    requireRepeat(!(finiteAfterPreview.flags & IMM_AUTHORING_TIMELINE_PREVIEW) &&
        mainAfterPreview.rootReportedTicks == mainBeforePreview.rootReportedTicks &&
        mainAfterPreview.rootEvaluatedTicks == mainBeforePreview.rootEvaluatedTicks &&
        finiteAfterPreview.elapsedTicks == finiteBeforePreview.elapsedTicks &&
        finiteAfterPreview.flags == finiteBeforePreview.flags,
        "preview exit restores held main and nested clocks/intent exactly");
    Player::LayerDiagnostics previewChildAfter{};
    uint32_t retainedKeys = 0;
    requireRepeat(player.GetLayerDiagnostics(clockDoc, previewChildId, previewChildAfter) &&
        previewChildAfter.opacity == 0.5f && previewChildAfter.transform.mTranslation.x == 5 &&
        ImmAuthoring_KeyGetCount(clockDoc, previewChildId, IMM_AUTHORING_ANIM_PROPERTY_OPACITY, &retainedKeys) ==
        IMM_AUTHORING_OK && retainedKeys == 3 &&
        ImmAuthoring_KeyGetCount(clockDoc, previewChildId, IMM_AUTHORING_ANIM_PROPERTY_TRANSFORM, &retainedKeys) ==
        IMM_AUTHORING_OK && retainedKeys == 3,
        "preview exit retains edited canonical tracks and reevaluates them at held main time");
    std::puts("[IMM_SCOPED_PREVIEW_EDIT_CABI_TEST] pass=1 pausedLocalKeys=1 presentedInPreview=1 undoRemove=1 redo=1 canonicalTracksRetained=1 heldMainReevaluated=1");
    for (int frameIndex = 0; frameIndex < 3; ++frameIndex)
        requireRepeat(ImmAuthoring_FrameGetDrawingHandle(clockDoc, previewPaintId, frameIndex, &frameHandle) == IMM_AUTHORING_OK &&
            frameHandle == editedTable[frameIndex], "scoped edited frame table survives preview exit");
    requireRepeat(ImmAuthoring_DrawingGetHandle(clockDoc, previewPaintId, 0, &frameHandle) == IMM_AUTHORING_OK &&
        frameHandle == paintA && ImmAuthoring_DrawingGetHandle(clockDoc, previewPaintId, 1, &frameHandle) == IMM_AUTHORING_OK &&
        frameHandle == paintB, "scoped frame editing retains drawing identities");
    for (bool reject : {false, true})
    {
        requireRepeat(ImmAuthoring_TimelinePreviewControl(clockDoc, finiteId, 0, 0) == IMM_AUTHORING_OK &&
            ImmAuthoring_TimelinePreviewControl(clockDoc, finiteId, 1, 150) == IMM_AUTHORING_OK,
            "begin pending-exit preview");
        ImmAuthoringKey pendingKey{};
        pendingKey.structSize = sizeof(pendingKey); pendingKey.structVersion = IMM_AUTHORING_STRUCT_VERSION_1;
        pendingKey.property = IMM_AUTHORING_ANIM_PROPERTY_LOOP; pendingKey.boolValue = reject ? 0 : 1;
        _putenv_s("IMM_LIVE_EDIT_HOLD_PAINT_PLAYBACK_KEYS", "1");
        requireRepeat(ImmAuthoring_KeySet(clockDoc, previewPaintId, &pendingKey) == IMM_AUTHORING_OK,
            "queue held scoped playback key");
        uint64_t revision = 0;
        requireRepeat(ImmAuthoring_Commit(clockDoc, &revision) == IMM_AUTHORING_OK && revision != 0,
            "commit held scoped playback key");
        ImmAuthoringCommitStatus status{};
        requireRepeat(wait([&]() {
            status.structSize = sizeof(status); status.structVersion = IMM_AUTHORING_STRUCT_VERSION_1;
            requireRepeat(ImmAuthoring_GetCommitStatus(clockDoc, revision, &status) == IMM_AUTHORING_OK, "held scoped key status");
            return status.state == IMM_AUTHORING_COMMIT_PREPARED;
        }), "scoped key waits before publication");
        requireRepeat(ImmAuthoring_TimelinePreviewControl(clockDoc, finiteId, 4, 0) == IMM_AUTHORING_QUEUE_FULL &&
            (readClock(finiteId).flags & IMM_AUTHORING_TIMELINE_PREVIEW), "pending preview exit reports busy and retains context");
        if (reject) _putenv_s("IMM_LIVE_EDIT_FAIL_PRESENT", "1");
        _putenv_s("IMM_LIVE_EDIT_HOLD_PAINT_PLAYBACK_KEYS", "");
        requireRepeat(wait([&]() {
            status.structSize = sizeof(status); status.structVersion = IMM_AUTHORING_STRUCT_VERSION_1;
            requireRepeat(ImmAuthoring_GetCommitStatus(clockDoc, revision, &status) == IMM_AUTHORING_OK, "draining scoped key status");
            return status.state == IMM_AUTHORING_COMMIT_PRESENTED || status.state == IMM_AUTHORING_COMMIT_REJECTED;
        }), "pending scoped key reaches terminal state");
        _putenv_s("IMM_LIVE_EDIT_FAIL_PRESENT", "");
        requireRepeat(status.state == (reject ? IMM_AUTHORING_COMMIT_REJECTED : IMM_AUTHORING_COMMIT_PRESENTED) &&
            status.result == (reject ? -10 : 0), "pending preview key preserves success/rejection semantics");
        requireRepeat(wait([&]() { return !(readClock(finiteId).flags & IMM_AUTHORING_TIMELINE_PREVIEW); }),
            "pending exit drains automatically after terminal key publication");
        ImmAuthoringKey retainedLoop{};
        retainedLoop.structSize = sizeof(retainedLoop); retainedLoop.structVersion = IMM_AUTHORING_STRUCT_VERSION_1;
        requireRepeat(ImmAuthoring_KeyGet(clockDoc, previewPaintId, IMM_AUTHORING_ANIM_PROPERTY_LOOP, 0, &retainedLoop) ==
            IMM_AUTHORING_OK && retainedLoop.boolValue == 1 &&
            readClock(clockRootId).rootEvaluatedTicks == mainBeforePreview.rootEvaluatedTicks,
            "successful key survives exit and rejected replacement preserves it with held main clock");
    }
    std::puts("[IMM_PREVIEW_PENDING_EXIT_CABI_TEST] pass=1 busyWhilePrepared=1 presentedDrain=1 rejectedDrain=1 scopedFrameTableRetained=1 stableDrawings=1");
    requireRepeat(ImmAuthoring_TimelinePreviewControl(clockDoc, finiteId, 0, 0) == IMM_AUTHORING_OK &&
        player.SetLayerOpacity(clockDoc, finiteId, 0.42f) &&
        !(readClock(finiteId).flags & IMM_AUTHORING_TIMELINE_PREVIEW), "legacy override exits preview before applying");
    Player::LayerDiagnostics overrideDiagnostics{};
    requireRepeat(player.GetLayerDiagnostics(clockDoc, finiteId, overrideDiagnostics) &&
        overrideDiagnostics.opacityOverrideEnabled && overrideDiagnostics.opacityOverrideValue == 0.42f,
        "successful legacy override survives preview exit");
    requireRepeat(ImmAuthoring_TimelinePreviewControl(clockDoc, inactiveId, 0, 0) == IMM_AUTHORING_OK &&
        (readClock(inactiveId).flags & IMM_AUTHORING_TIMELINE_ACTIVE_SPAN), "inactive main occurrence can preview independently");
    requireRepeat(ImmAuthoring_Detach(clockDoc) == IMM_AUTHORING_OK &&
        !(readClock(inactiveId).flags & IMM_AUTHORING_TIMELINE_PREVIEW), "detach ends preview safely");
    std::puts("[IMM_TIMELINE_PREVIEW_CABI_TEST] pass=1 independentClock=1 pausedMain=1 heldRestore=1 boundaryPublicationBlocked=1 scopedEdits=1 inactiveScope=1 detach=1 mutedAudioOnly=1");
    requireRepeat(actionChildId >= 0 && actionBoundaryId >= 0, "Action fixture IDs");
    requireRepeat(ImmAuthoring_Attach(clockDoc) == IMM_AUTHORING_OK, "reattach after detach lifecycle coverage");
    ImmAuthoringKey action{};
    action.structSize = sizeof(action); action.structVersion = IMM_AUTHORING_STRUCT_VERSION_1;
    action.property = IMM_AUTHORING_ANIM_PROPERTY_ACTION;
    action.qw = 1; action.scale = 1;
    const auto setAction = [&](int layer, int64_t at, Layer::AnimAction kind) {
        action.timeSeconds = static_cast<double>(at) / 12600.0;
        action.uintValue = static_cast<uint32_t>(kind);
        const int32_t result = ImmAuthoring_KeySet(clockDoc, layer, &action);
        if (result != IMM_AUTHORING_OK) std::fprintf(stderr, "[IMM_ACTION_PUBLICATION_CABI_TEST] stage result=%d layer=%d at=%lld kind=%u\n",
            result, layer, static_cast<long long>(at), action.uintValue);
        requireRepeat(result == IMM_AUTHORING_OK, "stage Action key");
    };
    const auto removeAction = [&](int layer, int64_t at) {
        requireRepeat(ImmAuthoring_KeyRemove(clockDoc, layer, IMM_AUTHORING_ANIM_PROPERTY_ACTION,
            static_cast<double>(at) / 12600.0) == IMM_AUTHORING_OK, "stage Action removal");
    };
    const auto heldMainActionClock = readClock(clockRootId);
    setAction(clockRootId, 50, Layer::AnimAction::Play); presentPreviewEdit();
    setAction(clockRootId, 100, Layer::AnimAction::Play); presentPreviewEdit();
    requireRepeat(player.GetChapterCount(clockDoc) == 3 && player.GetCurrentChapter(clockDoc) == 2 &&
        readClock(clockRootId).elapsedTicks == heldMainActionClock.elapsedTicks, "root Action publication refreshes chapters without seeking");
    removeAction(clockRootId, 50); removeAction(clockRootId, 100); presentPreviewEdit();
    requireRepeat(player.GetChapterCount(clockDoc) == 2 && player.GetCurrentChapter(clockDoc) == 0 &&
        readClock(clockRootId).elapsedTicks == heldMainActionClock.elapsedTicks, "removing last Play restores Stop chapter mode and hold");
    action.uintValue = static_cast<uint32_t>(Layer::AnimAction::MakeDefault);
    requireRepeat(ImmAuthoring_KeySet(clockDoc, clockRootId, &action) == IMM_AUTHORING_UNSUPPORTED,
        "MakeDefault remains unsupported until effect provenance exists");
    action.uintValue = static_cast<uint32_t>(Layer::AnimAction::Play);
    requireRepeat(ImmAuthoring_KeySet(clockDoc, actionChildId, &action) == IMM_AUTHORING_UNSUPPORTED,
        "nonroot Play is not exposed as functional");
    action.uintValue = static_cast<uint32_t>(Layer::AnimAction::Stop); action.boolValue = 1;
    requireRepeat(ImmAuthoring_KeySet(clockDoc, clockRootId, &action) == IMM_AUTHORING_INVALID_ARGUMENT,
        "caller cannot inject consumed flags");
    action.boolValue = 0; action.interpolation = IMM_AUTHORING_INTERPOLATION_LINEAR;
    requireRepeat(ImmAuthoring_KeySet(clockDoc, clockRootId, &action) == IMM_AUTHORING_INVALID_ARGUMENT,
        "Action requires Step interpolation");
    action.interpolation = IMM_AUTHORING_INTERPOLATION_NONE;
    requireRepeat(ImmAuthoring_TimelinePreviewControl(clockDoc, actionBoundaryId, 0, 20) == IMM_AUTHORING_OK,
        "begin Action publication preview");
    setAction(actionChildId, 10, Layer::AnimAction::Stop); presentPreviewEdit();
    requireRepeat(ImmAuthoring_TimelinePreviewControl(clockDoc, actionBoundaryId, 2, 0) == IMM_AUTHORING_OK && wait([&]() {
        return readClock(actionChildId).elapsedTicks >= 25;
    }) && !(readClock(actionChildId).flags & IMM_AUTHORING_TIMELINE_ACTION_HELD),
        "new past preview Action is consumed without retroactive Stop");
    requireRepeat(ImmAuthoring_TimelinePreviewControl(clockDoc, actionBoundaryId, 1, 20) == IMM_AUTHORING_OK,
        "hold Action preview for retime");
    removeAction(actionChildId, 10); setAction(actionChildId, 2520, Layer::AnimAction::Stop); presentPreviewEdit();
    const bool futureActionStopped = ImmAuthoring_TimelinePreviewControl(clockDoc, actionBoundaryId, 2, 0) == IMM_AUTHORING_OK && wait([&]() {
        return (readClock(actionChildId).flags & IMM_AUTHORING_TIMELINE_ACTION_HELD) != 0;
    });
    std::fprintf(stderr, "[IMM_ACTION_PUBLICATION_CABI_TEST] future stopped=%d childElapsed=%lld flags=%u main=%lld expectedMain=%lld\n",
        futureActionStopped, static_cast<long long>(readClock(actionChildId).elapsedTicks), readClock(actionChildId).flags,
        static_cast<long long>(readClock(clockRootId).elapsedTicks), static_cast<long long>(heldMainActionClock.elapsedTicks));
    requireRepeat(futureActionStopped && readClock(actionChildId).elapsedTicks == 2519 &&
        readClock(clockRootId).elapsedTicks == heldMainActionClock.elapsedTicks,
        "retimed future Action arms independent sidecar and preserves main");
    requireRepeat(actionGrandchildId >= 0 && readClock(actionGrandchildId).elapsedTicks == 2519 &&
        (readClock(actionGrandchildId).flags & IMM_AUTHORING_TIMELINE_HELD) &&
        (readClock(actionGrandchildId).flags & IMM_AUTHORING_TIMELINE_ACTION_HELD),
        "descendant clock and flags inherit the parent Action hold");
    requireRepeat(ImmAuthoring_TimelinePreviewControl(clockDoc, actionBoundaryId, 3, 0) == IMM_AUTHORING_OK, "pause held Action preview");
    removeAction(actionChildId, 2520); presentPreviewEdit();
    requireRepeat(readClock(actionChildId).elapsedTicks == 2519 &&
        (readClock(actionChildId).flags & IMM_AUTHORING_TIMELINE_ACTION_HELD), "authored removal preserves existing runtime hold");
    requireRepeat(ImmAuthoring_TimelinePreviewControl(clockDoc, actionBoundaryId, 1, 0) == IMM_AUTHORING_OK &&
        ImmAuthoring_TimelinePreviewControl(clockDoc, actionBoundaryId, 2, 0) == IMM_AUTHORING_OK && wait([&]() {
            return readClock(actionChildId).elapsedTicks > 85;
        }) && !(readClock(actionChildId).flags & IMM_AUTHORING_TIMELINE_ACTION_HELD), "explicit seek clears removed Action hold");
    requireRepeat(ImmAuthoring_TimelinePreviewControl(clockDoc, actionBoundaryId, 4, 0) == IMM_AUTHORING_OK,
        "exit Action publication preview");
    std::puts("[IMM_ACTION_PUBLICATION_CABI_TEST] rootChapters=1 targetValidation=1 newPastConsumed=1 retimeFutureArmed=1 holdPreserved=1 explicitSeekRelease=1 mainFrozen=1");
    requireRepeat(ImmAuthoring_GroupSetTimeline(clockDoc, clockRootId, 1, 100, 0) == IMM_AUTHORING_UNSUPPORTED &&
        ImmAuthoring_GroupSetTimeline(clockDoc, previewPaintId, 1, 100, 0) == IMM_AUTHORING_UNSUPPORTED &&
        ImmAuthoring_GroupSetTimeline(clockDoc, finiteId, 1, -1, 0) == IMM_AUTHORING_INVALID_ARGUMENT,
        "reject invalid group timeline targets and duration");
    const auto beforeGroupEdit = readClock(clockRootId);
    requireRepeat(ImmAuthoring_GroupSetTimeline(clockDoc, finiteId, 0, 0, 1) == IMM_AUTHORING_OK,
        "queue conversion to ordinary group");
    presentPreviewEdit();
    ImmAuthoringTimelineClock disabledClock{};
    requireRepeat(ImmAuthoring_TimelineGetClock(clockDoc, finiteId, &disabledClock, sizeof(disabledClock)) ==
        IMM_AUTHORING_UNSUPPORTED, "ordinary group no longer owns a clock");
    requireRepeat(ImmAuthoring_GroupSetTimeline(clockDoc, finiteId, 1, 3150, 0) == IMM_AUTHORING_OK,
        "queue looping group timeline");
    presentPreviewEdit();
    const auto afterGroupEdit = readClock(finiteId);
    requireRepeat(afterGroupEdit.durationTicks == 3150 && afterGroupEdit.canonicalRepeat == 0 &&
        readClock(clockRootId).localTicks == beforeGroupEdit.localTicks, "group loop preserves main clock");
    int32_t newSequenceId = -1;
    requireRepeat(ImmAuthoring_LayerCreateAt(clockDoc, clockRootId, IMM_AUTHORING_LAYER_SEQUENCE,
        0, "Nested", 6, &newSequenceId) == IMM_AUTHORING_OK, "queue sequence directly");
    presentPreviewEdit();
    const auto createdClock = readClock(newSequenceId);
    requireRepeat(createdClock.parentTimelineLayerId == clockRootId &&
        createdClock.durationTicks == 0 && createdClock.canonicalRepeat == 1 &&
        readClock(clockRootId).localTicks == beforeGroupEdit.localTicks,
        "sequence publishes with its own non-looping clock and preserves parent time");
    uint64_t sequenceHistoryBytes = 0;
    requireRepeat(ImmAuthoring_GetPaintLayerHistoryBytes(clockDoc, newSequenceId, &sequenceHistoryBytes) == 0 &&
        sequenceHistoryBytes > 0 && ImmAuthoring_PaintLayerHistory(clockDoc, newSequenceId, 1) == 0,
        "retain a newly created sequence");
    presentPreviewEdit();
    requireRepeat(ImmAuthoring_GetPaintLayerHistoryBytes(clockDoc, newSequenceId, &sequenceHistoryBytes) != 0 &&
        ImmAuthoring_PaintLayerHistory(clockDoc, newSequenceId, 2) == 0, "restore a suspended sequence");
    presentPreviewEdit();
    const auto restoredClock = readClock(newSequenceId);
    requireRepeat(restoredClock.parentTimelineLayerId == clockRootId &&
        restoredClock.canonicalRepeat == createdClock.canonicalRepeat &&
        readClock(clockRootId).localTicks == beforeGroupEdit.localTicks, "sequence undo preserves the parent clock");
    std::puts("[IMM_GROUP_TIMING] converted=1 loop=1 rootPreserved=1");
    // Execution history, not key-time sorting, determines the effective default.
    void * defaultSequence = ImmExporter_CreateSequence(1, 0, 0, 0, 0, 30, 0, 0, 0, 0);
    requireRepeat(defaultSequence && ImmExporter_SetRootLayerProperties(defaultSequence, 1, 1, &identity, &identity,
        0, 0, 1, 0, 0), "default Action sequence");
    void * defaultBase = ImmExporter_CreateSpawnAreaLayer(defaultSequence, nullptr, "DefaultBase", &identity, 1);
    void * defaultScope = ImmExporter_CreateGroupLayer(defaultSequence, nullptr, "DefaultScope", 1, 1,
        &identity, &identity, 1, 0, 1);
    void * defaultA = ImmExporter_CreateSpawnAreaLayer(defaultSequence, defaultScope, "DefaultA", &identity, 1);
    void * defaultB = ImmExporter_CreateSpawnAreaLayer(defaultSequence, defaultScope, "DefaultB", &identity, 1);
    requireRepeat(defaultBase && defaultScope && defaultA && defaultB, "default Action layers");
    for (void * layer : { defaultBase, defaultScope, defaultA, defaultB })
        requireRepeat(ImmExporter_LayerAddAnimationKey(layer, 0, 0, 0, 1, 0, 0, 0, &identity), "default fixture visibility");
    requireRepeat(ImmExporter_LayerAddAnimationKey(defaultA, 6, 2000000000, 0, 0, 3, 0, 0, &identity) &&
        ImmExporter_LayerAddAnimationKey(defaultB, 6, 1000000000, 0, 0, 3, 0, 0, &identity) &&
        ImmExporter_SetInitialSpawnArea(defaultSequence, defaultBase) &&
        ImmExporter_ExportToFile(defaultSequence, "default-actions.imm", 96000, 0), "default fixture export");
    ImmExporter_DestroySequence(defaultSequence);
    const int defaultDoc = player.Load(L"default-actions.imm", {false, false, true});
    requireRepeat(defaultDoc >= 0 && wait([&]() {
        Player::DocumentState state{}; player.GetDocumentState(state, defaultDoc);
        return state.mLoadingState == Player::LoadingState::Loaded;
    }), "load default Action fixture");
    player.Pause(defaultDoc);
    requireRepeat(wait([&]() {
        Player::DocumentState state{}; player.GetDocumentState(state, defaultDoc);
        return state.mPlaybackState == Player::PlaybackState::Paused;
    }) && ImmAuthoring_Attach(defaultDoc) == IMM_AUTHORING_OK, "pause and attach default fixture");
    int defaultRootId = -1, defaultBaseId = -1, defaultAId = -1, defaultBId = -1, defaultScopeId = -1;
    for (int index = 0; index < player.GetLayerCount(defaultDoc); ++index)
    {
        Player::LayerInfo info{};
        requireRepeat(player.GetLayerInfoByIndex(defaultDoc, index, info), "default layer query");
        if (info.parentId < 0) defaultRootId = info.id;
        if (std::wcscmp(info.name, L"DefaultBase") == 0) defaultBaseId = info.id;
        if (std::wcscmp(info.name, L"DefaultA") == 0) defaultAId = info.id;
        if (std::wcscmp(info.name, L"DefaultB") == 0) defaultBId = info.id;
        if (std::wcscmp(info.name, L"DefaultScope") == 0) defaultScopeId = info.id;
    }
    requireRepeat(defaultRootId >= 0 && defaultBaseId >= 0 && defaultAId >= 0 && defaultBId >= 0 && defaultScopeId >= 0,
        "default fixture IDs");
    const int activeDefaultOrdinal = player.GetSpawnArea(defaultDoc);
    const auto defaultClock = [&]() {
        ImmAuthoringTimelineClock value{};
        requireRepeat(ImmAuthoring_TimelineGetClock(defaultDoc, defaultRootId, &value, sizeof(value)) == IMM_AUTHORING_OK,
            "default root clock");
        return value.elapsedTicks;
    };
    const auto presentDefaultEdit = [&]() {
        uint64_t revision = 0;
        requireRepeat(ImmAuthoring_Commit(defaultDoc, &revision) == IMM_AUTHORING_OK, "commit default Action edit");
        requireRepeat(wait([&]() {
            ImmAuthoringCommitStatus status{}; status.structSize = sizeof(status); status.structVersion = IMM_AUTHORING_STRUCT_VERSION_1;
            requireRepeat(ImmAuthoring_GetCommitStatus(defaultDoc, revision, &status) == IMM_AUTHORING_OK &&
                status.state != IMM_AUTHORING_COMMIT_REJECTED, "default Action status");
            return status.state == IMM_AUTHORING_COMMIT_PRESENTED;
        }), "default Action presents");
    };
    const auto setDefaultKey = [&](int layer, int64_t time) {
        ImmAuthoringKey key{}; key.structSize = sizeof(key); key.structVersion = IMM_AUTHORING_STRUCT_VERSION_1;
        key.property = IMM_AUTHORING_ANIM_PROPERTY_ACTION; key.uintValue = 3; key.timeSeconds = static_cast<double>(time) / 12600.0;
        key.qw = 1; key.scale = 1;
        requireRepeat(ImmAuthoring_KeySet(defaultDoc, layer, &key) == IMM_AUTHORING_OK, "stage MakeDefault");
    };
    const auto removeDefaultKey = [&](int layer, int64_t time) {
        requireRepeat(ImmAuthoring_KeyRemove(defaultDoc, layer, IMM_AUTHORING_ANIM_PROPERTY_ACTION,
            static_cast<double>(time) / 12600.0) == IMM_AUTHORING_OK, "remove MakeDefault");
    };
    // This addition must reserve for both other, still-unexecuted identities.
    setDefaultKey(defaultBaseId, 500000000); presentDefaultEdit();
    player.SetTime(defaultDoc, piTick(2000000010), piTick(0));
    requireRepeat(player.GetInitialSpawnAreaLayerId(defaultDoc) == defaultBId && player.GetSpawnArea(defaultDoc) == activeDefaultOrdinal,
        "actual traversal execution order wins over largest key timestamp without selecting a viewpoint");
    requireRepeat(ImmAuthoring_GetSpawnAreaLayerId(defaultDoc, -1) == defaultBaseId,
        "authored initial viewpoint is independent of timeline actions");
    const int64_t heldDefaultClock = defaultClock();
    removeDefaultKey(defaultBId, 1000000000); presentDefaultEdit();
    requireRepeat(player.GetInitialSpawnAreaLayerId(defaultDoc) == defaultAId && defaultClock() == heldDefaultClock,
        "removing executed MakeDefault restores prior executed effect without seek");
    setDefaultKey(defaultBId, 1000000000); presentDefaultEdit();
    requireRepeat(player.GetInitialSpawnAreaLayerId(defaultDoc) == defaultBId && defaultClock() == heldDefaultClock,
        "Undo restores effect history without replay");
    requireRepeat(ImmAuthoring_SetInitialSpawnArea(defaultDoc, defaultBaseId) == IMM_AUTHORING_OK, "explicit default override");
    presentDefaultEdit();
    removeDefaultKey(defaultBId, 1000000000); presentDefaultEdit();
    setDefaultKey(defaultBId, 1000000000); presentDefaultEdit();
    requireRepeat(player.GetInitialSpawnAreaLayerId(defaultDoc) == defaultBaseId,
        "later explicit choice supersedes earlier Action history");
    player.SetTime(defaultDoc, piTick(0), piTick(0));
    player.SetTime(defaultDoc, piTick(2000000010), piTick(0));
    requireRepeat(player.GetInitialSpawnAreaLayerId(defaultDoc) == defaultBId, "rearmed execution history");
    const int64_t mainDefaultClock = defaultClock();
    requireRepeat(ImmAuthoring_TimelinePreviewControl(defaultDoc, defaultScopeId, 0, 2000000000) == IMM_AUTHORING_OK &&
        ImmAuthoring_TimelinePreviewControl(defaultDoc, defaultScopeId, 2, 0) == IMM_AUTHORING_OK, "play independent default preview");
    requireRepeat(wait([&]() { tick(); return player.GetInitialSpawnAreaLayerId(defaultDoc) == defaultBId; }), "preview keeps main default");
    removeDefaultKey(defaultBId, 1000000000); presentDefaultEdit();
    requireRepeat(player.GetInitialSpawnAreaLayerId(defaultDoc) == defaultBId && defaultClock() == mainDefaultClock,
        "preview publication defers main effect reconciliation");
    requireRepeat(ImmAuthoring_TimelinePreviewControl(defaultDoc, defaultScopeId, 4, 0) == IMM_AUTHORING_OK &&
        player.GetInitialSpawnAreaLayerId(defaultDoc) == defaultAId && defaultClock() == mainDefaultClock,
        "preview exit reconciles retained canonical keys at frozen main state");
    setDefaultKey(defaultBId, 1000000000); presentDefaultEdit();
    requireRepeat(player.GetInitialSpawnAreaLayerId(defaultDoc) == defaultBId && player.GetSpawnArea(defaultDoc) == activeDefaultOrdinal,
        "post-preview Undo restores default without changing active viewpoint");
    requireRepeat(ImmAuthoring_LayerDestroy(defaultDoc, defaultBId) == IMM_AUTHORING_OK, "delete effective default target");
    presentDefaultEdit();
    requireRepeat(player.GetInitialSpawnAreaLayerId(defaultDoc) == defaultAId && player.GetSpawnArea(defaultDoc) == activeDefaultOrdinal,
        "target deletion restores surviving effect and keeps active viewpoint");
    std::puts("[IMM_DEFAULT_ACTION_CABI_TEST] executionOrder=1 undo=1 explicitChoice=1 previewIsolation=1 exitReconcile=1 deletionFallback=1 activeSelectionStable=1");
    int soundId = -1;
    const int16_t samples[] = { -32768, 32767, 1, -2, 0, 0, 75, -1024 };
    requireRepeat(ImmAuthoring_SoundCreatePcm16(defaultDoc, defaultRootId, "Stereo", 6, 48000, 2,
        reinterpret_cast<const uint8_t *>(samples), sizeof(samples), &soundId) == 0, "create offline audio fixture");
    presentDefaultEdit();
    ImmAuthoringRevisions audioRevision{sizeof(ImmAuthoringRevisions), 1};
    requireRepeat(ImmAuthoring_GetRevisions(defaultDoc, &audioRevision) == 0, "sound revision");
    int32_t audioInfo[4]{};
    const int16_t *audioData = nullptr;
    void *audioOwner = nullptr;
    const auto capture = [&](uint64_t revision, int budget) {
        return ImmAuthoring_CaptureSoundPcm(defaultDoc, soundId, revision, budget, audioInfo, &audioData, &audioOwner);
    };
    requireRepeat(capture(audioRevision.presented - 1, sizeof(samples)) == IMM_AUTHORING_INVALID_STATE &&
        !audioOwner && !audioData, "reject stale sound source");
    requireRepeat(capture(audioRevision.presented, sizeof(samples) - 1) == IMM_AUTHORING_OUT_OF_MEMORY &&
        !audioOwner && !audioData, "enforce sound budget");
    requireRepeat(capture(audioRevision.presented, sizeof(samples)) == 0 && audioOwner && audioData &&
        audioInfo[0] == 48000 && audioInfo[1] == 2 && audioInfo[2] == 8 && audioInfo[3] == 1 &&
        std::memcmp(audioData, samples, sizeof(samples)) == 0, "preserve offline stereo samples");
    ImmAuthoring_ReleaseSoundPcm(audioOwner);
    uint64_t sourceVersion, sourceBytes;
    int32_t sourceChannels;
    void *swap = nullptr;
    const int16_t mono[] = { 16, 32, -16 };
    requireRepeat(ImmAuthoring_GetSoundSourceInfo(defaultDoc, soundId, &sourceVersion, &sourceBytes, &sourceChannels) == 0 &&
        !sourceVersion && sourceBytes == sizeof(samples) && sourceChannels == 2, "inspect original source");
    requireRepeat(ImmAuthoring_CreateSoundSwap(defaultDoc, soundId, 24000, 1,
        reinterpret_cast<const uint8_t *>(mono), sizeof(mono), &swap) == 0 && swap, "prepare replacement");
    for (int i = 0; i < 3; ++i)
    {
        const bool original = i == 1;
        requireRepeat(ImmAuthoring_QueueSoundSwap(defaultDoc, soundId, sourceVersion, swap) == 0, "swap source");
        presentDefaultEdit();
        requireRepeat(ImmAuthoring_QueueSoundSwap(defaultDoc, soundId, sourceVersion, swap) == IMM_AUTHORING_INVALID_STATE,
            "reject stale source");
        requireRepeat(ImmAuthoring_GetSoundSourceInfo(defaultDoc, soundId, &sourceVersion, &sourceBytes, &sourceChannels) == 0 &&
            sourceVersion == (original ? 0 : 1) && sourceChannels == (original ? 2 : 1), "undo and redo source identity");
        requireRepeat(ImmAuthoring_GetRevisions(defaultDoc, &audioRevision) == 0 &&
            capture(audioRevision.presented, sizeof(samples)) == 0 && audioInfo[0] == (original ? 48000 : 24000) &&
            sourceBytes == (original ? sizeof(samples) : sizeof(mono)) &&
            std::memcmp(audioData, original ? samples : mono, sourceBytes) == 0, "swap restores exact samples and rate");
        ImmAuthoring_ReleaseSoundPcm(audioOwner);
    }
    ImmAuthoring_ReleaseSoundSwap(swap);
    ImmSoundSpatialV1 spatialSound{2, 1, 2, .25f, 8.f, .4f, .3f, .1f, .2f}, actualSound{};
    requireRepeat(ImmAuthoring_QueueSoundSpatial(defaultDoc, soundId, &spatialSound) == 0, "queue mono frustum");
    presentDefaultEdit();
    requireRepeat(ImmAuthoring_GetSoundSpatial(defaultDoc, soundId, &actualSound) == 0 &&
        !std::memcmp(&spatialSound, &actualSound, sizeof(actualSound)), "publish spatial sound");
    spatialSound.farDistance = .1f;
    requireRepeat(ImmAuthoring_QueueSoundSpatial(defaultDoc, soundId, &spatialSound) == IMM_AUTHORING_INVALID_ARGUMENT,
        "reject inverted distance range");
    const uint8_t *soundFile = nullptr;
    uint64_t soundFileSize = 0;
    FILE *soundOutput = nullptr;
    requireRepeat(ImmAuthoring_GetRevisions(defaultDoc, &audioRevision) == 0 &&
        ImmAuthoring_SavePaintToMemory(defaultDoc, audioRevision.presented, &soundFile, &soundFileSize) == 0 &&
        _wfopen_s(&soundOutput, L"sound-edit.imm", L"wb") == 0 &&
        fwrite(soundFile, 1, soundFileSize, soundOutput) == soundFileSize && fclose(soundOutput) == 0, "save sound edit");
    ImmAuthoring_ReleasePaintSave(soundFile);
    player.UnloadAllSync();
    const int soundDoc = player.Load(L"sound-edit.imm", {false, false, true});
    requireRepeat(soundDoc >= 0 && wait([&]() {
        Player::DocumentState state{}; player.GetDocumentState(state, soundDoc);
        return state.mLoadingState == Player::LoadingState::Loaded;
    }), "reopen edited sound");
    player.Pause(soundDoc);
    requireRepeat(wait([&]() {
        Player::DocumentState state{}; player.GetDocumentState(state, soundDoc);
        return state.mPlaybackState == Player::PlaybackState::Paused;
    }) && ImmAuthoring_Attach(soundDoc) == 0, "attach reopened sound");
    int restoredSound = -1;
    for (int index = 0; index < player.GetLayerCount(soundDoc); ++index)
    {
        Player::LayerInfo info{};
        requireRepeat(player.GetLayerInfoByIndex(soundDoc, index, info), "reopened sound query");
        if (std::wcscmp(info.name, L"Stereo") == 0) restoredSound = info.id;
    }
    requireRepeat(ImmAuthoring_GetSoundSpatial(soundDoc, restoredSound, &spatialSound) == 0 &&
        !std::memcmp(&spatialSound, &actualSound, sizeof(actualSound)) &&
        ImmAuthoring_GetRevisions(soundDoc, &audioRevision) == 0 &&
        ImmAuthoring_CaptureSoundPcm(soundDoc, restoredSound, audioRevision.presented, sizeof(mono), audioInfo,
            &audioData, &audioOwner) == 0 && audioInfo[0] == 24000 && audioInfo[1] == 1 &&
        !std::memcmp(audioData, mono, sizeof(mono)), "restore spatial parameters and replacement PCM");
    ImmAuthoring_ReleaseSoundPcm(audioOwner);
    player.UnloadAllSync();
    checkPreparedStrokeAppend();
    checkProjectLayout(wait);
    checkProjectMesh(wait);
    checkDirectPaint(wait);
    checkSplitHold(argv[1], wait);
    player.UnloadAllSync();
    gImmUnityPlugin.mBridge.Shutdown();
    context->Release();
    device->Release();
    std::puts("[IMM_REPEAT_CABI_TEST] pass=1 linkedProductionExports=1 loadedDocument=1 warp=1 zeroFiniteMaximum=1 queuedState=1 siblingStable=1 discard=1 detachedRejection=1");
    return 0;
}
