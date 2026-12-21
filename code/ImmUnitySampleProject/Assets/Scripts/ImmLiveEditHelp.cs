using UnityEngine;
using UnityEngine.UIElements;

namespace ImmPlayer
{
    public sealed partial class ImmLiveEditPanel
    {
        private bool checkedGuideStartup;

        private sealed partial class TimelinePanel
        {
            private const string GuideStartupKey = "Imm.Editor.ControllerGuideOnStartup";
            private const string TouchPreviewKey = "Imm.Editor.EraseTouchPreview";
            private UIDocument guide;
            private ImmWorkspacePointer.Surface guideControls;
            private VisualElement guideContent;
            private Label guideTitle;
            private Button guideShortcut;
            private (PaintTool tool, bool left, bool posing, bool target, bool selected, bool layers,
                bool recording, bool duplicate, bool multiple, bool all, bool opacity,
                AutoTarget auto, BlendMode blend, bool touchPreview)? guideContext;

            private VisualElement settingsBody;

            private void BuildSettingsPage()
            {
                settingsBody = Element(panel, "settings-page");
                settingsBody.style.display = DisplayStyle.None;
                var hands = Element(settingsBody, "bar");
                hands.Add(new Label("Drawing hand"));
                Button left = null, right = null;
                void RefreshHands()
                {
                    left.EnableInClassList("primary", owner.leftHanded);
                    right.EnableInClassList("primary", !owner.leftHanded);
                }
                void SelectHand(bool useLeft)
                {
                    if (owner.leftHanded == useLeft) return;
                    owner.leftHanded = useLeft;
                    pointer.SetToolHand(owner.ToolHand);
                    UnityEngine.PlayerPrefs.SetInt(LeftHandKey, useLeft ? 1 : 0);
                    RefreshHands();
                }
                left = Control(hands, "Left", () => SelectHand(true));
                right = Control(hands, "Right", () => SelectHand(false));
                RefreshHands();
                Button counts = null;
                counts = Control(hands, "Paint layer counts", () =>
                {
                    showCosts = !showCosts;
                    UnityEngine.PlayerPrefs.SetInt(CostKey, showCosts ? 1 : 0);
                    counts.EnableInClassList("primary", showCosts);
                    costHeader.style.display = showCosts ? DisplayStyle.Flex : DisplayStyle.None;
                    if (showCosts)
                        nameWidth = System.Math.Min(nameWidth, (int)TimelineSize.x - 320 - CostWidth);
                    zoomBar.style.width = nameWidth + CostColumn;
                    nextCostSample = 0;
                    list.RefreshItems();
                });
                counts.EnableInClassList("primary", showCosts);
                counts.tooltip = "Show draw calls, strokes and triangles beside paint layer names";
                var options = Element(settingsBody, "bar");
                Button haptics = null;
                haptics = Control(options, "Button vibration", () =>
                {
                    pointer.Haptics = !pointer.Haptics;
                    UnityEngine.PlayerPrefs.SetInt(HapticsKey, pointer.Haptics ? 1 : 0);
                    haptics.EnableInClassList("primary", pointer.Haptics);
                });
                haptics.EnableInClassList("primary", pointer.Haptics);
                bool onStartup = UnityEngine.PlayerPrefs.GetInt(GimbalStartupKey, 0) != 0;
                Button startup = null;
                startup = Control(options, "Gimbal on startup", () =>
                {
                    onStartup = !onStartup;
                    UnityEngine.PlayerPrefs.SetInt(GimbalStartupKey, onStartup ? 1 : 0);
                    startup.EnableInClassList("primary", onStartup);
                });
                startup.EnableInClassList("primary", onStartup);
                Control(options, "Reset panels", ResetPanels);
                var guides = Element(settingsBody, "bar");
                bool showGuide = PlayerPrefs.GetInt(GuideStartupKey, 1) != 0;
                Button startupGuide = null;
                startupGuide = Control(guides, "Controller guide on startup", () =>
                {
                    showGuide = !showGuide;
                    PlayerPrefs.SetInt(GuideStartupKey, showGuide ? 1 : 0);
                    startupGuide.EnableInClassList("primary", showGuide);
                });
                startupGuide.EnableInClassList("primary", showGuide);
                pointer.PreviewErase = PlayerPrefs.GetInt(TouchPreviewKey, 0) != 0 ? PreviewErase : null;
                Button previewErase = null;
                previewErase = Control(guides, "Erase touch preview", () =>
                {
                    bool enabled = pointer.PreviewErase == null;
                    pointer.PreviewErase = enabled ? PreviewErase : null;
                    PlayerPrefs.SetInt(TouchPreviewKey, enabled ? 1 : 0);
                    previewErase.EnableInClassList("primary", enabled);
                });
                previewErase.EnableInClassList("primary", pointer.PreviewErase != null);
                previewErase.tooltip = "Touch the drawing hand's erase button to highlight its target";

                var sound = Element(settingsBody, "bar");
                sound.Add(new Label("UI sound"));
                float volume = owner.uiAudio.volume;
                VisualElement fill = null;
                Label level = null;
                BrushSlider(sound, SetVolume, out fill, out level, commit =>
                {
                    if (!commit) { SetVolume(volume); return; }
                    volume = owner.uiAudio.volume;
                    PlayerPrefs.SetFloat(UiVolumeKey, volume);
                    owner.PlayUiSound(false);
                });
                SetVolume(volume);

                void SetVolume(float value)
                {
                    owner.uiAudio.volume = value;
                    fill.style.width = Length.Percent(value * 100);
                    level.text = $"{value:P0}";
                }
            }

