using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SharpQuill;

namespace ImmPlayer.Authoring
{
    // These IMM channels have no supported standard Quill representation.
    // The standard hierarchy is authoritative. Never apply keys by layer
    // ordinal after an external change to that hierarchy.
    public sealed class QuillAnimationEdits
    {
        internal const string FileName = "ImmEditor.animation.v1";
        private const int RecordSize = 4 + 1 + 1 + 8 + 8;
        private const int MaxKeys = 1000000;
        private readonly List<(Layer Layer, ImmAuthoringAnimationProperty Channel,
            ImmAuthoringInterpolation Curve, long Tick, double Value)> _keys = new();

        public void Add(Layer layer, ImmAuthoringAnimationProperty channel,
            ImmAuthoringInterpolation curve, long tick, double value)
        {
            if ((channel != ImmAuthoringAnimationProperty.DrawInTime &&
                 channel != ImmAuthoringAnimationProperty.Loop) ||
                (channel == ImmAuthoringAnimationProperty.Loop && value != 0 && value != 1) ||
                (uint)curve > (uint)ImmAuthoringInterpolation.Auto || tick < 0 ||
                double.IsNaN(value) || double.IsInfinity(value) || _keys.Count >= MaxKeys)
                throw new InvalidDataException($"Invalid supplemental {channel} key on {layer.Name}.");
            _keys.Add((layer, channel, curve, tick, value));
        }

        private static IEnumerable<Layer> Layers(Layer layer)
        {
            yield return layer;
            if (layer is LayerGroup group)
                foreach (var child in group.Children)
                    foreach (var nested in Layers(child)) yield return nested;
        }

        internal void Write(string stage, Layer root)
        {
            if (_keys.Count == 0) return;
            var index = Layers(root).Select((layer, i) => (layer, i)).ToDictionary(p => p.layer, p => p.i);
            using var writer = new BinaryWriter(File.Open(Path.Combine(stage, FileName), FileMode.CreateNew));
            writer.Write(QuillCameraEdits.ManifestDigest(stage));
            foreach (var key in _keys)
            {
                writer.Write(index[key.Layer]);
                writer.Write((byte)key.Channel);
                writer.Write((byte)key.Curve);
                writer.Write(key.Tick);
                writer.Write(key.Value);
            }
        }

        internal static QuillAnimationEdits Read(string folder, Layer root,
            IReadOnlyDictionary<long, Layer> mapping, ImmAuthoringDocument document)
        {
            using var reader = new BinaryReader(File.OpenRead(Path.Combine(folder, FileName)));
            var stream = reader.BaseStream;
            if (stream.Length < 32 || stream.Length > 32 + RecordSize * MaxKeys ||
                (stream.Length - 32) % RecordSize != 0 ||
                !reader.ReadBytes(32).SequenceEqual(QuillCameraEdits.ManifestDigest(folder))) return null;

            var layers = Layers(root).ToArray();
            var ids = mapping.ToDictionary(p => p.Value, p => p.Key);
            ids[root] = 0;
            var edits = new QuillAnimationEdits();
            while (stream.Position < stream.Length)
            {
                int index = reader.ReadInt32();
                if ((uint)index >= layers.Length || !ids.TryGetValue(layers[index], out long id))
                    throw new InvalidDataException("Invalid supplemental animation layer.");
                var channel = (ImmAuthoringAnimationProperty)reader.ReadByte();
                var curve = (ImmAuthoringInterpolation)reader.ReadByte();
                long tick = reader.ReadInt64();
                double value = reader.ReadDouble();
                edits.Add(layers[index], channel, curve, tick, value);
                var key = document.CreateAnimationKey(id, channel, tick,
                    channel == ImmAuthoringAnimationProperty.Loop
                        ? ImmAuthoringAnimationValue.FromBool(value != 0)
                        : ImmAuthoringAnimationValue.FromDouble(value), curve);
                if (!key.Succeeded) throw new InvalidDataException(key.Message);
            }
            return edits;
        }
    }
}
