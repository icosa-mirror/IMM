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
            private VisualElement opacityRamp;
            private Texture2D opacityChecks, opacityGradient;
            private const float MinBrush = 0.001f;
            private float MaxBrush => owner.paintTool is PaintTool.Selection or PaintTool.Thickness or PaintTool.Grab
                ? 1f : 0.1f;

            private void UpdateToolStick(Vector2 axis, bool available, bool inStroke)
            {
                bool painting = inStroke && owner.paintTool is PaintTool.Brush or PaintTool.Line;
                // Require a return to centre after scrolling, navigation or history.
                if ((!available && !painting) || page != null) { toolGesture = StickGesture.Consumed; return; }
                if (axis.sqrMagnitude < 0.2f * 0.2f) toolGesture = StickGesture.Idle;
                if (toolGesture == StickGesture.Consumed) return;
                if (toolGesture == StickGesture.Idle)
                {
                    if (Mathf.Abs(axis.x) > Mathf.Abs(axis.y))
                    {
                        if (painting) return;
                        if (Mathf.Abs(axis.x) < 0.7f) return;
                        toolGesture = StickGesture.Consumed;
                        if (Ready && axis.x > 0 && CanRepeatTransform()) RepeatTransform();
                        else if (Ready) owner.Run(() => owner.ReplayTimelineHistory(axis.x < 0));
                        return;
                    }
                    if (poseLayer >= 0 || Mathf.Abs(axis.y) < 0.35f) return;
                    toolGesture = StickGesture.Size;
                }
                float rate = Mathf.Sign(axis.y) * Mathf.InverseLerp(0.25f, 1, Mathf.Abs(axis.y));
                if (rate == 0) return;
                float step = rate * Mathf.Min(Time.unscaledDeltaTime, 0.1f);
                if ((owner.paintTool == PaintTool.Grab || owner.paintTool == PaintTool.Recolour) && pointer.Alternate)
                {
                    if (owner.paintTool == PaintTool.Grab) grabCore = Mathf.Clamp01(grabCore + step);
                    else colourCore = Mathf.Clamp01(colourCore + step);
                    UpdateCoreCaption();
                    return;
                }
                SetWidth(owner.brushWidth * Mathf.Exp(step * 2));
            }

            private Label toolCaption;
            private float InnerRadius => owner.paintTool == PaintTool.Grab ? grabCore :
                owner.paintTool == PaintTool.Recolour ? colourCore : 0;
            private void UpdateCoreCaption() =>
                toolCaption.text = $"Inner radius {InnerRadius:P0}";

            private void SetWidth(float width)
            {
                owner.brushWidth = Mathf.Clamp(width, MinBrush, MaxBrush);
                sizeFill.style.width = Length.Percent(100 * Mathf.Log(owner.brushWidth / MinBrush) /
                    Mathf.Log(MaxBrush / MinBrush));
                sizeLabel.text = $"{owner.brushWidth * 1000:0.#} mm";
                string label = showingAltLine ? "Line (ALT)" : ToolName(owner.paintTool);
                brush.tooltip = $"{label}  {owner.brushWidth * 1000:0.#} mm";
                if (activeTab != WorkspaceTab.Timeline) RefreshHeading();
            }

            private void SetToolAmount(float value)
            {
                if (UsesPointSweep(owner.paintTool)) strengths[owner.paintTool] = value;
                else if (!owner.TargetsStroke) owner.brushOpacity = Mathf.Clamp(value, 0.01f, 1);
                RefreshToolAmount();
            }

            private void RefreshToolAmount()
            {
                var tool = owner.paintTool;
                float value = UsesPointSweep(tool) ? Strength(tool) : owner.brushOpacity;
                string label = tool == PaintTool.Optimize ? "Threshold" : UsesPointSweep(tool) ? "Strength" : "Opacity";
                opacityFill.parent.tooltip = label;
                opacityFill.style.left = Length.Percent(value * 100);
                opacityLabel.text = $"{label} {value:P0}";
                TintToolAmount();
            }

            private void TintToolAmount()
            {
                var color = owner.brushColor;
                opacityRamp.style.unityBackgroundImageTintColor =
                    owner.paintTool is PaintTool.Brush or PaintTool.Line or PaintTool.Recolour
                        ? new Color(color.r, color.g, color.b) : Color.white;
            }

            private void BuildOpacityPreview()
            {
                var track = opacityFill.parent;
                track.tooltip = "Stroke opacity";
                opacityChecks = GradientTexture(32, 6);
                opacityChecks.filterMode = FilterMode.Point;
                var dark = new Color(0.32f, 0.32f, 0.32f);
                for (int y = 0; y < opacityChecks.height; y++)
                    for (int x = 0; x < opacityChecks.width; x++)
                        opacityChecks.SetPixel(x, y, ((x + y) & 1) == 0 ? Color.gray : dark);
                opacityChecks.Apply(false, true);
                track.style.backgroundImage = opacityChecks;

                // Tint the transparent-to-opaque ramp without rebuilding it while picking a colour.
                opacityGradient = GradientTexture(128, 1);
                for (int x = 0; x < opacityGradient.width; x++)
                    opacityGradient.SetPixel(x, 0, new Color(1, 1, 1, x / (float)(opacityGradient.width - 1)));
                opacityGradient.Apply(false, true);
                opacityRamp = new VisualElement { pickingMode = PickingMode.Ignore };
                opacityRamp.style.position = Position.Absolute;
                opacityRamp.style.top = opacityRamp.style.bottom = opacityRamp.style.left = opacityRamp.style.right = 0;
                opacityRamp.style.backgroundImage = opacityGradient;
                track.Insert(0, opacityRamp);
                opacityFill.AddToClassList("opacity-thumb");
                opacityFill.style.backgroundColor = Color.white;
                opacityLabel.AddToClassList("opacity-value");
                opacityLabel.style.flexGrow = 0;
                track.style.justifyContent = Justify.Center;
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
                if (ColourVisible) RefreshPicker();
                colorButton.style.backgroundColor = color;
                TintToolAmount();
                var contrast = color.grayscale > 0.52f ? Color.black : Color.white;
                colorButton.style.color = contrast;
                if (colorButton.Q<Image>() is Image drop) drop.tintColor = contrast;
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

            private System.Action toggleSelection, refreshTool;
            private bool showingAltLine;

            private bool UsingAltLine => owner.paintTool == PaintTool.Brush &&
                (ink.Count > 0 || pass != null ? straight : pointer?.Alternate == true);

            private static string ToolName(PaintTool tool) =>
                tool == PaintTool.Brush ? "Paint" : tool == PaintTool.Recolour ? "Colorize" : tool.ToString();

            private static void DrawBrushChoice(MeshGenerationContext context, BrushSectionType shape,
                bool capped, Vector2[] section, int sides)
            {
                var button = context.visualElement;
                var rect = button.contentRect;
                if (rect.width < 48 || rect.height < 22) return;
                var pen = context.painter2D;
                var ink = button.ClassListContains("primary") ? new Color32(11, 33, 38, 255) :
                    new Color32(223, 233, 237, 255);
                var centre = new Vector2(rect.xMin + 10, rect.center.y);
                var u = new Vector2(7, -5);
                var v = new Vector2(5, 7);
                Vector2 Project(Vector2 point) => centre + point.x * u + point.y * v;
                pen.strokeColor = pen.fillColor = ink;
                pen.BeginPath();
                pen.MoveTo(Project(section[0]));
                for (int i = 1; i < sides; i++) pen.LineTo(Project(section[i]));
                if (shape == BrushSectionType.Segment)
                {
                    pen.lineWidth = 2.5f;
                    pen.Stroke();
                }
                else
                {
                    pen.ClosePath();
                    pen.Fill();
                }

                // A side view distinguishes rounded ends from a flat cut.
                pen.lineWidth = shape == BrushSectionType.Segment ? 6 : 11;
                pen.lineCap = capped ? LineCap.Round : LineCap.Butt;
                var a = new Vector2(rect.xMin + 30, centre.y + 5);
                var b = new Vector2(rect.xMax - 6, centre.y - 5);
                pen.BeginPath();
                pen.MoveTo(a);
                pen.BezierCurveTo(a + Vector2.right * 14, b - Vector2.right * 14, b);
                pen.Stroke();
            }

            private void BuildBrushBar()
            {
                brushBar = Element(panel, "paint-tools");
                brushBar.style.flexShrink = 0;
                brushBar.style.display = DisplayStyle.None;
                brushBar.style.flexGrow = 1;
                brush = Shortcut(header, "Tools", "pen", () => ShowTab(WorkspaceTab.Tools));
                colorButton = Shortcut(header, "Colour", "drop", () => ShowTab(WorkspaceTab.Colour));

                var modes = Element(brushBar, "bar");
                var tools = Element(brushBar, "bar");
                var shapes = Element(brushBar, "bar");
                var caption = toolCaption = new Label();
                var selectionActions = new VisualElement();
                brushBar.Add(selectionActions);
                var selectionRow = Element(selectionActions, "bar");
                selectionCountLabel = new Label();
                selectionCountLabel.AddToClassList("title");
                selectionRow.Add(selectionCountLabel);
                Control(selectionRow, "Select all", SelectAllStrokes);
                clearSelection = Control(selectionRow, "Deselect all", ClearSelection);
                subdivideSelection = Control(selectionRow, "Subdivide", SubdivideSelected);
                var scope = Element(selectionActions, "bar");
                Button scopeButton = null, frameScope = null;
                scopeButton = Control(scope, "All visible unlocked layers", () =>
                {
                    allLayers = !allLayers;
                    scopeButton.EnableInClassList("primary", allLayers);
                });
                scopeButton.EnableInClassList("primary", allLayers);
                scopeButton.tooltip = "Include all visible unlocked paint layers";
                frameScope = Control(scope, "All frames", () =>
                {
                    allFrames = !allFrames;
                    frameScope.EnableInClassList("primary", allFrames);
                });
                frameScope.tooltip = "Select across every drawing in the chosen layers";
                var transfer = Element(selectionActions, "bar");
                moveToLayer = Control(transfer, "Move to new layer", () => TransferSelectionToLayer(true));
                copyToLayer = Control(transfer, "Copy to new layer", () => TransferSelectionToLayer(false));
                foreach (var button in new[] { scopeButton, frameScope, moveToLayer, copyToLayer })
                {
                    button.style.flexBasis = 0;
                    button.style.flexGrow = 1;
                }
                var clipboard = Element(selectionActions, "bar");
                copySelection = Control(clipboard, "Copy", CopySelection);
                pasteSelection = Control(clipboard, "Paste", PasteSelection);
                pasteSelection.SetEnabled(false);
                repeatCopy = Control(clipboard, "Transform again", RepeatCopy);
                deleteSelection = Control(clipboard, "Delete selection", DeleteSelectedStrokes);
                ClearSelection();
                var colourModes = new VisualElement();
                brushBar.Add(colourModes);
                var choices = (BlendMode[])System.Enum.GetValues(typeof(BlendMode));
                var blendButtons = new Button[choices.Length];
                VisualElement row = null;
                foreach (var mode in choices)
                {
                    if ((int)mode % 4 == 0)
                    {
                        row = Element(colourModes, "bar");
                        row.AddToClassList("brush-options");
                        row.style.height = 48;
                    }
                    var text = mode switch
                    {
                        BlendMode.Normal => "Normal RGB",
                        BlendMode.Colour => "Colour HS",
                        BlendMode.Luminosity => "Luminosity V",
                        _ => mode.ToString()
                    };
                    var button = Control(row, text, () => SetColourMode(mode));
                    button.style.height = 42;
                    button.style.width = Length.Percent(24);
                    blendButtons[(int)mode] = button;
                }
                modes.AddToClassList("brush-options");
                shapes.AddToClassList("brush-options");
                void Choose(BrushSectionType shape, bool capped)
                {
                    owner.brushShape = shape;
                    owner.roundedEnds = capped;
                    foreach (var button in shapes.Children())
                    {
                        button.EnableInClassList("primary", button.name == $"{shape}-{capped}");
                        button.MarkDirtyRepaint();
                    }
                }
                void Shape(string label, BrushSectionType shape, bool capped = false)
                {
                    var button = Control(shapes, "", () => Choose(shape, capped));
                    button.name = $"{shape}-{capped}";
                    button.tooltip = label;
                    button.style.width = 76;
                    button.style.flexGrow = 1;
                    var section = new Vector2[7];
                    int sides = ImmStrokePreview.FillSection(shape, section);
                    button.generateVisualContent += context => DrawBrushChoice(context, shape, capped, section, sides);
                }
                Shape("Capped cylinder", BrushSectionType.Circle, true);
                Shape("Capped ellipse", BrushSectionType.Ellipse, true);
                Shape("Rounded ribbon", BrushSectionType.Segment, true);
                Shape("Cylinder", BrushSectionType.Circle);
                Shape("Ellipse", BrushSectionType.Ellipse);
                Shape("Ribbon", BrushSectionType.Segment);
                Shape("Cube", BrushSectionType.Square);
                Choose(owner.brushShape, owner.roundedEnds);
                BrushSlider(tools, t => SetWidth(MinBrush * Mathf.Pow(MaxBrush / MinBrush, t)),
                    out sizeFill, out sizeLabel);
                BrushSlider(tools, SetToolAmount, out opacityFill, out opacityLabel);
                BuildOpacityPreview();
                var optimize = Element(brushBar, "bar");
                Control(optimize, "Optimize current layer", () => OptimizeLayers(false));
                Control(optimize, "Optimize all layers", () => OptimizeLayers(true));
                BuildAnimatedDuration(brushBar);
                var guides = new VisualElement();
                guides.AddToClassList("bar");
                floorGridShortcut = AddFloorGridButton(guides);
                Button gridGuide = null;
                gridGuide = Control(guides, "Brush grid", () =>
                {
                    if (brushGrid == null) brushGrid = new ImmBrushGrid(owner.view);
                    else { brushGrid.Dispose(); brushGrid = null; }
                    gridGuide.EnableInClassList("primary", brushGrid != null);
                });
                AddWireframeTool(guides);
                guideShortcut = Control(guides, "Controllers", ToggleHelp);
                guideShortcut.tooltip = "Controller guide";
                var options = Element(brushBar, "bar");
                var colors = Element(brushBar, "bar");
                BuildSwatches(colors, quickSwatches);
                RefreshSwatches();
                SetInk(owner.brushColor);
                caption.style.unityTextAlign = TextAnchor.MiddleCenter;
                caption.style.height = 44;
                brushBar.Add(caption);
                brushBar.Add(new VisualElement { style = { flexGrow = 1 } });
                brushBar.Add(guides);
                Button width = null, opacity = null, fade = null;
                fade = Control(options, "View fade", () =>
                {
                    owner.viewFade = !owner.viewFade;
                    fade.EnableInClassList("primary", owner.viewFade);
                });
                fade.EnableInClassList("primary", owner.viewFade);
                width = Control(options, "", () =>
                {
                    owner.widthTaper = Next(owner.widthTaper);
                    RefreshTaper();
                });
                opacity = Control(options, "", () =>
                {
                    owner.opacityTaper = Next(owner.opacityTaper);
                    RefreshTaper();
                });
                Button density = null;
                density = Control(options, "Density 1×", () =>
                {
                    pointDensity = pointDensity == 4 ? 1 : pointDensity * 2;
                    density.text = $"Density {pointDensity}×";
                    density.EnableInClassList("primary", pointDensity > 1);
                });
                density.tooltip = "Add editable points along new strokes";
                foreach (var button in new[] { fade, width, opacity, density })
                {
                    button.style.flexBasis = 0;
                    button.style.flexGrow = 1;
                }
                RefreshTaper();

                Taper Next(Taper mode) => mode == Taper.Fixed ? Taper.Pressure :
                    mode == Taper.Pressure ? Taper.Auto : mode == Taper.Auto ? Taper.Both : Taper.Fixed;

                void RefreshTaper()
                {
                    string Label(Taper mode) => mode == Taper.Both ? "Press + Auto" : mode.ToString();
                    width.text = $"Size · {Label(owner.widthTaper)}";
                    opacity.text = $"Opacity · {Label(owner.opacityTaper)}";
                    width.EnableInClassList("primary", owner.widthTaper != Taper.Fixed);
                    opacity.EnableInClassList("primary", owner.opacityTaper != Taper.Fixed);
                }

                foreach (PaintTool tool in System.Enum.GetValues(typeof(PaintTool)))
                    Control(modes, ToolName(tool), () => SelectTool(tool)).style.flexGrow = 1;
                PaintTool previousTool = PaintTool.Brush;
                refreshTool = RefreshTool;
                SelectTool(owner.paintTool);
                toggleSelection = () =>
                {
                    if (page != null || !Ready || posePending || recordingPose || opacityLayer >= 0) return;
                    SelectTool(owner.paintTool == PaintTool.Selection ? previousTool : PaintTool.Selection);
                    Notice(brush.tooltip);
                };

                void SetColourMode(BlendMode mode)
                {
                    colourMode = mode;
                    foreach (var choice in choices)
                        blendButtons[(int)choice].EnableInClassList("primary", choice == mode);
                    UpdateCoreCaption();
                }

                void SelectTool(PaintTool tool)
                {
                    if (tool == PaintTool.Selection && owner.paintTool != tool) previousTool = owner.paintTool;
                    owner.paintTool = tool;
                    RefreshTool();
                }

                void RefreshTool()
                {
                    // ALT borrows the straight gesture but keeps Paint's width and opacity.
                    // Keep the selected tool unchanged for snap and previous-tool routing.
                    showingAltLine = UsingAltLine;
                    var tool = showingAltLine ? PaintTool.Line : owner.paintTool;
                    for (int i = 0; i < modes.childCount; i++)
                        modes[i].EnableInClassList("primary", (PaintTool)i == tool);
                    durationRow.style.display = tool == PaintTool.Brush ? DisplayStyle.Flex : DisplayStyle.None;
                    width.style.display = opacity.style.display = durationRow.style.display;
                    optimize.style.display = tool == PaintTool.Optimize ? DisplayStyle.Flex : DisplayStyle.None;
                    bool stroke = owner.TargetsStroke;
                    shapes.style.display = options.style.display = stroke ? DisplayStyle.None : DisplayStyle.Flex;
                    caption.style.display = tool is PaintTool.Grab or PaintTool.Recolour ? DisplayStyle.Flex : DisplayStyle.None;
                    bool selecting = tool == PaintTool.Selection;
                    selectionActions.style.display = selecting ? DisplayStyle.Flex : DisplayStyle.None;
                    colors.style.display = !stroke || tool == PaintTool.Recolour ? DisplayStyle.Flex : DisplayStyle.None;
                    opacityFill.parent.style.display = selecting ? DisplayStyle.None : DisplayStyle.Flex;
                    if (!selecting) RefreshToolAmount();
                    if (tool == PaintTool.Grab) UpdateCoreCaption();
                    colourModes.style.display = tool == PaintTool.Recolour ? DisplayStyle.Flex : DisplayStyle.None;
                    if (tool == PaintTool.Recolour) SetColourMode(colourMode);
                    SetWidth(owner.brushWidth);
                }
            }
        }
    }
}
