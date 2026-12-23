#include "imm_utf8.h"
#include <cstring>
// ------------------------
// Host API
// ------------------------
// bool Init( Options )                                // once per process and session
// void End()                                           // once per process and session
// void GlobalWork(objectToWorldMatrix)                 // once per frame, global for all cameras
// void SetMatrices(cameraID, stereoType, ... )         // once per frame and per camera
// PlayerInfo GetPlayerInfo()                           // live data, query every frame
//
//
// Options = { ColorSpace, Antialiasing, RequestViewpointDisplay }
//
// PlayerInfo =
// {
//	  Array of Viewpoints
//	  {
//        Name
//        Location // position, scale and orientation
//        Extent   // box or sphere volume of allowed viewer locations
//        Allowed  // locomotion restrictions, bitmask of { TranslateHorizontal | TranslateVertical | RotateHoritonal | RotateVertical | Scale }
//    }
//    Lighting
//    {
//        BackgroundColor
//        Array of Colorizers
//        {
//            Type       // { Sphere, Point, Gradient, ... }
//            Paramaters = { ... }
//        }
//    }
//    Array of Grablables
//    {
//    }
// }
//
// ------------------------
// Document API
// ------------------------
// id   Load(char *fileName)
// id   LoadStreaming(char *url)
// void Unload(id)
// DocumentInfo  GetDocumentInfo(id)
//
// DocumentInfo
// {
// 	 DocumentType // { Still, Animated, Comic }
// 	 IsGrabbable
// 	 HasSound
// }
//
//
// ------------------------
// Playback API
// ------------------------
// void   Next(id)           // jump to next chapter
// void   Prev(id)           // jump to prev chapter
// void   Pause(id)          // pause
// void   Resume(id)         // resume
// void   Restart(id)        // restart the whole comic
// void   Replay(id)         // restart the current chapter
// bool   HasNext(id)        // is it possible to call Next
// bool   HasPrev(id)        // is it possible to call Prev
// void   Show(id)           // show
// void   Hide(id)           // hide
// void   SetVolume(volvume) // sound volume
// time   GetSynchTime()     // to synch across clients
// void   SetSynchTime(time) // to synch across clients
//
// DocumentState GetDocumentState(id);
//
// DocumentState
// {
//	   LoadingState  // { Unloaded, Loading, Loaded, Unloading, Failed }
//	   PlaybackState // { Playing, Paused, PausedAndHidden, Waiting, Finished }
// }


#define VERBOSE 0

#if defined(__APPLE__)
#import <Metal/Metal.h>
#endif

#include "appImmShared/src/imm_engine_bridge.h"
#include "libImmCore/src/libBasics/piStr.h"
#include "libImmCore/src/libMesh/piMeshSerialized.h"
#include "libImmPlayer/src/player.h"
#include "libImmImporter/src/document/layerSpawnArea.h"
#include "libImmImporter/src/document/layerPaint/element.h"
#include "libImmCore/src/libCompression/basic/piQuantize.h"
#include <cmath>
#include <new>
#include <vector>
#include <cstddef>
#include <cstdint>
#include "imm_unity_render_graph_packet.h"
#include <cstdio>
#include <exception>
#include <cstring>
// The exporter is linked on every platform, so its headers are unconditional now.
#include "libImmExporter/src/document/sequence.h"
#include "libImmExporter/src/document/layerPaint.h"
#include "libImmExporter/src/document/layerPaint/element.h"
#include "libImmExporter/src/document/layerSpawnArea.h"
#include "libImmCore/src/libBasics/piStreamArrayO.h"
#include "libImmExporter/src/document/layerPicture.h"
#include "libImmExporter/src/document/layerSound.h"
#include "libImmCore/src/libWave/piEncodedAudio.h"
#include "libImmCore/src/libWave/formats/piWaveDecode.h"
#include "libImmExporter/src/toImmersive/toImmersive.h"
#include "libImmExporter/src/toImmersive/toImmersiveLayerSound.h"
#if defined(WINDOWS)
#include <windows.h>
#include <algorithm>
#include <array>
#include <string>
#endif
#include "IUnityGraphics.h"
#include "imm_authoring.h"
// Unity<->IMM Vulkan overlay integration is available on Windows (desktop) and
// Android (Quest). The Unity Vulkan interface header is self-contained (defines
// its own Vk* typedefs) and the Vulkan renderer is already built into the arm64
// library, so the same glue compiles for both.
#if defined(WINDOWS) || defined(__ANDROID__) || defined(ANDROID)
#define IMM_UNITY_VULKAN 1
#endif
#if defined(WINDOWS)
#include "IUnityGraphicsD3D11.h"
#include "imm_unity_render_graph.h"
#endif
#if defined(IMM_UNITY_VULKAN)
#include "IUnityGraphicsVulkanMinimal.h"
#include "imm_unity_vulkan_render_graph_events.h"
#include "imm_unity_vulkan_render_graph.h"
#include "imm_unity_vulkan_feature_capture.h"
#include "libImmCore/src/libRender/vulkan/piVulkan_Renderer.h"
#endif
#if defined(__APPLE__)
#include "IUnityGraphicsMetal.h"
#include "libImmCore/src/libRender/metal/piMetal_Renderer.h"
#include "imm_unity_metal_render_graph.h"
#include <cstdlib>
#include <cstdio>
#include <mutex>
#endif
using namespace ImmCore;
using namespace ImmImporter;
using namespace ImmPlayer;

#if defined(__ANDROID__) || defined(ANDROID)
#define _stdcall
#include <android/log.h>
#include <GLES3/gl3.h>
#include <sys/system_properties.h>
#include <cstdio>
#include <cstdlib>
#endif

#if defined(WINDOWS)
namespace
{
    bool iFileExists(const std::wstring &path)
    {
        const DWORD attrs = GetFileAttributesW(path.c_str());
        return attrs != INVALID_FILE_ATTRIBUTES && (attrs & FILE_ATTRIBUTE_DIRECTORY) == 0;
    }

    std::wstring iDirName(const std::wstring &path)
    {
        const size_t slash = path.find_last_of(L"\\/");
        if (slash == std::wstring::npos)
        {
            return L"";
        }
        return path.substr(0, slash);
    }

    void iPreloadSharedRuntimeDependencies(HMODULE moduleHandle)
    {
        wchar_t modulePath[MAX_PATH] = {};
        const DWORD len = GetModuleFileNameW(moduleHandle, modulePath, MAX_PATH);
        if (len == 0 || len >= MAX_PATH)
        {
            return;
        }

        const std::wstring modulePathStr(modulePath);
        const std::wstring unityPluginDir = iDirName(modulePathStr);
        const std::wstring unityPackageDir = iDirName(iDirName(unityPluginDir));
        const std::wstring packagesDir = iDirName(unityPackageDir);
        const std::wstring strokePluginDir = packagesDir + L"\\com.immersive-foundation.imm-stroke-reader\\Plugins\\x86_64";

        constexpr std::array<const wchar_t*, 6> kSharedDeps = {
            L"zlib1.dll",
            L"jpeg62.dll",
            L"libpng16.dll",
            L"ogg.dll",
            L"vorbis.dll",
            L"opus.dll",
        };

        for (const wchar_t* depName : kSharedDeps)
        {
            std::wstring fullPath = unityPluginDir + L"\\" + depName;
            if (!iFileExists(fullPath)) fullPath = strokePluginDir + L"\\" + depName;
            if (iFileExists(fullPath)) LoadLibraryW(fullPath.c_str());
        }
        // Delay-load resolution does not search the calling DLL's directory.
        for (const wchar_t* encoder : { L"opusenc.dll", L"vorbisenc.dll" })
        {
            const std::wstring encoderPath = unityPluginDir + L"\\" + encoder;
            if (iFileExists(encoderPath)) LoadLibraryW(encoderPath.c_str());
        }
    }
}

BOOL APIENTRY DllMain(HMODULE hModule, DWORD ul_reason_for_call, LPVOID)
{
    if (ul_reason_for_call == DLL_PROCESS_ATTACH)
    {
        iPreloadSharedRuntimeDependencies(hModule);
    }

    return TRUE;
}
#endif

struct ImmUnityPlugin
{
	//----------------------------
	// Unity provided classes
	//----------------------------
	struct
		{
			IUnityInterfaces * mUnityInterfaces = nullptr;
			IUnityGraphics   * mGraphics = nullptr;
			void             * mDevice = nullptr;
	        UnityGfxRenderer mRenderer = kUnityGfxRendererNull;
#if defined(IMM_UNITY_VULKAN)
            IUnityGraphicsVulkan *mVulkan = nullptr;
            UnityVulkanInstance mVulkanInstance = {};
            // Indexed [camera][eye] - on Quest each eye renders to its own offscreen
            // RenderTexture that Unity later composites; desktop keeps one target and
            // the legacy setter fills both eye slots identically.
            struct
            {
                UnityRenderBuffer color = nullptr;
                UnityRenderBuffer depth = nullptr;
                int width = 0;
                int height = 0;
                int samples = 1;
                bool depthForSampling = false;
            } mVulkanCameraTarget[256][2];
#endif
#if defined(__APPLE__)
	        IUnityGraphicsMetalV2 *mMetalV2 = nullptr;
	        IUnityGraphicsMetalV1 *mMetal = nullptr;
#endif
		}UnityAPI;

#if defined(WINDOWS)
        ImmRenderGraphState mRenderGraph;
#endif
#if defined(IMM_UNITY_VULKAN)
        ImmVulkanRenderGraphState mVulkanRenderGraph;
#endif
#if defined(__APPLE__)
        ImmMetalRenderGraphState mMetalRenderGraph;
#endif
	    ImmShared::ImmEngineBridge mBridge;

#if defined(__APPLE__)
	    struct
	    {
	        int mViewportWidth = 0;
	        int mViewportHeight = 0;
	    } mMetalCameraViewport[256];
#endif

	    // Optional per-camera viewport override (SetCameraViewportEx). Unset
	    // entries leave every render path on exactly the viewport it used before
	    // that entry point existed.
	    struct
	    {
	        float mX = 0.0f;
	        float mY = 0.0f;
	        float mMinDepth = 0.0f;
	        float mMaxDepth = 1.0f;
	        int mWidth = 0;
	        int mHeight = 0;
	        bool mSet = false;
	    } mCameraViewport[256];
	};

// ----------------------------------------------------------------------------------------------------------------------------------------------------

// this is the only global data structure, live cycle is plugin load/unload
static ImmUnityPlugin gImmUnityPlugin;

extern "C" void UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmEditor_SetNextAudioBuffer(int frames)
{
    if (frames == 480 || frames == 512 || frames == 960 || frames == 1024)
        gImmUnityPlugin.mBridge.SetNextAudioBuffer(frames);
}

static Player &iPlayer()
{
    return *gImmUnityPlugin.mBridge.GetPlayer();
}

static piLog &iLog()
{
    return *gImmUnityPlugin.mBridge.GetLog();
}

// Resolve the viewport a render path should use. Without a SetCameraViewportEx
// override this returns the defaults the caller passed in, so render behaviour
// is unchanged for every host that does not use the new entry point.
//
// allowSizeOverride is false on the Vulkan paths: there the width/height must
// match the Unity render buffer that is bound for this frame, so only the
// origin, depth range and force flag are taken from the override.
static ImmShared::ImmEngineBridge::ViewportInfo iResolveCameraViewport(
    int cameraID,
    float defaultX, float defaultY, float defaultWidth, float defaultHeight,
    float defaultMinDepth, float defaultMaxDepth, bool defaultForce,
    bool allowSizeOverride = true)
{
    const auto &override = gImmUnityPlugin.mCameraViewport[cameraID];
    if (!override.mSet)
    {
        return { defaultX, defaultY, defaultWidth, defaultHeight, defaultMinDepth, defaultMaxDepth, defaultForce };
    }

    const float width = (allowSizeOverride && override.mWidth > 0)
        ? static_cast<float>(override.mWidth)
        : defaultWidth;
    const float height = (allowSizeOverride && override.mHeight > 0)
        ? static_cast<float>(override.mHeight)
        : defaultHeight;

    return { override.mX, override.mY, width, height, override.mMinDepth, override.mMaxDepth, true };
}

#if defined(__APPLE__)
static std::recursive_mutex sImmUnityNativeMutex;
#define IMM_UNITY_NATIVE_LOCK() \
    std::lock_guard<std::recursive_mutex> immUnityNativeLock(sImmUnityNativeMutex)
#else
#define IMM_UNITY_NATIVE_LOCK()
#endif

#if defined(__ANDROID__) || defined(ANDROID)
// Deferred initialization for Android - renderer must be initialized on render thread
static struct {
	bool needsInit = false;
	bool isInitialized = false;
	int colorSpace = 0;
	int antialiasing = 8;
} sAndroidDeferredInit;
static bool sAllowDedicatedVulkanQueue = false;

// Called on render thread to complete initialization
static bool AndroidCompleteInit() {
	const bool isVulkan = (gImmUnityPlugin.UnityAPI.mRenderer == kUnityGfxRendererVulkan);
	__android_log_print(ANDROID_LOG_INFO, "ImmUnityPlugin", "AndroidCompleteInit - completing deferred init on render thread (api=%s)", isVulkan ? "Vulkan" : "GLES");
	if (!gImmUnityPlugin.mBridge.CompleteGraphicsInitialization())
	{
		__android_log_print(ANDROID_LOG_ERROR, "ImmUnityPlugin", "Failed to initialize %s renderer in deferred init", isVulkan ? "Vulkan" : "GLES");
		return false;
	}
	__android_log_print(ANDROID_LOG_INFO, "ImmUnityPlugin", "%s renderer initialized in deferred init - SUCCESS", isVulkan ? "Vulkan" : "GLES");

	sAndroidDeferredInit.isInitialized = true;
	sAndroidDeferredInit.needsInit = false;
	return true;
}
#endif

#if defined(IMM_UNITY_VULKAN)
static constexpr int kUnityVulkanPrepareEventFlag = 0x80;
static constexpr int kUnityVulkanCustomBlitEventID = 6;
static void iConfigureUnityVulkanEvent(int eventID, bool logEvent);
#endif

static void UNITY_INTERFACE_API iOnGraphicsDeviceEvent(UnityGfxDeviceEventType eventType)
{
    IMM_UNITY_NATIVE_LOCK();
	// Create graphics API implementation upon initialization
	if (eventType == kUnityGfxDeviceEventInitialize)
	{
		UnityGfxRenderer apiType = gImmUnityPlugin.UnityAPI.mGraphics->GetRenderer();
	    gImmUnityPlugin.UnityAPI.mRenderer = apiType;

#if defined(WINDOWS)
		if (apiType == kUnityGfxRendererD3D11)
		{
			IUnityGraphicsD3D11* ud3d = gImmUnityPlugin.UnityAPI.mUnityInterfaces->Get<IUnityGraphicsD3D11>();
			gImmUnityPlugin.UnityAPI.mDevice = ud3d->GetDevice();
		}
		else if (apiType == kUnityGfxRendererD3D12)
		{
            // D3D12 is not a D3D11 device. Init rejects this backend until the
            // shared D3D12 renderer and Unity submission adapter are ready.
            gImmUnityPlugin.UnityAPI.mDevice = nullptr;
            ConfigureImmRenderGraph(gImmUnityPlugin.mRenderGraph,
                gImmUnityPlugin.UnityAPI.mUnityInterfaces->Get<IUnityGraphicsD3D12v7>());
		}
		else if(apiType == kUnityGfxRendererOpenGLCore || apiType == kUnityGfxRendererOpenGLES20 || apiType == kUnityGfxRendererOpenGLES30)
		{
			gImmUnityPlugin.UnityAPI.mDevice = nullptr;
		}
        else if (apiType == kUnityGfxRendererVulkan)
        {
            gImmUnityPlugin.UnityAPI.mVulkan = gImmUnityPlugin.UnityAPI.mUnityInterfaces->Get<IUnityGraphicsVulkan>();
            if (gImmUnityPlugin.UnityAPI.mVulkan)
            {
                gImmUnityPlugin.UnityAPI.mVulkanInstance = gImmUnityPlugin.UnityAPI.mVulkan->Instance();
                gImmUnityPlugin.mVulkanRenderGraph.eventsConfigured = ConfigureImmVulkanRenderGraphEvents(gImmUnityPlugin.UnityAPI.mVulkan);
                for (int cameraID = 0; cameraID < 256; ++cameraID)
                {
                    iConfigureUnityVulkanEvent((cameraID << 8) | 0, false);
                    iConfigureUnityVulkanEvent((cameraID << 8) | 1, false);
                    iConfigureUnityVulkanEvent((cameraID << 8) | kUnityVulkanPrepareEventFlag, false);
                }
                iConfigureUnityVulkanEvent(kUnityVulkanCustomBlitEventID, false);
            }
            gImmUnityPlugin.UnityAPI.mDevice = gImmUnityPlugin.UnityAPI.mVulkanInstance.device;
        }
#elif defined(__ANDROID__) || defined(ANDROID)
		if (apiType == kUnityGfxRendererOpenGLES30)
		{
			gImmUnityPlugin.UnityAPI.mDevice = nullptr;
		}
		else if (apiType == kUnityGfxRendererVulkan)
		{
			// Quest runs Vulkan. Grab Unity's Vulkan interface + instance and
			// configure the plugin render events, exactly as the desktop path
			// does. The actual IMM Vulkan renderer is created later on the
			// render thread (AndroidCompleteInit) using this external device.
			gImmUnityPlugin.UnityAPI.mVulkan = gImmUnityPlugin.UnityAPI.mUnityInterfaces->Get<IUnityGraphicsVulkan>();
			if (gImmUnityPlugin.UnityAPI.mVulkan)
			{
				gImmUnityPlugin.UnityAPI.mVulkanInstance = gImmUnityPlugin.UnityAPI.mVulkan->Instance();
                gImmUnityPlugin.mVulkanRenderGraph.eventsConfigured = ConfigureImmVulkanRenderGraphEvents(gImmUnityPlugin.UnityAPI.mVulkan);
				for (int cameraID = 0; cameraID < 256; ++cameraID)
				{
					iConfigureUnityVulkanEvent((cameraID << 8) | 0, false);
					iConfigureUnityVulkanEvent((cameraID << 8) | 1, false);
					iConfigureUnityVulkanEvent((cameraID << 8) | kUnityVulkanPrepareEventFlag, false);
				}
				iConfigureUnityVulkanEvent(kUnityVulkanCustomBlitEventID, false);
			}
			gImmUnityPlugin.UnityAPI.mDevice = gImmUnityPlugin.UnityAPI.mVulkanInstance.device;
		}
#else
		if (apiType == kUnityGfxRendererOpenGLCore)
		{
			gImmUnityPlugin.UnityAPI.mDevice = nullptr;
		}
		else if (apiType == kUnityGfxRendererMetal)
		{
	        gImmUnityPlugin.UnityAPI.mMetalV2 =
	            gImmUnityPlugin.UnityAPI.mUnityInterfaces->Get<IUnityGraphicsMetalV2>();
	        gImmUnityPlugin.UnityAPI.mMetal =
	            gImmUnityPlugin.UnityAPI.mUnityInterfaces->Get<IUnityGraphicsMetalV1>();
	        if (gImmUnityPlugin.UnityAPI.mMetalV2)
	        {
	            gImmUnityPlugin.UnityAPI.mDevice = gImmUnityPlugin.UnityAPI.mMetalV2->MetalDevice();
	        }
	        else if (gImmUnityPlugin.UnityAPI.mMetal)
	        {
	            gImmUnityPlugin.UnityAPI.mDevice = gImmUnityPlugin.UnityAPI.mMetal->MetalDevice();
	        }
	        else
	        {
	            gImmUnityPlugin.UnityAPI.mDevice = nullptr;
	        }
		}
#endif
	}
	else if (eventType == kUnityGfxDeviceEventShutdown)
	{
#if defined(WINDOWS)
        if (gImmUnityPlugin.mRenderGraph.configured || gImmUnityPlugin.mRenderGraph.ready)
            ShutdownImmRenderGraph(gImmUnityPlugin.mRenderGraph, gImmUnityPlugin.mBridge);
        gImmUnityPlugin.mRenderGraph.unity = nullptr;
#endif
#if defined(__APPLE__)
        ShutdownImmMetalRenderGraph(gImmUnityPlugin.mMetalRenderGraph, gImmUnityPlugin.mBridge);
        gImmUnityPlugin.mMetalRenderGraph.unity = nullptr;
#endif
#if defined(IMM_UNITY_VULKAN)
        ShutdownImmVulkanRenderGraph(gImmUnityPlugin.mVulkanRenderGraph, gImmUnityPlugin.mBridge);
        gImmUnityPlugin.mVulkanRenderGraph.unity = nullptr;
        gImmUnityPlugin.mVulkanRenderGraph.eventsConfigured = false;
#endif

	}
}

static int sRenderEventCount = 0;
static int sUnityMetalRenderReportCount = 0;
static int sUnityMetalRenderBoundaryReportCount = 0;

#if defined(__ANDROID__) || defined(ANDROID)
// Environment variables never reach an Android app process, so every env-gated
// debug/behavior toggle would be silently dead on Quest. Mirror each flag to an
// adb-settable system property: `adb shell setprop debug.imm.<NAME> 1`.
static const char *iAndroidPropertyValue(const char *name, char *buffer, size_t bufferSize)
{
    char propName[96];
    std::snprintf(propName, sizeof(propName), "debug.imm.%s", name);
    char propValue[PROP_VALUE_MAX] = {};
    if (__system_property_get(propName, propValue) <= 0 || propValue[0] == '\0')
    {
        return nullptr;
    }
    std::snprintf(buffer, bufferSize, "%s", propValue);
    return buffer;
}
#endif

static const char *iRuntimeFlagValue(const char *name, char *buffer, size_t bufferSize)
{
    (void)buffer;
    (void)bufferSize;
    const char *value = std::getenv(name);
    if (value != nullptr && value[0] != '\0')
    {
        return value;
    }
#if defined(__ANDROID__) || defined(ANDROID)
    return iAndroidPropertyValue(name, buffer, bufferSize);
#else
    return nullptr;
#endif
}

// The C# side parses the device flag file (imm_debug_flags.txt) and pushes
// every entry here at boot. setenv makes the flags visible to EVERY
// raw-getenv toggle across the player/renderer libs - on Android the
// process env is otherwise empty and those toggles are silently dead.
extern "C" void UNITY_INTERFACE_EXPORT SetRuntimeFlag(const char *name, const char *value)
{
    if (name == nullptr || name[0] == '\0')
        return;
#if defined(_WIN32)
    _putenv_s(name, value != nullptr ? value : "");
#else
    setenv(name, value != nullptr ? value : "", 1);
#endif
}

static bool iEnvFlagEnabled(const char *name)
{
    char buffer[96];
    const char *value = iRuntimeFlagValue(name, buffer, sizeof(buffer));
    return value != nullptr && value[0] != '\0' && std::strcmp(value, "0") != 0;
}

static uint32_t iEnvUIntOrDefault(const char *name, uint32_t fallback)
{
    char buffer[96];
    const char *value = iRuntimeFlagValue(name, buffer, sizeof(buffer));
    if (value == nullptr || value[0] == '\0')
    {
        return fallback;
    }
    char *end = nullptr;
    const unsigned long parsed = std::strtoul(value, &end, 0);
    if (end == value)
    {
        return fallback;
    }
    return static_cast<uint32_t>(parsed);
}

#if defined(IMM_UNITY_VULKAN)
static UnityVulkanPluginEventConfig iMakeUnityVulkanEventConfig(int eventID)
{
    UnityVulkanPluginEventConfig config = {};
    const bool prepareEvent = (eventID & kUnityVulkanPrepareEventFlag) != 0;
#if defined(__ANDROID__) || defined(ANDROID)
    if (eventID == kUnityVulkanCustomBlitEventID)
    {
        // Flat Android composition records directly into Unity's active camera
        // pass. This event never runs on the XR offscreen path, whose passive
        // marker contract must remain unchanged for Quest frame pacing.
        config.renderPassPrecondition = kUnityVulkanRenderPass_EnsureInside;
        config.graphicsQueueAccess = kUnityVulkanGraphicsQueueAccess_DontCare;
        config.flags = kUnityVulkanEventConfigFlag_ModifiesCommandBuffersState;
    }
    else
    {
        // On Quest, any non-passive event config (EnsureInside/ModifiesCommandBuffersState)
        // makes Unity run XRDisplaySubsystem AfterRendering -> FinalizeFrameForExternalPresent
        // when dispatching the event marker - mid-frame - which double-signals Unity's frame
        // semaphore and breaks compositor pacing (validation-layer confirmed). IMM renders on
        // its own queue and only observes resources, so a pure passive marker is correct.
        (void)prepareEvent;
        config.renderPassPrecondition = kUnityVulkanRenderPass_DontCare;
        config.graphicsQueueAccess = kUnityVulkanGraphicsQueueAccess_DontCare;
        config.flags = 0;
    }
#else
    config.renderPassPrecondition = prepareEvent ? kUnityVulkanRenderPass_EnsureOutside : kUnityVulkanRenderPass_EnsureInside;
    if (!prepareEvent && iEnvFlagEnabled("IMM_UNITY_VK_DONTCARE_RENDERPASS"))
    {
        config.renderPassPrecondition = kUnityVulkanRenderPass_DontCare;
    }
    config.graphicsQueueAccess = kUnityVulkanGraphicsQueueAccess_DontCare;
    config.flags = prepareEvent
        ? (kUnityVulkanEventConfigFlag_EnsurePreviousFrameSubmission | kUnityVulkanEventConfigFlag_ModifiesCommandBuffersState)
        : kUnityVulkanEventConfigFlag_ModifiesCommandBuffersState;
    if (iEnvFlagEnabled("IMM_UNITY_VK_NO_MODIFIES_STATE"))
    {
        config.flags &= ~kUnityVulkanEventConfigFlag_ModifiesCommandBuffersState;
    }
    if (iEnvFlagEnabled("IMM_UNITY_VK_ENSURE_PREVIOUS"))
    {
        config.flags |= kUnityVulkanEventConfigFlag_EnsurePreviousFrameSubmission;
    }
#endif
    return config;
}

static void iConfigureUnityVulkanEvent(int eventID, bool logEvent)
{
    if (!gImmUnityPlugin.UnityAPI.mVulkan || gImmUnityPlugin.UnityAPI.mRenderer != kUnityGfxRendererVulkan)
    {
        return;
    }
    UnityVulkanPluginEventConfig config = iMakeUnityVulkanEventConfig(eventID);
    gImmUnityPlugin.UnityAPI.mVulkan->ConfigureEvent(eventID, &config);
    if (logEvent)
    {
        iLog().Printf(
            LT_MESSAGE,
            L"[IMM_UNITY_VK_EVENTCFG_20260612] configured event=%d renderPassPrecondition=%d graphicsQueueAccess=%d flags=0x%x",
            eventID,
            static_cast<int>(config.renderPassPrecondition),
            static_cast<int>(config.graphicsQueueAccess),
            config.flags);
    }
}
#endif

#if defined(__APPLE__)
static piTexture sUnityMetalOffscreenColor = nullptr;
static piTexture sUnityMetalOffscreenDepth = nullptr;
static piRTarget sUnityMetalOffscreenTarget = nullptr;
static int sUnityMetalOffscreenWidth = 0;
static int sUnityMetalOffscreenHeight = 0;

static bool iEnsureUnityMetalOffscreenTarget(piRenderer *renderer, int width, int height)
{
    if (!renderer || width <= 0 || height <= 0)
    {
        return false;
    }
    if (sUnityMetalOffscreenTarget && sUnityMetalOffscreenWidth == width && sUnityMetalOffscreenHeight == height)
    {
        return true;
    }

    if (sUnityMetalOffscreenTarget)
    {
        renderer->DestroyRenderTarget(sUnityMetalOffscreenTarget);
        sUnityMetalOffscreenTarget = nullptr;
    }
    if (sUnityMetalOffscreenColor)
    {
        renderer->DestroyTexture(sUnityMetalOffscreenColor);
        sUnityMetalOffscreenColor = nullptr;
    }
    if (sUnityMetalOffscreenDepth)
    {
        renderer->DestroyTexture(sUnityMetalOffscreenDepth);
        sUnityMetalOffscreenDepth = nullptr;
    }

    const piRenderer::TextureInfo colorInfo = {
        piRenderer::TextureType::T2D,
        piRenderer::Format::C3_11_11_10_FLOAT,
        width,
        height,
        1,
        1,
        1,
        0
    };
    const piRenderer::TextureInfo depthInfo = {
        piRenderer::TextureType::T2D,
        piRenderer::Format::D1_32_FLOAT,
        width,
        height,
        1,
        1,
        1,
        0
    };

    sUnityMetalOffscreenColor = renderer->CreateTexture(nullptr, &colorInfo, false, piRenderer::TextureFilter::NONE, piRenderer::TextureWrap::CLAMP, 1.0f, nullptr);
    sUnityMetalOffscreenDepth = renderer->CreateTexture(nullptr, &depthInfo, false, piRenderer::TextureFilter::NONE, piRenderer::TextureWrap::CLAMP, 1.0f, nullptr);
    sUnityMetalOffscreenTarget = renderer->CreateRenderTarget(sUnityMetalOffscreenColor, nullptr, nullptr, nullptr, sUnityMetalOffscreenDepth);
    if (!sUnityMetalOffscreenColor || !sUnityMetalOffscreenDepth || !sUnityMetalOffscreenTarget)
    {
        return false;
    }

    sUnityMetalOffscreenWidth = width;
    sUnityMetalOffscreenHeight = height;
    return true;
}
#endif

static bool IsReasonableBound3(const bound3& b)
{
	const float limit = 1.0e6f;
	if (b.mMinX > b.mMaxX || b.mMinY > b.mMaxY || b.mMinZ > b.mMaxZ)
		return false;
	if (b.mMinX < -limit || b.mMinX > limit) return false;
	if (b.mMaxX < -limit || b.mMaxX > limit) return false;
	if (b.mMinY < -limit || b.mMinY > limit) return false;
	if (b.mMaxY < -limit || b.mMaxY > limit) return false;
	if (b.mMinZ < -limit || b.mMinZ > limit) return false;
	if (b.mMaxZ < -limit || b.mMaxZ > limit) return false;
	return true;
}

static void UNITY_INTERFACE_API iOnRenderEvent(int event_id);

#if defined(IMM_UNITY_VULKAN)
struct UnityVulkanRenderContext
{
    piRenderer *renderer = nullptr;
    int cameraID = 0;
    int eventID = 0;
    uint64_t colorImage = 0;
    uint32_t colorFormat = 0;
    uint32_t colorSamples = 1;
    uint64_t depthImage = 0;
    uint32_t depthFormat = 0;
    uint32_t depthSamples = 1;
    bool depthForSampling = false;
    int width = 0;
    int height = 0;
};

static UnityVulkanRenderContext sUnityVulkanRenderContext[256];
static int sUnityVulkanRenderTargetDiagnosticCount = 0;
static int sUnityVulkanCustomBlitDiagnosticCount = 0;

struct UnityRenderingExtCustomBlitParamsMinimal
{
    UnityTextureID source;
    UnityRenderBuffer destination;
    unsigned int command;
    unsigned int commandParam;
    unsigned int commandFlags;
};

static int sUnityVulkanFrameSerial = 0;

static void UNITY_INTERFACE_API iUnityVulkanQueueRenderCallback(int event_id, void *data)
{
    UnityVulkanRenderContext *context = static_cast<UnityVulkanRenderContext *>(data);
    if (!context || !context->renderer)
    {
        iLog().Printf(LT_ERROR, L"Unity Vulkan queue render skipped: missing context for event=%d", event_id);
        return;
    }
    // A "frame begin" without its matching "Unity Vulkan render:" completion line
    // pinpoints a hang inside this callback (no-timeout vkQueueSubmit etc.).
    // Sampled like the per-eye [render] lines: full-rate begin logging alone was
    // ~140 logcat lines/s (ship hygiene; a hang still shows as serial silence).
    const int frameSerial = ++sUnityVulkanFrameSerial;
    if (frameSerial <= 20 || (frameSerial % 60) == 0)
        iLog().Printf(LT_MESSAGE, L"Unity Vulkan frame begin: serial=%d event=%d", frameSerial, event_id);
    if ((frameSerial % 720) == 1)
    {
        // Head-pose tracer: world2Head follows the (possibly static) camera transform;
        // XR head TRACKING flows through the per-eye stereo matrices. If world2LeftEye
        // stays constant while the user looks around - or stereoType is not 1 - the
        // C#->bridge feed lost tracking; if it changes, the renderer consumes it wrong.
        const ImmShared::ImmEngineBridge::CameraState *cs = gImmUnityPlugin.mBridge.GetCameraState(context->cameraID);
        if (cs)
        {
            const float *l = (const float *)&cs->world2LeftEye;
            const float *r = (const float *)&cs->world2RightEye;
            iLog().Printf(LT_MESSAGE, L"VK cam pose: serial=%d stereo=%d w2L=[%.3f %.3f %.3f %.3f] w2R=[%.3f %.3f %.3f %.3f]",
                          frameSerial, cs->stereoType, l[0], l[1], l[2], l[3], r[0], r[1], r[2], r[3]);
        }
    }

    piRendererVulkan *vulkanRenderer = static_cast<piRendererVulkan *>(context->renderer);
    // Offscreen-RT mode (Quest): IMM owns the whole target - clear and fully
    // re-render it; EndExternalImageFrame leaves it SHADER_READ for Unity's
    // composite pass to sample. A depth image here is the HOST (Unity XR)
    // depth handed through for occlusion (IMM_UNITY_VK_HOST_DEPTH): the
    // renderer decides attach-at-1x vs PRIME-at-4x; color semantics stay
    // offscreen-clear either way (the old PreserveColor routing here rendered
    // without clearing - trails - and is retired for eye frames).
    const bool frameBegun = vulkanRenderer->BeginExternalImageFrame(
        reinterpret_cast<void *>(static_cast<uintptr_t>(context->colorImage)),
        context->colorFormat,
        context->width,
        context->height,
        1,
        reinterpret_cast<void *>(static_cast<uintptr_t>(context->depthImage)),
        context->depthImage != 0 ? context->depthFormat : 0,
        context->depthForSampling);
    if (!frameBegun)
    {
        iLog().Printf(LT_ERROR, L"Unity Vulkan queue render skipped: failed to begin external image frame for camera=%d", context->cameraID);
        return;
    }

    const ImmShared::ImmEngineBridge::ViewportInfo viewport = iResolveCameraViewport(
        context->cameraID,
        0.0f, 0.0f, static_cast<float>(context->width), static_cast<float>(context->height),
        0.0f, 1.0f, true,
        false);
    const int eyeID = context->eventID & 1;
    // Per-eye logging is ~180 logcat lines/s at full rate (3 lines x 60 eyes):
    // it wraps the ring buffer and costs real time on the render thread. Keep
    // the first frames for boot diagnostics, then sample every 60th eye-frame
    // (fps can still be derived from the sampled cadence: 60 eyes/interval).
    static uint32_t sRenderLogCounter = 0;
    // Sample period must be ODD: eyes alternate, so an even period (was 60)
    // always lands on the SAME eye - every render line ever logged was eye 0
    // and per-eye asymmetries (a backdrop present in one eye only) were
    // invisible. 61 alternates.
    const bool logThisEye = sRenderLogCounter < 20 || (sRenderLogCounter % 61u) == 0u;
    ++sRenderLogCounter;
    if (logThisEye)
        iLog().Printf(LT_MESSAGE, L"Unity Vulkan frame stage: serial=%d target begun", frameSerial);
    const bool rendered = gImmUnityPlugin.mBridge.RenderCamera(context->cameraID, viewport, eyeID, true);
    if (logThisEye)
        iLog().Printf(LT_MESSAGE, L"Unity Vulkan frame stage: serial=%d camera rendered", frameSerial);
    vulkanRenderer->EndExternalImageFrame();

    const Player::PerformanceInfo &perf = iPlayer().GetPerformanceInfoForFrame();
    if (logThisEye)
        iLog().Printf(
            LT_MESSAGE,
            L"Unity Vulkan render: camera=%d eye=%d viewport=%dx%d rendered=%d drawCalls=%d paintDrawCalls=%d pictureDrawCalls=%d picture360DrawCalls=%d culled=%d trisCulled=%d",
            context->cameraID,
            eyeID,
            context->width,
            context->height,
            rendered ? 1 : 0,
            perf.numDrawCalls,
            perf.numPaintDrawCalls,
            perf.numPictureDrawCalls,
            perf.numPicture360DrawCalls,
            perf.numDrawCallsCulled,
            perf.numTrianglesCulled);
}

