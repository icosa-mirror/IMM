using System;
using System.Collections.Generic;
using ImmPlayer.Authoring;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using UnityEngine.UIElements;
using N = ImmPlayer.ImmLiveEditNative;

namespace ImmPlayer
{
    public sealed partial class ImmLiveEditPanel
    {
        private bool showExtras = true;

        private sealed class CameraTrackState
        {
            internal int First;
            internal ImmCameraLens[] Lenses;
            internal ImmCameraCut[] Cuts;
            internal long Bytes => Lenses.LongLength * 12 + Cuts.LongLength * 16 + sizeof(int);

            internal int Queue(int doc) => ImmLiveDrawingEdits.SetCameraTrack(doc, First, Lenses, Cuts);

            internal bool Matches(CameraTrackState other)
            {
                if (other == null || First != other.First || Lenses.Length != other.Lenses.Length ||
                    Cuts.Length != other.Cuts.Length) return false;
                for (int i = 0; i < Lenses.Length; ++i)
                    if (Lenses[i].Layer != other.Lenses[i].Layer || Lenses[i].Aspect != other.Lenses[i].Aspect ||
                        Lenses[i].VerticalFovDegrees != other.Lenses[i].VerticalFovDegrees) return false;
                for (int i = 0; i < Cuts.Length; ++i)
                    if (Cuts[i].Tick != other.Cuts[i].Tick || Cuts[i].Layer != other.Cuts[i].Layer) return false;
                return true;
            }
        }

        private CameraTrackState ReadCameraTrack()
        {
            if (document == null || !document.TryGetCameraTrack(out int first, out var lenses, out var cuts))
                return null;
            return new CameraTrackState { First = first, Lenses = lenses, Cuts = cuts };
        }

        private sealed partial class TimelinePanel
        {
            private VisualElement monitorBody, monitorFrame;
            private Image monitorImage;
            private Label monitorStatus, cameraName, lensValue, cutValue;
            private float displayedFov;
            private Button addCamera, monitorCreate, cameraDefault, cutButton, followCuts, cameraTarget;
            private VisualElement lensRow, shotRow;
            private Camera monitorCamera;
            private Mesh cameraBody, viewpointMarker, soundMarker;
            private readonly List<(int id, bool sound)> markers = new();
            private RenderTexture monitorTexture;
            private CameraTrackState cameraTrack;
            private ulong cameraRevision = ulong.MaxValue;
            private int monitorLayer = -1, displayedCamera = -1, gridDivisions, monitorPixels = 640;

            // Cameras use native group transforms, but are leaves in the project hierarchy.
            private bool IsLayerGroup(LayerNode node) =>
                node.Info.Type == ImmDocument.LayerType.Group && !IsCamera(node.Info.Id);

            private bool IsCamera(int id)
            {
                if (cameraTrack != null)
                    foreach (var lens in cameraTrack.Lenses)
                        if (lens.Layer == id) return true;
                return false;
            }

            private void CreateCamera()
            {
                if (!Ready || cameraTrack == null || !owner.canSavePaint || owner.view == null) return;
                var parent = CreationParent();
                if (parent == null || !TryWorldToInk(parent.Info.Id, out var toParent))
                { Notice("Select an unlocked parent with nonzero scale."); return; }
                var eye = owner.view.transform;
                var cameraLocal = toParent * Matrix4x4.TRS(eye.position, eye.rotation, new Vector3(1, 1, -1));
                CreateLayer(NewLayer.Group, (id, previous, tick) =>
                {
                    // Publish the group's placement and lens before retaining the whole
                    // camera as one creation in the layer undo history.
                    owner.Submit("Position camera", () =>
                    {
                        var properties = WithPose(N.Properties.Empty, cameraLocal);
                        properties.mask = 4;
                        N.Check(N.ImmAuthoring_LayerSetProperties(owner.Doc, id, ref properties));
                        owner.continueDrawingCopy = _ => BindCamera(id, previous, tick);
                        return 0;
                    });
                });
            }

