using System;
using System.Collections.Generic;
using UnityEngine;
using ImmPlayer.Authoring;
using N = ImmPlayer.ImmLiveEditNative;

namespace ImmPlayer
{
    public sealed partial class ImmLiveEditPanel
    {
        private const int SoundMixProperty = -13;
        private const int SoundSourceProperty = -21;
        private const int SoundSpatialProperty = -22;
        private const int PictureProperty = -23;
        private const int ModelDisplayProperty = -25;
        private const int ModelProperty = -24;
        private const int FrameRateProperty = -15;
        private const int BackgroundProperty = -16;
        private const int CameraTrackProperty = -18;
        private const int ViewpointProperty = -19;
        private const int InitialViewpointProperty = -20;
        private bool pendingViewpointMetadata;

        private sealed class TimelineState
        {
            internal uint[] Rates = Array.Empty<uint>();
            internal CameraTrackState Cameras;
            internal ImmLiveDrawingEdits.SpawnArea? Viewpoint;
            internal int InitialViewpoint = -1;
            internal float SoundGain;
            internal ulong SoundVersion;
            internal int ModelDisplay;
            internal ulong ModelVersion;
            internal (string path, int unit) ModelSource;
            internal ImmLiveDrawingEdits.SoundSpatial SoundSpatial;
            internal ImmLiveDrawingEdits.PictureProjection Projection;
            internal bool ViewerLocked;
            internal bool SoundLoop;
            internal N.Key[] Keys = Array.Empty<N.Key>();
            internal N.Key[][] GroupTracks;
            internal ulong[] Frames = Array.Empty<ulong>();
            internal uint Repeat;
            internal bool IsSequence;
            internal N.Pivot Pivot;
            internal bool LayerPresent;
            internal long DurationTicks;
            internal ulong Revision;
            internal ImmLiveDrawingEdits.StrokeInfo Geometry;
            internal ImmLiveDrawingEdits.StrokeInfo[] Drawings = Array.Empty<ImmLiveDrawingEdits.StrokeInfo>();
            internal ImmLiveDrawingEdits.Stroke[] MovedStrokes = Array.Empty<ImmLiveDrawingEdits.Stroke>();
            internal ImmLiveDrawingEdits.Stroke[][] Sweep;
            internal long MovedBytes;
            internal string LayerName;
            internal N.Properties BaseProperties;
            internal (int parent, int index) Placement;
            internal Color[] Colors = Array.Empty<Color>();
            internal long Bytes => MovedBytes + (Cameras?.Bytes ?? 0) + Rates.LongLength * sizeof(uint) + (LayerName?.Length ?? 0) * 2L + Colors.LongLength * 16 + Keys.LongLength * 80 + Frames.LongLength * sizeof(ulong) + sizeof(uint);
        }

        private sealed class TimelineEdit
        {
            internal int[] RateLayers;
            internal int OriginalViewRate;
            internal bool KeepPlaybackOnPublish;
            internal int? FallbackLayer;
            internal bool FlattenPair;
            internal bool InitialClipPlacement;
            internal string Label;
            internal int Layer, Property;
            internal ulong Drawing;
            internal int StrokeIndex;
            internal int[] StrokeIndices;
            internal int? SelectionSlot;
            internal bool AcrossLayers;
            internal int? SelectionAnchor;
            internal Matrix4x4? CopyTransform;
            internal Matrix4x4? LayerMotion;
            internal Pose? SelectionPivot, PreviousSelectionPivot;
            internal int OriginalSlot = -1, ResultSlot = -1;
            internal bool FocusOnPublishOnly;
            internal (int scope, long tick, bool extendedHold)? FrameOrigin;
            internal double? OriginalKeyTime, ResultKeyTime;
            internal int[] KeyLayers;
            internal Dictionary<(int layer, long tick), long> RetainedKeys;
            internal long KeySelectionShift;
            internal TimelineState Before, After;
            internal ImmLiveDrawingEdits.Stroke Stroke;
            internal ImmLiveDrawingEdits.Stroke[] StrokeBatch;
            internal DrawingPass[] Passes;
            internal DrawingPass[] SelectionBeforeEdit, SelectionAfterEdit;
            internal bool ClearSelectionOnRedo;
            internal long BatchBytes;
            internal ImmLiveDrawingEdits.SoundSwap SoundSwap;
            internal ImmReferenceMesh ModelSwap;
            internal (string path, int unit) ModelSource;
            internal void ReleaseAssets()
            {
                SoundSwap?.Dispose();
                ModelSwap?.Dispose();
            }
            internal bool Erased, Gamma, Flipped, GeometrySweep;
            internal long Bytes => Before.Bytes + After.Bytes + BatchBytes + (RateLayers?.LongLength ?? 0) * sizeof(int) + (Stroke.Points?.LongLength ?? 0) * 80;
        }

