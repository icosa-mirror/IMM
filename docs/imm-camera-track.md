# IMM directed camera track v1

A camera is a lens attached to a group. The group owns its name, placement,
parenting, pivot and transform animation. Names can be edited freely. Multiple
cameras can frame the same scene. Neither the lens nor a cut changes layer
visibility, the viewer's spawn area, or the headset pose.

## Wire format

The optional top-level chunk has the eight ASCII bytes `Cameras ` (one trailing
space), a little-endian uint64 payload length, then the payload below.
Write it once after `Sequence` and before `Restable`. Include the chunk in
absolute resource offsets. Omit it for an empty track.

| Payload field | Storage | Meaning |
|---|---|---|
| Version | uint32 | 1 |
| Default | uint32 | Camera group before the first cut |
| Camera count | uint32 | 1 through 4096 |
| Cut count | uint32 | 0 through 1048576 |
| Cameras | 12 bytes each | uint32 group, float32 vertical FOV in degrees, float32 width divided by height |
| Cuts | 12 bytes each | uint64 root tick, uint32 group |

All fields are little-endian with no padding. Group references are zero-based
preorder indices of **all** layers in the serialized tree, including root at 0.
They are unrelated to asset IDs. The writer converts live handles at save time.
Each camera references a different group. Default and cut targets must be listed
cameras. FOV is finite and strictly between 0 and 180. Aspect is finite and
positive. Lens values are constant per camera in v1. Resolution is a player
or output setting.

Cut times are strictly increasing, fit a nonnegative int64 and use 12,600 ticks
per second. A cut applies at its tick. Use the evaluated local root clock,
including stops, repeat wrapping and finite ends. Sample the chosen group's
evaluated world transform, which already includes ancestor timing and motion.
The optical axis is local −Z with +Y up. Scale changes placement through the
hierarchy and does not zoom the lens.

## Consumers

1. Native exporters set `ImmCore::CameraTrack` on `ImmExporter::Sequence`
   using group IDs before writing. The importer exposes the track and
   `ImmImporter::Sequence::EvaluateCamera` for clients with their own clock.
2. `ImmPlayer::Player::EvaluateCamera` reads the current shot and document-space
   pose under the player lock. Pass −1 for directed playback or a camera group
   ID for a fixed monitor. The Unity plugin exposes `ImmGetCameraTrackV1`,
   `ImmEvaluateCameraV1` and `ImmAuthoring_SetCameraTrackV1`. The C ABI cut
   includes a reserved zero uint32 for alignment. Never serialize that padding.
3. Unity consumers can use `ImmDocument.TryGetCameraTrack` after load and
   `TryEvaluateCamera(out var lens, out var pose)` each frame. The pose uses
   Unity document-local coordinates. Apply document placement once. Set the
   output camera's vertical field of view and fit the viewport to the aspect.
   Keep the normal player view if no shot is available. VR players can ignore
   the track entirely.
4. Queue `ImmLiveDrawingEdits.SetCameraTrack` as one standalone edit, commit
   and wait for presentation before saving. Empty arrays and default −1 clear
   the track. Removing a group omits its camera and cuts. A removed default
   falls back to the first remaining lens. A temporarily suspended group can
   regain its camera on restoration if the track has not been replaced.

## Compatibility

An older reader that skips unknown top-level chunks sees standard groups.
An older writer may discard the chunk or invalidate references when changing
the hierarchy. The v1 reader skips unknown versions. The scene rewrite path
refuses to remap an unknown camera version. Direct paint edits that copy the
original scene prefix preserve it. Malformed v1 payloads fail validation.

The native Windows authoring test exercises export, cut boundaries, explicit
monitor sampling, animation, structural edits and reload. The unchanged
Windows stroke reader also loaded the generated scene and clock fixtures.
These checks do not establish compatibility with every external player.
