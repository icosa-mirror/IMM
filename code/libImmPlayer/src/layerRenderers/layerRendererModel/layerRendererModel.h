#pragma once

#include "libImmCore/src/libBasics/piArray.h"
#include "libImmCore/src/libBasics/piPool.h"
#include "libImmCore/src/libBasics/piLog.h"
#include "libImmCore/src/libBasics/piVecTypes.h"
#include "libImmCore/src/libMesh/piRenderMesh.h"
#include "libImmCore/src/libRender/piRenderer.h"
#include "libImmCore/src/libSound/piSound.h"
#include "../renderLayer.h"
#include "libImmImporter/src/document/layerPaint/drawing.h"
#include "libImmImporter/src/document/layerModel3d.h"
#include "../../renderMode.h"

namespace ImmPlayer
{

    class LayerRendererModel : public LayerRenderer
    {
    public:
        LayerRendererModel();
        ~LayerRendererModel();

        bool Init(ImmCore::piRenderer* renderer, ImmCore::piLog* log, ImmImporter::Drawing::ColorSpace colorSpace, bool frontIsCCW) override;
        void Deinit(ImmCore::piRenderer* renderer, ImmCore::piLog* log) override;

        bool LoadInCPU(ImmCore::piLog* log, ImmImporter::Layer* la) override;
        void UnloadInCPU(ImmCore::piLog* log, ImmImporter::Layer* la) override;

        bool LoadInGPU(ImmCore::piRenderer* renderer, ImmCore::piSoundEngine* sound, ImmCore::piLog* log, ImmImporter::Layer* la) override;
        bool UnloadInGPU(ImmCore::piRenderer* renderer, ImmCore::piSoundEngine* sound, ImmCore::piLog* log, ImmImporter::Layer* la) override;

        void GlobalWork(ImmCore::piRenderer* renderer, ImmCore::piSoundEngine* sound, ImmCore::piLog* log, ImmImporter::Layer* la, float masterVolume) override;
        void PrepareForDisplay(StereoMode stereoMode) override;
        void DisplayPreRender(ImmCore::piRenderer* renderer, ImmCore::piSoundEngine* sound, ImmCore::piLog* log, ImmImporter::Layer* la, const ImmCore::frustum3& frus, const ImmCore::trans3d & layerToViewer, float opacity) override;
        void DisplayRender(ImmCore::piRenderer* renderer, ImmCore::piLog* log, ImmCore::piBuffer layerStateShaderConstans, int capDelta) override;

        bool Ready() const { return mRasterState != nullptr; }
        bool HasVisibleLayers() const { return Ready() && mVisibleLayerInfos.GetLength() != 0; }
        void ReleaseIfUnused(ImmCore::piRenderer *renderer, ImmCore::piLog *log);
        // Only used while collecting layers. Each layer retains its own flags for both eyes.
        void PrepareForDocument(bool editorDisplay) { mEditorDisplay = editorDisplay; }

        const DrawCallInfo & GetDrawCallInfo() override { return mDrawCallInfo; };

    private:
        bool CreateResources(ImmCore::piRenderer *renderer, ImmCore::piLog *log, ImmImporter::Drawing::ColorSpace colorSpace);
        bool mStorageReady = false;
        uint64_t mLayerCount = 0;
        ImmCore::piPool      mLayerInfo;
        StereoMode  mStereoMode;
        bool        mEditorDisplay = false;
        ImmCore::piArray     mVisibleLayerInfos;
        ImmCore::piShader    mShaders[3];
        ImmCore::piRasterState mRasterState;
        ImmCore::piTexture   mBlueNoise = nullptr;
        DrawCallInfo mDrawCallInfo {};
    };

}
