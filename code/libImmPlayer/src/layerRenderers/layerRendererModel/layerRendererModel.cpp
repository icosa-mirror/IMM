//#define RENDER_BUDGET


#ifdef RENDER_BUDGET
#include <algorithm>
#include <src/piSdf.h>

#endif

#include <cmath>
#include <vector>
#include "libImmCore/src/libBasics/piStr.h"
#include "libImmCore/src/libMesh/piMesh.h"
#include "libImmCore/src/libMesh/piRenderMesh.h"
#include "../../blue_noise.h"


#include "layerRendererModel.h"

using namespace ImmCore;
using namespace ImmImporter;

namespace ImmPlayer
{

	typedef struct
	{
		bool		 mFrontFaces;
		LayersState  mLayerState;
        piRenderMesh mRenderMesh;
        piMesh      *mMesh;
        int          mDisplay;
        uint64_t     mVersion;
		bool         mUploaded;
        #ifdef RENDER_BUDGET
        float        mDistance;
        #endif
	}iLayerDrawInfo;

    LayerRendererModel::LayerRendererModel() : LayerRenderer(), mShaders{}, mRasterState(nullptr) {}
    LayerRendererModel::~LayerRendererModel() {}

#if defined(WINDOWS)
#include "tmp/shader_model_vs_hlsl.inc"
#include "tmp/shader_model_fs_hlsl.inc"
static_assert(sizeof(shader_model_vs_code) / sizeof(shader_model_vs_code[0]) == 3,
    "Model vertex shaders require three stereo variants");
static_assert(sizeof(shader_model_fs_code) / sizeof(shader_model_fs_code[0]) == 6,
    "Model pixel shaders require stereo and colour-space variants");
#include "shader_model_vs.glsl"
#include "shader_model_fs.glsl"
#elif defined(ANDROID)
#include "tmp/shader_model_GLES_glsl.h"
#else
#include "shader_model_vs.glsl"
#include "shader_model_fs.glsl"
#endif

#if defined(WINDOWS) || defined(ANDROID)
#include "tmp/shader_model_vs_spirv.inc"
#include "tmp/shader_model_fs_spirv.inc"
#endif

	bool LayerRendererModel::Init(piRenderer* renderer, piLog* log, Drawing::ColorSpace colorSpace, bool frontIsCCW)
	{
        std::lock_guard<std::recursive_mutex> poolLock(mLayerInfoMutex);
		if (!mLayerInfo.Init(128, sizeof(iLayerDrawInfo))) // one per layer
			return false;

        if (!mVisibleLayerInfos.Init(128, sizeof(uint32_t)))
        {
            mLayerInfo.End();
            return false;
        }
        mStorageReady = true;
        if (CreateResources(renderer, log, colorSpace)) return true;
        Deinit(renderer, log);
        return false;
    }

