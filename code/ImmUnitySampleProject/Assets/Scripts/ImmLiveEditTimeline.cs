using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using N = ImmPlayer.ImmLiveEditNative;

namespace ImmPlayer
{
    public sealed partial class ImmLiveEditPanel
    {
        private Rect timelineWindow, toolbarWindow;
        private Vector2 toolbarScroll, timelineToolbarScroll;
        private bool showAllTracks;
        private float timelineHeightFraction = 0.4f, inspectorWidth = 440, timelineNamesWidth = 320;
        private int workspaceResizeControl;
        private double timelineStart, timelineRange = 5, timelinePlayTime;
        private int scrubControl;
        private long? queuedTimelineSeekTicks;
        private ulong timelineSeekRequest;
        private long requestedTimelineSeekTicks;
        private bool revealTimelinePlayhead;
        private bool pauseBeforeTimelineSeek, timelinePauseRequested;
        private float timelineSeekDeadline;
        private const float RowHeight = 24;
        private readonly List<(LayerNode node, int depth, int property)> timelineRows = new List<(LayerNode, int, int)>();

        private bool OverPanel(Vector2 point) => window.Contains(point) || timelineWindow.Contains(point) || toolbarWindow.Contains(point);

        private void DrawWorkspace()
        {
            if (wrapped == null) wrapped = new GUIStyle(GUI.skin.label) { wordWrap = true };
            if (treeButton == null) treeButton = new GUIStyle(GUI.skin.button) { alignment = TextAnchor.MiddleLeft };
            float availableHeight = Mathf.Max(90, Screen.height - 210);
            float timelineHeight = Mathf.Clamp(Screen.height * timelineHeightFraction, Mathf.Min(190, availableHeight), availableHeight);
            toolbarWindow = new Rect(12, 12, Screen.width - 24, Screen.width < 1050 ? 118 : 100);
            timelineWindow = new Rect(12, Screen.height - timelineHeight - 12, Screen.width - 24, timelineHeight);
            float inspectorTop = toolbarWindow.yMax + 8;
            window = new Rect(12, inspectorTop, Mathf.Clamp(inspectorWidth, Mathf.Min(200, Screen.width - 24), Screen.width - 24), Mathf.Max(60, timelineWindow.y - inspectorTop - 8));
            DrawWorkspaceResize();
            Fill(toolbarWindow, new Color(0.11f, 0.12f, 0.14f));
            GUI.Box(toolbarWindow, GUIContent.none);
            GUILayout.BeginArea(new Rect(toolbarWindow.x + 8, toolbarWindow.y + 4, toolbarWindow.width - 16, toolbarWindow.height - 8));
            toolbarScroll = GUILayout.BeginScrollView(toolbarScroll, false, false);
            GUILayout.BeginVertical(GUILayout.MinWidth(Mathf.Max(1000, toolbarWindow.width - 40)));
            DrawToolbar();
            GUILayout.EndVertical();
            GUILayout.EndScrollView();
            GUILayout.EndArea();
            Fill(window, new Color(0.13f, 0.14f, 0.16f));
            window = GUILayout.Window(GetEntityId().GetHashCode(), window, DrawPanel, "Layer inspector");
            DrawTimeline();
            Fill(new Rect(timelineWindow.x + TimelineNamesWidth - 2, timelineWindow.y + 30, 3, timelineWindow.height - 52), new Color(0.3f, 0.36f, 0.42f));
        }

        private float TimelineNamesWidth => Mathf.Clamp(timelineNamesWidth, 160, Mathf.Max(160, Mathf.Min(600, timelineWindow.width * 0.55f)));

        private void DrawWorkspaceResize()
        {
            ResizeWorkspaceHandle(new Rect(timelineWindow.x, timelineWindow.y - 6, timelineWindow.width, 6), 0,
                "Drag to resize the timeline");
            ResizeWorkspaceHandle(new Rect(window.xMax, window.y, 6, window.height), 1,
                "Drag to resize the inspector");
            ResizeWorkspaceHandle(new Rect(timelineWindow.x + TimelineNamesWidth - 3, timelineWindow.y + 30, 6, timelineWindow.height - 52), 2,
                "Drag to resize layer names");
        }

