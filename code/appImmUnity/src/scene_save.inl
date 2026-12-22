// Included by paint_save.h inside ImmPaintSave. A structural edit changes the
// preorder IDs, descriptor lengths and resource offsets together.
using LayerType = ImmImporter::Layer::Type;
using Node = Snapshot::Node;

template<class T> void append(Bytes &out, T value)
{
    const size_t offset = out.size();
    out.resize(offset + sizeof(T));
    put(out, offset, value);
}

inline bool appendName(Bytes &out, const std::wstring &name)
{
    if (name.empty()) { append(out, 0u); return true; }
    std::unique_ptr<char, decltype(&free)> text(ImmCore::piws2str(name.c_str()), &free);
    if (!text) return false;
    const size_t length = strlen(text.get());
    if (length >= 1023) return false; // iReadString's fixed buffer
    append(out, static_cast<uint32_t>(length));
    out.insert(out.end(), text.get(), text.get() + length);
    return true;
}

inline void appendTransform(Bytes &out, const ImmCore::trans3d &value)
{
    const auto &q = value.mRotation;
    append(out, q.x); append(out, q.y); append(out, q.z); append(out, q.w);
    append(out, value.mScale);
    const auto &v = value.mTranslation;
    append(out, v.x); append(out, v.y); append(out, v.z);
    append(out, static_cast<uint8_t>(value.mFlip));
}

inline bool appendTimeline(Bytes &out, const Snapshot &snapshot, const Node &node, size_t &sourceData)
{
    const auto &src = snapshot.source;
    const auto begin = out.size();
    if (node.timeline)
    {
        if (node.timeline > src.size() || src.size() - node.timeline < 20) return false;
        const auto length = read<uint64_t>(src, node.timeline + 8);
        if (length > src.size() - node.timeline - 16) return false;
        sourceData = node.timeline + 16 + length;
        if (node.trackCount && read<uint32_t>(src, node.timeline + 16) != 2) return false;
        size_t cursor = node.timeline;
        for (uint32_t i = 0; i < node.trackCount; ++i)
        {
            const auto &track = snapshot.tracks[node.firstTrack + i];
            if (track.start < cursor || track.end > sourceData) return false;
            out.insert(out.end(), src.begin() + cursor, src.begin() + track.start);
            if (!encodeTrack(track, out)) return false;
            cursor = track.end;
        }
        out.insert(out.end(), src.begin() + cursor, src.begin() + sourceData);
    }
    else
    {
        append(out, uint64_t(0x656e696c656d6954)); // Timeline
        append(out, uint64_t(0));
        append(out, 2u);
        uint32_t next = node.firstTrack;
        for (uint16_t i = 0; i < static_cast<uint16_t>(ImmImporter::Layer::AnimProperty::MAX); ++i)
        {
            if (next < node.firstTrack + node.trackCount && static_cast<uint16_t>(snapshot.tracks[next].property) == i)
            {
                if (!encodeTrack(snapshot.tracks[next++], out)) return false;
            }
            else { append(out, i); append(out, uint64_t(0)); }
        }
    }
    put(out, begin + 8, static_cast<uint64_t>(out.size() - begin - 16));
    return true;
}

inline void appendSpawn(Bytes &out, const Node &node)
{
    const auto &v = node.volume;
    append(out, 2u);
    out.insert(out.end(), 3, 0);
    append(out, static_cast<uint8_t>(v.mType));
    if (v.mType == ImmImporter::LayerSpawnArea::Volume::Type::Sphere)
    {
        const auto &s = v.mShape.mSphere;
        append(out, s.x); append(out, s.y); append(out, s.z); append(out, s.w);
    }
    else
    {
        const auto &b = v.mShape.mBox;
        append(out, b.mMinX); append(out, b.mMaxX);
        append(out, b.mMinY); append(out, b.mMaxY);
        append(out, b.mMinZ); append(out, b.mMaxZ);
    }
    append(out, (v.mAllowTranslationX ? 1u : 0u) | (v.mAllowTranslationY ? 2u : 0u) |
        (v.mAllowTranslationZ ? 4u : 0u));
    append(out, static_cast<uint8_t>(node.screenshot));
    append(out, uint8_t(1));
    append(out, static_cast<uint8_t>(node.floor));
}

