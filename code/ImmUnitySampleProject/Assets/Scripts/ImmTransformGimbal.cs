using System;
using System.Collections.Generic;
using UnityEngine;

namespace ImmPlayer
{
    // Handle geometry and hit tests share a controller-sized frame in metres.
    internal sealed class ImmTransformGimbal : IDisposable
    {
        internal enum Handle { None, Centre, X, Y, Z, YZ, ZX, XY, RotateX, RotateY, RotateZ }
        private const float Ring = .095f, Length = .145f, PlaneStart = .031f, PlaneEnd = .055f;
        private static readonly Vector3[] Axes = { Vector3.right, Vector3.up, Vector3.forward };
        private static readonly Color32[] Colours =
        {
            new Color32(245, 84, 73, 255), new Color32(73, 215, 139, 255), new Color32(77, 156, 255, 255)
        };

        private static int Axis(Handle h) => ((int)h - (int)Handle.X) % 3;
        internal static bool Rotates(Handle h) => h >= Handle.RotateX;

        internal static Handle Pick(Pose frame, Vector3 tip)
        {
            Vector3 local = Quaternion.Inverse(frame.rotation) * (tip - frame.position);
            if (local.sqrMagnitude <= .019f * .019f) return Handle.Centre;
            Handle best = Handle.None;
            float distance = .014f * .014f;
            void Consider(Handle handle, float squared)
            {
                if (squared >= distance) return;
                best = handle;
                distance = squared;
            }
            for (int i = 0; i < 3; ++i)
            {
                float a = local[i], b = local[(i + 1) % 3], c = local[(i + 2) % 3];
                float axial = Mathf.Abs(a);
                float along = axial - Mathf.Clamp(axial, .02f, Length);
                Consider(Handle.X + i, along * along + b * b + c * c);
                float db = b - Mathf.Clamp(b, PlaneStart, PlaneEnd);
                float dc = c - Mathf.Clamp(c, PlaneStart, PlaneEnd);
                Consider(Handle.YZ + i, a * a + db * db + dc * dc);
                float radial = Mathf.Sqrt(b * b + c * c) - Ring;
                Consider(Handle.RotateX + i, a * a + radial * radial);
            }
            return best;
        }

        internal Handle Active { get; private set; }
        internal Pose Origin { get; private set; }
        private Pose hand;
        private Vector3 axis, lastRadial;
        private float degrees;

        internal void Begin(Handle handle, Pose frame, Pose tip)
        {
            Active = handle;
            Origin = frame;
            hand = tip;
            degrees = 0;
            if (handle == Handle.Centre) return;
            axis = frame.rotation * Axes[Axis(handle)];
            lastRadial = Vector3.ProjectOnPlane(tip.position - frame.position, axis);
        }

        internal void End() => Active = Handle.None;

        internal Matrix4x4 Motion(Pose tip, float snap)
        {
            var delta = tip.position - hand.position;
            Quaternion rotation;
            if (Active == Handle.Centre)
                rotation = tip.rotation * Quaternion.Inverse(hand.rotation);
            else if (Rotates(Active))
            {
                var radial = Vector3.ProjectOnPlane(tip.position - Origin.position, axis);
                if (radial.sqrMagnitude > .0001f)
                {
                    degrees += Vector3.SignedAngle(lastRadial, radial, axis);
                    lastRadial = radial;
                }
                rotation = Quaternion.AngleAxis(snap > 0 ? Mathf.Round(degrees / snap) * snap : degrees, axis);
                delta = Vector3.zero;
            }
            else
                return Matrix4x4.Translate(Active >= Handle.YZ ?
                    Vector3.ProjectOnPlane(delta, axis) : Vector3.Project(delta, axis));

            var centre = Active == Handle.Centre ? hand.position : Origin.position;
            return Matrix4x4.TRS(centre + delta, rotation, Vector3.one) * Matrix4x4.Translate(-centre);
        }

        private Mesh mesh;
        private Material material;
        private readonly List<Vector3> vertices = new();
        private readonly List<int> indices = new();
        private readonly List<Color32> colours = new();
        private readonly List<Handle> parts = new();
        private Handle highlight;

