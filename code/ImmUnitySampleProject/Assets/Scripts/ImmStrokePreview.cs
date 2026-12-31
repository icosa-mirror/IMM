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
        private Vector4[] fadeData;
        private bool directionalStroke, viewFade;

        internal const string ViewFadeKeyword = "IMM_PREVIEW_VIEW_FADE";
        private readonly Vector2[] section = new Vector2[7];
        private static readonly int PreviewOpacity = Shader.PropertyToID("_PreviewOpacity");
        private float opacity = 1;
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

        internal void Begin(BrushSectionType brush, Matrix4x4 inkToWorld, bool directional = false, bool supportsViewFade = true)
        {
            placement = inkToWorld;
            bool flat = brush == BrushSectionType.Segment;
            material.SetInt("_Cull", (int)(flat ? CullMode.Off :
                placement.determinant < 0 ? CullMode.Front : CullMode.Back));
            // Always preserve authored directions, including on a compact playback backend.
            directionalStroke = directional;
            bool fade = directional && supportsViewFade;
            if (brush == shape && viewFade == fade) return;
            viewFade = fade;
            if (viewFade) material.EnableKeyword(ViewFadeKeyword);
            else material.DisableKeyword(ViewFadeKeyword);
            shape = brush;
            sides = FillSection(brush, section);
            indicesPerStep = (flat ? 1 : sides) * 6;
            mesh.Clear();
            var position = new VertexAttributeDescriptor(VertexAttribute.Position);
            var color = new VertexAttributeDescriptor(VertexAttribute.Color, VertexAttributeFormat.UNorm8, 4);
            if (viewFade)
                mesh.SetVertexBufferParams(capacity * sides, position, color,
                    new VertexAttributeDescriptor(VertexAttribute.TexCoord0, VertexAttributeFormat.Float32, 4, 1));
            else mesh.SetVertexBufferParams(capacity * sides, position, color);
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

        // Native paint evaluates visibility at the centre before expanding the
        // brush. Three UNorm8 direction components fit exactly in a float, so
        // one optional float4 carries both the centre and the viewing direction.
        internal static Vector4 FadeData(Vector3 centre, Vector3 direction)
        {
            direction.Normalize();
            int x = (int)(127.5f + 127.5f * direction.x);
            int y = (int)(127.5f + 127.5f * direction.y);
            int z = (int)(127.5f + 127.5f * direction.z);
            return new Vector4(centre.x, centre.y, centre.z, x | (y << 8) | (z << 16));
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

        // A parallel normal has no usable projection. Return false so callers
        // can store the preview's fallback instead of leaving the roll undefined.
        internal static bool Basis(IReadOnlyList<PaintPoint> points, int i,
            out Vector3 tangent, out Vector3 u, out Vector3 v)
        {
            // Match PaintGeometry::ComputeTangent. Unity's Vector3.normalized
            // drops short but valid segments when the workspace is enlarged.
            const float epsilon = 1e-7f;
            var point = points[i];
            Vector3 back = default, forward = default;
            for (int j = i - 1; j >= 0; --j)
            {
                var delta = point.Position - points[j].Position;
                float length = delta.magnitude;
                if (length < epsilon) continue;
                back = delta / length;
                break;
            }
            for (int j = i + 1; j < points.Count; ++j)
            {
                var delta = points[j].Position - point.Position;
                float length = delta.magnitude;
                if (length < epsilon) continue;
                forward = delta / length;
                break;
            }
            tangent = back + forward;
            float magnitude = tangent.magnitude;
            if (magnitude <= epsilon)
            {
                tangent = points[points.Count - 1].Position - points[0].Position +
                    new Vector3(1e-6f, 2e-6f, 3e-6f);
                magnitude = tangent.magnitude;
            }
            tangent = magnitude > 0 ? tangent / magnitude : Vector3.forward;
            u = Vector3.Cross(point.Normal, tangent);
            float width = u.magnitude;
            if (width >= epsilon) u /= width;
            else
                u = Vector3.Cross(Mathf.Abs(tangent.y) < 0.9f ? Vector3.up : Vector3.right, tangent).normalized;
            v = Vector3.Cross(tangent, u).normalized;
            return width >= epsilon;
        }

        // The native packer separates coincident cap centres from their rims.
        // Offset the rendered vertex only, preserving the authored path.
        internal static Vector3 RingCentre(IReadOnlyList<PaintPoint> points, int i, Vector3 tangent)
        {
            var centre = points[i].Position;
            if (points.Count < 2) return centre;
            if (i == 0 && centre.Equals(points[1].Position)) return centre - tangent * 0.0001f;
            if (i == points.Count - 1 && centre.Equals(points[i - 1].Position)) return centre + tangent * 0.0001f;
            return centre;
        }

        internal const int MaxPoints = 8192;

        internal void Append(List<PaintPoint> points, int dirtyFrom = -1, bool keepBrushNormal = false)
        {
            int count = points.Count;
            if (count < 2) return;
            int first = dirtyFrom < 0 ? count - 2 : dirtyFrom;
            int needed = (count - first) * sides;
            if (needed > tail.Length) Array.Resize(ref tail, Mathf.NextPowerOfTwo(needed));
            if (viewFade && (fadeData == null || fadeData.Length < needed))
                fadeData = new Vector4[tail.Length];
            if (first == 0) bounds = new Bounds(placement.MultiplyPoint3x4(points[0].Position), Vector3.zero);
            for (int i = first; i < count; i++)
            {
                var point = points[i];
                bool oriented = Basis(points, i, out var tangent, out var u, out var v);
                if (!directionalStroke) point.Direction = tangent;
                point.Length = i == 0 ? 0 : points[i - 1].Length + Vector3.Distance(point.Position, points[i - 1].Position);
                // Projection is for drawing the ring. Paint and Line retain the
                // original wrist normal for editing and project save.
                if (i < count - 1 && (!keepBrushNormal || !oriented)) point.Normal = v;
                points[i] = point;
                var centre = RingCentre(points, i, tangent);
                Color color = point.Color;
                color.a = point.Alpha;
                if (viewFade)
                {
                    var fade = FadeData(placement.MultiplyPoint3x4(centre), placement.MultiplyVector(point.Direction));
                    for (int j = 0; j < sides; ++j) fadeData[(i - first) * sides + j] = fade;
                }
                for (int j = 0; j < sides; j++)
                {
                    Vector2 offset = section[j] * point.Width;
                    Vector3 pos = placement.MultiplyPoint3x4(centre + u * offset.x + v * offset.y);
                    bounds.Encapsulate(pos);
                    tail[(i - first) * sides + j] = new Vertex { position = pos, color = color };
                }
            }
            mesh.SetVertexBufferData(tail, 0, first * sides, needed, 0, Flags);
            if (viewFade) mesh.SetVertexBufferData(fadeData, 0, first * sides, needed, 1, Flags);
            mesh.SetSubMesh(0, new SubMeshDescriptor(0, (count - 1) * indicesPerStep)
                { bounds = bounds, vertexCount = count * sides }, Flags);
            mesh.bounds = bounds;
            renderer.enabled = opacity > 0;
        }

        internal void SetOpacity(float value)
        {
            if (opacity == value) return;
            opacity = value;
            material.SetFloat(PreviewOpacity, value);
        }

        internal void PlaceStroke(Matrix4x4 motion)
        {
            var transform = renderer.transform;
            transform.SetPositionAndRotation(motion.GetColumn(3), motion.rotation);
            transform.localScale = Vector3.one * motion.MultiplyVector(Vector3.right).magnitude;
        }

        internal Pose CurrentPose(Pose pose) => pose.GetTransformedBy(renderer.transform);

        internal void PlaceStamp(Pose pose, float radius)
        {
            var transform = renderer.transform;
            transform.SetPositionAndRotation(pose.position, pose.rotation);
            transform.localScale = Vector3.one * radius;
            renderer.enabled = opacity > 0;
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
