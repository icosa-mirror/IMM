# Images in IMM 1.1

The [IMM schema](imm.ksy) uses the [PNG](kaitai/png.ksy) and
[JPEG](kaitai/jpeg.ksy) schemas for both picture layers and spawn
thumbnails. The imported schemas parse file structures. Use a PNG or
JPEG decoder to obtain pixels.

## Finding the encoded image

1. Read the layer's `asset_id` as a zero-based index into `Restable`.
   The sentinel 0xffffffff has no entry. A zero-length entry has no image.
   Otherwise seek to the entry's absolute offset and bound all reads to
   its length L. The same rules apply to `Quill.SpawnArea` and its older
   name `Quill.Viewpoint`.
2. For an image-bearing entry, read the following little-endian fields.
   The encoded file uses its own byte order from offset 12 onward.

| Relative offset | Type | Meaning |
|---:|---|---|
| 0 | uint32 | 1 PNG, 2 JPEG |
| 4 | uint64 | Blob size B, including the size field itself |
| 12 | B − 8 bytes | Encoded image and any bytes following its end marker |

3. Require B ≥ 8 and B + 4 = L. Extract exactly L − 12 bytes. Reading B
   bytes at offset 12 would overrun the entry by eight bytes. On write,
   for N encoded bytes store B = N + 8 and L = N + 12. Include any
   preserved trailing bytes in N.
4. In the generated parser, follow `layer.asset.image` only when an asset
   exists and `has_image` is true. For PNG, inspect `image.file.ihdr`
   and `image.file.chunks`. For JPEG, inspect `image.segments`. The
   imported JPEG schema exposes baseline SOF0 dimensions and keeps the
   rest of the file after the first scan header in `image_data`. Use a
   JPEG decoder for progressive scans and full pixel validation.

Every PNG in the checked-in examples has a second, 12-byte IEND chunk
(`00 00 00 00 49 45 4e 44 ae 42 60 82`). The PNG datastream ends at
the first IEND. The schema keeps the rest in `image.trailing_bytes`.
Preserve them for byte-identical extraction, omit them when writing a
standalone PNG. New encoders should write one IEND.

## Picture metadata and placement

After the common layer timeline, `Quill.Picture` stores uint32 version 0,
uint16 content type, uint8 viewer lock (1 enabled), then one reserved byte
(written as 0). Width and height come from the encoded image. Use decoded
rows in top-to-bottom order, with U increasing right and V increasing down.
The native player uses stored pixel orientation without applying an Exif
rotation. Decode JPEG with opaque alpha. Retain PNG alpha.

| Type | Mapping |
|---:|---|
| 0 | Flat rectangle in local XY at Z = 0. Half-width W/H and half-height 1. The top left maps to (0,0), bottom right to (1,1). |
| 1 | Mono equirectangular panorama using the whole image. |
| 2 | Stereo equirectangular panorama with the left eye above the right eye. |
| 3 | Mono cubemap from a four-column by three-row cross of square faces. |
| 4 | Mono cubemap from six square faces stacked vertically. |

For an ordinary picture use the evaluated layer-to-viewer transform.
For a viewer-locked picture the [player](../code/libImmPlayer/src/player.cpp)
uses the VR-to-head transform composed with the layer's local transform.
For locked types 1–4 it also zeros the resulting translation. Keep the
rotation. Flat pictures retain the translation.

For a unit direction (x,y,z) in panorama-local coordinates, compute

```text
u = 0.5 + atan2(x, -z) / (2π)
v = acos(clamp(y, -1, 1)) / π
```

The centre faces −Z and the north pole is +Y. For type 2 only, replace
v by (v + eye)/2, where 0 is left and 1 is right. Each eye spans the
full image width.

## Color and coverage in the native GLSL player

The [flat shader](../code/libImmPlayer/src/layerRenderers/layerRendererPicture/shader_pi2D_fs.glsl)
squares sampled RGB to match the legacy Quill color picker. The
[panorama shader](../code/libImmPlayer/src/layerRenderers/layerRendererPicture/shader_pip360Equirect_fs.glsl)
and [cube shader](../code/libImmPlayer/src/layerRenderers/layerRendererPicture/shader_pip360Cubemap_fs.glsl)
use a power of 2.2 for linear output and pass RGB through for gamma output.
They use sampled alpha multiplied by layer opacity for coverage. These
are playback operations. Preserve the original color values when extracting
or repacking an image.

## Cubemap orientation

Type 4 uses the following face slots directly in top-to-bottom order.
For type 3, take square tiles of side W/4, indexed from the top left.
Apply the listed flip **within each tile** to obtain the equivalent
type 4 face. Horizontal reverses columns. Vertical reverses rows.

| Slot | Face | Cross column | Cross row | Flip |
|---:|---|---:|---:|---|
| 0 | +X | 2 | 1 | Horizontal |
| 1 | −X | 0 | 1 | Horizontal |
| 2 | +Y | 1 | 0 | Vertical |
| 3 | −Y | 1 | 2 | Vertical |
| 4 | +Z | 3 | 1 | Horizontal |
| 5 | −Z | 1 | 1 | Horizontal |

Ignore unused cross tiles. Check the 4×3 or 1×6 tile dimensions before
copying faces. The [native picture renderer](../code/libImmPlayer/src/layerRenderers/layerRendererPicture/layerRendererPicture.cpp)
passes the resulting six faces to the cube texture in slot order.

## Spawn thumbnails

1. Version 0 has no thumbnail. For versions 1 and 2 a format code
   other than 1 or 2 indicates a legacy entry without a usable thumbnail.
   Do not read a size field in that case. This exception applies only to
   spawn areas. A picture requires a recognized image format.
2. A zero `has_screenshot` flag does not establish that an asset is absent.
   The [exporter](../code/libImmExporter/src/toImmersive/toImmersiveLayerSpawnArea.cpp)
   can write a black 512×512 placeholder. Use the table and format code to
   determine whether bytes are present.
3. After decoding a version 1 thumbnail, exchange red and blue once,
   preserving green and alpha. Version 2 and picture layers use the
   original channels. The schema exposes this [importer rule](../code/libImmImporter/src/fromImmersive/fromImmersiveLayerSpawnArea.cpp)
   as `swap_red_blue`. It does not modify the encoded payload.