        private void Quad(Handle part, Vector3 a, Vector3 b, Vector3 c, Vector3 d)
        {
            int start = vertices.Count;
            vertices.Add(a); vertices.Add(b); vertices.Add(c); vertices.Add(d);
            indices.Add(start); indices.Add(start + 1); indices.Add(start + 2);
            indices.Add(start); indices.Add(start + 2); indices.Add(start + 3);
            parts.Add(part);
        }

        private void Build()
        {
            mesh = new Mesh { name = "Transform handles" };
            material = new Material(Resources.Load<Shader>("ImmStrokePreview"));
            material.SetInt("_ZWrite", 0);
            const int sides = 12, segments = 64;
            for (int i = 0; i < 3; ++i)
            {
                var axis = Axes[i];
                var u = Axes[(i + 1) % 3];
                var v = Axes[(i + 2) % 3];
                Vector3 Circle(float angle) => u * Mathf.Cos(angle) + v * Mathf.Sin(angle);
                Quad(Handle.YZ + i, (u + v) * PlaneStart, u * PlaneEnd + v * PlaneStart,
                    (u + v) * PlaneEnd, u * PlaneStart + v * PlaneEnd);
                for (int j = 0; j < sides; ++j)
                {
                    var a = Circle(j * 2 * Mathf.PI / sides);
                    var b = Circle((j + 1) * 2 * Mathf.PI / sides);
                    var neck = axis * (Length - .025f);
                    Quad(Handle.X + i, -neck + a * .0025f, -neck + b * .0025f, neck + b * .0025f, neck + a * .0025f);
                    Quad(Handle.X + i, neck + a * .01f, neck + b * .01f, axis * Length, axis * Length);
                    Quad(Handle.X + i, -neck + b * .01f, -neck + a * .01f, -axis * Length, -axis * Length);
                    for (int k = 0; k < segments; ++k)
                    {
                        Vector3 Rim(int s, int t)
                        {
                            float phi = t * 2 * Mathf.PI / sides;
                            return Circle(s * 2 * Mathf.PI / segments) * (Ring + .002f * Mathf.Cos(phi))
                                + axis * (.002f * Mathf.Sin(phi));
                        }
                        Quad(Handle.RotateX + i, Rim(k, j), Rim(k + 1, j), Rim(k + 1, j + 1), Rim(k, j + 1));
                    }
                }
            }
            Vector3 Sphere(int s, int t)
            {
                float yaw = s * 2 * Mathf.PI / sides, pitch = (t / (float)sides - .5f) * Mathf.PI;
                return .014f * new Vector3(Mathf.Cos(yaw) * Mathf.Cos(pitch), Mathf.Sin(pitch),
                    Mathf.Sin(yaw) * Mathf.Cos(pitch));
            }
            for (int j = 0; j < sides; ++j)
                for (int k = 0; k < sides; ++k)
                    Quad(Handle.Centre, Sphere(j,k), Sphere(j+1,k), Sphere(j+1,k+1), Sphere(j,k+1));
            mesh.SetVertices(vertices);
            mesh.SetTriangles(indices, 0);
            vertices.Clear();
            indices.Clear();
            highlight = (Handle)(-1);
        }

        internal void Draw(Camera camera, Pose frame, Handle hovered)
        {
            if (mesh == null) Build();
            var focus = Active == Handle.None ? hovered : Active;
            if (focus != highlight)
            {
                highlight = focus;
                colours.Clear();
                foreach (Handle part in parts)
                {
                    Color32 colour = part == focus ? new Color32(255, 208, 58, 255) :
                        part == Handle.Centre ? new Color32(255, 255, 255, 255) : Colours[Axis(part)];
                    // Closed handles blend twice (front and back). Plane pads have one surface.
                    if (part != focus)
                        colour.a = part >= Handle.YZ && part <= Handle.XY ? (byte)96 : (byte)56;
                    for (int i = 0; i < 4; i++) colours.Add(colour);
                }
                mesh.SetColors(colours);
            }
            var parameters = new RenderParams(material) { camera = camera, receiveShadows = false, shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off };
            Graphics.RenderMesh(parameters, mesh, 0, Matrix4x4.TRS(frame.position, frame.rotation, Vector3.one));
        }

        public void Dispose()
        {
            if (mesh != null) UnityEngine.Object.Destroy(mesh);
            if (material != null) UnityEngine.Object.Destroy(material);
        }
    }
}
