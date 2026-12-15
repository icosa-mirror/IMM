using UnityEngine.UIElements;

namespace ImmPlayer
{
    public sealed partial class ImmLiveEditPanel
    {
        private sealed partial class TimelinePanel
        {
            private bool helpOpen;

            private void ToggleHelp()
            {
                if (helpOpen) { ClosePage(); return; }
                if (!BeginPage()) return;
                helpOpen = true;
                var top = Element(page, "bar");
                var title = new Label("CONTROLLER GUIDE");
                title.AddToClassList("title");
                top.Add(title);
                Control(top, "Done", ClosePage);
                var hands = Element(page, "guide-hands");
                bool left = owner.leftHanded;
                var tool = Column(left ? "LEFT   /   DRAWING" : "RIGHT   /   DRAWING");
                bool posing = editingKeys && channel == KeyChannel.Transform && !layersOnly;
                var (action, modifier) = owner.paintTool switch
                {
                    PaintTool.Brush => ("Paint with pressure", "Draw a straight line"),
                    PaintTool.Line => ("Draw a straight line", "Snap line to an axis"),
                    PaintTool.Move when sweepMode => ("Sweep to add strokes", "Subtract strokes"),
                    PaintTool.Move when multiMove => ("Tap to select / drag to move", "Copy the selection"),
                    PaintTool.Move when nudgeStroke => ("Push nearby stroke points", "Stick ↑ ↓ changes inner radius"),
                    PaintTool.Move => ("Move a whole stroke", "Copy while moving"),
                    PaintTool.Recolour when recolourLocal => ("Mix colour with pressure", null),
                    PaintTool.Recolour => ("Recolour a whole stroke", null),
                    PaintTool.Erase when eraseLocal => ("Erase part of a stroke", "Restore opacity"),
                    PaintTool.Erase => ("Erase a whole stroke", null),
                    PaintTool.Thickness => ("Thicken near the tip", "Thin near the tip"),
                    _ => ("Paint with pressure", null)
                };
                bool selecting = owner.paintTool == PaintTool.Move && multiMove;
                string activeTool = selecting ? sweepMode ? "Sweep" : "Multi" :
                    owner.paintTool == PaintTool.Move && nudgeStroke ? "Nudge" : owner.paintTool.ToString();
                if (owner.paintTool == PaintTool.Recolour && recolourLocal || owner.paintTool == PaintTool.Erase && eraseLocal)
                    activeTool += " (local)";
                title.text = $"CONTROLLER GUIDE    /    {(posing ? "Layer transform" : activeTool)}";
                Row(tool, "Trigger", posing ? "Pose the selected layer" : action);
                Row(tool, left ? "X" : "A", selecting && selection.Count > 0 ? "Delete selected strokes" : "Erase stroke near tip");
                Row(tool, left ? "Y" : "B", "Pick colour near tip");
                Row(tool, left ? "Y + panel trigger" : "B + panel trigger", "Select layer near tip");
                Row(tool, "Stick ↑ ↓", posing ? "Scale while posing" : "Brush size");
                Row(tool, "Stick ← →", "Undo / redo");
                Row(tool, "Point at panel", "Trigger to press or drag");
                Row(tool, "Stick over UI", "Fine-tune colour / scroll");

                var support = Column(left ? "RIGHT   /   PANEL" : "LEFT   /   PANEL");
                Row(support, left ? "B" : "Y", "Hide / show panel");
                Row(support, left ? "A" : "X", "Multi selection / previous tool");
                Row(support, "Click stick", "Play / pause");
                Row(support, "Stick ← →", "Step one frame");
                Row(support, "Stick ↑ ↓", "Blank / hold");
                Row(support, "Trigger + ↑ ↓", "Duplicate / remove");
                Row(support, "Trigger + ← →", "Rewind / fast forward");
                if (posing || modifier == null) Row(support, "Grip", "Move and rotate the view");
                else Row(support, "Hold trigger", modifier);
                Row(support, "Trigger + key drag", "Duplicate a timeline key");

                var nav = new Label("Grip to move and rotate   ·   Grip + stick to scale   ·   Both grips to move, rotate and scale");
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
                    row.Add(new Label(description));
                }
            }
        }
    }
}
