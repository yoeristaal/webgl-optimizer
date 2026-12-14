# Unity WebGL Optimizer

The purpose of this package is to help you optimize your game by reducing the build size and increasing the performance. At the moment, it is targeted at WebGL games.

This is a maintained fork of CrazyGames' original WebGL Optimizer (which CrazyGames no longer maintains), adapted for Unity 6.3.

Minimum required version: Unity 6000.3.

Once you have imported the package from GitHub, or our SDK which also contains this tool, it will be accessible in the `Tools > WebGL Optimizer` menu option.

Analysis tabs automatically run once when first opened after an editor reload. Use their **Analyze** buttons for manual refreshes or retries; opening a tab again keeps its existing results.

![Menu option](Docs/menu-option.png?raw=true)

## Export optimizations

The export optimizations tab contains a checklist of options that should be correctly set to improve the performance and decrease the bundle size of your WebGL game.

Activate a WebGL build profile to use the export checklist. Each recommendation shows its current value, proposed value, tradeoffs, and an individual **Fix** button. Alongside Brotli, hashed filenames, exceptions, and engine stripping, it checks data caching, release debug symbols, managed stripping, IL2CPP code size, and unused mesh data. Changes save and the checklist refreshes immediately. The tab identifies shared Player Settings or the active profile's override; shared settings also affect profiles that inherit them. Review compatibility and test a release build after changing stripping or mesh settings.

![Export optimizations](Docs/export.png?raw=true "Export optimizations")

## Texture optimizations

The texture optimizations tool provides an overview of all the textures in your project, and also various tips about optimizing the size they occupy in the final build.

It finds textures in your project in these 2 ways:

1. By looking at the scenes included in the build (Build settings > Scenes in build), and finding recursively all the textures on which those scenes depend.
2. By finding textures in `Resources` folders, or by recursively finding textures on which the assets from the Resources folders depend.

This means that the texture detection may miss more intricate textures that are not covered by the above cases.

You can toggle the "Include files from Packages" options to also display textures from the installed packages, for example from Package Manager.

![Texture optimizations](Docs/textures.png?raw=true "Texture optimizations")

## Recommendations and batch fixes

After analyzing textures, models, or audio clips, expand **Recommendations and batch fixes** and click **Find / refresh recommendations**. Recommendations are ranked by severity and explain their proposed setting changes and tradeoffs.

The texture and audio tables show effective settings for the active build profile's platform. **Settings source** shows **Default** when no override is enabled, or the platform override (for example, **Windows override** or **WebGL override**). Format, compression, size, load type, and quality values come from that source. Windows, macOS, and Linux share Unity's Standalone override. Model settings apply to every platform. Analysis uses the active profile's scene list and refreshes after switching profiles.

Recommendations appear as a summary grouped by fix type, such as compression, maximum texture size of 1024 px, or Crunch compression for compatible automatic 2D texture formats. Each group shows the number of affected assets. Click **Preview batch fix for all … assets**, review the group, then click **Execute fixes on … assets** above the summary. No individual checks are required. Counts can overlap because one asset may need several fixes.

For a smaller batch, select assets in the table and click **Preview fixes for selected assets**. **View affected files** opens an optional detail view with individual checks and **Preview this fix** buttons. Changes are grouped by asset so each asset is reimported once. Texture and audio fixes create or update the active platform override; model fixes affect every platform. Switching profiles clears previews and prevents applying stale recommendations. Package assets and assets that are not editable are excluded from fixes. Asset analysis and recommendations refresh automatically after a batch or restore finishes.

**Restore last batch** restores saved importer settings. It skips assets whose settings have since changed, preserving newer edits. Restore history is kept in `Library/WebGLOptimizer/ImporterHistory.json` and survives editor reloads; deleting the Library folder deletes that history. Cancelling a batch stops remaining work, and completed changes remain restorable.

Batch execution and restoration group imports in chunks of 32 assets, with restore-history writes per chunk. Cancellation takes effect between chunks after Unity finishes the current import phase. Texture conversion and compression still take time; the optimizer reduces repeated import setup and history-file writes rather than skipping that processing.

## Model optimizations

The model optimizations tool works very similar to the texture optimizations tool, but instead of textures it finds models in your project and provides various tips about optimizing them.

![Model optimizations](Docs/models.png?raw=true "Model optimizations")

## Materials

The Materials tab analyzes materials in the active build profile's scene and Resources dependencies, including embedded materials in models. Analysis starts on first opening and refreshes when the active profile changes. Use **Analyze materials** after edits or reimports, or toggle **Include files from Packages** to include package materials. Analysis can be cancelled while retaining previous results.

Search by material name and sort by material, shader, render queue, shader passes, GPU instancing, enabled keywords, unique assigned textures, texture memory, double-sided GI, or asset path. Click a row to inspect that exact material, including model sub-assets, and double-click to ping it. Hover keyword counts for their names.

Texture memory is the Editor profiler's native memory for the material's unique assigned textures, not compressed build size or a player GPU estimate. Shared textures are repeated across materials, so row sizes must not be added together. Pass and keyword counts are not draw-call or shader-variant counts. Materials loaded only through other systems, such as Addressables, may be absent.

## Audio clip optimizations

