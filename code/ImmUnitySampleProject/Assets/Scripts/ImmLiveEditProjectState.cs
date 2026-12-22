using System;
using System.IO;
using System.Linq;
using ImmPlayer.Exporter;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace ImmPlayer
{
    public sealed partial class ImmLiveEditPanel
    {
        private static readonly string[] ProjectTools =
            { "Paint", "Liner", "Colorize", "Erase", "Select", "Grab", "Thicken", "Nudge", "Optimizer" };
        private static readonly (BrushSectionType section, bool cap)[] ProjectBrushes =
        {
            default, (BrushSectionType.Segment, false), (BrushSectionType.Circle, false),
            (BrushSectionType.Ellipse, false), (BrushSectionType.Square, false),
            (BrushSectionType.Segment, true), (BrushSectionType.Circle, true), (BrushSectionType.Ellipse, true)
        };

        private int workspacePaint = -1, workspaceMove = -1;
        private JObject workspaceTool;
        private string workspaceToolName;
        private Color32[] originalSwatches;

        private static string WorkspacePath(LayerNode node) => node.Parent == null
            ? node.Info.Name : $"{WorkspacePath(node.Parent)}/{node.Info.Name}";

        private int WorkspaceLayer(string path)
        {
            if (string.IsNullOrEmpty(path)) return -1;
            int id = -1;
            foreach (var node in treeNodes.Values)
            {
                if (node.Info.Name != path.Substring(path.LastIndexOf('/') + 1) || WorkspacePath(node) != path) continue;
                if (id >= 0) return -1; // Ambiguous names must not retarget a brush.
                id = node.Info.Id;
            }
            return id;
        }

        private static bool Component(JToken value, out float number)
        {
            number = 0;
            if (value == null || (value.Type != JTokenType.Float && value.Type != JTokenType.Integer)) return false;
            number = value.Value<float>();
            return number >= 0 && number <= 1;
        }

        private static bool WorkspaceColor(JArray array, int i, out Color color)
        {
            color = Color.black;
            if (array == null || array.Count < i + 3 || !Component(array[i], out float r) ||
                !Component(array[i + 1], out float g) || !Component(array[i + 2], out float b)) return false;
            color = new Color(r, g, b).gamma;
            return true;
        }

        private static Taper ReadTaper(string value, Taper fallback) => value switch
        {
            "None" => Taper.Fixed, "Pressure" => Taper.Pressure, "Automatic" => Taper.Auto,
            "PressureAutomatic" => Taper.Both, _ => fallback
        };

        private static void WriteTaper(JObject tool, string key, Taper value)
        {
            if (value == Taper.Both) { tool[key] = "PressureAutomatic"; return; }
            tool[key] = value == Taper.Fixed ? "None" : value == Taper.Pressure ? "Pressure" : "Automatic";
        }

        private void RestoreWorkspace(string folder)
        {
            string fileName = Path.Combine(folder, "State.json");
            if (!File.Exists(fileName)) return;
            JObject state;
            try { state = JObject.Parse(File.ReadAllText(fileName))["Quill"] as JObject; }
            catch (Exception e) when (e is JsonException || e is IOException || e is UnauthorizedAccessException)
            {
                Debug.LogWarning($"[IMM_WORKSPACE] Cannot read the project workspace. {e.Message}");
                return;
            }
            if (state == null) return;
            workspaceMove = WorkspaceLayer(state["MoveLayer"]?.ToString());
            int paint = WorkspaceLayer(state["PaintLayer"]?.ToString());
            if (paint >= 0 && treeNodes[paint].Info.Type == ImmDocument.LayerType.Paint) workspacePaint = paint;
            int active = workspaceMove >= 0 ? workspaceMove : workspacePaint;
            if (active >= 0 && selected != active)
            {
                selected = active;
                if (timelineData.TryGetValue(active, out var timing) && timing.FrameRate > 0)
                    timelineFrameRate = (int)timing.FrameRate;
                ReadSelected();
            }
            if (state["ColorPalette"] is JArray palette && palette.Count == SwatchCount * 3)
            {
                swatches.Clear();
                for (int i = 0; i < palette.Count; i += 3)
                    if (WorkspaceColor(palette, i, out var color)) swatches.Add(color);
                originalSwatches = swatches.ToArray();
            }
            workspaceToolName = state["ToolName"]?.ToString();
            int index = Array.IndexOf(ProjectTools, workspaceToolName);
            if (index < 0 || !(state["Tool"] is JObject tool)) return;
            workspaceTool = tool;
            paintTool = (PaintTool)index;
            if (Component(tool["Size"], out float size) && size > 0) brushWidth = size;
            if (WorkspaceColor(tool["Color"] as JArray, 0, out var ink)) brushColor = ink;
            if (TargetsStroke) return;
            if (Component(tool["Opacity"], out float opacity)) brushOpacity = opacity;
            if (tool["DirectionalStroke"]?.Type == JTokenType.Boolean) viewFade = (bool)tool["DirectionalStroke"];
            if (int.TryParse(tool["BrushID"]?.ToString(), out int id) && id > 0 && id < ProjectBrushes.Length)
                (brushShape, roundedEnds) = ProjectBrushes[id];
            widthTaper = ReadTaper(tool["WidthTaper"]?.ToString(), widthTaper);
            opacityTaper = ReadTaper(tool["TransparentTaper"]?.ToString(), opacityTaper);
        }

        private void WriteWorkspace(JObject state)
        {
            string PathOf(int id) => treeNodes.TryGetValue(id, out var node) ? WorkspacePath(node) : "";
            state["PaintLayer"] = PathOf(workspacePaint);
            state["MoveLayer"] = PathOf(artistPanel?.PersistentTransformTarget ?? workspaceMove);
            string name = ProjectTools[(int)paintTool];
            var tool = (string)state["ToolName"] == name ? state["Tool"] as JObject : null;
            if (tool == null) state["Tool"] = tool = new JObject();
            state["ToolName"] = name;
            tool["Size"] = brushWidth;
            if (!TargetsStroke || paintTool == PaintTool.Recolour)
            {
                var c = brushColor.linear;
                if (!WorkspaceColor(tool["Color"] as JArray, 0, out var previous) || previous != brushColor)
                    tool["Color"] = new JArray(c.r, c.g, c.b);
            }
            if (!TargetsStroke)
            {
                int id = Array.IndexOf(ProjectBrushes, (brushShape, roundedEnds));
                if (id > 0) tool["BrushID"] = id;
                tool["Opacity"] = brushOpacity;
                tool["DirectionalStroke"] = viewFade;
                if (paintTool == PaintTool.Brush)
                {
                    WriteTaper(tool, "TransparentTaper", opacityTaper);
                    WriteTaper(tool, "WidthTaper", widthTaper);
                }
            }
            else artistPanel?.WriteToolSettings(tool);
            if (originalSwatches != null && swatches.SequenceEqual(originalSwatches) && state["ColorPalette"] != null) return;
            var palette = new JArray();
            for (int i = 0; i < SwatchCount; ++i)
            {
                Color c = i < swatches.Count ? ((Color)swatches[i]).linear : new Color(.82f, .82f, .82f);
                palette.Add(c.r);
                palette.Add(c.g);
                palette.Add(c.b);
            }
            state["ColorPalette"] = palette;
        }

        private sealed partial class TimelinePanel
        {
            internal int PersistentTransformTarget => temporaryTarget ? -1 : transformLayer;

            internal void RestoreMoveTarget()
            {
                int id = owner.workspaceMove;
                if (id >= 0 && owner.treeNodes.TryGetValue(id, out var node) && node.Parent != null && !Locked(node))
                    SetTransformTarget(id);
            }

            private void RestoreToolSettings()
            {
                var tool = owner.workspaceTool;
                if (tool == null || ProjectTools[(int)owner.paintTool] != owner.workspaceToolName) return;
                if (tool["SelectInAllLayers"]?.Type == JTokenType.Boolean) allLayers = (bool)tool["SelectInAllLayers"];
                if (owner.paintTool == PaintTool.Recolour && int.TryParse(tool["BrushID"]?.ToString(), out int mode)
                    && Enum.IsDefined(typeof(BlendMode), mode))
                    colourMode = (BlendMode)mode;
                if (UsesPointSweep(owner.paintTool) && Component(tool["Opacity"], out float strength))
                    strengths[owner.paintTool] = strength;
                if (Component(tool["InnerSize"], out float core))
                {
                    if (owner.paintTool == PaintTool.Grab) grabCore = core;
                    if (owner.paintTool == PaintTool.Recolour) colourCore = core;
                }
            }

            internal void WriteToolSettings(JObject tool)
            {
                if (owner.paintTool == PaintTool.Selection) tool["SelectInAllLayers"] = allLayers;
                else tool["Opacity"] = Strength(owner.paintTool);
                if (owner.paintTool == PaintTool.Recolour) tool["BrushID"] = (int)colourMode;
                if (owner.paintTool == PaintTool.Grab || owner.paintTool == PaintTool.Recolour)
                    tool["InnerSize"] = InnerRadius;
            }
        }
    }
}
