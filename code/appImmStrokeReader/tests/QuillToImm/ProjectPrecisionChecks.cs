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
        var stroke = new Stroke { Id = id, u2 = 7, u3 = 3, BrushType = BrushType.Ribbon, DisableRotationalOpacity = !directional };
        foreach (float t in new[] { 0f, 0.23174f, 0.23175f, 0.71389f, 1f })
        {
            stroke.Vertices.Add(new Vertex(new Vector3(0.01237f + extent * t, id * 0.01f, t * 0.00341f),
                new Vector3(0, 0.8f, 0.6f), new Vector3(0, -0.6f, 0.8f),
                new Color(0.13456f + t * 0.2f, 0.39287f, 0.87123f), 0.53421f + t * 0.1f,
                t == 0 || t == 1 ? 0 : width));
        }
        var first = stroke.Vertices.First().Position;
        var last = stroke.Vertices.Last().Position;
        stroke.BoundingBox = new BoundingBox(first.X, last.X, first.Y, last.Y, first.Z, last.Z);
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
        var bounds = mixed.Data.Strokes[0].BoundingBox;
        bounds.Expand(mixed.Data.Strokes[1].BoundingBox);
        mixed.BoundingBox = bounds;
        var separate = new Drawing();
        separate.Data.Strokes.Add(MakeStroke(53, 0.05f, 0.00011f, false));
        separate.BoundingBox = separate.Data.Strokes[0].BoundingBox;
        paint.Drawings.Add(mixed);
        paint.Drawings.Add(separate);
        paint.Frames.AddRange(new[] { 0, 0, 1 });
        return sequence;
    }

    private static LayerPaint Paint(Sequence sequence) => sequence.RootLayer.Children.OfType<LayerPaint>().Single();

    private static void ReportFileConversion(LayerPaint source, LayerPaint decoded)
    {
        var a = source.Drawings[0].Data.Strokes[1];
        var b = decoded.Drawings[0].Data.Strokes[1];
        Require(a.Vertices.Count == b.Vertices.Count,
            "Cannot compare attributes when the point count changed.");
        Require(source.Frames.SequenceEqual(decoded.Frames),
            "The held frame changed during conversion.");
        string Changes(Stroke first, Stroke second)
        {
            int Count<T>(Func<Vertex, T> get) where T : struct =>
                first.Vertices.Zip(second.Vertices, (x, y) => !get(x).Equals(get(y))).Count(different => different);
            return $"position={Count(v => v.Position)}, normal={Count(v => v.Normal)}, tangent={Count(v => v.Tangent)}, " +
                $"RGB={Count(v => v.Color)}, opacity={Count(v => v.Opacity)}, width={Count(v => v.Width)}";
        }
        Console.WriteLine($"[IMM_PRECISION] thin stroke IDs {a.Id}/{b.Id}, changed points of {a.Vertices.Count} at IMM decode: {Changes(a, b)}");
    }

    private static void CheckDirectPath(string folder, string original)
    {
        string input = original;
        byte[] sourceBytes = File.ReadAllBytes(Path.Combine(original, "Quill.qbin"));
        for (int i = 0; i < 10; i++)
        {
            using var project = new QuillPaintProject(input);
            string next = Path.Combine(folder, $"cycle-{i}");
            ImmProjectFiles.SaveStandardCopy(next, input, project.WriteToStage);
            Require(File.ReadAllBytes(Path.Combine(next, "Quill.qbin")).SequenceEqual(sourceBytes),
                $"Point or stroke metadata changed in direct save cycle {i}.");
            input = next;
        }

        using var edit = new QuillPaintProject(input);
        var initial = edit.Capture();
        var layer = initial.Layers.Single();
        Require(layer.Frames[0].DrawingId == layer.Frames[1].DrawingId &&
            layer.Frames[0].DrawingId != layer.Frames[2].DrawingId, "Broken drawing exposures.");
        var fine = layer.Drawings[0].Strokes[1];
        var points = fine.Points.ToArray();
        const float changed = 0.00012791f;
        points[1].Width = changed;
        edit.ReplacePoints(fine.Id, points);
        var edited = edit.Capture();
        Require(edited.Revision > initial.Revision && fine.Points[1].Width == 0.00011f,
            "The prior revision must stay intact.");
        string editedFolder = Path.Combine(folder, "edited");
        ImmProjectFiles.SaveStandardCopy(editedFolder, input, edit.WriteToStage);
        var expected = Fixture();
        var vertices = Paint(expected).Drawings[0].Data.Strokes[1].Vertices;
        var modified = vertices[1];
        modified.Width = changed;
        vertices[1] = modified;
        var expectedStroke = Paint(expected).Drawings[0].Data.Strokes[1];
        var oldBox = expectedStroke.BoundingBox;
        expectedStroke.BoundingBox = new BoundingBox(oldBox.MinX, oldBox.MaxX,
            modified.Position.Y - changed, modified.Position.Y + changed, oldBox.MinZ, oldBox.MaxZ);
        string expectedFolder = Path.Combine(folder, "expected");
        QuillSequenceWriter.Write(expected, expectedFolder);
        Require(File.ReadAllBytes(Path.Combine(expectedFolder, "Quill.qbin")).SequenceEqual(
            File.ReadAllBytes(Path.Combine(editedFolder, "Quill.qbin"))), "An unrelated value changed during editing.");

        using var reopened = new QuillPaintProject(editedFolder);
        var snapshot = reopened.Capture();
        Require(snapshot.Layers[0].Drawings[0].Strokes[1].Points[1].Width == changed, "Edited width was lost.");
        string output = Path.Combine(folder, "edited.imm");
        var publication = ImmAuthoringCompiler.ExportToFile(snapshot, output, ImmAuthoringOperationOptions.Default);
        Require(publication.Succeeded, publication.Message);
        var decoded = Paint(ImmStrokeReader.SharpQuillCompat.ReadEditorHierarchy(output).Sequence);
        Require(decoded.Drawings[0].Data.Strokes[1].Vertices.All(v => v.Width == 0),
            "Published stroke should quantize to zero.");
        Require(reopened.Capture().Layers[0].Drawings[0].Strokes[1].Points[1].Width == changed,
            "Publication modified the editing source.");
        points[1].Position.x = -0.375f;
        edit.ReplacePoints(fine.Id, points);
        string moved = Path.Combine(folder, "moved");
        ImmProjectFiles.SaveStandardCopy(moved, input, edit.WriteToStage);
        var movedDrawing = Paint(QuillSequenceReader.Read(moved)).Drawings[0];
        Require(movedDrawing.BoundingBox.MinX == -0.375f - changed &&
            movedDrawing.Data.Strokes[1].BoundingBox.MinX == -0.375f - changed,
            "Drawing and stroke bounds must include the width of an outlying point.");
        File.WriteAllText(Path.Combine(moved, "State.json"), "{}");
        string stamp = ImmProjectFiles.ProjectStamp(moved);
        stamp = ImmProjectFiles.SaveStandard(moved, true, moved, edit.WriteToStage, stamp);
        try
        {
            ImmProjectFiles.SaveStandard(moved, true, moved, stage =>
            {
                File.WriteAllBytes(Path.Combine(stage, "Quill.qbin"), new byte[] { 0 });
                throw new OperationCanceledException();
            }, stamp);
            throw new Exception("A cancelled project was installed.");
        }
        catch (OperationCanceledException) { }
        Require(ImmProjectFiles.ProjectStamp(moved) == stamp, "Cancellation changed the current project.");

        // Force a failure installing State.json after the new QBin was moved.
        string interrupted = Path.Combine(folder, "interrupted");
        Directory.CreateDirectory(interrupted);
        Directory.CreateDirectory(Path.Combine(interrupted, "State.json"));
        File.WriteAllText(Path.Combine(interrupted, "Quill.json"), "{}");
        File.WriteAllBytes(Path.Combine(interrupted, "Quill.qbin"), new byte[] { 1, 2, 3 });
        string priorStamp = ImmProjectFiles.ProjectStamp(interrupted);
        try
        {
            ImmProjectFiles.SaveStandard(interrupted, true, moved, edit.WriteToStage, priorStamp);
            throw new Exception("Expected a state installation conflict.");
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        Require(ImmProjectFiles.ProjectStamp(interrupted) == priorStamp, "An interrupted write lost the prior binary.");
        string manifestPath = Path.Combine(moved, "Quill.json");
        string external = $"{File.ReadAllText(manifestPath)} ";
        try
        {
            ImmProjectFiles.SaveStandard(moved, true, moved, stage =>
            {
                edit.WriteToStage(stage);
                File.WriteAllText(manifestPath, external);
            }, stamp);
            throw new Exception("An external change during save was overwritten.");
        }
        catch (IOException ex) when (ex.Message.Contains("changed on disk")) { }
        Require(File.ReadAllText(manifestPath) == external, "Failed save replaced external changes.");
        Require(File.ReadAllText(Path.Combine(moved, "State.json")) == "{}" &&
            Paint(QuillSequenceReader.Read(moved)).Drawings[0].Data.Strokes[1].Vertices[1].Width == changed,
            "In-place save lost state or introduced an intermediate IMM.");
        // Simulate native capture after erasing ordinal zero, drawing a new
        // stroke and adding a blank exposure. Hold the surviving drawing.
        var added = new ImmAuthoringStrokeSnapshot(0x80000001L, fine.DrawingId,
            fine.BrushSection, fine.Visibility, points);
        var changedLayer = new ImmAuthoringLayerSnapshot(layer.Id, layer.ParentId, layer.Order, layer.Type,
            layer.Properties, Array.Empty<long>(), new[] {
                new ImmAuthoringDrawingSnapshot(fine.DrawingId, layer.Id, new[] { fine, added }),
                layer.Drawings[1], new ImmAuthoringDrawingSnapshot(400, layer.Id, Array.Empty<ImmAuthoringStrokeSnapshot>())
            }, new long[] { 101, 102, 103, 104 }, new[] { 400L, fine.DrawingId, fine.DrawingId, layer.Drawings[1].Id },
            layer.AnimationKeys.ToArray());
        var scene = new ImmAuthoringSnapshot(initial.DocumentId, initial.Revision, initial.SequenceType,
            initial.FrameRate, initial.BackgroundColor, initial.Requirements, initial.RootLayerIds.ToArray(),
            new[] { changedLayer }, initial.RootProperties, initial.RootAnimationKeys.ToArray());
        for (int save = 0; save < 2; ++save)
        {
            string topology = Path.Combine(folder, $"topology-{save}");
            ImmProjectFiles.SaveStandardCopy(topology, input, stage => edit.WriteToStage(stage, scene, true));
            var saved = QuillSequenceReader.Read(topology);
            var paint = Paint(saved);
            var strokes = paint.Drawings[0].Data.Strokes;
            Require(paint.Frames.SequenceEqual(new[] { 2, 0, 0, 1 }) && paint.Drawings[2].Data.Strokes.Count == 0 &&
                strokes[0].Id == 29 && strokes[0].u2 == 7 && strokes[0].u3 == 3 &&
                strokes[1].Id == 72 && saved.LastStrokeId == 72, "Stroke IDs or exposure map changed.");
        }
        Console.WriteLine($"[IMM_PRECISION] 10 identical qbin cycles, one point edited, reopened width={changed:R}, published width=0");
    }

    private static void CheckProjectFields(string folder)
    {
        string source = Path.Combine(folder, "extra-fields"), copy = Path.Combine(folder, "edited-fields");
        var sequence = Fixture();
        var paint = Paint(sequence);
        paint.Animation.Keys.Opacity.Add(new Keyframe<float>(525, 0.25f, Interpolation.Linear));
        paint.Animation.Keys.Opacity.Add(new Keyframe<float>(1050, 0.5f, Interpolation.Linear));
        QuillSequenceWriter.Write(sequence, source);
        string file = Path.Combine(source, "Quill.json");
        var input = Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(file));
        input["ProjectId"] = "test";
        input["Sequence"]!["Metadata"] = new Newtonsoft.Json.Linq.JObject { ["Creator"] = "author" };
        var layer = input["Sequence"]!["RootLayer"]!["Implementation"]!["Children"]![0]!;
        layer["KeepAlive"]!["Type"] = "FutureMode";
        layer["Transform"]!["Attribute"] = 7;
        var drawing = layer["Implementation"]!["Drawings"]![0]!;
        drawing["Annotation"] = "first";
        var keys = layer["Animation"]!["Keys"]!;
        keys["FutureChannel"] = new Newtonsoft.Json.Linq.JArray(1, 2, 3);
        keys["Opacity"]![0]!["Note"] = "removed";
        keys["Opacity"]![1]!["Note"] = "retained";
        File.WriteAllText(file, input.ToString());
        using var project = new QuillPaintProject(source);
        var edited = Paint(project.Metadata);
        edited.Animation.Keys.Opacity.RemoveAt(0);
        edited.Name = "Edited";
        Directory.CreateDirectory(copy);
        project.WriteToStage(copy);
        var saved = Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(Path.Combine(copy, "Quill.json")));
        var result = saved["Sequence"]!["RootLayer"]!["Implementation"]!["Children"]![0]!;
        var output = result["Animation"]!["Keys"]!;
        Require((string)saved["ProjectId"]! == "test" && (string)saved["Sequence"]!["Metadata"]!["Creator"]! == "author" &&
            (string)result["Name"]! == "Edited" && (string)result["KeepAlive"]!["Type"]! == "FutureMode" &&
            (int)result["Transform"]!["Attribute"]! == 7 &&
            (string)result["Implementation"]!["Drawings"]![0]!["Annotation"]! == "first" &&
            Newtonsoft.Json.Linq.JToken.DeepEquals(keys["FutureChannel"], output["FutureChannel"]) &&
            output["Opacity"]!.Count() == 1 && (string)output["Opacity"]![0]!["Note"]! == "retained",
            "An unrelated edit lost project fields or resurrected a deleted key.");
        drawing["Extra"] = new Newtonsoft.Json.Linq.JObject { ["DataFileOffset"] = "0000000000000004" };
        File.WriteAllText(file, input.ToString());
        try { using var unsafeProject = new QuillPaintProject(source); }
        catch (InvalidDataException) { return; }
        throw new Exception("Accepted an unmapped binary reference that could become stale.");
    }

    private static void CheckHierarchy(string folder)
    {
        var sequence = Fixture();
        var hidden = Paint(Fixture());
        hidden.Visible = false;
        hidden.Name = "Hidden";
        hidden.Animation.Keys.Opacity.Add(new Keyframe<float>(525, 0.35f, Interpolation.Linear));
        foreach (var drawing in hidden.Drawings)
            foreach (var stroke in drawing.Data.Strokes) stroke.Id += 100;
        sequence.LastStrokeId += 100;
        var group = new LayerGroup { Name = "Nested" };
        sequence.RootLayer.Animation.Duration = 45360001;
        sequence.RootLayer.Animation.Keys.Action.Add(new Keyframe<string>(525, "Stop", Interpolation.None));
        sequence.RootLayer.Animation.Keys.Action.Add(new Keyframe<string>(16777217, "Play", Interpolation.None));
        group.Children.Add(hidden);
        var view = LayerViewpoint.CreateDefault();
        view.Name = "Home";
        view.PreviewData = new PictureData { Width = 2, Height = 1, HasAlpha = true,
            Pixels = new byte[] { 0, 127, 255, 123, 120, 121, 122, 255 } };
        group.Children.Add(view);
        group.Children.Add(new LayerViewpoint("Reference") { Exporting = false,
            Sphere = view.Sphere, TypeStr = "EyeLevel", AllowTranslationY = true });
        group.Children.Add(new LayerPicture("Backdrop") { PictureType = PictureType.TwoD, ViewerLocked = true,
            Data = new PictureData { Width = 2, Height = 1, Pixels = new byte[] { 1, 2, 3, 249, 250, 251 } } });
        var audio = new LayerSound("Voice") { SoundType = SoundType.Positional, Gain = 0.375f, Loop = true,
            Attenuation = new SoundAttenuation { Mode = SoundAttenuationMode.Linear, Minimum = 1, Maximum = 8 },
            Data = QBinReader.WrapPcm16(48000, 1, new short[] { -32768, -128, 0, 127, 32767 }) };
        audio.Modifiers.Add(new SoundModifier { Type = SoundModifierType.Cone, AngleIn = 0.2f,
            AngleBand = 0.3f, AttenOut = 0.1f });
        group.Children.Add(audio);
        group.Children.Add(new LayerCamera("Wide") { FOV = 60 });
        group.Children.Add(new LayerCamera("Camera") { FOV = 37 });
        sequence.CameraResolution = new Size(1280, 960);
        sequence.DefaultViewpoint = $"{sequence.RootLayer.Name}/Nested/Home";
        sequence.RootLayer.Children.Add(group);
        string source = Path.Combine(folder, "nested"), copy = Path.Combine(folder, "nested-copy");
        QuillSequenceWriter.Write(sequence, source);
        using var project = new QuillPaintProject(source);
        var snapshot = project.Capture();
        Require(snapshot.Layers.Count == 9 && snapshot.Layers[2].ParentId == snapshot.Layers[1].Id &&
            !snapshot.Layers[2].Properties.Visible, "Publishing filters discarded a hidden drawing during Open.");
        var compiled = ImmAuthoringCompiler.CompileLayout(snapshot);
        Require(compiled.Succeeded, compiled.Message);
        compiled.Value.Dispose();
        ImmProjectFiles.SaveStandardCopy(copy, source, project.WriteToStage,
            () => $"{sequence.RootLayer.Name}/Nested/Camera");
        using var cameraCopy = new QuillPaintProject(copy);
        Require(cameraCopy.SelectedCamera?.FOV == 37 && cameraCopy.CameraAspect == 4f / 3 &&
            !File.Exists(Path.Combine(copy, QuillPaintProject.CameraEditsFile)), "Selected camera lost.");
        string cutFolder = Path.Combine(folder, "camera-cuts");
        ImmProjectFiles.SaveStandardCopy(cutFolder, copy, stage =>
        {
            cameraCopy.WriteToStage(stage);
            var track = new QuillCameraEdits(new[] { 16f / 9, 4f / 3 }, new[] { (16800001L, 1), (16800002L, 0) });
            track.Write(stage, cameraCopy.CameraAspect);
            var extras = new QuillLayerEdits();
            extras.Add(Paint(cameraCopy.Metadata), ImmAuthoringAnimationProperty.DrawInTime,
                ImmAuthoringInterpolation.Linear, 525, 0.123456789012345);
            extras.Add(cameraCopy.Metadata.RootLayer, ImmAuthoringAnimationProperty.Loop,
                ImmAuthoringInterpolation.None, 1050, 1);
            var children = cameraCopy.Metadata.RootLayer.Children.OfType<LayerGroup>().Single().Children;
            extras.ViewBox(children.OfType<LayerViewpoint>().First(), 1, 2, 3, 4, 5, 6);
            extras.Cubemap(children.OfType<LayerPicture>().Single(), true);
            extras.Frustum(children.OfType<LayerSound>().Single(), 0.6f);
            extras.Write(stage, cameraCopy.Metadata.RootLayer);
        });
        using var withCuts = new QuillPaintProject(cutFolder);
        string mergedFolder = Path.Combine(folder, "merged");
        using (var merged = QuillPaintProject.OpenWithImport(cutFolder, source))
            ImmProjectFiles.SaveStandardCopy(mergedFolder, cutFolder, merged.WriteToStage);
        using (var combined = new QuillPaintProject(mergedFolder))
        {
            var imported = (LayerGroup)combined.Metadata.RootLayer.Children.Last();
            using var data = new QBinReader(File.OpenRead(Path.Combine(mergedFolder, "Quill.qbin")));
            data.BaseStream.Position = ((LayerPaint)imported.Children.First()).Drawings.First().DataFileOffset;
            var stroke = data.ReadDrawingStrokes(true, 100, 8192).First();
            Require(imported.Name == "nested" && stroke.Id > sequence.LastStrokeId &&
                combined.Metadata.DefaultViewpoint == sequence.DefaultViewpoint &&
                combined.CameraEdits.Aspects.Length == 4 && combined.CameraEdits.Cuts[0] == (16800001L, 1) &&
                combined.Capture().Layers.Count == snapshot.Layers.Count * 2 + 1,
                "Imported group, strokes, cameras or default viewpoint changed.");
        }
        Require(withCuts.CameraEdits.Cuts[0] == (16800001L, 1) && withCuts.CameraEdits.Aspects[0] == 16f / 9 &&
            withCuts.SelectedCamera?.FOV == 37, "Camera overrides changed the standard project lens.");
        var tracks = withCuts.Capture();
        Require(tracks.Layers.Any(l => l.Properties.SpawnAreaVolume == ImmPlayer.Exporter.ExportSpawnAreaVolume.Box &&
                l.Properties.SpawnAreaVolumeExtent.y == 5) &&
            tracks.Layers.Any(l => l.Properties.PictureType == ImmPlayer.Exporter.ExportPictureType.Image360CubemapCrossMono) &&
            tracks.Layers.Any(l => l.Properties.Sound.Modifier == ImmPlayer.Exporter.ExportSoundModifierType.DirectionalFrustum &&
                l.Properties.Sound.AngleInY == 0.6f), "Supplemental layer settings lost.");
        Require(tracks.RootAnimationKeys.Any(k => k.Property == ImmAuthoringAnimationProperty.Loop &&
            k.Value.BoolValue && k.TimeTicks == 1050) && tracks.Layers.SelectMany(l => l.AnimationKeys)
                .Any(k => k.Property == ImmAuthoringAnimationProperty.DrawInTime &&
                    k.Value.DoubleValue == 0.123456789012345 && k.TimeTicks == 525),
            "Supplemental animation was lost or rounded.");
        File.AppendAllText(Path.Combine(cutFolder, "Quill.json"), " ");
        using var stale = new QuillPaintProject(cutFolder);
        Require(stale.StaleLayerEdits && stale.StaleCameraEdits && stale.CameraEdits == null &&
            stale.SelectedCamera?.FOV == 37,
            "Applied stale project camera cuts after a manifest change.");
        var reopened = QuillSequenceReader.Read(copy);
        var manifest = Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(Path.Combine(copy, "Quill.json")));
        var root = manifest["Sequence"]!["RootLayer"]!;
        Require((string)root["Animation"]!["Duration"]! == "45360001" &&
            root["Animation"]!["Duration"]!.Type == Newtonsoft.Json.Linq.JTokenType.String &&
            root["Animation"]!["Keys"]!["Action"]![1]!["Time"]!.Type == Newtonsoft.Json.Linq.JTokenType.String &&
            reopened.RootLayer.Animation.Duration == 45360001, "Project timing changed type or lost ticks.");
        Require(reopened.RootLayer.Animation.Keys.Action.Count == 2 &&
            reopened.RootLayer.Animation.Keys.Action[1].Time == 16777217 &&
            snapshot.RootAnimationKeys.Any(k => k.Property == ImmAuthoringAnimationProperty.Action),
            "Project action keys lost their channel or tick precision.");
        var children = ((LayerGroup)reopened.RootLayer.Children[1]).Children;
        Require(children.Last() is LayerCamera camera && camera.FOV == 37 &&
            reopened.CameraResolution.Width == 1280 && reopened.CameraResolution.Height == 960 &&
            snapshot.Layers.Last().Type == ImmAuthoringLayerType.Group,
            "Camera became an ordinary group or lost its lens or output dimensions.");
        var restored = children.OfType<LayerPaint>().Single();
        Require(reopened.DefaultViewpoint == sequence.DefaultViewpoint &&
            ((LayerViewpoint)children[1]).PreviewData.Pixels.SequenceEqual(view.PreviewData.Pixels) &&
            children[2] is LayerViewpoint reference && !reference.Exporting && reference.AllowTranslationY &&
            reference.TypeStr == "EyeLevel", "Viewpoint metadata or image changed.");
        Require(children[3] is LayerPicture backdrop && backdrop.ViewerLocked && !backdrop.Data.HasAlpha &&
            backdrop.Data.Pixels.SequenceEqual(new byte[] { 1, 2, 3, 249, 250, 251 }), "Picture layer changed.");
        Require(children[4] is LayerSound voice && voice.Loop && voice.Gain == 0.375f &&
            voice.Data.AudioBytes.SequenceEqual(audio.Data.AudioBytes) &&
            voice.Modifiers.Single().Type == SoundModifierType.Cone, "Sound source or spatial settings changed.");
        Require(!restored.Visible && restored.Animation.Keys.Opacity.Single().Value == 0.35f &&
            restored.Drawings[0].Data.Strokes[1].Id == 129 &&
            File.ReadAllBytes(Path.Combine(copy, "Quill.qbin")).SequenceEqual(File.ReadAllBytes(Path.Combine(source, "Quill.qbin"))),
            "The nested hidden layer lost keys, stroke metadata or source geometry.");

        var partial = Path.Combine(folder, "partial");
        Directory.CreateDirectory(partial);
        File.Copy(Path.Combine(copy, "Quill.qbin"), Path.Combine(partial, "Quill.qbin"));
        ((Newtonsoft.Json.Linq.JArray)root["Implementation"]!["Children"]!).Add(
            new Newtonsoft.Json.Linq.JObject { ["Type"] = "Unknown", ["Name"] = "Unsupported" });
        File.WriteAllText(Path.Combine(partial, "Quill.json"), manifest.ToString());
        using var strict = QuillPaintProject.OpenForEditing(partial, null, false, out var issues);
        Require(strict == null && issues.Any(i => i.Code == "OmittedLayer"), "Unsupported layer silently omitted.");
        using var recovered = QuillPaintProject.OpenForEditing(partial, null, true, out var omissions);
        Require(omissions.Any(i => i.Code == "OmittedLayer") &&
            recovered.Capture().Layers[0].Drawings[0].Strokes[1].Points[1].Width == 0.00011f,
            "Opening supported layers lost authored width.");
        Console.WriteLine("[IMM_PRECISION] nested hidden paint and opacity key preserved");
    }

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

        // Compare authored points with the independently published IMM.
        var result = QuillToImmConverter.ConvertProject(original, published);
        Require(result.Succeeded, string.Join(", ", result.Issues.Select(issue => issue.Message)));
        var decoded = Paint(ImmStrokeReader.SharpQuillCompat.ReadEditorHierarchy(published).Sequence);
        float Peak(LayerPaint paint, int drawing) =>
            paint.Drawings[drawing].Data.Strokes.Last().Vertices.Max(point => point.Width);
        Require(Peak(decoded, 0) == 0 && Peak(decoded, 1) > 0,
            "The fixture must lose the narrow stroke only when it shares a drawing with a large stroke.");
        Console.WriteLine($"[IMM_PRECISION] peak width in metres: source={Peak(layer, 0):R}, IMM={Peak(decoded, 0):R}, separate drawing={Peak(decoded, 1):R}");
        ReportFileConversion(layer, decoded);
        CheckDirectPath(folder, original);
        CheckHierarchy(folder);
        CheckProjectFields(folder);
        using var blank = QuillPaintProject.CreateBlank(30, new UnityEngine.Color(0.3f, 0.3f, 0.3f, 1));
        // The editor seeks to zero before the first save. Reopening alone
        // can mask missing keys because the reader supplies defaults.
        var initialPaint = blank.Capture().Layers.Single(layer => layer.Drawings.Count != 0);
        Require(initialPaint.AnimationKeys.Any(k => k.Property == ImmAuthoringAnimationProperty.Visibility &&
                k.TimeTicks == 0 && k.Value.BoolValue) &&
            initialPaint.AnimationKeys.Any(k => k.Property == ImmAuthoringAnimationProperty.Offset &&
                k.TimeTicks == 0 && k.Value.UIntValue == 0),
            "A new paint drawing must be visible at frame zero before the first save.");
        string firstSave = Path.Combine(folder, "blank");
        ImmProjectFiles.SaveStandard(firstSave, false, null, blank.WriteToStage);
        using var opened = new QuillPaintProject(firstSave);
        var layout = opened.Capture();
        Require(layout.FrameRate == 30 && layout.Layers.Count == 2 && layout.Layers[0].Properties.SpawnAreaIsDefault &&
            layout.Layers[1].Drawings.Single().Strokes.Count == 0 && layout.Layers[1].Frames.Count == 1,
            "New project did not retain its frame rate, initial viewpoint and empty drawing.");
    }
}
