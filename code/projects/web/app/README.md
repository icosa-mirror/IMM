# IMM web player

This directory contains two consumers of the shared Wasm decoder and Three.js
adapter:

- `index.html` is the Three.js browser app. It owns its renderer, canvas, camera,
  controls, and render loop and accepts local files or same-origin/CORS URLs.
  It loads the bundled `sample1.imm` by default, keeps both source controls
  available while loading, and can paste an HTTP(S) IMM URL from the clipboard.
  Authored spawn areas appear as named viewpoints. The authored initial spawn is
  used on load, and timeline `MakeDefault` actions move to the viewpoint selected
  by a chapter or seek. Fly/free-look navigation is the default, with orbit as an
  optional mode. The Quality selector defaults to Normal (1x render scale, matching
  native's default pixel density); High uses the display pixel ratio capped at 2x.
  In WebXR, Normal uses the runtime-recommended eye-buffer size and High requests
  a 1.5x eye-buffer scale while retaining antialiasing. Because WebXR fixes the
  framebuffer for a session, a choice made while presenting takes effect on the
  next XR entry. The choice is stored locally.
- `embed.html` is the integration fixture. The host owns one renderer, canvas,
  scene, camera, and render loop; the IMM adapter contributes an `Object3D`
  subtree to that scene so host and IMM geometry share the depth buffer.

Both render all five IMM paint brush types and the complete Phase 3 playback
model. Paint decoding and indexed-geometry packing run in the decoder worker;
the main thread creates and uploads Three.js resources. Picture support covers
2D, viewer-locked, mono/stereo equirectangular, cross-cubemap, and
vertical-strip-cubemap layers.

`ImmThreeView` also applies the native double-sided, unlit, vertex-RGB coverage
contract to canonical model geometry supplied by a host. The browser fixture
checks opacity coverage, depth state, flipped transforms, and submission-order
independence. This is not a claim that model assets load from IMM files: the
repository's native model import/export functions are serialization stubs, so
the Wasm decoder explicitly returns no model geometry until a real format and
fixture exist.

The Three.js browser app decodes embedded WAV, Ogg Vorbis, and Ogg Opus payloads
through Web Audio. Audio and document playback start automatically on load.
If browser autoplay policy suspends Web Audio, **Enable audio** retries from an
explicit click. Flat and positional layers follow authored visibility, opacity, gain,
looping, transforms, distance attenuation, directional cone/frustum modifiers,
transport pause, seek, and chapter changes. Browser diagnostics report codec
probes, decode failures, active source types, and restart offsets. Ambisonic
layers are currently decoded for capability reporting but explicitly not played
or claimed as spatially correct.

While enabled audio is running, playback advances from
`AudioContext.currentTime`, giving visuals and sources one monotonic clock.
Diagnostics expose current/maximum source drift and browser base/output
latency. Authored waits retain native behavior: active child timelines and
sounds may continue, and a stationary authored sound timeline is not counted
as clock drift.

On browsers with WebXR support, the Three.js browser app also presents Three.js's
VR entry button. The current authored viewpoint becomes the XR reference pose;
the embeddable adapter continues to leave renderer, camera, controls, and the XR
session entirely under host ownership.

## Build decoder assets

Activate the Emscripten version in `../EMSCRIPTEN_VERSION`, then run from the
repository root:

```bash
emcmake cmake -S code/projects/web/decoder -B build/web-decoder-wasm \
  -DCMAKE_BUILD_TYPE=Release \
  -DIMM_WEB_OUTPUT_DIRECTORY="$PWD/code/projects/web/app/public/decoder"
cmake --build build/web-decoder-wasm
```

## Build the reusable library

With the pinned Emscripten environment active, run:

```bash
cd code/projects/web/app
bun install
bun run build:library
```

This command deletes any previous generated decoder output, rebuilds and tests
the decoder, assembles `dist-library`, and verifies the packaged worker import
graph and decoder hashes. Copy the complete `dist-library` directory to a
consumer; do not select individual decoder files or combine files from different
builds. CI runs the same package assembly against the decoder produced in its
clean build job and uploads `imm-three-loader-<commit>` as a downloadable
artifact. `dist-library` is also committed so clean checkouts contain a usable
loader package. On direct pushes to `main` and `develop`, the existing binary-sync
job replaces that tracked directory from the validated CI artifact and commits
any generated changes alongside the Unity and Godot runtime binaries.

## Optional playback panel

The standalone player uses the same panel exported by the loader. Hosts can
mount it after loading an asset and applying its initial authored camera.

```js
import { assetControls, mountIMMControls } from "@immersive-foundation/three-imm-loader";

const controls = assetControls(asset, pose => {
    if (pose) applyAuthoredCamera(pose);
});
const unmount = mountIMMControls(controls, renderer, xrRig, panelContainer);
// Call unmount() before replacing the asset or disposing the viewer.
```

Use the group that parents the XR camera as `xrRig`. Keep applying authored
camera changes from the normal asset update loop. The host controls audio
permission, rendering and entry into immersive VR.

1. Select a viewpoint tile to move there. The selection persists until an
   authored viewpoint change or a seek. More than six views use pages.
2. Use the chapter arrows, rewind and the central Play, Pause, Continue or
   Replay button. Drag the progress strip on desktop to seek.
3. In VR, the panel sits above the left controller. Aim and trigger with the
   right controller or touch a button with the controller tip. On Touch-style
   controllers, A operates the central button, Y toggles the panel and B exits VR.

## Choose a gallery thumbnail

Call `getViewpointThumbnails()` on the `IMMAsset` returned by `loadAsync` or
`parseAsync`. It returns the embedded screenshots in viewpoint order, omitting
viewpoints without a screenshot. An empty array means there is nothing to pick.
The call works after background loading finishes and does not change the camera
or playback. The gallery handles the picker and upload.

```js
const choices = await asset.getViewpointThumbnails();
// Each choice has layerId (the selectViewpoint ID), name and blob.
const selected = choices.find(choice => choice.layerId === selectedLayerId);
if (selected) {
    const form = new FormData();
    const extension = selected.blob.type === "image/jpeg" ? "jpg" : "png";
    form.append("thumbnail", selected.blob, `view-${selected.layerId}.${extension}`);
    await fetch(thumbnailUploadURL, { method: "POST", body: form });
}
```

Use `URL.createObjectURL(choice.blob)` for each picker image and revoke those
URLs when closing the picker. Modern JPEG and PNG images retain their original
bytes. Legacy version 1 screenshots use browser image decoding and a 2D
OffscreenCanvas to correct red and blue channels and return PNG.

## Run the application

```bash
cd code/projects/web/app
bun install
bun run dev
```

Open the displayed local URL and choose `exampleImmFiles/sample1.imm`, or load
the same file by URL. The standalone summary reports decoded, packed, upload,
render, and capability diagnostics. Open `/embed.html` for the shared-scene
fixture. Generated decoder assets under `public/decoder` are ignored by Git.

## Adapter contract

`ImmThreeView` accepts an optional host `WebGLRenderer` and scene parent. It
does not create a renderer, canvas, camera, animation loop, or WebXR session.
The host calls `update(timeSeconds, camera)`, `setTimeSeconds`, or
`setTimeTicks` and renders its own scene, then calls `dispose()` when unloading
the document. The adapter disposes every geometry, material, and texture it
creates and keeps only each paint layer's active drawing resident in WebGL.

## Evaluation frame ownership

The Three.js browser app and `IMMAsset.update()` use one `ImmFrameEvaluator`
per loaded document.
It indexes animation-key groups and reuses frame containers; transform and
playback semantics are unchanged.

`IMMAsset.update()` returns borrowed snapshot state valid until the next update;
consume it immediately. This is also the normal update path used by Gallery Viewer.
`ImmPlaybackController.advance()` still returns independent snapshots. The
package exports `ImmFrameEvaluator`: `evaluateFrame()` returns borrowed state
valid until its next call. `controller.advanceFrame(deltaSeconds, evaluator)`
also applies transport and waiting-timeline offsets. Call `rebuild()` after
changing hierarchy or animation-key structure. Staged resource replacement is
supported without rebuilding metadata.

## Verification

The focused decoder suite includes the Wasm worker smoke and exact buffer tests
for all five brush topologies:

```bash
ctest --test-dir build/web-decoder-wasm --output-on-failure
```

The browser harness launches installed Chrome visibly by default, captures the
fixed 1280×720 standalone and embedded views, compares the standalone capture
to the committed native spatial/color contract, checks deterministic Phase 3
timestamps and every picture mapping, checks drawing swaps and three reload
cycles for WebGL resource growth, and records a 390×844, 3× DPR, four-times
CPU-throttled mobile profile:

```bash
bun run test:browser
```

The same Chrome run verifies that `sample1.imm` exports and decodes all three
Opus layers, enables sources and playback by default, handles autoplay-policy
fallback, resumes and suspends the audio context with transport controls, uses one positional and two flat source
paths, advances visuals from the audio clock within a 50 ms smoke bound, and
restarts each source at deterministic seek/chapter offsets.

Set `IMM_WEB_HEADLESS=1` only for unattended automation. Results are written to
`artifacts/web-native/` and include decode, marshal, pack, upload-render,
CPU-frame, GPU-frame (when timer queries are available), draw-call, triangle,
pixel-ratio, texture/geometry, and JavaScript-heap measurements.

The focused Firefox run verifies worker startup, the complete `sample1.imm`
render, alpha-to-coverage and alpha-hash submission-order invariance, opaque
intersection depth, flipped culling, its three embedded Opus sources,
positional playback, the 50 ms A/V drift bound, and generated PCM WAV decode:

```bash
node node_modules/playwright-core/cli.js install firefox
bun run test:browser:firefox
```

The CI runner permits a suspended Firefox audio clock because its Xvfb session
has no audio sink; codec decoding and all render checks still run there. Local
Firefox runs continue to require a running audio clock and the drift bound.

Private local codec fixtures can be included without copying or serving them by
setting `IMM_WEB_LOCAL_OGG_FIXTURE` and/or `IMM_WEB_LOCAL_WAV_FIXTURE` to their
absolute paths before `bun run test:browser`. Playwright transfers each file
directly through the browser file input; reports retain only the codec label and
decoded layer counts, not the source path or bytes.

Set `IMM_WEB_AUDIO_SOAK_SECONDS` to run a real-time audio-clock soak. The harness
continues across authored stop markers, verifies that document time advances for
the requested duration, and retains the 50 ms maximum drift gate before running
the existing pause, seek, and chapter synchronization checks.

`IMM_WEB_LOCAL_FLOOR_SPAWN_FIXTURE` optionally verifies a private floor-level
viewpoint through the browser file input. The assertion compares the decoded
authored height with the applied desktop camera height and retains only the
tracking label and measured offset.

## GitHub Pages

`.github/workflows/web-pages.yml` is called by the unified build and validation
pipeline whenever its native build runs. It builds and verifies the Wasm
decoder and web application and produces the GitHub Pages artifact. Successful
`main` pipelines deploy that already-tested artifact. The deployed bundle
includes `sample1.imm` and loads it on startup. Pages builds scope the decoder,
Wasm, geometry module, and sample scene beneath the Git commit ID. A small
bootstrap in `index.html` checks a cache-busted `version.json` and reloads stale
HTML with the current release ID. Local builds continue to use unversioned
asset paths; `VITE_IMM_DEFAULT_SOURCE` can still override the initial scene.
