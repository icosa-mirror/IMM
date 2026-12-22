using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace ImmPlayer.Authoring
{
    // Optional settings for the monitor. Indices refer to cameras in Quill
    // hierarchy order. Never supply transforms, animation or FOV from here.
    internal sealed class QuillCameraEdits
    {
        internal const string FileName = "ImmEditor.cameras.v1";
        private const int MaxCameras = 4096, MaxCuts = 1048576;
        internal readonly float[] Aspects;
        internal readonly (long Tick, int Camera)[] Cuts;

        internal QuillCameraEdits(float[] aspects, (long Tick, int Camera)[] cuts)
        {
            Aspects = aspects;
            Cuts = cuts;
            if (aspects.Length == 0 || aspects.Length > MaxCameras || cuts.Length > MaxCuts ||
                aspects.Any(a => !(a > 0) || float.IsInfinity(a)))
                throw new InvalidDataException("Invalid project camera settings.");
            long previous = -1;
            foreach (var cut in cuts)
            {
                if (cut.Tick <= previous || (uint)cut.Camera >= aspects.Length)
                    throw new InvalidDataException("Invalid project camera cut.");
                previous = cut.Tick;
            }
        }

        internal static byte[] ManifestDigest(string folder)
        {
            using var sha = SHA256.Create();
            using var stream = File.OpenRead(Path.Combine(folder, "Quill.json"));
            return sha.ComputeHash(stream);
        }

        internal void Write(string stage, float projectAspect)
        {
            if (Cuts.Length == 0 && Aspects.All(a => a == projectAspect)) return;
            using var writer = new BinaryWriter(File.Open(Path.Combine(stage, FileName), FileMode.CreateNew));
            writer.Write(ManifestDigest(stage));
            writer.Write(Aspects.Length);
            writer.Write(Cuts.Length);
            foreach (float aspect in Aspects) writer.Write(aspect);
            foreach (var cut in Cuts)
            {
                writer.Write(cut.Tick);
                writer.Write(cut.Camera);
            }
        }

        internal static QuillCameraEdits Read(string folder, int cameraCount)
        {
            string path = Path.Combine(folder, FileName);
            if (!File.Exists(path)) return null;
            using var reader = new BinaryReader(File.OpenRead(path));
            if (!reader.ReadBytes(32).SequenceEqual(ManifestDigest(folder)))
                return null;
            int count = reader.ReadInt32(), changes = reader.ReadInt32();
            if (count != cameraCount || count < 1 || count > MaxCameras || changes < 0 || changes > MaxCuts ||
                reader.BaseStream.Length != 40L + 4L * count + 12L * changes)
                throw new InvalidDataException("Invalid project camera settings length.");
            var aspects = new float[count];
            for (int i = 0; i < count; ++i) aspects[i] = reader.ReadSingle();
            var cuts = new (long, int)[changes];
            for (int i = 0; i < changes; ++i) cuts[i] = (reader.ReadInt64(), reader.ReadInt32());
            return new QuillCameraEdits(aspects, cuts);
        }
    }
}
