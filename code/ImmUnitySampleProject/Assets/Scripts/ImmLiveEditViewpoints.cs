using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UIElements;
using N = ImmPlayer.ImmLiveEditNative;
using Edits = ImmPlayer.Authoring.ImmLiveDrawingEdits;

namespace ImmPlayer
{
    public sealed partial class ImmLiveEditPanel
    {
        private sealed partial class TimelinePanel
        {
            private Action updateViewpoint;
            private Texture2D viewpointImage;
            private Camera snapshotCamera;
            private bool snapshotDrawn;
            private float snapshotDeadline;

            private void CreateViewpoint()
            {
                var parent = CreationParent();
                if (parent == null || !IsSpatial || !owner.canSavePaint) return;
                bool first = owner.document.GetSpawnAreaCount() == 0;
                if (!TryViewpointPlacement(parent.Info.Id, false, out var pose)) return;
                if (Playing) owner.document.Pause();
                int doc = owner.Doc;
                // Spawn areas append to the parent. Their playback indices are not layer IDs.
                owner.AddWorkspaceLayer(parent.Info.Id, 2, NextLayerName(parent, "Viewpoint"), id =>
                {
                    owner.Submit("Position viewpoint", () =>
                    {
                        N.Check(Edits.GetSpawnArea(doc, id, out var area));
                        Place(ref area, pose);
                        area.FloorLevel = false;
                        N.Check(Edits.SetSpawnArea(doc, id, area));
                        if (first) owner.continueDrawingCopy = _ =>
                            owner.Submit("Set initial viewpoint", () =>
                            {
                                owner.pendingViewpointMetadata = true;
                                return Edits.SetInitialSpawnArea(doc, id);
                            });
                        else owner.pendingViewpointMetadata = true;
                        return 0;
                    });
                }, append: true);
            }

            private bool TryViewpointPlacement(int parent, bool floor, out N.Properties pose)
            {
                pose = default;
                if (owner.view == null || !TryWorldToInk(parent, out var inverse))
                { Notice("Choose a parent with nonzero scale."); return false; }
                var head = owner.view.transform;
                Vector3 position = head.position;
                if (floor) position.y = FloorHeight(head);
                var heading = Quaternion.Euler(0, head.eulerAngles.y, 0);
                pose = WithPose(N.Properties.Empty, inverse *
                    Matrix4x4.TRS(position, heading, new Vector3(1, 1, -1)));
                if (pose.flip == 0) return true;
                Notice("Choose a parent without a mirrored transform.");
                return false;
            }

            private static float FloorHeight(Transform head) => head.parent != null ? head.parent.position.y : 0;

            private static void Place(ref Edits.SpawnArea area, N.Properties pose)
            {
                area.X = pose.tx; area.Y = pose.ty; area.Z = pose.tz;
                area.Qx = pose.qx; area.Qy = pose.qy; area.Qz = pose.qz; area.Qw = pose.qw;
                area.Scale = pose.scale;
            }

            private int ViewpointIndex(int layer)
            {
                int count = owner.document.GetSpawnAreaCount();
                for (int i = 0; i < count; i++)
                    if (Edits.GetSpawnAreaLayerId(owner.Doc, i) == layer) return i;
                return -1;
            }

