using System;
using UnityEngine;
using UnityEngine.UIElements;

namespace ImmPlayer
{
    public sealed partial class ImmLiveEditPanel
    {
        private sealed partial class TimelinePanel
        {
            private sealed partial class Story
            {
                internal const int PageSize = 6;
                internal ImmWorkspacePointer.Surface surface;
                internal Button previous, play, next, pageBack, pageForward;
                internal VisualElement grid, progress, transport;
                internal Label busy;
                internal readonly Button[] tiles = new Button[PageSize];
                internal readonly VisualElement[] pictures = new VisualElement[PageSize];
                internal readonly Texture2D[] thumbnails = new Texture2D[PageSize];
                internal readonly int[] tileIds = new int[PageSize];
                internal int pageIndex, chapters, chapter = -1;
                internal long[] boundaries;
                internal float progressValue = -1;

                internal void ReleaseThumbnails()
                {
                    foreach (var texture in thumbnails)
                        if (texture != null) UnityEngine.Object.Destroy(texture);
                }

                internal void SetBusy(bool value)
                {
                    if (busy.visible == value) return;
                    busy.visible = value;
                    transport.visible = !value;
                    grid.visible = !value;
                }

                internal void PaintProgress(MeshGenerationContext context)
                {
                    var rect = progress.contentRect;
                    var pen = context.painter2D;
                    float step = rect.width / chapters;
                    float gap = Mathf.Min(3f, step * 0.15f);
                    pen.lineWidth = rect.height;
                    for (int i = 0; i < chapters; ++i)
                    {
                        float start = rect.xMin + i * step;
                        float end = start + step - gap;
                        Line(end, new Color32(61, 78, 96, 255));
                        if (i < chapter || (i == chapter && progressValue > 0))
                            Line(i < chapter ? end : Mathf.Lerp(start, end, progressValue), new Color32(101, 225, 196, 255));

                        void Line(float x, Color color)
                        {
                            pen.strokeColor = color;
                            pen.BeginPath();
                            pen.MoveTo(new Vector2(start, rect.center.y));
                            pen.LineTo(new Vector2(x, rect.center.y));
                            pen.Stroke();
                        }
                    }
                }
            }

            private void CreateStoryPanel(Story session)
            {
                var doc = owner.document;
                int count = doc.GetSpawnAreaCount();
                session.chapters = doc.TryGetChapterInfo(out var info) ? Math.Max(1, info.Count) : 1;
                session.boundaries = new long[session.chapters + 1];
                for (int i = 1; i < session.chapters; ++i)
                    session.boundaries[i] = session.boundaries[i - 1] + info.Lengths[i - 1];
                // The native chapter table uses a one-hour sentinel for the final interval.
                session.boundaries[session.chapters] = owner.timelineClock.duration > 0
                    ? owner.timelineClock.duration : SequenceTick(fullRange);

                var size = StorySize(count);
                session.display = CreateSurface("Story controls", size);
                var root = BuildStoryControls(session, session.display.rootVisualElement, count);
                session.surface = pointer.Register(session.display.transform, root);
            }

            private static Vector2 StorySize(int count) =>
                new Vector2(390, 104 + (count > 0 ? 105 : 0) + (count > 3 ? 105 : 0) +
                    (count > Story.PageSize ? 50 : 0));

