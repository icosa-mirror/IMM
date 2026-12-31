# IMM runtime authoring: status, architecture, and delivery plan

Reviewed against repository source on 2026-10-14 at `f93d3f23`.

The [content pipeline roadmap](IMM_CONTENT_PIPELINE_PLAN.md) owns shared conversion,
reader and authoring dependencies and delivery order. This document owns the detailed
runtime authoring architecture, milestones and acceptance requirements.

This is the consolidated planning and architecture document for runtime animation authoring.
It replaces the previous engine plan, live-editor roadmap, and live-document architecture.
Implemented behavior, recorded validation, and future requirements are distinguished below.
This review was static; it did not rerun builds, benchmarks, devices, or CI.

## Editor app roadmap

### Full-precision Quill project editing

Track implementation in the [Quill project precision checklist](QUILL_PROJECT_PRECISION.md).
Keep original stroke values through Open, Edit, Undo and Save. Derive the
editor display and IMM publication from the same quantization rules. Preserve
the existing playback-only memory layout, loading behaviour and rendering cost.
New, Open, Save, Save as and Quick Copy use the direct Quill project path.
Export IMM creates a separate playback copy.

1. [x] Restore the active paint and transform layers, tool, supported brush
   settings, Colorize blend mode and palette from State.json.
2. [x] Import a second standard project as one group while keeping the
   current scene and save destination. See [project operations](../docs/editor-projects.md)
   for memory, undo and project-wide setting boundaries.
3. [x] Use the supported frame-rate steps for playback, rounding ties up.
   Preserve unedited legacy rates in the project.
