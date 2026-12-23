#include <memory>
#include "libImmCore/src/libBasics/piLog.h"
#include "libImmCore/src/libBasics/piStr.h"
#include "libImmCore/src/libBasics/piStreamArrayI.h"
#include "libImmCore/src/libBasics/piStreamFileI.h"

#include "../document/layerPaint/element.h"
#include "../document/layer.h"
#include "../document/layerPaint.h"
#include "../document/layerModel3d.h"
#include "../document/layerPicture.h"
#include "../document/layerSpawnArea.h"
#include "../document/sequence.h"
#include "fromImmersiveLayer.h"
#include "fromImmersiveLayerPaint.h"
#include "fromImmersiveUtils.h"

#include <algorithm>
#include <cerrno>
#include <cstdlib>
#include <thread>
#include "fromImmersive.h"

using namespace ImmCore;



namespace ImmImporter
{

    static void iLogFileOpenError(piLog * log, const wchar_t * filename)
    {
        // Capture CRT/thread-local errors before logging can overwrite them.
        const int openErrno = errno;
        unsigned long osError = 0;
#if defined(_WIN32)
        _get_doserrno(&osError);
#endif
        if (log) log->Printf(LT_ERROR,
            L"[IMM_FILE_OPEN] open failed filename=\"%ls\" errno=%d osError=%lu",
            filename, openErrno, osError);
    }



    static bool iReadSceneGraph(piIStream* fp, Sequence* sq, piLog* log, Sequence::Type type, uint16_t caps, Drawing::PaintRenderingTechnique  renderingTechnique)
    {

        piString initialSpawnArea;
        if (!iReadString(fp, initialSpawnArea))
        {
            initialSpawnArea.End();
            return false;
        }


        const vec3 col = iReadVec3f(fp);

        if (!sq->Init(type, caps, col))
        {
            initialSpawnArea.End();
            return false;
        }

        Layer *root = sq->GetRoot();

        if (!fiLayer::Read(root, fp, sq, log, renderingTechnique, &sq->GetImportState().continueLoading))
        {
            log->Printf(LT_ERROR, L"Could not deserialize root.");
            initialSpawnArea.End();
            return false;
        }

        Layer* vpla = sq->FindLayerByFullName(initialSpawnArea.GetS());
        if (nullptr != vpla)
        {
            LayerSpawnArea* vp = (LayerSpawnArea*)vpla->GetImplementation();
            if (0 < vp->GetVersion())
            {
                sq->SetInitialSpawnArea(vpla);
            }
        }
        initialSpawnArea.End();
        return true;
    }




    static bool iReadAssetTable(piIStream *fp, Sequence* sq, uint64_t length, const ModelBindings &models)
    {
        const uint32_t num = fp->ReadUInt32();
        size_t nextModel = 0;
        if (!models.entries.empty() && (length != 4ull + 20ull * num || models.entries.back().asset >= num))
            return false;
        for (uint32_t i = 0; i < num; i++)
        {
            const uint32_t layerID = fp->ReadUInt32();
            const uint64_t offset = fp->ReadUInt64();
            const uint64_t size = fp->ReadUInt64();
            if (nextModel < models.entries.size() && models.entries[nextModel].asset == i)
            {
                if (models.entries[nextModel++].layer != layerID || size <= 8 ||
                    size > 8 + ModelBindings::MaxMeshBytes || offset > UINT64_MAX - size) return false;
            }
            if (!sq->AddAsset(offset, size))
                return false;
        }
        return sq->BindModels(models);
    }

    //---------------------

    constexpr uint64_t kSig_Immersiv = 0x76697372656d6d49;
    constexpr uint64_t kSig_Category = 0x79726f6765746143;
    constexpr uint64_t kSig_CoordSys = 0x73795364726f6f43;
    constexpr uint64_t kSig_Sequence = 0x65636e6575716553;
    constexpr uint64_t kSig_ResTable = 0x656c626174736552;


    bool IsLoadingAsync(const Sequence * sequence)
    {
        return sequence->GetImportState().activeWorkers.load() != 0;
    }

    bool IsStoppedLoading(const Sequence * sequence)
    {
        return !sequence->GetImportState().continueLoading.load();
    }

    void StopLoadingAsync(Sequence * sequence)
    {
        sequence->GetImportState().continueLoading.store(false);
    }

