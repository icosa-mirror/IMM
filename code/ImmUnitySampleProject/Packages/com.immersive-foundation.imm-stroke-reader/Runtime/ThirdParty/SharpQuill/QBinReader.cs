using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;

namespace SharpQuill
{
  /// <summary>
  /// Binary reader for qbin files.
  /// </summary>
  public class QBinReader : BinaryReader
  {
    public QBinReader(Stream stream)
			: base(stream)
		{
    }

    /// <summary>
    /// Reads the paint stroke data for one drawing.
    /// </summary>
    public DrawingData ReadDrawingData() => ReadDrawingData(false);

    public DrawingData ReadDrawingData(bool rejectUnknownBrushes)
    {
      return new DrawingData { Strokes = ReadDrawingStrokes(rejectUnknownBrushes).ToList() };
    }

    public IEnumerable<Stroke> ReadDrawingStrokes(bool rejectUnknownBrushes, int maxStrokes = int.MaxValue,
      int maxPointsPerStroke = int.MaxValue)
    {
      int count = ReadInt32();
      if (count < 0 || count > maxStrokes)
        throw new InvalidDataException($"Invalid or excessive drawing stroke count {count}.");
      for (int i = 0; i < count; i++)
        yield return ReadStroke(rejectUnknownBrushes, maxPointsPerStroke);
    }

    public PictureData ReadPictureData()
    {
      PictureData data = new PictureData();

      // Unknown header.
      ReadBytes(5);

      byte format = ReadByte();
      data.HasAlpha = format == 0x07;

      // Unknown.
      ReadBytes(2);

      uint width = ReadUInt32();
      uint height = ReadUInt32();

      // Unknown.
      ReadUInt32();

      if (width == 0 || height == 0 || width > int.MaxValue || height > int.MaxValue)
        return data;

      int channels = data.HasAlpha ? 4 : 3;
      long byteCount = (long)width * height * channels;
      if (byteCount > int.MaxValue)
        return data;

      data.Width = (int)width;
      data.Height = (int)height;
      data.Pixels = ReadBytes((int)byteCount);

      return data;
    }

    /// <summary>
    /// Reads Quill's embedded 16-bit PCM sound and wraps it in a WAV file.
    /// The qbin stores a 20-byte header followed by interleaved sample frames,
    /// not the original imported MP3/OGG/WAV file.
    /// </summary>
    public SoundData ReadSoundData()
    {
      ReadUInt32(); // Reserved header fields.
      ReadByte();
      byte format = ReadByte();
      byte channels = ReadByte();
      byte bitsPerSample = ReadByte();
      uint sampleRate = ReadUInt32();
      uint frameCount = ReadUInt32();
      ReadUInt32();

      if (format != 0 || bitsPerSample != 16)
        throw new NotSupportedException($"Unsupported Quill sound format {format}, {bitsPerSample} bits per sample.");
      if (channels == 0 || sampleRate == 0)
        throw new InvalidDataException("Quill sound must have channels and a sample rate.");

      ushort blockAlign = (ushort)(channels * (bitsPerSample / 8));
      ulong byteRate = (ulong)sampleRate * blockAlign;
      ulong byteCount = (ulong)frameCount * blockAlign;
      if (byteRate > uint.MaxValue || byteCount > int.MaxValue - 44)
        throw new InvalidDataException("Quill sound is too large for a WAV byte array.");
      if (BaseStream.CanSeek && byteCount > (ulong)(BaseStream.Length - BaseStream.Position))
        throw new EndOfStreamException("Quill sound samples are truncated.");

      byte[] wav = CreateWaveBuffer(sampleRate, channels, (int)byteCount);
      int copied = 0;
      while (copied < (int)byteCount)
      {
        int count = Read(wav, 44 + copied, (int)byteCount - copied);
        if (count == 0)
          throw new EndOfStreamException("Quill sound samples are truncated.");
        copied += count;
      }
      return new SoundData { AudioBytes = wav, Length = wav.Length };
    }

    public static SoundData WrapPcm16(int rate, int channels, Array pcm)
    {
      if (rate <= 0 || (channels != 1 && channels != 2) || (!(pcm is byte[]) && !(pcm is short[])))
        throw new InvalidDataException("Expected mono or stereo PCM16 samples.");
      int size = Buffer.ByteLength(pcm);
      if (size == 0 || size % (channels * 2) != 0) throw new InvalidDataException("Incomplete PCM16 frame.");
      byte[] wav = CreateWaveBuffer((uint)rate, (byte)channels, size);
      Buffer.BlockCopy(pcm, 0, wav, 44, size);
      return new SoundData { AudioBytes = wav, Length = wav.Length };
    }

