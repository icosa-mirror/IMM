using System;
using UnityEngine;
using ImmPlayer.Authoring;
using ImmPlayer.Exporter;
using N = ImmPlayer.ImmLiveEditNative;

namespace ImmPlayer
{
    public sealed partial class ImmLiveEditPanel
    {
        private const int StrokeColorsProperty = -3;
        private string strokeNumber = "0", strokeHex = "268AFF";
        private int firstPoint, lastPoint, pointCount;
        private string strokeSummary;
        private (ImmDocument doc, int layer, string frame, string stroke, ulong revision) inspectedStroke;
        private static readonly string[] StrokePalette = { "EF5350", "FFB52E", "44C487", "268AFF", "AC76FF", "FFFFFF", "202020" };

        private void DrawStrokeColourTools()
        {
            if (!canSavePaint || !timelineData.TryGetValue(selected, out var data) || data.Drawings.Length == 0) return;
            GUILayout.BeginHorizontal();
            GUILayout.Label("Stroke (from 0)", GUILayout.Width(100));
            strokeNumber = GUILayout.TextField(strokeNumber, GUILayout.Width(55));
            if (GUILayout.Button("Inspect stroke")) Run(InspectStroke);
            GUILayout.EndHorizontal();
            if (pointCount == 0 || inspectedStroke != (document, selected, frame, strokeNumber, revisions.Presented)) return;

            GUILayout.Label(strokeSummary);
            firstPoint = PointSlider("First point", firstPoint);
            lastPoint = PointSlider("Last point", Mathf.Max(firstPoint, lastPoint), firstPoint);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Whole stroke")) { firstPoint = 0; lastPoint = pointCount - 1; }
            GUILayout.Label("#", GUILayout.Width(12));
            strokeHex = GUILayout.TextField(strokeHex, 6, GUILayout.Width(70));
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            Color previous = GUI.backgroundColor;
            foreach (string hex in StrokePalette)
            {
                ColorUtility.TryParseHtmlString($"#{hex}", out Color swatch);
                GUI.backgroundColor = swatch;
                if (GUILayout.Button(new GUIContent(" ", $"#{hex}"), GUILayout.Height(24))) strokeHex = hex;
            }
            GUI.backgroundColor = previous;
            GUILayout.EndHorizontal();
            if (GUILayout.Button($"Recolour points {firstPoint}–{lastPoint} on all linked frames"))
                Submit("Stroke colour", RecolourStroke);
        }

        private int PointSlider(string label, int value, int minimum = 0)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label($"{label}  {value}", GUILayout.Width(125));
            value = Mathf.Max(minimum, Mathf.RoundToInt(GUILayout.HorizontalSlider(value, 0, pointCount - 1)));
            GUILayout.EndHorizontal();
            return value;
        }

        private void InspectStroke()
        {
            pointCount = 0;
            var rev = HistoryRevisions();
            if (!HistoryReady(rev)) throw new InvalidOperationException("Wait for the pending edit.");
            N.Check(ImmLiveDrawingEdits.GetFrameDrawing(Doc, selected, Integer(frame), out ulong drawing));
            N.Check(ImmLiveDrawingEdits.GetDrawingInfo(Doc, selected, drawing, rev.Presented, out var info));
            int index = Integer(strokeNumber);
            if (info.StrokeCount == 0) throw new InvalidOperationException("This drawing has no strokes.");
            if (index < 0 || index >= info.StrokeCount)
                throw new InvalidOperationException($"Choose a stroke from 0 to {info.StrokeCount - 1}.");
            N.Check(ImmLiveDrawingEdits.ReadStroke(Doc, selected, drawing, rev.Presented, index, out var stroke, out _));
            int linked = 0;
            foreach (ulong handle in timelineData[selected].Drawings) if (handle == drawing) linked++;
            if (stroke.Points.Length < 2) throw new InvalidOperationException("Colour edits need at least two points.");
            pointCount = stroke.Points.Length;
            firstPoint = 0;
            lastPoint = pointCount - 1;
            strokeSummary = $"{info.StrokeCount} strokes   •   {pointCount} points   •   {linked} linked frames";
            inspectedStroke = (document, selected, frame, strokeNumber, rev.Presented);
        }

        private int RecolourStroke()
        {
            if (strokeHex.Length != 6 || !ColorUtility.TryParseHtmlString($"#{strokeHex}", out Color rgb))
                throw new InvalidOperationException("Enter six hexadecimal colour digits.");
            rgb = rgb.linear;
            N.Check(ImmLiveDrawingEdits.GetFrameDrawing(Doc, selected, Integer(frame), out ulong drawing));
            RecordTimelineBefore(selected, StrokeColorsProperty, drawing, Integer(strokeNumber));
            TimelineState before = historyRecording.Before;
            if (before.Revision != inspectedStroke.revision || before.Colors.Length != pointCount)
                throw new InvalidOperationException("Drawing changed. Inspect the stroke again.");
            return RecolourPoints(historyRecording, rgb, firstPoint, lastPoint);
        }

        private int RecolourPoints(TimelineEdit entry, Color rgb, int firstPoint, int lastPoint)
        {
            var colors = (Color[])entry.Before.Colors.Clone();
            for (int i = firstPoint; i <= lastPoint; i++)
                colors[i] = new Color(rgb.r, rgb.g, rgb.b, colors[i].a);
            return QueueStrokeColors(entry, entry.Before.Revision, colors);
        }

        private Color[] ReadStrokeColors(TimelineEdit entry, ulong revision)
        {
            N.Check(ImmLiveDrawingEdits.ReadStroke(Doc, entry.Layer, entry.Drawing, revision, entry.StrokeIndex,
                out var stroke, out _));
            var colors = new Color[stroke.Points.Length];
            for (int i = 0; i < colors.Length; i++)
            {
                colors[i] = stroke.Points[i].Color;
                colors[i].a = stroke.Points[i].Alpha;
            }
            return colors;
        }

        private int QueueStrokeColors(TimelineEdit entry, ulong revision, Color[] colors)
        {
            var points = new PaintPoint[colors.Length];
            for (int i = 0; i < points.Length; i++)
                points[i] = new PaintPoint { Color = colors[i], Alpha = colors[i].a };
            // The colour batch consumes only RGB and alpha, leaving the original geometry intact.
            var stroke = new ImmLiveDrawingEdits.Stroke(default, default, points);
            return ImmLiveDrawingEdits.SetStrokeColorBatch(Doc, entry.Layer, entry.Drawing, revision,
                new[] { entry.StrokeIndex }, new[] { stroke });
        }
    }
}
