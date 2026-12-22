#pragma once

#include <algorithm>
#include "libImmCore/src/libBasics/piStr.h"
#include "libImmExporter/src/toImmersive/toImmersiveLayer.h"
#include <cstring>
#include "libImmExporter/src/toImmersive/toImmersiveUtils.h"
#include "libImmCore/src/libBasics/piStreamArrayO.h"
#include "libImmExporter/src/toImmersive/toImmersiveLayerPaint.h"

// Encode a snapshot without referring back to the live document. The existing
// file is the authority for the hierarchy, timelines, media and untouched ink.
namespace ImmPaintSave
{
    using Snapshot = ImmPlayer::Document::PaintSave;
    using Bytes = std::vector<uint8_t>;

    template<class T> T read(const Bytes &bytes, size_t pos)
    {
        T value;
        std::memcpy(&value, bytes.data() + pos, sizeof(T));
        return value;
    }

    template<class T> void put(Bytes &bytes, size_t pos, T value)
    {
        std::memcpy(bytes.data() + pos, &value, sizeof(T));
    }

    inline bool encodeDrawing(const Snapshot::Drawing &source, Bytes &out)
    {
        if (source.strokes.empty())
        {
            out.resize(out.size() + 4, 0);
            return true;
        }
        struct Scratch
        {
            ImmExporter::LayerPaint paint;
            ImmCore::piTArray<uint8_t> data;
            Scratch() { paint.Init(); }
            ~Scratch() { paint.Deinit(); if (data.IsInitialized()) data.End(); }
        } scratch;
        auto *drawing = scratch.paint.CreateDrawing();
        if (!drawing || !drawing->Init(static_cast<uint32_t>(source.strokes.size()), false)) return false;
        for (uint32_t i = 0; i < source.strokes.size(); ++i)
        {
            const auto &stroke = source.strokes[i];
            auto *element = drawing->GetElement(i);
            if (!element->Init(static_cast<uint32_t>(stroke.mPoints.size()),
                static_cast<ImmExporter::Element::BrushSectionType>(stroke.mBrush),
                static_cast<ImmExporter::Element::VisibilityType>(stroke.mVisibility))) return false;
            for (uint32_t j = 0; j < stroke.mPoints.size(); ++j)
            {
                auto *dst = element->GetPoint(j);
                const auto &p = stroke.mPoints[j];
                dst->mPos = p.mPos;
                dst->mNor = p.mNor;
                dst->mDir = p.mDir;
                dst->mCol = p.mCol;
                dst->mTra = p.mAlpha;
                dst->mWid = p.mWidth;
                dst->mLen = p.mLength;
                dst->mTim = p.mTime;
            }
            element->ComputeBoundingBox();
        }
        drawing->ComputeBoundingBox();
        if (!(drawing->FindBiggestStroke() > 0) || !scratch.data.Init(1024, false)) return false;
        // No frames in this scratch layer, so ExportAsset emits just one drawing.
        ImmCore::piOStreamArray stream(&scratch.data);
        if (!ImmExporter::tiLayerPaint::ExportAsset(&stream, &scratch.paint) || stream.Tell() < 4) return false;
        auto *begin = scratch.data.GetAddress(0);
        out.insert(out.end(), begin, begin + stream.Tell());
        return true;
    }

    struct Resource
    {
        size_t entry;
        uint64_t offset, size;
        const Snapshot::Layer *paint = nullptr;
    };

    inline bool encodeTrack(const Snapshot::Track &track, Bytes &out)
    {
        using Property = ImmImporter::Layer::AnimProperty;
        struct Storage
        {
            ImmCore::piTArray<uint8_t> data;
            ~Storage() { if (data.IsInitialized()) data.End(); }
        } storage;
        if (!storage.data.Init(256, false)) return false;
        ImmCore::piOStreamArray stream(&storage.data);
        stream.WriteUInt16(static_cast<uint16_t>(track.property));
        stream.WriteUInt64(track.keys.size());
        for (const auto &key : track.keys)
        {
            stream.WriteUInt64(ImmCore::piTick::CastInt(key.mTime));
            stream.WriteUInt8(static_cast<uint8_t>(key.mInterpolation));
            const auto &v = key.mValue;
            switch (track.property)
            {
            case Property::Loop:
            case Property::Visibility: stream.WriteUInt8(v.mBool ? 1 : 0); break;
            case Property::Opacity: stream.WriteFloat(v.mFloat); break;
            case Property::Action:
            case Property::Offset: stream.WriteUInt32(v.mInt); break;
            case Property::DrawInTime: stream.WriteDoublearray(&v.mDouble, 1); break;
            case Property::Transform: ImmExporter::iWriteTrans3d(&stream, v.mTransform); break;
            default: return false;
            }
        }
        auto *begin = storage.data.GetAddress(0);
        out.insert(out.end(), begin, begin + stream.Tell());
        return true;
    }

