using UnityEngine;
using UnityEngine.UIElements;
using N = ImmPlayer.ImmLiveEditNative;

namespace ImmPlayer
{
    public sealed partial class ImmLiveEditPanel
    {
        private sealed partial class TimelinePanel
        {
            private const int OpacityProperty = 1;
            private static readonly string[] Curves = { "Step", "Linear", "Smooth", "Ease in", "Ease out", "Spline", "Auto" };
            private VisualElement frameTools, keyTools, fadeFill;
            private Button keyMode, previousKey, nextKey, curve, setKey, deleteKey;
            private Label fadeLabel;
            private bool editingOpacity;
            private TimelineData fadeTrack;
            private long fadeTick = -1;
            private float fadeAmount;
            private int fadeCurve;

            private void BuildOpacityBar()
            {
                keyMode = Control(exposureBar, "Opacity", () =>
                {
                    editingOpacity = !editingOpacity;
                    if (editingOpacity && Playing) owner.document.Pause();
                    keyMode.text = editingOpacity ? "Frames" : "Opacity";
                    keyTools.style.display = editingOpacity ? DisplayStyle.Flex : DisplayStyle.None;
                    frameTools.style.display = editingOpacity ? DisplayStyle.None : DisplayStyle.Flex;
                    fadeTick = -1;
                    list.RefreshItems();
                });
                keyTools = Element(exposureBar, "bar");
                keyTools.style.flexGrow = 1;
                keyTools.style.display = DisplayStyle.None;
                previousKey = Control(keyTools, "‹ Key", () => SeekOpacityKey(-1));
                nextKey = Control(keyTools, "Key ›", () => SeekOpacityKey(1));
                // Leave room for a controller ray to hit either endpoint inside the track.
                BrushSlider(keyTools, value => SetFade(Mathf.Round(Mathf.InverseLerp(0.04f, 0.96f, value) * 100) / 100),
                    out fadeFill, out fadeLabel);
                curve = Control(keyTools, "Linear", () =>
                {
                    fadeCurve = (fadeCurve + 1) % Curves.Length;
                    curve.text = Curves[fadeCurve];
                });
                setKey = Control(keyTools, "Add key", () => EditOpacity(false));
                setKey.AddToClassList("primary");
                deleteKey = Control(keyTools, "Delete key", () => EditOpacity(true));
            }

            private void SetFade(float value)
            {
                fadeAmount = Mathf.Clamp01(value);
                fadeFill.style.width = Length.Percent(100 * fadeAmount);
                fadeLabel.text = $"Opacity  {fadeAmount * 100:0}%";
            }

            private void UpdateOpacityBar(TimelineData track)
            {
                bool ready = Ready && owner.timelineClockValid && track != null && !Playing;
                keyTools.SetEnabled(ready);
                if (!ready)
                {
                    fadeTick = -1;
                    if (Playing) fadeLabel.text = "Pause to edit opacity";
                    else if (track == null) fadeLabel.text = "Select a layer";
                    return;
                }
                long tick = SequenceTick(owner.timelinePlayTime);
                if (fadeTrack == track && fadeTick == tick) return;
                fadeTrack = track;
                fadeTick = tick;
                bool found = SequenceKeyAt(track, OpacityProperty, tick, out var key, out long next);
                bool exact = found && SequenceTick(key.seconds) == tick;
                bool writable = owner.CanEditTimelineChannel(owner.selected, OpacityProperty);
                previousKey.SetEnabled(SequenceKeyAt(track, OpacityProperty, tick - 1, out _, out _));
                nextKey.SetEnabled(next != long.MaxValue);
                setKey.text = !writable ? "Read only" : exact ? "Update key" : "Add key";
                setKey.SetEnabled(writable);
                deleteKey.SetEnabled(writable && exact);
                curve.SetEnabled(writable);
                fadeFill.parent.SetEnabled(writable);
                fadeCurve = found ? Mathf.Clamp(key.interpolation, 0, Curves.Length - 1) : 1;
                curve.text = Curves[fadeCurve];
                SetFade(exact ? key.value : owner.document.GetLayerDiagnostics(owner.selected)?.Opacity ?? 1f);
            }

            private void SeekOpacityKey(int direction)
            {
                if (!Ready || fadeTrack == null) return;
                long tick = SequenceTick(owner.timelinePlayTime);
                if (direction < 0)
                {
                    if (SequenceKeyAt(fadeTrack, OpacityProperty, tick - 1, out var previous, out _))
                        owner.PauseAndSeekTimeline(previous.seconds);
                    return;
                }
                SequenceKeyAt(fadeTrack, OpacityProperty, tick, out _, out long next);
                if (next != long.MaxValue) owner.PauseAndSeekTimeline(next / (double)SequenceTicksPerSecond);
            }

            private void EditOpacity(bool remove)
            {
                int layer = owner.selected;
                if (!Ready || !owner.CanEditTimelineChannel(layer, OpacityProperty) ||
                    fadeTrack != owner.timelineData[layer] || fadeTick != SequenceTick(owner.timelinePlayTime)) return;
                if (Playing) owner.document.Pause();
                var key = new N.Key
                {
                    size = 80, version = 1, property = OpacityProperty, interpolation = fadeCurve,
                    seconds = fadeTick / (double)SequenceTicksPerSecond, value = fadeAmount
                };
                owner.Submit(remove ? "Delete opacity key" : "Set opacity key", () =>
                {
                    owner.RecordTimelineBefore(layer, OpacityProperty);
                    return remove ? N.ImmAuthoring_KeyRemove(owner.Doc, layer, OpacityProperty, key.seconds)
                        : N.ImmAuthoring_KeySet(owner.Doc, layer, ref key);
                });
            }

            private static void PaintOpacityKeys(Painter2D pen, TimelineData data, long start, long end, float pixels)
            {
                if (!data.Keys.TryGetValue(OpacityProperty, out var keys)) return;
                pen.fillColor = new Color32(101, 225, 196, 255);
                foreach (var key in keys)
                {
                    long tick = SequenceTick(key.seconds);
                    if (tick < start) continue;
                    if (tick > end) break;
                    float x = (tick - start) * pixels;
                    float y = 31 - 20 * Mathf.Clamp01(key.value);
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
