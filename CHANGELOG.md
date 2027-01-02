# Changelog

## [2.14.1] - 2026-12-22

### Fixed
- Moved **Open analysis window** under **Tools > WebGL Optimizer** so the window command and inventory export no longer compete for the same menu path.

## [2.14.0] - 2026-12-17

### Added
- Textures tab: sortable Width and Height columns show imported dimensions in pixels after max-size downscaling, NPOT scaling and active platform overrides (for example, 1024×512 limited to 256 shows 256×128).

## [2.13.0] - 2026-12-14

### Added
- Unoptimized assets: one shared rule set (`SizeAnalysis.UnoptimizedIssues`) flags textures that are uncompressed, crunchable without Crunch, non-power-of-two with a side that is not a multiple of 4 (blocks DXT/ETC compression), scaled up by Non-Power of 2 scaling, or over 2048 px; PCM audio and Vorbis quality above 70%; and models with mesh compression off. Review notes (NPOT that compresses fine, Read/Write, mipmaps, alpha, large assets) are not flagged.
- Build Logs tab: an **Unoptimized** column with a warning icon, short labels and a tooltip with reasons and fixes, checked against current import settings for the active platform (nothing is loaded or reimported); an **Only unoptimized** filter; a count and size of flagged rows; and **Copy unoptimized list**, which copies bytes, path, labels and reasons as tab-separated text, largest first.
- Inventory: `assets[].unoptimized` and `unoptimizedCodes`, `texture.crunchEligible` and `texture.textureType`, `assets[].model` importer settings, and new warning findings `texture-no-crunch`, `texture-npot-uncompressed`, `texture-npot-upscaled`, `audio-quality-high` and `model-compression-off`. `texture-dimensions` is estimated from source size, NPOT scaling and max size when the platform is not active. Summaries and the CLI result JSON include an `unoptimized` count, packed bytes and count per code. Editor API: `BuildSizeInventory.UnoptimizedAssets(code, category)`.
- Python and standalone C# checks for the rules, row order, filters and summary.

### Changed
- `build_sizes.py unoptimized` lists unoptimized assets (largest first, with category, sizes and reasons) instead of every warning finding, and accepts `--code`, `--category`, `--limit` and `--format text`. Use `findings --severity warning` for the old output.

## [2.12.0] - 2026-12-11

### Added
- Headless CLI for CI: `-executeMethod CrazyGames.Reporting.WebGLOptimizerCli.Run` builds a build profile with `DetailedBuildReport` (or analyzes the latest build with `-wgoSkipBuild`), captures the inventory, compares it with the previous comparable build and checks a size budget. It writes a result JSON and exits 0 (ok), 1 (budget failed), 2 (build or tool error) or 3 (budget warning with `failOnWarning`).
- Inventory schema 2: every output file, packed object and asset gets a category (code, data, textures, audio, meshes, fonts, shaders, animations, other assets, StreamingAssets, template/loader, other), with a per-category rollup of packed, uncompressed and download bytes, and the total download size of the Web build (`.data`, `.wasm`, `.framework.js`, loader and StreamingAssets). Unknown stays -1; per-asset download shares are never estimated.
- Build diff: per-category deltas and the top 20 growing and shrinking assets against a baseline, using the existing delta rules (incomparable builds rejected, unknown deltas null).
- Size budget file keyed by build profile path or `*`, defaulting to LOL's 30 MiB download limit, with `maxDownloadBytes`, `warnAtFraction`, `maxGrowthBytes` and `failOnWarning`; each check reports pass, warn, fail or skipped with the measured value and limit.
- `Tools~/build_sizes.py` reads schema 1 and 2 and adds `summary`, `diff` and `budget` commands, so CI can gate on an existing report without Unity.
- Documentation for the CLI, result JSON, budget file and CI examples; Python tests and standalone C# checks for categories, rollup, diff and budget.

### Changed
- The Build Profiles **Headless build** button runs the same CLI, so headless builds use `DetailedBuildReport` and save `<output>.wgo-result.json` with the size breakdown and the default budget check.
- README: replace the inherited CrazyGames "no longer maintained" banner with a note that this is a maintained fork, and state the Unity 6000.3 requirement.

## [2.11.5] - 2026-12-11

