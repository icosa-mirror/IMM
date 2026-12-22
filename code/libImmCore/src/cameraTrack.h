#pragma once

#include <algorithm>
#include <cmath>
#include <cstdint>
#include <cstring>
#include <unordered_map>
#include <unordered_set>
#include <utility>
#include <vector>

namespace ImmCore
{
    // Camera motion and names belong to regular animated groups. References are
    // runtime layer IDs in memory and preorder indices in the file.
    struct CameraTrack
    {
        static constexpr uint64_t Signature = 0x20736172656d6143ULL; // "Cameras "
        static constexpr uint32_t Version = 1;
        static constexpr uint32_t MaxCameras = 4096;
        static constexpr uint32_t MaxCuts = 1048576;
        static constexpr uint32_t NoCamera = UINT32_MAX;
        struct Lens
        {
            uint32_t layer;
            float verticalFovDegrees, aspect;
        };
        struct Cut
        {
            uint64_t tick;
            uint32_t layer;
        };

        uint32_t defaultLayer = NoCamera;
        std::vector<Lens> cameras;
        std::vector<Cut> cuts;

        const Lens* Find(uint32_t id) const
        {
            for (const auto &camera : cameras)
                if (camera.layer == id) return &camera;
            return nullptr;
        }

        const Lens* Evaluate(uint64_t rootTick) const
        {
            const auto next = std::upper_bound(cuts.begin(), cuts.end(), rootTick,
                [](uint64_t t, const Cut &cut) { return t < cut.tick; });
            return Find(next == cuts.begin() ? defaultLayer : (next - 1)->layer);
        }

        bool Valid() const
        {
            if (cameras.empty()) return cuts.empty() && defaultLayer == NoCamera;
            if (cameras.size() > MaxCameras || cuts.size() > MaxCuts) return false;
            std::unordered_set<uint32_t> ids;
            for (const auto &c : cameras)
                if (c.layer == NoCamera || !ids.insert(c.layer).second ||
                    !(c.verticalFovDegrees > 0 && c.verticalFovDegrees < 180) ||
                    !(c.aspect > 0) || !std::isfinite(c.aspect)) return false;
            if (!ids.count(defaultLayer)) return false;
            for (size_t i = 0; i < cuts.size(); ++i)
                if (!ids.count(cuts[i].layer) || cuts[i].tick > INT64_MAX ||
                    (i && cuts[i].tick <= cuts[i-1].tick)) return false;
            return true;
        }

        // Build the mapping only when a track is present. Removed groups are
        // excluded from a save snapshot without discarding their undo state.
        enum class Mapping { Validate, File, Live };
        template<class Layer>
        bool Remap(Layer *root, CameraTrack &out, Mapping mode) const
        {
            return Remap(root, out, mode, [](const Layer *) { return true; });
        }

        template<class Layer, class Include>
        bool Remap(Layer *root, CameraTrack &out, Mapping mode, Include include) const
        {
            if (!root || !Valid()) return false;
            out = {};
            if (cameras.empty()) return true;
            std::unordered_map<uint32_t, uint32_t> indices;
            for (const auto &c : cameras) indices.emplace(c.layer, NoCamera);
            std::vector<Layer*> pending{root};
            uint32_t index = 0;
            while (!pending.empty())
            {
                auto *node = pending.back();
                pending.pop_back();
                if (node->GetType() == Layer::Type::Group)
                {
                    auto it = indices.find(node->GetID());
                    if (it != indices.end()) it->second = mode == Mapping::Live ? node->GetID() : index;
                    for (uint32_t i = node->GetNumChildren(); i > 0; --i)
                        if (include(node->GetChild(i-1))) pending.push_back(node->GetChild(i-1));
                }
                ++index;
            }
            for (auto c : cameras)
            {
                c.layer = indices.at(c.layer);
                if (c.layer != NoCamera) out.cameras.push_back(c);
                else if (mode == Mapping::Validate) return false;
            }
            if (out.cameras.empty()) return true;
            out.defaultLayer = indices.at(defaultLayer);
            if (out.defaultLayer == NoCamera) out.defaultLayer = out.cameras.front().layer;
            for (auto cut : cuts)
            {
                cut.layer = indices.at(cut.layer);
                if (cut.layer != NoCamera) out.cuts.push_back(cut);
            }
            return true;
        }

        // Like Sequence, the wire representation uses little-endian scalars.
        bool AppendChunk(std::vector<uint8_t> &bytes) const
        {
            if (!Valid()) return false;
            if (cameras.empty()) return true;
            auto write = [&](const auto &v) {
                const auto *p = reinterpret_cast<const uint8_t*>(&v);
                bytes.insert(bytes.end(), p, p + sizeof(v));
            };
            write(uint64_t(Signature));
            write(uint64_t(16 + 12 * (cameras.size() + cuts.size())));
            write(uint32_t(Version));
            write(defaultLayer);
            write(uint32_t(cameras.size()));
            write(uint32_t(cuts.size()));
            for (const auto &c : cameras)
            {
                write(c.layer);
                write(c.verticalFovDegrees);
                write(c.aspect);
            }
            for (const auto &cut : cuts) { write(cut.tick); write(cut.layer); }
            return true;
        }

        template<class Stream>
        static bool ReadPayload(Stream &stream, uint64_t size, CameraTrack &out)
        {
            auto read = [&](auto &v) { return stream.Read(&v, sizeof(v)) == sizeof(v); };
            uint32_t version, count, cutCount;
            if (size < 4 || !read(version)) return false;
            if (version != Version) return true; // caller skips the remaining bytes
            CameraTrack track;
            if (size < 16 || !read(track.defaultLayer) || !read(count) || !read(cutCount) ||
                !count || count > MaxCameras || cutCount > MaxCuts ||
                size != 16ull + 12ull * (count + cutCount)) return false;
            track.cameras.resize(count);
            for (auto &c : track.cameras)
                if (!read(c.layer) || !read(c.verticalFovDegrees) || !read(c.aspect)) return false;
            track.cuts.resize(cutCount);
            for (auto &cut : track.cuts)
                if (!read(cut.tick) || !read(cut.layer)) return false;
            if (!track.Valid()) return false;
            out = std::move(track);
            return true;
        }
    };
}