    static bool iImportStream(piIStream* fp, const wchar_t* filename, Sequence* sq, piLog* log, const Drawing::ColorSpace colorSpace, Drawing::PaintRenderingTechnique renderingTechnique, bool retainPoints, bool loadModels)
    {
        ModelBindings models;
        int numChunks = 0;

        if (sq->GetImportState().activeWorkers.load() == 0)
            sq->GetImportState().continueLoading.store(true);
        ImportActivity importActivity(sq);

        log->Printf(LT_MESSAGE, L"Importing IMM stream...");

        Sequence::Type sqType = Sequence::Type::Still;
        uint16_t sqCaps = 0;

        bool done = false;
        while (!done)
        {
            if (sq->GetImportState().continueLoading == false)
            {

                return false;
            }

            const uint64_t chunkSignature = fp->ReadUInt64();
            const uint64_t chunkSize = fp->ReadUInt64();
            const uint64_t currentOffset = fp->Tell();
            numChunks++;

            if (numChunks == 1 && chunkSignature != kSig_Immersiv)
            {
                return false;
            } // test validity of the file - first chunk must be of type kSig_Immersiv

            if (chunkSignature == kSig_Immersiv)
            {
                const uint32_t version = fp->ReadUInt32();
                if (version != 0x00010001)
                {
                    return false;
                }
            }
            else if (chunkSignature == kSig_CoordSys)
            {
                const uint8_t units = fp->ReadUInt8();
                const uint8_t axes = fp->ReadUInt8();
            }
            else if (chunkSignature == kSig_Category)
            {
                const uint8_t type = fp->ReadUInt8();
                const uint8_t caps = fp->ReadUInt8();
                const uint16_t size = fp->ReadUInt16();

                if (type >= static_cast<int>(Sequence::Type::COUNT))
                    return false;

                sqType = static_cast<Sequence::Type>(type);
                sqCaps = static_cast<uint16_t>(caps);
                const uint8_t axes = fp->ReadUInt8();
            }
            else if (chunkSignature == kSig_Sequence)
            {
                if (!iReadSceneGraph(fp, sq, log, sqType, sqCaps, renderingTechnique))
                {
                    return false;
                }
            }
            else if (chunkSignature == ModelBindings::Signature)
            {
                if (chunkSize > UINT64_MAX - currentOffset || !sq->GetRoot() ||
                    (loadModels && !models.ReadPayload(*fp, chunkSize, sq->GetLayerStorageCount()))) return false;
            }
            else if (chunkSignature == CameraTrack::Signature)
            {
                if (chunkSize > UINT64_MAX - currentOffset || !sq->ReadCameras(*fp, chunkSize)) return false;
            }
            else if (chunkSignature == kSig_ResTable)
            {
                if (!iReadAssetTable(fp, sq, chunkSize, models))
                {
                    return false;
                }
                done = true;
            }

            fp->Seek(currentOffset + chunkSize, piIStreamArray::SeekMode::SET);
        }


        // Order the assets by the time they are needed
        struct LayerTime
        {
            Layer* mLayer;
            uint32_t mDrawingId;
            piTick mTime;
        };

        std::vector<LayerTime> sortedLayers;

        auto populateLayerNeededRootTime = [sq, &sortedLayers, fp, log, colorSpace, renderingTechnique, retainPoints, loadModels](Layer* layer, int level, int child, bool instance) -> bool
        {
            // Legacy inline Quill.Model layers have a descriptor even without a Models chunk.
            if (!loadModels && layer->GetType() == Layer::Type::Model) return true;
            Layer* root = sq->GetRoot();
            Layer* rootParent = layer;
            int guard = 0;
            while (rootParent && rootParent->GetTimeline() != root)
            {
                rootParent = rootParent->GetParent();
                if (++guard > 2048)
                {
                    log->Printf(LT_ERROR, L"Timeline parent loop detected for layer %s", layer->GetName().GetS());
                    return false;
                }
            }

            if (rootParent == nullptr)
            {
                log->Printf(LT_ERROR, L"Null timeline parent for layer %s", layer->GetName().GetS());
                return false;
            }

            const Layer::AnimKey* visibilityKey = rootParent->GetAnimKey(Layer::AnimProperty::Visibility, 0);
            if (visibilityKey == nullptr)
            {
                log->Printf(LT_ERROR, L"Missing visibility key for layer %s", layer->GetName().GetS());
                return false;
            }
            const piTick firstLayerAppearTime = visibilityKey->mTime;

            if (layer->GetType() == Layer::Type::Paint)
            {
                LayerPaint* lp = (LayerPaint*)layer->GetImplementation();
                if (lp == nullptr)
                {
                    log->Printf(LT_ERROR, L"Null LayerPaint implementation for layer %s", layer->GetName().GetS());
                    return false;
                }

                if (!fiLayer::LoadAsset(layer, fp, sq, log, colorSpace, renderingTechnique))
                    log->Printf(LT_ERROR, L"Could not load asset for layer %s", layer->GetName().GetS());
                else
                    layer->SetLoaded(true);

                uint32_t* frames = lp->GetFrameBuffer();
                const uint32_t numDrawings = lp->GetNumDrawings();
                const uint32_t numFrames = lp->GetNumFrames();
                if (frames == nullptr || numFrames == 0 || numDrawings == 0)
                {
                    log->Printf(LT_WARNING, L"Layer %s has no frames (drawings=%u frames=%u)", layer->GetName().GetS(), numDrawings, numFrames);
                    for (uint32_t i = 0; i < numDrawings && (retainPoints || !i); ++i)
                        sortedLayers.push_back({layer, i, firstLayerAppearTime});
                    return true;
                }
                // Playback only needs exposed drawings. Editors can expose an
                // unused drawing later and must be able to save the whole layer.
                for (uint32_t i = 0; i < numDrawings; ++i)
                {
                    uint32_t first = 0;
                    while (first < numFrames && frames[first] != i) ++first;
                    if (first < numFrames)
                        sortedLayers.push_back({layer, i, firstLayerAppearTime + piTick::FromFrames(first, lp->GetFrameRate())});
                    else if (retainPoints)
                        sortedLayers.push_back({layer, i, firstLayerAppearTime});
                }
            }
            else
            {
                sortedLayers.push_back({ layer, 0, firstLayerAppearTime });
            }
            return true;
        };
        sq->Recurse(populateLayerNeededRootTime, false, false, false, false);

        std::sort(sortedLayers.begin(), sortedLayers.end(), [](const LayerTime& a, const LayerTime& b)->bool { return a.mTime < b.mTime; });

        const piTick bufferingTime = piTick::FromSeconds(5.0);
        log->Printf(LT_MESSAGE, L"IMM_IMPORT: sortedLayers=%d bufferingTime=5s", (int)sortedLayers.size());

        // Blocking load all assets needed for first 5 seconds
        for (auto i : sortedLayers)
        {
            if (sq->GetImportState().continueLoading == false)
            {

                return false;
            }

            if (i.mLayer->GetType() == Layer::Type::SpawnArea)
            {
                log->Printf(LT_MESSAGE, L"IMM_IMPORT: LoadAsset SpawnArea layer=%s", i.mLayer->GetName().GetS());
                if (!fiLayer::LoadAsset(i.mLayer, fp, sq, log, colorSpace, renderingTechnique))
                {
                    log->Printf(LT_ERROR, L"Could not load asset for layer %s", i.mLayer->GetName().GetS());
                    return false;
                }
                i.mLayer->SetLoaded(true);
                continue;
            }

            if (i.mTime > bufferingTime) continue;

            if (i.mLayer->GetType() == Layer::Type::Paint)
            {
                const bool flipped = (i.mLayer->GetTransformToWorld().mFlip != flip3::N);
                log->Printf(LT_MESSAGE, L"IMM_IMPORT: ReadDrawing layer=%s drawingId=%u flipped=%d", i.mLayer->GetName().GetS(), i.mDrawingId, flipped ? 1 : 0);
                if (!fiLayerPaint::ReadDrawing(i.mLayer->GetImplementation(), i.mDrawingId, fp, log, colorSpace, renderingTechnique, flipped, nullptr, retainPoints))
                    log->Printf(LT_ERROR, L"Could not load drawing %d for layer %s",i.mDrawingId, i.mLayer->GetName().GetS());
                //else
                //    log->Printf(LT_MESSAGE, L"Loaded drawing %d for layer %s", i.mDrawingId, i.mLayer->GetName().GetS());
            }
            else
            {
                log->Printf(LT_MESSAGE, L"IMM_IMPORT: LoadAsset layer=%s type=%d", i.mLayer->GetName().GetS(), (int)i.mLayer->GetType());
                if (!fiLayer::LoadAsset(i.mLayer, fp, sq, log, colorSpace, renderingTechnique))
                {
                    log->Printf(LT_ERROR, L"Could not load asset for layer %s", i.mLayer->GetName().GetS());
                    return false;
                }
                i.mLayer->SetLoaded(true);
            }

        }

        // Async load assets in order they are needed
        auto pendingAssets = std::make_shared<ImportActivity>(sq);
        std::thread assetLoadingThread([sortedLayers, fp, filename, sq, log, colorSpace, renderingTechnique, bufferingTime, pendingAssets, retainPoints](void)->bool
        {

            piFile file;
            piIStream* stream;
            if (filename != nullptr)
            {
                if (!file.Open(filename, L"rb"))
                {
                    iLogFileOpenError(log, filename);

                    return false;
                }
                stream = new piIStreamFile(&file, piIStreamFile::kDefaultFileSize);
            }
            else stream = fp;


            for (auto i : sortedLayers)
            {
            if (sq->GetImportState().continueLoading == false)
            {

                if (filename != nullptr)
                    {
                        file.Close();
                    }
                    delete stream;
                    return false;
                }
            if (i.mTime <= bufferingTime) continue;

            if (i.mLayer->GetType() == Layer::Type::Paint)
            {
                const bool flipped = (i.mLayer->GetTransformToWorld().mFlip != flip3::N);
                log->Printf(LT_MESSAGE, L"IMM_IMPORT: Async ReadDrawing layer=%s drawingId=%u flipped=%d", i.mLayer->GetName().GetS(), i.mDrawingId, flipped ? 1 : 0);
                if (!fiLayerPaint::ReadDrawing(i.mLayer->GetImplementation(), i.mDrawingId, stream, log, colorSpace, renderingTechnique, flipped, nullptr, retainPoints))
                    log->Printf(LT_ERROR, L"Could not load drawing %d for layer %s", i.mDrawingId, i.mLayer->GetName().GetS());
#ifdef _DEBUG
                else
                        log->Printf(LT_MESSAGE, L"Loaded drawing %d for layer %s", i.mDrawingId, i.mLayer->GetName().GetS());
#endif
            }
            else
            {
                log->Printf(LT_MESSAGE, L"IMM_IMPORT: Async LoadAsset layer=%s type=%d", i.mLayer->GetName().GetS(), (int)i.mLayer->GetType());
                if (!fiLayer::LoadAsset(i.mLayer, stream, sq, log, colorSpace, renderingTechnique))
                {
                    log->Printf(LT_ERROR, L"Could not load asset for layer %s", i.mLayer->GetName().GetS());
                    return false;
                }
                    i.mLayer->SetLoaded(true);
                }
            }

            if (filename != nullptr)
            {
                file.Close();
            }

            delete stream;

            return true;
        }
        );

        assetLoadingThread.detach();


        return true;

    }

