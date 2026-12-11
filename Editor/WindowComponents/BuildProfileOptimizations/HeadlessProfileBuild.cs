using System;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using UnityEditor.Build.Profile;
using UnityEditor.SceneManagement;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace CrazyGames.WindowComponents.BuildProfileOptimizations
{
    internal static class HeadlessProfileBuild
    {
        private const string TimeoutPreference = "WebGLOptimizer.HeadlessBuildTimeoutMinutes";
        private static CancellationTokenSource cancellation;

        public static bool IsRunning { get; private set; }
        public static string RunningProfilePath { get; private set; }
        public static bool IsCancelling => cancellation != null && cancellation.IsCancellationRequested;

        /// <summary>Kills the batch-mode process when it runs longer than this. Stored per user in EditorPrefs.</summary>
        public static int TimeoutMinutes
        {
            get => Math.Max(1, EditorPrefs.GetInt(TimeoutPreference, 60));
            set => EditorPrefs.SetInt(TimeoutPreference, Math.Max(1, value));
        }

        /// <summary>Requests cancellation; the monitor kills the Unity process tree within a second.</summary>
        public static void Cancel()
        {
            if (IsRunning) cancellation?.Cancel();
        }

        public static async void Start(BuildProfile profile)
        {
            if (IsRunning || profile == null)
                return;

            var profilePath = AssetDatabase.GetAssetPath(profile);
            if (string.IsNullOrEmpty(profilePath))
            {
                Debug.LogError("Save the build profile before starting a headless build.");
                return;
            }

            var output = EditorUtility.SaveFilePanel("Build output (include the platform extension, e.g. .exe, .app or .apk)",
                "", profile.name, "");
            if (string.IsNullOrEmpty(output) || !EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
                return;

            AssetDatabase.SaveAssets();
            var project = Directory.GetParent(Application.dataPath).FullName;
            var executable = EditorApplication.applicationPath;
            var name = profile.name;
            var snapshot = Path.Combine(Path.GetTempPath(), "WebGLOptimizer", Guid.NewGuid().ToString("N"));
            var log = output + ".headless.log";
            var resultPath = output + ".wgo-result.json";
            // The temporary project is deleted after the build; retain reports in the original project.
            var inventory = Path.Combine(project, "BuildReports", "WebGLOptimizer", "headless", Guid.NewGuid().ToString("N"));
            var timeout = TimeSpan.FromMinutes(TimeoutMinutes);
            var source = new CancellationTokenSource();
            var token = source.Token;
            cancellation = source;
            IsRunning = true;
            RunningProfilePath = profilePath;
            // Keep the continuation alive until copying, launching, and monitoring have finished.
            EditorApplication.LockReloadAssemblies();
            try
            {
                Debug.Log($"Preparing headless build for {name}. Output: {output}. Log: {log}");
                var exitCode = await Task.Run(() =>
                {
                    CopyDirectory(Path.Combine(project, "Assets"), Path.Combine(snapshot, "Assets"), token);
                    CopyDirectory(Path.Combine(project, "Packages"), Path.Combine(snapshot, "Packages"), token);
                    CopyDirectory(Path.Combine(project, "ProjectSettings"), Path.Combine(snapshot, "ProjectSettings"), token);
                    // Local package paths are relative to the original Packages directory.
                    foreach (var file in new[] { "manifest.json", "packages-lock.json" })
                    {
                        var path = Path.Combine(snapshot, "Packages", file);
                        if (File.Exists(path))
                            File.WriteAllText(path, Regex.Replace(File.ReadAllText(path), "\"file:([^\"]+)\"", match =>
                            {
                                var local = match.Groups[1].Value.Replace("\\\\", "\\");
                                var absolute = Path.GetFullPath(Path.Combine(project, "Packages", local)).Replace('\\', '/');
                                return "\"file:" + absolute + "\"";
                            }));
                    }

                    Directory.CreateDirectory(Path.GetDirectoryName(output));
                    using (var process = Process.Start(new ProcessStartInfo
                    {
                        FileName = executable,
                        Arguments = CliArguments(snapshot, profilePath, output, inventory, resultPath, log),
                        WorkingDirectory = snapshot,
                        UseShellExecute = false,
                        CreateNoWindow = true
                    }))
                    {
                        if (process == null)
                            throw new InvalidOperationException("Unity could not be started.");
                        return WaitForExit(process, timeout, token);
                    }
                });

                // Unity itself exits with 1 when it cannot run the CLI (compile errors, licence); the result file tells them apart.
                bool hasResult = File.Exists(resultPath);
                if (exitCode == Reporting.WebGLOptimizerCli.ExitOk && hasResult)
                    Debug.Log($"Headless build succeeded for {name}. Output: {output}. Result: {resultPath}. Log: {log}. Inventory: {inventory}");
                else if (hasResult && exitCode == Reporting.WebGLOptimizerCli.ExitBudgetWarning)
                    Debug.LogWarning($"Headless build for {name} succeeded with a size budget warning. Result: {resultPath}. Output: {output}");
                else if (hasResult && exitCode == Reporting.WebGLOptimizerCli.ExitBudgetFailed)
                    Debug.LogError($"Headless build for {name} succeeded but failed the size budget. Result: {resultPath}. Output: {output}");
                else
                    Debug.LogError($"Headless build failed for {name} (exit code {exitCode}). See {log}" + (hasResult ? $" and {resultPath}" : ""));
            }
            catch (OperationCanceledException)
            {
                Debug.LogWarning($"Headless build cancelled for {name}. Log: {log}");
            }
            catch (TimeoutException exception)
            {
                Debug.LogError($"Headless build for {name} {exception.Message} Log: {log}");
            }
            catch (Exception exception)
            {
                Debug.LogError($"Headless build failed for {name}: {exception.Message}. Log: {log}");
            }
            finally
            {
                // Release the Editor first: cleanup must never keep reloads locked or the row disabled.
                IsRunning = false;
                RunningProfilePath = null;
                cancellation = null;
                source.Dispose();
                EditorApplication.UnlockReloadAssemblies();
                OptimizerWindow.EditorWindowInstance?.Repaint();
                try
                {
                    await Task.Run(() => DeleteDirectory(snapshot));
                }
                catch (Exception exception)
                {
                    Debug.LogWarning($"Could not remove headless build copy at {snapshot}: {exception.Message}");
                }
            }
        }

        /// <summary>Command line for a batch-mode Unity running WebGLOptimizerCli; shared with CI usage.</summary>
        internal static string CliArguments(string project, string profilePath, string output, string inventory, string result, string log)
        {
            // -activeBuildProfile switches the platform at startup, before the CLI method runs.
            return "-batchmode -nographics -quit -projectPath " + Quote(project)
                + " -activeBuildProfile " + Quote(profilePath)
                + " -webglOptimizerReportDirectory " + Quote(inventory)
                + " -executeMethod " + Reporting.WebGLOptimizerCli.MethodName
                + " -wgoProfile " + Quote(profilePath) + " -wgoOutput " + Quote(output)
                + " -wgoResult " + Quote(result) + " -logFile " + Quote(log);
        }

        /// <summary>Waits for Unity, killing its process tree on cancellation or timeout.</summary>
        internal static int WaitForExit(Process process, TimeSpan timeout, CancellationToken token)
        {
            var watch = Stopwatch.StartNew();
            while (!process.WaitForExit(500))
            {
                if (token.IsCancellationRequested)
                {
                    KillTree(process);
                    throw new OperationCanceledException(token);
                }
                if (watch.Elapsed > timeout)
                {
                    KillTree(process);
                    throw new TimeoutException($"timed out after {timeout.TotalMinutes:0} minutes; the Unity process was stopped.");
                }
            }
            process.WaitForExit();
            return process.ExitCode;
        }

        /// <summary>Stops Unity and the tools it started (bee, IL2CPP, Emscripten), which hold files in the copy.</summary>
        internal static void KillTree(Process process)
        {
            try
            {
                if (process.HasExited)
                    return;
                if (Application.platform == RuntimePlatform.WindowsEditor)
                {
                    using (var killer = Process.Start(new ProcessStartInfo("taskkill", "/PID " + process.Id + " /T /F")
                    { UseShellExecute = false, CreateNoWindow = true }))
                        killer?.WaitForExit(30000);
                }
                else
                {
                    using (var killer = Process.Start(new ProcessStartInfo("pkill", "-KILL -P " + process.Id)
                    { UseShellExecute = false, CreateNoWindow = true }))
                        killer?.WaitForExit(30000);
                }
            }
            catch (Exception exception)
            {
                Debug.LogWarning("Could not stop all child processes of the headless build: " + exception.Message);
            }
            try
            {
                if (!process.HasExited)
                    process.Kill();
                process.WaitForExit(30000);
            }
            catch (InvalidOperationException) { /* Already exited. */ }
        }

        private static void DeleteDirectory(string path)
        {
            // Killed child processes can release file handles a moment after they exit.
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    if (Directory.Exists(path))
                        Directory.Delete(path, true);
                    return;
                }
                catch (IOException) when (attempt < 5) { Thread.Sleep(1000); }
                catch (UnauthorizedAccessException) when (attempt < 5) { Thread.Sleep(1000); }
            }
        }

        private static string Quote(string value)
        {
            // Paths are individual command-line arguments, never shell commands.
            if (value.IndexOf('"') >= 0 || value.IndexOf('\n') >= 0 || value.IndexOf('\r') >= 0)
                throw new ArgumentException("Build paths cannot contain quotes or line breaks.");
            return "\"" + value.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + "\"";
        }

        private static void CopyDirectory(string source, string destination, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if ((File.GetAttributes(source) & FileAttributes.ReparsePoint) != 0)
                throw new IOException($"Headless build copies do not support symbolic links: {source}");
            Directory.CreateDirectory(destination);
            foreach (var file in Directory.GetFiles(source))
            {
                if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException($"Headless build copies do not support symbolic links: {file}");
                File.Copy(file, Path.Combine(destination, Path.GetFileName(file)));
            }
            foreach (var directory in Directory.GetDirectories(source))
                CopyDirectory(directory, Path.Combine(destination, Path.GetFileName(directory)), token);
        }
    }
}
