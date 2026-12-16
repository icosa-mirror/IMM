# IMM 1.1 paint codec

[imm.ksy](imm.ksy) defines the binary records and inflates the streams.
This document defines how to turn them into ordered, layer-local stroke
geometry. [imm_paint.py](imm_paint.py) implements the steps below using
the Python parser generated from that schema. The paint metadata version
is independent of the file, layer and timeline versions.

## Asset and drawing boundaries

1. Use the layer's `asset_id` as a zero-based index in `Restable`. Read
   the indicated absolute byte range. The first `num_frames` little-endian
   uint32 values are drawing indices. A drawing can be reused by many frames.
2. Read `num_drawings` consecutive drawings in storage order. Each starts
   with a uint32 stroke count S. If S is zero, the drawing ends here.
3. Otherwise read uint32 total point count P, float32 scale B
   (`biggest_stroke`), uint32 compression method 1, then 16 one-byte
   nominal widths. The expected bytes are decimal
   `8 4 16 8  Q 10 10 10 8 15  Q 10 10 10 8 15`.
   Q is 12 for paint v0 and 15 for v1.
4. Read the 16 streams below in order. Each has a uint32 byte count
   followed by exactly that many bytes. Each nonempty payload is an
   independent zlib-wrapped DEFLATE stream. A zero count has no zlib
   header. Its logical values are all zero, possibly with no rows.
   No alignment or dictionary carries between streams.

## Stream layout

Read the first three streams to determine all row counts. Let N[i] be
the number of points in stroke i. Each N[i] is positive and their sum
is P. D counts strokes whose visibility is **not** 1. T is the sum of
N[i] for those D strokes. DC means the first point of each eligible
stroke. The remaining point rows are concatenated in stroke order.

| # | Stream | Rows | Channels in order | Packed bits per channel v0 / v1 |
|---|---|---:|---|---:|
| 1 | brush | S | section | 8 |
| 2 | visibility | S | mode | 4 |
| 3 | point_counts | S | N | 16 |
| 4 | box_corner | S | X Y Z | 3 raw little-endian float32 values per row |
| 5 | position_dc | S | X Y Z | 13 / 16 |
| 6 | normal_dc | S | azimuth inclination | 11 |
| 7 | direction_dc | D | azimuth inclination | 11 |
| 8 | color_dc | S | R G B | 11 |
| 9 | alpha_dc | S | alpha | 9 |
| 10 | width_dc | S | width | 16 |
| 11 | position | P − S | X Y Z | 14 / 16 |
| 12 | normal | P − S | azimuth inclination | 11 |
| 13 | direction | T − D | azimuth inclination | 11 |
| 14 | color | P − S | R G B | 11 |
| 15 | alpha | P − S | alpha | 9 |
| 16 | width | P − S | width | 16 |

Brush sections are 0 point, 1 segment, 2 circle, 3 ellipse and 4 square.
Visibility 0 is directional fade (`FadePow2`), 1 is `Always`. For
`Always`, emit direction (0, 0, 0) and consume no direction rows.

## Unpacking bit planes

Stream 4 inflates to exactly 12 × S bytes. For all other streams use
the **packed** widths above. The header widths describe the underlying
quantization. Prediction errors often require more bits.

For R rows, C channels and W bits, initialize an R × C array of unsigned
integers to zero. The writer removes trailing zero bytes before zlib
compression. Treat missing high bits as zero. Reject more than
ceil(R × C × W / 8) inflated bytes or nonzero final padding bits.
Each plane covers every row of one channel. No padding separates planes.

```text
for b = 0 .. W-1
    for c = 0 .. C-1
        for r = 0 .. R-1
            k = (b*C + c)*R + r
            byte = inflated[k div 8] if present else 0
            value[r,c] |= ((byte >> (k mod 8)) & 1) << b
```

For example, the three brush values [2, 3, 4] pack to hex `1a 01`.
The first three streams are now complete. Apply prediction only to
streams 5 through 16.

## Integer reconstruction

1. Decode a signed residual u as `(u+1) div 2` for odd u and
   `−(u div 2)` for even u. Codes 0, 1, 2, 3, 4 mean 0, +1, −1, +2, −2.
   Use signed arithmetic independently for each channel.
2. Keep a separate history for each DC stream. Its first row is an
   absolute unsigned value. Each later row adds its signed residual
   to the previous **DC** value, even for positions with different
   box corners. A skipped direction leaves that history unchanged.
3. Begin each stroke with its reconstructed DC values at point 0.
   Start fresh histories for the remaining points. For point 1, predict
   the previous point. From point 2 onward, predict position as
   `2*q[j-1] - q[j-2]`. All other attributes keep predicting `q[j-1]`.
   Add the signed residual to the prediction. The final point of one
   stroke never seeds the next stroke.
4. Reset all histories at the next drawing. Validate the reconstructed
   ranges against the nominal widths. Do not wrap a prediction before
   adding the residual.

## Control points

Use the following conversions on reconstructed integers. All angles are
in radians. The native implementation uses single-precision floats.

