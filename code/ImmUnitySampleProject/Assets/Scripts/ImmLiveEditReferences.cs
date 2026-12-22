using ImmPlayer.Authoring;
using UnityEngine;
using UnityEngine.UIElements;
using N = ImmPlayer.ImmLiveEditNative;
using Projection = ImmPlayer.Authoring.ImmLiveDrawingEdits.PictureProjection;

namespace ImmPlayer
{
    public sealed partial class ImmLiveEditPanel
    {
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