            private void ToggleHelp()
            {
                owner.checkedGuideStartup = true;
                if (guide != null) { CloseGuide(); return; }
                if (owner.view == null || pointer == null) return;
                var head = owner.view.transform;
                var size = new Vector2(1040, 600);
                guide = CreateSurface("Controller guide", size);
                guide.transform.localScale = Vector3.one * 0.14f;
                guide.transform.SetPositionAndRotation(head.position + head.forward * 1.45f, head.rotation);
                var board = Element(guide.rootVisualElement, "workspace");
                board.style.width = size.x;
                board.style.height = size.y;
                var top = Element(board, "bar");
                guideTitle = new Label();
                guideTitle.AddToClassList("title");
                top.Add(guideTitle);
                // Only the two actions intercept the pointer. The mapping itself
                // stays visible while painting and when hiding the workspace.
                var actions = Element(top, "bar");
                Control(actions, "Reset panels", ResetPanels);
                Control(actions, "Done", CloseGuide, dismiss: true);
                guideControls = pointer.Register(guide.transform, actions);
                guideContent = new VisualElement();
                guideContent.style.flexGrow = 1;
                board.Add(guideContent);
                guideShortcut?.EnableInClassList("primary", true);
                RefreshGuide();
            }

            private void CloseGuide()
            {
                if (guide == null) return;
                pointer.Unregister(guideControls);
                guide.gameObject.SetActive(false);
                UnityEngine.Object.Destroy(guide.gameObject);
                guide = null;
                guideControls = null;
                guideContent = null;
                guideTitle = null;
                guideContext = null;
                guideShortcut?.EnableInClassList("primary", false);
            }

            internal void UpdateGuide(bool visible)
            {
                if (visible && layoutRestored && !owner.checkedGuideStartup)
                {
                    owner.checkedGuideStartup = true;
                    if (PlayerPrefs.GetInt(GuideStartupKey, 1) != 0) ToggleHelp();
                }
                if (guide == null) return;
                guide.rootVisualElement.style.display = visible ? DisplayStyle.Flex : DisplayStyle.None;
                if (visible) RefreshGuide();
            }

