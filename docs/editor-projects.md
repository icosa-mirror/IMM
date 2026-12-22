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
4. The portable writer preserves supported layer hierarchy, transforms, keys,
   paint, pictures, sound and viewpoints. Stroke IDs are regenerated and
   geometry can be requantized. Arbitrary Quill projects cannot be round-tripped
   losslessly. Keep originals of external projects.

## Editor companion

The Quill writer does not yet encode mesh geometry, directed camera lenses
and cuts, and certain animation or audio properties. The portable hierarchy
uses groups for camera and model transforms. When these features require it,
the folder also contains ImmEditor.snapshot (the full native revision) and
ImmEditor.snapshot.v1 (SHA-256 digests of the manifest, drawing data and
snapshot). These files can substantially increase project size. Quill itself
only gets the portable content.

The editor reopens the exact revision only when all three digests match.
If a file changed externally, the browser offers to open the Quill content
without editor extras. Save then requires a new project folder. Removing
both companion files also leaves only portable content.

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

The Windows native authoring WARP test produces paint.imm and four
published fixtures, one per extension combination. Run the QuillToImm test
project with `--editor-projects <exporter-dll> <reader-dll> <warp-output-folder>`
to exercise project creation, replacement, independent conversion from Quill,
exact companion recovery and invalidation after an external edit.
