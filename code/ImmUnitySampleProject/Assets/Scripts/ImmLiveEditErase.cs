using UnityEngine;
using ImmPlayer.Authoring;
using ImmPlayer.Exporter;
using N = ImmPlayer.ImmLiveEditNative;
using Stroke = ImmPlayer.Authoring.ImmLiveDrawingEdits.Stroke;

namespace ImmPlayer
{
    public sealed partial class ImmLiveEditPanel
    {
        private sealed partial class TimelinePanel
        {
            private void QuickErase(Pose aim)
            {
                if (page != null || ink.Count != 0) return;
                if (selectedCount > 0)
                {
                    DeleteSelectedStrokes();
                    return;
                }
                try
                {
                    if (!TryGrabStroke(aim, false, out ulong drawing, out var hit, out _)) return;
                    ReadPickedStroke(ref hit);

                    EraseStroke(drawing, hit);
                    if (!owner.awaitingCommit && owner.pending == 0) Notice(owner.status);
                }
                catch (System.Exception error) { Notice(error.Message); }
            }

            private void EraseStroke(ulong drawing, StrokeHit hit)
            {
                owner.Submit("Erase stroke", () =>
                {
                    owner.RecordTimelineBefore(hit.Layer, PaintStrokeProperty, drawing, hit.Index);
                    var entry = owner.historyRecording;
                    entry.KeepPlaybackOnPublish = Playing;
                    if (entry.Before.Revision != hit.Revision)
                        throw new System.InvalidOperationException("Drawing changed before editing the stroke.");
                    entry.Stroke = hit.Stroke;
                    entry.Erased = true;
                    entry.Gamma = hit.Source.ColorSpace != 0;
                    entry.Flipped = hit.Source.Flipped != 0;
                    return owner.QueuePaintStroke(entry, entry.Before, true);
                });
            }

            private StrokeGhost erasePreview;
            private (int layer, ulong drawing, ulong revision, int index) previewTarget;

            private void PreviewErase(Pose aim)
            {
                if (page != null || ink.Count != 0 || selectedCount > 0 || useLegacyPicking || !Ready) return;
                try
                {
                    if (!TryGrabStroke(aim, true, out ulong drawing, out var hit, out var inverse)) return;
                    var key = (hit.Layer, drawing, hit.Revision, hit.Index);
                    if (erasePreview == null || previewTarget != key)
                    {
                        ReadPickedStroke(ref hit);
                        erasePreview ??= new StrokeGhost();
                        erasePreview.SetEraseTarget(hit.Stroke);
                        previewTarget = key;
                    }
                    erasePreview.Render(inverse.inverse, owner.view);
                }
                catch (System.InvalidOperationException)
                {
                    // A presented drawing can change between the query and the read.
                    // Do not draw a stale target. A press always queries again.
                }
            }

            private bool TryGrabStroke(Pose aim, bool previewOnly, out ulong drawing, out StrokeHit hit,
                out Matrix4x4 inverse)
            {
                drawing = 0;
                inverse = default;
                hit = new StrokeHit { DistanceSquared = PickRadius * PickRadius };
                bool Miss(string message)
                {
                    if (!previewOnly) Notice(message);
                    return false;
                }
                string error = PaintTargetError(out int slot, out float opacity);
                if (error != null) return Miss(error);
                if (opacity <= 0) return Miss("Layer is transparent");
                int layer = owner.selected;
                if (!TryWorldToInk(layer, out inverse)) return Miss("Layer scale is zero.");
                ulong revision = previewOnly ? owner.revisions.Presented : owner.HistoryRevisions().Presented;
                N.Check(ImmLiveDrawingEdits.GetFrameDrawing(owner.Doc, layer, slot, out drawing));
                FindStroke(layer, drawing, revision, inverse, TipPosition(aim), ref hit, indexedOnly: previewOnly);
                return hit.Found || Miss("No stroke near tip");
            }

            private const float PickRadius = 0.01f;
            private ImmLiveDrawingEdits.StrokeHit[] queryHits = new ImmLiveDrawingEdits.StrokeHit[32];
            private bool useLegacyPicking;