The audio clip optimizations tool works very similar to the texture optimizations tool, but instead of textures it finds audio clips in your project and provides various tips about optimizing them.

![Audio optimizations](Docs/audio.png?raw=true "Audio optimizations")

## Build profiles

Each row in **Build Profiles** has a **Headless build** button. Choose the build output path, including the platform extension where required (such as `.exe`, `.app`, or `.apk`); for WebGL, choose the output directory name. Unity starts a separate process with `-batchmode -nographics`, using that row's profile without switching the open Editor's active profile or launching the player. The process runs the same [command-line entry point](#command-line-and-ci) as CI, so the build uses `DetailedBuildReport`, and a result JSON with the size breakdown and the 30 MiB download budget check is saved at `<output>.wgo-result.json`. A build over the budget is reported as an error in the Console, but its output is kept.

The builder saves assets and offers to save modified scenes, then copies `Assets`, `Packages`, and `ProjectSettings` into a temporary project. It imports assets from scratch, so allow extra time and disk space. Local package references resolve to their original locations. Custom build scripts that need other files from the project root must arrange those files separately; symbolic links in the copied directories are rejected.

One headless build runs at a time. While it runs, its row shows **Cancel build**, which stops the batch-mode Unity process and the tools it started. The build is also stopped after **Headless build timeout (minutes)** (default 60, stored per user). Script assembly reloads in the open Editor are deferred until it finishes, is cancelled or times out. Keep the Editor open to receive completion or failure messages in the Console. The build log is saved at `<output>.headless.log`, and the temporary project is removed after the process exits. The same Unity installation must have the target platform's build support and a valid license for batch builds.

## Build logs analyzer

The build logs analyzer parses the Editor.log file to extract the list of files included in your build and the space they occupy. You can use this utility to furthermore analyze the files included in your project.

Similar to the texture optimizer, you can toggle the "Include files from Packages" options to also display textures from the installed packages, for example from Package Manager.

The **Unoptimized** column marks rows whose current import settings for the active platform leave a known size win, with a warning icon and short labels; hover for the reasons and fixes:

| Label | Rule |
| --- | --- |
| Uncompressed texture | Compression is set to None, or the imported format is uncompressed (RGBA32, RGB24…). |
| No Crunch | The texture uses a compressed format that supports Crunch (DXT/ETC), but Crunch is off. Same rule as the Textures tab fix. |
| NPOT, not a multiple of 4 | A non-power-of-two texture that Unity does not rescale (sprites, UI, or Non-Power of 2 = None) has a side that is not a multiple of 4, so DXT/ETC block compression and Crunch cannot be used and it can be stored uncompressed. |
| NPOT scaled up | Non-Power of 2 scaling (ToLarger, or ToNearest rounding up) makes the imported texture at least 1.5× the source pixels, e.g. 1025×1025 → 2048×2048. |
| Over 2048 px | The imported (or estimated) size exceeds 2048 pixels on one side. |
| PCM audio | The effective audio format is PCM. |
| Vorbis quality > 70% | Vorbis quality is above 70%. Same rule as the Audio tab fix. |
| Mesh compression off | A model file is imported with mesh compression off. Same rule as the Models tab fix. |

Read/Write, mipmaps, alpha, NPOT sizes that compress fine and large assets alone are review notes, not unoptimized. Turn on **Only unoptimized** to filter the table, and use **Copy unoptimized list** to copy every flagged row (bytes, path, labels, reasons; largest first) as tab-separated text. The post-build inventory flags assets with the same rules; see `unoptimized` in [build size reporting](BUILD-SIZE-REPORTS.md).

![Texture optimizations](Docs/build-logs.png?raw=true "Build logs")

## CrazyGames

We can also help your game become popular on the web. You can submit your game on CrazyGames [here](https://developer.crazygames.com/).
## Persistent build size queries

WebGL Optimizer exports versioned JSON inventories and optimization findings after builds. Query largest files, review candidates, report freshness and before/after deltas from Python or the Editor API without switching tabs. Since 2.12 each inventory also has a size breakdown by category (code, data, textures, audio, meshes, fonts, shaders, animations, other assets, StreamingAssets, template/loader) and the total download size. See [build size reporting and integration](BUILD-SIZE-REPORTS.md).

## Command line and CI

One call builds a profile, captures the size inventory, compares it with the previous build and checks a size budget (by default LOL's 30 MiB download limit):

```powershell
Unity.exe -batchmode -nographics -quit -projectPath C:/Projects/MyGame -activeBuildProfile "Assets/Settings/Build Profiles/LOL.asset" -executeMethod CrazyGames.Reporting.WebGLOptimizerCli.Run -wgoProfile "Assets/Settings/Build Profiles/LOL.asset" -wgoOutput Builds/LOL -wgoBudget wgo-budget.json -wgoResult Builds/LOL.wgo-result.json -logFile Builds/LOL.log
```

Exit codes: `0` ok, `1` over budget or grew too much, `2` build or tool error, `3` budget warning when the budget sets `failOnWarning`. To gate on an existing report without Unity, use `python Tools~/build_sizes.py --report <report.json> budget --budget wgo-budget.json`. Options, the result JSON, the budget file and CI examples are in [build size reporting and integration](BUILD-SIZE-REPORTS.md#command-line-and-ci).