| Attribute | Decoded value |
|---|---|
| Position | `box_corner[i] + B * q / (2^Q - 1)` componentwise |
| Normal and eligible direction | `a = π * (2*q.x/1023 - 1)`, `b = π * q.y/1023`, then `(sin(b)*sin(a), cos(b), sin(b)*cos(a))` |
| Linear RGB | `(q / 1023)^2` componentwise |
| Alpha | `q / 255` |
| Width | `1.7 * B * q / 32767` |

Join the points in their stored order within each stroke. Keep stroke
boundaries, section and visibility. The native reader derives cumulative
length from successive Euclidean distances starting at zero. Its synthetic
point time is `0.5 * j / N[i]` for zero-based j. Neither quantity is stored.
Layer transforms, timeline evaluation and brush tessellation happen after
decoding. A paint asset contains no triangle indices.

## Writing compatible streams

1. The native exporter bounds each stroke using positions expanded by
   the point widths in every axis. Store each lower corner and use the
   largest axis extent across these stroke boxes for B. For positive B,
   invert the position and width formulas above. For a degenerate box
   with B = 0, only the corner and zero width are representable.
2. For a unit vector use `(0.5 + atan2(x,z)/(2π), acos(y)/π)`.
   Take square roots of linear colors. Quantize normalized values in
   [0,1] with `floor(0.5 + value * (2^bits - 1))`. The native exporter
   can omit interior points with identical consecutive quantized
   positions. Counts describe the retained points.
3. Subtract the same predictions from the quantized values. Encode
   positive errors as `2*e - 1` and all others as `-2*e`. Leave each
   first DC row absolute. Check every code fits its packed width.
   In particular, a sharp reversal can exceed the 16 bits available to
   v1 position residuals. Do not silently truncate.
4. Pack in the loop order above, zero-pad the last byte, remove trailing
   zero bytes from bit planes only, and zlib-compress each nonempty
   buffer independently. Write the compressed lengths and data. Update
   asset lengths, absolute offsets and enclosing chunk sizes.

## Conformance vectors

For each version use S = 3, P = 9, B = 1 and the version-specific header
above. These are **inflated** bytes in hex. Empty means a zero byte count.
The fourth stream is given as float values. This exercises a direction
history that skips the middle stroke.

| Stream | Bytes or values |
|---|---|
| brush | `1a01` |
| visibility | `02` |
| point_counts | `3f` |
| box_corner | float32 LE values 0, 1, 2, 3, 4, 5, 6, 7, 8 |
| position_dc v0 | `05060c183060c0800103060c1820` |
| position_dc v1 | `05060c183060c0800103060c183060c00001` |
| normal_dc | `0000000000004002` |
| direction_dc | `2222222262` |
| color_dc | `4080000102040810204090` |
| alpha_dc | `5d9224` |
| width_dc | `408004` |
| position | `14000c` |
| normal | empty |
| direction | `030c` |
| color, alpha, width | each empty |

Expected integers before conversion, with M = 2^Q − 1, are as follows.

1. Brushes are [2, 3, 4], visibility [0, 1, 0], counts [3, 3, 3].
2. X values by stroke are [M, M−1, M−3], [0, 1, 2], [1, 2, 3].
   All Y and Z integers are zero.
3. Direction azimuths are [0, 1, 2], absent, [512, 511, 510].
   Direction inclination is 512. All normal pairs are (512, 512).
4. Every color is (0, 512, 1023). Alpha is constant per stroke at
   255, 254, 255 respectively. Every width is 100.

For a file-level example, the first point of
[paint-circle.imm](../exampleImmFiles/urp-content/paint-circle.imm)
has position approximately (−0.75000915, 0.00001524, −0.00000916),
linear RGB (0.80000172, 0.19956351, 0.10030873), alpha 1 and width
0.20000824. The drawing contains one four-point circle stroke.

## Running the reference decoder

With Kaitai Struct compiler 0.11 and Python 3.9 or later, run from the
repository root in a virtual environment. The compiler writes a generated
parser and its image modules alongside the decoder. Keep generated files out of version control.

```sh
python -m pip install kaitaistruct==0.11
kaitai-struct-compiler -t python --outdir docs docs/imm.ksy
python docs/imm_paint.py exampleImmFiles/sample1.imm
```

Expect 30 drawings, 1,171 strokes and 58,405 points. For programmatic
access, iterate `paint_layers(document)`, then `layer.asset.drawings`
and `decode_drawing(drawing)`. The decoder is for trusted examples.
For untrusted files enforce resource, recursion and inflation limits
before allocating from counts or decompressing streams.

Implementation references include the [paint importer](../code/libImmImporter/src/fromImmersive/fromImmersiveLayerPaint.cpp),
[paint exporter](../code/libImmExporter/src/toImmersive/toImmersiveLayerPaint.cpp),
[bit interlacer](../code/libImmCore/src/libCompression/basic/piBitInterlacer.cpp),
[predictors](../code/libImmCore/src/libCompression/basic/piPredictors.cpp)
and [point geometry](../code/libImmImporter/src/document/layerPaint/element.cpp).