            // -1 keeps older native plugins usable. Never retry a stale revision as a different query.
            private int QueryHits(int layer, ulong drawing, ulong revision, ImmLiveDrawingEdits.StrokeQuery query)
            {
                if (useLegacyPicking) return -1;
                while (true)
                {
                    int result = ImmLiveDrawingEdits.QueryStrokes(owner.Doc, layer, drawing, revision,
                        query, queryHits, out var stats);
                    if (result == -3) { useLegacyPicking = true; return -1; }
                    N.Check(result);
                    if (stats.Count <= queryHits.Length) return (int)stats.Count;
                    queryHits = new ImmLiveDrawingEdits.StrokeHit[Mathf.NextPowerOfTwo(checked((int)stats.Count))];
                }
            }

            private struct StrokeHit
            {
                internal bool Found;
                internal float DistanceSquared;
                internal int Layer, Index;
                internal ulong Revision;
                internal ImmLiveDrawingEdits.StrokeHit? Pending;
                internal Stroke Stroke;
                internal ImmLiveDrawingEdits.StrokeInfo Source;
                internal Color Color;
            }

            // A layer grab needs only identity. Read points only after a paint
            // hit wins against all other drawings and picture layers.
            private void ReadPickedStroke(ref StrokeHit hit)
            {
                if (hit.Pending is not ImmLiveDrawingEdits.StrokeHit match) return;
                N.Check(ImmLiveDrawingEdits.ReadStroke(owner.Doc, hit.Layer, match.Drawing, hit.Revision,
                    hit.Index, out hit.Stroke, out hit.Source));
                int j = (int)match.Segment;
                hit.Color = Color.Lerp(hit.Stroke.Points[j].Color, hit.Stroke.Points[j + 1].Color, match.Fraction);
                hit.Pending = null;
            }

            private void PickColour(Pose aim)
            {
                if (page != null || ink.Count != 0 || !Ready || !owner.timelineClockValid) return;
                try
                {
                    var point = TipPosition(aim);
                    var hit = PickPaint(point);
                    if (hit.DistanceSquared > 0) PickPicture(point, ref hit);
                    if (!hit.Found) { Notice("No paint or picture near tip"); return; }
                    ReadPickedStroke(ref hit);
                    var color = hit.Color.gamma;
                    color.a = 1;
                    SetInk(color);
                    Notice($"Picked #{ColorUtility.ToHtmlStringRGB(color)}");
                }
                catch (System.Exception error) { Notice(error.Message); }
            }

            private void PickPicture(Vector3 point, ref StrokeHit hit)
            {
                foreach (var node in owner.treeNodes.Values)
                {
                    if (node.Info.Type != ImmDocument.LayerType.Picture || Hidden(node)) continue;
                    int layer = node.Info.Id;
                    var state = owner.document.GetLayerDiagnostics(layer);
                    if (!state.HasValue || !state.Value.IsWorldVisible || state.Value.WorldOpacity <= 0 ||
                        !TryWorldToInk(layer, out var inverse)) continue;
                    Vector3 local = inverse.MultiplyPoint3x4(point);
                    float distance = local.z * local.z / inverse.MultiplyVector(Vector3.forward).sqrMagnitude;
                    if (distance >= hit.DistanceSquared ||
                        !owner.document.TrySamplePicture2D(layer, local, out var pixel) || pixel.a == 0) continue;
                    hit = new StrokeHit { Found = true, Layer = layer, DistanceSquared = distance,
                        Color = ((Color)pixel).linear };
                    if (distance == 0) break;
                }
            }

            private StrokeHit PickPaint(Vector3 point, AutoTarget target = AutoTarget.None)
            {
                var hit = new StrokeHit { DistanceSquared = PickRadius * PickRadius };
                long time = SequenceTick(owner.timelinePlayTime);
                ulong revision = owner.HistoryRevisions().Presented;
                foreach (var pair in owner.timelineData)
                {
                    int layer = pair.Key;
                    var data = pair.Value;
                    if (data.Drawings.Length == 0 ||
                        !owner.treeNodes.TryGetValue(layer, out var node) || Hidden(node) ||
                        (target != AutoTarget.None && (Locked(node) || node.Parent == null)) ||
                        (target == AutoTarget.Group && node.Parent?.Parent == null) ||
                        !owner.TrySampleSequence(node, data, time, out int slot, out _, out _)) continue;
                    var state = owner.document.GetLayerDiagnostics(layer);
                    if (!state.HasValue || !state.Value.IsWorldVisible || state.Value.WorldOpacity <= 0 ||
                        !TryWorldToInk(layer, out var inverse)) continue;
                    FindStroke(layer, data.Drawings[slot], revision, inverse, point, ref hit);
                    if (hit.DistanceSquared == 0) break;
                }
                return hit;
            }

