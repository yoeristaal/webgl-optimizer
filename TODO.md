# WebGL Optimizer — TODO

Code review of v2.11.3 (commit b13dc2c, 2026-11-28), done 2026-12-08.
Focus: OptimizationBatch, ImporterOptimization, AnalysisJob, ActivePlatform, HeadlessProfileBuild, Reporting/*, ExportOptimizations, Tools~/build_sizes.py. Tree/UI classes were only skimmed.

## High

Fixed in 2.11.5.

- [x] Headless build can hang forever and lock script reloads: `HeadlessProfileBuild.cs:82` calls `process.WaitForExit()` with no timeout and no cancel. Meanwhile `LockReloadAssemblies()` stays held. If the batch-mode Unity stalls (licence prompt, import hang, crash dialog), `IsRunning` never clears and the main editor can't recompile until restart. Add a timeout, a Cancel button that kills the process, and unlock on cancel.
- [x] `Tools~/build_sizes.py status` breaks on Python 3.9/3.10 even though the docstring promises 3.9+. C# writes timestamps with `ToString("O")` (7 fractional digits), and `datetime.fromisoformat` only accepts 7 digits from Python 3.11. Tests don't catch it because they generate timestamps with Python's 6-digit `isoformat()`. Either require 3.11+ or trim the fraction to 6 digits in `_time()`. Add a test fixture with a C#-style stamp.
- [x] A corrupt or newer-schema `latest-success.json` blocks every future capture. `Capture()` calls `Read()`, which throws, and `Flush` turns that into CaptureFailed every build. Treat an unreadable previous snapshot as absent: log it, rename it to `.corrupt`, and continue. Same for a null `buildEndedUtc` (`DateTime.Parse` at line 136).

## Medium

- [ ] Post-build capture is heavy and always on. After every successful build (every platform, not only WebGL), `Capture` runs on the main thread. It loads each packed texture, calls `GetPixels32` on readable ones up to 16 MP (≈64 MB allocation each), and never unloads them. Add a project setting to opt out or limit capture to WebGL, and call `EditorUtility.UnloadUnusedAssetsImmediate()` afterwards.
- [ ] While a capture ticket is waiting (`result == "Unknown"`), `BuildSizeInventoryCallback.Poll` calls `BuildReport.GetLatestReport()` every second. With DetailedBuildReport that's a multi-MB load per second. Cache the report or back off.
- [ ] Headless builds copy all of Assets/Packages/ProjectSettings to temp but not `Library`, so every headless build is a full reimport plus a full disk copy. Consider copying `Library` (minus `Bee`/`ScriptAssemblies`) or a cache server, and show the copy size and free space before starting.
- [ ] `BuildReports/WebGLOptimizer/` grows forever: every capture writes a new immutable `<guid>-<ticks>.json`, and headless builds add a folder each. Add retention (keep last N), and note in the README that consuming projects should git-ignore `BuildReports/`.
- [ ] `ApplyChunk`/`RestoreChunk` end with a bare `history.Save()`. If it throws after imports have finished, the updated `Expected` states are lost and the next restore will refuse ("settings changed since this fix"). Wrap and report it like the earlier saves.

## Low / nits

- [ ] `ActivePlatform.Poll` repaints the Optimizer window 4× a second forever, even when nothing changed. Only repaint when `Revision` changes or a job is running.
- [ ] `ExportOptimizations.ApplyFix`: when settings are shared (no profile override), changes to PlayerSettings aren't recorded for Undo. Also `Undo.RecordObject` runs before the `Satisfied` early-return. Move it after.
- [ ] `HeadlessProfileBuild.CopyDirectory` refuses any symlink anywhere in Assets/Packages. That's common with local packages and git-LFS setups. At minimum name the offending path in the UI, not just the Console.
- [ ] `CaptureRecoveryTicket.Matches` compares `Path.GetFullPath` of the stored output path. A relative `outputPath` resolves against the current directory at check time; store absolute paths on write (SaveTicket already does) and document the assumption.
