using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using UnityEngine.UIElements;
using UnityEngine.XR;

namespace ImmPlayer
{
    public sealed partial class ImmLiveEditPanel
    {
        private TimelinePanel artistPanel;

        [SerializeField, Tooltip("Keep the horizon level when using the grips to navigate.")]
        private bool restrictRotationToYaw;
        private ImmWorkspaceNavigation navigation = new();
        private bool recallPressed;

        private void ResetWorkspaceView()
        {
            navigation = new ImmWorkspaceNavigation();
            document.SetTransform(navigation.View);
        }
        // An eye toggle is a session mask. It leaves visibility keys and saved content intact.
        private readonly HashSet<int> workspaceHidden = new();
        private readonly HashSet<int> workspaceLocked = new();
        private readonly HashSet<int> workspaceBoxes = new();
        private XRNode ToolHand => leftHanded ? XRNode.LeftHand : XRNode.RightHand;

        private Pose? layoutOrigin;

        private void ShowTimelinePanel()
        {
            CloseTimelinePanel();
            ReleaseTimelineCapture();
            artistPanel = new TimelinePanel(this);
        }

        private void CloseTimelinePanel()
        {
            artistPanel?.Dispose();
            artistPanel = null;
        }

        private void LateUpdate()
        {
            if (attached && XRSettings.isDeviceActive)
            {
                // A small document can attach before the OpenXR session starts.
                if (startInWorkspace && artistPanel != null && !artistPanel.IsSpatial && view != null)
                    Run(ShowTimelinePanel);
                if (view != null)
                {
                    var rig = view.transform.parent;
                    bool left = ImmWorkspaceNavigation.ReadGrip(XRNode.LeftHand, rig, out var a, out float ls);
                    bool right = ImmWorkspaceNavigation.ReadGrip(XRNode.RightHand, rig, out var b, out float rs);
                    float stick = left ? ls : rs;
                    if ((navigation.Grabbing || artistPanel == null ||
                        !artistPanel.RouteGrip(left, a, right, b, stick)) &&
                        navigation.Apply(left, a, right, b, stick, Time.unscaledDeltaTime, restrictRotationToYaw))
                        document.SetTransform(navigation.View);
                }
                var hand = InputDevices.GetDeviceAtXRNode(ToolHand);
                hand.TryGetFeatureValue(CommonUsages.secondaryButton, out bool recall);
                if (recall && !recallPressed && (artistPanel == null || !visible) && !loading && pending == 0 && !awaitingCommit &&
                    (IsRootScope || TimelinePreviewActive))
                {
                    visible = true;
                    Run(ShowTimelinePanel);
                }
                recallPressed = recall;
            }
            if (artistPanel == null) return;
            if (!attached) { CloseTimelinePanel(); return; }
            artistPanel.Update(visible);
        }

        // Use the same clock, scope, native seek queue and exposure projection as the inspector.
        private sealed partial class TimelinePanel : IDisposable
        {
            private const int DefaultNameWidth = 388;
            private ImmBrushGrid brushGrid;
            private int nameWidth = DefaultNameWidth;
            private readonly ImmLiveEditPanel owner;
            private readonly PanelSettings settings;
            private readonly GameObject surface;
            private readonly VisualElement panel, header, ruler, needle, transport, zoomBar, zoomSlider;
            private readonly Button earlier, later, previousDrawing, nextDrawing;
            private const double MinRange = 1.0 / 60;
            private double fullRange;
            private readonly Label title;
            private readonly Button clock;
            private bool showFrameNumbers;
            private readonly Button play, mode;
            private readonly ListView list;
            private readonly ImmWorkspacePointer pointer;
            internal bool IsSpatial => pointer != null;
            private double shownStart, shownRange;
            private bool fitOnFirstClock;
            private readonly List<(LayerNode node, int depth)> rows = new();
            private readonly HashSet<int> folded = new();
            private readonly Label[] ticks = new Label[16];
            private int rulerRate;
            private bool layersOnly;
            private int lastSelection = -1;
            private long lastFrame = -1;

