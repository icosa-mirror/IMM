using System;
using UnityEngine;
using UnityEngine.Profiling;
using UnityEngine.UIElements;

namespace ImmPlayer
{
    public sealed partial class ImmLiveEditPanel
    {
        private sealed partial class TimelinePanel
        {
            private sealed class PerformanceRow
            {
                internal Label Current, Peak;
                internal long Highest = -1;

                internal void Sample(long value) => Highest = Math.Max(Highest, value);

                internal void Display(long value, bool memory = false)
                {
                    Sample(value);
                    string Format(long n) => n < 0 ? "—" : memory ? $"{n / 1048576f:N1} MiB" : $"{n:N0}";
                    Current.text = Format(value);
                    Peak.text = Format(Highest);
                }
            }

            private VisualElement performanceBody;
            private PerformanceRow drawCalls, triangles, channels, allocations;
            private Label renderBreakdown;
            private float nextPerformanceRead;

            private void BuildPerformancePage()
            {
                performanceBody = Element(panel, "performance");
                performanceBody.style.flexGrow = 1;
                performanceBody.style.display = DisplayStyle.None;
                var header = Element(performanceBody, "bar");
                var guidance = new Label();
                guidance.AddToClassList("timing-note");
                Label Value(VisualElement row, string text)
                {
                    var label = new Label(text);
                    label.style.width = 172;
                    label.style.unityTextAlign = TextAnchor.MiddleRight;
                    row.Add(label);
                    return label;
                }
                var heading = new Label("Sampled while open");
                heading.style.width = 240;
                header.Add(heading);
                Value(header, "Current");
                Value(header, "Peak");
                Control(header, "Reset peaks", () =>
                {
                    drawCalls.Highest = triangles.Highest = channels.Highest = allocations.Highest = -1;
                    nextPerformanceRead = 0;
                });

                PerformanceRow Metric(string name, string hint)
                {
                    var row = Element(performanceBody, "bar");
                    var button = Control(row, name, () => guidance.text = hint);
                    button.style.width = 234;
                    button.style.unityTextAlign = TextAnchor.MiddleLeft;
                    return new PerformanceRow { Current = Value(row, "—"), Peak = Value(row, "—") };
                }

                drawCalls = Metric("IMM draw calls",
                    "Hide layers one at a time to find expensive shots. Merge static paint only when it can share timing.");
                triangles = Metric("IMM triangles",
                    "Use Wireframe to inspect dense paint. Check repeated strokes and detail outside the shot.");
                channels = Metric("Active sound channels",
                    "Overlapping sounds add channels. Mute individual layers to compare their contribution.");
                allocations = Metric("Unity allocated memory",
                    "Unity allocations include editor objects. This figure excludes memory allocated directly by the native plugin.");
                renderBreakdown = new Label();
                renderBreakdown.AddToClassList("timing-note");
                performanceBody.Add(renderBreakdown);
                guidance.text = "Reset peaks and play a passage. Select a metric for guidance.";
                performanceBody.Add(guidance);
            }

            private void UpdatePerformancePage()
            {
                // Sample each published render snapshot. Only refresh text and query
                // memory and audio at the slower panel cadence.
                ImmNativePlugin.GetPerformanceInfo(out var frame);
                drawCalls.Sample(frame.numDrawCalls);
                triangles.Sample(frame.numTriangles);
                if (Time.unscaledTime < nextPerformanceRead) return;
                nextPerformanceRead = Time.unscaledTime + 0.25f;
                drawCalls.Display(frame.numDrawCalls);
                triangles.Display(frame.numTriangles);
                channels.Display(owner.document.TryGetActiveSourceChannels(out int count) ? count : -1);
                allocations.Display(Profiler.GetTotalAllocatedMemoryLong(), memory: true);
                renderBreakdown.text = $"Last IMM view    ·    Paint {frame.numPaintDrawCalls}    ·    Pictures {frame.numPictureDrawCalls}    ·    Models {frame.numModelDrawCalls}";
            }
        }
    }
}
