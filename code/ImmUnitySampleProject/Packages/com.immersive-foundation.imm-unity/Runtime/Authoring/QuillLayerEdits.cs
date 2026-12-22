using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SharpQuill;
using ImmPlayer.Exporter;

namespace ImmPlayer.Authoring
{
    // Only include IMM properties without a supported Quill equivalent.
    // The standard hierarchy is authoritative. Never apply keys by layer
    // ordinal after an external change to that hierarchy.
    public sealed class QuillLayerEdits
    {
        internal const string FileName = "ImmEditor.layers.v1";
        private const int RecordSize = 4 + 1 + 1 + 8 + 8;
        private enum Setting : byte { CubeCross, CubeStrip, Frustum, ViewBox }
        private readonly Dictionary<Layer, (Setting Type, float[] Values)> _settings = new();

        internal void Cubemap(LayerPicture layer, bool cross) =>
            _settings.Add(layer, (cross ? Setting.CubeCross : Setting.CubeStrip, Array.Empty<float>()));

        internal void Frustum(LayerSound layer, float verticalAngle) =>
            _settings.Add(layer, (Setting.Frustum, new[] { verticalAngle }));

        internal void ViewBox(LayerViewpoint layer, float x, float y, float z, float w, float h, float d) =>
            _settings.Add(layer, (Setting.ViewBox, new[] { x, y, z, w, h, d }));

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
            if (_keys.Count == 0 && _settings.Count == 0) return;
            var index = Layers(root).Select((layer, i) => (layer, i)).ToDictionary(p => p.layer, p => p.i);
            using var writer = new BinaryWriter(File.Open(Path.Combine(stage, FileName), FileMode.CreateNew));
            writer.Write(QuillCameraEdits.ManifestDigest(stage));
            writer.Write(_keys.Count);
            foreach (var key in _keys)
            {
                writer.Write(index[key.Layer]);
                writer.Write((byte)key.Channel);
                writer.Write((byte)key.Curve);
                writer.Write(key.Tick);
                writer.Write(key.Value);
            }
            foreach (var entry in _settings)
            {
                writer.Write(index[entry.Key]);
                writer.Write((byte)entry.Value.Type);
                foreach (float value in entry.Value.Values) writer.Write(value);
            }
        }

        internal static QuillLayerEdits Read(string folder, Layer root,
            IReadOnlyDictionary<long, Layer> mapping, ImmAuthoringDocument document)
        {
            using var reader = new BinaryReader(File.OpenRead(Path.Combine(folder, FileName)));
            var stream = reader.BaseStream;
            if (stream.Length < 36 || stream.Length > 32 * 1024 * 1024 ||
                !reader.ReadBytes(32).SequenceEqual(QuillCameraEdits.ManifestDigest(folder))) return null;

            var layers = Layers(root).ToArray();
            var ids = mapping.ToDictionary(p => p.Value, p => p.Key);
            ids[root] = 0;
            var edits = new QuillLayerEdits();
            int count = reader.ReadInt32();
            if ((uint)count > MaxKeys || stream.Length < 36 + count * RecordSize) return null;
            for (int i = 0; i < count; i++)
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
            while (stream.Position < stream.Length)
            {
                int index = reader.ReadInt32();
                if ((uint)index >= layers.Length || !ids.TryGetValue(layers[index], out long id) || id == 0)
                    throw new InvalidDataException("Invalid supplemental layer.");
                var layer = layers[index];
                var p = document.ReadLayerProperties(id);
                var type = (Setting)reader.ReadByte();
                switch (type)
                {
                    case Setting.CubeCross when layer is LayerPicture:
                    case Setting.CubeStrip when layer is LayerPicture:
                        bool cross = type == Setting.CubeCross;
                        edits.Cubemap((LayerPicture)layer, cross);
                        p.PictureType = cross ? ExportPictureType.Image360CubemapCrossMono :
                            ExportPictureType.Image360CubemapVstripMono;
                        break;
                    case Setting.Frustum when layer is LayerSound sound:
                        p.Sound.Modifier = ExportSoundModifierType.DirectionalFrustum;
                        p.Sound.AngleInY = reader.ReadSingle();
                        edits.Frustum(sound, p.Sound.AngleInY);
                        break;
                    case Setting.ViewBox when layer is LayerViewpoint view:
                        var c = new UnityEngine.Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                        var r = new UnityEngine.Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                        p.SpawnAreaVolume = ExportSpawnAreaVolume.Box;
                        p.SpawnAreaVolumeOffset = c;
                        p.SpawnAreaVolumeExtent = r;
                        edits.ViewBox(view, c.x, c.y, c.z, r.x, r.y, r.z);
                        break;
                    default: throw new InvalidDataException("Invalid supplemental layer setting.");
                }
                var result = document.SetLayerProperties(id, p);
                if (!result.Succeeded) throw new InvalidDataException(result.Message);
            }
            return edits;
        }
    }
}
