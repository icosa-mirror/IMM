using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;

namespace ImmPlayer
{
    public sealed partial class ImmLiveEditPanel
    {
        private sealed partial class TimelinePanel
        {
            // IMM stores the vertical FOV. A 24 mm picture height keeps the focal
            // length readout consistent when only the output aspect changes.
            private const double HalfGateHeightMm = 12;
            private static float VerticalFov(double focalMm) =>
                (float)(2 * Math.Atan(HalfGateHeightMm / focalMm) * 180 / Math.PI);

            private static string LensReadout(float degrees)
            {
                double mm = HalfGateHeightMm / Math.Tan(degrees * Math.PI / 360);
                return $"{mm:0.0} mm    {degrees:0.#}°";
            }

            // The inner edges meet the four optical rays. Varying the guide distance
            // keeps wide lenses within arm's reach. World-space UI uses 100 points/m.
            private static (float x, float y, float depth, float scale) CameraFrame(float fov, float aspect)
            {
                double halfHeight = Math.Tan(fov * Math.PI / 360);
                double halfWidth = halfHeight * aspect;
                double extent = Math.Max(halfWidth, halfHeight);
                double depth = Math.Min(0.4, 0.25 / extent);
                const float halfSize = 360;
                return ((float)(halfSize * halfWidth / extent), (float)(halfSize * halfHeight / extent),
                    (float)depth, (float)(100 * depth * extent / halfSize));
            }

            // A single surface per visible shot. The frame is a guide in the
            // scene, so it never registers as a pointer or grip target.
            private sealed class CameraGuide
            {
                internal UIDocument Document;
                internal VisualElement Frame;
                internal Label Lens;
                internal float Fov, Aspect, Depth, Scale;
            }

            private readonly List<CameraGuide> cameraGuides = new();
            private int visibleGuides;

            private CameraGuide CreateCameraGuide()
            {
                var document = CreateSurface("Camera frame", new Vector2(800, 800));
                var root = document.rootVisualElement;
                var frame = Element(root, "camera-guide");
                frame.pickingMode = PickingMode.Ignore;
                var label = new Label { pickingMode = PickingMode.Ignore };
                label.AddToClassList("camera-lens");
                root.Add(label);
                return new CameraGuide { Document = document, Frame = frame, Lens = label };
            }

            private void DrawCameraGuide(int index, ImmCameraLens lens, Matrix4x4 placement)
            {
                if (index == cameraGuides.Count) cameraGuides.Add(CreateCameraGuide());
                var guide = cameraGuides[index];
                if (index >= visibleGuides) guide.Document.rootVisualElement.style.display = DisplayStyle.Flex;
                if (guide.Fov != lens.VerticalFovDegrees || guide.Aspect != lens.Aspect)
                {
                    guide.Fov = lens.VerticalFovDegrees;
                    guide.Aspect = lens.Aspect;
                    guide.Lens.text = LensReadout(guide.Fov);
                    var (x, y, depth, scale) = CameraFrame(guide.Fov, guide.Aspect);
                    guide.Depth = depth;
                    guide.Scale = scale;
                    const float center = 400, border = 5;
                    guide.Frame.style.left = center - x - border;
                    guide.Frame.style.top = center - y - border;
                    guide.Frame.style.width = 2 * (x + border);
                    guide.Frame.style.height = 2 * (y + border);
                    guide.Lens.style.top = center - y - border - 30;
                }

                var forward = placement.MultiplyVector(Vector3.forward);
                var transform = guide.Document.transform;
                transform.SetPositionAndRotation(placement.MultiplyPoint3x4(Vector3.forward * guide.Depth),
                    Quaternion.LookRotation(forward, placement.MultiplyVector(Vector3.up)));
                transform.localScale = Vector3.one * (guide.Scale * forward.magnitude);
            }

            private void SetVisibleGuides(int count)
            {
                for (int i = count; i < visibleGuides; ++i)
                    cameraGuides[i].Document.rootVisualElement.style.display = DisplayStyle.None;
                visibleGuides = count;
            }
        }
    }
}