        private readonly List<TimelineEdit> timelineUndo = new List<TimelineEdit>();
        private readonly List<TimelineEdit> timelineRedo = new List<TimelineEdit>();
        private TimelineEdit historyRecording, historyReplay;
        private bool replayIsUndo;
        private ulong historyPresented;
        private string historyNotice = "";
        // A frame table may contain one million handles. Bound retained snapshots,
        // as well as the number of user actions, rather than retaining 64 huge tables.
        private const long HistoryByteLimit = 32 * 1024 * 1024;
        private const int HistoryEntryLimit = 64;

        private ImmLiveDrawingEdits.Revisions HistoryRevisions()
        {
            N.Check(ImmLiveDrawingEdits.GetRevisions(Doc, out var value));
            return value;
        }

        private bool HistoryReady(ImmLiveDrawingEdits.Revisions value)
        {
            if (value.Requested == value.Presented) return true;
            N.Check(ImmLiveDrawingEdits.GetCommitStatus(Doc, value.Requested, out var state));
            // A rejected request leaves the requested counter ahead permanently,
            // but has not changed the published track and must not poison undo.
            return state.State == ImmLiveDrawingEdits.CommitState.Rejected;
        }

        private N.Key[] ReadHistoryKeys(int layer, int property)
        {
            N.Check(N.ImmAuthoring_KeyGetCount(Doc, layer, property, out uint count));
            var keys = new N.Key[checked((int)count)];
            for (uint i = 0; i < count; i++)
            {
                keys[i] = new N.Key { size = 80, version = 1 };
                N.Check(N.ImmAuthoring_KeyGet(Doc, layer, property, i, ref keys[i]));
            }
            return keys;
        }

