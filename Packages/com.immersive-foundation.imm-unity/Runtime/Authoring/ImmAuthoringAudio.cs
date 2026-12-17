using System;
using System.IO;

namespace ImmPlayer.Authoring
{
    public enum ImmAuthoringAudioEncoding { Pcm16 = 0, Wav = 3, Vorbis = 4, Opus = 5 }

    /// <summary>Immutable PCM16 samples or an original encoded audio asset for offline authoring.</summary>
    public sealed class ImmAuthoringAudio
    {
        private readonly byte[] _data;
        public int SampleRate { get; }
        public int Channels { get; }
        public ImmAuthoringAudioEncoding Encoding { get; }
        /// <summary>PCM frame count; -1 for encoded assets, whose packets are not decoded here.</summary>
        public int FrameCount => Encoding == ImmAuthoringAudioEncoding.Pcm16 ? _data.Length / (Channels * 2) : -1;
        public int ByteCount => _data.Length;
        public byte[] CopyData() => (byte[])_data.Clone();

        private ImmAuthoringAudio(int sampleRate, int channels, ImmAuthoringAudioEncoding encoding, byte[] data, bool takeOwnership = false)
        { SampleRate = sampleRate; Channels = channels; Encoding = encoding; _data = takeOwnership ? data : (byte[])data.Clone(); }

        internal byte[] NativeInput => _data;

        /// <summary>Read an uncompressed mono or stereo 16-bit PCM WAV for live import.</summary>
        public static ImmAuthoringAudio ReadPcm16Wav(string path)
        {
            using var stream = File.OpenRead(path);
            using var reader = new BinaryReader(stream);
            if (reader.ReadUInt32() != 0x46464952) throw new InvalidDataException("Expected a RIFF file.");
            long end = 8L + reader.ReadUInt32();
            if (end > stream.Length || reader.ReadUInt32() != 0x45564157)
                throw new InvalidDataException("Invalid WAV header.");

            int rate = 0, channels = 0, length = 0;
            long offset = 0;
            while (stream.Position + 8 <= end)
            {
                uint tag = reader.ReadUInt32();
                uint size = reader.ReadUInt32();
                long next = stream.Position + size + (size & 1);
                if (next > end) throw new InvalidDataException("Truncated WAV chunk.");
                if (tag == 0x20746d66) // fmt
                {
                    if (rate != 0 || size < 16 || reader.ReadUInt16() != 1)
                        throw new InvalidDataException("Choose an uncompressed PCM WAV.");
                    channels = reader.ReadUInt16();
                    rate = reader.ReadInt32();
                    if (channels < 1 || channels > 2 || rate < 8000 || rate > 192000 ||
                        reader.ReadInt32() != rate * channels * 2 || reader.ReadUInt16() != channels * 2 ||
                        reader.ReadUInt16() != 16)
                        throw new InvalidDataException("Choose a mono or stereo 16-bit WAV (8-192 kHz).");
                }
                else if (tag == 0x61746164) // data
                {
                    if (offset != 0 || size > int.MaxValue) throw new InvalidDataException("Unsupported WAV data size.");
                    offset = stream.Position;
                    length = (int)size;
                }
                stream.Position = next;
            }
            if (rate == 0 || length == 0 || length % (channels * 2) != 0 || stream.Position != end)
                throw new InvalidDataException("Missing or incomplete WAV audio.");
            stream.Position = offset;
            var data = reader.ReadBytes(length);
            if (data.Length != length) throw new EndOfStreamException("Truncated WAV audio.");
            return new ImmAuthoringAudio(rate, channels, ImmAuthoringAudioEncoding.Pcm16, data, true);
        }

        public static ImmAuthoringResult<ImmAuthoringAudio> CreatePcm16(int sampleRate, int channels, byte[] data)
        {
            if (sampleRate < 8000 || sampleRate > 192000 || (channels != 1 && channels != 2 && channels != 4) ||
                data == null || data.Length == 0 || data.Length % (channels * 2) != 0)
                return ImmAuthoringResult<ImmAuthoringAudio>.Failure(ImmAuthoringErrorCode.InvalidArgument,
                    "PCM16 requires a rate of 8000-192000 Hz, 1/2/4 channels and complete nonempty sample frames.");
            return ImmAuthoringResult<ImmAuthoringAudio>.Success(new ImmAuthoringAudio(sampleRate, channels, ImmAuthoringAudioEncoding.Pcm16, data));
        }

        /// <summary>Retain encoded bytes. Metadata/container framing is verified by the native exporter; packets are not decoded.</summary>
        public static ImmAuthoringResult<ImmAuthoringAudio> CreateEncoded(int sampleRate, int channels, ImmAuthoringAudioEncoding encoding, byte[] data)
        {
            bool wave = encoding == ImmAuthoringAudioEncoding.Wav;
            bool ogg = encoding == ImmAuthoringAudioEncoding.Vorbis || encoding == ImmAuthoringAudioEncoding.Opus;
            bool signature = data != null && (wave ? data.Length >= 12 && data[0] == 'R' && data[1] == 'I' && data[2] == 'F' && data[3] == 'F' &&
                data[8] == 'W' && data[9] == 'A' && data[10] == 'V' && data[11] == 'E' :
                ogg && data.Length >= 27 && data[0] == 'O' && data[1] == 'g' && data[2] == 'g' && data[3] == 'S');
            if (!signature || sampleRate < 8000 || sampleRate > 192000 || (channels != 1 && channels != 2 && channels != 4) ||
                (encoding == ImmAuthoringAudioEncoding.Opus && sampleRate != 48000))
                return ImmAuthoringResult<ImmAuthoringAudio>.Failure(ImmAuthoringErrorCode.InvalidArgument, "Encoded audio format, signature or metadata is unsupported.");
            return ImmAuthoringResult<ImmAuthoringAudio>.Success(new ImmAuthoringAudio(sampleRate, channels, encoding, data));
        }
    }
}
