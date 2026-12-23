using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;
using UnityEngine.XR;

namespace ImmPlayer
{
    public sealed partial class ImmLiveEditPanel
    {
        private sealed partial class TimelinePanel
        {
            private enum WorkspaceTab { Timeline, Tools, Colour, Document, Transform, Settings, Monitor, Performance, Empty }
            // Detaching a page selects the first docked page here. Shortcut positions are independent.
            private static readonly WorkspaceTab[] PageOrder = { WorkspaceTab.Colour, WorkspaceTab.Timeline,
                WorkspaceTab.Performance, WorkspaceTab.Tools, WorkspaceTab.Document, WorkspaceTab.Transform,
                WorkspaceTab.Settings, WorkspaceTab.Monitor };
            // UI Toolkit points at the shared 0.5 mm per point. Keep button sizes
            // consistent and give each page the space its controls need.
            private static readonly Vector2 TimelineSize = new Vector2(920, 560);
            private static readonly Vector2 FilesSize = new Vector2(740, 520);
            private static readonly Vector2 SettingsSize = new Vector2(600, 300);

            private static Vector2 PageSize(WorkspaceTab tab) => tab switch
            {
                WorkspaceTab.Tools => new Vector2(860, 680),
                WorkspaceTab.Colour => new Vector2(860, 740),
                WorkspaceTab.Document => FilesSize,
                WorkspaceTab.Transform => new Vector2(860, 500),
                WorkspaceTab.Settings => new Vector2(740, 406),
                WorkspaceTab.Monitor => new Vector2(860, 720),
                WorkspaceTab.Performance => new Vector2(780, 510),
                _ => TimelineSize
            };

            private static Vector2 MainSize(WorkspaceTab tab) => PageSize(tab) + new Vector2(0, 44);
            private void UpdatePageHandle(WorkspaceTab tab)
            {
                pageHandle.text = tab == WorkspaceTab.Empty ? "Pages" : tab.ToString();
            }

            private static void DrawGrip(MeshGenerationContext context)
            {
                var pen = context.painter2D;
                pen.strokeColor = context.visualElement.resolvedStyle.color;
                pen.lineWidth = 2;
                float y = context.visualElement.layout.height * 0.5f;
                pen.BeginPath();
                for (int i = -1; i <= 1; ++i)
                {
                    pen.MoveTo(new Vector2(12, y + i * 5));
                    pen.LineTo(new Vector2(26, y + i * 5));
                }
                pen.Stroke();
            }

            private void ResizeWorkspace(Vector2 size)
            {
                var document = surface.GetComponent<UIDocument>();
                if (document.worldSpaceSize == size) return;
                document.worldSpaceSize = size;
                panel.style.width = size.x;
                panel.style.height = size.y;
                pointer.SetMountHeight(size.y);
            }
            private readonly VisualElement timelineBody;
            private int timelineModeIndex;
            private bool TimelineVisible => activeTab == WorkspaceTab.Timeline || floating.ContainsKey(WorkspaceTab.Timeline);
            private VisualElement TabContent(WorkspaceTab tab) => tab switch
            {
                WorkspaceTab.Tools => brushBar,
                WorkspaceTab.Colour => picker,
                WorkspaceTab.Timeline => timelineBody,
                WorkspaceTab.Document => documentBody,
                WorkspaceTab.Transform => transformBody,
                WorkspaceTab.Settings => settingsBody,
                WorkspaceTab.Monitor => monitorBody,
                WorkspaceTab.Performance => performanceBody,
                _ => throw new ArgumentOutOfRangeException(nameof(tab))
            };
            private Label pageHandle;
            private readonly Dictionary<WorkspaceTab, ImmWorkspacePointer.Surface> floating = new();
            private bool ColourVisible => pickerOpen || floating.ContainsKey(WorkspaceTab.Colour);

            [Serializable]
            private sealed class Layout
            {
                public Pose main, tools, colour, timeline, document, transformPage, settings, monitor, performance;
            }
            private const string LayoutKey = "Imm.Editor.Workspace.v1";
            private bool layoutRestored;