    private static byte[] CreateWaveBuffer(uint sampleRate, byte channels, int byteCount)
    {
      const ushort bitsPerSample = 16;
      ushort blockAlign = (ushort)(channels * 2);
      uint byteRate = checked(sampleRate * blockAlign);
      byte[] wav = new byte[checked(44 + byteCount)];
      using (var stream = new MemoryStream(wav))
      using (var writer = new BinaryWriter(stream))
      {
        writer.Write(0x46464952u); // RIFF
        writer.Write((uint)(wav.Length - 8));
        writer.Write(0x45564157u); // WAVE
        writer.Write(0x20746d66u); // fmt
        writer.Write(16u);
        writer.Write((ushort)1); // Integer PCM.
        writer.Write((ushort)channels);
        writer.Write(sampleRate);
        writer.Write((uint)byteRate);
        writer.Write(blockAlign);
        writer.Write((ushort)bitsPerSample);
        writer.Write(0x61746164u); // data
        writer.Write((uint)byteCount);
      }
      return wav;
    }

    private Stroke ReadStroke(bool rejectUnknownBrushes, int maxPointsPerStroke)
    {
      Stroke stroke = new Stroke();

      stroke.Id = ReadUInt32();
      stroke.u2 = ReadInt32();
      stroke.BoundingBox = ReadBoundingBox();
      short brushType = ReadInt16();
      if (rejectUnknownBrushes && !Enum.IsDefined(typeof(BrushType), brushType))
        throw new NotSupportedException($"Unsupported Quill brush section {brushType}.");
      stroke.BrushType = (Enum.IsDefined(typeof(BrushType), brushType)) ? (BrushType)brushType : BrushType.Cylinder;
      stroke.DisableRotationalOpacity = ReadBoolean();
      stroke.u3 = ReadByte();
      int count = ReadInt32();
      if (count < 0 || count > maxPointsPerStroke)
        throw new InvalidDataException($"Invalid or excessive point count {count} on stroke {stroke.Id}.");
      if (BaseStream.CanSeek && count > (BaseStream.Length - BaseStream.Position) / (14 * sizeof(float)))
        throw new EndOfStreamException($"Truncated points on stroke {stroke.Id}.");
      stroke.Vertices.Capacity = Math.Min(count, 8192);
      for (int i = 0; i < count; i++)
        stroke.Vertices.Add(ReadVertex());
      
      return stroke;
    }

    private BoundingBox ReadBoundingBox()
    {
      BoundingBox bbox = new BoundingBox();

      bbox.MinX = ReadSingle();
      bbox.MaxX = ReadSingle();
      bbox.MinY = ReadSingle();
      bbox.MaxY = ReadSingle();
      bbox.MinZ = ReadSingle();
      bbox.MaxZ = ReadSingle();

      return bbox;
    }

    // Unity can flush subnormal float values to zero in ReadSingle. The
    // sequential vertex record contains exactly fourteen little-endian floats.
    private readonly byte[] vertexBytes = new byte[14 * sizeof(float)];

    private Vertex ReadVertex()
    {
      if (BitConverter.IsLittleEndian)
      {
        int offset = 0;
        while (offset < vertexBytes.Length)
        {
          int count = Read(vertexBytes, offset, vertexBytes.Length - offset);
          if (count == 0) throw new EndOfStreamException("Truncated Quill vertex.");
          offset += count;
        }
        return MemoryMarshal.Read<Vertex>(vertexBytes);
      }
      Vertex v = new Vertex();

      v.Position = ReadVector3();
      v.Normal = ReadVector3();
      v.Tangent = ReadVector3();
      v.Color = ReadColor();
      v.Opacity = ReadSingle();
      v.Width = ReadSingle();
      
      return v;
    }

    private Color ReadColor()
    {
      Color c = new Color();

      c.R = ReadSingle();
      c.G = ReadSingle();
      c.B = ReadSingle();

      return c;
    }

    private Vector3 ReadVector3()
    {
      Vector3 v = new Vector3();

      v.X = ReadSingle();
      v.Y = ReadSingle();
      v.Z = ReadSingle();

      return v;
    }
  }
}
