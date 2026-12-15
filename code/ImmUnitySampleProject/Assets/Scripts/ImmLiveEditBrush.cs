using UnityEngine;
using UnityEngine.UIElements;
using ImmPlayer.Exporter;

namespace ImmPlayer
{
    public sealed partial class ImmLiveEditPanel
    {
        private sealed partial class TimelinePanel
        {
            private enum StickGesture { Idle, Size, Consumed }
            private StickGesture toolGesture;
            private Button brush;
            private Label sizeLabel, opacityLabel;
            private VisualElement sizeFill, opacityFill;
            private const float MinBrush = 0.001f, MaxBrush = 0.1f;

            private void UpdateToolStick(Vector2 axis, bool available)
            {
                if (poseLayer >= 0 && !posePending)
                {
                    toolGesture = StickGesture.Consumed;
                    ScalePose(axis.y, Time.unscaledDeltaTime);
                    return;
                }
                // Require a return to centre after scrolling, navigation or history.
                if (!available || page != null) { toolGesture = StickGesture.Consumed; return; }
                if (axis.sqrMagnitude < 0.2f * 0.2f) toolGesture = StickGesture.Idle;
                if (toolGesture == StickGesture.Consumed) return;
                if (toolGesture == StickGesture.Idle)
                {
                    if (Mathf.Abs(axis.x) > Mathf.Abs(axis.y))
                    {
                        if (Mathf.Abs(axis.x) < 0.7f) return;
                        toolGesture = StickGesture.Consumed;
                        if (Ready) owner.Run(() => owner.ReplayTimelineHistory(axis.x < 0));
                        return;
                    }
                    if (Posing || Mathf.Abs(axis.y) < 0.35f) return;
                    toolGesture = StickGesture.Size;
                }
                float rate = Mathf.Sign(axis.y) * Mathf.InverseLerp(0.25f, 1, Mathf.Abs(axis.y));
                float step = rate * Mathf.Min(Time.unscaledDeltaTime, 0.1f);
                if (owner.paintTool == PaintTool.Move && nudgeStroke && pointer.Alternate)
                {
                    nudgeCore = Mathf.Clamp01(nudgeCore + step);
                    UpdateNudgeCaption();
                    return;
                }
                SetWidth(owner.brushWidth * Mathf.Exp(step * 2));
            }

            private Label toolCaption;
            private void UpdateNudgeCaption() =>
                toolCaption.text = $"Inner radius {nudgeCore * 100:0}% / Panel trigger + stick ↑ ↓";

            private void SetWidth(float width)
            {
                owner.brushWidth = Mathf.Clamp(width, MinBrush, MaxBrush);
                sizeFill.style.width = Length.Percent(100 * Mathf.Log(owner.brushWidth / MinBrush) /
                    Mathf.Log(MaxBrush / MinBrush));
                sizeLabel.text = $"Size  {owner.brushWidth * 1000:0.#} mm";
                string label = owner.paintTool == PaintTool.Move
                    ? sweepMode ? "Sweep" : multiMove ? "Multi" : nudgeStroke ? "Nudge" : "Move"
                    : owner.paintTool.ToString();
                brush.text = $"{label}  {owner.brushWidth * 1000:0.#} mm";
            }

            private void SetOpacity(float value)
            {
                owner.brushOpacity = Mathf.Clamp(value, 0.01f, 1);
                opacityFill.style.width = Length.Percent(owner.brushOpacity * 100);
                opacityLabel.text = $"Opacity  {owner.brushOpacity:P0}";
            }

            private void SetInk(Color color)
            {
                Color.RGBToHSV(color, out float hue, out float saturation, out float value);
                if (saturation > 0) owner.inkHue = hue;
                owner.inkSaturation = saturation;
                owner.inkValue = value;
                ApplyInk(color);
            }

            private void ApplyInk(Color color)
            {
                owner.brushColor = color;
                if (pickerOpen) RefreshPicker();
                brush.style.backgroundColor = color;
                brush.style.color = color.grayscale > 0.52f ? Color.black : Color.white;
                if (inkMaterial != null) inkMaterial.color = color;
            }

            private static void BrushSlider(VisualElement row, System.Action<float> change,
                out VisualElement fill, out Label label, System.Action<bool> finish = null)
            {
                var track = Element(row, "control");
                track.style.flexGrow = 1;
                track.style.flexBasis = 120;
                fill = new VisualElement { pickingMode = PickingMode.Ignore };
                fill.style.position = Position.Absolute;
                fill.style.left = fill.style.top = fill.style.bottom = 0;
                fill.style.backgroundColor = (Color)new Color32(39, 105, 104, 255);
                track.Add(fill);
                label = new Label { pickingMode = PickingMode.Ignore };
                label.style.unityTextAlign = TextAnchor.MiddleCenter;
                label.style.flexGrow = 1;
                track.Add(label);
                BindDrag(track, (value, _) => change(Mathf.Clamp01(value)), finish);
            }