        private TimelineState CaptureTimelineState(TimelineEdit entry)
        {
            int layer = entry.Layer, property = entry.Property;
            ImmLiveDrawingEdits.Revisions before = HistoryRevisions();
            if (!HistoryReady(before))
                throw new InvalidOperationException("Wait for the current edit to finish before changing this track.");
            var state = new TimelineState { Revision = before.Presented };
            if (entry.FallbackLayer.HasValue) state.LayerPresent = treeNodes.ContainsKey(layer);
            if (property == ViewpointProperty)
            {
                N.Check(ImmLiveDrawingEdits.GetSpawnArea(Doc, layer, out var area));
                state.Viewpoint = area;
            }
            else if (property == InitialViewpointProperty)
                state.InitialViewpoint = ImmLiveDrawingEdits.GetSpawnAreaLayerId(Doc, -1);
            else if (property == CameraTrackProperty)
                state.Cameras = ReadCameraTrack() ?? throw new InvalidOperationException("Camera track unavailable.");
            else if (property == BackgroundProperty)
                state.Colors = new[] { ReadBackground() };
            else if (property == FrameRateProperty)
            {
                if (entry.RateLayers == null)
                {
                    var ids = new List<int>();
                    foreach (var item in layers)
                        if (item.Type == ImmDocument.LayerType.Paint) ids.Add(item.Id);
                    if (ids.Count == 0) throw new InvalidOperationException("Add a paint layer first.");
                    entry.RateLayers = ids.ToArray();
                    entry.OriginalViewRate = timelineFrameRate;
                }
                state.Rates = new uint[entry.RateLayers.Length];
                for (int i = 0; i < state.Rates.Length; i++)
                {
                    N.Check(N.ImmAuthoring_LayerGetTimeline(Doc, entry.RateLayers[i], out _, out _, out _,
                        out state.Rates[i], out _, out _));
                    if (state.Rates[i] == 0) throw new InvalidOperationException("Paint timing unavailable.");
                }
            }
            else if (property == AnimatedPaintProperty) ReadPassInfo(entry, state);
            else if (property == PivotProperty) state.Pivot = ReadPivot(layer);
            else if (property == ClipProperty) state.Keys = ReadClipKeys(layer);
            else if (property == PlacementProperty)
            {
                var node = treeNodes[layer];
                state.Placement = (node.Parent.Info.Id, node.Parent.Children.IndexOf(node));
            }
            else if (property == BaseLayerProperty)
            {
                state.BaseProperties = N.Properties.Empty;
                N.Check(N.ImmAuthoring_LayerGetProperties(Doc, layer, ref state.BaseProperties));
            }
            else if (property == LayerNameProperty)
                state.LayerName = N.ReadName(Doc, layer);
            else if ((property == MoveStrokeProperty || property == OriginProperty) && entry.Passes != null)
            {
                if (property == OriginProperty)
                {
                    state.Pivot = ReadPivot(layer);
                    state.BaseProperties = N.Properties.Empty;
                    N.Check(N.ImmAuthoring_LayerGetProperties(Doc, layer, ref state.BaseProperties));
                }
                ReadPassInfo(entry, state);
                int count = 0;
                foreach (var pass in entry.Passes) count += pass.Indices.Length;
                if (property == OriginProperty) state.MovedBytes = count * (long)sizeof(int);
                state.MovedStrokes = new ImmLiveDrawingEdits.Stroke[count];
                int offset = 0;
                foreach (var pass in entry.Passes)
                foreach (int index in pass.Indices)
                {
                    N.Check(ImmLiveDrawingEdits.ReadStroke(Doc, pass.Layer, pass.Drawing, before.Presented,
                        index, out var stroke, out _));
                    state.MovedStrokes[offset++] = stroke;
                    state.MovedBytes += stroke.Points.LongLength * 80;
                    if (property == OriginProperty && state.Bytes * 2 + entry.BatchBytes > HistoryByteLimit)
                        throw new InvalidOperationException("This layer is too large to change origin with undo.");
                }
            }
            else if (property == MoveStrokeProperty)
            {
                var indices = entry.StrokeIndices ??= new[] { entry.StrokeIndex };
                state.MovedStrokes = new ImmLiveDrawingEdits.Stroke[indices.Length];
                for (int i = 0; i < indices.Length; i++)
                {
                    N.Check(ImmLiveDrawingEdits.ReadStroke(Doc, layer, entry.Drawing, before.Presented,
                        indices[i], out state.MovedStrokes[i], out state.Geometry));
                    state.MovedBytes += state.MovedStrokes[i].Points.LongLength * 80;
                }
            }
            else if (property == PaintStrokeProperty)
                N.Check(ImmLiveDrawingEdits.GetDrawingInfo(Doc, layer, entry.Drawing, before.Presented, out state.Geometry));
            else if (property == PointSweepProperty) CaptureSweep(entry, state);
            else if (property == StrokeColorsProperty)
                state.Colors = ReadStrokeColors(entry, before.Presented);
            else if (property == -1)
            {
                N.Check(N.ImmAuthoring_LayerGetTimeline(Doc, layer, out _, out _, out _, out _, out uint count, out _));
                state.Frames = new ulong[checked((int)count)];
                for (int i = 0; i < state.Frames.Length; i++)
                    N.Check(ImmLiveDrawingEdits.GetFrameDrawing(Doc, layer, i, out state.Frames[i]));
            }
            else if (property == ModelDisplayProperty)
                N.Check(N.ImmAuthoring_GetModelDisplay(Doc, layer, out state.ModelDisplay));
            else if (property == ModelProperty)
            {
                N.Check(ImmReferenceMesh.GetInfo(Doc, layer, out state.ModelVersion, out ulong bytes, out _, out _));
                modelSources.TryGetValue(layer, out state.ModelSource);
                state.MovedBytes = checked((long)bytes);
            }
            else if (property == PictureProperty)
                N.Check(ImmLiveDrawingEdits.GetPictureSettings(Doc, layer, out state.Projection, out state.ViewerLocked, out _, out _));
            else if (property == SoundSpatialProperty)
                N.Check(ImmLiveDrawingEdits.GetSoundSpatial(Doc, layer, out state.SoundSpatial));
            else if (property == SoundSourceProperty)
            {
                N.Check(ImmLiveDrawingEdits.GetSoundSourceInfo(Doc, layer, out state.SoundVersion, out ulong bytes, out _));
                state.MovedBytes = checked((long)bytes);
            }
            else if (property == SoundMixProperty)
            {
                N.Check(ImmLiveDrawingEdits.GetSoundMix(Doc, layer, out var mix));
                state.SoundGain = mix.Gain;
                state.SoundLoop = mix.Loop;
            }
            else if (property == GroupTimingProperty)
            {
                N.Check(N.ImmAuthoring_LayerGetTimeline(Doc, layer, out int enabled, out double duration,
                    out _, out _, out _, out state.Repeat));
                state.IsSequence = enabled != 0;
                state.DurationTicks = SequenceTick(duration);
            }
            else if (property == -2)
            {
                N.Check(N.ImmAuthoring_LayerGetTimeline(Doc, layer, out _, out _, out _, out _, out _, out state.Repeat));
            }
            else if (entry.KeyLayers != null)
            {
                state.GroupTracks = new N.Key[entry.KeyLayers.Length][];
                for (int i = 0; i < entry.KeyLayers.Length; ++i)
                {
                    var keys = ReadHistoryKeys(entry.KeyLayers[i], property);
                    state.GroupTracks[i] = keys;
                    state.MovedBytes += keys.LongLength * 80;
                }
            }
            else state.Keys = ReadHistoryKeys(layer, property);
            ImmLiveDrawingEdits.Revisions after = HistoryRevisions();
            if (before.Presented != after.Presented || !HistoryReady(after))
                throw new InvalidOperationException("The document changed while reading this track. Refresh and retry.");
            return state;
        }

