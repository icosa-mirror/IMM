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
                Row(tool, "Trigger", posing ? "Pose the selected layer" :
                    owner.TargetsStroke ? $"{owner.paintTool} one stroke" : "Paint with pressure");
                Row(tool, left ? "X" : "A", "Erase stroke near tip");
                Row(tool, left ? "Y" : "B", "Pick colour near tip");
                Row(tool, left ? "Y + panel trigger" : "B + panel trigger", "Select layer near tip");
                Row(tool, "Stick ↑ ↓", posing ? "Scale while posing" : "Brush size");
                Row(tool, "Stick ← →", "Undo / redo");
                Row(tool, "Point at panel", "Trigger to press or drag");
                Row(tool, "Stick over UI", "Fine-tune colour / scroll");

                var support = Column(left ? "RIGHT   /   PANEL" : "LEFT   /   PANEL");
                Row(support, left ? "B" : "Y", "Hide / show panel");
                Row(support, "Click stick", "Play / pause");
                Row(support, "Stick ← →", "Step one frame");
                Row(support, "Stick ↑ ↓", "Blank / hold");
                Row(support, "Trigger + ↑ ↓", "Duplicate / remove");
                Row(support, "Trigger + ← →", "Rewind / fast forward");
                Row(support, "Hold trigger", "Brush line / Line axis snap");
                Row(support, "Trigger + drag", "Duplicate timeline key");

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