    // Patch lengths in source coordinates before inserting variable-size key data.
    // Only the appended resource table needs to use the new coordinates.
    inline int writePrefix(Snapshot &snapshot, Bytes &out, size_t sequence, size_t sequenceEnd, size_t resource)
    {
        auto &src = snapshot.source;
        auto &tracks = snapshot.tracks;
        std::sort(tracks.begin(), tracks.end(), [](const Snapshot::Track &a, const Snapshot::Track &b) {
            return a.start < b.start;
        });
        Bytes replacements;
        std::vector<size_t> ends;
        uint64_t cursor = sequence;
        for (const auto &track : tracks)
        {
            if (track.start < cursor || track.end > sequenceEnd || track.timeline < sequence ||
                track.timeline + 20 > track.start || track.end - track.start < 10 ||
                read<uint16_t>(src, track.start) != static_cast<uint16_t>(track.property))
                return IMM_AUTHORING_VALIDATION_FAILED;
            if (read<uint32_t>(src, track.timeline + 16) != 2) return IMM_AUTHORING_UNSUPPORTED;
            const uint64_t start = replacements.size();
            if (!encodeTrack(track, replacements)) return IMM_AUTHORING_UNSUPPORTED;
            ends.push_back(replacements.size());
            const auto update = [&](uint64_t header) {
                if (header > track.start - 16) return false;
                const auto length = read<uint64_t>(src, header + 8);
                if (length < track.end - track.start) return false;
                put(src, header + 8, length - (track.end - track.start) + (replacements.size() - start));
                return true;
            };
            if (!update(sequence - 16) || !update(track.timeline)) return IMM_AUTHORING_VALIDATION_FAILED;
            for (auto header : track.descriptors)
                if (header < sequence || !update(header)) return IMM_AUTHORING_VALIDATION_FAILED;
            cursor = track.end;
        }
        cursor = 0;
        size_t previous = 0;
        for (size_t i = 0; i < tracks.size(); ++i)
        {
            out.insert(out.end(), src.begin() + cursor, src.begin() + tracks[i].start);
            out.insert(out.end(), replacements.begin() + previous, replacements.begin() + ends[i]);
            cursor = tracks[i].end;
            previous = ends[i];
        }
        out.insert(out.end(), src.begin() + cursor, src.begin() + resource);
        return IMM_AUTHORING_OK;
    }

    inline int encodePaint(const Snapshot::Layer &paint, const Bytes &src, Bytes &out)
    {
        if (paint.offset > src.size() || paint.size > src.size() - paint.offset)
            return IMM_AUTHORING_VALIDATION_FAILED;
        const auto cursor = paint.offset + paint.size;
        // Some producers leave extra bytes after the final drawing. Retain the
        // complete resource when the mapping and all drawing identities match.
        const auto frameBytes = paint.frames.size() * sizeof(uint32_t);
        if (paint.header && paint.header <= src.size() && src.size() - paint.header >= 20 &&
            read<uint32_t>(src, paint.header + 12) == paint.drawings.size() &&
            read<uint32_t>(src, paint.header + 16) == paint.frames.size() && frameBytes <= paint.size &&
            (!frameBytes || !std::memcmp(src.data() + paint.offset, paint.frames.data(), frameBytes)))
        {
            auto next = paint.offset + frameBytes;
            bool unchanged = true;
            for (const auto &drawing : paint.drawings)
            {
                if (!drawing.size || drawing.offset != next || drawing.size > cursor - next)
                {
                    unchanged = false;
                    break;
                }
                next += drawing.size;
            }
            if (unchanged)
            {
                out.insert(out.end(), src.begin() + paint.offset, src.begin() + cursor);
                return IMM_AUTHORING_OK;
            }
        }
        for (auto frame : paint.frames)
        {
            if (frame >= paint.drawings.size()) return IMM_AUTHORING_VALIDATION_FAILED;
            out.resize(out.size() + 4);
            put(out, out.size() - 4, frame);
        }
        for (const auto &drawing : paint.drawings)
        {
            if (drawing.size)
            {
                if (drawing.offset < paint.offset || drawing.offset > cursor || drawing.size > cursor - drawing.offset)
                    return IMM_AUTHORING_VALIDATION_FAILED;
                out.insert(out.end(), src.begin() + drawing.offset, src.begin() + drawing.offset + drawing.size);
            }
            else if (!encodeDrawing(drawing, out)) return IMM_AUTHORING_VALIDATION_FAILED;
        }
        return IMM_AUTHORING_OK;
    }

    #include "scene_save.inl"

