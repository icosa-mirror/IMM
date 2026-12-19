// Test-only DLL. Run each dataset in its own process, with a private WARP bridge.
#include "../src/main.cpp"
#include <d3d11.h>
#include <thread>
#include <chrono>
#include <fstream>
#include <algorithm>
#include "libImmImporter/src/document/layerPaint/drawingStatic.h"

extern "C" __declspec(dllexport) void PickBenchTick()
{
    gImmUnityPlugin.mBridge.GlobalWork(true);
    iPlayer().MaintainGPU();
}

extern "C" __declspec(dllexport) int PickBenchLoad(const wchar_t *path, int retain, int *layer)
{
    ID3D11Device *device = nullptr;
    D3D_FEATURE_LEVEL level = D3D_FEATURE_LEVEL_11_0;
    if (FAILED(D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_WARP, nullptr, 0, &level, 1,
        D3D11_SDK_VERSION, &device, nullptr, nullptr))) return -1;
    ImmShared::ImmEngineBridge::InitConfig config{};
    config.rendererApi = piRenderer::API::DX;
    config.graphicsDevice = device;
    config.antialiasing = 8;
    config.enableSound = false;
    config.logFileName = "build/pick-native.log";
    config.tmpFolderName = "build";
    if (!gImmUnityPlugin.mBridge.Init(config)) return -2;
    auto &player = iPlayer();
    std::vector<uint8_t> bytes;
    if (!retain)
    {
        std::ifstream file(path, std::ios::binary | std::ios::ate);
        if (!file || file.tellg() <= 0) return -3;
        bytes.resize(size_t(file.tellg()));
        if (!file.seekg(0).read(reinterpret_cast<char *>(bytes.data()), bytes.size())) return -3;
    }
    const int doc = retain ? player.Load(path, {false, false, true}) :
        player.Load(bytes.data(), bytes.size(), path, {false, false, false});
    if (doc < 0) return -3;
    for (int attempt = 0; attempt < 10000; ++attempt)
    {
        PickBenchTick();
        if (ImmAuthoring_Attach(doc) == 0)
        {
            ImmAuthoringRevisions rev{sizeof(ImmAuthoringRevisions), 1};
            if (ImmAuthoring_GetRevisions(doc, &rev)) return -6;
            uint32_t largest = 0;
            for (int i = 0; i < player.GetLayerCount(doc); ++i)
            {
                ImmPlayer::Player::LayerInfo info{};
                uint64_t handle;
                if (!player.GetLayerInfoByIndex(doc, i, info) ||
                    ImmAuthoring_FrameGetDrawingHandle(doc, info.id, 0, &handle)) continue;
                if (!retain) { *layer = info.id; return doc; }
                ImmAuthoringStrokeInfo stroke{sizeof(ImmAuthoringStrokeInfo), 1};
                if (!ImmAuthoring_DrawingReadStroke(doc, info.id, handle, rev.presented, UINT32_MAX, &stroke, 0, nullptr) &&
                    stroke.strokeCount > largest)
                {
                    largest = stroke.strokeCount;
                    *layer = info.id;
                }
            }
            return largest ? doc : -4;
        }
        std::this_thread::sleep_for(std::chrono::milliseconds(1));
    }
    return -5;
}

// Time just the publication swap, excluding point packing, marshalling, and GPU work.
// Both snapshots have identical bounds except for stroke zero.
extern "C" __declspec(dllexport) int PickBenchSwap(uint32_t count, int indexed, double *median, double *p95)
{
    using namespace ImmImporter;
    DrawingStatic a, b;
    auto stroke = std::make_unique<Element>();
    for (auto drawing : { &a, &b })
    {
        if (!drawing->Init(count) || !drawing->StartAdding(.003f)) return -1;
        for (uint32_t i = 0; i < count; ++i)
        {
            Element::PointSource points[32];
            uint32_t cell = i * 7919 % count;
            float x = (cell % 100) * .025f;
            float y = (cell / 100) * .025f - (i == 0 && drawing == &b ? 1.f : 0.f);
            for (int j = 0; j < 32; ++j)
                points[j] = { vec3(x+j*.002f, y+sinf(j/6.f)*.01f, sinf(x+y)*.025f),
                    vec3(0,0,1), vec3(0,1,0), vec3(.5f,.3f,.9f), 1, .003f, j*.002f, j/31.f };
            if (!stroke->Set(points, 32, Element::BrushSectionType(1+i%4), Element::VisibilityType::Always, .003f)
                || !drawing->Add(stroke.get(), {}, false)) return -2;
        }
        drawing->StopAdding();
    }
    ImmStrokeQueryV1 query{};
    ImmStrokeQueryStatsV1 stats{};
    if (indexed && (a.QueryStrokes(query, 1, 0, 1, nullptr, 0, stats) || !stats.built)) return -3;
    double samples[100];
    using Clock = std::chrono::steady_clock;
    for (auto &sample : samples)
    {
        auto start = Clock::now();
        if (!a.SwapGeometry(&b)) return -4;
        sample = std::chrono::duration<double,std::micro>(Clock::now()-start).count();
    }
    stats = {};
    if (indexed && (a.QueryStrokes(query, 1, 0, 1, nullptr, 0, stats) || stats.refitLeaves != 100)) return -5;
    a.Deinit();
    b.Deinit();
    std::sort(samples, samples+100);
    *median = samples[50];
    *p95 = samples[95];
    return 0;
}
