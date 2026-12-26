using System;
using UnityEngine;
using UnityEngine.UIElements;
using UnityEngine.XR;

namespace ImmPlayer
{
    public sealed partial class ImmLiveEditPanel
    {
        private sealed partial class TimelinePanel
        {
            [Flags]
            private enum ViewerButtons { None = 0, Play = 1, Exit = 2, Toggle = 4, Rewind = 8, Previous = 16, Next = 32 }

            // Keep the edit camera, navigation, pinned panels and tracked head untouched.
            // Only the document's presentation transform changes during a review.
            private sealed partial class Story
            {
                internal long returnTick;
                internal int returnView;
                internal bool restoreLoop, returning, restoring, starting = true, held;
                internal ulong request;
                internal bool rewindPending;
                internal float deadline;
                internal Vector3 eye;
                internal float floor;
                internal Quaternion heading;
                internal UIDocument display;
                internal ViewerButtons buttons, command;
                internal bool hidden;
                internal int requestedView = -1;
                internal int[] views = Array.Empty<int>();
                internal int current = -1;
                internal Matrix4x4 placement;
            }

            private Story story;

            private void BeginStoryPreview() => BeginStoryPreview(-1);

            private void BeginStoryPreview(int viewpoint)
            {
                if (story != null || !Ready || !owner.timelineClockValid || !owner.IsRootScope ||
                    owner.TimelinePreviewActive || page != null)
                {
                    Notice("Return to the root timeline to preview the story.");
                    return;
                }
                if (recordArmed || poseLayer >= 0 || selectionGrip != null || owner.navigation.Grabbing ||
                    ink.Count != 0 || sweeping || pointTargets.Count != 0)
                {
                    Notice("Finish editing and turn off Rec before previewing.");
                    return;
                }

                var head = owner.view.transform;
                var session = new Story
                {
                    returnTick = Math.Max(0, owner.timelineClock.rootEvaluated),
                    returnView = owner.document.GetActiveSpawnAreaId(),
                    restoreLoop = loopRange,
                    eye = head.position,
                    floor = FloorHeight(head),
                    heading = Quaternion.Euler(0, head.eulerAngles.y, 0),
                    buttons = ReadStoryButtons(out _)
                };
                if (loopRange && !ApplyLoop(false, 0, 0)) return;
                // A layer preview starts at the current time, where the viewpoint is visible.
                session.requestedView = viewpoint;
                story = session;
                try
                {
                    owner.SetEditorDisplay(false);
                    SetVisibleGuides(0);
                    pointer.SuspendForPlayback();
                    handReadout.style.display = DisplayStyle.None;
                    ShowTip(null);
                    brushGrid?.UpdateTip(null, Matrix4x4.identity);
                    foreach (int id in owner.workspaceHidden)
                        if (!IsViewpointMarker(id)) owner.document.ClearLayerVisibilityOverride(id);
                    CreateStoryPanel(session);
                    owner.document.Pause();
                    if (viewpoint < 0) RestartStory(session);
                }
                catch
                {
                    EndStoryPreview();
                    throw;
                }
            }

            internal bool UpdateStoryPreview()
            {
                if (story == null) return false;
                try
                {
                    if (!owner.attached || owner.document == null || owner.view == null || !XRSettings.isDeviceActive)
                        EndStoryPreview();
                    else UpdateStory(story);
                }
                catch (Exception error)
                {
                    EndStoryPreview();
                    Notice($"Preview ended. {error.Message}");
                }
                return true;
            }

            private void EndStoryPreview()
            {
                var session = story;
                if (session == null) return;
                story = null;
                if (session.surface != null) pointer.Unregister(session.surface);
                session.ReleaseThumbnails();
                if (session.display != null)
                {
                    session.display.gameObject.SetActive(false);
                    UnityEngine.Object.Destroy(session.display.gameObject);
                }
                owner.recallPressed = true;
                pointer.SetToolHand(owner.ToolHand);
                ResetFrameStick();
                if (!owner.attached || owner.document == null) return;
                owner.document.Pause();
                owner.SetEditorDisplay(true);
                owner.document.SetTransform(owner.navigation.View);
                foreach (int id in owner.workspaceHidden)
                    if (!IsViewpointMarker(id)) owner.document.SetLayerVisible(id, false);
                if (session.restoreLoop) ApplyLoop(true, rangeIn, rangeOut);
                if (session.returnView >= 0) owner.document.TrySetActiveSpawnAreaId(session.returnView);
                RefreshRange();
            }

            private void RestartStory(Story session)
            {
                // Pause and seek share one native command slot. Submit the rewind
                // once the player has consumed Pause, even if that takes several frames.
                session.rewindPending = true;
                session.SetBusy(true);
                session.deadline = Time.unscaledTime + 5;
            }

            private ViewerButtons ReadStoryButtons(out InputDevice tool)
            {
                tool = InputDevices.GetDeviceAtXRNode(owner.ToolHand);
                var support = InputDevices.GetDeviceAtXRNode(owner.ToolHand == XRNode.RightHand ? XRNode.LeftHand : XRNode.RightHand);
                tool.TryGetFeatureValue(CommonUsages.primaryButton, out bool play);
                tool.TryGetFeatureValue(CommonUsages.secondaryButton, out bool exit);
                support.TryGetFeatureValue(CommonUsages.secondaryButton, out bool toggle);
                return (play ? ViewerButtons.Play : 0) | (exit ? ViewerButtons.Exit : 0) |
                    (toggle ? ViewerButtons.Toggle : 0);
            }

