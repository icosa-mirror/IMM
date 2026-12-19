using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using UnityEngine;
using ImmPlayer.Exporter;
using Edits = ImmPlayer.Authoring.ImmLiveDrawingEdits;
class Bench
{
    [DllImport("ImmUnityPlugin", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int PickBenchLoad(string path, int retain, out int layer);
    [DllImport("ImmUnityPlugin")] static extern void PickBenchTick();
    [DllImport("ImmUnityPlugin")]
    static extern int PickBenchSwap(int count, int indexed, out double median, out double p95);
    static void Check(int result) { if (result != 0) throw new Exception($"status {result}"); }
    static void Measure(string title, int n, Action<int> query)
    {
        for (int i = 0; i < 3; i++) query(i);
        var times = new double[n];
        long bytes = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < n; i++)
        {
            long t = Stopwatch.GetTimestamp(); query(i);
            times[i] = Stopwatch.GetElapsedTime(t).TotalMicroseconds;
        }
        bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
        Array.Sort(times);
        Console.WriteLine($"{title} median {times[n / 2]:f1} us p95 {times[(int)(n * .95)]:f1} us bytes {bytes / n}");
    }
    static int sink;
    static void Main(string[] args)
    {
        bool retain = Array.IndexOf(args, "--raw") < 0;
        int doc = PickBenchLoad(System.IO.Path.GetFullPath(args[0]), retain ? 1 : 0, out int layer);
        if (doc < 0) throw new Exception($"load {doc}");
        Check(Edits.GetFrameDrawing(doc, layer, 0, out ulong drawing));
        Check(Edits.GetRevisions(doc, out var revisions));
        ulong rev = revisions.Presented;
        if (Array.IndexOf(args, "--check") >= 0 || !retain)
        {
            Verify(doc, layer, drawing, rev, retain, Array.IndexOf(args, "--unindexed") < 0);
            return;
        }
        Check(Edits.GetDrawingInfo(doc, layer, drawing, rev, out var info));
        int count = (int)info.StrokeCount;
        Console.WriteLine($"{count} strokes");
        if (count == 1000 || count == 10000)
        {
            for (int indexed = 0; indexed <= 1; ++indexed)
            {
                Check(PickBenchSwap(count, indexed, out double median, out double p95));
                Console.WriteLine($"swap indexed={indexed} median {median:f2} us p95 {p95:f2} us");
            }
        }
        var tips = new Vector3[40];
        for (int i = 0; i < tips.Length; i++)
        {
            Check(Edits.ReadStroke(doc, layer, drawing, rev, i * count / tips.Length, out var ink, out _));
            tips[i] = ink.Points[ink.Points.Length / 2].Position + new Vector3(0, 0, i % 5 == 0 ? 100f : .001f);
        }
        Vector3 Tip(int i) => tips[i % tips.Length];
        Measure("readback", 40, k =>
        {
            float best = .03f * .03f;
            var tip = Tip(k);
            Check(Edits.GetDrawingInfo(doc, layer, drawing, rev, out var details));
            for (int i = (int)details.StrokeCount - 1; i >= 0 && best > 0; i--)
            {
                Check(Edits.ReadStroke(doc, layer, drawing, rev, i, out var stroke, out _));
                for (int j = 1; j < stroke.Points.Length; j++)
                {
                    var a = stroke.Points[j - 1]; var b = stroke.Points[j];
                    float d = DistanceSquared(tip, a, b, stroke.Brush, out float t);
                    if (d < best && Mathf.Lerp(a.Alpha, b.Alpha, t) > 0) { best = d; sink = i; }
                }
            }
        });
        var hits = new Edits.StrokeHit[count];
        var query = new Edits.StrokeQuery { Radius = .03f, From = Tip(0) };
        if (Edits.QueryStrokes(doc, layer, drawing, rev + 1, query, hits, out _) != -4) throw new Exception("stale");
        var start = Stopwatch.GetTimestamp();
        Check(Edits.QueryStrokes(doc, layer, drawing, rev, query, hits, out var stats));
        Console.WriteLine($"cold {Stopwatch.GetElapsedTime(start).TotalMicroseconds:f0} us, indexed {stats.Indexed} bytes {stats.IndexBytes} hits {stats.Count}");
        foreach (var shape in new[] { Edits.QueryShape.Nearest, Edits.QueryShape.Sphere, Edits.QueryShape.SweptSphere, Edits.QueryShape.Box })
        {
            query.Shape = shape;
            query.AxisX = Vector3.right; query.AxisY = Vector3.up; query.HalfSize = Vector3.one * .03f;
            Measure($"{shape}", 1000, k =>
            {
                query.From = Tip(k); query.To = query.From + new Vector3(.04f, .02f, 0);
                Check(Edits.QueryStrokes(doc, layer, drawing, rev, query, hits, out stats));
                sink += (int)stats.Count;
            });
        }
        Console.WriteLine($"checksum {sink}");
    }

    static void Verify(int doc, int layer, ulong drawing, ulong rev, bool retain, bool indexed)
    {
        var hits = new Edits.StrokeHit[1];
        var q = new Edits.StrokeQuery { Shape = Edits.QueryShape.Nearest, Radius = .006f, From = new Vector3(0, 0, 0) };
        Edits.StrokeQueryStats stats;
        if (indexed)
        {
            Check(Edits.QueryStrokes(doc, layer, drawing, rev, q, hits, out stats));
            if (stats.Count != 1 || hits[0].Ordinal != 0 || hits[0].Drawing != drawing) throw new Exception("first stroke");
            q.Flags = Edits.QueryFlags.CurrentExposure;
            Check(Edits.QueryStrokes(doc, layer, drawing, rev, q, hits, out stats));
            if (stats.Count != 1) throw new Exception("current exposure");
            q.Flags = 0;
            q.Shape = Edits.QueryShape.SweptSphere;
            q.To = new Vector3(1, 0, 0);
            Check(Edits.QueryStrokes(doc, layer, drawing, rev, q, hits, out stats));
            if (stats.Count < 2) throw new Exception("sweep/overflow");
            var all = new Edits.StrokeHit[stats.Count];
            Check(Edits.QueryStrokes(doc, layer, drawing, rev, q, all, out stats));
            if (stats.Count != all.Length) throw new Exception("retry count");
            for (int i = 1; i < all.Length; i++)
                if (all[i - 1].Ordinal >= all[i].Ordinal || all[i].Layer != layer || all[i].Segment >= 31 ||
                    !(all[i].Fraction >= 0 && all[i].Fraction <= 1)) throw new Exception("sweep order or metadata");
            if (Edits.QueryStrokes(doc, layer, drawing, rev + 1, q, hits, out _) != -4) throw new Exception("revision");
            var invalid = q;
            invalid.Radius = -1;
            if (Edits.QueryStrokes(doc, layer, drawing, rev, invalid, hits, out _) != -2) throw new Exception("negative radius");
            q.Shape = Edits.QueryShape.Box;
            q.AxisX = Vector3.right; q.AxisY = Vector3.up; q.HalfSize = Vector3.one * .006f;
            Check(Edits.QueryStrokes(doc, layer, drawing, rev, q, hits, out stats));
            if (stats.Count != 1 || hits[0].Ordinal != 0) throw new Exception("box");
            q.Shape = Edits.QueryShape.Sphere;
            Check(Edits.QueryStrokes(doc, layer, drawing, rev, q, hits, out stats));
            if (stats.Count != 1 || hits[0].Ordinal != 0) throw new Exception("sphere");
            var reflected = new Matrix4x4(new Vector4(-2, 0, 0, 0), new Vector4(0, 2, 0, 0),
                new Vector4(0, 0, 2, 0), new Vector4(2, 0, 0, 1));
            var world = q;
            world.From = Vector3.right;
            world.Radius *= .5f;
            Check(Edits.QueryStrokes(doc, layer, drawing, rev, world.ToDrawingSpace(reflected), hits, out stats));
            if (stats.Count != 1 || hits[0].Ordinal != 0) throw new Exception("transform");
            if (!retain) { Console.WriteLine("memory load without sources passed"); return; }
        }
        q.Shape = Edits.QueryShape.Nearest;
        Check(Edits.ReadStroke(doc, layer, drawing, rev, 0, out var stroke, out var metadata));
        var original = stroke.Points[0].Position;
        var indices = new[] { 0 };
        var strokes = new[] { stroke };
        Measure("replace+publish", 20, k =>
        {
            float offset = stroke.Points[0].Position.y < -.5f ? 1 : -1;
            for (int i = 0; i < stroke.Points.Length; i++) stroke.Points[i].Position += new Vector3(0, offset, 0);
            Check(Edits.ReplaceStrokes(doc, layer, drawing, rev, indices, strokes, metadata.BiggestStroke, metadata.ColorSpace != 0, metadata.Flipped != 0));
            Check(Edits.Commit(doc, out var target));
            for (int i = 0; i < 2000 && rev != target; i++)
            {
                PickBenchTick();
                Check(Edits.GetRevisions(doc, out var state)); rev = state.Presented;
            }
            if (rev != target) throw new Exception("publish");
        });
        Check(Edits.QueryStrokes(doc, layer, drawing, rev, q, hits, out stats));
        if (!indexed) return;
        if (stats.Count != 0) throw new Exception("old position");
        q.From = original + new Vector3(0, -1, 0);
        Check(Edits.QueryStrokes(doc, layer, drawing, rev, q, hits, out stats));
        if (stats.Count != 1 || hits[0].Ordinal != 0) throw new Exception("new position");
        if (stats.Built != 0 || stats.RefitLeaves != 23) throw new Exception($"refits {stats.RefitLeaves} rebuilt {stats.Built}");
        Console.WriteLine($"refits {stats.RefitLeaves}, rebuilt {stats.Built}");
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