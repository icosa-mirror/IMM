# Stroke query benchmark

Run from the repository root with PowerShell 7, VS 2022 C++ tools, .NET 10, Python and a Unity sample project that has already compiled. Supply the path to MSBuild if it is missing from PATH.

```powershell
pwsh -File code/appImmUnity/tests/run-stroke-query-benchmark.ps1 -MSBuild MSBuild.exe
```

The script uses Unity's Bee response file to compile the shared runtime in Release mode. It builds a private D3D11 WARP test DLL in `build/stroke-query` with the production authoring entry points and test process setup. Keep that DLL out of Unity. Each document runs in a fresh process.

## Workload and measurements

Windows x64, MSVC Release, .NET 10 with tiered compilation disabled. The generated drawings shuffle 32-point ribbon, round, elliptical and square strokes on a grid. The imported case uses the largest first-frame paint drawing in `exampleImmFiles/sample1.imm`. Forty fixed positions sample stroke midpoints with a small offset and every fifth position deliberately far away. Radius or box half extent is 0.03 drawing units. The sweep travels (0.04, 0.02, 0).

The baseline reads back strokes in descending order and runs the previous editor distance test, including its early exit. Native queries test packed brush geometry. The algorithms can disagree at edges. The timing comparison uses the same positions and runtime for both. It excludes Unity frame processing and any subsequent reads of selected strokes.

Median / p95 in microseconds after three warmups. The baseline uses 40 samples. Each native shape uses 1,000 samples cycling through the same positions.

| Drawing | Old nearest | Native nearest | Sphere | Swept sphere | Box |
|---|---:|---:|---:|---:|---:|
| Imported 616 | 1000.8 / 1160.5 | 6.8 / 10.1 | 6.8 / 9.6 | 9.3 / 15.2 | 4.7 / 7.2 |
| Generated 1,000 | 2811.8 / 4367.3 | 74.9 / 146.5 | 81.9 / 155.5 | 236.3 / 370.7 | 208.1 / 398.1 |
| Generated 10,000 | 27638.1 / 29370.2 | 62.8 / 156.5 | 61.5 / 150.4 | 203.7 / 312.6 | 152.9 / 410.4 |

| Drawing | First query including build (µs) | Index capacity (bytes) | Old managed bytes/query | Warm native managed bytes/query |
|---|---:|---:|---:|---:|
| Imported 616 | 123 | 11,072 | 1,005,312 | 0 |
| Generated 1,000 | 202 | 14,144 | 3,767,370 | 0 |
| Generated 10,000 | 2,562 | 178,304 | 42,720,000 | 0 |

The first call is a miss after warming the binding with a stale revision. Index bytes cover the tree and ordinal arrays, excluding packed geometry, allocator overhead, caller-owned hit storage and transient rebuild memory. Managed bytes use `GC.GetAllocatedBytesForCurrentThread` with reusable result arrays. Growing a buffer, loading points and creating undo records can allocate.

## Editing

The native swap benchmark alternates two prepared snapshots 100 times. Only stroke zero moves. Each indexed swap compares bounds across the drawing and refits one leaf and its ancestors. Median / p95 swap times in µs were 0.1 / 0.1 without an index at both sizes, 1.7 / 1.8 indexed at 1,000 strokes and 19.1 / 22.1 indexed at 10,000.

A separate managed test replaces one stroke, commits and pumps presentation 23 times including warmups. It verifies the old position misses, the new position hits and all 23 updates refit without rebuilding. Median indexed wall time was 1.11 ms at 1,000 and 6.84 ms at 10,000, with 2,160 managed bytes per edit. Unindexed runs took 1.30 and 7.88 ms. Run-to-run variation in the full edit exceeds the isolated refit cost.

The memory-load test disables point retention and checks all four shapes, transformed coordinates, exposure, revision failure and buffer retry. The benchmark does not exercise Unity input, IL2CPP or Quest hardware. Dense overlap and long strokes can raise candidate costs. These numbers do not predict headset frame rates.