        private (int scope, long tick, bool extendedHold) FrameEditOrigin(bool extendedHold = false) =>
            (timelineScope, SequenceTick(timelinePlayTime), extendedHold);

        private void FocusHistoryEdit(TimelineEdit edit, bool undo)
        {
            if (edit.FallbackLayer is int fallback)
            {
                bool present = (undo ? edit.Before : edit.After).LayerPresent;
                int focus = edit.SelectionAnchor ?? (present ? edit.Layer : fallback);
                artistPanel?.FocusLayer(focus, focus != edit.Layer ? "Selected" : undo ? "Restored" : "Added");
                return;
            }
            if (edit.Property is BackgroundProperty or CameraTrackProperty or ViewpointProperty or InitialViewpointProperty) return;
            if (edit.Property == FrameRateProperty)
            {
                timelineFrameRate = undo ? edit.OriginalViewRate : (int)edit.After.Rates[0];
                artistPanel?.RefreshDocument();
                return;
            }
            if (edit.Property == PlacementProperty)
            {
                artistPanel?.FocusLayer(edit.Layer, "Moved");
                return;
            }
            if (edit.RetainedKeys != null && selected == edit.Layer)
                artistPanel?.RestoreKeySelection(edit, undo);
            double? time = undo ? edit.OriginalKeyTime : edit.ResultKeyTime;
            if (time.HasValue && artistPanel != null && selected == (edit.SelectionAnchor ?? edit.Layer))
            {
                PauseAndSeekTimeline(time.Value);
                return;
            }
            long? editTick = null;
            int previousCount = (undo ? edit.After : edit.Before)?.Frames.Length ?? 0;
            if (edit.FrameOrigin is { } origin && origin.scope == timelineScope)
            {
                // A shorter loop can lose the original pass entirely. Undo returns to
                // the exact sample. Extending a final hold also keeps that sample.
                editTick = origin.tick;
                if (undo || origin.extendedHold) previousCount = 0;
            }
            FocusEditedSlot(edit.Layer, undo ? edit.OriginalSlot : edit.ResultSlot, edit.SelectionAnchor,
                previousCount: previousCount, editTick: editTick);
        }

        private void RecordTimelineBefore(int layer, int property, ulong drawing = 0, int strokeIndex = 0,
            int[] indices = null, DrawingPass[] passes = null, int[] keyLayers = null)
        {
            if (historyReplay != null || historyRecording != null) return;
            var entry = new TimelineEdit { Layer = layer, Property = property, Drawing = drawing, StrokeIndex = strokeIndex, StrokeIndices = indices, Passes = passes };
            entry.KeyLayers = keyLayers;
            queuedKeyGroup = keyLayers != null;
            entry.Before = CaptureTimelineState(entry);
            if ((timelineUndo.Count > 0 || timelineRedo.Count > 0) && entry.Before.Revision != historyPresented)
                ClearTimelineHistory("History cleared because the document changed elsewhere.");
            historyRecording = entry;
        }

        private void ReleaseSuspendedLayer(TimelineEdit entry, bool undone)
        {
            entry.ReleaseAssets();
            if (!entry.FallbackLayer.HasValue || document == null) return;
            if (entry.FlattenPair && undone)
                N.ImmAuthoring_PaintLayerHistory(Doc, entry.FallbackLayer.Value, 3);
            else if (!(undone ? entry.Before : entry.After).LayerPresent)
                N.ImmAuthoring_PaintLayerHistory(Doc, entry.Layer, 3);
        }

        private void DiscardRedo()
        {
            foreach (var edit in timelineRedo) ReleaseSuspendedLayer(edit, true);
            timelineRedo.Clear();
        }

        private void ClearTimelineHistory(string reason = "")
        {
            continueDrawingCopy = null;
            pendingNewLayer = null;
            pendingViewpointMetadata = false;
            foreach (var edit in timelineUndo) ReleaseSuspendedLayer(edit, false);
            timelineUndo.Clear(); DiscardRedo();
            historyRecording?.ReleaseAssets();
            historyRecording = historyReplay = null;
            historyPresented = revisions.Presented;
            historyNotice = reason;
        }

        private void AbandonHistoryRequest()
        {
            historyRecording?.ReleaseAssets();
            continueDrawingCopy = null;
            pendingNewLayer = null;
            pendingViewpointMetadata = false;
            historyRecording = historyReplay = null;
        }

        private void FinishTimelineHistory(bool presented)
        {
            try { CompleteTimelineHistory(presented); }
            catch (Exception error) { ClearTimelineHistory($"History unavailable: {error.Message}"); }
        }

