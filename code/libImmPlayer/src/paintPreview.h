#pragma once

#include "libImmCore/src/libCompression/basic/piQuantize.h"
#include "libImmCore/src/libCompression/basic/piTransforms.h"
#include "libImmImporter/src/document/layerPaint/drawingStatic.h"

namespace ImmPlayer
{
namespace PaintPreview
{
    using Stroke = ImmImporter::DrawingStatic::StrokeGeometry;

    inline ImmCore::bound3 bounds(const Stroke &stroke)
    {
        using namespace ImmCore;
        const auto &first = stroke.mPoints.front();
        bound3 box(first.mPos - vec3(first.mWidth), first.mPos + vec3(first.mWidth));
        for (const auto &point : stroke.mPoints)
        {
            box = include(box, point.mPos - vec3(point.mWidth));
            box = include(box, point.mPos + vec3(point.mWidth));
        }
        return box;
    }

    inline ImmCore::vec3 orientation(const ImmCore::vec3 &value)
    {
        using namespace ImmCore;
        const vec2 angles = piTransforms::piNormal::polar(clamp(value, -1.0f, 1.0f));
        return piTransforms::piNormal::ipolar(piQuantize::ibits10(piQuantize::bits10(angles)));
    }

    // Apply the v1 publication grid to a disposable drawing input. Element::Set
    // finishes width/opacity packing and derives length and time. The editable
    // points, including omitted directions and coincident points, stay intact.
    inline void project(const Stroke &source, float scale, Stroke &output)
    {
        using namespace ImmCore;
        const vec3 corner = getcorner(bounds(source), 0);
        output.mBrush = source.mBrush;
        output.mVisibility = source.mVisibility;
        output.mStrokeIndex = source.mStrokeIndex;
        output.mPoints.clear();
        output.mPoints.reserve(source.mPoints.size());
        ivec3 previous(-1, -1, -1);
        for (size_t i = 0; i < source.mPoints.size(); ++i)
        {
            const auto &src = source.mPoints[i];
            const ivec3 position = piQuantize::bits15(clamp((src.mPos - corner) / scale, 0.0f, 1.0f));
            // Match the encoder's cap exception. Preserve width/opacity
            // transitions even where the projected centreline is stationary.
            const bool keep = !i || i + 1 == source.mPoints.size() || position != previous ||
                src.mWidth != source.mPoints[i - 1].mWidth || src.mAlpha != source.mPoints[i - 1].mAlpha;
            previous = position;
            if (!keep) continue;
            output.mPoints.push_back(src);
            auto &point = output.mPoints.back();
            point.mPos = corner + scale * piQuantize::ibits15(position);
            point.mNor = orientation(src.mNor);
            point.mDir = source.mVisibility == ImmImporter::Element::VisibilityType::Always
                ? vec3(0.0f) : orientation(src.mDir);
            const vec3 colour = piQuantize::ibits10(piQuantize::bits10(sqrt(clamp(src.mCol, 0.0f, 1.0f))));
            point.mCol = colour * colour;
        }
    }
}
}