            private void FindStroke(int layer, ulong drawing, ulong revision, Matrix4x4 inverse,
                Vector3 position, ref StrokeHit hit, bool indexedOnly = false)
            {
                int doc = owner.Doc;
                Vector3 tip = inverse.MultiplyPoint3x4(position);
                float scaleSquared = inverse.MultiplyVector(Vector3.right).sqrMagnitude;
                int count = QueryHits(layer, drawing, revision, new ImmLiveDrawingEdits.StrokeQuery
                {
                    Shape = ImmLiveDrawingEdits.QueryShape.Nearest,
                    Flags = ImmLiveDrawingEdits.QueryFlags.CurrentExposure | ImmLiveDrawingEdits.QueryFlags.Eye,
                    From = tip, Radius = Mathf.Sqrt(hit.DistanceSquared * scaleSquared),
                    Eye = inverse.MultiplyPoint3x4(owner.view.transform.position)
                });
                if (count == 0 || (count < 0 && indexedOnly)) return;
                if (count > 0)
                {
                    var match = queryHits[0];
                    float distance = match.DistanceSquared / scaleSquared;
                    if (distance >= hit.DistanceSquared) return;
                    hit = new StrokeHit
                    {
                        Found = true, Layer = layer, Index = (int)match.Ordinal,
                        Revision = revision, Pending = match, DistanceSquared = distance
                    };
                    return;
                }
                N.Check(ImmLiveDrawingEdits.GetDrawingInfo(doc, layer, drawing, revision, out var info));
                // Compare in metres across layers. Prefer newer strokes within a layer on a tie.
                for (int i = (int)info.StrokeCount - 1; i >= 0 && hit.DistanceSquared > 0; i--)
                {
                    N.Check(ImmLiveDrawingEdits.ReadStroke(doc, layer, drawing, revision,
                        i, out var stroke, out var metadata));
                    for (int j = 1; j < stroke.Points.Length; j++)
                    {
                        var a = stroke.Points[j - 1];
                        var b = stroke.Points[j];
                        float distance = DistanceSquared(tip, a, b, stroke.Brush, out float t) / scaleSquared;
                        if (distance >= hit.DistanceSquared || Mathf.Lerp(a.Alpha, b.Alpha, t) <= 0) continue;
                        if (stroke.Visibility == VisibilityType.FadePow2)
                        {
                            var eye = inverse.MultiplyPoint3x4(owner.view.transform.position);
                            var ray = Vector3.Lerp(a.Position, b.Position, t) - eye;
                            if (Vector3.Dot(Vector3.Lerp(a.Direction, b.Direction, t), ray) <= 0) continue;
                        }
                        hit.Pending = null;
                        hit.Found = true;
                        hit.Layer = layer;
                        hit.Revision = revision;
                        hit.Index = i;
                        hit.Stroke = stroke;
                        hit.Source = metadata;
                        hit.DistanceSquared = distance;
                        hit.Color = Color.Lerp(a.Color, b.Color, t);
                    }
                }
            }

            private static float DistanceSquared(Vector3 tip, PaintPoint a, PaintPoint b, BrushSectionType shape, out float t)
            {
                Vector3 segment = b.Position - a.Position;
                float length = segment.sqrMagnitude;
                if (length == 0) { t = 0; return float.PositiveInfinity; }
                t = Mathf.Clamp01(Vector3.Dot(tip - a.Position, segment) / length);
                Vector3 delta = tip - (a.Position + t * segment);
                float width = Mathf.Lerp(a.Width, b.Width, t);
                Vector3 tangent = segment.normalized;
                Vector3 u = Vector3.Cross(Vector3.Lerp(a.Normal, b.Normal, t), tangent).normalized;
                Vector3 v = Vector3.Cross(tangent, u);
                float x = Vector3.Dot(delta, u), y = Vector3.Dot(delta, v);
                if (shape == BrushSectionType.Square || shape == BrushSectionType.Segment)
                {
                    x = Mathf.Clamp(x, -width, width);
                    y = shape == BrushSectionType.Segment ? 0 : Mathf.Clamp(y, -width, width);
                }
                else
                {
                    float aspect = shape == BrushSectionType.Ellipse ? 0.3f : 1;
                    float radius = Mathf.Sqrt(x * x + y * y / (aspect * aspect));
                    if (radius > width) { x *= width / radius; y *= width / radius; }
                }
                return (delta - u * x - v * y).sqrMagnitude;
            }
        }
    }
}
