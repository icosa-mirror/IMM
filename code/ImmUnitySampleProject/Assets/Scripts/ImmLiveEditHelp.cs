using UnityEngine;
using UnityEngine.UIElements;

namespace ImmPlayer
{
    public sealed partial class ImmLiveEditPanel
    {
        private bool checkedGuideStartup;
        private const string GuideStartupKey = "Imm.Editor.ControllerGuideOnStartup";
        private const string TouchPreviewKey = "Imm.Editor.EraseTouchPreview";
        private const string CostKey = "Imm.Editor.PaintLayerCounts";
        private const string LightKey = "Imm.Editor.LightTheme";
        private const string BufferKey = "Imm.Editor.AudioBuffer";
        private static readonly int[] AudioBuffers = { 480, 512, 960, 1024 };
        private EditorPreferences preferences;

        // Unsaved changes survive switching projects during the session.
        private sealed class EditorPreferences
        {
            internal bool Counts = PlayerPrefs.GetInt(CostKey, 0) != 0;
            internal bool Haptics = PlayerPrefs.GetInt(HapticsKey, 1) != 0;
            internal bool Gimbal = PlayerPrefs.GetInt(GimbalStartupKey, 0) != 0;
            internal bool Guide = PlayerPrefs.GetInt(GuideStartupKey, 1) != 0;
            internal bool Erase = PlayerPrefs.GetInt(TouchPreviewKey, 0) != 0;
            internal bool Light = PlayerPrefs.GetInt(LightKey, 0) != 0;
            internal float Volume = PlayerPrefs.GetFloat(UiVolumeKey, 0.5f);
            internal bool SupportsBuffer = true;
            internal readonly int StartupBuffer = PlayerPrefs.GetInt(BufferKey, 512);
            internal int Buffer;

            internal EditorPreferences()
            {
                if (System.Array.IndexOf(AudioBuffers, StartupBuffer) < 0) StartupBuffer = 512;
                Buffer = StartupBuffer;
            }

            internal void Save(bool left)
            {
                PlayerPrefs.SetInt(LeftHandKey, left ? 1 : 0);
                PlayerPrefs.SetInt(CostKey, Counts ? 1 : 0);
                PlayerPrefs.SetInt(HapticsKey, Haptics ? 1 : 0);
                PlayerPrefs.SetInt(GimbalStartupKey, Gimbal ? 1 : 0);
                PlayerPrefs.SetInt(GuideStartupKey, Guide ? 1 : 0);
                PlayerPrefs.SetInt(TouchPreviewKey, Erase ? 1 : 0);
                PlayerPrefs.SetInt(LightKey, Light ? 1 : 0);
                PlayerPrefs.SetFloat(UiVolumeKey, Volume);
                if (SupportsBuffer) PlayerPrefs.SetInt(BufferKey, Buffer);
                PlayerPrefs.Save();
            }
        }

        private sealed partial class TimelinePanel
        {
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
                var prefs = owner.preferences;
                bool pendingLeft = owner.leftHanded;
                var hands = Element(settingsBody, "bar");
                hands.Add(new Label("Drawing hand"));
                Button left = null, right = null, counts = null, haptics = null, startup = null;
                Button startupGuide = null, previewErase = null, theme = null, buffer = null;
                var restart = new Label();
                VisualElement fill = null;
                Label level = null;
                left = Control(hands, "Left", () => SelectHand(true));
                right = Control(hands, "Right", () => SelectHand(false));
                counts = Control(hands, "Paint layer counts", () => { prefs.Counts = !prefs.Counts; RefreshOptions(); });
                counts.tooltip = "Show draw calls, strokes and triangles beside paint layer names";
                var options = Element(settingsBody, "bar");
                haptics = Control(options, "Button vibration", () => { prefs.Haptics = !prefs.Haptics; RefreshOptions(); });
                startup = Control(options, "Gimbal on startup", () => { prefs.Gimbal = !prefs.Gimbal; RefreshOptions(); });
                Control(options, "Reset panels", ResetPanels);
                var guides = Element(settingsBody, "bar");
                startupGuide = Control(guides, "Controller guide on startup", () => { prefs.Guide = !prefs.Guide; RefreshOptions(); });
                previewErase = Control(guides, "Erase touch preview", () => { prefs.Erase = !prefs.Erase; RefreshOptions(); });
                previewErase.tooltip = "Touch the drawing hand's erase button to highlight its target";