static bool iRenderUnityVulkanCamera(int cameraID, int event_id, piRenderer *renderer, UnityRenderBuffer colorOverride = nullptr)
{
    if (!gImmUnityPlugin.UnityAPI.mVulkan || gImmUnityPlugin.UnityAPI.mRenderer != kUnityGfxRendererVulkan)
    {
        return false;
    }

    const int eyeIndex = event_id & 1;
    const auto &target = gImmUnityPlugin.UnityAPI.mVulkanCameraTarget[cameraID][eyeIndex];
    UnityRenderBuffer colorTarget = colorOverride ? colorOverride : target.color;
    // Depth is optional: the Quest offscreen-RT path is color-only (IMM clears and
    // fully re-renders the target each frame).
    if (!colorTarget || target.width <= 0 || target.height <= 0)
    {
        iLog().Printf(LT_ERROR, L"Unity Vulkan render skipped: missing color render buffer for camera=%d eye=%d", cameraID, eyeIndex);
        return true;
    }

    constexpr VkImageLayout kColorAttachmentLayout = 2; // VK_IMAGE_LAYOUT_COLOR_ATTACHMENT_OPTIMAL
    constexpr VkImageLayout kDepthAttachmentLayout = 3; // VK_IMAGE_LAYOUT_DEPTH_STENCIL_ATTACHMENT_OPTIMAL
    constexpr VkPipelineStageFlags kColorAttachmentStage = 0x00000400; // VK_PIPELINE_STAGE_COLOR_ATTACHMENT_OUTPUT_BIT
    constexpr VkPipelineStageFlags kDepthAttachmentStages = 0x00000100 | 0x00000200; // EARLY/LATE_FRAGMENT_TESTS
    constexpr VkAccessFlags kColorAttachmentAccess = 0x00000100 | 0x00000080; // COLOR_ATTACHMENT_WRITE/READ
    constexpr VkAccessFlags kDepthAttachmentAccess = 0x00000400 | 0x00000200; // DEPTH_STENCIL_ATTACHMENT_WRITE/READ

    // With a dedicated IMM queue the event is configured as a pure passive marker
    // (flags=0): we must not modify Unity's command-buffer state - no render pass
    // splitting, no barrier recording. Observe the images and do all transitions in
    // IMM's own command buffer instead.
    piRendererVulkan *vulkanRenderer = static_cast<piRendererVulkan *>(renderer);
    const bool passiveAccess = vulkanRenderer->UsesDedicatedQueue();
    const UnityVulkanResourceAccessMode accessMode = passiveAccess
        ? kUnityVulkanResourceAccess_ObserveOnly
        : kUnityVulkanResourceAccess_PipelineBarrier;
    if (!passiveAccess)
    {
        gImmUnityPlugin.UnityAPI.mVulkan->EnsureOutsideRenderPass();
    }

    UnityVulkanImage colorImage = {};
    if (!gImmUnityPlugin.UnityAPI.mVulkan->AccessRenderBufferTexture(
            colorTarget,
            UnityVulkanWholeImage,
            kColorAttachmentLayout,
            kColorAttachmentStage,
            kColorAttachmentAccess,
            accessMode,
            &colorImage))
    {
        iLog().Printf(LT_ERROR, L"Unity Vulkan render skipped: failed to access color render buffer for camera=%d", cameraID);
        return true;
    }

    UnityVulkanImage depthImage = {};
    if (target.depth != nullptr &&
        !gImmUnityPlugin.UnityAPI.mVulkan->AccessRenderBufferTexture(
            target.depth,
            UnityVulkanWholeImage,
            kDepthAttachmentLayout,
            kDepthAttachmentStages,
            kDepthAttachmentAccess,
            accessMode,
            &depthImage))
    {
        iLog().Printf(LT_ERROR, L"Unity Vulkan render skipped: failed to access depth render buffer for camera=%d", cameraID);
        return true;
    }

    if (sUnityVulkanRenderTargetDiagnosticCount < 24)
    {
        iLog().Printf(
            LT_MESSAGE,
            L"[IMM_UNITY_VK_RT_20260610] camera=%d colorRB=%p depthRB=%p colorImage=0x%llx colorFormat=%u colorLayout=%u colorUsage=0x%x colorSamples=%u colorExtent=%ux%ux%u depthImage=0x%llx depthFormat=%u depthLayout=%u depthUsage=0x%x depthSamples=%u depthExtent=%ux%ux%u",
            cameraID,
            colorTarget,
            target.depth,
            static_cast<unsigned long long>(colorImage.image),
            static_cast<unsigned int>(colorImage.format),
            static_cast<unsigned int>(colorImage.layout),
            static_cast<unsigned int>(colorImage.usage),
            static_cast<unsigned int>(colorImage.samples),
            static_cast<unsigned int>(colorImage.extent.width),
            static_cast<unsigned int>(colorImage.extent.height),
            static_cast<unsigned int>(colorImage.extent.depth),
            static_cast<unsigned long long>(depthImage.image),
            static_cast<unsigned int>(depthImage.format),
            static_cast<unsigned int>(depthImage.layout),
            static_cast<unsigned int>(depthImage.usage),
            static_cast<unsigned int>(depthImage.samples),
            static_cast<unsigned int>(depthImage.extent.width),
            static_cast<unsigned int>(depthImage.extent.height),
            static_cast<unsigned int>(depthImage.extent.depth));
        ++sUnityVulkanRenderTargetDiagnosticCount;
    }

    const int width = colorImage.extent.width > 0 ? static_cast<int>(colorImage.extent.width) : target.width;
    const int height = colorImage.extent.height > 0 ? static_cast<int>(colorImage.extent.height) : target.height;
    if (sUnityVulkanFrameSerial < 12)
    {
        iLog().Printf(LT_MESSAGE, L"VK eye target: event=%d eye=%d colorRB=%p image=0x%llx extent=%dx%d",
                      event_id, eyeIndex, colorTarget,
                      static_cast<unsigned long long>(colorImage.image), width, height);
    }
    UnityVulkanRenderContext &context = sUnityVulkanRenderContext[cameraID];
    context.renderer = renderer;
    context.cameraID = cameraID;
    context.eventID = event_id;
    context.colorImage = static_cast<uint64_t>(colorImage.image);
    context.colorFormat = static_cast<uint32_t>(colorImage.format);
    context.colorSamples = static_cast<uint32_t>(colorImage.samples);
    context.depthImage = static_cast<uint64_t>(depthImage.image);
    context.depthFormat = static_cast<uint32_t>(depthImage.format);
    context.depthSamples = static_cast<uint32_t>(depthImage.samples);
    context.depthForSampling = target.depthForSampling;
    context.width = width;
    context.height = height;

    if (passiveAccess)
    {
        // IMM submits on its own device queue, so no Unity queue access is needed.
        // Requesting queue access here would make Unity finalize the XR frame for
        // external present mid-frame (double-signals its frame semaphore, breaks
        // compositor pacing -> black view on Quest).
        iUnityVulkanQueueRenderCallback(event_id, &context);
        return true;
    }
    gImmUnityPlugin.UnityAPI.mVulkan->AccessQueue(iUnityVulkanQueueRenderCallback, event_id, &context, true);
    return true;
}

static bool iRenderUnityVulkanCameraInHostRenderPass(int cameraID, int event_id, piRenderer *renderer, UnityRenderBuffer colorTarget)
{
    if (!gImmUnityPlugin.UnityAPI.mVulkan || gImmUnityPlugin.UnityAPI.mRenderer != kUnityGfxRendererVulkan)
    {
        return false;
    }
    const auto &target = gImmUnityPlugin.UnityAPI.mVulkanCameraTarget[cameraID][event_id & 1];
    if (target.width <= 0 || target.height <= 0)
    {
        iLog().Printf(LT_ERROR, L"Unity Vulkan host render skipped: missing render target for camera=%d", cameraID);
        return true;
    }

    // The recording state can report the last-known renderPass/framebuffer handles while the
    // command buffer is actually between passes (seen on Quest when the XR eye pass takes over:
    // recording a draw there null-derefs inside the Adreno driver). Force the pass active first.
    if (!iEnvFlagEnabled("IMM_UNITY_VK_NO_ENSURE_INSIDE"))
    {
        gImmUnityPlugin.UnityAPI.mVulkan->EnsureInsideRenderPass();
    }
    UnityVulkanRecordingState recordingState = {};
    const bool hasRecordingState = gImmUnityPlugin.UnityAPI.mVulkan->CommandRecordingState(&recordingState, kUnityVulkanGraphicsQueueAccess_DontCare);
    if (!hasRecordingState || !recordingState.commandBuffer || recordingState.renderPass == 0 || recordingState.framebuffer == 0)
    {
        iLog().Printf(LT_ERROR, L"Unity Vulkan host render skipped: missing recording state for camera=%d hasRecordingState=%d", cameraID, hasRecordingState ? 1 : 0);
        return true;
    }
    static unsigned long long sLastHostRenderPassHandle = 0;
    const bool hostRenderPassChanged = static_cast<unsigned long long>(recordingState.renderPass) != sLastHostRenderPassHandle;
    sLastHostRenderPassHandle = static_cast<unsigned long long>(recordingState.renderPass);
    if (iEnvFlagEnabled("IMM_UNITY_VK_QUERY_STATE_ONLY"))
    {
        if (!iEnvFlagEnabled("IMM_UNITY_VK_QUERY_STATE_NO_LOG"))
        {
            iLog().Printf(
                LT_MESSAGE,
                L"[IMM_UNITY_VK_QUERY_ONLY_20260612] camera=%d cmd=%p renderPass=0x%llx framebuffer=0x%llx subpass=%d",
                cameraID,
                recordingState.commandBuffer,
                static_cast<unsigned long long>(recordingState.renderPass),
                static_cast<unsigned long long>(recordingState.framebuffer),
                recordingState.subPassIndex);
        }
        if (iEnvFlagEnabled("IMM_UNITY_VK_QUERY_RESTORE_INSIDE"))
        {
            gImmUnityPlugin.UnityAPI.mVulkan->EnsureInsideRenderPass();
            iLog().Printf(LT_MESSAGE, L"[IMM_UNITY_VK_QUERY_RESTORE_20260612] camera=%d", cameraID);
        }
        return true;
    }

    const int width = target.width;
    const int height = target.height;
#if defined(__ANDROID__) || defined(ANDROID)
    // Unity's Android camera pass reports VK_FORMAT_R8G8B8A8_SRGB (43).
    // Graphics pipelines recorded into the host pass must use its exact format.
    const uint32_t colorFormat = iEnvUIntOrDefault("IMM_UNITY_VK_HOST_COLOR_FORMAT", 43u);
#else
    const uint32_t colorFormat = iEnvUIntOrDefault("IMM_UNITY_VK_HOST_COLOR_FORMAT", 44u);
#endif
    const uint32_t colorSamples = static_cast<uint32_t>(target.samples > 0 ? target.samples : 1);
    const bool assumeHostDepth = iEnvFlagEnabled("IMM_UNITY_VK_ASSUME_HOST_DEPTH");
    // Unity's host render pass (camera target / XR eye buffer) has a depth attachment in practice
    // even when the C# side couldn't obtain a depth RenderBuffer pointer (Quest reports none via
    // the Display.main fallback). A pipeline without pDepthStencilState against a depth-bearing
    // render pass is a spec violation, while an extra (disabled) depth-stencil state on a
    // depth-less pass is ignored - so default to declaring depth.
    const bool hostRenderPassHasDepth = !iEnvFlagEnabled("IMM_UNITY_VK_NO_HOST_DEPTH_ATTACHMENT");
    const bool hasDepthAttachment = target.depth != nullptr || hostRenderPassHasDepth || assumeHostDepth;
#if defined(__ANDROID__) || defined(ANDROID)
    // Unity Vulkan uses reversed Z and the custom-blit composition callback is
    // inside the camera pass with its depth attachment bound.
    const bool useHostDepth = hasDepthAttachment;
#else
    const bool useHostDepth = hasDepthAttachment && iEnvFlagEnabled("IMM_UNITY_VK_USE_HOST_DEPTH");
#endif
    if (sUnityVulkanRenderTargetDiagnosticCount < 24 || hostRenderPassChanged)
    {
        iLog().Printf(
            LT_MESSAGE,
            L"[IMM_UNITY_VK_HOST_RT_20260612] camera=%d colorRB=%p colorFormat=%u colorSamples=%u depthAttachment=%d hostDepth=%d hostRenderPassHasDepth=%d assumeHostDepth=%d colorExtent=%dx%d cmd=%p renderPass=0x%llx framebuffer=0x%llx subpass=%d accessRenderBuffer=0",
            cameraID,
            colorTarget,
            static_cast<unsigned int>(colorFormat),
            static_cast<unsigned int>(colorSamples),
            hasDepthAttachment ? 1 : 0,
            useHostDepth ? 1 : 0,
            hostRenderPassHasDepth ? 1 : 0,
            assumeHostDepth ? 1 : 0,
            width,
            height,
            recordingState.commandBuffer,
            static_cast<unsigned long long>(recordingState.renderPass),
            static_cast<unsigned long long>(recordingState.framebuffer),
            recordingState.subPassIndex);
        ++sUnityVulkanRenderTargetDiagnosticCount;
    }

    piRendererVulkan *vulkanRenderer = static_cast<piRendererVulkan *>(renderer);
    if (!vulkanRenderer->BeginHostRenderPassFrame(
            recordingState.commandBuffer,
            reinterpret_cast<void *>(static_cast<uintptr_t>(recordingState.renderPass)),
            reinterpret_cast<void *>(static_cast<uintptr_t>(recordingState.framebuffer)),
            colorFormat,
            colorSamples,
            hasDepthAttachment,
            useHostDepth,
            recordingState.subPassIndex >= 0 ? static_cast<uint32_t>(recordingState.subPassIndex) : 0u,
            width,
            height,
            recordingState.currentFrameNumber,
            recordingState.safeFrameNumber))
    {
        iLog().Printf(LT_ERROR, L"Unity Vulkan host render skipped: failed to begin host render pass frame for camera=%d", cameraID);
        return true;
    }

    const bool debugClearHost = iEnvFlagEnabled("IMM_UNITY_VK_DEBUG_HOST_CLEAR") || iEnvFlagEnabled("IMM_UNITY_VK_DEBUG_HOST_CLEAR_ONLY");
    if (debugClearHost)
    {
        const bool cleared = vulkanRenderer->DebugClearHostRenderPassColor(1.0f, 0.0f, 1.0f, 1.0f);
        iLog().Printf(LT_MESSAGE, L"[IMM_UNITY_VK_HOST_CLEAR_20260612] camera=%d cleared=%d", cameraID, cleared ? 1 : 0);
    }

    const ImmShared::ImmEngineBridge::ViewportInfo viewport = iResolveCameraViewport(
        cameraID,
        0.0f, 0.0f, static_cast<float>(width), static_cast<float>(height),
        0.0f, 1.0f, true,
        false);
    const int eyeID = event_id & 1;
    const bool beginEndOnly = iEnvFlagEnabled("IMM_UNITY_VK_BEGIN_END_ONLY");
    const bool debugClearOnly = iEnvFlagEnabled("IMM_UNITY_VK_DEBUG_HOST_CLEAR_ONLY");
    const bool sceneRendered = (beginEndOnly || debugClearOnly) ? false : gImmUnityPlugin.mBridge.RenderPreparedCamera(cameraID, viewport, eyeID, false);
    const bool rendered = sceneRendered && vulkanRenderer->HostFrameResourcesValid();
    vulkanRenderer->EndExternalImageFrame();

    const Player::PerformanceInfo &perf = iPlayer().GetPerformanceInfoForFrame();
    iLog().Printf(
        LT_MESSAGE,
        L"Unity Vulkan host render: camera=%d viewport=%dx%d rendered=%d drawCalls=%d paintDrawCalls=%d pictureDrawCalls=%d picture360DrawCalls=%d beginEndOnly=%d",
        cameraID,
        width,
        height,
        rendered ? 1 : 0,
        perf.numDrawCalls,
        perf.numPaintDrawCalls,
        perf.numPictureDrawCalls,
        perf.numPicture360DrawCalls,
        beginEndOnly ? 1 : 0);
    return true;
}

static bool iPrepareUnityVulkanCamera(int cameraID)
{
    if (!gImmUnityPlugin.UnityAPI.mVulkan || gImmUnityPlugin.UnityAPI.mRenderer != kUnityGfxRendererVulkan)
    {
        return false;
    }
    const bool prepared = gImmUnityPlugin.mBridge.PrepareCamera(cameraID);
    iLog().Printf(LT_MESSAGE, L"Unity Vulkan prepare: camera=%d prepared=%d", cameraID, prepared ? 1 : 0);
    return true;
}

static void UNITY_INTERFACE_API iOnRenderEventAndData(int event_id, void *data)
{
    IMM_UNITY_NATIVE_LOCK();
    piRenderer *renderer = gImmUnityPlugin.mBridge.GetRenderer();
    if (!renderer)
    {
        return;
    }

    if (gImmUnityPlugin.UnityAPI.mRenderer == kUnityGfxRendererVulkan && data)
    {
        UnityRenderingExtCustomBlitParamsMinimal *params = static_cast<UnityRenderingExtCustomBlitParamsMinimal *>(data);
        const int vulkanEventId = static_cast<int>(params->command);
        const int cameraID = (vulkanEventId >> 8) & 0xff;
        if (iEnvFlagEnabled("IMM_UNITY_VK_SKIP_HOST_RENDER"))
        {
            if (sUnityVulkanCustomBlitDiagnosticCount < 24)
            {
                iLog().Printf(
                    LT_MESSAGE,
                    L"[IMM_UNITY_VK_SKIP_HOST_20260611] skipped Vulkan custom blit event=%d command=%u camera=%d source=%p destination=%p",
                    event_id,
                    params->command,
                    cameraID,
                    reinterpret_cast<void *>(params->source),
                    params->destination);
                ++sUnityVulkanCustomBlitDiagnosticCount;
            }
            return;
        }
        UnityVulkanRecordingState recordingState = {};
        const bool hasRecordingState = gImmUnityPlugin.UnityAPI.mVulkan &&
            gImmUnityPlugin.UnityAPI.mVulkan->CommandRecordingState(&recordingState, kUnityVulkanGraphicsQueueAccess_DontCare);
        if (sUnityVulkanCustomBlitDiagnosticCount < 24)
        {
            iLog().Printf(
                LT_MESSAGE,
                L"[IMM_UNITY_VK_BLIT_20260610] event=%d command=%u camera=%d source=%p destination=%p commandParam=%u commandFlags=%u hasRecordingState=%d cmd=%p renderPass=0x%llx framebuffer=0x%llx subpass=%d frame=%llu",
                event_id,
                params->command,
                cameraID,
                reinterpret_cast<void *>(params->source),
                params->destination,
                params->commandParam,
                params->commandFlags,
                hasRecordingState ? 1 : 0,
                hasRecordingState ? recordingState.commandBuffer : nullptr,
                hasRecordingState ? static_cast<unsigned long long>(recordingState.renderPass) : 0ULL,
                hasRecordingState ? static_cast<unsigned long long>(recordingState.framebuffer) : 0ULL,
                hasRecordingState ? recordingState.subPassIndex : -1,
                hasRecordingState ? recordingState.currentFrameNumber : 0ULL);
            ++sUnityVulkanCustomBlitDiagnosticCount;
        }
        if (cameraID >= 0 && cameraID < 256)
        {
            const auto &target = gImmUnityPlugin.UnityAPI.mVulkanCameraTarget[cameraID][vulkanEventId & 1];
            UnityRenderBuffer colorTarget = params->destination ? params->destination : target.color;
            if (hasRecordingState)
            {
                iRenderUnityVulkanCameraInHostRenderPass(cameraID, vulkanEventId, renderer, colorTarget);
            }
            else
            {
                iRenderUnityVulkanCamera(cameraID, vulkanEventId, renderer, colorTarget);
            }
        }
        return;
    }

    iOnRenderEvent(event_id);
}
#endif

static void UNITY_INTERFACE_API iOnRenderEvent(int event_id)
{
#if defined(__ANDROID__) || defined(ANDROID)
	if (sRenderEventCount < 5) {
		__android_log_print(ANDROID_LOG_INFO, "ImmUnityPlugin", "iOnRenderEvent called, event_id=%d", event_id);
		sRenderEventCount++;
	}

	// Complete deferred initialization on first render event (we now have GL context)
	if (sAndroidDeferredInit.needsInit && !sAndroidDeferredInit.isInitialized) {
		if (!AndroidCompleteInit()) {
			__android_log_print(ANDROID_LOG_ERROR, "ImmUnityPlugin", "Deferred init failed - rendering disabled");
			sAndroidDeferredInit.needsInit = false; // Don't keep retrying
			return;
		}
	}

	// Skip rendering if not initialized
	if (!sAndroidDeferredInit.isInitialized) {
		return;
	}
#endif
    IMM_UNITY_NATIVE_LOCK();
	int numVp = 1;
	float oldVp[6] = { 0.0f, 0.0f, 0.0f, 0.0f, 0.0f, 1.0f };
	piRenderer *renderer = gImmUnityPlugin.mBridge.GetRenderer();
	if (renderer == nullptr)
		return;

//const int eventType = (event_id >> 0) & 0xff;
	const int cameraID  = (event_id >> 8) & 0xff;
    const int unityVulkanCameraID = (event_id == 1 && iEnvFlagEnabled("IMM_UNITY_VK_SAMPLE_EVENT1")) ? 1 : cameraID;
	if (cameraID < 0 || cameraID >= 256)
	{
#if defined(__ANDROID__) || defined(ANDROID)
		__android_log_print(ANDROID_LOG_ERROR, "ImmUnityPlugin", "Invalid cameraID: %d", cameraID);
#else
		iLog().Printf(LT_ERROR, L"Invalid cameraID: %d", cameraID);
#endif
		return;
	}

#if defined(IMM_UNITY_VULKAN)
    if (gImmUnityPlugin.UnityAPI.mRenderer == kUnityGfxRendererVulkan)
    {
        if ((event_id & kUnityVulkanPrepareEventFlag) != 0)
        {
            iPrepareUnityVulkanCamera(unityVulkanCameraID);
            return;
        }
        if (iEnvFlagEnabled("IMM_UNITY_VK_SKIP_HOST_RENDER"))
        {
            if (sUnityVulkanRenderTargetDiagnosticCount < 24)
            {
                iLog().Printf(LT_MESSAGE, L"[IMM_UNITY_VK_SKIP_HOST_20260611] skipped Vulkan host render event=%d camera=%d", event_id, unityVulkanCameraID);
                ++sUnityVulkanRenderTargetDiagnosticCount;
            }
            return;
        }
        const auto &target = gImmUnityPlugin.UnityAPI.mVulkanCameraTarget[unityVulkanCameraID][event_id & 1];
#if defined(__ANDROID__) || defined(ANDROID)
        // On Quest the host-render-pass path is fundamentally broken: Unity's recording
        // state reports a command buffer that is NOT in the recording state when this
        // event executes (validation-layer confirmed), so recording draws into it is
        // illegal. Default to the external-image path; IMM_UNITY_VK_FORCE_HOST_RENDER
        // opts back in for experiments.
        if (!iEnvFlagEnabled("IMM_UNITY_VK_FORCE_HOST_RENDER"))
        {
            iRenderUnityVulkanCamera(unityVulkanCameraID, event_id, renderer, target.color);
            return;
        }
#else
        if (iEnvFlagEnabled("IMM_UNITY_VK_FORCE_EXTERNAL_IMAGE"))
        {
            iRenderUnityVulkanCamera(unityVulkanCameraID, event_id, renderer, target.color);
            return;
        }
#endif
        iRenderUnityVulkanCameraInHostRenderPass(unityVulkanCameraID, event_id, renderer, target.color);
        return;
    }
#endif

#if defined(__APPLE__)
    const bool isUnityMetal = (gImmUnityPlugin.UnityAPI.mRenderer == kUnityGfxRendererMetal);
    void *unityMetalCommandBuffer = nullptr;
    void *unityMetalCommandEncoder = nullptr;
    void *unityMetalRenderPassDescriptor = nullptr;
    bool unityMetalFrameBegun = false;
    const bool useUnityMetalOffscreen = isUnityMetal && iEnvFlagEnabled("IMM_UNITY_METAL_OFFSCREEN");
    // The shared Android Vulkan fork accidentally made deferred frame begin the
    // Metal default. IMM global and camera work must be recorded after the
    // external Metal frame has begun, as in the last known-good Unity 6 run.
    const bool deferUnityMetalFrameBegin = false;
    const bool useUnityMetalPluginCommandBuffer = isUnityMetal && gImmUnityPlugin.UnityAPI.mMetalV2 && iEnvFlagEnabled("IMM_UNITY_METAL_USE_PLUGIN_COMMAND_BUFFER");
    const bool useUnityMetalOwnedEncoder = isUnityMetal && !useUnityMetalPluginCommandBuffer && iEnvFlagEnabled("IMM_UNITY_METAL_USE_OWNED_ENCODER");
    if (isUnityMetal)
    {
        if (sUnityMetalRenderBoundaryReportCount < 16)
        {
            std::fprintf(stderr, "IMM_UNITY_METAL_EVENT_NATIVE camera=%d v1=%d v2=%d pluginCB=%d owned=%d\n",
                cameraID,
                gImmUnityPlugin.UnityAPI.mMetal ? 1 : 0,
                gImmUnityPlugin.UnityAPI.mMetalV2 ? 1 : 0,
                useUnityMetalPluginCommandBuffer ? 1 : 0,
                useUnityMetalOwnedEncoder ? 1 : 0);
            std::fflush(stderr);
        }
        if (!renderer)
        {
            std::fprintf(stderr, "IMM_UNITY_METAL_EVENT_NATIVE_RETURN missing-interface-or-renderer\n");
            std::fflush(stderr);
            return;
        }
        if (iEnvFlagEnabled("IMM_UNITY_METAL_NOOP_EVENT"))
        {
            if (sUnityMetalRenderBoundaryReportCount < 16)
            {
                iLog().Printf(LT_MESSAGE, L"Unity Metal render boundary: noop event camera=%d", cameraID);
                ++sUnityMetalRenderBoundaryReportCount;
            }
            return;
        }

        const int viewportWidth = gImmUnityPlugin.mMetalCameraViewport[cameraID].mViewportWidth;
        const int viewportHeight = gImmUnityPlugin.mMetalCameraViewport[cameraID].mViewportHeight;
        if (useUnityMetalOffscreen)
        {
            if (!iEnsureUnityMetalOffscreenTarget(renderer, viewportWidth, viewportHeight) ||
                !renderer->SetRenderTarget(sUnityMetalOffscreenTarget))
            {
                std::fprintf(stderr, "IMM_UNITY_METAL_EVENT_NATIVE_RETURN offscreen-target-failed\n");
                std::fflush(stderr);
                return;
            }
            const int vp[4] = { 0, 0, viewportWidth, viewportHeight };
            renderer->SetViewport(0, vp);
            const float clear[4] = { 0.0f, 0.0f, 0.0f, 1.0f };
            renderer->Clear(clear, nullptr, nullptr, nullptr, true);
            oldVp[2] = static_cast<float>((viewportWidth > 0) ? viewportWidth : 1);
            oldVp[3] = static_cast<float>((viewportHeight > 0) ? viewportHeight : 1);
        }
        else
        {
            if ((!gImmUnityPlugin.UnityAPI.mMetal && !gImmUnityPlugin.UnityAPI.mMetalV2))
            {
                std::fprintf(stderr, "IMM_UNITY_METAL_EVENT_NATIVE_RETURN missing-interface\n");
                std::fflush(stderr);
                return;
            }

            if ((!useUnityMetalPluginCommandBuffer && (!gImmUnityPlugin.UnityAPI.mMetal || !gImmUnityPlugin.UnityAPI.mMetal->CurrentCommandBuffer)) ||
                (!useUnityMetalOwnedEncoder && !useUnityMetalPluginCommandBuffer && !gImmUnityPlugin.UnityAPI.mMetal->CurrentCommandEncoder) ||
                (useUnityMetalOwnedEncoder && (!gImmUnityPlugin.UnityAPI.mMetal->EndCurrentCommandEncoder || !gImmUnityPlugin.UnityAPI.mMetal->CurrentRenderPassDescriptor)) ||
                (useUnityMetalPluginCommandBuffer && (!gImmUnityPlugin.UnityAPI.mMetalV2->EndCurrentCommandEncoder || !gImmUnityPlugin.UnityAPI.mMetalV2->CurrentRenderPassDescriptor)) ||
                (useUnityMetalPluginCommandBuffer && (!gImmUnityPlugin.UnityAPI.mMetalV2->CommitCurrentCommandBuffer || !gImmUnityPlugin.UnityAPI.mMetalV2->CommandQueue)))
            {
                iLog().Printf(LT_ERROR, L"Unity Metal interface is missing required command-buffer/encoder functions");
                std::fprintf(stderr, "IMM_UNITY_METAL_EVENT_NATIVE_RETURN missing-functions\n");
                std::fflush(stderr);
                return;
            }

            if (!useUnityMetalPluginCommandBuffer)
            {
                unityMetalCommandBuffer = gImmUnityPlugin.UnityAPI.mMetal->CurrentCommandBuffer();
            }
            void *unityMetalCommandQueue = nullptr;
            if (useUnityMetalPluginCommandBuffer)
            {
                unityMetalRenderPassDescriptor = gImmUnityPlugin.UnityAPI.mMetalV2->CurrentRenderPassDescriptor();
                gImmUnityPlugin.UnityAPI.mMetalV2->EndCurrentCommandEncoder();
                gImmUnityPlugin.UnityAPI.mMetalV2->CommitCurrentCommandBuffer();
                unityMetalCommandQueue = gImmUnityPlugin.UnityAPI.mMetalV2->CommandQueue();
            }
            else if (useUnityMetalOwnedEncoder)
            {
                unityMetalRenderPassDescriptor = gImmUnityPlugin.UnityAPI.mMetal->CurrentRenderPassDescriptor();
                gImmUnityPlugin.UnityAPI.mMetal->EndCurrentCommandEncoder();
            }
            else
            {
                unityMetalCommandEncoder = gImmUnityPlugin.UnityAPI.mMetal->CurrentCommandEncoder();
                unityMetalRenderPassDescriptor = gImmUnityPlugin.UnityAPI.mMetal->CurrentRenderPassDescriptor();
            }
            if ((!useUnityMetalPluginCommandBuffer && !unityMetalCommandBuffer) ||
                (!useUnityMetalOwnedEncoder && !useUnityMetalPluginCommandBuffer && !unityMetalCommandEncoder) ||
                (useUnityMetalOwnedEncoder && !unityMetalRenderPassDescriptor) ||
                (useUnityMetalPluginCommandBuffer && (!unityMetalRenderPassDescriptor || !unityMetalCommandQueue)))
            {
                iLog().Printf(LT_ERROR, L"Unity Metal render event did not provide the required command buffer, encoder, or render pass descriptor");
                std::fprintf(stderr, "IMM_UNITY_METAL_EVENT_NATIVE_RETURN missing-objects commandBuffer=%p commandEncoder=%p descriptor=%p queue=%p\n",
                    unityMetalCommandBuffer,
                    unityMetalCommandEncoder,
                    unityMetalRenderPassDescriptor,
                    unityMetalCommandQueue);
                std::fflush(stderr);
                return;
            }

            if (!deferUnityMetalFrameBegin && useUnityMetalPluginCommandBuffer &&
                !static_cast<piRendererMetal *>(renderer)->BeginExternalCommandQueueRenderPassFrame(unityMetalCommandQueue, unityMetalRenderPassDescriptor, viewportWidth, viewportHeight))
            {
                std::fprintf(stderr, "IMM_UNITY_METAL_EVENT_NATIVE_RETURN begin-plugin-command-buffer-failed\n");
                std::fflush(stderr);
                return;
            }
            if (!deferUnityMetalFrameBegin && useUnityMetalOwnedEncoder &&
                !static_cast<piRendererMetal *>(renderer)->BeginExternalRenderPassFrame(unityMetalCommandBuffer, unityMetalRenderPassDescriptor, viewportWidth, viewportHeight))
            {
                std::fprintf(stderr, "IMM_UNITY_METAL_EVENT_NATIVE_RETURN begin-owned-encoder-failed\n");
                std::fflush(stderr);
                return;
            }
            if (!deferUnityMetalFrameBegin && !useUnityMetalPluginCommandBuffer && !useUnityMetalOwnedEncoder &&
                !static_cast<piRendererMetal *>(renderer)->BeginExternalCommandEncoderFrame(unityMetalCommandBuffer, unityMetalCommandEncoder, unityMetalRenderPassDescriptor, viewportWidth, viewportHeight))
            {
                std::fprintf(stderr, "IMM_UNITY_METAL_EVENT_NATIVE_RETURN begin-current-encoder-failed\n");
                std::fflush(stderr);
                return;
            }
            unityMetalFrameBegun = !deferUnityMetalFrameBegin;
            if (sUnityMetalRenderBoundaryReportCount < 16)
            {
                iLog().Printf(
                    LT_MESSAGE,
                    deferUnityMetalFrameBegin ? L"[IMM_UNITY_METAL_FRAME_ORDER_20260802] defer begin camera=%d viewport=%dx%d" : L"[IMM_UNITY_METAL_FRAME_ORDER_20260802] begin camera=%d viewport=%dx%d",
                    cameraID,
                    viewportWidth,
                    viewportHeight);
            }
            if (!deferUnityMetalFrameBegin && iEnvFlagEnabled("IMM_UNITY_METAL_SKIP_DRAW"))
            {
                if (sUnityMetalRenderBoundaryReportCount < 16)
                {
                    iLog().Printf(LT_MESSAGE, L"Unity Metal render boundary: skip draw camera=%d", cameraID);
                }
                renderer->SwapBuffers();
                if (sUnityMetalRenderBoundaryReportCount < 16)
                {
                    iLog().Printf(LT_MESSAGE, L"Unity Metal render boundary: skip draw end camera=%d", cameraID);
                    ++sUnityMetalRenderBoundaryReportCount;
                }
                return;
            }
            oldVp[2] = static_cast<float>((viewportWidth > 0) ? viewportWidth : 1);
            oldVp[3] = static_cast<float>((viewportHeight > 0) ? viewportHeight : 1);
        }
    }
    else
#endif
    {
        renderer->GetViewports(&numVp, oldVp);
    }

#if defined(__ANDROID__) || defined(ANDROID)
	GLint glViewport[4] = { 0, 0, 0, 0 };
	glGetIntegerv(GL_VIEWPORT, glViewport);
	oldVp[0] = static_cast<float>(glViewport[0]);
	oldVp[1] = static_cast<float>(glViewport[1]);
	oldVp[2] = static_cast<float>(glViewport[2]);
	oldVp[3] = static_cast<float>(glViewport[3]);
#endif

	if (numVp < 1) return;

	const ivec2 res = ivec2(int(oldVp[2]), int(oldVp[3]));
	if (res.x <= 0 || res.y <= 0)
	{
#if defined(__ANDROID__) || defined(ANDROID)
		__android_log_print(ANDROID_LOG_WARN, "ImmUnityPlugin", "[IMMDBG_RENDER_20260211A] Skip render due to invalid viewport %dx%d", res.x, res.y);
#endif
#if defined(__APPLE__)
        if (isUnityMetal)
        {
            renderer->SwapBuffers();
        }
#endif
		return;
	}

#if defined(__ANDROID__) || defined(ANDROID)
	glDisable(GL_SCISSOR_TEST);
#endif

    const ImmShared::ImmEngineBridge::ViewportInfo viewport = iResolveCameraViewport(
        cameraID,
        oldVp[0], oldVp[1], oldVp[2], oldVp[3], oldVp[4], oldVp[5],
        true);
    const int eyeID = event_id & 1;

    const bool rendered = gImmUnityPlugin.mBridge.RenderCamera(cameraID, viewport, eyeID, true);

#if defined(__APPLE__)
    if (isUnityMetal && sUnityMetalRenderReportCount < 8)
    {
        const Player::PerformanceInfo &perf = iPlayer().GetPerformanceInfoForFrame();
        if (perf.numDrawCalls > 0 || sUnityMetalRenderReportCount == 0)
        {
            const ImmShared::ImmEngineBridge::CameraState *cameraState = gImmUnityPlugin.mBridge.GetCameraState(cameraID);
            const int stereoType = (cameraState != nullptr) ? cameraState->stereoType : 0;
            iLog().Printf(
                LT_MESSAGE,
                L"Unity Metal render: camera=%d stereo=%d viewport=%dx%d drawCalls=%d paintDrawCalls=%d pictureDrawCalls=%d picture360DrawCalls=%d triangles=%d",
                cameraID,
                stereoType,
                res.x,
                res.y,
                perf.numDrawCalls,
                perf.numPaintDrawCalls,
                perf.numPictureDrawCalls,
                perf.numPicture360DrawCalls,
                perf.numTriangles);
            std::fprintf(
                stderr,
                "IMM_UNITY_METAL_RENDER camera=%d stereo=%d viewport=%dx%d drawCalls=%d paintDrawCalls=%d pictureDrawCalls=%d picture360DrawCalls=%d triangles=%d\n",
                cameraID,
                stereoType,
                res.x,
                res.y,
                perf.numDrawCalls,
                perf.numPaintDrawCalls,
                perf.numPictureDrawCalls,
                perf.numPicture360DrawCalls,
                perf.numTriangles);
            ++sUnityMetalRenderReportCount;
        }
    }

    if (isUnityMetal)
    {
        if (sUnityMetalRenderBoundaryReportCount < 16)
        {
            iLog().Printf(LT_MESSAGE, L"Unity Metal render boundary: before-swap camera=%d", cameraID);
        }
        renderer->SwapBuffers();
        if (sUnityMetalRenderBoundaryReportCount < 16)
        {
            iLog().Printf(LT_MESSAGE, L"Unity Metal render boundary: end camera=%d rendered=%d begun=%d", cameraID, rendered ? 1 : 0, unityMetalFrameBegun ? 1 : 0);
            ++sUnityMetalRenderBoundaryReportCount;
        }
    }
#else
    (void)rendered;
#endif
}

