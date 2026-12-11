# Build size inventory and query contract (schema 1)

Install WebGL Optimizer 2.11.3 or point the Unity package dependency at this checkout:

```json
"com.yoeristaal.webgloptimizer": "file:E:/Github/webgl-optimizer"
```

Build the player normally. The Editor callback writes a durable pending ticket before the build, updates it after postprocessing, and exports when the Editor is idle. Initialization after a domain reload resumes pending capture using Unity's latest report, validating build start time, output path and finalized GUID. Quit also attempts a flush. Build wrappers should explicitly capture after `BuildPipeline.BuildPlayer` returns to guarantee the export before a forced process exit:

```csharp
var report = BuildPipeline.BuildPlayer(options);
if (report.summary.result == UnityEditor.Build.Reporting.BuildResult.Succeeded)
    CrazyGames.Reporting.BuildSizeInventory.Capture(report);
```

Use `BuildOptions.DetailedBuildReport` for best coverage. Unity may still return empty packed data on an incremental build: `packedAssetsAvailable: false` and the coverage notes explicitly mark this as missing coverage, and packed deltas are rejected. A successful file inventory does not imply asset attribution is available. If attribution remains empty, consider a deliberate `BuildOptions.CleanBuildCache | BuildOptions.DetailedBuildReport` rebuild in your build wrapper. The exporter does not change build options or clear caches itself. No instrumentation is needed in player/game code. Exporting a saved report does not rerun the build or reconstruct historical importer settings.

