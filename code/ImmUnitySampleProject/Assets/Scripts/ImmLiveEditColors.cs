using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;
using Pad = ImmPlayer.ImmWorkspacePointer.Pad;

namespace ImmPlayer
{
    public sealed partial class ImmLiveEditPanel
    {
        private readonly List<Color32> recentInk = new();
        private float inkHue, inkSaturation, inkValue;

        private void RememberInk(Color32 color)
        {
            color.a = 255;
            recentInk.Remove(color);
            recentInk.Insert(0, color);
            if (recentInk.Count > 8) recentInk.RemoveAt(8);
            artistPanel?.RefreshRecents();
        }

        private sealed partial class TimelinePanel
        {
            private bool pickerOpen;
            private VisualElement picker, colorSample, hueMarker, toneMarker;
            private Button colorButton;
            private readonly Button[] recentButtons = new Button[8];
            private Label colorCode, recentTitle;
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
                exposureBar.style.display = zoomBar.style.display = transport.style.display =
                    ruler.style.display = needle.style.display = DisplayStyle.None;
                RefreshPicker();
                RefreshRecents();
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
                colorSample = Element(details, "ink-sample");
                colorCode = new Label();
                colorCode.style.unityTextAlign = TextAnchor.MiddleCenter;
                colorCode.style.flexGrow = 1;
                colorSample.Add(colorCode);
                recentTitle = new Label("Recent colours");
                recentTitle.AddToClassList("ink-caption");
                details.Add(recentTitle);
                VisualElement row = null;
                for (int i = 0; i < recentButtons.Length; i++)
                {
                    if (i % 4 == 0) row = Element(details, "bar");
                    int index = i;
                    var button = Control(row, "", () => SetInk(owner.recentInk[index]));
                    button.style.flexGrow = 1;
                    recentButtons[i] = button;
                }
                var hint = new Label("Drag to choose a colour.\nUse the stick for fine adjustments.");
                hint.AddToClassList("ink-caption");
                details.Add(hint);
            }

            internal void RefreshRecents()
            {
                if (!pickerOpen) return;
                recentTitle.text = owner.recentInk.Count == 0 ? "Paint to add recent colours" : "Recent colours";
                for (int i = 0; i < recentButtons.Length; i++)
                {
                    bool active = i < owner.recentInk.Count;
                    recentButtons[i].SetEnabled(active);
                    if (active) recentButtons[i].style.backgroundColor = (Color)owner.recentInk[i];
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
            }
        }
    }
}