            private void BindCamera(int id, int previous, long tick)
            {
                owner.Submit("Create camera", () =>
                {
                    var track = owner.ReadCameraTrack();
                    if (track == null) return -3;
                    if (track.Lenses.Length == 0) track.First = id;
                    Array.Resize(ref track.Lenses, track.Lenses.Length + 1);
                    track.Lenses[^1] = new ImmCameraLens { Layer = id, VerticalFovDegrees = VerticalFov(35), Aspect = 16f / 9 };
                    N.Check(track.Queue(owner.Doc));
                    owner.continueDrawingCopy = _ =>
                    {
                        owner.RememberAddedLayer(id, previous, "Create camera");
                        monitorLayer = id;
                        SetTransformTarget(id);
                        if (tick > 0) owner.PositionNewClip(id, tick);
                    };
                    return 0;
                });
            }

            private void EditCamera(string label, Action<CameraTrackState, int> edit)
            {
                if (!Ready || !IsCamera(monitorLayer) || !owner.canSavePaint) return;
                if (Playing) owner.document.Pause();
                owner.Submit(label, () =>
                {
                    owner.RecordTimelineBefore(monitorLayer, CameraTrackProperty);
                    var track = owner.ReadCameraTrack();
                    if (track == null) return -3;
                    int index = Array.FindIndex(track.Lenses, c => c.Layer == monitorLayer);
                    if (index < 0 || !track.Matches(owner.historyRecording.Before.Cameras)) return -4;
                    edit(track, index);
                    return track.Queue(owner.Doc);
                });
            }

            private void ToggleCut()
            {
                if (!owner.IsRootScope || !owner.timelineClockValid) return;
                long tick = owner.timelineClock.local;
                EditCamera("Camera cut", (track, _) =>
                {
                    var cuts = new List<ImmCameraCut>(track.Cuts);
                    int at = cuts.FindIndex(c => c.Tick >= tick);
                    var shot = new ImmCameraCut { Tick = tick, Layer = monitorLayer };
                    if (at < 0) cuts.Add(shot);
                    else if (cuts[at].Tick != tick) cuts.Insert(at, shot);
                    else if (cuts[at].Layer != monitorLayer) cuts[at] = shot;
                    else cuts.RemoveAt(at);
                    track.Cuts = cuts.ToArray();
                });
            }

            private void StepCamera(int direction)
            {
                if (cameraTrack == null || cameraTrack.Lenses.Length == 0) return;
                var lenses = cameraTrack.Lenses;
                int at = Array.FindIndex(lenses, c => c.Layer == monitorLayer);
                if (at < 0) at = direction > 0 ? -1 : 0;
                monitorLayer = lenses[(at + direction + lenses.Length) % lenses.Length].Layer;
            }

