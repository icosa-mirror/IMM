using System;
using System.Runtime.InteropServices;

namespace ImmPlayer.Authoring
{
    /// <summary>Owned copy of the unmodified sound source. The caller supplies a decoded byte budget.</summary>
    public sealed class ImmSoundSource
    {
#if UNITY_IOS && !UNITY_EDITOR
        private const string Library = "__Internal";
#else
        private const string Library = "ImmUnityPlugin";
#endif
        public readonly int Rate, Channels;
        public readonly bool Play;
        public readonly short[] Samples;
        public int Frames => Samples.Length / Channels;

        private ImmSoundSource(int[] info, IntPtr samples)
        {
            Rate = info[0];
            Channels = info[1];
            Play = info[3] != 0;
            Samples = new short[info[2]];
            Marshal.Copy(samples, Samples, 0, Samples.Length);
        }

        [DllImport(Library)]
        private static extern int ImmAuthoring_CaptureSoundPcm(int document, int layer, ulong revision,
            int maxBytes, [Out] int[] info, out IntPtr samples, out IntPtr owner);
        [DllImport(Library)]
        private static extern void ImmAuthoring_ReleaseSoundPcm(IntPtr owner);

        /// <summary>Capture at a presented revision. Apply authored timing, gain and looping separately.</summary>
        public static int Capture(int document, int layer, ulong revision, int maxBytes, out ImmSoundSource source)
        {
            source = null;
            var info = new int[4];
            try
            {
                int result = ImmAuthoring_CaptureSoundPcm(document, layer, revision, maxBytes,
                    info, out var samples, out var owner);
                if (result != 0) return result;
                try
                {
                    if (samples == IntPtr.Zero || info[0] <= 0 || info[1] <= 0 ||
                        info[2] <= 0 || info[2] > maxBytes / 2 || info[2] % info[1] != 0) return -6;
                    source = new ImmSoundSource(info, samples);
                    return 0;
                }
                finally { ImmAuthoring_ReleaseSoundPcm(owner); }
            }
            catch (EntryPointNotFoundException) { return -3; }
        }
    }
}