4. [x] Follow selected strokes through duplication, sculpting and frame
   changes. See the [creation workflow audit](#creation-workflow-audit).

### Creation workflow audit

The creation workflow comparison is complete for the cases listed
here as of 29 December 2026. A check mark records a comparison or an
explicit classification as an IMM extension. It does not imply full
Quill feature parity. The separate VR artist checklist tracks IMM
headset testing.

For this audit, establish the exact behaviour in Quill before proposing
or implementing a parity change. Cite the relevant documentation or
record the setup, gesture and result observed in Quill. Compare the same
case in IMM and distinguish source review from live testing. Where the
Quill result is unknown, keep the question open for investigation.
Missing evidence alone justifies neither a change nor a rollback.
Close a discrepancy after recording the correction and rechecking it.

1. [x] [Controller roles](https://quill.art/tutorials_button_mapping.html).
   Switched hands in Quill and checked the menu and frame shortcuts.
   In IMM the drawing hand controls size, undo/redo and the gimbal. The
   other hand controls ALT, play, stepping and frame changes. Followed
   grip ownership through panel interaction and two-hand scene movement.
   Changes on 27 December cover switching hands on Save, joining
   constrained drags with a free support hand, and gripping nearby
   selected keys or their clips. Checked ALT with both grips on 29
   December. See [Timeline grip targets](#timeline-grip-targets).
2. [x] [Paint and Line](https://quill.art/tutorials_tools.html).
   Traced brush size during drawing, pressure, taper, the moving line
   origin and animated strokes across loop boundaries. ALT changes Paint
   to Line. On the dedicated Line tool it constrains direction.
3. [x] Selection and sculpting. In Quill, increasing ALT pressure changed
   replacement to addition and then subtraction. Grab moved selected
   strokes and left neighbours alone. Compared both selection scopes,
   Colorize's 14 blend modes, falloff, thinning and local optimisation.
4. [x] [Transform and repeat](https://quill.art/tutorials_transform.html).
   Followed an ALT grip copy through undo, redo and repeated transforms.
   In Quill, animated duplication advanced a single drawing one frame per
   repeat. With strokes from several frames selected, it copied in place
   and left the playhead still. IMM distinguishes these cases too.
   For the corrected placement on an open hold see the
   [selection and frame editing comparisons](#selection-and-frame-editing-comparisons).
5. [x] [Frame editing](https://quill.art/tutorials_timeline.html).
   In Quill, inserting a blank and stepping back revealed the original
   selection. Fixed IMM to retain selection by drawing across exposure
   edits and undo, hide it on blank frames and drop unreferenced drawings.
   Undo and Redo now keep the playhead in place. Deleting on an open
   hold targets the final stored slot. For shared drawing references
   and IMM-specific commands see [Drawing keys, holds and linked
   exposures](#drawing-keys-holds-and-linked-exposures).
6. [x] Timing and keys. Dragging a clip in Quill moved it with and
   without ALT. Checked recording across loops and parent gaps, opacity
   at release, paused range edits, key drags with ALT and snapping in
   Quill. Compared early and late grips across adjacent markers and
   navigation after a finite parent loop. See the [recording and key
   editing comparisons](#recording-and-key-editing-comparisons).
7. [x] Layer operations. Duplicated a camera, viewpoint, model, picture
   and sound in Quill. Fixed camera copies in IMM, including grouped ones, to
   retain lens settings. Cameras now behave as leaves in the layer tree
   and stay out of paint flattening.
8. [x] Playback and [audio](https://quill.art/tutorials_audio.html).
   Toggling Extras in Quill hid scene guides while a reference model
   stayed visible. Added Extras beside Mute in IMM for viewpoint, sound
   and camera guides. It leaves content visibility and playback intact.
   Reviewed waveforms, mute, solo, speaker testing and spatial controls.
9. [x] Workspace. Detached pages in Quill and returned them using their
   shortcuts. Aligned the first fallback pages in IMM with that workflow.
   Compared all eight IMM shortcuts. Export remains split between
   Document and Monitor pending the dedicated page on the roadmap.

#### Recording and key editing comparisons

The [timeline guide](https://quill.art/tutorials_timeline.html) describes
recording, grip moves and ALT duplication. The comparisons below use direct
observations in Quill at 24 fps and a review of the IMM editor source.
Times use seconds and frames, so 2:09 means two seconds and nine frames.
The six checks below distinguish app observations from IMM choices.
Corrections include the scope of the follow-up check.

1. [x] **Scene loops and working ranges.** With Record on,
   hold one transform grip through a root Loop marker. Quill wrote keys
   in the next pass, including frame 1 before the original grip began.
   Repeating with a working range also wrote keys after the wrap.
   On 27 December recorded across a 0–19 range in Quill. From frame
   16, one Undo removed keys from both passes and Redo restored them.
   The playhead stayed at 16. An armed opacity edit at 6 replayed at
   8 with the playhead still at 8 (17%, 38%, 17%). IMM now keeps a
   single edit across wraps, replaces repeated samples at the same tick,
   and leaves the playhead alone on replay. Compiled and checked the
   sample accumulator over a gap and 500 repeated passes. A fully
   skipped cycle has no separate Quill observation.
2. [x] **Opacity holds and drags.** On a fresh child layer,
   hold opacity at 35% during playback from 0:13 through 2:06 and release.
   Quill's Next Key found one key at 2:07. A subsequent drag from 18% to
   80% added one key at 4:20. Holding across a working-range wrap and
   releasing at 68% added a key on the new pass. On 27 December IMM
   changed to preview opacity until release and write a single key
   at the current authored time, including after a wrap. Checked
   cancellation, revision and release paths and compiled the scripts.
   Quill recorded a moving transform grip frame by frame.
3. [x] **Nested recording.** Hold a transform grip across
   a parent sequence's loop at 2:07. Removing the loop in Quill revealed
   the later child keys. A separate opacity drag across a sequence loop
   left an 80% key at 2:23 beyond its 2:09 endpoint. With a regular group
   hidden from 1:17 to 1:19, one continuous grip recorded child keys
   on both sides of the gap. IMM now keeps authored time through
   repeats, skips unavailable parent time and resumes in a new span.
   Checked the mapping and submission paths in source. The precise
   pose on re-entry still needs a headset comparison. For paused commands
   see **Flip and Reset Transform outside the working range** below.
4. [x] **Single-key dragging.** In that regular group, Quill
   moved a child opacity key from 1:01 to 2:16 across the gap. Dragging
   past a sequence loop instead put a key at the 2:09 endpoint. IMM
   VR checks the enclosing sequence clock and clamps moves to its loop
   endpoint. The earlier IMM mapping check rejected hidden frame 42.
   Testing a hidden destination in Quill later showed that restriction
   was incorrect. See **Retiming selected keys** below.
   See Timeline grip targets for ALT. Range edits are separate.
5. [x] **Direct key edits and history.** With Record off,
   edit an existing key, seek elsewhere, then undo and redo. In Quill the
   playhead stayed at zero for an opacity edit at 2:05. Revisiting the
   key confirmed 100% after Undo and 28% after Redo. For a transform edit
   at 2:09 it stayed at 2:07, and revisiting 2:09 confirmed both poses.
   On 27 December removed the replay seek from these two direct edits.
   Checked the history paths and compiled the scripts. See the separate
   recording check above. Key retiming has its own replay policy.
6. [x] **Same-frame opacity input.** Removing synthetic held samples
   also removed the IMM-specific event ordering rule. The release key
   uses the last slider value.

See **Adding a second grip to a gimbal drag** and **Make Pivot Origin
on keyed layers and groups** for the live transform comparisons.

#### Flip and Reset Transform outside the working range

1. [x] **Paused Flip and Reset Transform.** In Quill on 26 December 2026
   set In to 2 and Out to 8 at 24 fps. With looping off, playback
   stopped at 8. Enable [Loop range playback](https://quill.art/media/tutorials_timeline/timeline_options.png)
   and confirm playback continues through multiple passes. Pause on a
   fresh paint layer with no transform keys and make it the transform
   target. Arm Record, step past Out and use Flip X at 10 followed
   by Reset Transform at 11. Disarm Record and rewind to 2. Next key
   reached 10 then 11. Repeat before In at 0 and 1. Previous key from
   2 reached 1 then 0. All four keys remained visible together.
2. **IMM source.** The record path for these commands in
   `ImmLiveEditPose.cs` has called `BeginTake` since 17 December
   (`d10a0227`). The range check in `ImmLiveEditRecording.cs`
   (`5fc35e95`, 26 December) rejected all four edits with looping on.
   On 27 December paused Flip and Reset bypass the playback range
   check. Reviewed the shared command path. Root scope and valid
   parent time are still required.

#### Selection and frame editing comparisons

This review covers the 22 editor commits between `3702efc0` and
`8fe24f9d` (build triggers excluded). All 22 updated this document.
Those updates described IMM behaviour. The original review consulted
the [tools](https://quill.art/tutorials_tools.html),
[transform](https://quill.art/tutorials_transform.html),
[timeline](https://quill.art/tutorials_timeline.html) and
[controller](https://quill.art/tutorials_button_mapping.html) guides,
which leave several edge cases unspecified.

The observations below come from replaying the gestures in Quill at
24 fps on 26 and 27 December 2026 and comparing them with IMM source. Frame
numbers are zero-based. Commit IDs identify the code reviewed, including
cases where the behaviour predates that commit. A match applies only to
the stated case. No IMM headset run is implied.

**Observed differences**

1. [x] **Delete selection** (`56efb6d6`). Select one stroke, move its
   pivot, press Delete selection, then undo. Quill restored the stroke.
   Tools showed no selection and there was no selection gimbal. Redo
   deleted it again. IMM now records empty selection sets in both
   directions. Checked the publication and replay paths and compiled
   the editor scripts on 27 December.
2. [x] **Delete on an open hold** (`28ebad10`). On a non-looping layer
   with keys at 0 and 5, step to 9. In separate trials, Delete frame and
   Remove key each removed the key at 5. From 0, Next key then stayed
   at 0. On 27 December repeated with two visibly different painted
   strokes. Each command replaced the second stroke with the first.
   Undo restored the second, Redo removed it and the clock stayed at 9.
   After inserting an extra hold after 5, neither command at 10
   removed the second stroke. IMM now applies both commands to the
   final stored slot on a non-looping layer. Delete frame shortens the
   sequence. Remove key keeps its length and requires an actual key.
   Neither seeks on publication or replay. Compiled the editor scripts
   and exercised the sampling and deletion calculations for both cases,
   a single frame, an active loop and a completed finite repeat.
   The toolbar and ALT shortcut share the deletion guard. IMM headset
   interaction remains to be checked.
3. [x] **Frame history after seeking** (`bddf01f1`). In Quill, duplicate
   a drawing at 3 within a hold, rewind to 0, undo and redo. The key
   disappeared and returned while the playhead stayed at 0. The same
   happened for Delete frame after rewinding.
   On a two-drawing loop, deleting at 5
   and moving to 3 before Undo also left Quill at 3 through Undo and
   Redo. On 27 December, inserted a blank at 5 and stepped to 2
   before Undo and Redo. Both stayed at 2. In separate trials at 5,
   Remove key and Insert frame before left the cursor at 5 and Insert
   frame after advanced to 6. After rewinding, Undo and Redo of each
   stayed at 0. IMM now focuses the result of these playhead commands
   only on initial publication. Reviewed both replay paths and compiled
   the scripts. See Drawing keys, holds and linked exposures for Unique.
4. [x] **Animated duplication on an open hold** (`67658331`, 20 December,
   shared insertion code touched by `56bea097`). Start with one drawing
   at 0, select its stroke, enable Animate duplicate transform selection,
   step to 5 and ALT-grip a copy. Quill advanced to 6. Rewind and use
   Next key twice. Both times it landed at 1, where the transformed copy
   began. Undo and Redo from 3 stayed at 3. On 27 December a second
   copy at 6 added key 2 and stayed at 6. Starting on key 2 instead
   advanced to 3. On another layer with keys at 0 and 2, duplicating
   at 6 added key 3 without moving the cursor. IMM now inserts after
   the sampled slot and separates cursor movement from placement.
   Reviewed the insertion and replay paths and compiled the scripts.
   Frame-block Insert copy and Insert link remain separate commands.
5. [x] **Previous key on repeated drawings** (`48f8d002`, 19 December).
   Enable looping on two drawing keys at 0 and 1. In two Quill trials
   Previous key from 5 returned to 1. From 4 it returned to 0. Next key
   from 4 advanced to 5. IMM now seeks the authored start of the
   current drawing on a repeat for Previous. Next still moves forward
   within the pass. Checked the target tick calculation for these
   examples and compiled the editor scripts on 27 December.

**Confirmed cases and limits**

1. **Placed pivot** (`1bf8c96f`). On a selected stroke, drag the centre
   with the trigger to place the pivot off the stroke. Colorize, Thicken
   and a low-strength eraser pass left the pivot in place on returning
   to Selection, including after Undo and Redo. IMM agrees on these
   cases. See **Erasing selected strokes completely** for the effect
   of removing a stroke. Subdivision is a separate comparison.
2. **Move and Copy to new layer** (`4f1024c5`, `4f40715c`). On a static
   drawing, both commands selected a new destination row. Undo removed
   that row and returned to the source. Redo recreated the destination.
   This agrees with IMM's layer history. See **Transfers under an
   animated parent** for the pose and playback checks.
3. **Copy selection to current frame** (`208e5268`). On a blank at 1,
   copy the selection from 0, undo, step to 3 and redo. Quill stayed at
   3. Returning to 1 showed the copy. IMM also keeps the playhead in
   place. The 27 December checks below establish selection identity
   by moving the selection and examining the frames after deselecting.
4. **Open holds and navigation** (`28ebad10`, `7bdeab8e`). Duplicate
   keyframe on an open hold at 5 made a key at 5. Previous key at 9
   returned to 5. IMM agrees on this simple hold. See **Drawing keys
   inside a repeating parent** for the nested case.
5. **Frame stepping** (`4d491126`). Five rapid forward flicks followed
   by two backward flicks on the panel hand landed at 3 from 0.
   Holding forward repeated. This supports counting each flick.
   Exact thresholds and IMM's pending-seek handling are implementation
   details.
6. **Onion skin** (`87245236`). On a blank between drawings, switching
   the onion control on made the neighbouring pose visible. It remained
   visible with Monitor, Transform and Tools open. IMM keeps the preview
   while adjusting View. The guide describes paused preview. It does
   not establish IMM's rules for other dialogs or geometry reuse.

**Drawing keys inside a repeating parent**

On 27 December 2026 in Quill, create a sequence with one paint child
and drawing keys at 0 and 3. Set the parent loop at 5 using the
[timeline guide](https://quill.art/tutorials_timeline.html). Select
the child. The ruler shows repeats of its keys at 5 and 8. Start
each navigation command from the indicated frame independently.

1. [x] **First pass.** Previous key took 3 to 0 and 4 to 3.
2. [x] **Second pass.** Previous key took 5, 6 and 7 to 0 and took
   8 and 9 to 3. Next key took 6 to 8 and left 8 and 9 unchanged.
   IMM now subtracts elapsed parent repeats for Previous and checks
   that the destination resolves to the intended drawing. Verified
   target ticks for Previous from 6 and 9 and Next from 6. The
   finite final hold is covered separately below.
3. [x] **After a finite repeat count.** On 29 December open a Quill
   test project at 24 fps with a five-frame group timeline, its
   `MaxRepeatCount` set to 2 in the file and child drawings at 0 and
   3. Isolate the group. At 3–4 Quill showed three strokes, 5–7 one,
   and 8–12 three, confirming a second pass followed by a hold.
   Previous from 6 reached 0 and Next reached 8. Previous from 10,
   11 or 12 went to 3. Next at 11 stayed there. The count came from
   the file, not a repeat-count control in the app.

   IMM used to return to 8 from the hold. Previous now subtracts
   the completed passes before the held pass, returning to 3.
   History still focuses the last occurrence at 8. Compiled the
   runtime and sample assemblies and checked ten seeks with the
   editor methods, including single-pass and unlimited controls.

**Transfers under an animated parent**

Live Quill checks on 27 December 2026 at 24 fps. Create a group with
Sequence off and a paint child containing a single stroke. Key both
transforms at 0 and 5. Translate the group left and the child down
at 5 to distinguish inherited horizontal motion from the source's
vertical motion.

1. [x] **Copy to new layer.** Select at 0, step to 5 and copy.
   A new sibling appeared above the source. At 5 the two strokes
   coincided. At 0 both followed the parent to the right, but the
   copy stayed low while the original returned to its initial height.
2. [x] **Move to new layer.** Select at 5, step to 0 and move.
   The stroke stayed high as the group moved left at 5. Undo at 5
   restored the source in its lower position. Redo at 5 restored
   the sibling in its higher position.
3. **During playback.** Select at 0 and start playback. Copy after
   passing the last transform key. Playback continued with the new
   sibling selected. On rewind the copy again retained the lower pose.

These results support using the source pose at the command, expressed
relative to its parent. IMM's `TransferSelectionToLayer` projects the
strokes before creating the sibling (`4f1024c5`) and writes to its
static drawing (`4f40715c`). The playback trial used a held pose.
It does not establish exact sampling during interpolation or what
happens if the parent clip ends while the transfer is pending.

**Erasing selected strokes completely**

The [Quill eraser guide](https://quill.art/tutorials_tools.html)
distinguishes fading points from removing an entire stroke. The
selection and pivot results below come from Quill on 27 December 2026.
Use full eraser strength and sweep beyond both ends of the stroke.

1. [x] **Last selected stroke.** Move the pivot off the stroke and
   erase it. Undo restored the stroke with no selection or selection
   gimbal. Redo removed it again. This agrees with the separate
   Delete selection observation above. IMM now restores the stroke
   without selecting it.
2. [x] **One of two selected strokes.** Place the pivot above the
   pair and erase the left stroke. Quill kept one selected stroke
   and the offset pivot. Undo restored the left stroke without adding
   it to the selection. Redo removed it again. After another Undo,
   dragging the selection down moved only the right stroke. The
   offset pivot remained in place through the history operations.

The previous IMM behaviour came from `56efb6d6` and `1bf8c96f`.
On 27 December, changed `SweepSelection` to record only survivors
using the indices valid before and after deletion. Erase keeps their
placed pivot in both directions. Compiled the editor scripts and
exercised the selection calculation with interleaved removals and
fully erased drawings. Quill checks covered one drawing and excluded
quick erase.

**Selection after Copy selection to current frame**

Live Quill checks on 27 December 2026 at 24 fps. Only one paint
layer was involved. Inspect each frame after clearing the selection
to distinguish the current stroke from onion skin and the highlight.

1. [x] **Copy.** Copy a selected stroke from 0 to a blank at 1.
   Grip the selection and move it left. The stroke on 1 moved. The
   original on 0 remained in place.
2. [x] **Redo on a hold.** Copy from 1 to a blank at 2, undo,
   advance to 4 and redo. Quill stayed at 4. Grip the selection and
   move it right. Frames 2 and 4 showed the moved copy. Frame 1
   retained the original position.
3. [x] **Undo.** Copy from 1 to a blank at 3, undo and step back
   to 1. Dragging the selection down moved the source on 1. Frame
   2 remained unchanged and 3 stayed blank.

IMM's `CopyToFrames`, `RememberCopySource` and `RestoreStrokeSelection`
in `ImmLiveEditStrokeSelection.cs` agree with these cases. They record
the source for Undo and select the appended strokes by drawing on Redo.
These checks do not cover clipboard Paste or reusing a drawing after a gap.

**Copy selection to all frames**

Quill's timeline offers this separately from Copy selection to current
frame. On 27 December 2026, use a single paint layer with one stroke
at 0 and blank keys at 2 and 4. Select the stroke at 0.

1. [x] **Drawings versus holds.** After copying, clear the selection
   and use Select all on each frame from 0 through 4 with All frames
   off. Each frame reported one stroke. Neither the source nor either
   two-frame hold acquired an extra stroke. IMM introduced the command
   in `8dac3d6a` on 17 December. The implementation of
   `CopyToOtherDrawings` in `fa1310c7` targets distinct drawings and
   excludes strokes already belonging to each destination.
2. [x] **Selection immediately after copying.** Tools showed one
   selected element. Delete selection cleared the indicator, but
   selecting all separately on 0, 2 and 4 still found one stroke
   apiece. Selecting the stroke again on 0 and using Delete selection
   removed it. The initial indicator alone does not identify an
   editable source or copy. On 27 December a second run showed that
   gripping the selection's X handle moved its pivot while each of
   0, 2 and 4 retained a stroke at the original position. The source
   was not highlighted. Repeated with the source at 2 and the
   destination at 4. Fresh selections on 0, 2 and 4 each revealed one
   stroke in its original position. With two source strokes, To frame
   immediately after To all left two on the source drawing. Reselecting
   those two strokes first produced four. Across layers, Delete selection
   after To all left all four strokes on both the source and destination.
   IMM now clears the active selection on publication. Quill's count and
   movable handle with no editable targets are a visual difference.
3. [x] **History.** Undo at 0 removed the two copies and showed one
   selected element. Redo restored the two copies but showed no
   selection. This happened both at 0 and after stepping to 3 before
   Redo. Returning to 0 did not restore the selection. On 27 December
   a separate Undo followed by an X grip moved the source stroke.
   IMM stores the source and pivot for Undo and the empty selection
   for publication and Redo. Reviewed the shared append and replay
   paths and compiled the editor scripts. Ordinary painting and Paste
   all are unchanged.

**Stroke tools and IMM extensions**

Compared the [tools guide](https://quill.art/tutorials_tools.html)
with the Quill panels on 27 and 29 December 2026.

1. [x] **Stroke density and Subdivide.** The artist request was for
   more geometry to edit with Grab. IMM added 2× and 4× density on
   new strokes and Selection → Subdivide on existing strokes in
   `b23c2f2b` on 21 December. In Quill, with two strokes selected,
   Optimize showed a threshold and actions for the current layer and
   all layers. It reduces geometry. Neither this panel, Paint nor
   Selection showed a corresponding subdivision control. Preserving
   a placed pivot during Subdivide (`1bf8c96f`) is an IMM choice.
   On 29 December checked Paint, Straight line, Grab, Optimize and
   Selection again. Grab offered Strength. Optimize offered a reduction
   threshold and layer actions. Neither a single selection nor four
   selected strokes across frames exposed subdivision. Classify the
   density and subdivision controls as artist-requested IMM extensions.
2. [x] **Stroke clipboard.** Quill's Selection panel offered move or copy to
   a new layer. Timeline tooltips identified direct copies to the
   current frame and to all frames. Neither panel exposed an intermediate
   clipboard or a separate Paste action in the states checked.
   IMM introduced Copy and Paste in `aff2d59f` on 15 December and
   Paste all in `8dac3d6a` on 17 December. Tests of direct frame
   copies cannot verify stroke clipboard placement or selection on Paste.
   Checked the full drawing toolbar on 27 December, including Duplicate
   keyframe, the two direct stroke copies and the three bulk commands
   below. The separate Copy and Paste pair on the row beneath edits
   animation keys. Its behaviour is documented under Timeline grip
   targets and provides no evidence for copying selected strokes.
   On 29 December the Selection panel offered the same destinations
   with zero, one and four elements selected. Treat the intermediate
   stroke clipboard and Paste all as IMM extensions.
3. [x] **Direct copy after changing tools.** In Quill the timeline
   retained both stroke copy buttons with no selection and with
   Paint active. Select one stroke at 0, switch to Paint, step to
   blank frame 5 and copy the selection to the current frame.
   Deselect and Select all at 5 confirmed one stroke. With this
   stroke selected, switch to Paint again and copy to all frames.
   Select all separately at 0 and 2 now reported two and four strokes,
   up from one and three. See the earlier checks on the residual
   selection indicator after copying to all frames.

   IMM VR now keeps To frame and To all on the paint timeline across
   tool changes. They use the current selection and remain disabled
   without an eligible source or destination. With Selection active
   and no selected strokes, a populated clipboard still offers
   Paste all. Reviewed the selection and copy paths and compiled
   the runtime and sample assemblies.

These classifications cover the controls checked. They do not rule
out another way to perform these actions in Quill.

**Controller and timeline comparisons**

1. [x] **Controller routing** (`8bd01ad3`, `393b7f12`, `fb7e9176`).
   The earlier hand-swap check verified controller roles. The transform
   guide describes scaling by changing the distance between hands. In
   Quill, a free two-hand grip scaled a selected stroke as the hands
   separated. With Animate duplicate enabled, simultaneous ALT and grip
   on the selection produced a transformed copy and advanced one frame.
   See the gimbal and timeline checks below for constrained drags,
   neighbouring keys and distance. The checks below cover frame stepping
   and blank insertion across hand swaps and on return from Preview.
   In IMM the pointer tests the current projected grip position and
   retains the captured control during the drag. The detailed comparisons
   below cover both grips, hand changes, frame shortcuts and the gimbal.
   Headset checks remain on the VR artist checklist.
2. [x] **Timing and looping** (`980a2560`, `3560edfe`, `56bea097`).
   On 29 December toggle Loop at frame 4 on a six-frame paint layer
   in Quill. The timeline showed the next pass at 6. Saving changed
   the paint implementation's `MaxRepeatCount` from 1 to 0 and
   wrote no Loop animation key. The IMM guard for an uneditable
   Loop channel checks native edit support in
   `iValidateAnimationKeyTarget`. It is not a separate Quill lock.
   See **Drawing keys, holds and linked exposures** for the
   single-drawing Loop check and the extra IMM frame commands.
3. [x] **Locking the active layer.** In Quill on 29 December locking
   a top-level paint layer selected Root. Locking a nested paint
   layer selected its group. Unlocking kept that group selected.
   Reselecting the child and locking the whole group selected Root.
   Tapping the locked child name did not change selection. Touching
   its track scrubbed to 1 then 6 without selecting it.
   IMM VR now selects the locked branch's parent, clears its picked
   clip and keys and allows scrubbing without targeting locked rows.
   Checked the row binding, grip and touch paths and compiled both
   assemblies. Desktop behaviour is unchanged.

**IMM safeguards and storage**

1. `108d7b15` and `80394779` check undo capacity before copying frames
   or creating a destination layer. `56efb6d6` also checks deletion cost.
2. `8b39a1ab` and `79e41fee` clean up a rejected transfer and preserve
   Redo during provisional layer creation.
3. `8056c7bd` and `747dc7f8` reduce history storage for erased and faded
   strokes. These storage choices establish no Quill interaction rules.

#### Switching hands and leaving Preview with the frame stick held

Live Quill check on 26 December 2026, paused at 24 fps with a paint
layer selected. Compare `SelectHand` in `ImmLiveEditHelp.cs` and
`ResetFrameStick` in `ImmLiveEditExposures.cs` (`8bd01ad3`).

1. [x] **When the panel switches.** In Settings, checking Left handed
   left the panel on the left controller. Pressing Save moved it to
   the right controller. Unchecking and saving reversed this. On 27
   December the unsaved choice survived a trip to Timeline and back
   with the panel still on the original hand. IMM now stages the choice
   on Settings and switches hands and resets the frame stick on Save.
   Checked the callback and compiled the scripts.
2. [x] **Held horizontal input.** Starting at frame 0, hold the right
   stick to the right before pressing Save to switch to left-handed
   drawing. Keep holding after the panel switches. Quill stayed at 0.
   After centring, a fresh rightward press advanced the playhead.
   In the reverse direction the left stick held through Save left the
   playhead at 5. A fresh press in Settings advanced it to 9. Fresh
   presses also worked in Settings with the other layout. This supports
   IMM waiting for release on a hand swap.
3. [x] **Held upward input.** On a paint layer with a blank at 1,
   hold the new panel hand's stick up through Save. The switch to
   left-handed drawing left the timeline at 1 without adding a drawing.
   Centre the stick and flick up. Quill inserted a blank at 2. The
   reverse switch with the stick held left it at 2. A fresh flick added
   a blank at 3.
4. [x] **Leaving Preview.** In the right-handed layout, enter Preview
   from the timeline. Hold the panel stick right, exit with B on the
   drawing hand and keep holding. Quill stayed at 0, as it did when
   exiting with the stick at rest. After centring, a fresh press
   advanced to 1. Repeat with the stick held up on a new paint layer.
   No blank appeared until the fresh flick, which inserted one at 1.
   This supports the reset in `ImmLiveEditStoryPreview.cs` (`8bd01ad3`).
   These checks establish what happened with sustained inputs. They do
   not distinguish a required return to centre from a delay, or establish
   thresholds and repeat intervals.

#### Make Pivot Origin on keyed layers and groups

The [transform guide](https://quill.art/tutorials_transform.html)
describes moving a pivot and resetting a transform. To check the
separate Make Pivot Origin command on 26 December 2026, set the
timeline row as the Transform Object with no stroke selection. When
the camera was the target, the panel omitted the pivot commands.

1. [x] **Paint layer with a transform key.** Add a transform key at
   frame 3. Use Next key to select it. Move the X pivot away from
   the stroke with the index trigger. Quill enabled Make Pivot Origin.
   Pressing it kept the stroke and pivot in place and disabled the
   command. Reset Pivot centred the pivot on the artwork and enabled
   the command again. After returning to the timeline, Next key still
   found the transform key at 3. On 27 December repeated on a
   translated paint layer with keys at 3 and 8. Both remained and
   the off-centre pivot followed the artwork at both frames. IMM
   now transforms the native keys in the same revision as the strokes
   and pivot. A Windows WARP test verified both key values before
   and after presentation, their times and curves and the reverse
   change. Compiled the editor scripts. Rotating interpolation in
   Quill and the complete gesture in IMM VR remain unverified.
2. [x] **Group with a painted child.** Quill showed the command for
   a group with Sequence on and off. After moving the pivot and
   pressing Make Pivot Origin the button stayed enabled. With Sequence
   off, translate the group, press Make Pivot Origin and then Reset
   Transform. The child returned to its original position. This check
   did not demonstrate a permanent change of group origin. On 27
   December, moved the pivot, pressed the highlighted command on a
   sequence group and undid once. Undo reversed the pivot move.
   The paint child's command disabled itself and had a separate
   undo step. No group rebase was established. Keep IMM paint-only.

#### First stroke after opening Editor UI

1. Enter Play with no startup file. Before opening a panel or changing
   layers, check that Untitled has a valid paused clock at frame zero,
   Paint selected and its first drawing visible. A loaded document alone
   does not prove playback has evaluated it.
2. Draw and release a freehand stroke. Read the presented drawing back
   through the native stroke API. A new project should have one stroke
   without needing to select a frame, press Play or toggle visibility.
3. On 31 December, desktop Play reproduced the hidden document and the
   missing frame-zero visibility key. After both fixes, 12 synthetic
   poses through the scene's paint handler produced one native stroke
   with 12 points at revision 1. Repeat with tracked controllers in XR.

#### Freehand brush pressure and stroke ends

1. [x] **Pressure.** On 30 December in Quill, paint six 32 cm strokes
   with a 10 mm brush radius and Press width. Trigger pulls of 20, 35,
   50, 65, 80 and 100% gave interior widths of 0.035, 0.554, 1.696,
   3.460, 5.848 and 10 mm in the saved drawing. These agree with IMM's
   squared response above 15%. Drop from full pressure to 15% and
   squeeze again while moving. Quill saved two strokes. At 15.1% it
   saved one. Fixed width also split at 14%. IMM now uses the same
   15% boundary on press and release for freehand Paint. Checked source
   and compilation. Repeat with physical triggers in the headset.
2. [x] **End profiles.** Draw a 50 mm path at 2.5 mm intervals with
   a 10 mm radius. In Quill the cylinder, ellipse and cube ended at
   zero width on the first and last samples. The flat ribbon kept its
   width. On the three rounded brushes the first five widths were 0,
   6.614, 8.660, 9.682 and 10 mm. At half pressure the cylinder used
   the same rounding distance with narrower points. On an 8 mm path
   with five evenly spaced samples the two rounded ends overlapped,
   leaving 6.4 mm at the centre. No end extended beyond the sampled path.
   IMM applies both end profiles to freehand paths of four or more
   samples. Unity Edit mode replay used 29 saved Quill marks across
   all seven shapes with fixed or pressure width. The 584 input positions
   survived unchanged and the preview and finished point widths agreed
   with the reference within 0.001 mm. This checks geometry before export.
3. [x] **Very short input.** Match measured freehand sampling and Line
   direction. Keep the requested stationary Line stamp described below.
   Natural trigger pulls in a headset remain unchecked.
4. [x] Compare automatic taper at different drawing speeds, sample
   spacing, pressure and brush sizes. See **Freehand Auto taper**.

#### Freehand Auto taper

Compare the saved width and opacity for ordinary Paint in Quill
(30 December). The elapsed time between accepted positions explains the
profiles within the timing variation of the input. Use a linear ramp
of about 200 ms at each end and multiply the two factors.

1. Repeat a 320 mm path with 41 positions over 2.8 and 11.3 seconds.
   At 8 mm the radii were 3.41 and 9.80 mm with a 10 mm brush radius.
   The rounded end also affects this point. Increasing the step to
   32 mm at the faster cadence gave 3.47 and 6.95 mm at steps one and
   two. Half trigger pressure did not change the Auto-only profile.
2. With a 6.30 mm radius and approximately 69 ms between positions,
   opacity rose through 0.347 and 0.694. The radii were 2.19 and
   4.37 mm. A four-point stroke reached only 0.241 opacity and a
   five-point stroke reached 0.482. Reversing direction mid-stroke
   did not restart the ramp. Holding still at the end did not extend it.
3. With Press + Auto on both channels and half pressure, the plateau
   was 1.07 mm and 0.170 opacity. Apply the timing factors to the
   pressure-adjusted values. Preserve the original sample positions.
   Line and animated trails are outside this comparison.
4. Unity Edit mode reproduced the four- and five-point peaks, the
   11-point ramp and the half-pressure plateau at the stated precision
   using 69.44 ms intervals. A 278 ms interval restored full strength
   by the second point. These checks supplied sample times directly.

#### Brush orientation during Paint and Line

1. [x] Compare saved Quill strokes at fixed wrist angles and during a
   quarter turn (30 December). With the aim pose at identity, ribbon
   and ellipse normals in project space were (0, -0.564642, -0.825336).
   They stayed the same for horizontal, vertical and diagonal motion.
   Rotating 90 degrees about X produced (0, 0.825336, -0.564642).
   The intermediate samples followed the wrist throughout freehand Paint.
2. [x] Repeat the quarter turn with Straight Line. All 90 saved ribbon
   points used the final orientation. Apply the current angle to the
   whole line while dragging. This check covers orientation only.
3. [x] In Unity use the aim axis tilted down by 0.6 radians, accounting
   for the document's Z reflection. Preserve the wrist normal in the
   drawing. Where it is parallel to the path, store the preview's
   fallback so the stroke has a defined orientation after release.
4. [x] Compare the Edit mode ribbon mesh and committed points during
   a quarter turn. Both Paint and Line reproduced the measured normals
   within 0.000001 per vector. For circle, ellipse, ribbon and square,
   compare the mesh with the native basis calculation using committed
   points on twisting and parallel paths. Vertex differences were under
   0.000001 m. This check excludes native packing, display in a headset
   and reopening a saved project.

#### Animated brush during playback

The [Paint guide](https://quill.art/tutorials_tools.html) ties duration
to playback. The [Timeline guide](https://quill.art/tutorials_timeline.html)
distinguishes drawings, holds and playback ranges. Compare the following
saved Quill drawings from 30 December at 12 fps.

1. [x] At 0.88 s duration, move 10 mm per sample with half pressure
   and rotate the wrist through a quarter turn. The first visible
   drawing had four points. The trail grew to eleven, then dropped
   the oldest point as another arrived. Radius reached 1.70 mm with
   a 10 mm brush. Positions were controller samples and the normals
   followed the wrist. A 0.1 s trail at this slow input cadence left
   no stroke. This does not predict headset sample rates.
2. [x] Check width and opacity Auto. At approximately 83 ms per
   sample the first four points had opacities 0, 0.35, 0.35, 0.
   Once the start moved, the first interior opacity was approximately
   0.47 at 0.88 s and 0.77 at 0.54 s. Use a 200 ms ramp initially,
   then one fifth of the trail duration at each end.
3. [x] Loop a two-second working range during the gesture. The trail
   continued from frame 23 to 0. Revisiting frames 4–8 added a second
   stroke alongside existing marks. A single-drawing layer retained all
   18 samples across 1.2 s with duration 0.54 s. An animated pass
   reaching the open final hold stopped extending the last drawing.
4. [x] On release keep the tip fixed and shorten the trail on subsequent
   drawings. With 0.54 s duration the final seven points became six,
   five and four. Stopping playback early cut this short. Starting
   another stroke after one idle sample also stopped the first tail.
5. Unity Edit mode at 12 samples per second reproduced the four-point
   minimum, seven- and eleven-point windows and Auto opacity values above.
   On a 24-frame range, frame 23 had seven points and frames 0–2 had
   six, five and four with the same tip. Finishing early cleared the
   preview and left the next pass empty. These checks exercised the
   managed drawing and timeline methods. Check rapid retriggering through
   native commit, live playback timing and visual appearance in a headset.

#### Taps and short drags in Paint and Line

On 30 December, compare the cursor while pressing, the mark after moving
the controller away and the saved Quill drawing. These controlled paths
establish how Quill responded to the supplied positions. They do not
measure the frequency or magnitude of involuntary movement in a headset.

1. **Paint samples the path.** Stationary presses from 13 to 763 ms
   left no visible mark. Three distinct positions spanning 4 cm produced
   no saved stroke over either 41 or 748 ms. Four over 81 or 1,097 ms did.
   A smooth 4 mm drag produced four saved points. A 1 mm oscillation
   in each direction could also leave a stroke. A straight 1 mm drag
   did not. A single distance between press and release cannot explain
   the result.
2. **Spacing follows the hand.** Supply 17 positions. At 0.99 mm per
   step Quill saved nine points. At 1.01 mm it saved all 17. This held
   at brush radii of 10 and 5.13 mm. At double scene scale the counts
   were unchanged and the saved spacing halved. IMM accepts a freehand
   sample at least 1 mm from the previous accepted controller position.
   Preview and commit require four samples before any generated points
   are counted. This rule applies to ordinary Paint only.
3. **Line uses the final displacement.** With a 20 mm cube brush,
   moving 0.5 mm horizontally, vertically or diagonally produced a
   20.7 mm line aligned with that movement in each case. With Paint
   the same three gestures left no stroke. A Line excursion of 10 mm
   returning exactly to the start also left no visible mark.
4. **Exact coincidence.** The cursor could remain visible during a
   stationary press. With identical endpoints the saved Line records
   contained nonfinite coordinates, including when rotating the wrist
   in place. Do not treat this as a valid stamp. IMM deliberately
   provides the requested centred stamp for a stationary Line tap.
   Any nonzero displacement orients the line. Returning to the origin
   after extending a line cancels it.
5. **IMM Edit mode check.** The 17-position paths produced nine and
   17 samples respectively. The stroke preview stayed hidden for one to
   three samples and appeared at four. A 0.3 by 0.4 mm diagonal and a
   0.001 mm horizontal displacement oriented the cube along the supplied
   direction. A stationary Line produced a centred 20 mm mark and a
   retracted 10 mm Line cancelled. These checks exercised the gesture
   methods directly, without tracked controllers.

#### Moving the scene while painting

On 30 December, repeat with the Brush in Quill before and after saving
Left handed in Settings. Hide the panel and grip empty space with the
non-dominant hand. The drawing hand stays available.

1. [x] **Brush.** Move the scene 12 cm right while moving the brush
   12 cm down. Returning the scene to its starting position revealed
   a diagonal stroke down and left. This worked in both hand layouts,
   including starting the stroke before grabbing with the right support
   hand. IMM keeps new samples in the original drawing space and moves
   the preview with the scene. Unity Edit mode replay in both layouts
   gave a displacement of 12 cm left and 12 cm down. The preview tip
   coincided with the brush and the preview transform reset afterward.
2. [x] **Drawing stick.** With the scene held 8 cm higher, left and
   right on the drawing stick undid and restored the last stroke in
   both layouts. With the left drawing hand, pushing up while the right
   grip was held made the next stroke thicker. IMM keeps the brush
   stick available during support-hand navigation.
3. [x] **Frame stick.** In both layouts, step to frame 1. Hold the
   drawing-hand grip and push the other stick right. Quill stayed at
   frame 1. IMM continues to suppress frame shortcuts during navigation.

These checks cover Brush and empty-space navigation. Object grips,
two-handed grabs and UI drags retain their existing input ownership.
Verify input delivery, history and completed strokes in the headset.

#### ALT and grip on strokes and layers

The [transform guide](https://quill.art/tutorials_transform.html) describes
ALT duplication. On 30 December, use the right grip and left trigger in
Quill with a selected horizontal stroke and a vertical reference stroke.
Repeat with Auto select transform object set to Layer.

1. [x] **Timing.** Start ALT with the grip or release ALT partway through
   a 15 cm drag. Both produced a copy. Starting ALT partway through or
   releasing it just before gripping moved the original. At 49% or 50%
   trigger pressure the selected stroke moved. At 51% it copied. The
   layer also moved at 50% and copied at 51%. IMM samples pressure above
   half at grip start, with button fallback on digital-only devices.
2. [x] **Copy in place.** Hold ALT and grip without moving, release, then
   move the result without ALT. The original remained underneath for both
   a stroke and a layer. With Animate duplicate transform selection on,
   a stationary ALT grab of the selected stroke advanced frame 0 to 1.
   IMM sends stationary copies through the same edit as a dragged copy.
3. [x] **Empty space.** Start the ALT grab beyond the selected stroke
   and its gimbal. Both strokes and the grid moved together. IMM routes
   the missed grab to navigation. Checked IMM source and compilation.
   Full VR input and undo checks remain on the artist checklist.

#### Adding a second grip to a gimbal drag

The [transform guide](https://quill.art/tutorials_transform.html)
describes axis handles and scaling with hand separation. The following
transition was checked in Quill on 26 December 2026 with one selected
stroke, another stroke as a fixed reference and the right drawing hand.

1. [x] **One grip.** Grab the X arrow. Move the drawing hand 6 cm
   horizontally and then 6 cm vertically. The selection followed X
   and ignored the vertical movement. This established the constraint
   before testing the second grip.
2. [x] **Two grips.** Keep the drawing hand still, add the other grip
   and move that hand away and back, then closer and back. The selected
   stroke grew and shrank, returning to its original size at the starting
   separation. Its angle also changed. The reference stroke stayed fixed.
   Releasing the second grip restored X-only motion for the same drag.
   Repeated on 27 December with the same hand paths. With the panel
   attached and visible the second grip had no effect. Pinned or hidden,
   the second hand scaled and rotated the selection without stick input.
   Also confirmed the transition on a paint layer with the panel hidden.
   On 30 December, with the panel hidden, grab a bent stroke with the
   right hand and add the left grip 46 cm away. In Quill, tilting the
   span 30° and rolling both wrists 30° turned the stroke about 60°.
   Opposing the turns cancelled them. Rolling one wrist 60° turned the
   stroke about 30°. A separate reference stroke stayed fixed. Targeting
   the paint layer instead moved both strokes, with a 15° tilt and 15°
   wrist turn producing about 30° of rotation.

   Start on the X arrow and move 5 cm right and 7 cm up. Only X moved.
   Add the support grip and repeat the combined 60° turn. Release the
   support grip and move 5 cm up. Quill resumed along the rotated X axis.
   IMM now shares the free rotation calculation across scene, selection,
   layer and joined gimbal grabs. Unity Edit mode replay reproduced the
   angles and resumed without a jump, moving 2.17 cm right and 3.75 cm up.
   Check routing in IMM VR and which stick, if any, Quill accepts with
   both grips held.
3. [x] **Visibility.** Quill hid the manipulator during the X drag
   and showed it again on release. Confirmed on selection X and Y
   and layer X on 27 December. IMM skips drawing during object grips
   and retains the trigger pivot preview. Planes and rings share this
   code but were not individually tested in Quill.

#### Timeline grip targets

The [Quill timeline guide](https://quill.art/tutorials_timeline.html)
describes selecting clips and keys by touch and grabbing while hovering.
These 26 December 2026 checks used the drawing hand, a paint layer
starting at 0 and the opacity channel at 24 fps. The IMM comparison is
from `ImmWorkspacePointer` and `DragLayerKey` in `ImmLiveEditLayerKeys.cs`.

1. [x] **Selected key versus neighbour** (`e0f94819`, 21 December).
   Place opacity keys at 3 and 4. Select 4 with key navigation and grip
   it near the panel. Dragging right moved 4 to 9 while 3 and the clip
   start stayed put. Select 3 instead and grip 4 at the same point.
   The clip start moved to about 5 and both keys moved to 8 and 9.
   Selecting 4 and gripping 3 also moved the clip. On 27 December
   repeated without any selected key at 6. This also moved the clip.
   Next Key selected 6 and the same grip moved just that key. The
   playhead stayed at 6 and, after stepping to 2, Undo and Redo left it
   at 2. A grip moved transform key 19 past the range end and replay
   stayed at 17. IMM VR now selects a key on Previous/Next, routes
   an unselected hit to the underlying clip and keeps time fixed on
   key moves and replay. Checked the grip/clip and selection restore
   paths and compiled. Covers Transform and Opacity. For ALT see item 4.
2. [x] **Distance** (`393b7f12`). A close grip moved a clip. With
   the hand about 22 cm farther from the panel, neither the same lateral
   position nor lining up the tip visually with the row moved it. A
   close grip moved it again. The same checks on a selected opacity
   key left it at 3 at a distance and moved it to 8 up close.
   On 27 December a selected transform key followed a close grip.
   Repeating the motion 4 cm and 10 cm farther back left the key still.
   Returning close moved the key again. A neighbouring clip grab
   likewise worked close and failed 6 cm and 18 cm farther back.
   IMM now starts clip and key grips inside the existing panel hover
   area and follows the gripping tip. Reviewed both hands' routing and
   compiled. The exact Quill cutoff is unknown. The ruler and divider
   keep their existing behaviour.
3. [x] **Crossing between keys** (`393b7f12`). On 29 December at
   24 fps pin the timeline, select opacity key 4 via Next, start
   over 3, move to 4 and continue dragging right. Gripping before
   crossing moved the clip. Gripping after crossing moved only 4.
   Reversing the crossing reversed the outcomes. With the position
   change and grip submitted together the destination won five
   forward and two reverse trials. Earlier simultaneous trials
   varied. This establishes which target to retain once grabbed,
   without assuming an exact sampling order for physical input.
   IMM's `TryStartControlGrip` uses the current hit on press and
   captures the control. No extra delay or change needed.
4. [x] **ALT and grip on selected transform and opacity keys.**
   The guide describes ALT duplication during a key drag. On a
   single selected opacity key at 3, holding ALT before gripping,
   pressing it after gripping or pressing it midway through the drag
   each left one key at 8. From zero, Next key went straight to 8.
   Starting ALT and grip together at full or partial trigger pressure
   also moved that key without leaving a copy.
   A single transform key also moved from 3 to 8 without a copy.
   As a control, select opacity key 3 with Next key and touch key 6
   with ALT held. Both keys highlighted together, confirming that
   Quill recognised ALT for multi-selection. Keeping it held through
   the grip moved the pair to 8 and 11. Releasing and pressing ALT
   again before the grip produced the same result. Next key from
   zero skipped the original positions in both trials.
   On 27 December, with the panel pinned, gripping
   transform key 4 with ALT moved it to 6. Releasing ALT just before
   the grip ended also left no copy.
   Filling the key clipboard before ALT-gripping a selected transform
   key also moved the key without leaving one at the source.

   On 29 December at 24 fps, pin the timeline, create a transform
   key at 3 and select it using Next from 0. Hold the left trigger
   before gripping the marker and release it after the grip. Both
   left and right grips moved 3 to 7. Next from 0 went straight to
   7. A left grip without ALT gave the same result. Repeat on
   opacity with the left trigger and left grip together. Next again
   skipped 3. Copy at 7 and Paste at 3 left a marker at each time.

   IMM follows the observed app for these two VR tracks. ALT touch
   selects multiple keys and either grip retimes them with the same
   movement limits, preview and history as a plain grip. Use Copy
   and Paste to duplicate. This differs from the [timeline guide](https://quill.art/tutorials_timeline.html)
   and in-app button guide. Other channels, desktop, layer and
   stroke gestures are unchanged. Reviewed the selection, drag and
   undo paths and compiled the runtime and editor sample assemblies.
   The live controller comparisons were in Quill.
5. [x] **Copy and Paste keys.** In Quill on 27 December, Copy on a
   selected transform key at 2 and Paste at 8 produced an unselected
   key. Undo and Redo from 1 kept the playhead at 1. Opacity 2 to 7
   behaved the same from 4. Gripping a newly pasted opacity key moved
   the clip until Next key selected it. Select all and Copy on opacity
   keys 1, 2 and 7, then Paste at 8, produced keys 8, 9 and 14.
   Undo and Redo from 3 stayed there. Next key from 7 found no later
   key after Undo and found 8 again after Redo. IMM now clears key
   selection on spatial transform and opacity Paste and leaves history
   at the current time. Child stamping uses a separate focus rule.
6. [x] **Paste onto existing keys.** In Quill on 27 December, set
   opacity at 2, 5 and 8 to 49%, 87% and 31%. Copy 2 and paste at 5.
   The value at 5 became 49%. In a separate pass, pasting three keys
   at 4, 7 and 10 retained the intervening keys at 5 and 8.
   IMM now replaces exact editable matches on VR transform and opacity
   Paste. Other channels and child stamping keep their previous rules.
   **Intentional Undo difference.** On both transform and opacity,
   Quill Undo after replacing 5 left Next from 3 going to 8, then
   Redo restored 5. IMM keeps the original keys in its history so
   Undo recovers the overwritten work, including the 87% opacity.

7. [x] **Reverse selected transform and opacity keys.** On 27 December
   in Quill, Select all on opacity keys at 2, 3, 5 and 8 moved the
   playhead to 2. Reverse kept those times and reversed the values and
   curve settings together. The curve from 5 moved to 3 without
   swapping easing direction. Frame 4 then read 55% between 100%
   and 49%. Repeating with four distinct curves confirmed the order.
   Transform keys at 2, 5 and 8 also carried their curves. Selecting
   only 2 and 8 exchanged their curves and left 5 unchanged.
   IMM now keeps each selected key's interpolation with its value
   on both tracks. Other channels retain their earlier rules.

#### Retiming selected keys

Live Quill checks on 27 December 2026, at 24 fps. The
[timeline guide](https://quill.art/tutorials_timeline.html) describes
selection, dragging and the two snapping modes. The limits below come
from moving keys on a paint layer starting at zero.

1. [x] **Stationary neighbours.** Select transform keys 2 and 5 with
   another key at 8. Gripping either selected key and dragging past 8
   stopped the pair at 4 and 7. Dragging left past zero stopped them at
   0 and 3. With only 2 and 8 selected, dragging right stopped at 4
   and 10, leaving 5 untouched. Moving just 2 also stopped at 4.
   On opacity, selecting 3 and 5 between 2 and 8 stopped at 5 and 7.
   IMM now limits a VR move to the tightest gap across the selected
   runs. Checked the four group results with `FindKeyShiftLimits`.
   If imported keys are closer than one frame, IMM permits movement
   apart without forcing an initial jump. This safeguard is unverified
   in Quill. Desktop edits keep their existing rules.
2. [x] **Frame snapping.** With frame snapping off, dragging 2 and 5
   kept their spacing at fractional positions near 3.5 and 6.5.
   A longer drag still stopped at 4 and 7 before key 8. With snapping
   on, repeating the shorter motion placed both keys on whole frames.
   IMM applies the neighbour limit independently of frame snapping.
3. [x] **Interpolation across a gap.** On transform keys 2, 5 and 8,
   select 2 and 8 and choose Linear. Visiting all three with Next key
   showed Linear at both ends and the existing curve at 5. Undo
   restored the two different original curves. IMM's `EditExistingKeys`
   sets only the chosen indices.
4. [x] **Selection during history.** Move 2 and 5 to 4 and 7. In
   Quill, immediate Undo selected 2 and 5. Redo restored 4 and 7
   unselected. Gripping 4 then moved the entire clip, including the
   untouched key at 8. Repeated with a single key and a pair moved
   one frame, and with opacity keys. After stepping away from the
   move, Undo and Redo kept the new time and left the keys unselected.
   Choosing the untouched key at 8 before Undo kept it selected.
   Changing interpolation kept the selection through immediate Undo
   and Redo, but stepping away first kept it cleared. IMM now follows
   the active selection on these VR edits. Reviewed the history and
   refresh paths and compiled the Unity scripts.

5. [x] **Sequence loop.** In Quill set a sequence to loop at 5,
   add transform keys at 1 and 3 on a new paint child, then select
   both. Dragging right past the loop stopped at 3 and 5. Next key
   from zero visited 3 and then 5. Grabbing the later key on a fresh
   child gave the same positions. IMM now limits the shift using the
   last selected key on each row. Checked the shift calculation with
   a five-frame loop and compiled the editor scripts. On the second
   Quill trial Undo showed just the endpoint marker, so this comparison
   covers the move only. IMM retains both keys for Undo.
6. [x] **Snapping to other tracks, Transform and Opacity.** On 29
   December in Quill at 24 fps, pin the timeline, turn off frame
   snapping and compare identical grips with [clip snapping](https://quill.art/media/tutorials_timeline/timeline_options.png)
   off and on. Start two paint layers at zero with a key on one at
   frame 4 and the other at 7. Drag the latter key or its clip start
   in small increments across 4. Both passed through the marker
   without snapping for both channels. Move the upper clip so its
   **start** is near 4 instead. The lower key and clip now aligned
   to that edge. For example three opacity key drags landed at
   593, 595 and 597 pixels from the panel crop's left with snapping
   off and 594, 594 and 597 with it on. A wider time view also
   confirmed clip-to-clip snapping. These are relative positions in
   one view, not a universal distance threshold.

   IMM's VR Transform and Opacity modes now collect clip edges
   without adding other layers' transform and opacity markers.
   Kept the existing tolerance, frame snapping, other channels and
   desktop behaviour. Compared the target collection and drag paths
   in source. IMM headset comparison remains separate.
7. [x] **Regular group visibility.** Set child transform keys at 6
   and 8, trim the start of the parent group to 4 and drag both keys
   left. Quill allowed the keys to land at 0 and 2. The timeline
   showed faint markers before the parent started. Extending the
   group to zero revealed both keys. A separate drag moved a single
   child key from 5 to 1 while its neighbour remained at 7.
   IMM now uses the enclosing timeline for VR transform and opacity
   moves through ordinary groups and displays dim keys in hidden spans.
   Playback is unchanged. Compiled the scripts.
8. [x] **Hidden transform keys.** On 28 December 2026 in Quill at
   24 fps, create keys at 2, 6 and 8 on a paint child. Trim the
   ordinary group to start at 4. Check that the markers stay at
   2, 6 and 8. Moving the whole parent clip would shift all three.
   With the child clip selected, Previous from 8 visited 6 then 2.
   Next from 0 visited 2, 6 and 8. Delete on 2 made Next from 0
   visit 6. Undo restored the dim marker at 2.

   Touching the dim marker moved the playhead to 2 and dismissed
   the key controls. Selecting 2 with Next instead kept the controls
   active. A close grip on that selection moved just 2 to 4, both
   with the group starting at zero and with it starting at 4.
   Next confirmed 4, 6 and 8 after the hidden-key move.

   IMM now uses the enclosing clock for Previous, Next, Delete and
   gripping an already selected hidden key. A direct tap scrubs
   without enabling Delete. Stepping with a clip picked or explicitly
   selecting a key permits deletion. IMM keeps the toolbar in place
   so Previous and Next stay available. New samples, recording
   and playback retain the parent visibility checks. Opacity shares
   this interaction path. Only transform was exercised live. Compiled
   both Unity assemblies and checked the editor time mapping for eight
   ordinary group, nested sequence and non-spatial cases.

#### Drawing keys, holds and linked exposures

Live Quill comparison on 26 December 2026 at 24 fps, using zero-based
frames. The [timeline guide](https://quill.art/tutorials_timeline.html)
and its [animation controls](https://quill.art/media/tutorials_timeline/animation_options.png)
identify the commands. The frame ranges below come from exercising
those commands on a new paint layer.

1. [x] **Duplicate keyframe within a hold.** Start with one stroke at 0
   and a blank key at 5, Loop off. Duplicate at 2 and paint another
   stroke. Frame 1 still showed one stroke, 2–4 showed both and 5
   stayed blank. The playhead stayed at 2. IMM's Duplicate also splits
   the rest of the hold in `ChangeFrameTable` in `ImmLiveEditTimelineData.cs`.
2. [x] **Duplicate on a key and insert holds.** Duplicating again at
   key 2 placed the copy and playhead at 3 and shifted key 5 to 6.
   Insert frame before at 3 extended the previous drawing, moved keys
   3 and 6 to 4 and 7 and left the playhead at 3. After Undo, Insert
   frame after at 3 kept key 3, moved key 6 to 7 and advanced to 4.
   The IMM frame table operations agree in these cases.
3. [x] **Loop with one drawing.** On a fresh layer with one painted
   key, press Loop, then add a blank key. Quill repeated the drawings.
   On a fresh layer without that press, adding the blank key left the
   sequence unrepeated until Loop was pressed. IMM now allows Loop
   on a single editable slot. On 27 December checked the command
   path through `TogglePaintLoop`, including the existing guard
   for a read-only Loop key in `980a2560`.
4. [x] **Duplicate versus Unique.** On 29 December in Quill, hold
   ALT and press Duplicate keyframe at 2 between a painted key at 0
   and a blank at 5. A stroke added at 2 and another at 3 were both
   visible throughout 2–4. The original stayed at 0–1. In the linked
   project below, Duplicate at 7 isolated just 7 because 8 was already
   a different drawing. Duplicate at 3 changed both 3 and 4.
   IMM's Duplicate uses the same boundary. IMM's separate Unique
   command (`MakeFrameUnique`) replaces one stored slot even in the
   middle of a hold. Treat that command and its history seek as IMM
   extensions. The Quill controls checked did not offer that operation.
5. [x] **Shared references across a blank.** On 29 December save
   the three drawings in case 4 from Quill. In a separate test copy
   extend the frame list from `[0,0,2,2,2,1]` to
   `[0,0,2,2,2,1,0,0,1]`. Drawing 1 is blank. Open this copy in
   Quill and paint a stroke at 6. It appeared at 0–1 and 6–7 only.
   Quill saved all nine references unchanged. Duplicate at 7 and
   then 3, painting on each copy. Quill saved
   `[0,0,2,4,4,1,0,3,1]`. The native reader returned the identical
   frame list after converting that project with `QuillToImm`.
   IMM import appends the referenced drawing ID for each frame.
   `QuillPaintProject.SetExposures` maps repeated IDs back to the same
   index. The earlier IMM insert, save and reopen check also found
   that edits propagate across a blank for links and stay local for
   copies.

   **UI distinction.** The repeated reference was supplied in the
   test file. ALT with either grip on the drawing row moved the clip.
   On 27 December, copied one selected stroke from 0 to an empty
   drawing at 4, across a blank at 2. After adding a second stroke
   at 4, Select all reported two at 4, none at 2 and one at 0.
   This verifies an independent stroke copy into an existing drawing.
   Classify Set source, Insert link and Insert copy, including block
   insertion beyond the last drawing, as IMM extensions. No matching
   Quill authoring gesture was established for them.
6. [x] **Double, Reverse and Delete all frames.** In Quill on
   27 December, start with a painted key at 0 and a blank at 3.
   Repeat all frames twice at 4 moved the blank to 6 without moving
   the playhead. Undo and Redo at 1 moved the blank to 3 and back to
   6 and kept the playhead at 1. Reverse put the blank at 0 and the
   painted drawing at 2. Loop then repeated at 8. Delete all frames
   at 3 kept the first drawing (blank), confirmed with Select all.
   IMM's `RetimeDrawing` doubles each slot in place and `EditBlock`
   reverses the full slot list or keeps its first entry. The partial
   block Repeat command appends a block and is a different operation.

**Other projects.** The timeline guide distinguishes
independent drawing keys from holds. In 30 local version 1 Quill projects,
1,234 paint tracks had a nonempty frame list. Of these, 538 referenced
multiple drawings and 349 had consecutive repeats. After collapsing
each run of equal drawing indices, no track referenced an earlier
index again. This tests reuse across an intervening drawing within one
track, excluding playback repeats. It neither proves a format restriction
nor establishes which UI operations produced these files.

#### Evidence from the 23 December audit

The live comparison in `ed14e947` and implementation checklist in
`1e6e1386` preceded the 26 commits through `3702efc0`, including the
build trigger. These are the sources for that interval.

1. **Layer duplication** (`84f35d32`, `5345093a`, `e8443f96`). The
   original Quill checks duplicated a camera, viewpoint, model, picture
   and sound. Mixed-group restoration, copying vertex streams and
   availability checks were validated or implemented on the IMM side.
   Individual layer duplication does not establish mixed-group history
   behaviour in Quill.
2. **Mounted palette** (`1d6b0f94`). Artist feedback requested frame and
   loop progress on the panel hand. Keeping that readout clear of the
   attached panel addressed overlap in IMM. The dimensions and gap are
   IMM layout decisions.
3. **Sound and model controls** (`1f7138b8`, `77511137`, `b021160e`).
   Quill's [audio guide](https://quill.art/tutorials_audio.html)
   lists WAV, OGG and MP3. Its [model guide](https://quill.art/developers_models_in_quill.html)
   describes unlit and smooth lighting plus wireframe. These establish
   the choices available in the editor. Codec limits and standalone
   player defaults are separate compatibility decisions.
4. **Preferences** (`a96dc599`). The live Quill check found that Light
   and Dark applied immediately and the audio buffer offered 480, 512,
   960 and 1024 samples. IMM's audio restart timing is specific to its
   playback engine.
5. **Playback and platform work.** The remaining changes cover a plugin
   refresh, opt-in model playback, rendering costs, Draw In buffers and
   visual consistency between the brush preview and rendered paint.
   Their references are the [playback contract](../docs/playback-compatibility.md)
   and IMM's own rendered results. They provide no additional evidence
   about gestures or timeline semantics.

#### Creation workflow implementation

10. [x] Duplicate models, viewpoints, pictures, sounds and mixed groups.
    Copies own their assets, transforms and clip keys. Viewpoint copies
    leave Make default actions on the original. Copies within the undo
    budget restore together, including screenshots and picture projection.
11. [x] Show frame and loop progress below the attached palette. A fixed
    110 × 36 mm hand surface leaves a 4 mm gap to the palette and remains
    in place when switching, pinning or hiding pages.
12. [x] Add [model display](https://quill.art/developers_models_in_quill.html)
    and [sound import](https://quill.art/tutorials_audio.html) controls.
    OBJ references support Unlit, Smooth and Wireframe in the workspace.
    Story Preview uses the [native player defaults](../docs/playback-compatibility.md).
    Native hosts can opt into authored styles or skip model geometry at
    load time. Model renderer resources are created on first display.
    Sound import and reimport accept mono and stereo PCM16 WAV, Ogg Vorbis
    and MP3. FBX remains separate.
13. [x] Apply Light or Dark to the workspace and detached pages. Save
    stores preferences for future sessions. Reset settings restores
    editor defaults and leaves panel placement alone. Sound buffer
    selects 480, 512, 960 or 1024 samples for native audio on the next
    launch. The default is 512. UI sound and Test use Unity audio.

### VR artist workflow checklist

Get the common paint and animation workflows working end to end first.
Track remaining fidelity, performance and device checks separately.
Preserve familiar controller shortcuts and panel groupings. Use original
controls and artwork. Keep items open until the interaction is verified.

#### Scene interaction

1. [ ] Check free two-hand scene navigation in the headset against
   [Quill's working camera](https://quill.art/tutorials_transform.html).
   With grips 46 cm apart, tilting the span 30° or rolling both wrists
   30° separately turned Quill's scene 30°. Doing both together gave
   60°. Opposing them cancelled the turn. This held for simultaneous
   and staggered grabs. IMM now applies the span turn followed by the
   change in average wrist orientation since the grab began. See
   **Adding a second grip to a gimbal drag** for object transforms.

   With the hands stationary and both grips down, opposite rolls of
   89° each left the scene level. At 91° each Quill flipped the scene
   180°. Each controller alone gave the expected signed 91° turn.
   IMM follows the same shortest-arc midpoint across this boundary.

   Compared four landmarks per pose in running Quill with Unity Edit
   mode replay. Rotation differed by less than 0.09° across 53 moves.
   Tracing 30° and 60° loops with level wrists returned Quill to its
   starting orientation. IMM retained less than 0.001° of roll on both.
   Physical headset input and comfort remain unverified.
2. [ ] Avoid jumps on one-to-two-hand transitions, release, tracking loss
   and near-coincident hands. Preserve the optional yaw constraint.
   Navigation retains grip ownership when the hands come together or
   yaw has no stable direction. The next valid pose resets the baseline.
   In a left grip, both grips, right grip sequence with translation on
   each leg, the four final landmarks agreed within 0.1 mm between
   Quill and Unity Edit mode. Simulated missing grips, a 2 cm span and
   vertical hands under yaw lock produced no jump in the IMM transform.
   Physical tracking loss and input routing still need a headset check.
3. [ ] Audit both handedness layouts for triggers, grips, sticks, buttons,
   alternate gestures and conflicts between tools, UI and navigation.
   Repeat **Moving the scene while painting** with each drawing hand.
   Grip actions and the pointer use the same frame's aim and triggers.
   Repeat **ALT and grip on strokes and layers** in both hand layouts.
   Undo each stationary copy and check the timeline key gestures separately.
   Switching hands or leaving
   Story Preview requires centring the frame stick before editing again.
   Timeline grip drags suppress frame shortcuts until release.
   With the panel pinned or hidden, join a gimbal drag with the second
   grip, change hand separation, then release it and resume the drag.
   With the panel mounted and visible, check the original constraint.
   The non-dominant trigger remains available for multi-selecting keys
   while the drawing hand taps a pinned timeline.
   Saving the drawing hand in Settings moves the attached panel to
   the opposite controller and mirrors the controller guide. Button
   vibration follows the hand pressing the control. UI sound adjusts
   button clicks and dismissals independently of document playback.
   Enable Erase touch preview to highlight the stroke under the tip by
   resting a thumb on the drawing hand's A or X button. Press to erase.
   This requires a controller with button touch sensing and native stroke
   queries. With a selection, pressing deletes the selected strokes instead.
   Use Save in Settings to keep preferences between sessions. Reset
   settings restores defaults for this session. Save to keep them.
   Reset panels remains independent of the editor preferences.
   Gripping selected strokes during playback pauses at the hit and
   starts the move or ALT copy in that gesture. Empty-space navigation
   leaves playback running.
   With recording off, grip a targeted layer during playback to move its
   entire animation in one undo step. The preview follows the current
   pose. Releasing on a key still offsets all transform keys. An unkeyed
   layer gets one base transform without adding keys.

#### Painting

4. [ ] Close both ends of new strokes where appropriate. Check zero-width
   tips, flat and rounded profiles, short marks and pressure tapering.
   See **Freehand brush pressure and stroke ends** for the measured
   profiles, short marks and automatic taper checks.
5. [ ] Match brush shape and pressure response during drawing, after
   release and after saving and reopening the drawing.
   See **Brush orientation during Paint and Line** for the preview and
   committed data checks. Reopened drawings still need comparison.
   Paint, Line and pending taps now use the layer and parent opacity in
   the live preview. Animated brush strokes and held lines resample it
   when the timeline advances. Check translucent and keyed layers in VR,
   including a second pass over a looping drawing.
   View fade uses the authored direction on desktop and in the Android
   workspace with the updated native plugin, including earlier passes
   in a looping stroke. Compare front, side and back views during a
   stroke, after release and after reopening. In Android Story Preview
   the stroke should stay visible like standalone playback. Check that
   returning to the workspace restores the fade. For a wide stroke
   close to the headset, compare the two eyes before and after release.
   Live and edit previews now use the stroke centre for the fade, with
   a shared eye midpoint when stereo matrices are available.
   Move a selection spanning translucent layers with both ordinary and
   directional paint. Check the same strokes during Grab, Colorize and
   Thickness, including a change of exposure during playback. Moving
   and sculpting now apply each layer's combined opacity and each stroke's
   View fade. The stationary selection keeps its pulsing highlight.

#### Workspace

6. [ ] Pin the full panel in space from its upper corner. Replace the pin
   with a hand control to reattach it to the non-dominant hand.
   Pin and To hand have distinct icons at the top right in VR. Pinning holds
   the workspace at its current world pose until reattached.
7. [ ] Detach and reposition the panel by gripping its body anywhere.
   Grip near the panel with the drawing hand to lift it off the other
   hand or reposition a pinned workspace. Release leaves it in place.
   Either hand can reposition floating pages. On a pinned timeline the
   non-dominant hand can also grip keys directly. A timeline grip control
   takes precedence over lifting the panel. Check a grip while moving
   between adjacent keys. Both hands use the current tip position.
   A distant drawing-hand ray must not start a key or clip grip.
8. [ ] Let either hand operate floating UI, including direct offhand taps.
   Avoid painting or moving the scene through a panel.
   Approach the pinned panel from the front and touch it with either
   controller tip. The touching hand owns the button or slider until
   withdrawal. The drawing hand can also point and use its trigger.
9. [ ] Show the frame number and loop progress on the non-dominant hand
   independently of panel placement.
   A separate hand surface shows the timeline frame and active layer
   with the panel attached, hidden or pinned. Animated drawings also show
   their current slot and progress through the exposure table.
10. [ ] Pull a page out by its title bar, leaving the main panel in place.
    Grip the centre of a page title to lift it. The main surface returns
    to Colour, then Timeline, then Performance if earlier choices are
    already floating. A detached Timeline keeps its layer list, playback,
    frame and timing controls.
    Detached pages can be repositioned by grip and retain their state.
11. [ ] Keep several pages active together, including brush controls,
    camera view and the document's quick save action.
    Select Document, then grip its title and position the page alongside
    Tools, Colour or Timeline. The page shows the source, edit status,
    destination folder and most recent copy. Its position is saved with
    the other floating windows.
    New opens the frame-rate chooser. Save writes the current Quill project.
    Blank documents, imported IMM files and partial imports need a new project
    folder first. Save as adopts the new folder. Quick copy saves a timestamped
    project without changing the active project or clearing unsaved edits.
    Export IMM creates a separate playback file. Cameras and 3D models are
    independent optional extensions, both enabled by default. See
    [project and playback files](../docs/editor-projects.md).
    Open and Save as from a floating Document page use that same window.
    While a file dialog is open, other panels are disabled and a visible
    timeline continues to show playback progress. Quick copy needs no
    dialog once a destination is set.
    The [camera track](../docs/imm-camera-track.md) supplies authored shots.
    Spawn areas remain independent viewer entry points.
12. [ ] Return an individual page to its original panel with its close control.
    Use the detached page's × or select its original tab to dock it.
13. [ ] Restore floating panel positions across sessions and provide a way
    to recover panels outside the reachable workspace.
    Pin and grip release store positions relative to the initial headset
    location and horizontal facing in local preferences. Press Menu or use
    Tools → Controllers to toggle the controller guide. It opens in front
    of you and remains visible while painting or hiding the panels. Toggle
    it off and on again to bring it back into view. Settings → Controller
    guide on startup controls whether it opens at launch. Reset panels
    returns detached pages and clears the saved arrangement.
14. [ ] Make Quit discoverable in VR and handle unsaved changes.
    The main panel keeps Document, Open and Quit in reach. Quit asks for
    confirmation. With unsaved edits, Save leaves the editor open after
    saving. Discard edits and quit exits.

#### Second headset review

1. [x] Keep page shortcuts along the bottom. Bring the controller tip to the
   title until it highlights, hold grip, move and release to place the page.
   The same gesture moves a floating page. Distant rays leave scene grabs free.
2. [x] Keep labels alongside CC0 vector icons on Tools, Colour, Timeline,
   Document, View and Settings. Source [CC0 Icons](https://cc0-icons.jonh.eu/).
3. [x] Tools → Wireframe shows the active layer's paused drawing with stroke and
   point counts and the triangle count of the editor preview mesh.
4. [x] Start blank VR documents with a grey background and visible floor grid.
   Existing files retain their authored background. The grid is a workspace overlay.
5. [x] Apply thumbstick scaling to held selections and duplicates grabbed by a transform handle.
6. [x] Draw and accept grabs on both ends of all three translation axes.
   Keep idle handles translucent and highlight the hovered or held handle at full opacity.
7. [x] Raise the selection, thickness and grab radius limit from 10 cm to 1 m.
8. [x] Share the width setting between Paint and Line when switching tools.
9. [x] Stamp a centred, brush-sized mark with a stationary Line tap.
   A line dragged out and then retracted still cancels.

#### Tools, Colour and Timeline

15. [ ] Keep the generous panel width, increase usable height and reduce
    crowding. Keep frequent controls in predictable positions.
    Timeline stays at 46 × 28 cm. Tools uses 43 × 34 cm with taller
    buttons and sliders, and Colour uses 43 × 37 cm with a square tone pad.
    These sizes follow each page when detached. The hand mount keeps the
    lower edge above the controller. Document, Open and Save use 37 × 26 cm.
    Transform uses 43 × 25 cm, Settings 37 × 15 cm and Quit 30 × 15 cm.
    The main panel adds 2.2 cm for one centred row of shortcuts.
16. [ ] Review page grouping and action placement in the headset.
    The row keeps icons and labels for Document, Settings, Perf., Tools,
    Colour, Transform, Monitor and Timeline.
    A dim shortcut returns its detached page to the main panel.
    Colour leaves the Selection shortcut, gimbal and grip transform
    targets available whether the picker is attached or floating.
17. [ ] Give the colour picker a square saturation/value area without
    stretching it when panel dimensions change.
    The tone pad uses the smaller of available height and remaining
    width beside hue and colour details. The controls are centred together.
18. [x] Keep playback and frame controls together and size the layer
    divider against the Timeline itself when other pages are detached.
    Verify reach and spacing in the headset.
    Extras beside Mute toggles camera outlines, viewpoint markers and
    positional sound guides in the editing view. Models, picture layers,
    audio and story playback keep their own visibility and mix settings.

#### Workspace page roadmap

1. [x] Make Transform and Settings independent pages with saved positions.
   Keep Transform in sync with the current selection and layer while painting.
2. [x] Expose authored cameras in Timeline and a detachable Monitor. A new
   camera starts at the current view with a 60° vertical lens at 16:9.
    Each camera has an editor-only body and field-of-view outline that stay
    visible with the gimbal off. Hide its layer to hide the marker.
   Transform the group or animate its keys normally. Step between cameras to
   change lens, aspect, default shot and cuts on the main timeline. Follow cuts
   uses the presented root clock. The preview has grid guides and a choice of
   resolution on the long edge. It renders while visible or exporting.
    Duplicate retains each camera's field of view and aspect ratio, including
    cameras inside a copied paint group. Existing cuts and the initial camera
    continue to point to the originals. Flatten excludes camera subtrees.
    This requires the v1 camera plugin. Headset rendering remains to be checked.
    Monitor → Export Current Frame saves the displayed shot without guides.
    Set In and Out on the main timeline, then use Monitor → Render Camera
    for a PNG sequence. Choose a fixed camera or Follow cuts and set the
    long-edge resolution in Monitor first. Rendering samples the timeline
    frame rate from In up to but excluding Out. It restores the playhead
    after completion or cancellation. Completed frames remain under Renders
    in the save folder. With sound layers, a completed sequence also writes
    one stereo 48 kHz PCM16 `audio.wav` covering the same range. The mix uses
    authored gain, opacity, clip timing and repeats. Session volume and
    mute/solo monitoring are excluded. Mono and positional mono are centred,
    and four-channel sound uses the omnidirectional channel. The decoded
    source budget is 128 MiB. Use a native plugin with sound capture support.
    Turn off Include sound for a silent render.

   Windows also offers **Render MP4** with the [bundled FFmpeg encoder](../code/ImmUnitySampleProject/Support/ThirdParty/ffmpeg/README.md).
   Play mode uses the project copy. Windows x64 builds containing Editor UI
   include the encoder and notices under `StreamingAssets/ffmpeg`. No installation
   is needed. Developers can override the executable with an absolute path in
   `IMM_FFMPEG`. The editor keeps the PNGs and optional WAV alongside `video.mp4`.
   The first shot determines the video dimensions. Shots with other aspects
   are padded to fit. Choose 1920 with a 16:9 camera for 1080p. Quest produces
   the same frame sequence and mixdown without requiring a video encoder.
3. [x] Performance shows current and sampled peak IMM draw calls and triangles
   for the last rendered view, active source channels and Unity allocations.
   Select a metric for guidance. Peaks accumulate while the page is visible.
   Memory and sound sample at 4 Hz. Unity allocation totals exclude the
   native plugin's direct allocations. They do not represent a scene budget.
   Enable Settings → Paint layer counts to compare visible drawings in the
   Timeline. Each row shows estimated draw calls, strokes and triangles at
   the playhead. A dash means there is no visible drawing. Calls count packed
   geometry chunks before camera culling and temporary selection masks.
   The Performance page shows the actual rendered totals. Layer counts need
   a plugin with GetPaintLayerCosts and are off by default.
4. [ ] Defer a dedicated Export page until the creation workflows are covered.

The static paint renderer supports transient per-drawing stroke masks.
It skips selected index ranges during a grip without changing saved strokes.
Adjacent ranges in a chunk coalesce. Fragmented selections may increase draw calls.

Native layer history can suspend and restore paint, viewpoint, model,
picture and sound layers, including mixed groups and nested sequences.
It retains child order, drawing handles and animation keys. Restoration
evaluates the subtree at the current parent time. Action keys are excluded.
Retained flatten pairs the original group with its replacement drawing.
Restoring the hidden side exchanges both subtrees in one publication.

Point at global FPS and move the tool stick up or down to step through
supported rates. A tap advances one rate. Desktop users can scroll the field.

Tap the transport clock to switch the readout and ruler together between
timecode (hours, minutes, seconds and frames) and zero-based frame numbers.
Zooming preserves the chosen units.

Drawing metadata now reports the first stroke's colour space and flipped flag
for edits that rebuild a drawing. Mixed formats still require per-stroke reads.

Updated 17 December 2026. Prioritise the work artists repeat while making
a scene. Paint a pose, refine it, create the next drawing, adjust spacing and
play it back. Return to those tasks after each change. Give priority to
corrections that remove friction in this sequence. Keep document operations
reusable by Open Brush.

### How to review a workflow

1. Start with the relevant [Quill tutorial](https://quill.art/tutorials.html).
   Follow the task as taught, including the starting selection, active layer,
   controller hand, trigger pressure, modifiers and shortcuts. Check the
   [button mapping](https://quill.art/tutorials_button_mapping.html) and the
   controls shown in the tutorial.
2. Compare the same action in Quill's UI and the Editor. Check what stays
   selected, what changes during a drag, what happens on release, how to
   repeat the action and what undo restores. Check both handedness settings.
   Where the documentation is ambiguous, confirm the interaction in Quill
   before treating an inferred behaviour as established.
3. Fix differences in existing interactions before adding parallel commands
   or extra panels. Use original code, visuals and assets. Keep local reference
   captures and simulator automation outside the public project.

### Creation priorities

Native paint layer history can suspend and restore a paint layer without
changing its layer ID, drawing handles or sibling position. Only published
layers participate in the scene and save operations. A history operation
can include source drawing edits on other layers for transfers. Discard
suspended entries when their redo history is invalidated. Detaching the
editor or unloading the document also releases them.
Use ImmAuthoring_GetPaintLayerHistoryBytes before a reversible deletion to
budget retained CPU drawing data, including unreferenced drawings. The
estimate excludes GPU allocations and allocator overhead.

Paint layer origin changes can use a single native revision. Queue replacements
for existing drawings of one paint layer first, then its base transform and
pivot together. The renderer publishes the coordinates after all drawing swaps
succeed. On keyed paint it transforms each key so the key transform
multiplied by the pivot stays constant. This preserves the inputs to
pivot-relative interpolation. The batch excludes explicit key edits,
timeline preview, drawing creation and unrelated layer properties.

Transform > Make pivot origin keeps the artwork in place across the paint
layer's frame table. It applies the inverse pivot to each distinct drawing
once, including linked holds, and resets the pivot to identity. Undo restores
the stroke coordinates, base pose and pivot together. The command requires a
paused layer with no stroke selection and a rigid pivot. It refuses edits
that exceed the undo budget. Keyed layers require a rebuilt native plugin.
The packaged Windows x64 DLL includes this change. Its key ABI checks
passed. Other platforms require a rebuild. Groups remain unsupported
in IMM. See **Make Pivot Origin on keyed layers and groups**
for the Quill checks.

In VR, rest the pointer over a control with help text for 0.6 seconds
to read its hint. Pressing, dragging or leaving the control dismisses it.

1. **Refine the drawing.** Start with the [painting and selection tools](https://quill.art/tutorials_tools.html).
   In VR switch between Timeline, Tools and Colour in the header. Tools
   and Colour each use the whole panel and show the active layer and frame
   below. Returning to Timeline keeps the selected track and zoom.
   Paint, Line and Colorize preview the active colour on a checkerboard.
   The same slider controls opacity, tool strength or optimization threshold
   according to the active tool. Changing tools restores the stored value.
   Selection shows a stroke count, selection scope, new-layer transfers
   and clipboard controls. Guides stay at the bottom of Tools.
   Short rounded Paint gestures grow from small dots to full brush width.
   Stationary Line taps stamp the brush shape. Flat ends, straight lines and automatic
   width taper retain their own profiles.
   Recolour and Erase now follow a continuous sweep across strokes. The
   gesture may start in empty space. Limit it to the active drawing or the
   visible members of a selection. Keep surviving strokes selected for the
   next pass. Preserve pressure, opacity restoration, removal of fully erased
   strokes and one undo per gesture. Grab binds points at trigger-down.
   At full Strength, points in the inner sphere follow the hand directly.
   Strength and distance from the centre scale displacement. Easing off
   the trigger keeps the same grip until release, including during playback.
   Thickness affects strokes throughout the sweep and builds while held.
   Paint and Line share size, colour and brush shape but keep separate
   opacity settings. Other tools remember their own size for the session.
   Move the dominant stick vertically while drawing to resize the brush.
   Paint keeps the size at each sample. Line resizes the whole pending line.
   Density 2× and 4× insert editable points along new strokes on commit,
   including animated exposures. Density defaults to 1×. For existing strokes,
   Selection → Subdivide inserts a midpoint per segment in one undoable edit.
   Both stop adding points at 8192 per stroke. The brush cross-section stays
   the same. Use Wireframe to inspect spacing before a small Grab.
   Paint cycles size and opacity independently through Fixed, Pressure,
   Auto and Press + Auto. Combined taper uses the pressure at each sample
   and fades over about 200 ms at each end of ordinary Paint strokes.
   The ramps multiply where they overlap. Straight lines bypass taper.
   Paint, Line, Selection, Grab, Thicken/Thin, Colorize and Erase start on a fresh pull above 15%
   when analog pressure is available. Freehand Paint ends at or below
   15%. Panel clicks use the digital button.
   Selection samples the offhand trigger at the start of each sweep.
   Up to 70% replaces the selection, above 70% through 95% adds strokes,
   and above 95% subtracts them.
   Frame edits retain stroke selections on surviving drawings. An inserted
   blank frame hides the selection until its drawing is exposed again.
   Removing the last exposure drops just that drawing from the selection.
   The seven brush buttons pair the live stroke cross-section with a side
   view of the ends. Hover to read the shape name.
   Holding ALT in Paint temporarily highlights Line while keeping Paint's
   width and opacity. A line started this way stays straight through
   release. ALT on the dedicated Line tool snaps to the axes. Both ways
   of drawing lines keep playback running and place one complete line on
   the drawing visible at release, accounting for the layer pose. While
   holding a line, step with the panel stick or click it to play or pause.
   Releasing during a step waits for the destination drawing. Vertical
   frame edits remain disabled until release. Both ways of drawing lines
   distribute editable points along the full segment,
   so a later sweep can erase, recolour or sculpt the middle. The preview
   and saved stroke share the same points and rounded-end budget.
   When Colorize is active, State.json records which of the 14 blend modes
   to restore alongside the colour, strength and inner radius. Selection
   restores the all-layers setting. All frames stays local to the session.
   In Opacity mode Strength sets the target
   opacity independently of Paint. Use 100% to restore partially erased
   strokes or a lower value to fade them. The brush centre sets the target
   directly and the soft edge blends towards it.
   Erase previews the surviving ink before release. A gesture can remove
   whole strokes and fade others across several drawings in one undo step.
   History keeps the touched originals and the faded strokes at their new
   indices. Undo restores order and alpha. Only survivors stay selected. Untouched
   strokes stay in place without a full drawing snapshot. Point edits that
   exceed the undo budget stop before publication. Colorize,
   Grab, Nudge and Thickness replace the touched strokes in the preview too.
   During playback, leaving a drawing clears its temporary mask, keeping
   previews on other active layers intact. Older plugins use an overlay.
   RGB approaches one blend result per gesture. Erase builds up over
   time and can remove a stroke at partial strength. Playback divides elapsed
   time between crossed drawings. Strength is independent for Colorize,
   Erase, Grab, Thickness and Nudge. Thicken/Thin squares the remaining
   trigger travel above the threshold for finer adjustments with light pulls.
   Strength and elapsed time scale the change linearly. Nudge displaces points along the
   hand path. Nudge, Colorize, Erase and Thicken/Thin can span successive
   drawings during playback. A visible final hold remains editable for
   Paint and point tools without inserting a drawing or pausing playback.
   Grab binds points when each drawing appears under the hand and keeps
   those weights through consecutive holds of that drawing. On a return
   to an earlier drawing it binds against the edits already made.
   Each gesture has one undo entry. Repeated exposures
   share the strongest colour or erasure influence at each point. Masked
   Colorize, Erase, Thickness, Grab and Nudge keep playing across selected layers.
   Each layer visible at trigger down follows its own exposures until the
   clip ends or becomes hidden. Each drawing uses its own selected indices.
   Unselected frames advance the gesture without applying it.
   A Selection sweep during playback tests each drawing traversed between
   controller samples, even with All frames off. Paused stepping tests
   only the drawings actually visited.
   Spot Optimize replaces the affected strokes in the preview and restores
   originals if a longer sweep no longer simplifies them.
   Optimize simplifies points under the brush or across
   all drawings on the current layer or all unlocked layers. It skips linked
   repeats and rejects edits beyond the undo budget. Bulk scans run on the
   main thread. Quick delete acts on the selection or active drawing.
   Quick delete keeps playback running, including when the tip misses.
   With no selection, its tip skips fully transparent layers, erased
   portions of strokes and directional paint facing away from the viewer.
   The eyedropper uses the same stroke hit test across visible layers.
   With no selection it targets the drawing sampled at the button press.
   A selection spanning several drawings is deleted in one undo entry.
   The eyedropper also samples world-space 2D pictures with a matching
   native plugin. Capped cylinders, capped ellipses and rounded ribbons
   store their ends as stroke points. Line snaps to the workspace axes.
   Painting during playback follows the sampled layer transform. A single-frame
   layer keeps one drawing for the visible clip. A multi-frame layer splits
   the stroke at changes of drawing and carries the chosen brush duration
   across them. Holding the tip still lets the trail age without adding
   duplicate points. Motion resumes at the held position. If playback reaches
   a Stop during a stroke, painting continues on the exposed drawing until
   the trigger is released.
   The duration slider runs from 0.04 to 1.01 seconds with
   a 0.1 second default. Painting starts without stopping the transport.
   Colour > Add keeps up to 16 distinct RGB swatches for the session.
   Painting, undo and selecting a swatch keep the palette order intact.
   Colour > Background applies the current paint colour once. Subsequent
   brush changes leave the background alone. Undo, redo and Save copy
   include this document setting with a matching native plugin.
   Floor grid and Brush grid remain accessible on every tool, including
   Selection and Colorize. Brush grid draws 5 mm scene-space
   lines near the brush on surfaces in the URP depth texture, which can
   include other depth-writing objects. Painting or drawing lines with an
   active selection keeps the original strokes selected. The new ink stays
   outside the mask. The selection and custom pivot survive undo and redo
   of ordinary painting and animated strokes. To all clears the selection.
   Undo restores it and Redo clears it again.
2. **Make the next pose.** Follow the [paint layer workflow](https://quill.art/tutorials_timeline.html).
   Blank and Duplicate now split a hold at the playhead. On a key they
   insert a frame after it. The rest of the contiguous hold follows the new
   drawing. Previous key from a hold returns to the start of that drawing.
   Beyond the last stored frame, Blank and Duplicate hold the previous
   drawing across the gap and create the new key at the playhead. Hold
   extends the final exposure through that frame. A single undo removes
   the extension. Beyond the last stored frame the toolbar shows Hold.
   On an open hold, Delete frame (including ALT + stick down) deletes
   the final slot. Remove key is available if that slot begins a new
   drawing. Check both leave the playhead in place. Keep at least one
   frame. Frozen parents and completed finite repeats still block deletion.
   Repeating drawings edit the sampled slot. IMM's Unique requires a stored
   frame and breaks just the selected slot's link. Undo and
   Redo return to that occurrence even after scrubbing to a different one.
   Previous Drawing on an open hold returns to the start of its drawing,
   including frame zero on a single-drawing track.
   On a repeat, Previous Drawing seeks the original drawing key.
   Next Drawing looks ahead within the current pass. When an edit
   changes the length of the loop, locate the pass using the old frame count
   and the destination using the new count. For playhead frame edits, Undo
   and Redo of Blank, Duplicate, Insert before/after, Remove key and
   Delete frame preserve the playhead.
   Other edits that restore a saved tick only reuse that
   tick in the timeline where it was recorded. Extending a final hold
   keeps the new key at the playhead, including after a finite repeat.
   From a finite loop's final hold, navigate within the last completed pass.
   Previous Drawing counts back from the point each enclosing clip stopped,
   so waiting on a held pose does not shift the drawing's start.
   Flick the panel-hand stick left or right to step one frame. Rapid flicks
   and ±1f taps count from the latest requested frame, even when changing
   direction before a seek completes. Hold the stick to repeat after half
   a second. Ease back below 85% deflection to
   stop repeating and rearm the next flick, or reverse direction to step
   back immediately. ALT with a horizontal hold shuttles
   through larger intervals. Return to centre before changing modes.
   Hold up for successive blank drawings or down to extend a hold.
   Frame shortcuts continue to edit the active drawing with transform
   or opacity keys visible. Finish a grip, recording or sweep first.
   The full VR timeline keeps drawing or group controls in a separate row
   above the key controls. Opening Brush returns to the compact single row.
   Each insertion waits for the previous slot to be presented and has
   its own undo. ALT duplicate and remove fire once per flick.
   Remove key extends the preceding drawing through the gap. Remove frame
   also shortens the sequence by one slot. The timeline onion skin control
   cycles through one, two or three neighbouring drawings per side and All.
   Numbered ranges use earlier and later tints. All shows each other drawing
   on the selected layer once in its own colours. Thin strips indicate holds.
   Stepping within a hold reuses the onion skin. Returning to a linked
   drawing after another pose refreshes its numbered neighbours.
   While paused, View keeps the onion skin visible as you change Before,
   After or preview strength. Strength adjustments reuse the ghost mesh.
   Playback and other dialogs still hide the preview.
   While paused, use − and + beside FPS to change playback speed across
   all paint layers, including hidden layers. Frame slots stay in order.
   The clock, playback range and animation keys keep their times. Undo
   restores individual rates, including mixed-rate scenes.
   Grip the double arrow beside Zoom and drag to trade layer name space
   for timeline width. The visible time interval stays fixed.
   The VR timeline footer keeps onion skin, range and snapping controls
   with the Timeline when detached. Mute on the playback row restores the
   previous document volume when toggled off. Choose Beginning or Playhead before
   adding a paint layer, group or sequence.
   Timing shows the active slot and how many slots share its drawing. The
   frame picker uses the same one-based slot numbers. Timing is disabled
   without an editable frame. Loop still shows the active state of a
   read-only loop key but cannot toggle it. Insert a hold before
   or after the active slot to adjust the length of a pose. Delete all frames
   keeps the first drawing and returns the layer to a static pose.
   Double all frames and Reverse all frames keep the playhead fixed.
   Select Root in the main timeline to place Start (blue), Stop (red)
   and Loop (green) at the playhead. Grip a marker to move it or use the
   same copy gesture as other keys. Delete key removes the current marker.
   The outer transport arrows jump between Start markers or to the end
   or beginning of the active range. Stop and Loop do not intercept jumps.
   With panels hidden, the offhand displays the layer and local frame.

   **Review the story in VR.** From the root timeline, turn off Rec and
   choose Preview. Playback starts at the beginning of the live document.
   The editor hides its editing panels and guides and temporarily
   removes the work range and layer visibility overrides. The authored
   default viewpoint follows its animation and updates at viewpoint changes.
   Without a visible viewpoint, playback uses the editing view.

   1. Tap a viewpoint on the panel hand or aim and pull the tool trigger.
      Tiles show authored thumbnails when available, otherwise names.
      Y hides or restores the panel while playback continues.
   2. The strip above playback shows chapter progress. Use « to rewind and
      ‹ or › to skip chapters. A pauses or resumes, continues at a Stop
      and replays at a finite end.
   3. Use the back arrow or B to return to the paused editing playhead, workspace placement,
      range and layer visibility. Preview does not export or reload the file.
      Button names assume right-handed drawing. Left-handed mode swaps hands.
3. **Reuse and retime motion.** Select strokes, then use the
   [paint-layer toolbar](https://quill.art/media/tutorials_timeline/animation_options.png)
   even if you have switched back to Paint. To frame copies the
   full selection into the current drawing,
   including selected strokes already there. Other layers use their current
   placement. To all copies strokes from every selected source into each
   distinct drawing of the active layer, skipping only that drawing's own
   selected strokes. After To all, check that a grip or another copy
   cannot affect the source without reselecting it. Undo restores the
   source selection. Redo clears it.
   To frame, To all, Paste and Paste all reject
   copies over the undo budget before changing the drawing or clearing
   the existing history.
   Holds share each copy. For a sequence, use Timing → Edit frame block →
   For IMM's frame reuse controls, choose Set source, then Insert copy
   on the target layer. The sequence retains
   its spacing in frames. Insert link reuses drawings on the source layer.
   Both start one frame after the playhead. On an open hold they extend
   the last drawing through the gap. Timing edits and frame blocks
   remember the playhead's loop pass for Undo and Redo. Animated
   duplicate keeps the current playhead on replay.
   Whole-layer commands that keep the playhead fixed still do so.
   In the [Selection tool](https://quill.art/tutorials_tools.html), All frames
   and All layers work independently. Changing either scope preserves
   the selection. Switching the active layer also keeps selected strokes
   on their source drawings and preserves their world-space pivot. The
   new row becomes the destination for To frame and To all.
   ALT can add or remove hits within the new scope, while
   Select all replaces the selection without pausing playback. It takes
   the current drawings at the instant of the command unless All frames
   is enabled. Delete selection and the dominant hand's lower button remove
   the selection once per drawing. Undo restores the strokes without
   selecting them. Redo also leaves no selection. Oversized
   deletions leave the drawings and undo history intact.
   Erase, Recolour, Grab and Thickness act on selected drawings across
   frames when All frames is enabled. Colorize, Thicken/Thin, Subdivide
   and Erase preserve a surviving selection’s manually positioned
   selection pivot through the edit, Undo and Redo.
   With strokes selected, + Paint changes to + Move and runs Move to layer.
   Move and Copy to a new layer leave playback running through both
   layer creation and stroke transfer. Capture the sources and destination
   parent together at the time of the command. An animated parent may
   keep moving while the new layer is being created. Check the group's
   visibility and single-drawing limits up front. Finish the transfer into
   the new drawing even if playback has passed the end of the parent clip.
   Clear the selection first to create a blank paint layer.
   With native paint layer history, Undo removes the blank layer and
   returns to the previous row. Redo selects the restored layer. Initial
   placement at the playhead is part of this same undo step.
   Create, duplicate and delete each support one-step undo for paint-only
   groups and sequences without action keys, including nested sequences.
   Deleting a sequence requires retained history and sufficient undo space.
   The layer bar
   trash button deletes eligible groups and paint layers immediately when
   they fit the history budget. This estimate includes allocated stroke ranges
   and source slots even for drawings with many short strokes.
   The next sibling becomes active, falling back
   to the previous sibling or parent. Undo restores the original row,
   drawings and keys. Standalone picture and viewpoint deletion and
   over-budget ordinary deletions still require confirmation and clear history. Delete clip remains a
   separate command.
   Move to layer and Copy to layer combine selected strokes into one static
   drawing at the current pose. Both check undo space before creating the
   layer. Move budgets for restoring the originals as well as the new drawing.
   An oversized transfer leaves the layers, selection and history untouched.
   If the stroke commit fails, remove the temporary layer only if it is
   still empty, in its original parent and at its creation revision. After
   cleanup, restore the source row, selection and pivot. Creating the
   temporary layer preserves Redo until the stroke transfer succeeds.
   Undo removes the destination, returns to the source row and restores
   any moved strokes. Redo restores the same
   layer and drawing handles. Older plugins undo only the stroke changes
   and leave the layer empty. Transform again repeats a selection edit across
   layers and drawings. After ALT grip duplicates a targeted paint layer
   or paint group, Transform again or a right stick flick repeats that
   offset on the new copy until the target or revision changes.
   Auto select can target a layer or group or stay
   off. Follow the [transform workflow](https://quill.art/tutorials_transform.html)
   for ALT grip. Animate duplicates adds a drawing on the selected
   strokes' source layer, even when a different row is active. Insert
   immediately after the sampled slot. Beyond the stored frames, the
   first copy on a static layer advances the playhead once. Subsequent
   copies extend the animation without padding the gap. Undo and Redo
   preserve the playhead. Later stored holds keep
   their original drawing and move one frame later. Selections
   spanning several drawings copy in place on each source and keep the
   playhead fixed. Undoing a grip copy, animated duplicate or To frame
   restores the source selection and pivot. Redo selects the copies.
   For To frame and Paste, scrubbing before Redo leaves the playhead in
   place. The copied strokes highlight on every exposure of their drawing
   and stay selected but hidden while a different drawing is visible.
   Centre the selected layer directly from the layer bar, including locked
   layers. This shares the View page's focus action and leaves layer poses intact.
   Duplicate and Merge down are on the layer bar and in the Layer menu.
   For a group the merge control opens Flatten. Hover over the icons
   for their names. Duplicate on a paint layer creates an independent sibling
   with its own drawings and preserves links inside the copy. ALT grip
   also offsets its pose and transform keys. Undo removes the sibling
   and Redo restores it with its drawing links and repeatable motion.
   Over-budget copies and older plugins undo only the frame table.
   + Paint and + Group create a layer immediately.
   Merge down combines adjacent single-frame paint siblings in the upper
   layer's coordinates. Both must be visible, unlocked and have matching
   opacity and animation. Undo restores the lower layer and removes the
   appended strokes from the upper layer. Both directions keep the upper
   row selected. Over-budget merges and older plugins still require
   confirmation and clear history. Layer > Flatten combines nested, visible, unlocked
   static paint in group coordinates. The replacement keeps the group's
   name, pivot, pose and compatible animation keys. Sequences, animated
   children, faded children and non-paint leaves are excluded. A failure
   after creating the destination triggers cleanup of the verified empty
   sibling when the original group and expected revision are still present.
   The group is only removed when its replacement drawing publishes.
   With subtree history and room in the undo budget, Flatten goes directly
   to a replacement drawing. Undo restores the original group and selects it.
   Redo returns to the same drawing. Older plugins and over-budget groups
   retain the confirmation step and clear history.
   Use the layer arrows to reorder siblings. They enter expanded groups,
   pass collapsed groups and leave a group at its first or last child.
   Layer → Move and the arrows share the same undoable reparent operation.
   Indexed creation inserts before the active sibling and inherits the frame
   rate when both layers are paint. Older plugins append using the scene
   rate. With a layer targeted for transform, the grip moves the layer
   while the trigger still uses the drawing tool away from the gimbal.
   Changing tools keeps the target. Selecting another unlocked non-root
   layer transfers the grip target. Toggling the active layer's target
   keeps the stroke selection. Grip the selected strokes or their gimbal
   to move them. Grip elsewhere to move the target layer or, without a
   target, navigate the view. Free grips hide the gimbal during the drag.
   Grip the centre sphere for a free transform, even with a repositioned
   pivot. The same Translate, Rotate and Scale settings apply. Resize with
   the gripping hand's stick or by moving both hands together or apart.
   The gimbal also hides during handle drags and returns on release.
   Targeting a layer keeps the current track open. With playback paused and recording off, grip
   at a transform key to edit just that pose. Between keys, the same motion
   offsets every transform key together in one undo step, preserving timing
   and interpolation. A layer without transform keys moves as a whole.
   To make a new pose, add a transform key first or arm recording.
   Drag the layer bar opacity slider to preview a fade and release to commit
   one edit. With opacity animation, the slider edits an existing key and
   displays the evaluated value between keys. Add a key to change that value
   or arm recording to capture a continuous fade.
   The moving preview uses the strokes' own colours and opacity. The
   resting highlight returns on release. Moving a fully selected active
   drawing temporarily poses the layer so no stationary copy remains.
   Only the strokes are edited on release. Paused partial and cross-layer
   moves hide the selected originals while gripping. ALT-copy keeps them
   visible. Playback, timeline preview and older plugins use an overlay.
   Arming transform recording clears the
   selection to record the layer.
   View > Transform includes free
   grip constraints, Camera yaw only for comfort, rotation snap steps,
   axis flips and reset. Layer > Duplicate
   and ALT-grip copy nested groups of paint layers, including sequences,
   preserving child order, frame rates and holds. Only the copied parent
   receives the grip motion. Locks, action keys and unsupported layer types
   disable the operation. Creation happens in stages, so interruption can
   leave a partial copy. Reset pivot on the Transform page centres the
   target layer’s gimbal on its local bounds, aligned to the layer axes,
   independently of transform keys. The layer row cube toggles
   a session-only box for each paint, picture, model or group. Focus layer
   uses the same local bounds and evaluated placement.
4. **Animate without redrawing.** Review the distinction between drawing
   changes and transform or opacity keys. Follow the tutorial through
   recording a move, adjusting keys, changing clip timing, looping and
   replaying the result. Choose Transform or Opacity directly on the timeline.
   Frames returns to drawing edits. Key tracks retain the underlying clip and drawing
   timing so a transform or opacity key can be aligned to a pose change.
   Sequence children show keys in the parent clip's clock. Muted diamonds
   indicate repetitions of authored keys. Clearing the loop reveals later
   authored keys without duplicating or deleting them.
   Child key taps, grip moves, frame navigation between keys and manual
   edits account for the parent sequence clip start and offset. Repeat
   markers are references. A key at the loop endpoint remains visible and
   editable from either side of the marker. Later authored keys are retained.
   Transform and opacity recording use the parent sequence's authored time.
   A transform grip samples once per frame through timeline and range
   loops. A hidden parent interrupts sampling. Check the next visible
   interval resumes recording and untouched gaps retain their keys.
   Paused Reset and Flip can set keys outside the playback range. A paused take
   updates one key. Opacity drags preview the value until release
   and set one key at release, even when playback crosses a loop.
   Recording over an existing end key preserves its outgoing easing.
   Undo and redo leave the playhead in place for recorded gestures
   and direct edits to existing transform and opacity keys.
   Range key moves, copies and draw-in endpoints use the same conversion
   inside a parent clip. The range and destination must share its clock.
   On Opacity and Transform tracks, All keys selects
   the track and seeks its first key. Reverse exchanges the selected values
   at fixed times. Each value carries its own interpolation, including
   the last selected key. Unselected keys remain unchanged.
   A VR transform or opacity grip can move keys outside an ordinary
   group's visible span. Check that dim keys reappear when the group
   is extended. Select a dim key with Previous or Next to move it
   with a grip or delete it. Direct touch scrubs to its time.
   Moves still respect enclosing sequence cuts, and the
   authored loop endpoint is a valid destination. Range edits retain
   the parent clip checks.
   Stepping or scrubbing away clears the selection, as do the key arrows.
   Touching a key with ALT still extends or reduces the selection.
   Outside Keys mode, touch a clip and use Delete clip to remove that span
   and its animation keys. The layer and its drawings remain available.
   Undo restores the clip. A layer with no clips stays hidden until a new
   clip starts.
   Range > All sets the full timeline. Range > Clip uses the picked clip
   occurrence even after scrubbing the ruler, falling back to the selected
   layer's clip at the playhead. Open clips use the visible document's
   full duration. Set out excludes the playhead tick from playback.
   Grip either ruler bracket to adjust the range. The proposed endpoints
   respect frame snapping and only change playback on release. Trigger
   still scrubs. Clear removes the brackets and disables range looping.
   Selected keys also support batch deletion and interpolation changes.
   Five curve buttons apply Step, Linear, Ease in, Ease out or Ease in & out
   directly to the selected keys. Imported Spline and Auto values play as
   linear and survive pose and opacity edits until a curve is chosen.
   In VR use Previous/Next or tap to select an opacity or transform
   key. Grip a selected marker to retime it even with ALT held.
   Use Copy and Paste for duplicates. Elsewhere, including on
   unselected markers, grip the selected layer's clip to move or trim
   it. Keys move with the clip in the preview. Both trigger and grip
   target the closest marker in two dimensions, including opacity height.
   Check the playhead stays put during a key move and replay. Dragging
   a selection stops all keys together before a stationary neighbour.
   After a move, the resulting keys stay selected. Immediate Undo
   selects the original keys. Redo leaves the moved keys unselected.
   Step away before Undo and check the selection stays cleared.
   For VR transform and opacity Paste, check the inserted keys are
   unselected. Paste over a different value and check Undo restores
   that value. Undo and Redo should keep the current playhead.
   Snap frames controls timing edits. Snap clips/keys is independent and
   off by default. During a grip, nearby visible clip edges take
   precedence over the frame grid. VR Transform and Opacity use clip
   edges only. Other tracks can also snap to visible keys.
   A moved clip can align either end.
   A group of keys aligns by the grabbed key and keeps its spacing.
   **+ Sequence** creates and selects a nested timeline with no loop in
   one edit. The Sequence toggle still converts existing groups either way.
   Loop uses the playhead relative to the active sequence clip, including
   its time offset. A clip starting at 3 s loops every 2 s when Loop is
   set at 5 s with no offset. Ancestor loops are evaluated first.
   Rec sits beside Play
   in VR. Rec stays armed across layer changes and gestures. Grip a transform
   target or drag opacity in the layer row. Paused gestures set one key at
   the playhead. Play records continuous grip motion. Release leaves playback
   unchanged. The last sample survives and the take replaces prior keys within
   the recorded interval on that channel. Check that returning to painting restores the
   intended layer, drawing and tool.

### Supporting work and later delivery

1. Build on Nudge and stroke optimisation with smoothing, symmetry, brush
   presets and persistent palettes. **+ Picture** imports flat PNG and JPEG
   references into the active group or above the active sibling. The reference
   starts at the parent origin. Use layer transforms for placement, opacity
   for tracing and the colour picker to sample it. Scene save embeds the
   original bytes. The first pass accepts up to 32 MiB and 4096 pixels per
   side using the native image decoder.
   Open the picture icon beside the layer name. Choose Plane, 360°, 360° Stereo (top/bottom)
   or Cubemap (4×3 cross or 1×6 strip). Lock to viewer keeps a panorama
   centred on the viewer. OK applies projection and lock as one undoable edit.
2. Use the cube with a plus sign in the layer bar to import an OBJ reference.
   Choose the file's scale unit before importing. The default is centimetres.
   The mesh is embedded as one unlit layer. Animate the layer transform and
   opacity as usual. The cube beside the layer name shows vertex and face counts.
   Reimport reads the same file with the same units during the editing session.
   Choose OBJ lets you replace it from another file. After reopening a project,
   choose a source again. Replacing the mesh preserves the layer and its keys.
   Undo and redo are subject to the normal 32 MiB history budget.

   The OBJ reader accepts optional vertex colours, signed position indices and
   slash-separated face references. Triangulate concave polygons before import.
   The limits are 32 MiB of OBJ text, one million positions and two million
   triangles. New imports start solid and unlit. Open the model
   layer to choose Smooth or Unlit and toggle Wireframe. OK commits one
   undoable edit. Reimport retains both flags. Materials, textures and
   FBX remain outside the OBJ importer.
3. Open a sound layer with its speaker button. Stop playback and use Test to
   audition the source independently of timeline timing and mute or solo.
   Test supports mono and stereo up to 32 MiB decoded. Reimport replaces
   the selected layer’s sound with mono or stereo PCM16 WAV, Ogg Vorbis
   or MP3. Import and Reimport decode compressed clips to PCM16 for
   editing and project storage. Reimport preserves animation, timing
   and mix settings. Undo keeps the previous source subject to the editor’s
   32 MiB history limit. Reimporting a positional layer requires mono audio.
   Use Spatialize on mono layers, then Transform to move the emitter with
   the grips. Attenuation cycles through None, Linear and Logarithmic.
   The green and red spheres mark the Near and Far distances. Modifier
   cycles through None, Cone and Frustum. The green shape shows the inner
   angle and the red shape includes the transition band. Out sets the
   remaining gain beyond that band. Use timeline playback to hear placement.
   Reimport and spatial editing require a plugin built with the sound edit API.
4. Keep camera views and paths available for shot composition work. Defer
   presentation sequencing, transitions and viewer startup options.
5. Keep Quill project Save and Save as separate from Export IMM. Follow the
   [project save tasks](QUILL_PROJECT_PRECISION.md#5-save-standard-quill-projects)
   for portable projects and existing editor companions.

## 1. Current position

2026-10-24 test-editor checkpoint: the D3D12 Unity sample now exposes a timeline
for evaluating existing native live editing on realistic Snoopy content. The local
pass covers layer rename, visibility/opacity/transforms, key creation/retiming/
removal with Undo/Redo, drawing replacement/holds, temporary hierarchy editing,
and nested preview playback/scrubbing with return to the retained main clock.
Action controls and independent audio preview also have local runtime evidence.
See content pipeline sections 6.136-6.149 for operation-specific receipts and limits.
This prototype does not complete the production managed SDK, revision-selected
save/publish or broader runtime-authoring roadmap below.

Empty/trivial-default channel rows are hidden unless Show all tracks is enabled;
layer nodes stay visible. Scope/local timing and navigation remain provisional
production-editor design work (content pipeline6.150). Source06a288aa failed the OpenGL diagnostic gate in FULL40091556175. The complete
correction1b9ed34c passed full hosted validation in FULL40098186026: 49 jobs
successful, 22 skipped, with preserved evidence reviewed (pipeline6.154). The
new UI capability and live-editing coverage tasks are tracked in pipeline6.153.
The user resumed implementation: native-driven UI capability gating now passes
local acceptance (pipeline6.155). Nested-timeline Loop/Offset and Root Loop now
pass native CPU and D3D12 test-UI checks (pipeline6.156), including held clocks,
Undo and retained edits after independent preview. Nested-timeline/sound Visibility
now also has CPU, live UI and Windows audio-session evidence (pipeline6.157).
Root Offset, Root Visibility with timed/media descendants and the remaining layer
implementations' Visibility remain open, along with fresh hosted acceptance.
The content pipeline checkpoint owns the changing run status and final verdict.

2026-10-21 incremental update: the offline graph/compiler supports immutable
`ImmAuthoringImage` viewpoint previews, with raw RGB/RGBA encoding and unchanged
JPEG/PNG payload export and import. Stored Quill preview payloads are mapped;
this does not extend live editing. The content pipeline plan section 6.15 records
the export foundation; section 6.16 records encoded preview import and its local
validation. Section 6.17 records source conversion and remaining generated-preview
and pixel-parity gaps. Platform evidence remains pending.

The offline graph/compiler also constructs picture layers with immutable raw or
encoded image assets, projection/viewer-lock settings and common layer properties.
Local export/read-back tests are recorded in content pipeline section 6.19.
Encoded picture import now preserves source PNG/JPEG bytes through the reader's
authoring-indexed asset queries (content pipeline section 6.20). Quill 2D source
conversion is implemented with isolated reference pixel matches (section 6.22).
Offline PCM16 sound construction now supports spatial settings and native Opus/Ogg
encoding; section 6.24 records local file/decoder checks and the unresolved timing
acceptance. Encoded WAV/Vorbis/Opus sound import and exact passthrough are implemented
(section 6.25). Offline reader PCM16 decoding for WAV/Vorbis/Opus is implemented
with owned leases and a decoded-output byte cap (section 6.35); this does not extend
live editing or establish playback acceptance. Quill mono/stereo PCM16 sound mapping is implemented with isolated
paired settings/key checks (section 6.29). Stereo/panorama conversion and playback
acceptance remain outstanding. This
does not add picture mutation to the native live path.

The offline spawn compiler now preserves pivot, opacity, timeline, duration and
repeat properties through a full-property native constructor. Hidden startup
visibility is encoded as a time-zero key; the old constructor retains its defaults.
This changes offline serialization only (content pipeline section 6.42).

The original managed paint-authoring engine is implemented, including transactions, import,
memory/file export, and compile-and-reload preview. Spawn areas and native exporter builds for
macOS, Android, and iOS followed the original Windows delivery.

The successor native live-edit path now supports atomic geometry replacement, drawing creation
and frame mapping, drawing deletion, canonical properties, selected animation keys, spawn-area
edits, and group hierarchy operations. It uses owned batches, stable identities, prepared
replacements, and renderer-owned resource retirement rather than mutating active GPU state.

The live editor SDK is not yet complete. Matched live-edit latency acceptance is unrecorded;
live-revision save/publish and managed API cutover remain outstanding. Native mutation breadth
and application integration are still restricted. Platform evidence for an earlier geometry
slice does not establish acceptance of every later command on every platform.

| Area | Current state | Remaining acceptance or implementation |
|---|---|---|
| Original managed authoring engine | Delivered; preview still compiles and reloads IMM bytes | Retain as explicit compatibility path during cutover |
| Native atomic live-edit foundation | Implemented with recorded failure and frame-consistency evidence | Matched latency measurements and complete acceptance audit |
| Native editing breadth | Drawings, properties, keys, spawn areas, and static group/paint/spawn hierarchy supported within limits | Broader atomic batches, timeline/channel compatibility and complete cache acceptance |
| Save/publish from live revision | Not delivered by the current live authoring surface | Writer projection, revision selection, round-trip acceptance |
| Managed live authoring | Not delivered | Bindings, transaction/revision mapping, preview cutover |
| Surfaces/platforms | Shared viewer probe and substantial backend/build evidence | Complete live SDK integration and per-operation acceptance |
| Optional optimisations | No acceptance claim | Measure a limiting interaction before proposing changes |

## 2. Scope and source authority

The product objective is to let an application edit a playing IMM document at interactive
latency. This repository supplies the engine and SDK; the consuming application supplies its
viewport tools, timeline, layer tree, inspectors, undo, autosave, and other editor UI.

The intended live scope includes static paint and groups, drawings and frame mappings,
canonical properties, supported animation keys, spawn areas, and save/publish. It excludes a
new IMM format, persistent authoring handles across reload, concurrent writers, multi-document
transactions, lossless arbitrary source precision, and picture/model/sound/effect mutation.
Per-drawing GPU suballocation is not a prerequisite.

Implementation declarations and code are authoritative for what callers can use today:

1. [Public C ABI](../code/appImmUnity/src/imm_authoring.h): signatures, exact types, structures,
   limits, result codes, and calling convention.
2. [Player document](../code/libImmPlayer/src/document.cpp) and
   [document declarations](../code/libImmPlayer/src/document.h): session, batches, preparation,
   presentation, and lifecycle.
3. [Managed authoring source](../code/ImmUnitySampleProject/Packages/com.immersive-foundation.imm-unity/Runtime/Authoring):
   the currently shipped mutable graph, compiler, importer, and preview coordinator.
4. [Plugin reference](../docs/unity-plugins.md): platform packaging, wrappers, and exporter work.
5. [Original engine contract](../docs/runtime-authoring-engine-contract.md): detailed managed
   contracts and historical benchmark/test evidence. Its Windows-only and spawn-area exclusions
   are stale; they must not override the current source or this document's status. Its
   compile-and-reload decision is historical, not the live architecture decision.

This document owns the consolidated objective, intended guarantees, delivery order, and
acceptance requirements. It does not redefine exported types or claim planned APIs exist.

## 3. Delivered managed engine and compatibility path

The original Phases 0â€“6 delivered the following:

1. A runtime-safe mutable document independent of editor UI and Unity scene objects, with
   document metadata, nested group/paint hierarchy, drawings, strokes, frame mappings,
   properties, supported animation keys, stable document-local IDs, and revisions.
2. Atomic managed transactions with expected-revision conflict detection. Rejected edits leave
   content unchanged; committed transactions emit one revision/change notification. Disposing
   an uncommitted transaction aborts it. This managed model is not yet mapped onto live commits.
3. Validation and compilation to IMM file or owned memory output, with structured errors,
   source revision, statistics, operation limits, progress, and cancellation.
4. Preview coordination that compiles immutable snapshots, ignores superseded results, keeps
   the last valid preview on failure, preserves requested playback state/time, and releases
   replaced documents/buffers. The coordinator still calls `ExportToMemory` and
   `LoadDocumentFromMemory`; interactive managed preview has not switched to live edits.
5. Supported paint import through the stroke reader, structural comparison, and round trip.
   Import reports issues and lossiness; `CanOverwriteSource` requires a successful lossless
   import. Arbitrary IMM files are not promised a lossless round trip.
6. Capability reporting, packaging, an opt-in `Samples~/RuntimeAuthoring` sample, and an
   independent package-consumer assembly. Capability flags describe the original engine,
   not acceptance of the live path.

The managed/exporter scope includes still and animated sequences; groups, paint, and spawn
areas; transforms/pivots/visibility/opacity; drawing/frame operations; supported stroke brush
sections and visibility modes; and supported layer animation keys. Legacy component
position/rotation/scale keys are not a substitute for supported transform-key authoring.
Managed/exporter key breadth is greater than the live ABI's visibility/opacity/transform
and stepped Loop/Offset subset. Live Loop/Offset supports static paint and nested
timeline groups; Root supports Loop only. Ordinary groups and other live layer
implementations reject these controls. Visibility accepts static paint, spawn areas,
nested timelines, sound and non-root groups containing supported descendants.
Root retains its static-only Visibility contract; other layer implementations
remain read-only pending the coverage work in pipeline6.153.3.

The offline graph/exporter now has explicit `ImmAuthoringFlip` values for layer,
pivot and transform-key reflections. Import and structural comparison retain them.
Two additive native exporter calls preserve the legacy transform ABI. Windows native
regression CI and Windows/Android/macOS/iOS builds and package export checks pass in
run 39609583383. Unity package compilation/tests also pass, including the reflection
graph/comparison test and all 15 authoring document tests. Three D3D12 runtime tests
were skipped on the Linux host. Unity player integration and device acceptance
remain pending; the shared roadmap tracks current failures and validation status.
Live canonical and transform-key reflections use direct fields in the native
structures (section 8.2); spawn-specific transform reflection remains outside the
current mutation contract.

The offline graph also has optional `SetRootProperties` / snapshot `RootProperties`
for the canonical Root group: visibility, opacity, transform/pivot flips and timeline
duration/repeats. Transactions, snapshots and structural comparison retain them;
`ImmExporter_SetRootLayerProperties` serializes them without changing the legacy
transform ABI. Unset properties retain the old compiler defaults. Windows native
serialization and graph checks pass locally; other-platform/Unity CI is pending.
The reader's additive `GetRootLayerProperties` now supplies those settings to the
authoring importer through the existing float layouts. Static root import/re-export
passes locally, including hidden roots and reflected transforms/pivots. Default
zero offsets and other supported native root keys are retained. Root key authoring
uses `CreateAnimationKey(0, ...)` with snapshot `RootAnimationKeys`; replacement,
removal, transactions and limits apply normally. Comic export requires root action
markers. A 12-key native export/import/re-export preserves all four action values,
one-tick marker separation and three-chapter indexing. Actual chapter navigation,
Quill source action mapping and direct live root mutation still require acceptance.

Paint round trips preserve the codec's representation, not arbitrary source floats: alpha and
width are quantised, always-visible direction is omitted by the codec, and point length/time
are derived. Unsupported or reinterpreted content must remain explicit in import diagnostics.
Valid zero-width tips are now retained by the importer as well as the graph/compiler.
The native four-brush export/import/export regression passes locally and in Windows
CI run 39616195981. Negative/nonfinite width sanitization remains unchanged.

September additions implemented spawn-area graph/import/export/comparison support and exporter
builds for Windows, macOS, Android arm64, and iOS. `ImmAuthoringRuntime.Capabilities` currently
enables authoring on 64-bit processes; that check alone is not a backend validation result.
The formerly missing `ImmExporter_LayerAddAnimationKey` and
`ImmExporter_PaintSetMaxRepeatCount` exports were also implemented.

Managed offline picture and PCM16 sound construction, encoded sound import and
picture/sound import/export now exist; their fidelity/playback limits are recorded
in the shared roadmap. Models, effects and references/instances remain outside the
delivered managed graph scope. Root-key and comic file construction now exist, while full chapter
playback/control acceptance remains open. These are separate from live paint editing.

## 4. Measured motivation and acceptance budget

The recorded full compile-and-reload `edit-document` baseline is:

| Corpus | Drawings | Recorded full compile/reload |
|---|---:|---:|
| Small | 10 | 1.79 ms |
| Medium | 400 | 51.61 ms |
| Large | 4,000 | 561.74 ms |

These are historical baseline figures, not measurements of today's live implementation.
The September stage investigation identified serialization and decoding as the dominant
costs: approximately 18 ms graph construction, 120 ms memory serialization, 510 ms file
serialization, 240 ms player CPU loading, and 431 ms synchronous stroke-reader import for
the large workload. Those stage figures represent distinct measured paths; do not add them
as if every preview performs all of them or compare them as matched live-edit results.

The live acceptance targets remain:

1. One changed drawing: Small and Medium presented in under 16 ms; Large under 50 ms.
2. Canonical visibility/opacity/transform: presented in under 2 ms, without tessellation or
   geometry upload.
3. Work scales with affected content rather than unrelated document content. No unrelated
   layer is rebuilt, and interactive commits do not encode and parse IMM bytes.

The [exporter benchmark](../code/appImmUnity/tests/exporter_benchmark.py) currently records the
compile-and-reload comparison. Roadmap section 6.49 adds a repeated matched
single-drawing geometry publication benchmark; broader live-case and end-to-end
acceptance remain open. Functional viewer probes alone do not establish latency targets.

Roadmap section 6.48 adds internal monotonic timestamps at native Commit entry and
first Preparing/Prepared/Presented/Rejected transitions. The shared opt-in viewer
probe reports publication timing separately from its delayed status poll and checks
monotonic ordering. A local DirectX diagnostic and three injected rejection paths
pass; the normal sample is 0.175 ms to revision publication. This is one 16-point
sample on sample1, not the matched Small/Medium/Large acceptance workload. It excludes
prior ABI validation/copy, displayed-frame latency, GPU completion and retirement.
Prepared has operation-specific boundaries and is not a separate CPU/GPU stage timer.

A fresh 30-iteration compile/reload run records summed stage medians of 1.892 / 50.209 /
841.438 ms for Small/Medium/Large. These differ from the historical baseline above;
they do not establish an improvement or regression without matched binary provenance.
A five-sample parent/current/parent Large comparison with identical reader and fixture
hashes gives summed-stage sample medians of 830.027 / 809.443 / 782.320 ms. No slowdown
from this timing-only change was identified within that diagnostic comparison.
The historical difference remains unclassified. The benchmark now accepts explicit
binary paths and retains hashes, raw stage samples and nearest-rank p95. Stage sums
remain distinct from end-to-end wall-clock and rendered presentation measurements.

The matched v2 workload references every drawing, waits for complete CPU residency,
then holds playback at frame zero. Five warmups and 30 measured geometry edits on
Windows DirectX / RTX 4090 give publication median/p95 in ms: Small
0.1293/0.2066, Medium 0.08235/0.2291, Large 0.08705/0.1611. Decoded inventories,
resident stroke counts (10/400/4,000), target revision in-frustum geometry traces,
unchanged sampled unrelated revisions and render/capture gates pass. The first
attempt's drawing-zero-only frame mappings narrowed residency; its timings are
rejected. Matched compile/reload summed-stage medians are 1.376/54.199/836.243 ms,
with a different endpoint; no speedup ratio or displayed-frame improvement is claimed.
The new Windows CI smoke checks correctness without a hardware latency threshold.
This closes the missing repeated publication measurement for this one operation and
backend, while the other M1/A1 acceptance requirements remain open.

Roadmap 6.63 adds a separate property-live-v1 workload with red target and blue
siblings separated in the image. Thirty measured visibility/opacity/transform
edits after five warmups per Small/Medium/Large size pass on Windows DirectX /
RTX 4090. Commit-to-Presented p95 ranges from 0.1028 to 0.1439 ms, below 2 ms for
this native endpoint. Control/change captures prove the final rendered effect and
unchanged sibling pixels; per-sample effective state and sampled selected renderer
slots/geometry remain coherent. Untimed setup removes the importer's default
visibility key so it cannot mask canonical visibility edits.

This measures native Player/Commit publication, excluding earlier ABI/marshalling,
display latency, GPU completion and retirement. Queue/call samples and artifact
provenance are retained. The required Windows CI Small smoke checks correctness
without a hardware latency threshold. Other backends, full resource accounting and
broader M1 acceptance remain open; no production optimization was introduced.

## 5. Live document architecture and identity

`ImmPlayer::Document` owns the existing `ImmImporter::Sequence`. CPU/GPU updates consume that
sequence through the layer renderers supplied to the document. The live target is this runtime
document, not a second permanent graph or an alternative file format. Owned batches, handle
maps, prepared timelines, and replacement drawing/renderer objects are transactional state.

The architecture requires:

1. Every rendered frame observes one coherent presented revision.
2. Public identity is independent of drawing vector positions, renderer slots, and GPU offsets.
3. Old GPU resources remain valid for submitted work through backend-owned lifetime handling.
4. Playback without attached authoring retains the normal load/update/draw path.

| Object | Current public identity | Resolution/lifetime |
|---|---|---|
| Document | `int32_t docId` | Existing player document slot |
| Layer/spawn area | `int32_t layerId` | Stable layer ID; current implementation searches the hierarchy |
| Drawing | `uint64_t drawingId` | Session handle map resolves to layer and private drawing storage |
| Commit | `uint64_t revision` | Assigned when a batch is sealed |
| Element | Index within one submitted drawing | Drawing-owned geometry |
| Animation key | Layer, property, exact tick | ABI seconds are converted to ticks |

Layer IDs are currently 32-bit, not the 64-bit layer handles proposed in the earlier design.
New layer IDs and drawing handles are allocated monotonically within the active session and
are not reused after destruction, discard, or failed creation. Drawing objects are individually
allocated so growing/compacting private index tables does not relocate surviving objects.
Frame tables may store private drawing indices; public frame calls use drawing handles.

Handles are invalid after content replacement/unload and are not promised across save/reload.
Persistent IDs require a separately approved format extension or sidecar. A reserved drawing
handle can be used by geometry and frame mapping later in its supported creation batch; no
general cross-batch dependency/query-overlay facility is currently promised.

## 6. Session, batches, and revision semantics

The current document supports one open batch and one unresolved sealed/prepared commit.
Multiple concurrent writers and arbitrary mixed-operation transactions are unsupported.

1. `Attach` enables editing and discovers imported drawing identities.
2. Mutation calls validate input and copy caller payloads into the open batch. They do not
   mutate the presented model or renderer during the ABI call.
3. Queries return committed/presented state, not an overlay of pending commands.
4. `Commit` validates the supported batch shape, assigns a revision, transfers owned payloads
   to the normal document command stream, and empties the open batch.
5. Preparation resolves references and builds independent model/renderer state. Presentation
   publishes it at a render boundary under the player lock.
6. Callers poll `GetRevisions`/`GetCommitStatus`. Successful queueing does not mean presentation.

| Revision/state | Meaning |
|---|---|
| requested | Sealed batch accepted into the queue |
| prepared | Required replacement state built successfully |
| presented | Published atomically to playback/rendering |
| rejected | Failed batch; old active state retained |

Commit states are `Unknown`, `Queued`, `Preparing`, `Prepared`, `Presented`, and `Rejected`.
Rejected revision numbers are not reused. History retains the most recent 64 commit statuses;
it is not an unlimited session audit trail. Applications needing a complete history must retain
results themselves. Detach/content replacement clears session status and handle state.

An empty or unsupported batch shape is rejected as `InvalidState` by current `CommitEdits`.
An occupied sealed/presentation slot returns `QueueFull` without assigning a revision or
discarding the open batch. `DiscardPending` releases unsealed commands; it is not cancellation
of an unresolved commit. Detach rejects a non-empty open batch or unresolved work. Load/unload
forcibly invalidates the session, releases pending payloads, and cleans prepared resources
through the normal renderer unload/cancellation path.

Current supported batch shapes are:

| Shape | Restriction |
|---|---|
| Geometry replacement | One drawing |
| Drawing creation + geometry + optional frame mapping | In that order, all targeting the reserved drawing in one layer |
| Frame mapping | One frame to a committed handle |
| Whole frame sequence | Up to 1,000,000 handles from one paint layer; repeated handles hold drawings; zero frames selects no drawing |
| Drawing creation + geometry + optional whole frame sequence | In that order, one paint layer; the table may reference the reserved drawing |
| Whole frame sequence + drawing deletion | Table first; the resulting table must not reference the deleted drawing |
| Drawing deletion | One drawing, unreferenced in the resulting frame table |
| Frame remap + drawing deletion | Remap first; no other remaining frame may reference the deleted drawing |
| Canonical layer properties | One layer; visibility/opacity/transform masks may be combined |
| Layer name | One nonroot group/paint/spawn; copied UTF-8 input, prepared descendant paths, importer-busy guards and atomic publication (roadmap 6.94) |
| Layer pivot | One nonroot group/paint/spawn; explicit reflections and target-only held-time transform resampling (roadmap 6.97) |
| Combined layer metadata | Successive properties/name/pivot/canonical-repeat setters for one layer; last supplied value wins per field, one prepared/presented revision (roadmap 6.98) |
| Canonical paint repeat | One static-paint layer; dedicated setter/getter; zero is indefinite. Local CPU checks and six rendered Windows DirectX cases pass; hosted and broader backend acceptance pending (roadmap 6.84, 6.86) |
| Animation key insertion/replacement/removal | One key edit |
| Default spawn selection | One existing spawn layer |
| Spawn state update | One existing spawn layer |
| Group/paint/spawn creation, static group/paint/spawn-subtree deletion, or reparent | One hierarchy operation per batch; lifecycle/type restrictions in 8.3 |

The `DependencyFailed` result is reserved in the ABI. Its presence does not imply an implemented
multi-commit dependency queue. Managed expected-revision transactions likewise must not be
assumed to exist in the native ABI before M4 maps their semantics explicitly.

Successive metadata setters accumulate only for the same layer. Validation and
private candidate construction finish before replacing the queued edit, so a
rejected command or allocation failure preserves previously accepted fields.
Discard removes the entire accumulated edit. Cross-layer and geometry/key/hierarchy
mixing remain unsupported; this is not a general multi-operation transaction.

`ImmAuthoring_PaintSetMaxRepeatCount(docId, layerId, uint32 count)` queues one
static-paint metadata edit; use the existing commit/status/presentation lifecycle.
`ImmAuthoring_PaintGetMaxRepeatCount(docId, layerId, uint32* countOut)` requires an
attached session and reads the presented canonical count, including zero for
indefinite repetition. A pending edit does not change this getter. An active Loop
key may override evaluated playback without changing the returned canonical count.
The dedicated exports add no fields to `ImmAuthoringLayerProperties`.

`ImmAuthoring_FrameSequenceSetHandles` copies the caller's handle table. Publication
swaps a detached, validated table without replacing geometry resources and reselects
at the held local time. Playback intent survives zero/one-frame clips. Native-created
paint receives the time-zero visibility key that offline export/import already
synthesizes; growing that paint can therefore animate without a caller-authored key.
Existing explicitly keyless paint retains its semantics. Static-paint Loop/Offset
key insertion, replacement and removal now pass local Windows CPU and six rendered
publication/rollback/unload cases (roadmap 6.70). Publication reselects at the held
parent clock, including latent selection while hidden, without a seek or changing
playback intent/root actions. Canonical static-paint repeat editing now has a
dedicated native setter/getter and local CPU publication/rejection checks (roadmap
6.84). The unchanged property ABI stays 64 bytes; publication reselects at held
time and active Loop keys retain precedence over the edited canonical count.
Six repeat-specific rendered Windows DirectX publication, rejection and unload/
recovery cases now pass (roadmap 6.86), including native Player getter/setter
delivery on a loaded document. A separate native WARP host now passes positive
delivery through the linked production C exports (roadmap 6.87), including
publication/discard, sibling preservation, unsupported-layer and detached access.
Unity/PInvoke live delivery, broader backend and managed transaction mapping
remain open. Full hosted regression run 39945112846 accepts
source 47a0240d, including the earlier live-key milestone (roadmap 6.77, 6.82);
later canonical-repeat milestones await the corrected full run in roadmap 6.91.
Operation-specific
and broader platform acceptance remain scoped to 6.70. Roadmap 6.67 separates stored
paint repeat metadata from Loop-evaluated frame selection for both implementations,
and resets/resolves tick Offset before visibility evaluation. CPU regressions cover
key removal/backward seeks and sound span restart metadata; content-offset changes
no longer masquerade as timeline wraps. Audible playback is unvalidated. Group/root
Loop canonical/effective state is now separated as well (roadmap 6.68). Root Loop
controls use elapsed root time before wrapping; nested controls use parent timeline
time. Other root properties use the resulting wrapped/clamped time. Native
cold/sequential, boundary and Stop/Continue checks pass; Quill parity for this rule
is unverified because the local source corpus has no Loop animation keys.

Drawing creation, deletion and geometry replacement return `QueueFull` (-7) while the
background importer owns drawing storage; CPU preparation and GPU publication
recheck ownership. Table-only, metadata and independent new-layer edits remain
available. Callers must wait before queueing a resource-edit bundle, rather than
leaving a partially queued batch while import owns the drawing storage.

Windows validation passes locally: eleven DirectX sequence cases cover held-time
growth, ordinary advancing playback, reorder/holds/shrink/empty tables, create/delete
bundles, injected failures, unload and stable siblings. Existing three deletion and
five creation cases, native frame-table/ownership tests, viewpoint policy, converter
round trips and ABI export checks also pass. The async guard test manipulates the
real worker counter; it does not exercise concurrent decoding. Evidence is recorded
in roadmap sections 6.60-6.61. The earlier Windows frame-sequence slice is included
in accepted full hosted source 47a0240d; per-operation evidence for other backends
remains pending. This does not complete M1, M2 or managed live cutover.

## 7. Atomic preparation, publication, and resource lifetime

Preparation resolves references, checks layer types, frame references, hierarchy cycles,
geometry/value limits, and allocation requirements without changing presented content.
Geometry preparation builds a separate `DrawingStatic` and static-renderer slot; GPU upload
populates that slot while the old drawing/slot remains active. Publication swaps model geometry
and renderer-slot identity together. Upload/preparation/presentation failure releases unpublished
resources and preserves the old active pair.

The current implementation replaces affected drawings and slots; a whole-layer replacement is
an allowed correctness fallback, not a claim that every edit currently clones a layer. Neither
path may rebuild unrelated layers. Property, key, frame, spawn, and group-only operations avoid
paint geometry upload. They prepare only the relevant values, timelines, reference tables,
hierarchy capacity, or subtree names and publish without allocation where required.

Retirement belongs to the renderer backend:

1. Replaced drawing CPU wrappers and slots are retained until the next render boundary.
2. GPU destruction then uses the backend's submitted-work lifetime mechanism.
3. Vulkan uses its fence-backed deferred-destroy submission ring. Metal retains vertex/index
   buffers until the owning command buffer completes, including externally owned command buffers.
4. The normal Windows `DirectX` factory selects D3D11; it and OpenGL rely on their
   native resource-deletion semantics. D3D12 submission ownership checks are a
   separate path and must not be inferred from a `DirectX` viewer pass.
5. There is no player-level fixed three-frame delay or guessed `maxFramesInFlight` fallback.
   A new backend must meet the same lifetime contract before live authoring is enabled.

Derived state must follow the presented revision: drawing/layer bounds, frame references,
animation timelines/evaluated values, moved-subtree full names, and spawn-area list/pose caches.
Canonical base visibility/opacity/transform are stored separately from animation evaluation and
transient playback overrides. Authoring does not silently clear overrides; applications decide
whether to preserve or clear them. Spawn publication marks the spawn cache dirty.

Public calls use the player mutex; sealed edits enter the existing document command slot rather
than a second independent render queue. Preparation/presentation and GPU operations follow
render-thread/backend affinity. Calls are not re-entrant from renderer callbacks. Unload wins
over pending authoring and must never publish a partial revision.

## 8. Implemented C ABI and mutation limits

The header is the exact declaration source and is included by the plugin implementation.
Exports return signed `int32_t` result codes; Windows uses `__stdcall`, other supported targets
use the header's platform visibility/calling convention. Structures use fixed-width scalar
fields and explicit pointer/count spans, without C++ containers or `bool`. Versioned descriptors
start with `structSize`/`structVersion`; callers supply a supported version and at least
its required size. The current descriptors use version 1; no alternate layouts
are maintained for this unreleased live API. `ImmAuthoringKey` is 80 bytes and
carries exact uint32 Offset ticks directly in `uintValue` at byte 64. Loop uses a
strict 0/1 boolean. Both channels require `None` interpolation and zero reserved
fields. Size is checked before accessing payload fields. The previously added V2
key layout has been removed; repository native callers use the direct structure.
Open Brush consumes the managed C# API, whose public surface is unchanged.

Pointer-backed mutation data is copied before return. Strings are explicitly sized UTF-8 spans.
Reserved input fields must meet the declared validation; readback normalizes reserved/inactive
fields. Compile-time size/offset assertions protect cross-library layouts.

| Surface | Implemented exports (all prefixed `ImmAuthoring_`) |
|---|---|
| Session/revision | `Attach`, `Detach`, `IsAttached`, `DiscardPending`, `Commit`, `GetRevisions`, `GetCommitStatus` |
| Layers | `LayerCreate`, `LayerDestroy`, `LayerReparent`, `LayerGetProperties`, `LayerSetProperties` |
| Drawings/frames | `DrawingGetHandle`, `DrawingCreate`, `DrawingDestroy`, `DrawingSetGeometry`, `FrameGetDrawingHandle`, `FrameSetHandle` |
| Keys | `KeySet`, `KeyRemove` |
| Spawn | `SetInitialSpawnArea`, `SpawnAreaSet`, `SpawnAreaGet` |

`DrawingGetHandle(layerId, importedDrawingIndex)` is transitional discovery, not public drawing
identity by index. Legacy index-based `DrawingAdd` and `FrameSet` remain exported but return
`Unsupported`; callers must use handle-based commands.

### 8.1 Geometry and frame operations

Version 1 supports static paint drawings with 1â€“65,536 elements, 2â€“8,192 points per element,
and at most 1,048,576 total points per drawing. Point brush sections and pretessellated drawing
mutation are unsupported. Validation covers counts/overflow, finite values, brush, visibility,
color space, flip, alpha, and width. A non-positive `biggestStroke` requests computation; a
positive value below a submitted width is rejected.

Open/sealed batches store compact point vectors, not fixed-capacity importer `Element` blocks.
Preparation streams through one temporary importer element at a time using `StartAdding`,
`Add`, and `StopAdding`. Quantisation follows existing exporter alpha/width conventions.

Creation requires geometry before commit and may frame-map the reserved handle in the same
batch. Failed preparation publishes neither drawing nor frame mapping. Deletion rejects live
frame references, compacts only private storage indices, preserves surviving object/handle
identity, and retires the old model/renderer slot. Clearing geometry to simulate deletion is
not the supported deletion path.

### 8.2 Properties and keys

`ImmAuthoring_LayerGetBounds` reads current local bounds and the layer's
evaluated transform together. The six floats use min/max pairs in X, Y, Z
order. A layer with no current bounds returns `IMM_AUTHORING_NOT_FOUND`.
The sample falls back to layer info and transform queries on older plugins.

`ImmAuthoring_GetBackgroundColor` reads the presented document's linear RGB.
`ImmAuthoring_SetBackgroundColor` queues a standalone edit outside preview
with finite components in [0, 1]. Both save paths use the edited RGB in the
private snapshot. The APIs are optional on older binaries.

`ImmAuthoring_PaintSetFrameRates` queues one standalone batch of unique
static paint layer IDs and integer rates. Each rate must divide 12,600
and be in the native tick table (1 through 504 fps). Publication resamples
paint at the current time. Scene save includes each changed rate. Exit
timeline preview before calling it. This entry point requires updated binaries.

`LayerSetProperties` supports canonical visibility, opacity, and uniform-scale rigid transform,
individually or together. The structure carries translation, unit quaternion, and positive uniform
scale. Names and pivots use dedicated APIs below; timing and other property masks
are not implemented. Readback excludes
animation-evaluated values and transient overrides.

`ImmAuthoringLayerProperties` directly includes `transformFlip` (None/X/Y/Z) at
byte 56 and remains 64 bytes. Readback reports the canonical reflection;
transform writes publish it with translation, rotation and scale. Use None
explicitly to remove a reflection. There is one layout, with no V2 wrapper.
Opacity/visibility-only updates preserve the existing transform. This does not
extend spawn-specific transform reflection. Property
readback now obtains the owned diagnostic snapshot under the publication lock.

`LayerSetName` copies 1-4096 UTF-8 bytes for a nonroot group, paint or spawn layer.
Preparation builds the target short name and all descendant full paths; publication
moves them together without changing drawing handles, frame tables or spawn ordinal
selection. Active importer ownership rejects at queue/preparation/publication.
Root labels and other layer types reject explicitly. `LayerGetName` supports a
null-buffer size query (NUL included); insufficient capacity reports the required
size and preserves the buffer instead of truncating. Names remain unchanged until
publication and after discard or rejection. Windows native-export, ownership and
six rendered rejection/unload/recovery cases pass locally (roadmap 6.94); managed
live rename UI and full hosted/backend acceptance are not established.
The sample-only Live Edit Lab now exposes native rename and other edits through
thin bindings, without completing the managed SDK cutover. Two real Fishgym rename
attempts returned Busy; their cause remains unresolved and real-file rename
acceptance is not established (roadmap 6.107).
The sample workspace now has full-width key/frame tracks and publication-gated
undo/redo for key channels, frame tables and canonical paint repeat counts. History
checks observed revisions and track values, but is not an atomic multi-writer
protocol. Other document edits and unload clear it; native rejection preserves it.
This remains sample UI, with nested clock mapping and other editor capabilities
unfinished, rather than completion of the managed SDK cutover (roadmap 6.111–6.113).

`LayerSetPivot` / `LayerGetPivot` use a separate 48-byte versioned structure:
translation, unit quaternion, positive uniform scale and None/X/Y/Z reflection.
Only nonroot group, paint and spawn layers are supported. Queue copies input;
publication changes the pivot and resamples only that layer's transform at held
time, including hidden parents. Canonical transforms, keys, clocks and action
states remain intact. Importer ownership and CPU/presentation failures reject
without changing the presented pivot. Readback takes an owned value under the
Player lock and preserves output on failure. Windows builds, production C-export
checks and held-root/hidden-parent sampling pass locally (roadmap 6.97).
Pivot-specific rendered/backend acceptance and managed integration remain open.

Live keys support visibility, opacity, and transform. `KeySet` inserts/replaces at the converted
tick; preparation copies the affected sorted timeline and publication swaps that vector.
Authoring `KeySet`/`KeyRemove` round seconds to the nearest 1/12600-second tick, so
normal-range `KeyGet` read/edit round trips do not truncate a key one tick earlier.
Multiple ordered key edits for one layer/property publish atomically; mixed-track
batches reject without partial changes. The playback clock conversion is unchanged.
The single 80-byte key directly includes `transformFlip` at byte 68 for
None/X/Y/Z reflection. Existing transform interpolation/easing applies unchanged;
this introduces no alternate layout or managed API change (roadmap 6.103).
Visibility accepts only `NONE` interpolation because evaluation is stepped. Unsupported
property/interpolation/value combinations are rejected. `KeyRemove` uses exact converted ticks;
a missing key rejects the asynchronous commit with `NotFound` and leaves the timeline intact.
Transform-key publication resamples only the target at held time before reporting
Presented; removal of the last transform key restores the canonical pose. Clocks,
actions and transient overrides remain intact. A paused loaded C-export reproduction
failed before this correction and passes afterward (roadmap 6.102).
Opacity keys likewise resample at publication and restore canonical opacity after
last-key removal. Static-paint visibility keys refresh held drawing selection;
last-key removal restores canonical visibility. These pass paused loaded C-export
checks (roadmap 6.104). Ordinary group/spawn visibility publication now refreshes
supported descendants parent before child, including latent paint/pose state while
hidden. Root clocks, action flags, chapter/default-spawn state and overrides remain
intact. Queue/preparation/publication revalidate importer ownership and subtree
support (roadmap 6.106). Nonroot timeline groups and media/instance/other-resource
descendants explicitly reject visibility-key edits as Unsupported; their clock and
lifecycle refresh remains open. These limits also apply to visibility-key removal.

Static paint additionally supports stepped Loop and tick-valued Offset keys.
Offset uses the direct key structure's `uintValue`; Loop retains its strict boolean
value. Publication reselects at held time, including hidden paint, without changing
the root playback intent. Other paint implementations reject these live channels.
Canonical repeat uses the dedicated paint setter/getter described in section 6,
and remains distinct from the Loop-evaluated repeat count.

### 8.3 Spawn and hierarchy

For a paint merge, queue one complete replacement on the upper drawing
then call `ImmAuthoring_PaintMergeDown` with upper and lower layer IDs.
Discard pending edits on failure. Both layers must contain exactly one
drawing and one frame. The editor handles coordinate conversion and
animation compatibility. Native code checks adjacency, revision and
combined stroke count, prepares both retirements, then publishes the
replacement and lower layer removal together. Requires updated binaries.

For a group, prepare an empty single-frame paint sibling immediately above
it and queue its replacement geometry. `ImmAuthoring_GroupFlatten` takes
the group ID and destination ID. Native validation counts all strokes in
the nested static paint layers. It rejects sequences and non-paint leaves.
The final commit publishes the replacement and removal together. The
caller handles visibility, key compatibility and coordinate conversion.

Spawn updates support sphere or axis-aligned box volume, floor/eye tracking, per-axis
locomotion mask, and the owning layer's rigid transform. Validation rejects invalid enums/masks,
non-finite values, non-positive radii/scale, inverted bounds, and non-unit quaternions. Volume
and transform publish together; default selection targets an existing spawn layer ID.
Manager Exit clears cached spawn pointers/selection before layer disposal, and Enter
resets selection when the next document has no default. Invalid/unloaded spawn queries
return empty defaults; invalid ordinals cannot change a valid selection. Native lifecycle,
viewpoint policy and DirectX paint regressions pass locally (roadmap 6.56). Returned
names remain borrowed through the legacy native getter; this does not establish
concurrent query/teardown safety. Unity/Godot wrappers now use a protected snapshot
and copy labels into caller-owned storage before UTF-8 encoding. Unity's returned
UTF-8 buffer is per-thread until its next query; Godot retains its fixed-size ABI
and truncates only at a code-point boundary. A native Windows export check proves
Unicode spawn labels and owned snapshots across rename/deletion; positive Godot
runtime acceptance remains separate.

Layer enumeration is a separate owned-copy path: GetLayerCount/GetLayerInfoByIndex
now validate document-table bounds/usage and synchronize with CPU/GPU publication.
Each returned record owns its short/full-name buffers; count and record calls do
not form an atomic whole-document enumeration. Local Windows WARP checks passed
33,478 records during 200 group publications, and twelve rendered playback cases
pass (roadmap 6.93). Stop readers before synchronous shutdown/Deinit. Other legacy
borrowed queries and concurrent decoding are outside this acceptance.

Unity's exported GetLayerDiagnostics copies exactly the existing 44-byte managed
scalar contract from an owned internal snapshot. The larger internal Player
structure must never be passed directly across this boundary. The live-edit lab
exposed the previous overrun/misordering; a guarded loaded C-export check now
verifies the output boundary and all eleven fields (roadmap 6.108). The public
managed signature and structure are unchanged.

External Unity/Godot performance queries return a synchronized numeric snapshot of
the latest completed display counters, rather than partially reset working counters.
No-document rendering clears it; disabling also rejects late publication. This is
player-wide submission telemetry, not per-document or GPU-presentation acceptance.
Native concurrent snapshot and DirectX lifecycle checks pass locally (roadmap 6.56);
the unresolved Android readiness failure still requires replacement device evidence.

Layer creation supports `Group=0`, `Paint=1` and `SpawnArea=2`, with an existing group parent and bounded
UTF-8 name. Paint begins visible/identity/opacity 1, non-timeline, with one empty
drawing and frame zero mapped to it, repeat 1, version 1, and the document frame
rate (30 when unset). Preparation initializes a detached layer, reserves sequence,
parent and handle capacity, and prepares paint renderer resources. Publication adds
hierarchy and the drawing handle atomically; query that handle after Presented and
use existing geometry operations. Failure/unload cancels the renderer slot before
destroying either drawing or the pending layer. Windows DirectX create/fill/delete,
CPU/GPU/presentation rejection and CPU-prepared pending unload/reload pass locally
(roadmap 6.54). This is not other-backend or in-flight-upload cancellation acceptance.

Reparent supports sibling reorder and cross-parent moves, rejecting roots, cycles, invalid
indices, and non-group destinations. Cross-parent preparation builds all affected subtree full
names and destination capacity; presentation updates topology/names together with rollback on
unexpected insertion failure.

Spawn creation starts visible/identity/opacity 1, non-timeline, Floor tracking, a
sphere centered at the origin with radius .01, no translation axes and no preview.
Creation preserves default/active selection, including none; select explicitly with
existing APIs. Spawn properties remain editable through SpawnAreaSet.

Spawn-containing creation/deletion/reparent prepares the prospective depth-first
viewpoint list and cache capacity before publication. Publication copies the list
without allocation, preserves surviving active/default layer identity across ordinal
changes, clears deleted references, marks the spawn cache dirty and invalidates stale
ordinal snapshots. It does not restart playback/chapter state. CPU lifecycle, injected
cache rejection and pending unload checks pass locally (roadmap 6.58-6.59).

Deletion supports a non-root subtree containing ordinary non-timeline groups, static
paint and non-timeline spawn, picture and model layers. Preparation collects every drawing and publication validates all renderer slots
and reserves retirement capacity before detaching hierarchy/storage. All drawings transfer
to deferred retirement, including frame-referenced drawings, and their handles are invalidated
before empty layers are destroyed. Active asynchronous import returns busy; instance links
into the target subtree reject deletion. Sound, instance and timeline
descendants remain unsupported. Windows DirectX nested-paint deletion, retirement and
injected rollback pass locally (roadmap 6.53); other backends need replacement evidence.
Preview-asset construction and media layer creation remain outside the delivered live layer-creation ABI.

### 8.4 Result taxonomy and diagnostics

| Code | Name | Meaning |
|---|---|---|
| 0 | `Ok` | Call succeeded; for commit, queued rather than necessarily presented |
| -1 | `NotFound` | Missing document, committed object, or requested key |
| -2 | `InvalidArgument` | Malformed structure/count/value/range |
| -3 | `Unsupported` | Unsupported surface, content, or ABI version |
| -4 | `InvalidState` | Detached/invalid lifecycle or invalid batch shape |
| -5 | `OutOfMemory` | Allocation failure |
| -6 | `ValidationFailed` | Invalid proposed hierarchy/reference state |
| -7 | `QueueFull` | Operation/commit capacity occupied, or drawing storage temporarily owned by background import |
| -8 | `DependencyFailed` | Reserved dependency-failure result |
| -9 | `Cancelled` | Cancellation/lifecycle invalidation |
| -10 | `RendererFailed` | Replacement renderer preparation/presentation failure |

Immediate validation failures leave the submitted operation unapplied. Asynchronous failures
are exposed in commit status with result, command index, and object where available. Structured
results are the application error interface; normal-operation logs must not emit per-point data.

The shared viewer probe uses `[IMM_LIVE_EDIT...]` diagnostic prefixes and
`IMM_VIEWER_LIVE_EDIT=<frame>`. `IMM_LIVE_EDIT_TRACE_FRAMES=1` enables model/renderer-pair
tracing. Failure controls include `IMM_LIVE_EDIT_FAIL_PREPARE_CPU`,
`IMM_LIVE_EDIT_FAIL_PREPARE_GPU`, and `IMM_LIVE_EDIT_FAIL_PRESENT`.
The managed coordinator uses `[IMM_AUTHOR_PREVIEW]`; the old plan's other proposed subsystem
prefixes are not a delivered logging requirement.

## 9. Recorded validation and limits of the evidence

The following evidence was recorded before this consolidation; it was not rerun on 2026-10-14.

1. Original managed delivery (2026-07-19): early Phase 4 verification passed 21 PlayMode tests;
   Phase 5 recorded two 29/29 runs; the detailed Phase 6 contract records two 37/37 runs. These
   are successive historical suites, not current counts or proof of later spawn/live coverage.
   The original lifecycle gate exercised 100 compile/load/play/unload cycles.
2. Geometry replacement: Windows DirectX normal replacement reached `Presented` and changed
   drawing bounds. Injected CPU/GPU/pre-presentation failure produced `Rejected` with unchanged
   target bounds. Delayed DirectX, OpenGL, and standalone Windows Vulkan runs each sampled 61
   target frames with matching model geometry and renderer slots across the transition.
3. Hosted run `35453794170` exposed Android Clang override/type portability failures despite
   successful independent jobs. Fixed-width export definitions and consistent overrides fixed
   local Android native builds; that failed run is not an accepted full validation result.
4. Hosted run `35463143679` passed the macOS standalone Metal contract and Android standalone
   GLES/Vulkan device jobs plus the other executed validation jobs. Android captured unchanged
   baseline output before invoking the live probe. The earlier inconclusive standalone Windows
   Vulkan attempt was superseded by a completed successful probe.
5. Hosted run `35471831849` passed the executed build/core/web/iOS/engine/GPU/device/evidence
   jobs with backend-owned retirement, including Unity/Godot coverage. This is evidence for
   that slice, not blanket live authoring acceptance for all consumers.
6. Hosted run `35499760852` passed every executed job for drawing creation. Later frame,
   property, key, spawn, and hierarchy slices have recorded local Windows DirectX probe
   evidence; do not inherit all-platform coverage from earlier runs without checking reports.
7. The shared probe now exercises replacement, atomic create-and-map, restore-and-delete,
   canonical properties under overrides, key insertion/removal, spawn changes when available,
   group creation, reorder, cross-parent movement, and group-subtree deletion through revision
   13. Latest focused hierarchy commits were dated 2026-09-20. Probe coverage is not the same
   as managed SDK coverage, a complete failure matrix, or matched latency acceptance.

Android Vulkan direct-display portability remains a separate integration issue: a local phone
can expose a 1x1 Unity Vulkan display render buffer while the camera surface is full resolution.
That does not negate standalone/Firebase Android Vulkan rendering or live-probe evidence.

## 10. Delivery milestones and acceptance

Milestone numbering is retained to make existing discussions understandable. Implementation
and acceptance are separate: no milestone is complete merely because its APIs exist.

| Milestone | Current assessment | Exit requirements |
|---|---|---|
| M0: architecture/harness | Architecture consolidated; harness partly established | Keep compile/reload baseline, failure injection, revision-consistency checks, and reproducible evidence |
| M1: one-drawing vertical slice | Substantially implemented; formal acceptance pending | Atomic old-or-new presentation, safe retirement, session/handle/status contracts, property distinction/drawing deletion, no IMM encode/parse, regressions, Large edit under 50 ms |
| M2: editing breadth/cache correctness | Partially implemented | Finish agreed layer lifecycle/batch scope, verify derived caches for every operation, property edits under 2 ms, no unrelated rebuild |
| M3: save/publish | Outstanding | Serialize an explicitly selected presented revision; define unresolved-commit behavior; preserve compatibility and round-trip/render baselines |
| M4: managed cutover | Outstanding | Map managed transactions/revisions and diagnostics onto live native commands; pass managed tests on the live path; remove IMM byte processing from interactive preview |
| M5: surfaces/platforms | Early viewer/backend groundwork delivered | Integrate Unity sample/viewer and validate supported operations/lifetimes/latency on each supported platform/backend; report unsupported surfaces explicitly |
| M6: measured optimisation | Deferred | Only pursue a demonstrated interaction bottleneck after correctness and earlier acceptance |

M3 save must never observe a partially prepared batch. Its API must either reject unresolved
newer commits or explicitly select a presented revision. Existing managed export does not
establish this live-save guarantee. IMM remains the persistence, import, publish, and process
boundary format; explicit compatibility preview may still compile/reload during migration.

### 10.1 Measurement and regression requirements

Extend the benchmark with `edit-property`, `edit-geometry-small`, `edit-geometry-large`,
`edit-add-drawing`, `edit-destroy-drawing`, and `edit-timeline`, retaining `edit-document` as
the full-reload comparison. Use Small/Medium/Large matched workloads and artifact hashes.
Report ABI validation/copy, queue latency, CPU preparation, GPU preparation/upload, and time
from `Commit` to presented revision, with median and p95. State workload geometry/key counts,
platform/backend, build, and failure outcomes. Do not substitute queue-call duration for
visible presentation latency.

Acceptance checks must establish:

1. Non-authoring playback remains unchanged; additive plugin exports and managed compatibility
   are checked with the repository's export verifier and consumer coverage.
2. Existing content load/export baselines remain valid using
   `tests/tools/verify_imm_baseline.py` and render-metric comparisons.
3. `tests/tools/run_player_regressions.py` passes the player-facing regression set; relevant
   platform jobs retain their required gates.
4. Failure injection covers CPU/GPU allocation or upload, pre-presentation failure, unload
   during preparation, and invalid cross-reference: old state remains active and resources
   are released. Existing examples do not substitute for missing cases.
5. Every sampled frame during publication has matching model/renderer revision. Verify stale
   handles, deletion references, overrides, hierarchy/name consistency, and spawn caches.
6. Save/round-trip and managed live-path checks are added when those milestones exist.

### 10.2 Next work and stop conditions

Roadmap section 6.52 adds a passing Windows CPU-only native cancellation harness:
queued and CPU-prepared group creation can be interrupted by unload without
publication; session queries are invalidated and reload supports fresh edits.
Invalid parent/cycle/root references and deleted group IDs are rejected. It is
required in Windows CI. Paint geometry/GPU-resource cancellation, stale drawing
handles and resource-release accounting require separate evidence: roadmap 6.54
now covers CPU-prepared paint-creation cancellation/unload/reload and renderer-slot
release locally, while 6.53 covers stale handles after paint-subtree deletion.
Cancellation during an in-flight GPU upload and broader backend accounting remain open.

Roadmap 6.64 adds a passing Windows D3D11 test after nonempty GPU preparation and
before publication. Held/control RGB images match exactly; the old selected
geometry/token stays active, the unpublished token is cancelled once, old session
queries fail before reuse, and reload supports a healthy visible replacement.
`IMM_LIVE_EDIT_HOLD_GPU_PREPARED` is an opt-in diagnostic hold; preparation runs
once across held frames. This covers uploaded, unpublished resources, not resources
already submitted for rendering, fence completion, leak counts or other backends.

Roadmap 6.65 fixes legacy seek-then-immediate-pause ordering: a valid loaded,
entered document now evaluates its requested pose during SetTime, before a queued
Pause can suppress evaluation. Paused seeks remain paused. The new CPU regression
fails before the fix and passes afterward. Static/pretessellated draw counters now
clear even when no paint layers are visible. An Android producer exposed the
missing-paint failure; its replacement non-XR producer now passes with visible IMM
content and unchanged occlusion thresholds. The URP producer also passes its
actual acceptance report. The strict Android artifact also passes; full
multiplatform acceptance is recorded in roadmap 6.77 and 6.82. Roadmap 6.66 records
the D3D11 structured-buffer view leak repair with direct WARP COM ownership proof
and passing visible cancellation/property regressions, now included in accepted
full hosted source 47a0240d. Broader resource accounting and in-flight completion
remain open; later repeat milestones await the newer full run in roadmap 6.89.

1. Close the acceptance evidence gap for the implemented vertical slice: add matched live-edit
   measurements and audit the regression/failure matrix before claiming M1 completion.
2. Static paint/group subtree deletion now has local DirectX lifecycle evidence. Complete
   agreed lifecycle coverage for other descendants and reference handling with explicit
   resource retirement; keep unaccepted types unsupported. Paint creation now prepares
   implementation/renderer resources before publication. Spawn creation/deletion and
   atomic cache updates now pass CPU checks (6.58); their backend acceptance remains open.
3. Complete the agreed M2 scope, then implement presented-revision save/publish and managed
   cutover in that order. Preserve the original compatibility path until the relevant live
   surface/backend is accepted.
4. If the Large M1 edit cannot meet 50 ms without unrelated work, stop expanding mutation
   breadth and profile the limiting stage. Follow
   [the performance investigation procedure](../code/projects/web/performance/INVESTIGATION_PROCEDURE.md)
   for web performance work; record baseline, plausible end-to-end saving, experiment budget,
   acceptance checks, and stop condition before changing production behavior.
5. Keep live authoring gated off on a backend that cannot provide atomic publication/resource
   lifetime. Never silently compile/reload while reporting live-edit latency.
6. Do not promote an optimisation that only creates CPU headroom without the required visible
   latency benefit. Compare independent changes on matched artifacts and retain rejection
   decisions; revisit only with new evidence or a changed target.
7. Do not promise persistent IDs, arbitrary mixed batches, new media types, or an editor UI as
   incidental additions. Each requires explicit scope/contract work.

## 11. Retained implementation decisions

The previous experimental chronology is condensed here so rejected approaches are not retried
without new evidence:

1. Direct active-geometry mutation, index-based identity, in-place active-slot refresh, and
   document dirty queues were replaced by owned batches and prepared publication.
2. Immediate GPU layer teardown/rebuild hung the viewer; reinitializing an existing live
   static-renderer slot caused an access violation. Those paths are not atomic publication.
3. Clearing a drawing to zero geometry hung the viewer. Explicit reference-checked drawing
   deletion and backend retirement replaced that workaround.
4. A three-frame destruction delay avoided one observed hang but did not prove GPU completion.
   Both the fixed delay and player-level frames-in-flight guess were removed.
5. Compact batch point vectors replaced fixed-capacity importer-element payloads, which cost
   roughly 512 KiB per element even for short strokes. Temporary importer storage remains
   confined to preparation.
6. Playback overrides are transient. Canonical authoring properties and their query surface
   are separate, and animation evaluation must not overwrite authored base values.
7. The old plan's estimated engineer-month totals and completion claims are historical and
   are not estimates or acceptance results for the remaining live editor work.
