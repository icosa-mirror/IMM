using System;
using UnityEngine;
using UnityEngine.UIElements;
using N = ImmPlayer.ImmLiveEditNative;

namespace ImmPlayer
{
    public sealed partial class ImmLiveEditPanel
    {
        private const int BaseLayerProperty = -8;

        private int QueueBaseProperties(int layer, N.Properties current, N.Properties changed)
        {
            changed.mask = current.opacity != changed.opacity ? 2u : 0u;
            if (current.scale != changed.scale || current.flip != changed.flip ||
                current.tx != changed.tx || current.ty != changed.ty || current.tz != changed.tz ||
                current.qx != changed.qx || current.qy != changed.qy ||
                current.qz != changed.qz || current.qw != changed.qw) changed.mask |= 4;
            return N.ImmAuthoring_LayerSetProperties(Doc, layer, ref changed);
        }

        private sealed partial class TimelinePanel
        {
            private Action<Matrix4x4> placeLayer;
            private Label placementHint;

            private void OpenLayerInspector()
            {
                int layer = owner.selected;
                if (!Ready || !owner.treeNodes.TryGetValue(layer, out var node) ||
                    !owner.timelineData.TryGetValue(layer, out var track))
                {
                    Notice("Select a layer in the main timeline");
                    return;
                }
                if (!BeginPage()) return;
                if (Playing) owner.document.Pause();
                var original = track.Canonical;
                var values = original;
                ulong revision = owner.revisions.Presented;
                bool opacityKeys = track.Keys.TryGetValue(1, out var opacity) && opacity.Length > 0;
                bool transformKeys = track.Keys.TryGetValue(9, out var transforms) && transforms.Length > 0;
                bool editable = !Locked(node) && node.Parent != null;
                var top = Element(page, "bar");
                var title = new Label($"Inspector    /    {node.Info.FullName}") { enableRichText = false };
                title.AddToClassList("title");
                title.AddToClassList("file-path");
                top.Add(title);
                Control(top, "Cancel", ClosePage);

                string detail = node.Info.Type.ToString();
                if (track.Drawings.Length > 0)
                    detail = $"Paint    /    Frames    {track.Drawings.Length}    /    {track.FrameRate} fps";
                else if (node.Info.Type == ImmDocument.LayerType.Group)
                    detail = $"Group    /    Children    {node.Children.Count}";
                var readout = new Label($"{detail}    /    Position    ({values.tx:0.###}, {values.ty:0.###}, {values.tz:0.###}) m");
                readout.AddToClassList("timing-note");
                page.Add(readout);

                var alphaRow = Element(page, "bar");
                var sizeRow = Element(page, "bar");
                var mirrorRow = Element(page, "bar");
                var note = new Label(!editable ? "Root and locked layers are read-only." :
                    opacityKeys || transformKeys ? "Animated values are controlled from Keys." :
                    "Apply changes the base layer without adding animation keys.");
                note.AddToClassList("timing-note");
                page.Add(note);
                placementHint = note;
                string instructions = note.text;
                var footer = Element(page, "bar");
                Button place = null;
                place = Control(footer, "Place with controller", () =>
                {
                    bool armed = placeLayer == null;
                    if (armed)
                    {
                        ArmRecording(false);
                        placeLayer = Place;
                    }
                    else placeLayer = null;
                    place.EnableInClassList("primary", armed);
                    alphaRow.SetEnabled(!armed && !opacityKeys);
                    sizeRow.SetEnabled(!armed);
                    mirrorRow.SetEnabled(!armed);
                    note.text = armed ? "Aim away from the panel. Hold the trigger to move, use the stick to scale and release to apply." : instructions;
                });
                var space = new VisualElement();
                space.style.flexGrow = 1;
                footer.Add(space);
                var mirrors = new Button[4];
                var size = new Label();
                size.AddToClassList("title");
                VisualElement alphaFill = null;
                Label alphaLabel = null;
                var apply = Control(footer, "Apply", Apply);
                apply.AddToClassList("primary");
                BrushSlider(alphaRow, v =>
                {
                    values.opacity = Mathf.Round(Mathf.InverseLerp(0.04f, 0.96f, v) * 100) / 100;
                    Refresh();
                }, out alphaFill, out alphaLabel);
                alphaRow.SetEnabled(editable && !opacityKeys);
                sizeRow.Add(size);
                Control(sizeRow, "Half", () => Scale(0.5f));
                Control(sizeRow, "−10%", () => Scale(0.9f));
                Control(sizeRow, "100%", () => { values.scale = 1; Refresh(); });
                Control(sizeRow, "+10%", () => Scale(1.1f));
                Control(sizeRow, "Double", () => Scale(2));
                mirrorRow.Add(new Label("Mirror    "));
                string[] axes = { "Off", "X", "Y", "Z" };
                for (int i = 0; i < axes.Length; i++)
                {
                    int axis = i;
                    mirrors[i] = Control(mirrorRow, axes[i], () => { values.flip = axis; Refresh(); });
                }
                mirrorRow.SetEnabled(editable && !transformKeys);
                sizeRow.SetEnabled(editable && !transformKeys);
                Refresh();

                void Scale(float factor)
                {
                    values.scale = Mathf.Clamp(values.scale * factor, 0.001f, 1000);
                    Refresh();
                }

                void Refresh()
                {
                    alphaLabel.text = $"Base opacity    {values.opacity:P0}";
                    alphaFill.style.width = Length.Percent(values.opacity * 100);
                    size.text = $"Scale    {values.scale * 100:0.##}%";
                    for (int i = 0; i < mirrors.Length; i++)
                        mirrors[i].EnableInClassList("primary", values.flip == i);
                    bool changed = values.opacity != original.opacity || values.scale != original.scale ||
                        values.flip != original.flip;
                    apply.SetEnabled(editable && changed);
                    place.SetEnabled(editable && !transformKeys && !changed);
                }

                void Place(Matrix4x4 local)
                {
                    var pose = new N.Key();
                    SetPoseKey(ref pose, local);
                    values.tx = pose.tx;
                    values.ty = pose.ty;
                    values.tz = pose.tz;
                    values.qx = pose.qx;
                    values.qy = pose.qy;
                    values.qz = pose.qz;
                    values.qw = pose.qw;
                    values.scale = pose.scale;
                    values.flip = pose.flip;
                    Apply();
                }

                void Apply()
                {
                    if (!Ready || SelectionLocked || owner.selected != layer) return;
                    ClosePage();
                    owner.Submit("Edit base layer", () =>
                    {
                        owner.RecordTimelineBefore(layer, BaseLayerProperty);
                        var before = owner.historyRecording.Before;
                        if (before.Revision != revision)
                            throw new InvalidOperationException("Reopen Inspector after editing this layer.");
                        return owner.QueueBaseProperties(layer, before.BaseProperties, values);
                    });
                }
            }
        }
    }
}