            private void BuildMonitorPage()
            {
                monitorBody = Element(panel, "monitor");
                monitorBody.style.flexGrow = 1;
                monitorBody.style.display = DisplayStyle.None;
                var top = Element(monitorBody, "bar");
                Control(top, "‹", () => StepCamera(-1));
                cameraName = new Label { enableRichText = false };
                cameraName.AddToClassList("file-path");
                top.Add(cameraName);
                Control(top, "›", () => StepCamera(1));
                followCuts = Control(top, "Follow cuts", () => monitorLayer = monitorLayer < 0 ? displayedCamera : -1);
                cameraTarget = Control(top, "Transform", () =>
                {
                    if (!Ready || !IsCamera(monitorLayer)) return;
                    FocusLayer(monitorLayer, "Camera");
                    SetTransformTarget(monitorLayer);
                });
                monitorCreate = Control(top, "+ Camera", CreateCamera);
                monitorFrame = Element(monitorBody, "monitor-frame");
                monitorFrame.style.flexGrow = 1;
                monitorFrame.style.alignItems = Align.Center;
                monitorFrame.style.justifyContent = Justify.Center;
                monitorFrame.style.backgroundColor = Color.black;
                monitorImage = new Image { pickingMode = PickingMode.Ignore, scaleMode = ScaleMode.StretchToFill };
                monitorImage.style.position = Position.Absolute;
                monitorImage.generateVisualContent += DrawMonitorGrid;
                monitorFrame.Add(monitorImage);
                monitorStatus = new Label();
                monitorFrame.Add(monitorStatus);

                lensRow = Element(monitorBody, "bar");
                void Adjust(float degrees) => EditCamera("Camera lens", (track, i) =>
                    track.Lenses[i].VerticalFovDegrees = Mathf.Clamp(track.Lenses[i].VerticalFovDegrees + degrees, 1, 179));
                Control(lensRow, "−", () => Adjust(-5));
                lensValue = new Label();
                lensValue.style.width = 178;
                lensRow.Add(lensValue);
                Control(lensRow, "+", () => Adjust(5));
                void Aspect(string label, float ratio) => Control(lensRow, label, () =>
                    EditCamera("Camera aspect", (track, i) => track.Lenses[i].Aspect = ratio));
                Aspect("16:9", 16f / 9);
                Aspect("4:3", 4f / 3);
                Aspect("1:1", 1);
                Aspect("9:16", 9f / 16);
                shotRow = Element(monitorBody, "bar");
                cameraDefault = Control(shotRow, "Default", () => EditCamera("Default camera",
                    (track, _) => track.First = monitorLayer));
                cutButton = Control(shotRow, "Cut here", ToggleCut);
                cutValue = new Label();
                shotRow.Add(cutValue);
                var options = Element(monitorBody, "bar");
                Button grid = null;
                grid = Control(options, "Grid off", () =>
                {
                    gridDivisions = gridDivisions == 0 ? 3 : gridDivisions == 3 ? 2 : 0;
                    grid.text = gridDivisions == 3 ? "Thirds" : gridDivisions == 2 ? "Centre" : "Grid off";
                    monitorImage.MarkDirtyRepaint();
                });
                options.Add(new Label("Resolution"));
                foreach (int width in new[] { 320, 640, 1280, 1920 })
                {
                    Button choice = null;
                    choice = Control(options, $"{width}", () =>
                    {
                        monitorPixels = width;
                        foreach (var child in options.Children())
                            if (child != grid) child.EnableInClassList("primary", child == choice);
                    });
                    choice.EnableInClassList("primary", width == monitorPixels);
                }
                var export = Element(monitorBody, "bar");
                exportFrame = Control(export, "Export Current Frame", () => OpenCameraRender(true));
                renderCamera = Control(export, "Render Camera", () => OpenCameraRender(false));
            }

            private void DrawMonitorGrid(MeshGenerationContext context)
            {
                if (gridDivisions == 0) return;
                var rect = monitorImage.contentRect;
                var pen = context.painter2D;
                pen.strokeColor = new Color(1, 1, 1, 0.65f);
                pen.lineWidth = 1.5f;
                pen.BeginPath();
                for (int i = 1; i < gridDivisions; i++)
                {
                    float fraction = (float)i / gridDivisions;
                    float x = rect.width * fraction, y = rect.height * fraction;
                    pen.MoveTo(new Vector2(x, 0)); pen.LineTo(new Vector2(x, rect.height));
                    pen.MoveTo(new Vector2(0, y)); pen.LineTo(new Vector2(rect.width, y));
                }
                pen.Stroke();
            }

            private void RefreshCameraLayers()
            {
                if (cameraRevision != owner.revisions.Presented && owner.attached)
                {
                    var previous = cameraTrack;
                    cameraTrack = owner.ReadCameraTrack();
                    if (IsSpatial) RefreshMarkers();
                    cameraRevision = owner.revisions.Presented;
                    if (!IsCamera(monitorLayer)) monitorLayer = -1;
                    if (previous?.Matches(cameraTrack) != true && (previous != null || cameraTrack != null))
                        list.RefreshItems();
                }
            }

