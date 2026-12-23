using System;
using System.Collections.Generic;
using ImmPlayer.Authoring;
using UnityEngine;
using UnityEngine.UIElements;
using Spatial = ImmPlayer.Authoring.ImmLiveDrawingEdits.SoundSpatial;
using N = ImmPlayer.ImmLiveEditNative;

namespace ImmPlayer
{
    public sealed partial class ImmLiveEditPanel
    {
        private sealed partial class TimelinePanel
        {
            private bool movingSound;

            private sealed class SoundEmitter : IDisposable
            {
                private readonly TimelinePanel panel;
                private readonly int layer;
                private readonly Action<Spatial> commit;
                private readonly Button spatialize, transform, falloff, modifier;
                private readonly VisualElement body, distances, angles, band, height;
                private readonly SoundGuide guide = new();
                private Spatial settings, saved;
                private Action refresh;
                internal bool Dragging { get; private set; }

                internal SoundEmitter(TimelinePanel panel, int layer, VisualElement row, Spatial initial, Action<Spatial> commit)
                {
                    this.panel = panel;
                    this.layer = layer;
                    this.commit = commit;
                    spatialize = panel.Control(row, "Spatialize", () =>
                    {
                        settings.Positional = !settings.Positional;
                        Apply();
                    });
                    body = new VisualElement();
                    panel.page.Add(body);
                    var modes = Element(body, "bar");
                    transform = panel.Control(modes, "Transform", () => SetMoving(!panel.movingSound));
                    falloff = panel.Control(modes, "", () =>
                    {
                        settings.Attenuation = (Spatial.Falloff)(((int)settings.Attenuation + 1) % 3);
                        if (settings.Far <= settings.Near)
                        {
                            settings.Near = 1;
                            settings.Far = 10;
                        }
                        Apply();
                    });
                    modifier = panel.Control(modes, "", () =>
                    {
                        settings.Modifier = (Spatial.Shape)(((int)settings.Modifier + 1) % 3);
                        if (settings.Modifier == Spatial.Shape.Cone)
                        {
                            settings.AngleX = 30 * Mathf.Deg2Rad;
                            settings.Band = 15 * Mathf.Deg2Rad;
                            settings.Outside = 0;
                        }
                        if (settings.Modifier == Spatial.Shape.Frustum)
                        {
                            settings.AngleX = Mathf.Min(settings.AngleX, 70 * Mathf.Deg2Rad);
                            settings.AngleY = settings.AngleX;
                            settings.Band = Mathf.Min(settings.Band, 89 * Mathf.Deg2Rad - settings.AngleX);
                        }
                        Apply();
                    });
                    distances = Element(body, "bar");
                    // A quadratic scale gives finer control close to the emitter.
                    Slider(distances, () => Mathf.Sqrt(settings.Near / DistanceRange),
                        t => settings.Near = Mathf.Clamp(t * t * DistanceRange, 0, Mathf.Max(0, settings.Far - .01f)),
                        () => $"Near   {settings.Near:0.00} m");
                    Slider(distances, () => Mathf.Sqrt(settings.Far / DistanceRange),
                        t => settings.Far = Mathf.Max(settings.Near + .01f, t * t * DistanceRange),
                        () => $"Far   {settings.Far:0.00} m");
                    angles = Element(body, "bar");
                    Slider(angles, () => settings.AngleX / AngleLimit,
                        t => settings.AngleX = Mathf.Min(t * AngleLimit, Mathf.Max(0, AngleLimit - settings.Band)),
                        () => $"{(IsFrustum ? "Width" : "Inner")}   {settings.AngleX * Mathf.Rad2Deg:0}°");
                    height = Slider(angles, () => settings.AngleY / AngleLimit,
                        t => settings.AngleY = Mathf.Min(t * AngleLimit, Mathf.Max(0, AngleLimit - settings.Band)),
                        () => $"Height   {settings.AngleY * Mathf.Rad2Deg:0}°");
                    band = Element(body, "bar");
                    Slider(band, () => settings.Band / AngleLimit,
                        t => settings.Band = Mathf.Min(t * AngleLimit, Mathf.Max(0, AngleLimit - Mathf.Max(settings.AngleX, settings.AngleY))),
                        () => $"Band   {settings.Band * Mathf.Rad2Deg:0}°");
                    Slider(band, () => settings.Outside, t => settings.Outside = t, () => $"Out   {settings.Outside:P0}");
                    Read(initial);
                }

                private float DistanceRange => Mathf.Max(100, saved.Far);
                private float AngleLimit => (IsFrustum ? 89 : 90) * Mathf.Deg2Rad;
                private bool IsFrustum => settings.Modifier == Spatial.Shape.Frustum;

                private VisualElement Slider(VisualElement row, Func<float> get, Action<float> set, Func<string> text)
                {
                    BrushSlider(row, value =>
                    {
                        Dragging = true;
                        set(value);
                        refresh();
                        guide.Invalidate();
                    }, out var fill, out var label, accept =>
                    {
                        if (!Dragging) return;
                        Dragging = false;
                        if (accept) Apply();
                        else Read(saved);
                    });
                    refresh += () =>
                    {
                        fill.style.width = Length.Percent(100 * Mathf.Clamp01(get()));
                        label.text = text();
                    };
                    return fill.parent;
                }

                private void Apply()
                {
                    if (!settings.Equals(saved)) commit(settings);
                }