                var sound = Element(settingsBody, "bar");
                sound.Add(new Label("UI sound"));


                BrushSlider(sound, SetVolume, out fill, out level, commit =>
                {
                    if (!commit) { SetVolume(prefs.Volume); return; }
                    prefs.Volume = owner.uiAudio.volume;
                    owner.PlayUiSound(false);
                });
                var appearance = Element(settingsBody, "bar");
                appearance.Add(new Label("Theme"));
                theme = Control(appearance, "", () => { prefs.Light = !prefs.Light; RefreshOptions(); });
                appearance.Add(new Label("Sound buffer"));
                buffer = Control(appearance, "", () =>
                {
                    prefs.Buffer = AudioBuffers[(System.Array.IndexOf(AudioBuffers, prefs.Buffer) + 1) % AudioBuffers.Length];
                    RefreshOptions();
                });
                buffer.SetEnabled(prefs.SupportsBuffer);
                appearance.Add(restart);

                var actions = Element(settingsBody, "bar");
                Control(actions, "Reset settings", () =>
                {
                    prefs.Counts = prefs.Gimbal = prefs.Erase = prefs.Light = false;
                    prefs.Guide = prefs.Haptics = true;
                    prefs.Volume = 0.5f;
                    prefs.Buffer = 512;
                    SelectHand(false);
                });
                var save = Control(actions, "Save", () =>
                {
                    if (owner.leftHanded != pendingLeft)
                    {
                        owner.leftHanded = pendingLeft;
                        pointer.SetToolHand(owner.ToolHand);
                        ResetFrameStick();
                    }
                    prefs.Save(owner.leftHanded);
                    Notice("Settings saved.");
                });
                save.style.marginLeft = new StyleLength(StyleKeyword.Auto);
                RefreshOptions();

                void SelectHand(bool useLeft)
                {
                    pendingLeft = useLeft;
                    RefreshOptions();
                }

                void RefreshOptions()
                {
                    left.EnableInClassList("primary", pendingLeft);
                    right.EnableInClassList("primary", !pendingLeft);
                    haptics.EnableInClassList("primary", prefs.Haptics);
                    pointer.Haptics = prefs.Haptics;
                    startup.EnableInClassList("primary", prefs.Gimbal);
                    startupGuide.EnableInClassList("primary", prefs.Guide);
                    previewErase.EnableInClassList("primary", prefs.Erase);
                    pointer.PreviewErase = prefs.Erase ? PreviewErase : null;
                    SetVolume(prefs.Volume);
                    theme.text = prefs.Light ? "Light" : "Dark";
                    buffer.text = prefs.SupportsBuffer ? $"{prefs.Buffer}" : "Unavailable";
                    restart.text = prefs.SupportsBuffer && prefs.Buffer != prefs.StartupBuffer ? "Next launch" : "";
                    panel.EnableInClassList("light", prefs.Light);
                    foreach (var window in floating.Values) window.Panel.EnableInClassList("light", prefs.Light);
                    if (guide != null) guide.rootVisualElement.Q(className: "workspace")?.EnableInClassList("light", prefs.Light);
                    counts.EnableInClassList("primary", prefs.Counts);
                    if (showCosts == prefs.Counts) return;
                    showCosts = prefs.Counts;
                    costHeader.style.display = showCosts ? DisplayStyle.Flex : DisplayStyle.None;
                    if (showCosts) nameWidth = System.Math.Min(nameWidth, (int)TimelineSize.x - 320 - CostWidth);
                    zoomBar.style.width = nameWidth + CostColumn;
                    nextCostSample = 0;
                    list.RefreshItems();
                }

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
                board.EnableInClassList("light", owner.preferences.Light);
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
                    if (owner.preferences.Guide) ToggleHelp();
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
