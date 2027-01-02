using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Profile;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace CrazyGames.Reporting
{
    /// <summary>Read-only build inventory. All Unity API calls must run on the Editor main thread.</summary>
    public static class BuildSizeInventory
    {
        public static string ReportDirectory
        {
            get
            {
                var args = Environment.GetCommandLineArgs();
                int index = Array.IndexOf(args, "-webglOptimizerReportDirectory");
                return index >= 0 && index + 1 < args.Length ? Path.GetFullPath(args[index + 1]) : Path.Combine(ProjectRoot, "BuildReports", "WebGLOptimizer");
            }
        }
        public static string LatestPath => Path.Combine(ReportDirectory, "latest-success.json");
        private static string ProjectRoot => Directory.GetParent(Application.dataPath).FullName;
        private static readonly MethodInfo TextureStorage = typeof(Editor).Assembly.GetType("UnityEditor.TextureUtil")
            ?.GetMethod("GetStorageMemorySizeLong", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static,
                null, new[] { typeof(Texture) }, null);

        [MenuItem("Tools/WebGL Optimizer/Export latest build inventory")]
        public static void ExportLatest()
        {
            Debug.Log("WebGL Optimizer inventory: " + CaptureLatest());
        }

        /// <summary>For Editor integrations; use ExportLatest for -executeMethod, ExportLatestJson for Beacon.</summary>
        public static string CaptureLatest() => Capture(BuildReport.GetLatestReport());

        /// <summary>Beacon method contract: accepts a JSON string and returns JSON. Input is reserved.</summary>
        public static string ExportLatestJson(string json)
        {
            return JsonUtility.ToJson(new ExportResult { reportPath = CaptureLatest() });
        }

        [Serializable] private sealed class ExportResult
        {
            public int schemaVersion = 1;
            public string reportPath;
        }

        public static SizeInventory Read(string path = null)
        {
            var inventory = JsonUtility.FromJson<SizeInventory>(File.ReadAllText(path ?? LatestPath));
            if (inventory == null || inventory.schemaVersion < 1 || inventory.schemaVersion > SizeInventory.CurrentSchemaVersion)
                throw new InvalidDataException("Unsupported inventory schema");
            // Schema 1 snapshots have no categories; derive them with the same rules.
            if (inventory.categories == null || inventory.categories.Count == 0) SizeAnalysis.Rollup(inventory);
            return inventory;
        }

        public static IEnumerable<AssetSize> LargestAssets(int count = 20) => Read().assets
            .Where(a => a.packedBytes >= 0).OrderByDescending(a => a.packedBytes).ThenBy(a => a.path, StringComparer.Ordinal).Take(count);

        public static IEnumerable<SizeFinding> Findings(string severity = null) => Read().findings
            .Where(f => severity == null || f.severity == severity);

        public static string Capture(BuildReport report)
        {
            if (report == null) throw new InvalidOperationException("No Unity BuildReport exists. Build the player first.");
            if (report.summary.result != BuildResult.Succeeded)
                throw new InvalidOperationException("Latest build did not succeed; the last successful inventory is preserved.");
            var previous = ReadPreviousOrQuarantine(out var previousEnded);
            if (previous != null)
            {
                if (previous.buildId == report.summary.guid.ToString())
                {
                    if (BuildSizeInventoryCallback.Complete(report))
                        WriteAttempt("Succeeded", previous.buildId, "Existing successful inventory preserved.");
                    return LatestPath;
                }
                if (previousEnded > report.summary.buildEndedAt.ToUniversalTime())
                    throw new InvalidOperationException("An older build cannot replace the last successful inventory.");
            }
            // Capture an older report only as historical evidence: current importer settings may have changed.
            var root = ProjectRoot;
            var profile = BuildProfile.GetActiveBuildProfile();
            var snapshot = new SizeInventory
            {
                buildId = report.summary.guid.ToString(), capturedUtc = DateTime.UtcNow.ToString("O"),
                buildEndedUtc = report.summary.buildEndedAt.ToUniversalTime().ToString("O"),
                unityVersion = Application.unityVersion, projectPath = root,
                platform = report.summary.platform.ToString(), profilePath = profile == null ? "" : AssetDatabase.GetAssetPath(profile),
                outputPath = Path.GetFullPath(report.summary.outputPath),
                settingsFingerprint = SettingsFingerprint(),
                detailedBuildReport = (report.summary.options & BuildOptions.DetailedBuildReport) != 0
            };
            var notes = new List<string>
            {
                "Packed bytes are serialized object contributions before download compression; source and imported bytes are different metrics.",
                "Per-asset compressed download bytes are unavailable. Compression is measured only for delivered files; HTTP/CDN transfer sizes are not measured.",
                "Importer settings and file sizes are observed at capturedUtc, not reconstructed from the build. Rebuild after changes for comparable evidence.",
                "profilePath is the active profile observed at capture; Unity BuildReport does not expose historical profile identity. Compare using the same known build configuration.",
                "Resources candidates are audited even if absent from packed data. External Addressables/AssetBundles require their own build report.",
                "Alpha usage is scanned only on already-readable imported textures up to 16 million pixels; other textures remain not-scanned. No reimport, sprite slicing or square padding is performed.",
                "Font/TMP atlas and shader contributors are included when present in packed data; shader variant counts and runtime memory are not measured."
            };
            var assets = new Dictionary<string, AssetSize>(StringComparer.Ordinal);
            foreach (var pack in report.packedAssets ?? Array.Empty<PackedAssets>())
            foreach (var entry in pack.contents)
            {
                string path = string.IsNullOrEmpty(entry.sourceAssetPath) ? "<internal>" : entry.sourceAssetPath;
                snapshot.packedAssets.Add(new PackedSize
                {
                    container = pack.shortPath, path = path, type = entry.type?.FullName ?? "Unknown",
                    guid = entry.sourceAssetGUID.ToString(), localId = unchecked((long)entry.id), packedBytes = checked((long)entry.packedSize),
                    category = SizeAnalysis.CategoryForType(entry.type?.FullName)
                });
                if (!assets.TryGetValue(path, out var asset))
                    assets[path] = asset = new AssetSize { path = path, packedBytes = 0, inclusion = "packed", type = entry.type?.FullName ?? "Unknown" };
                asset.packedBytes = checked(asset.packedBytes + (long)entry.packedSize);
            }
            snapshot.packedAssetsAvailable = snapshot.packedAssets.Count > 0;
            if (!snapshot.packedAssetsAvailable) notes.Add("MISSING packed asset coverage: rebuild with BuildOptions.DetailedBuildReport; empty data is not proof that there are no assets.");
            foreach (var path in AssetDatabase.GetAllAssetPaths())
            {
                if ((!path.StartsWith("Assets/", StringComparison.Ordinal) && !path.StartsWith("Packages/", StringComparison.Ordinal)) || AssetDatabase.IsValidFolder(path)) continue;
                bool streaming = path.StartsWith("Assets/StreamingAssets/", StringComparison.Ordinal);
                if (!streaming && !path.Contains("/Resources/")) continue;
                if (!assets.ContainsKey(path)) assets[path] = new AssetSize { path = path, inclusion = streaming ? "streaming-candidate" : "resources-candidate" };
            }
            var platform = ActivePlatform.ImporterPlatformFor(report.summary.platform);
            foreach (var asset in assets.Values.OrderBy(a => a.path, StringComparer.Ordinal))
            {
                try { Inspect(asset, platform, report.summary.platform == EditorUserBuildSettings.activeBuildTarget); }
                catch (Exception ex) { Add(snapshot, asset, "inspection-unavailable", "info", "Some asset metadata could not be inspected.", ex.Message, "Inspect this asset in Unity; unknown sizes remain -1."); }
                snapshot.assets.Add(asset);
                Evaluate(snapshot, asset);
            }
            CaptureOutputs(report, snapshot, notes);
            SizeAnalysis.Rollup(snapshot);
            notes.Add("Categories: packed objects by type; outputs by file. downloadBytes counts .data, .wasm, .framework.js, .loader.js and StreamingAssets as stored on disk; per-asset-category download bytes are unknown because those assets share the compressed .data file.");
            snapshot.staleAtCapture = ChangedSinceBuild(snapshot).ToArray();
            snapshot.coverageNotes = notes.ToArray();
            // Keep immutable snapshots; atomically replace only after complete serialization succeeds.
            string json = JsonUtility.ToJson(snapshot, true);
            Directory.CreateDirectory(ReportDirectory);
            AtomicWrite(Path.Combine(ReportDirectory, snapshot.buildId + "-" + DateTime.UtcNow.Ticks + ".json"), json);
            AtomicWrite(LatestPath, json);
            WriteAttempt("Succeeded", snapshot.buildId, "");
            BuildSizeInventoryCallback.Complete(report);
            return LatestPath;
        }

        /// <summary>
        /// Reads latest-success.json for the replacement checks. An unreadable, newer-schema or undated snapshot must not
        /// block every later capture: it is renamed to .corrupt, a warning is logged, and capture continues without it.
        /// </summary>
        private static SizeInventory ReadPreviousOrQuarantine(out DateTime endedUtc)
        {
            endedUtc = DateTime.MinValue;
            if (!File.Exists(LatestPath)) return null;
            string problem;
            try
            {
                var previous = Read();
                if (!string.IsNullOrEmpty(previous.buildId) && !string.IsNullOrEmpty(previous.buildEndedUtc)
                    && DateTime.TryParse(previous.buildEndedUtc, System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.RoundtripKind, out var ended))
                {
                    endedUtc = ended.ToUniversalTime();
                    return previous;
                }
                problem = "missing buildId or buildEndedUtc";
            }
            catch (Exception ex) { problem = ex.Message; }
            string quarantine = LatestPath + ".corrupt";
            try
            {
                if (File.Exists(quarantine)) quarantine = LatestPath + "." + DateTime.UtcNow.Ticks + ".corrupt";
                File.Move(LatestPath, quarantine);
                Debug.LogWarning($"WebGL Optimizer inventory: the previous latest-success.json could not be used ({problem}). It was renamed to {quarantine}; capturing without a previous snapshot.");
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"WebGL Optimizer inventory: the previous latest-success.json could not be used ({problem}) or renamed ({ex.Message}); it will be replaced.");
            }
            return null;
        }

        private static void Inspect(AssetSize asset, string platform, bool importedForTarget)
        {
            string full = ResolveSource(asset.path);
            asset.sourcePath = full;
            asset.sourceBytes = File.Exists(full) ? new FileInfo(full).Length : -1;
            asset.sourceWriteUtc = Stamp(full);
            asset.metaWriteUtc = Stamp(full + ".meta");
            asset.guid = AssetDatabase.AssetPathToGUID(asset.path);
            asset.dependencyHash = AssetDatabase.GetAssetDependencyHash(asset.path).ToString();
            asset.type = AssetDatabase.GetMainAssetTypeAtPath(asset.path)?.FullName ?? asset.type ?? "Unknown";
            var importer = AssetImporter.GetAtPath(asset.path);
            ReadImporterSettings(asset, importer, platform);
            if (!importedForTarget) return;
            if (importer is TextureImporter texture)
            {
                var loaded = AssetDatabase.LoadAssetAtPath<Texture2D>(asset.path);
                if (loaded != null)
                {
                    asset.texture.importedWidth = loaded.width;
                    asset.texture.importedHeight = loaded.height;
                    asset.texture.actualFormat = loaded.format.ToString();
                    asset.estimatedRgbaBaseBytes = (long)loaded.width * loaded.height * 4;
                    if (TextureStorage != null) asset.importedBytes = (long)TextureStorage.Invoke(null, new object[] { loaded });
                    if (texture.isReadable && (long)loaded.width * loaded.height <= 16000000 && texture.alphaSource != TextureImporterAlphaSource.None)
                    {
                        try { asset.texture.alphaUsage = loaded.GetPixels32().Any(p => p.a != 255) ? "imported-pixels-use-alpha" : "imported-pixels-opaque"; }
                        catch (UnityException) { /* Some formats do not support GetPixels32. Never reimport to scan. */ }
                    }
                }
            }
            else if (importer is AudioImporter audio)
            {
                var clip = AssetDatabase.LoadAssetAtPath<AudioClip>(asset.path);
                if (clip != null)
                {
                    asset.audio.duration = clip.length;
                    asset.audio.channels = clip.channels;
                    asset.audio.frequency = clip.frequency;
                }
                using (var serialized = new SerializedObject(audio))
                {
                    var size = serialized.FindProperty("m_PreviewData.m_CompSize");
                    if (size != null) asset.importedBytes = size.longValue;
                }
            }
        }

        /// <summary>
        /// Fills texture, audio and model settings from the importer only: nothing is loaded or reimported, so this is cheap
        /// enough for every Build Logs row. Imported sizes and formats stay unknown (0 / "Unknown").
        /// </summary>
        internal static void ReadImporterSettings(AssetSize asset, AssetImporter importer, string platform)
        {
            if (importer is TextureImporter texture)
            {
                texture.GetSourceTextureWidthAndHeight(out int width, out int height);
                var effective = ImporterOptimization.EffectiveTextureSettings(texture, platform);
                asset.texture = new TextureSizeSettings
                {
                    sourceWidth = width, sourceHeight = height, maxSize = effective.maxTextureSize,
                    platform = platform, platformOverride = effective.overridden, format = effective.format.ToString(),
                    actualFormat = "Unknown", compression = effective.textureCompression.ToString(),
                    crunch = effective.crunchedCompression, crunchEligible = ImporterOptimization.CanEnableCrunch(texture, effective, platform),
                    sourceHasAlpha = texture.DoesSourceTextureHaveAlpha(),
                    alphaSource = texture.alphaSource.ToString(), alphaIsTransparency = texture.alphaIsTransparency,
                    alphaUsage = texture.alphaSource == TextureImporterAlphaSource.None ? "discarded-by-importer" : "not-scanned",
                    readable = texture.isReadable, mipmaps = texture.mipmapEnabled, npotScale = texture.npotScale.ToString(),
                    spriteMode = texture.spriteImportMode.ToString(), textureType = texture.textureType.ToString()
                };
            }
            else if (importer is AudioImporter audio)
            {
                var settings = ImporterOptimization.EffectiveAudioSettings(audio, platform);
                asset.audio = new AudioSizeSettings
                {
                    platform = platform, platformOverride = !string.IsNullOrEmpty(platform) && audio.ContainsSampleSettingsOverride(platform),
                    compression = settings.compressionFormat.ToString(), loadType = settings.loadType.ToString(),
                    sampleRateSetting = settings.sampleRateSetting.ToString(), quality = settings.quality,
                    forceToMono = audio.forceToMono, preloadAudioData = settings.preloadAudioData, loadInBackground = audio.loadInBackground
                };
            }
            else if (importer is ModelImporter model)
            {
                asset.model = new ModelSizeSettings
                {
                    readable = model.isReadable, optimizePolygons = model.optimizeMeshPolygons, optimizeVertices = model.optimizeMeshVertices,
                    meshCompression = model.meshCompression.ToString()
                };
            }
        }

        /// <summary>
        /// Live check for one Build Logs row: current importer settings for the active platform, same rules as the inventory.
        /// Returns an empty list for assets without a texture, audio or model importer.
        /// </summary>
        internal static List<SizeFinding> LiveUnoptimizedIssues(string path, long packedBytes)
        {
            if (string.IsNullOrEmpty(path) || (!path.StartsWith("Assets/", StringComparison.Ordinal) && !path.StartsWith("Packages/", StringComparison.Ordinal)))
                return new List<SizeFinding>();
            var importer = AssetImporter.GetAtPath(path);
            if (!(importer is TextureImporter) && !(importer is AudioImporter) && !(importer is ModelImporter)) return new List<SizeFinding>();
            var asset = new AssetSize { path = path, packedBytes = packedBytes };
            ReadImporterSettings(asset, importer, ActivePlatform.Current.ImporterPlatform);
            return SizeAnalysis.UnoptimizedIssues(asset);
        }

        /// <summary>Unoptimized assets in the latest inventory, largest first. Same rows as build_sizes.py unoptimized.</summary>
        public static List<Dictionary<string, object>> UnoptimizedAssets(string code = null, string category = null) =>
            SizeAnalysis.Unoptimized(Read(), code, category);

        internal static void Evaluate(SizeInventory snapshot, AssetSize asset)
        {
            if (asset.packedBytes >= 1024 * 1024)
                Add(snapshot, asset, "large-packed-asset", "warning", "Asset contributes at least 1 MiB before download compression.", "packedBytes=" + asset.packedBytes, "Review size against visual/audio requirements and compare a rebuilt baseline.");
            if (asset.path.Contains("/Resources/"))
                Add(snapshot, asset, "resources-inclusion", "info", "Resources assets can be included without scene references.", asset.inclusion, "Audit actual Resources.Load usage before removing or moving assets.");
            if (asset.path.StartsWith("Assets/StreamingAssets/", StringComparison.Ordinal))
                Add(snapshot, asset, "streaming-assets", "info", "StreamingAssets files can bypass normal importer optimization.", "sourceBytes=" + asset.sourceBytes, "Check delivered copies and compress/resize the source format if appropriate.");
            var t = asset.texture;
            if (t != null)
            {
                string evidence = JsonUtility.ToJson(t);
                if (!PowerOfTwo(t.sourceWidth) || !PowerOfTwo(t.sourceHeight))
                    Add(snapshot, asset, "texture-npot", "info", "Source has a non-power-of-two dimension; effective format and scaling determine allocation.", evidence, "Compare actual imported and packed bytes. Do not pad to square or change Single to Multiple as a size fix; slicing can break references.");
                if (t.sourceWidth != t.sourceHeight)
                    Add(snapshot, asset, "texture-non-square", "info", "Source is non-square; this alone is not an optimization defect.", evidence, "Keep aspect ratio and verify target format constraints; square padding can increase allocation.");
                if (t.readable)
                    Add(snapshot, asset, "texture-readable", "warning", "Read/Write retains a CPU-accessible texture copy.", evidence, "Disable only after checking runtime pixel access. This is primarily a memory concern, not a guaranteed download saving.");
                if (t.mipmaps)
                    Add(snapshot, asset, "texture-mipmaps", "info", "Mipmaps are enabled and contribute additional levels.", evidence, "Retain for minified/3D content; consider disabling for fixed-size UI after visual checks.");
                if (t.sourceHasAlpha && t.alphaSource != "None")
                    Add(snapshot, asset, "texture-alpha-review", "info", "Source contains an alpha channel. Observed imported usage: " + t.alphaUsage + ".", evidence, "Check pixel alpha usage before discarding alpha or changing compression; preserve cutout edges.");
            }
            var issues = SizeAnalysis.UnoptimizedIssues(asset);
            string settings = asset.texture != null ? JsonUtility.ToJson(asset.texture) : asset.audio != null ? JsonUtility.ToJson(asset.audio)
                : asset.model != null ? JsonUtility.ToJson(asset.model) : "";
            foreach (var issue in issues)
            {
                issue.evidence = settings;
                snapshot.findings.Add(issue);
            }
            SizeAnalysis.MarkUnoptimized(asset, issues);
            if (asset.type != null && (asset.type.IndexOf("Font", StringComparison.OrdinalIgnoreCase) >= 0 || asset.path.EndsWith(".ttf", StringComparison.OrdinalIgnoreCase) || asset.path.EndsWith(".otf", StringComparison.OrdinalIgnoreCase)))
                Add(snapshot, asset, "font-review", "info", "Font contributor is present in the inventory.", "packedBytes=" + asset.packedBytes, "Audit character coverage, TMP atlas textures and fallback chains before subsetting fonts.");
            if (asset.type != null && asset.type.IndexOf("Shader", StringComparison.OrdinalIgnoreCase) >= 0)
                Add(snapshot, asset, "shader-review", "info", "Shader contributor is present; variant counts are unavailable.", "packedBytes=" + asset.packedBytes, "Use shader stripping/build logs to inspect required variants; do not strip blindly.");
        }

        private static bool PowerOfTwo(int n) => n > 0 && (n & (n - 1)) == 0;
        private static void Add(SizeInventory s, AssetSize a, string code, string severity, string reason, string evidence, string recommendation)
        {
            s.findings.Add(new SizeFinding { path = a.path, code = code, severity = severity, reason = reason, evidence = evidence, recommendation = recommendation });
        }

        private static void CaptureOutputs(BuildReport report, SizeInventory s, List<string> notes)
        {
            var paths = new Dictionary<string, OutputSize>(StringComparer.Ordinal);
            foreach (var file in report.GetFiles())
            {
                string path = Path.GetFullPath(file.path);
                paths[path] = new OutputSize { path = path, role = file.role, buildReportBytes = checked((long)file.size) };
            }
            // Web templates, StreamingAssets and compressed postprocessed artifacts may be missing from GetFiles().
            if (report.summary.platform == BuildTarget.WebGL && Directory.Exists(s.outputPath))
                foreach (var path in Directory.GetFiles(s.outputPath, "*", SearchOption.AllDirectories))
                    if (!paths.ContainsKey(Path.GetFullPath(path))) paths[Path.GetFullPath(path)] = new OutputSize { path = Path.GetFullPath(path), role = "web-output-directory" };
            foreach (var output in paths.Values.OrderBy(f => f.path, StringComparer.Ordinal))
            {
                output.lastWriteUtc = Stamp(output.path);
                if (File.Exists(output.path)) output.fileBytes = new FileInfo(output.path).Length;
                else notes.Add("MISSING output file: " + output.path);
                string lower = output.path.ToLowerInvariant();
                output.compression = lower.EndsWith(".br") ? "brotli" : lower.EndsWith(".gz") ? "gzip" : lower.EndsWith(".unityweb") ? "unity-fallback-unknown-codec" : "none-or-unknown";
                if (output.compression != "none-or-unknown") output.compressedDownloadBytes = output.fileBytes;
                output.uncompressedBytes = output.compression == "none-or-unknown" ? output.fileBytes : DecompressedLength(output.path, output.compression);
                s.outputs.Add(output);
            }
        }

        /// <summary>Decompressed length of a .gz or .br file, or -1 when the codec is unavailable or the file is unreadable.</summary>
        internal static long DecompressedLength(string path, string compression)
        {
            try
            {
                if (!File.Exists(path)) return -1;
                using (var file = File.OpenRead(path))
                {
                    Stream stream = null;
                    if (compression == "gzip") stream = new System.IO.Compression.GZipStream(file, System.IO.Compression.CompressionMode.Decompress);
                    else if (compression == "brotli")
                    {
                        // BrotliStream is not part of every Unity API profile; use it only when the runtime provides it.
                        var type = Type.GetType("System.IO.Compression.BrotliStream, System.IO.Compression.Brotli")
                            ?? Type.GetType("System.IO.Compression.BrotliStream, System.IO.Compression");
                        if (type == null) return -1;
                        stream = (Stream)Activator.CreateInstance(type, file, System.IO.Compression.CompressionMode.Decompress);
                    }
                    if (stream == null) return -1;
                    using (stream)
                    {
                        var buffer = new byte[81920];
                        long total = 0;
                        int read;
                        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0) total += read;
                        return total;
                    }
                }
            }
            catch (Exception) { return -1; }
        }

        internal static string ResolveSource(string path)
        {
            if (path.StartsWith("Packages/", StringComparison.Ordinal))
            {
                var package = UnityEditor.PackageManager.PackageInfo.FindForAssetPath(path);
                if (package != null) return Path.Combine(package.resolvedPath, path.Substring(package.assetPath.Length).TrimStart('/'));
            }
            return Path.Combine(ProjectRoot, path);
        }

        internal static string Stamp(string path) => File.Exists(path) ? File.GetLastWriteTimeUtc(path).ToString("O") : "";
        private static IEnumerable<string> ChangedSinceBuild(SizeInventory s)
        {
            var ended = DateTime.Parse(s.buildEndedUtc, null, System.Globalization.DateTimeStyles.RoundtripKind).ToUniversalTime();
            foreach (var asset in s.assets)
                if ((!string.IsNullOrEmpty(asset.sourceWriteUtc) && DateTime.Parse(asset.sourceWriteUtc, null, System.Globalization.DateTimeStyles.RoundtripKind).ToUniversalTime() > ended) ||
                    (!string.IsNullOrEmpty(asset.metaWriteUtc) && DateTime.Parse(asset.metaWriteUtc, null, System.Globalization.DateTimeStyles.RoundtripKind).ToUniversalTime() > ended))
                    yield return "Source/import settings newer than build: " + asset.path;
            if (s.platform != EditorUserBuildSettings.activeBuildTarget.ToString()) yield return "Active platform differs; imported byte sizes unavailable.";
            foreach (var path in new[] { "ProjectSettings/ProjectSettings.asset", "ProjectSettings/EditorBuildSettings.asset", "Packages/manifest.json", "Packages/packages-lock.json", s.profilePath })
                if (!string.IsNullOrEmpty(path) && File.Exists(path) && File.GetLastWriteTimeUtc(path) > ended) yield return "Settings newer than build: " + path;
        }
        internal static string SettingsFingerprint()
        {
            // Include player settings, build-scene list, package manifest and active profile settings.
            var paths = new List<string> { "ProjectSettings/ProjectSettings.asset", "ProjectSettings/EditorBuildSettings.asset", "Packages/manifest.json", "Packages/packages-lock.json" };
            var profile = BuildProfile.GetActiveBuildProfile();
            if (profile != null) paths.Add(AssetDatabase.GetAssetPath(profile));
            using (var hash = System.Security.Cryptography.SHA256.Create())
                return BitConverter.ToString(hash.ComputeHash(System.Text.Encoding.UTF8.GetBytes(string.Join("\n", paths.Select(p => p + "\n" + (File.Exists(p) ? File.ReadAllText(p) : "")))))).Replace("-", "").ToLowerInvariant();
        }

        internal static void AtomicWrite(string path, string json)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temporary, json, new System.Text.UTF8Encoding(false));
                if (File.Exists(path)) File.Replace(temporary, path, null);
                else File.Move(temporary, path);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }

        [Serializable] private sealed class Attempt { public int schemaVersion = 1; public string state, buildId, observedUtc, message; }
        internal static void WriteAttempt(string state, string buildId, string message) => AtomicWrite(Path.Combine(ReportDirectory, "status.json"),
            JsonUtility.ToJson(new Attempt { state = state, buildId = buildId, observedUtc = DateTime.UtcNow.ToString("O"), message = message }, true));

        /// <summary>Returns current Unity-aware freshness reasons without mutating the successful snapshot.</summary>
        public static string[] StaleReasons()
        {
            if (!File.Exists(LatestPath)) return new[] { "No successful inventory exists." };
            var s = Read();
            var reasons = new List<string>(s.staleAtCapture ?? Array.Empty<string>());
            string statusPath = Path.Combine(ReportDirectory, "status.json");
            if (File.Exists(statusPath))
            {
                var attempt = JsonUtility.FromJson<Attempt>(File.ReadAllText(statusPath));
                if (attempt.state != "Succeeded" || attempt.buildId != s.buildId) reasons.Add("Latest build attempt is unfinished, failed or differs: " + attempt.state);
            }
            if (s.platform != EditorUserBuildSettings.activeBuildTarget.ToString()) reasons.Add("Active platform differs from captured build.");
            var profile = BuildProfile.GetActiveBuildProfile();
            if (s.profilePath != (profile == null ? "" : AssetDatabase.GetAssetPath(profile))) reasons.Add("Active profile differs from captured context.");
            if (s.settingsFingerprint != SettingsFingerprint()) reasons.Add("Project/build settings changed.");
            if (!s.packedAssetsAvailable) reasons.Add("Packed asset coverage is missing.");
            foreach (var a in s.assets)
                if (a.path != "<internal>" && a.dependencyHash != AssetDatabase.GetAssetDependencyHash(a.path).ToString()) reasons.Add("Asset/dependency changed: " + a.path);
            foreach (var f in s.outputs)
                if (!File.Exists(f.path) || new FileInfo(f.path).Length != f.fileBytes || Stamp(f.path) != f.lastWriteUtc) reasons.Add("Output missing/changed: " + f.path);
            var latest = BuildReport.GetLatestReport();
            if (latest != null && (latest.summary.guid.ToString() != s.buildId || latest.summary.result != BuildResult.Succeeded)) reasons.Add("Unity's latest report differs or did not succeed.");
            return reasons.ToArray();
        }
    }

    [InitializeOnLoad]
    public sealed class BuildSizeInventoryCallback : IPreprocessBuildWithReport, IPostprocessBuildWithReport
    {
        private static BuildReport pending;
        private static double nextPoll;
        private static bool flushing;
        private static string TicketPath => Path.Combine(BuildSizeInventory.ReportDirectory, "pending-capture.json");
        static BuildSizeInventoryCallback()
        {
            EditorApplication.quitting += Flush;
            EditorApplication.delayCall += Flush;
            EditorApplication.update += Poll;
        }
        public int callbackOrder => int.MaxValue;
        public void OnPreprocessBuild(BuildReport report)
        {
            try
            {
                SaveTicket(report, false);
                BuildSizeInventory.WriteAttempt("Started", report.summary.guid.ToString(), "An unfinished or failed build must not replace the last successful inventory.");
            }
            catch (Exception ex) { Debug.LogWarning("WebGL Optimizer inventory status: " + ex.Message); }
        }
        public void OnPostprocessBuild(BuildReport report)
        {
            // The final BuildResult and compressed outputs are available after the build call completes.
            pending = report;
            try { SaveTicket(report, true); }
            catch (Exception ex) { Debug.LogWarning("WebGL Optimizer pending capture: " + ex.Message); }
            EditorApplication.delayCall += Flush;
        }

        private static void SaveTicket(BuildReport report, bool postprocessed)
        {
            BuildSizeInventory.AtomicWrite(TicketPath, JsonUtility.ToJson(new CaptureRecoveryTicket
            {
                buildId = report.summary.guid.ToString(), startedUtc = report.summary.buildStartedAt.ToUniversalTime().ToString("O"),
                outputPath = Path.GetFullPath(report.summary.outputPath), postprocessed = postprocessed
            }, true));
        }

        private static void Poll()
        {
            if (EditorApplication.timeSinceStartup < nextPoll) return;
            nextPoll = EditorApplication.timeSinceStartup + 1;
            Flush();
        }

        internal static bool Complete(BuildReport report)
        {
            if (!File.Exists(TicketPath)) return false;
            var ticket = JsonUtility.FromJson<CaptureRecoveryTicket>(File.ReadAllText(TicketPath));
            if (ticket != null && ticket.Matches(report.summary.guid.ToString(), report.summary.buildStartedAt.ToUniversalTime().ToString("O"), report.summary.outputPath))
            {
                File.Delete(TicketPath);
                pending = null;
                return true;
            }
            return false;
        }

        private static void Flush()
        {
            if (flushing || BuildPipeline.isBuildingPlayer || EditorApplication.isCompiling || EditorApplication.isUpdating || !File.Exists(TicketPath)) return;
            flushing = true;
            BuildReport report = null;
            try
            {
                var ticket = JsonUtility.FromJson<CaptureRecoveryTicket>(File.ReadAllText(TicketPath));
                if (ticket == null || ticket.schemaVersion != 1) throw new InvalidDataException("Invalid pending capture ticket.");
                report = pending == null ? BuildReport.GetLatestReport() : pending;
                var action = ticket.Decide(false, report != null, report == null ? "" : report.summary.guid.ToString(),
                    report == null ? "" : report.summary.buildStartedAt.ToUniversalTime().ToString("O"),
                    report == null ? "" : report.summary.outputPath, report == null ? "" : report.summary.result.ToString());
                if (action == CaptureRecoveryAction.Wait) return;
                if (action != CaptureRecoveryAction.Capture)
                    throw new InvalidOperationException("Pending capture cannot use latest Unity report: " + action + ". Last successful inventory preserved; explicitly export a successful matching build report.");
                BuildSizeInventory.Capture(report);
            }
            catch (Exception ex)
            {
                Debug.LogWarning("WebGL Optimizer inventory preserved: " + ex.Message);
                try
                {
                    BuildSizeInventory.WriteAttempt("CaptureFailed", report == null ? "" : report.summary.guid.ToString(), ex.Message);
                    // Failure is durable in status.json. Do not retry and warn every update.
                    File.Delete(TicketPath);
                    pending = null;
                }
                catch (Exception statusError) { Debug.LogWarning(statusError.Message); }
            }
            finally { flushing = false; }
        }
    }
}