                internal void Read(Spatial value)
                {
                    settings = saved = value;
                    if (!value.Positional && panel.movingSound) SetMoving(false);
                    spatialize.EnableInClassList("primary", value.Positional);
                    body.style.display = value.Positional ? DisplayStyle.Flex : DisplayStyle.None;
                    falloff.text = $"Attenuation   {value.Attenuation}";
                    modifier.text = $"Modifier   {value.Modifier}";
                    distances.style.display = value.Attenuation == Spatial.Falloff.None ? DisplayStyle.None : DisplayStyle.Flex;
                    angles.style.display = band.style.display = value.Modifier == Spatial.Shape.None ?
                        DisplayStyle.None : DisplayStyle.Flex;
                    height.style.display = IsFrustum ? DisplayStyle.Flex : DisplayStyle.None;
                    refresh();
                    guide.Invalidate();
                }

                private void SetMoving(bool active)
                {
                    panel.movingSound = active;
                    panel.SetTransformTarget(active ? layer : -1);
                    transform.EnableInClassList("primary", active);
                }

                internal void Update(bool editable)
                {
                    spatialize.SetEnabled(editable && !Dragging);
                    body.SetEnabled(editable);
                    falloff.SetEnabled(!Dragging);
                    modifier.SetEnabled(!Dragging);
                    transform.SetEnabled(!Dragging && panel.IsSpatial);
                if (!settings.Positional || !panel.IsSpatial || !panel.owner.visible || !panel.owner.showExtras) return;
                    if (panel.poseLayer == layer && panel.poseChanged)
                        guide.Draw(panel.owner.view, panel.worldToParent.inverse * panel.previewLocal, settings);
                    else
                    {
                        var pose = N.Pivot.Empty;
                        if (N.ImmAuthoring_LayerGetWorldTransform(panel.owner.Doc, layer, ref pose) == 0)
                            guide.Draw(panel.owner.view, panel.LayerPlacement(pose), settings);
                    }
                }

                public void Dispose()
                {
                    if (panel.movingSound) SetMoving(false);
                    guide.Dispose();
                }
            }

            private sealed class SoundGuide : IDisposable
            {
                private Mesh mesh;
                private Material material;
                private bool dirty = true;
                private readonly List<Vector3> vertices = new();
                private readonly List<Color32> colours = new();
                private readonly List<int> indices = new();

                internal void Invalidate() => dirty = true;

                internal void Draw(Camera camera, Matrix4x4 world, Spatial settings)
                {
                    if (mesh == null)
                    {
                        mesh = new Mesh { name = "Sound emitter" };
                        material = new Material(Resources.Load<Shader>("ImmStrokePreview"));
                        material.SetInt("_ZWrite", 0);
                    }
                    if (dirty) Build(settings);
                    Graphics.RenderMesh(new RenderParams(material) { camera = camera, receiveShadows = false,
                        shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off }, mesh, 0, world);
                }

                private void Build(Spatial s)
                {
                    vertices.Clear();
                    colours.Clear();
                    indices.Clear();
                    void Line(Vector3 a, Vector3 b, Color32 colour)
                    {
                        indices.Add(vertices.Count);
                        vertices.Add(a);
                        indices.Add(vertices.Count);
                        vertices.Add(b);
                        colours.Add(colour);
                        colours.Add(colour);
                    }
                    void Sphere(float radius, Color32 colour)
                    {
                        for (int i = 0; i < 3; ++i)
                        {
                            Vector3 u = i == 0 ? Vector3.right : Vector3.up;
                            Vector3 v = i == 2 ? Vector3.right : Vector3.forward;
                            var last = radius * u;
                            for (int j = 1; j <= 64; ++j)
                            {
                                float t = j * (2 * Mathf.PI / 64);
                                var point = radius * (Mathf.Cos(t) * u + Mathf.Sin(t) * v);
                                Line(last, point, colour);
                                last = point;
                            }
                        }
                    }
                    Sphere(.025f, new Color32(255, 255, 255, 210));
                    for (int pass = 0; pass < 2; ++pass)
                    {
                        var colour = pass == 0 ? new Color32(80, 255, 120, 200) : new Color32(255, 80, 60, 200);
                        if (s.Attenuation != Spatial.Falloff.None) Sphere(pass == 0 ? s.Near : s.Far, colour);
                        if (s.Modifier == Spatial.Shape.None) continue;
                        float x = s.AngleX + pass * s.Band, y = s.AngleY + pass * s.Band;
                        bool cone = s.Modifier == Spatial.Shape.Cone;
                        int count = cone ? 48 : 4;
                        var last = Vector3.zero;
                        for (int i = 0; i <= count; ++i)
                        {
                            float angle = i * (2 * Mathf.PI / count);
                            var direction = cone
                                ? new Vector3(Mathf.Sin(x) * Mathf.Cos(angle), Mathf.Sin(x) * Mathf.Sin(angle), -Mathf.Cos(x))
                                : new Vector3((i % 4 < 2 ? 1 : -1) * Mathf.Tan(x),
                                    (i % 4 == 1 || i % 4 == 2 ? 1 : -1) * Mathf.Tan(y), -1).normalized;
                            var point = .5f * direction;
                            if (i > 0) Line(last, point, colour);
                            if (i < count && i % (count / 4) == 0) Line(Vector3.zero, point, colour);
                            last = point;
                        }
                    }
                    mesh.Clear();
                    mesh.SetVertices(vertices);
                    mesh.SetColors(colours);
                    mesh.SetIndices(indices, MeshTopology.Lines, 0);
                    dirty = false;
                }

                public void Dispose()
                {
                    if (mesh != null) UnityEngine.Object.Destroy(mesh);
                    if (material != null) UnityEngine.Object.Destroy(material);
                }
            }
        }
    }
}