            internal TimelinePanel(ImmLiveEditPanel owner)
            {
                this.owner = owner;
                bool spatial = XRSettings.isDeviceActive && owner.view != null;
                surface = new GameObject("Animation workspace");
                surface.SetActive(false);
                settings = ScriptableObject.CreateInstance<PanelSettings>();
                settings.themeStyleSheet = Resources.Load<ThemeStyleSheet>("ImmTimelineTheme");
                var document = surface.AddComponent<UIDocument>();
                if (spatial)
                {
                    settings.renderMode = PanelRenderMode.WorldSpace;
                    document.worldSpaceSizeMode = WorldSpaceSizeMode.Fixed;
                    document.worldSpaceSize = new Vector2(920, 560);
                    // World-space UI Toolkit uses 100 points per metre before transform scaling.
                    surface.transform.localScale = Vector3.one * 0.05f;
                }
                else
                {
                    settings.scaleMode = PanelScaleMode.ScaleWithScreenSize;
                    settings.referenceResolution = new Vector2Int(1280, 720);
                    settings.match = 0;
                }
                document.panelSettings = settings;
                surface.SetActive(true);
                var root = document.rootVisualElement;
                root.pickingMode = PickingMode.Ignore;
                root.styleSheets.Add(Resources.Load<StyleSheet>("ImmTimeline"));
                panel = Element(root, "workspace");
                panel.style.position = Position.Absolute;
                panel.style.left = panel.style.bottom = spatial ? 0 : 16;
                panel.style.width = spatial ? 920 : 960;
                panel.style.height = spatial ? document.worldSpaceSize.y : 320;

                header = Element(panel, "bar");
                title = new Label("LAYERS");
                title.AddToClassList("title");
                var layerHeading = Element(header, "bar");
                layerHeading.style.flexGrow = 1;
                layerHeading.Add(title);
                resetTransform = Control(layerHeading, "", () => SetTransformTarget(-1));
                resetTransform.generateVisualContent += PaintTransform;
                resetTransform.AddToClassList("primary");
                resetTransform.tooltip = "Clear layer transform target";
                resetTransform.style.display = DisplayStyle.None;
                if (spatial)
                {
                    timelineTab = Control(header, "Timeline", () => ShowTab(WorkspaceTab.Timeline));
                    timelineTab.AddToClassList("primary");
                    BuildBrushBar();
                    Control(header, "View…", OpenViewPage);
                }
                documentActions = spatial ? Element(panel, "bar") : header;
                if (spatial)
                {
                    documentActions.style.position = Position.Absolute;
                    documentActions.style.left = 8;
                    documentActions.style.top = 4;
                }
                Control(documentActions, "Open", () => OpenFiles(false));
                if (spatial)
                {
                    var quick = Control(documentActions, "Quick copy", QuickCopy);
                    quick.tooltip = "Save a new timestamped IMM copy in the last chosen folder";
                    quick.SetEnabled(owner.canSavePaint);
                }
                Control(documentActions, spatial ? "Save as…" : "Save copy", () => OpenFiles(true)).SetEnabled(owner.canSavePaint);
                if (spatial) Control(documentActions, "Quit", ConfirmQuit);
                mode = Control(header, "Layers only", ToggleMode);
                if (spatial) Control(header, "Inspector", OpenLayerInspector);
                else Control(header, "Inspector", owner.CloseTimelinePanel);
                if (spatial) Control(header, "?", ToggleHelp);
                timelineBody = spatial ? new VisualElement() : panel;
                if (spatial)
                {
                    timelineBody.style.flexGrow = 1;
                    panel.Add(timelineBody);
                }
                transport = Element(timelineBody, "bar");
                transport.AddToClassList("frame-tools");
                Control(transport, "«", () => JumpToStartMarker(false)).tooltip = "Previous Start or beginning";
                previousDrawing = Control(transport, "‹ Drawing", () => StepDrawing(-1));
                Control(transport, "−1f", () => Step(-1));
                play = Control(transport, "Play", TogglePlayback);
                play.AddToClassList("primary");
                recordButton = Control(transport, "Rec", ToggleRecording);
                recordButton.tooltip = "Record a layer transform or opacity change";
                recordButton.style.display = spatial ? DisplayStyle.Flex : DisplayStyle.None;
                recordButton.SetEnabled(false);
                Control(transport, "+1f", () => Step(1));
                nextDrawing = Control(transport, "Drawing ›", () => StepDrawing(1));
                Control(transport, "»", () => JumpToStartMarker(true)).tooltip = "Next Start or end";
                clock = Control(transport, "", ToggleClock);
                clock.AddToClassList("title");
                clock.tooltip = "Show frame numbers on the clock and ruler";
                rateLabel = new ImmWorkspacePointer.Stepper(direction => owner.Run(() => ChangeRate(direction)));
                rateLabel.tooltip = "Global FPS · Stick up/down or scroll to change animation speed";
                transport.Add(rateLabel);
                rangeButton = Control(transport, "Range", ToggleRange);
                earlier = Control(transport, "‹", () => SetWindow(owner.timelineStart - shownRange, shownRange));
                later = Control(transport, "›", () => SetWindow(owner.timelineStart + shownRange, shownRange));
                earlier.tooltip = "Earlier";
                later.tooltip = "Later";
                Control(transport, "Fit", () => SetWindow(0, fullRange));

                var scaleRow = Element(timelineBody, "timeline-scale");
                zoomBar = Element(scaleRow, "bar");
                zoomBar.AddToClassList("zoom");
                zoomBar.style.width = nameWidth;
                zoomBar.Add(new Label("Zoom"));
                Control(zoomBar, "−", () => Zoom(shownRange * 2));
                zoomSlider = Element(zoomBar, "scale");
                zoomSlider.generateVisualContent += PaintZoom;
                BindDrag(zoomSlider, value => Zoom(fullRange * Math.Pow(MinRange / fullRange, Mathf.Clamp01(value))));
                Control(zoomBar, "+", () => Zoom(shownRange / 2));
                BuildTimelineDivider();

                ruler = Element(scaleRow, "ruler");
                ruler.style.flexGrow = 1;
                ruler.style.height = 36;
                ruler.RegisterCallback<GeometryChangedEvent>(e =>
                {
                    if (shownRange > 0 && e.newRect.width > 0 && e.oldRect.width != e.newRect.width) UpdateRuler();
                });
                for (int i = 0; i < ticks.Length; i++)
                {
                    ticks[i] = new Label { pickingMode = PickingMode.Ignore };
                    ticks[i].AddToClassList("tick");
                    ruler.Add(ticks[i]);
                }
                BindScrub(ruler);
                list = new ListView(rows, 42, MakeRow, BindRow) { selectionType = SelectionType.None };
                list.style.flexGrow = 1;
                var scrollView = list.Q<ScrollView>();
                if (spatial)
                {
                    owner.document.SetTransform(owner.navigation.View);
                    BuildHandReadout(document);
                    pointer = new ImmWorkspacePointer(owner.view.transform.parent, surface.transform, panel, scrollView, owner.ToolHand)
                        { PivotInput = PivotInput, CancelPivot = CancelPivot, ToggleGimbal = ToggleGimbal,
                          Paint = PaintInput, CancelPaint = CancelPaint, ToolStick = UpdateToolStick, FrameStick = UpdateFrameStick, Selecting = () => sweeping, ToggleHelp = ToggleHelp, ToggleSelection = toggleSelection, Erase = QuickErase, Pick = PickColour };
                }
                scrollView.verticalScrollerVisibility = ScrollerVisibility.Hidden;
                timelineBody.Add(list);
                BuildLayerBar();
                BuildExposureBar();
                BuildRange();
                if (spatial)
                {
                    BuildWorkspaceFooter();
                    panel.style.paddingTop = 52;
                    pageHandle = new Label("Timeline");
                    pageHandle.AddToClassList("page-handle");
                    panel.Add(pageHandle);
                    pointer.LiftPage = LiftPage;
                    pointer.LayoutChanged = SaveLayout;
                    pointer.Haptics = PlayerPrefs.GetInt(HapticsKey, 1) != 0;
                    var preferences = Control(panel, "Settings", OpenSettings);
                    settingsButton = preferences;
                    preferences.style.position = Position.Absolute;
                    preferences.style.top = 4;
                    preferences.style.right = 128;
                    preferences.tooltip = "Drawing hand, button feedback and panel layout";
                    pinButton = Control(panel, "Pin", () =>
                    {
                        pointer.SetPinned(!pointer.Pinned);
                        SaveLayout();
                    });
                    pinButton.style.position = Position.Absolute;
                    pinButton.style.top = 4;
                    pinButton.style.right = 8;
                    pinButton.style.width = 114;
                    pinButton.style.paddingLeft = 31;
                    pinButton.generateVisualContent += DrawMountIcon;
                }
                needle = Element(timelineBody, "needle");
                needle.pickingMode = PickingMode.Ignore;
                scaleRow.RegisterCallback<GeometryChangedEvent>(e => needle.style.top = e.newRect.y);
                layerBar.RegisterCallback<GeometryChangedEvent>(e =>
                {
                    if (e.newRect.height > 0) needle.style.bottom = timelineBody.layout.height - e.newRect.y;
                });
                RefreshRows();
                fitOnFirstClock = !owner.timelineClockValid;
                fullRange = MeasureTimeline();
                SetWindow(owner.timelineStart, owner.timelineRange);
            }

            private static VisualElement Element(VisualElement parent, string style)
            {
                var element = new VisualElement();
                element.AddToClassList(style);
                parent.Add(element);
                return element;
            }

            private Button Control(VisualElement parent, string text, Action action)
            {
                Action invoke = () => owner.Run(action);
                var button = new Button(invoke) { text = text, userData = invoke };
                button.AddToClassList("control");
                parent.Add(button);
                return button;
            }

            private enum WorkspaceTab { Timeline, Tools, Colour, Empty }
            private readonly VisualElement timelineBody;
            private int timelineModeIndex;
            private bool TimelineVisible => activeTab == WorkspaceTab.Timeline || floating.ContainsKey(WorkspaceTab.Timeline);
            private VisualElement TabContent(WorkspaceTab tab) => tab switch
            {
                WorkspaceTab.Tools => brushBar,
                WorkspaceTab.Colour => picker,
                WorkspaceTab.Timeline => timelineBody,
                _ => throw new ArgumentOutOfRangeException(nameof(tab))
            };
            private Label pageHandle;
            private readonly Dictionary<WorkspaceTab, ImmWorkspacePointer.Surface> floating = new();
            private bool ColourVisible => pickerOpen || floating.ContainsKey(WorkspaceTab.Colour);