    // Synchronous import with stroke collector - loads all strokes and calls collector callbacks
    static bool iImportStreamWithCollector(piIStream* fp, Sequence* sq, piLog* log, const Drawing::ColorSpace colorSpace, Drawing::PaintRenderingTechnique renderingTechnique, IStrokeCollector* collector, bool loadModels)
    {
        ModelBindings models;
        int numChunks = 0;

        if (sq->GetImportState().activeWorkers.load() == 0)
            sq->GetImportState().continueLoading.store(true);
        ImportActivity importActivity(sq);

        log->Printf(LT_MESSAGE, L"Importing IMM stream with collector...");

        Sequence::Type sqType = Sequence::Type::Still;
        uint16_t sqCaps = 0;

        bool done = false;
        while (!done)
        {
            if (sq->GetImportState().continueLoading == false)
            {

                return false;
            }

            const uint64_t chunkSignature = fp->ReadUInt64();
            const uint64_t chunkSize = fp->ReadUInt64();
            const uint64_t currentOffset = fp->Tell();
            numChunks++;

            if (numChunks == 1 && chunkSignature != kSig_Immersiv)
            {
                return false;
            }

            if (chunkSignature == kSig_Immersiv)
            {
                const uint32_t version = fp->ReadUInt32();
                if (version != 0x00010001)
                {
                    return false;
                }
            }
            else if (chunkSignature == kSig_CoordSys)
            {
                const uint8_t units = fp->ReadUInt8();
                const uint8_t axes = fp->ReadUInt8();
            }
            else if (chunkSignature == kSig_Category)
            {
                const uint8_t type = fp->ReadUInt8();
                const uint8_t caps = fp->ReadUInt8();
                const uint16_t size = fp->ReadUInt16();

                if (type >= static_cast<int>(Sequence::Type::COUNT))
                    return false;

                sqType = static_cast<Sequence::Type>(type);
                sqCaps = static_cast<uint16_t>(caps);
                const uint8_t axes = fp->ReadUInt8();
            }
            else if (chunkSignature == kSig_Sequence)
            {
                if (!iReadSceneGraph(fp, sq, log, sqType, sqCaps, renderingTechnique))
                {
                    return false;
                }
            }
            else if (chunkSignature == ModelBindings::Signature)
            {
                if (chunkSize > UINT64_MAX - currentOffset || !sq->GetRoot() ||
                    (loadModels && !models.ReadPayload(*fp, chunkSize, sq->GetLayerStorageCount()))) return false;
            }
            else if (chunkSignature == CameraTrack::Signature)
            {
                if (chunkSize > UINT64_MAX - currentOffset || !sq->ReadCameras(*fp, chunkSize)) return false;
            }
            else if (chunkSignature == kSig_ResTable)
            {
                if (!iReadAssetTable(fp, sq, chunkSize, models))
                {
                    return false;
                }
                done = true;
            }

            fp->Seek(currentOffset + chunkSize, piIStreamArray::SeekMode::SET);
        }

        // Synchronously load all layers and collect strokes
        auto loadLayerWithCollector = [sq, fp, log, colorSpace, renderingTechnique, collector](Layer* layer, int level, int child, bool instance) -> bool
        {
            if (layer->GetType() == Layer::Type::Paint)
            {
                collector->OnBeginLayer(
                    layer->GetID(),
                    static_cast<uint32_t>(layer->GetType()),
                    layer->GetName().GetS(),
                    layer->GetWorldVisible(),
                    layer->GetWorldOpacity());
                collector->OnLayerTransform(
                    layer->GetID(),
                    layer->GetTransform(),
                    layer->GetTransformToWorld(),
                    layer->GetPivot());

                // Load the asset first (sets up file offsets for drawings)
                if (!fiLayer::LoadAsset(layer, fp, sq, log, colorSpace, renderingTechnique))
                {
                    log->Printf(LT_ERROR, L"Could not load asset for layer %s", layer->GetName().GetS());
                    collector->OnEndLayer();
                    return true; // continue to other layers
                }
                layer->SetLoaded(true);

                LayerPaint* lp = (LayerPaint*)layer->GetImplementation();
                const uint32_t numDrawings = lp->GetNumDrawings();
                const uint32_t numFrames = lp->GetNumFrames();
                const uint32_t frameRate = lp->GetFrameRate();
                const uint32_t maxRepeatCount = lp->GetMaxRepeatCount();
                const bool flipped = (layer->GetTransformToWorld().mFlip != flip3::N);

                // Notify collector of paint layer animation info
                collector->OnPaintLayerInfo(frameRate, numFrames, maxRepeatCount);

                // Pass frame buffer to collector
                uint32_t* frameBuffer = lp->GetFrameBuffer();
                if (frameBuffer != nullptr && numFrames > 0)
                {
                    collector->OnFrameBuffer(frameBuffer, numFrames);
                }

                for (uint32_t i = 0; i < numDrawings; i++)
                {
                    collector->OnBeginDrawing(i);

                    if (!fiLayerPaint::ReadDrawing(layer->GetImplementation(), i, fp, log, colorSpace, renderingTechnique, flipped, collector))
                    {
                        log->Printf(LT_ERROR, L"Could not load drawing %d for layer %s", i, layer->GetName().GetS());
                    }

                    collector->OnEndDrawing();
                }

                collector->OnEndLayer();
            }
            else if (layer->GetType() == Layer::Type::Picture)
            {
                collector->OnBeginLayer(
                    layer->GetID(),
                    static_cast<uint32_t>(layer->GetType()),
                    layer->GetName().GetS(),
                    layer->GetWorldVisible(),
                    layer->GetWorldOpacity());
                collector->OnLayerTransform(
                    layer->GetID(),
                    layer->GetTransform(),
                    layer->GetTransformToWorld(),
                    layer->GetPivot());

                if (!fiLayer::LoadAsset(layer, fp, sq, log, colorSpace, renderingTechnique))
                {
                    log->Printf(LT_ERROR, L"Could not load asset for layer %s", layer->GetName().GetS());
                    collector->OnEndLayer();
                    return true;
                }
                layer->SetLoaded(true);

                LayerPicture* lp = (LayerPicture*)layer->GetImplementation();
                piImage* image = lp ? lp->GetImage() : nullptr;
                if (image)
                {
                    const int width = image->GetXRes();
                    const int height = image->GetYRes();
                    const uint64_t dataSize = image->GetDataSize(0);
                    const uint8_t* pixels = static_cast<const uint8_t*>(image->GetData(0));
                    const piImage::Format fmt = image->GetFormat(0);
                    const bool hasAlpha = (fmt == piImage::FORMAT_I_RGBA || fmt == piImage::FORMAT_F_RGBA);
                    collector->OnPictureLayer(
                        layer->GetID(),
                        static_cast<uint32_t>(lp->GetType()),
                        lp->GetIsViewerLocked(),
                        width,
                        height,
                        hasAlpha,
                        pixels,
                        static_cast<int>(dataSize));
                }

                collector->OnEndLayer();
            }
            else if (layer->GetType() == Layer::Type::Sound)
            {
#if defined(IMM_WEB_DECODER)
                if (!fiLayer::LoadAsset(layer, fp, sq, log, colorSpace, renderingTechnique))
                {
                    log->Printf(LT_ERROR, L"Could not load sound asset for layer %s", layer->GetName().GetS());
                }
                else
                {
                    layer->SetLoaded(true);
                }
#endif
            }
            else if (layer->GetType() == Layer::Type::SpawnArea)
            {
                collector->OnBeginLayer(
                    layer->GetID(),
                    static_cast<uint32_t>(layer->GetType()),
                    layer->GetName().GetS(),
                    layer->GetWorldVisible(),
                    layer->GetWorldOpacity());
                collector->OnLayerTransform(
                    layer->GetID(),
                    layer->GetTransform(),
                    layer->GetTransformToWorld(),
                    layer->GetPivot());
                const bool isDefaultSpawn = layer == sq->GetInitialSpawnArea();
                collector->OnSpawnArea(layer->GetID(), isDefaultSpawn);
#if !defined(IMM_WEB_DECODER)
                // Load spawn areas for completeness
                if (!fiLayer::LoadAsset(layer, fp, sq, log, colorSpace, renderingTechnique))
                {
                    log->Printf(LT_ERROR, L"Could not load asset for layer %s", layer->GetName().GetS());
                }
                else
                {
                    layer->SetLoaded(true);
                }
#endif
                collector->OnEndLayer();
            }
            return true;
        };

        sq->Recurse(loadLayerWithCollector, false, false, false, false);

        return true;
    }