inline void appendChunkHeader(Bytes &out, const char (&tag)[9], uint64_t length)
{
    out.insert(out.end(), tag, tag + 8);
    append(out, length);
}

inline void appendProjectHeader(const Snapshot &snapshot, Bytes &out)
{
    appendChunkHeader(out, "Immersiv", 4);
    append(out, uint32_t(0x00010001));
    appendChunkHeader(out, "Category", 4);
    const bool sound = std::any_of(snapshot.nodes.begin(), snapshot.nodes.end(),
        [](const Node &node) { return node.type == LayerType::Sound; });
    append(out, uint8_t(1)); // Animated
    append(out, uint8_t(sound ? 2 : 0));
    append(out, uint16_t(0));
    appendChunkHeader(out, "CoordSys", 2);
    append(out, uint16_t(0));
    appendChunkHeader(out, "Performa", 32);
    out.insert(out.end(), 32, 0);
    appendChunkHeader(out, "Sequence", 0);
}

inline int writeScene(const Snapshot &snapshot, const std::vector<Resource> &assets,
    size_t sequence, size_t sequenceEnd, size_t table, size_t tableEnd, size_t resource, size_t end, Bytes &out)
{
    const auto &src = snapshot.source;
    if (src.empty())
    {
        appendProjectHeader(snapshot, out);
        sequence = out.size();
        if (!appendName(out, snapshot.initialSpawn)) return IMM_AUTHORING_VALIDATION_FAILED;
        append(out, snapshot.background.x);
        append(out, snapshot.background.y);
        append(out, snapshot.background.z);
    }
    else
    {
        if (sequenceEnd - sequence < 16) return IMM_AUTHORING_VALIDATION_FAILED;
        const auto spawnLength = read<uint32_t>(src, sequence);
        if (spawnLength > sequenceEnd - sequence - 16) return IMM_AUTHORING_VALIDATION_FAILED;
        out.insert(out.end(), src.begin(), src.begin() + sequence);
        if (!appendName(out, snapshot.initialSpawn)) return IMM_AUTHORING_VALIDATION_FAILED;
        const auto background = src.begin() + sequence + 4 + spawnLength;
        out.insert(out.end(), background, background + 12);
    }

    struct Group { size_t start; uint32_t remaining; };
    std::vector<Group> parents;
    std::vector<uint32_t> resources;
    ImmCore::ModelBindings models;
    const auto close = [&](size_t start) {
        put(out, start + 8, static_cast<uint64_t>(out.size() - start - 16));
    };
    for (uint32_t id = 0; id < snapshot.nodes.size(); ++id)
    {
        const auto &node = snapshot.nodes[id];
        if (id && parents.empty()) return IMM_AUTHORING_VALIDATION_FAILED;
        if (!parents.empty()) --parents.back().remaining;
        const auto start = out.size();
        append(out, uint64_t(0x736564726579614c)); // Layerdes
        append(out, uint64_t(0));
        append(out, 1u);
        appendTransform(out, node.transform);
        appendTransform(out, node.pivot);
        append(out, node.opacity);
        append(out, static_cast<uint8_t>(node.isTimeline));
        append(out, node.duration);
        append(out, node.repeat);
        if (!appendName(out, node.name)) return IMM_AUTHORING_VALIDATION_FAILED;
        size_t sourceEnd = 0;
        const bool model = node.type == LayerType::Model;
        if (node.descriptor)
        {
            if (node.descriptor > sequenceEnd || sequenceEnd - node.descriptor < 20)
                return IMM_AUTHORING_VALIDATION_FAILED;
            const auto length = read<uint64_t>(src, node.descriptor + 8);
            if (length > sequenceEnd - node.descriptor - 16) return IMM_AUTHORING_VALIDATION_FAILED;
            sourceEnd = node.descriptor + 16 + length;
            const auto version = read<uint32_t>(src, node.descriptor + 16);
            const auto name = node.descriptor + 20 + (version ? 130 : 65) + 17;
            if (name + 4 > sourceEnd || node.timeline > sourceEnd) return IMM_AUTHORING_VALIDATION_FAILED;
            const auto type = name + 4 + read<uint32_t>(src, name);
            if (type + 8 > node.timeline) return IMM_AUTHORING_VALIDATION_FAILED;
            if (!model) out.insert(out.end(), src.begin() + type, src.begin() + node.timeline - 4);
        }
        if (!node.descriptor || model)
        {
            using T = ImmExporter::Layer::Type;
            const auto type = node.type == LayerType::Group ? T::Group :
                node.type == LayerType::Paint ? T::Paint :
                node.type == LayerType::Picture ? T::Picture :
                model ? T::Group :
                node.type == LayerType::Sound ? T::Sound : T::SpawnArea;
            const char *name = ImmExporter::tiLayer::LayerTypeName(type);
            append(out, static_cast<uint32_t>(strlen(name)));
            out.insert(out.end(), name, name + strlen(name));
        }
        const bool hasAsset = node.asset != UINT32_MAX || node.paint != UINT32_MAX || !node.wav.empty() || node.image || !node.model.empty() ||
            (!node.descriptor && node.type == LayerType::SpawnArea);
        if (model && snapshot.includeModels && (!hasAsset || !models.Add({id, uint32_t(resources.size()), node.modelShading, node.modelWireframe})))
            return IMM_AUTHORING_VALIDATION_FAILED;
        append(out, hasAsset && !model ? static_cast<uint32_t>(resources.size()) : UINT32_MAX);
        if (hasAsset && (!model || snapshot.includeModels)) resources.push_back(id);
        size_t sourceData = 0;
        if (!appendTimeline(out, snapshot, node, sourceData) || sourceData > sourceEnd)
            return IMM_AUTHORING_UNSUPPORTED;
        if (node.type == LayerType::Group)
        {
            append(out, node.children);
            if (node.children) { parents.push_back({start, node.children}); continue; }
        }
        else if (node.paint != UINT32_MAX)
        {
            const auto &paint = snapshot.layers[node.paint];
            if (node.descriptor)
            {
                if (sourceEnd - sourceData < 20) return IMM_AUTHORING_VALIDATION_FAILED;
                out.insert(out.end(), src.begin() + sourceData, src.begin() + sourceData + 4);
            }
            else append(out, 1u);
            if (node.descriptor && read<uint16_t>(src, sourceData + 4) == node.fps)
                out.insert(out.end(), src.begin() + sourceData + 4, src.begin() + sourceData + 8);
            else { append(out, static_cast<uint16_t>(node.fps)); append(out, uint16_t(1)); }
            append(out, paint.repeat);
            append(out, static_cast<uint32_t>(paint.drawings.size()));
            append(out, static_cast<uint32_t>(paint.frames.size()));
        }
        else if (model) append(out, 0u); // Empty fallback group, including migrated inline models.
        else if (node.type == LayerType::Picture && node.pictureProjection >= 0)
        {
            append(out, 0u); // Picture descriptor version
            append(out, static_cast<uint16_t>(node.pictureProjection));
            append(out, static_cast<uint8_t>(node.viewerLocked));
            append(out, uint8_t(0)); // Reserved
        }
        else if (node.writeSpatial || (!node.wav.empty() && !node.descriptor))
        {
            const auto &s = node.spatial;
            append(out, 1u);
            append(out, static_cast<uint8_t>(s.type));
            append(out, node.soundDuration);
            append(out, node.soundGain);
            append(out, static_cast<uint8_t>(node.soundLoop));
            append(out, static_cast<uint8_t>(node.soundPlay));
            append(out, static_cast<uint8_t>(s.attenuation));
            append(out, s.nearDistance);
            append(out, s.farDistance);
            append(out, static_cast<uint8_t>(s.modifier));
            if (s.modifier)
            {
                append(out, s.angleX);
                if (s.modifier == 2) append(out, s.angleY);
                append(out, s.band);
                append(out, s.outside);
            }
        }
        else if (node.writeSpawn) appendSpawn(out, node);
        else
        {
            const size_t dest = out.size();
            out.insert(out.end(), src.begin() + sourceData, src.begin() + sourceEnd);
            if (node.type == LayerType::Sound && (node.writeMix || !node.wav.empty()))
            {
                // Preserve the source's spatial, attenuation and directional fields.
                const size_t size = sourceEnd - sourceData;
                if (size < 4) return IMM_AUTHORING_VALIDATION_FAILED;
                const auto version = read<uint32_t>(src, sourceData);
                if (version > 1 || size < (version ? 15u : 24u)) return IMM_AUTHORING_UNSUPPORTED;
                if (!node.wav.empty()) put(out, dest + (version ? 5 : 4), node.soundDuration);
                put(out, dest + (version ? 9 : 8), node.soundGain);
                out[dest + (version ? 13 : 21)] = static_cast<uint8_t>(node.soundLoop);
            }
        }
        close(start);
        while (!parents.empty() && parents.back().remaining == 0)
        {
            close(parents.back().start);
            parents.pop_back();
        }
    }
    if (!parents.empty()) return IMM_AUTHORING_VALIDATION_FAILED;
    put(out, sequence - 8, static_cast<uint64_t>(out.size() - sequence));
    // Rebuild camera and mesh references against the new preorder. Keep unrelated
    // extension chunks byte-for-byte, and never reinterpret a future version.
    if (!src.empty() && (table < 16 || sequenceEnd > table - 16)) return IMM_AUTHORING_VALIDATION_FAILED;
    for (size_t pos = sequenceEnd; !src.empty() && pos < table - 16;)
    {
        if (table - 16 - pos < 16) return IMM_AUTHORING_VALIDATION_FAILED;
        const auto length = read<uint64_t>(src, pos + 8);
        if (length > table - 16 - pos - 16) return IMM_AUTHORING_VALIDATION_FAILED;
        const size_t next = pos + 16 + length;
        if (read<uint64_t>(src, pos) == ImmCore::CameraTrack::Signature)
        {
            if (length < 4 || read<uint32_t>(src, pos + 16) != ImmCore::CameraTrack::Version)
                return IMM_AUTHORING_UNSUPPORTED;
        }
        else if (read<uint64_t>(src, pos) == ImmCore::ModelBindings::Signature)
        {
            if (length < 4 || read<uint32_t>(src, pos + 16) != ImmCore::ModelBindings::Version)
                return IMM_AUTHORING_UNSUPPORTED;
        }
        else out.insert(out.end(), src.begin() + pos, src.begin() + next);
        pos = next;
    }
    if (!snapshot.cameras.AppendChunk(out)) return IMM_AUTHORING_VALIDATION_FAILED;
    models.AppendChunk(out);
    appendChunkHeader(out, "Restable", uint64_t(4 + resources.size() * 20));
    append(out, static_cast<uint32_t>(resources.size()));
    size_t entry = out.size();
    out.resize(entry + resources.size() * 20);
    if (src.empty()) appendChunkHeader(out, "Resource", 0);
    else out.insert(out.end(), src.begin() + tableEnd, src.begin() + resource);
    const size_t data = out.size();
    for (auto id : resources)
    {
        const auto &node = snapshot.nodes[id];
        const size_t start = out.size();
        if (node.paint != UINT32_MAX)
        {
            const int status = encodePaint(snapshot.layers[node.paint], src, out);
            if (status) return status;
        }
        else if (!node.model.empty())
        {
            append(out, static_cast<uint64_t>(node.model.size()));
            out.insert(out.end(), node.model.begin(), node.model.end());
        }
        else if (node.image)
        {
            const auto &image = *node.image;
            append(out, static_cast<uint32_t>(image.front() == 0x89 ?
                ImmImporter::AssetFormat::PNG : ImmImporter::AssetFormat::JPG));
            append(out, static_cast<uint64_t>(image.size()));
            out.insert(out.end(), image.begin(), image.end());
        }
        else if (!node.wav.empty())
        {
            append(out, static_cast<uint32_t>(ImmImporter::AssetFormat::WAV));
            append(out, static_cast<uint64_t>(node.wav.size()));
            out.insert(out.end(), node.wav.begin(), node.wav.end());
        }
        else if (node.asset < assets.size())
        {
            const auto &a = assets[node.asset];
            out.insert(out.end(), src.begin() + a.offset, src.begin() + a.offset + a.size);
        }
        else if (node.type == LayerType::SpawnArea) append(out, UINT32_MAX);
        else return IMM_AUTHORING_VALIDATION_FAILED;
        put(out, entry, id);
        put(out, entry + 4, static_cast<uint64_t>(start));
        put(out, entry + 12, static_cast<uint64_t>(out.size() - start));
        entry += 20;
    }
    put(out, data - 8, static_cast<uint64_t>(out.size() - data));
    out.insert(out.end(), src.begin() + end, src.end());
    return IMM_AUTHORING_OK;
}