            private void UpdateMonitor(bool visible)
            {
                if (renderJob != null) { SetVisibleGuides(0); UpdateCameraRender(); return; }
                RefreshCameraLayers();
                DrawMarkers();
                DrawCameras();
                if (!visible || page?.ClassListContains("render-camera") == true ||
                    (activeTab != WorkspaceTab.Monitor && !floating.ContainsKey(WorkspaceTab.Monitor)) ||
                    (page != null && monitorBody.parent == panel))
                {
                    HideMonitor();
                    return;
                }
                bool fixedShot = IsCamera(monitorLayer);
                bool editable = fixedShot && Ready && owner.canSavePaint &&
                    owner.treeNodes.TryGetValue(monitorLayer, out var node) && !Locked(node);
                monitorCreate.SetEnabled(cameraTrack != null && owner.canSavePaint && CreationParent() != null);
                cameraTarget.SetEnabled(editable && owner.treeNodes[monitorLayer].Parent != null);
                followCuts.EnableInClassList("primary", !fixedShot);
                lensRow.SetEnabled(editable);
                shotRow.SetEnabled(editable);
                if (cameraTrack == null || cameraTrack.Lenses.Length == 0 ||
                    !owner.document.TryEvaluateCamera(out var lens, out var pose, monitorLayer))
                {
                    exportFrame.SetEnabled(false);
                    renderCamera.SetEnabled(false);
                    HideMonitor();
                    displayedCamera = -1;
                    cameraName.text = "Camera";
                    monitorStatus.text = cameraTrack == null ? "Camera support unavailable" :
                        cameraTrack.Lenses.Length == 0 ? "No camera in scene" : "Camera unavailable";
                    monitorStatus.style.display = DisplayStyle.Flex;
                    monitorImage.style.display = DisplayStyle.None;
                    displayedFov = 0;
                    lensValue.text = cutValue.text = "";
                    cameraDefault.EnableInClassList("primary", false);
                    return;
                }
                displayedCamera = lens.Layer;
                monitorStatus.style.display = DisplayStyle.None;
                monitorImage.style.display = DisplayStyle.Flex;
                cameraName.text = owner.treeNodes.TryGetValue(lens.Layer, out var source) ? source.Info.Name : "Camera";
                if (lens.VerticalFovDegrees != displayedFov)
                {
                    displayedFov = lens.VerticalFovDegrees;
                    lensValue.text = LensReadout(displayedFov);
                }
                cameraDefault.EnableInClassList("primary", cameraTrack.First == lens.Layer);
                bool canCut = owner.IsRootScope && owner.timelineClockValid;
                cutButton.SetEnabled(canCut);
                int lo = 0, hi = cameraTrack.Cuts.Length;
                long tick = owner.timelineClock.local;
                while (lo < hi)
                {
                    int mid = lo + (hi - lo) / 2;
                    if (cameraTrack.Cuts[mid].Tick < tick) lo = mid + 1;
                    else hi = mid;
                }
                bool atCut = canCut && lo < cameraTrack.Cuts.Length && cameraTrack.Cuts[lo].Tick == tick;
                cutButton.text = !atCut ? "Cut here" : cameraTrack.Cuts[lo].Layer == lens.Layer ? "Remove cut" : "Replace cut";
                cutValue.text = canCut ? $"{cameraTrack.Cuts.Length} cuts" : "Main timeline";
                RenderMonitor(lens, pose);
                exportFrame.SetEnabled(Ready && monitorTexture.IsCreated());
                renderCamera.SetEnabled(Ready && owner.IsRootScope && owner.timelineClockValid);
            }

            private void RefreshMarkers()
            {
                markers.Clear();
                foreach (var layer in owner.layers)
                {
                    if (layer.Type == ImmDocument.LayerType.SpawnArea)
                        markers.Add((layer.Id, false));
                    else if (layer.Type == ImmDocument.LayerType.Sound &&
                        ImmLiveDrawingEdits.GetSoundSpatial(owner.Doc, layer.Id, out var settings) == 0 &&
                        settings.Positional)
                        markers.Add((layer.Id, true));
                }
            }

            // Only the editing camera sees these helpers. Models, pictures, sound
            // playback and layer visibility are independent of the Extras switch.
            private void DrawMarkers()
            {
                if (!owner.showExtras || !owner.attached || owner.view == null) return;
                foreach (var (id, sound) in markers)
                {
                    if (!owner.treeNodes.TryGetValue(id, out var node) || Hidden(node) ||
                        !owner.PreviewCanEditLayer(id) || owner.document.GetLayerDiagnostics(id)?.IsWorldVisible != true)
                        continue;
                    var pose = N.Pivot.Empty;
                    if (N.ImmAuthoring_LayerGetWorldTransform(owner.Doc, id, ref pose) != 0) continue;
                    if (boxMesh == null) BuildBoxMesh();
                    if (sound && soundMarker == null) soundMarker = BuildMarker(true);
                    if (!sound && viewpointMarker == null) viewpointMarker = BuildMarker(false);
                    var parameters = new RenderParams(boxMaterial)
                    {
                        camera = owner.view, shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off
                    };
                    Graphics.RenderMesh(parameters, sound ? soundMarker : viewpointMarker, 0, LayerPlacement(pose));
                }
            }

