#include "libImmCore/src/libBasics/piFileName.h"
#include "libImmCore/src/libBasics/piFile.h"
#include "layerSound.h"

using namespace ImmCore;

namespace ImmImporter
{

    LayerSound::RuntimePlaybackState LayerSound::CaptureRuntimePlaybackState() const
    {
        return { mPlay, mPaused, mOffset, mForceRestart, mVolume };
    }

    void LayerSound::RestoreRuntimePlaybackState(const RuntimePlaybackState& state)
    {
        mPlay = state.playing;
        mPaused = state.paused;
        mOffset = state.offset;
        mForceRestart = state.forceRestart;
        mVolume = state.volume;
    }

    void LayerSound::ResetRuntimePlaybackState()
    {
        RestoreRuntimePlaybackState({ mSourcePlaying, false, 0, false, 0.0f });
    }

	LayerSound::LayerSound()
	{
		mEncodedFormat = 0;
		mEncodedChannels = 0;
	}

	LayerSound::~LayerSound()
	{
	}

	bool LayerSound::Init(bool loop, bool play, float gain, 
                          const AttenuationParameters & attenParams,
                          const ModifierParameters & modifParams,
                          Type type, float duration, piLog *log)
	{
        mType = type;

		mGpuId = -1;
		//mDuration = duration;
		mVolume = 0.0f;
        mGain = gain;
        mSourceDuration = duration;
        mSourcePlaying = play;
        mAttenuation = attenParams;
        mModifier = modifParams;
		mPlay = play;
		mLoop = loop;
        mPaused = false;
        mForceRestart = false;
#if !defined(IMM_WEB_DECODER)
        mSound.Init();
#endif
        mOffset = 0;
        mCompressed = false;
		return true;
	}

    LayerSound::Spatial LayerSound::GetSpatial() const
    {
        Spatial result;
        result.type = static_cast<int32_t>(mType);
        result.attenuation = static_cast<int32_t>(mAttenuation.mType);
        result.nearDistance = mAttenuation.mMin;
        result.farDistance = mAttenuation.mMax;
        result.modifier = static_cast<int32_t>(mModifier.mType);
        if (mModifier.mType == ModifierType::DirectionalCone)
        {
            const auto &c = mModifier.mParams.mDirectionalCone;
            result.angleX = c.mAngleIn;
            result.band = c.mAngleBand;
            result.outside = c.mAttenOut;
        }
        else if (mModifier.mType == ModifierType::DirectionalFrus)
        {
            const auto &f = mModifier.mParams.mDirectionalFrus;
            result.angleX = f.mAngleInX;
            result.angleY = f.mAngleInY;
            result.band = f.mAngleBand;
            result.outside = f.mAttenOut;
        }
        return result;
    }

    void LayerSound::SetSpatial(const Spatial &s)
    {
        const auto type = static_cast<Type>(s.type);
        if (type != mType) mVoiceDirty = mForceRestart = true;
        mType = type;
        mAttenuation = { static_cast<AttenuationType>(s.attenuation), s.nearDistance, s.farDistance };
        mModifier = {};
        mModifier.mType = static_cast<ModifierType>(s.modifier);
        if (mModifier.mType == ModifierType::DirectionalCone)
            mModifier.mParams.mDirectionalCone = { s.angleX, s.band, s.outside };
        else if (mModifier.mType == ModifierType::DirectionalFrus)
            mModifier.mParams.mDirectionalFrus = { s.angleX, s.angleY, s.band, s.outside };
        mSpatialEdited = true;
    }

    void LayerSound::SwapSource(SourceSwap &other)
    {
        if (other.version == UINT64_MAX) other.version = mNextSourceVersion++;
        std::swap(mSourceVersion, other.version);
        std::swap(mSourceDuration, other.duration);
        std::swap(mCompressed, other.compressed);
        std::swap(mEncodedFormat, other.format);
        std::swap(mEncodedChannels, other.channels);
        mEncodedSound.swap(other.encoded);
        std::swap(mSound, other.wave);
        mVoiceDirty = true;
        mForceRestart = true;
    }

    bool LayerSound::CopyAudioFrom(const LayerSound &source)
    {
        if (!source.mSound.mData || !source.mSound.mDataSize) return false;
        try { mEncodedSound = source.mEncodedSound; }
        catch (const std::bad_alloc &) { return false; }
        mEncodedFormat = source.mEncodedFormat;
        mEncodedChannels = source.mEncodedChannels;
        mCompressed = source.mCompressed;
        if (!mCompressed) return mSound.InitCopy(&source.mSound);
        // Imported Opus uses a raw blob, with no PCM frame count.
        auto *data = malloc(source.mSound.mDataSize);
        if (!data) return false;
        memcpy(data, source.mSound.mData, source.mSound.mDataSize);
        mSound.Make(0, source.mSound.mNumChannels, 8, static_cast<uint8_t *>(data), source.mSound.mDataSize);
        return true;
    }

    void LayerSound::Deinit(void)
    {
#if !defined(IMM_WEB_DECODER)
        mSound.Deinit();
#endif
        mEncodedSound.clear();
    }

    bool LayerSound::SetEncodedSound(uint32_t format, uint32_t channels, const uint8_t* data, uint64_t size)
    {
        if (data == nullptr || size == 0 || size > static_cast<uint64_t>(SIZE_MAX)) return false;
        mEncodedFormat = format;
        mEncodedChannels = channels;
        mEncodedSound.assign(data, data + static_cast<size_t>(size));
        return true;
    }

    void LayerSound::SetPlaying(bool value, uint64_t startOffsetMicroseconds)
    {
        mPlay = value;
        mOffset = startOffsetMicroseconds;
    }

    void LayerSound::SetPaused(bool value)
    {
        mPaused = value;
    }
    LayerSound::Type LayerSound::GetType(void) const
    {
        return mType;
    }

    void LayerSound::SetType(Type type)
    {
        mType = type;
    }
    void LayerSound::SetForceRestart(bool force)
    {
        mForceRestart = force;
    }
    void LayerSound::GetAttenuation(AttenuationParameters *res) const
    {
        *res = mAttenuation;
    }

    void LayerSound::GetModifier(ModifierParameters *res) const
    {
        *res = mModifier;
    }

    void LayerSound::SetGpuId(int id) { mGpuId = id; }

	int LayerSound::GetGpuId(void) const { return mGpuId; }

	void LayerSound::SetVolume(float value)
	{
		mVolume = value;
	}

    float LayerSound::GetVolume(void) const
    {
        return mVolume;
    }
    
	

}