    bool LayerRendererModel::CreateResources(piRenderer *renderer, piLog *log, Drawing::ColorSpace colorSpace)
    {


		// SHADERS ---------------------------------------------------------
		for (int i = 0; i < 3; i++)
		{
            if (static_cast<StereoMode>(i) == StereoMode::Preferred)
            {
                if (renderer->GetAPI() == piRenderer::API::GL &&
                    (!renderer->SupportsFeature(piRenderer::RendererFeature::VIEWPORT_ARRAY) ||
                        !renderer->SupportsFeature(piRenderer::RendererFeature::VERTEX_VIEWPORT)))
                {
                    // skip compiling fast stereo shaders when we don't support the feature
                    continue;
                }
                if ((renderer->GetAPI() == piRenderer::API::GLES || renderer->GetAPI() == piRenderer::API::Vulkan) &&
                    !renderer->SupportsFeature(piRenderer::RendererFeature::MULTIVIEW))
                {
                    // skip compiling multiview shaders when the extension isn't available
                    continue;
                }
            }

			char error[2048];

            if (renderer->GetAPI() == piRenderer::API::Vulkan)
            {
#if defined(WINDOWS) || defined(ANDROID)
                const piShaderOptions opts = { 2, {
                    {"STEREOMODE", i}, {"MODEL_LAYER", 1}
                } };
                mShaders[i] = renderer->CreateShaderBinary(&opts,
                    reinterpret_cast<const uint8_t*>(shader_model_vs_spirv_code[i]), shader_model_vs_spirv_size[i],
                    nullptr, 0, nullptr, 0, nullptr, 0,
                    reinterpret_cast<const uint8_t*>(shader_model_fs_spirv_code[static_cast<int>(colorSpace)]),
                    shader_model_fs_spirv_size[static_cast<int>(colorSpace)], error);
                if (!mShaders[i])
                {
                    log->Printf(LT_ERROR, L"Could not initialize Vulkan model layer shader\n%s", pistr2ws(error));
                    return false;
                }
#else
                log->Printf(LT_ERROR, L"Vulkan model shaders are unavailable on this build target");
                return false;
#endif
            }
            else if (renderer->GetAPI() == piRenderer::API::GL || renderer->GetAPI() == piRenderer::API::GLES)
			{
				const piShaderOptions opts = { 2,{
					{"COLOR_SPACE", static_cast<int>(colorSpace) },
					{"STEREOMODE", i }, } };

				mShaders[i] = renderer->CreateShader(&opts, shader_model_vs, nullptr, nullptr, nullptr, shader_model_fs, error);
				if (!mShaders[i])
				{
					log->Printf(LT_ERROR, L"Could not initalize Model layer shader\n%s", pistr2ws(error));
					return false;
				}
			}
			else
			{
#if defined(WINDOWS)
                const int vid = i;
                const int fid = i + 3 * static_cast<int>(colorSpace);

				mShaders[i] = renderer->CreateShaderBinary(nullptr, shader_model_vs_code[vid], shader_model_vs_size[vid], nullptr, 0, nullptr, 0, nullptr, 0, shader_model_fs_code[fid], shader_model_fs_size[fid], error);
				if (!mShaders[i])
				{
					log->Printf(LT_ERROR, L"Could not initalize model layer shader\n%s", pistr2ws(error));
					return false;
				}
#else
                if (renderer->GetAPI() == piRenderer::API::Metal)
                {
                    const piShaderOptions opts = { 3,{
                        {"COLOR_SPACE", static_cast<int>(colorSpace) },
                        {"STEREOMODE", i },
                        {"MODEL_LAYER", 1 },
                    } };
                    mShaders[i] = renderer->CreateShader(&opts, nullptr, nullptr, nullptr, nullptr, nullptr, error);
                    if (!mShaders[i])
                    {
                        log->Printf(LT_ERROR, L"Could not initialize Metal model layer shader\n%s", pistr2ws(error));
                        return false;
                    }
                }
#endif
			}

		} // stereo mode loop



		mRasterState = renderer->CreateRasterState(false, true, piRenderer::CullMode::NONE, true, false);
		if (!mRasterState) return false;

        if (renderer->GetAPI() == piRenderer::API::Metal || renderer->GetAPI() == piRenderer::API::Vulkan)
        {
            const piRenderer::TextureInfo infob = { piRenderer::TextureType::T2D_ARRAY, piRenderer::Format::C1_8_UNORM, 64, 64, 64, 1 };
            mBlueNoise = renderer->CreateTexture(0, &infob, false, piRenderer::TextureFilter::NONE, piRenderer::TextureWrap::REPEAT, 1.0f, (void*)GetBlueNoise_64x64x64());
            if (!mBlueNoise) return false;
        }

		return true;
	}

	void LayerRendererModel::Deinit(piRenderer* renderer, piLog* log)
	{
        std::lock_guard<std::recursive_mutex> poolLock(mLayerInfoMutex);
        if (!mStorageReady) return;
        mVisibleLayerInfos.End();
        mLayerInfo.End();
        mStorageReady = false;
        mLayerCount = 0;
        mDrawCallInfo = {};
        if (mRasterState) renderer->DestroyRasterState(mRasterState);
        mRasterState = nullptr;
        if (mBlueNoise)
        {
            renderer->DestroyTexture(mBlueNoise);
            mBlueNoise = nullptr;
        }

        for (auto &shader : mShaders)
        {
            if (shader) renderer->DestroyShader(shader);
            shader = nullptr;
        }
	}