        private void CompleteTimelineHistory(bool presented)
        {
            if (!presented) { AbandonHistoryRequest(); return; }
            if (continueDrawingCopy != null)
            {
                var next = continueDrawingCopy;
                continueDrawingCopy = null;
                historyPresented = revisions.Presented;
                next(historyPresented);
                return;
            }
            // Adding a viewpoint or replacing its screenshot leaves existing layer
            // and drawing handles intact. Neither operation retains an undo image.
            if (pendingViewpointMetadata)
            {
                pendingViewpointMetadata = false;
                DiscardRedo();
                historyPresented = revisions.Presented;
                return;
            }
            if (pendingNewLayer is { } creation)
            {
                pendingNewLayer = null;
                // A transfer can still roll back its empty destination. The
                // completed stroke edit discards Redo in StoreTimelineEdit.
                if (!creation.transferTarget) DiscardRedo();
                historyPresented = revisions.Presented;
                artistPanel?.FocusLayer(creation.id);
                creation.created?.Invoke(creation.id);
                return;
            }
            if (historyReplay != null)
            {
                TimelineEdit entry = historyReplay;
                if (entry.SoundSwap != null) soundWaves.Remove(entry.Layer);
                TimelineState expected = replayIsUndo ? entry.Before : entry.After;
                if (!SameTimelineState(CaptureTimelineState(entry), expected))
                { ClearTimelineHistory("History reset: the published track differs from the requested state."); return; }
                var from = replayIsUndo ? timelineUndo : timelineRedo;
                var to = replayIsUndo ? timelineRedo : timelineUndo;
                if (entry.Property == StrokeColorsProperty && inspectedStroke.revision == historyPresented)
                    inspectedStroke.revision = revisions.Presented;
                from.RemoveAt(from.Count - 1); to.Add(entry);
                if (entry.ModelSwap != null) SetModelSource(entry.Layer, expected.ModelSource);
                if (!entry.FocusOnPublishOnly) FocusHistoryEdit(entry, replayIsUndo);
                if (!replayIsUndo && entry.LayerMotion.HasValue)
                    artistPanel?.RememberLayerMotion(entry.Layer, entry.LayerMotion.Value);
                artistPanel?.FollowSelectionRevision(entry, historyPresented);
                if ((replayIsUndo ? entry.SelectionBeforeEdit : entry.SelectionAfterEdit) != null)
                    artistPanel?.RestoreStrokeSelection(entry, replayIsUndo, revisions.Presented);
                else if (replayIsUndo ? entry.PreviousSelectionPivot.HasValue : entry.SelectionSlot.HasValue)
                    artistPanel?.SelectPresentedStrokes(entry, replayIsUndo, revisions.Presented);
                historyReplay = null; historyPresented = revisions.Presented; historyNotice = "";
                return;
            }
            if (historyRecording == null)
            { ClearTimelineHistory("History cleared after another document edit."); return; }
            TimelineEdit recorded = historyRecording;
            if (recorded.SoundSwap != null) soundWaves.Remove(recorded.Layer);
            if (recorded.ModelSwap != null) SetModelSource(recorded.Layer, recorded.ModelSource);
            historyRecording = null;
            recorded.Label = awaitingCommitLabel;
            recorded.After = CaptureTimelineState(recorded);
            if (recorded.Property == StrokeColorsProperty) inspectedStroke.revision = recorded.After.Revision;
            historyPresented = revisions.Presented;
            // Initial clip placement belongs to the retained layer, including its keys.
            if (recorded.InitialClipPlacement && timelineUndo.Count > 0 &&
                timelineUndo[^1].FallbackLayer.HasValue && timelineUndo[^1].Layer == recorded.Layer) return;
            if (SameTimelineState(recorded.Before, recorded.After)) return;
            if (!recorded.KeepPlaybackOnPublish) FocusHistoryEdit(recorded, false);
            artistPanel?.FollowSelectionRevision(recorded, recorded.Before.Revision);
            if (recorded.LayerMotion.HasValue)
                artistPanel?.RememberLayerMotion(recorded.Layer, recorded.LayerMotion.Value);
            if (recorded.SelectionAfterEdit != null)
            {
                artistPanel?.RestoreStrokeSelection(recorded, false, recorded.After.Revision);
                // Copy to all keeps the source on first publication, but Redo clears it.
                if (recorded.ClearSelectionOnRedo) recorded.SelectionAfterEdit = Array.Empty<DrawingPass>();
            }
            if (recorded.SelectionSlot.HasValue) artistPanel?.SelectPresentedStrokes(recorded);
            StoreTimelineEdit(recorded);
        }