    static bool iReadDocumentMetadata(
        piIStream* fp,
        Sequence* sq,
        piLog* log,
        Drawing::PaintRenderingTechnique renderingTechnique)
    {
        Sequence::Type sqType = Sequence::Type::Still;
        uint16_t sqCaps = 0;
        ModelBindings models;
        int numChunks = 0;

        for (;;)
        {
            const uint64_t chunkSignature = fp->ReadUInt64();
            const uint64_t chunkSize = fp->ReadUInt64();
            const uint64_t currentOffset = fp->Tell();
            numChunks++;

            if (numChunks == 1 && chunkSignature != kSig_Immersiv)
                return false;

            if (chunkSignature == kSig_Immersiv)
            {
                if (fp->ReadUInt32() != 0x00010001)
                    return false;
            }
            else if (chunkSignature == kSig_CoordSys)
            {
                fp->ReadUInt8();
                fp->ReadUInt8();
            }
            else if (chunkSignature == kSig_Category)
            {
                const uint8_t type = fp->ReadUInt8();
                const uint8_t caps = fp->ReadUInt8();
                fp->ReadUInt16();
                if (type >= static_cast<int>(Sequence::Type::COUNT))
                    return false;
                sqType = static_cast<Sequence::Type>(type);
                sqCaps = static_cast<uint16_t>(caps);
                fp->ReadUInt8();
            }
            else if (chunkSignature == kSig_Sequence)
            {
                if (!iReadSceneGraph(fp, sq, log, sqType, sqCaps, renderingTechnique))
                    return false;
            }
            else if (chunkSignature == ModelBindings::Signature)
            {
                if (chunkSize > UINT64_MAX - currentOffset || !sq->GetRoot() ||
                    !models.ReadPayload(*fp, chunkSize, sq->GetLayerStorageCount())) return false;
            }
            else if (chunkSignature == CameraTrack::Signature)
            {
                if (chunkSize > UINT64_MAX - currentOffset || !sq->ReadCameras(*fp, chunkSize)) return false;
            }
            else if (chunkSignature == kSig_ResTable)
            {
                return iReadAssetTable(fp, sq, chunkSize, models);
            }

            if (!fp->Seek(currentOffset + chunkSize, piIStreamArray::SeekMode::SET))
                return false;
        }
    }