        private void ResizeWorkspaceHandle(Rect handle, int axis, string tip)
        {
            int control = GUIUtility.GetControlID(173421 + axis, FocusType.Passive);
            Event input = Event.current;
#if UNITY_EDITOR
            UnityEditor.EditorGUIUtility.AddCursorRect(handle, axis == 0 ? UnityEditor.MouseCursor.ResizeVertical : UnityEditor.MouseCursor.ResizeHorizontal);
#endif
            Fill(handle, handle.Contains(input.mousePosition) || workspaceResizeControl == control
                ? new Color(0.4f, 0.55f, 0.7f) : new Color(0.2f, 0.23f, 0.27f));
            GUI.Label(handle, new GUIContent("", tip));
            if (input.type == EventType.MouseDown && input.button == 0 && GUIUtility.hotControl == 0 && handle.Contains(input.mousePosition))
            { GUI.FocusControl(null); workspaceResizeControl = control; GUIUtility.hotControl = control; input.Use(); }
            if (workspaceResizeControl != control || GUIUtility.hotControl != control) return;
            if (input.type == EventType.MouseDrag)
            {
                if (axis == 0) timelineHeightFraction = Mathf.Clamp01((Screen.height - 12 - input.mousePosition.y) / Screen.height);
                else if (axis == 1) inspectorWidth = Mathf.Clamp(input.mousePosition.x - window.x, Mathf.Min(200, Screen.width - 24), Screen.width - 24);
                else timelineNamesWidth = Mathf.Clamp(input.mousePosition.x - timelineWindow.x, 160, Mathf.Max(160, Mathf.Min(600, timelineWindow.width * 0.55f)));
                input.Use();
            }
            if (input.type == EventType.MouseUp && input.button == 0)
            { GUIUtility.hotControl = 0; workspaceResizeControl = 0; input.Use(); }
        }

        private void DrawToolbar()
        {
            GUILayout.BeginHorizontal();
            GUI.enabled = attached && !loading && !awaitingCommit && pending == 0 && (IsRootScope || TimelinePreviewActive);
            if (GUILayout.Button("Workspace", GUILayout.Width(120))) Run(ShowTimelinePanel);
            GUI.enabled = true;
            file = GUILayout.TextField(file, GUILayout.MinWidth(120));
#if UNITY_EDITOR
            if (GUILayout.Button("Browse", GUILayout.Width(64)))
            {
                string picked = UnityEditor.EditorUtility.OpenFilePanelWithFilters("Open IMM or Quill.json", "", new[] { "IMM or Quill.json", "imm,json" });
                if (!string.IsNullOrEmpty(picked)) file = picked;
            }
#endif
            GUI.enabled = !loading && pending == 0 && !awaitingCommit;
            if (GUILayout.Button("Load / Reload", GUILayout.Width(100))) BeginLoad();
            GUI.enabled = canSavePaint && attached && !loading && pending == 0 && !awaitingCommit;
            if (GUILayout.Button(new GUIContent("Save Copy", canSavePaint
                ? "Save edits to a new Quill project. Restore hidden base layers first. Animated visibility keys are supported."
                : "A matching native IMM plugin is required."), GUILayout.Width(80))) Run(SavePaintCopy);
            GUI.enabled = document != null || loading;
            if (GUILayout.Button("Unload", GUILayout.Width(60))) Unload();
            GUI.enabled = document != null && !loading && pending == 0 && !awaitingCommit;
            if (GUILayout.Button("Frame scene", GUILayout.Width(95))) FrameScene();
            if (GUILayout.Button(new GUIContent("Frame selected", "Fit the selected bounds and clip foreground artwork. Frame scene or Move to view restores normal clipping."), GUILayout.Width(105))) FrameSelected();
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            GUI.enabled &= (IsRootScope || TimelinePreviewActive) && timelineClockValid;
            if (GUILayout.Button("Play", GUILayout.Width(55))) Run(() => {
                if (TimelinePreviewActive) ControlTimelinePreview(2);
                else if ((timelineClock.flags & ClockActionHeld) != 0) document.Continue();
                else document.Resume();
            });
            if (GUILayout.Button("Pause", GUILayout.Width(55))) Run(() => { if (TimelinePreviewActive) ControlTimelinePreview(3); else document.Pause(); });
            if (GUILayout.Button("Restart", GUILayout.Width(65))) Run(() => { if (TimelinePreviewActive) { ControlTimelinePreview(1, 0); ControlTimelinePreview(2); } else document.Restart(); });
            if (GUILayout.Button("< frame", GUILayout.Width(65))) { Run(() => PauseAndSeekTimeline(Math.Max(0, timelinePlayTime - 1.0 / timelineFrameRate))); }
            if (GUILayout.Button("frame >", GUILayout.Width(65))) { Run(() => PauseAndSeekTimeline(timelinePlayTime + 1.0 / timelineFrameRate)); }
            seek = GUILayout.TextField(seek, GUILayout.Width(60));
            if (GUILayout.Button("Seek s", GUILayout.Width(60))) Run(() => SeekTimeline(Number(seek)));
            int index = Array.IndexOf(viewpoints, selectedViewpoint);
            GUI.enabled = document != null && !TimelinePreviewActive && viewpoints.Length > 0;
            if (GUILayout.Button("<", GUILayout.Width(26))) selectedViewpoint = viewpoints[(index - 1 + viewpoints.Length) % viewpoints.Length];
            GUILayout.Label($"View {Mathf.Max(0, index + 1)} / {viewpoints.Length}", GUILayout.Width(90));
            if (GUILayout.Button(">", GUILayout.Width(26))) selectedViewpoint = viewpoints[(index + 1) % viewpoints.Length];
            if (GUILayout.Button("Move to view", GUILayout.Width(100))) MoveToViewpoint();
            GUI.enabled = true;
            GUILayout.Label(status, GUILayout.MinWidth(100));
            GUILayout.EndHorizontal();
            DrawTimelineScopeToolbar();
        }

