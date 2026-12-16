# Imported Kaitai schemas

These four files are unmodified copies from
[kaitai_struct_formats at dec30633](https://github.com/kaitai-io/kaitai_struct_formats/tree/dec30633bf27276ce2135e1bf294a1eeb9c716a7/image).
Each declares CC0-1.0. The PNG schema also includes the W3C license for
documentation derived from the PNG specification. Retain that notice.

1. `png.ksy` imports `icc_4.ksy` and `exif.ksy`.
2. `jpeg.ksy` imports `exif.ksy`.

Keep this directory next to `imm.ksy`. Compile the parent schema with
Kaitai Struct 0.11 or later. The compiler resolves these imports locally.
