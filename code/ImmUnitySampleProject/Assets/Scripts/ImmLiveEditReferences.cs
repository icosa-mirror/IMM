using ImmPlayer.Authoring;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.UIElements;
using N = ImmPlayer.ImmLiveEditNative;
using Projection = ImmPlayer.Authoring.ImmLiveDrawingEdits.PictureProjection;

namespace ImmPlayer
{
    public sealed partial class ImmLiveEditPanel
    {
        // Local paths belong to the current editing session, never to a portable IMM.
        private readonly Dictionary<int, (string path, int unit)> modelSources = new();

        private bool editorModelDisplay;

        private void SetEditorModelDisplay(bool enabled)
        {
            editorModelDisplay = false;
            if (!attached || document == null) return;
            try
            {
                int result = N.ImmAuthoring_SetEditorModelDisplay(Doc, enabled ? 1 : 0);
                if (result == 0) editorModelDisplay = enabled;
                else Debug.LogWarning($"[IMM_MODEL_DISPLAY] Document {Doc} rejected display change ({result}).");
            }
            catch (System.EntryPointNotFoundException) { } // Older plugins only support playback.
        }

        private void SetModelSource(int layer, (string path, int unit) source)
        {
            if (source.path == null) modelSources.Remove(layer);
            else modelSources[layer] = source;
        }

        private sealed partial class TimelinePanel
        {
            private VisualElement ReferenceHeader(LayerNode node)
            {
                var top = Element(page, "bar");
                var name = new Label(node.Info.Name) { enableRichText = false };
                name.AddToClassList("title");
                name.AddToClassList("file-path");
                top.Add(name);
                return top;
            }

            private void OpenModel(LayerNode node)
            {
                int layer = node.Info.Id;
                int result = ImmReferenceMesh.GetInfo(owner.Doc, layer, out _, out _, out int vertices, out int faces);
                if (result != 0) { Notice(N.Result(result)); return; }
                Select(node);
                if (!BeginPage(new Vector2(620, 310))) return;
                if (Playing) owner.document.Pause();
                var top = ReferenceHeader(node);
                int doc = owner.Doc;
                int initial = 0;
                bool available;
                try { available = owner.editorModelDisplay && N.ImmAuthoring_GetModelDisplay(doc, layer, out initial) == 0; }
                catch (System.EntryPointNotFoundException) { available = false; }
                int display = initial;
                bool editable = !Locked(node) && !owner.TimelinePreviewActive && owner.canSavePaint;
                Control(top, "Cancel", ClosePage);
                Control(top, "OK", () =>
                {
                    if (display == initial || !editable || !Ready || owner.Doc != doc || owner.selected != layer || Locked(node))
                    { ClosePage(); return; }
                    owner.Submit("Model display", () =>
                    {
                        owner.RecordTimelineBefore(layer, ModelDisplayProperty);
                        return N.ImmAuthoring_QueueModelDisplay(doc, layer, display);
                    });
                    ClosePage();
                });
                page.Add(new Label($"{vertices:N0} vertices     {faces:N0} faces"));
                bool known = owner.modelSources.TryGetValue(layer, out var source);
                var file = new Label(known ? $"{Path.GetFileName(source.path)}    ·    {ModelUnits[source.unit]}" : "Embedded mesh")
                    { enableRichText = false, tooltip = source.path ?? "" };
                file.AddToClassList("file-path");
                page.Add(file);
                var lighting = Element(page, "bar");
                lighting.Add(new Label("Lighting"));
                Button unlit = null, smooth = null, wire = null;
                unlit = Control(lighting, "Unlit", () => Choose(display & ~1));
                smooth = Control(lighting, "Smooth", () => Choose(display | 1));
                wire = Control(lighting, "Wireframe", () => Choose(display ^ 2));
                void Choose(int flags)
                {
                    display = flags;
                    unlit.EnableInClassList("primary", (display & 1) == 0);
                    smooth.EnableInClassList("primary", (display & 1) != 0);
                    wire.EnableInClassList("primary", (display & 2) != 0);
                }
                Choose(initial);
                lighting.SetEnabled(available && editable);
                var actions = Element(page, "bar");
                var status = new Label { enableRichText = false };
                page.Add(status);
                if (known)
                    Control(actions, "Reimport", () => ImportModel(source.path, source.unit, layer, true, status, actions));
                Control(actions, known ? "Choose OBJ…" : "Reimport…", () =>
                {
                    if (known) modelUnit = source.unit;
                    ClosePage();
                    OpenFiles(false, layer, ImportKind.ReplaceModel);
                });
                actions.SetEnabled(editable);
                if (!available) status.text = "Update the native plugin for model display settings.";
            }

