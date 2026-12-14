using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using CrazyGames;
using CrazyGames.Reporting;
using CrazyGames.TreeLib;
using UnityEditor;
using UnityEditor.IMGUI.Controls;
using UnityEngine;

namespace CrazyOptimizer.Editor.WindowComponents.BuildLogs
{
    public class BuildLogs
    {
        private static MultiColumnHeaderState _multiColumnHeaderState;
        private static BuildLogTree _buildLogTree;
        private static readonly AnalysisJob _analysis = new AnalysisJob();

        private static bool _includeFilesFromPackages;
        private static bool _hasAnalyzed;
        private static bool _onlyUnoptimized;
        private static List<BuildLogTreeItem> _entries = new List<BuildLogTreeItem>();

        public static void RenderGUI()
        {
            if (!_hasAnalyzed) AnalyzeBuildLogs();
            var rect = EditorGUILayout.BeginVertical(GUILayout.MinHeight(300));
            GUILayout.FlexibleSpace();
            EditorGUILayout.BeginHorizontal();
            GUILayout.FlexibleSpace();
            EditorGUILayout.BeginVertical();
            GUILayout.Label("Build logs are analyzed automatically when this tab first opens. Build the project at least once on this machine.");
            GUILayout.Label("Use Analyze build logs to refresh the data.");
            EditorGUILayout.EndVertical();
            GUILayout.FlexibleSpace();
            EditorGUILayout.EndHorizontal();
            GUILayout.FlexibleSpace();
            _buildLogTree?.OnGUI(rect);
            EditorGUILayout.EndVertical();

            EditorGUILayout.Space(5);

            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button(_analysis.IsRunning ? "Cancel analysis" : "Analyze build logs", GUILayout.Width(200)))
            {
                if (_analysis.IsRunning)
                    _analysis.Cancel();
                else
                    AnalyzeBuildLogs();
            }

            var originalValue = EditorGUIUtility.labelWidth;
            EditorGUIUtility.labelWidth = 160;
            using (new EditorGUI.DisabledScope(_analysis.IsRunning))
                _includeFilesFromPackages = EditorGUILayout.Toggle("Include files from Packages", _includeFilesFromPackages);
            EditorGUIUtility.labelWidth = 110;
            using (new EditorGUI.DisabledScope(_analysis.IsRunning))
            {
                bool only = EditorGUILayout.Toggle(new GUIContent("Only unoptimized", "Show only rows whose current import settings have a known size win."), _onlyUnoptimized);
                if (only != _onlyUnoptimized)
                {
                    _onlyUnoptimized = only;
                    BuildTree();
                }
            }
            EditorGUIUtility.labelWidth = originalValue;
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("Open Editor.log", GUILayout.Width(200)))
            {
                var processName = Application.platform == RuntimePlatform.OSXEditor ? "open" : Application.platform == RuntimePlatform.LinuxEditor ? "xdg-open" : "notepad.exe";
                Process.Start(processName, GetEditorLogPath());
            }

            EditorGUILayout.EndHorizontal();

            var unoptimized = _entries.Where(e => e.IsUnoptimized).ToList();
            EditorGUILayout.BeginHorizontal();
            GUILayout.Label(unoptimized.Count == 0 ? (_entries.Count == 0 ? "" : "No unoptimized assets found in this report.")
                : $"{unoptimized.Count} unoptimized asset(s), {FormatBytes(unoptimized.Sum(e => e.sizeInBytes))} in the build report.");
            GUILayout.FlexibleSpace();
            using (new EditorGUI.DisabledScope(unoptimized.Count == 0 || _analysis.IsRunning))
                if (GUILayout.Button(new GUIContent("Copy unoptimized list", "Copies size, path and reasons of every unoptimized row, largest first, as tab-separated text."), GUILayout.Width(200)))
                {
                    EditorGUIUtility.systemCopyBuffer = UnoptimizedList(unoptimized);
                    UnityEngine.Debug.Log($"WebGL Optimizer: copied {unoptimized.Count} unoptimized asset(s) to the clipboard.");
                }
            EditorGUILayout.EndHorizontal();

            _analysis.RenderStatus();

            EditorGUILayout.Space(5);

