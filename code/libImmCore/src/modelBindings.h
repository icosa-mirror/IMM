#pragma once

#include <cstdint>
#include <vector>

namespace ImmCore
{
    // Ordinary empty groups in Sequence. Only readers of this optional chunk
    // attach mesh resources to them. Both indices refer to the serialized file.
    struct ModelBindings
    {
        static constexpr uint64_t Signature = 0x2020736c65646f4dULL; // "Models  "
        static constexpr uint32_t Version = 1;
        static constexpr uint32_t MaxModels = 65536;
        static constexpr uint64_t MaxMeshBytes = 256ull * 1024 * 1024;
        struct Binding { uint32_t layer, asset, shading, wireframe; };
        std::vector<Binding> entries;
        bool seen = false;

        bool Add(Binding b)
        {
            if (!b.layer || b.asset == UINT32_MAX || b.shading > 1 || b.wireframe > 1 ||
                entries.size() >= MaxModels || (!entries.empty() &&
                (b.layer <= entries.back().layer || b.asset <= entries.back().asset))) return false;
            entries.push_back(b);
            return true;
        }

        void AppendChunk(std::vector<uint8_t> &out) const
        {
            if (entries.empty()) return;
            auto write = [&](auto value) {
                const auto *p = reinterpret_cast<const uint8_t*>(&value);
                out.insert(out.end(), p, p + sizeof(value));
            };
            write(uint64_t(Signature));
            write(uint64_t(8 + 16 * entries.size()));
            write(uint32_t(Version));
            write(uint32_t(entries.size()));
            for (const auto &b : entries)
            {
                write(b.layer); write(b.asset); write(b.shading); write(b.wireframe);
            }
        }

        template<class Stream>
        bool ReadPayload(Stream &stream, uint64_t size, uint32_t layers)
        {
            auto read = [&](uint32_t &v) { return stream.Read(&v, sizeof(v)) == sizeof(v); };
            uint32_t version, count;
            if (seen || size < 4 || !read(version)) return false;
            seen = true;
            if (version != Version) return true; // Caller skips the chunk by length.
            if (size < 8 || !read(count) || !count || count > MaxModels ||
                count >= layers || size != 8ull + 16ull * count) return false;
            for (uint32_t i = 0; i < count; ++i)
            {
                Binding b;
                if (!read(b.layer) || !read(b.asset) || !read(b.shading) || !read(b.wireframe) ||
                    b.layer >= layers || !Add(b)) return false;
            }
            return true;
        }
    };
}