            private void OpenViewpoint(LayerNode node)
            {
                if (!Ready || node.Parent == null) return;
                int id = node.Info.Id, doc = owner.Doc;
                int result = Edits.GetSpawnArea(doc, id, out var area);
                if (result != 0) { Notice(N.Result(result)); return; }
                Select(node);
                if (!BeginPage()) return;
                if (Playing) owner.document.Pause();
                int index = ViewpointIndex(id);
                var status = new Label { enableRichText = false };
                bool waiting = false;
                var top = Element(page, "bar");
                var title = new Label(node.Info.Name) { enableRichText = false };
                title.AddToClassList("title");
                title.AddToClassList("file-path");
                top.Add(title);
                var preview = Control(top, "Preview", () =>
                {
                    ClosePage();
                    BeginStoryPreview(index);
                });
                Control(top, "Done", ClosePage);
                var row = Element(page, "bar");
                var initial = Control(row, "Initial view", () =>
                    Save("Set initial viewpoint", () => Edits.SetInitialSpawnArea(doc, id),
                        Edits.GetSpawnAreaLayerId(doc, -1) >= 0 ? InitialViewpointProperty : null));
                row.Add(new Label("Reference"));
                var eye = Control(row, "Eye", () => SetReference(false));
                var floor = Control(row, "Floor", () => SetReference(true));
                var place = Control(row, "Place here", () =>
                {
                    if (!TryViewpointPlacement(node.Parent.Info.Id, area.FloorLevel, out var pose)) return;
                    var next = area;
                    Place(ref next, pose);
                    Save("Position viewpoint", () => Edits.SetSpawnArea(doc, id, next));
                });
                var frame = new VisualElement();
                frame.style.width = 448;
                frame.style.height = 252;
                frame.style.alignSelf = Align.Center;
                frame.style.marginTop = 12;
                frame.style.marginBottom = 12;
                frame.style.backgroundColor = (Color)new Color32(11, 20, 26, 255);
                page.Add(frame);
                var picture = Element(frame, "story-thumbnail");
                var actions = Element(page, "bar");
                actions.style.justifyContent = Justify.Center;
                var capture = Control(actions, "Take screenshot", () => StartSnapshot(index));
                status.style.alignSelf = Align.Center;
                page.Add(status);

                ulong revision = owner.revisions.Presented;
                RefreshSettings();
                updateViewpoint = UpdateViewpoint;

                void Save(string label, Func<int> edit, int? property = ViewpointProperty)
                {
                    if (!Ready || Locked(node)) return;
                    owner.Submit(label, () =>
                    {
                        if (property.HasValue) owner.RecordTimelineBefore(id, property.Value);
                        else owner.pendingViewpointMetadata = true;
                        return edit();
                    });
                    waiting = owner.awaitingCommit || owner.pending != 0;
                    status.text = waiting ? "" : owner.status;
                }

                void SetReference(bool useFloor)
                {
                    if (area.FloorLevel == useFloor) return;
                    var next = area;
                    next.FloorLevel = useFloor;
                    Save("Set viewpoint reference", () => Edits.SetSpawnArea(doc, id, next));
                }

                void RefreshSettings()
                {
                    int first = Edits.GetSpawnAreaLayerId(doc, -1);
                    bool editable = !Locked(node) && owner.canSavePaint;
                    initial.EnableInClassList("primary", first == id);
                    initial.SetEnabled(editable && first != id);
                    eye.EnableInClassList("primary", !area.FloorLevel);
                    floor.EnableInClassList("primary", area.FloorLevel);
                    eye.SetEnabled(editable);
                    floor.SetEnabled(editable);
                    place.SetEnabled(editable && IsSpatial);
                    bool available = index >= 0 && owner.document.IsSpawnAreaAvailable(index);
                    preview.SetEnabled(IsSpatial && available && owner.IsRootScope);
                    capture.SetEnabled(IsSpatial && editable && available);
                    if (viewpointImage != null) UnityEngine.Object.Destroy(viewpointImage);
                    picture.style.backgroundImage = StyleKeyword.None;
                    if (index >= 0 && owner.document.TryGetSpawnAreaThumbnail(index, out viewpointImage))
                        picture.style.backgroundImage = new StyleBackground(viewpointImage);
                    status.text = first == -3 ? "Update the IMM plugin for thumbnails and preview." :
                        !available ? "Viewpoint hidden at this time" : "";
                }

                void UpdateViewpoint()
                {
                    if (owner.document == null || owner.Doc != doc) { ClosePage(); return; }
                    if (snapshotCamera != null && (snapshotDrawn || Time.unscaledTime > snapshotDeadline))
                    {
                        try
                        {
                            if (!snapshotDrawn) throw new TimeoutException("Screenshot timed out.");
                            byte[] png = SnapshotPng();
                            Save("Update viewpoint screenshot", () => Edits.SetSpawnAreaThumbnail(doc, id, png), null);
                        }
                        catch (Exception error) { status.text = error.Message; }
                        finally { ReleaseSnapshot(); }
                    }
                    bool idle = Ready && snapshotCamera == null;
                    if (row.enabledSelf != idle)
                    {
                        row.SetEnabled(idle);
                        actions.SetEnabled(idle);
                        top.SetEnabled(idle);
                    }
                    if (!idle || (!waiting && revision == owner.revisions.Presented)) return;
                    waiting = false;
                    if (revision == owner.revisions.Presented) { status.text = owner.status; return; }
                    revision = owner.revisions.Presented;
                    if (Edits.GetSpawnArea(doc, id, out area) != 0) { ClosePage(); return; }
                    index = ViewpointIndex(id);
                    RefreshSettings();
                }
            }