            [Serializable]
            private sealed class Layout
            {
                public Pose main, tools, colour, timeline;
            }
            private const string LayoutKey = "Imm.Editor.Workspace.v1";
            private bool layoutRestored;
            private Pose? beforeHelp;

            private void SaveLayout()
            {
                if (!owner.layoutOrigin.HasValue || helpOpen) return;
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
            }

            private void ResetPanels()
            {
                foreach (var tab in new List<WorkspaceTab>(floating.Keys)) DockPage(tab);
                beforeHelp = null;
                pointer.SetPinned(false);
                PlayerPrefs.DeleteKey(LayoutKey);
                ClosePage();
            }

            private ImmWorkspacePointer.Surface LiftPage(Vector2 point)
            {
                if (page != null || activeTab == WorkspaceTab.Empty || !pageHandle.layout.Contains(point))
                    return null;
                return DetachPage(activeTab);
            }

            private ImmWorkspacePointer.Surface DetachPage(WorkspaceTab tab)
            {
                VisualElement content = TabContent(tab);
                var document = CreateSurface($"Workspace {tab}", surface.GetComponent<UIDocument>());
                var window = Element(document.rootVisualElement, "workspace");
                window.style.width = document.worldSpaceSize.x;
                window.style.height = document.worldSpaceSize.y;
                var top = Element(window, "bar");
                var label = new Label(tab.ToString());
                label.AddToClassList("title");
                top.Add(label);
                if (tab == WorkspaceTab.Timeline)
                {
                    timelineModeIndex = header.IndexOf(mode);
                    top.Add(mode);
                }
                Control(top, "×", () => DockPage(tab)).tooltip = "Return page to workspace";
                window.Add(content);
                if (tab == WorkspaceTab.Timeline) window.Add(timelineOptions);
                var item = pointer.Register(document.transform, window);
                floating.Add(tab, item);
                ShowTab(!floating.ContainsKey(WorkspaceTab.Timeline) ? WorkspaceTab.Timeline :
                    !floating.ContainsKey(WorkspaceTab.Tools) ? WorkspaceTab.Tools :
                    !floating.ContainsKey(WorkspaceTab.Colour) ? WorkspaceTab.Colour : WorkspaceTab.Empty);
                return item;
            }