        private void StoreTimelineEdit(TimelineEdit recorded)
        {
            DiscardRedo();
            if (recorded.Bytes > HistoryByteLimit)
            {
                recorded.ReleaseAssets();
                ClearTimelineHistory("This edit exceeds the undo memory limit; history was cleared.");
                return;
            }
            timelineUndo.Add(recorded); historyNotice = "";
            long bytes = 0;
            foreach (var entry in timelineUndo) bytes += entry.Bytes;
            while (timelineUndo.Count > HistoryEntryLimit || bytes > HistoryByteLimit)
            {
                ReleaseSuspendedLayer(timelineUndo[0], false);
                bytes -= timelineUndo[0].Bytes;
                timelineUndo.RemoveAt(0);
            }
        }

        private static bool SameTimelineState(TimelineState a, TimelineState b)
        {
            if (a.GroupTracks != null || b.GroupTracks != null)
            {
                if (a.GroupTracks?.Length != b.GroupTracks?.Length) return false;
                for (int i = 0; i < a.GroupTracks.Length; ++i)
                {
                    var left = a.GroupTracks[i];
                    var right = b.GroupTracks[i];
                    if (left.Length != right.Length) return false;
                    for (int j = 0; j < left.Length; ++j)
                        if (!SameTimelineKey(left[j], right[j])) return false;
                }
                return true;
            }
            if (a.LayerPresent != b.LayerPresent || a.InitialViewpoint != b.InitialViewpoint ||
                !Nullable.Equals(a.Viewpoint, b.Viewpoint)) return false;
            if (a.Cameras != null || b.Cameras != null) return a.Cameras?.Matches(b.Cameras) == true;
            if (a.Rates.Length != b.Rates.Length) return false;
            for (int i = 0; i < a.Rates.Length; ++i)
                if (a.Rates[i] != b.Rates[i]) return false;
            if (a.Drawings.Length != b.Drawings.Length) return false;
            for (int i = 0; i < a.Drawings.Length; ++i)
                if (a.Drawings[i].StrokeCount != b.Drawings[i].StrokeCount) return false;
            if (!SameSweep(a.Sweep, b.Sweep)) return false;
            if (a.MovedStrokes.Length != b.MovedStrokes.Length) return false;
            for (int i = 0; i < a.MovedStrokes.Length; i++)
                if (!SameStrokePose(a.MovedStrokes[i].Points, b.MovedStrokes[i].Points)) return false;
            if (a.SoundGain != b.SoundGain || a.SoundLoop != b.SoundLoop || a.SoundVersion != b.SoundVersion) return false;
            if (!a.SoundSpatial.Equals(b.SoundSpatial)) return false;
            if (a.ModelDisplay != b.ModelDisplay) return false;
            if (a.Projection != b.Projection || a.ViewerLocked != b.ViewerLocked || a.ModelVersion != b.ModelVersion) return false;
            if (!a.Pivot.Equals(b.Pivot)) return false;
            if (!a.BaseProperties.Equals(b.BaseProperties)) return false;
            if (a.Placement != b.Placement || a.LayerName != b.LayerName || a.Colors.Length != b.Colors.Length) return false;
            for (int i = 0; i < a.Colors.Length; i++) if (!a.Colors[i].Equals(b.Colors[i])) return false;
            if (a.IsSequence != b.IsSequence || a.DurationTicks != b.DurationTicks) return false;
            if (a.Geometry.StrokeCount != b.Geometry.StrokeCount || a.Repeat != b.Repeat || a.Frames.Length != b.Frames.Length || a.Keys.Length != b.Keys.Length) return false;
            for (int i = 0; i < a.Frames.Length; i++) if (a.Frames[i] != b.Frames[i]) return false;
            for (int i = 0; i < a.Keys.Length; i++)
            {
                N.Key x = a.Keys[i], y = b.Keys[i];
                if (!SameTimelineKey(x, y)) return false;
            }
            return true;
        }

        private static bool SameTimelineKey(N.Key x, N.Key y) =>
            Math.Abs(x.seconds - y.seconds) <= 0.5 / 12600 && x.property == y.property && x.interpolation == y.interpolation &&
            x.boolean == y.boolean && x.value == y.value && x.doubleValue == y.doubleValue && x.ticks == y.ticks && x.flip == y.flip &&
            x.tx == y.tx && x.ty == y.ty && x.tz == y.tz && x.qx == y.qx && x.qy == y.qy && x.qz == y.qz &&
            x.qw == y.qw && x.scale == y.scale;

        private static bool ContainsTimelineKey(N.Key[] keys, N.Key value)
        {
            foreach (N.Key key in keys) if (SameTimelineKey(key, value)) return true;
            return false;
        }