            GUILayout.Label(
                "This utility analyzes the Build Report from the Editor.log file. It displays asset sizes from the latest complete report, before build/download compression. The Unoptimized column checks each texture, audio clip and model against its current import settings for the active platform (uncompressed, no Crunch, non-power-of-two sizes that block compression or get scaled up, over 2048 px, PCM or high-quality Vorbis audio, mesh compression off); hover a row for reasons and fixes. Asset share is calculated from all listed assets, including hidden packages; it excludes build overhead. You can use this utility to detect more opportunities to decrease the final build size. There may be textures that still occupy a lot of memory, uncompressed sounds, or stuff forgotten in the Resources folders that gets included in the build.",
                EditorStyles.wordWrappedLabel);
        }

        private static string GetEditorLogPath() => Application.consoleLogPath;

        internal static void CancelAnalysis() => _analysis.Cancel();

        static void AnalyzeBuildLogs()
        {
            _hasAnalyzed = true;
            bool includePackages = _includeFilesFromPackages;
            _analysis.Start(() => AnalyzeBuildLogsSteps(includePackages));
        }

        static IEnumerator<string> AnalyzeBuildLogsSteps(bool includePackages)
        {
            yield return "Reading the latest build report...";
            var report = new BuildAssetReport();
            foreach (string progress in report.Read(GetEditorLogPath(), _analysis, true))
                yield return progress;
            var entries = new List<BuildLogTreeItem>();
            foreach (var entry in report.Entries)
            {
                if (entry.filePath.StartsWith("Packages/", StringComparison.Ordinal) && !includePackages)
                    continue;
                entries.Add(entry);
            }

            // Importer settings only; nothing is loaded or reimported. Same rules as the post-build inventory.
            for (int i = 0; i < entries.Count; i++)
            {
                try { entries[i].unoptimizedIssues = BuildSizeInventory.LiveUnoptimizedIssues(entries[i].filePath, (long)entries[i].sizeInBytes); }
                catch (Exception exception) { _analysis.ReportSkipped(entries[i].filePath, exception); }
                if (i % 32 == 0) yield return $"Checking import settings: {i}/{entries.Count}";
            }

            yield return "Building results table...";
            _entries = entries;
            BuildTree();

            if (OptimizerWindow.EditorWindowInstance != null)
            {
                OptimizerWindow.EditorWindowInstance.Repaint();
            }
        }
        private static void BuildTree()
        {
            var treeElements = new List<BuildLogTreeItem> { new BuildLogTreeItem("Root", -1, 0, 0, "", 0, "") };
            treeElements.AddRange(_onlyUnoptimized ? _entries.Where(e => e.IsUnoptimized) : _entries);
            var treeModel = new TreeModel<BuildLogTreeItem>(treeElements);
            var treeViewState = new TreeViewState<int>();
            if (_multiColumnHeaderState == null || _multiColumnHeaderState.columns.Length != 4)
                _multiColumnHeaderState = new MultiColumnHeaderState(new[]
                {
                    // when adding a new column don't forget to check the sorting method, and the CellGUI method
                    new MultiColumnHeaderState.Column() {headerContent = new GUIContent() {text = "Size"}, width = 80, minWidth = 60, canSort = true},
                    new MultiColumnHeaderState.Column() {headerContent = new GUIContent("Asset share %", "Share of all listed asset bytes, including hidden package assets. Excludes build overhead and download compression."), width = 110, minWidth = 100, canSort = true},
                    new MultiColumnHeaderState.Column() {headerContent = new GUIContent("Unoptimized", "Known size wins in the current import settings for the active platform. Hover a row for reasons and fixes."), width = 220, minWidth = 90, canSort = true},
                    new MultiColumnHeaderState.Column() {headerContent = new GUIContent() {text = "Path"}, width = 300, minWidth = 200, canSort = true},
                });
            _buildLogTree = new BuildLogTree(treeViewState, new MultiColumnHeader(_multiColumnHeaderState), treeModel);
            if (OptimizerWindow.EditorWindowInstance != null)
                OptimizerWindow.EditorWindowInstance.Repaint();
        }

        /// <summary>Tab-separated list, largest first: size in bytes, path, short labels, then full reasons.</summary>
        internal static string UnoptimizedList(IEnumerable<BuildLogTreeItem> rows)
        {
            var text = new StringBuilder("Bytes\tPath\tIssues\tReasons\n");
            foreach (var row in rows.OrderByDescending(r => r.sizeInBytes).ThenBy(r => r.filePath, StringComparer.Ordinal))
                text.Append((long)row.sizeInBytes).Append('\t').Append(row.filePath).Append('\t')
                    .Append(string.Join(", ", row.unoptimizedIssues.Select(i => SizeAnalysis.UnoptimizedLabel(i.code)))).Append('\t')
                    .Append(string.Join(" ", row.unoptimizedIssues.Select(i => i.reason))).Append('\n');
            return text.ToString();
        }

        private static string FormatBytes(double bytes) => bytes >= 1048576 ? $"{bytes / 1048576:0.##} MB" : $"{bytes / 1024:0.#} KB";

        internal static BuildLogTreeItem ParseAssetLine(string line, int id)
        {
            return BuildAssetReport.ParseAssetLine(line, id);
        }
    }
}