            private void DockPage(WorkspaceTab tab)
            {
                if (!floating.Remove(tab, out var item)) return;
                pointer.Unregister(item);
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
            private Button timelineTab;
            private VisualElement workspaceFooter, timelineOptions;
            private Label toolLayer;
            private long toolFrame = -1;
            private string toolLayerName;
            private VisualElement page;

            private void BuildWorkspaceFooter()
            {
                workspaceFooter = Element(panel, "bar");
                workspaceFooter.style.height = 38;
                toolLayer = new Label { enableRichText = false };
                toolLayer.AddToClassList("title");
                toolLayer.AddToClassList("file-path");
                toolLayer.style.display = DisplayStyle.None;
                workspaceFooter.Add(toolLayer);
                timelineOptions = Element(workspaceFooter, "bar");
                timelineOptions.style.height = 38;
                timelineOptions.Add(fadeFill.parent);
                Button snap = null, start = null;
                snap = Control(timelineOptions, "Snap to frames", () =>
                {
                    owner.snapKeys = !owner.snapKeys;
                    snap.EnableInClassList("primary", owner.snapKeys);
                });
                snap.EnableInClassList("primary", owner.snapKeys);
                start = Control(timelineOptions, "", () =>
                {
                    startAtPlayhead = !startAtPlayhead;
                    RefreshStart();
                });
                RefreshStart();
                void RefreshStart()
                {
                    start.text = startAtPlayhead ? "New clips · Playhead" : "New clips · Beginning";
                    start.EnableInClassList("primary", startAtPlayhead);
                }
                workspaceFooter.Add(feedback);
            }

            private void ShowTab(WorkspaceTab tab)
            {
                if (floating.ContainsKey(tab)) { DockPage(tab); return; }
                activeTab = tab;
                if (pageHandle != null) pageHandle.text = tab == WorkspaceTab.Empty ? "Pages detached" : tab.ToString();
                RefreshHeading();
                bool timeline = tab == WorkspaceTab.Timeline;
                bool tools = tab == WorkspaceTab.Tools;
                timelineTab.EnableInClassList("primary", timeline);
                brush.EnableInClassList("primary", tools);
                colorButton.EnableInClassList("primary", pickerOpen);
                brushBar.style.display = tools || floating.ContainsKey(WorkspaceTab.Tools) ? DisplayStyle.Flex : DisplayStyle.None;
                if (pickerOpen && picker == null) BuildPicker();
                if (picker != null) picker.style.display = ColourVisible ? DisplayStyle.Flex : DisplayStyle.None;
                if (ColourVisible)
                {
                    RefreshPicker();
                    RefreshSwatches();
                    RefreshBackgroundButton();
                }
                workspaceFooter.style.display = DisplayStyle.Flex;
                toolLayer.style.display = timeline ? DisplayStyle.None : DisplayStyle.Flex;
                timelineOptions.style.display = TimelineVisible ? DisplayStyle.Flex : DisplayStyle.None;
                timelineBody.style.display = TimelineVisible ? DisplayStyle.Flex : DisplayStyle.None;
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

            private bool BeginPage()
            {
                if (page != null || owner.loading || owner.awaitingCommit || owner.pending != 0) return false;
                if (IsSpatial) documentActions.style.display = DisplayStyle.None;
                if (settingsButton != null) settingsButton.style.display = DisplayStyle.None;
                if (pageHandle != null) pageHandle.style.display = DisplayStyle.None;
                if (picker != null && picker.parent == panel) picker.style.display = DisplayStyle.None;
                if (workspaceFooter != null) workspaceFooter.style.display = DisplayStyle.None;
                if (brushBar != null && brushBar.parent == panel) brushBar.style.display = DisplayStyle.None;
                header.style.display = DisplayStyle.None;
                if (IsSpatial)
                {
                    if (timelineBody.parent == panel) timelineBody.style.display = DisplayStyle.None;
                }
                else
                {
                    LayoutDrawingBar(false);
                    zoomBar.style.display = transport.style.display = ruler.style.display =
                        layerBar.style.display = exposureBar.style.display = list.style.display = needle.style.display = DisplayStyle.None;
                }
                panel.style.width = IsSpatial ? 920 : 960;
                page = new VisualElement();
                page.style.flexGrow = 1;
                // Keep the pointer cursor above both views.
                panel.Insert(0, page);
                return true;
            }

            private void ClosePage()
            {
                CloseSound();
                owner.CancelImport();
                folderRequest++;
                if (helpOpen)
                {
                    pinButton.style.display = DisplayStyle.Flex;
                    if (beforeHelp is Pose pose)
                    {
                        pointer.SetPinned(true);
                        surface.transform.SetPositionAndRotation(pose.position, pose.rotation);
                        beforeHelp = null;
                    }
                    helpOpen = false;
                }
                page.RemoveFromHierarchy();
                page = null;
                if (pageHandle != null) pageHandle.style.display = DisplayStyle.Flex;
                if (IsSpatial) documentActions.style.display = DisplayStyle.Flex;
                if (settingsButton != null) settingsButton.style.display = DisplayStyle.Flex;
                fileList = null;
                rates = null;
                keyboard = null;
                inputChanged = null;
                savingCopy = false;
                if (pointer != null) pointer.ScrollTarget = list.Q<ScrollView>();
                header.style.display = layerBar.style.display = list.style.display = DisplayStyle.Flex;
                if (IsSpatial) ShowTab(activeTab);
                else LayoutTimeline();
            }

            private VisualElement keyboard;
            private string inputText;
            private bool uppercase;
            private Action inputChanged;

            private void AddKeyboard(Action changed)
            {
                keyboard = new VisualElement();
                keyboard.style.flexGrow = 1;
                keyboard.style.justifyContent = Justify.Center;
                page.Insert(1, keyboard);
                inputChanged = changed;
                uppercase = false;
                BuildKeys();
            }

            private void BuildKeys()
            {
                keyboard.Clear();
                void Key(VisualElement row, string label, Action action)
                {
                    var button = Control(row, label, action);
                    button.style.flexGrow = 1;
                    button.style.fontSize = 19;
                }
                foreach (string letters in new[] { "1234567890", "qwertyuiop", "asdfghjkl", "zxcvbnm-_" })
                {
                    var row = Element(keyboard, "bar");
                    foreach (char c in letters)
                    {
                        string letter = (uppercase ? char.ToUpperInvariant(c) : c).ToString();
                        Key(row, letter, () => TypeCharacter(letter));
                    }
                }
                var actions = Element(keyboard, "bar");
                Key(actions, uppercase ? "abc" : "ABC", () => { uppercase = !uppercase; BuildKeys(); });
                Key(actions, "Space", () => TypeCharacter(" "));
                Key(actions, "Backspace", () =>
                {
                    if (inputText.Length == 0) return;
                    int end = inputText.Length - 1;
                    if (end > 0 && char.IsLowSurrogate(inputText[end])) end--;
                    inputText = inputText.Substring(0, end);
                    inputChanged();
                });
                Key(actions, "Clear", () => { inputText = ""; inputChanged(); });
            }

            private void TypeCharacter(string letter)
            {
                if (inputText.Length < 120) inputText = $"{inputText}{letter}";
                inputChanged();
            }
            private void RefreshRows()
            {
                hasPaint = Array.Exists(owner.layers, layer => layer.Type == ImmDocument.LayerType.Paint);
                rows.Clear();
                void Walk(LayerNode node, int depth)
                {
                    rows.Add((node, depth));
                    if (!folded.Contains(node.Info.Id))
                        foreach (var child in node.Children) Walk(child, depth + 1);
                }
                if (owner.ScopeNode != null) Walk(owner.ScopeNode, 0);
                RefreshHeading();
                list.RefreshItems();
            }

            private VisualElement MakeRow()
            {
                var row = new VisualElement();
                row.AddToClassList("layer");
                var eye = Control(row, "", () => ToggleVisibility(((LayerNode)row.userData).Info.Id));
                eye.generateVisualContent += PaintEye;
                var fold = Control(row, "", () =>
                {
                    var node = (LayerNode)row.userData;
                    if (node.Info.Type == ImmDocument.LayerType.Sound) { OpenSound(node); return; }
                    int id = node.Info.Id;
                    if (!folded.Add(id)) folded.Remove(id);
                    RefreshRows();
                });
                fold.generateVisualContent += PaintSpeaker;
                var name = Control(row, "", () => Select((LayerNode)row.userData));
                name.AddToClassList("name");
                var box = Control(row, "", () =>
                {
                    int id = ((LayerNode)row.userData).Info.Id;
                    if (!owner.workspaceBoxes.Add(id)) owner.workspaceBoxes.Remove(id);
                    list.RefreshItems();
                });
                box.tooltip = "Show layer bounds";
                box.generateVisualContent += PaintBox;
                var padlock = Control(row, "", () => ToggleLock((LayerNode)row.userData));
                padlock.generateVisualContent += PaintLock;
                var transform = Control(row, "", () => ToggleTransform((LayerNode)row.userData));
                transform.generateVisualContent += PaintTransform;
                var boundary = Control(row, "", () => SetClipBoundary((LayerNode)row.userData));
                boundary.name = "clipBoundary";
                boundary.style.width = 40;
                var track = Element(row, "track");
                track.generateVisualContent += context => PaintTrack(context, (LayerNode)row.userData);
                BindScrub(track);
                return row;
            }

            private void BindRow(VisualElement row, int index)
            {
                var (node, depth) = rows[index];
                row.userData = node;
                row.EnableInClassList("chosen", node.Info.Id == owner.selected);
                bool hidden = owner.workspaceHidden.Contains(node.Info.Id);
                var eye = (Button)row[0];
                eye.EnableInClassList("muted", hidden);
                eye.tooltip = hidden ? "Restore animated visibility" : "Hide in this session";
                eye.SetEnabled(!owner.TimelinePreviewActive);
                eye.MarkDirtyRepaint();
                var fold = (Button)row[1];
                bool sound = node.Info.Type == ImmDocument.LayerType.Sound;
                fold.text = sound ? "" : folded.Contains(node.Info.Id) ? "+" : "−";
                fold.tooltip = sound ? "Sound settings" : "";
                fold.EnableInClassList("speaker", sound);
                fold.style.visibility = sound || node.Children.Count > 0 ? Visibility.Visible : Visibility.Hidden;
                fold.MarkDirtyRepaint();
                // Each icon takes 40 pixels plus its two 3-pixel margins.
                int width = layersOnly ? DefaultNameWidth - 5 * 46 : nameWidth - 6 * 46;
                int indent = Math.Min(Math.Min(64, width - 60), depth * 14);
                fold.style.marginLeft = 3 + indent;
                var name = (Button)row[2];
                name.text = string.IsNullOrEmpty(node.Info.Name) ? "(unnamed)" : node.Info.Name;
                name.style.width = width - indent;
                bool inherited = Locked(node.Parent);
                var box = row[3];
                box.SetEnabled(node.Info.Type is ImmDocument.LayerType.Group or ImmDocument.LayerType.Paint or
                    ImmDocument.LayerType.Picture or ImmDocument.LayerType.Model);
                box.EnableInClassList("primary", owner.workspaceBoxes.Contains(node.Info.Id));
                box.MarkDirtyRepaint();
                var padlock = row[4];
                padlock.SetEnabled(!inherited);
                padlock.EnableInClassList("locked", inherited || owner.workspaceLocked.Contains(node.Info.Id));
                padlock.tooltip = inherited ? "Parent group locked" : "Toggle workspace lock";
                padlock.MarkDirtyRepaint();
                name.style.opacity = hidden || Hidden(node.Parent) ? 0.5f : 1;
                var transform = row[5];
                transform.SetEnabled(node.Parent != null && !Locked(node) && IsSpatial);
                transform.EnableInClassList("primary", node.Info.Id == transformLayer);
                transform.tooltip = node.Info.Id == transformLayer ? "Clear layer transform target" : "Set layer transform target";
                transform.MarkDirtyRepaint();
                var boundary = (Button)row[6];
                boundary.style.display = layersOnly ? DisplayStyle.None : DisplayStyle.Flex;
                UpdateClipButton(boundary);
                row[7].style.opacity = hidden ? 0.4f : 1;
                row[7].style.display = layersOnly ? DisplayStyle.None : DisplayStyle.Flex;
                row[7].MarkDirtyRepaint();
            }

            private bool Hidden(LayerNode node)
            {
                for (; node != null; node = node.Parent)
                    if (owner.workspaceHidden.Contains(node.Info.Id)) return true;
                return false;
            }

            private bool Locked(LayerNode node)
            {
                for (; node != null; node = node.Parent)
                    if (owner.workspaceLocked.Contains(node.Info.Id)) return true;
                return false;
            }

            private bool SelectionLocked => owner.treeNodes.TryGetValue(owner.selected, out var node) && Locked(node);

            private void ToggleLock(LayerNode node)
            {
                if (Locked(node.Parent)) return;
                if (!owner.workspaceLocked.Add(node.Info.Id)) owner.workspaceLocked.Remove(node.Info.Id);
                if (transformLayer >= 0 && SelectionLocked) SetTransformTarget(-1);
                keyTick = -1;
                shownSlot = -1;

                list.RefreshItems();
            }

            private static void PaintLock(MeshGenerationContext context)
            {
                var button = context.visualElement;
                bool locked = button.ClassListContains("locked");
                var pen = context.painter2D;
                var center = button.contentRect.center;
                pen.strokeColor = locked ? new Color32(255, 184, 107, 255) : new Color32(156, 175, 195, 255);
                pen.lineWidth = 2;
                pen.BeginPath();
                pen.MoveTo(center + new Vector2(-7, -1));
                pen.LineTo(center + new Vector2(7, -1));
                pen.LineTo(center + new Vector2(7, 9));
                pen.LineTo(center + new Vector2(-7, 9));
                pen.ClosePath();
                pen.Stroke();
                pen.BeginPath();
                pen.MoveTo(center + new Vector2(-5, -1));
                pen.LineTo(center + new Vector2(-5, -5));
                pen.Arc(center + new Vector2(0, -5), 5, 180, 360);
                if (locked) pen.LineTo(center + new Vector2(5, -1));
                pen.Stroke();
            }

            private void ToggleVisibility(int id)
            {
                if (owner.TimelinePreviewActive) return;
                if (owner.workspaceHidden.Contains(id))
                {
                    if (!owner.document.ClearLayerVisibilityOverride(id)) return;
                    owner.workspaceHidden.Remove(id);
                }
                else
                {
                    if (!owner.document.SetLayerVisible(id, false)) return;
                    owner.workspaceHidden.Add(id);
                }
                list.RefreshItems();
            }

            private static void PaintEye(MeshGenerationContext context)
            {
                var eye = context.visualElement;
                bool hidden = eye.ClassListContains("muted");
                var center = eye.contentRect.center;
                var pen = context.painter2D;
                pen.strokeColor = hidden ? new Color32(255, 184, 107, 255) : new Color32(213, 229, 234, 255);
                pen.lineWidth = 2;
                pen.BeginPath();
                pen.MoveTo(center + new Vector2(-11, 0));
                pen.BezierCurveTo(center + new Vector2(-5, -9), center + new Vector2(5, -9), center + new Vector2(11, 0));
                pen.BezierCurveTo(center + new Vector2(5, 9), center + new Vector2(-5, 9), center + new Vector2(-11, 0));
                pen.Stroke();
                pen.BeginPath();
                if (hidden)
                {
                    pen.MoveTo(center + new Vector2(-10, 10));
                    pen.LineTo(center + new Vector2(10, -10));
                }
                else pen.Arc(center, 2.5f, 0, 360);
                pen.Stroke();
            }

            private void Select(LayerNode node)
            {
                if (owner.selected == node.Info.Id) return;
                owner.selected = node.Info.Id;
                FollowSelectionLayer();
                FollowTransformTarget(node);
                owner.selectedTimelineKey = null;
                owner.Run(owner.ReadSelected);
                if (owner.timelineData.TryGetValue(owner.selected, out var data) && data.FrameRate > 0)
                    owner.timelineFrameRate = (int)data.FrameRate;
            }

            private void PaintTrack(MeshGenerationContext context, LayerNode node)
            {
                if (node == null || !owner.timelineData.TryGetValue(node.Info.Id, out var data)) return;
                float width = context.visualElement.contentRect.width;
                if (!(width > 0)) return;
                long start = SequenceTick(owner.timelineStart), end = SequenceTick(owner.timelineStart + owner.timelineRange);
                float pixels = width / (end - start);
                if (data.Drawings.Length > 0)
                    PaintExposures(context.painter2D, node, data, start, end, pixels);
                PaintClips(context.painter2D, node, data, start, end, pixels);
                if (!editingKeys)
                {
                    PaintActionGuides(context.painter2D, node, start, end, pixels);
                    return;
                }

                // Keep holds and clip edges visible under the active key channel.
                var pen = context.painter2D;
                pen.strokeColor = new Color32(8, 15, 24, 130);
                pen.lineWidth = 32;
                pen.BeginPath();
                pen.MoveTo(new Vector2(0, 21));
                pen.LineTo(new Vector2(width, 21));
                pen.Stroke();
                PaintLayerKeys(pen, node, data, start, end, pixels, channel);
            }

            private void PaintExposures(Painter2D painter, LayerNode node, TimelineData data,
                long start, long end, float pixels)
            {
                long stride = Math.Max(1, (long)Math.Ceiling(1 / pixels));
                // Visit each visible exposure once, sampling at pixel resolution when zoomed out.
                for (long tick = start; tick < end;)
                {
                    bool visible = owner.SampleExposure(node, data, tick, out _, out bool held, out long next,
                        out var phase);
                    long right = Math.Min(end, Math.Max(tick + stride, next));
                    if (visible)
                    {
                        float x = (tick - start) * pixels;
                        // Only the authored pass occupies the full height. Playback can
                        // repeat it or continue displaying its final drawing indefinitely.
                        bool tail = phase == ExposurePhase.Tail && data.Drawings.Length > 1;
                        bool hold = held && data.Drawings.Length > 1;
                        bool repeat = phase == ExposurePhase.Repeat;
                        painter.lineWidth = tail ? 3 : hold ? (repeat ? 4 : 7) : repeat ? 11 : 22;
                        painter.strokeColor = tail ? new Color32(75, 129, 134, 255) :
                            hold ? new Color32(82, 185, 170, 255) :
                            new Color32(101, 225, 196, 255);
                        painter.BeginPath();
                        painter.MoveTo(new Vector2(hold && !tail ? Math.Max(0, x - 1) : x, 21));
                        painter.LineTo(new Vector2(Math.Max(x + 1, (right - start) * pixels - 1), 21));
                        painter.Stroke();
                    }
                    tick = right;
                }
            }

            private static void PaintGroupTrack(Painter2D pen, TimelineData data, float left, float width,
                long start, float pixels, bool frozen)
            {
                pen.lineWidth = frozen ? 3 : 20;
                pen.strokeColor = data.IsTimeline ? new Color32(52, 113, 156, 255) : new Color32(61, 80, 104, 255);
                pen.BeginPath();
                pen.MoveTo(new Vector2(left, 21));
                pen.LineTo(new Vector2(width, 21));
                pen.Stroke();
                if (frozen) return;
                pen.strokeColor = new Color32(146, 190, 218, 255);
                pen.lineWidth = 2;
                pen.BeginPath();
                for (float x = left + 4; x + 6 < width; x += 16)
                {
                    pen.MoveTo(new Vector2(x, 14));
                    pen.LineTo(new Vector2(x + 6, data.IsTimeline ? 21 : 28));
                    if (data.IsTimeline) pen.LineTo(new Vector2(x, 28));
                }
                pen.Stroke();
                if (!data.IsTimeline || data.Duration <= 0) return;
                float end = left + (SequenceTick(data.Duration) - start) * pixels;
                if (end < left || end > width) return;
                pen.strokeColor = new Color32(255, 184, 107, 255);
                pen.BeginPath();
                pen.MoveTo(new Vector2(end, 9));
                pen.LineTo(new Vector2(end, 33));
                pen.Stroke();
            }

            private void BuildTimelineDivider()
            {
                var handle = new Label("‹ ›") { tooltip = "Grip and drag to resize the timeline" };
                handle.AddToClassList("control");
                handle.style.flexShrink = 0;
                zoomBar.Add(handle);
                float anchor = 0;
                int original = nameWidth;
                void Begin(float fraction)
                {
                    original = nameWidth;
                    anchor = fraction;
                }
                void Resize(int width)
                {
                    if (nameWidth == width) return;
                    nameWidth = width;
                    zoomBar.style.width = width;
                    list.RefreshItems();
                }
                BindDrag(handle, (fraction, start) =>
                {
                    if (start) Begin(fraction);
                    // The pointer is local to a moving handle. Measure from the laid-out
                    // edge so repeated samples before the next layout do not accumulate.
                    float edge = zoomBar.layout.width + (fraction - anchor) * handle.layout.width;
                    Resize(Mathf.Clamp(Mathf.RoundToInt(edge), 336, Mathf.Max(336, (int)panel.contentRect.width - 320)));
                }, commit => { if (!commit) Resize(original); });
                ((ImmWorkspacePointer.Slider)handle.userData).Grab = fraction =>
                {
                    Begin(fraction);
                    return true;
                };
            }

            private void BindScrub(VisualElement target)
            {
                BindDrag(target, (fraction, start) =>
                {
                    if (target == ruler && rangeEdge != 0) { DragRange(fraction); return; }
                    if (target != ruler)
                    {
                        var node = (LayerNode)target.parent.userData;
                        if (node == null) return;
                        if (clipTrack == target) { DragClip(fraction); return; }
                        if (start)
                        {
                            Select(node);
                            if (!RootActions) PickClip(node, fraction);
                        }
                        if ((editingKeys || RootActions) && DragLayerKey(target, node, fraction, start)) return;
                    }
                    double seconds = owner.timelineStart + Mathf.Clamp01(fraction) * owner.timelineRange;
                    // A painted exposure owns its entire cell, including its right half.
                    if (owner.snapKeys) seconds = FrameAt(seconds) / (double)owner.timelineFrameRate;
                    Seek(seconds);
                }, commit =>
                {
                    if (target == ruler) { FinishRange(commit); return; }
                    FinishClip(target, commit);
                    FinishLayerKeyDrag(target, commit);
                });
                if (target == ruler)
                {
                    ((ImmWorkspacePointer.Slider)target.userData).Grab = GrabRange;
                    return;
                }
                ((ImmWorkspacePointer.Slider)target.userData).Grab = fraction =>
                {
                    if (target.parent?.userData is not LayerNode node) return false;
                    bool keys = editingKeys || (!rangeOpen && owner.IsRootScope && node == owner.ScopeNode);
                    if (keys && DragLayerKey(target, node, fraction, true))
                    {
                        Select(node);
                        return true;
                    }
                    return GrabClip(target, node, fraction);
                };
            }

            private static void BindDrag(VisualElement target, Action<float> scrub) =>
                BindDrag(target, (fraction, _) => scrub(fraction), null);

            private static void BindDrag(VisualElement target, Action<float, bool> scrub, Action<bool> finish)
            {
                target.userData = new ImmWorkspacePointer.Slider { Sample = scrub, Finish = finish };
                target.RegisterCallback<PointerDownEvent>(e =>
                {
                    if (e.button != 0) return;
                    target.CapturePointer(e.pointerId);
                    scrub(e.localPosition.x / target.layout.width, true);
                    e.StopPropagation();
                });
                target.RegisterCallback<PointerMoveEvent>(e =>
                {
                    if (target.HasPointerCapture(e.pointerId)) scrub(e.localPosition.x / target.layout.width, false);
                });
                target.RegisterCallback<PointerUpEvent>(e =>
                {
                    if (!target.HasPointerCapture(e.pointerId)) return;
                    finish?.Invoke(true);
                    target.ReleasePointer(e.pointerId);
                });
                target.RegisterCallback<PointerCaptureOutEvent>(_ => finish?.Invoke(false));
            }

            private long FrameAt(double seconds) =>
                (long)Math.Floor(seconds * owner.timelineFrameRate + 1e-7);

            private void Seek(double seconds, bool snap = true)
            {
                if (!owner.timelineClockValid) return;
                double time = snap ? owner.SnapTime(Math.Max(0, seconds)) : Math.Max(0, seconds);
                owner.Run(() =>
                {
                    owner.PauseAndSeekTimeline(time);
                    if (selectedKeyTicks.Count == 0) return;
                    selectedKeyTicks.Clear();
                    keyTick = -1;
                    list.RefreshItems();
                });
                if (owner.treeNodes.TryGetValue(owner.selected, out var node) &&
                    owner.timelineData.TryGetValue(owner.selected, out var data) &&
                    owner.TrySampleSequence(node, data, SequenceTick(time), out int slot, out _, out _))
                    owner.frame = slot.ToString(CultureInfo.InvariantCulture);
            }

            private void Step(int delta) => Seek(owner.timelinePlayTime + delta / (double)owner.timelineFrameRate);

            private void JumpToStartMarker(bool forward)
            {
                if ((!Ready && !owner.TimelinePreviewActive) || !owner.timelineClockValid) return;
                long now = owner.timelineClock.local;
                bool bounded = owner.IsRootScope && loopRange;
                long first = bounded ? rangeIn : 0;
                // The out point is exclusive. Seeking to it can start the next cycle.
                long last = bounded ? rangeOut - 1 : owner.timelineClock.duration > 0
                    ? owner.timelineClock.duration - 1 : SequenceTick(fullRange);
                long target = forward ? last : first;
                if (owner.IsRootScope && owner.timelineData.TryGetValue(owner.ScopeNode.Info.Id, out var root) &&
                    root.Keys.TryGetValue((int)KeyChannel.Action, out var actions))
                {
                    foreach (var key in actions)
                    {
                        if (key.ticks != 1 || key.boolean != 0) continue;
                        long tick = SequenceTick(key.seconds);
                        if (tick < first || tick > last) continue;
                        if (forward && tick > now) { target = tick; break; }
                        if (!forward && tick < now) target = tick;
                    }
                }
                // Imported action times can fall between frames.
                Seek(target / (double)SequenceTicksPerSecond, snap: false);
            }

            private bool Playing => (owner.timelineClock.flags & (ClockPlaying | ClockActionHeld)) == ClockPlaying;

            private void TogglePlayback()
            {
                if (owner.TimelinePreviewActive) owner.ControlTimelinePreview(Playing ? 3 : 2);
                else if (Playing) owner.document.Pause();
                else if ((owner.timelineClock.flags & ClockActionHeld) != 0) owner.document.Continue();
                else
                {
                    if (loopRange && (owner.timelineClock.local < rangeIn || owner.timelineClock.local >= rangeOut))
                        owner.SeekTimeline(rangeIn / (double)SequenceTicksPerSecond);
                    owner.document.Resume();
                }
            }

            private double MeasureTimeline()
            {
                double duration = owner.timelineClockValid ? owner.timelineClock.duration / (double)SequenceTicksPerSecond : 0;
                if (duration > 0) return Math.Max(MinRange, duration);
                // A timeline without an explicit duration can loop indefinitely.
                // Fit one pass of its drawings and include the last key on each track.
                foreach (var data in owner.timelineData.Values)
                {
                    if (data.FrameRate > 0)
                        duration = Math.Max(duration, data.Offset + data.Frames / (double)data.FrameRate);
                    foreach (var keys in data.Keys.Values)
                        if (keys.Length > 0) duration = Math.Max(duration, keys[keys.Length - 1].seconds);
                }
                return Math.Max(5, duration);
            }

            private void Zoom(double range)
            {
                range = Math.Clamp(range, MinRange, fullRange);
                double anchor = (owner.timelinePlayTime - shownStart) / shownRange;
                if (anchor < 0 || anchor > 1) anchor = 0.5;
                SetWindow(shownStart + (shownRange - range) * anchor, range);
            }

            private void SetWindow(double start, double range)
            {
                range = Math.Clamp(range, MinRange, fullRange);
                start = Math.Clamp(start, 0, fullRange - range);
                owner.timelineStart = start;
                owner.timelineRange = range;
                if (start == shownStart && range == shownRange) return;
                shownStart = start;
                shownRange = range;
                earlier.SetEnabled(start > 0);
                later.SetEnabled(start < fullRange - range);
                zoomSlider.MarkDirtyRepaint();
                UpdateRuler();
                list.RefreshItems();
            }

            private void ToggleClock()
            {
                showFrameNumbers = !showFrameNumbers;
                clock.tooltip = showFrameNumbers ? "Show timecode on the clock and ruler" :
                    "Show frame numbers on the clock and ruler";
                lastFrame = -1;
                if (shownRange > 0) UpdateRuler();
            }

            private string Timecode(long frame)
            {
                int fps = owner.timelineFrameRate;
                long seconds = frame / fps;
                return $"{seconds / 3600}:{seconds / 60 % 60:00}:{seconds % 60:00}.{frame % fps:00}";
            }

            private void UpdateRuler()
            {
                rulerRate = owner.timelineFrameRate;
                RefreshRange();
                double span = shownRange * rulerRate;
                long first = FrameAt(shownStart);
                double labelWidth = first + span >= 1000 ? 36 : first + span >= 100 ? 28 : 20;
                bool frames = showFrameNumbers && span >= 1 && span <= ticks.Length && first + span <= 9999 &&
                    ruler.layout.width >= span * labelWidth;
                int divisions = Math.Clamp((int)Math.Floor(Math.Min(4, span)), 1, 4);
                for (int i = 0; i < ticks.Length; i++)
                {
                    Label label = ticks[i];
                    double left = (first + i - shownStart * rulerRate) / span;
                    double center = left + 0.5 / span;
                    bool show = frames ? center >= 0 && center < 1 : i <= divisions;
                    label.style.display = show ? DisplayStyle.Flex : DisplayStyle.None;
                    if (!show) continue;
                    label.style.position = frames ? Position.Absolute : Position.Relative;
                    label.style.left = frames ? Length.Percent((float)(left * 100)) : 0;
                    label.style.width = frames ? new StyleLength(Length.Percent((float)(100 / span))) : StyleKeyword.Auto;
                    label.style.unityTextAlign = TextAnchor.MiddleCenter;
                    long mark = frames ? first + i : FrameAt(shownStart + shownRange * i / divisions);
                    label.text = showFrameNumbers ? $"{mark}" : Timecode(mark);
                }
            }

            private void PaintZoom(MeshGenerationContext context)
            {
                var bounds = zoomSlider.contentRect;
                if (!(bounds.width > 20) || shownRange <= 0) return;
                var pen = context.painter2D;
                float t = fullRange <= MinRange ? 0 : (float)(Math.Log(fullRange / shownRange) / Math.Log(fullRange / MinRange));
                pen.lineWidth = 4;
                pen.strokeColor = new Color32(82, 108, 124, 255);
                pen.BeginPath();
                pen.MoveTo(new Vector2(8, bounds.center.y));
                pen.LineTo(new Vector2(bounds.width - 8, bounds.center.y));
                pen.Stroke();
                pen.fillColor = new Color32(101, 225, 196, 255);
                pen.BeginPath();
                pen.Arc(new Vector2(Mathf.Lerp(8, bounds.width - 8, t), bounds.center.y), 8, 0, 360);
                pen.Fill();
            }

            private void RefreshHeading()
            {
                title.text = activeTab == WorkspaceTab.Timeline ? $"LAYERS   /   {rows.Count}" : brush.tooltip;
            }

            private void ToggleMode()
            {
                if (!TimelineVisible) ShowTab(WorkspaceTab.Timeline);
                layersOnly = !layersOnly;
                if (layersOnly && recordArmed) ArmRecording(false);
                LayoutTimeline();
            }

            private void LayoutTimeline()
            {
                if (layersOnly) LayoutDrawingBar(false);
                exposureBar.style.display = zoomBar.style.display = ruler.style.display = transport.style.display = layersOnly ? DisplayStyle.None : DisplayStyle.Flex;
                mode.text = layersOnly ? "Timeline" : "Layers only";
                onion.style.display = onionRange.style.display = transport.style.display;
                panel.style.width = IsSpatial ? 920 : layersOnly ? 610 : 960;
                list.RefreshItems();
            }

            private Button pinButton, settingsButton;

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

            private UIDocument CreateSurface(string name, UIDocument workspace)
            {
                var host = new GameObject(name);
                host.SetActive(false);
                host.transform.SetPositionAndRotation(surface.transform.position, surface.transform.rotation);
                host.transform.localScale = surface.transform.localScale;
                var document = host.AddComponent<UIDocument>();
                document.worldSpaceSizeMode = WorldSpaceSizeMode.Fixed;
                document.worldSpaceSize = workspace.worldSpaceSize;
                document.panelSettings = settings;
                host.SetActive(true);
                var root = document.rootVisualElement;
                root.pickingMode = PickingMode.Ignore;
                root.styleSheets.Add(Resources.Load<StyleSheet>("ImmTimeline"));
                return document;
            }

            private void BuildHandReadout(UIDocument workspace)
            {
                var readout = CreateSurface("Animation hand readout", workspace);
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
                long current = FrameAt(owner.timelinePlayTime);
                if (slot == handSlot && count == handCount && current == handTimelineFrame) return;
                handTimelineFrame = current;
                handSlot = slot;
                handCount = count;
                handFrame.text = slot >= 0 ? $"F{current}   {slot + 1}/{count}" : $"F{current}";
                handProgress.style.display = slot >= 0 ? DisplayStyle.Flex : DisplayStyle.None;
                if (slot >= 0) handProgress.style.width = Length.Percent(100f * (slot + 1) / count);
            }

            internal void Update(bool visible)
            {
                if (selectionGrip != null && (!visible || !XRSettings.isDeviceActive || owner.view == null))
                {
                    EndSelectionGrip();
                    gimbal.End();
                    waitForGripRelease = true;
                }
                if (posePending && owner.pending == 0 && !owner.awaitingCommit) ClearPosePreview();
                if (fitOnFirstClock && owner.timelineClockValid)
                {
                    fitOnFirstClock = false;
                    fullRange = MeasureTimeline();
                    zoomSlider.MarkDirtyRepaint();
                    SetWindow(owner.timelineStart, owner.timelineRange);
                }
                if (shownStart != owner.timelineStart || shownRange != owner.timelineRange) SetWindow(owner.timelineStart, owner.timelineRange);
                if (rangeButton.enabledSelf != owner.IsRootScope)
                {
                    rangeButton.SetEnabled(owner.IsRootScope);
                    if (!owner.IsRootScope && rangeOpen) ToggleRange();
                    RefreshRange();
                }
                DrawGrid();
                DrawLayerBoxes();
                panel.style.display = visible ? DisplayStyle.Flex : DisplayStyle.None;
                foreach (var item in floating.Values) item.Panel.style.display = panel.style.display;
                if (!visible)
                {
                    if (handReadout != null) handReadout.style.display = DisplayStyle.None;
                    pointer?.CancelGesture();
                    ShowTip(null);
                    brushGrid?.UpdateTip(null, Matrix4x4.identity);
                    return;
                }
                if (owner.selected != lastSelection)
                {
                    lastFrame = -1;
                    owner.treeNodes.TryGetValue(owner.selected, out var activeLayer);
                    FollowTransformTarget(activeLayer);
                    lastSelection = owner.selected;
                    list.RefreshItems();
                }
                if (IsSpatial) RestoreLayout();
                pointer?.Update(owner.navigation.Grabbing || selectionGrip != null || layerGrip != null, page != null);
                if (showingAltLine != UsingAltLine) refreshTool?.Invoke();
                if (pointer != null) UpdateHandReadout();
                if (pointer != null) ShowTip(page == null ? pointer.BrushPose : null);
                brushGrid?.UpdateTip(page == null && poseLayer < 0 && pointer?.BrushPose is Pose tip ?
                    TipPosition(tip) : null, owner.navigation.View);
                DrawOnion();
                DrawSelection();
                DrawGimbal();
                updateSound?.Invoke();
                if (page != null) return;
                UpdateFeedback();
                if (activeTab != WorkspaceTab.Timeline)
                {
                    string name = owner.treeNodes.TryGetValue(owner.selected, out var layer) ? layer.Info.Name : "No layer";
                    long current = FrameAt(owner.timelinePlayTime);
                    if (current != toolFrame || name != toolLayerName)
                    {
                        toolFrame = current;
                        toolLayerName = name;
                        toolLayer.text = $"{name}    /    Frame {current}";
                    }
                    if (!TimelineVisible) return;
                }
                bool canCreate = CreationParent() != null;
                bool moveStrokes = selectedCount > 0;
                addPaint.text = moveStrokes ? "+ Move" : "+ Paint";
                addPaint.tooltip = moveStrokes ? "Move selected strokes to a new paint layer" : "Create an empty paint layer";
                addPaint.SetEnabled(canCreate && (!moveStrokes || (owner.canSavePaint && SelectionCurrent())));
                addGroup.SetEnabled(canCreate);
                addSequence.SetEnabled(canCreate);
                addPicture.SetEnabled(canCreate && owner.canSavePaint);
                UpdateLayerArrows();
                deleteClip.SetEnabled(CanDeleteClip(out _));
                UpdateRecording();
                if (layersOnly) { needle.style.display = DisplayStyle.None; return; }
                UpdateClipButtons();
                UpdateExposureBar();
                string caption = Playing ? "Pause" : "Play";
                if (play.text != caption) play.text = caption;
                if (rulerRate != owner.timelineFrameRate) UpdateRuler();
                long frame = FrameAt(owner.timelinePlayTime);
                if (frame != lastFrame && draggedTrack == null && clipTrack == null)
                {
                    lastFrame = frame;
                    clock.text = showFrameNumbers ? $"{frame:D8}" : Timecode(frame);
                }
                double fraction = (owner.timelinePlayTime - owner.timelineStart) / owner.timelineRange;
                needle.style.display = fraction >= 0 && fraction <= 1 ? DisplayStyle.Flex : DisplayStyle.None;
                if (ruler.layout.width > 0) needle.style.left = ruler.parent.layout.x + ruler.layout.x + (float)fraction * ruler.layout.width;
            }

            public void Dispose()
            {
                CloseSound();
                owner.CancelImport();
                folderRequest++;
                EndSelectionGrip();
                if (loopRange && owner.document != null) ApplyLoop(false, 0, 0);
                ReleaseGrid();
                brushGrid?.Dispose();
                if (boxMesh != null) UnityEngine.Object.Destroy(boxMesh);
                if (boxMaterial != null) UnityEngine.Object.Destroy(boxMaterial);
                FinishOpacityRecording(false);
                pointer?.Dispose();
                foreach (var item in floating.Values)
                {
                    item.Pose.gameObject.SetActive(false);
                    UnityEngine.Object.Destroy(item.Pose.gameObject);
                }
                floating.Clear();
                if (tipObject != null) UnityEngine.Object.Destroy(tipObject);
                preview?.Dispose();
                ClearPointSweep();
                selectionGhost?.Dispose();
                previousPass?.Dispose();
                gimbal.Dispose();
                DisposePicker();
                ReleaseOnion();
                if (outlineMesh != null) UnityEngine.Object.Destroy(outlineMesh);
                if (outlineMaterial != null) UnityEngine.Object.Destroy(outlineMaterial);
                if (inkMaterial != null) UnityEngine.Object.Destroy(inkMaterial);
                if (surface != null)
                {
                    surface.SetActive(false);
                    UnityEngine.Object.Destroy(surface);
                }
                if (readoutSurface != null)
                {
                    readoutSurface.SetActive(false);
                    UnityEngine.Object.Destroy(readoutSurface);
                }
                if (settings != null) UnityEngine.Object.Destroy(settings);
            }
        }
    }
}
