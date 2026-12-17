using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;
using N = ImmPlayer.ImmLiveEditNative;
using Pad = ImmPlayer.ImmWorkspacePointer.Pad;

namespace ImmPlayer
{
    public sealed partial class ImmLiveEditPanel
    {
        private const int SwatchCount = 16;
        private readonly List<Color32> swatches = new();
        private float inkHue, inkSaturation, inkValue;
        private bool backgroundAvailable, backgroundUnsupported;
        private Color linearBackground, originalBackground;
        private CameraClearFlags originalClearFlags;

        private Color ReadBackground()
        {
            N.Check(N.ImmAuthoring_GetBackgroundColor(Doc, out float r, out float g, out float b));
            return new Color(r, g, b);
        }

        private int QueueBackground(Color linear) =>
            N.ImmAuthoring_SetBackgroundColor(Doc, linear.r, linear.g, linear.b);

        private void RefreshBackground()
        {
            if (!startInWorkspace || backgroundUnsupported) return;
            try
            {
                if (N.ImmAuthoring_GetBackgroundColor(Doc, out float r, out float g, out float b) != 0) return;
                var color = new Color(r, g, b);
                if (backgroundAvailable && linearBackground.Equals(color)) return;
                linearBackground = color;
                backgroundAvailable = true;
                if (view != null)
                {
                    view.clearFlags = CameraClearFlags.SolidColor;
                    view.backgroundColor = color.gamma;
                }
                artistPanel?.RefreshBackgroundButton();
            }
            catch (System.EntryPointNotFoundException) { backgroundUnsupported = true; }
        }

        private sealed partial class TimelinePanel
        {
            private bool pickerOpen;
            private VisualElement picker, colorSample, hueMarker, toneMarker;
            private Button colorButton;
            private Button backgroundButton;
            private readonly Button[] swatchButtons = new Button[SwatchCount];
            private readonly Button[] quickSwatches = new Button[8];
            private Label colorCode;
            private Texture2D tones, hues;
            private Color32[] pixels;
            private float displayedHue = -1;

            private void SetPickerVisible(bool open)
            {
                if (open && picker == null) BuildPicker();
                pickerOpen = open;
                if (picker != null) picker.style.display = open ? DisplayStyle.Flex : DisplayStyle.None;
                colorButton.text = open ? "Done" : "Colour…";
                colorButton.EnableInClassList("primary", open);
                feedback.style.display = list.style.display = open ? DisplayStyle.None : DisplayStyle.Flex;
                if (!open) { LayoutTimeline(); return; }
                LayoutDrawingBar(false);
                exposureBar.style.display = zoomBar.style.display = transport.style.display =
                    ruler.style.display = needle.style.display = DisplayStyle.None;
                RefreshPicker();
                RefreshSwatches();
                RefreshBackgroundButton();
            }

            private void ChangeHSV(float hue, float saturation, float value)
            {
                owner.inkHue = Mathf.Clamp01(hue);
                owner.inkSaturation = Mathf.Clamp01(saturation);
                owner.inkValue = Mathf.Clamp01(value);
                ApplyInk(Color.HSVToRGB(owner.inkHue, owner.inkSaturation, owner.inkValue));
            }

            private static Texture2D GradientTexture(int width, int height) =>
                new Texture2D(width, height, TextureFormat.RGBA32, false)
                { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };

            private void BuildPicker()
            {
                picker = Element(brushBar, "ink-picker");
                const int resolution = 64;
                tones = GradientTexture(resolution, resolution);
                pixels = new Color32[resolution * resolution];
                hues = GradientTexture(1, 181);
                for (int i = 0; i < hues.height; i++)
                    hues.SetPixel(0, i, Color.HSVToRGB(i / (float)(hues.height - 1), 1, 1));
                hues.Apply(false, true);

                var tone = new Pad(p => ChangeHSV(owner.inkHue, p.x, p.y),
                    d => ChangeHSV(owner.inkHue, owner.inkSaturation + d.x, owner.inkValue + d.y));
                tone.style.flexGrow = 1;
                tone.style.backgroundImage = tones;
                picker.Add(tone);
                toneMarker = Element(tone, "ink-marker");
                toneMarker.pickingMode = PickingMode.Ignore;

                var hue = new Pad(p => ChangeHSV(p.y, owner.inkSaturation, owner.inkValue),
                    d => ChangeHSV(Mathf.Repeat(owner.inkHue + d.y, 1), owner.inkSaturation, owner.inkValue));
                hue.style.backgroundImage = hues;
                hue.style.width = 60;
                hue.style.marginLeft = hue.style.marginRight = 20;
                picker.Add(hue);
                hueMarker = Element(hue, "hue-marker");
                hueMarker.pickingMode = PickingMode.Ignore;

                var details = Element(picker, "ink-details");
                var sampleRow = Element(details, "bar");
                colorSample = Element(sampleRow, "ink-sample");
                colorCode = new Label();
                colorCode.style.unityTextAlign = TextAnchor.MiddleCenter;
                colorCode.style.flexGrow = 1;
                colorSample.Add(colorCode);
                Control(sampleRow, "Add", AddSwatch).tooltip = "Add the current colour to the palette";
                BuildSwatches(details, swatchButtons);
                backgroundButton = Control(details, "Background", SetBackground);
                backgroundButton.tooltip = "Apply the paint colour to the scene background";
            }