            private void SaveLayout()
            {
                if (!owner.layoutOrigin.HasValue) return;
                if (!pointer.Pinned && floating.Count == 0)
                {
                    PlayerPrefs.DeleteKey(LayoutKey);
                    return;
                }
                Pose origin = owner.layoutOrigin.Value;
                var inverse = Quaternion.Inverse(origin.rotation);
                Pose Relative(Transform t) => new Pose(inverse * (t.position - origin.position), inverse * t.rotation);
                Pose Page(WorkspaceTab tab) => floating.TryGetValue(tab, out var item) ? Relative(item.Pose) : default;
                PlayerPrefs.SetString(LayoutKey, JsonUtility.ToJson(new Layout
                {
                    main = pointer.Pinned ? Relative(surface.transform) : default,
                    tools = Page(WorkspaceTab.Tools),
                    timeline = Page(WorkspaceTab.Timeline),
                    document = Page(WorkspaceTab.Document),
                    transformPage = Page(WorkspaceTab.Transform),
                    settings = Page(WorkspaceTab.Settings),
                    monitor = Page(WorkspaceTab.Monitor),
                    performance = Page(WorkspaceTab.Performance),
                    colour = Page(WorkspaceTab.Colour)
                }));
            }

            private void RestoreLayout()
            {
                if (layoutRestored || page != null || owner.view == null ||
                    !InputDevices.GetDeviceAtXRNode(XRNode.Head).TryGetFeatureValue(CommonUsages.isTracked, out bool tracked) ||
                    !tracked) return;
                var head = owner.view.transform;
                var forward = Vector3.ProjectOnPlane(head.forward, Vector3.up);
                if (forward.sqrMagnitude < 0.001f) return;
                owner.layoutOrigin ??= new Pose(head.position, Quaternion.LookRotation(forward));
                layoutRestored = true;
                if (!PlayerPrefs.HasKey(LayoutKey)) return;
                Layout layout;
                try { layout = JsonUtility.FromJson<Layout>(PlayerPrefs.GetString(LayoutKey)); }
                catch (ArgumentException) { PlayerPrefs.DeleteKey(LayoutKey); return; }
                if (layout == null) return;
                bool Valid(Pose p) => p.position.sqrMagnitude < 25 &&
                    Mathf.Abs(Quaternion.Dot(p.rotation, p.rotation) - 1) < 0.001f;
                void Place(Transform t, Pose pose)
                {
                    var world = pose.GetTransformedBy(owner.layoutOrigin.Value);
                    t.SetPositionAndRotation(world.position, world.rotation);
                }
                if (Valid(layout.main))
                {
                    pointer.SetPinned(true);
                    Place(surface.transform, layout.main);
                }
                void RestorePage(WorkspaceTab tab, Pose pose)
                {
                    if (!Valid(pose)) return;
                    ShowTab(tab);
                    Place(DetachPage(tab).Pose, pose);
                }
                RestorePage(WorkspaceTab.Tools, layout.tools);
                RestorePage(WorkspaceTab.Colour, layout.colour);
                RestorePage(WorkspaceTab.Timeline, layout.timeline);
                RestorePage(WorkspaceTab.Document, layout.document);
                RestorePage(WorkspaceTab.Transform, layout.transformPage);
                RestorePage(WorkspaceTab.Settings, layout.settings);
                RestorePage(WorkspaceTab.Monitor, layout.monitor);
                RestorePage(WorkspaceTab.Performance, layout.performance);
            }

            private void ResetPanels()
            {
                foreach (var tab in new List<WorkspaceTab>(floating.Keys)) DockPage(tab);
                CloseGuide();
                pointer.SetPinned(false);
                PlayerPrefs.DeleteKey(LayoutKey);
                if (page != null) ClosePage();
                else ShowTab(WorkspaceTab.Settings);
            }

            private ImmWorkspacePointer.Surface LiftPage()
            {
                if (page != null || activeTab == WorkspaceTab.Empty)
                    return null;
                return DetachPage(activeTab);
            }

