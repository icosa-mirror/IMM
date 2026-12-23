#pragma once

#include "libImmCore/src/libBasics/piString.h"
#include "libImmCore/src/libBasics/piLog.h"
#include "libImmCore/src/libBasics/piVecTypes.h"
#include "libImmCore/src/libBasics/piStr.h"
#include "libImmCore/src/libBasics/piTypes.h"
#include "libImmCore/src/libBasics/piTArray.h"

namespace ExePlayer
{
    class Settings
    {
    public:
        struct Files
        {
            ImmCore::piTArray<ImmCore::piString> mLoad;
        } mFiles;

        struct Window
        {
            bool mFullScreen;
            int mPositionX;
            int mPositionY;
            int mWidth;
            int mHeight;
        } mWindow;

        struct Playback
        {
            ImmCore::trans3d mLocation;			// in world coordinates. This is normally identity in Spaces and our normal player
            struct
            {
                ImmCore::piString mLocation;
                ImmCore::trans3d mCustom;
            }mPlayerSpawn;
        }mPlayback;

        struct Sound
        {
            ImmCore::piString mDevice;
        } mSound;

        struct  UI
        {
            bool mEnableHaptics;
            bool mLeftHanded;
            float UISoundVolume;
        }mUI;


        struct Rendering
        {
            enum class API
            {
                GL = 0,
                DX = 1,
                GLES = 2,
                Metal = 3,
                Vulkan = 4
            };

            enum Technique : int
            {
                Static = 0,
                Pretessellated = 1
            };

            enum class XRRuntime
            {
                Legacy = 0,
                OpenXR = 1
            };

            API        mRenderingAPI;
            XRRuntime  mXRRuntime;
            Technique  mRenderingTechnique;
            enum class Models { Solid, Disabled, Authored };
            Models mModels = Models::Solid;
            bool mEnableVR;
            float mPixelDensity;
            int mSupersampling;
        } mRendering;

    public:
        Settings();
        ~Settings();

        bool Init(const wchar_t* file, ImmCore::piLog* log);
        void End(void);
    };
}
