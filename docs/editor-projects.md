# Editor projects and playback files

## Save a project

1. Open a Quill project folder or import an IMM file. The editor uses the
   native IMM runtime while editing. Save writes a Quill project directory
   containing Quill.json, Quill.qbin and State.json. New documents, imported
   IMM files and partially opened projects require a new destination.
2. Save as switches to the new project. Quick copy leaves the current project
   and its unsaved state alone. Copy the whole folder when sharing projects.
3. The editor stages files beside the destination before installing them.
   Replacing an existing project preserves unrelated files. A failed install
   attempts to restore the old files. A multi-file replacement is not atomic
   across a power failure.
4. Quill projects retain the original stroke values and stroke IDs for
   supported artwork. An imported IMM supplies the precision in that file.
   The editor requires native project API 3.
5. Opening a project restores its paint and transform targets, active tool,
   supported brush settings and palette from State.json.

## Import a project into the current scene

1. Pause playback, choose Open and select a Quill project. Choose **Import
   Project** to add its root as a group at the bottom of the layer tree.
   **Open** replaces the current scene.
2. Import keeps unsaved artwork, the current save destination, workspace and
   default viewpoint. New strokes get unique IDs. The incoming project's
   workspace, camera cuts and editor-only layer settings stay with the source.
3. The combined document loads alongside the current one. Cancelling or
   failing leaves the current scene open. A successful import starts a fresh
   undo history. Save to keep the result.

## Optional editor settings

1. `ImmEditor.cameras.v1` stores camera cuts and per-camera aspect ratios
   when a single project resolution cannot describe them.
2. `ImmEditor.layers.v1` stores Draw In Time and Loop keys, box viewpoint
   limits, cubemap layouts and sound frustum settings.

The standard Quill files contain the artwork and supported animation.
If the project manifest changes externally, the editor offers to open the
project without stale settings. Save the result in a new folder.

## Export IMM

Export IMM creates a new playback file without changing the active project
or clearing its unsaved state. [Cameras](imm-camera-track.md) and
[3D models](imm-model-layer-format.md) default on. Either can be excluded
independently. Excluding geometry removes the model resources. Static and
animated transforms stay on ordinary groups. Older readers that skip unknown
chunks see these groups with no mesh or camera behaviour. For a player that
rejects unknown chunks, turn both options off.

The model payload contains decoded mesh data. Source paths and OBJ text are
not part of the playback file. FBX import and material handling remain open.

## Regression checks

Run the QuillToImm test project with
`--project-precision <exporter-dll> <reader-dll> <output-folder>` to check
project creation, editing, repeated saves, partial imports and detection
of external changes.