// ----------------------------------------------------------------------------------------------------------------------------------------------------
// PLUGIN INTERFACE
// ----------------------------------------------------------------------------------------------------------------------------------------------------


extern "C" void	UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API UnityPluginLoad(IUnityInterfaces* unityInterfaces)
{
	gImmUnityPlugin.UnityAPI.mUnityInterfaces = unityInterfaces;
#if defined(IMM_UNITY_VULKAN)
    ImmUnityVulkanFeatures::Install(unityInterfaces->Get<IUnityGraphicsVulkanV2>());
#endif
	gImmUnityPlugin.UnityAPI.mGraphics = gImmUnityPlugin.UnityAPI.mUnityInterfaces->Get<IUnityGraphics>();
	gImmUnityPlugin.UnityAPI.mGraphics->RegisterDeviceEventCallback(iOnGraphicsDeviceEvent);

	// Run OnGraphicsDeviceEvent(initialize) manually on plugin load
	iOnGraphicsDeviceEvent(kUnityGfxDeviceEventInitialize);
}

extern "C" void UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API UnityPluginUnload()
{
	gImmUnityPlugin.UnityAPI.mGraphics->UnregisterDeviceEventCallback(iOnGraphicsDeviceEvent);
#if defined(IMM_UNITY_VULKAN)
    ImmUnityVulkanFeatures::Remove();
#endif
}

#if defined(WINDOWS) || defined(__APPLE__) || defined(IMM_UNITY_VULKAN)
static void UNITY_INTERFACE_API iOnRenderGraphEvent(int eventId, void* data)
{
    IMM_UNITY_NATIVE_LOCK();
    if ((eventId != ImmRenderGraphEventId && eventId != ImmRenderGraphShutdownEventId && eventId != ImmRenderGraphPreparationEventId) || !data) return;
    auto* packet = static_cast<ImmRenderGraphPacket*>(data);
    // Validate the ABI header before reading or writing any later fields.
    if (packet->version != ImmRenderGraphPacketVersion || packet->size != sizeof(*packet)) return;
    if (packet->completed.load(std::memory_order_acquire)) return;
    // Queue-access shutdown events cannot query or record render attachments.
    // Vulkan shutdown must use this event so unsubmitted host draws are flushed.
    const bool vulkan = gImmUnityPlugin.UnityAPI.mRenderer == kUnityGfxRendererVulkan;
    if ((!vulkan && eventId != ImmRenderGraphEventId) ||
        (eventId == ImmRenderGraphShutdownEventId && (!vulkan || packet->operation != 2)) ||
        (vulkan && packet->operation == 2 && eventId != ImmRenderGraphShutdownEventId) ||
        (vulkan && (packet->operation == 0 || packet->operation == 3) && eventId != ImmRenderGraphPreparationEventId))
    {
        packet->result = -2147024809; // E_INVALIDARG.
        packet->completed.store(1, std::memory_order_release);
        return;
    }
    int32_t result = -2147418113; // E_UNEXPECTED.
    bool acknowledge = true;
    if (eventId == ImmRenderGraphEventId && (packet->operation == 1 || packet->operation == 4))
        ++packet->nativeSceneEvents;
    try
    {
#if defined(IMM_UNITY_VULKAN)
        if (vulkan)
            result = ProcessImmVulkanRenderGraph(gImmUnityPlugin.mVulkanRenderGraph,
                gImmUnityPlugin.mBridge, *packet, eventId, acknowledge);
#endif
#if defined(WINDOWS)
        if (gImmUnityPlugin.UnityAPI.mRenderer == kUnityGfxRendererD3D12)
            result = ProcessImmRenderGraph(gImmUnityPlugin.mRenderGraph, gImmUnityPlugin.mBridge, *packet);
#elif defined(__APPLE__)
        if (gImmUnityPlugin.UnityAPI.mRenderer == kUnityGfxRendererMetal)
            result = ProcessImmMetalRenderGraph(gImmUnityPlugin.mMetalRenderGraph, gImmUnityPlugin.mBridge, *packet);
#endif
    }
    catch (const std::exception& error)
    {
        std::fprintf(stderr, "IMM_RENDER_GRAPH failed: %.512s\n", error.what());
#if defined(IMM_UNITY_VULKAN)
        if (vulkan)
        {
            // Preserve the renderer until the managed owner requests flushed shutdown.
            gImmUnityPlugin.mVulkanRenderGraph.preparationResult = -2147467259;
            acknowledge = eventId != ImmRenderGraphPreparationEventId || packet->operation != 1;
        }
#endif
#if defined(WINDOWS)
        if (!vulkan) ShutdownImmRenderGraph(gImmUnityPlugin.mRenderGraph, gImmUnityPlugin.mBridge);
#elif defined(__APPLE__)
        ShutdownImmMetalRenderGraph(gImmUnityPlugin.mMetalRenderGraph, gImmUnityPlugin.mBridge);
#endif
        result = -2147467259; // E_FAIL.
    }
    if (!acknowledge) return;
    packet->result = static_cast<int32_t>(result);
    packet->completed.store(1, std::memory_order_release);
}
#endif

extern "C" int UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API GetRenderGraphPacketResult(void* data, int32_t* result, uint64_t* gpuCompletion)
{
    if (!data || !result || !gpuCompletion) return -1;
    auto* packet = static_cast<ImmRenderGraphPacket*>(data);
    if (packet->version != ImmRenderGraphPacketVersion || packet->size != sizeof(*packet)) return -1;
    if (packet->completed.load(std::memory_order_acquire) == 0) return 0;
    *result = packet->result;
    *gpuCompletion = packet->gpuCompletion;
    return 1;
}

extern "C" int UNITY_INTERFACE_EXPORT GetNativeLogMessage(char * output, int capacity, int * severity)
{
    return gImmUnityPlugin.mBridge.ReadDiagnostic(output, capacity, severity);
}

extern "C" int UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API SetRenderGraphPaths(const char* logFile, const char* tmpFolder)
{
    IMM_UNITY_NATIVE_LOCK();
    if (!tmpFolder || !*tmpFolder || gImmUnityPlugin.mBridge.IsInitialized()) return 0;
    const char * logPath = logFile ? logFile : "";
#if defined(WINDOWS)
    gImmUnityPlugin.mRenderGraph.logFileName = logPath;
    gImmUnityPlugin.mRenderGraph.tmpFolderName = tmpFolder;
#endif
#if defined(IMM_UNITY_VULKAN)
    gImmUnityPlugin.mVulkanRenderGraph.logFileName = logPath;
    gImmUnityPlugin.mVulkanRenderGraph.tmpFolderName = tmpFolder;
#endif
#if defined(__APPLE__)
    gImmUnityPlugin.mMetalRenderGraph.logFileName = logPath;
    gImmUnityPlugin.mMetalRenderGraph.tmpFolderName = tmpFolder;
#endif
    return 1;
}

extern "C" int UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API GetRenderGraphPacketSize()
{
    return static_cast<int>(sizeof(ImmRenderGraphPacket));
}

extern "C" UnityRenderingEventAndData UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API GetRenderGraphEventFunc()
{
#if defined(IMM_UNITY_VULKAN)
    if (gImmUnityPlugin.UnityAPI.mRenderer == kUnityGfxRendererVulkan &&
        gImmUnityPlugin.UnityAPI.mVulkan && gImmUnityPlugin.mVulkanRenderGraph.eventsConfigured)
    {
        gImmUnityPlugin.mVulkanRenderGraph.unity = gImmUnityPlugin.UnityAPI.mVulkan;
        return iOnRenderGraphEvent;
    }
#endif
#if defined(WINDOWS)
    if (gImmUnityPlugin.UnityAPI.mRenderer == kUnityGfxRendererD3D12 && gImmUnityPlugin.mRenderGraph.unity != nullptr)
        return iOnRenderGraphEvent;
#endif
#if defined(__APPLE__)
    if (gImmUnityPlugin.UnityAPI.mRenderer == kUnityGfxRendererMetal && gImmUnityPlugin.UnityAPI.mMetalV2)
    {
        gImmUnityPlugin.mMetalRenderGraph.unity = gImmUnityPlugin.UnityAPI.mMetalV2;
        return iOnRenderGraphEvent;
    }
#endif
    return nullptr;
}

extern "C" UnityRenderingEvent UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API GetRenderEventFunc()
{
	return iOnRenderEvent;
}

extern "C" UnityRenderingEventAndData UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API GetRenderEventAndDataFunc()
{
#if defined(WINDOWS) || defined(__ANDROID__) || defined(ANDROID)
    return iOnRenderEventAndData;
#else
    return nullptr;
#endif
}

extern "C" int UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ConfigureVulkanRenderEvent(int eventID)
{
#if defined(IMM_UNITY_VULKAN)
    if (!gImmUnityPlugin.UnityAPI.mVulkan || gImmUnityPlugin.UnityAPI.mRenderer != kUnityGfxRendererVulkan)
    {
        return 0;
    }
    iConfigureUnityVulkanEvent(eventID, true);
    return 1;
#else
    (void)eventID;
    return 0;
#endif
}

extern "C" void UNITY_INTERFACE_EXPORT Debug()
{
    if (!gImmUnityPlugin.mBridge.IsInitialized())
        return;

	if(gImmUnityPlugin.mBridge.GetRenderer() == nullptr)
        gImmUnityPlugin.mBridge.GetLog()->Printf(LT_DEBUG, L"Renderer has not initialized");
    else
        gImmUnityPlugin.mBridge.GetLog()->Printf(LT_DEBUG, L"Renderer has initialized");

}

extern "C" int UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API IsReadyForDocumentLoad()
{
#if defined(__ANDROID__) || defined(ANDROID)
    return gImmUnityPlugin.mBridge.IsGraphicsInitialized() ? 1 : 0;
#else
    return gImmUnityPlugin.mBridge.IsInitialized() ? 1 : 0;
#endif
}

extern "C" void UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API SetVulkanDedicatedQueueAllowed(int allowed)
{
#if defined(__ANDROID__) || defined(ANDROID)
    sAllowDedicatedVulkanQueue = allowed != 0;
    __android_log_print(
        ANDROID_LOG_INFO,
        "ImmUnityPlugin",
        "[IMM_UNITY_VK_QUEUE_20260802] dedicatedQueueAllowed=%d",
        sAllowDedicatedVulkanQueue ? 1 : 0);
#else
    (void)allowed;
#endif
}

static mat4x4 iUnityToPilibs(const float *m)
{
	return mat4x4(m[0], m[4], m[ 8], m[12],
		          m[1], m[5], m[ 9], m[13],
		          m[2], m[6], m[10], m[14],
		          m[3], m[7], m[11], m[15]);
}

static trans3d iUnityToTrans3d(const float *m)
{
    return fromMatrix(f2d(iUnityToPilibs(m)) * mat4x4d::flipZ());
}


extern "C" void UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API GlobalWork(int enabled)
{
    gImmUnityPlugin.mBridge.GlobalWork(enabled == 1, 9000);
}

// Same as GlobalWork, with the per-call time budget the engine bridge hands to
// Player::GlobalWork. A negative budget would wrap into an unbounded slice once
// it reaches the uint32_t parameter, so it is clamped to 0.
extern "C" void UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API GlobalWorkEx(int enabled, int budgetMicroseconds)
{
    const int budget = budgetMicroseconds > 0 ? budgetMicroseconds : 0;
    gImmUnityPlugin.mBridge.GlobalWork(enabled == 1, budget);
}

extern "C" int UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API PrepareCamera(int cameraID)
{
    if (cameraID < 0 || cameraID > 255)
        return 0;

    IMM_UNITY_NATIVE_LOCK();
    return gImmUnityPlugin.mBridge.PrepareCamera(cameraID) ? 1 : 0;
}

extern "C" void UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API SetMatrices( int cameraID, int stereoType,
	                                                                    float *world2head, float *prjHead,
	                                                                    float *world2leye, float *prjLeft,
	                                                                    float *world2reye, float *prjRight )
{
	if (cameraID > 255)return;

    const mat4x4 head = (world2head != nullptr) ? iUnityToPilibs(world2head) : mat4x4();
    const mat4x4 left = (world2leye != nullptr) ? iUnityToPilibs(world2leye) : mat4x4();
    const mat4x4 right = (world2reye != nullptr) ? iUnityToPilibs(world2reye) : mat4x4();
    const mat4x4 headPrj = (prjHead != nullptr) ? iUnityToPilibs(prjHead) : mat4x4();
    const mat4x4 leftPrj = (prjLeft != nullptr) ? iUnityToPilibs(prjLeft) : mat4x4();
    const mat4x4 rightPrj = (prjRight != nullptr) ? iUnityToPilibs(prjRight) : mat4x4();

    gImmUnityPlugin.mBridge.SetCameraMatrices(cameraID,
                                              stereoType,
                                              (world2head != nullptr) ? &head : nullptr,
                                              (prjHead != nullptr) ? &headPrj : nullptr,
                                              (world2leye != nullptr) ? &left : nullptr,
                                              (prjLeft != nullptr) ? &leftPrj : nullptr,
                                              (world2reye != nullptr) ? &right : nullptr,
	                                              (prjRight != nullptr) ? &rightPrj : nullptr);
}

extern "C" void UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API SetCameraViewport(int cameraID, int width, int height)
{
    if (cameraID < 0 || cameraID > 255) return;
#if defined(__APPLE__)
    IMM_UNITY_NATIVE_LOCK();
    gImmUnityPlugin.mMetalCameraViewport[cameraID].mViewportWidth = width;
    gImmUnityPlugin.mMetalCameraViewport[cameraID].mViewportHeight = height;
#endif
}

// Full viewport control: origin, sub-rect size, depth range and whether the
// viewport should be forced onto the renderer. width/height <= 0 keep the size
// the render path would have used on its own; the Vulkan render-buffer paths
// always keep the bound buffer's size (see iResolveCameraViewport).
extern "C" void UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API SetCameraViewportEx(
    int cameraID,
    float x,
    float y,
    int width,
    int height,
    float minDepth,
    float maxDepth,
    int forceViewport)
{
    if (cameraID < 0 || cameraID > 255) return;

    IMM_UNITY_NATIVE_LOCK();
    auto &override = gImmUnityPlugin.mCameraViewport[cameraID];
    override.mX = x;
    override.mY = y;
    override.mWidth = width;
    override.mHeight = height;
    override.mMinDepth = minDepth;
    override.mMaxDepth = maxDepth;
    override.mSet = true;
#if defined(__APPLE__)
    // Keep the Metal encoder size in sync when an explicit size was requested;
    // this mirrors what the legacy SetCameraViewport does.
    if (width > 0)
        gImmUnityPlugin.mMetalCameraViewport[cameraID].mViewportWidth = width;
    if (height > 0)
        gImmUnityPlugin.mMetalCameraViewport[cameraID].mViewportHeight = height;
#endif
}

extern "C" void UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ClearCameraViewport(int cameraID)
{
    if (cameraID < 0 || cameraID > 255) return;

    IMM_UNITY_NATIVE_LOCK();
    gImmUnityPlugin.mCameraViewport[cameraID] = {};
#if defined(__APPLE__)
    gImmUnityPlugin.mMetalCameraViewport[cameraID].mViewportWidth = 0;
    gImmUnityPlugin.mMetalCameraViewport[cameraID].mViewportHeight = 0;
#endif
}

extern "C" void UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API SetVulkanCameraEyeRenderBuffers(int cameraID, int eye, void *colorRenderBuffer, void *depthRenderBuffer, int width, int height, int samples, int depthForSampling)
{
    if (cameraID < 0 || cameraID > 255 || eye < 0 || eye > 1) return;
#if defined(IMM_UNITY_VULKAN)
    IMM_UNITY_NATIVE_LOCK();
    auto &target = gImmUnityPlugin.UnityAPI.mVulkanCameraTarget[cameraID][eye];
    target.color = static_cast<UnityRenderBuffer>(colorRenderBuffer);
    target.depth = static_cast<UnityRenderBuffer>(depthRenderBuffer);
    target.width = width;
    target.height = height;
    target.samples = samples > 0 ? samples : 1;
    target.depthForSampling = depthForSampling != 0;
#else
    (void)colorRenderBuffer;
    (void)depthRenderBuffer;
    (void)width;
    (void)height;
    (void)samples;
    (void)depthForSampling;
#endif
}

extern "C" void UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API SetVulkanCameraRenderBuffers(int cameraID, void *colorRenderBuffer, void *depthRenderBuffer, int width, int height, int samples)
{
    SetVulkanCameraEyeRenderBuffers(cameraID, 0, colorRenderBuffer, depthRenderBuffer, width, height, samples, 0);
    SetVulkanCameraEyeRenderBuffers(cameraID, 1, colorRenderBuffer, depthRenderBuffer, width, height, samples, 0);
}

extern "C" int UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API Init( int colorSpace, // 0=linear 1=gamma
	                                        int antialiasing, // 8
											char *logFileName,
											char *tmpFolferName)
{
#if defined(WINDOWS)
    if (gImmUnityPlugin.UnityAPI.mRenderer == kUnityGfxRendererD3D12)
    {
        std::fprintf(stderr, "IMM_DX12_PHASE1 Init rejected: D3D12 scene rendering is not implemented; refusing the incompatible D3D11 renderer.\n");
        std::fflush(stderr);
        return -1;
    }
#endif
    ImmShared::ImmEngineBridge::InitConfig config = {};
    config.colorSpace = colorSpace;
    config.antialiasing = antialiasing;
    config.logFileName = logFileName;
    config.captureWarnings = true;
    config.tmpFolderName = tmpFolferName;

#if defined(__ANDROID__) || defined(ANDROID)
    if (gImmUnityPlugin.UnityAPI.mRenderer == kUnityGfxRendererVulkan &&
        gImmUnityPlugin.UnityAPI.mVulkan != nullptr &&
        gImmUnityPlugin.UnityAPI.mVulkanInstance.device != nullptr &&
        gImmUnityPlugin.UnityAPI.mVulkanInstance.graphicsQueue != nullptr)
    {
        // Quest Vulkan: hand IMM Unity's Vulkan device so it renders into the
        // same device/queue as an external device (mirrors the desktop path).
        // Renderer creation stays deferred to the render thread (Android).
        static piVulkanExternalDevice unityVulkanDevice = {};
        unityVulkanDevice.instance = gImmUnityPlugin.UnityAPI.mVulkanInstance.instance;
        unityVulkanDevice.physicalDevice = gImmUnityPlugin.UnityAPI.mVulkanInstance.physicalDevice;
        unityVulkanDevice.device = gImmUnityPlugin.UnityAPI.mVulkanInstance.device;
        unityVulkanDevice.graphicsQueue = gImmUnityPlugin.UnityAPI.mVulkanInstance.graphicsQueue;
        unityVulkanDevice.graphicsQueueFamilyIndex = gImmUnityPlugin.UnityAPI.mVulkanInstance.queueFamilyIndex;
        unityVulkanDevice.allowDedicatedQueue = sAllowDedicatedVulkanQueue;
        unityVulkanDevice.externalDepthReverseZ = true;
        config.rendererApi = piRenderer::API::Vulkan;
        config.graphicsDevice = &unityVulkanDevice;
        __android_log_print(ANDROID_LOG_INFO, "ImmUnityPlugin", "Configuring IMM for Unity Vulkan external device (Quest)");
    }
    else
    {
        config.rendererApi = piRenderer::API::GLES;
    }
    config.initializeRendererOnInit = false;
    config.initializeDisplay = 1;
#elif defined(WINDOWS)
    if (gImmUnityPlugin.UnityAPI.mRenderer == kUnityGfxRendererVulkan)
    {
        if (!gImmUnityPlugin.UnityAPI.mVulkan ||
            !gImmUnityPlugin.UnityAPI.mVulkanInstance.instance ||
            !gImmUnityPlugin.UnityAPI.mVulkanInstance.physicalDevice ||
            !gImmUnityPlugin.UnityAPI.mVulkanInstance.device ||
            !gImmUnityPlugin.UnityAPI.mVulkanInstance.graphicsQueue)
        {
            std::fprintf(stderr, "Unity Vulkan interface is unavailable in ImmUnityPlugin.\n");
            std::fflush(stderr);
            return -1;
        }
        static piVulkanExternalDevice unityVulkanDevice = {};
        unityVulkanDevice.instance = gImmUnityPlugin.UnityAPI.mVulkanInstance.instance;
        unityVulkanDevice.physicalDevice = gImmUnityPlugin.UnityAPI.mVulkanInstance.physicalDevice;
        unityVulkanDevice.device = gImmUnityPlugin.UnityAPI.mVulkanInstance.device;
        unityVulkanDevice.graphicsQueue = gImmUnityPlugin.UnityAPI.mVulkanInstance.graphicsQueue;
        unityVulkanDevice.graphicsQueueFamilyIndex = gImmUnityPlugin.UnityAPI.mVulkanInstance.queueFamilyIndex;
        unityVulkanDevice.allowDedicatedQueue = false;
        unityVulkanDevice.externalDepthReverseZ = true;
        config.rendererApi = piRenderer::API::Vulkan;
        config.graphicsDevice = &unityVulkanDevice;
        config.initializeRendererOnInit = true;
        config.initializeFullscreen = false;
    }
    else
    {
        config.rendererApi = (gImmUnityPlugin.UnityAPI.mDevice == nullptr) ? piRenderer::API::GL : piRenderer::API::DX;
        config.graphicsDevice = gImmUnityPlugin.UnityAPI.mDevice;
        config.initializeRendererOnInit = true;
        config.initializeFullscreen = true;
    }
#else
    UnityGfxRenderer gfx = gImmUnityPlugin.UnityAPI.mGraphics->GetRenderer();
    if (gfx == kUnityGfxRendererMetal)
    {
        if (!gImmUnityPlugin.UnityAPI.mMetal || !gImmUnityPlugin.UnityAPI.mDevice)
        {
            std::fprintf(stderr, "Unity Metal interface or device is unavailable.\n");
            std::fflush(stderr);
            return -1;
        }
        config.rendererApi = piRenderer::API::Metal;
        config.graphicsDevice = gImmUnityPlugin.UnityAPI.mDevice;
        config.metalUnityProjectionAdjusted = true;
        config.reverseDepthBuffer = true;
        // Unity supplies a render-target-adjusted Metal projection. Its Y
        // reflection reverses window-space winding relative to standalone
        // Metal, so Unity Metal must classify clockwise faces as front-facing.
        config.overrideFrontIsCCW = true;
        config.frontIsCCW = false;
        std::fprintf(
            stderr,
            "[IMM_UNITY_METAL_CONFIG_20260802] projectionAdjusted=1 reverseDepth=1 frontIsCCW=0\n");
        std::fflush(stderr);
    }
    else if (gfx == kUnityGfxRendererOpenGLCore)
    {
        config.rendererApi = piRenderer::API::GL;
    }
    else
    {
        std::fprintf(stderr, "Unsupported renderer on Apple platform. Expected Metal or OpenGLCore.\n");
        std::fflush(stderr);
        return -1;
    }
    config.initializeRendererOnInit = true;
#endif

    if (!gImmUnityPlugin.mBridge.Init(config))
        return -1;

#if defined(__ANDROID__) || defined(ANDROID)
    sAndroidDeferredInit.colorSpace = colorSpace;
    sAndroidDeferredInit.antialiasing = antialiasing;
    sAndroidDeferredInit.needsInit = true;
    sAndroidDeferredInit.isInitialized = false;
    __android_log_print(ANDROID_LOG_INFO, "ImmUnityPlugin", "Init complete - renderer init deferred to render thread");
#endif
    return 0;
}

extern "C" void UNITY_INTERFACE_EXPORT End(void)
{
    IMM_UNITY_NATIVE_LOCK();
#if defined(WINDOWS)
    if (gImmUnityPlugin.mRenderGraph.ready)
    {
        std::fprintf(stderr, "IMM_RENDER_GRAPH End requires the render-thread shutdown event.\n");
        return;
    }
#endif
#if defined(__APPLE__)
    if (gImmUnityPlugin.mMetalRenderGraph.ready)
    {
        std::fprintf(stderr, "IMM_RENDER_GRAPH End requires the render-thread shutdown event.\n");
        return;
    }
#endif
    gImmUnityPlugin.mBridge.Shutdown();
}

static int iLoadFromFile(const char *fileName, const ImmPlayer::LoadOptions & options)
{
    if (fileName == nullptr || fileName[0] == '\0')
    {
        iLog().Printf(LT_ERROR, L"[IMM_LOAD_PATH] filename is null or empty");
        return -1;
    }

#if defined(__ANDROID__) || defined(ANDROID)
    // Both deferred legacy initialization and RenderGraph must finish graphics
    // and player initialization before loading. Check the bridge itself: the
    // legacy deferred-init flag is not set by a RenderGraph session.
    if (!gImmUnityPlugin.mBridge.IsGraphicsInitialized())
    {
        __android_log_print(ANDROID_LOG_ERROR, "ImmUnityPlugin", "LoadFromFile blocked until Android deferred renderer init completes");
        iLog().Printf(LT_ERROR, L"LoadFromFile blocked until Android deferred renderer init completes");
        return -1;
    }
#endif

    try
    {
        std::wstring path;
        if (!ImmUnity::DecodeUtf8(fileName, std::strlen(fileName), path))
        {
            iLog().Printf(LT_ERROR, L"[IMM_LOAD_PATH] filename is not valid UTF-8");
            return -1;
        }
        iLog().Printf(LT_DEBUG, L"[IMM_LOAD_PATH] loading UTF-8 filename=\"%ls\"", path.c_str());
        int result = iPlayer().Load(path.c_str(), options);
        if (result < 0)
        {
            iLog().Printf(LT_ERROR, L"[IMM_LOAD_PATH] Player.Load rejected code=%d filename=\"%ls\"", result, path.c_str());
        }
        else
        {
            iLog().Printf(LT_MESSAGE, L"[IMM_LOAD_PATH] queued docId=%d filename=\"%ls\"", result, path.c_str());
        }
        return result;
    }
    catch (...)
    {
        iLog().Printf(LT_ERROR, L"[IMM_LOAD_PATH] exception while decoding or queueing filename");
        return -1;
    }
}

extern "C" int UNITY_INTERFACE_EXPORT LoadFromFile(const char *fileName)
{
    return iLoadFromFile(fileName, {});
}

extern "C" int UNITY_INTERFACE_EXPORT LoadFromFileWithOptions(const char *fileName, int initiallyHidden, int suppress360Backdrops)
{
    return iLoadFromFile(fileName, {initiallyHidden != 0, suppress360Backdrops != 0});
}

static int iLoadFromMemory(char *fileName, int size, void* data, const ImmPlayer::LoadOptions & options)
{
#if defined(__ANDROID__) || defined(ANDROID)
    // See LoadFromFile. Memory-backed loads still enter Player::Load and need
    // graphics and player initialization to have completed first.
    if (!gImmUnityPlugin.mBridge.IsGraphicsInitialized())
    {
        __android_log_print(ANDROID_LOG_ERROR, "ImmUnityPlugin", "LoadFromMemory blocked until Android deferred renderer init completes");
        iLog().Printf(LT_ERROR, L"LoadFromMemory blocked until Android deferred renderer init completes");
        return -1;
    }
#endif

    if (!data || size == 0)
    {
        iLog().Printf(LT_DEBUG, L"loading from memory...\nfile name is %s\nsize is %d", pistr2ws(fileName), size);
        iLog().Printf(LT_DEBUG, L"Data is empty");
        return -1;

    }
    iLog().Printf(LT_DEBUG, L"loading from memory...\nfile name is %s\nsize is %d", pistr2ws(fileName), size);

    return iPlayer().Load(
        static_cast<const uint8_t*>(data),
        static_cast<uint64_t>(size),
        pistr2ws(fileName), options);
}

// Keep the original load ABI and its defaults intact. Non-default modes require these exports.
extern "C" int UNITY_INTERFACE_EXPORT LoadFromFileWithModelPlayback(const char *fileName, int initiallyHidden,
    int suppress360Backdrops, int models)
{
    if (models < 0 || models > static_cast<int>(ImmPlayer::ModelPlayback::Authored)) return -1;
    return iLoadFromFile(fileName, {initiallyHidden != 0, suppress360Backdrops != 0, false,
        static_cast<ImmPlayer::ModelPlayback>(models)});
}

extern "C" int UNITY_INTERFACE_EXPORT LoadFromMemoryWithModelPlayback(char *fileName, int size, void *data,
    int initiallyHidden, int suppress360Backdrops, int models)
{
    if (models < 0 || models > static_cast<int>(ImmPlayer::ModelPlayback::Authored)) return -1;
    return iLoadFromMemory(fileName, size, data, {initiallyHidden != 0, suppress360Backdrops != 0, false,
        static_cast<ImmPlayer::ModelPlayback>(models)});
}

extern "C" int UNITY_INTERFACE_EXPORT LoadFromMemory(char *fileName, int size, void* data)
{
    return iLoadFromMemory(fileName, size, data, {});
}

extern "C" int UNITY_INTERFACE_EXPORT LoadFromMemoryWithOptions(char *fileName, int size, void* data, int initiallyHidden, int suppress360Backdrops)
{
    return iLoadFromMemory(fileName, size, data, {initiallyHidden != 0, suppress360Backdrops != 0});
}

extern "C" int UNITY_INTERFACE_EXPORT LoadEditableFromFile(const char *fileName, int initiallyHidden, int suppress360Backdrops)
{
    return iLoadFromFile(fileName, {initiallyHidden != 0, suppress360Backdrops != 0, true});
}

extern "C" int UNITY_INTERFACE_EXPORT LoadEditableFromMemory(char *fileName, int size, void *data,
    int initiallyHidden, int suppress360Backdrops)
{
    return iLoadFromMemory(fileName, size, data, {initiallyHidden != 0, suppress360Backdrops != 0, true});
}

extern "C" bool UNITY_INTERFACE_EXPORT IsDocumentActive(int id)
{
    return iPlayer().IsDocumentActive(id);
}

extern "C" void UNITY_INTERFACE_EXPORT Unload(int id)
{
	iPlayer().Unload(id);
}

extern "C" void UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API SetDocumentToWorld(int id, float *doc2world)
{
	iPlayer().SetDocumentToWorld(id, fromMatrix(f2d(iUnityToPilibs(doc2world)) * mat4x4d::flipZ()));
}

extern "C" bool UNITY_INTERFACE_EXPORT SetLayerVisible(int docId, int layerId, int visible)
{
    return iPlayer().SetLayerVisible(docId, layerId, visible != 0);
}

extern "C" bool UNITY_INTERFACE_EXPORT ClearLayerVisibilityOverride(int docId, int layerId)
{
    return iPlayer().ClearLayerVisibilityOverride(docId, layerId);
}

extern "C" bool UNITY_INTERFACE_EXPORT ClearLayerOpacityOverride(int docId, int layerId)
{
    return iPlayer().ClearLayerOpacityOverride(docId, layerId);
}

extern "C" bool UNITY_INTERFACE_EXPORT SetLayerOpacity(int docId, int layerId, float opacity)
{
    return iPlayer().SetLayerOpacity(docId, layerId, opacity);
}

extern "C" bool UNITY_INTERFACE_EXPORT SetLayerTransform(int docId, int layerId, float *layerToWorld)
{
    return iPlayer().SetLayerTransform(docId, layerId, iUnityToTrans3d(layerToWorld));
}

extern "C" bool UNITY_INTERFACE_EXPORT ClearLayerTransformOverride(int docId, int layerId)
{
    return iPlayer().ClearLayerTransformOverride(docId, layerId);
}

// Public managed diagnostics are eleven 32-bit scalars. Never expose the larger
// internal Player snapshot (which also owns canonical data and double transforms).
struct SerializedLayerDiagnostics
{
    int32_t hasVisibilityKeys;
    int32_t hasOpacityKeys;
    int32_t isVisible;
    float opacity;
    int32_t isWorldVisible;
    float worldOpacity;
    int32_t parentId;
    int32_t visibilityOverrideEnabled;
    int32_t visibilityOverrideValue;
    int32_t hasTransformKeys;
    int32_t transformOverrideEnabled;
};
static_assert(sizeof(SerializedLayerDiagnostics) == 44, "Managed layer diagnostics layout changed");
static_assert(offsetof(SerializedLayerDiagnostics, opacity) == 12, "Managed diagnostics opacity offset changed");
static_assert(offsetof(SerializedLayerDiagnostics, worldOpacity) == 20, "Managed diagnostics world opacity offset changed");
static_assert(offsetof(SerializedLayerDiagnostics, transformOverrideEnabled) == 40, "Managed diagnostics tail offset changed");

extern "C" bool UNITY_INTERFACE_EXPORT SamplePicture2D(int docId, int layerId, float x, float y, uint32_t *rgba)
{
    return rgba && iPlayer().SamplePicture2D(docId, layerId, x, y, *rgba);
}

extern "C" bool UNITY_INTERFACE_EXPORT GetLayerDiagnostics(int docId, int layerId, SerializedLayerDiagnostics *outDiag)
{
    if (outDiag == nullptr)
        return false;
    Player::LayerDiagnostics value;
    if (!iPlayer().GetLayerDiagnostics(docId, layerId, value)) return false;
    *outDiag = { value.hasVisibilityKeys, value.hasOpacityKeys, value.isVisible,
        value.opacity, value.isWorldVisible, value.worldOpacity, value.parentId,
        value.visibilityOverrideEnabled, value.visibilityOverrideValue,
        value.hasTransformKeys, value.transformOverrideEnabled };
    return true;
}