            private VisualElement BuildStoryControls(Story session, VisualElement parent, int count)
            {
                var size = StorySize(count);
                var root = Element(parent, "workspace");
                root.AddToClassList("story");
                root.style.width = size.x;
                root.style.height = size.y;
                session.grid = Element(root, "story-grid");
                Array.Fill(session.tileIds, -1);
                for (int i = 0; i < Math.Min(count, Story.PageSize); ++i)
                {
                    int slot = i;
                    var tile = Control(session.grid, "", () => session.requestedView = session.tileIds[slot]);
                    tile.AddToClassList("story-view");
                    tile.enableRichText = false;
                    var picture = Element(tile, "story-thumbnail");
                    picture.pickingMode = PickingMode.Ignore;
                    session.pictures[i] = picture;
                    session.tiles[i] = tile;
                }
                if (count > Story.PageSize)
                {
                    var pages = Element(session.grid, "story-pages");
                    session.pageBack = Control(pages, "‹", () => session.pageIndex--);
                    session.pageForward = Control(pages, "›", () => session.pageIndex++);
                }

                session.progress = Element(root, "story-progress");
                session.progress.generateVisualContent += session.PaintProgress;
                session.transport = Element(root, "story-transport");
                var back = Control(session.transport, "←", () => session.command = ViewerButtons.Exit, true);
                back.tooltip = "Return to editor";
                Control(session.transport, "«", () => session.command = ViewerButtons.Rewind).tooltip = "Rewind";
                if (session.chapters > 1)
                {
                    session.previous = Control(session.transport, "‹", () => session.command = ViewerButtons.Previous);
                    session.previous.tooltip = "Previous chapter";
                }
                session.play = Control(session.transport, "Play", () => session.command = ViewerButtons.Play);
                session.play.AddToClassList("primary");
                if (session.chapters > 1)
                {
                    session.next = Control(session.transport, "›", () => session.command = ViewerButtons.Next);
                    session.next.tooltip = "Next chapter";
                }
                session.busy = new Label("Loading…");
                session.busy.AddToClassList("story-busy");
                root.Add(session.busy);
                session.busy.visible = false;
                session.SetBusy(true);
                return root;
            }

            private void RefreshStoryPanel(Story session, SpawnAreaSnapshot state, bool held, bool ended)
            {
                int chapter = Mathf.Clamp(state.chapter, 0, session.chapters - 1);
                long start = session.boundaries[chapter];
                long length = session.boundaries[chapter + 1] - start;
                float fraction = ended || length <= 0 ? 1f :
                    Mathf.Clamp01((owner.timelineClock.rootEvaluated - start) / (float)length);
                if (session.chapter != chapter || session.progressValue != fraction)
                {
                    session.chapter = chapter;
                    session.progressValue = fraction;
                    session.progress.MarkDirtyRepaint();
                }

                session.previous?.SetEnabled(chapter > 0);
                session.next?.SetEnabled(chapter + 1 < session.chapters);
                session.play.text = held ? "Continue" : ended ? "Replay" : Playing ? "Pause" : "Play";
                int lastPage = Math.Max(0, state.availableCount - 1) / Story.PageSize;
                session.pageIndex = Mathf.Clamp(session.pageIndex, 0, lastPage);
                session.pageBack?.SetEnabled(session.pageIndex > 0);
                session.pageForward?.SetEnabled(session.pageIndex < lastPage);
                for (int i = 0; i < session.tiles.Length; ++i)
                {
                    var tile = session.tiles[i];
                    if (tile == null) break;
                    int index = session.pageIndex * Story.PageSize + i;
                    int id = index < state.availableCount ? session.views[index] : -1;
                    tile.visible = id >= 0;
                    tile.EnableInClassList("selected-view", id >= 0 && id == session.current);
                    if (session.tileIds[i] == id) continue;
                    session.tileIds[i] = id;
                    if (session.thumbnails[i] != null) UnityEngine.Object.Destroy(session.thumbnails[i]);
                    session.thumbnails[i] = null;
                    session.pictures[i].style.backgroundImage = StyleKeyword.None;
                    if (id < 0) continue;

                    var name = owner.document.GetSpawnAreaInfoManaged(id)?.Name;
                    tile.tooltip = string.IsNullOrWhiteSpace(name) ? $"View {index + 1}" : name;
                    if (owner.document.TryGetSpawnAreaThumbnail(id, out var texture))
                    {
                        session.thumbnails[i] = texture;
                        session.pictures[i].style.backgroundImage = new StyleBackground(texture);
                        tile.text = "";
                    }
                    else tile.text = tile.tooltip;
                }
            }
        }
    }
}