            internal void RefreshBackgroundButton()
            {
                if (backgroundButton == null) return;
                backgroundButton.style.display = owner.backgroundAvailable ? DisplayStyle.Flex : DisplayStyle.None;
                backgroundButton.SetEnabled(!owner.TimelinePreviewActive && CanRestoreBackground);
                var color = owner.linearBackground.gamma;
                backgroundButton.style.backgroundColor = color;
                backgroundButton.style.color = owner.linearBackground.grayscale > 0.18f ? Color.black : Color.white;
            }

            // Imported colours outside the setter's range cannot be replayed by Undo.
            private bool CanRestoreBackground => InRange(owner.linearBackground.r) &&
                InRange(owner.linearBackground.g) && InRange(owner.linearBackground.b);

            private static bool InRange(float component) => component >= 0 && component <= 1;

            private void SetBackground()
            {
                if (!Ready || !owner.backgroundAvailable || owner.TimelinePreviewActive || !CanRestoreBackground) return;
                Color color = owner.brushColor.linear;
                color.a = 1;
                if (owner.linearBackground.Equals(color)) return;
                owner.Submit("Set background", () =>
                {
                    owner.RecordTimelineBefore(owner.selected, BackgroundProperty);
                    return owner.QueueBackground(color);
                });
            }

            private void BuildSwatches(VisualElement parent, Button[] buttons)
            {
                var row = parent;
                for (int i = 0; i < buttons.Length; i++)
                {
                    if (buttons == swatchButtons && i % 4 == 0) row = Element(parent, "bar");
                    int index = i;
                    var button = Control(row, "", () => SetInk(owner.swatches[index]));
                    if (buttons == quickSwatches) button.style.width = 42;
                    else button.style.flexGrow = 1;
                    buttons[i] = button;
                }
            }

            private void AddSwatch()
            {
                Color32 color = owner.brushColor;
                color.a = 255;
                if (owner.swatches.Contains(color)) return;
                owner.swatches.Insert(0, color);
                if (owner.swatches.Count > SwatchCount) owner.swatches.RemoveAt(SwatchCount);
                RefreshSwatches();
            }

            private void RefreshSwatches()
            {
                for (int i = 0; i < swatchButtons.Length; i++)
                {
                    bool active = i < owner.swatches.Count;
                    if (i < quickSwatches.Length)
                    {
                        quickSwatches[i].style.display = active ? DisplayStyle.Flex : DisplayStyle.None;
                        if (active) quickSwatches[i].style.backgroundColor = (Color)owner.swatches[i];
                    }
                    if (swatchButtons[i] == null) continue;
                    swatchButtons[i].SetEnabled(active);
                    if (active) swatchButtons[i].style.backgroundColor = (Color)owner.swatches[i];
                }
            }

            private void RefreshPicker()
            {
                if (owner.inkHue != displayedHue)
                {
                    displayedHue = owner.inkHue;
                    int n = tones.width;
                    for (int y = 0; y < n; y++)
                    for (int x = 0; x < n; x++)
                        pixels[y * n + x] = Color.HSVToRGB(displayedHue, x / (float)(n - 1), y / (float)(n - 1));
                    tones.SetPixels32(pixels);
                    tones.Apply(false);
                }
                toneMarker.style.left = Length.Percent(owner.inkSaturation * 100);
                toneMarker.style.top = Length.Percent((1 - owner.inkValue) * 100);
                hueMarker.style.top = Length.Percent((1 - owner.inkHue) * 100);
                var color = owner.brushColor;
                colorSample.style.backgroundColor = color;
                colorCode.text = $"#{ColorUtility.ToHtmlStringRGB(color)}";
                colorCode.style.color = toneMarker.style.borderTopColor =
                    color.linear.grayscale > 0.18f ? Color.black : Color.white;
                toneMarker.style.borderLeftColor = toneMarker.style.borderRightColor =
                    toneMarker.style.borderBottomColor = toneMarker.style.borderTopColor;
            }

            private void DisposePicker()
            {
                if (tones != null) UnityEngine.Object.Destroy(tones);
                if (hues != null) UnityEngine.Object.Destroy(hues);
                if (opacityChecks != null) UnityEngine.Object.Destroy(opacityChecks);
                if (opacityGradient != null) UnityEngine.Object.Destroy(opacityGradient);
            }
        }
    }
}