	bool LayerRendererModel::LoadInCPU(piLog* log, Layer* la)
	{
        std::lock_guard<std::recursive_mutex> poolLock(mLayerInfoMutex);
		LayerModel* lp = (LayerModel*)la->GetImplementation();

		bool isNew = false;
		uint64_t id = -1;
		iLayerDrawInfo* me = (iLayerDrawInfo*)mLayerInfo.Alloc(&isNew, &id, true);
		if (!me)
			return false;

        ++mLayerCount;
        me->mMesh = lp->GetMesh();
        me->mDisplay = 0;
        me->mVersion = lp->MeshVersion();
        me->mUploaded = false;

		lp->SetGpuId(static_cast<int>(id));

		return true;
	}
	void LayerRendererModel::UnloadInCPU(piLog* log, Layer* la)
	{
        std::lock_guard<std::recursive_mutex> poolLock(mLayerInfoMutex);
		LayerModel* lp = (LayerModel*)la->GetImplementation();
		const uint64_t id = lp->GetGpuId();
        if (id == uint64_t(-1)) return;
		mLayerInfo.Free(id);
        --mLayerCount;
        lp->SetGpuId(-1);
	}


	bool LayerRendererModel::UnloadInGPU(piRenderer* renderer, piSoundEngine* sound, piLog* log, Layer* la)
	{
        std::lock_guard<std::recursive_mutex> poolLock(mLayerInfoMutex);
		const LayerModel* lp = (LayerModel*)la->GetImplementation();
		const uint64_t id = lp->GetGpuId();
        if (id == uint64_t(-1)) return true;
		iLayerDrawInfo* me = (iLayerDrawInfo*)mLayerInfo.GetAddress(id);
		if (!me->mUploaded)
			return true;

        me->mRenderMesh.End(renderer);
        me->mUploaded = false;
		return true;
	}

	bool LayerRendererModel::LoadInGPU(piRenderer* renderer, piSoundEngine* sound, piLog* log, Layer* la)
	{
        // Allocation is lazy for layers created after document load.
		return true;
	}

    // Smooth references use a fixed light in model space. Only the temporary
    // upload stream is shaded, so saving and changing modes retain artist colours.
    static bool iShade(const piMesh &mesh, std::vector<float> &vertices)
    {
        const auto &stream = mesh.mVertexData.mVertexArray[0];
        const auto &format = stream.mFormat;
        if (format.mNumElems < 2 || format.mStride % sizeof(float) ||
            format.mElems[0].mType != piMesh::VertexElemDataType::Float ||
            format.mElems[1].mType != piMesh::VertexElemDataType::Float ||
            format.mElems[0].mNumComponents < 3 || format.mElems[1].mNumComponents < 3 ||
            format.mElems[0].mOffset != 0 || format.mElems[1].mOffset % sizeof(float) ||
            format.mStride < 6 * sizeof(float) || format.mElems[1].mOffset > format.mStride - 3 * sizeof(float))
            return false;
        const size_t stride = format.mStride / sizeof(float);
        auto *data = static_cast<const float *>(stream.mBuffer);
        std::vector<vec3> normals(stream.mNum, vec3(0.0f));
        auto point = [&](uint32_t index)
        {
            const float *p = data + stride * index;
            return vec3(p[0], p[1], p[2]);
        };
        for (int array = 0; array < mesh.mFaceData.mNumIndexArrays; ++array)
        {
            const auto &faces = mesh.mFaceData.mIndexArray[array];
            for (uint32_t i = 0; i < faces.mNum; ++i)
            {
                const auto &f = faces.mBuffer[i];
                if (f.mNum < 3 || f.mNum > 4) return false;
                for (int k = 0; k < f.mNum; ++k) if (f.mIndex[k] >= stream.mNum) return false;
                const auto a = point(f.mIndex[0]);
                const auto n = cross(point(f.mIndex[1]) - a, point(f.mIndex[2]) - a);
                for (int k = 0; k < f.mNum; ++k) normals[f.mIndex[k]] += n;
            }
        }
        vertices.assign(data, data + stride * stream.mNum);
        const vec3 light = normalize(vec3(-0.4f, 0.8f, 0.55f));
        for (size_t i = 0; i < normals.size(); ++i)
        {
            auto n = normals[i];
            if (lengthSquared(n) <= 1e-18f) continue;
            float brightness = 0.35f + 0.65f * std::fabs(dot(normalize(n), light));
            float *color = vertices.data() + stride * i + format.mElems[1].mOffset / sizeof(float);
            for (int c = 0; c < 3; ++c) color[c] *= brightness;
        }
        return true;
    }

