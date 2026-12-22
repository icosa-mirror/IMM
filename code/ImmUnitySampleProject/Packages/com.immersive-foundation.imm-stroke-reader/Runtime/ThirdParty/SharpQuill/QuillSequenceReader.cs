using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace SharpQuill
{
  public static class QuillSequenceReader
  {
    /// <summary>
    /// Reads a Quill project folder and imports it in a Sequence object.
    /// A project consists in a json-based scene hierarchy, a json-based state file, and binary data.
    /// </summary>
    public static Sequence Read(string path)
    {
      Sequence seq = ReadMetadata(path);
      if (seq == null)
        return null;

      using (Stream stream = File.OpenRead(Path.Combine(path, "Quill.qbin")))
      {
        QBinReader qbinReader = new QBinReader(stream);
        seq.LastStrokeId = qbinReader.ReadUInt32();
        ReadGalleryData(seq.Gallery, qbinReader);
        ReadLayerData(seq.RootLayer, qbinReader);
      }
      return seq;
    }

    /// <summary>
    /// Reads the project hierarchy and attached-data declarations without opening
    /// Quill.qbin. Drawing, picture, sound and viewpoint preview payloads remain unloaded. Like Read,
    /// this requires both project files and returns null when JSON parsing fails.
    /// Unsupported layer types are still skipped; callers needing strict coverage
    /// must inspect the source JSON before conversion.
    /// </summary>
    public static Sequence ReadMetadata(string path) => ReadMetadata(path, false);

    public static Sequence ReadMetadata(string path, bool retainProjectFields)
    {
      if (string.IsNullOrEmpty(path) || !Directory.Exists(path))
        return null;

      string sequenceFilename = Path.Combine(path, "Quill.json");
      string paintDataFilename = Path.Combine(path, "Quill.qbin");
      if (!File.Exists(sequenceFilename) || !File.Exists(paintDataFilename))
        return null;

      Sequence seq = null;
      try
      {
        string json = File.ReadAllText(sequenceFilename);
        JToken document = JsonConvert.DeserializeObject<JToken>(json,
          new JsonSerializerSettings { DateParseHandling = DateParseHandling.None });
        seq = Parse(document, retainProjectFields);
      }
      catch(JsonReaderException e)
      {
        // The JSON is invalid.
        // This happened sometimes in the early days of Quill when the transforms exploded and "inf" or "nan" was written in the matrix array.
        Console.WriteLine("JSON parsing error: {0}", e.Message);
      }
      catch (InvalidDataException) { throw; }
      catch(Exception e)
      {
        Console.WriteLine("Error during the parsing of the Quill.json document: {0}", e.Message);
      }

      return seq;
    }

    private static Sequence Parse(JToken s, bool retainProjectFields)
    {
      Sequence seq = new Sequence();
      if (s == null || s["Sequence"] == null)
        return seq;

      seq.Metadata = ParseMetadata(s["Sequence"]["Metadata"]);
      seq.Gallery = ParseGallery(s["Sequence"]["Gallery"]);
      seq.BackgroundColor = ParseColor(s["Sequence"]["BackgroundColor"] as JArray);
      if (s["Sequence"]["DefaultViewpoint"] != null)
        seq.DefaultViewpoint = (string)s["Sequence"]["DefaultViewpoint"].ToObject(typeof(string));
      else
        seq.DefaultViewpoint = ""; // "Root/InitialSpawnArea"

      seq.TrackingOrigin = s["Sequence"]["TrackingOrigin"]?.ToObject<int?>();
      seq.AnimateOnStart = s["Sequence"]["AnimateOnStart"]?.ToObject<bool?>();

      seq.Framerate = ParseInt(s["Sequence"]["Framerate"], seq.Framerate);
      seq.ExportStart = ParseInt(s["Sequence"]["ExportStart"], seq.ExportStart);
      seq.ExportEnd = ParseInt(s["Sequence"]["ExportEnd"], seq.ExportEnd);
      seq.CameraResolution = ParseSize(s["Sequence"]["CameraResolution"] as JArray, seq.CameraResolution);
      if (retainProjectFields) seq.ProjectFields = QuillProjectFields.Manifest(s);
      seq.RootLayer = ParseLayer(s["Sequence"]["RootLayer"], retainProjectFields) as LayerGroup;

      if (!retainProjectFields || s["Sequence"]["RootLayer"]["Animation"]?["Timeline"] == null)
        seq.RootLayer.Animation.Timeline = true;
      return seq;
    }

    private static Metadata ParseMetadata(JToken m)
    {
      Metadata metadata = new Metadata();
      if (m == null)
        return metadata;

      metadata.FromProject = true;
      metadata.Title = (string)m["Title"] ?? "";
      metadata.Description = (string)m["Description"] ?? "";
      if (m["ThumbnailCropPosition"] != null)
        metadata.ThumbnailCropPosition = (float)m["ThumbnailCropPosition"].ToObject(typeof(float));

      return metadata;
    }

    private static long[] RecordOffsets(JToken token)
    {
      var root = token.Root;
      var offsets = root.Annotation<long[]>();
      if (offsets != null) return offsets;
      offsets = root.SelectTokens("$..DataFileOffset").Select(t => ParseHexLong(t, -1))
        .Where(o => o >= 4).Distinct().OrderBy(o => o).ToArray();
      root.AddAnnotation(offsets);
      return offsets;
    }

    public static void ReadModelData(LayerModel model, QBinReader reader)
    {
      long start = model.DataFileOffset;
      long end = model.NextOffset == 0 ? reader.BaseStream.Length : model.NextOffset;
      if (start < 8 || end > reader.BaseStream.Length || end - start < 40 || end - start - 8 > 256L * 1024 * 1024)
        throw new InvalidDataException("Invalid model record in Quill.qbin.");
      reader.BaseStream.Position = start;
      model.Header = reader.ReadUInt64();
      int size = (int)(end - start - 8);
      model.MeshData = reader.ReadBytes(size);
      if (model.MeshData.Length != size) throw new EndOfStreamException("Truncated project model.");
    }

    private static Gallery ParseGallery(JToken g)
    {
      Gallery gallery = new Gallery();
      if (g == null)
        return gallery;

      if (!(g is JObject source)) throw new InvalidDataException("Invalid project gallery.");
      gallery.Source = (JObject)source.DeepClone();
      gallery.Source.Remove("Pictures");
      if (g["Thumbnails"] is JObject thumbnails)
        gallery.Thumbnails = new Thumbnails { Picture_3D_Type3 = (int?)thumbnails["Picture_3D_Type3"] ?? 0 };
      if (g["Pictures"] == null) return gallery;
      if (!(g["Pictures"] is JArray pictures)) throw new InvalidDataException("Invalid gallery pictures.");
      if (pictures.Count == 0) return gallery;
      // Only the offsets delimit complete records, including compound depth images.
      var offsets = RecordOffsets(g);
      foreach (var value in pictures)
      {
        if (!(value is JObject entry)) throw new InvalidDataException("Invalid gallery picture.");
        long start = ParseHexLong(entry["DataFileOffset"], -1);
        int i = Array.BinarySearch(offsets, start);
        if (i < 0) throw new InvalidDataException("Invalid gallery picture offset.");
        gallery.Pictures.Add(new Picture
        {
          Source = (JObject)entry.DeepClone(), Type = ParsePictureType(entry["Type"]),
          Metadata = entry["Metadata"]?.ToObject<PictureMetadata>(), DataFileOffset = start,
          NextOffset = i + 1 == offsets.Length ? 0 : offsets[i + 1]
        });
      }

      return gallery;
    }

    public static void ReadGalleryData(Gallery gallery, QBinReader reader)
    {
      if (gallery == null) return;
      var records = new Dictionary<long, byte[]>();
      foreach (var picture in gallery.Pictures)
      {
        long start = picture.DataFileOffset;
        long end = picture.NextOffset == 0 ? reader.BaseStream.Length : picture.NextOffset;
        if (start < 4 || end > reader.BaseStream.Length || end - start < 20 || end - start > int.MaxValue)
          throw new InvalidDataException("Gallery picture is outside Quill.qbin.");
        if (!records.TryGetValue(start, out var bytes))
        {
          reader.BaseStream.Position = start;
          bytes = reader.ReadBytes((int)(end - start));
          if (bytes.Length != end - start) throw new EndOfStreamException("Truncated gallery picture.");
          records.Add(start, bytes);
        }
        picture.Payload = bytes;
      }
    }

    private static long ParseTiming(JToken value)
    {
      if (value == null) return 0;
      if (value.Type == JTokenType.Float)
      {
        double number = (double)value;
        if (number == Math.Truncate(number)) return checked((long)number);
      }
      else if (value.Type == JTokenType.String || value.Type == JTokenType.Integer)
        return value.ToObject<long>();
      throw new InvalidDataException($"Expected integral timing at {value.Path}.");
    }

    private static int ParseInt(JToken v, int def = 0)
    {
      return (v != null && v.Type != JTokenType.Null) ? v.ToObject<int>() : def;
    }

    private static float ParseFloat(JToken v, float def = 0)
    {
      return (v != null && v.Type != JTokenType.Null) ? v.ToObject<float>() : def;
    }

    private static bool ParseBool(JToken v, bool def = false)
    {
      return (v != null && v.Type != JTokenType.Null) ? v.ToObject<bool>() : def;
    }

    private static long ParseHexLong(JToken v, long def = 0)
    {
      if (v == null || v.Type == JTokenType.Null)
        return def;

      string value = v.Type == JTokenType.String ? v.ToObject<string>() : v.ToString();
      if (string.IsNullOrEmpty(value))
        return def;
      if (value.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        value = value.Substring(2);

      long parsed;
      return long.TryParse(value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out parsed) ? parsed : def;
    }

    private static Color ParseColor(JArray jValue, Color def = new Color())
    {
      if (jValue == null)
        return def;

      List<float> value = jValue.ToObject<List<float>>();
      if (value.Count != 3)
        return def;

      return new Color(value);
    }

    private static Size ParseSize(JArray jValue, Size def = new Size())
    {
      if (jValue == null)
        return def;

      List<int> value = jValue.ToObject<List<int>>();
      if (value.Count != 2)
        return def;

      return new Size(value);
    }

    private static Vector3 ParseVector3(JArray jValue)
    {
      if (jValue == null)
        return new Vector3();

      List<float> value = jValue.ToObject<List<float>>();
      if (value.Count != 3)
        return new Vector3();

      return new Vector3(value);
    }

    private static Vector4 ParseVector4(JArray jValue)
    {
      if (jValue == null)
        return new Vector4();

      List<float> value = jValue.ToObject<List<float>>();
      if (value.Count != 4)
        return new Vector4();

      return new Vector4(value);
    }

    private static Quaternion ParseQuaternion(JArray jValue)
    {
      if (jValue == null)
        return Quaternion.Identity;

      List<float> value = jValue.ToObject<List<float>>();
      if (value.Count != 4)
        return Quaternion.Identity;

      return new Quaternion(value);
    }

    private static Transform ParseTransform(JToken t)
    {
      if (t == null)
        return Transform.Identity;

      if (t is JObject)
      {
        Transform transform = Transform.Identity;
        transform.Rotation = ParseQuaternion(t["Rotation"] as JArray);
        transform.Scale = ParseFloat(t["Scale"], 1.0f);
        transform.Flip = t["Flip"]?.ToObject<string>();
        transform.Translation = ParseVector3(t["Translation"] as JArray);
        return transform;
      }
      else if (t is JArray)
      {
        // Old transform format from Quill 1.3 (raw 4x4 matrix).
        // We do not support this format.
        // To migrate the project to the new format open it in Quill and save it back.
        return Transform.Identity;
      }
      else
      {
        return Transform.Identity;
      }
    }

    private static BoundingBox ParseBoundingBox(JArray jValue)
    {
      if (jValue == null)
        return new BoundingBox();

      List<float> value = jValue.ToObject<List<float>>();
      if (value.Count != 6)
        return new BoundingBox();

      return new BoundingBox(value);
    }

    /// <summary>
    /// Parse the drawing metadata.
    /// The actual strokes will be read from the qbin later.
    /// </summary>
    private static Drawing ParseDrawing(JToken d)
    {
      Drawing drawing = new Drawing();

      if (d == null)
        return drawing;

      drawing.BoundingBox = ParseBoundingBox(d["BoundingBox"] as JArray);

      long offset;
      bool parsed = long.TryParse((string)d["DataFileOffset"].ToObject(typeof(string)), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out offset);
      drawing.DataFileOffset = parsed ? offset : -1;

      return drawing;
    }
    
    private static KeepAlive ParseKeepAlive(JToken ka)
    {
      KeepAlive keepAlive = new KeepAlive();
      if (ka == null)
        return keepAlive;

      keepAlive.Type = ParseEnum<KeepAliveType>(ka["Type"]);
      return keepAlive;
    }

    private static Animation ParseAnimation(JToken a)
    {
      Animation animation = new Animation();
      if (a == null)
        return animation;

      animation.Duration = ParseTiming(a["Duration"]);
      animation.Timeline = ParseBool(a["Timeline"]);
      animation.StartOffset = ParseTiming(a["StartOffset"]);
      animation.MaxRepeatCount = ParseTiming(a["MaxRepeatCount"]);
      animation.Keys = ParseKeyframes(a["Keys"]);

      return animation;
    }

    /// <summary>
    /// Parse one enum. If not found this will return the default value.
    /// </summary>
    private static T ParseEnum<T>(JToken v) where T : struct
    {
      if (v == null || v.Type == JTokenType.Null)
        return default(T);
      Enum.TryParse((string)v.ToObject(typeof(string)), out T result);
      return result;
    }

    private static PictureType ParsePictureType(JToken v)
    {
      if (v == null || v.Type == JTokenType.Null)
        return PictureType.Unknown;

      string value = v.ToObject<string>();
      if (string.IsNullOrEmpty(value))
        return PictureType.Unknown;

      if (Enum.TryParse(value, ignoreCase: true, out PictureType result))
        return result;

      switch (value.Trim())
      {
        case "2D":
          return PictureType.TwoD;
        case "2DDepth":
        case "2D_Depth":
          return PictureType.TwoDDepth;
        case "360_Equirect_Mono":
        case "360 Equirectangular Mono":
          return PictureType.ThreeSixty_Equirect_Mono;
        case "360_Equirect_Stereo":
        case "360 Equirectangular Stereo":
          return PictureType.ThreeSixty_Equirect_Stereo;
        default:
          return PictureType.Unknown;
      }
    }
    
    /// <summary>
    /// Parse all the keyframe channels data.
    /// </summary>
    private static Keyframes ParseKeyframes(JToken kkff)
    {
      Keyframes keyframes = new Keyframes();
      if (kkff == null)
        return keyframes;

      if (kkff["Visibility"] != null)
      {
        keyframes.Visibility.Clear();
        foreach (var kf in kkff["Visibility"])
        {
          Keyframe<bool> keyframe = new Keyframe<bool>();
          keyframe.Time = kf["Time"].ToObject<int>();
          keyframe.Value = kf["Value"].ToObject<bool>();
          keyframe.Interpolation = ParseEnum<Interpolation>(kf["Interpolation"]);
          keyframes.Visibility.Add(keyframe);
        }
      }

      if (kkff["Offset"] != null)
      {
        keyframes.Offset.Clear();
        foreach (var kf in kkff["Offset"])
        {
          Keyframe<int> keyframe = new Keyframe<int>();
          keyframe.Time = kf["Time"].ToObject<int>();
          keyframe.Value = kf["Value"].ToObject<int>();
          keyframe.Interpolation = ParseEnum<Interpolation>(kf["Interpolation"]);
          keyframes.Offset.Add(keyframe);
        }
      }

      if (kkff["Opacity"] != null)
      {
        keyframes.Opacity.Clear();
        foreach (var kf in kkff["Opacity"])
        {
          Keyframe<float> keyframe = new Keyframe<float>();
          keyframe.Time = kf["Time"].ToObject<int>();
          keyframe.Value = kf["Value"].ToObject<float>();
          keyframe.Interpolation = ParseEnum<Interpolation>(kf["Interpolation"]);
          keyframes.Opacity.Add(keyframe);
        }
      }

      if (kkff["Transform"] != null)
      {
        keyframes.Transform.Clear();
        foreach (var kf in kkff["Transform"])
        {
          Keyframe<Transform> keyframe = new Keyframe<Transform>();
          keyframe.Time = kf["Time"].ToObject<int>();
          keyframe.Value = ParseTransform(kf["Value"]);
          keyframe.Interpolation = ParseEnum<Interpolation>(kf["Interpolation"]);
          keyframes.Transform.Add(keyframe);
        }
      }

      if (kkff["Action"] != null)
      {
        keyframes.Action.Clear();
        foreach (var kf in kkff["Action"])
        {
          Keyframe<string> keyframe = new Keyframe<string>();
          keyframe.Time = kf["Time"].ToObject<int>();
          keyframe.Value = kf["Value"].ToObject<string>();
          keyframe.Interpolation = ParseEnum<Interpolation>(kf["Interpolation"]);
          keyframes.Action.Add(keyframe);
        }
      }

      return keyframes;
    }

    /// <summary>
    /// Parse one layer. Drill down recursively for groups.
    /// </summary>
    private static Layer ParseLayer(JToken l, bool retainProjectFields)
    {
      if (l == null)
        return null;

      Layer layer;
      LayerType type = ParseEnum<LayerType>(l["Type"]);
      switch (type)
      {
        case LayerType.Group:
          {
            layer = new LayerGroup();
            LayerGroup lg = layer as LayerGroup;
            foreach (var c in l["Implementation"]["Children"])
            {
              Layer child = ParseLayer(c, retainProjectFields);
              if (child != null)
                lg.Children.Add(child);
            }

            break;
          }
        case LayerType.Paint:
          {
            layer = new LayerPaint();
            LayerPaint lp = layer as LayerPaint;

            lp.Framerate = ParseInt(l["Implementation"]["Framerate"], lp.Framerate);
            lp.MaxRepeatCount = ParseInt(l["Implementation"]["MaxRepeatCount"], lp.MaxRepeatCount);

            if (l["Implementation"]["Drawings"] != null && l["Implementation"]["Frames"] != null)
            {
              foreach (var d in l["Implementation"]["Drawings"])
              {
                Drawing drawing = ParseDrawing(d);
                if (retainProjectFields) drawing.ProjectFields = QuillProjectFields.DrawingFields(d);
                if (drawing != null)
                  lp.Drawings.Add(drawing);
              }
              lp.Frames = l["Implementation"]["Frames"].ToObject<List<int>>();
            }
            else if (l["Implementation"]["BoundingBox"] != null && l["Implementation"]["DataFileOffset"] != null)
            {
              // Old format from Quill 1.3, circa 2017, before animations.
              Drawing drawing = new Drawing();
              drawing.BoundingBox = ParseBoundingBox(l["Implementation"]["BoundingBox"] as JArray);
              long offset;
              bool parsed = long.TryParse((string)l["Implementation"]["DataFileOffset"].ToObject(typeof(string)), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out offset);
              drawing.DataFileOffset = parsed ? offset : -1;
              lp.Drawings.Add(drawing);
              lp.Frames.Add(0);
            }
            break;
          }
        case LayerType.Viewpoint:
          {
            layer = LayerViewpoint.CreateDefault();
            LayerViewpoint lv = layer as LayerViewpoint;
            var impl = l["Implementation"] as JObject ?? new JObject();
            lv.Version = ParseInt(impl["Version"], lv.Version);
            lv.Color = ParseColor(impl["Color"] as JArray, lv.Color);
            if (impl["Sphere"] is JArray sphere)
              lv.Sphere = ParseVector4(sphere);
            lv.AllowTranslationX = ParseBool(impl["AllowTranslationX"], lv.AllowTranslationX);
            lv.AllowTranslationY = ParseBool(impl["AllowTranslationY"], lv.AllowTranslationY);
            lv.AllowTranslationZ = ParseBool(impl["AllowTranslationZ"], lv.AllowTranslationZ);
            lv.Exporting = ParseBool(impl["Exporting"], lv.Exporting);
            lv.ShowingVolume = ParseBool(impl["ShowingVolume"], lv.ShowingVolume);
            lv.DataFileOffset = impl["DataFileOffset"] == null || impl["DataFileOffset"].Type == JTokenType.Null
              ? 0 : ParseHexLong(impl["DataFileOffset"], -1);
            // Legacy colour-only viewpoints export at eye level (Fishgym pair).
            // Versioned viewpoints retain the newer floor-level default.
            lv.TypeStr = impl["TypeStr"]?.ToObject<string>() ?? (impl["Version"] == null ? "EyeLevel" : lv.TypeStr);
            break;
          }
        case LayerType.Camera:
          {
            layer = new LayerCamera();
            LayerCamera lc = layer as LayerCamera;
            lc.FOV = l["Implementation"]["FOV"].ToObject<float>();
            break;
          }
        case LayerType.Picture:
          {
            layer = new LayerPicture();
            LayerPicture lp = layer as LayerPicture;
            var impl = l["Implementation"];
            if (impl != null)
            {
              lp.PictureType = ParsePictureType(impl["Type"]);
              lp.ViewerLocked = ParseBool(impl["ViewerLocked"], lp.ViewerLocked);
              lp.ImportFilePath = impl["ImportFilePath"]?.ToObject<string>();
              lp.DataFileOffset = ParseHexLong(impl["DataFileOffset"], lp.DataFileOffset);
            }
            break;
          }
        case LayerType.Sound:
          {
            layer = new LayerSound();
            LayerSound ls = layer as LayerSound;
            var impl = l["Implementation"];
            if (impl != null)
            {
              ls.ImportFilePath = impl["ImportFilePath"]?.ToObject<string>();
              ls.DataFileOffset = ParseHexLong(impl["DataFileOffset"], ls.DataFileOffset);
              ls.Gain = ParseFloat(impl["Gain"], 1.0f);
              ls.Loop = ParseBool(impl["Loop"], false);
              ls.SoundType = ParseEnum<SoundType>(impl["Type"]);
              if (impl["Attenuation"] is JObject attenuation)
              {
                ls.Attenuation.Mode = ParseEnum<SoundAttenuationMode>(attenuation["Mode"]);
                ls.Attenuation.Minimum = ParseFloat(attenuation["Minimum"]);
                ls.Attenuation.Maximum = ParseFloat(attenuation["Maximum"]);
              }
              if (impl["Modifiers"] is JArray modifiers)
              {
                foreach (JObject modifier in modifiers)
                {
                  ls.Modifiers.Add(new SoundModifier
                  {
                    Type = ParseEnum<SoundModifierType>(modifier["Type"]),
                    AngleIn = ParseFloat(modifier["AngleIn"]),
                    AngleBand = ParseFloat(modifier["AngleBand"]),
                    AttenOut = ParseFloat(modifier["AttenOut"])
                  });
                }
              }
            }
            break;
          }
        case LayerType.Model:
          {
            var impl = l["Implementation"] ?? throw new InvalidDataException("Missing model settings.");
            long offset = ParseHexLong(impl["DataFileOffset"], -1);
            var offsets = RecordOffsets(l);
            int index = Array.BinarySearch(offsets, offset);
            if (index < 0) throw new InvalidDataException("Missing model offset.");
            if (!Enum.TryParse((string)impl["ShadingModel"] ?? "Unlit", out ModelShadingMode mode) ||
                !Enum.IsDefined(typeof(ModelShadingMode), mode))
              throw new NotSupportedException("Unsupported model shading mode.");
            layer = new LayerModel {
              DataFileOffset = offset, NextOffset = index + 1 < offsets.Length ? offsets[index + 1] : 0,
              ImportFilePath = (string)impl["ImportFilePath"], ShadingModel = mode,
              RenderWireFrame = ParseBool(impl["RenderWireFrame"])
            };
            break;
          }
        case LayerType.Unknown:
        default:
          layer = null;
          break;
      }

      if (layer != null)
      {
        ParseLayerCommon(layer, l);
        if (retainProjectFields) layer.ProjectFields = QuillProjectFields.LayerFields(l, type);
      }

      return layer;
    }

    /// <summary>
    /// Parse the common part of the layer info.
    /// </summary>
    private static void ParseLayerCommon(Layer layer, JToken l)
    {
      layer.Name = l["Name"].ToObject<string>();
      layer.Visible = ParseBool(l["Visible"], layer.Visible);
      layer.Locked = ParseBool(l["Locked"], layer.Locked);
      layer.Collapsed = ParseBool(l["Collapsed"], layer.Collapsed);
      layer.BBoxVisible = ParseBool(l["BBoxVisible"], layer.BBoxVisible);
      layer.Opacity = ParseFloat(l["Opacity"], layer.Opacity);
      layer.IsModelTopLayer = ParseBool(l["IsModelTopLayer"], layer.IsModelTopLayer);
      layer.KeepAlive = ParseKeepAlive(l["KeepAlive"]);
      layer.Transform = ParseTransform(l["Transform"]);
      layer.Pivot = ParseTransform(l["Pivot"]);
      layer.Animation = ParseAnimation(l["Animation"]);
    }

    /// <summary>
    /// Recursive function reading binary data for the entire hierarchy.
    /// </summary>
    private static void ReadLayerData(Layer layer, QBinReader qbinReader)
    {
      if (layer.Type == LayerType.Group)
      {
        foreach (Layer l in ((LayerGroup)layer).Children)
          ReadLayerData(l, qbinReader);
      }
      else if (layer.Type == LayerType.Paint)
      {
        foreach (Drawing drawing in ((LayerPaint)layer).Drawings)
        {
          qbinReader.BaseStream.Seek(drawing.DataFileOffset, SeekOrigin.Begin);
          drawing.Data = qbinReader.ReadDrawingData();
        }
      }
      else if (layer is LayerModel model)
        ReadModelData(model, qbinReader);
      else if (layer.Type == LayerType.Picture)
      {
        LayerPicture picture = layer as LayerPicture;
        if (picture != null && picture.DataFileOffset > 0)
        {
          qbinReader.BaseStream.Seek(picture.DataFileOffset, SeekOrigin.Begin);
          picture.Data = qbinReader.ReadPictureData();
        }
      }
      else if (layer is LayerViewpoint viewpoint)
      {
        viewpoint.PreviewData = null;
        long offset = viewpoint.DataFileOffset;
        if (offset == 0) return;
        if (offset < 8 || offset > qbinReader.BaseStream.Length - 20)
          throw new InvalidDataException("Viewpoint preview offset is outside Quill.qbin.");
        qbinReader.BaseStream.Position = offset + 5;
        byte format = qbinReader.ReadByte();
        qbinReader.BaseStream.Position = offset + 8;
        uint width = qbinReader.ReadUInt32(), height = qbinReader.ReadUInt32();
        int channels = format == 7 ? 4 : 3;
        if ((format != 6 && format != 7) || width == 0 || height == 0 || width > int.MaxValue || height > int.MaxValue ||
            (long)width * height > int.MaxValue / channels ||
            (long)width * height * channels > qbinReader.BaseStream.Length - offset - 20)
          throw new InvalidDataException("Viewpoint preview dimensions, format or pixels are invalid.");
        qbinReader.BaseStream.Position = offset;
        viewpoint.PreviewData = qbinReader.ReadPictureData();
      }
      else if (layer.Type == LayerType.Sound)
      {
        LayerSound sound = layer as LayerSound;
        if (sound != null && sound.DataFileOffset > 0)
        {
          qbinReader.BaseStream.Seek(sound.DataFileOffset, SeekOrigin.Begin);
          sound.Data = qbinReader.ReadSoundData();
        }
      }
    }
  }
}
