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
        private AudioSource uiAudio;
        private AudioClip clickSound, exitSound;
        private const string UiVolumeKey = "Imm.Editor.UiVolume";

        private void PrepareUiSounds()
        {
            if (uiAudio != null) return;
            clickSound = Resources.Load<AudioClip>("Click_Button");
            exitSound = Resources.Load<AudioClip>("Exit_Button");
            uiAudio = gameObject.AddComponent<AudioSource>();
            uiAudio.playOnAwake = false;
            uiAudio.spatialBlend = 0;
            uiAudio.volume = preferences.Volume;
        }

        private void PlayUiSound(bool dismiss)
        {
            var clip = dismiss ? exitSound : clickSound;
            if (clip != null && uiAudio != null && uiAudio.isActiveAndEnabled)
                uiAudio.PlayOneShot(clip);
        }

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

        private bool androidViewFade;
        private bool SupportsViewFade => Application.platform != RuntimePlatform.Android || androidViewFade;

        private void SetEditorDisplay(bool enabled)
        {
            SetEditorModelDisplay(enabled);
            if (Application.platform != RuntimePlatform.Android) return;
            androidViewFade = false;
            if (!attached || document == null) return;
            try
            {
                int result = ImmLiveEditNative.ImmAuthoring_SetEditorViewFade(Doc, enabled ? 1 : 0);
                androidViewFade = enabled && result == 0;
            }
            catch (EntryPointNotFoundException) { } // Older plugins only have compact paint.
        }

        private void ShowTimelinePanel()
        {
            CloseTimelinePanel();
            ReleaseTimelineCapture();
            artistPanel = new TimelinePanel(this);
            artistPanel.RestoreMoveTarget();
            SetEditorDisplay(true);
        }

        private void CloseTimelinePanel()
        {
            artistPanel?.Dispose();
            artistPanel = null;
            if (editorModelDisplay || androidViewFade) SetEditorDisplay(false);
        }

        private void LateUpdate()
        {
            if (artistPanel?.UpdateStoryPreview() == true)
            {
                artistPanel.HideMonitor();
                artistPanel.UpdateGuide(false);
                return;
            }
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
                    // Use the drawing stick for handles. Two-hand transforms use span.
                    float stick = left && (!right || leftHanded) ? ls : rs;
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
            if (!attached)
            {
                if (!artistPanel.UpdateFileLoad()) CloseTimelinePanel();
                return;
            }
            artistPanel.Update(visible);
        }

        // Use the same clock, scope, native seek queue and exposure projection as the inspector.
        private sealed partial class TimelinePanel : IDisposable
        {
            private const int DefaultNameWidth = 388;
            private const int CostWidth = 166;
            private bool showCosts;
            private int CostColumn => showCosts ? CostWidth : 0;
            private readonly Label costHeader = new Label("Calls / Strokes / Tris");
            private PaintLayerCost[] costBuffer = Array.Empty<PaintLayerCost>();
            private readonly Dictionary<int, PaintLayerCost> costs = new();
            private float nextCostSample;
            private bool costsAvailable;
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
            private HashSet<int> folded => owner.collapsedNodes;
            private readonly Label[] ticks = new Label[16];
            private int rulerRate;
            private bool layersOnly;
            private int lastSelection = -1;
            private long lastFrame = -1;

            internal TimelinePanel(ImmLiveEditPanel owner)
            {
                this.owner = owner;
                owner.PrepareUiSounds();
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
                    document.worldSpaceSize = MainSize(WorkspaceTab.Timeline);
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
                panel.EnableInClassList("light", owner.preferences.Light);
                panel.style.position = Position.Absolute;
                panel.style.left = panel.style.bottom = spatial ? 0 : 16;
                panel.style.width = spatial ? document.worldSpaceSize.x : 960;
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
                    if (owner.floorGridVisible) ToggleGrid();
                    timelineTab = Shortcut(header, "Timeline", "clock", () => ShowTab(WorkspaceTab.Timeline));
                    timelineTab.AddToClassList("primary");
                    RestoreToolSettings();
                    BuildBrushBar();
                    Shortcut(header, "View…", "eye", OpenViewPage);
                    Control(header, "Preview", BeginStoryPreview).tooltip =
                        "Review from the beginning with viewpoint and chapter controls on your panel hand.";
                }
                documentActions = spatial ? Element(panel, "bar") : header;
                if (spatial)
                {
                    documentActions.style.position = Position.Absolute;
                    documentActions.style.left = 8;
                    documentActions.style.top = 4;
                    BuildDocumentPage();
                }
                Control(documentActions, "Open", () => OpenFiles(false));
                if (spatial) Control(documentActions, "Quit", ConfirmQuit);
                else Control(documentActions, "Save as…", () => OpenFiles(true)).SetEnabled(owner.canSavePaint);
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
                transport.AddToClassList("transport-row");
                Control(transport, "«", () => JumpToStartMarker(false)).tooltip = "Previous Start or beginning";
                Control(transport, "−1f", () => Step(-1));
                play = Control(transport, "Play", TogglePlayback);
                play.AddToClassList("primary");
                recordButton = Control(transport, "Rec", ToggleRecording);
                recordButton.tooltip = "Record a layer transform or opacity change";
                recordButton.style.display = spatial ? DisplayStyle.Flex : DisplayStyle.None;
                recordButton.SetEnabled(false);
                Control(transport, "+1f", () => Step(1));
                Control(transport, "»", () => JumpToStartMarker(true)).tooltip = "Next Start or end";
                playbackMute = Control(transport, "Mute", TogglePlaybackMute);
                playbackMute.tooltip = "Mute all document sounds during playback";
                playbackMute.SetEnabled(false);
                if (spatial)
                {
                    Button extras = null;
                    extras = Control(transport, "Extras", () =>
                    {
                        owner.showExtras = !owner.showExtras;
                        extras.EnableInClassList("primary", owner.showExtras);
                    });
                    extras.tooltip = "Show viewpoint, sound and camera guides";
                    extras.EnableInClassList("primary", owner.showExtras);
                }
                clock = Control(transport, "", ToggleClock);
                clock.AddToClassList("title");
                clock.tooltip = "Show frame numbers on the clock and ruler";
                rateLabel = new ImmWorkspacePointer.Stepper(direction => owner.Run(() => ChangeRate(direction)));
                rateLabel.tooltip = "Global FPS · Stick up/down or scroll to change animation speed";
                transport.Add(rateLabel);
                previousDrawing = Control(transport, "‹ Key", () => StepDrawing(-1));
                nextDrawing = Control(transport, "Key ›", () => StepDrawing(1));
                previousDrawing.tooltip = "Previous drawing key";
                nextDrawing.tooltip = "Next drawing key";
                rangeButton = Control(transport, "Range", ToggleRange);
                earlier = Control(transport, "‹", () => SetWindow(owner.timelineStart - shownRange, shownRange));
                later = Control(transport, "›", () => SetWindow(owner.timelineStart + shownRange, shownRange));
                earlier.tooltip = "Earlier";
                later.tooltip = "Later";
                Control(transport, "Fit", () => SetWindow(0, fullRange));

                var scaleRow = Element(timelineBody, "timeline-scale");
                zoomBar = Element(scaleRow, "bar");
                zoomBar.AddToClassList("zoom");
                showCosts = spatial && owner.preferences.Counts;
                zoomBar.style.width = nameWidth + CostColumn;
                zoomBar.Add(new Label("Zoom"));
                Control(zoomBar, "−", () => Zoom(shownRange * 2));
                zoomSlider = Element(zoomBar, "scale");
                zoomSlider.generateVisualContent += PaintZoom;
                BindDrag(zoomSlider, value => Zoom(fullRange * Math.Pow(MinRange / fullRange, Mathf.Clamp01(value))));
                Control(zoomBar, "+", () => Zoom(shownRange / 2));
                costHeader.tooltip = "Estimated draw calls before culling, strokes and triangles in the visible drawing";
                costHeader.AddToClassList("cost-heading");
                costHeader.style.width = CostWidth;
                costHeader.style.display = showCosts ? DisplayStyle.Flex : DisplayStyle.None;
                zoomBar.Add(costHeader);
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
                    BuildHandReadout();
                    pointer = new ImmWorkspacePointer(owner.view.transform.parent, surface.transform, panel, scrollView, owner.ToolHand)
                        { PivotInput = PivotInput, CancelPivot = CancelPivot, ToggleGimbal = ToggleGimbal,
                          Paint = PaintInput, CancelPaint = CancelPaint, ToolStick = UpdateToolStick, FrameStick = UpdateFrameStick,
                          CanScrubDuringGesture = () => sweeping || DrawingLine,
                          DrawingTool = () => owner.paintTool is PaintTool.Brush or PaintTool.Line or
                              PaintTool.Grab or PaintTool.Thickness or PaintTool.Erase or PaintTool.Recolour or
                              PaintTool.Selection,
                          FreehandPainting = () => owner.paintTool == PaintTool.Brush &&
                              (ink.Count == 0 ? !pointer.Alternate : !straight),
                          ToggleHelp = () => { owner.PlayUiSound(guide != null); ToggleHelp(); },
                          PanelHidden = () => owner.PlayUiSound(true),
                          ToggleSelection = toggleSelection, Erase = QuickErase, Pick = PickColour };
                }
                scrollView.verticalScrollerVisibility = ScrollerVisibility.Hidden;
                timelineBody.Add(list);
                BuildLayerBar();
                BuildExposureBar();
                BuildRange();
                if (spatial)
                {
                    pointer.Haptics = owner.preferences.Haptics;
                    BuildSettingsPage();
                    BuildTransformPage();
                    BuildMonitorPage();
                    BuildPerformancePage();
                    BuildWorkspaceFooter();
                    pageTabs = Element(panel, "page-tabs");
                    pageTabs.style.marginTop = new StyleLength(StyleKeyword.Auto);
                    var row = Element(pageTabs, "bar");
                    AddShortcut(WorkspaceTab.Document, documentTab);
                    AddShortcut(WorkspaceTab.Settings, Shortcut(row, "Settings", "settings", () => ShowTab(WorkspaceTab.Settings)));
                    var performance = Shortcut(row, "Perf.", "performance", () => ShowTab(WorkspaceTab.Performance));
                    performance.tooltip = "Performance";
                    AddShortcut(WorkspaceTab.Performance, performance);
                    AddShortcut(WorkspaceTab.Tools, brush);
                    AddShortcut(WorkspaceTab.Colour, colorButton);
                    AddShortcut(WorkspaceTab.Transform, Shortcut(row, "Transform", "transform", () => ShowTab(WorkspaceTab.Transform)));
                    AddShortcut(WorkspaceTab.Monitor, Shortcut(row, "Monitor", "monitor", () => ShowTab(WorkspaceTab.Monitor)));
                    AddShortcut(WorkspaceTab.Timeline, timelineTab);
                    void AddShortcut(WorkspaceTab tab, Button button)
                    {
                        if (button.parent != row) row.Add(button);
                        shortcuts.Add(tab, button);
                    }
                    panel.style.paddingTop = 52;
                    pageHandle = new Label();
                    pageHandle.generateVisualContent += DrawGrip;
                    UpdatePageHandle(WorkspaceTab.Timeline);
                    pageHandle.AddToClassList("page-handle");
                    panel.Add(pageHandle);
                    pointer.SetPageHandle(pageHandle, LiftPage);
                    pointer.LayoutChanged = SaveLayout;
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
                RefreshCameraLayers();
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

            private Button Control(VisualElement parent, string text, Action action, bool dismiss = false)
            {
                // Mouse, ray and direct touch share this one activation path.
                bool exit = dismiss || action == ClosePage;
                Action invoke = () =>
                {
                    owner.PlayUiSound(exit);
                    owner.Run(action);
                };
                var button = new Button(invoke) { text = text, userData = invoke };
                button.AddToClassList("control");
                parent.Add(button);
                return button;
            }

            private Button Shortcut(VisualElement parent, string text, string icon, Action action)
            {
                var button = Control(parent, text, action);
                var image = Resources.Load<VectorImage>($"PanelIcons/{icon}");
                if (image == null) return button;
                button.iconImage = Background.FromVectorImage(image);
                button.AddToClassList("panel-shortcut");
                foreach (var child in button.Children()) child.pickingMode = PickingMode.Ignore;
                return button;
            }

            private Button timelineTab;
            private VisualElement workspaceFooter, timelineOptions;
            private Button clipSnap, frameSnap, newClipStart;
            private readonly VisualElement pageTabs;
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
                timelineOptions.AddToClassList("frame-tools");
                timelineOptions.style.height = 38;
                // Keep history in a stable row when frame tools give way to key controls.
                timelineOptions.Add(undo);
                timelineOptions.Add(redo);
                timelineOptions.Add(fadeFill.parent);
                timelineOptions.Add(onion);
                timelineOptions.Add(onionRange);
                timelineOptions.Add(rangeButton);
                clipSnap = Control(timelineOptions, "Snap clips/keys", () =>
                {
                    snapToItems = !snapToItems;
                    clipSnap.EnableInClassList("primary", snapToItems);
                });
                clipSnap.tooltip = "Snap to clip edges and keys";
                frameSnap = Control(timelineOptions, "Snap frames", () =>
                {
                    owner.snapKeys = !owner.snapKeys;
                    frameSnap.EnableInClassList("primary", owner.snapKeys);
                });
                frameSnap.EnableInClassList("primary", owner.snapKeys);
                newClipStart = Control(timelineOptions, "", () =>
                {
                    startAtPlayhead = !startAtPlayhead;
                    RefreshStart();
                });
                RefreshStart();
                void RefreshStart()
                {
                    newClipStart.text = startAtPlayhead ? "New clips · Playhead" : "New clips · Beginning";
                    newClipStart.EnableInClassList("primary", startAtPlayhead);
                }
                workspaceFooter.Add(feedback);
            }

            private bool BeginPage(Vector2? size = null, bool fromDocument = false)
            {
                if (page != null || owner.loading || owner.awaitingCommit || owner.pending != 0) return false;
                // A dialog can depend on the current layer or selection until it closes.
                bool inDocument = fromDocument && floating.ContainsKey(WorkspaceTab.Document);
                foreach (var window in floating)
                    window.Value.Panel.SetEnabled(inDocument && window.Key == WorkspaceTab.Document);
                page = new VisualElement();
                page.style.flexGrow = 1;
                if (inDocument)
                {
                    panel.SetEnabled(false);
                    documentClose.SetEnabled(false);
                    documentHome.style.display = DisplayStyle.None;
                    documentBody.Add(page);
                    return true;
                }
                if (documentBody?.parent == panel) documentBody.style.display = DisplayStyle.None;
                if (IsSpatial) documentActions.style.display = DisplayStyle.None;
                if (settingsBody?.parent == panel) settingsBody.style.display = DisplayStyle.None;
                if (transformBody?.parent == panel) transformBody.style.display = DisplayStyle.None;
                if (monitorBody?.parent == panel) monitorBody.style.display = DisplayStyle.None;
                if (performanceBody?.parent == panel) performanceBody.style.display = DisplayStyle.None;
                if (pageHandle != null) pageHandle.style.display = DisplayStyle.None;
                if (pageTabs != null) pageTabs.style.display = DisplayStyle.None;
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
                if (IsSpatial) ResizeWorkspace(size ?? TimelineSize);
                else panel.style.width = 960;
                // Keep the pointer cursor above both views.
                panel.Insert(0, page);
                return true;
            }

            private void ClosePage()
            {
                loadNotice = null;
                loadStage = 0;
                CloseSound();
                CloseViewpoint();
                owner.CancelImport();
                folderRequest++;
                onionPreviewToggle = null;
                bool inDocument = page.parent == documentBody;
                page.RemoveFromHierarchy();
                page = null;
                foreach (var window in floating.Values) window.Panel.SetEnabled(true);
                if (inDocument)
                {
                    panel.SetEnabled(true);
                    documentClose.SetEnabled(true);
                    documentHome.style.display = DisplayStyle.Flex;
                }
                if (pageHandle != null) pageHandle.style.display = DisplayStyle.Flex;
                if (IsSpatial) documentActions.style.display = DisplayStyle.Flex;
                fileList = null;
                rates = null;
                keyboard = null;
                inputChanged = null;
                savingCopy = false;
                if (pointer != null) pointer.ScrollTarget = list.Q<ScrollView>();
                if (inDocument) return;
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
                costs.Clear();
                nextCostSample = 0;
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
                    if (node.Info.Type == ImmDocument.LayerType.Picture) { OpenPicture(node); return; }
                    if (node.Info.Type == ImmDocument.LayerType.Model) { OpenModel(node); return; }
                    if (node.Info.Type == ImmDocument.LayerType.SpawnArea) { OpenViewpoint(node); return; }
                    int id = node.Info.Id;
                    if (!folded.Add(id)) folded.Remove(id);
                    if (owner.boundProject != null) owner.projectFlagsChanged = true;
                    RefreshRows();
                });
                fold.generateVisualContent += context =>
                {
                    if (fold.ClassListContains("viewpoint")) DrawLayerIcon(context, LayerIcon.Viewpoint);
                    else if (fold.ClassListContains("picture")) DrawLayerIcon(context, LayerIcon.Picture);
                    else if (fold.ClassListContains("model")) DrawLayerIcon(context, LayerIcon.Model);
                    else PaintSpeaker(context);
                };
                var name = Control(row, "", () => Select((LayerNode)row.userData));
                name.AddToClassList("name");
                var cost = new Label { pickingMode = PickingMode.Ignore };
                cost.AddToClassList("paint-cost");
                cost.style.width = CostWidth;
                name.Add(cost);
                var box = Control(row, "", () =>
                {
                    int id = ((LayerNode)row.userData).Info.Id;
                    if (!owner.workspaceBoxes.Add(id)) owner.workspaceBoxes.Remove(id);
                    if (owner.boundProject != null) owner.projectFlagsChanged = true;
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

            private void UpdatePaintCosts()
            {
                // One snapshot for the visible timeline, independent of the number of
                // recycled rows. Never read stroke points to populate the list.
                if (Time.unscaledTime < nextCostSample) return;
                nextCostSample = Time.unscaledTime + 0.125f;
                if (costBuffer.Length < owner.layers.Length)
                    costBuffer = new PaintLayerCost[owner.layers.Length];
                int count = owner.loading ? -1 : ImmNativePlugin.GetPaintLayerCosts(owner.Doc, costBuffer);
                if (count > costBuffer.Length)
                {
                    costBuffer = new PaintLayerCost[count];
                    count = ImmNativePlugin.GetPaintLayerCosts(owner.Doc, costBuffer);
                }
                bool available = count >= 0 && count <= costBuffer.Length;
                if (!available) count = 0;
                bool changed = costsAvailable != available || costs.Count != count;
                for (int i = 0; i < count && !changed; ++i)
                {
                    var cost = costBuffer[i];
                    changed = !costs.TryGetValue(cost.layer, out var old) || old.strokes != cost.strokes ||
                        old.triangles != cost.triangles || old.drawCalls != cost.drawCalls;
                }
                if (!changed) return;
                costsAvailable = available;
                costs.Clear();
                for (int i = 0; i < count; ++i) costs[costBuffer[i].layer] = costBuffer[i];
                list.Query<Label>(className: "paint-cost").ForEach(DisplayCost);
            }

            private void DisplayCost(Label label)
            {
                if (label.userData is not LayerNode node) return;
                if (Hidden(node) || !costs.TryGetValue(node.Info.Id, out var cost))
                {
                    label.text = costsAvailable ? "—" : "Unavailable";
                    label.parent.tooltip = node.Info.Name;
                    return;
                }
                static string Compact(uint n) => n >= 1000000 ? $"{n / 1000000f:0.#}M" :
                    n >= 10000 ? $"{n / 1000f:0.#}k" : $"{n}";
                label.text = $"{Compact(cost.drawCalls)} / {Compact(cost.strokes)} / {Compact(cost.triangles)}";
                label.parent.tooltip = $"{node.Info.Name} · {cost.drawCalls:N0} estimated draw calls · {cost.strokes:N0} strokes · {cost.triangles:N0} triangles";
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
                bool picture = node.Info.Type == ImmDocument.LayerType.Picture;
                bool viewpoint = node.Info.Type == ImmDocument.LayerType.SpawnArea;
                bool model = node.Info.Type == ImmDocument.LayerType.Model;
                bool settings = sound || viewpoint || picture || model;
                fold.EnableInClassList("model", model);
                fold.EnableInClassList("viewpoint", viewpoint);
                fold.EnableInClassList("picture", picture);
                fold.text = settings ? "" : folded.Contains(node.Info.Id) ? "+" : "−";
                fold.tooltip = settings ? $"{node.Info.Type} settings" : "";
                fold.EnableInClassList("speaker", sound);
                fold.style.visibility = settings || node.Children.Count > 0 ? Visibility.Visible : Visibility.Hidden;
                fold.MarkDirtyRepaint();
                // Each icon takes 40 pixels plus its two 3-pixel margins.
                int width = layersOnly ? DefaultNameWidth - 5 * 46 : nameWidth - 6 * 46;
                int indent = Math.Min(Math.Min(64, width - 60), depth * 14);
                fold.style.marginLeft = 3 + indent;
                var name = (Button)row[2];
                name.text = string.IsNullOrEmpty(node.Info.Name) ? "(unnamed)" : node.Info.Name;
                if (IsCamera(node.Info.Id)) name.tooltip = $"Camera · {name.text}";
                else name.tooltip = name.text;
                name.style.width = width - indent + CostColumn;
                bool showCost = showCosts && node.Info.Type == ImmDocument.LayerType.Paint;
                name.style.paddingRight = showCost ? CostWidth + 4 : 8;
                var cost = name.Q<Label>(className: "paint-cost");
                cost.style.display = showCost ? DisplayStyle.Flex : DisplayStyle.None;
                cost.userData = showCost ? node : null;
                if (showCost) DisplayCost(cost);
                bool inherited = Locked(node.Parent);
                bool locked = inherited || owner.workspaceLocked.Contains(node.Info.Id);
                name.SetEnabled(!IsSpatial || !locked);
                var box = row[3];
                box.SetEnabled(node.Info.Type is ImmDocument.LayerType.Group or ImmDocument.LayerType.Paint or
                    ImmDocument.LayerType.Picture or ImmDocument.LayerType.Model);
                box.EnableInClassList("primary", owner.workspaceBoxes.Contains(node.Info.Id));
                box.MarkDirtyRepaint();
                var padlock = row[4];
                padlock.SetEnabled(!inherited);
                padlock.EnableInClassList("locked", locked);
                padlock.tooltip = inherited ? "Parent group locked" : "Toggle workspace lock";
                padlock.MarkDirtyRepaint();
                name.style.opacity = hidden || Hidden(node.Parent) ? 0.5f : 1;
                var transform = row[5];
                transform.SetEnabled(node.Parent != null && !locked && IsSpatial);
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
                bool wasLocked = SelectionLocked;
                if (!owner.workspaceLocked.Add(node.Info.Id)) owner.workspaceLocked.Remove(node.Info.Id);
                if (owner.boundProject != null) owner.projectFlagsChanged = true;
                bool locked = SelectionLocked;
                if (transformLayer >= 0 && locked) SetTransformTarget(-1);
                if (IsSpatial && !wasLocked && locked && node.Parent != null)
                {
                    // Locking an ancestor also removes its children from the selection targets.
                    keySelection.Clear();
                    clipLayer = -1;
                    Select(node.Parent);
                }
                keyTick = -1;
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

            private bool IsViewpointMarker(int id) => owner.treeNodes.TryGetValue(id, out var node) &&
                node.Info.Type == ImmDocument.LayerType.SpawnArea;

            private void ToggleVisibility(int id)
            {
                if (owner.TimelinePreviewActive) return;
                if (owner.workspaceHidden.Contains(id))
                {
                    if (!IsViewpointMarker(id) && !owner.document.ClearLayerVisibilityOverride(id)) return;
                    owner.workspaceHidden.Remove(id);
                }
                else
                {
                    if (!IsViewpointMarker(id) && !owner.document.SetLayerVisible(id, false)) return;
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
                PaintKeyRange(context);
                ProjectLayerKeys(pen, node, data, start, end, pixels, channel);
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
                    zoomBar.style.width = width + CostColumn;
                    list.RefreshItems();
                }
                BindDrag(handle, (fraction, start) =>
                {
                    if (start) Begin(fraction);
                    // The pointer is local to a moving handle. Measure from the laid-out
                    // edge so repeated samples before the next layout do not accumulate.
                    float edge = zoomBar.layout.width + (fraction - anchor) * handle.layout.width;
                    // The main panel may be showing a narrower page while Timeline floats.
                    Resize(Mathf.Clamp(Mathf.RoundToInt(edge) - CostColumn, 336,
                        Mathf.Max(336, (int)timelineBody.contentRect.width - 320 - CostColumn)));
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
                        if (keyRangeTrack == target) { UpdateKeyRange(fraction); return; }
                        // Touching a locked timeline row can still scrub the playhead.
                        bool canPick = !IsSpatial || !Locked(node);
                        if (start && canPick)
                        {
                            Select(node);
                            if (!RootActions) PickClip(node, fraction);
                        }
                        if (canPick && (editingKeys || RootActions) && DragLayerKey(target, node, fraction, start)) return;
                        if (canPick && start && editingKeys && Ready && pointer?.GrippingControl != true)
                        {
                            BeginKeyRange(target, fraction);
                            return;
                        }
                    }
                    double seconds = owner.timelineStart + Mathf.Clamp01(fraction) * owner.timelineRange;
                    // A painted exposure owns its entire cell, including its right half.
                    if (owner.snapKeys) seconds = FrameAt(seconds) / (double)owner.timelineFrameRate;
                    Seek(seconds);
                }, commit =>
                {
                    if (target == ruler) { FinishRange(commit); return; }
                    if (target == keyRangeTrack) { FinishKeyRange(commit); return; }
                    FinishClip(target, commit);
                    FinishLayerKeyDrag(target, commit);
                });
                if (target == ruler)
                {
                    ((ImmWorkspacePointer.Slider)target.userData).Grab = GrabRange;
                    return;
                }
                var rowSlider = (ImmWorkspacePointer.Slider)target.userData;
                rowSlider.NearGripOnly = true;
                rowSlider.Grab = fraction =>
                {
                    if (target.parent?.userData is not LayerNode node || (IsSpatial && Locked(node))) return false;
                    bool keys = editingKeys || (!rangeOpen && owner.IsRootScope && node == owner.ScopeNode);
                    if (keys && DragLayerKey(target, node, fraction, true))
                    {
                        Select(node);
                        return true;
                    }
                    if (SpatialTransformOrOpacityKeys && owner.selected == node.Info.Id) PickClip(node, fraction);
                    return GrabClip(target, node, fraction);
                };
            }

            private static void BindDrag(VisualElement target, Action<float> scrub) =>
                BindDrag(target, (fraction, _) => scrub(fraction), null);

            private static void BindDrag(VisualElement target, Action<float, bool> scrub, Action<bool> finish)
            {
                var slider = new ImmWorkspacePointer.Slider { Sample = scrub, Finish = finish };
                target.userData = slider;
                target.RegisterCallback<PointerDownEvent>(e =>
                {
                    if (e.button != 0) return;
                    target.CapturePointer(e.pointerId);
                    slider.LocalY = e.localPosition.y;
                    scrub(e.localPosition.x / target.layout.width, true);
                    e.StopPropagation();
                });
                target.RegisterCallback<PointerMoveEvent>(e =>
                {
                    if (!target.HasPointerCapture(e.pointerId)) return;
                    slider.LocalY = e.localPosition.y;
                    scrub(e.localPosition.x / target.layout.width, false);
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
                    if (keySelection.Count == 0) return;
                    keySelection.Clear();
                    keyTick = -1;
                    list.RefreshItems();
                });
                if (owner.treeNodes.TryGetValue(owner.selected, out var node) &&
                    owner.timelineData.TryGetValue(owner.selected, out var data) &&
                    owner.TrySampleSequence(node, data, SequenceTick(time), out int slot, out _, out _))
                    owner.frame = slot.ToString(CultureInfo.InvariantCulture);
            }

            private void Step(int delta)
            {
                if (!owner.timelineClockValid) return;
                double rate = owner.timelineFrameRate;
                double from = PlayheadTime;
                // Rapid taps and stick reversals can arrive before the clock catches
                // up. Pending seeks are absolute, while the ruler shows one pass.
                if (SeekingFrame && !owner.TimelinePreviewActive)
                {
                    long pending = owner.queuedTimelineSeekTicks ?? owner.requestedTimelineSeekTicks;
                    long start = RootOccurrenceTick(owner.timelineClock, 0);
                    if (pending >= start) from = (pending - start) / (double)SequenceTicksPerSecond;
                }
                // At an exclusive out point the playhead can be one tick shy of
                // the next frame. Rounding from there would skip a frame on +1.
                double target = owner.snapKeys
                    ? Math.Ceiling((FrameAt(from) + delta) * (double)SequenceTicksPerSecond / rate)
                        / SequenceTicksPerSecond
                    : from + delta / rate;
                Seek(target, snap: false);
            }

            private void JumpToStartMarker(bool forward)
            {
                if ((!Ready && !owner.TimelinePreviewActive) || !owner.timelineClockValid) return;
                long now = PlayheadTick;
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
                double anchor = (PlayheadTime - shownStart) / shownRange;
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
                ResetFrameStick();
                layersOnly = !layersOnly;
                if (layersOnly)
                {
                    if (recordArmed) ArmRecording(false);
                    if (owner.timelineClockValid && Playing) TogglePlayback();
                }
                LayoutTimeline();
            }

            private void LayoutTimeline()
            {
                if (layersOnly) LayoutDrawingBar(false);
                LayoutKeyActions();
                exposureBar.style.display = zoomBar.style.display = ruler.style.display = transport.style.display = layersOnly ? DisplayStyle.None : DisplayStyle.Flex;
                mode.text = layersOnly ? "Timeline" : "Layers only";
                if (IsSpatial)
                {
                    undo.style.display = redo.style.display = rangeOpen && !layersOnly ? DisplayStyle.None : DisplayStyle.Flex;
                    clipSnap.style.display = frameSnap.style.display = newClipStart.style.display = transport.style.display;
                }
                deleteClip.style.display = transport.style.display;
                onion.style.display = onionRange.style.display = rangeButton.style.display = transport.style.display;
                if (!IsSpatial) panel.style.width = layersOnly ? 610 : 960;
                list.RefreshItems();
            }

            internal void Update(bool visible)
            {
                var loaded = owner.document != null && owner.document.IsLoaded ? owner.document : null;
                if (pass?.Released == true)
                {
                    if (loaded == null || volumeDocument != loaded) CancelPaint();
                    else UpdateReleasedPass();
                }
                if (pendingLineRelease && (!visible || loaded == null))
                    CancelPaint();
                if (volumeDocument != loaded)
                {
                    volumeDocument = loaded;
                    playbackMute.SetEnabled(loaded != null);
                    playbackMute.EnableInClassList("primary", loaded != null && loaded.GetVolume() == 0);
                }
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
                DrawWireframe();
                DrawLayerBoxes();
                panel.style.display = visible ? DisplayStyle.Flex : DisplayStyle.None;
                if (IsSpatial) UpdateGuide(visible);
                foreach (var item in floating.Values) item.Panel.style.display = panel.style.display;
                if (IsSpatial) UpdateMonitor(visible);
                if (IsSpatial && visible && (floating.ContainsKey(WorkspaceTab.Performance) ||
                    (activeTab == WorkspaceTab.Performance && page == null))) UpdatePerformancePage();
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
                if (IsSpatial && DocumentVisible) UpdateDocumentPage();
                if (IsSpatial && page == null && (activeTab == WorkspaceTab.Transform || floating.ContainsKey(WorkspaceTab.Transform)))
                    refreshTransform();
                if (pendingLineRelease && !SeekingFrame) PublishReleasedLine();
                bool objectGrip = selectionGrip != null || layerGrip != null;
                bool supportBrush = !objectGrip && page == null && owner.paintTool == PaintTool.Brush &&
                    owner.navigation.SupportHandOnly(owner.leftHanded);
                pointer?.Update(owner.navigation.Grabbing || objectGrip, page != null, supportBrush);
                if (story != null) return;
                if (showingAltLine != UsingAltLine) refreshTool?.Invoke();
                if (pointer != null) UpdateHandReadout();
                if (pointer != null) ShowTip(page == null ? pointer.BrushPose : null);
                brushGrid?.UpdateTip(page == null && poseLayer < 0 && pointer?.BrushPose is Pose tip ?
                    TipPosition(tip) : null, owner.navigation.View);
                DrawOnion();
                DrawSelection();
                DrawGimbal();
                updateSound?.Invoke();
                updateViewpoint?.Invoke();
                if (page != null && !floating.ContainsKey(WorkspaceTab.Timeline) &&
                    !(page.parent == documentBody && activeTab == WorkspaceTab.Timeline)) return;
                UpdateFeedback();
                if (activeTab != WorkspaceTab.Timeline)
                {
                    string name = owner.treeNodes.TryGetValue(owner.selected, out var layer) ? layer.Info.Name : "No layer";
                    long current = FrameAt(PlayheadTime);
                    if (current != toolFrame || name != toolLayerName)
                    {
                        toolFrame = current;
                        toolLayerName = name;
                        toolLayer.text = $"{name}    /    Frame {current}";
                    }
                    if (!TimelineVisible) return;
                }
                if (showCosts && loaded != null) UpdatePaintCosts();
                bool canCreate = CreationParent() != null;
                bool moveStrokes = selectedCount > 0;
                addPaint.text = moveStrokes ? "+ Move" : "+ Paint";
                addPaint.tooltip = moveStrokes ? "Move selected strokes to a new paint layer" : "Create an empty paint layer";
                addPaint.SetEnabled(canCreate && (!moveStrokes || (owner.canSavePaint && SelectionCurrent())));
                addGroup.SetEnabled(canCreate);
                addViewpoint.SetEnabled(canCreate && owner.canSavePaint);
                addCamera.SetEnabled(canCreate && cameraTrack != null && owner.canSavePaint);
                addSequence.SetEnabled(canCreate);
                addPicture.SetEnabled(canCreate && owner.canSavePaint);
                addModel.SetEnabled(canCreate && owner.canSavePaint);
                UpdateLayerArrows();
                deleteClip.SetEnabled(CanDeleteClip(out _));
                UpdateRecording();
                if (layersOnly) { needle.style.display = DisplayStyle.None; return; }
                UpdateClipButtons();
                UpdateExposureBar();
                string caption = Playing ? "Pause" : "Play";
                if (play.text != caption) play.text = caption;
                if (rulerRate != owner.timelineFrameRate) UpdateRuler();
                long frame = FrameAt(PlayheadTime);
                if (frame != lastFrame && draggedTrack == null && clipTrack == null)
                {
                    lastFrame = frame;
                    clock.text = showFrameNumbers ? $"{frame:D8}" : Timecode(frame);
                }
                double fraction = (PlayheadTime - owner.timelineStart) / owner.timelineRange;
                needle.style.display = fraction >= 0 && fraction <= 1 ? DisplayStyle.Flex : DisplayStyle.None;
                if (ruler.layout.width > 0) needle.style.left = ruler.parent.layout.x + ruler.layout.x + (float)fraction * ruler.layout.width;
            }

            public void Dispose()
            {
                EndStoryPreview();
                CloseSound();
                CloseViewpoint();
                owner.CancelImport();
                folderRequest++;
                EndSelectionGrip();
                if (loopRange && owner.document != null) ApplyLoop(false, 0, 0);
                ReleaseGrid();
                ReleaseWireframe();
                ReleaseMonitor();
                brushGrid?.Dispose();
                if (boxMesh != null) UnityEngine.Object.Destroy(boxMesh);
                if (boxMaterial != null) UnityEngine.Object.Destroy(boxMaterial);
                FinishOpacityRecording(false);
                CloseGuide();
                pointer?.Dispose();
                foreach (var item in floating.Values)
                {
                    item.Pose.gameObject.SetActive(false);
                    UnityEngine.Object.Destroy(item.Pose.gameObject);
                }
                floating.Clear();
                if (tipObject != null) UnityEngine.Object.Destroy(tipObject);
                preview?.Dispose();
                erasePreview?.Dispose();
                ClearPointSweep();
                ReleaseSelectionPreviews(0);
                previousPass?.Dispose();
                gimbal.Dispose();
                DisposePicker();
                ReleaseOnion();
                if (outlineMesh != null) UnityEngine.Object.Destroy(outlineMesh);
                if (outlineMaterial != null) UnityEngine.Object.Destroy(outlineMaterial);
                if (volumeMaterial != null) UnityEngine.Object.Destroy(volumeMaterial);
                stamp?.Dispose();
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
