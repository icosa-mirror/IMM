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
            private enum ViewerButtons { None = 0, Play = 1, Exit = 2, Help = 4, View = 8 }

            // Keep the edit camera, navigation, pinned panels and tracked head untouched.
            // Only the document's presentation transform changes during a review.
            private sealed class Story
            {
                internal long returnTick;
                internal int returnView;
                internal bool restoreLoop, returning, restoring, starting = true, held;
                internal ulong request;
                internal float deadline, hintUntil;
                internal Vector3 eye;
                internal float floor;
                internal Quaternion heading;
                internal UIDocument display;
                internal Label prompt;
                internal ViewerButtons buttons;
                internal int chapterDirection;
                internal int[] views = Array.Empty<int>();
                internal int current = -1;
                internal Matrix4x4 placement;
                internal (string action, int chapter, int chapters, int view, int count) controls;
            }

            private Story story;

            private void BeginStoryPreview()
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
                    floor = head.parent != null ? head.parent.position.y : 0,
                    heading = Quaternion.Euler(0, head.eulerAngles.y, 0),
                    buttons = ReadStoryButtons(out _, out int initialDirection),
                    chapterDirection = initialDirection
                };
                if (loopRange && !ApplyLoop(false, 0, 0)) return;
                story = session;
                try
                {
                    pointer.SuspendForPlayback();
                    handReadout.style.display = DisplayStyle.None;
                    ShowTip(null);
                    brushGrid?.UpdateTip(null, Matrix4x4.identity);
                    foreach (int id in owner.workspaceHidden) owner.document.ClearLayerVisibilityOverride(id);
                    session.display = CreateSurface("Story controls", new Vector2(1060, 128));
                    session.prompt = new Label { pickingMode = PickingMode.Ignore, enableRichText = false };
                    session.prompt.AddToClassList("story-prompt");
                    session.display.rootVisualElement.Add(session.prompt);
                    owner.document.Pause();
                    RestartStory(session);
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
                if (session.display != null)
                {
                    session.display.gameObject.SetActive(false);
                    UnityEngine.Object.Destroy(session.display.gameObject);
                }
                owner.recallPressed = true;
                pointer.SetToolHand(owner.ToolHand);
                if (!owner.attached || owner.document == null) return;
                owner.document.Pause();
                owner.document.SetTransform(owner.navigation.View);
                foreach (int id in owner.workspaceHidden) owner.document.SetLayerVisible(id, false);
                if (session.restoreLoop) ApplyLoop(true, rangeIn, rangeOut);
                if (session.returnView >= 0) owner.document.TrySetActiveSpawnAreaId(session.returnView);
                RefreshRange();
            }

            private void RestartStory(Story session)
            {
                session.request = owner.document.RequestSetTime(0, 0);
                if (session.request == 0) throw new InvalidOperationException("Player busy. Try Preview again.");
                session.deadline = Time.unscaledTime + 5;
            }

            private static ViewerButtons ReadStoryButtons(out InputDevice right, out int chapterDirection)
            {
                right = InputDevices.GetDeviceAtXRNode(XRNode.RightHand);
                var left = InputDevices.GetDeviceAtXRNode(XRNode.LeftHand);
                right.TryGetFeatureValue(CommonUsages.primaryButton, out bool a);
                right.TryGetFeatureValue(CommonUsages.secondaryButton, out bool b);
                left.TryGetFeatureValue(CommonUsages.primaryButton, out bool x);
                left.TryGetFeatureValue(CommonUsages.secondaryButton, out bool y);
                left.TryGetFeatureValue(CommonUsages.primary2DAxis, out Vector2 stick);
                chapterDirection = Mathf.Abs(stick.x) > 0.7f ? Math.Sign(stick.x) : 0;
                return (a ? ViewerButtons.Play : 0) | (b ? ViewerButtons.Exit : 0) |
                    (x ? ViewerButtons.Help : 0) | (y ? ViewerButtons.View : 0);
            }

            private void UpdateStory(Story session)
            {
                var doc = owner.document;
                var down = ReadStoryButtons(out var right, out int direction);
                var pressed = down & ~session.buttons;
                session.buttons = down;
                int step = session.chapterDirection == 0 ? direction : 0;
                session.chapterDirection = direction;
                if ((pressed & ViewerButtons.Exit) != 0 && !session.returning)
                {
                    session.returning = true;
                    session.deadline = Time.unscaledTime + 5;
                    owner.PlayUiSound(true);
                    doc.Pause();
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
                        ShowStoryPrompt(session, session.returning ? "Returning to editor…" : "Loading…     B  Return to editor");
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
                    ShowStoryPrompt(session, "Returning to editor…");
                    return;
                }

                int chapters = doc.GetChapterCount();
                if (step != 0 && chapters > 1)
                {
                    int target = (Math.Max(0, state.chapter) + step + chapters) % chapters;
                    session.request = doc.RequestSetChapter(target);
                    session.deadline = Time.unscaledTime + 5;
                    if (session.request != 0) return;
                }
                FollowStoryView(session, state, (pressed & ViewerButtons.View) != 0);
                if (session.starting)
                {
                    session.starting = false;
                    session.held = false;
                    session.hintUntil = Time.unscaledTime + 4;
                    doc.Resume();
                }
                bool held = (owner.timelineClock.flags & ClockActionHeld) != 0;
                bool ended = !held && (owner.timelineClock.flags & ClockClamped) != 0;
                if (held && !session.held && pointer.Haptics)
                {
                    if (right.TryGetHapticCapabilities(out var caps) && caps.supportsImpulse)
                        right.SendHapticImpulse(0, 0.35f, 0.08f);
                }
                session.held = held;
                if ((pressed & ViewerButtons.Play) != 0)
                {
                    if (held) doc.Continue();
                    else if (ended) { RestartStory(session); return; }
                    else if (Playing) doc.Pause();
                    else doc.Resume();
                }
                if ((pressed & (ViewerButtons.Help | ViewerButtons.View)) != 0) session.hintUntil = Time.unscaledTime + 4;
                if (ended || !Playing || Time.unscaledTime < session.hintUntil)
                {
                    string action = held ? "Continue" : ended ? "Replay" : Playing ? "Pause" : "Resume";
                    int index = Array.IndexOf(session.views, session.current, 0, state.availableCount);
                    var controls = (action, state.chapter, chapters, index, state.availableCount);
                    if (controls != session.controls)
                    {
                        session.controls = controls;
                        string chapter = chapters > 1 ? $"Left stick ← →  Chapter {state.chapter + 1}/{chapters}     " : "";
                        string views = state.availableCount > 1 && index >= 0
                            ? $"Y  View {index + 1}/{state.availableCount}     " : "";
                        session.prompt.text = $"A  {action}     {views}B  Return to editor\n{chapter}X  Show controls";
                    }
                    ShowStoryPrompt(session);
                }
                else session.prompt.style.display = DisplayStyle.None;
            }

            private void FollowStoryView(Story session, SpawnAreaSnapshot state, bool cycle)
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
                if (cycle) id = session.views[(Array.IndexOf(session.views, id, 0, count) + 1) % count];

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

            private void ShowStoryPrompt(Story session, string message = null)
            {
                var head = owner.view.transform;
                session.display.transform.SetPositionAndRotation(
                    head.position + head.rotation * new Vector3(0, -0.22f, 0.85f), head.rotation);
                session.prompt.style.display = DisplayStyle.Flex;
                if (message == null) return;
                session.controls = default;
                if (session.prompt.text != message) session.prompt.text = message;
            }
        }
    }
}
