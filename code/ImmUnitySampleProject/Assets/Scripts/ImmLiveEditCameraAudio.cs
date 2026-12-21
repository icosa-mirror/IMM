using System;
using System.Collections.Generic;
using System.IO;
using ImmPlayer.Authoring;
using N = ImmPlayer.ImmLiveEditNative;

namespace ImmPlayer
{
    public sealed partial class ImmLiveEditPanel
    {
        // Sample the authored timeline, independently of the headset's playback clock and monitor mix.
        private sealed class CameraAudio : IDisposable
        {
            private const int Rate = 48000;
            private const int Block = 240; // Five milliseconds between gain samples, split at clip changes.
            private readonly ImmLiveEditPanel owner;
            private readonly long start;
            private readonly List<(LayerNode layer, ImmSoundSource source, ImmLiveDrawingEdits.SoundMix mix)> tracks = new();
            private readonly double[] stereo = new double[2 * Block];
            private readonly byte[] bytes = new byte[4 * Block];
            private readonly BinaryWriter writer;
            private long position;
            internal string Path { get; }

            internal CameraAudio(ImmLiveEditPanel owner, string directory, long start, long end)
            {
                this.owner = owner;
                this.start = start;
                int budget = 128 * 1024 * 1024;
                ulong revision = owner.HistoryRevisions().Presented;
                foreach (var node in owner.treeNodes.Values)
                {
                    if (node.Info.Type != ImmDocument.LayerType.Sound) continue;
                    int layer = node.Info.Id;
                    N.Check(ImmLiveDrawingEdits.GetSoundMix(owner.Doc, layer, out var mix));
                    if (mix.Gain <= 0) continue;
                    if (budget == 0) throw new InvalidOperationException("Decoded audio exceeds the 128 MiB mixdown budget.");
                    int result = ImmSoundSource.Capture(owner.Doc, layer, revision, budget, out var source);
                    if (result == -3) throw new InvalidOperationException($"Cannot decode {node.Info.Name}. Check the native plugin and sound format.");
                    if (result == -5) throw new InvalidOperationException("Decoded audio exceeds the 128 MiB mixdown budget.");
                    N.Check(result);
                    if (!owner.timelineData.ContainsKey(layer)) throw new InvalidOperationException($"Missing timeline for {node.Info.Name}.");
                    tracks.Add((node, source, mix));
                    budget -= source.Samples.Length * sizeof(short);
                }
                if (end - start > (uint.MaxValue - 36L) / 4 * SequenceTicksPerSecond / Rate)
                    throw new InvalidOperationException("Shorten the range to fit a 4 GiB WAV file.");
                Path = System.IO.Path.Combine(directory, "audio.wav");
                writer = new BinaryWriter(new FileStream(Path + ".part", FileMode.CreateNew, FileAccess.Write));
                try { Header(0); }
                catch { writer.Dispose(); throw; }
            }

            private void Header(uint size)
            {
                writer.Write(0x46464952); // RIFF
                writer.Write(size + 36u);
                writer.Write(0x45564157); // WAVE
                writer.Write(0x20746d66); // fmt
                writer.Write(16);
                writer.Write((short)1);
                writer.Write((short)2);
                writer.Write(Rate);
                writer.Write(Rate * 4);
                writer.Write((short)4);
                writer.Write((short)16);
                writer.Write(0x61746164); // data
                writer.Write(size);
            }

            private static long SampleAt(long tick) =>
                (tick * Rate + SequenceTicksPerSecond - 1) / SequenceTicksPerSecond;

            internal void WriteThrough(long end)
            {
                if (writer == null) return;
                long limit = SampleAt(end - start);
                while (position < limit)
                {
                    int count = (int)Math.Min(Block, limit - position);
                    Array.Clear(stereo, 0, count * 2);
                    foreach (var track in tracks) Mix(track.layer, track.source, track.mix, count);
                    for (int i = 0; i < count * 2; ++i)
                    {
                        int value = (int)Math.Round(Math.Max(short.MinValue, Math.Min(short.MaxValue, stereo[i])));
                        bytes[i * 2] = (byte)(value & 255);
                        bytes[i * 2 + 1] = (byte)((value >> 8) & 255);
                    }
                    writer.Write(bytes, 0, count * 4);
                    position += count;
                }
            }

