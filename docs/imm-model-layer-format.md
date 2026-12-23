# IMM optional model bindings v1

Models are ordinary empty `Immersiv.Group` descriptors in `Sequence`, with
asset ID UINT32_MAX. The group carries name, pivot, transform, opacity and keys.
Readers that skip unknown top-level chunks see these groups without geometry.
Neither cameras nor models change the base file version. Writers omit an empty
extension. A player that cannot skip unknown chunks needs a base-only export.

## Wire format

After `Sequence` and before `Restable`, write the eight ASCII bytes
`Models  ` (two trailing spaces), uint64 payload length, and the following
little-endian payload. Bounds include all records. The chunk appears at most
once. Unknown versions are skipped on playback. A hierarchy rewrite must
refuse unknown versions because it cannot safely remap their references.

| Field | Type | Values |
| --- | --- | --- |
| Version | uint32 | 1 |
| Count | uint32 | 1 through 65536 |
| Records | Count × 16 bytes | Four uint32 values per model |

Each record contains the group preorder index (root is zero and forbidden),
resource table index, shading (0 unlit or 1 smooth) and wireframe (0 or 1).
Both indices increase strictly. The group must have no children, camera or
base asset. Its resource must belong to that group in the table, with no
other layer referencing it. Standard absolute offsets include all chunks.
A reader attaches the model before loading resources. Never store a raw
source file or rely on an external path for playback.

The asset contains a uint64 byte length followed by the existing `piMesh`
version-0 serialized payload. Native playback draws solid, unlit models.
The editor can [opt in to layer styles](playback-compatibility.md) per
document. Wireframe renders polygon edges. Smooth uses area-weighted
vertex normals and a fixed light in model space for float position and
colour attributes. Shading changes only the upload buffer.

The importer validates the payload before invoking the allocating mesh reader:

1. The payload is nonempty and no larger than 256 MiB, with no trailing bytes.
2. Bounds contain finite values.
3. There are one to eight vertex streams with matching nonzero vertex counts,
   zero divisors, and nonzero strides divisible by four.
4. Each stream has one to eight attributes. Attribute types must be defined by
   `piMesh`, component counts must be one to four, normalization must be Boolean,
   and each attribute must fit within its stride.
5. There are one to 48 index arrays of triangles or quads, with 32-bit indices.
   Every referenced vertex must exist.
6. Every count and byte range must fit within the serialized payload.

Imported model layers own their decoded mesh. `LayerModel::Deinit` releases it
and resets the mesh so repeated cleanup is safe. Exporter model assignment
copies every stream, index array and the bounds through the mesh representation;
it does not use the generic single-stream `piMesh::Clone` implementation.

Older files from this fork with inline `Quill.Model` metadata v1 remain
readable. The earlier metadata version 0 implementation had no mesh import/export support.
It is not accepted as a populated model document by the version-1 implementation.