            private ImmWorkspacePointer.Surface DetachPage(WorkspaceTab tab)
            {
                VisualElement content = TabContent(tab);
                var document = CreateSurface($"Workspace {tab}", PageSize(tab));
                var window = Element(document.rootVisualElement, "workspace");
                window.EnableInClassList("light", owner.preferences.Light);
                window.style.width = document.worldSpaceSize.x;
                window.style.height = document.worldSpaceSize.y;
                var top = Element(window, "bar");
                var label = new Label(tab.ToString());
                label.generateVisualContent += DrawGrip;
                label.AddToClassList("title");
                label.AddToClassList("floating-title");
                top.Add(label);
                if (tab == WorkspaceTab.Timeline)
                {
                    timelineModeIndex = header.IndexOf(mode);
                    top.Add(mode);
                }
                var close = Control(top, "×", () => DockPage(tab), dismiss: true);
                close.tooltip = "Return page to workspace";
                if (tab == WorkspaceTab.Document) documentClose = close;
                window.Add(content);
                if (tab == WorkspaceTab.Timeline) window.Add(timelineOptions);
                var item = pointer.Register(document.transform, window);
                item.GripHandle = label;
                floating.Add(tab, item);
                var next = WorkspaceTab.Empty;
                foreach (var candidate in PageOrder)
                    if (!floating.ContainsKey(candidate)) { next = candidate; break; }
                ShowTab(next);
                return item;
            }

            private void DockPage(WorkspaceTab tab)
            {
                if (!floating.Remove(tab, out var item)) return;
                pointer.Unregister(item);
                if (tab == WorkspaceTab.Document) documentClose = null;
                var content = TabContent(tab);
                if (tab == WorkspaceTab.Timeline)
                {
                    header.Insert(timelineModeIndex, mode);
                    workspaceFooter.Insert(workspaceFooter.IndexOf(feedback), timelineOptions);
                }
                panel.Insert(panel.IndexOf(workspaceFooter), content);
                item.Pose.gameObject.SetActive(false);
                UnityEngine.Object.Destroy(item.Pose.gameObject);
                if (page == null) ShowTab(tab);
                else content.style.display = DisplayStyle.None;
                SaveLayout();
            }
            private WorkspaceTab activeTab;

            private void ShowTab(WorkspaceTab tab)
            {
                if (floating.ContainsKey(tab)) { DockPage(tab); return; }
                activeTab = tab;
                ResizeWorkspace(MainSize(tab));
                if (pageHandle != null) UpdatePageHandle(tab);
                if (pageTabs != null) pageTabs.style.display = DisplayStyle.Flex;
                RefreshHeading();
                bool timeline = tab == WorkspaceTab.Timeline;
                if (pickerOpen && picker == null) BuildPicker();
                foreach (var candidate in PageOrder)
                {
                    bool detached = floating.ContainsKey(candidate);
                    var shortcut = shortcuts[candidate];
                    shortcut.EnableInClassList("primary", candidate == tab);
                    shortcut.EnableInClassList("detached", detached);
                    var body = TabContent(candidate);
                    if (body != null) body.style.display = candidate == tab || detached ? DisplayStyle.Flex : DisplayStyle.None;
                }
                if (ColourVisible)
                {
                    RefreshPicker();
                    RefreshSwatches();
                    RefreshBackgroundButton();
                }
                workspaceFooter.style.display = DisplayStyle.Flex;
                toolLayer.style.display = timeline ? DisplayStyle.None : DisplayStyle.Flex;
                timelineOptions.style.display = TimelineVisible ? DisplayStyle.Flex : DisplayStyle.None;
                mode.style.display = layerBar.style.display = list.style.display =
                    TimelineVisible ? DisplayStyle.Flex : DisplayStyle.None;
                if (TimelineVisible) LayoutTimeline();
                else
                {
                    LayoutDrawingBar(false);
                    exposureBar.style.display = zoomBar.style.display = transport.style.display =
                        ruler.style.display = needle.style.display = DisplayStyle.None;
                }
            }

            private Button pinButton;
            private readonly Dictionary<WorkspaceTab, Button> shortcuts = new();