            private System.Action toggleSelection;

            private void BuildBrushBar()
            {
                brushBar = new VisualElement();
                panel.Add(brushBar);
                brushBar.style.flexShrink = 0;
                brushBar.style.display = DisplayStyle.None;
                brush = Control(header, "Brush", () =>
                {
                    brushBar.style.display = brushBar.style.display.value == DisplayStyle.None
                        ? DisplayStyle.Flex : DisplayStyle.None;
                    SetPickerVisible(false);
                });

                var tools = Element(brushBar, "bar");
                var modes = Element(tools, "bar");
                var shapes = Element(tools, "bar");
                var caption = toolCaption = new Label();
                var movement = Element(tools, "bar");
                Button whole = null, nudge = null, multi = null, sweep = null;
                whole = Control(movement, "Single", () => SetMovement(false));
                nudge = Control(movement, "Nudge", () => SetMovement(true));
                multi = Control(movement, "Multi", () => SetMovement(false, true));
                sweep = Control(movement, "Sweep", () => SetMovement(false, true, true));
                clearSelection = Control(movement, "Clear", ClearSelection);
                ClearSelection();
                var colourModes = Element(tools, "bar");
                Button full = null, localColour = null;
                full = Control(colourModes, "Whole stroke", () => SetColourMode(false));
                localColour = Control(colourModes, "Local", () => SetColourMode(true));
                modes.AddToClassList("brush-options");
                shapes.AddToClassList("brush-options");
                void Choose(BrushSectionType shape)
                {
                    owner.brushShape = shape;
                    for (int i = 0; i < 4; i++)
                        shapes[i].EnableInClassList("primary", shapes[i].name == shape.ToString());
                }
                void Shape(string label, BrushSectionType shape) =>
                    Control(shapes, label, () => Choose(shape)).name = shape.ToString();
                Shape("Round", BrushSectionType.Circle);
                Shape("Flat", BrushSectionType.Segment);
                Shape("Oval", BrushSectionType.Ellipse);
                Shape("Square", BrushSectionType.Square);
                Choose(owner.brushShape);
                BrushSlider(tools, t => SetWidth(MinBrush * Mathf.Pow(MaxBrush / MinBrush, t)),
                    out sizeFill, out sizeLabel);
                BrushSlider(tools, SetOpacity, out opacityFill, out opacityLabel);
                SetWidth(owner.brushWidth);
                SetOpacity(owner.brushOpacity);

                var colors = Element(brushBar, "bar");
                palette = Element(colors, "bar");
                selectionActions = Element(colors, "bar");
                Control(selectionActions, "Select all", SelectAllStrokes);
                copySelection = Control(selectionActions, "Copy", CopySelection);
                pasteSelection = Control(selectionActions, "Paste", PasteSelection);
                copySelection.SetEnabled(false);
                pasteSelection.SetEnabled(false);
                repeatCopy = Control(selectionActions, "Repeat copy", RepeatCopy);
                repeatCopy.SetEnabled(false);
                copyToLayer = Control(selectionActions, "Copy to layer", CopySelectionToLayer);
                copyToLayer.SetEnabled(false);
                deleteSelection = Control(selectionActions, "Delete", DeleteSelectedStrokes);
                deleteSelection.SetEnabled(false);
                foreach (Color color in new Color32[] {
                    new(246, 246, 243, 255), new(35, 36, 40, 255), new(240, 65, 86, 255), new(255, 173, 65, 255),
                    new(255, 232, 84, 255), new(66, 210, 141, 255), new(64, 157, 241, 255), new(170, 103, 240, 255) })
                {
                    var swatch = Control(palette, "", () => SetInk(color));
                    swatch.style.backgroundColor = color;
                    swatch.style.width = 42;
                }
                colorButton = Control(palette, "Colour…", () => SetPickerVisible(!pickerOpen));
                SetInk(owner.brushColor);
                caption.style.flexGrow = 1;
                caption.style.unityTextAlign = TextAnchor.MiddleCenter;
                colors.Add(caption);
                Button width = null, opacity = null, fade = null;
                fade = Control(colors, "View fade", () =>
                {
                    owner.viewFade = !owner.viewFade;
                    fade.EnableInClassList("primary", owner.viewFade);
                });
                fade.EnableInClassList("primary", owner.viewFade);
                fade.style.flexGrow = 1;
                width = Control(colors, "", () =>
                {
                    owner.widthTaper = Next(owner.widthTaper);
                    RefreshTaper();
                });
                opacity = Control(colors, "", () =>
                {
                    owner.opacityTaper = Next(owner.opacityTaper);
                    RefreshTaper();
                });
                RefreshTaper();

                Taper Next(Taper mode) => mode == Taper.Fixed ? Taper.Pressure :
                    mode == Taper.Pressure ? Taper.Auto : Taper.Fixed;

                void RefreshTaper()
                {
                    width.text = $"Size · {owner.widthTaper}";
                    opacity.text = $"Opacity · {owner.opacityTaper}";
                    width.EnableInClassList("primary", owner.widthTaper != Taper.Fixed);
                    opacity.EnableInClassList("primary", owner.opacityTaper != Taper.Fixed);
                }

                foreach (PaintTool tool in System.Enum.GetValues(typeof(PaintTool)))
                    Control(modes, tool.ToString(), () => SelectTool(tool));
                SelectTool(owner.paintTool);
                PaintTool previousTool = PaintTool.Brush;
                bool previousNudge = false;
                toggleSelection = () =>
                {
                    if (pickerOpen || page != null || !Ready || posePending || recordArmed) return;
                    if (owner.paintTool == PaintTool.Move && multiMove)
                    {
                        ClearSelection();
                        multiMove = sweepMode = false;
                        nudgeStroke = previousNudge;
                        SelectTool(previousTool);
                        Notice($"Back to {brush.text}");
                        return;
                    }
                    previousTool = owner.paintTool;
                    previousNudge = nudgeStroke;
                    multiMove = true;
                    nudgeStroke = false;
                    SelectTool(PaintTool.Move);
                    Notice("Tap strokes to select. Drag to move. Hold panel trigger to copy.");
                };

                void SetColourMode(bool local)
                {
                    bool erase = owner.paintTool == PaintTool.Erase;
                    if (erase) eraseLocal = local;
                    else recolourLocal = local;
                    full.EnableInClassList("primary", !local);
                    localColour.EnableInClassList("primary", local);
                    caption.text = erase
                        ? local ? "Erase locally / Panel trigger restores opacity" : "Tap to delete a stroke"
                        : local ? "Sweep to mix colour with pressure" : "Tap to recolour a stroke";
                }

                void SetMovement(bool local, bool multiple = false, bool sweeping = false)
                {
                    nudgeStroke = local;
                    multiMove = multiple;
                    ShowSelectionActions(multiple);
                    if (!multiple) ClearSelection();
                    clearSelection.style.display = multiple ? DisplayStyle.Flex : DisplayStyle.None;
                    sweepMode = sweeping;
                    sweep.EnableInClassList("primary", sweeping);
                    multi.EnableInClassList("primary", multiple && !sweeping);
                    whole.EnableInClassList("primary", !local && !multiple);
                    nudge.EnableInClassList("primary", local);
                    caption.text = sweeping ? "Panel trigger subtracts" :
                        multiple ? "Drag / Panel trigger copies" :
                        "Drag stroke / Hold panel trigger to copy";
                    if (local) UpdateNudgeCaption();
                    SetWidth(owner.brushWidth);
                }

                void SelectTool(PaintTool tool)
                {
                    if (Posing) ToggleKeys();
                    owner.paintTool = tool;
                    for (int i = 0; i < modes.childCount; i++)
                        modes[i].EnableInClassList("primary", (PaintTool)i == tool);
                    bool stroke = owner.TargetsStroke;
                    shapes.style.display = opacityFill.parent.style.display =
                        width.style.display = opacity.style.display = fade.style.display = stroke ? DisplayStyle.None : DisplayStyle.Flex;
                    caption.style.display = stroke ? DisplayStyle.Flex : DisplayStyle.None;
                    caption.text = tool == PaintTool.Thickness ? "Drag to thicken / Panel trigger to thin" :
                        "Tap a stroke on the selected layer";
                    movement.style.display = tool == PaintTool.Move ? DisplayStyle.Flex : DisplayStyle.None;
                    if (tool == PaintTool.Move) SetMovement(nudgeStroke, multiMove, sweepMode);
                    else ShowSelectionActions(false);
                    colourModes.style.display = tool == PaintTool.Recolour || tool == PaintTool.Erase ? DisplayStyle.Flex : DisplayStyle.None;
                    if (tool == PaintTool.Recolour) SetColourMode(recolourLocal);
                    if (tool == PaintTool.Erase) SetColourMode(eraseLocal);
                    SetWidth(owner.brushWidth);
                }
            }
        }
    }
}
