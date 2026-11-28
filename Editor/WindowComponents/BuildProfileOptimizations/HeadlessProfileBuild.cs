using System;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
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
        public static bool IsRunning { get; private set; }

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
            // The temporary project is deleted after the build; retain reports in the original project.
            var inventory = Path.Combine(project, "BuildReports", "WebGLOptimizer", "headless", Guid.NewGuid().ToString("N"));
            IsRunning = true;
            // Keep the continuation alive until copying, launching, and monitoring have finished.
            EditorApplication.LockReloadAssemblies();
            try
            {
                Debug.Log($"Preparing headless build for {name}. Output: {output}. Log: {log}");
                var exitCode = await Task.Run(() =>
                {
                    CopyDirectory(Path.Combine(project, "Assets"), Path.Combine(snapshot, "Assets"));
                    CopyDirectory(Path.Combine(project, "Packages"), Path.Combine(snapshot, "Packages"));
                    CopyDirectory(Path.Combine(project, "ProjectSettings"), Path.Combine(snapshot, "ProjectSettings"));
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
                        Arguments = "-batchmode -nographics -quit -projectPath " + Quote(snapshot)
                            + " -activeBuildProfile " + Quote(profilePath)
                            + " -webglOptimizerReportDirectory " + Quote(inventory)
                            + " -build " + Quote(output) + " -logFile " + Quote(log),
                        WorkingDirectory = snapshot,
                        UseShellExecute = false,
                        CreateNoWindow = true
                    }))
                    {
                        if (process == null)
                            throw new InvalidOperationException("Unity could not be started.");
                        process.WaitForExit();
                        return process.ExitCode;
                    }
                });

                if (exitCode == 0)
                    Debug.Log($"Headless build succeeded for {name}. Output: {output}. Log: {log}. Inventory: {inventory}");
                else
                    Debug.LogError($"Headless build failed for {name} (exit code {exitCode}). See {log}");
            }
            catch (Exception exception)
            {
                Debug.LogError($"Headless build failed for {name}: {exception.Message}. Log: {log}");
            }
            finally
            {
                try
                {
                    await Task.Run(() =>
                    {
                        if (Directory.Exists(snapshot))
                            Directory.Delete(snapshot, true);
                    });
                }
                catch (Exception exception)
                {
                    Debug.LogWarning($"Could not remove headless build copy at {snapshot}: {exception.Message}");
                }
                IsRunning = false;
                EditorApplication.UnlockReloadAssemblies();
                OptimizerWindow.EditorWindowInstance?.Repaint();
            }
        }

        private static string Quote(string value)
        {
            // Paths are individual command-line arguments, never shell commands.
            if (value.IndexOf('"') >= 0 || value.IndexOf('\n') >= 0 || value.IndexOf('\r') >= 0)
                throw new ArgumentException("Build paths cannot contain quotes or line breaks.");
            return "\"" + value.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + "\"";
        }

        private static void CopyDirectory(string source, string destination)
        {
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
                CopyDirectory(directory, Path.Combine(destination, Path.GetFileName(directory)));
        }
    }
}
