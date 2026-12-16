meta:
  id: imm
  title: Immersive Media (IMM) 1.1
  file-extension: imm
  endian: le
  ks-version: '0.11'
  imports:
    - kaitai/png
    - kaitai/jpeg
doc: |
  Chunk sizes exclude the 16-byte header. No alignment padding.
  The scene tree references assets by zero-based index into Restable.
  Asset instances seek on the original stream, even inside nested groups.
seq:
  - id: signature
    contents: Immersiv
  - id: header_size
    type: u8
    valid: 4
  - id: version
    type: u4
    valid: 0x00010001
    doc: Major in the upper 16 bits, minor in the lower 16.
  - id: metadata
    type: chunk
    repeat: until
    repeat-until: _.tag == "Restable"
  - id: data_chunks
    type: chunk
    repeat: eos
instances:
  resources:
    value: metadata.last.table

types:
  chunk:
    seq:
      - id: tag
        type: str
        encoding: ASCII
        size: 8
      - id: length
        type: u8
      - id: table
        type: resource_table
        size: length
        if: tag == "Restable"
      - id: payload
        if: tag != "Restable"
        size: length
        doc: Resource and unrecognized chunks remain raw bytes.
        type:
          switch-on: tag
          cases:
            '"Category"': category
            '"CoordSys"': coordinate_system
            '"Performa"': performance
            '"Sequence"': scene

  category:
    seq:
      - id: kind
        type: u1
        doc: 0 still, 1 animated, 2 comic.
      - id: capabilities
        type: u1
        doc: Bit 0 allows grabbing, bit 1 indicates sound.
      - id: reserved
        type: u2

  coordinate_system:
    seq:
      - id: units
        type: u1
        doc: 0 for metres.
      - id: axes
        type: u1
        doc: 0 for X right and Y up.

  performance:
    seq:
      - id: max_memory
        type: u8
      - id: max_render_calls
        type: u8
      - id: max_triangles
        type: u8
      - id: max_sound_channels
        type: u8

  resource_table:
    seq:
      - id: num_entries
        type: u4
      - id: entries
        type: resource_entry
        repeat: expr
        repeat-expr: num_entries

  resource_entry:
    seq:
      - id: layer_id
        type: u4
        doc: ID of the owning layer, distinct from the table index.
      - id: offset
        type: u8
        doc: Absolute byte offset from the start of the file.
      - id: length
        type: u8

  scene:
    seq:
      - id: initial_spawn_area
        type: text
      - id: background_rgb
        type: f4
        repeat: expr
        repeat-expr: 3
      - id: root_layer
        type: layer_chunk

  text:
    seq:
      - id: len_value
        type: u4
      - id: value
        type: str
        encoding: UTF-8
        size: len_value

  transform:
    seq:
      - id: rotation
        type: quaternion
      - id: scale
        type: f8
      - id: translation
        type: vector
      - id: flip
        type: u1

  vector:
    seq:
      - id: x
        type: f8
      - id: y
        type: f8
      - id: z
        type: f8

  quaternion:
    seq:
      - id: x
        type: f8
      - id: y
        type: f8
      - id: z
        type: f8
      - id: w
        type: f8

  layer_chunk:
    seq:
      - id: signature
        contents: Layerdes
      - id: len_body
        type: u8
      - id: body
        type: layer
        size: len_body

  layer:
    seq:
      - id: version
        type: u4
        valid:
          max: 1
      - id: local_transform
        type: transform
      - id: pivot
        type: transform
        if: version >= 1
      - id: opacity
        type: f4
      - id: is_timeline
        type: u1
      - id: duration_ticks
        type: u8
      - id: max_repeat_count
        type: u4
      - id: name
        type: text
      - id: kind
        type: text
      - id: asset_id
        type: u4
        doc: Index into Restable, or 0xffffffff for no asset.
      - id: timeline_signature
        contents: Timeline
      - id: len_animation
        type: u8
      - id: animation
        type: timeline
        size: len_animation
      - id: details
        type:
          switch-on: kind.value
          cases:
            '"Immersiv.Group"': group
            '"Quill.Paint"': paint
            '"Quill.Model"': model
            '"Quill.Picture"': picture
            '"Quill.Sound"': sound
            '"Quill.Viewpoint"': spawn_area
            '"Quill.SpawnArea"': spawn_area
      - id: extension
        size-eos: true
        doc: Preserves unknown layer metadata.
    instances:
      entry:
        value: _root.resources.entries[asset_id]
        if: asset_id != 0xffffffff
      asset:
        io: _root._io
        pos: entry.offset
        size: entry.length
        if: asset_id != 0xffffffff and entry.length > 0
        type:
          switch-on: kind.value
          cases:
            '"Quill.Paint"': paint_asset(details.as<paint>.version, details.as<paint>.num_frames, details.as<paint>.num_drawings)
            '"Quill.Model"': model_asset
            '"Quill.Picture"': image_asset(-1)
            '"Quill.Sound"': sound_asset
            '"Quill.Viewpoint"': image_asset(details.as<spawn_area>.version)
            '"Quill.SpawnArea"': image_asset(details.as<spawn_area>.version)

  group:
    seq:
      - id: num_children
        type: u4
      - id: children
        type: layer_chunk
        repeat: expr
        repeat-expr: num_children

  timeline:
    seq:
      - id: version
        type: u4
        valid:
          max: 2
      - id: tracks
        type: track
        repeat: expr
        repeat-expr: 'version == 0 ? 7 : (version == 1 ? 9 : 10)'

  track:
    seq:
      - id: property_id
        type: u2
        enum: property
      - id: num_keys
        type: u8
      - id: keys
        type: keyframe
        repeat: expr
        repeat-expr: num_keys

  keyframe:
    seq:
      - id: time_ticks
        type: u8
      - id: interpolation
        type: u1
        enum: interpolation_mode
      - id: visibility_value
        type: u1
        if: _parent.property_id == property::visibility
      - id: opacity_value
        type: f4
        if: _parent.property_id == property::opacity
      - id: position_value
        type: vector
        if: _parent.property_id == property::position and _parent._parent.version < 2
      - id: rotation_value
        type: quaternion
        if: _parent.property_id == property::rotation and _parent._parent.version < 2
      - id: scale_value
        type: f8
        if: _parent.property_id == property::scale and _parent._parent.version < 2
      - id: draw_in_time_value
        type: f8
        if: _parent.property_id == property::draw_in_time
      - id: action_value
        type: u4
        if: _parent.property_id == property::action
      - id: loop_value
        type: u1
        if: _parent.property_id == property::loop
      - id: offset_value
        type: u4
        if: _parent.property_id == property::offset
      - id: transform_value
        type: transform
        if: _parent.property_id == property::transform

  paint:
    seq:
      - id: version
        type: u4
        valid: {max: 1}
      - id: fps_numerator
        type: u2
      - id: fps_denominator
        type: u2
        doc: Reserved in some readers.
      - id: max_repeat_count
        type: u4
      - id: num_drawings
        type: u4
      - id: num_frames
        type: u4

  paint_asset:
    params:
      - id: version
        type: u4
      - id: num_frames
        type: u4
      - id: num_drawings
        type: u4
    seq:
      - id: frame_indices
        type: u4
        repeat: expr
        repeat-expr: num_frames
      - id: drawings
        type: drawing
        repeat: expr
        repeat-expr: num_drawings

  drawing:
    seq:
      - id: num_strokes
        type: u4
      - id: data
        type: stroke_data(_parent.version)
        if: num_strokes > 0

  stroke_data:
    params:
      - id: version
        type: u4
    doc: |
      See imm-paint-codec.md for bit planes, predictors and point reconstruction.
      Stream parameters give channel count and packed bits per channel.
      Empty drawings omit this entire record.
    instances:
      position_bits:
        value: 'version == 1 ? 16 : 13'
      position_delta_bits:
        value: 'version == 1 ? 16 : 14'
    seq:
      - id: num_points
        type: u4
      - id: biggest_stroke
        type: f4
      - id: compression
        type: u4
        valid: 1
      - id: bit_widths_v0
        contents: [8, 4, 16, 8, 12, 10, 10, 10, 8, 15, 12, 10, 10, 10, 8, 15]
        if: version == 0
      - id: bit_widths_v1
        contents: [8, 4, 16, 8, 15, 10, 10, 10, 8, 15, 15, 10, 10, 10, 8, 15]
        if: version == 1
      - id: brush
        type: paint_stream(1, 8)
      - id: visibility
        type: paint_stream(1, 4)
      - id: point_counts
        type: paint_stream(1, 16)
      - id: box_corner
        type: corner_stream
      - id: position_dc
        type: paint_stream(3, position_bits)
      - id: normal_dc
        type: paint_stream(2, 11)
      - id: direction_dc
        type: paint_stream(2, 11)
      - id: color_dc
        type: paint_stream(3, 11)
      - id: alpha_dc
        type: paint_stream(1, 9)
      - id: width_dc
        type: paint_stream(1, 16)
      - id: position
        type: paint_stream(3, position_delta_bits)
      - id: normal
        type: paint_stream(2, 11)
      - id: direction
        type: paint_stream(2, 11)
      - id: color
        type: paint_stream(3, 11)
      - id: alpha
        type: paint_stream(1, 9)
      - id: width
        type: paint_stream(1, 16)

  corner_stream:
    seq:
      - id: len_data
        type: u4
      - id: data
        size: len_data
        process: zlib
        type: corners
        if: len_data > 0

  corners:
    seq:
      - id: xyz
        type: f4
        repeat: eos
        doc: Three consecutive coordinates per stroke, in stroke order.

  paint_stream:
    doc: |
      Inflated bytes contain little-endian bit planes with trailing zeros
      omitted. A zero length denotes an empty or all-zero stream.
    params:
      - id: channels
        type: u1
      - id: packed_bits
        type: u1
    seq:
      - id: len_data
        type: u4
      - id: data
        size: len_data
        process: zlib
        if: len_data > 0

  picture:
    seq:
      - id: version
        type: u4
        valid: 0
      - id: content_type
        type: u2
        enum: picture_kind
      - id: viewer_locked
        type: u1
      - id: reserved
        type: u1

  model:
    seq:
      - id: version
        type: u4
        valid: 1
      - id: shading
        type: u4
        doc: 0 unlit, 1 smooth.
      - id: wireframe
        type: u4

  model_asset:
    seq:
      - id: len_mesh
        type: u8
      - id: mesh
        size: len_mesh
        type: serialized_mesh

  serialized_mesh:
    doc: Polygon mesh subset accepted by the IMM model importer.
    seq:
      - id: version
        type: u4
        valid: 0
      - id: bounds
        type: f4
        repeat: expr
        repeat-expr: 6
      - id: num_streams
        type: u4
        valid: {min: 1, max: 8}
      - id: streams
        type: vertex_stream
        repeat: expr
        repeat-expr: num_streams
      - id: primitive_type
        type: u4
        valid: 0
        doc: Polygons.
      - id: index_depth
        type: u4
        valid: 1
        doc: 32-bit indices.
      - id: num_index_arrays
        type: u4
        valid: {min: 1, max: 48}
      - id: index_arrays
        type: index_array
        repeat: expr
        repeat-expr: num_index_arrays

  vertex_stream:
    seq:
      - id: num_vertices
        type: u4
      - id: stride
        type: u4
        doc: Bytes per vertex.
      - id: divisor
        type: u4
        valid: 0
      - id: num_attributes
        type: u4
        valid: {min: 1, max: 8}
      - id: attributes
        type: vertex_attribute
        repeat: expr
        repeat-expr: num_attributes
      - id: vertices
        size: num_vertices * stride

  vertex_attribute:
    seq:
      - id: component_type
        type: u4
        enum: vertex_type
      - id: num_components
        type: u4
        valid: {min: 1, max: 4}
      - id: normalize
        type: u4
        valid: {max: 1}
      - id: byte_offset
        type: u4

  index_array:
    seq:
      - id: num_faces
        type: u4
      - id: faces
        type: face
        repeat: expr
        repeat-expr: num_faces

  face:
    seq:
      - id: num_corners
        type: u4
        valid: {min: 3, max: 4}
      - id: indices
        type: u4
        repeat: expr
        repeat-expr: 4
        doc: The fourth slot is unused for triangles.

  spawn_area:
    seq:
      - id: version
        type: u4
        valid: {max: 2}
      - id: settings
        type: spawn_settings
        if: version > 0

  spawn_settings:
    seq:
      - id: reserved
        size: 3
      - id: shape
        type: u1
        valid: {max: 1}
      - id: sphere
        type: f4
        if: shape == 0
        repeat: expr
        repeat-expr: 4
        doc: Centre XYZ and radius.
      - id: box
        type: f4
        if: shape == 1
        repeat: expr
        repeat-expr: 6
        doc: Min and max pairs in X, Y, Z order.
      - id: translation_flags
        type: u4
        doc: Bits 0, 1 and 2 allow translation along X, Y and Z.
      - id: has_screenshot
        type: u1
      - id: exported
        type: u1
      - id: floor_level
        type: u1

  image_asset:
    doc: |
      See imm-images.md for projection, face order and thumbnail color.
      A spawn area can carry a placeholder even if has_screenshot is zero.
    params:
      - id: thumbnail_version
        type: s4
        doc: -1 for a picture, otherwise the spawn area metadata version.
    seq:
      - id: format
        type: u4
        enum: asset_format
        if: thumbnail_version != 0
        valid:
          expr: thumbnail_version > 0 or _ == asset_format::png or _ == asset_format::jpg
      - id: blob_size
        type: u8
        if: has_image
        valid: _io.size - 4
        doc: Includes this eight-byte size field, excludes the format code.
      - id: image
        if: has_image
        size: blob_size - 8
        type:
          switch-on: format
          cases:
            'asset_format::png': png_payload
            'asset_format::jpg': jpeg
      - id: legacy_data
        size-eos: true
        if: not has_image
    instances:
      has_image:
        value: thumbnail_version != 0 and (format == asset_format::png or format == asset_format::jpg)
      swap_red_blue:
        value: thumbnail_version == 1 and has_image
        doc: Apply after decoding pixels, before displaying the thumbnail.

  png_payload:
    seq:
      - id: file
        type: png
      - id: trailing_bytes
        size-eos: true
        doc: Some IMM writers append a second IEND after the PNG datastream.

  sound:
    seq:
      - id: version
        type: u4
        valid: {max: 1}
      - id: kind
        type: u1
        enum: sound_kind
        if: version == 1
      - id: duration
        type: f4
      - id: volume
        type: f4
      - id: legacy_min_distance
        type: f4
        if: version == 0
      - id: legacy_max_distance
        type: f4
        if: version == 0
      - id: legacy_attenuation
        type: u1
        if: version == 0
      - id: looping
        type: u1
      - id: legacy_kind
        type: u1
        enum: sound_kind
        if: version == 0
      - id: playing
        type: u1
      - id: spatial
        type: sound_settings
        if: version == 1

  sound_settings:
    seq:
      - id: attenuation
        type: u1
      - id: min_distance
        type: f4
      - id: max_distance
        type: f4
      - id: modifier
        type: u1
        valid: {max: 2}
        doc: 0 none, 1 directional cone, 2 directional frustum.
      - id: inner_angle_x
        type: f4
        if: modifier != 0
      - id: inner_angle_y
        type: f4
        if: modifier == 2
      - id: angle_band
        type: f4
        if: modifier != 0
      - id: outer_attenuation
        type: f4
        if: modifier != 0

  sound_asset:
    seq:
      - id: format
        type: u4
        enum: asset_format
      - id: channels
        type: u4
        if: format == asset_format::opus
      - id: len_audio
        type: u8
      - id: audio
        size: len_audio

enums:
  property:
    0: visibility
    1: opacity
    2: position
    3: rotation
    4: scale
    5: draw_in_time
    6: action
    7: loop
    8: offset
    9: transform
  interpolation_mode:
    0: none
    1: linear
    2: smoothstep
    3: ease_in
    4: ease_out
    5: spline
    6: auto
  vertex_type:
    0: unsigned_byte
    1: float32
    2: int32
    3: float64
    4: int16
    5: float16
  picture_kind:
    0: flat
    1: equirect_mono
    2: equirect_stereo
    3: cubemap_cross
    4: cubemap_vertical_strip
  sound_kind:
    0: flat
    1: ambisonic
    2: positional
  asset_format:
    0: none
    1: png
    2: jpg
    3: wav
    4: ogg
    5: opus
