using UnityEngine;
using UnityEngine.UIElements;
using N = ImmPlayer.ImmLiveEditNative;

namespace ImmPlayer
{
    public sealed partial class ImmLiveEditPanel
    {
        private sealed partial class TimelinePanel
        {
            private bool visibilityKeys, showLayer;
            private int KeyProperty => visibilityKeys ? 0 : 1;
            private static readonly string[] Curves = { "Step", "Linear", "Smooth", "Ease in", "Ease out", "Spline", "Auto" };
            private VisualElement frameTools, keyTools, fadeFill;
            private Button keyMode, opacityMode, visibilityMode, visibleValue, curve, setKey, deleteKey;
            private Label fadeLabel;
            private bool editingKeys;
            private TimelineData keyTrack;
            private long keyTick = -1;
            private float fadeAmount;
            private int fadeCurve;

            private void BuildKeyBar()
            {
                keyMode = Control(exposureBar, "Keys", () =>
                {
                    editingKeys = !editingKeys;
                    if (editingKeys && Playing) owner.document.Pause();
                    keyMode.text = editingKeys ? "Frames" : "Keys";
                    previousDrawing.text = editingKeys ? "‹ Key" : "‹ Drawing";
                    nextDrawing.text = editingKeys ? "Key ›" : "Drawing ›";
                    keyTools.style.display = editingKeys ? DisplayStyle.Flex : DisplayStyle.None;
                    frameTools.style.display = editingKeys ? DisplayStyle.None : DisplayStyle.Flex;
                    keyTick = -1;
                    list.RefreshItems();
                });
                keyTools = Element(exposureBar, "bar");
                keyTools.style.flexGrow = 1;
                keyTools.style.display = DisplayStyle.None;
                opacityMode = Control(keyTools, "Opacity", () => SelectKeyTrack(false));
                visibilityMode = Control(keyTools, "Visibility", () => SelectKeyTrack(true));
                visibleValue = Control(keyTools, "", () => SetVisibleValue(!showLayer));
                visibleValue.style.flexGrow = 1;
                // Leave room for a controller ray to hit either endpoint inside the track.
                BrushSlider(keyTools, value => SetFade(Mathf.Round(Mathf.InverseLerp(0.04f, 0.96f, value) * 100) / 100),
                    out fadeFill, out fadeLabel);
                curve = Control(keyTools, "Linear", () =>
                {
                    fadeCurve = (fadeCurve + 1) % Curves.Length;
                    curve.text = Curves[fadeCurve];
                });
                setKey = Control(keyTools, "Add key", () => EditLayerKey(false));
                setKey.AddToClassList("primary");
                deleteKey = Control(keyTools, "Delete key", () => EditLayerKey(true));
                SelectKeyTrack(false);
            }

            private void SelectKeyTrack(bool visibility)
            {
                visibilityKeys = visibility;
                keyTick = -1;
                opacityMode.EnableInClassList("primary", !visibility);
                visibilityMode.EnableInClassList("primary", visibility);
                visibleValue.style.display = visibility ? DisplayStyle.Flex : DisplayStyle.None;
                curve.style.display = fadeFill.parent.style.display = visibility ? DisplayStyle.None : DisplayStyle.Flex;
                list.RefreshItems();
            }

            private void SetVisibleValue(bool show)
            {
                showLayer = show;
                visibleValue.text = show ? "Show layer" : "Hide layer";
            }

            private void SetFade(float value)
            {
                fadeAmount = Mathf.Clamp01(value);
                fadeFill.style.width = Length.Percent(100 * fadeAmount);
                fadeLabel.text = $"Opacity  {fadeAmount * 100:0}%";
            }

