# Build size inventory and query contract (schema 2)

Install WebGL Optimizer 2.14.1 or point the Unity package dependency at this checkout:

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

Choose **Tools > WebGL Optimizer > Open analysis window** to inspect the results in the **Build logs** tab.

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
| `categories` | Schema 2. One row per category, always in this order: `code`, `data`, `textures`, `audio`, `meshes`, `fonts`, `shaders`, `animations`, `otherAssets`, `streamingAssets`, `templateLoader`, `other`. See [Categories](#categories-and-download-size). |
| `downloadBytes`, `downloadCompressed` | Schema 2. Bytes the Web loader fetches, as stored on disk: `.data`, `.wasm`, `.framework.js`, `.loader.js` and StreamingAssets. `downloadCompressed` is true when every core file is Brotli, gzip or `.unityweb`. -1 for non-WebGL builds or when a core file is missing. |
| `outputs[].category`, `outputs[].download` | Schema 2. Category and download group: `core`, `streaming`, `template` (index.html, TemplateData) or `none` (symbols, files outside the build folder, non-WebGL outputs). |
| `outputs[].uncompressedBytes` | Schema 2. `fileBytes` for uncompressed files; the decompressed length for gzip, and for Brotli when the Editor runtime provides a Brotli decoder; otherwise -1. |
| `packedAssets[].category`, `assets[].category` | Schema 2. Category of the packed object type. An asset takes the category of its largest packed contribution. |
| `assets[].unoptimized`, `assets[].unoptimizedCodes` | 2.13. True when at least one unoptimized finding applies, with its codes. See [Unoptimized assets](#unoptimized-assets). |
| `assets[].model` | 2.13. Model importer settings: `meshCompression`, `readable`, `optimizePolygons`, `optimizeVertices`. |
| `findings` | Separate list: `path`, stable `code`, `severity` (`info`/`warning`), `reason`, `evidence`, `recommendation`. Evidence is text or a JSON-encoded settings object. |

The snapshot also records build GUID, timestamps, Unity version, platform, active profile observed at capture, absolute project/output paths, detailed-report/packed coverage flags, coverage notes, settings fingerprint and `staleAtCapture`. Historical build profile identity is not supplied by Unity's report; `profilePath` is capture context. Ensure baseline and after builds use the intended configuration.

Texture evidence includes source/imported dimensions, active effective format and actual imported format, platform override, max size, compression/crunch, NPOT scaling, sprite mode, source alpha, alpha source, alpha usage, mipmaps and readable flag. Alpha pixels are inspected only when the imported texture is already readable and at most 16 million pixels; otherwise usage is explicitly `not-scanned`. The exporter never changes readability or reimports. A non-square/NPOT image is informational. Padding to square may increase allocation; Single→Multiple is not a compression fix and can break references. Readable/mipmap recommendations include their memory/visual tradeoffs.

Audio includes effective codec/quality/load type/sample-rate settings, override, duration/channels/frequency, mono, preload and background flags. Font/TMP and shader objects and their dependent textures appear when Unity reports them. Font fallback/atlas and shader stripping recommendations are review prompts; variant counts are unavailable. External Addressables/AssetBundle contents need separate reports. StreamingAssets uses source/delivered bytes, not invented packed size.

## Unoptimized assets

An asset is unoptimized when one of these warning findings applies. They are the same rules as the Build Logs **Unoptimized** column, evaluated by `SizeAnalysis.UnoptimizedIssues` from the captured settings:

| Code | Rule |
| --- | --- |
| `texture-uncompressed` | Effective compression is None, or the imported format is uncompressed. |
| `texture-no-crunch` | Compressed automatic format that supports Crunch (DXT/ETC) with Crunch off (`texture.crunchEligible`, the Textures tab rule). |
| `texture-npot-uncompressed` | Non-power-of-two texture that is not rescaled (Sprite/GUI type or Non-Power of 2 = None) with a side that is not a multiple of 4, unless the imported format is known to be compressed. |
| `texture-npot-upscaled` | Non-Power of 2 scaling makes the texture at least 1.5× the source pixels after the max-size clamp. |
| `texture-dimensions` | Imported size over 2048 px on one side; estimated from source size, NPOT scaling and max size when the platform is not active. |
| `audio-pcm` | Effective audio format is PCM. |
| `audio-quality-high` | Vorbis quality above 70% (the Audio tab rule). |
| `model-compression-off` | Model mesh compression is off (the Models tab rule). |

`texture-npot` (info), `texture-readable`, `large-packed-asset` and the other review findings do not make an asset unoptimized. Reports captured before 2.13 only have `texture-uncompressed`, `texture-dimensions` and `audio-pcm`.

```powershell
python E:/Github/webgl-optimizer/Tools~/build_sizes.py --project E:/Unity/Codex/Codex unoptimized
python E:/Github/webgl-optimizer/Tools~/build_sizes.py --project E:/Unity/Codex/Codex unoptimized --format text
python E:/Github/webgl-optimizer/Tools~/build_sizes.py --project E:/Unity/Codex/Codex unoptimized --code texture-no-crunch --category textures --limit 20
```

`unoptimized` returns one row per asset, largest `packedBytes` first (unknown last): `path`, `category`, `packedBytes`, `sourceBytes` and `reasons` (`code`, `label`, `reason`, `recommendation`). `--format text` prints `bytes<TAB>path<TAB>labels` lines and a total instead of JSON. `summary` (and the CLI result JSON) includes `unoptimized`: the asset count, their packed bytes (-1 when any is unknown) and the count per code. In the Editor, `BuildSizeInventory.UnoptimizedAssets(code, category)` returns the same rows.

## Categories and download size

Packed objects are assigned by type: textures (Texture2D, Sprite, Cubemap, RenderTexture, SpriteAtlas…), audio (AudioClip, mixers), meshes, fonts (Font, TMP_FontAsset), shaders (Shader, ComputeShader, ShaderVariantCollection), animations (AnimationClip, Animator controllers, Avatar, AvatarMask), code (MonoScript) and otherAssets (everything else, including MonoBehaviour data such as TMP font assets saved as MonoBehaviour). Web output files are assigned by name: `.wasm` and `.framework.js` are code, `.data` is data, `.loader.js` plus index.html and TemplateData are templateLoader, files under StreamingAssets are streamingAssets. Non-WebGL outputs are `other`.

Per category:

| Field | Meaning |
| --- | --- |
| `packedObjects`, `packedBytes` | Number and serialized bytes of packed objects, before download compression. `packedBytes` is -1 without packed coverage. |
| `outputFiles`, `outputFileBytes` | Number and on-disk bytes of output files in the category. |
| `uncompressedBytes` | `packedBytes` (for packed categories) plus the uncompressed bytes of the category's output files; -1 when any part is unknown. |
| `downloadBytes` | On-disk bytes of the category's fetched output files; -1 when the category has none. Texture, audio and other asset categories are always -1: they share the compressed `.data` file and their download share is never estimated. |

The `data` category is the container for the asset categories: do not add asset `uncompressedBytes` to `data`. Category `downloadBytes` for code + data + templateLoader + streamingAssets sums to `downloadBytes` plus index.html and TemplateData, which the total leaves out.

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
python E:/Github/webgl-optimizer/Tools~/build_sizes.py --project E:/Unity/Codex/Codex summary
python E:/Github/webgl-optimizer/Tools~/build_sizes.py --project E:/Unity/Codex/Codex diff
python E:/Github/webgl-optimizer/Tools~/build_sizes.py --project E:/Unity/Codex/Codex budget --budget wgo-budget.json
```

`summary` returns the category rollup and `downloadBytes` (computed with the same rules for schema 1 reports). `diff` and `budget` compare with `--before`, or by default with the newest earlier snapshot `<buildId>-<ticks>.json` in the report's folder from another build with the same platform and profile; `diff` fails with exit 2 when there is none. `budget` takes `--budget <file>` (default: 30 MiB) and exits 1 on a failed check, 3 on a warning with `failOnWarning`, 0 otherwise.

`largest` defaults to 20 packed assets; outputs default to observed `fileBytes`. `suspicious` selects packed contributors ≥1 MiB (`large-packed-asset`). `unoptimized` lists assets with a known size win (see [Unoptimized assets](#unoptimized-assets)); it no longer returns every warning finding, use `findings --severity warning` for that. `findings` accepts `--code` and `--severity`. `delta` defaults to packed assets and accepts `--scope`, `--metric`, `--limit`; removed/new rows use zero only for genuinely absent rows, while unknown measurements yield `deltaBytes: null`. Output comparisons normalize paths relative to each build root. Cross-platform, different observed profiles and missing packed coverage comparisons are rejected. Hashed filenames are shown as additions/removals, not guessed renames.

Every successful CLI response is JSON: `{ "schemaVersion": 1, "command": "...", "report": "...", "result": ... }` (the response schema, independent of the inventory schema). Failures write `{ "schemaVersion": 1, "error": "..." }` to stderr with exit code 2; successful queries use 0, and `budget` uses 1 or 3 as above. The script reads inventory schemas 1 and 2. Missing inventory is a successful `status` query with `stale: true`. Query functions `load`, `largest`, `findings`, `unoptimized`, `delta`, `status` can also be imported from the script; calls never modify reports.

Run `status` before acting on size data. It checks disk timestamps/sizes, settings fingerprint, missing packed coverage and latest attempt. `StaleReasons()` additionally checks the current Editor platform/profile and Unity dependency hashes. Disk-only status cannot validate imported dependency state or detect every new asset/dependency. A clean status is not proof of complete coverage; always read `coverageNotes`. Capturing an old report flags source/import settings newer than the build. Rebuild for fresh attribution. Changes preserving both timestamps and lengths require Unity dependency checks or a new build.

## Command line and CI

`CrazyGames.Reporting.WebGLOptimizerCli.Run` builds, captures, compares and checks the budget in one Unity call:

```powershell
Unity.exe -batchmode -nographics -quit -projectPath <project> -executeMethod CrazyGames.Reporting.WebGLOptimizerCli.Run [options] -logFile build.log
```

| Option | Meaning |
| --- | --- |
| `-wgoProfile <asset path>` | Build profile to build, such as `Assets/Settings/Build Profiles/LOL.asset`. Default: the active profile, or the active platform's scene list when there is none. A profile that is not active is activated first; also pass `-activeBuildProfile <same path>` so Unity switches platform at startup instead. |
| `-wgoOutput <dir>` | Build output. Default `Builds/WebGLOptimizer/<profile name>`. Relative paths are relative to the project root. Use a clean folder: leftovers are counted as outputs. |
| `-wgoSkipBuild` | Do not build; capture and analyze Unity's latest build report (it must have succeeded). |
| `-wgoBaseline <report.json>` | Snapshot to compare with. Default: the newest earlier snapshot of another build with the same platform and profile in the report directory. An explicit baseline for a different platform or profile is an error (exit 2). |
| `-wgoBudget <budget.json>` | Budget file. Default: `maxDownloadBytes` 31457280 (30 MiB), warning at 90%. |
| `-wgoResult <result.json>` | Result file. Default `BuildReports/WebGLOptimizer/cli-result.json`. |
| `-webglOptimizerReportDirectory <dir>` | Inventory folder, as before. |

The build uses `BuildOptions.DetailedBuildReport`, then calls `BuildSizeInventory.Capture`. Exit codes: `0` ok, `1` a budget check failed, `2` build or tool error, `3` a budget warning when `failOnWarning` is true. Unity itself also exits with 1 when it cannot run the method (compile errors, no licence): treat a missing result file as an error.

### Result JSON

```json
{
  "schemaVersion": 1, "tool": "WebGLOptimizerCli", "exitCode": 0, "status": "ok", "error": null,
  "profilePath": "Assets/Settings/Build Profiles/LOL.asset", "platform": "WebGL", "buildId": "…",
  "outputPath": "…", "reportPath": "…/<buildId>-<ticks>.json", "baselinePath": "…/<buildId>-<ticks>.json",
  "build": { "skipped": false, "result": "Succeeded", "durationSeconds": 182.4, "totalErrors": 0, "totalWarnings": 3, "outputPath": "…" },
  "summary": { "downloadBytes": 12345678, "downloadCompressed": true, "packedAssetsAvailable": true, "categories": [ … ] },
  "diff": {
    "baselineBuildId": "…", "downloadDeltaBytes": 20480,
    "categories": [ { "category": "textures", "beforeUncompressedBytes": 1, "afterUncompressedBytes": 2, "uncompressedDeltaBytes": 1,
                      "beforeDownloadBytes": -1, "afterDownloadBytes": -1, "downloadDeltaBytes": null } ],
    "growers": [ { "path": "Assets/Art/bg.png", "category": "textures", "beforeBytes": 0, "afterBytes": 524288, "deltaBytes": 524288, "change": "added" } ],
    "shrinkers": [ ], "assetDeltaError": null
  },
  "budget": {
    "source": "wgo-budget.json", "profileKey": "*", "status": "pass", "failOnWarning": false,
    "checks": [ { "name": "maxDownloadBytes", "status": "pass", "measured": 12345678, "limit": 31457280, "warnAt": 28311552, "message": "…" } ]
  }
}
```

`status` is `ok`, `budget-failed`, `budget-warning` or `error`. `diff` is null without a comparable baseline. Growers and shrinkers are the top 20 assets by packed-byte change, using the `delta` rules: rows with an unknown size are left out, and missing packed coverage on either build sets `assetDeltaError` instead. Deltas are null when either side is unknown.

### Budget file

```json
{
  "profiles": {
    "*": { "maxDownloadBytes": 31457280, "warnAtFraction": 0.9, "maxGrowthBytes": 524288, "failOnWarning": false },
    "Assets/Settings/Build Profiles/Poki.asset": { "maxDownloadBytes": 52428800 },
    "Assets/Settings/Build Profiles/Itch.asset": { "maxDownloadBytes": null }
  }
}
```

Settings start from the defaults, then `"*"`, then the entry whose key is the build's profile path. `null` turns a check off. Checks:

- `maxDownloadBytes` compares `downloadBytes` (compressed bytes on disk) with the limit: `fail` above it, `warn` at or above `warnAtFraction` × limit, otherwise `pass`. An unmeasurable size fails.
- `maxGrowthBytes` compares the download growth against the baseline the same way; it is `skipped` without a comparable baseline.
- Both are `skipped` for non-WebGL builds. Unknown keys and invalid values are errors (exit 2).

### CI examples

GitHub Actions on a self-hosted Windows runner with Unity installed:

```yaml
- name: Build LOL and check size
  shell: pwsh
  run: |
    & "$env:UNITY_EDITOR" -batchmode -nographics -quit -projectPath . `
      -activeBuildProfile "Assets/Settings/Build Profiles/LOL.asset" `
      -executeMethod CrazyGames.Reporting.WebGLOptimizerCli.Run `
      -wgoProfile "Assets/Settings/Build Profiles/LOL.asset" -wgoOutput Builds/LOL `
      -wgoBudget wgo-budget.json -wgoResult Builds/LOL.wgo-result.json -logFile Builds/LOL.log
    $code = $LASTEXITCODE
    if (-not (Test-Path Builds/LOL.wgo-result.json)) { Write-Error "Unity did not run the size check (exit $code)"; exit 2 }
    exit $code
- uses: actions/upload-artifact@v4
  if: always()
  with: { name: size-report, path: "Builds/LOL.wgo-result.json" }
```

With a hosted Unity action (for example GameCI), pass the same `-executeMethod` and `-wgo…` arguments as custom parameters and check the result file afterwards.

Unity Cloud Build (Build Automation) runs its own build, so skip the build and gate on its report. In a post-export method, capture and check (not yet tested in Cloud Build: if Unity's latest report is not final there, `Execute` returns 2 with the reason in the result file):

```csharp
public static void PostExport(string exportPath)
{
    var options = new CrazyGames.Reporting.WebGLOptimizerCli.Options { skipBuild = true, budgetPath = "wgo-budget.json" };
    int code = CrazyGames.Reporting.WebGLOptimizerCli.Execute(options, out var resultPath);
    if (code != 0) throw new System.Exception("Size budget failed, see " + resultPath);
}
```

Or run `python Tools~/build_sizes.py --report <snapshot> budget --budget wgo-budget.json` in a post-build script against the inventory exported with the build.

## Validation

```powershell
python -B -m unittest discover -s Tests~ -p test_*.py -v
./Tests~/validate-compile.ps1 -UnityEditor <Unity 6000.3 install>/Editor/Unity.exe
```

The compile check uses real installed Unity assemblies, not API stubs, and removes its temporary project and assemblies. It also runs the recovery checks and the size analysis checks (`Tests~/SizeAnalysisChecks.cs`: categories, rollup, diff, budget and exit codes, with the same fixture numbers as the Python tests). All standalone tests/tools stay in Unity-ignored `~` directories. Query regressions cover unknown metrics, finding filters, asset/output deltas, incomparable builds, stale/missing reports, source/output changes, preservation and CLI JSON errors. Compilation alone does not validate the post-build callback lifecycle; verify the integration with an actual successful build and a failed/cancelled attempt in the consuming project.

Unity references: [BuildReport](https://docs.unity3d.com/6000.3/Documentation/ScriptReference/Build.Reporting.BuildReport.html), [PackedAssetInfo](https://docs.unity3d.com/6000.3/Documentation/ScriptReference/Build.Reporting.PackedAssetInfo.html), [Web distribution size](https://docs.unity3d.com/6000.3/Documentation/Manual/webgl-distributionsize-codestripping.html).