    static Layer* iFindLayerById(Sequence* sq, uint32_t layerId)
    {
        Layer* result = nullptr;
        sq->Recurse(
            [&result, layerId](Layer* layer, int, int, bool) {
                if (layer->GetID() == layerId)
                    result = layer;
                return result == nullptr;
            },
            false, false, false, false);
        return result;
    }

    static void iBeginCollectedLayer(Layer* layer, IStrokeCollector* collector)
    {
        collector->OnBeginLayer(
            layer->GetID(),
            static_cast<uint32_t>(layer->GetType()),
            layer->GetName().GetS(),
            layer->GetWorldVisible(),
            layer->GetWorldOpacity());
        collector->OnLayerTransform(
            layer->GetID(),
            layer->GetTransform(),
            layer->GetTransformToWorld(),
            layer->GetPivot());
    }

    bool ImportMetadataFromMemory(
        piTArray<uint8_t>* data,
        Sequence* sq,
        piLog* log,
        const Drawing::ColorSpace colorSpace,
        Drawing::PaintRenderingTechnique renderingTechnique,
        IStrokeCollector* collector)
    {
        if (data == nullptr || sq == nullptr || log == nullptr || collector == nullptr)
            return false;

        if (sq->GetImportState().activeWorkers.load() == 0)
            sq->GetImportState().continueLoading.store(true);
        ImportActivity importActivity(sq);
        data->SetLength(0);
        piIStreamArray stream(data);
        if (!iReadDocumentMetadata(&stream, sq, log, renderingTechnique))
        {

            return false;
        }

        bool success = true;
        sq->Recurse(
            [sq, &stream, log, colorSpace, renderingTechnique, collector, &success](Layer* layer, int, int, bool) {
                if (layer->GetType() == Layer::Type::Paint)
                {
                    iBeginCollectedLayer(layer, collector);
                    if (!fiLayer::LoadAsset(layer, &stream, sq, log, colorSpace, renderingTechnique))
                    {
                        log->Printf(LT_ERROR, L"Could not load paint metadata for layer %s", layer->GetName().GetS());
                        success = false;
                        collector->OnEndLayer();
                        return true;
                    }
                    layer->SetLoaded(true);

                    LayerPaint* paint = static_cast<LayerPaint*>(layer->GetImplementation());
                    collector->OnPaintLayerInfo(paint->GetFrameRate(), paint->GetNumFrames(), paint->GetMaxRepeatCount());
                    uint32_t* frameBuffer = paint->GetFrameBuffer();
                    if (frameBuffer != nullptr && paint->GetNumFrames() > 0)
                        collector->OnFrameBuffer(frameBuffer, paint->GetNumFrames());
                    for (uint32_t drawingId = 0; drawingId < paint->GetNumDrawings(); drawingId++)
                    {
                        collector->OnBeginDrawing(drawingId);
                        collector->OnEndDrawing();
                    }
                    collector->OnEndLayer();
                }
                else if (layer->GetType() == Layer::Type::Picture || layer->GetType() == Layer::Type::SpawnArea)
                {
                    iBeginCollectedLayer(layer, collector);
                    if (layer->GetType() == Layer::Type::SpawnArea)
                        collector->OnSpawnArea(layer->GetID(), layer == sq->GetInitialSpawnArea());
                    collector->OnEndLayer();
                }
                return true;
            },
            false, false, false, false);

        return success;
    }