### Fixed
- Headless profile builds no longer wait forever: the batch-mode Unity process is stopped after a configurable timeout (default 60 minutes, set in the Build Profiles tab), and the running row shows **Cancel build**, which kills the process tree. Script reloads are always unlocked and the running state cleared after a timeout, cancel or error.
- `Tools~/build_sizes.py` parses C# `ToString("O")` timestamps (7 fractional digits, trailing `Z`) on Python 3.9 and 3.10, so `status` works there again. Adds regression tests with C#-style stamps.
- An unreadable, newer-schema or undated `latest-success.json` no longer blocks every later capture. It is renamed to `latest-success.json.corrupt` with a warning, and capture continues without a previous snapshot.

## [2.11.4] - 2026-12-09

### Documentation
- Add `TODO.md` with the findings of the 2026-12-08 code review (headless build timeout and reload lock, Python 3.9/3.10 timestamp parsing, corrupt snapshot recovery, capture cost, report retention) and a `BUGS.md` intake list.

## [2.11.3] - 2026-11-28

### Documentation
- Recommend a controlled clean rebuild after atlas creation or membership changes when incremental WebGL sizes remain unchanged, comparing completed outputs and distinguishing measurements from suspected cache causes.

## [2.11.2] - 2026-11-28

### Fixed
- Persist pending build inventory capture across domain reloads and resume only for a matching completed build when the Editor is idle; preserve successful reports on failed, missing or mismatched recovery.
- Add recovery identity/lifecycle regression checks and clarify explicit post-build capture, recovery files and missing packed-asset coverage.

## [2.11.1] - 2026-11-28

### Fixed
- Correct the reporting folder's invalid GUID so Unity imports the reporting assembly source, and validate Editor metadata GUIDs during regression checks.
- Add the Beacon-compatible `ExportLatestJson(string json)` entry point and correct the integration instructions to use its JSON result.

## [2.11.0] - 2026-11-28

### Added
- Persistent versioned JSON build inventories, packed-object and delivered-file sizes, importer evidence and separate optimization findings, with atomic successful snapshots and freshness checks.
- Read-only Python CLI and Editor API for largest assets/outputs, suspicious and unoptimized assets, historical deltas and report coverage; preserve reports from temporary headless builds.
- Texture, audio, font, Resources, StreamingAssets and shader review findings, integration documentation, query regression tests and compilation validation against real Unity assemblies.

## [2.10.1] - 2026-11-15

### Fixed
- Remove local headless-build validation artifacts whose Unity API stubs caused duplicate-type compiler errors in consuming projects, and require standalone validation files to stay outside Unity-imported package directories.

## [2.10.0] - 2026-11-15

### Added
- Headless build button on each Build Profiles row, launching a separate Unity batch-mode process from a temporary saved project copy with an output picker, build log, completion reporting, and automatic copy cleanup.
- Require agents to commit completed task changes while excluding unrelated work.

## [2.9.2] - 2026-11-06

### Fixed
- Define an Editor-only assembly for the Unity package so its tree and build-log helpers compile alongside the optimizer.

## [2.9.1] - 2026-11-03

### Fixed
- Batch build-report reading and parsing with bounded work slices, avoiding the 100-lines-per-Editor-update bottleneck on large logs while retaining cancellation and progress updates.

## [2.9.0] - 2026-11-03

### Added
- Sortable Build size columns in Textures, Models, Materials, and Audio clips using asset bytes from the latest complete Editor.log build report, with N/A for unavailable or embedded-material sizes and explanations of report freshness and compression.

### Fixed
- Recalculate build-log percentages from all reported asset sizes, including hidden package assets, so invalid Unity percentages cannot produce shares above 100%; clarify the column as Asset share %.

## [2.8.1] - 2026-11-01

### Fixed
- Build-log analysis accepts finite nonnegative percentages above 100 emitted in Unity asset reports, preventing valid rows from being skipped. Invalid sizes and negative/nonfinite percentages remain rejected.

## [2.8.0] - 2026-10-24

### Added
- Materials tab with automatic, cancellable analysis of build-scene and Resources dependencies, including embedded model materials and optional package assets.
- Searchable, sortable material columns for shader, render queue, shader passes, GPU instancing, keywords, texture count, Editor texture memory, double-sided GI, and asset path; select materials directly in the Inspector.

## [2.7.0] - 2026-10-24

### Added
- Subtle orange texture row highlights for settings flagged by the existing optimization recommendations, with hover explanations and updates when effective settings change.

## [2.6.1] - 2026-10-24