        private void ReplayTimelineHistory(bool undo)
        {
            if (!attached || pending != 0 || awaitingCommit || historyReplay != null) return;
            var from = undo ? timelineUndo : timelineRedo;
            if (from.Count == 0) return;
            ImmLiveDrawingEdits.Revisions currentRevision = HistoryRevisions();
            if (currentRevision.Presented != historyPresented)
            { ClearTimelineHistory("History cleared because the document changed elsewhere."); Run(Refresh); return; }
            if (!HistoryReady(currentRevision))
            { Log("Wait for the current edit to finish before undoing or redoing."); return; }
            TimelineEdit entry = from[from.Count - 1];
            if (entry.Property is (ViewpointProperty or InitialViewpointProperty) && TimelinePreviewActive)
            { Log("Exit timeline preview before changing viewpoints."); return; }
            if (entry.Property == CameraTrackProperty && TimelinePreviewActive)
            { Log("Exit timeline preview before changing cameras."); return; }
            if (entry.Property == BackgroundProperty && TimelinePreviewActive)
            { Log("Exit timeline preview before changing the background."); return; }
            if (entry.Property == FrameRateProperty && TimelinePreviewActive)
            { Log("Exit timeline preview before changing the frame rate."); return; }
            if ((entry.Property == PointSweepProperty || entry.Property == StrokeColorsProperty || entry.Property == PaintStrokeProperty ||
                entry.Property == MoveStrokeProperty || entry.Property == OriginProperty ||
                entry.Property == AnimatedPaintProperty) && TimelinePreviewActive)
            { Log("Exit timeline preview before editing strokes."); return; }
            TimelineState current = CaptureTimelineState(entry);
            if (!SameTimelineState(current, undo ? entry.After : entry.Before))
            { ClearTimelineHistory("History cleared because this track changed elsewhere."); Run(Refresh); return; }
            TimelineState target = undo ? entry.Before : entry.After;
            // Imported unsupported Action keys can remain unchanged on a track.
            // Replay only changed identities/values, never remove/reinsert those keys.
            var removeKeys = new List<N.Key>();
            var setKeys = new List<N.Key>();
            foreach (N.Key key in current.Keys)
                if (entry.Property != 6 || !ContainsTimelineKey(target.Keys, key)) removeKeys.Add(key);
            foreach (N.Key key in target.Keys)
                if (entry.Property != 6 || !ContainsTimelineKey(current.Keys, key)) setKeys.Add(key);
            if (entry.Property >= 0)
            {
                foreach (N.Key key in removeKeys)
                    if (!CanEditTimelineKey(entry.Layer, key)) { Log("This imported key is read-only on this layer."); return; }
                foreach (N.Key key in setKeys)
                    if (!CanEditTimelineKey(entry.Layer, key)) { Log("This imported key is read-only on this layer."); return; }
            }
            historyReplay = entry; replayIsUndo = undo;
            if (!entry.FallbackLayer.HasValue && entry.Property != FrameRateProperty &&
                entry.Property != BackgroundProperty && entry.Property != CameraTrackProperty)
            {
                int active = entry.SelectionAnchor ?? entry.Layer;
                RevealTimelineLayer(active);
                selected = active;
            }
            Submit($"{(undo ? "Undo" : "Redo")} {entry.Label}", () =>
            {
                if (entry.Property == ViewpointProperty)
                    return ImmLiveDrawingEdits.SetSpawnArea(Doc, entry.Layer, target.Viewpoint.Value);
                if (entry.Property == InitialViewpointProperty)
                    return ImmLiveDrawingEdits.SetInitialSpawnArea(Doc, target.InitialViewpoint);
                if (entry.Property == BackgroundProperty) return QueueBackground(target.Colors[0]);
                if (entry.KeyLayers != null)
                {
                    queuedKeyGroup = true;
                    for (int i = 0; i < entry.KeyLayers.Length; ++i)
                    {
                        int layer = entry.KeyLayers[i];
                        if (!CanEditTimelineChannel(layer, entry.Property) || !PreviewCanEditLayer(layer))
                            throw new InvalidOperationException("A key track is read-only.");
                        foreach (var key in current.GroupTracks[i])
                            N.Check(N.ImmAuthoring_KeyRemove(Doc, layer, entry.Property, key.seconds));
                        foreach (var value in target.GroupTracks[i])
                        {
                            var key = value;
                            N.Check(N.ImmAuthoring_KeySet(Doc, layer, ref key));
                        }
                    }
                    return 0;
                }
                if (entry.Property == CameraTrackProperty) return target.Cameras.Queue(Doc);
                if (entry.Property == FrameRateProperty)
                    return N.ImmAuthoring_PaintSetFrameRates(Doc, entry.RateLayers, target.Rates, (uint)target.Rates.Length);
                if (entry.Property == AnimatedPaintProperty)
                {
                    N.Check(QueuePass(entry, current, undo));
                    if (entry.FlattenPair)
                        return N.ImmAuthoring_PaintLayerHistory(Doc, undo ? entry.Layer : entry.FallbackLayer.Value, 2);
                    return entry.FallbackLayer.HasValue ? N.ImmAuthoring_PaintLayerHistory(Doc, entry.Layer, target.LayerPresent ? 2 : 1) : 0;
                }
                if (entry.Property == PivotProperty)
                {
                    var pivot = target.Pivot;
                    return N.ImmAuthoring_LayerSetPivot(Doc, entry.Layer, ref pivot);
                }
                if (entry.Property == ClipProperty) return QueueClip(entry.Layer, current.Keys, target.Keys);
                if (entry.Property == PlacementProperty)
                    return N.ImmAuthoring_LayerReparent(Doc, entry.Layer, target.Placement.parent, target.Placement.index);
                if (entry.Property == BaseLayerProperty)
                    return QueueBaseProperties(entry.Layer, current.BaseProperties, target.BaseProperties);
                if (entry.Property == LayerNameProperty)
                    return QueueLayerName(entry.Layer, target.LayerName);
                if (entry.Property == PointSweepProperty)
                    return QueueSweep(entry, current, target.Sweep, target);
                if (entry.Property == StrokeColorsProperty)
                    return QueueStrokeColors(entry, current.Revision, target.Colors);
                if (entry.Property == MoveStrokeProperty)
                    return ReplaceMovedStrokes(entry, current, target.MovedStrokes);
                if (entry.Property == OriginProperty)
                    return QueueOrigin(entry, current, target.MovedStrokes, target.BaseProperties, target.Pivot);
                if (entry.Property == PaintStrokeProperty)
                    return QueuePaintStroke(entry, current, undo != entry.Erased);
                if (entry.Property == -1)
                    return ImmLiveDrawingEdits.SetFrameSequence(Doc, entry.Layer, target.Frames);
                if (entry.Property == ModelDisplayProperty)
                    return N.ImmAuthoring_QueueModelDisplay(Doc, entry.Layer, target.ModelDisplay);
                if (entry.Property == ModelProperty)
                    return entry.ModelSwap.QueueSwap(Doc, entry.Layer, current.ModelVersion);
                if (entry.Property == PictureProperty)
                    return ImmLiveDrawingEdits.SetPictureSettings(Doc, entry.Layer, target.Projection, target.ViewerLocked);
                if (entry.Property == SoundSpatialProperty)
                    return ImmLiveDrawingEdits.SetSoundSpatial(Doc, entry.Layer, target.SoundSpatial);
                if (entry.Property == SoundSourceProperty)
                    return entry.SoundSwap.Queue(Doc, entry.Layer, current.SoundVersion);
                if (entry.Property == SoundMixProperty)
                    return ImmLiveDrawingEdits.SetSoundMix(Doc, entry.Layer, target.SoundGain, target.SoundLoop);
                if (entry.Property == GroupTimingProperty)
                    return ImmLiveDrawingEdits.SetGroupTimeline(Doc, entry.Layer, target.IsSequence, target.DurationTicks, target.Repeat);
                if (entry.Property == -2) return N.ImmAuthoring_PaintSetMaxRepeatCount(Doc, entry.Layer, target.Repeat);
                foreach (var key in removeKeys)
                    N.Check(N.ImmAuthoring_KeyRemove(Doc, entry.Layer, entry.Property, key.seconds));
                foreach (var value in setKeys)
                {
                    N.Key key = value;
                    N.Check(N.ImmAuthoring_KeySet(Doc, entry.Layer, ref key));
                }
                return 0;
            });
        }

        private void DrawTimelineHistory(float x)
        {
            bool previous = GUI.enabled;
            bool ready = attached && pending == 0 && !awaitingCommit && scrubControl == 0;
            GUI.enabled = ready && timelineUndo.Count > 0;
            string undoTip = timelineUndo.Count > 0 ? $"Undo {timelineUndo[timelineUndo.Count - 1].Label}" : historyNotice;
            if (GUI.Button(new Rect(x, 4, 80, 22), new GUIContent($"Undo ({timelineUndo.Count})", undoTip))) Run(() => ReplayTimelineHistory(true));
            GUI.enabled = ready && timelineRedo.Count > 0;
            string redoTip = timelineRedo.Count > 0 ? $"Redo {timelineRedo[timelineRedo.Count - 1].Label}" : historyNotice;
            if (GUI.Button(new Rect(x + 84, 4, 80, 22), new GUIContent($"Redo ({timelineRedo.Count})", redoTip))) Run(() => ReplayTimelineHistory(false));
            GUI.enabled = previous;
        }
    }
}