            private void UpdateStory(Story session)
            {
                var doc = owner.document;
                var down = ReadStoryButtons(out var tool);
                var pressed = down & ~session.buttons;
                session.buttons = down;
                if ((pressed & ViewerButtons.Toggle) != 0) session.hidden = !session.hidden;
                pointer.UpdatePlayback(session.surface, session.display.worldSpaceSize.y, !session.hidden,
                    session.request == 0 && !session.rewindPending && !session.returning);
                pressed |= session.command;
                session.command = ViewerButtons.None;
                int chosen = session.requestedView;
                if ((pressed & ViewerButtons.Exit) != 0 && !session.returning)
                {
                    session.returning = true;
                    session.deadline = Time.unscaledTime + 5;
                    if ((down & ViewerButtons.Exit) != 0) owner.PlayUiSound(true);
                    // Do not overwrite an accepted seek before its evaluation.
                    if (session.request == 0) doc.Pause();
                }
                if (!doc.TryGetSpawnAreaSnapshot(session.views, out var state))
                {
                    if (state.availableCount <= session.views.Length)
                        throw new InvalidOperationException("Viewpoint data unavailable.");
                    session.views = new int[state.availableCount];
                    if (!doc.TryGetSpawnAreaSnapshot(session.views, out state)) return;
                }

                // A chapter or seek is ready only after the corresponding visibility
                // and viewpoint evaluation. Never apply the prior chapter's camera.
                if (session.request != 0)
                {
                    if (!state.IsComplete(session.request))
                    {
                        if (Time.unscaledTime > session.deadline || state.commandStatus == PlaybackRequestStatus.Rejected)
                            throw new InvalidOperationException("The player could not complete the seek.");
                        session.SetBusy(true);
                        return;
                    }
                    session.request = 0;
                    if (session.returning && session.restoring) { EndStoryPreview(); return; }
                    session.starting = true;
                }
                if (session.returning)
                {
                    session.restoring = true;
                    session.request = doc.RequestSetTime(session.returnTick, 0);
                    if (session.request == 0 && Time.unscaledTime > session.deadline)
                        throw new InvalidOperationException("Could not restore the playhead.");
                    session.SetBusy(true);
                    return;
                }

                if (session.rewindPending)
                {
                    session.request = doc.RequestSetTime(0, 0);
                    if (session.request != 0) session.rewindPending = false;
                    else if (Time.unscaledTime > session.deadline)
                        throw new InvalidOperationException("Could not rewind the story.");
                    return;
                }
                session.SetBusy(false);
                if ((pressed & ViewerButtons.Rewind) != 0)
                {
                    RestartStory(session);
                    return;
                }
                int step = (pressed & ViewerButtons.Next) != 0 ? 1 : (pressed & ViewerButtons.Previous) != 0 ? -1 : 0;
                int target = state.chapter + step;
                if (step != 0 && target >= 0 && target < session.chapters)
                {
                    session.request = doc.RequestSetChapter(target);
                    session.deadline = Time.unscaledTime + 5;
                    if (session.request != 0) return;
                }
                session.requestedView = -1;
                FollowStoryView(session, state, chosen);
                if (session.starting)
                {
                    session.starting = false;
                    session.held = false;
                    doc.Resume();
                }
                bool held = (owner.timelineClock.flags & ClockActionHeld) != 0;
                bool ended = !held && (owner.timelineClock.flags & ClockClamped) != 0;
                if (held && !session.held && pointer.Haptics)
                {
                    if (tool.TryGetHapticCapabilities(out var caps) && caps.supportsImpulse)
                        tool.SendHapticImpulse(0, 0.35f, 0.08f);
                }
                session.held = held;
                if ((pressed & ViewerButtons.Play) != 0)
                {
                    if (held) doc.Continue();
                    else if (ended) { RestartStory(session); return; }
                    else if (Playing) doc.Pause();
                    else doc.Resume();
                }
                RefreshStoryPanel(session, state, held, ended);
            }

            private void FollowStoryView(Story session, SpawnAreaSnapshot state, int chosen)
            {
                var doc = owner.document;
                int count = state.availableCount;
                if (count == 0)
                {
                    if (session.current >= 0) doc.SetTransform(owner.navigation.View);
                    session.current = -1;
                    return;
                }
                int id = state.activeId;
                if (session.starting || session.current < 0 || state.needsUpdate != 0 || state.activeAvailable == 0)
                    id = state.preferredAvailable != 0 ? state.preferredId : session.views[0];
                // The available list can change between drawing a tile and pressing it.
                if (chosen >= 0 && Array.IndexOf(session.views, chosen, 0, count) >= 0) id = chosen;

                var pose = state.activePose;
                if (id != state.activeId && !doc.TrySetActiveSpawnAreaId(id, out pose, state.evaluationRevision))
                    return;
                if (state.needsUpdate != 0) doc.ConsumeSpawnAreaNeedsUpdate();
                if (!doc.TryGetSpawnAreaWorldPose(id, owner.transform, out Pose viewpoint)) return;
                // Anchor once to the entry pose, never to the moving headset.
                // Keep the horizon level and allow room-scale movement during stops.
                var anchor = session.eye;
                if (pose.isFloorLevel != 0) anchor.y = session.floor;
                var rotation = session.heading * Quaternion.Euler(0, -viewpoint.rotation.eulerAngles.y, 0);
                var scale = Mathf.Abs(pose.sca) > 0.0001f ? 1f / Mathf.Abs(pose.sca) : 1f;
                var placement = Matrix4x4.TRS(anchor, rotation, Vector3.one * scale)
                    * Matrix4x4.Translate(-viewpoint.position);
                if (session.current != id || placement != session.placement)
                    doc.SetTransform(placement);
                session.placement = placement;
                session.current = id;
            }
        }
    }
}
