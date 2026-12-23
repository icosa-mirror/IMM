#pragma once

#include <vector>

#include "libImmCore/src/libBasics/piString.h"
#include "libImmCore/src/libBasics/piVecTypes.h"
#include "libImmCore/src/libBasics/piLog.h"
#include "libImmCore/src/libWave/piWave.h"

namespace ImmImporter
{

	class LayerSound
	{
	public:
        enum class Type : uint32_t
        {
            Flat = 0,       // Headlock/traditional
            Ambisonic = 1,  // 360
            Positional = 2, // 3D        
            Num = 3
        };

        enum class AttenuationType : uint32_t
        {
            None = 0,
            Linear = 1,
            Logarithmic = 2,
            //InverseSquare = 3
            Num = 3
        };

        struct AttenuationParameters
        {
            AttenuationType mType;
            float           mMin;
            float           mMax;
        };

        // Note. I think the Attenuation above should be just one more type of modifier, not it's own thing
        enum class ModifierType : uint32_t
        {
            None = 0,
            DirectionalCone = 1,      // Directional decay in a circular  shape, only for "Positional" sounds
            DirectionalFrus = 2,      // Directional decay in a rectangle shape, only for "Positional" sounds
            Num = 3
        };

        struct ModifierParameters
        {
            ModifierType mType;
            struct // if i make this a union, the constructors have issues (is there a way I can tell the compiler which union member needs to win?)
            {
                struct
                {
                    float mAngleIn;   // in radians, convert to degrees for user input/UI purposes
                    float mAngleBand; // in radians. angleOut will be angleIn = angleBand
                    float mAttenOut;  // value of the attenuation at angleOut
                }mDirectionalCone;
                struct
                {
                    float mAngleInX;
                    float mAngleInY;
                    float mAngleBand; // in radians
                    float mAttenOut;  // value of the attenuation at angleOut
                }mDirectionalFrus;
            }mParams;
        };


		LayerSound();
		~LayerSound();

		bool Init(bool loop, bool play, float gain, 
                  const AttenuationParameters & attenParams,
                  const ModifierParameters & modifParams,
                  Type type, float duration, ImmCore::piLog *log);
		void Deinit(void);

        struct RuntimePlaybackState
        {
            bool playing;
            bool paused;
            uint64_t offset;
            bool forceRestart;
            float volume;
        };

        RuntimePlaybackState CaptureRuntimePlaybackState() const;
        void RestoreRuntimePlaybackState(const RuntimePlaybackState& state);
        void ResetRuntimePlaybackState();

		void SetPlaying(bool value, uint64_t microseconds = 0);
        void SetPaused(bool value);
        void SetVolume(float value);
        void SetType(Type type); // only so we are able to fix old drawings and backwards compatibiliyu. Otherwise, architecturally it doesn't have sense for this function ot exist
        void SetForceRestart(bool force);
            
        float GetGain(void) const { return mGain; }
        void SetMix(float gain, bool loop) { mGain = gain; mLoop = loop; mMixEdited = true; }
        bool MixEdited() const { return mMixEdited; }
        struct Spatial
        {
            int32_t type = 0, attenuation = 0, modifier = 0;
            float nearDistance = 0, farDistance = 0, angleX = 0, angleY = 0, band = 0, outside = 0;
        };
        Spatial GetSpatial() const;
        void SetSpatial(const Spatial &spatial);
        bool SpatialEdited() const { return mSpatialEdited; }
        // The queued edit and undo history share the inactive side of a source swap.
        // Keep compressed bytes intact so undo never needs a decode/encode cycle.
        struct SourceSwap
        {
            SourceSwap() { wave.Init(); }
            ~SourceSwap() { wave.Deinit(); }
            SourceSwap(const SourceSwap &) = delete;
            SourceSwap &operator=(const SourceSwap &) = delete;
            ImmCore::piWav wave;
            bool compressed = false;
            float duration = 0;
            uint32_t format = 0, channels = 0;
            std::vector<uint8_t> encoded;
            uint64_t version = 0;
        };
        uint64_t SourceVersion() const { return mSourceVersion; }
        void SwapSource(SourceSwap &other);
        bool CopyAudioFrom(const LayerSound &source);
        void InvalidateVoice() { mVoiceDirty = true; }
        bool VoiceDirty() const { return mVoiceDirty; }
        void VoiceReset() { mVoiceDirty = false; }
        float MonitorGain() const { return mMuted || mExcluded ? 0.0f : (mPreviewGain >= 0 ? mPreviewGain : mGain); }
        float mPreviewGain = -1.0f;
        bool mMuted = false, mSolo = false, mExcluded = false;
        float GetSourceDuration() const { return mSourceDuration; }
        bool GetSourcePlaying() const { return mSourcePlaying; }
        float GetVolume(void)const;
        Type GetType(void) const;
        void GetAttenuation(AttenuationParameters *res) const;
        void GetModifier(ModifierParameters *res) const;

        uint64_t GetOffset(void) const { return mOffset; }
        inline bool GetLooping(void) const { return mLoop; }
		inline bool GetPlaying(void) const { return mPlay; }
        inline bool GetPaused(void) const { return mPaused; }
        inline bool GetForceRestart(void) const { return mForceRestart; }
        inline bool GetCompressed(void) { return mCompressed; }
//		inline float GetDuration(void) const { return mDuration; }

        inline void SetCompressed(bool c) { mCompressed = c; }
        inline ImmCore::piWav * GetSound(void) { return &mSound; }
        bool SetEncodedSound(uint32_t format, uint32_t channels, const uint8_t* data, uint64_t size);
        uint32_t GetEncodedFormat(void) const { return mEncodedFormat; }
        uint32_t GetEncodedChannels(void) const { return mEncodedChannels; }
        const std::vector<uint8_t>& GetEncodedSound(void) const { return mEncodedSound; }

		int GetGpuId(void) const;
		void SetGpuId(int id);

	private:
        Type     mType;
        ImmCore::piWav    mSound;
        uint32_t mEncodedFormat;
        uint32_t mEncodedChannels;
        std::vector<uint8_t> mEncodedSound;
        

        AttenuationParameters mAttenuation;
        ModifierParameters mModifier;
        float    mGain;
        bool     mMixEdited = false;
        uint64_t mSourceVersion = 0, mNextSourceVersion = 1;
        bool mVoiceDirty = false;
        bool mSpatialEdited = false;
        float mSourceDuration = 0;
        bool mSourcePlaying = false;
		float    mDuration;
		bool     mLoop;
        bool     mForceRestart;
        // these are ot to be serialized, these are runtime playback/animation controls
        uint64_t mOffset;
        bool     mPaused;
        bool     mPlay;
        bool     mCompressed; // if compressed, mSound is actually not a piWav, but just a binary blob with an OPUS file in it
        float    mVolume;

		int mGpuId;
	};

}