            private static Mesh BuildMarker(bool sound)
            {
                var vertices = new List<Vector3>();
                void Edge(Vector3 a, Vector3 b) { vertices.Add(a); vertices.Add(b); }
                void Ring(Vector3 u, Vector3 v, float radius)
                {
                    Vector3 previous = radius * u;
                    for (int i = 1; i <= 32; ++i)
                    {
                        float angle = i * Mathf.PI / 16;
                        Vector3 next = radius * (Mathf.Cos(angle) * u + Mathf.Sin(angle) * v);
                        Edge(previous, next);
                        previous = next;
                    }
                }
                Ring(Vector3.right, Vector3.forward, sound ? 0.045f : 0.14f);
                if (sound)
                {
                    Ring(Vector3.up, Vector3.forward, 0.045f);
                    Ring(Vector3.right, Vector3.up, 0.045f);
                }
                else
                {
                    // The native viewing direction is -Z before the Unity reflection.
                    Vector3 tip = Vector3.back * 0.22f;
                    Edge(Vector3.zero, tip);
                    Edge(tip, new Vector3(-0.04f, 0, -0.16f));
                    Edge(tip, new Vector3(0.04f, 0, -0.16f));
                    Edge(Vector3.zero, Vector3.up * 0.09f);
                }
                var colors = new Color[vertices.Count];
                System.Array.Fill(colors, sound ? new Color(1, 0.72f, 0.24f, 0.8f) : new Color(0.35f, 0.85f, 1, 0.8f));
                var mesh = new Mesh { name = sound ? "Sound marker" : "Viewpoint marker", vertices = vertices.ToArray(), colors = colors };
                var indices = new int[vertices.Count];
                for (int i = 0; i < indices.Length; ++i) indices[i] = i;
                mesh.SetIndices(indices, MeshTopology.Lines, 0);
                return mesh;
            }

            private void DrawCameras()
            {
                if (!owner.showExtras || !owner.attached || owner.view == null || cameraTrack == null)
                {
                    SetVisibleGuides(0);
                    return;
                }
                int guides = 0;
                foreach (var camera in cameraTrack.Lenses)
                {
                    if (!owner.treeNodes.TryGetValue(camera.Layer, out var node) || Hidden(node) ||
                        !owner.PreviewCanEditLayer(camera.Layer) ||
                        !owner.document.TryEvaluateCamera(out var lens, out var pose, out float size, camera.Layer)) continue;
                    if (cameraBody == null) BuildCameraBody();
                    var placement = owner.navigation.View * Matrix4x4.TRS(pose.position, pose.rotation, Vector3.one * size);
                    var parameters = new RenderParams(boxMaterial)
                    {
                        camera = owner.view, shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off
                    };
                    Graphics.RenderMesh(parameters, cameraBody, 0, placement);
                    DrawCameraGuide(guides++, lens, placement);
                }
                SetVisibleGuides(guides);
            }

            private void BuildCameraBody()
            {
                if (boxMesh == null) BuildBoxMesh();
                var vertices = new List<Vector3>();
                var indices = new List<int>();
                void Edge(int a, int b) { indices.Add(a); indices.Add(b); }
                void Frame(float x, float y, float z)
                {
                    int start = vertices.Count;
                    vertices.Add(new Vector3(-x, -y, z));
                    vertices.Add(new Vector3(x, -y, z));
                    vertices.Add(new Vector3(x, y, z));
                    vertices.Add(new Vector3(-x, y, z));
                    for (int i = 0; i < 4; ++i) Edge(start + i, start + (i + 1) % 4);
                }
                // Body behind the optical centre, with a top finder to show roll.
                Frame(0.05f, 0.032f, -0.085f);
                Frame(0.05f, 0.032f, -0.025f);
                Frame(0.018f, 0.018f, -0.025f);
                Frame(0.018f, 0.018f, 0);
                for (int i = 0; i < 4; ++i) { Edge(i, i + 4); Edge(i + 8, i + 12); }
                vertices.Add(new Vector3(0, 0.055f, -0.085f));
                Edge(2, 16);
                Edge(3, 16);
                var colors = new Color[vertices.Count];
                Array.Fill(colors, new Color(0.18f, 0.85f, 1, 0.9f));
                cameraBody = new Mesh { name = "Camera body", vertices = vertices.ToArray(), colors = colors };
                cameraBody.SetIndices(indices, MeshTopology.Lines, 0);
            }