            private static void DrawMountIcon(MeshGenerationContext context)
            {
                var button = context.visualElement;
                var pen = context.painter2D;
                bool pinned = button.ClassListContains("primary");
                pen.strokeColor = pinned ? new Color32(11, 33, 38, 255) : new Color32(223, 233, 237, 255);
                pen.lineWidth = 1.8f;
                var centre = new Vector2(17, button.layout.height * 0.5f);
                void Move(float x, float y) => pen.MoveTo(centre + new Vector2(x, y));
                void Line(float x, float y) => pen.LineTo(centre + new Vector2(x, y));
                pen.BeginPath();
                if (pinned)
                {
                    Move(-3, 10);
                    Line(-10, 1); Line(-8, -1); Line(-5, 2);
                    Line(-5, -8); Line(-2, -8); Line(-2, 0);
                    Move(-2, -7); Line(-2, -11); Line(1, -11); Line(1, 0);
                    Move(1, -8); Line(4, -8); Line(4, 1);
                    Move(4, -5); Line(7, -5); Line(7, 5); Line(4, 10); Line(-3, 10);
                }
                else
                {
                    Move(-6, -10); Line(6, -10); Line(4, -7); Line(4, -1);
                    Line(8, 3); Line(-8, 3); Line(-4, -1); Line(-4, -7); Line(-6, -10);
                    Move(0, 3); Line(0, 11);
                }
                pen.Stroke();
            }
            private GameObject readoutSurface;
            private VisualElement handReadout, handProgress;
            private Label handLayer, handFrame;
            private int handSlot = -1, handCount = -1;
            private long handTimelineFrame = -1;

            private UIDocument CreateSurface(string name, Vector2 size)
            {
                var host = new GameObject(name);
                host.SetActive(false);
                host.transform.SetPositionAndRotation(surface.transform.position, surface.transform.rotation);
                host.transform.localScale = surface.transform.localScale;
                var document = host.AddComponent<UIDocument>();
                document.worldSpaceSizeMode = WorldSpaceSizeMode.Fixed;
                document.worldSpaceSize = size;
                document.panelSettings = settings;
                host.SetActive(true);
                var root = document.rootVisualElement;
                root.pickingMode = PickingMode.Ignore;
                root.styleSheets.Add(Resources.Load<StyleSheet>("ImmTimeline"));
                return document;
            }

            private void BuildHandReadout()
            {
                var readout = CreateSurface("Animation hand readout", ImmWorkspacePointer.ReadoutSize);
                readoutSurface = readout.gameObject;
                var root = readout.rootVisualElement;
                handReadout = Element(root, "hand-readout");
                handReadout.pickingMode = PickingMode.Ignore;
                handReadout.style.display = DisplayStyle.None;
                handLayer = new Label { enableRichText = false, pickingMode = PickingMode.Ignore };
                handLayer.AddToClassList("hand-layer");
                handReadout.Add(handLayer);
                handFrame = new Label { pickingMode = PickingMode.Ignore };
                handFrame.AddToClassList("hand-frame");
                handReadout.Add(handFrame);
                handProgress = Element(handReadout, "hand-progress");
                handProgress.pickingMode = PickingMode.Ignore;
            }

            private void UpdateHandReadout()
            {
                pinButton.text = pointer.Pinned ? "To hand" : "Pin";
                pinButton.EnableInClassList("primary", pointer.Pinned);
                pinButton.tooltip = pointer.Pinned ? "Return panel to the non-dominant hand" : "Keep panel in place";
                if (!pointer.ShowHandReadout || !owner.treeNodes.TryGetValue(owner.selected, out var node))
                {
                    handReadout.style.display = DisplayStyle.None;
                    return;
                }
                var pose = pointer.HandSurface;
                readoutSurface.transform.SetPositionAndRotation(pose.position, pose.rotation);
                handReadout.style.display = DisplayStyle.Flex;
                handLayer.text = node.Info.Name;
                int count = owner.timelineData.TryGetValue(owner.selected, out var track) ? track.Drawings.Length : 0;
                int slot = count > 1 ? CurrentSlot() : -1;
                long current = FrameAt(PlayheadTime);
                if (slot == handSlot && count == handCount && current == handTimelineFrame) return;
                handTimelineFrame = current;
                handSlot = slot;
                handCount = count;
                handFrame.text = slot >= 0 ? $"F{current}   {slot + 1}/{count}" : $"F{current}";
                handProgress.style.display = slot >= 0 ? DisplayStyle.Flex : DisplayStyle.None;
                if (slot >= 0) handProgress.style.width = Length.Percent(100f * (slot + 1) / count);
            }
        }
    }
}