    bool DecodeDrawingFromMemory(
        piTArray<uint8_t>* data,
        Sequence* sq,
        piLog* log,
        uint32_t layerId,
        uint32_t drawingId,
        const Drawing::ColorSpace colorSpace,
        Drawing::PaintRenderingTechnique renderingTechnique,
        IStrokeCollector* collector)
    {
        if (data == nullptr || sq == nullptr || log == nullptr || collector == nullptr)
            return false;
        Layer* layer = iFindLayerById(sq, layerId);
        if (layer == nullptr || layer->GetType() != Layer::Type::Paint)
            return false;
        LayerPaint* paint = static_cast<LayerPaint*>(layer->GetImplementation());
        if (paint == nullptr || drawingId >= paint->GetNumDrawings())
            return false;

        data->SetLength(0);
        piIStreamArray stream(data);
        iBeginCollectedLayer(layer, collector);
        collector->OnBeginDrawing(drawingId);
        const bool flipped = layer->GetTransformToWorld().mFlip != flip3::N;
        const bool success = fiLayerPaint::ReadDrawing(
            paint, drawingId, &stream, log, colorSpace, renderingTechnique, flipped, collector);
        collector->OnEndDrawing();
        collector->OnEndLayer();
        return success;
    }

    bool DecodeLayerAssetFromMemory(
        piTArray<uint8_t>* data,
        Sequence* sq,
        piLog* log,
        uint32_t layerId,
        const Drawing::ColorSpace colorSpace,
        Drawing::PaintRenderingTechnique renderingTechnique,
        IStrokeCollector* collector)
    {
        if (data == nullptr || sq == nullptr || log == nullptr || collector == nullptr)
            return false;
        Layer* layer = iFindLayerById(sq, layerId);
        if (layer == nullptr || layer->GetType() == Layer::Type::Paint)
            return false;

        data->SetLength(0);
        piIStreamArray stream(data);
        if (!fiLayer::LoadAsset(layer, &stream, sq, log, colorSpace, renderingTechnique))
            return false;
        layer->SetLoaded(true);

        if (layer->GetType() == Layer::Type::Picture)
        {
            iBeginCollectedLayer(layer, collector);
            LayerPicture* picture = static_cast<LayerPicture*>(layer->GetImplementation());
            piImage* image = picture == nullptr ? nullptr : picture->GetImage();
            if (image != nullptr)
            {
                const piImage::Format format = image->GetFormat(0);
                collector->OnPictureLayer(
                    layer->GetID(),
                    static_cast<uint32_t>(picture->GetType()),
                    picture->GetIsViewerLocked(),
                    image->GetXRes(),
                    image->GetYRes(),
                    format == piImage::FORMAT_I_RGBA || format == piImage::FORMAT_F_RGBA,
                    static_cast<const uint8_t*>(image->GetData(0)),
                    static_cast<int>(image->GetDataSize(0)));
            }
            collector->OnEndLayer();
        }
        return true;
    }