            private async void ImportModel(string path, int unit, int target, bool replace, Label status, VisualElement controls)
            {
                if (!Ready) return;
                int doc = owner.Doc, request = ++folderRequest;
                controls.SetEnabled(false);
                status.text = "Reading OBJ...";
                ImmReferenceMesh mesh = null;
                try
                {
                    int code = await Task.Run(() => ImmReferenceMesh.ReadObj(path, MetresPerUnit[unit], out mesh));
                    if (request != folderRequest || owner.document == null || doc != owner.Doc) return;
                    if (code != 0) { status.text = code == -3 ? "Model import requires an updated IMM plugin." : N.Result(code); return; }
                    if (!Ready || !owner.canSavePaint || !owner.treeNodes.TryGetValue(target, out var node) ||
                        Locked(node) || (replace && (owner.selected != target || Playing || node.Info.Type != ImmDocument.LayerType.Model)))
                    {
                        status.text = "The import target is no longer editable.";
                        return;
                    }
                    if (replace)
                    {
                        owner.Submit("Reimport model", () =>
                        {
                            owner.RecordTimelineBefore(target, ModelProperty);
                            var edit = owner.historyRecording;
                            edit.ModelSource = (path, unit);
                            edit.ModelSwap = mesh;
                            mesh = null; // History owns the inactive mesh, including on rejection.
                            return edit.ModelSwap.QueueSwap(doc, target, edit.Before.ModelVersion);
                        });
                    }
                    else
                    {
                        string stem = Path.GetFileNameWithoutExtension(path).Trim();
                        string name = NextLayerName(node, stem.Length == 0 ? "Model" : stem);
                        int index = owner.InsertionIndex(target);
                        owner.QueueLayerCreation("Import model", (out int id) => mesh.QueueLayer(doc, target, name, out id, index),
                            id => owner.SetModelSource(id, (path, unit)));
                    }
                    if (owner.awaitingCommit || owner.pending != 0) ClosePage();
                    else status.text = owner.status;
                }
                catch (System.Exception error)
                {
                    if (request == folderRequest) status.text = error.Message;
                }
                finally
                {
                    mesh?.Dispose();
                    if (request == folderRequest) controls.SetEnabled(true);
                }
            }

            private void OpenPicture(LayerNode node)
            {
                int layer = node.Info.Id, doc = owner.Doc;
                int result = ImmLiveDrawingEdits.GetPictureSettings(doc, layer, out var initial, out bool locked,
                    out int width, out int height);
                if (result != 0) { Notice(N.Result(result)); return; }
                Select(node);
                if (!BeginPage(new Vector2(720, 252))) return;
                if (Playing) owner.document.Pause();
                var top = ReferenceHeader(node);
                var settings = new VisualElement();
                page.Add(settings);
                var row = Element(settings, "bar");
                var projection = initial;
                bool viewerLocked = locked;
                bool cross = width % 4 == 0 && height == width / 4 * 3;
                bool strip = height % 6 == 0 && width == height / 6;
                Button plane = null, sphere = null, stereo = null, cube = null, viewer = null;
                var message = new Label { enableRichText = false };
                plane = Control(row, "Plane", () => Choose(Projection.Plane));
                sphere = Control(row, "360°", () => Choose(Projection.Equirectangular));
                stereo = Control(row, "360° Stereo", () => Choose(Projection.Stereo));
                cube = Control(row, "Cubemap", () => Choose(cross ? Projection.CubeCross : Projection.CubeStrip));
                cube.SetEnabled(cross || strip);
                var placement = Element(settings, "bar");
                viewer = Control(placement, "Lock to viewer", () => { viewerLocked = !viewerLocked; Refresh(); });
                placement.Add(new Label($"{width} × {height}"));
                page.Add(message);
                bool editable = !Locked(node) && !owner.TimelinePreviewActive && owner.canSavePaint;
                settings.SetEnabled(editable);
                Control(top, "Cancel", ClosePage);
                var ok = Control(top, "OK", () =>
                {
                    if (owner.document == null || doc != owner.Doc || owner.selected != layer || Locked(node) || !Ready)
                    { ClosePage(); return; }
                    if (initial == projection && locked == viewerLocked) { ClosePage(); return; }
                    owner.Submit("Picture settings", () =>
                    {
                        owner.RecordTimelineBefore(layer, PictureProperty);
                        return ImmLiveDrawingEdits.SetPictureSettings(doc, layer, projection, viewerLocked);
                    });
                    if (owner.awaitingCommit || owner.pending != 0) ClosePage();
                    else message.text = owner.status;
                });
                ok.SetEnabled(editable);
                Refresh();

                void Choose(Projection value)
                {
                    projection = value;
                    Refresh();
                }

                void Refresh()
                {
                    plane.EnableInClassList("primary", projection == Projection.Plane);
                    sphere.EnableInClassList("primary", projection == Projection.Equirectangular);
                    stereo.EnableInClassList("primary", projection == Projection.Stereo);
                    cube.EnableInClassList("primary", projection is Projection.CubeCross or Projection.CubeStrip);
                    viewer.EnableInClassList("primary", viewerLocked);
                    message.text = projection == Projection.Stereo ? "Top / bottom stereo" :
                        !cross && !strip ? "Cubemap requires a 4 × 3 cross or 1 × 6 strip." : "";
                }
            }
        }
    }
}