//----------------------------------------------------------------------------
// Live document editing.
// Additive: nothing here runs unless a document is attached for editing, and
// attaching changes no behaviour of the ordinary load and playback paths.
//----------------------------------------------------------------------------

static int32_t iRequireAttachedAuthoringDocument(int32_t docId)
{
    bool attached = false;
    if (!iPlayer().GetEditingState(docId, attached))
        return IMM_AUTHORING_NOT_FOUND;
    return attached ? IMM_AUTHORING_OK : IMM_AUTHORING_INVALID_STATE;
}


extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_LoadPaintV1(
    uint32_t rate, uint32_t repeatCount, uint32_t drawingCount, uint32_t frameCount,
    const uint32_t *frames, float red, float green, float blue)
{
    if (!frames || !frameCount || frameCount > IMM_AUTHORING_MAX_FRAMES_PER_SEQUENCE ||
        !drawingCount || drawingCount > IMM_AUTHORING_MAX_FRAMES_PER_SEQUENCE ||
        !rate || 12600 % rate || repeatCount > INT32_MAX ||
        !std::isfinite(red) || !std::isfinite(green) || !std::isfinite(blue))
        return IMM_AUTHORING_INVALID_ARGUMENT;
    for (uint32_t i = 0; i < frameCount; ++i)
        if (frames[i] >= drawingCount) return IMM_AUTHORING_INVALID_ARGUMENT;
    if (!gImmUnityPlugin.mBridge.IsGraphicsInitialized()) return IMM_AUTHORING_INVALID_STATE;
    try
    {
        auto layout = std::make_unique<ImmPlayer::Document::PaintLayout>();
        layout->frameRate = rate;
        layout->background = ImmCore::vec3(red, green, blue);
        layout->nodes.resize(2);
        auto &root = layout->nodes[0];
        root.name = L"Root";
        root.timeline = true;
        root.duration = piTick(static_cast<int64_t>(frameCount) * (12600 / rate));
        auto &paint = layout->nodes[1];
        paint.name = L"Paint";
        paint.type = ImmImporter::Layer::Type::Paint;
        paint.parent = 0;
        paint.paintRepeats = repeatCount;
        paint.drawingCount = drawingCount;
        paint.frames.assign(frames, frames + frameCount);
        return iPlayer().LoadPaint(std::move(layout));
    }
    catch (const std::bad_alloc &) { return IMM_AUTHORING_OUT_OF_MEMORY; }
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_ProjectVersion(void)
{
    return 3; // Also supports adopting retained IMM geometry for project editing.
}

static bool iProjectImage(const ImmCore::piImage &image, std::vector<uint8_t> &png)
{
    struct Storage
    {
        ImmCore::piTArray<uint8_t> data;
        ~Storage() { if (data.IsInitialized()) data.End(); }
    } storage;
    if (!storage.data.Init(4096, false)) return false;
    ImmCore::piOStreamArray stream(&storage.data);
    if (!image.WriteToStream(stream, 0, L"png") || !stream.Tell()) return false;
    const auto *start = storage.data.GetAddress(0);
    png.assign(start, start + stream.Tell());
    return true;
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_LoadProjectV1(void *sequenceHandle)
{
    return ImmAuthoring_LoadProjectV2(sequenceHandle, nullptr, 0);
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_CaptureModelV1(
    int32_t docId, int32_t layerId, uint64_t revision, const uint8_t **bytes, uint64_t *size, uint32_t *flags)
{
    if (!bytes || !size || !flags || layerId < 0) return IMM_AUTHORING_INVALID_ARGUMENT;
    *bytes = nullptr; *size = 0; *flags = 0;
    const int state = iRequireAttachedAuthoringDocument(docId);
    if (state != IMM_AUTHORING_OK) return state;
    return iPlayer().CaptureModel(docId, layerId, revision, bytes, size, flags);
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_LoadProjectV2(
    void *sequenceHandle, const ImmAuthoringProjectModel *models, uint32_t modelCount)
{
    if (!sequenceHandle || (modelCount && !models)) return IMM_AUTHORING_INVALID_ARGUMENT;
    if (!gImmUnityPlugin.mBridge.IsGraphicsInitialized()) return IMM_AUTHORING_INVALID_STATE;
    try
    {
        using From = ImmExporter::Layer;
        using To = ImmImporter::Layer;
        auto *sequence = static_cast<ImmExporter::Sequence *>(sequenceHandle);
        auto layout = std::make_unique<ImmPlayer::Document::PaintLayout>();
        layout->frameRate = sequence->GetFrameRate();
        layout->background = sequence->GetBackgroundColor();
        const auto count = sequence->GetNumLayers();
        if (!count || count > INT32_MAX) return IMM_AUTHORING_INVALID_ARGUMENT;
        layout->nodes.resize(static_cast<size_t>(count));
        for (uint32_t i = 0; i < count; ++i)
        {
            auto *layer = sequence->GetLayer(i);
            if (!layer || layer->GetID() != i) return IMM_AUTHORING_INVALID_ARGUMENT;
            auto &node = layout->nodes[i];
            if (layer->GetParent()) node.parent = layer->GetParent()->GetID();
            node.name = layer->GetName().GetS();
            node.visible = layer->GetVisible();
            node.opacity = layer->GetOpacity();
            node.transform = layer->GetTransform();
            node.pivot = layer->GetPivot();
            node.timeline = layer->GetIsTimeline();
            node.duration = layer->GetDuration();
            node.repeats = layer->GetMaxRepeatCount();
            if (layer->GetType() == From::Type::Paint)
            {
                node.type = To::Type::Paint;
                const auto *paint = static_cast<const ImmExporter::LayerPaint *>(layer->GetImplementation());
                if (!paint || !paint->GetNumFrames() || !paint->GetNumDrawings() ||
                    paint->GetNumFrames() > IMM_AUTHORING_MAX_FRAMES_PER_SEQUENCE ||
                    paint->GetNumDrawings() > IMM_AUTHORING_MAX_FRAMES_PER_SEQUENCE)
                    return IMM_AUTHORING_INVALID_ARGUMENT;
                node.drawingCount = paint->GetNumDrawings();
                node.paintRepeats = paint->GetMaxRepeatCount();
                node.frames.assign(paint->GetFramesData(), paint->GetFramesData() + paint->GetNumFrames());
            }
            else if (layer->GetType() == From::Type::Sound)
            {
                using Sound = ImmExporter::LayerSound;
                auto *sound = static_cast<Sound *>(layer->GetImplementation());
                auto *wave = sound ? sound->GetSound() : nullptr;
                if (!wave || !wave->mData || wave->mRate <= 0 || wave->mBits != 16 ||
                    (wave->mNumChannels != 1 && wave->mNumChannels != 2)) return IMM_AUTHORING_UNSUPPORTED;
                node.type = To::Type::Sound;
                node.audio = std::make_shared<ImmPlayer::Document::PaintLayout::Node::Audio>();
                auto &audio = *node.audio;
                if (!audio.source.wave.InitCopy(wave)) return IMM_AUTHORING_OUT_OF_MEMORY;
                audio.source.duration = float(double(wave->mNumSamples) / wave->mRate);
                audio.gain = sound->GetGain();
                audio.loop = sound->GetLooping();
                audio.play = sound->GetInitialPlaying();
                auto &spatial = audio.spatial;
                spatial.type = int(sound->GetType());
                Sound::AttenuationParameters attenuation{};
                sound->GetAttenuation(&attenuation);
                spatial.attenuation = int(attenuation.mType);
                spatial.nearDistance = attenuation.mMin;
                spatial.farDistance = attenuation.mMax;
                Sound::ModifierParameters modifier{};
                sound->GetModifier(&modifier);
                spatial.modifier = int(modifier.mType);
                if (modifier.mType == Sound::ModifierType::DirectionalCone)
                {
                    const auto &cone = modifier.mParams.mDirectionalCone;
                    spatial.angleX = cone.mAngleIn;
                    spatial.band = cone.mAngleBand;
                    spatial.outside = cone.mAttenOut;
                }
                else if (modifier.mType != Sound::ModifierType::None) return IMM_AUTHORING_UNSUPPORTED;
            }
            else if (layer->GetType() == From::Type::Picture)
            {
                auto *picture = static_cast<ImmExporter::LayerPicture *>(layer->GetImplementation());
                if (!picture || !picture->GetImage()) return IMM_AUTHORING_INVALID_ARGUMENT;
                node.type = To::Type::Picture;
                node.pictureProjection = static_cast<int>(picture->GetType());
                node.viewerLocked = picture->GetIsViewerLocked();
                auto png = std::make_shared<std::vector<uint8_t>>();
                if (!iProjectImage(*picture->GetImage(), *png)) return IMM_AUTHORING_VALIDATION_FAILED;
                node.picture = std::move(png);
            }
            else if (layer->GetType() == From::Type::SpawnArea)
            {
                const auto *spawn = static_cast<const ImmExporter::LayerSpawnArea *>(layer->GetImplementation());
                if (!spawn) return IMM_AUTHORING_INVALID_ARGUMENT;
                node.type = To::Type::SpawnArea;
                node.viewpoint = std::make_shared<ImmPlayer::Document::PaintLayout::Node::Viewpoint>();
                auto &view = *node.viewpoint;
                view.initial = sequence->GetInitialSpawnArea() == layer;
                view.tracking = static_cast<ImmImporter::LayerSpawnArea::TrackingLevel>(spawn->GetTracking());
                const auto &v = spawn->GetVolume();
                view.volume.mType = static_cast<ImmImporter::LayerSpawnArea::Volume::Type>(v.mType);
                if (v.mType == ImmExporter::LayerSpawnArea::Volume::Type::Sphere)
                    view.volume.mShape.mSphere = v.mShape.mSphere;
                else view.volume.mShape.mBox = v.mShape.mBox;
                view.volume.mAllowTranslationX = v.mAllowTranslationX;
                view.volume.mAllowTranslationY = v.mAllowTranslationY;
                view.volume.mAllowTranslationZ = v.mAllowTranslationZ;
                if (const auto *image = spawn->GetScreenshot())
                {
                    auto preview = std::make_shared<ImmImporter::LayerSpawnArea::Thumbnail>();
                    if (!preview->pixels.InitCopy(image) || !iProjectImage(*image, preview->png))
                        return IMM_AUTHORING_VALIDATION_FAILED;
                    view.preview = std::move(preview);
                }
                else if (!spawn->GetEncodedAsset().empty()) return IMM_AUTHORING_UNSUPPORTED;
            }
            else if (layer->GetType() != From::Type::Group) return IMM_AUTHORING_UNSUPPORTED;
            static_assert(int(From::AnimProperty::MAX) == int(To::AnimProperty::MAX), "Animation channel mismatch");
            for (uint32_t channel = 0; channel < uint32_t(From::AnimProperty::MAX); ++channel)
            {
                const auto property = static_cast<From::AnimProperty>(channel);
                const uint32_t keys = layer->GetNumAnimKeys(property);
                for (uint32_t k = 0; k < keys; ++k)
                {
                    const auto &key = *layer->GetAnimKey(property, k);
                    const auto &v = key.mValue;
                    To::AnimValue value{v.mBool, v.mInt, v.mFloat, v.mDouble, v.mTransform};
                    node.keys.push_back({static_cast<To::AnimProperty>(channel),
                        {key.mTime, value, static_cast<To::InterpolationType>(key.mInterpolation)}});
                }
            }
        }
        if (modelCount > count) return IMM_AUTHORING_INVALID_ARGUMENT;
        for (uint32_t i = 0; i < modelCount; ++i)
        {
            const auto &input = models[i];
            if (!input.layer || input.layer >= count || input.flags > 3 || !input.size ||
                input.size > 256ull * 1024 * 1024 || !ImmCore::piMeshValidateSerialized(input.data, input.size))
                return IMM_AUTHORING_INVALID_ARGUMENT;
            auto &node = layout->nodes[input.layer];
            if (node.type != To::Type::Group) return IMM_AUTHORING_INVALID_ARGUMENT;
            node.type = To::Type::Model;
            node.modelFlags = input.flags;
            node.model = std::make_shared<ImmImporter::LayerModel::Replacement>();
            node.model->version = 0;
            auto &mesh = node.model->mesh;
            mesh.mVertexData = {};
            mesh.mFaceData = {};
            ImmCore::piTArray<uint8_t> data;
            if (!data.Init(input.size, false)) return IMM_AUTHORING_OUT_OF_MEMORY;
            memcpy(data.GetAddress(0), input.data, input.size);
            const bool ok = mesh.ReadFromMemory(&data);
            data.End();
            if (!ok) return IMM_AUTHORING_INVALID_ARGUMENT;
        }
        if (modelCount)
            for (const auto &node : layout->nodes)
                if (node.parent < count && layout->nodes[node.parent].model) return IMM_AUTHORING_INVALID_ARGUMENT;
        return iPlayer().LoadPaint(std::move(layout));
    }
    catch (const std::bad_alloc &) { return IMM_AUTHORING_OUT_OF_MEMORY; }
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_AdoptProjectPaintV1(
    int32_t docId, uint32_t *frameRate)
{
    if (!frameRate) return IMM_AUTHORING_INVALID_ARGUMENT;
    const int attached = iRequireAttachedAuthoringDocument(docId);
    return attached ? attached : iPlayer().AdoptProjectPaint(docId, frameRate);
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_Attach(int32_t docId)
{
    bool attached = false;
    if (!iPlayer().GetEditingState(docId, attached))
        return IMM_AUTHORING_NOT_FOUND;
    if (attached)
        return IMM_AUTHORING_OK;
    return iPlayer().AttachEditing(docId) ? IMM_AUTHORING_OK : IMM_AUTHORING_INVALID_STATE;
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_IsAttached(int32_t docId, int32_t *attachedOut)
{
    if (attachedOut == nullptr)
        return IMM_AUTHORING_INVALID_ARGUMENT;
    bool editing = false;
    if (!iPlayer().GetEditingState(docId, editing))
        return IMM_AUTHORING_NOT_FOUND;
    *attachedOut = editing ? 1 : 0;
    return IMM_AUTHORING_OK;
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_Detach(int32_t docId)
{
    const int32_t stateResult = iRequireAttachedAuthoringDocument(docId);
    if (stateResult != IMM_AUTHORING_OK)
        return stateResult;
    return iPlayer().DetachEditing(docId) ? IMM_AUTHORING_OK : IMM_AUTHORING_INVALID_STATE;
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_DiscardPending(int32_t docId)
{
    const int32_t stateResult = iRequireAttachedAuthoringDocument(docId);
    if (stateResult != IMM_AUTHORING_OK)
        return stateResult;
    return iPlayer().DiscardPendingEdits(docId) ? IMM_AUTHORING_OK : IMM_AUTHORING_INVALID_STATE;
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_Commit(int32_t docId, uint64_t *revisionOut)
{
    int32_t result = IMM_AUTHORING_OK;
    const uint64_t revision = iPlayer().CommitEdits(docId, &result);
    if (revision == 0)
        return result != IMM_AUTHORING_OK ? result : IMM_AUTHORING_INVALID_STATE;
    if (revisionOut != nullptr)
        *revisionOut = revision;
    return IMM_AUTHORING_OK;
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_CommitClip(int32_t docId, uint64_t *revisionOut)
{
    int32_t result = IMM_AUTHORING_OK;
    const uint64_t revision = iPlayer().CommitEdits(docId, &result, KeyBatchMode::Clip);
    if (revision == 0)
        return result != IMM_AUTHORING_OK ? result : IMM_AUTHORING_INVALID_STATE;
    if (revisionOut != nullptr)
        *revisionOut = revision;
    return IMM_AUTHORING_OK;
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_CommitKeyGroup(int32_t docId, uint64_t *revisionOut)
{
    int32_t result = IMM_AUTHORING_OK;
    const uint64_t revision = iPlayer().CommitEdits(docId, &result, KeyBatchMode::LayerGroup);
    if (revision == 0)
        return result != IMM_AUTHORING_OK ? result : IMM_AUTHORING_INVALID_STATE;
    if (revisionOut != nullptr)
        *revisionOut = revision;
    return IMM_AUTHORING_OK;
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_GetRevisions(
    int32_t docId, ImmAuthoringRevisions *revisionsOut)
{
    if (revisionsOut == nullptr || revisionsOut->structVersion != IMM_AUTHORING_STRUCT_VERSION_1 ||
        revisionsOut->structSize < sizeof(ImmAuthoringRevisions))
        return IMM_AUTHORING_INVALID_ARGUMENT;

    const int32_t stateResult = iRequireAttachedAuthoringDocument(docId);
    if (stateResult != IMM_AUTHORING_OK)
        return stateResult;

    ImmPlayer::Document::AuthoringRevisions revisions;
    if (!iPlayer().GetAuthoringRevisions(docId, revisions))
        return IMM_AUTHORING_NOT_FOUND;
    revisionsOut->requested = revisions.mRequested;
    revisionsOut->prepared = revisions.mPrepared;
    revisionsOut->presented = revisions.mPresented;
    return IMM_AUTHORING_OK;
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_GetCommitStatus(
    int32_t docId, uint64_t revision, ImmAuthoringCommitStatus *statusOut)
{
    if (statusOut == nullptr || statusOut->structVersion != IMM_AUTHORING_STRUCT_VERSION_1 ||
        statusOut->structSize < sizeof(ImmAuthoringCommitStatus))
        return IMM_AUTHORING_INVALID_ARGUMENT;

    const int32_t stateResult = iRequireAttachedAuthoringDocument(docId);
    if (stateResult != IMM_AUTHORING_OK)
        return stateResult;

    ImmPlayer::Document::AuthoringCommitStatus status;
    if (!iPlayer().GetAuthoringCommitStatus(docId, revision, status))
        return IMM_AUTHORING_NOT_FOUND;
    statusOut->revision = status.mRevision;
    statusOut->state = static_cast<int32_t>(status.mState);
    statusOut->result = status.mResult;
    statusOut->failingCommand = status.mFailingCommand;
    statusOut->reserved = 0;
    statusOut->object = status.mObject;
    return IMM_AUTHORING_OK;
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_CaptureSoundPcm(
    int32_t docId, int32_t layerId, uint64_t revision, int32_t maxBytes, int32_t *info, const int16_t **samples, void **owner)
{
    if (!info || !samples || !owner || layerId < 0 || maxBytes <= 0) return IMM_AUTHORING_INVALID_ARGUMENT;
    *owner = nullptr;
    *samples = nullptr;
    const int state = iRequireAttachedAuthoringDocument(docId);
    if (state != IMM_AUTHORING_OK) return state;
    try
    {
        auto pcm = std::make_unique<ImmCore::DecodedAudioPcm16>();
        std::vector<uint8_t> encoded;
        bool play = false;
        int result = iPlayer().CaptureSoundSource(docId, layerId, revision, maxBytes,
            pcm->rate, pcm->channels, play, pcm->samples, encoded);
        if (result) return result;
        if (!encoded.empty())
        {
            const auto decoded = ImmCore::DecodeAudioPcm16(encoded.data(), encoded.size(), 5, maxBytes, *pcm);
            if (decoded == ImmCore::AudioDecodeStatus::ResourceLimit || decoded == ImmCore::AudioDecodeStatus::OutOfMemory)
                return IMM_AUTHORING_OUT_OF_MEMORY;
            if (decoded != ImmCore::AudioDecodeStatus::Ok) return IMM_AUTHORING_UNSUPPORTED;
        }
        if (pcm->samples.empty() || pcm->rate <= 0 || (pcm->channels != 1 && pcm->channels != 2 && pcm->channels != 4) ||
            pcm->samples.size() % pcm->channels) return IMM_AUTHORING_UNSUPPORTED;
        info[0] = pcm->rate;
        info[1] = pcm->channels;
        info[2] = static_cast<int32_t>(pcm->samples.size());
        info[3] = play ? 1 : 0;
        *samples = pcm->samples.data();
        *owner = pcm.release();
        return IMM_AUTHORING_OK;
    }
    catch (const std::bad_alloc &) { return IMM_AUTHORING_OUT_OF_MEMORY; }
    catch (...) { return IMM_AUTHORING_VALIDATION_FAILED; }
}

extern "C" void UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_ReleaseSoundPcm(void *owner)
{
    delete static_cast<ImmCore::DecodedAudioPcm16 *>(owner);
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_GetSoundMix(int32_t docId, int32_t layerId, float * gain, int32_t * loop, int32_t * muted, int32_t * solo)
{
    if (layerId < 0) return IMM_AUTHORING_INVALID_ARGUMENT;
    const int state = iRequireAttachedAuthoringDocument(docId);
    if (state != IMM_AUTHORING_OK) return state;
    try { return iPlayer().GetSoundMix(docId, static_cast<uint32_t>(layerId), gain, loop, muted, solo); }
    catch (...) { return -5; }
}

struct ImmSoundSwapHandle
{
    int32_t doc, layer;
    ImmPlayer::Document::SoundSwap source;
};

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_GetSoundSourceInfo(int32_t docId, int32_t layerId, uint64_t *version, uint64_t *bytes, int32_t *channels)
{
    if (layerId < 0) return IMM_AUTHORING_INVALID_ARGUMENT;
    const int state = iRequireAttachedAuthoringDocument(docId);
    if (state != IMM_AUTHORING_OK) return state;
    return iPlayer().GetSoundSourceInfo(docId, layerId, version, bytes, channels);
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_CreateSoundSwap(int32_t docId, int32_t layerId, int32_t rate, int32_t channels, const uint8_t *pcm, int32_t bytes, void **handle)
{
    if (layerId < 0) return IMM_AUTHORING_INVALID_ARGUMENT;
    const int state = iRequireAttachedAuthoringDocument(docId);
    if (state != IMM_AUTHORING_OK) return state;
    if (!handle || !pcm || (channels != 1 && channels != 2) || rate < 8000 || rate > 192000 ||
        bytes <= 0 || bytes % (channels * 2)) return IMM_AUTHORING_INVALID_ARGUMENT;
    *handle = nullptr;
    try
    {
        auto swap = std::make_shared<LayerSound::SourceSwap>();
        const auto frames = bytes / (channels * 2);
        if (!swap->wave.Init(rate, channels, 16, frames)) return IMM_AUTHORING_OUT_OF_MEMORY;
        memcpy(swap->wave.mData, pcm, bytes);
        swap->duration = static_cast<float>(double(frames) / rate);
        swap->version = UINT64_MAX;
        *handle = new ImmSoundSwapHandle{docId, layerId, std::move(swap)};
        return IMM_AUTHORING_OK;
    }
    catch (const std::bad_alloc &) { return IMM_AUTHORING_OUT_OF_MEMORY; }
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_QueueSoundSwap(int32_t docId, int32_t layerId, uint64_t version, void *handle)
{
    if (layerId < 0) return IMM_AUTHORING_INVALID_ARGUMENT;
    const int state = iRequireAttachedAuthoringDocument(docId);
    if (state != IMM_AUTHORING_OK) return state;
    auto *swap = static_cast<ImmSoundSwapHandle *>(handle);
    if (!swap || swap->doc != docId || swap->layer != layerId) return IMM_AUTHORING_INVALID_ARGUMENT;
    try { return iPlayer().QueueSoundSwap(docId, layerId, version, swap->source); }
    catch (const std::bad_alloc &) { return IMM_AUTHORING_OUT_OF_MEMORY; }
}

extern "C" void UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_ReleaseSoundSwap(void *handle)
{
    delete static_cast<ImmSoundSwapHandle *>(handle);
}

static_assert(sizeof(ImmSoundSpatialV1) == 36 && sizeof(ImmPlayer::Document::SoundSpatial) == 36,
    "Invalid spatial sound layout");

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_GetSoundSpatial(int32_t docId, int32_t layerId, ImmSoundSpatialV1 *settings)
{
    if (layerId < 0) return IMM_AUTHORING_INVALID_ARGUMENT;
    const int state = iRequireAttachedAuthoringDocument(docId);
    if (state != IMM_AUTHORING_OK) return state;
    if (!settings) return IMM_AUTHORING_INVALID_ARGUMENT;
    ImmPlayer::Document::SoundSpatial spatial;
    int result = iPlayer().GetSoundSpatial(docId, layerId, spatial);
    if (!result) memcpy(settings, &spatial, sizeof(spatial));
    return result;
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_QueueSoundSpatial(int32_t docId, int32_t layerId, const ImmSoundSpatialV1 *settings)
{
    if (layerId < 0) return IMM_AUTHORING_INVALID_ARGUMENT;
    const int state = iRequireAttachedAuthoringDocument(docId);
    if (state != IMM_AUTHORING_OK) return state;
    if (!settings) return IMM_AUTHORING_INVALID_ARGUMENT;
    ImmPlayer::Document::SoundSpatial spatial;
    memcpy(&spatial, settings, sizeof(spatial));
    try { return iPlayer().QueueSoundSpatial(docId, layerId, spatial); }
    catch (const std::bad_alloc &) { return IMM_AUTHORING_OUT_OF_MEMORY; }
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_CopyPicturePixelsV1(
    int32_t docId, int32_t layerId, uint64_t revision, uint32_t channels, uint8_t *pixels, uint64_t size)
{
    if (layerId < 0) return IMM_AUTHORING_INVALID_ARGUMENT;
    return iPlayer().CopyPicturePixels(docId, layerId, revision, channels, pixels, size);
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_GetPictureSettings(int32_t docId, int32_t layerId, int32_t *projection, int32_t *locked, int32_t *width, int32_t *height)
{
    if (layerId < 0) return IMM_AUTHORING_INVALID_ARGUMENT;
    const int state = iRequireAttachedAuthoringDocument(docId);
    if (state != IMM_AUTHORING_OK) return state;
    return iPlayer().GetPictureSettings(docId, layerId, projection, locked, width, height);
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_QueuePictureSettings(int32_t docId, int32_t layerId, int32_t projection, int32_t locked)
{
    if (layerId < 0) return IMM_AUTHORING_INVALID_ARGUMENT;
    const int state = iRequireAttachedAuthoringDocument(docId);
    if (state != IMM_AUTHORING_OK) return state;
    try { return iPlayer().QueuePictureSettings(docId, layerId, projection, locked); }
    catch (const std::bad_alloc &) { return IMM_AUTHORING_OUT_OF_MEMORY; }
}

struct ImmModelHandle
{
    ImmPlayer::Document::ModelSwap asset;
    int32_t doc, layer;
};

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_SetEditorViewFade(int32_t docId, int32_t enabled)
{
    if (enabled != 0 && enabled != 1) return IMM_AUTHORING_INVALID_ARGUMENT;
    return iPlayer().SetEditorViewFade(docId, enabled != 0) ? IMM_AUTHORING_OK : IMM_AUTHORING_INVALID_STATE;
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_SetEditorModelDisplay(int32_t docId, int32_t enabled)
{
    if (enabled != 0 && enabled != 1) return IMM_AUTHORING_INVALID_ARGUMENT;
    return iPlayer().SetEditorModelDisplay(docId, enabled != 0) ? IMM_AUTHORING_OK : IMM_AUTHORING_INVALID_STATE;
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_GetModelDisplay(int32_t docId, int32_t layerId, int32_t *flags)
{
    const int state = iRequireAttachedAuthoringDocument(docId);
    return state ? state : iPlayer().ModelDisplay(docId, layerId, flags, false);
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_QueueModelDisplay(int32_t docId, int32_t layerId, int32_t flags)
{
    const int state = iRequireAttachedAuthoringDocument(docId);
    if (state) return state;
    try { return iPlayer().ModelDisplay(docId, layerId, &flags, true); }
    catch (const std::bad_alloc &) { return IMM_AUTHORING_OUT_OF_MEMORY; }
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_GetModelInfo(int32_t docId, int32_t layerId, uint64_t *version, uint64_t *bytes, int32_t *vertices, int32_t *faces)
{
    if (layerId < 0) return IMM_AUTHORING_INVALID_ARGUMENT;
    const int state = iRequireAttachedAuthoringDocument(docId);
    if (state != IMM_AUTHORING_OK) return state;
    return iPlayer().GetModelInfo(docId, layerId, version, bytes, vertices, faces);
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_PrepareModel(const float *vertices, uint32_t count, const uint32_t *indices, uint32_t triangles, void **handle)
{
    if (!handle) return IMM_AUTHORING_INVALID_ARGUMENT;
    *handle = nullptr;
    if (!vertices || !indices || count < 3 || count > 1000000 || !triangles || triangles > 2000000)
        return IMM_AUTHORING_INVALID_ARGUMENT;
    for (uint32_t i = 0; i < count * 7; ++i)
        if (!std::isfinite(vertices[i])) return IMM_AUTHORING_INVALID_ARGUMENT;
    for (uint32_t i = 0; i < triangles * 3; ++i)
        if (indices[i] >= count) return IMM_AUTHORING_INVALID_ARGUMENT;
    try
    {
        auto asset = std::make_shared<LayerModel::Replacement>();
        auto &mesh = asset->mesh;
        piMesh::VertexFormat format{};
        format.mNumElems = 2;
        format.mStride = 7 * sizeof(float);
        format.mElems[0] = {3, piMesh::VertexElemDataType::Float, false, 0};
        format.mElems[1] = {4, piMesh::VertexElemDataType::Float, false, 3 * sizeof(float)};
        if (!mesh.Init(1, count, &format, piMesh::Type::Polys, 1, triangles)) return IMM_AUTHORING_OUT_OF_MEMORY;
        memcpy(mesh.mVertexData.mVertexArray[0].mBuffer, vertices, size_t(count) * format.mStride);
        for (uint32_t i = 0; i < triangles; ++i)
        {
            auto *v = indices + 3 * i;
            mesh.SetTriangle(0, i, v[0], v[1], v[2]);
            mesh.mFaceData.mIndexArray[0].mBuffer[i].mIndex[3] = 0;
        }
        mesh.CalcBBox(0, 0);
        *handle = new ImmModelHandle{std::move(asset), -1, -1};
        return IMM_AUTHORING_OK;
    }
    catch (const std::bad_alloc &) { return IMM_AUTHORING_OUT_OF_MEMORY; }
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_CheckReferenceCopy(int32_t docId, int32_t source)
{
    if (source < 0) return IMM_AUTHORING_INVALID_ARGUMENT;
    const int state = iRequireAttachedAuthoringDocument(docId);
    return state ? state : iPlayer().QueueReferenceCopy(docId, source, 0, {}, -1, nullptr);
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_QueueReferenceCopy(
    int32_t docId, int32_t source, int32_t parent, int32_t index, const char *nameUtf8, uint32_t nameLength, uint32_t *id)
{
    if (source < 0 || parent < 0 || index < -1 || !nameUtf8 || !nameLength || nameLength > 4096 || !id)
        return IMM_AUTHORING_INVALID_ARGUMENT;
    const int state = iRequireAttachedAuthoringDocument(docId);
    if (state != IMM_AUTHORING_OK) return state;
    try
    {
        std::wstring name;
        if (!ImmUnity::DecodeUtf8(nameUtf8, nameLength, name)) return IMM_AUTHORING_INVALID_ARGUMENT;
        return iPlayer().QueueReferenceCopy(docId, source, parent, std::move(name), index, id);
    }
    catch (const std::bad_alloc &) { return IMM_AUTHORING_OUT_OF_MEMORY; }
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_QueueModelLayer(int32_t docId, int32_t parentId, int32_t index, const char *nameUtf8, uint32_t nameLength, void *handle, uint32_t *id)
{
    auto *model = static_cast<ImmModelHandle *>(handle);
    if (!model || model->doc != -1 || parentId < 0 || !nameUtf8 || !nameLength || nameLength > 4096 || !id)
        return IMM_AUTHORING_INVALID_ARGUMENT;
    const int state = iRequireAttachedAuthoringDocument(docId);
    if (state != IMM_AUTHORING_OK) return state;
    try
    {
        std::wstring name;
        if (!ImmUnity::DecodeUtf8(nameUtf8, nameLength, name)) return IMM_AUTHORING_INVALID_ARGUMENT;
        int code = iPlayer().QueueModelLayer(docId, parentId, std::move(name), index, model->asset, id);
        if (!code) model->doc = docId;
        return code;
    }
    catch (const std::bad_alloc &) { return IMM_AUTHORING_OUT_OF_MEMORY; }
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_QueueModelSwap(int32_t docId, int32_t layerId, uint64_t version, void *handle)
{
    if (layerId < 0) return IMM_AUTHORING_INVALID_ARGUMENT;
    const int state = iRequireAttachedAuthoringDocument(docId);
    if (state != IMM_AUTHORING_OK) return state;
    auto *model = static_cast<ImmModelHandle *>(handle);
    if (!model || (model->doc != -1 && (model->doc != docId || model->layer != layerId)))
        return IMM_AUTHORING_INVALID_ARGUMENT;
    try
    {
        int code = iPlayer().QueueModelSwap(docId, layerId, version, model->asset);
        if (!code) { model->doc = docId; model->layer = layerId; }
        return code;
    }
    catch (const std::bad_alloc &) { return IMM_AUTHORING_OUT_OF_MEMORY; }
}

extern "C" void UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_ReleaseModel(void *handle)
{
    delete static_cast<ImmModelHandle *>(handle);
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_QueueSoundMix(int32_t docId, int32_t layerId, float gain, int32_t loop)
{
    if (layerId < 0) return IMM_AUTHORING_INVALID_ARGUMENT;
    const int state = iRequireAttachedAuthoringDocument(docId);
    if (state != IMM_AUTHORING_OK) return state;
    try { return iPlayer().QueueSoundMix(docId, static_cast<uint32_t>(layerId), gain, loop); }
    catch (...) { return -5; }
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_SetSoundMonitor(int32_t docId, int32_t layerId, int32_t muted, int32_t solo, float previewGain)
{
    if (layerId < 0) return IMM_AUTHORING_INVALID_ARGUMENT;
    const int state = iRequireAttachedAuthoringDocument(docId);
    if (state != IMM_AUTHORING_OK) return state;
    try { return iPlayer().SetSoundMonitor(docId, static_cast<uint32_t>(layerId), muted, solo, previewGain); }
    catch (...) { return -5; }
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_SoundGetPeaks(
    int32_t docId, int32_t layerId, uint32_t * info, uint32_t bins, float * peaks, uint32_t capacity)
{
    if (layerId < 0 || !info) return IMM_AUTHORING_INVALID_ARGUMENT;
    const int state = iRequireAttachedAuthoringDocument(docId);
    if (state != IMM_AUTHORING_OK) return state;
    return iPlayer().GetSoundPeaks(docId, static_cast<uint32_t>(layerId), info, bins, peaks, capacity);
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_PictureCreate2D(
    int32_t docId, int32_t parentLayerId, int32_t childIndex, const char * nameUtf8, uint32_t nameLength,
    const uint8_t * encoded, uint32_t byteCount, int32_t * layerIdOut)
{
    if (parentLayerId < 0 || !nameUtf8 || !nameLength || nameLength > 4096 || !layerIdOut ||
        !encoded || byteCount < 8 || byteCount > 32u * 1024 * 1024)
        return IMM_AUTHORING_INVALID_ARGUMENT;
    const int state = iRequireAttachedAuthoringDocument(docId);
    if (state != IMM_AUTHORING_OK) return state;
    try
    {
        std::wstring name;
        if (!ImmUnity::DecodeUtf8(nameUtf8, nameLength, name)) return IMM_AUTHORING_INVALID_ARGUMENT;
        uint32_t layerId = 0;
        int result = iPlayer().QueuePictureLayerCreation(docId, static_cast<uint32_t>(parentLayerId),
            std::move(name), childIndex, std::make_shared<std::vector<uint8_t>>(encoded, encoded + byteCount), layerId);
        if (result == IMM_AUTHORING_OK) *layerIdOut = static_cast<int32_t>(layerId);
        return result;
    }
    catch (const std::bad_alloc &) { return IMM_AUTHORING_OUT_OF_MEMORY; }
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_SoundCreatePcm16(
    int32_t docId, int32_t parentLayerId, const char * nameUtf8, uint32_t nameLength,
    uint32_t sampleRate, uint32_t channels, const uint8_t * pcm, uint32_t byteCount, int32_t * layerIdOut)
{
    if (parentLayerId < 0 || !nameUtf8 || !nameLength || nameLength > 4096 || !layerIdOut ||
        !pcm || !byteCount || byteCount > UINT32_MAX - 44 || (channels != 1 && channels != 2) ||
        byteCount % (2 * channels) || sampleRate < 8000 || sampleRate > 192000)
        return IMM_AUTHORING_INVALID_ARGUMENT;
    const int state = iRequireAttachedAuthoringDocument(docId);
    if (state != IMM_AUTHORING_OK) return state;
    try
    {
        std::wstring name;
        if (!ImmUnity::DecodeUtf8(nameUtf8, nameLength, name)) return IMM_AUTHORING_INVALID_ARGUMENT;
        uint32_t layerId = 0;
        int result = iPlayer().QueueSoundLayerCreation(docId, static_cast<uint32_t>(parentLayerId),
            std::move(name), sampleRate, channels, std::vector<uint8_t>(pcm, pcm + byteCount), layerId);
        if (result == IMM_AUTHORING_OK) *layerIdOut = static_cast<int32_t>(layerId);
        return result;
    }
    catch (const std::bad_alloc &) { return IMM_AUTHORING_OUT_OF_MEMORY; }
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_LayerCreate(
    int32_t docId, int32_t parentLayerId, int32_t layerType, const char * nameUtf8,
    uint32_t nameLength, int32_t * layerIdOut)
{
    return ImmAuthoring_LayerCreateAt(docId, parentLayerId, layerType, -1, nameUtf8, nameLength, layerIdOut);
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_LayerCreateAt(
    int32_t docId, int32_t parentLayerId, int32_t layerType, int32_t childIndex,
    const char * nameUtf8, uint32_t nameLength, int32_t * layerIdOut)
{
    if (childIndex < -1 || (childIndex >= 0 && layerType == IMM_AUTHORING_LAYER_SPAWN_AREA))
        return IMM_AUTHORING_INVALID_ARGUMENT;
    if (parentLayerId < 0 || nameUtf8 == nullptr || nameLength == 0 ||
        nameLength > 4096 || layerIdOut == nullptr)
        return IMM_AUTHORING_INVALID_ARGUMENT;
    if (layerType != IMM_AUTHORING_LAYER_GROUP && layerType != IMM_AUTHORING_LAYER_PAINT &&
        layerType != IMM_AUTHORING_LAYER_SPAWN_AREA && layerType != IMM_AUTHORING_LAYER_SEQUENCE)
        return IMM_AUTHORING_UNSUPPORTED;
    try
    {
        std::wstring name;
        if (!ImmUnity::DecodeUtf8(nameUtf8, nameLength, name))
            return IMM_AUTHORING_INVALID_ARGUMENT;
        uint32_t layerId = 0;
        int32_t result;
        if (layerType == IMM_AUTHORING_LAYER_GROUP || layerType == IMM_AUTHORING_LAYER_SEQUENCE)
            result = iPlayer().QueueGroupLayerCreation(
                docId, static_cast<uint32_t>(parentLayerId), std::move(name), layerId, childIndex,
                layerType == IMM_AUTHORING_LAYER_SEQUENCE);
        else if (layerType == IMM_AUTHORING_LAYER_PAINT)
            result = iPlayer().QueuePaintLayerCreation(
                docId, static_cast<uint32_t>(parentLayerId), std::move(name), layerId, childIndex);
        else
            result = iPlayer().QueueSpawnLayerCreation(
                docId, static_cast<uint32_t>(parentLayerId), std::move(name), layerId);
        if (result == IMM_AUTHORING_OK)
            *layerIdOut = static_cast<int32_t>(layerId);
        return result;
    }
    catch (const std::bad_alloc &)
    {
        return IMM_AUTHORING_OUT_OF_MEMORY;
    }
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_LayerDestroy(
    int32_t docId, int32_t layerId)
{
    if (layerId < 0)
        return IMM_AUTHORING_INVALID_ARGUMENT;
    try
    {
        return iPlayer().QueueLayerDeletion(docId, static_cast<uint32_t>(layerId));
    }
    catch (const std::bad_alloc &)
    {
        return IMM_AUTHORING_OUT_OF_MEMORY;
    }
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_PaintMergeDown(
    int32_t docId, int32_t upper, int32_t lower)
{
    if (upper < 0 || lower < 0 || upper == lower) return IMM_AUTHORING_INVALID_ARGUMENT;
    try
    {
        return iPlayer().QueueLayerDeletion(docId, static_cast<uint32_t>(lower), upper);
    }
    catch (const std::bad_alloc &)
    {
        return IMM_AUTHORING_OUT_OF_MEMORY;
    }
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_GroupFlatten(
    int32_t docId, int32_t group, int32_t destination)
{
    if (group < 0 || destination < 0 || group == destination) return IMM_AUTHORING_INVALID_ARGUMENT;
    try { return iPlayer().QueueLayerDeletion(docId, static_cast<uint32_t>(group), destination, true); }
    catch (const std::bad_alloc &) { return IMM_AUTHORING_OUT_OF_MEMORY; }
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_GetPaintLayerHistoryBytes(
    int32_t docId, int32_t layerId, uint64_t * bytes)
{
    if (layerId < 0 || !bytes) return IMM_AUTHORING_INVALID_ARGUMENT;
    return iPlayer().GetPaintLayerHistoryBytes(docId, static_cast<uint32_t>(layerId), *bytes);
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_PaintLayerHistory(
    int32_t docId, int32_t layerId, int32_t action)
{
    if (layerId < 0 || action < 0 || action > 4) return IMM_AUTHORING_INVALID_ARGUMENT;
    if (action == 0) return IMM_AUTHORING_OK;
    try { return iPlayer().PaintLayerHistory(docId, static_cast<uint32_t>(layerId), action); }
    catch (const std::bad_alloc &) { return IMM_AUTHORING_OUT_OF_MEMORY; }
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_LayerReparent(
    int32_t docId, int32_t layerId, int32_t parentLayerId, int32_t childIndex)
{
    if (layerId < 0 || parentLayerId < 0 || childIndex < 0)
        return IMM_AUTHORING_INVALID_ARGUMENT;
    try
    {
        return iPlayer().QueueLayerReparent(docId, static_cast<uint32_t>(layerId),
            static_cast<uint32_t>(parentLayerId), static_cast<uint32_t>(childIndex));
    }
    catch (const std::bad_alloc &)
    {
        return IMM_AUTHORING_OUT_OF_MEMORY;
    }
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_LayerGetProperties(
    int32_t docId, int32_t layerId, ImmAuthoringLayerProperties *propertiesOut)
{
    if (layerId < 0 || propertiesOut == nullptr ||
        propertiesOut->structVersion != IMM_AUTHORING_STRUCT_VERSION_1 ||
        propertiesOut->structSize < sizeof(ImmAuthoringLayerProperties))
        return IMM_AUTHORING_INVALID_ARGUMENT;
    const int32_t stateResult = iRequireAttachedAuthoringDocument(docId);
    if (stateResult != IMM_AUTHORING_OK)
        return stateResult;

    Player::LayerDiagnostics diagnostics;
    if (!iPlayer().GetLayerDiagnostics(docId, layerId, diagnostics))
        return IMM_AUTHORING_NOT_FOUND;
    const ImmCore::trans3d &transform = diagnostics.canonicalTransform;
    propertiesOut->updateMask = IMM_AUTHORING_LAYER_PROPERTY_VISIBILITY |
        IMM_AUTHORING_LAYER_PROPERTY_OPACITY |
        IMM_AUTHORING_LAYER_PROPERTY_TRANSFORM;
    propertiesOut->reserved0 = 0;
    propertiesOut->visible = diagnostics.canonicalVisible;
    propertiesOut->opacity = diagnostics.canonicalOpacity;
    propertiesOut->tx = static_cast<float>(transform.mTranslation.x);
    propertiesOut->ty = static_cast<float>(transform.mTranslation.y);
    propertiesOut->tz = static_cast<float>(transform.mTranslation.z);
    propertiesOut->qx = static_cast<float>(transform.mRotation.x);
    propertiesOut->qy = static_cast<float>(transform.mRotation.y);
    propertiesOut->qz = static_cast<float>(transform.mRotation.z);
    propertiesOut->qw = static_cast<float>(transform.mRotation.w);
    propertiesOut->scale = static_cast<float>(transform.mScale);
    propertiesOut->transformFlip = static_cast<int32_t>(transform.mFlip);
    propertiesOut->reserved1 = 0;
    return IMM_AUTHORING_OK;
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_LayerSetProperties(
    int32_t docId, int32_t layerId, const ImmAuthoringLayerProperties * properties)
{
    if (layerId < 0 || properties == nullptr ||
        properties->structVersion != IMM_AUTHORING_STRUCT_VERSION_1 ||
        properties->structSize < sizeof(ImmAuthoringLayerProperties) ||
        properties->reserved0 != 0 || properties->reserved1 != 0 ||
        properties->transformFlip < 0 || properties->transformFlip > 3)
        return IMM_AUTHORING_INVALID_ARGUMENT;
    const uint32_t supportedMask = IMM_AUTHORING_LAYER_PROPERTY_VISIBILITY |
        IMM_AUTHORING_LAYER_PROPERTY_OPACITY |
        IMM_AUTHORING_LAYER_PROPERTY_TRANSFORM;
    if (properties->updateMask == 0 || (properties->updateMask & ~supportedMask) != 0)
        return IMM_AUTHORING_UNSUPPORTED;
    if ((properties->updateMask & IMM_AUTHORING_LAYER_PROPERTY_VISIBILITY) != 0 &&
        properties->visible != 0 && properties->visible != 1)
        return IMM_AUTHORING_INVALID_ARGUMENT;
    if ((properties->updateMask & IMM_AUTHORING_LAYER_PROPERTY_OPACITY) != 0 &&
        (!std::isfinite(properties->opacity) || properties->opacity < 0.0f ||
            properties->opacity > 1.0f))
        return IMM_AUTHORING_INVALID_ARGUMENT;
    ImmCore::trans3d transform = ImmCore::trans3d::identity();
    if ((properties->updateMask & IMM_AUTHORING_LAYER_PROPERTY_TRANSFORM) != 0)
    {
        if (!std::isfinite(properties->tx) || !std::isfinite(properties->ty) ||
            !std::isfinite(properties->tz) || !std::isfinite(properties->qx) ||
            !std::isfinite(properties->qy) || !std::isfinite(properties->qz) ||
            !std::isfinite(properties->qw) || !std::isfinite(properties->scale) ||
            properties->scale <= 0.0f)
            return IMM_AUTHORING_INVALID_ARGUMENT;
        const double quaternionLengthSquared =
            static_cast<double>(properties->qx) * properties->qx +
            static_cast<double>(properties->qy) * properties->qy +
            static_cast<double>(properties->qz) * properties->qz +
            static_cast<double>(properties->qw) * properties->qw;
        if (std::fabs(quaternionLengthSquared - 1.0) > 0.001)
            return IMM_AUTHORING_INVALID_ARGUMENT;
        transform = ImmCore::trans3d(
            ImmCore::quatd(properties->qx, properties->qy, properties->qz, properties->qw),
            properties->scale, static_cast<ImmCore::flip3>(properties->transformFlip),
            ImmCore::vec3d(properties->tx, properties->ty, properties->tz));
    }
    try
    {
        return iPlayer().QueueLayerProperties(
            docId, static_cast<uint32_t>(layerId),
            (properties->updateMask & IMM_AUTHORING_LAYER_PROPERTY_VISIBILITY) != 0,
            properties->visible != 0,
            (properties->updateMask & IMM_AUTHORING_LAYER_PROPERTY_OPACITY) != 0,
            properties->opacity,
            (properties->updateMask & IMM_AUTHORING_LAYER_PROPERTY_TRANSFORM) != 0,
            transform);
    }
    catch (const std::bad_alloc &)
    {
        return IMM_AUTHORING_OUT_OF_MEMORY;
    }
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_LayerSetPivot(
    int32_t docId, int32_t layerId, const ImmAuthoringLayerPivot * pivot)
{
    if (layerId < 0 || pivot == nullptr || pivot->structSize < sizeof(*pivot) ||
        pivot->structVersion != IMM_AUTHORING_STRUCT_VERSION_1 || pivot->reserved != 0 ||
        pivot->flip < 0 || pivot->flip > 3 || !std::isfinite(pivot->tx) ||
        !std::isfinite(pivot->ty) || !std::isfinite(pivot->tz) ||
        !std::isfinite(pivot->qx) || !std::isfinite(pivot->qy) ||
        !std::isfinite(pivot->qz) || !std::isfinite(pivot->qw) ||
        !std::isfinite(pivot->scale) || pivot->scale <= 0.0f)
        return IMM_AUTHORING_INVALID_ARGUMENT;
    const double q2 = static_cast<double>(pivot->qx) * pivot->qx +
        static_cast<double>(pivot->qy) * pivot->qy + static_cast<double>(pivot->qz) * pivot->qz +
        static_cast<double>(pivot->qw) * pivot->qw;
    if (std::fabs(q2 - 1.0) > 0.001) return IMM_AUTHORING_INVALID_ARGUMENT;
    const int32_t stateResult = iRequireAttachedAuthoringDocument(docId);
    if (stateResult != IMM_AUTHORING_OK) return stateResult;
    try
    {
        return iPlayer().QueueLayerPivot(docId, static_cast<uint32_t>(layerId), ImmCore::trans3d(
            ImmCore::quatd(pivot->qx, pivot->qy, pivot->qz, pivot->qw), pivot->scale,
            static_cast<ImmCore::flip3>(pivot->flip), ImmCore::vec3d(pivot->tx, pivot->ty, pivot->tz)));
    }
    catch (const std::bad_alloc &) { return IMM_AUTHORING_OUT_OF_MEMORY; }
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_LayerGetPivot(
    int32_t docId, int32_t layerId, ImmAuthoringLayerPivot * pivotOut)
{
    if (layerId < 0 || pivotOut == nullptr || pivotOut->structSize < sizeof(*pivotOut) ||
        pivotOut->structVersion != IMM_AUTHORING_STRUCT_VERSION_1) return IMM_AUTHORING_INVALID_ARGUMENT;
    const int32_t stateResult = iRequireAttachedAuthoringDocument(docId);
    if (stateResult != IMM_AUTHORING_OK) return stateResult;
    ImmCore::trans3d pivot;
    const int32_t result = iPlayer().GetLayerPivot(docId, static_cast<uint32_t>(layerId), pivot);
    if (result != IMM_AUTHORING_OK) return result;
    ImmAuthoringLayerPivot value{};
    value.structSize = sizeof(value); value.structVersion = IMM_AUTHORING_STRUCT_VERSION_1;
    value.tx = static_cast<float>(pivot.mTranslation.x);
    value.ty = static_cast<float>(pivot.mTranslation.y);
    value.tz = static_cast<float>(pivot.mTranslation.z);
    value.qx = static_cast<float>(pivot.mRotation.x);
    value.qy = static_cast<float>(pivot.mRotation.y);
    value.qz = static_cast<float>(pivot.mRotation.z);
    value.qw = static_cast<float>(pivot.mRotation.w);
    value.scale = static_cast<float>(pivot.mScale);
    value.flip = static_cast<int32_t>(pivot.mFlip);
    *pivotOut = value;
    return IMM_AUTHORING_OK;
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_LayerSetName(
    int32_t docId, int32_t layerId, const char * nameUtf8, uint32_t nameLength)
{
    if (layerId < 0 || nameUtf8 == nullptr || nameLength == 0 || nameLength > 4096)
        return IMM_AUTHORING_INVALID_ARGUMENT;
    try
    {
        std::wstring name;
        if (!ImmUnity::DecodeUtf8(nameUtf8, nameLength, name)) return IMM_AUTHORING_INVALID_ARGUMENT;
        return iPlayer().QueueLayerName(docId, static_cast<uint32_t>(layerId), std::move(name));
    }
    catch (const std::bad_alloc &) { return IMM_AUTHORING_OUT_OF_MEMORY; }
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_LayerGetName(
    int32_t docId, int32_t layerId, char * nameUtf8, uint32_t capacity, uint32_t * requiredBytes)
{
    if (layerId < 0 || requiredBytes == nullptr || (nameUtf8 == nullptr && capacity != 0))
        return IMM_AUTHORING_INVALID_ARGUMENT;
    const int32_t state = iRequireAttachedAuthoringDocument(docId);
    if (state != IMM_AUTHORING_OK) return state;
    try
    {
        std::wstring name;
        const int32_t result = iPlayer().GetLayerName(docId, static_cast<uint32_t>(layerId), name);
        if (result != IMM_AUTHORING_OK) return result;
        const std::string encoded = ImmCore::EncodeUtf8(name.c_str());
        if (encoded.size() >= UINT32_MAX) return IMM_AUTHORING_OUT_OF_MEMORY;
        *requiredBytes = static_cast<uint32_t>(encoded.size() + 1);
        if (nameUtf8 == nullptr) return IMM_AUTHORING_OK;
        if (capacity < *requiredBytes) return IMM_AUTHORING_INVALID_ARGUMENT;
        std::memcpy(nameUtf8, encoded.c_str(), *requiredBytes);
        return IMM_AUTHORING_OK;
    }
    catch (const std::bad_alloc &) { return IMM_AUTHORING_OUT_OF_MEMORY; }
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_GetBackgroundColor(
    int32_t docId, float * red, float * green, float * blue)
{
    if (!red || !green || !blue) return IMM_AUTHORING_INVALID_ARGUMENT;
    ImmCore::vec3 color;
    const int32_t result = iPlayer().GetBackgroundColor(docId, color);
    if (result != 0) return result;
    *red = color.x;
    *green = color.y;
    *blue = color.z;
    return 0;
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_SetBackgroundColor(
    int32_t docId, float red, float green, float blue)
{
    try { return iPlayer().QueueBackgroundColor(docId, ImmCore::vec3(red, green, blue)); }
    catch (const std::bad_alloc &) { return IMM_AUTHORING_OUT_OF_MEMORY; }
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_PaintSetFrameRates(
    int32_t docId, const int32_t * layerIds, const uint32_t * rates, uint32_t count)
{
    if (!layerIds || !rates || !count) return IMM_AUTHORING_INVALID_ARGUMENT;
    try
    {
        return iPlayer().QueuePaintFrameRates(docId, layerIds, rates, count);
    }
    catch (const std::bad_alloc &)
    {
        return IMM_AUTHORING_OUT_OF_MEMORY;
    }
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_PaintSetMaxRepeatCount(
    int32_t docId, int32_t layerId, uint32_t count)
{
    if (layerId < 0)
        return IMM_AUTHORING_INVALID_ARGUMENT;
    try
    {
        return iPlayer().QueuePaintMaxRepeatCount(docId, static_cast<uint32_t>(layerId), count);
    }
    catch (const std::bad_alloc &)
    {
        return IMM_AUTHORING_OUT_OF_MEMORY;
    }
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_PaintGetMaxRepeatCount(
    int32_t docId, int32_t layerId, uint32_t * countOut)
{
    if (layerId < 0 || countOut == nullptr)
        return IMM_AUTHORING_INVALID_ARGUMENT;
    const int32_t stateResult = iRequireAttachedAuthoringDocument(docId);
    if (stateResult != IMM_AUTHORING_OK)
        return stateResult;
    return iPlayer().GetPaintMaxRepeatCount(docId, static_cast<uint32_t>(layerId), countOut);
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_GroupSetTimeline(
    int32_t docId, int32_t layerId, int32_t enabled, int64_t durationTicks, uint32_t repeat)
{
    if (layerId < 0 || (enabled != 0 && enabled != 1) || durationTicks < 0)
        return IMM_AUTHORING_INVALID_ARGUMENT;
    try
    {
        return iPlayer().QueueGroupTiming(docId, static_cast<uint32_t>(layerId), enabled != 0, durationTicks, repeat);
    }
    catch (const std::bad_alloc &) { return IMM_AUTHORING_OUT_OF_MEMORY; }
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_LayerGetTimeline(
    int32_t docId, int32_t layerId, int32_t * isTimelineOut, double * durationSecondsOut,
    double * startOffsetSecondsOut, uint32_t * paintFrameRateOut,
    uint32_t * paintNumFramesOut, uint32_t * maxRepeatCountOut)
{
    if (layerId < 0 || isTimelineOut == nullptr || durationSecondsOut == nullptr ||
        startOffsetSecondsOut == nullptr || paintFrameRateOut == nullptr ||
        paintNumFramesOut == nullptr || maxRepeatCountOut == nullptr)
        return IMM_AUTHORING_INVALID_ARGUMENT;
    *isTimelineOut = 0; *durationSecondsOut = 0; *startOffsetSecondsOut = 0;
    *paintFrameRateOut = 0; *paintNumFramesOut = 0; *maxRepeatCountOut = 0;
    Player::LayerTimeline value;
    const int32_t result = iPlayer().GetLayerTimeline(docId, static_cast<uint32_t>(layerId), value);
    if (result != IMM_AUTHORING_OK) return result;
    *isTimelineOut = value.isTimeline ? 1 : 0;
    *durationSecondsOut = value.durationSeconds;
    *startOffsetSecondsOut = value.startOffsetSeconds;
    *paintFrameRateOut = value.paintFrameRate;
    *paintNumFramesOut = value.paintNumFrames;
    *maxRepeatCountOut = value.maxRepeatCount;
    return IMM_AUTHORING_OK;
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_SetPlaybackRange(
    int32_t docId, int64_t start, int64_t end)
{
    return iPlayer().SetPlaybackRange(docId, start, end);
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_TimelineGetClock(
    int32_t docId, int32_t timelineLayerId, ImmAuthoringTimelineClock * clockOut, uint32_t capacityBytes)
{
    if (timelineLayerId < 0 || clockOut == nullptr || capacityBytes < sizeof(ImmAuthoringTimelineClock))
        return IMM_AUTHORING_INVALID_ARGUMENT;
    Player::TimelineClock snapshot;
    const int32_t result = iPlayer().GetTimelineClock(docId, static_cast<uint32_t>(timelineLayerId), snapshot);
    if (result != IMM_AUTHORING_OK) return result;
    ImmAuthoringTimelineClock value{};
    value.timelineLayerId = snapshot.timelineLayerId;
    value.parentTimelineLayerId = snapshot.parentTimelineLayerId;
    value.rootReportedTicks = snapshot.rootReportedTicks;
    value.rootEvaluatedTicks = snapshot.rootEvaluatedTicks;
    value.elapsedTicks = snapshot.elapsedTicks;
    value.localTicks = snapshot.localTicks;
    value.durationTicks = snapshot.durationTicks;
    value.cycleIndex = snapshot.cycleIndex;
    value.canonicalRepeat = snapshot.canonicalRepeat;
    value.effectiveRepeat = snapshot.effectiveRepeat;
    value.flags = snapshot.flags;
    value.evaluationRevision = snapshot.evaluationRevision;
    value.presentedRevision = snapshot.presentedRevision;
    value.requestedRevision = snapshot.requestedRevision;
    *clockOut = value;
    return IMM_AUTHORING_OK;
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_TimelinePreviewControl(
    int32_t docId, int32_t timelineLayerId, int32_t action, int64_t ticks)
{
    if (action < 0 || action > 6 || ticks < 0 || (action != 4 && timelineLayerId < 0))
        return IMM_AUTHORING_INVALID_ARGUMENT;
    return iPlayer().ControlTimelinePreview(docId, timelineLayerId, action, ticks);
}

static ImmAuthoringLayerPivot iLayerPlacement(const ImmCore::trans3d &transform)
{
    ImmAuthoringLayerPivot value{};
    value.structSize = sizeof(value); value.structVersion = IMM_AUTHORING_STRUCT_VERSION_1;
    value.tx = static_cast<float>(transform.mTranslation.x);
    value.ty = static_cast<float>(transform.mTranslation.y);
    value.tz = static_cast<float>(transform.mTranslation.z);
    value.qx = static_cast<float>(transform.mRotation.x);
    value.qy = static_cast<float>(transform.mRotation.y);
    value.qz = static_cast<float>(transform.mRotation.z);
    value.qw = static_cast<float>(transform.mRotation.w);
    value.scale = static_cast<float>(transform.mScale);
    value.flip = static_cast<int32_t>(transform.mFlip);
    return value;
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_SetCameraTrackV1(
    int32_t docId, int32_t defaultLayer, const ImmCameraLensV1 *cameras, uint32_t count,
    const ImmCameraCutV1 *cuts, uint32_t cutCount)
{
    try
    {
        ImmCore::CameraTrack track;
        if (defaultLayer < -1 || count > track.MaxCameras || cutCount > track.MaxCuts ||
            (count && !cameras) || (cutCount && !cuts)) return IMM_AUTHORING_INVALID_ARGUMENT;
        track.defaultLayer = static_cast<uint32_t>(defaultLayer);
        for (uint32_t i = 0; i < count; ++i)
        {
            const auto &c = cameras[i];
            if (c.layer < 0) return IMM_AUTHORING_INVALID_ARGUMENT;
            track.cameras.push_back({uint32_t(c.layer), c.verticalFovDegrees, c.aspect});
        }
        for (uint32_t i = 0; i < cutCount; ++i)
        {
            const auto &c = cuts[i];
            if (c.tick < 0 || c.layer < 0 || c.reserved) return IMM_AUTHORING_INVALID_ARGUMENT;
            track.cuts.push_back({uint64_t(c.tick), uint32_t(c.layer)});
        }
        return iPlayer().QueueCameraTrack(docId, track);
    }
    catch (const std::bad_alloc &) { return IMM_AUTHORING_OUT_OF_MEMORY; }
    catch (...) { return IMM_AUTHORING_VALIDATION_FAILED; }
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmGetCameraTrackV1(
    int32_t docId, int32_t *defaultLayer, ImmCameraLensV1 *cameras, uint32_t capacity,
    uint32_t *count, ImmCameraCutV1 *cuts, uint32_t cutCapacity, uint32_t *cutCount)
{
    if (!defaultLayer || !count || !cutCount) return IMM_AUTHORING_INVALID_ARGUMENT;
    try
    {
        ImmCore::CameraTrack track;
        const auto result = iPlayer().GetCameraTrack(docId, track);
        if (result) return result;
        *count = uint32_t(track.cameras.size());
        *cutCount = uint32_t(track.cuts.size());
        *defaultLayer = static_cast<int32_t>(track.defaultLayer);
        if (!cameras && !cuts && !capacity && !cutCapacity) return IMM_AUTHORING_OK;
        if (*count > capacity || *cutCount > cutCapacity || (*count && !cameras) || (*cutCount && !cuts))
            return IMM_AUTHORING_INVALID_ARGUMENT;
        for (uint32_t i = 0; i < *count; ++i)
        {
            const auto &c = track.cameras[i];
            cameras[i] = {int32_t(c.layer), c.verticalFovDegrees, c.aspect};
        }
        for (uint32_t i = 0; i < *cutCount; ++i)
        {
            const auto &c = track.cuts[i];
            cuts[i] = {int64_t(c.tick), int32_t(c.layer), 0};
        }
        return IMM_AUTHORING_OK;
    }
    catch (const std::bad_alloc &) { return IMM_AUTHORING_OUT_OF_MEMORY; }
    catch (...) { return IMM_AUTHORING_VALIDATION_FAILED; }
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmEvaluateCameraV1(
    int32_t docId, int32_t layer, ImmCameraLensV1 *lens, ImmAuthoringLayerPivot *pose)
{
    if (layer < -1 || !lens || !pose || pose->structSize < sizeof(*pose)) return IMM_AUTHORING_INVALID_ARGUMENT;
    if (pose->structVersion != IMM_AUTHORING_STRUCT_VERSION_1) return IMM_AUTHORING_UNSUPPORTED;
    ImmCore::CameraTrack::Lens camera{};
    ImmCore::trans3d world;
    const int result = iPlayer().EvaluateCamera(docId, layer, camera, world);
    if (result) return result;
    *lens = {int32_t(camera.layer), camera.verticalFovDegrees, camera.aspect};
    *pose = iLayerPlacement(world);
    return IMM_AUTHORING_OK;
}

static int32_t iReadLayerPlacement(int32_t docId, int32_t layerId,
    ImmAuthoringLayerPivot * transformOut, float * boundsOut)
{
    if (layerId < 0 || transformOut == nullptr || transformOut->structSize < sizeof(ImmAuthoringLayerPivot))
        return IMM_AUTHORING_INVALID_ARGUMENT;
    if (transformOut->structVersion != IMM_AUTHORING_STRUCT_VERSION_1) return IMM_AUTHORING_UNSUPPORTED;
    ImmCore::trans3d transform;
    ImmCore::bound3d box(1e30);
    const int32_t result = iPlayer().GetLayerWorldTransform(docId, static_cast<uint32_t>(layerId), transform,
        boundsOut ? &box : nullptr);
    if (result != IMM_AUTHORING_OK) return result;
    if (boundsOut)
    {
        boundsOut[0] = static_cast<float>(box.mMinX);
        boundsOut[1] = static_cast<float>(box.mMaxX);
        boundsOut[2] = static_cast<float>(box.mMinY);
        boundsOut[3] = static_cast<float>(box.mMaxY);
        boundsOut[4] = static_cast<float>(box.mMinZ);
        boundsOut[5] = static_cast<float>(box.mMaxZ);
    }
    *transformOut = iLayerPlacement(transform);
    return IMM_AUTHORING_OK;
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_LayerGetWorldTransform(
    int32_t docId, int32_t layerId, ImmAuthoringLayerPivot * transformOut)
{
    return iReadLayerPlacement(docId, layerId, transformOut, nullptr);
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_LayerGetBounds(
    int32_t docId, int32_t layerId, ImmAuthoringLayerPivot * transformOut, float boundsOut[6])
{
    if (!boundsOut) return IMM_AUTHORING_INVALID_ARGUMENT;
    return iReadLayerPlacement(docId, layerId, transformOut, boundsOut);
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_KeyGetEditability(
    int32_t docId, int32_t layerId, int32_t property)
{
    if (layerId < 0) return IMM_AUTHORING_INVALID_ARGUMENT;
    if (property < 0 || property >= static_cast<int32_t>(ImmImporter::Layer::AnimProperty::MAX))
        return IMM_AUTHORING_UNSUPPORTED;
    return iPlayer().GetAnimationKeyEditability(docId, static_cast<uint32_t>(layerId),
        static_cast<ImmImporter::Layer::AnimProperty>(property));
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_KeyGetCount(
    int32_t docId, int32_t layerId, int32_t property, uint32_t * countOut)
{
    if (layerId < 0 || countOut == nullptr) return IMM_AUTHORING_INVALID_ARGUMENT;
    *countOut = 0;
    if (property < 0 || property >= static_cast<int32_t>(ImmImporter::Layer::AnimProperty::MAX))
        return IMM_AUTHORING_UNSUPPORTED;
    return iPlayer().GetAnimationKeyCount(docId, static_cast<uint32_t>(layerId),
        static_cast<ImmImporter::Layer::AnimProperty>(property), *countOut);
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_KeyGet(
    int32_t docId, int32_t layerId, int32_t property, uint32_t index, ImmAuthoringKey * keyOut)
{
    if (layerId < 0 || keyOut == nullptr || keyOut->structSize < sizeof(ImmAuthoringKey))
        return IMM_AUTHORING_INVALID_ARGUMENT;
    if (keyOut->structVersion != IMM_AUTHORING_STRUCT_VERSION_1) return IMM_AUTHORING_UNSUPPORTED;
    if (property < 0 || property >= static_cast<int32_t>(ImmImporter::Layer::AnimProperty::MAX))
        return IMM_AUTHORING_UNSUPPORTED;
    const auto channel = static_cast<ImmImporter::Layer::AnimProperty>(property);
    ImmImporter::Layer::AnimKey key;
    const int32_t result = iPlayer().GetAnimationKey(docId, static_cast<uint32_t>(layerId), channel, index, key);
    if (result != IMM_AUTHORING_OK) return result;
    ImmAuthoringKey value{};
    value.structSize = sizeof(value); value.structVersion = IMM_AUTHORING_STRUCT_VERSION_1;
    value.property = property;
    value.interpolation = static_cast<int32_t>(key.mInterpolation);
    value.timeSeconds = ImmCore::piTick::ToSeconds(key.mTime);
    value.qw = 1.0f;
    value.scale = 1.0f;
    switch (channel)
    {
    case ImmImporter::Layer::AnimProperty::Visibility:
    case ImmImporter::Layer::AnimProperty::Loop:
        value.boolValue = key.mValue.mBool ? 1 : 0;
        break;
    case ImmImporter::Layer::AnimProperty::Action:
    case ImmImporter::Layer::AnimProperty::Offset:
        value.uintValue = key.mValue.mInt;
        break;
    case ImmImporter::Layer::AnimProperty::Opacity:
        value.floatValue = key.mValue.mFloat;
        break;
    case ImmImporter::Layer::AnimProperty::DrawInTime:
        value.doubleValue = key.mValue.mDouble;
        break;
    default:
        if (channel == ImmImporter::Layer::AnimProperty::Position || channel == ImmImporter::Layer::AnimProperty::Transform)
        {
            value.tx = static_cast<float>(key.mValue.mTransform.mTranslation.x);
            value.ty = static_cast<float>(key.mValue.mTransform.mTranslation.y);
            value.tz = static_cast<float>(key.mValue.mTransform.mTranslation.z);
        }
        if (channel == ImmImporter::Layer::AnimProperty::Rotation || channel == ImmImporter::Layer::AnimProperty::Transform)
        {
            value.qx = static_cast<float>(key.mValue.mTransform.mRotation.x);
            value.qy = static_cast<float>(key.mValue.mTransform.mRotation.y);
            value.qz = static_cast<float>(key.mValue.mTransform.mRotation.z);
            value.qw = static_cast<float>(key.mValue.mTransform.mRotation.w);
        }
        if (channel == ImmImporter::Layer::AnimProperty::Scale || channel == ImmImporter::Layer::AnimProperty::Transform)
            value.scale = static_cast<float>(key.mValue.mTransform.mScale);
        if (channel == ImmImporter::Layer::AnimProperty::Transform)
            value.transformFlip = static_cast<int32_t>(key.mValue.mTransform.mFlip);
        break;
    }
    *keyOut = value;
    return IMM_AUTHORING_OK;
}

static bool iAuthoringKeyTime(double seconds, ImmCore::piTick & time)
{
    if (!std::isfinite(seconds) || seconds < 0.0)
        return false;
    // KeyGet divides integer ticks by 12600. Multiplying its double result
    // back can fall just below the original tick (24 fps frame 13 is one case).
    // Round at this authoring boundary; playback's global truncation is unchanged.
    const double ticks = std::round(seconds * static_cast<double>(ImmCore::piTick::FromOneSecond()));
    // double(INT64_MAX) is 2^63, so the exclusive bound also prevents an
    // undefined out-of-range integer conversion at the representable limit.
    if (!std::isfinite(ticks) || ticks >= static_cast<double>(INT64_MAX))
        return false;
    time = ImmCore::piTick(static_cast<int64_t>(ticks));
    return true;
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_KeySet(
    int32_t docId, int32_t layerId, const ImmAuthoringKey *key)
{
    if (layerId < 0 || key == nullptr)
        return IMM_AUTHORING_INVALID_ARGUMENT;
    if (key->structVersion != IMM_AUTHORING_STRUCT_VERSION_1)
        return IMM_AUTHORING_UNSUPPORTED;
    if (key->structSize < sizeof(ImmAuthoringKey))
        return IMM_AUTHORING_INVALID_ARGUMENT;
    uint64_t doublePayloadBits = 0;
    memcpy(&doublePayloadBits, &key->doubleValue, sizeof(doublePayloadBits));
    ImmCore::piTick keyTime(0);
    if (!iAuthoringKeyTime(key->timeSeconds, keyTime) ||
        (key->property != IMM_AUTHORING_ANIM_PROPERTY_DRAW_IN_TIME && doublePayloadBits != 0) ||
        key->transformFlip < 0 || key->transformFlip > 3)
        return IMM_AUTHORING_INVALID_ARGUMENT;
    if (key->interpolation < IMM_AUTHORING_INTERPOLATION_NONE ||
        key->interpolation > IMM_AUTHORING_INTERPOLATION_AUTO)
        return IMM_AUTHORING_INVALID_ARGUMENT;

    ImmImporter::Layer::AnimProperty property;
    ImmImporter::Layer::AnimValue value;
    value.init();
    switch (key->property)
    {
    case IMM_AUTHORING_ANIM_PROPERTY_ACTION:
        if (key->uintValue >= static_cast<uint32_t>(ImmImporter::Layer::AnimAction::MAX) ||
            key->boolValue != 0 || key->interpolation != IMM_AUTHORING_INTERPOLATION_NONE)
            return IMM_AUTHORING_INVALID_ARGUMENT;
        property = ImmImporter::Layer::AnimProperty::Action;
        value.mInt = key->uintValue;
        break;
    case IMM_AUTHORING_ANIM_PROPERTY_VISIBILITY:
        if ((key->boolValue != 0 && key->boolValue != 1) ||
            key->interpolation != IMM_AUTHORING_INTERPOLATION_NONE)
            return IMM_AUTHORING_INVALID_ARGUMENT;
        property = ImmImporter::Layer::AnimProperty::Visibility;
        value.mBool = key->boolValue != 0;
        break;
    case IMM_AUTHORING_ANIM_PROPERTY_OPACITY:
        if (!std::isfinite(key->floatValue) || key->floatValue < 0.0f ||
            key->floatValue > 1.0f)
            return IMM_AUTHORING_INVALID_ARGUMENT;
        property = ImmImporter::Layer::AnimProperty::Opacity;
        value.mFloat = key->floatValue;
        break;
    case IMM_AUTHORING_ANIM_PROPERTY_DRAW_IN_TIME:
        if (!std::isfinite(key->doubleValue) || key->doubleValue < 0.0)
            return IMM_AUTHORING_INVALID_ARGUMENT;
        property = ImmImporter::Layer::AnimProperty::DrawInTime;
        value.mDouble = key->doubleValue;
        break;
    case IMM_AUTHORING_ANIM_PROPERTY_LOOP:
        if ((key->boolValue != 0 && key->boolValue != 1) ||
            key->interpolation != IMM_AUTHORING_INTERPOLATION_NONE)
            return IMM_AUTHORING_INVALID_ARGUMENT;
        property = ImmImporter::Layer::AnimProperty::Loop;
        value.mBool = key->boolValue != 0;
        break;
    case IMM_AUTHORING_ANIM_PROPERTY_OFFSET:
        if (key->interpolation != IMM_AUTHORING_INTERPOLATION_NONE)
            return IMM_AUTHORING_INVALID_ARGUMENT;
        property = ImmImporter::Layer::AnimProperty::Offset;
        value.mInt = key->uintValue;
        break;
    case IMM_AUTHORING_ANIM_PROPERTY_TRANSFORM:
    {
        if (!std::isfinite(key->tx) || !std::isfinite(key->ty) ||
            !std::isfinite(key->tz) || !std::isfinite(key->qx) ||
            !std::isfinite(key->qy) || !std::isfinite(key->qz) ||
            !std::isfinite(key->qw) || !std::isfinite(key->scale) || key->scale <= 0.0f)
            return IMM_AUTHORING_INVALID_ARGUMENT;
        const double quaternionLengthSquared =
            static_cast<double>(key->qx) * key->qx +
            static_cast<double>(key->qy) * key->qy +
            static_cast<double>(key->qz) * key->qz +
            static_cast<double>(key->qw) * key->qw;
        if (std::fabs(quaternionLengthSquared - 1.0) > 0.001)
            return IMM_AUTHORING_INVALID_ARGUMENT;
        property = ImmImporter::Layer::AnimProperty::Transform;
        value.mTransform = ImmCore::trans3d(
            ImmCore::quatd(key->qx, key->qy, key->qz, key->qw), key->scale,
            static_cast<ImmCore::flip3>(key->transformFlip), ImmCore::vec3d(key->tx, key->ty, key->tz));
        break;
    }
    default:
        return IMM_AUTHORING_UNSUPPORTED;
    }

    try
    {
        return iPlayer().QueueAnimationKey(
            docId, static_cast<uint32_t>(layerId), property,
            keyTime, value,
            static_cast<ImmImporter::Layer::InterpolationType>(key->interpolation));
    }
    catch (const std::bad_alloc &)
    {
        return IMM_AUTHORING_OUT_OF_MEMORY;
    }
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_KeyRemove(
    int32_t docId, int32_t layerId, int32_t propertyValue, double timeSeconds)
{
    if (layerId < 0)
        return IMM_AUTHORING_INVALID_ARGUMENT;
    ImmCore::piTick keyTime(0);
    if (!iAuthoringKeyTime(timeSeconds, keyTime))
        return IMM_AUTHORING_INVALID_ARGUMENT;

    ImmImporter::Layer::AnimProperty property;
    switch (propertyValue)
    {
    case IMM_AUTHORING_ANIM_PROPERTY_ACTION:
        property = ImmImporter::Layer::AnimProperty::Action;
        break;
    case IMM_AUTHORING_ANIM_PROPERTY_VISIBILITY:
        property = ImmImporter::Layer::AnimProperty::Visibility;
        break;
    case IMM_AUTHORING_ANIM_PROPERTY_OPACITY:
        property = ImmImporter::Layer::AnimProperty::Opacity;
        break;
    case IMM_AUTHORING_ANIM_PROPERTY_DRAW_IN_TIME:
        property = ImmImporter::Layer::AnimProperty::DrawInTime;
        break;
    case IMM_AUTHORING_ANIM_PROPERTY_LOOP:
        property = ImmImporter::Layer::AnimProperty::Loop;
        break;
    case IMM_AUTHORING_ANIM_PROPERTY_OFFSET:
        property = ImmImporter::Layer::AnimProperty::Offset;
        break;
    case IMM_AUTHORING_ANIM_PROPERTY_TRANSFORM:
        property = ImmImporter::Layer::AnimProperty::Transform;
        break;
    default:
        return IMM_AUTHORING_UNSUPPORTED;
    }

    try
    {
        return iPlayer().QueueAnimationKeyRemoval(
            docId, static_cast<uint32_t>(layerId), property,
            keyTime);
    }
    catch (const std::bad_alloc &)
    {
        return IMM_AUTHORING_OUT_OF_MEMORY;
    }
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_SetInitialSpawnArea(
    int32_t docId, int32_t layerId)
{
    if (layerId < 0)
        return IMM_AUTHORING_INVALID_ARGUMENT;
    try
    {
        return iPlayer().QueueInitialSpawnArea(docId, static_cast<uint32_t>(layerId));
    }
    catch (const std::bad_alloc &)
    {
        return IMM_AUTHORING_OUT_OF_MEMORY;
    }
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_GetSpawnAreaLayerId(
    int32_t docId, int32_t index)
{
    if (iRequireAttachedAuthoringDocument(docId) != IMM_AUTHORING_OK || index < -1) return -1;
    if (index == -1) return iPlayer().GetInitialSpawnAreaLayerId(docId, true);
    ImmPlayer::Document::SpawnAreaInfo info{};
    return iPlayer().GetSpawnAreaInfoSnapshot(info, docId, index) ? info.mLayerId : -1;
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_SpawnAreaSetThumbnail(
    int32_t docId, int32_t layerId, const uint8_t * png, uint32_t byteCount)
{
    if (layerId < 0 || !png || byteCount < 33 || byteCount > 4u * 1024 * 1024 ||
        memcmp(png, "\x89PNG\r\n\x1a\n\0\0\0\rIHDR", 16) != 0)
        return IMM_AUTHORING_INVALID_ARGUMENT;
    // Bound decoded memory before passing the image to the platform decoder.
    auto validDimension = [](const uint8_t * p) {
        const unsigned size = (unsigned(p[2]) << 8) | p[3];
        return !p[0] && !p[1] && size > 0 && size <= 1024;
    };
    if (!validDimension(png + 16) || !validDimension(png + 20) || png[24] > 8)
        return IMM_AUTHORING_INVALID_ARGUMENT;
    const int state = iRequireAttachedAuthoringDocument(docId);
    if (state != IMM_AUTHORING_OK) return state;
    try
    {
        auto image = std::make_shared<LayerSpawnArea::Thumbnail>();
        image->png.assign(png, png + byteCount);
        piTArray<uint8_t> borrowed;
        borrowed.Init(0, false);
        borrowed.Set(image->png.data(), byteCount);
        borrowed.SetLength(byteCount);
        if (!image->pixels.ReadFromMemory(&borrowed, L"png"))
            return IMM_AUTHORING_INVALID_ARGUMENT;
        return iPlayer().QueueSpawnArea(docId, static_cast<uint32_t>(layerId), {},
            LayerSpawnArea::TrackingLevel::Eye, trans3d::identity(), std::move(image));
    }
    catch (const std::bad_alloc &) { return IMM_AUTHORING_OUT_OF_MEMORY; }
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_SpawnAreaSet(
    int32_t docId, int32_t layerId, const ImmAuthoringSpawnArea * spawnArea)
{
    if (layerId < 0 || spawnArea == nullptr)
        return IMM_AUTHORING_INVALID_ARGUMENT;
    if (spawnArea->structVersion != IMM_AUTHORING_STRUCT_VERSION_1)
        return IMM_AUTHORING_UNSUPPORTED;
    if (spawnArea->structSize < sizeof(ImmAuthoringSpawnArea) ||
        spawnArea->reserved0 != 0 || spawnArea->reserved1[0] != 0 ||
        spawnArea->reserved1[1] != 0 || spawnArea->reserved1[2] != 0 ||
        spawnArea->reserved1[3] != 0)
        return IMM_AUTHORING_INVALID_ARGUMENT;
    constexpr uint32_t supportedTranslationMask = IMM_AUTHORING_SPAWN_TRANSLATION_X |
        IMM_AUTHORING_SPAWN_TRANSLATION_Y | IMM_AUTHORING_SPAWN_TRANSLATION_Z;
    if ((spawnArea->translationMask & ~supportedTranslationMask) != 0 ||
        (spawnArea->trackingLevel != IMM_AUTHORING_SPAWN_TRACKING_FLOOR &&
            spawnArea->trackingLevel != IMM_AUTHORING_SPAWN_TRACKING_EYE))
        return IMM_AUTHORING_INVALID_ARGUMENT;
    const float values[] = {
        spawnArea->sphereX, spawnArea->sphereY, spawnArea->sphereZ,
        spawnArea->sphereRadius, spawnArea->boxMinX, spawnArea->boxMinY,
        spawnArea->boxMinZ, spawnArea->boxMaxX, spawnArea->boxMaxY,
        spawnArea->boxMaxZ, spawnArea->tx, spawnArea->ty, spawnArea->tz,
        spawnArea->qx, spawnArea->qy, spawnArea->qz, spawnArea->qw,
        spawnArea->scale };
    for (float value : values)
        if (!std::isfinite(value))
            return IMM_AUTHORING_INVALID_ARGUMENT;

    ImmImporter::LayerSpawnArea::Volume volume = {};
    if (spawnArea->volumeType == IMM_AUTHORING_SPAWN_VOLUME_SPHERE)
    {
        if (spawnArea->sphereRadius <= 0.0f)
            return IMM_AUTHORING_INVALID_ARGUMENT;
        volume.mType = ImmImporter::LayerSpawnArea::Volume::Type::Sphere;
        volume.mShape.mSphere = ImmCore::vec4(
            spawnArea->sphereX, spawnArea->sphereY, spawnArea->sphereZ,
            spawnArea->sphereRadius);
    }
    else if (spawnArea->volumeType == IMM_AUTHORING_SPAWN_VOLUME_BOX)
    {
        if (spawnArea->boxMinX >= spawnArea->boxMaxX ||
            spawnArea->boxMinY >= spawnArea->boxMaxY ||
            spawnArea->boxMinZ >= spawnArea->boxMaxZ)
            return IMM_AUTHORING_INVALID_ARGUMENT;
        volume.mType = ImmImporter::LayerSpawnArea::Volume::Type::Box;
        volume.mShape.mBox = ImmCore::bound3(
            ImmCore::vec3(spawnArea->boxMinX, spawnArea->boxMinY, spawnArea->boxMinZ),
            ImmCore::vec3(spawnArea->boxMaxX, spawnArea->boxMaxY, spawnArea->boxMaxZ));
    }
    else
    {
        return IMM_AUTHORING_UNSUPPORTED;
    }
    volume.mAllowTranslationX =
        (spawnArea->translationMask & IMM_AUTHORING_SPAWN_TRANSLATION_X) != 0;
    volume.mAllowTranslationY =
        (spawnArea->translationMask & IMM_AUTHORING_SPAWN_TRANSLATION_Y) != 0;
    volume.mAllowTranslationZ =
        (spawnArea->translationMask & IMM_AUTHORING_SPAWN_TRANSLATION_Z) != 0;

    const double quaternionLengthSquared =
        static_cast<double>(spawnArea->qx) * spawnArea->qx +
        static_cast<double>(spawnArea->qy) * spawnArea->qy +
        static_cast<double>(spawnArea->qz) * spawnArea->qz +
        static_cast<double>(spawnArea->qw) * spawnArea->qw;
    if (spawnArea->scale <= 0.0f || std::fabs(quaternionLengthSquared - 1.0) > 0.001)
        return IMM_AUTHORING_INVALID_ARGUMENT;
    const ImmCore::trans3d transform(
        ImmCore::quatd(spawnArea->qx, spawnArea->qy, spawnArea->qz, spawnArea->qw),
        spawnArea->scale, ImmCore::flip3::N,
        ImmCore::vec3d(spawnArea->tx, spawnArea->ty, spawnArea->tz));
    try
    {
        return iPlayer().QueueSpawnArea(
            docId, static_cast<uint32_t>(layerId), volume,
            static_cast<ImmImporter::LayerSpawnArea::TrackingLevel>(
                spawnArea->trackingLevel),
            transform);
    }
    catch (const std::bad_alloc &)
    {
        return IMM_AUTHORING_OUT_OF_MEMORY;
    }
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_SpawnAreaGet(
    int32_t docId, int32_t layerId, ImmAuthoringSpawnArea * spawnAreaOut)
{
    if (layerId < 0 || spawnAreaOut == nullptr)
        return IMM_AUTHORING_INVALID_ARGUMENT;
    if (spawnAreaOut->structVersion != IMM_AUTHORING_STRUCT_VERSION_1)
        return IMM_AUTHORING_UNSUPPORTED;
    if (spawnAreaOut->structSize < sizeof(ImmAuthoringSpawnArea))
        return IMM_AUTHORING_INVALID_ARGUMENT;
    const int32_t stateResult = iRequireAttachedAuthoringDocument(docId);
    if (stateResult != IMM_AUTHORING_OK)
        return stateResult;

    Player::SpawnAreaDiagnostics diagnostics;
    if (!iPlayer().GetSpawnAreaDiagnostics(docId, layerId, diagnostics))
        return IMM_AUTHORING_NOT_FOUND;
    const ImmImporter::LayerSpawnArea::Volume & volume = diagnostics.volume;
    spawnAreaOut->volumeType = volume.mType ==
        ImmImporter::LayerSpawnArea::Volume::Type::Sphere ?
        IMM_AUTHORING_SPAWN_VOLUME_SPHERE : IMM_AUTHORING_SPAWN_VOLUME_BOX;
    spawnAreaOut->trackingLevel = diagnostics.tracking ==
        ImmImporter::LayerSpawnArea::TrackingLevel::Floor ?
        IMM_AUTHORING_SPAWN_TRACKING_FLOOR : IMM_AUTHORING_SPAWN_TRACKING_EYE;
    spawnAreaOut->translationMask =
        (volume.mAllowTranslationX ? IMM_AUTHORING_SPAWN_TRANSLATION_X : 0) |
        (volume.mAllowTranslationY ? IMM_AUTHORING_SPAWN_TRANSLATION_Y : 0) |
        (volume.mAllowTranslationZ ? IMM_AUTHORING_SPAWN_TRANSLATION_Z : 0);
    spawnAreaOut->reserved0 = 0;
    spawnAreaOut->sphereX = 0.0f;
    spawnAreaOut->sphereY = 0.0f;
    spawnAreaOut->sphereZ = 0.0f;
    spawnAreaOut->sphereRadius = 0.0f;
    spawnAreaOut->boxMinX = 0.0f;
    spawnAreaOut->boxMinY = 0.0f;
    spawnAreaOut->boxMinZ = 0.0f;
    spawnAreaOut->boxMaxX = 0.0f;
    spawnAreaOut->boxMaxY = 0.0f;
    spawnAreaOut->boxMaxZ = 0.0f;
    if (volume.mType == ImmImporter::LayerSpawnArea::Volume::Type::Sphere)
    {
        spawnAreaOut->sphereX = volume.mShape.mSphere.x;
        spawnAreaOut->sphereY = volume.mShape.mSphere.y;
        spawnAreaOut->sphereZ = volume.mShape.mSphere.z;
        spawnAreaOut->sphereRadius = volume.mShape.mSphere.w;
    }
    else
    {
        spawnAreaOut->boxMinX = volume.mShape.mBox.mMinX;
        spawnAreaOut->boxMinY = volume.mShape.mBox.mMinY;
        spawnAreaOut->boxMinZ = volume.mShape.mBox.mMinZ;
        spawnAreaOut->boxMaxX = volume.mShape.mBox.mMaxX;
        spawnAreaOut->boxMaxY = volume.mShape.mBox.mMaxY;
        spawnAreaOut->boxMaxZ = volume.mShape.mBox.mMaxZ;
    }
    const ImmCore::trans3d & transform = diagnostics.transform;
    spawnAreaOut->tx = static_cast<float>(transform.mTranslation.x);
    spawnAreaOut->ty = static_cast<float>(transform.mTranslation.y);
    spawnAreaOut->tz = static_cast<float>(transform.mTranslation.z);
    spawnAreaOut->qx = static_cast<float>(transform.mRotation.x);
    spawnAreaOut->qy = static_cast<float>(transform.mRotation.y);
    spawnAreaOut->qz = static_cast<float>(transform.mRotation.z);
    spawnAreaOut->qw = static_cast<float>(transform.mRotation.w);
    spawnAreaOut->scale = static_cast<float>(transform.mScale);
    spawnAreaOut->reserved1[0] = 0;
    spawnAreaOut->reserved1[1] = 0;
    spawnAreaOut->reserved1[2] = 0;
    spawnAreaOut->reserved1[3] = 0;
    return IMM_AUTHORING_OK;
}

#include "paint_save.h"

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_PaintSaveVersion(void)
{
    return 2;
}

static int32_t iSaveImm(int32_t docId, uint64_t expectedRevision, bool publish, uint32_t flags,
    const uint8_t **bytes, uint64_t *size, const uint32_t *excluded = nullptr, uint32_t count = 0)
{
    if (!bytes || !size) return IMM_AUTHORING_INVALID_ARGUMENT;
    *bytes = nullptr;
    *size = 0;
    const int state = iRequireAttachedAuthoringDocument(docId);
    if (state != IMM_AUTHORING_OK) return state;
    try
    {
        if (flags & ~(IMM_PUBLISH_CAMERAS | IMM_PUBLISH_MODELS)) return IMM_AUTHORING_INVALID_ARGUMENT;
        ImmPlayer::Document::PaintSave snapshot;
        snapshot.publish = publish;
        if (count)
        {
            if (!excluded || count > INT32_MAX) return IMM_AUTHORING_INVALID_ARGUMENT;
            snapshot.excludedViewpoints.assign(excluded, excluded + count);
            std::sort(snapshot.excludedViewpoints.begin(), snapshot.excludedViewpoints.end());
        }
        snapshot.includeCameras = (flags & IMM_PUBLISH_CAMERAS) != 0;
        snapshot.includeModels = (flags & IMM_PUBLISH_MODELS) != 0;
        int result = iPlayer().CapturePaintSave(docId, expectedRevision, snapshot);
        if (result) return result;
        ImmPaintSave::Bytes output;
        result = ImmPaintSave::encode(snapshot, output);
        if (result) return result;
        snapshot = {};
        auto *copy = new uint8_t[output.size()];
        memcpy(copy, output.data(), output.size());
        *bytes = copy;
        *size = output.size();
        return IMM_AUTHORING_OK;
    }
    catch (const std::bad_alloc &) { return IMM_AUTHORING_OUT_OF_MEMORY; }
    catch (...) { return IMM_AUTHORING_VALIDATION_FAILED; }
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_SavePaintToMemory(
    int32_t docId, uint64_t expectedRevision, const uint8_t **bytes, uint64_t *size)
{
    return iSaveImm(docId, expectedRevision, false, IMM_PUBLISH_CAMERAS | IMM_PUBLISH_MODELS, bytes, size);
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_PublishImmV1(
    int32_t docId, uint64_t expectedRevision, uint32_t flags, const uint8_t **bytes, uint64_t *size)
{
    return iSaveImm(docId, expectedRevision, true, flags, bytes, size);
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_PublishImmV2(
    int32_t docId, uint64_t expectedRevision, uint32_t flags, const uint32_t *excluded,
    uint32_t count, const uint8_t **bytes, uint64_t *size)
{
    return iSaveImm(docId, expectedRevision, true, flags, bytes, size, excluded, count);
}

extern "C" void UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_ReleasePaintSave(const uint8_t *bytes)
{
    delete[] bytes;
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_SetGripMask(
    int32_t docId, int32_t layerId, uint64_t drawingId, uint64_t revision, const uint32_t * strokes, uint32_t count)
{
    if (count && (!strokes || layerId < 0 || !drawingId)) return IMM_AUTHORING_INVALID_ARGUMENT;
    const auto state = iRequireAttachedAuthoringDocument(docId);
    if (state != IMM_AUTHORING_OK) return state;
    try { return iPlayer().SetGripMask(docId, static_cast<uint32_t>(layerId), drawingId, revision, strokes, count); }
    catch (const std::bad_alloc &) { return IMM_AUTHORING_OUT_OF_MEMORY; }
}

static_assert(sizeof(ImmStrokeQueryV1) == 84 && sizeof(ImmStrokeHitV1) == 40 &&
              sizeof(ImmStrokeQueryStatsV1) == 24, "Stroke query ABI changed");

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_QueryStrokesV1(
    int32_t docId, int32_t layerId, uint64_t drawingId, uint64_t revision, const ImmStrokeQueryV1 *query,
    ImmStrokeHitV1 *hits, uint32_t capacity, ImmStrokeQueryStatsV1 *stats)
{
    if (!stats || !query || layerId < 0 || (capacity && !hits)) return IMM_AUTHORING_INVALID_ARGUMENT;
    *stats = {};
    try { return iPlayer().QueryStrokes(docId, layerId, drawingId, revision, *query, hits, capacity, *stats); }
    catch (const std::bad_alloc &) { return IMM_AUTHORING_OUT_OF_MEMORY; }
    catch (...) { return IMM_AUTHORING_VALIDATION_FAILED; }
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_DrawingReadStroke(
    int32_t docId, int32_t layerId, uint64_t drawingId, uint64_t expectedRevision,
    uint32_t index, ImmAuthoringStrokeInfo *info, uint32_t capacity, ImmAuthoringPoint *points)
{
    uint32_t ignored = 0;
    return ImmAuthoring_DrawingReadStrokeV2(docId, layerId, drawingId, expectedRevision,
        index, info, capacity, points, &ignored);
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_DrawingReadStrokeV2(
    int32_t docId, int32_t layerId, uint64_t drawingId, uint64_t expectedRevision,
    uint32_t index, ImmAuthoringStrokeInfo *info, uint32_t capacity, ImmAuthoringPoint *points, uint32_t *sourceId)
{
    if (!sourceId || !info || info->structSize != sizeof(*info) || info->structVersion != 1 ||
        layerId < 0 || !drawingId || (capacity && !points))
        return IMM_AUTHORING_INVALID_ARGUMENT;
    const auto state = iRequireAttachedAuthoringDocument(docId);
    if (state != IMM_AUTHORING_OK) return state;
    try
    {
        ImmPlayer::Document::StrokeSnapshot snapshot;
        const int result = iPlayer().ReadStroke(docId, layerId, drawingId, expectedRevision, index, capacity, snapshot);
        if (result) return result;
        *sourceId = snapshot.geometry.mSourceId;
        *info = {sizeof(*info), 1, snapshot.strokeCount, snapshot.pointCount,
            static_cast<int32_t>(snapshot.geometry.mBrush), static_cast<int32_t>(snapshot.geometry.mVisibility),
            static_cast<int32_t>(snapshot.colorSpace), snapshot.flipped ? 1 : 0, snapshot.biggestStroke};
        for (const auto &p : snapshot.geometry.mPoints)
        {
            *points++ = {p.mPos.x, p.mPos.y, p.mPos.z, p.mNor.x, p.mNor.y, p.mNor.z,
                p.mDir.x, p.mDir.y, p.mDir.z, p.mCol.x, p.mCol.y, p.mCol.z,
                p.mAlpha, p.mWidth, p.mLength, p.mTime};
        }
        return IMM_AUTHORING_OK;
    }
    catch (const std::bad_alloc &) { return IMM_AUTHORING_OUT_OF_MEMORY; }
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_DrawingGetHandle(
    int32_t docId, int32_t layerId, int32_t drawingIndex, uint64_t *drawingIdOut)
{
    if (drawingIdOut == nullptr || layerId < 0 || drawingIndex < 0)
        return IMM_AUTHORING_INVALID_ARGUMENT;
    const int32_t stateResult = iRequireAttachedAuthoringDocument(docId);
    if (stateResult != IMM_AUTHORING_OK)
        return stateResult;
    uint64_t drawingId = 0;
    if (!iPlayer().GetDrawingHandle(docId, layerId, drawingIndex, drawingId))
        return IMM_AUTHORING_NOT_FOUND;
    *drawingIdOut = drawingId;
    return IMM_AUTHORING_OK;
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_DrawingCreate(
    int32_t docId, int32_t layerId, uint64_t *drawingIdOut)
{
    if (layerId < 0 || drawingIdOut == nullptr)
        return IMM_AUTHORING_INVALID_ARGUMENT;
    try
    {
        uint64_t drawingId = 0;
        const int32_t result = iPlayer().QueueDrawingCreation(
            docId, static_cast<uint32_t>(layerId), drawingId);
        if (result == IMM_AUTHORING_OK)
            *drawingIdOut = drawingId;
        return result;
    }
    catch (const std::bad_alloc &)
    {
        return IMM_AUTHORING_OUT_OF_MEMORY;
    }
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_DrawingDestroy(
    int32_t docId, int32_t layerId, uint64_t drawingId)
{
    if (layerId < 0 || drawingId == 0)
        return IMM_AUTHORING_INVALID_ARGUMENT;
    return iPlayer().QueueDrawingDeletion(
        docId, static_cast<uint32_t>(layerId), drawingId);
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_DrawingAdd(
    int32_t docId, int32_t layerId, int32_t brush, int32_t visible,
    const ImmAuthoringPoint *points, int32_t numPoints, float biggestStroke, int32_t colorSpace,
    int32_t frameIndex, int32_t *drawingIndexOut)
{
    (void)docId; (void)layerId; (void)brush; (void)visible; (void)points;
    (void)numPoints; (void)biggestStroke; (void)colorSpace; (void)frameIndex;
    (void)drawingIndexOut;
    return IMM_AUTHORING_UNSUPPORTED; // creation needs reserved handles and replacement-layer preparation
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_FrameSet(
    int32_t docId, int32_t layerId, int32_t frameIndex, int32_t drawingIndex)
{
    (void)docId; (void)layerId; (void)frameIndex; (void)drawingIndex;
    return IMM_AUTHORING_UNSUPPORTED;
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_FrameGetDrawingHandle(
    int32_t docId, int32_t layerId, int32_t frameIndex, uint64_t *drawingIdOut)
{
    if (drawingIdOut == nullptr || layerId < 0 || frameIndex < 0)
        return IMM_AUTHORING_INVALID_ARGUMENT;
    const int32_t stateResult = iRequireAttachedAuthoringDocument(docId);
    if (stateResult != IMM_AUTHORING_OK)
        return stateResult;
    uint64_t drawingId = 0;
    if (!iPlayer().GetFrameDrawingHandle(docId, layerId, frameIndex, drawingId))
        return IMM_AUTHORING_NOT_FOUND;
    *drawingIdOut = drawingId;
    return IMM_AUTHORING_OK;
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_FrameSetHandle(
    int32_t docId, int32_t layerId, int32_t frameIndex, uint64_t drawingId)
{
    if (layerId < 0 || frameIndex < 0 || drawingId == 0)
        return IMM_AUTHORING_INVALID_ARGUMENT;
    return iPlayer().QueueFrameMapping(docId, static_cast<uint32_t>(layerId),
        static_cast<uint32_t>(frameIndex), drawingId);
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_FrameSequenceSetHandles(
    int32_t docId, int32_t layerId, const uint64_t * drawingIds, uint32_t frameCount)
{
    if (layerId < 0 || frameCount > IMM_AUTHORING_MAX_FRAMES_PER_SEQUENCE ||
        (frameCount > 0 && drawingIds == nullptr))
        return IMM_AUTHORING_INVALID_ARGUMENT;
    try
    {
        std::vector<uint64_t> handles;
        if (frameCount > 0)
            handles.assign(drawingIds, drawingIds + frameCount);
        return iPlayer().QueueFrameSequence(docId, static_cast<uint32_t>(layerId), std::move(handles));
    }
    catch (const std::bad_alloc &)
    {
        return IMM_AUTHORING_OUT_OF_MEMORY;
    }
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_DrawingSetStrokeColors(
    int32_t docId, int32_t layerId, uint64_t drawingId, uint64_t expectedRevision, uint32_t strokeIndex,
    uint32_t pointCount, const float *rgba)
{
    if (pointCount > IMM_AUTHORING_MAX_POINTS_PER_ELEMENT)
        return IMM_AUTHORING_INVALID_ARGUMENT;
    const ImmAuthoringStrokeColorEdit edit{strokeIndex, pointCount};
    return ImmAuthoring_DrawingSetStrokeColorBatch(docId, layerId, drawingId, expectedRevision,
        1, &edit, pointCount * 4, rgba);
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_DrawingSetStrokeColorBatch(
    int32_t docId, int32_t layerId, uint64_t drawingId, uint64_t expectedRevision, uint32_t editCount,
    const ImmAuthoringStrokeColorEdit *edits, uint32_t rgbaCount, const float *rgba)
{
    if (layerId < 0 || drawingId == 0 || edits == nullptr || rgba == nullptr || editCount == 0 ||
        editCount > IMM_AUTHORING_MAX_ELEMENTS_PER_DRAWING || rgbaCount > IMM_AUTHORING_MAX_POINTS_PER_DRAWING * 4)
        return IMM_AUTHORING_INVALID_ARGUMENT;
    size_t required = 0;
    for (uint32_t i = 0; i < editCount; ++i)
    {
        if (edits[i].pointCount < IMM_AUTHORING_MIN_POINTS_PER_ELEMENT ||
            edits[i].pointCount > IMM_AUTHORING_MAX_POINTS_PER_ELEMENT)
            return IMM_AUTHORING_INVALID_ARGUMENT;
        required += size_t(edits[i].pointCount) * 4;
    }
    if (required != rgbaCount)
        return IMM_AUTHORING_INVALID_ARGUMENT;
    for (uint32_t i = 0; i < rgbaCount; ++i)
        if (!(rgba[i] >= 0.0f && rgba[i] <= 1.0f))
            return IMM_AUTHORING_VALIDATION_FAILED;
    try
    {
        std::vector<ImmPlayer::StrokeColorEdit> pending;
        pending.reserve(editCount);
        const float *colors = rgba;
        for (uint32_t i = 0; i < editCount; ++i)
        {
            const float *end = colors + size_t(edits[i].pointCount) * 4;
            pending.push_back({edits[i].strokeIndex, std::vector<float>(colors, end)});
            colors = end;
        }
        std::sort(pending.begin(), pending.end(), [](const auto &a, const auto &b) {
            return a.strokeIndex < b.strokeIndex;
        });
        for (size_t i = 1; i < pending.size(); ++i)
            if (pending[i - 1].strokeIndex == pending[i].strokeIndex)
                return IMM_AUTHORING_INVALID_ARGUMENT;
        return iPlayer().QueueStrokeColors(docId, layerId, drawingId, expectedRevision, std::move(pending));
    }
    catch (const std::bad_alloc &)
    {
        return IMM_AUTHORING_OUT_OF_MEMORY;
    }
}

static int32_t iQueueAuthoringGeometry(int32_t docId, int32_t layerId, uint64_t drawingId,
    const ImmAuthoringDrawingGeometry *geometry, ImmPlayer::Document::GeometryEditMode mode,
    uint64_t expectedRevision, const uint32_t *strokeIndices = nullptr,
    std::vector<uint32_t> removed = {})
{
    if (layerId < 0 || drawingId == 0 || geometry == nullptr)
        return IMM_AUTHORING_INVALID_ARGUMENT;
    if (geometry->structVersion != IMM_AUTHORING_STRUCT_VERSION_1)
        return IMM_AUTHORING_UNSUPPORTED;
    if (geometry->structSize < sizeof(ImmAuthoringDrawingGeometry) ||
        geometry->elementCount > IMM_AUTHORING_MAX_ELEMENTS_PER_DRAWING ||
        (geometry->elementCount == 0 ? mode != ImmPlayer::Document::GeometryEditMode::Replace :
            geometry->elements == nullptr) ||
        geometry->reserved0 != 0 || geometry->reserved1 != 0 ||
        ((mode == ImmPlayer::Document::GeometryEditMode::ReplaceStrokes ||
          mode == ImmPlayer::Document::GeometryEditMode::Section) && !strokeIndices) ||
        (mode == ImmPlayer::Document::GeometryEditMode::Append && geometry->elementCount != 1))
        return IMM_AUTHORING_INVALID_ARGUMENT;
    if (geometry->colorSpace < static_cast<int32_t>(ImmImporter::Drawing::ColorSpace::Linear) ||
        geometry->colorSpace > static_cast<int32_t>(ImmImporter::Drawing::ColorSpace::Gamma) ||
        (geometry->flipped != 0 && geometry->flipped != 1))
        return IMM_AUTHORING_INVALID_ARGUMENT;

    try
    {
        float biggestStroke = geometry->biggestStroke;
        float maximumPointWidth = 0.0f;
        uint64_t totalPoints = 0;
        std::vector<ImmPlayer::Document::AuthoringElementGeometry> elements;
        elements.reserve(geometry->elementCount);

        for (uint32_t elementIndex = 0; elementIndex < geometry->elementCount; elementIndex++)
        {
            const ImmAuthoringElementGeometry &sourceElement = geometry->elements[elementIndex];
            if (sourceElement.structVersion != IMM_AUTHORING_STRUCT_VERSION_1 && sourceElement.structVersion != 2)
                return IMM_AUTHORING_UNSUPPORTED;
            if (sourceElement.structSize < sizeof(ImmAuthoringElementGeometry) ||
                (sourceElement.structVersion == 1 && sourceElement.reserved != 0) || sourceElement.points == nullptr ||
                sourceElement.pointCount < IMM_AUTHORING_MIN_POINTS_PER_ELEMENT ||
                sourceElement.pointCount > IMM_AUTHORING_MAX_POINTS_PER_ELEMENT)
                return IMM_AUTHORING_INVALID_ARGUMENT;
            if (sourceElement.brush <= static_cast<int32_t>(ImmImporter::Element::BrushSectionType::Point) ||
                sourceElement.brush >= static_cast<int32_t>(ImmImporter::Element::BrushSectionType::Count))
                return IMM_AUTHORING_UNSUPPORTED; // point sections are not representable in the paint exporter or runtime
            if (sourceElement.visibility < static_cast<int32_t>(ImmImporter::Element::VisibilityType::FadePow2) ||
                sourceElement.visibility > static_cast<int32_t>(ImmImporter::Element::VisibilityType::Always))
                return IMM_AUTHORING_INVALID_ARGUMENT;

            totalPoints += sourceElement.pointCount;
            if (totalPoints > IMM_AUTHORING_MAX_POINTS_PER_DRAWING)
                return IMM_AUTHORING_INVALID_ARGUMENT;

            ImmPlayer::Document::AuthoringElementGeometry element;
            element.mSourceId = sourceElement.reserved;
            if (strokeIndices)
            {
                element.mStrokeIndex = strokeIndices[elementIndex];
                if (element.mStrokeIndex >= IMM_AUTHORING_MAX_ELEMENTS_PER_DRAWING ||
                    (elementIndex && element.mStrokeIndex <= strokeIndices[elementIndex - 1]))
                    return IMM_AUTHORING_INVALID_ARGUMENT;
            }
            element.mBrush = static_cast<ImmImporter::Element::BrushSectionType>(sourceElement.brush);
            element.mVisibility = static_cast<ImmImporter::Element::VisibilityType>(sourceElement.visibility);
            element.mPoints.resize(sourceElement.pointCount);
            for (uint32_t pointIndex = 0; pointIndex < sourceElement.pointCount; pointIndex++)
            {
                const ImmAuthoringPoint &src = sourceElement.points[pointIndex];
                if (!std::isfinite(src.px) || !std::isfinite(src.py) || !std::isfinite(src.pz) ||
                    !std::isfinite(src.nx) || !std::isfinite(src.ny) || !std::isfinite(src.nz) ||
                    !std::isfinite(src.dx) || !std::isfinite(src.dy) || !std::isfinite(src.dz) ||
                    !std::isfinite(src.r) || !std::isfinite(src.g) || !std::isfinite(src.b) ||
                    !std::isfinite(src.alpha) || !std::isfinite(src.width) ||
                    !std::isfinite(src.length) || !std::isfinite(src.time) ||
                    src.alpha < 0.0f || src.alpha > 1.0f || src.width < 0.0f)
                    return IMM_AUTHORING_VALIDATION_FAILED;
                ImmImporter::Element::PointSource &dst = element.mPoints[pointIndex];
                dst.mPos = ImmCore::vec3(src.px, src.py, src.pz);
                dst.mNor = ImmCore::vec3(src.nx, src.ny, src.nz);
                dst.mDir = ImmCore::vec3(src.dx, src.dy, src.dz);
                dst.mCol = ImmCore::vec3(src.r, src.g, src.b);
                dst.mAlpha = src.alpha;
                dst.mWidth = src.width;
                dst.mLength = src.length;
                dst.mTime = src.time;
                if (src.width > maximumPointWidth)
                    maximumPointWidth = src.width;
            }
            elements.push_back(std::move(element));
        }

        if (biggestStroke <= 0.0f)
            biggestStroke = maximumPointWidth;
        if (!std::isfinite(biggestStroke) || biggestStroke <= 0.0f)
            return IMM_AUTHORING_INVALID_ARGUMENT;
        if (biggestStroke < maximumPointWidth)
            return IMM_AUTHORING_VALIDATION_FAILED;

        return iPlayer().QueueDrawingGeometry(
            docId, static_cast<uint32_t>(layerId), drawingId, std::move(elements),
            static_cast<ImmImporter::Drawing::ColorSpace>(geometry->colorSpace),
            geometry->flipped != 0, biggestStroke, mode, expectedRevision, 0, std::move(removed));
    }
    catch (const std::bad_alloc &)
    {
        return IMM_AUTHORING_OUT_OF_MEMORY;
    }
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_DrawingSetGeometry(
    int32_t docId, int32_t layerId, uint64_t drawingId, const ImmAuthoringDrawingGeometry *geometry)
{
    return iQueueAuthoringGeometry(docId, layerId, drawingId, geometry, ImmPlayer::Document::GeometryEditMode::Replace, 0);
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_DrawingAppendStroke(
    int32_t docId, int32_t layerId, uint64_t drawingId, uint64_t expectedRevision,
    const ImmAuthoringDrawingGeometry *geometry)
{
    return iQueueAuthoringGeometry(docId, layerId, drawingId, geometry, ImmPlayer::Document::GeometryEditMode::Append,
        expectedRevision);
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_DrawingRemoveAppendedStroke(
    int32_t docId, int32_t layerId, uint64_t drawingId, uint64_t expectedRevision, uint32_t strokeIndex)
{
    if (layerId < 0 || drawingId == 0)
        return IMM_AUTHORING_INVALID_ARGUMENT;
    try
    {
        return iPlayer().QueueDrawingGeometry(docId, layerId, drawingId, {},
            ImmImporter::Drawing::ColorSpace::Linear, false, 0,
            ImmPlayer::Document::GeometryEditMode::RemoveAppended, expectedRevision, strokeIndex);
    }
    catch (const std::bad_alloc &)
    {
        return IMM_AUTHORING_OUT_OF_MEMORY;
    }
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_DrawingEraseStroke(
    int32_t docId, int32_t layerId, uint64_t drawingId, uint64_t expectedRevision, uint32_t strokeIndex,
    float widthScale)
{
    return ImmAuthoring_DrawingEraseStrokes(docId, layerId, drawingId, expectedRevision, &strokeIndex, 1, widthScale);
}

static bool iValidStrokeIndices(const uint32_t *indices, uint32_t count)
{
    if (!indices || !count || count > IMM_AUTHORING_MAX_ELEMENTS_PER_DRAWING)
        return false;
    for (uint32_t i = 0; i < count; ++i)
        if (indices[i] >= IMM_AUTHORING_MAX_ELEMENTS_PER_DRAWING || (i && indices[i] <= indices[i - 1]))
            return false;
    return true;
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_DrawingEraseStrokes(
    int32_t docId, int32_t layerId, uint64_t drawingId, uint64_t expectedRevision,
    const uint32_t *strokeIndices, uint32_t count, float widthScale)
{
    if (layerId < 0 || drawingId == 0 || !std::isfinite(widthScale) || widthScale <= 0.0f ||
        !iValidStrokeIndices(strokeIndices, count))
        return IMM_AUTHORING_INVALID_ARGUMENT;
    try
    {
        return iPlayer().QueueDrawingGeometry(docId, layerId, drawingId, {},
            ImmImporter::Drawing::ColorSpace::Linear, false, widthScale,
            ImmPlayer::Document::GeometryEditMode::Section, expectedRevision, 0,
            std::vector<uint32_t>(strokeIndices, strokeIndices + count));
    }
    catch (const std::bad_alloc &)
    {
        return IMM_AUTHORING_OUT_OF_MEMORY;
    }
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_DrawingInsertStroke(
    int32_t docId, int32_t layerId, uint64_t drawingId, uint64_t expectedRevision, uint32_t strokeIndex,
    const ImmAuthoringDrawingGeometry *geometry)
{
    if (!geometry || geometry->structSize < sizeof(ImmAuthoringDrawingGeometry) || geometry->elementCount != 1)
        return IMM_AUTHORING_INVALID_ARGUMENT;
    return ImmAuthoring_DrawingInsertStrokes(docId, layerId, drawingId, expectedRevision, &strokeIndex, geometry);
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_DrawingInsertStrokes(
    int32_t docId, int32_t layerId, uint64_t drawingId, uint64_t expectedRevision,
    const uint32_t *strokeIndices, const ImmAuthoringDrawingGeometry *geometry)
{
    return iQueueAuthoringGeometry(docId, layerId, drawingId, geometry, ImmPlayer::Document::GeometryEditMode::Section,
        expectedRevision, strokeIndices);
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_DrawingSpliceStrokes(
    int32_t docId, int32_t layerId, uint64_t drawingId, uint64_t expectedRevision,
    const uint32_t *removed, uint32_t removedCount, const uint32_t *inserted,
    const ImmAuthoringDrawingGeometry *geometry)
{
    if (!iValidStrokeIndices(removed, removedCount))
        return IMM_AUTHORING_INVALID_ARGUMENT;
    try
    {
        return iQueueAuthoringGeometry(docId, layerId, drawingId, geometry,
            ImmPlayer::Document::GeometryEditMode::Section, expectedRevision, inserted,
            std::vector<uint32_t>(removed, removed + removedCount));
    }
    catch (const std::bad_alloc &)
    {
        return IMM_AUTHORING_OUT_OF_MEMORY;
    }
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmAuthoring_DrawingReplaceStrokes(
    int32_t docId, int32_t layerId, uint64_t drawingId, uint64_t expectedRevision,
    const uint32_t *strokeIndices, const ImmAuthoringDrawingGeometry *geometry)
{
    return iQueueAuthoringGeometry(docId, layerId, drawingId, geometry,
        ImmPlayer::Document::GeometryEditMode::ReplaceStrokes, expectedRevision, strokeIndices);
}

extern "C" void UNITY_INTERFACE_EXPORT Pause(int id)
{
	iPlayer().Pause(id );
}

extern "C" void UNITY_INTERFACE_EXPORT Resume(int id)
{
	iPlayer().Resume(id);
}

extern "C" void UNITY_INTERFACE_EXPORT Hide(int id)
{
	iPlayer().Hide(id);
}

extern "C" void UNITY_INTERFACE_EXPORT Show(int id)
{
	iPlayer().Show(id);
}

extern "C" void UNITY_INTERFACE_EXPORT Continue(int id)
{
	iPlayer().Continue(id);
}

extern "C" void UNITY_INTERFACE_EXPORT SkipForward(int id)
{
    iPlayer().SkipForward(id);
}

extern "C" void UNITY_INTERFACE_EXPORT SkipBack(int id)
{
	iPlayer().SkipBack(id);
}

extern "C" void UNITY_INTERFACE_EXPORT SetChapter(int id, int chapterIndex)
{
    iPlayer().SetChapter(id, chapterIndex);
}

extern "C" void UNITY_INTERFACE_EXPORT Restart(int id)
{
	iPlayer().Restart(id);
}


extern "C" int UNITY_INTERFACE_EXPORT GetChapterCount(int id)
{
    return iPlayer().GetChapterCount(id);
}

// Chapter count plus the per-chapter lengths in ticks and whether chapters come
// from real Play markers. Player::GetChapterInfo allocates into the piTArray it
// is handed, so the temporary array is released before returning.
extern "C" int UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API GetChapterInfoEx(
    int id,
    int64_t* chapterLengths,
    int maxChapters,
    int* hasPlays)
{
    size_t numChapters = 0;
    bool hasPlaysValue = false;
    ImmCore::piTArray<ImmCore::piTick> lengths;
    lengths.Init(16, true);
    iPlayer().GetChapterInfo(numChapters, lengths, hasPlaysValue, id);

    if (hasPlays != nullptr)
        *hasPlays = hasPlaysValue ? 1 : 0;

    const int count = static_cast<int>(numChapters);
    if (chapterLengths != nullptr && maxChapters > 0)
    {
        const uint64_t available = lengths.GetLength();
        const uint64_t copy = (static_cast<uint64_t>(maxChapters) < available)
            ? static_cast<uint64_t>(maxChapters)
            : available;
        for (uint64_t i = 0; i < copy; ++i)
            chapterLengths[i] = ImmCore::piTick::CastInt(*lengths.GetAddress(i));
    }

    lengths.End();
    return count;
}

extern "C" int UNITY_INTERFACE_EXPORT GetCurrentChapter(int id)
{
    return iPlayer().GetCurrentChapter(id);
}

extern "C" void UNITY_INTERFACE_EXPORT SetTime(int id, int64_t timeSinceStart, int64_t timeSinceStop)
{
	iPlayer().SetTime(id, piTick(timeSinceStart), piTick(timeSinceStop));
}

extern "C" void UNITY_INTERFACE_EXPORT GetTime(int id, int64_t * timeSinceStart, int64_t * timeSinceStop)
{
	iPlayer().GetTime(id, (piTick*)timeSinceStart, (piTick*)timeSinceStop);
}

extern "C" int64_t UNITY_INTERFACE_EXPORT GetPlayTime(int id)
{
    piTick startTime(0);
    piTick stopTime(0);

    iPlayer().GetTime(id, &startTime, &stopTime);

    return piTick::CastInt(startTime);
}

extern "C" void UNITY_INTERFACE_EXPORT GetPlayerInfo(Player::PlayerInfo & info)
{
	iPlayer().GetPlayerInfo(info);
}

extern "C" void UNITY_INTERFACE_EXPORT GetDocumentState(Player::DocumentState & state, int id)
{
	iPlayer().GetDocumentState(state, id);
}

extern "C" uint32_t UNITY_INTERFACE_EXPORT GetDocumentInfoEx(int id)
{
    return iPlayer().GetDocumentInfoEx(id);
}

extern "C" float UNITY_INTERFACE_EXPORT GetSound(int id)
{
    return iPlayer().GetDocumentVolume(id);
}

extern "C" void UNITY_INTERFACE_EXPORT SetSound(int id, float volume)
{
    iPlayer().SetDocumentVolume(id, volume);
}

extern "C" int32_t UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmGetActiveSourceChannels(int32_t docId)
{
    try { return iPlayer().GetActiveSourceChannels(docId); }
    catch (...) { return -5; }
}

extern "C" bool UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API GetDocumentHasAudio(int id)
{
    return iPlayer().GetHasAudio(id);
}

// Abandon an in-flight load instead of waiting for it or unloading the document.
extern "C" void UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API CancelDocumentLoad(int id)
{
    iPlayer().CancelLoading(id);
}

// Time the last document load took, as measured inside the player.
extern "C" int UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API GetLoadTimeInMs()
{
    return iPlayer().GetLoadTimeInMs();
}

// Unload every document in one call; sync waits for the unloads to complete.
extern "C" void UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API UnloadAll(int sync)
{
    if (sync != 0)
        iPlayer().UnloadAllSync();
    else
        iPlayer().UnloadAll();
}

// Frame-accurate playback control: pause at a stop tick, resume at a start tick.
extern "C" void UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API PauseAt(int id, int64_t stopTicks)
{
    iPlayer().Pause(id, static_cast<uint64_t>(stopTicks));
}

extern "C" void UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ResumeAt(int id, int64_t startTicks)
{
    iPlayer().Resume(id, static_cast<uint64_t>(startTicks));
}

extern "C" void UNITY_INTERFACE_EXPORT GetBoundingBox(int id, bound3& bound)
{
    bound = d2f(iPlayer().GetDocumentBBox(id));
    // The document bound already includes hierarchy/document transforms. Layer
    // bounds are local to different coordinate systems and must not replace a
    // valid world-space aggregate merely because they are individually finite.
    if (IsReasonableBound3(bound)) return;
    const int layerCount = iPlayer().GetLayerCount(id);

    bound3 filtered = bound3(1.0e30f);
    for (int i = 0; i < layerCount; ++i)
    {
        Player::LayerInfo li;
        if (!iPlayer().GetLayerInfoByIndex(id, i, li))
            continue;
        if (li.hasBBox == 0)
            continue;
        if (!IsReasonableBound3(li.bbox))
            continue;
        filtered = include(filtered, li.bbox);
    }
    if (filtered.mMinX <= filtered.mMaxX)
    {
        bound = filtered;
    }
}

extern "C" bool UNITY_INTERFACE_EXPORT IsSequenceReady(int docId)
{
    return iPlayer().IsSequenceReady(docId);
}

// Numeric subset of Player::PerformanceInfo (the paint rendering strategy string
// is deliberately not marshaled). Populated after the render call it describes.
struct ImmUnityPerformanceInfo
{
    int cpuLoadTimeMS;
    int numDrawCalls;
    int numDrawCallsCulled;
    int numPaintDrawCalls;
    int numPictureDrawCalls;
    int numPicture2DDrawCalls;
    int numPicture360DrawCalls;
    int numPicture360EquirectDrawCalls;
    int numPicture360CubemapDrawCalls;
    int numModelDrawCalls;
    int numTriangles;
    int numTrianglesCulled;
    float gpuTimeAverageMs;
};

// Performance measurement is off by default; enable it before querying.
extern "C" void UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API SetPerformanceMeasurementEnabled(int enabled)
{
    iPlayer().EnablePerformanceMeasurement(enabled != 0);
}

extern "C" void UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API GetPerformanceInfo(ImmUnityPerformanceInfo* info)
{
    if (info == nullptr)
        return;

    const ImmPlayer::RenderPerformanceSnapshot perf = iPlayer().GetRenderPerformanceSnapshot();
    info->cpuLoadTimeMS = perf.cpuLoadTimeMS;
    info->numDrawCalls = perf.numDrawCalls;
    info->numDrawCallsCulled = perf.numDrawCallsCulled;
    info->numPaintDrawCalls = perf.numPaintDrawCalls;
    info->numPictureDrawCalls = perf.numPictureDrawCalls;
    info->numPicture2DDrawCalls = perf.numPicture2DDrawCalls;
    info->numPicture360DrawCalls = perf.numPicture360DrawCalls;
    info->numPicture360EquirectDrawCalls = perf.numPicture360EquirectDrawCalls;
    info->numPicture360CubemapDrawCalls = perf.numPicture360CubemapDrawCalls;
    info->numModelDrawCalls = perf.numModelDrawCalls;
    info->numTriangles = perf.numTriangles;
    info->numTrianglesCulled = perf.numTrianglesCulled;
    info->gpuTimeAverageMs = perf.gpuTimeAverageMs;
}

extern "C" int UNITY_INTERFACE_EXPORT GetLayerCount(int docId)
{
    return iPlayer().GetLayerCount(docId);
}

static_assert(sizeof(Player::PaintLayerCost) == 16, "Managed paint cost layout changed");
extern "C" int UNITY_INTERFACE_EXPORT GetPaintLayerCosts(int docId, Player::PaintLayerCost * costs, int capacity)
{
    return iPlayer().GetPaintLayerCosts(docId, costs, capacity);
}

extern "C" int UNITY_INTERFACE_EXPORT GetEditableLayerStates(int docId, Player::EditableLayerState * states, int capacity)
{
    return iPlayer().GetEditableLayerStates(docId, states, capacity);
}

struct UnityLayerInfo
{
    int id;
    int type;
    int parentId;
    int isTimeline;
    int isLoaded;
    int isVisible;
    float opacity;
    int hasBBox;
    bound3 bbox;
    int numChildren;
    int assetId;
    int paintNumDrawings;
    int paintNumFrames;
    int paintNumStrokes;
    char16_t name[128];
    char16_t fullName[256];
};

static_assert(sizeof(char16_t) == 2, "Unity layer strings must be UTF-16 sized");

static void iCopyWideToUnityUtf16(char16_t *dst, size_t dstCount, const wchar_t *src)
{
    if (dstCount == 0)
        return;

    size_t out = 0;
    if (src != nullptr)
    {
        for (size_t i = 0; src[i] != 0 && out + 1 < dstCount; ++i)
        {
            const uint32_t cp = static_cast<uint32_t>(src[i]);
            if (cp <= 0xffff)
            {
                dst[out++] = static_cast<char16_t>(cp);
            }
            else if (out + 2 < dstCount && cp <= 0x10ffff)
            {
                const uint32_t v = cp - 0x10000;
                dst[out++] = static_cast<char16_t>(0xd800 + (v >> 10));
                dst[out++] = static_cast<char16_t>(0xdc00 + (v & 0x3ff));
            }
            else
            {
                dst[out++] = static_cast<char16_t>('?');
            }
        }
    }
    dst[out] = 0;
}

extern "C" bool UNITY_INTERFACE_EXPORT GetLayerInfoByIndex(int docId, int index, UnityLayerInfo & info)
{
    Player::LayerInfo nativeInfo;
    if (!iPlayer().GetLayerInfoByIndex(docId, index, nativeInfo))
        return false;

    std::memset(&info, 0, sizeof(info));
    info.id = nativeInfo.id;
    info.type = nativeInfo.type;
    info.parentId = nativeInfo.parentId;
    info.isTimeline = nativeInfo.isTimeline;
    info.isLoaded = nativeInfo.isLoaded;
    info.isVisible = nativeInfo.isVisible;
    info.opacity = nativeInfo.opacity;
    info.hasBBox = nativeInfo.hasBBox;
    info.bbox = nativeInfo.bbox;
    info.numChildren = nativeInfo.numChildren;
    info.assetId = nativeInfo.assetId;
    info.paintNumDrawings = nativeInfo.paintNumDrawings;
    info.paintNumFrames = nativeInfo.paintNumFrames;
    info.paintNumStrokes = nativeInfo.paintNumStrokes;
    iCopyWideToUnityUtf16(info.name, sizeof(info.name) / sizeof(info.name[0]), nativeInfo.name);
    iCopyWideToUnityUtf16(info.fullName, sizeof(info.fullName) / sizeof(info.fullName[0]), nativeInfo.fullName);
    return true;
}

#pragma region SpawnArea

// Optional viewpoint availability. Legacy list and setter below remain unrestricted.
extern "C" int UNITY_INTERFACE_EXPORT GetAvailableSpawnAreaIds(int docId, int capacity, int * ids)
{
    IMM_UNITY_NATIVE_LOCK();
    return iPlayer().GetAvailableSpawnAreaIds(docId, capacity, ids);
}

extern "C" int UNITY_INTERFACE_EXPORT IsSpawnAreaAvailable(int docId, int spawnAreaId)
{
    IMM_UNITY_NATIVE_LOCK();
    return iPlayer().IsSpawnAreaAvailable(docId, spawnAreaId) ? 1 : 0;
}

extern "C" int UNITY_INTERFACE_EXPORT TrySetActiveSpawnAreaId(int docId, int spawnAreaId,
    uint64_t expectedEvaluationRevision, ImmPlayer::SpawnAreaPoseState * pose)
{
    IMM_UNITY_NATIVE_LOCK();
    if (pose == nullptr) return 0;
    return iPlayer().TrySetActiveSpawnAreaId(docId, spawnAreaId, expectedEvaluationRevision, *pose) ? 1 : 0;
}

extern "C" int UNITY_INTERFACE_EXPORT GetSpawnAreaSnapshot(int docId,
    ImmPlayer::SpawnAreaSnapshot * snapshot, int capacity, int * ids)
{
    IMM_UNITY_NATIVE_LOCK();
    if (snapshot == nullptr || snapshot->structVersion != 1 ||
        snapshot->structSize < sizeof(ImmPlayer::SpawnAreaSnapshot)) return -1;
    return iPlayer().GetSpawnAreaSnapshot(docId, *snapshot, capacity, ids);
}

extern "C" uint64_t UNITY_INTERFACE_EXPORT RequestSetChapter(int docId, int chapterIndex)
{
    IMM_UNITY_NATIVE_LOCK();
    return iPlayer().RequestSetChapter(docId, chapterIndex);
}

extern "C" uint64_t UNITY_INTERFACE_EXPORT RequestSetTime(int docId,
    int64_t timeSinceStart, int64_t timeSinceStop)
{
    IMM_UNITY_NATIVE_LOCK();
    return iPlayer().RequestSetTime(docId, timeSinceStart, timeSinceStop);
}

extern "C" int UNITY_INTERFACE_EXPORT GetSpawnAreaCount(int docId)
{
    return iPlayer().GetSpawnAreaCount(docId);
}

extern "C" int UNITY_INTERFACE_EXPORT GetSpawnAreaList(int docId, int spawnAreaIdsSize, int* pSpawnAreaIds)
{
    const int num = iPlayer().GetSpawnAreaCount(docId);
    piAssert(num <= spawnAreaIdsSize);
    for (int i = 0; i < num; ++i)
    {
        pSpawnAreaIds[i] = i;
    }
    return num;
}

extern "C" int UNITY_INTERFACE_EXPORT GetActiveSpawnAreaId(int docId)
{
    return iPlayer().GetSpawnArea(docId);
}

extern "C" int UNITY_INTERFACE_EXPORT GetInitialSpawnAreaId(int docId)
{
    return iPlayer().GetInitialSpawnArea(docId);
}

extern "C" void UNITY_INTERFACE_EXPORT SetActiveSpawnAreaId(int docId, int activeSpawnAreaId)
{
    iPlayer().SetSpawnArea(docId, activeSpawnAreaId);
}

struct SerializedSpawnArea
{
    enum class Type : uint32_t
    {
        EyeLevel = 0,
        FloorLevel = 1,
    };

    const char* mName;
    int mVersion;
    Type mType;
    bool mAnimated;
    struct Volume
    {
        enum Type
        {
            Sphere = 0,
            Box = 1,
        }type;

        struct
        {
            float r;
        }sphereExtent;
        struct
        {
            float x, y, z;
        } boxExtent;
        struct
        {
            float x, y, z;
        } offset;
    }volume;

    struct // Transform
    {
        float posx; // position
        float posy;
        float posz;
        float rotx; // rotation (quaternion)
        float roty;
        float rotz;
        float rotw;
        float sca;  // scale
    }transform;

    int locomotion;
    struct //Screenshot
    {
        uint32_t format;
        int32_t width;
        int32_t height;
        void* pData;
    }screenshot;
};

extern "C" bool UNITY_INTERFACE_EXPORT GetSpawnAreaInfo(int docId, int spawnareaId, SerializedSpawnArea& serializedSpawnArea)
{
    Document::SpawnAreaInfo spawnAreaInfo;
    std::wstring ownedName;
    if (!iPlayer().GetSpawnAreaInfoSnapshot(spawnAreaInfo, docId, spawnareaId, &ownedName))
        return false;
    // The marshaller copies during the call. Keep a per-thread UTF-8 buffer,
    // not a pointer into layer storage that publication can replace.
    try
    {
        static thread_local std::string nameUtf8;
        nameUtf8 = ImmCore::EncodeUtf8(ownedName.c_str());
        serializedSpawnArea.mName = nameUtf8.c_str();
    }
    catch (const std::bad_alloc &) { return false; }
    serializedSpawnArea.mVersion = spawnAreaInfo.mVersion;
    serializedSpawnArea.mType = spawnAreaInfo.mIsFloorLevel ? SerializedSpawnArea::Type::FloorLevel : SerializedSpawnArea::Type::EyeLevel;
    serializedSpawnArea.mAnimated = spawnAreaInfo.mAnimated;
    trans3d mat = (spawnAreaInfo.mSpawnAreaToWorld);
    serializedSpawnArea.transform.posx = (float)mat.mTranslation.x;
    serializedSpawnArea.transform.posy = (float)mat.mTranslation.y;
    serializedSpawnArea.transform.posz = (float)mat.mTranslation.z;
    serializedSpawnArea.transform.rotx = (float)mat.mRotation.x;
    serializedSpawnArea.transform.roty = (float)mat.mRotation.y;
    serializedSpawnArea.transform.rotz = (float)mat.mRotation.z;
    serializedSpawnArea.transform.rotw = (float)mat.mRotation.w;
    serializedSpawnArea.transform.sca = (float)mat.mScale;

    switch (spawnAreaInfo.mVolume.mType)
    {
    case LayerSpawnArea::Volume::Type::Sphere:
    {
        serializedSpawnArea.volume.type = SerializedSpawnArea::Volume::Type::Sphere;
        const vec4 sph = spawnAreaInfo.mVolume.mShape.mSphere;
        serializedSpawnArea.volume.offset.x = sph.x;
        serializedSpawnArea.volume.offset.y = sph.y;
        serializedSpawnArea.volume.offset.z = sph.z;
        serializedSpawnArea.volume.sphereExtent.r = sph.w;
    } break;
    case LayerSpawnArea::Volume::Type::Box:
    {
        serializedSpawnArea.volume.type = SerializedSpawnArea::Volume::Type::Box;
        const vec3 cen = getcenter(spawnAreaInfo.mVolume.mShape.mBox);
        const vec3 ext = getradiius(spawnAreaInfo.mVolume.mShape.mBox);
        serializedSpawnArea.volume.offset.x = cen.x;
        serializedSpawnArea.volume.offset.y = cen.y;
        serializedSpawnArea.volume.offset.z = cen.z;
        serializedSpawnArea.volume.boxExtent.x = ext.x;
        serializedSpawnArea.volume.boxExtent.y = ext.y;
        serializedSpawnArea.volume.boxExtent.z = ext.z;
    } break;
    default: { piAssert(false); } break;
    }

    serializedSpawnArea.locomotion =
        (((spawnAreaInfo.mVolume.mAllowTranslationX ? 1 : 0) << 2) |
         ((spawnAreaInfo.mVolume.mAllowTranslationY ? 1 : 0) << 1) |
         ((spawnAreaInfo.mVolume.mAllowTranslationZ ? 1 : 0) << 0));


    const piImage* pScreenshot = iPlayer().GetSpawnAreaScreenshot(docId, spawnareaId);
    if (pScreenshot==nullptr)
    {
        serializedSpawnArea.screenshot.height = 0;
        serializedSpawnArea.screenshot.width = 0;
        serializedSpawnArea.screenshot.pData = nullptr;
        serializedSpawnArea.screenshot.format = 0;
    }
    else if (pScreenshot->GetNumChannels()==1)
    {
        serializedSpawnArea.screenshot.format = pScreenshot->GetFormat(0);
        serializedSpawnArea.screenshot.width = pScreenshot->GetXRes();
        serializedSpawnArea.screenshot.height = pScreenshot->GetYRes();
        serializedSpawnArea.screenshot.pData = pScreenshot->GetData(0);
    }
    return true;
}

// Timeline-driven spawn-area change signal. Quill MakeDefault keyframes on
// spawn-area layers set it as playback (or a skip's SetStateAt) crosses them;
// the host consumes it to re-anchor the rig on the authored viewpoint - the
// same contract appImmViewer's GlobalWork loop uses (viewer.cpp).
extern "C" bool UNITY_INTERFACE_EXPORT GetSpawnAreaNeedsUpdate(int docId)
{
    return iPlayer().GetSpawnAreaNeedsUpdate(docId);
}

extern "C" void UNITY_INTERFACE_EXPORT SetSpawnAreaNeedsUpdate(int docId, bool state)
{
    iPlayer().SetSpawnAreaNeedsUpdate(docId, state);
}

// Pose-only spawn-area query, safe to poll every frame: no name conversion
// (GetSpawnAreaInfo allocates for it), no screenshot lookup - just the live
// evaluated spawn-area-to-world transform, which animated viewpoint layers
// (transform keyframes on the spawn area or its parents) move continuously.
struct SerializedSpawnAreaPose
{
    float posx, posy, posz;       // position
    float rotx, roty, rotz, rotw; // rotation (quaternion)
    float sca;                    // uniform scale
    int32_t animated;             // layer (or a parent) has >1 transform key
    int32_t isFloorLevel;         // TrackingLevel::Floor
    int32_t locomotion;           // volume allow-translation mask: X<<2 | Y<<1 | Z
};

extern "C" bool UNITY_INTERFACE_EXPORT GetSpawnAreaPose(int docId, int spawnareaId, SerializedSpawnAreaPose* pose)
{
    if (pose == nullptr || spawnareaId < 0) // Player checks the upper bound only
        return false;
    Document::SpawnAreaInfo spawnAreaInfo;
    if (!iPlayer().GetSpawnAreaInfoSnapshot(spawnAreaInfo, docId, spawnareaId))
        return false;
    const trans3d mat = spawnAreaInfo.mSpawnAreaToWorld;
    pose->posx = (float)mat.mTranslation.x;
    pose->posy = (float)mat.mTranslation.y;
    pose->posz = (float)mat.mTranslation.z;
    pose->rotx = (float)mat.mRotation.x;
    pose->roty = (float)mat.mRotation.y;
    pose->rotz = (float)mat.mRotation.z;
    pose->rotw = (float)mat.mRotation.w;
    pose->sca  = (float)mat.mScale;
    pose->animated = spawnAreaInfo.mAnimated ? 1 : 0;
    pose->isFloorLevel = spawnAreaInfo.mIsFloorLevel ? 1 : 0;
    pose->locomotion =
        (((spawnAreaInfo.mVolume.mAllowTranslationX ? 1 : 0) << 2) |
         ((spawnAreaInfo.mVolume.mAllowTranslationY ? 1 : 0) << 1) |
         ((spawnAreaInfo.mVolume.mAllowTranslationZ ? 1 : 0) << 0));
    return true;
}



#pragma endregion

// ----------------------------------------------------------------------------------------------------------------------------------------------------
// Exporter API (C ABI for Unity)
// ----------------------------------------------------------------------------------------------------------------------------------------------------
struct ImmExporterTransformC
{
    float tx, ty, tz;
    float qx, qy, qz, qw;
    float scale;
};

struct ImmExporterPointC
{
    float px, py, pz;
    float nx, ny, nz;
    float dx, dy, dz;
    float r, g, b;
    float a;
    float width;
    float length;
    float time;
};

// Exporter functionality. Every platform links libImmExporter now (Windows through
// appImmUnity.vcxproj, Android/iOS/macOS through their CMake targets), so the
// authoring and paint-export entry points below are part of the plugin everywhere.

struct ImmExporterDrawingHandle
{
    ImmExporter::LayerPaint* paint = nullptr;
    ImmExporter::Drawing* drawing = nullptr;
    uint32_t index = 0;
};

struct ImmExporterMemoryHandle
{
    ImmCore::piTArray<uint8_t> data;
};

static ImmCore::trans3d ImmExporterMakeTransform(const ImmExporterTransformC* t)
{
    if (t == nullptr)
        return ImmCore::trans3d::identity();

    ImmCore::quatd q(t->qx, t->qy, t->qz, t->qw);
    ImmCore::vec3d tr(t->tx, t->ty, t->tz);
    return ImmCore::trans3d(q, static_cast<double>(t->scale), ImmCore::flip3::N, tr);
}

extern "C" bool UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmExporter_SetRootLayerProperties(
    void* sequenceHandle, int visible, float opacity,
    const ImmExporterTransformC* transform, const ImmExporterTransformC* pivot,
    int transformFlip, int pivotFlip, int isTimeline, int64_t durationTicks, uint32_t maxRepeatCount)
{
    auto* sequence = reinterpret_cast<ImmExporter::Sequence*>(sequenceHandle);
    if (!sequence || !transform || !pivot || !std::isfinite(opacity) || opacity < 0.0f || opacity > 1.0f ||
        durationTicks < 0 || transformFlip < 0 || transformFlip > 3 || pivotFlip < 0 || pivotFlip > 3 ||
        (visible != 0 && visible != 1) || (isTimeline != 0 && isTimeline != 1))
        return false;
    for (const auto* value : { transform, pivot })
        if (!std::isfinite(value->qx) || !std::isfinite(value->qy) || !std::isfinite(value->qz) || !std::isfinite(value->qw) ||
            !std::isfinite(value->scale) || value->scale <= 0.0f ||
            !std::isfinite(value->tx) || !std::isfinite(value->ty) || !std::isfinite(value->tz))
            return false;
    auto* root = sequence->GetRoot();
    if (!root) return false;
    // Visibility is serialized as a channel, not a Layerdes field. Without this
    // constant key the importer supplies its implicit visible=true default.
    ImmExporter::Layer::AnimValue visibilityValue{};
    visibilityValue.mBool = visible != 0;
    if (root->GetNumAnimKeys(ImmExporter::Layer::AnimProperty::Visibility) == 0 &&
        !root->AddKey(ImmCore::piTick(0), ImmExporter::Layer::AnimProperty::Visibility,
            visibilityValue, ImmExporter::Layer::InterpolationType::None))
        return false;
    auto rootTransform = ImmExporterMakeTransform(transform);
    auto rootPivot = ImmExporterMakeTransform(pivot);
    rootTransform.mFlip = static_cast<ImmCore::flip3>(transformFlip);
    rootPivot.mFlip = static_cast<ImmCore::flip3>(pivotFlip);
    root->SetVisible(visible != 0);
    root->SetOpacity(opacity);
    root->SetTransform(rootTransform);
    root->SetPivot(rootPivot);
    root->SetIsTimeline(isTimeline != 0);
    root->SetDuration(ImmCore::piTick(durationTicks));
    root->SetMaxRepeatCount(maxRepeatCount);
    return true;
}

extern "C" UNITY_INTERFACE_EXPORT void* UNITY_INTERFACE_API ImmExporter_GetRootLayer(void* sequenceHandle)
{
    auto* sequence = reinterpret_cast<ImmExporter::Sequence*>(sequenceHandle);
    return sequence ? sequence->GetRoot() : nullptr;
}

static bool ImmExporterDecodeImage(ImmCore::piImage& image,
    int width, int height, int channels, int encoding, const uint8_t* bytes, uint64_t size)
{
    if (!bytes || size == 0 || size > INT32_MAX || width <= 0 || height <= 0 ||
        (channels != 1 && channels != 3 && channels != 4) || uint64_t(width) * uint64_t(height) > uint64_t(INT32_MAX) / uint64_t(channels)) return false;
    if (encoding == 0 || encoding == 1)
    {
        if (channels != (encoding == 0 ? 3 : 4) || size != uint64_t(width) * uint64_t(height) * uint64_t(channels)) return false;
        ImmCore::piImage::Format format = channels == 3 ? ImmCore::piImage::FORMAT_I_RGB : ImmCore::piImage::FORMAT_I_RGBA;
        if (!image.Init(ImmCore::piImage::TYPE_2D, width, height, 1, 1, &format)) return false;
        std::memcpy(image.GetData(0), bytes, static_cast<size_t>(size));
        return true;
    }
    if (encoding != 2 && encoding != 3) return false;
    ImmCore::piTArray<uint8_t> borrowed;
    borrowed.Init(0, false);
    borrowed.Set(const_cast<uint8_t*>(bytes), size);
    borrowed.SetLength(size);
    if (!image.ReadFromMemory(&borrowed, encoding == 2 ? L"png" : L"jpg")) return false;
    const auto format = image.GetFormat(0);
    return image.GetXRes() == width && image.GetYRes() == height &&
        ((channels == 1 && format == ImmCore::piImage::FORMAT_I_GREY) ||
         (channels == 3 && format == ImmCore::piImage::FORMAT_I_RGB) || (channels == 4 && format == ImmCore::piImage::FORMAT_I_RGBA));
}

extern "C" bool UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmExporter_SpawnAreaSetPreview(
    void* layerHandle, int width, int height, int channels, int encoding, int version, const uint8_t* bytes, uint64_t size)
{
    auto* layer = reinterpret_cast<ImmExporter::Layer*>(layerHandle);
    if (!layer || layer->GetType() != ImmExporter::Layer::Type::SpawnArea ||
        (channels != 3 && channels != 4) || (version != 1 && version != 2) || ((encoding == 0 || encoding == 1) && version != 2)) return false;
    auto* spawn = reinterpret_cast<ImmExporter::LayerSpawnArea*>(layer->GetImplementation());
    if (!spawn) return false;
    ImmCore::piImage image;
    image.Init();
    bool valid = ImmExporterDecodeImage(image, width, height, channels, encoding, bytes, size);
    if (valid)
        valid = encoding < 2 ? spawn->AssignAsset(&image, false) :
            spawn->AssignEncodedAsset(bytes, static_cast<size_t>(size), encoding == 2 ? 1u : 2u, static_cast<uint32_t>(version));
    image.Free();
    return valid;
}

extern "C" bool UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmExporter_PictureSetImage(
    void* layerHandle, int width, int height, int channels, int encoding, const uint8_t* bytes, uint64_t size)
{
    auto* layer = reinterpret_cast<ImmExporter::Layer*>(layerHandle);
    if (!layer || layer->GetType() != ImmExporter::Layer::Type::Picture) return false;
    auto* picture = reinterpret_cast<ImmExporter::LayerPicture*>(layer->GetImplementation());
    if (!picture) return false;
    ImmCore::piImage image;
    image.Init();
    bool valid = ImmExporterDecodeImage(image, width, height, channels, encoding, bytes, size);
    if (valid) valid = picture->AssignAsset(&image, false);
    if (valid && encoding >= 2) picture->SetEncodedAsset(bytes, static_cast<size_t>(size), encoding == 2 ? 1u : 2u);
    image.Free();
    return valid;
}

extern "C" UNITY_INTERFACE_EXPORT void* UNITY_INTERFACE_API ImmExporter_CreateSequence(
    int type,
    int caps,
    float bgR, float bgG, float bgB,
    uint32_t frameRate,
    int64_t maxMemory,
    int64_t maxRenderCalls,
    int64_t maxTriangles,
    int64_t maxSoundChannels)
{
    ImmExporter::Sequence* seq = new ImmExporter::Sequence();
    ImmExporter::Sequence::Requirements reqs = {};
    reqs.mMaxMemory = maxMemory;
    reqs.mMaxRenderCalls = maxRenderCalls;
    reqs.mMaxTriangles = maxTriangles;
    reqs.mMaxSoundChannels = maxSoundChannels;

    ImmExporter::Sequence::Type seqType = ImmExporter::Sequence::Type::Still;
    if (type >= 0 && type < static_cast<int>(ImmExporter::Sequence::Type::COUNT))
        seqType = static_cast<ImmExporter::Sequence::Type>(type);

    ImmCore::vec3 bg(bgR, bgG, bgB);
    if (!seq->Init(seqType, static_cast<uint8_t>(caps), reqs, bg, frameRate))
    {
        delete seq;
        return nullptr;
    }
    return seq;
}

extern "C" UNITY_INTERFACE_EXPORT void UNITY_INTERFACE_API ImmExporter_DestroySequence(void* sequenceHandle)
{
    ImmExporter::Sequence* seq = reinterpret_cast<ImmExporter::Sequence*>(sequenceHandle);
    if (seq == nullptr)
        return;

    seq->Deinit();
    delete seq;
}

extern "C" UNITY_INTERFACE_EXPORT void* UNITY_INTERFACE_API ImmExporter_CreatePaintLayer(
    void* sequenceHandle,
    void* parentLayerHandle,
    const char* name,
    int visible,
    float opacity,
    const ImmExporterTransformC* transform,
    const ImmExporterTransformC* pivot,
    int isTimeline,
    int64_t durationTicks,
    uint32_t maxRepeatCount)
{
    ImmExporter::Sequence* seq = reinterpret_cast<ImmExporter::Sequence*>(sequenceHandle);
    if (seq == nullptr)
        return nullptr;

    ImmExporter::Layer* parent = reinterpret_cast<ImmExporter::Layer*>(parentLayerHandle);
    if (parent == nullptr)
        parent = seq->GetRoot();
    ImmExporter::Layer* layer = seq->CreateLayer(parent);
    if (layer == nullptr)
        return nullptr;

    const ImmCore::trans3d t = ImmExporterMakeTransform(transform);
    const ImmCore::trans3d p = ImmExporterMakeTransform(pivot);

    ImmCore::piString wname;
    if (name != nullptr && name[0] != '\0')
        wname.InitCopyS(name);
    else
        wname.InitCopyW(L"Paint");

    const bool ok = layer->Init(
        ImmExporter::Layer::Type::Paint,
        wname.GetS(),
        visible != 0,
        t,
        p,
        opacity,
        isTimeline != 0,
        static_cast<ImmCore::piTick>(durationTicks),
        maxRepeatCount);

    wname.End();
    if (!ok)
        return nullptr;

    ImmExporter::LayerPaint* paint = new ImmExporter::LayerPaint();
    paint->Init();
    layer->SetImplementation(paint);
    return layer;
}

extern "C" UNITY_INTERFACE_EXPORT void* UNITY_INTERFACE_API ImmExporter_CreateGroupLayer(
    void* sequenceHandle,
    void* parentLayerHandle,
    const char* name,
    int visible,
    float opacity,
    const ImmExporterTransformC* transform,
    const ImmExporterTransformC* pivot,
    int isTimeline,
    int64_t durationTicks,
    uint32_t maxRepeatCount)
{
    ImmExporter::Sequence* seq = reinterpret_cast<ImmExporter::Sequence*>(sequenceHandle);
    if (seq == nullptr)
        return nullptr;

    ImmExporter::Layer* parent = reinterpret_cast<ImmExporter::Layer*>(parentLayerHandle);
    if (parent == nullptr)
        parent = seq->GetRoot();
    ImmExporter::Layer* layer = seq->CreateLayer(parent);
    if (layer == nullptr)
        return nullptr;

    const ImmCore::trans3d t = ImmExporterMakeTransform(transform);
    const ImmCore::trans3d p = ImmExporterMakeTransform(pivot);

    ImmCore::piString wname;
    if (name != nullptr && name[0] != '\0')
        wname.InitCopyS(name);
    else
        wname.InitCopyW(L"Group");

    const bool ok = layer->Init(
        ImmExporter::Layer::Type::Group,
        wname.GetS(),
        visible != 0,
        t,
        p,
        opacity,
        isTimeline != 0,
        static_cast<ImmCore::piTick>(durationTicks),
        maxRepeatCount);

    wname.End();
    if (!ok)
        return nullptr;

    return layer;
}

struct ImmExporterSoundPropertiesC
{
    int spatialType;
    float gain;
    int loop, attenuation;
    float distanceMin, distanceMax;
    int modifier;
    float angleInX, angleInY, angleBand, attenuationOutside;
};
static_assert(sizeof(ImmExporterSoundPropertiesC) == 44, "Sound properties ABI changed");

static bool ImmExporterValidSoundProperties(const ImmExporterSoundPropertiesC* sound)
{
    if (!sound || sound->spatialType < 0 || sound->spatialType > 2 || sound->attenuation < 0 || sound->attenuation > 2 ||
        sound->modifier < 0 || sound->modifier > 2 || (sound->loop != 0 && sound->loop != 1)) return false;
    for (float value : { sound->gain, sound->distanceMin, sound->distanceMax, sound->angleInX,
        sound->angleInY, sound->angleBand, sound->attenuationOutside })
        if (!std::isfinite(value) || value < 0) return false;
    return sound->distanceMax >= sound->distanceMin &&
        (sound->modifier == 0 || sound->spatialType == 2) &&
        (sound->modifier != 0 || (sound->angleInX == 0 && sound->angleInY == 0 && sound->angleBand == 0 && sound->attenuationOutside == 0)) &&
        (sound->modifier != 1 || sound->angleInY == 0);
}

extern "C" UNITY_INTERFACE_EXPORT void* UNITY_INTERFACE_API ImmExporter_CreateSoundLayer(
    void* sequenceHandle, void* parentLayerHandle, const char* name, int visible, float opacity,
    const ImmExporterTransformC* transform, const ImmExporterTransformC* pivot,
    int isTimeline, int64_t durationTicks, uint32_t maxRepeatCount, const ImmExporterSoundPropertiesC* properties)
{
    auto* seq = reinterpret_cast<ImmExporter::Sequence*>(sequenceHandle);
    auto* parent = reinterpret_cast<ImmExporter::Layer*>(parentLayerHandle);
    if (!seq || !ImmExporterValidSoundProperties(properties) || durationTicks < 0 ||
        (parent && parent->GetType() != ImmExporter::Layer::Type::Group)) return nullptr;
    if (!parent) parent = seq->GetRoot();
    auto* layer = seq->CreateLayer(parent);
    if (!layer) return nullptr;
    ImmCore::piString wname;
    if (name && name[0]) wname.InitCopyS(name);
    else wname.InitCopyW(L"Sound");
    const bool ok = layer->Init(ImmExporter::Layer::Type::Sound, wname.GetS(), visible != 0,
        ImmExporterMakeTransform(transform), ImmExporterMakeTransform(pivot), opacity,
        isTimeline != 0, static_cast<ImmCore::piTick>(durationTicks), maxRepeatCount);
    wname.End();
    if (!ok) return nullptr;
    auto* sound = new ImmExporter::LayerSound();
    sound->Init();
    layer->SetImplementation(sound);
    sound->SetSpatialType(static_cast<ImmExporter::LayerSound::SpatialType>(properties->spatialType));
    sound->SetGain(properties->gain);
    sound->SetLooping(properties->loop != 0);
    ImmExporter::LayerSound::AttenuationParameters attenuation{};
    attenuation.mType = static_cast<ImmExporter::LayerSound::AttenuationType>(properties->attenuation);
    attenuation.mMin = properties->distanceMin;
    attenuation.mMax = properties->distanceMax;
    sound->SetAttenuation(attenuation);
    ImmExporter::LayerSound::ModifierParameters modifier{};
    modifier.mType = static_cast<ImmExporter::LayerSound::ModifierType>(properties->modifier);
    if (properties->modifier == 1)
    {
        modifier.mParams.mDirectionalCone = { properties->angleInX, properties->angleBand, properties->attenuationOutside };
    }
    else if (properties->modifier == 2)
    {
        modifier.mParams.mDirectionalFrus = { properties->angleInX, properties->angleInY, properties->angleBand, properties->attenuationOutside };
    }
    sound->SetModifier(modifier);
    return layer;
}

extern "C" bool UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmExporter_SoundSetPcm16(
    void* layerHandle, int sampleRate, int channels, const uint8_t* bytes, uint64_t size)
{
    auto* layer = reinterpret_cast<ImmExporter::Layer*>(layerHandle);
    if (!layer || layer->GetType() != ImmExporter::Layer::Type::Sound || !bytes || size == 0 || size > INT32_MAX ||
        sampleRate < 8000 || sampleRate > 192000 || (channels != 1 && channels != 2 && channels != 4) ||
        size % (static_cast<uint64_t>(channels) * 2) != 0) return false;
    auto* sound = reinterpret_cast<ImmExporter::LayerSound*>(layer->GetImplementation());
    if (!sound || ((sound->GetType() == ImmExporter::LayerSound::SpatialType::Ambisonic) != (channels == 4))) return false;
    // Borrow only for the synchronous deep copy; never free or retain the caller's buffer.
    ImmCore::piWav wave;
    wave.Make(sampleRate, channels, 16, const_cast<uint8_t*>(bytes), size);
    return sound->AssignAsset(&wave, false);
}

extern "C" bool UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmExporter_SoundSetEncoded(
    void* layerHandle, int format, int sampleRate, int channels, const uint8_t* bytes, uint64_t size)
{
    auto* layer = reinterpret_cast<ImmExporter::Layer*>(layerHandle);
    if (!layer || layer->GetType() != ImmExporter::Layer::Type::Sound || size == 0 || size > INT32_MAX) return false;
    int actualChannels = 0, actualRate = 0;
    if (!ImmCore::InspectEncodedAudio(bytes, size, static_cast<uint32_t>(format), actualChannels, actualRate) ||
        channels != actualChannels || sampleRate != actualRate) return false;
    auto* sound = reinterpret_cast<ImmExporter::LayerSound*>(layer->GetImplementation());
    if (!sound || ((sound->GetType() == ImmExporter::LayerSound::SpatialType::Ambisonic) != (channels == 4))) return false;
    sound->AssignEncodedAsset(static_cast<uint32_t>(format), static_cast<uint32_t>(channels), bytes, static_cast<size_t>(size));
    return true;
}

extern "C" bool UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmExporter_SoundSetSourceMetadata(void* layerHandle, float duration, int playing)
{
    auto* layer = reinterpret_cast<ImmExporter::Layer*>(layerHandle);
    if (!layer || layer->GetType() != ImmExporter::Layer::Type::Sound || !std::isfinite(duration) || duration < 0 || (playing != 0 && playing != 1)) return false;
    auto* sound = reinterpret_cast<ImmExporter::LayerSound*>(layer->GetImplementation());
    if (!sound) return false;
    sound->SetSourceMetadata(duration, playing != 0);
    return true;
}

extern "C" UNITY_INTERFACE_EXPORT void* UNITY_INTERFACE_API ImmExporter_CreatePictureLayer(
    void* sequenceHandle, void* parentLayerHandle, const char* name, int visible, float opacity,
    const ImmExporterTransformC* transform, const ImmExporterTransformC* pivot,
    int isTimeline, int64_t durationTicks, uint32_t maxRepeatCount, int pictureType, int viewerLocked)
{
    auto* seq = reinterpret_cast<ImmExporter::Sequence*>(sequenceHandle);
    auto* parent = reinterpret_cast<ImmExporter::Layer*>(parentLayerHandle);
    if (!seq || pictureType < 0 || pictureType > 4 || durationTicks < 0 ||
        (parent && parent->GetType() != ImmExporter::Layer::Type::Group)) return nullptr;
    if (!parent) parent = seq->GetRoot();
    auto* layer = seq->CreateLayer(parent);
    if (!layer) return nullptr;
    ImmCore::piString wname;
    if (name && name[0]) wname.InitCopyS(name);
    else wname.InitCopyW(L"Picture");
    bool ok = layer->Init(ImmExporter::Layer::Type::Picture, wname.GetS(), visible != 0,
        ImmExporterMakeTransform(transform), ImmExporterMakeTransform(pivot), opacity,
        isTimeline != 0, static_cast<ImmCore::piTick>(durationTicks), maxRepeatCount);
    wname.End();
    if (!ok) return nullptr;
    auto* picture = new ImmExporter::LayerPicture();
    picture->Init();
    layer->SetImplementation(picture);
    picture->SetType(static_cast<ImmExporter::LayerPicture::PictureType>(pictureType));
    picture->SetIsViewerLocked(viewerLocked != 0);
    return layer;
}

static void* ImmExporterCreateSpawnAreaLayer(
    void* sequenceHandle, void* parentLayerHandle, const char* name,
    int visible, float opacity, const ImmExporterTransformC* transform,
    const ImmExporterTransformC* pivot, int isTimeline, int64_t durationTicks,
    uint32_t maxRepeatCount, int floorLevel)
{
    ImmExporter::Sequence* seq = reinterpret_cast<ImmExporter::Sequence*>(sequenceHandle);
    if (seq == nullptr)
        return nullptr;

    ImmExporter::Layer* parent = reinterpret_cast<ImmExporter::Layer*>(parentLayerHandle);
    if (parent == nullptr)
        parent = seq->GetRoot();
    ImmExporter::Layer* layer = seq->CreateLayer(parent);
    if (layer == nullptr)
        return nullptr;

    const ImmCore::trans3d t = ImmExporterMakeTransform(transform);
    ImmCore::piString wname;
    if (name != nullptr && name[0] != '\0')
        wname.InitCopyS(name);
    else
        wname.InitCopyW(L"Validation Camera");

    const bool ok = layer->Init(
        ImmExporter::Layer::Type::SpawnArea,
        wname.GetS(),
        visible != 0,
        t,
        ImmExporterMakeTransform(pivot),
        opacity,
        isTimeline != 0,
        ImmCore::piTick(durationTicks),
        maxRepeatCount);
    wname.End();
    if (!ok)
        return nullptr;

    ImmExporter::LayerSpawnArea* spawnArea = new ImmExporter::LayerSpawnArea();
    if (!spawnArea->Init())
    {
        delete spawnArea;
        return nullptr;
    }
    spawnArea->SetTracking(
        floorLevel != 0
            ? ImmExporter::LayerSpawnArea::TrackingLevel::Floor
            : ImmExporter::LayerSpawnArea::TrackingLevel::Eye);
    ImmExporter::LayerSpawnArea::Volume volume = {};
    volume.mType = ImmExporter::LayerSpawnArea::Volume::Type::Sphere;
    volume.mShape.mSphere = ImmCore::vec4(0.0f, 0.0f, 0.0f, 0.01f);
    volume.mAllowTranslationX = false;
    volume.mAllowTranslationY = false;
    volume.mAllowTranslationZ = false;
    spawnArea->SetVolume(volume);
    layer->SetImplementation(spawnArea);

    // First spawn area created becomes the sequence default; hosts can override
    // it with ImmExporter_SetInitialSpawnArea once the layer tree is complete.
    if (seq->GetInitialSpawnArea() == nullptr)
        seq->SetInitialSpawnArea(layer);
    return layer;
}

extern "C" UNITY_INTERFACE_EXPORT void* UNITY_INTERFACE_API ImmExporter_CreateSpawnAreaLayer(
    void* sequenceHandle, void* parentLayerHandle, const char* name,
    const ImmExporterTransformC* transform, int floorLevel)
{
    return ImmExporterCreateSpawnAreaLayer(sequenceHandle, parentLayerHandle, name,
        1, 1.0f, transform, nullptr, 0, 0, 0, floorLevel);
}

extern "C" UNITY_INTERFACE_EXPORT void* UNITY_INTERFACE_API ImmExporter_CreateSpawnAreaLayerWithProperties(
    void* sequenceHandle, void* parentLayerHandle, const char* name,
    int visible, float opacity, const ImmExporterTransformC* transform,
    const ImmExporterTransformC* pivot, int isTimeline, int64_t durationTicks,
    uint32_t maxRepeatCount, int floorLevel)
{
    auto* layer = static_cast<ImmExporter::Layer*>(ImmExporterCreateSpawnAreaLayer(sequenceHandle, parentLayerHandle, name,
        visible, opacity, transform, pivot, isTimeline, durationTicks, maxRepeatCount, floorLevel));
    if (layer && visible == 0)
    {
        // Layerdes has no base visibility field; encode the hidden startup value
        // as a channel key. Explicit caller keys at time zero can replace it.
        ImmExporter::Layer::AnimValue value{};
        value.mBool = false;
        if (!layer->AddKey(ImmCore::piTick(0), ImmExporter::Layer::AnimProperty::Visibility,
            value, ImmExporter::Layer::InterpolationType::None)) return nullptr;
    }
    return layer;
}

// Pick which spawn-area layer the sequence treats as its default viewpoint.
extern "C" bool UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmExporter_SetInitialSpawnArea(
    void* sequenceHandle,
    void* layerHandle)
{
    ImmExporter::Sequence* seq = reinterpret_cast<ImmExporter::Sequence*>(sequenceHandle);
    ImmExporter::Layer* layer = reinterpret_cast<ImmExporter::Layer*>(layerHandle);
    if (seq == nullptr || layer == nullptr || layer->GetType() != ImmExporter::Layer::Type::SpawnArea)
        return false;

    seq->SetInitialSpawnArea(layer);
    return true;
}

// volumeType: 0 = sphere (extentX is the radius), 1 = box (extents are radii).
// locomotionMask uses the same encoding the importer reports: bit2 = allow X,
// bit1 = allow Y, bit0 = allow Z.
extern "C" bool UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmExporter_SpawnAreaSetProperties(
    void* layerHandle,
    int volumeType,
    float offsetX, float offsetY, float offsetZ,
    float extentX, float extentY, float extentZ,
    int locomotionMask)
{
    ImmExporter::Layer* layer = reinterpret_cast<ImmExporter::Layer*>(layerHandle);
    if (layer == nullptr || layer->GetType() != ImmExporter::Layer::Type::SpawnArea)
        return false;

    ImmExporter::LayerSpawnArea* spawnArea =
        reinterpret_cast<ImmExporter::LayerSpawnArea*>(layer->GetImplementation());
    if (spawnArea == nullptr)
        return false;

    ImmExporter::LayerSpawnArea::Volume volume = spawnArea->GetVolume();
    if (volumeType == static_cast<int>(ImmExporter::LayerSpawnArea::Volume::Type::Box))
    {
        volume.mType = ImmExporter::LayerSpawnArea::Volume::Type::Box;
        const ImmCore::vec3 centre(offsetX, offsetY, offsetZ);
        const ImmCore::vec3 radii(extentX, extentY, extentZ);
        volume.mShape.mBox = ImmCore::bound3(centre - radii, centre + radii);
    }
    else
    {
        volume.mType = ImmExporter::LayerSpawnArea::Volume::Type::Sphere;
        volume.mShape.mSphere = ImmCore::vec4(offsetX, offsetY, offsetZ, extentX);
    }

    volume.mAllowTranslationX = (locomotionMask & 4) != 0;
    volume.mAllowTranslationY = (locomotionMask & 2) != 0;
    volume.mAllowTranslationZ = (locomotionMask & 1) != 0;

    spawnArea->SetVolume(volume);
    return true;
}

extern "C" UNITY_INTERFACE_EXPORT void* UNITY_INTERFACE_API ImmExporter_CreateDrawing(void* paintLayerHandle)
{
    ImmExporter::Layer* layer = reinterpret_cast<ImmExporter::Layer*>(paintLayerHandle);
    if (layer == nullptr || layer->GetType() != ImmExporter::Layer::Type::Paint)
        return nullptr;

    ImmExporter::LayerPaint* paint = reinterpret_cast<ImmExporter::LayerPaint*>(layer->GetImplementation());
    if (paint == nullptr)
        return nullptr;

    const uint32_t drawingIndex = paint->GetNumDrawings();
    ImmExporter::Drawing* drawing = paint->CreateDrawing();
    if (drawing == nullptr)
        return nullptr;

    ImmExporterDrawingHandle* handle = new ImmExporterDrawingHandle();
    handle->paint = paint;
    handle->drawing = drawing;
    handle->index = drawingIndex;
    return handle;
}

extern "C" UNITY_INTERFACE_EXPORT void UNITY_INTERFACE_API ImmExporter_DestroyDrawing(void* drawingHandle)
{
    ImmExporterDrawingHandle* handle = reinterpret_cast<ImmExporterDrawingHandle*>(drawingHandle);
    if (handle == nullptr)
        return;
    delete handle;
}

extern "C" UNITY_INTERFACE_EXPORT uint32_t UNITY_INTERFACE_API ImmExporter_GetDrawingIndex(void* drawingHandle)
{
    ImmExporterDrawingHandle* handle = reinterpret_cast<ImmExporterDrawingHandle*>(drawingHandle);
    if (handle == nullptr)
        return 0;
    return handle->index;
}

extern "C" UNITY_INTERFACE_EXPORT bool UNITY_INTERFACE_API ImmExporter_DrawingInit(void* drawingHandle, uint32_t numElements, int flipped)
{
    ImmExporterDrawingHandle* handle = reinterpret_cast<ImmExporterDrawingHandle*>(drawingHandle);
    if (handle == nullptr || handle->drawing == nullptr)
        return false;
    return handle->drawing->Init(numElements, flipped != 0);
}

extern "C" UNITY_INTERFACE_EXPORT void* UNITY_INTERFACE_API ImmExporter_DrawingGetElement(void* drawingHandle, uint32_t elementIndex)
{
    ImmExporterDrawingHandle* handle = reinterpret_cast<ImmExporterDrawingHandle*>(drawingHandle);
    if (handle == nullptr || handle->drawing == nullptr)
        return nullptr;
    return handle->drawing->GetElement(elementIndex);
}

extern "C" UNITY_INTERFACE_EXPORT bool UNITY_INTERFACE_API ImmExporter_ElementInit(
    void* elementHandle,
    uint32_t numPoints,
    int brushSectionType,
    int visibilityType)
{
    ImmExporter::Element* element = reinterpret_cast<ImmExporter::Element*>(elementHandle);
    if (element == nullptr)
        return false;
    return element->Init(
        numPoints,
        static_cast<ImmExporter::Element::BrushSectionType>(brushSectionType),
        static_cast<ImmExporter::Element::VisibilityType>(visibilityType));
}

extern "C" UNITY_INTERFACE_EXPORT bool UNITY_INTERFACE_API ImmExporter_ElementSetPoint(
    void* elementHandle,
    uint32_t pointIndex,
    const ImmExporterPointC* point)
{
    ImmExporter::Element* element = reinterpret_cast<ImmExporter::Element*>(elementHandle);
    if (element == nullptr || point == nullptr)
        return false;

    ImmExporter::Point* p = element->GetPoint(pointIndex);
    if (p == nullptr)
        return false;

    p->mPos = ImmCore::vec3(point->px, point->py, point->pz);
    p->mNor = ImmCore::vec3(point->nx, point->ny, point->nz);
    p->mDir = ImmCore::vec3(point->dx, point->dy, point->dz);
    p->mCol = ImmCore::vec3(point->r, point->g, point->b);
    p->mTra = point->a;
    p->mWid = point->width;
    p->mLen = point->length;
    p->mTim = point->time;
    return true;
}

extern "C" UNITY_INTERFACE_EXPORT bool UNITY_INTERFACE_API ImmExporter_ElementSetPoints(
    void* elementHandle,
    uint32_t startPointIndex,
    const ImmExporterPointC* points,
    uint32_t pointCount)
{
    ImmExporter::Element* element = reinterpret_cast<ImmExporter::Element*>(elementHandle);
    if (element == nullptr || (points == nullptr && pointCount != 0))
        return false;
    if (startPointIndex > element->GetNumPoints() || pointCount > element->GetNumPoints() - startPointIndex)
        return false;

    for (uint32_t i = 0; i < pointCount; ++i)
    {
        ImmExporter::Point* destination = element->GetPoint(startPointIndex + i);
        const ImmExporterPointC& source = points[i];
        if (destination == nullptr)
            return false;
        destination->mPos = ImmCore::vec3(source.px, source.py, source.pz);
        destination->mNor = ImmCore::vec3(source.nx, source.ny, source.nz);
        destination->mDir = ImmCore::vec3(source.dx, source.dy, source.dz);
        destination->mCol = ImmCore::vec3(source.r, source.g, source.b);
        destination->mTra = source.a;
        destination->mWid = source.width;
        destination->mLen = source.length;
        destination->mTim = source.time;
    }
    return true;
}

extern "C" UNITY_INTERFACE_EXPORT void UNITY_INTERFACE_API ImmExporter_ComputeElementBounds(void* elementHandle)
{
    ImmExporter::Element* element = reinterpret_cast<ImmExporter::Element*>(elementHandle);
    if (element == nullptr)
        return;
    element->ComputeBoundingBox();
}

extern "C" UNITY_INTERFACE_EXPORT void UNITY_INTERFACE_API ImmExporter_ComputeDrawingBounds(void* drawingHandle)
{
    ImmExporterDrawingHandle* handle = reinterpret_cast<ImmExporterDrawingHandle*>(drawingHandle);
    if (handle == nullptr || handle->drawing == nullptr)
        return;
    handle->drawing->ComputeBoundingBox();
}

extern "C" UNITY_INTERFACE_EXPORT void UNITY_INTERFACE_API ImmExporter_PaintAddFrame(void* paintLayerHandle, uint32_t drawingIndex)
{
    ImmExporter::Layer* layer = reinterpret_cast<ImmExporter::Layer*>(paintLayerHandle);
    if (layer == nullptr || layer->GetType() != ImmExporter::Layer::Type::Paint)
        return;

    ImmExporter::LayerPaint* paint = reinterpret_cast<ImmExporter::LayerPaint*>(layer->GetImplementation());
    if (paint == nullptr)
        return;

    paint->AddFrame(drawingIndex);
}

static bool ImmExporterAddAnimationKey(
    void* layerHandle,
    int property,
    int64_t timeTicks,
    int interpolation,
    int boolValue,
    uint32_t intValue,
    float floatValue,
    double doubleValue,
    const ImmExporterTransformC* transformValue,
    int transformFlip)
{
    ImmExporter::Layer* layer = reinterpret_cast<ImmExporter::Layer*>(layerHandle);
    if (layer == nullptr)
        return false;
    if (property < 0 || property >= static_cast<int>(ImmExporter::Layer::AnimProperty::MAX))
        return false;
    if (interpolation < 0 || interpolation >= static_cast<int>(ImmExporter::Layer::InterpolationType::MAX))
        return false;
    if (transformFlip < 0 || transformFlip > 3 ||
        (transformFlip != 0 && property != static_cast<int>(ImmExporter::Layer::AnimProperty::Transform)))
        return false;

    // Every field is filled from its own argument so the stored key carries
    // exactly what the managed caller sent; the IMM writer only reads the field
    // that belongs to the property being written (see toImmersiveLayer.cpp).
    ImmExporter::Layer::AnimValue value;
    value.mBool = boolValue != 0;
    value.mInt = intValue;
    value.mFloat = floatValue;
    value.mDouble = doubleValue;
    value.mTransform = ImmExporterMakeTransform(transformValue);
    value.mTransform.mFlip = static_cast<ImmCore::flip3>(transformFlip);

    return layer->AddKey(
        static_cast<ImmCore::piTick>(timeTicks),
        static_cast<ImmExporter::Layer::AnimProperty>(property),
        value,
        static_cast<ImmExporter::Layer::InterpolationType>(interpolation));
}

extern "C" bool UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmExporter_LayerAddAnimationKey(
    void* layerHandle, int property, int64_t timeTicks, int interpolation,
    int boolValue, uint32_t intValue, float floatValue, double doubleValue,
    const ImmExporterTransformC* transformValue)
{
    return ImmExporterAddAnimationKey(layerHandle, property, timeTicks, interpolation,
        boolValue, intValue, floatValue, doubleValue, transformValue, 0);
}

extern "C" bool UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmExporter_LayerAddAnimationKeyWithFlip(
    void* layerHandle, int property, int64_t timeTicks, int interpolation,
    int boolValue, uint32_t intValue, float floatValue, double doubleValue,
    const ImmExporterTransformC* transformValue, int transformFlip)
{
    return ImmExporterAddAnimationKey(layerHandle, property, timeTicks, interpolation,
        boolValue, intValue, floatValue, doubleValue, transformValue, transformFlip);
}

extern "C" bool UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmExporter_LayerSetTransformFlips(
    void* layerHandle, int transformFlip, int pivotFlip)
{
    auto* layer = reinterpret_cast<ImmExporter::Layer*>(layerHandle);
    if (!layer || transformFlip < 0 || transformFlip > 3 || pivotFlip < 0 || pivotFlip > 3)
        return false;
    auto transform = layer->GetTransform();
    auto pivot = layer->GetPivot();
    transform.mFlip = static_cast<ImmCore::flip3>(transformFlip);
    pivot.mFlip = static_cast<ImmCore::flip3>(pivotFlip);
    layer->SetTransform(transform);
    layer->SetPivot(pivot);
    return true;
}

extern "C" bool UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API ImmExporter_PaintSetMaxRepeatCount(void* paintLayerHandle, uint32_t maxRepeatCount)
{
    ImmExporter::Layer* layer = reinterpret_cast<ImmExporter::Layer*>(paintLayerHandle);
    if (layer == nullptr || layer->GetType() != ImmExporter::Layer::Type::Paint)
        return false;

    auto* paint = reinterpret_cast<ImmExporter::LayerPaint*>(layer->GetImplementation());
    if (paint == nullptr)
        return false;
    paint->SetMaxRepeatCount(maxRepeatCount);
    return true;
}

extern "C" UNITY_INTERFACE_EXPORT bool UNITY_INTERFACE_API ImmExporter_ExportToFile(
    void* sequenceHandle,
    const char* fileName,
    int opusBitrate,
    int audioType)
{
    ImmExporter::Sequence* seq = reinterpret_cast<ImmExporter::Sequence*>(sequenceHandle);
    if (seq == nullptr || fileName == nullptr || fileName[0] == '\0')
        return false;

    return ImmExporter::ExportToFile(
        fileName,
        seq,
        opusBitrate,
        static_cast<ImmExporter::tiLayerSound::AudioType>(audioType));
}

extern "C" UNITY_INTERFACE_EXPORT void* UNITY_INTERFACE_API ImmExporter_ExportToMemory(
    void* sequenceHandle,
    int opusBitrate,
    int audioType)
{
    ImmExporter::Sequence* seq = reinterpret_cast<ImmExporter::Sequence*>(sequenceHandle);
    if (seq == nullptr)
        return nullptr;

    ImmExporterMemoryHandle* result = new ImmExporterMemoryHandle();
    if (!result->data.Init(1024, false) || !ImmExporter::ExportToMemory(
            &result->data,
            seq,
            opusBitrate,
            static_cast<ImmExporter::tiLayerSound::AudioType>(audioType),
            nullptr))
    {
        result->data.End();
        delete result;
        return nullptr;
    }
    return result;
}

extern "C" UNITY_INTERFACE_EXPORT const void* UNITY_INTERFACE_API ImmExporter_GetMemoryData(void* memoryHandle)
{
    ImmExporterMemoryHandle* handle = reinterpret_cast<ImmExporterMemoryHandle*>(memoryHandle);
    if (handle == nullptr || handle->data.GetLength() == 0)
        return nullptr;
    return handle->data.GetAddress(0);
}

extern "C" UNITY_INTERFACE_EXPORT uint64_t UNITY_INTERFACE_API ImmExporter_GetMemorySize(void* memoryHandle)
{
    ImmExporterMemoryHandle* handle = reinterpret_cast<ImmExporterMemoryHandle*>(memoryHandle);
    return handle == nullptr ? 0 : handle->data.GetLength();
}

extern "C" UNITY_INTERFACE_EXPORT void UNITY_INTERFACE_API ImmExporter_DestroyMemory(void* memoryHandle)
{
    ImmExporterMemoryHandle* handle = reinterpret_cast<ImmExporterMemoryHandle*>(memoryHandle);
    if (handle == nullptr)
        return;
    handle->data.End();
    delete handle;
}
