# Full-precision Quill projects and matching IMM playback

**Status** — in progress. This checklist owns the work under the
[editor roadmap](IMM_RUNTIME_AUTHORING.md#full-precision-quill-project-editing).
Tick a task when its acceptance check passes. Record the evidence next to the
task and distinguish source review, automated checks and device measurements.

## Decisions and scope

1. Quill is the editable project format. Open, edit and save a standard
   project without passing its artwork through an IMM file, even in memory.
   Standard project data must still work if all editor companion files are absent.
2. Preserve the source precision of the 14 float32 values per Quill point.
   These are position, normal, tangent and RGB triples, opacity and brush width.
   Preserve stroke identity, brush and visibility semantics alongside the points.
   The target is fidelity of the authored values and behaviour. JSON ordering,
   binary offsets and the complete file byte sequence may change.
3. Draw the editor scene at IMM playback precision. A change to the derived
   display must never change the editable values. Do not add a second rendering
   mode, a new paint codec or a high-precision GPU vertex format.
4. Export IMM from the same committed source revision used for the display.
   Continue to support older players, optional camera and model data and
   existing IMM input. An existing IMM supplies only the detail it contains.
5. Keep playback-only documents on their current loading and rendering paths.
   Additional work belongs to authoring sessions, during load, edits and save.
   Preserve the independent offline converter and host-owned live paint API.

## What has to change

| Area | Current behaviour | Target |
|---|---|---|
| [Open](../code/ImmUnitySampleProject/Assets/Scripts/ImmLiveEditQuill.cs) | Loads standard Quill projects directly. | Retain original point values when creating editable documents. |
| [Editable strokes](../code/libImmImporter/src/document/layerPaint/drawingStatic.h) | Optional `mSources` stores floating-point points. On IMM load these have already been decoded from the file. | For Quill, populate the retained sources before any packing. Keep metadata keyed to stable source identities. |
| [Render preparation](../code/libImmImporter/src/document/layerPaint/element.cpp) | Live elements pack width and opacity. Other attributes can differ from the file codec. | Use the publication rules to derive display points from source points. |
| [Document edits](../code/libImmPlayer/src/document.cpp) | An incremental edit can reuse a previous packing scale. `CapturePaintSave` requires the original IMM bytes. | Keep incremental edits where valid and support a source-backed document with no original IMM buffer. |
| [Save](../code/ImmUnitySampleProject/Assets/Scripts/ImmProjectFiles.cs) | Writes the presented project to a staging folder. | Replace only project files and detect concurrent edits. |
| [Publish](../code/appImmUnity/src/paint_save.h) | Rewrites an existing IMM and calls the paint exporter. | Allow creation from a project with no source IMM. Keep the existing rewrite path for IMM inputs. |

### Data ownership

1. Use one authoritative set of editable points per drawing. Reuse
   `DrawingStatic::StrokeGeometry`, `Element::PointSource` and the existing
   floating-point `ImmAuthoringPoint` contract where they suffice. Share
   unchanged stroke records across revisions. Discard transient conversion
   buffers once the document owns the data.
2. Keep Quill-specific identity, authored properties and original resource
   references in the project layer. Map them to stable layer, drawing and
   stroke identities. Ordinals and frame indices can change. Define which
   component owns each field before adding a second representation.
3. Derive packed drawing geometry, render bounds and picking data from the
   source. Use visible geometry for hit testing and stable IDs to locate the
   source for edits. Never reconstruct source values from render vertices.
4. Capture a single presented revision for Save and Export. Retain immutable
   source references or copy the necessary values while protected. Do file I/O
   and encoding outside the player lock. Release on success, failure or cancellation.
   Keep loaded resources alive until the capture finishes.

## 1. Establish the baseline and a small reproducible project

1. [x] Trace a standard Quill project, a blank document, an imported IMM and
   a generated `ImmLivePaintTrack` through creation, edits and save. Record
   which paths retain points, own source bytes and require the original file.
   Include disk and memory loads and any autosave or recovery path.
   Source review found four paths.
   1. The VR editor reads the Quill project directly. Save and Quick Copy
      capture the current authored values from the editable document.
      No independent automatic project save path was found in the sample scripts.
   2. [New](../code/ImmUnitySampleProject/Assets/Scripts/ImmLiveEditPanel.cs)
      creates an empty editable document at the selected frame rate.
   3. The editable disk loader owns a copy in `mEditableFile`. For a
      memory load the Unity manager supplies an unmanaged buffer. Both enable
      retained sources only on request. Current native save needs the original
      bytes in addition to those sources.
   4. [ImmLivePaintTrack](../code/ImmUnitySampleProject/Packages/com.immersive-foundation.imm-unity/Runtime/Authoring/ImmLivePaintTrack.cs)
      owns its source through the host and loads compiled memory with
      `InitiallyHidden` and no retained native point collection.
2. [x] Create a small deterministic fixture with non-grid-aligned points,
   tiny and zero widths, colour gradients, fractional opacity, different
   normals and tangents, both visibility modes and consecutive points close
   enough to quantize together. Include a large stroke in the same drawing,
   a separate small drawing and two frames that share a drawing.
   [ProjectPrecisionChecks](../code/appImmStrokeReader/tests/QuillToImm/ProjectPrecisionChecks.cs)
   generates the project. On Windows the native converter and reader reproduced
   a peak width of 0.00011 m becoming zero alongside a 10 m stroke and
   0.00010895109 m in a separate drawing. This measures IMM conversion only.
3. [x] Record the original point fields, IDs, layer hierarchy and frame mapping.
   Compare them after the current Open and Save path. Identify the first
   stage that changes each field. Use the project reader independently of
   editor restoration. An already published IMM cannot establish original loss.
   In the generated project the mixed drawing's five thin-stroke vertices
   changed position, normal, tangent, RGB and opacity on IMM conversion and
   decode. All three nonzero widths changed. Its ID was reconstructed as 1
   instead of 29. Saving that decoded sequence caused no additional point
   changes. The two held frames still referenced one drawing.
4. [ ] Capture a playback baseline using the same IMM files, binaries, devices,
   graphics settings and camera path intended for the final comparison. Use
   the [runtime acceptance budget](IMM_RUNTIME_AUTHORING.md#4-measured-motivation-and-acceptance-budget)
   for editing. Record variability before setting regression thresholds.

**Exit check** — the fixture demonstrates the current precision loss and
distinguishes source values, displayed values and values decoded from publication.

## 2. Build the smallest complete project path

**File and graph checkpoint** — [QuillPaintProject](../code/ImmUnitySampleProject/Packages/com.immersive-foundation.imm-unity/Runtime/Authoring/QuillPaintProject.cs)
opens nested paint layers, including hidden layers, into the managed authoring graph. It
supports point replacement and a staged copy to a new folder. The Windows
converter self-test passed ten byte-identical qbin cycles, a single-width
edit from 0.00011 to 0.00012791 m, reopening and publication. IMM decoded
the edited width as zero while the source retained 0.00012791 m. Moving a
point outside the drawing also updated both saved bounding boxes.
The Windows tests cover a nested hidden layer and an opacity key. The native
WARP test loads group and paint metadata from an in-memory sequence, releases
the caller's sequence, then checks the hierarchy, transform and keyed opacity.

This internal path shares converter validation and its current restrictions,
including the point-count limit. The graph is a source for the native bridge.
The sample loads Quill projects directly and requires native project API 3.
After handoff the native drawing owns the points. The sample reads current
layer properties, hierarchy, keys, exposures and point sources for staged
Save, Save as and copies. Unsupported channels fail before installation.
Windows Unity Edit Mode exercised the panel capture callback and the native
plugin together. An unchanged project containing two strokes and a model
retained its entire binary payload. A width change altered only that width
and its stroke bounds. Visual comparisons and device measurements remain open.
New uses the same project path. The managed test created a
30 fps blank project in memory and reopened its first standard save with
the default viewpoint, empty drawing and first exposure intact.

1. [x] Start with one static paint layer. Read a standard Quill drawing with
   SharpQuill, create the editable sources directly, display it, modify one
   point, save a standard Quill project, reopen it and publish an IMM.
   Keep this path internal until the remaining project types are covered.
2. [x] Separate project construction from `QuillToImmConverter.ConvertProject`
   and `ImmAuthoringCompiler.ExportToFile`. Reuse hierarchy traversal and
   validation where appropriate. Keep publication filters out of project load.
3. [x] Add an authoring-only document creation path that accepts the hierarchy,
   resources, drawing references and source points without requiring
   `mMemoryData` or an IMM placeholder. Reuse existing prepared and presented
   revision handling, renderer registration, cancellation and disposal.
   [Native Windows WARP check](../code/appImmUnity/tests/authoring_repeat_cabi_test.cpp)
   passed for a hidden single-layer document created without IMM bytes.
   The copied frame map retained a held drawing and a separate drawing.
   Both the initial submission and a subsequent width edit produced exact
   source point readback after presentation. A second fixture exercises nested
   groups, hidden paint, a viewpoint, an image and PCM audio.
4. [x] Extend [the native interface](../code/appImmUnity/src/imm_authoring.h)
   and [shared Unity bindings](../code/ImmUnitySampleProject/Packages/com.immersive-foundation.imm-unity/Runtime/Authoring/ImmLiveDrawingEdits.cs)
   only where needed. Use versioned, additive calls, bounded transfers per
   drawing or batch, explicit lifetimes and capability checks. Avoid one
   native call per point. Older plugins must report unavailable editing
   before opening a project through a lossy fallback.
   [QuillPaintBinding](../code/ImmUnitySampleProject/Packages/com.immersive-foundation.imm-unity/Runtime/Authoring/QuillPaintBinding.cs)
   uses the new load entry point and existing drawing batches. Compiled
   against Unity's editor references. Live capture reads the current drawing
   and frame tables and reconstructs the live hierarchy. It uses a
   size query and point transfer per stroke.
5. [x] Keep the existing `RetainStrokePoints` default off. Enable retained
   sources explicitly for editable documents. Keep host-owned generated
   tracks working without a second copy of all host data.

**Exit check** — the static project completes the full loop with no source
IMM, no snapshot and no change to the ordinary IMM player. Untouched point
fields survive exactly, including a width that rounds to zero on display.

## 3. Make edits preserve source precision

1. [x] Audit readback, append, replacement, erase, split, duplication,
   transforms, colour edits, grab, inflate, line, animated paint and undo/redo.
   Start each operation from retained sources. Change only intended attributes.
   In particular, do not read a packed alpha or width back into an unchanged field.
2. [x] Preserve stable stroke IDs when an ordinal changes. Allocate new IDs for
   genuinely new strokes and define the retained ID for a split. Restore the
   original IDs on undo. Keep the Quill last-stroke counter valid after reload.
   Native source tags survive erase and undo through held frames in WARP.
   A separate writer check covers ordinal changes, a new stroke, a blank
   exposure, holds and a repeated save with an unchanged last-stroke ID.
   Opening a project with a zero counter leaves it at zero until allocating
   an ID above the maximum in use. Managed open, save and reopen on 17 real
   projects matched all 1,725 binary records by manifest path and all 17
   counters. This checks the managed writer independently of the live editor.
   Copy and animated paint allocate fresh identities. Editing points in
   place retains the original ID. The sample eraser modifies opacity or
   removes a whole stroke. It does not currently split a stroke into two.
3. [x] Preserve shared drawing exposures, including holds, duplicates and
   nested animations. Apply the editor's existing rules for editing a shared
   drawing versus creating an independent copy. Invalidate all affected views.
4. [x] Keep source, display, selection and history on the same revision. Reject
   stale edits and captures. Check in-place colour updates for accidental
   mutation of shared undo records. Roll back all affected layers on failure.
   Windows WARP passed stale recolour and save rejection, partial colour
   undo and redo on a held drawing, multi-layer selection rollback and
   paint layer history rollback. Source review confirmed that direct and
   adopted projects copy the changed strokes before recolouring. The
   in-place display update is bypassed for those documents.
5. [x] Exercise repeated tiny movements below one display step. Confirm they
   accumulate in the source, eventually change the display and undo exactly.
   Retain selection of the edited source even if its rendered width becomes zero.
   WARP verified eight source-readback edits of one eighth of a display step,
   a stale revision rejection, exact undo, redo and a visible grid change
   in the decoded publication. A sphere query hit the original stroke through
   a held drawing after width rounded to zero and again after restoring
   the fine scale. It rejected the query at the obsolete revision.

**Exit check** — repeated edits, undo and redo do not gradually snap source
points to the publication grid. Editing one stroke leaves unrelated strokes
and all untouched attributes unchanged.

## 4. Make the editor show the published result

**Native checkpoint** — source-backed paint edits now derive the v1 display
points in [paintPreview.h](../code/libImmPlayer/src/paintPreview.h).
The Windows WARP test submits two drawings in one revision, appends a 10 m
stroke to the first and erases it. The first drawing returned to its original
scale and exact source values. The second drawing kept its scale throughout.
Decoded positions, normals, colour, width and opacity matched the live
projection for a two-point stroke after the repeated edits. This does not
establish pixel equivalence or VR performance.

1. [x] Compare live preparation with the [standard paint encoder](../code/libImmExporter/src/toImmersive/toImmersiveLayerPaint.cpp)
   and [decoder](../code/libImmImporter/src/fromImmersive/fromImmersiveLayerPaint.cpp).
   Reuse their arithmetic in authoring preparation. Account for per-stroke
   origins, drawing scale, position and width rounding, colour space, opacity,
   normal and directional encoding, duplicate-point filtering and endpoints.
   Do not serialize and re-read an IMM on each edit.
2. [x] Compute the same scale from source stroke bounds as publication.
   For v1, position spacing is `B / 32767` and width spacing is
   `1.7 × B / 32767`, where B is the largest single stroke extent in the
   drawing. Cover empty drawings, degenerate strokes and zero-width tips.
3. [x] Preserve incremental packing while the scale stays valid. When the
   largest stroke grows, shrinks or disappears, rebuild the affected drawing
   from the source if the published grid changes. Handle ties, undo and
   replacement. Keep unrelated drawings and their spatial indices intact.
4. [x] Ensure one source stroke can still be identified when packing drops
   points or a rendered stroke degenerates. Keep necessary mappings in the
   editing session. Check bounds, hit tests and selection after repacking.
5. [ ] Compare the settled editor scene with the same published file reopened
   in a clean player at identical frame, transform, viewpoint and colour space.
   Compare decoded geometry before checking rendered images. Exclude tool
   overlays and transient input indicators. Check both eyes in VR.

**Exit check** — tiny details may disappear from both displays together.
Removing the large stroke must recover detail from the retained source.
Neither a scale change nor preview playback modifies project data.

## 5. Save standard Quill projects

1. [x] Replace the `SavePaintCopy` → `ReadEditorHierarchy` project path with
   a revision-consistent source capture for `QuillSequenceWriter`.
   Keep Save, Save as and Quick Copy on the same writer. Preserve staged
   replacement, rollback, unrelated files and current-project selection.
2. [x] Cover the portable project in independently reviewable groups.
   For each group test an untouched project, an unrelated edit and a direct
   edit. Track unsupported properties explicitly until covered.
   Unity Edit Mode opened and saved 25 projects with binary inputs below
   54 MB. The managed project reader reopened all 25 outputs. Comparing
   records by layer and drawing reference found 1,144 drawings, 102,369
   strokes and 1,905,949 points. All 14 float32 components per point and
   the stroke identifiers and flags matched bit for bit, including subnormal
   tangent components. This comparison excludes regenerated bounds, metadata
   defaults and relocated offsets. It covers these inputs on Windows only.
   1. [x] Paint layers, stroke metadata, tangents even for always-visible
      strokes, width, opacity, brush section, drawing references and bounds.
   2. [x] Hidden and locked layers, hierarchy, pivots, transforms, timeline
      channels, interpolation, frame rate, nested timing, repeats and holds.
      The live binding applies individual paint rates after geometry and
      before camera setup. The project writer retains unedited rates, including 11 and
      13 fps. Live playback and IMM publication use the nearest supported
      integer divisor of 12,600 (ties round up). A static root retains
      its authored flag and duration even with a running preview timeline.
   3. [x] Viewpoints including those excluded from publication, preview images,
      default viewpoint, navigation, chapters, pause actions and startup state.
      The direct bridge retains viewpoint layers, translation settings and
      previews. A managed fixture checks the default path, an RGBA preview
      and an excluded eye-level viewpoint. WARP checked publication with
      and without a viewpoint and reopened both results. Project import,
      live capture and standard save map Stop, Play, Loop and MakeDefault.
      The fixture preserves an action at tick 16777217. The original application reopened
      and resaved the Unity output with both included and excluded viewpoints.
      Evaluated playback on the headset is tracked separately.
   4. [x] Pictures, gallery assets, sound payloads and sound properties.
      Preserve original media bytes when unchanged and avoid needless transcoding.
      Gallery records are relocated intact. A real RGB and depth gallery
      attached to a different drawing reopened with byte-identical payloads,
      thumbnail indices and projection metadata. Creating new depth gallery
      images is outside this preservation path.
      Direct pictures support plane and equirectangular projections. The
      native WARP fixture checks RGBA readback including RGB at zero alpha.
      The converter fixture checks the RGB source layout and viewer lock.
      PCM16 mono and stereo sources now enter the native document directly.
      The writer reads the original PCM, gain, loop and spatial settings.
      WARP checks exact samples and the managed fixture checks a positional
      sound with cone attenuation. Cubemaps save as unfolded images, sound
      frustums as cones and viewpoint boxes as enclosing spheres. The
      optional layer settings restore their original types on editor reopen.
      The Windows editor also reopened a stereo project with identical
      binary data. Stereo capture bypasses mono-only spatial controls.
      A five-sample PCM clip passed the save and reload check after bounding
      decoder reads at the end of the source.
   5. [x] Standard camera and model data where supported, project identifiers,
      export settings and `State.json`.
      The project workspace restores the active tool and palette, paint layer,
      transform target and supported brush settings. Import Project appends a
      named root group from a second standard project. It keeps the current
      save destination and starts fresh undo history after the swap.
      The sample editor restores the project export ticks to the timeline
      In and Out handles. Moving or clearing the handles marks the project
      dirty and updates the standard range on save, independently of looping.
      The direct path maps standard camera layers to animated native groups,
      installs the lenses after geometry and writes FOV, camera resolution
      and the selected camera in State.json. Check optical framing in the
      live monitor. The optional `ImmEditor.cameras.v1` carries only cuts
      and aspect ratios that cannot share a single project resolution.
      It identifies cameras by hierarchy order and is ignored if the
      manifest changes. Deleting it leaves all standard camera layers.
      Standard models carry embedded mesh data and display flags. Imported
      IMM documents retain decoded paint for editing and save directly to
      standard projects. Their original precision cannot be reconstructed.
      The original application reopened all eight layers of a mixed project
      from Unity. Its resave retained both lenses (37 and 60 degrees), model,
      paint, image, audio and both viewpoint publication flags. It generated
      a preview for the viewpoint that had none. No editor companion was present.
3. [x] Preserve unedited standard fields and resources through unrelated
   changes. Remap binary offsets and references when rewriting the file.
   If an unsupported feature would be discarded, report the precise feature
   and prevent a destructive overwrite. Do not silently flatten or omit it.
   The file picker now reports unsupported layers and offers an explicit
   partial open where the reader supports it. That retry retains source
   precision and requires Save as. The managed check preserved a 0.00011 m
   point width alongside a deliberately unsupported layer.
   Extra manifest, sequence, layer, drawing and key fields follow their
   owners. Extra channels survive as project metadata without playback.
   Per-key fields follow channel and tick. Unknown binary references
   prevent opening for editing because the writer cannot relocate them.
   A regression covers deleted keys, nested metadata, an unmapped channel
   and rejection of an unknown binary reference.
4. [x] Keep optional editor settings separate from standard project files.
   `ImmEditor.layers.v1` carries Draw In Time and Loop keys, box viewpoint
   limits, cubemap layouts and sound frustum settings. A manifest digest
   protects layer associations. Cameras attached to a populated group or
   root in an imported IMM become identity children to inherit its motion.
5. [x] Open the output with an independent reader and Quill itself. Test
   Save as to a clean folder, repeated Save, Quick Copy, cancellation,
   interrupted writes and externally modified source files. Confirm a failed
   write leaves the original project usable and the document marked dirty.
   A two-stroke project passed independent application reopen and resave
   after a managed Save as. The resaved drawing matched a control reopened
   and resaved in the original application. A managed regression also covers
   changing the manifest during an in-place save. Unity Edit Mode passed
   the panel Save as, Save and Quick Copy actions for blank-then-painted,
   Quill and imported IMM documents.
   Quick Copy retained the current path and produced identical binary art.
   A managed check cancelled staging, then forced an installation failure
   after replacing the binary. Both left the original project stamp intact.
   This covers recoverable write errors, not power loss during replacement.

**Exit check** — a clean folder containing the standard project files and
required assets can be opened, edited and resaved without an IMM snapshot.
Across ten no-op cycles compare all untouched finite point fields bit for bit.
For intentional edits compare the resulting authored float32 values before and
after save, separately from any display rounding.

## 6. Publish IMM independently of project saving

1. [x] Split capture of current scene data from rewriting an existing IMM.
   For a new or Quill-backed project, build the publishable sequence directly
   from the presented source and resources. Reuse the existing exporter.
   Keep the original-byte rewrite path available for imported IMM documents.
   Native direct paint documents now emit an IMM header and resource chunks
   without template bytes. The WARP check published, checked exact retained
   points, unloaded and reopened the output in the regular reader. The
   separate drawing, held frame, standard width grid and drawing scale survived.
   Mixed-resource WARP publication and Unity Edit Mode publication both
   reopened successfully. Unity published all four combinations of camera
   and model settings and reopened a publication through the IMM input path.
2. [x] Apply publication choices only to the exported copy. Exercise the
   four camera/model inclusion combinations, both enabled by default, and
   explain the size and older-player implications in the existing export UI.
   Verify base artwork still plays when extensions are ignored.
   Both the reader predating camera and model extensions (53aad419) and
   the current reader opened all four Unity publications with seven layers
   and the same two base strokes. This checks decoding, not headset rendering.
3. [x] Verify layer visibility, viewpoint exclusions, timing and media against
   the intended published scene. Keep hidden or excluded authoring data when
   saving the project. Report any remaining publisher restrictions explicitly.
   The independent native reader opened 12 Unity publications from three
   loads across all camera and model options. Hidden paint and the excluded
   viewpoint were omitted. The published default viewpoint, picture size
   and decoded PCM matched the project. The nested example retained its
   Stop and Play actions at ticks 525 and 16,777,217. Checking the records
   does not establish rendered or audible equivalence on a headset.
4. [x] Export twice, edit, export again, then save Quill. Check that export
   never changes source precision, project path, dirty state, history or IDs.
   Confirm the offline converter still works independently of the editor.
   Unity published twice, replaced one point width, published again and
   saved via the panel. The independent converter self-test also passed.
   In Unity Edit Mode the manifest and binary were byte-identical before and
   after all four combinations of camera and model export on three loads.

**Exit check** — publication works for blank-then-painted, Quill-backed and
IMM-backed sessions. The output plays in current and legacy readers with the
expected extension behaviour. No new mandatory IMM chunks or codec changes.

## 7. Protect playback and finish rollout

1. [x] Review the player-only path for additional fields, retained arrays,
   conversions, callbacks and per-frame branches. Keep the current packed
   vertex stride, shaders, draw submission and default streaming behaviour.
   Confirm ordinary loads allocate no editable point collections.
   The importer change adds an identity and cached extent only to retained
   stroke geometry. Ordinary playback keeps retention off. New per-document
   state includes two empty owning pointers and an adoption flag. No changes
   to packed vertices, shaders, draw submission or streaming were required.
2. [ ] Run matched before/after playback measurements on Quest and Windows.
   Reuse the same scenes and replay path from task 1. Measure cold load,
   time to first frame, peak and steady memory, managed allocations per
   frame, median and p95 CPU/GPU frame time and dropped frames. Compare
   plugin and player binary sizes separately. Investigate any repeatable
   regression beyond baseline variation before enabling the new path.
   Windows D3D11 plugin comparison (SHA-256 prefixes 59016067AD9F and
   2DEA6FB0CC1A) used the same dependencies, 1024² 8x MSAA and a native
   host. The DLL grew by 70,144 bytes. On a 19 MiB scene the median of
   three 360-frame runs with a moving camera was 0.208 / 0.329 ms CPU
   median / p95 before and 0.203 / 0.317 ms after. GPU timestamps gave
   0.0367 / 0.0399 ms and 0.0358 / 0.0398 ms. Working sets were 299–301
   MiB. Two separate startup runs reached the first rendered frame in
   342–347 ms before and 338–339 ms after. For a 420 MiB streaming scene,
   warm load was 1.76 s before and 1.67–1.76 s after. Working sets were
   still growing. These samples cover native work, not headset frame
   pacing, steady streaming memory or managed allocations.
3. [x] Check which other targets actually link changed code. For a shared
   WebAssembly change follow the [web investigation procedure](../code/projects/web/performance/INVESTIGATION_PROCEDURE.md).
   Keep editor-specific dependencies out of playback-only targets.
   The player is shared with the native viewer and Godot. The stroke reader
   and web decoder also build importer code. The added fields belong only
   to retained strokes. Managed Quill editing and the Unity project entry
   points are outside the decoder, and no web performance change is claimed.
4. [ ] Measure editor load, save and peak memory on a large animated project.
   Compare ordinary append, an edit changing the largest stroke, undo and
   multi-layer edits. Check for copies of the entire document per gesture,
   excessive temporary allocations and stalls during revision publication.
   Managed checks on 99 and 112 MiB projects retained all 1,231 referenced
   records. The larger project took 983 ms to open and 819 ms to write.
   The harness peaked at 514 MiB across the two projects. These numbers
   exclude the live native document, display, and Unity runtime.
   Streaming one drawing at a time on save reduced the same two-project
   run to 480 MiB. With streaming import and a 512 MiB desktop input
   budget, 254 and 352 MiB inputs matched all 1,095 records on reopen.
   The 352 MiB project (6.37 million points) opened in 4.26 s and wrote in
   3.65 s. The managed process peaked at 1,062 MiB. Mobile retains 256 MiB.
   The 1.4 GiB project remains outside both budgets.
5. [ ] Update shared native binaries and bindings together through the normal
   build process. Check older plugin capability handling and generated
   `ImmLivePaintTrack` behaviour. Update the Open Brush handover only for
   shipped API, ownership, compatibility or behaviour changes affecting consumers.
   Windows x64 plugins load and expose the new project, publication and
   readback calls. Other platforms still require the native build pipeline.
6. [x] Use direct Quill editing for all sample projects. Retain IMM import
   and explicit IMM export. Require project support from the native plugin.

**Completion** — standard Quill artwork retains its authoring precision,
the editor shows what the corresponding IMM will display, and playback-only
users pay no measurable runtime cost for editable source data.

## Delivery order

1. Land the fixture and baseline first. Prove the single-layer Open → Edit →
   Save → Reopen → Export loop before expanding the project model.
2. Land source-preserving edits and display parity in separate changes.
   Prioritize functional coverage across the creation workflows.
3. Cover the feature groups in task 5 and full-scene publication independently.
4. Track compatibility and performance follow-up separately from functional
   rollout. Keep each implementation commit focused and
   update this checklist as work lands.
