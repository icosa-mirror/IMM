# IMM playback compatibility

Opening an existing file with an updated runtime should preserve how that
host played it. Adding support for reading, editing or writing a field does
not by itself change the host's playback policy. Each host owns its defaults.

## Model display

These defaults concern [model layers](imm-model-layer-format.md). They have
no effect on the stroke wireframe inspection tool.

| Host or mode | How a model is drawn |
| --- | --- |
| Standalone native viewer | Solid, unlit by default |
| Native player, Unity and Godot plugins | Solid, unlit by default, including after attaching for editing |
| Unity Editor UI workspace, including timeline playback and nested sequences | Uses the layer's lighting and wireframe flags |
| Editor UI Story Preview, including a viewpoint preview | Solid, unlit like the native viewer. Returning to the workspace restores the layer styles |
| Other Unity hosts, including Open Brush | Native default unless the host explicitly selects another mode |
| Web Three.js renderer | Uses wireframe when provided by the model data. Its colour shader does not apply native Smooth lighting |

The web row describes rendering when the loader supplies a model. It makes
no guarantee that any particular loader or deployed Gallery bundle decodes it.

### Native playback choices

Choose a mode **before loading**. Changing it requires a reload.

| Mode | Value | Result |
| --- | --- | --- |
| Solid | 0 | Default. Load models and draw solid, unlit geometry. |
| Disabled | 1 | Skip model mesh decoding and rendering. Model extension groups remain in the hierarchy. |
| Authored | 2 | Load models and apply each layer's saved lighting and wireframe flags. |

| Host | Setting |
| --- | --- |
| Standalone | Set `Models` under `Rendering` in the settings JSON to `"Solid"`, `"Disabled"` or `"Authored"`. |
| C++ | Set `LoadOptions::models` to the corresponding `ModelPlayback` enum value. |
| Unity | Set `ImmDocumentLoadOptions.Models` to an `ImmModelPlayback` value for file or memory loads. |
| Godot | Set `ImmViewerNode.model_playback` before loading. The native API is `ImmGodot_LoadFromFileWithModelPlayback`. |

For Unity editing, use the default load mode with `RetainStrokePoints`.
Non-default playback options require the matching native plugin. A disabled
load cannot attach for editing because a save would lose skipped geometry.
The diagnostic `IMM_RENDER_SKIP_MODEL` flag only suppresses drawing on
selected render paths. Use Disabled to skip loading.

### Cost when models are absent or disabled

1. The importer still reads the hierarchy and asset table. A memory load
   still needs the source buffer for the whole file, including any embedded
   bytes. Use a disk load to avoid supplying that buffer. Exclude models at
   export to reduce download size.
2. With no enabled model to display, the native player creates no model
   shader, texture, draw pool or GPU mesh. It checks renderer state before
   preparing a frame and drawing. No additional pass over the scene is needed.
3. First display creates the shared resources on the render thread. They can
   stay in use while a different open document has a model. After the last
   model slot is freed, the next render frame or synchronous unload releases
   them. Hiding a previously displayed model keeps its resources available.

### Saved data and session settings

1. The layer stores Smooth in bit 0 and Wireframe in bit 1 of the display
   flags. New OBJ imports in the editor start solid and unlit. Reimport keeps
   the existing settings. A deliberate layer edit can affect another reader
   that already supports those settings.
2. After attaching, a Unity host can call
   `ImmAuthoring_SetEditorModelDisplay(docId, 1)` to display these flags.
   Pass `0` for native playback. The switch affects only that document.
   Detaching clears it. It does not edit a layer, advance a revision,
   create an undo entry or change what is saved or exported.
3. Use a plugin with the setter export. The sample disables the model style
   controls if it cannot opt in. An older plugin retains its own rendering
   behaviour.

## Draw In on Android

The native **static paint** path stores a 28-byte point on the CPU. For
ordinary layers, the GPU uses the same 28-byte layout. This saves four
bytes per point in each buffer compared with the previous 32-byte layout.
For one million points that is about 3.8 MiB per buffer, excluding indices,
allocator overhead and any editing data.

1. When a layer has Draw In keys, the uploader expands each brush buffer
   to 32 bytes per point. It derives the timing float from the zero-based
   point index within each stroke using `0.5 × (index / pointCount)`.
   The temporary upload copy is released after buffer creation. Stroke
   picking uses the same timing even without retained source points.
2. Adding the first key or removing the last changes the shader layout.
   Each affected drawing refreshes its buffers on next display. Editing
   the reveal value or playing the animation keeps the layout in place.
   Colour-only edits preserve the current buffer layout.
3. Ordinary frame animation and animated brush exposures do not require
   Draw In. The desktop layout, pretessellated renderer, file format and
   public plugin APIs are unchanged. Rebuild the Android native libraries
   with their matching GLES source and generated Vulkan shader table.

## View fade on Android

1. Standalone playback, the web viewer and default plugin loads keep
   their existing behaviour. Android static paint normally ignores the
   recorded viewing direction. Desktop static paint already honours it.
2. For an attached document loaded with retained stroke points, call
   `ImmAuthoring_SetEditorViewFade(docId, 1)` to enable directional paint
   on Android. Pass 0 for standard playback. Detach clears the setting.
   The Unity editor enables it in the workspace and switches it off in
   Story Preview. The switch has no effect on saves or undo history.
3. The CPU geometry stays at 28 bytes per point. On the GPU only brush
   buffers containing directional strokes use the desktop 36-byte layout.
   It carries both direction and Draw In timing, including ordinary strokes
   sharing that buffer. Other brushes keep their 28- or 32-byte layouts.
   Direction comes from retained points. The shader scales opacity by
   the squared positive dot product of the drawn and current view rays.
4. A rebuilt Android plugin is required. Older plugins keep the compact
   display during painting and after release. Changing the display option
   does not change how a caller's `Eye` query filters strokes.

## Reviewing future changes

1. Identify the current default for each affected host, including its loader.
   Check the same existing file with the previous and updated implementations.
2. Distinguish changes to file contents from how each host interprets them.
   For optional data, describe what happens when it is absent, present or
   unsupported by an older reader.
3. Keep new editor behaviour scoped to the editor. Where the implementation
   lives in shared code, require an explicit opt-in and document its lifetime.
   Check two documents with different settings and entering and leaving
   Story Preview. Record any deliberate changes to player defaults separately.