    bool ImportFromDisk(Sequence* sq, piLog* log, const wchar_t* filename, const Drawing::ColorSpace colorSpace, Drawing::PaintRenderingTechnique renderingTechnique, IStrokeCollector* collector, bool retainPoints, bool loadModels)
    {
        if (filename == nullptr)
        {
            if (log) log->Printf(LT_ERROR, L"IMM_IMPORT: ImportFromDisk filename is null");
            return false;
        }

        if (log) log->Printf(LT_MESSAGE, L"IMM_IMPORT: ImportFromDisk entering");
        if (log) log->Printf(LT_MESSAGE, L"IMM_IMPORT: filename pointer=%p", filename);
        piFile fp;
        if (!fp.Open(filename, L"rb"))
        {
            iLogFileOpenError(log, filename);
            return false;
        }

        if (log) log->Printf(LT_MESSAGE, L"IMM_IMPORT: ImportFromDisk opened file");
        piIStreamFile fstr(&fp, piIStreamFile::kDefaultFileSize);
        if (log) log->Printf(LT_MESSAGE, L"IMM_IMPORT: ImportFromDisk created stream");

        // If a collector is provided, use synchronous import to collect stroke data
        bool result;
        if (collector)
        {
            result = iImportStreamWithCollector(&fstr, sq, log, colorSpace, renderingTechnique, collector, loadModels);
        }
        else
        {
            result = iImportStream(&fstr, filename, sq, log, colorSpace, renderingTechnique, retainPoints, loadModels);
        }

        fp.Close();

        return result;
    }