            private void UpdateKeyBar(TimelineData track)
            {
                bool ready = Ready && owner.timelineClockValid && track != null && !Playing;
                keyTools.SetEnabled(ready);
                if (!ready)
                {
                    keyTick = -1;
                    previousDrawing.SetEnabled(false);
                    nextDrawing.SetEnabled(false);
                    if (Playing || track == null)
                        fadeLabel.text = visibleValue.text = Playing ? "Pause to edit keys" : "Select a layer";
                    return;
                }
                long tick = SequenceTick(owner.timelinePlayTime);
                if (keyTrack == track && keyTick == tick) return;
                keyTrack = track;
                keyTick = tick;
                bool found = SequenceKeyAt(track, KeyProperty, tick, out var key, out long next);
                bool exact = found && SequenceTick(key.seconds) == tick;
                bool writable = owner.CanEditTimelineChannel(owner.selected, KeyProperty);
                previousDrawing.SetEnabled(SequenceKeyAt(track, KeyProperty, tick - 1, out _, out _));
                nextDrawing.SetEnabled(next != long.MaxValue);
                setKey.text = !writable ? "Read only" : exact ? "Update key" : "Add key";
                setKey.SetEnabled(writable);
                deleteKey.SetEnabled(writable && exact);
                if (visibilityKeys)
                {
                    visibleValue.SetEnabled(writable);
                    bool keyed = track.Keys.TryGetValue(KeyProperty, out var keys) && keys.Length != 0;
                    SetVisibleValue(keyed ? found && key.boolean != 0 : track.CanonicalVisible);
                    return;
                }
                curve.SetEnabled(writable);
                fadeFill.parent.SetEnabled(writable);
                fadeCurve = found ? Mathf.Clamp(key.interpolation, 0, Curves.Length - 1) : 1;
                curve.text = Curves[fadeCurve];
                SetFade(exact ? key.value : owner.document.GetLayerDiagnostics(owner.selected)?.Opacity ?? 1f);
            }

            private void SeekLayerKey(int direction)
            {
                if (!Ready || keyTrack == null) return;
                long tick = SequenceTick(owner.timelinePlayTime);
                if (direction < 0)
                {
                    if (SequenceKeyAt(keyTrack, KeyProperty, tick - 1, out var previous, out _))
                        owner.PauseAndSeekTimeline(previous.seconds);
                    return;
                }
                SequenceKeyAt(keyTrack, KeyProperty, tick, out _, out long next);
                if (next != long.MaxValue) owner.PauseAndSeekTimeline(next / (double)SequenceTicksPerSecond);
            }

            private void EditLayerKey(bool remove)
            {
                int layer = owner.selected;
                if (!Ready || !owner.CanEditTimelineChannel(layer, KeyProperty) ||
                    keyTrack != owner.timelineData[layer] || keyTick != SequenceTick(owner.timelinePlayTime)) return;
                if (Playing) owner.document.Pause();
                var key = new N.Key
                {
                    size = 80, version = 1, property = KeyProperty, interpolation = visibilityKeys ? 0 : fadeCurve,
                    seconds = keyTick / (double)SequenceTicksPerSecond, value = visibilityKeys ? 0 : fadeAmount,
                    boolean = visibilityKeys && showLayer ? 1 : 0
                };
                string channel = visibilityKeys ? "visibility" : "opacity";
                owner.Submit(remove ? $"Delete {channel} key" : $"Set {channel} key", () =>
                {
                    owner.RecordTimelineBefore(layer, KeyProperty);
                    return remove ? N.ImmAuthoring_KeyRemove(owner.Doc, layer, KeyProperty, key.seconds)
                        : N.ImmAuthoring_KeySet(owner.Doc, layer, ref key);
                });
            }

            private void PaintLayerKeys(Painter2D pen, TimelineData data, long start, long end, float pixels)
            {
                if (!data.Keys.TryGetValue(KeyProperty, out var keys)) return;
                pen.fillColor = new Color32(101, 225, 196, 255);
                foreach (var key in keys)
                {
                    long tick = SequenceTick(key.seconds);
                    if (tick < start) continue;
                    if (tick > end) break;
                    float x = (tick - start) * pixels;
                    float level = visibilityKeys ? key.boolean : key.value;
                    float y = 31 - 20 * Mathf.Clamp01(level);
                    pen.BeginPath();
                    pen.MoveTo(new Vector2(x, y - 7));
                    pen.LineTo(new Vector2(x + 7, y));
                    pen.LineTo(new Vector2(x, y + 7));
                    pen.LineTo(new Vector2(x - 7, y));
                    pen.ClosePath();
                    pen.Fill();
                }
            }
        }
    }
}
