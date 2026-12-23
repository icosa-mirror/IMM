#pragma once

#include "libImmCore/src/libBasics/piArray.h"
#include "libImmCore/src/libBasics/piString.h"
#include "libImmCore/src/libMesh/piMesh.h"
#include "libImmCore/src/libBasics/piLog.h"

namespace ImmImporter
{

	class LayerModel
	{
	public:

		enum class ShadingModel : int
		{
			Unlit = 0,
			Smooth = 1
		};

		LayerModel();
		~LayerModel();

		bool Init(bool renderWireFrame, const ShadingModel shadingModel);
		void Deinit(void);

		const ShadingModel GetShadingModel(void) const;
		const bool GetRenderWireframe(void) const;
		const ImmCore::bound3 & GetBBox(void) const;
		const bool HasBBox(void) const;
        ImmCore::piMesh * GetMesh(void);
        // Version zero refers to the file-backed asset. A swap retains the
        // previous mesh for undo without copying vertex or index buffers.
        struct Replacement
        {
            ImmCore::piMesh mesh;
            uint64_t version = UINT64_MAX;
            Replacement() { mesh.Init(); }
            ~Replacement() { mesh.DeInit(); }
            Replacement(const Replacement &) = delete;
            Replacement &operator=(const Replacement &) = delete;
        };
        void SwapMesh(Replacement &other);
        int DisplayFlags() const { return static_cast<int>(mShadingModel) | (mRenderWireFrame ? 2 : 0); }
        void SetDisplayFlags(int flags)
        {
            mShadingModel = static_cast<ShadingModel>(flags & 1);
            mRenderWireFrame = (flags & 2) != 0;
        }
        uint64_t MeshVersion() const { return mVersion; }

		void SetGpuId(int id);
		int GetGpuId(void) const;

	private:
		ShadingModel mShadingModel;
		bool         mRenderWireFrame;
        ImmCore::piMesh	     mMesh;
		int          mGpuId = -1;
        uint64_t mVersion = 0, mNextVersion = 1;
	};
}