    bool ImportFromMemory(piTArray<uint8_t>* data, Sequence* sq, piLog* log, const Drawing::ColorSpace colorSpace, Drawing::PaintRenderingTechnique renderingTechnique, IStrokeCollector* collector, bool retainPoints, bool loadModels)
    {
        piIStreamArray* fstr = new piIStreamArray(data);

        // If a collector is provided, use synchronous import to collect stroke data
        if (collector)
        {
            return iImportStreamWithCollector(fstr, sq, log, colorSpace, renderingTechnique, collector, loadModels);
        }
        else
        {
            return iImportStream(fstr, nullptr, sq, log, colorSpace, renderingTechnique, retainPoints, loadModels);
        }
    }

    bool ImportFromDisk(Sequence* sq, ImmCore::piLog* log, const wchar_t* filename, const Drawing::ColorSpace colorSpace, Drawing::PaintRenderingTechnique renderingTechnique)
    {
        return ImportFromDisk(sq, log, filename, colorSpace, renderingTechnique, nullptr);
    }

    bool ImportFromMemory(ImmCore::piTArray<uint8_t>* data, Sequence* sq, ImmCore::piLog* log, const Drawing::ColorSpace colorSpace, Drawing::PaintRenderingTechnique renderingTechnique)
    {
        return ImportFromMemory(data, sq, log, colorSpace, renderingTechnique, nullptr);
    }

    bool ImportSceneGraphOnly(Sequence* sq, piLog* log, const wchar_t* filename)
    {
        if (filename == nullptr)
            return false;

        piFile fp;
        if (!fp.Open(filename, L"rb"))
        {
            iLogFileOpenError(log, filename);
            return false;
        }

        piIStreamFile fstr(&fp, piIStreamFile::kDefaultFileSize);

        Sequence::Type sqType = Sequence::Type::Still;
        uint16_t sqCaps = 0;
        int numChunks = 0;
        bool done = false;

        while (!done)
        {
            const uint64_t chunkSignature = fstr.ReadUInt64();
            const uint64_t chunkSize = fstr.ReadUInt64();
            const uint64_t currentOffset = fstr.Tell();
            numChunks++;

            if (numChunks == 1 && chunkSignature != kSig_Immersiv)
            {
                fp.Close();
                return false;
            }

            if (chunkSignature == kSig_Immersiv)
            {
                const uint32_t version = fstr.ReadUInt32();
                if (version != 0x00010001)
                {
                    fp.Close();
                    return false;
                }
            }
            else if (chunkSignature == kSig_CoordSys)
            {
                fstr.ReadUInt8(); // units
                fstr.ReadUInt8(); // axes
            }
            else if (chunkSignature == kSig_Category)
            {
                const uint8_t type = fstr.ReadUInt8();
                const uint8_t caps = fstr.ReadUInt8();
                fstr.ReadUInt16(); // size

                if (type >= static_cast<int>(Sequence::Type::COUNT))
                {
                    fp.Close();
                    return false;
                }

                sqType = static_cast<Sequence::Type>(type);
                sqCaps = static_cast<uint16_t>(caps);
                fstr.ReadUInt8(); // axes
            }
            else if (chunkSignature == kSig_Sequence)
            {
                if (!iReadSceneGraph(&fstr, sq, log, sqType, sqCaps, Drawing::PaintRenderingTechnique::Static))
                {
                    fp.Close();
                    return false;
                }
                done = true;
            }
            else
            {
                // Unknown chunk before Sequence - skip it
            }

            fstr.Seek(currentOffset + chunkSize, piIStreamArray::SeekMode::SET);
        }

        fp.Close();
        return true;
    }

}
