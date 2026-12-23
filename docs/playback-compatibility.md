# IMM playback compatibility

Opening an existing file with an updated runtime should preserve how that
host played it. Adding support for reading, editing or writing a field does
not by itself change the host's playback policy. Each host owns its defaults.

## Model display

These defaults concern [model layers](imm-model-layer-format.md). They have
no effect on the stroke wireframe inspection tool.

| Host or mode | How a model is drawn |
| --- | --- |
| Standalone native viewer | Solid, unlit |
| Native player, Unity and Godot plugins | Solid, unlit by default, including after attaching for editing |
| Unity Editor UI workspace, including timeline playback and nested sequences | Uses the layer's lighting and wireframe flags |
| Editor UI Story Preview, including a viewpoint preview | Solid, unlit like the native viewer. Returning to the workspace restores the layer styles |
| Other Unity hosts, including Open Brush | Native default unless the host explicitly enables editor display |
| Web Three.js renderer | Uses wireframe when provided by the model data. Its colour shader does not apply native Smooth lighting |

The web row describes rendering when the loader supplies a model. It makes
no guarantee that any particular loader or deployed Gallery bundle decodes it.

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
