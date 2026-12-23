#pragma once

#include "libImmCore/src/libBasics/piString.h"
#include "libImmCore/src/libRender/piRenderer.h"
#include "libImmCore/src/libBasics/piImage.h"
#include "libImmCore/src/libBasics/piLog.h"
#include "libImmCore/src/libBasics/piVecTypes.h"

#include <memory>
#include <vector>

namespace ImmImporter
{

	class LayerPicture
	{
	public:
		enum ContentType
		{
			Image2D = 0,
			Image360EquirectMono = 1,
			Image360EquirectStereo = 2,
			Image360CubemapCrossMono = 3,
			Image360CubemapVstripMono = 4,
		};

		LayerPicture();
		~LayerPicture();

		bool Init(ContentType type, bool isViewerLocked, ImmCore::piLog *log);
		void Deinit(void);

		bool LoadAssetMemory(const ImmCore::piTArray<uint8_t> & data, ImmCore::piLog *log, const wchar_t *ext, uint32_t maxSide = 0);

        // Only live imports need an encoded asset. File-backed layers reuse the source resource.
        std::shared_ptr<const std::vector<uint8_t>> importedImage;

		ContentType GetType(void) const;
		ImmCore::piImage  * GetImage(void);
        bool CopyImageFrom(const LayerPicture &source)
        {
            if (!mImage.InitCopy(&source.mImage)) return false;
            mSourceChannels = source.mSourceChannels;
            importedImage = source.importedImage;
            iComputeBBox();
            return true;
        }
        int GetSourceChannels() const { return mSourceChannels; }
		const ImmCore::bound3 & GetBBox(void) const;
		const bool HasBBox(void) const;

		int GetGpuId(void) const;
		void SetGpuId(int id);

		bool GetIsViewerLocked(void) const;
        void SetProjection(ContentType type, bool viewerLocked)
        {
            mType = type;
            mIsViewerLocked = viewerLocked;
            iComputeBBox();
        }
        static bool Fits(ContentType type, uint32_t width, uint32_t height)
        {
            if (!width || !height) return false;
            switch (type)
            {
            case Image360CubemapCrossMono: return width % 4 == 0 && height == width / 4 * 3;
            case Image360CubemapVstripMono: return height % 6 == 0 && width == height / 6;
            case Image2D: case Image360EquirectMono: case Image360EquirectStereo: return true;
            default: return false;
            }
        }

	private:
		void iComputeBBox(void);

	private:
		ContentType mType;
		ImmCore::piImage  mImage;
		bool mIsViewerLocked;
        ImmCore::bound3 mBBox; // for frustum culling, mono rendering (if too small), LOD, fast selection, etc
		int mGpuId;
        int mSourceChannels = 0;
	};

}