After creating sprite atlases or changing atlas membership, unchanged incremental WebGL output sizes can justify a clean comparison build. Save the intended atlas/importer settings, verify atlas inclusion, and deliberately rebuild with `BuildOptions.CleanBuildCache | BuildOptions.DetailedBuildReport` into a clean, dedicated output directory. Keep scenes, platform, profile and compression settings comparable. Unity documents [CleanBuildCache](https://docs.unity3d.com/6000.3/Documentation/ScriptReference/BuildOptions.CleanBuildCache.html) as clearing cached build results and rebuilding scripts and player data. Compare the completed packed entries and delivered files, including final compressed artifacts; intermediate files may still change before the build finishes. A reduction after the clean rebuild is a measured result. Stale incremental data or atlas invalidation remains a possible explanation unless independently reproduced; the size change alone does not prove a cache defect. A source sprite's RGBA32 importer format also does not establish that its original texture was shipped when a compressed atlas may replace it—prioritize actual packed contributions.

For an existing successful build, use **Tools > WebGL Optimizer > Export latest build inventory**, or call:

```csharp
CrazyGames.Reporting.BuildSizeInventory.ExportLatest(); // void, usable with -executeMethod
string resultJson = CrazyGames.Reporting.BuildSizeInventory.ExportLatestJson("{}"); // Beacon method
string path = CrazyGames.Reporting.BuildSizeInventory.CaptureLatest();
var report = CrazyGames.Reporting.BuildSizeInventory.Read();
var largest = CrazyGames.Reporting.BuildSizeInventory.LargestAssets(20);
var warnings = CrazyGames.Reporting.BuildSizeInventory.Findings("warning");
string[] stale = CrazyGames.Reporting.BuildSizeInventory.StaleReasons();
```

Beacon's method operation requires a public static string method with one string parameter. Invoke `CrazyGames.Reporting.BuildSizeInventory.ExportLatestJson` with `json` set to `"{}"`; the returned JSON contains `schemaVersion: 1` and `reportPath`. Input is reserved and currently ignored. For example:

```powershell
beacon --project E:/Unity/Codex/Codex execute method --id export-build-sizes --args '{"method":"CrazyGames.Reporting.BuildSizeInventory.ExportLatestJson","json":"{}"}' --wait --timeout 120
```

The Unity batch entry point remains `-executeMethod CrazyGames.Reporting.BuildSizeInventory.ExportLatest`. All Editor API calls run on the main thread. An export cannot replace a newer successful build, and exporting the same build again preserves its original observation. To inspect new settings, rebuild.

## Files and preservation

Default directory, relative to the **Unity project root** (the directory containing Assets):

```text
BuildReports/WebGLOptimizer/
  latest-success.json           # atomic pointer-by-copy to the latest complete successful snapshot
  <buildId>-<captureTicks>.json  # immutable snapshots for comparisons
  status.json                   # latest attempt state, separate from the successful inventory
  pending-capture.json          # durable identity of the build awaiting capture; removed on completion
```

Paths are exposed by `ReportDirectory` and `LatestPath`. Use `-webglOptimizerReportDirectory <absolute-directory>` to override the directory in batch mode. Store reports outside Assets and outside the build output directory. They contain local paths and asset names; share them deliberately. History is retained until the caller removes it. If `latest-success.json` cannot be read (corrupt, a newer schema, or no `buildEndedUtc`), the next capture renames it to `latest-success.json.corrupt`, logs a warning and continues as if there were no previous snapshot.

The package's headless profile button stores reports in `BuildReports/WebGLOptimizer/headless/<runId>/` in the original project, surviving temporary-project deletion. Query these using `--report`. Their source/settings paths refer to the deleted temporary project, so freshness checks flag unavailable source coverage; captured build sizes remain usable. These runs do not replace the main Editor's latest report.

`status.json` has `schemaVersion`, `state`, `buildId`, `observedUtc`, `message`. States: `Started`, `Succeeded`, `CaptureFailed`. Failed/cancelled builds that never reach postprocessing leave `Started`: this means **unfinished or failed**, never successful. Report-write failures warn without failing the player build. A failed/cancelled/missing build report never overwrites `latest-success.json`.

Recovery waits during building, compiling/importing or an unknown build result. A missing, failed/cancelled or different latest report records `CaptureFailed` and removes the pending ticket rather than capturing the wrong build. Explicit `Capture(report)` also completes its matching ticket, preventing duplicate exports after reload. Forced process termination before the ticket can be written, a missing native Unity report, or a build started before upgrading this callback cannot be recovered automatically: explicitly export the matching successful report or rebuild. Recovery does not establish why an earlier export was missed. The managed recovery regression checks exercise persisted identity and decisions; the Unity reload/callback lifecycle still requires a consuming-project build test.

## JSON size semantics

All byte quantities are integer bytes. **-1 means unknown**, not zero. Unknown per-asset transfer sizes are never apportioned from a compressed container. No savings are guaranteed from an importer warning.

| List/field | Meaning |
| --- | --- |
| `outputs` | Union of Unity `GetFiles()` and all files in the WebGL output folder, including template and StreamingAssets files. Directory scanning may include leftovers: use a clean build directory for exact delivery inventory. |
| `outputs[].fileBytes` | Observed file length on disk at capture. |
| `outputs[].buildReportBytes` | Size recorded by Unity, possibly before compression/postprocessing; may refer to a removed intermediate. |
| `outputs[].compressedDownloadBytes` | Actual disk bytes for `.br`, `.gz` and `.unityweb` artifacts. Does not measure HTTP headers, server recompression, cache hits or which files the page requests. |
| `packedAssets` | Every packed object returned by Unity: source `path`, `guid`, `localId`, `type`, `container`, `packedBytes`. Repeated source paths across objects/containers are retained. |
| `assets[].packedBytes` | Sum of packed object bytes per source path, before download compression. Not additive with source/imported sizes. |
| `assets[].sourceBytes` | Original source file length; package paths resolve via PackageManager. |
| `assets[].importedBytes` | Active target's texture storage size or audio importer preview compressed size, where accessible; otherwise unknown. Texture storage uses Unity's internal inspector API with guarded reflection. |
| `assets[].estimatedRgbaBaseBytes` | Explicit estimate: imported width × height × 4. Excludes mipmaps, block format, overhead, CPU duplicates. Never presented as measured build or download bytes. |
| `assets[].compressedDownloadBytes` | Always unknown: Unity provides no reliable per-source compressed transfer attribution. |
| `assets[].inclusion` | `packed`, `resources-candidate`, or `streaming-candidate`. Candidates are audited without claiming packed inclusion. |
| `findings` | Separate list: `path`, stable `code`, `severity` (`info`/`warning`), `reason`, `evidence`, `recommendation`. Evidence is text or a JSON-encoded settings object. |

The snapshot also records build GUID, timestamps, Unity version, platform, active profile observed at capture, absolute project/output paths, detailed-report/packed coverage flags, coverage notes, settings fingerprint and `staleAtCapture`. Historical build profile identity is not supplied by Unity's report; `profilePath` is capture context. Ensure baseline and after builds use the intended configuration.

Texture evidence includes source/imported dimensions, active effective format and actual imported format, platform override, max size, compression/crunch, NPOT scaling, sprite mode, source alpha, alpha source, alpha usage, mipmaps and readable flag. Alpha pixels are inspected only when the imported texture is already readable and at most 16 million pixels; otherwise usage is explicitly `not-scanned`. The exporter never changes readability or reimports. A non-square/NPOT image is informational. Padding to square may increase allocation; Single→Multiple is not a compression fix and can break references. Readable/mipmap recommendations include their memory/visual tradeoffs.

Audio includes effective codec/quality/load type/sample-rate settings, override, duration/channels/frequency, mono, preload and background flags. Font/TMP and shader objects and their dependent textures appear when Unity reports them. Font fallback/atlas and shader stripping recommendations are review prompts; variant counts are unavailable. External Addressables/AssetBundle contents need separate reports. StreamingAssets uses source/delivered bytes, not invented packed size.

## Queries without opening the Editor

Python 3.9+ standard library only. From any working directory:

```powershell
python E:/Github/webgl-optimizer/Tools~/build_sizes.py --project E:/Unity/Codex/Codex status
python E:/Github/webgl-optimizer/Tools~/build_sizes.py --project E:/Unity/Codex/Codex largest
python E:/Github/webgl-optimizer/Tools~/build_sizes.py --project E:/Unity/Codex/Codex largest --scope outputs
python E:/Github/webgl-optimizer/Tools~/build_sizes.py --project E:/Unity/Codex/Codex largest --metric importedBytes --min-bytes 1048576
python E:/Github/webgl-optimizer/Tools~/build_sizes.py --project E:/Unity/Codex/Codex suspicious
python E:/Github/webgl-optimizer/Tools~/build_sizes.py --project E:/Unity/Codex/Codex unoptimized
python E:/Github/webgl-optimizer/Tools~/build_sizes.py --project E:/Unity/Codex/Codex findings --code texture-alpha-review
python E:/Github/webgl-optimizer/Tools~/build_sizes.py --report E:/reports/after.json delta --before E:/reports/before.json --scope outputs
```

`largest` defaults to 20 packed assets; outputs default to observed `fileBytes`. `suspicious` selects packed contributors ≥1 MiB (`large-packed-asset`). `unoptimized` defaults to warning-level review candidates, not proven defects. `findings` accepts `--code` and `--severity`. `delta` defaults to packed assets and accepts `--scope`, `--metric`, `--limit`; removed/new rows use zero only for genuinely absent rows, while unknown measurements yield `deltaBytes: null`. Output comparisons normalize paths relative to each build root. Cross-platform, different observed profiles and missing packed coverage comparisons are rejected. Hashed filenames are shown as additions/removals, not guessed renames.

Every successful CLI response is JSON: `{ "schemaVersion": 1, "command": "...", "report": "...", "result": ... }`. Failures write `{ "schemaVersion": 1, "error": "..." }` to stderr with exit code 2; successful queries use 0. Missing inventory is a successful `status` query with `stale: true`. Query functions `load`, `largest`, `findings`, `delta`, `status` can also be imported from the script; calls never modify reports.

Run `status` before acting on size data. It checks disk timestamps/sizes, settings fingerprint, missing packed coverage and latest attempt. `StaleReasons()` additionally checks the current Editor platform/profile and Unity dependency hashes. Disk-only status cannot validate imported dependency state or detect every new asset/dependency. A clean status is not proof of complete coverage; always read `coverageNotes`. Capturing an old report flags source/import settings newer than the build. Rebuild for fresh attribution. Changes preserving both timestamps and lengths require Unity dependency checks or a new build.

## Validation

```powershell
python -B -m unittest discover -s Tests~ -p test_*.py -v
./Tests~/validate-compile.ps1 -UnityEditor D:/Tools/Unity/Hub/6000.3.27f2/Editor/Unity.exe
```

The compile check uses real installed Unity assemblies, not API stubs, and removes its temporary project and assemblies. All standalone tests/tools stay in Unity-ignored `~` directories. Query regressions cover unknown metrics, finding filters, asset/output deltas, incomparable builds, stale/missing reports, source/output changes, preservation and CLI JSON errors. Compilation alone does not validate the post-build callback lifecycle; verify the integration with an actual successful build and a failed/cancelled attempt in the consuming project.

Unity references: [BuildReport](https://docs.unity3d.com/6000.3/Documentation/ScriptReference/Build.Reporting.BuildReport.html), [PackedAssetInfo](https://docs.unity3d.com/6000.3/Documentation/ScriptReference/Build.Reporting.PackedAssetInfo.html), [Web distribution size](https://docs.unity3d.com/6000.3/Documentation/Manual/webgl-distributionsize-codestripping.html).
