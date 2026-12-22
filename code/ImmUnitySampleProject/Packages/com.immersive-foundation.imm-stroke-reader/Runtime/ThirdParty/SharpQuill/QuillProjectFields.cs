using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace SharpQuill
{
  // Only for editable projects. Keep unmapped JSON with the object it describes,
  // never a shadow hierarchy or binary offsets that could outlive a QBin rewrite.
  internal sealed class QuillProjectFields
  {
    readonly JObject fields;
    Dictionary<(string channel, long time), JObject> keys;
    JObject modifier;

    QuillProjectFields(JObject fields) { this.fields = fields; }

    static JObject Extras(JToken source, params string[] mapped)
    {
      var extras = new JObject();
      if (source is JObject obj)
        foreach (var property in obj.Properties())
        {
          if (mapped.Contains(property.Name)) continue;
          if (property.DescendantsAndSelf().OfType<JProperty>().Any(p =>
              p.Name.EndsWith("DataFileOffset", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException($"Cannot relocate binary resource at {property.Path}.");
          extras.Add(property.Name, property.Value.DeepClone());
        }
      return extras;
    }

    static void Include(JObject target, string name, JObject extra)
    {
      if (extra.Count != 0) target.Add(name, extra);
    }

    static JObject TransformFields(JToken source) =>
      Extras(source, "Rotation", "Translation", "Scale", "Flip");

    internal static QuillProjectFields Manifest(JToken root)
    {
      var result = Extras(root, "Version", "Sequence");
      var sequence = root["Sequence"];
      var extra = Extras(sequence, "Metadata", "Gallery", "BackgroundColor", "DefaultViewpoint",
        "TrackingOrigin", "AnimateOnStart", "Framerate", "ExportStart", "ExportEnd",
        "CameraResolution", "RootLayer");
      Include(extra, "Metadata", Extras(sequence["Metadata"], "Title", "Description", "ThumbnailCropPosition"));
      Include(result, "Sequence", extra);
      return result.Count == 0 ? null : new QuillProjectFields(result);
    }

    internal static QuillProjectFields DrawingFields(JToken drawing)
    {
      var extra = Extras(drawing, "DataFileOffset", "BoundingBox");
      return extra.Count == 0 ? null : new QuillProjectFields(extra);
    }

    static readonly string[] Channels = { "Visibility", "Opacity", "Offset", "Transform", "Action" };

    internal static QuillProjectFields LayerFields(JToken source, LayerType type)
    {
      var extra = Extras(source, "Name", "Visible", "Locked", "Collapsed", "BBoxVisible", "Opacity",
        "Type", "IsModelTopLayer", "KeepAlive", "Transform", "Pivot", "Animation", "Implementation");
      var result = new QuillProjectFields(extra);
      Include(extra, "Transform", TransformFields(source["Transform"]));
      Include(extra, "Pivot", TransformFields(source["Pivot"]));
      // KeepAlive has no editing control and the typed reader only understands None.
      Include(extra, "KeepAlive", Extras(source["KeepAlive"]));
      var impl = source["Implementation"];
      JObject implementation;
      switch (type)
      {
        case LayerType.Group:
          implementation = Extras(impl, "Children");
          break;
        case LayerType.Paint:
          implementation = Extras(impl, "Framerate", "MaxRepeatCount", "Drawings", "Frames",
            "BoundingBox", "DataFileOffset");
          break;
        case LayerType.Sound:
          implementation = Extras(impl, "DataFileOffset", "ImportFilePath", "Type", "Gain", "Loop",
            "Attenuation", "Modifiers");
          Include(implementation, "Attenuation", Extras(impl["Attenuation"], "Mode", "Minimum", "Maximum"));
          if (impl["Modifiers"] is JArray modifiers && modifiers.Count == 1)
            result.modifier = Extras(modifiers[0], "Type", "AngleIn", "AngleBand", "AttenOut");
          break;
        case LayerType.Picture:
          implementation = Extras(impl, "DataFileOffset", "ImportFilePath", "Type", "ViewerLocked");
          break;
        case LayerType.Camera:
          implementation = Extras(impl, "FOV");
          break;
        case LayerType.Model:
          implementation = Extras(impl, "DataFileOffset", "ImportFilePath", "ShadingModel", "RenderWireFrame");
          break;
        case LayerType.Viewpoint:
          implementation = Extras(impl, "Version", "Color", "Sphere", "AllowTranslationX", "AllowTranslationY",
            "AllowTranslationZ", "Exporting", "ShowingVolume", "TypeStr", "DataFileOffset");
          break;
        default:
          throw new NotSupportedException($"Unknown project layer type {type}.");
      }
      Include(extra, "Implementation", implementation);
      var animation = source["Animation"];
      var timing = Extras(animation, "Duration", "Timeline", "StartOffset", "MaxRepeatCount", "Keys");
      if (animation?["Keys"] is JObject channels)
      {
        Include(timing, "Keys", Extras(channels, Channels));
        foreach (string channel in Channels)
        {
          if (!(channels[channel] is JArray list)) continue;
          foreach (var key in list)
          {
            var data = Extras(key, "Time", "Value", "Interpolation");
            if (channel == "Transform") Include(data, "Value", TransformFields(key["Value"]));
            if (key["Interpolation"] != null && !Enum.TryParse<Interpolation>((string)key["Interpolation"], out _))
              data.Add("Interpolation", key["Interpolation"].DeepClone());
            if (data.Count == 0) continue;
            if (result.keys == null) result.keys = new Dictionary<(string, long), JObject>();
            result.keys.Add((channel, (long)key["Time"]), data);
          }
        }
      }
      Include(extra, "Animation", timing);
      return extra.Count == 0 && result.keys == null && result.modifier == null ? null : result;
    }

    internal void Restore(JObject output)
    {
      // Nested data only contains unmapped properties. Never merge arrays of
      // children or keys by index after an edit, deletion or reorder.
      output.Merge(fields);
      if (modifier != null && output["Implementation"]?["Modifiers"] is JArray list && list.Count == 1)
        ((JObject)list[0]).Merge(modifier);
      if (keys == null) return;
      foreach (string channel in Channels)
      {
        if (!(output["Animation"]?["Keys"]?[channel] is JArray entries)) continue;
        foreach (var key in entries)
          if (keys.TryGetValue((channel, (long)key["Time"]), out var data))
          {
            var interpolation = key["Interpolation"];
            ((JObject)key).Merge(data);
            if ((string)interpolation != "None") key["Interpolation"] = interpolation;
          }
      }
    }
  }
}