        private void CollectTimelineRows(LayerNode node, int depth)
        {
            if (!string.IsNullOrEmpty(filter) && !filteredNodes.Contains(node.Info.Id)) return;
            timelineRows.Add((node, depth, -1));
            if (InTimelineScope(node) && expandedKeyLayers.Contains(node.Info.Id) && timelineData.TryGetValue(node.Info.Id, out TimelineData data))
                for (int i = 0; i < channelIds.Length; i++)
                    if (ShowTimelineChannel(node.Info.Id, channelIds[i], data))
                        timelineRows.Add((node, depth + 1, channelIds[i]));
            if ((!node.Info.IsTimeline || node.Info.Id == timelineScope) &&
                (!string.IsNullOrEmpty(filter) || !collapsedNodes.Contains(node.Info.Id)))
                foreach (var child in node.Children) CollectTimelineRows(child, depth + 1);
        }

        private bool ShowTimelineChannel(int layer, int property, TimelineData data)
        {
            data.Keys.TryGetValue(property, out N.Key[] keys);
            if (showAllTracks) return (keys != null && keys.Length > 0) || CanEditTimelineChannel(layer, property);
            if (keys == null || keys.Length == 0) return false;
            if (keys.Length != 1 || SequenceTick(keys[0].seconds) != 0) return true;
            N.Key key = keys[0];
            N.Properties baseline = data.Canonical;
            // Only suppress an exact, trivial default. Timed keys and actions
            // remain visible even when their numeric payload happens to be zero.
            switch (property)
            {
                case 0: return key.boolean != baseline.visible;
                case 1: return key.value != baseline.opacity;
                case 5: return key.doubleValue != 1;
                case 7: return key.boolean != 0 ? data.Repeat != 0 : data.Repeat != 1;
                case 8: return key.ticks != 0;
                case 9:
                    return key.tx != baseline.tx || key.ty != baseline.ty || key.tz != baseline.tz ||
                        key.qx != baseline.qx || key.qy != baseline.qy || key.qz != baseline.qz || key.qw != baseline.qw ||
                        key.scale != baseline.scale || key.flip != baseline.flip;
                default: return true;
            }
        }