            // Resolve opacity at each layer's parent clock, including nested sequence wraps.
            private double Gain(LayerNode node, long tick, ref long change)
            {
                double gain = 1;
                for (; node != null; node = node.Parent)
                {
                    long local = tick;
                    if (node.Parent != null && !owner.MapToParentTime(node.Parent, tick, out local, out _, out _)) return 0;
                    var data = owner.timelineData[node.Info.Id];
                    if (!data.Keys.TryGetValue(1, out var keys) || keys.Length == 0)
                    {
                        gain *= data.Canonical.opacity;
                        continue;
                    }
                    int hi = FirstKeyAfter(keys, local);
                    if (hi < keys.Length) change = Math.Min(change, ProjectChange(tick, local, SequenceTick(keys[hi].seconds)));
                    var key = keys[Math.Max(0, hi - 1)];
                    double value = key.value;
                    if (hi > 0 && hi < keys.Length && key.interpolation != 0)
                    {
                        long a = SequenceTick(key.seconds), b = SequenceTick(keys[hi].seconds);
                        double t = (local - a) / (double)(b - a);
                        if (key.interpolation == 2) t = t * t * (3 - 2 * t);
                        else if (key.interpolation == 3) t = t * t * t;
                        else if (key.interpolation == 4) t = 1 - (1 - t) * (1 - t) * (1 - t);
                        value += (keys[hi].value - value) * t;
                    }
                    gain *= value;
                }
                return gain;
            }

            private void Mix(LayerNode node, ImmSoundSource source, ImmLiveDrawingEdits.SoundMix mix, int count)
            {
                var data = owner.timelineData[node.Info.Id];
                int first = 0;
                while (first < count)
                {
                    long absolute = position + first;
                    long numerator = absolute * SequenceTicksPerSecond;
                    long tick = start + numerator / Rate;
                    bool active = owner.MapToParentTime(node.Parent, tick, out long local, out long change, out bool frozen);
                    bool visible = ActiveClip(data, local, out var span, out long next);
                    bool keyed = data.Keys.TryGetValue(0, out var visibility) && visibility.Length > 0;
                    bool play = active && !frozen && visible && (keyed || source.Play);
                    change = Math.Min(change, ProjectChange(tick, local, next));
                    long offset = SequenceKeyAt(data, 8, keyed ? span.Start : local, out var key, out long offsetChange)
                        ? key.ticks : 0;
                    if (!keyed) change = Math.Min(change, ProjectChange(tick, local, offsetChange));
                    double volume = play ? mix.Gain * Gain(node, tick, ref change) : 0;
                    int last = count;
                    if (change != long.MaxValue && change - tick <= SequenceTicksPerSecond)
                        last = (int)Math.Min(count, SampleAt(change - start) - position);
                    if (play)
                    {
                        long endTick = start + (position + last - 1) * SequenceTicksPerSecond / Rate;
                        double endVolume = mix.Gain * Gain(node, endTick, ref change);
                        double sourceTick = local - span.Start + offset + numerator % Rate / (double)Rate;
                        AddSamples(source, mix.Loop, sourceTick * source.Rate / SequenceTicksPerSecond,
                            first, last, volume, endVolume, stereo);
                    }
                    first = last;
                }
            }

            private static void AddSamples(ImmSoundSource source, bool loop, double at, int first, int last,
                double volume, double endVolume, double[] output)
            {
                int channels = source.Channels, frames = source.Frames;
                double step = source.Rate / (double)Rate;
                double delta = (endVolume - volume) / Math.Max(1, last - first - 1);
                var samples = source.Samples;
                for (int i = first; i < last; ++i, at += step, volume += delta)
                {
                    if (at >= frames)
                    {
                        if (!loop) return;
                        at %= frames;
                    }
                    int frame = (int)at;
                    double fraction = at - frame;
                    int a = frame * channels;
                    int b = frame + 1 < frames ? a + channels : loop ? 0 : a;
                    // Mono is centred. For first-order ambisonics use the omnidirectional channel.
                    double left = samples[a] + (samples[b] - samples[a]) * fraction;
                    double right = channels == 2 ? samples[a + 1] + (samples[b + 1] - samples[a + 1]) * fraction : left;
                    output[i * 2] += left * volume;
                    output[i * 2 + 1] += right * volume;
                }
            }

            internal void Finish()
            {
                if (writer == null) return;
                writer.Seek(0, SeekOrigin.Begin);
                Header(checked((uint)(position * 4)));
                writer.Dispose();
                File.Move(Path + ".part", Path);
                tracks.Clear();
            }

            public void Dispose()
            {
                if (writer == null) return;
                writer.Dispose();
                // Only discard the unfinished mix owned by this render.
                if (File.Exists(Path + ".part")) File.Delete(Path + ".part");
            }
        }
    }
}
