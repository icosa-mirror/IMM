using System;
using System.IO;
using System.Linq;
using ImmPlayer;
using ImmPlayer.Authoring;
using SharpQuill;

internal static class ProjectPrecisionChecks
{
    private static void Require(bool ok, string message)
    {
        if (!ok) throw new InvalidDataException(message);
    }

    private static Stroke MakeStroke(uint id, float extent, float width, bool directional)
    {
        var stroke = new Stroke { Id = id, BrushType = BrushType.Ribbon, DisableRotationalOpacity = !directional };
        foreach (float t in new[] { 0f, 0.23174f, 0.23175f, 0.71389f, 1f })
        {
            stroke.Vertices.Add(new Vertex(new Vector3(0.01237f + extent * t, id * 0.01f, t * 0.00341f),
                new Vector3(0, 0.8f, 0.6f), new Vector3(0, -0.6f, 0.8f),
                new Color(0.13456f + t * 0.2f, 0.39287f, 0.87123f), 0.53421f + t * 0.1f,
                t == 0 || t == 1 ? 0 : width));
        }
        stroke.UpdateBoundingBox();
        return stroke;
    }

    private static Sequence Fixture()
    {
        var sequence = Sequence.CreateDefault();
        sequence.RootLayer.Children.Clear();
        sequence.LastStrokeId = 71;
        var paint = new LayerPaint("Detail") { MaxRepeatCount = 1 };
        sequence.RootLayer.Children.Add(paint);
        var mixed = new Drawing();
        mixed.Data.Strokes.Add(MakeStroke(17, 10f, 0.02139f, true));
        mixed.Data.Strokes.Add(MakeStroke(29, 0.05f, 0.00011f, false));
        mixed.UpdateBoundingBox(false);
        var separate = new Drawing();
        separate.Data.Strokes.Add(MakeStroke(53, 0.05f, 0.00011f, false));
        separate.UpdateBoundingBox(false);
        paint.Drawings.Add(mixed);
        paint.Drawings.Add(separate);
        paint.Frames.AddRange(new[] { 0, 0, 1 });
        return sequence;
    }

    private static LayerPaint Paint(Sequence sequence) => sequence.RootLayer.Children.OfType<LayerPaint>().Single();

    public static void Run(string root)
    {
        string folder = Path.Combine(root, $"project-{Guid.NewGuid():N}");
        string original = Path.Combine(folder, "source"), published = Path.Combine(folder, "published.imm");
        Directory.CreateDirectory(original);
        var fixture = Fixture();
        QuillSequenceWriter.Write(fixture, original);
        var source = QuillSequenceReader.Read(original);
        var layer = Paint(source);
        Require(source.LastStrokeId == 71 && layer.Frames.SequenceEqual(new[] { 0, 0, 1 }),
            "The source fixture lost its exposure map or stroke counter.");
        var fine = layer.Drawings[0].Data.Strokes[1];
        Require(fine.Id == 29 && fine.Vertices[1].Width == 0.00011f, "Unexpected source width or ID.");

        // Isolate the two file conversions from interactive renderer and undo behaviour.
        var result = QuillToImmConverter.ConvertProject(original, published);
        Require(result.Succeeded, string.Join(", ", result.Issues.Select(issue => issue.Message)));
        var decoded = Paint(ImmStrokeReader.SharpQuillCompat.ReadEditorHierarchy(published).Sequence);
        string legacy = Path.Combine(folder, "legacy");
        ImmProjectFiles.Save(legacy, false, path => File.Copy(published, path), original);
        var saved = Paint(QuillSequenceReader.Read(legacy));
        float Peak(LayerPaint paint, int drawing) =>
            paint.Drawings[drawing].Data.Strokes.Last().Vertices.Max(point => point.Width);
        Require(Peak(decoded, 0) == 0 && Peak(decoded, 1) > 0,
            "The fixture must lose the narrow stroke only when it shares a drawing with a large stroke.");
        Require(Peak(saved, 0) == 0, "The legacy save unexpectedly recovered missing width.");
        Console.WriteLine($"[IMM_PRECISION] peak width in metres: source={Peak(layer, 0):R}, IMM={Peak(decoded, 0):R}, legacy save={Peak(saved, 0):R}, separate drawing={Peak(decoded, 1):R}");
        Console.WriteLine($"[IMM_PRECISION] mixed drawing points: source={fine.Vertices.Count}, IMM={decoded.Drawings[0].Data.Strokes[1].Vertices.Count}");
    }
}
