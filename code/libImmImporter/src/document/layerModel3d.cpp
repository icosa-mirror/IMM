#include "libImmCore/src/libBasics/piFile.h"

#include "layerModel3d.h"
#include <utility>

using namespace ImmCore;


namespace ImmImporter
{

	LayerModel::LayerModel() {}

	LayerModel::~LayerModel() {}

	bool LayerModel::Init(bool renderWireFrame, const LayerModel::ShadingModel shadingModel)
	{
        mMesh.mBBox = {};
        mMesh.mVertexData = {};
        mMesh.mFaceData = {};
		mMesh.Init();

		mShadingModel = shadingModel;
		mRenderWireFrame = renderWireFrame;

		return true;
	}

    void LayerModel::SwapMesh(Replacement &other)
    {
        if (other.version == UINT64_MAX) other.version = mNextVersion++;
        std::swap(mVersion, other.version);
        std::swap(mMesh, other.mesh);
    }

	void LayerModel::Deinit(void)
	{
		mMesh.DeInit();
        mMesh.Init();
	}
    
	const LayerModel::ShadingModel LayerModel::GetShadingModel(void) const
	{
		return mShadingModel;
	}

	const bool LayerModel::GetRenderWireframe(void) const
	{
		return mRenderWireFrame;
	}

	void LayerModel::SetGpuId(int id) { mGpuId = id; }

	int LayerModel::GetGpuId(void) const { return mGpuId; }

	const bool LayerModel::HasBBox(void) const
	{
		return true;
	}
	const bound3 & LayerModel::GetBBox(void) const
	{
		return mMesh.mBBox;
	}

	piMesh *LayerModel::GetMesh(void)
	{
		return &mMesh;
	}
}