    inline int encode(Snapshot &snapshot, Bytes &out)
    {
        auto &src = snapshot.source;
        if (src.empty() && !snapshot.nodes.empty())
            return writeScene(snapshot, {}, 0, 0, 0, 0, 0, 0, out);
        size_t sequence = 0, sequenceEnd = 0, table = 0, tableEnd = 0, resource = 0, end = 0;
        for (size_t pos = 0; pos < src.size();)
        {
            if (src.size() - pos < 16) return IMM_AUTHORING_VALIDATION_FAILED;
            const auto size = read<uint64_t>(src, pos + 8);
            if (size > src.size() - pos - 16) return IMM_AUTHORING_VALIDATION_FAILED;
            const size_t data = pos + 16;
            if (!std::memcmp(&src[pos], "Sequence", 8))
            {
                if (sequence) return IMM_AUTHORING_UNSUPPORTED;
                sequence = data;
                sequenceEnd = data + size;
            }
            if (!std::memcmp(&src[pos], "Restable", 8))
            {
                if (table) return IMM_AUTHORING_UNSUPPORTED;
                table = data;
                tableEnd = data + size;
            }
            if (!std::memcmp(&src[pos], "Resource", 8))
            {
                if (resource) return IMM_AUTHORING_UNSUPPORTED;
                resource = data;
                end = data + size;
            }
            pos = data + size;
        }
        if (!sequence || sequenceEnd > table || tableEnd > resource || tableEnd - table < 4)
            return IMM_AUTHORING_UNSUPPORTED;
        // Both the prefix and full scene writers copy these bytes from the private snapshot.
        if (snapshot.backgroundEdited)
        {
            if (sequenceEnd - sequence < 16) return IMM_AUTHORING_VALIDATION_FAILED;
            const auto length = read<uint32_t>(src, sequence);
            if (length > sequenceEnd - sequence - 16) return IMM_AUTHORING_VALIDATION_FAILED;
            const size_t offset = sequence + 4 + length;
            put(src, offset, snapshot.background.x);
            put(src, offset + 4, snapshot.background.y);
            put(src, offset + 8, snapshot.background.z);
        }
        const uint32_t count = read<uint32_t>(src, table);
        if (4ull + 20ull * count != tableEnd - table) return IMM_AUTHORING_VALIDATION_FAILED;
        std::vector<Resource> assets;
        assets.reserve(count);
        for (uint32_t i = 0; i < count; ++i)
        {
            const size_t entry = table + 8 + 20ull * i;
            const auto offset = read<uint64_t>(src, entry);
            const auto size = read<uint64_t>(src, entry + 8);
            if (offset < resource || offset > end || size > end - offset) return IMM_AUTHORING_VALIDATION_FAILED;
            assets.push_back({entry, offset, size});
        }
        out.reserve(src.size());
        if (!snapshot.nodes.empty())
            return writeScene(snapshot, assets, sequence, sequenceEnd, table, tableEnd, resource, end, out);
        for (const auto &layer : snapshot.layers)
        {
            if (layer.asset >= count || layer.header < sequence || layer.header > sequenceEnd ||
                sequenceEnd - layer.header < 20) return IMM_AUTHORING_VALIDATION_FAILED;
            auto &asset = assets[layer.asset];
            if (asset.paint || asset.offset != layer.offset || asset.size != layer.size)
                return IMM_AUTHORING_UNSUPPORTED;
            asset.paint = &layer;
            put(src, layer.header + 8, layer.repeat);
            put(src, layer.header + 12, static_cast<uint32_t>(layer.drawings.size()));
            put(src, layer.header + 16, static_cast<uint32_t>(layer.frames.size()));
        }
        const int result = writePrefix(snapshot, out, sequence, sequenceEnd, resource);
        if (result) return result;
        const size_t newResource = out.size();
        // Table order need not match physical order. Keep padding and opaque resources.
        std::sort(assets.begin(), assets.end(), [](const Resource &a, const Resource &b) {
            return a.offset == b.offset ? a.size < b.size : a.offset < b.offset;
        });
        size_t cursor = resource;
        for (const auto &asset : assets)
        {
            if (asset.offset < cursor) return IMM_AUTHORING_UNSUPPORTED;
            out.insert(out.end(), src.begin() + cursor, src.begin() + asset.offset);
            const uint64_t start = out.size();
            cursor = static_cast<size_t>(asset.offset + asset.size);
            if (!asset.paint)
                out.insert(out.end(), src.begin() + asset.offset, src.begin() + cursor);
            else
            {
                const int status = encodePaint(*asset.paint, src, out);
                if (status) return status;
            }
            const auto entry = newResource - (resource - asset.entry);
            put(out, entry, start);
            put(out, entry + 8, out.size() - start);
        }
        out.insert(out.end(), src.begin() + cursor, src.begin() + end);
        put(out, newResource - 8, static_cast<uint64_t>(out.size() - newResource));
        out.insert(out.end(), src.begin() + end, src.end());
        return IMM_AUTHORING_OK;
    }
}
