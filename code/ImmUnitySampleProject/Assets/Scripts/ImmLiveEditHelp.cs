using UnityEngine.UIElements;

namespace ImmPlayer
{
    public sealed partial class ImmLiveEditPanel
    {
        private sealed partial class TimelinePanel
        {
            private bool helpOpen;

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
            }

            private void ToggleHelp()
            {
                if (helpOpen) { ClosePage(); return; }
                if (!BeginPage()) return;
                helpOpen = true;
                pinButton.style.display = DisplayStyle.None;
                if (pointer.Pinned)
                {
                    beforeHelp = new UnityEngine.Pose(surface.transform.position, surface.transform.rotation);
                    pointer.SetPinned(false);
                }
                var top = Element(page, "bar");
                var title = new Label("CONTROLLER GUIDE");
                title.AddToClassList("title");
                top.Add(title);
                Control(top, "Reset panels", ResetPanels);
                Control(top, "Done", ClosePage);
                var hands = Element(page, "guide-hands");
                bool left = owner.leftHanded;
                var tool = Column(left ? "LEFT   /   DRAWING" : "RIGHT   /   DRAWING");
                bool posing = transformLayer >= 0 && transformLayer == owner.selected && !SelectionTargetActive;
                var (action, modifier) = owner.paintTool switch
                {
                    PaintTool.Brush => ("Paint with pressure", "Draw a straight line"),
                    PaintTool.Line => ("Draw a straight line", "Snap line to an axis"),
                    PaintTool.Selection => ("Select strokes", "Firm pull adds / Full pull subtracts"),
                    PaintTool.Grab => ("Pull points inside the sphere at trigger-down", "Stick ↑ ↓ changes inner radius"),
                    PaintTool.Recolour => ($"Colorize · {colourMode} · {Strength(owner.paintTool):P0}", "Panel trigger + stick ↑ ↓ changes inner radius"),
                    PaintTool.Erase => ("Sweep to erase stroke points", null),
                    PaintTool.Thickness => ("Sweep or hold to thicken", "Sweep or hold to thin"),
                    PaintTool.Nudge => ("Push points in the direction of your sweep", null),
                    PaintTool.Optimize => ("Sweep to simplify strokes at the chosen threshold", null),
                    _ => ("Paint with pressure", null)
                };
                string activeTool = ToolName(owner.paintTool);
                title.text = $"CONTROLLER GUIDE    /    {activeTool}";
                Row(tool, "Trigger", action);
                Row(tool, left ? "X" : "A", selectedCount > 0 ? "Delete selected strokes" : "Erase stroke near tip");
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
                Row(support, "Menu button", "Open this guide · Reset panels");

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
                page.Add(nav);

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