    static bool iUpload(piRenderer* renderer, iLayerDrawInfo* me, piLog* log)
	{
        bool staticStreams[piMesh_MAXVERTEXARRAYS]{};
        const auto primitive = (me->mDisplay & 2) ? piRenderer::PrimitiveType::Lines : piRenderer::PrimitiveType::Triangle;
        const piMesh *upload = me->mMesh;
        piMesh view;
        std::vector<float> colors;
        if (me->mDisplay & 1)
        {
            try
            {
                if (iShade(*upload, colors))
                {
                    view.mVertexData = upload->mVertexData;
                    view.mFaceData = upload->mFaceData;
                    view.mVertexData.mVertexArray[0].mBuffer = colors.data();
                    upload = &view;
                }
            }
            catch (const std::bad_alloc &) { return false; }
        }
        if (!me->mRenderMesh.InitFromMesh(renderer, upload, primitive, staticStreams))
            return false;

		me->mUploaded = true;

		return true;
	}

	void LayerRendererModel::GlobalWork(piRenderer* renderer, piSoundEngine* sound, piLog* log, Layer* la, float masterVolume)
	{
	}

    void LayerRendererModel::ReleaseIfUnused(piRenderer *renderer, piLog *log)
    {
        // A loader can free the last slot. Retire its GPU resources on the render thread.
        if (Ready())
        {
            std::lock_guard<std::recursive_mutex> poolLock(mLayerInfoMutex);
            if (!mLayerCount) Deinit(renderer, log);
        }
    }

	void LayerRendererModel::PrepareForDisplay(StereoMode stereoMode)
	{
        mStereoMode = stereoMode;
        if (!Ready()) return;
        mVisibleLayerInfos.SetLength(0);
        mDrawCallInfo = {};
	}

	void LayerRendererModel::DisplayPreRender(piRenderer* renderer, piSoundEngine* sound, piLog* log, Layer* la, const frustum3& frus, const trans3d & layerToViewer, float laOpacity)
	{
        std::lock_guard<std::recursive_mutex> poolLock(mLayerInfoMutex);
        LayerModel* lp = (LayerModel*)la->GetImplementation();
        if (!la->GetLoaded() || (lp->GetGpuId() == -1 && !LoadInCPU(log, la))) return;
		const uint32_t id = lp->GetGpuId();
		iLayerDrawInfo* me = (iLayerDrawInfo*)mLayerInfo.GetAddress(id);
        const int display = mEditorDisplay ? lp->DisplayFlags() : 0;
        if (me->mVersion != lp->MeshVersion() || me->mDisplay != display)
        {
            UnloadInGPU(renderer, nullptr, log, la);
            me->mDisplay = display;
            me->mVersion = lp->MeshVersion();
        }

        const bound3 bbox = lp->GetBBox();

        // layer frustum culling
        if (boxInFrustum(frus, bbox) == 0)
        {
            //static int kk = 0; log->Printf(LT_MESSAGE, L"culled %s (%d)", la->GetName().GetS(), kk++);
            return;
        }

        // layer size culling (if too small in screen space)
        const vec3  lcen = getcenter(bbox);
        const vec3d vcen = (layerToViewer*f2d(vec4(lcen, 1.0f))).xyz();
        const float lrad2 = diagonalSquared(bbox);
        const double sc2 = lengthSquared((layerToViewer*vec4d(1.0, 0.0, 0.0, 0.0)).xyz());
        const double dis2 = lengthSquared(vcen);
        const double f = sqrt(double(lrad2) * sc2 / dis2);
        if (!mOrthographicProjection && f < 0.005) // IQ-TODO: do a smooth fade here, super easy by using the layer opacity
        {
            return;
        }


		mVisibleLayerInfos.AppendUInt32(id, true);

		me->mFrontFaces = (layerToViewer.mFlip == flip3::N);
		me->mLayerState.setLayerToViewerInfo(layerToViewer);
        me->mLayerState.mOpacity = laOpacity;
		me->mLayerState.mID = la->GetID();
        #ifdef RENDER_BUDGET
        //me->mDistance = float(dis2);
        const vec3 lViewerPosition = d2f((invert(layerToViewer)*vec4d(0.0, 0.0, 0.0, 1.0)).xyz());
        me->mDistance = float(double(sdBox(lViewerPosition - lcen, getradiius(bbox))) * layerToViewer.mScale); // distance to closest point on the surface of the bbox. It's negative if we are inside.
        #endif
	}