### Fixed
- Fixed texture size column compilation on Unity versions where the pending texture compression flag is internal, using optional reflection access.

## [2.6.0] - 2026-10-23

### Added
- Sortable Compressed size column in the Textures tab showing imported texture storage size for the active platform, with readable byte units and N/A for unavailable data.
- Texture size tooltips and explanations; sizes refresh after reimports and active platform changes.

## [2.5.0] - 2026-10-19

### Added
- Sortable audio columns for Imported Size, Ratio, Original Size, Duration, Channels, Sample Rate, Force to Mono, Preload Audio Data, and Load in Background.
- Audio clip asset paths on hover, column tooltips, and explanations of audio size and loading settings.
- Project instructions requiring agents to update the changelog and increase the package version whenever they change the project.

### Changed
- Audio size and clip metadata refresh after reimports and active platform changes; unavailable data displays N/A.

## [2.4.2] - 2026-10-11

### Changed
- Texture, model, audio, build profile, and build log tabs automatically start analysis on their first opening.
- Manual refresh and cancellation remain available. Repaints and revisiting a tab do not restart analysis; failed or cancelled initial runs require a manual retry.

## [2.4.1] - 2026-10-11

### Fixed
- Batch fixes and restores group imports in chunks of 32 assets instead of triggering a separate import cycle for each asset.
- Restore history is saved a few times per chunk rather than rewritten for every asset; backups remain durable before imports start.
- Import scopes always close before yielding, including on failure, so cancellation between chunks cannot leave Unity importing paused.
- Post-import checks reacquire importer objects and retain backups when an import flush fails.

## [2.4.0] - 2026-10-11

### Added
- Export fixes for data caching, release debug symbols, Medium managed code stripping, IL2CPP code size, and unused mesh data.
- Current/recommended values, tradeoff explanations, and a satisfaction summary for the export checklist.

### Fixed
- Export fixes require an active WebGL profile, show whether Player Settings are shared or overridden, save changes, and immediately recheck recommendations.
- Existing High stripping and disabled exception support are accepted without downgrading them.

## [2.3.0] - 2026-10-11

### Added
- Recommendation summaries grouped by fix type, with affected asset counts and batch preview/execution buttons for each group.
- Direct previews for assets selected in the table and individual fixes, with the execution button above the summary.
- Crunch compression recommendations and batch fixes for compatible automatic 2D texture formats on the active platform.

### Changed
- Individual recommendations are now an optional detail view instead of the default long list.
- Asset analysis and recommendation scans run again automatically after batch execution or restoration, including partial batches.

## [2.2.1] - 2026-10-11

### Fixed
- Corrected the invalid GUID in RecommendationPanel.cs.meta that caused Unity to ignore the script and report missing RecommendationPanel errors in the texture, model, and audio tabs.

## [2.2.0] - 2026-10-10

### Added
- Active build profile and platform indicators in texture, audio, and model tabs.
- Settings source and format columns showing Default or the active platform override.

### Fixed
- Texture and audio tables and recommendations use the active platform's effective importer settings, falling back to defaults when no override is enabled.
- Analysis uses the active build profile's scene list and refreshes when profiles change.
- Batch fixes target the reviewed platform and reject previews after switching build profiles. Desktop overrides use Unity's shared Standalone settings.

## [2.1.0] - 2026-10-10

### Added
- Ranked texture, model, and audio recommendations with severity, explanations, and exact change previews.
- Batch fixes for checked recommendations, including selection of recommendations for assets selected in a table.
- Persistent importer backups and a Restore last batch action that preserves newer manual edits.
- Cancellable recommendation scans and batch operations, with automatic table refresh after changes.

## [2.0.8] - 2026-10-10

### Added
- Cancellable analysis in editor-update batches for textures, models, audio clips, build profiles, and build logs.
- Live progress messages and summaries of skipped assets, with paths and reasons in the Console.

### Fixed
- Analysis state and update subscriptions are cleaned up on completion, failure, cancellation, window close, editor shutdown, and assembly reload.
- Failed or cancelled analysis retains the previous results.
- Empty or stale tree selections no longer throw exceptions.
- Build-log analysis handles missing sections, truncated reports, and malformed asset entries without indexing empty lists.
- Build-log reading uses Unity's current log path and releases the reader on cancellation.

## [2.0.7] - 2026-10-10

### Fixed
- Replaced obsolete `TreeViewState` construction with `TreeViewState<int>` in all analysis panels.