            private void StartSnapshot(int index)
            {
                if (!Ready || snapshotCamera != null || owner.view == null ||
                    !owner.document.TryGetSpawnAreaPose(index, out var pose) ||
                    !owner.document.TryGetSpawnAreaWorldPose(index, owner.transform, out var view)) return;
                var head = owner.view.transform;
                var position = view.position;
                // Match the level horizon and the entry eye height used in story playback.
                float scale = Mathf.Abs(pose.sca) > 0.0001f ? Mathf.Abs(pose.sca) : 1;
                if (pose.isFloorLevel != 0) position.y += (head.position.y - FloorHeight(head)) * scale;
                var placement = owner.navigation.View;
                var direction = placement.MultiplyVector(Quaternion.Euler(0, view.rotation.eulerAngles.y, 0) * Vector3.forward);
                SetVisibleGuides(0);
                snapshotCamera = CreateSceneCamera("IMM viewpoint screenshot");
                snapshotCamera.transform.SetPositionAndRotation(placement.MultiplyPoint3x4(position),
                    Quaternion.LookRotation(direction, placement.MultiplyVector(Vector3.up)));
                snapshotCamera.backgroundColor = owner.view.backgroundColor;
                snapshotCamera.aspect = 16f / 9;
                snapshotCamera.fieldOfView = 60;
                snapshotCamera.nearClipPlane = 0.01f * scale * direction.magnitude;
                snapshotCamera.farClipPlane = 1000 * scale * direction.magnitude;
                snapshotCamera.targetTexture = RenderTexture.GetTemporary(512, 288, 24, RenderTextureFormat.ARGB32);
                snapshotDeadline = Time.unscaledTime + 5;
                snapshotDrawn = false;
                RenderPipelineManager.endCameraRendering += SnapshotRendered;
                snapshotCamera.enabled = true;
            }

            private void SnapshotRendered(ScriptableRenderContext context, Camera camera)
            {
                if (camera != snapshotCamera) return;
                camera.enabled = false;
                snapshotDrawn = true;
            }

            private byte[] SnapshotPng()
            {
                var target = snapshotCamera.targetTexture;
                var pixels = new Texture2D(target.width, target.height, TextureFormat.RGB24, false);
                try
                {
                    ReadScenePixels(target, pixels);
                    return pixels.EncodeToPNG();
                }
                finally { UnityEngine.Object.Destroy(pixels); }
            }

            private void ReleaseSnapshot()
            {
                RenderPipelineManager.endCameraRendering -= SnapshotRendered;
                if (snapshotCamera == null) return;
                snapshotCamera.enabled = false;
                var target = snapshotCamera.targetTexture;
                snapshotCamera.targetTexture = null;
                if (target != null) RenderTexture.ReleaseTemporary(target);
                UnityEngine.Object.Destroy(snapshotCamera.gameObject);
                snapshotCamera = null;
            }

            private void CloseViewpoint()
            {
                updateViewpoint = null;
                ReleaseSnapshot();
                if (viewpointImage != null) UnityEngine.Object.Destroy(viewpointImage);
                viewpointImage = null;
            }
        }
    }
}
