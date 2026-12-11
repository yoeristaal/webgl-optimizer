using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build.Profile;
using UnityEditor.Build.Reporting;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace CrazyGames.Reporting
{
    /// <summary>
    /// Headless entry point for CI:
    /// Unity -batchmode -nographics -quit -projectPath &lt;p&gt; -executeMethod CrazyGames.Reporting.WebGLOptimizerCli.Run
    ///   [-wgoProfile &lt;asset&gt;] [-wgoOutput &lt;dir&gt;] [-wgoSkipBuild] [-wgoBaseline &lt;report.json&gt;] [-wgoBudget &lt;budget.json&gt;] [-wgoResult &lt;result.json&gt;]
    /// Exit codes: 0 ok, 1 budget or growth failure, 2 build or tool error, 3 budget warning with failOnWarning.
    /// </summary>
    public static class WebGLOptimizerCli
    {
        public const int ExitOk = 0, ExitBudgetFailed = 1, ExitError = 2, ExitBudgetWarning = 3;
        public const string MethodName = "CrazyGames.Reporting.WebGLOptimizerCli.Run";

        public sealed class Options
        {
            public string profilePath, outputPath, baselinePath, budgetPath, resultPath;
            public bool skipBuild;

            public static Options Parse(string[] args)
            {
                var options = new Options();
                for (int i = 0; i < args.Length; i++)
                {
                    string Next()
                    {
                        if (i + 1 >= args.Length || args[i + 1].StartsWith("-", StringComparison.Ordinal))
                            throw new ArgumentException(args[i] + " needs a value");
                        return args[++i];
                    }
                    switch (args[i])
                    {
                        case "-wgoProfile": options.profilePath = Next(); break;
                        case "-wgoOutput": options.outputPath = Next(); break;
                        case "-wgoBaseline": options.baselinePath = Next(); break;
                        case "-wgoBudget": options.budgetPath = Next(); break;
                        case "-wgoResult": options.resultPath = Next(); break;
                        case "-wgoSkipBuild": options.skipBuild = true; break;
                        default:
                            if (args[i].StartsWith("-wgo", StringComparison.Ordinal)) throw new ArgumentException("Unknown option " + args[i]);
                            break;
                    }
                }
                return options;
            }
        }

        /// <summary>-executeMethod entry point. Always exits the Editor with the documented exit code.</summary>
        public static void Run()
        {
            int code;
            try { code = Execute(Options.Parse(Environment.GetCommandLineArgs()), out _); }
            catch (Exception ex)
            {
                // Execute writes its own result; this only covers argument errors before it starts.
                Debug.LogError("WebGL Optimizer CLI: " + ex.Message);
                code = ExitError;
            }
            EditorApplication.Exit(code);
        }

        private static string ProjectRoot => Directory.GetParent(Application.dataPath).FullName;

        /// <summary>Builds (unless skipped), captures the inventory, diffs and checks the budget, then writes the result JSON.</summary>
        public static int Execute(Options options, out string resultPath)
        {
            resultPath = Path.GetFullPath(string.IsNullOrEmpty(options.resultPath)
                ? Path.Combine(BuildSizeInventory.ReportDirectory, "cli-result.json")
                : Path.Combine(ProjectRoot, options.resultPath));
            var result = new Dictionary<string, object>
            {
                ["schemaVersion"] = 1, ["tool"] = "WebGLOptimizerCli", ["exitCode"] = ExitError, ["status"] = "error", ["error"] = null,
                ["startedUtc"] = DateTime.UtcNow.ToString("O"), ["unityVersion"] = Application.unityVersion, ["projectPath"] = ProjectRoot,
                ["profilePath"] = null, ["platform"] = null, ["buildId"] = null, ["outputPath"] = null, ["reportPath"] = null,
                ["baselinePath"] = null, ["build"] = null, ["summary"] = null, ["diff"] = null, ["budget"] = null
            };
            int code;
            try
            {
                code = Analyze(options, result);
            }
            catch (Exception ex)
            {
                result["error"] = ex.Message;
                code = ExitError;
            }
            result["exitCode"] = code;
            result["status"] = code == ExitOk ? "ok" : code == ExitBudgetFailed ? "budget-failed" : code == ExitBudgetWarning ? "budget-warning" : "error";
            result["finishedUtc"] = DateTime.UtcNow.ToString("O");
            try
            {
                BuildSizeInventory.AtomicWrite(resultPath, Json.Write(result));
            }
            catch (Exception ex)
            {
                Debug.LogError("WebGL Optimizer CLI could not write the result JSON: " + ex.Message);
                return ExitError;
            }
            Log(result, resultPath);
            return code;
        }

        private static int Analyze(Options options, Dictionary<string, object> result)
        {
            // Read the budget first: a broken budget file should fail before a long build.
            string budgetJson = null, budgetSource = null;
            if (!string.IsNullOrEmpty(options.budgetPath))
            {
                budgetSource = Path.GetFullPath(Path.Combine(ProjectRoot, options.budgetPath));
                budgetJson = File.ReadAllText(budgetSource);
                SizeAnalysis.LoadBudget(budgetJson, budgetSource, "");
            }
            SizeInventory explicitBaseline = null;
            if (!string.IsNullOrEmpty(options.baselinePath))
            {
                string baselinePath = Path.GetFullPath(Path.Combine(ProjectRoot, options.baselinePath));
                explicitBaseline = BuildSizeInventory.Read(baselinePath);
                result["baselinePath"] = baselinePath;
            }

            BuildReport report;
            if (options.skipBuild)
            {
                report = BuildReport.GetLatestReport();
                if (report == null) throw new InvalidOperationException("No Unity BuildReport exists. Build the player first or omit -wgoSkipBuild.");
                result["build"] = new Dictionary<string, object> { ["skipped"] = true, ["result"] = report.summary.result.ToString() };
                if (report.summary.result != BuildResult.Succeeded)
                    throw new InvalidOperationException("The latest build did not succeed (" + report.summary.result + ").");
            }
            else
            {
                var profile = ResolveProfile(options.profilePath);
                string output = Path.GetFullPath(Path.Combine(ProjectRoot, string.IsNullOrEmpty(options.outputPath)
                    ? Path.Combine("Builds", "WebGLOptimizer", profile != null ? profile.name : EditorUserBuildSettings.activeBuildTarget.ToString())
                    : options.outputPath));
                var watch = Stopwatch.StartNew();
                report = Build(profile, output);
                result["build"] = new Dictionary<string, object>
                {
                    ["skipped"] = false, ["result"] = report.summary.result.ToString(), ["durationSeconds"] = Math.Round(watch.Elapsed.TotalSeconds, 1),
                    ["totalErrors"] = report.summary.totalErrors, ["totalWarnings"] = report.summary.totalWarnings,
                    ["outputPath"] = output
                };
                if (report.summary.result != BuildResult.Succeeded)
                    throw new InvalidOperationException("Build " + report.summary.result + " with " + report.summary.totalErrors + " error(s). See the Unity log.");
            }

            string reportPath = BuildSizeInventory.Capture(report);
            var current = BuildSizeInventory.Read(reportPath);
            if (current.buildId != report.summary.guid.ToString())
                throw new InvalidOperationException("The captured inventory does not match the build report.");
            result["reportPath"] = SnapshotPathFor(current) ?? reportPath;
            result["profilePath"] = current.profilePath;
            result["platform"] = current.platform;
            result["buildId"] = current.buildId;
            result["outputPath"] = current.outputPath;
            result["summary"] = SizeAnalysis.Summary(current);

            Dictionary<string, object> diff = null;
            if (explicitBaseline != null)
                diff = SizeAnalysis.Diff(explicitBaseline, current);
            else
            {
                string baselinePath = FindBaseline(current, out var baseline);
                if (baseline != null)
                {
                    result["baselinePath"] = baselinePath;
                    diff = SizeAnalysis.Diff(baseline, current);
                }
            }
            result["diff"] = diff;

            var budget = SizeAnalysis.Budget(current, diff, SizeAnalysis.LoadBudget(budgetJson, budgetSource, current.profilePath));
            result["budget"] = budget;
            return SizeAnalysis.ExitCode(budget);
        }

        internal static BuildProfile ResolveProfile(string profilePath)
        {
            if (string.IsNullOrEmpty(profilePath)) return BuildProfile.GetActiveBuildProfile();
            var profile = AssetDatabase.LoadAssetAtPath<BuildProfile>(profilePath.Replace('\\', '/'));
            if (profile == null) throw new FileNotFoundException("Build profile not found: " + profilePath);
            return profile;
        }

        /// <summary>
        /// Builds a profile (or the active platform's scene list when profile is null) in this Editor process with
        /// DetailedBuildReport, so packed assets are attributed. A non-active profile is activated first so the
        /// inventory records the right profile; pass -activeBuildProfile on the command line to avoid a platform switch.
        /// </summary>
        public static BuildReport Build(BuildProfile profile, string output)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output)) ?? ".");
            if (profile != null)
            {
                if (BuildProfile.GetActiveBuildProfile() != profile)
                    BuildProfile.SetActiveBuildProfile(profile);
                return BuildPipeline.BuildPlayer(new BuildPlayerWithProfileOptions
                {
                    buildProfile = profile, locationPathName = output, options = BuildOptions.DetailedBuildReport
                });
            }
            var target = EditorUserBuildSettings.activeBuildTarget;
            var scenes = EditorBuildSettings.scenes.Where(s => s.enabled).Select(s => s.path).ToArray();
            if (scenes.Length == 0) throw new InvalidOperationException("No enabled scenes in the build settings and no build profile is active.");
            return BuildPipeline.BuildPlayer(new BuildPlayerOptions
            {
                scenes = scenes, locationPathName = output, target = target, targetGroup = BuildPipeline.GetBuildTargetGroup(target),
                options = BuildOptions.DetailedBuildReport
            });
        }

        private static IEnumerable<(string path, long ticks)> Snapshots()
        {
            if (!Directory.Exists(BuildSizeInventory.ReportDirectory)) yield break;
            foreach (var path in Directory.GetFiles(BuildSizeInventory.ReportDirectory, "*-*.json"))
            {
                string name = Path.GetFileNameWithoutExtension(path);
                int dash = name.LastIndexOf('-');
                if (dash > 0 && long.TryParse(name.Substring(dash + 1), out var ticks)) yield return (path, ticks);
            }
        }

        private static string SnapshotPathFor(SizeInventory current) => Snapshots()
            .Where(s => Path.GetFileName(s.path).StartsWith(current.buildId + "-", StringComparison.Ordinal))
            .OrderByDescending(s => s.ticks).Select(s => s.path).FirstOrDefault();

        /// <summary>Newest earlier successful snapshot of another build with the same platform and profile.</summary>
        internal static string FindBaseline(SizeInventory current, out SizeInventory baseline)
        {
            baseline = null;
            DateTime.TryParse(current.buildEndedUtc, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.RoundtripKind, out var currentEnded);
            foreach (var (path, _) in Snapshots().OrderByDescending(s => s.ticks))
            {
                if (Path.GetFileName(path).StartsWith(current.buildId + "-", StringComparison.Ordinal)) continue;
                SizeInventory candidate;
                try { candidate = BuildSizeInventory.Read(path); }
                catch (Exception) { continue; }
                if (candidate.buildId == current.buildId || !SizeAnalysis.Comparable(candidate, current)) continue;
                if (DateTime.TryParse(candidate.buildEndedUtc, System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.RoundtripKind, out var ended) && ended.ToUniversalTime() > currentEnded.ToUniversalTime())
                    continue;
                baseline = candidate;
                return path;
            }
            return null;
        }

        private static void Log(Dictionary<string, object> result, string resultPath)
        {
            string line = $"WebGL Optimizer CLI: {result["status"]} (exit {result["exitCode"]}). Result: {resultPath}";
            if (result["error"] != null) line += ". Error: " + result["error"];
            if (result["summary"] is Dictionary<string, object> summary) line += ". Download bytes: " + summary["downloadBytes"];
            if (result["budget"] is Dictionary<string, object> budget)
                foreach (Dictionary<string, object> check in (List<object>)budget["checks"])
                    line += $"\n  [{check["status"]}] {check["name"]}: {check["message"]}";
            if ((int)result["exitCode"] == ExitOk) Debug.Log(line);
            else Debug.LogError(line);
        }
    }
}