            private static Camera CreateSceneCamera(string name)
            {
                var go = new GameObject(name) { hideFlags = HideFlags.HideAndDontSave };
                var camera = go.AddComponent<Camera>();
                camera.enabled = false;
                camera.stereoTargetEye = StereoTargetEyeMask.None;
                camera.GetUniversalAdditionalCameraData().allowXRRendering = false;
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.cullingMask = 0; // The IMM renderer pass supplies the scene, without editor objects.
                camera.allowMSAA = false;
                camera.allowHDR = false;
                go.AddComponent<ImmCamera>();
                return camera;
            }

            private void RenderMonitor(ImmCameraLens lens, Pose pose)
            {
                if (monitorCamera == null) monitorCamera = CreateSceneCamera("IMM Monitor");
                var placement = owner.navigation.View;
                var forward = placement.MultiplyVector(pose.rotation * Vector3.forward);
                var up = placement.MultiplyVector(pose.rotation * Vector3.up);
                monitorCamera.transform.SetPositionAndRotation(placement.MultiplyPoint3x4(pose.position),
                    Quaternion.LookRotation(forward, up));
                float scale = forward.magnitude;
                monitorCamera.nearClipPlane = 0.01f * scale;
                monitorCamera.farClipPlane = 1000 * scale;
                monitorCamera.backgroundColor = owner.view.backgroundColor;
                monitorCamera.fieldOfView = lens.VerticalFovDegrees;
                int w = Mathf.Max(1, Mathf.RoundToInt(monitorPixels * Mathf.Min(1, lens.Aspect)));
                int h = Mathf.Max(1, Mathf.RoundToInt(monitorPixels / Mathf.Max(1, lens.Aspect)));
                if (monitorTexture == null || monitorTexture.width != w || monitorTexture.height != h)
                {
                    ReleaseMonitorTexture();
                    monitorTexture = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32)
                        { name = "IMM Monitor", hideFlags = HideFlags.HideAndDontSave };
                    monitorCamera.targetTexture = monitorTexture;
                    monitorImage.image = monitorTexture;
                }
                monitorCamera.aspect = lens.Aspect;
                var rect = monitorFrame.contentRect;
                if (rect.width > 0 && rect.height > 0)
                {
                    float fit = Mathf.Min(rect.width / w, rect.height / h);
                    monitorImage.style.width = w * fit;
                    monitorImage.style.height = h * fit;
                }
                monitorCamera.enabled = true;
            }

            internal void HideMonitor()
            {
                if (monitorCamera != null) monitorCamera.enabled = false;
            }

            private void ReleaseMonitorTexture()
            {
                if (monitorTexture == null) return;
                HideMonitor();
                monitorImage.image = null;
                monitorCamera.targetTexture = null;
                monitorTexture.Release();
                UnityEngine.Object.Destroy(monitorTexture);
                monitorTexture = null;
            }

            private void ReleaseMonitor()
            {
                ReleaseCameraRender();
                if (cameraBody != null) UnityEngine.Object.Destroy(cameraBody);
                if (soundMarker != null) UnityEngine.Object.Destroy(soundMarker);
                if (viewpointMarker != null) UnityEngine.Object.Destroy(viewpointMarker);
                foreach (var guide in cameraGuides)
                    UnityEngine.Object.Destroy(guide.Document.gameObject);
                cameraGuides.Clear();
                visibleGuides = 0;
                ReleaseMonitorTexture();
                if (monitorCamera != null) UnityEngine.Object.Destroy(monitorCamera.gameObject);
            }
        }
    }
}