	void LayerRendererModel::DisplayRender(piRenderer* renderer, piLog* log, piBuffer layerStateShaderConstans, int capDelta)
	{
        std::lock_guard<std::recursive_mutex> poolLock(mLayerInfoMutex);
        const uint64_t num = mVisibleLayerInfos.GetLength();
        if (num < 1)
            return;

        if (renderer->GetAPI() == piRenderer::API::GL || renderer->GetAPI() == piRenderer::API::GLES)
			renderer->SetState(piSTATE_CULL_FACE, false);
		else
			renderer->SetRasterState(mRasterState);

		// Android uses the GL_OVR_multiview extension to render all layers of a 2D texture array.
		const int numInstances = (mStereoMode == StereoMode::Preferred && renderer->GetAPI() != piRenderer::API::GLES && renderer->GetAPI() != piRenderer::API::Vulkan) ? 2 : 1;


        #ifdef RENDER_BUDGET
        {
            const piArray* data = (const piArray*)&mLayerInfo;
            std::sort((uint32_t*)mVisibleLayerInfos.GetAddress(0),
                (uint32_t*)mVisibleLayerInfos.GetAddress(num - 1),
                [data](int ida, int idb) -> bool
            {
                iLayerDrawInfo* meA = (iLayerDrawInfo*)data->GetAddress(ida);
                iLayerDrawInfo* meB = (iLayerDrawInfo*)data->GetAddress(idb);
                return meA->mDistance < meB->mDistance;
            });
        }
        #endif

		for (uint64_t j = 0; j < num; j++)
		{
			const uint32_t id = mVisibleLayerInfos.GetUInt32(j);
			iLayerDrawInfo* me = (iLayerDrawInfo*)mLayerInfo.GetAddress(id);

			renderer->UpdateBuffer(layerStateShaderConstans, &me->mLayerState, 0, sizeof(LayersState));

			//const float data[4] = { 0.0f, 1.0f, 0.0f, 0.0f };

			const int idStereo = static_cast<int>(mStereoMode);

			renderer->SetState(piSTATE_FRONT_FACE, me->mFrontFaces);

			if (!me->mUploaded)
			{
				if (!iUpload(renderer, me, log))
					continue;
			}


			renderer->AttachShader(mShaders[idStereo]);
            if (mBlueNoise)
            {
                renderer->AttachTextures(1, &mBlueNoise, 7);
            }
			++mDrawCallInfo.numDrawCalls;
            mDrawCallInfo.numTriangles += me->mRenderMesh.GetNumTriangles(0) * numInstances;
			me->mRenderMesh.Render( renderer, 0, 0, numInstances);
            if (mBlueNoise)
            {
                renderer->DettachTextures();
            }
			renderer->DettachShader();
		}
		renderer->SetState(piSTATE_CULL_FACE, true);
		renderer->SetState(piSTATE_FRONT_FACE, true);
	}

}
