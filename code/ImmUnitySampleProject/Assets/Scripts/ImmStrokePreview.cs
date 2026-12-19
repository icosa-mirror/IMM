using System;
using System.Collections.Generic;
using ImmPlayer.Exporter;
using UnityEngine;
using UnityEngine.Rendering;

namespace ImmPlayer
{
    // Positions are in Unity world space. A new tangent updates the last two
    // sections. Automatic taper can also change earlier sections in the tail.
    internal sealed class ImmStrokePreview : IDisposable
    {
        private struct Vertex
        {
            public Vector3 position;
            public Color32 color;
        }

        private readonly Mesh mesh = new Mesh { name = "Live brush geometry" };
        private readonly Material material = new Material(Resources.Load<Shader>("ImmStrokePreview"));
        private readonly MeshRenderer renderer;
        private Vertex[] tail = new Vertex[14];
        private readonly Vector2[] section = new Vector2[7];
        private Matrix4x4 placement;
        private Bounds bounds;
        private int sides, indicesPerStep;
        private BrushSectionType shape;
        private const MeshUpdateFlags Flags = MeshUpdateFlags.DontRecalculateBounds |
            MeshUpdateFlags.DontValidateIndices;

        private readonly int capacity;

        internal ImmStrokePreview(int capacity = MaxPoints)
        {
            this.capacity = capacity;
            mesh.MarkDynamic();
            var obj = new GameObject("Stroke preview");
            obj.AddComponent<MeshFilter>().sharedMesh = mesh;
            renderer = obj.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.enabled = false;
        }

        internal void Begin(BrushSectionType brush, Matrix4x4 inkToWorld)
        {
            placement = inkToWorld;
            bool flat = brush == BrushSectionType.Segment;
            material.SetInt("_Cull", (int)(flat ? CullMode.Off :
                placement.determinant < 0 ? CullMode.Front : CullMode.Back));
            if (brush == shape) return;
            shape = brush;
            sides = FillSection(brush, section);
            indicesPerStep = (flat ? 1 : sides) * 6;
            mesh.Clear();
            mesh.SetVertexBufferParams(capacity * sides,
                new VertexAttributeDescriptor(VertexAttribute.Position),
                new VertexAttributeDescriptor(VertexAttribute.Color, VertexAttributeFormat.UNorm8, 4));
            var indices = new ushort[(capacity - 1) * indicesPerStep];
            for (int i = 0, k = 0; i < capacity - 1; i++)
            for (int j = 0; j < indicesPerStep / 6; j++)
            {
                int a = i * sides + j, b = i * sides + (j + 1) % sides;
                indices[k++] = (ushort)a;
                indices[k++] = (ushort)b;
                indices[k++] = (ushort)(a + sides);
                indices[k++] = (ushort)b;
                indices[k++] = (ushort)(b + sides);
                indices[k++] = (ushort)(a + sides);
            }
            mesh.SetIndexBufferParams(indices.Length, IndexFormat.UInt16);
            mesh.SetIndexBufferData(indices, 0, 0, indices.Length, Flags);
            mesh.subMeshCount = 1;
        }

        internal static int FillSection(BrushSectionType brush, Vector2[] section)
        {
            bool flat = brush == BrushSectionType.Segment;
            int sides = flat ? 2 : brush == BrushSectionType.Square ? 4 : 7;
            for (int i = 0; i < sides; i++)
            {
                float angle = 2 * Mathf.PI * i / sides;
                section[i] = flat ? new Vector2(i == 0 ? -1 : 1, 0) :
                    sides == 4 ? new Vector2(i == 1 || i == 2 ? 1 : -1, i < 2 ? -1 : 1) :
                    new Vector2(Mathf.Cos(angle), Mathf.Sin(angle) * (brush == BrushSectionType.Ellipse ? 0.3f : 1));
            }
            return sides;
        }

        internal static void Basis(IReadOnlyList<PaintPoint> points, int i,
            out Vector3 tangent, out Vector3 u, out Vector3 v)
        {
            int count = points.Count;
            var point = points[i];
            Vector3 back = i == 0 ? Vector3.zero : (point.Position - points[i - 1].Position).normalized;
            Vector3 forward = i == count - 1 ? Vector3.zero : (points[i + 1].Position - point.Position).normalized;
            // A flat cap shares its centre with the adjacent full-width ring.
            // Use the next distinct sample for the normal stored on the tip.
            if (i == 0 && forward == Vector3.zero && count > 2)
                forward = (points[2].Position - point.Position).normalized;
            if (i == count - 1 && back == Vector3.zero && count > 2)
                back = (point.Position - points[i - 2].Position).normalized;
            tangent = (back + forward).normalized;
            if (tangent == Vector3.zero) tangent = back;
            u = Vector3.Cross(point.Normal, tangent).normalized;
            if (u == Vector3.zero)
                u = Vector3.Cross(Mathf.Abs(tangent.y) < 0.9f ? Vector3.up : Vector3.right, tangent).normalized;
            v = Vector3.Cross(tangent, u).normalized;
        }

        internal const int MaxPoints = 8192;

        internal void Append(List<PaintPoint> points, bool directional, int dirtyFrom = -1)
        {
            int count = points.Count;
            if (count < 2) return;
            int first = dirtyFrom < 0 ? count - 2 : dirtyFrom;
            int needed = (count - first) * sides;
            if (needed > tail.Length) Array.Resize(ref tail, Mathf.NextPowerOfTwo(needed));
            if (first == 0) bounds = new Bounds(placement.MultiplyPoint3x4(points[0].Position), Vector3.zero);
            for (int i = first; i < count; i++)
            {
                var point = points[i];
                Basis(points, i, out var tangent, out var u, out var v);
                if (!directional) point.Direction = tangent;
                point.Length = i == 0 ? 0 : points[i - 1].Length + Vector3.Distance(point.Position, points[i - 1].Position);
                // Keep the controller normal until the final tangent is known.
                if (i < count - 1) point.Normal = v;
                points[i] = point;
                Color color = point.Color;
                color.a = point.Alpha;
                for (int j = 0; j < sides; j++)
                {
                    Vector2 offset = section[j] * point.Width;
                    Vector3 pos = placement.MultiplyPoint3x4(point.Position + u * offset.x + v * offset.y);
                    bounds.Encapsulate(pos);
                    tail[(i - first) * sides + j] = new Vertex { position = pos, color = color };
                }
            }
            mesh.SetVertexBufferData(tail, 0, first * sides, needed, 0, Flags);
            mesh.SetSubMesh(0, new SubMeshDescriptor(0, (count - 1) * indicesPerStep)
                { bounds = bounds, vertexCount = count * sides }, Flags);
            mesh.bounds = bounds;
            renderer.enabled = true;
        }

        internal void PlaceStamp(Pose pose, float radius)
        {
            var transform = renderer.transform;
            transform.SetPositionAndRotation(pose.position, pose.rotation);
            transform.localScale = Vector3.one * radius;
            renderer.enabled = true;
        }

        internal void Hide() => renderer.enabled = false;
        public void Dispose()
        {
            if (renderer != null) UnityEngine.Object.Destroy(renderer.gameObject);
            UnityEngine.Object.Destroy(mesh);
            UnityEngine.Object.Destroy(material);
        }
    }
}