        private void DrawTimeline()
        {
            Fill(timelineWindow, new Color(0.11f, 0.12f, 0.14f));
            GUI.Box(timelineWindow, GUIContent.none);
            GUI.BeginGroup(timelineWindow);
            float namesWidth = TimelineNamesWidth;
            float tracksWidth = Mathf.Max(50, timelineWindow.width - namesWidth - 20);
            float toolbarWidth = Mathf.Max(1740, namesWidth + 1490);
            float headerExtra = timelineWindow.width < toolbarWidth ? 20 : 0;
            timelineToolbarScroll = GUI.BeginScrollView(new Rect(0, 0, timelineWindow.width, 30 + headerExtra), timelineToolbarScroll,
                new Rect(0, 0, Math.Max(toolbarWidth, timelineWindow.width - 1), 28), false, false);
            GUI.Label(new Rect(8, 4, 76, 22), "Timeline");
            GUI.enabled = attached && !loading;
            string nextFilter = GUI.TextField(new Rect(84, 4, Mathf.Max(80, namesWidth - 92), 22), filter);
            if (nextFilter != filter) { filter = nextFilter; FilterTree(); }
            if (GUI.Button(new Rect(namesWidth, 4, 70, 22), "Expand")) collapsedNodes.Clear();
            if (GUI.Button(new Rect(namesWidth + 74, 4, 70, 22), "Collapse"))
                foreach (var pair in treeNodes) if (pair.Value.Children.Count > 0) collapsedNodes.Add(pair.Key);
            if (GUI.Button(new Rect(namesWidth + 148, 4, 70, 22), "Refresh")) Run(Refresh);
            if (GUI.Button(new Rect(namesWidth + 228, 4, 28, 22), "+")) timelineRange = Math.Max(0.125, timelineRange / 2);
            if (GUI.Button(new Rect(namesWidth + 260, 4, 28, 22), "−")) timelineRange = Math.Min(3600, timelineRange * 2);
            if (GUI.Button(new Rect(namesWidth + 296, 4, 28, 22), "<")) timelineStart = Math.Max(0, timelineStart - timelineRange);
            if (GUI.Button(new Rect(namesWidth + 328, 4, 28, 22), ">")) timelineStart += timelineRange;
            if (GUI.Button(new Rect(namesWidth + 364, 4, 50, 22), "Home")) timelineStart = 0;
            GUI.enabled = true;
            double playTime = timelinePlayTime;
            if (followPlayhead && timelineClockValid && (timelineClock.flags & ClockActive) != 0 && document != null && attached && document.IsPlaying() &&
                (playTime < timelineStart || playTime > timelineStart + timelineRange))
                timelineStart = Math.Floor(playTime / timelineRange) * timelineRange;
            if (GUI.Button(new Rect(namesWidth + 420, 4, 52, 22), "Fit")) FitTimeline();
            followPlayhead = GUI.Toggle(new Rect(namesWidth + 480, 4, 75, 22), followPlayhead, "Follow");
            snapKeys = GUI.Toggle(new Rect(namesWidth + 560, 4, 70, 22), snapKeys, "Snap");
            GUI.Label(new Rect(namesWidth + 630, 4, 175, 22), timelineClockValid ? $"{playTime:F3} s / {timelineFrameRate} fps" : "Clock unavailable");
            GUI.enabled = attached && PreviewCanEditSelected && timelineClockValid && (timelineClock.flags & ClockActive) != 0 && pending == 0 && !awaitingCommit &&
                treeNodes.TryGetValue(selected, out LayerNode selectedNode) && InTimelineScope(selectedNode) && CanEditTimelineChannel(selected, channelIds[keyChannel]);
            bool canEditKey = GUI.enabled;
            GUI.enabled &= channelIds[keyChannel] != 6 || CanReplaceTimelineKey(selected,
                new N.Key { property = 6, interpolation = 0, seconds = SnapTime(playTime), ticks = keyAction });
            if (GUI.Button(new Rect(namesWidth + 810, 4, 70, 22), "Set key"))
            { keyTime = SnapTime(playTime).ToString("0.######", CultureInfo.InvariantCulture); Submit("Set key", SetKey); }
            GUI.enabled = canEditKey && selectedTimelineKey.HasValue && CanEditTimelineKey(selectedKeyLayer, selectedTimelineKey.Value);
            if (GUI.Button(new Rect(namesWidth + 884, 4, 80, 22), "Delete key")) DeleteTimelineKey();
            GUI.enabled = true;
            DrawTimelineHistory(namesWidth + 972);
            DrawTimelineClipboard(namesWidth + 1144);
            bool nextShowAll = GUI.Toggle(new Rect(namesWidth + 1344, 4, 140, 22), showAllTracks,
                new GUIContent("Show all tracks", "Show empty channels and single time-zero keys matching the layer's defaults. No keys are removed."));
            if (nextShowAll != showAllTracks)
            {
                showAllTracks = nextShowAll;
                selectedTimelineKey = null;
            }
            GUI.EndScrollView();
            GUI.BeginGroup(new Rect(0, headerExtra, timelineWindow.width, timelineWindow.height - headerExtra));
            GUI.Label(new Rect(8, 30, namesWidth - 12, 22), $"Layers ({layers.Length}) / drawing frames");
            Fill(new Rect(namesWidth, 30, tracksWidth, 24), new Color(0.12f, 0.13f, 0.15f));
            double step = Math.Pow(10, Math.Floor(Math.Log10(timelineRange / 8)));
            if (timelineRange / step > 16) step *= 5;
            else if (timelineRange / step > 8) step *= 2;
            for (double time = Math.Ceiling(timelineStart / step) * step; time <= timelineStart + timelineRange; time += step)
            {
                float x = namesWidth + (float)((time - timelineStart) / timelineRange) * tracksWidth;
                GUI.Label(new Rect(x + 3, 30, 82, 22), $"{time:0.###} s");
            }
            timelineRows.Clear();
            LayerNode scope = ScopeNode;
            if (scope != null && scope.Parent != null)
                foreach (var child in scope.Children) CollectTimelineRows(child, 0);
            else foreach (var root in treeRoots) CollectTimelineRows(root, 0);
            var body = new Rect(0, 54, timelineWindow.width - 4, Math.Max(1, timelineWindow.height - headerExtra - 78));
            var content = new Rect(0, 0, timelineWindow.width - 22, Math.Max(body.height - 1, timelineRows.Count * RowHeight));
            timelineBodyHasMouse = body.Contains(Event.current.mousePosition);
            layerScroll = GUI.BeginScrollView(body, layerScroll, content, false, false);
            for (int i = 0; i < timelineRows.Count; i++)
            {
                var (node, depth, property) = timelineRows[i];
                float y = i * RowHeight;
                if (y + RowHeight < layerScroll.y || y > layerScroll.y + body.height) continue;
                Fill(new Rect(0, y, content.width, RowHeight), selected == node.Info.Id ? new Color(0.19f, 0.31f, 0.43f) :
                    i % 2 == 0 ? new Color(0.19f, 0.20f, 0.22f) : new Color(0.16f, 0.17f, 0.19f));
                float indent = Math.Min(depth * 16, namesWidth - 130);
                bool nestedTimeline = node.Info.IsTimeline && node.Info.Id != timelineScope;
                string treeIcon = nestedTimeline ? "↳" : node.Children.Count > 0 ? (collapsedNodes.Contains(node.Info.Id) ? "▶" : "▼") : expandedKeyLayers.Contains(node.Info.Id) ? "−" : "+";
                if (property == -1 && GUI.Button(new Rect(6 + indent, y + 2, 20, 20), new GUIContent(treeIcon, nestedTimeline ? "Open local timeline" : "Expand or collapse")))
                {
                    if (nestedTimeline) OpenTimelineScope(node.Info.Id);
                    else if (node.Children.Count > 0) { if (!collapsedNodes.Add(node.Info.Id)) collapsedNodes.Remove(node.Info.Id); }
                    else if (!expandedKeyLayers.Add(node.Info.Id)) expandedKeyLayers.Remove(node.Info.Id);
                }
                string name = property >= 0 ? channels[Array.IndexOf(channelIds, property)] : string.IsNullOrEmpty(node.Info.Name) ? "(unnamed)" : node.Info.Name;
                if (GUI.Button(new Rect(30 + indent, y + 2, namesWidth - indent - 36 - (property == -1 && node.Info.PaintNumFrames > 0 ? 60 : 0), 20), new GUIContent(name, node.Info.FullName), treeButton))
                { selected = node.Info.Id; expandedKeyLayers.Add(selected); if (property >= 0) keyChannel = Array.IndexOf(channelIds, property); selectedTimelineKey = null; Run(ReadSelected); }
                for (double time = Math.Ceiling(timelineStart / step) * step; time <= timelineStart + timelineRange; time += step)
                {
                    float x = namesWidth + (float)((time - timelineStart) / timelineRange) * tracksWidth;
                    Fill(new Rect(x, y, 1, RowHeight), new Color(0.27f, 0.28f, 0.30f));
                }
                Event rowInput = Event.current;
                if (timelineBodyHasMouse && rowInput.type == EventType.MouseDown && rowInput.button == 0 &&
                    new Rect(namesWidth, y, tracksWidth, RowHeight).Contains(rowInput.mousePosition))
                {
                    selectedTimelineKey = null;
                    selected = node.Info.Id; expandedKeyLayers.Add(selected);
                    if (property >= 0) keyChannel = Array.IndexOf(channelIds, property);
                    Run(ReadSelected);
                    if (timelineData.TryGetValue(selected, out TimelineData clickedData) && InTimelineScope(node) && clickedData.Drawings.Length > 0)
                    {
                        if (clickedData.FrameRate > 0) timelineFrameRate = (int)clickedData.FrameRate;
                        double seconds = timelineStart + Mathf.Clamp01((rowInput.mousePosition.x - namesWidth) / tracksWidth) * timelineRange;
                        if (TrySampleSequence(node, clickedData, SequenceTick(SnapTime(seconds)), out int slot, out _, out _))
                            frame = slot.ToString(CultureInfo.InvariantCulture);
                    }
                }
                if (property >= 0) DrawKeys(node, property, y, namesWidth, tracksWidth);
                else if (timelineData.TryGetValue(node.Info.Id, out TimelineData data))
                {
                    if (InTimelineScope(node)) DrawProjectedSequence(node, data, y, namesWidth, tracksWidth);
                    string detail = data.Frames > 0 ? $"{data.Frames}f @ {data.FrameRate} fps · {(data.Repeat == 0 ? "loop" : $"repeat {data.Repeat}")}" :
                        nestedTimeline ? $"Timeline · {data.Duration:0.###} s · open ↳" : node.Info.Type.ToString();
                    if (data.Frames == 0) GUI.Label(new Rect(namesWidth + 8, y + 2, 270, 20), detail);
                    else GUI.Label(new Rect(namesWidth - 60, y + 2, 54, 20), new GUIContent($"{data.Frames}f", detail));
                }
            }
            GUI.EndScrollView();
            if (timelineData.TryGetValue(timelineScope, out TimelineData scopeData) && scopeData.Duration > 0 &&
                scopeData.Duration >= timelineStart && scopeData.Duration <= timelineStart + timelineRange)
            {
                float endX = namesWidth + (float)((scopeData.Duration - timelineStart) / timelineRange) * tracksWidth;
                Fill(new Rect(endX, 30, 1, timelineWindow.height - headerExtra - 54), new Color(0.55f, 0.65f, 0.7f));
                GUI.Label(new Rect(Mathf.Min(endX + 4, timelineWindow.width - 100), 30, 96, 22),
                    new GUIContent("End", $"Composition duration: {scopeData.Duration:0.######} s"));
            }
            if (timelineClockValid && (timelineClock.flags & ClockActive) != 0 && playTime >= timelineStart && playTime <= timelineStart + timelineRange)
            {
                float x = namesWidth + (float)((playTime - timelineStart) / timelineRange) * tracksWidth;
                Fill(new Rect(x, 30, 2, timelineWindow.height - headerExtra - 54), new Color(1, 0.36f, 0.25f));
            }
            string editReason = TimelineReadOnlyReason(selected, channelIds[keyChannel]);
            if (editReason.Length == 0 && selectedTimelineKey.HasValue && !CanEditTimelineKey(selectedKeyLayer, selectedTimelineKey.Value))
                editReason = "This imported action is not editable on this layer.";
            GUI.Label(new Rect(8, timelineWindow.height - headerExtra - 22, timelineWindow.width - 16, 20),
                editReason.Length > 0 ? $"Read-only: {editReason} Existing keys remain readable and copyable." :
                $"Ruler: scrub · Squares: select/drag keys · Blue: authored drawing exposure (white: change; grey: dense summary) · Range {timelineStart:0.###}–{timelineStart + timelineRange:0.###} s. {timelineReadError}");
            var scrubArea = new Rect(namesWidth, 30, tracksWidth, timelineWindow.height - headerExtra - 54);
            int control = GUIUtility.GetControlID(FocusType.Passive);
            Event input = Event.current;
            if (document != null && !loading && (IsRootScope || TimelinePreviewActive) && input.type == EventType.MouseDown && input.button == 0 && scrubArea.Contains(input.mousePosition))
            { GUI.FocusControl(null); scrubControl = control; GUIUtility.hotControl = control; ScrubAt(input.mousePosition.x, namesWidth, tracksWidth); input.Use(); }
            else if (scrubControl != 0 && GUIUtility.hotControl == scrubControl)
            {
                if (input.type == EventType.MouseDrag)
                {
                    if (draggingKey) draggedKeyTime = SnapTime(timelineStart + Mathf.Clamp01((input.mousePosition.x - namesWidth) / tracksWidth) * timelineRange);
                    else ScrubAt(input.mousePosition.x, namesWidth, tracksWidth);
                    input.Use();
                }
                else if (input.type == EventType.MouseUp)
                {
                    if (draggingKey) MoveTimelineKey(draggedKeyTime);
                    ReleaseTimelineCapture(); input.Use();
                }
            }
            GUI.EndGroup();
            GUI.EndGroup();
        }