            private void RefreshGuide()
            {
                bool left = owner.leftHanded;
                bool posing = transformLayer >= 0 && transformLayer == owner.selected && !SelectionTargetActive;
                var context = (owner.paintTool, left, posing, SelectionTargetActive, selectedCount > 0, layersOnly,
                    recordArmed, animateDuplicates, selectedDrawings.Count > 1, allFrames,
                    editingKeys && channel == KeyChannel.Opacity, autoTransform, colourMode, pointer.PreviewErase != null);
                if (guideContext.HasValue && guideContext.Value == context) return;
                guideContext = context;
                guideContent.Clear();
                var hands = Element(guideContent, "guide-hands");
                var tool = Column(left ? "LEFT   /   DRAWING" : "RIGHT   /   DRAWING");
                var (action, modifier) = owner.paintTool switch
                {
                    PaintTool.Brush => ("Paint with pressure", "Draw a straight line"),
                    PaintTool.Line => ("Draw a straight line", "Snap line to an axis"),
                    PaintTool.Selection => ("Select strokes", "Firm pull adds / Full pull subtracts"),
                    PaintTool.Grab => ("Pull points inside the sphere at trigger-down", "Stick ↑ ↓ changes inner radius"),
                    PaintTool.Recolour => ($"Colorize · {colourMode}", "Panel trigger + stick ↑ ↓ changes inner radius"),
                    PaintTool.Erase => ("Sweep to erase stroke points", null),
                    PaintTool.Thickness => ("Sweep or hold to thicken", "Sweep or hold to thin"),
                    PaintTool.Nudge => ("Push points in the direction of your sweep", null),
                    PaintTool.Optimize => ("Sweep to simplify strokes at the chosen threshold", null),
                    _ => ("Paint with pressure", null)
                };
                string activeTool = ToolName(owner.paintTool);
                guideTitle.text = $"CONTROLLER GUIDE    /    {activeTool}";
                Row(tool, "Trigger", action);
                Row(tool, left ? "X" : "A", selectedCount > 0 ? "Delete selected strokes" :
                    pointer.PreviewErase != null ? "Touch to preview · press to erase" : "Erase stroke near tip");
                Row(tool, left ? "Y" : "B", "Pick colour from paint or a 2D picture");
                if (posing || SelectionTargetActive)
                {
                    Row(tool, "Stick click", "Show / hide gimbal");
                    Row(tool, "Grip", posing ? "Move layer / constrain on handle" :
                        transformLayer >= 0 ? "On selection moves strokes / away moves layer" :
                        "On selection moves strokes / away moves view");
                    Row(tool, "On handle", "Trigger moves pivot / snaps ring drag");
                }
                else if (owner.paintTool == PaintTool.Line)
                    Row(tool, "Grip", "Move the origin while drawing a line");
                else Row(tool, "Grip", autoTransform switch
                {
                    AutoTarget.Layer => "Target layer under hand",
                    AutoTarget.Group => "Target parent group under hand",
                    _ => "Transform active layer or view"
                });
                Row(tool, "Stick ↑ ↓", posing ? "Brush size / grip to scale layer" : "Brush size");
                Row(tool, "Stick ← →", "Undo / Redo or Transform again");
                if (!posing && !SelectionTargetActive)
                {
                    if (!layersOnly) Row(tool, "Timeline key", "Trigger selects / grip moves");
                    Row(tool, "Stick over UI", "Adjust FPS, colour or scroll");
                }

                var support = Column(left ? "RIGHT   /   PANEL" : "LEFT   /   PANEL");
                Row(support, left ? "B" : "Y", "Hide / show panel");
                Row(support, left ? "A" : "X", "Selection / previous tool");
                if (!layersOnly)
                {
                    Row(support, "Click stick", "Play / pause");
                    Row(support, "Stick ← →", "Step a frame / hold to repeat");
                    Row(support, "Stick ↑ ↓", "Blank / hold · keep tilted to repeat");
                    Row(support, "Trigger + ↑ ↓", "Duplicate / remove");
                    Row(support, "Trigger + ← →", "Rewind / fast forward");
                }
                if (posing) Row(support, "Both grips", "Scale and rotate layer");
                else if (modifier == null) Row(support, "Grip", "Move and rotate the view");
                else Row(support, "Hold trigger", modifier);
                if (!layersOnly)
                {
                    Row(support, "Trigger + tap", "Add or remove a key");
                    Row(support, "Trigger + grip", "Duplicate selected keys");
                }
                Row(tool, "Grip panel", "Move panel · release to pin");
                Row(tool, "Grip page title", "Detach that page · × returns it");
                Row(support, "Touch panel", "Tap or drag with either hand");
                Row(support, "Menu button", "Show / hide controller guide");

                var nav = new Label(layersOnly
                    ? "Layers only · Open Timeline to animate."
                    : recordArmed
                    ? "REC · Drag opacity or grip a transform target. Pause for one key or play for a continuous take."
                    : owner.paintTool == PaintTool.Selection && !posing
                    ? animateDuplicates && selectedDrawings.Count > 1 ? "ALT grip copies on each selected drawing. Select a single drawing to add a pose."
                        : animateDuplicates ? "ALT grip adds a pose. Push the tool stick right to repeat on another frame."
                        : allFrames ? "All frames is on. Brush edits affect selected strokes across the animation."
                        : "Enable All frames to select across drawings, or hold the trigger while stepping."
                    : posing ? "Rec beside Play arms grip recording. Turn off the four arrows to navigate the scene." :
                    editingKeys && channel == KeyChannel.Opacity ? "Press Rec beside Play, then drag Opacity to record a fade." :
                    "Grip selection to move · Hold panel trigger to copy · Grip empty space to navigate");
                nav.AddToClassList("guide-nav");
                guideContent.Add(nav);

                VisualElement Column(string heading)
                {
                    var column = Element(hands, "guide-column");
                    var label = new Label(heading);
                    label.AddToClassList("guide-heading");
                    column.Add(label);
                    return column;
                }

                void Row(VisualElement column, string input, string description)
                {
                    var row = Element(column, "guide-row");
                    var key = new Label(input);
                    key.AddToClassList("guide-key");
                    row.Add(key);
                    var action = new Label(description);
                    action.style.whiteSpace = WhiteSpace.Normal;
                    action.style.flexShrink = 1;
                    row.Add(action);
                }
            }
        }
    }
}