        private void ReleaseTimelineCapture()
        {
            if (workspaceResizeControl != 0 && GUIUtility.hotControl == workspaceResizeControl) GUIUtility.hotControl = 0;
            workspaceResizeControl = 0;
            if (scrubControl != 0 && GUIUtility.hotControl == scrubControl) GUIUtility.hotControl = 0;
            scrubControl = 0; draggingKey = false;
        }

        private void OnApplicationFocus(bool focused)
        { if (!focused) ReleaseTimelineCapture(); }

        private static void Fill(Rect rect, Color color)
        {
            Color previous = GUI.color; GUI.color = color;
            GUI.DrawTexture(rect, Texture2D.whiteTexture); GUI.color = previous;
        }

        private void ScrubAt(float x, float namesWidth, float tracksWidth) =>
            Run(() => PauseAndSeekTimeline(SnapTime(timelineStart + Mathf.Clamp01((x - namesWidth) / tracksWidth) * timelineRange)));

        private void PauseAndSeekTimeline(double seconds)
        {
            SeekTimeline(seconds);
            pauseBeforeTimelineSeek = !TimelinePreviewActive;
        }

        private void UpdateTimelinePlayback()
        {
            if (timelineSeekRequest != 0 && attached && !loading && document != null &&
                document.TryGetSpawnAreaSnapshot(null, out SpawnAreaSnapshot snapshot))
            {
                if (snapshot.IsComplete(timelineSeekRequest))
                { timelineSeekRequest = 0; revealTimelinePlayhead = true; }
                else if (snapshot.requestedCommand != timelineSeekRequest || Time.unscaledTime > timelineSeekDeadline)
                {
                    timelineSeekRequest = 0;
                    if (!queuedTimelineSeekTicks.HasValue) artistPanel?.CancelLineSeek();
                }
            }
            if (!queuedTimelineSeekTicks.HasValue || !attached || loading || document == null || pending != 0 || awaitingCommit) return;
            if (Time.unscaledTime > timelineSeekDeadline)
            {
                queuedTimelineSeekTicks = null; pauseBeforeTimelineSeek = false; timelinePauseRequested = false;
                artistPanel?.CancelLineSeek();
                Log("Seek could not be accepted while playback was busy. Retry when ready.");
                return;
            }
            // An authored stop reports no playback, but seeking releases that stop.
            // Establish a user pause before seeking so the next frame stays put.
            if (pauseBeforeTimelineSeek && (document.IsPlaying() ||
                (!timelinePauseRequested && (timelineClock.flags & ClockActionHeld) != 0)))
            {
                if (!timelinePauseRequested) { document.Pause(); timelinePauseRequested = true; }
                return;
            }
            ulong request = document.RequestSetTime(queuedTimelineSeekTicks.Value, 0);
            if (request == 0) return;
            timelineSeekRequest = request;
            requestedTimelineSeekTicks = queuedTimelineSeekTicks.Value;
            queuedTimelineSeekTicks = null; pauseBeforeTimelineSeek = false; timelinePauseRequested = false;
        }

        private void SeekTimeline(double seconds)
        {
            if (document == null || double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds < 0)
                throw new ArgumentException("Seek time must be finite and nonnegative.");
            if (!IsRootScope && !TimelinePreviewActive) throw new InvalidOperationException("Open local preview to seek this timeline independently.");
            long ticks = checked((long)Math.Round(seconds * 12600, MidpointRounding.AwayFromZero));
            if (!timelineClockValid) throw new InvalidOperationException("Wait for the timeline clock to become ready.");
            long occurrence = RootOccurrenceTick(timelineClock, ticks);
            if (TimelinePreviewActive)
            {
                ControlTimelinePreview(1, occurrence);
                revealTimelinePlayhead = true;
            }
            else queuedTimelineSeekTicks = occurrence;
            timelineSeekDeadline = Time.unscaledTime + 5;
            seek = seconds.ToString("0.###", CultureInfo.InvariantCulture);
            keyTime = (ticks / 12600.0).ToString("R", CultureInfo.InvariantCulture);
        }
    }
}
