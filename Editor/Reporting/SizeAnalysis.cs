using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace CrazyGames.Reporting
{
    /// <summary>
    /// Category rollup, build diff and size budget checks for inventories. Mirrors Tools~/build_sizes.py.
    /// Uses no Unity APIs so it can be checked outside the Editor. -1 means unknown and is never treated as zero.
    /// </summary>
    public static class SizeAnalysis
    {
        public static readonly string[] Categories =
        {
            "code", "data", "textures", "audio", "meshes", "fonts", "shaders", "animations", "otherAssets",
            "streamingAssets", "templateLoader", "other"
        };

        /// <summary>LOL's 30 MiB limit, measured on downloaded (compressed) bytes.</summary>
        public const long DefaultMaxDownloadBytes = 31457280;
        public const double DefaultWarnAtFraction = 0.9;
        public const int DefaultDiffLimit = 20;

        // Categories whose bytes come from packed objects, so they are unknown without packed coverage.
        private static readonly HashSet<string> PackedCategories = new HashSet<string>(StringComparer.Ordinal)
            { "code", "textures", "audio", "meshes", "fonts", "shaders", "animations", "otherAssets" };

        public static string CategoryForType(string type)
        {
            if (string.IsNullOrEmpty(type)) return "otherAssets";
            switch (type.Substring(type.LastIndexOf('.') + 1))
            {
                case "Texture": case "Texture2D": case "Texture3D": case "Texture2DArray": case "Cubemap": case "CubemapArray":
                case "RenderTexture": case "CustomRenderTexture": case "Sprite": case "SpriteAtlas": case "LightmapParameters":
                    return "textures";
                case "AudioClip": case "AudioMixerController": case "AudioMixerGroupController": case "AudioMixerSnapshotController":
                    return "audio";
                case "Mesh":
                    return "meshes";
                case "Font": case "TMP_FontAsset": case "FontAsset":
                    return "fonts";
                case "Shader": case "ComputeShader": case "ShaderVariantCollection": case "RayTracingShader":
                    return "shaders";
                case "AnimationClip": case "AnimatorController": case "AnimatorOverrideController": case "RuntimeAnimatorController":
                case "Avatar": case "AvatarMask":
                    return "animations";
                case "MonoScript":
                    return "code";
                default:
                    return "otherAssets";
            }
        }

        /// <summary>Classifies a delivered file. download is core, streaming, template or none.</summary>
        public static string CategoryForOutput(string path, string outputRoot, bool web, out string download)
        {
            download = "none";
            string relative = web ? Relative(path, outputRoot) : null;
            if (relative == null) return "other";
            string lower = relative.ToLowerInvariant();
            if (lower.StartsWith("streamingassets/", StringComparison.Ordinal))
            {
                download = "streaming";
                return "streamingAssets";
            }
            string name = StripCompression(lower.Substring(lower.LastIndexOf('/') + 1));
            if (name.EndsWith(".wasm", StringComparison.Ordinal) || name.EndsWith(".framework.js", StringComparison.Ordinal))
            {
                download = "core";
                return "code";
            }
            if (name.EndsWith(".data", StringComparison.Ordinal))
            {
                download = "core";
                return "data";
            }
            if (name.EndsWith(".loader.js", StringComparison.Ordinal))
            {
                download = "core";
                return "templateLoader";
            }
            if (name.EndsWith(".symbols.json", StringComparison.Ordinal))
                return "code";
            download = "template";
            return "templateLoader";
        }

        private static string StripCompression(string name)
        {
            foreach (var suffix in new[] { ".br", ".gz", ".unityweb" })
                if (name.EndsWith(suffix, StringComparison.Ordinal))
                    return name.Substring(0, name.Length - suffix.Length);
            return name;
        }

        /// <summary>Path relative to root with forward slashes, or null when outside root.</summary>
        public static string Relative(string path, string root)
        {
            if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(root)) return null;
            string p = path.Replace('\\', '/');
            string r = root.Replace('\\', '/').TrimEnd('/') + "/";
            return p.StartsWith(r, StringComparison.OrdinalIgnoreCase) ? p.Substring(r.Length) : null;
        }

        /// <summary>Assigns row categories and computes the category rollup and download total. Works for schema 1 rows too.</summary>
        public static void Rollup(SizeInventory s)
        {
            bool web = s.platform == "WebGL";
            foreach (var packed in s.packedAssets)
                if (string.IsNullOrEmpty(packed.category)) packed.category = CategoryForType(packed.type);
            foreach (var output in s.outputs)
            {
                if (string.IsNullOrEmpty(output.category) || string.IsNullOrEmpty(output.download))
                {
                    output.category = CategoryForOutput(output.path, s.outputPath, web, out var download);
                    output.download = download;
                }
                if (output.uncompressedBytes < 0 && output.fileBytes >= 0 && (output.compression ?? "none-or-unknown") == "none-or-unknown")
                    output.uncompressedBytes = output.fileBytes;
            }
            var packedByPath = s.packedAssets.GroupBy(p => p.path, StringComparer.Ordinal).ToDictionary(g => g.Key,
                g => g.GroupBy(p => p.category).OrderByDescending(c => c.Sum(p => p.packedBytes)).ThenBy(c => c.Key, StringComparer.Ordinal).First().Key,
                StringComparer.Ordinal);
            foreach (var asset in s.assets)
            {
                if (!string.IsNullOrEmpty(asset.category)) continue;
                if (asset.inclusion == "streaming-candidate") asset.category = "streamingAssets";
                else if (packedByPath.TryGetValue(asset.path ?? "", out var category)) asset.category = category;
                else asset.category = CategoryForType(asset.type);
            }

            s.categories = new List<CategorySize>();
            foreach (var name in Categories)
            {
                var packed = s.packedAssets.Where(p => p.category == name).ToList();
                var outputs = s.outputs.Where(o => o.category == name).ToList();
                var fetched = outputs.Where(o => o.download != "none").ToList();
                var row = new CategorySize
                {
                    category = name, packedObjects = packed.Count, outputFiles = outputs.Count,
                    packedBytes = s.packedAssetsAvailable ? packed.Sum(p => p.packedBytes) : -1,
                    outputFileBytes = SumKnown(outputs.Select(o => o.fileBytes)),
                    downloadBytes = fetched.Count == 0 ? -1 : SumKnown(fetched.Select(o => o.fileBytes))
                };
                long outputUncompressed = SumKnown(outputs.Select(o => o.uncompressedBytes));
                long packedPart = PackedCategories.Contains(name) ? row.packedBytes : 0;
                row.uncompressedBytes = packedPart < 0 || outputUncompressed < 0 ? -1 : packedPart + outputUncompressed;
                s.categories.Add(row);
            }
            var core = s.outputs.Where(o => o.download == "core").ToList();
            var downloaded = s.outputs.Where(o => o.download == "core" || o.download == "streaming");
            s.downloadBytes = core.Count == 0 ? -1 : SumKnown(downloaded.Select(o => o.fileBytes));
            s.downloadCompressed = core.Count > 0 && core.All(o => (o.compression ?? "none-or-unknown") != "none-or-unknown");
        }

        private static long SumKnown(IEnumerable<long> values)
        {
            long total = 0;
            foreach (var value in values)
            {
                if (value < 0) return -1;
                total = checked(total + value);
            }
            return total;
        }

        private static void EnsureRollup(SizeInventory s)
        {
            if (s.categories == null || s.categories.Count == 0) Rollup(s);
        }

        public static Dictionary<string, object> Summary(SizeInventory s)
        {
            EnsureRollup(s);
            return new Dictionary<string, object>
            {
                ["buildId"] = s.buildId, ["platform"] = s.platform, ["profilePath"] = s.profilePath ?? "",
                ["outputPath"] = s.outputPath, ["downloadBytes"] = s.downloadBytes, ["downloadCompressed"] = s.downloadCompressed,
                ["packedAssetsAvailable"] = s.packedAssetsAvailable,
                ["categories"] = s.categories.Select(c => (object)new Dictionary<string, object>
                {
                    ["category"] = c.category, ["packedObjects"] = c.packedObjects, ["packedBytes"] = c.packedBytes,
                    ["outputFiles"] = c.outputFiles, ["outputFileBytes"] = c.outputFileBytes,
                    ["uncompressedBytes"] = c.uncompressedBytes, ["downloadBytes"] = c.downloadBytes
                }).ToList()
            };
        }

        /// <summary>Throws InvalidDataException when the builds cannot be compared (platform or profile differ).</summary>
        public static void RequireComparable(SizeInventory before, SizeInventory after)
        {
            if (before.platform != after.platform)
                throw new InvalidDataException("Cannot compare builds for different platforms");
            if ((before.profilePath ?? "") != (after.profilePath ?? ""))
                throw new InvalidDataException("Cannot compare builds for different profiles");
        }

        public static bool Comparable(SizeInventory before, SizeInventory after) =>
            before.platform == after.platform && (before.profilePath ?? "") == (after.profilePath ?? "");

        private static object Delta(long before, long after) => before >= 0 && after >= 0 ? (object)(after - before) : null;

        public static Dictionary<string, object> Diff(SizeInventory before, SizeInventory after, int limit = DefaultDiffLimit)
        {
            RequireComparable(before, after);
            if (limit < 0) throw new ArgumentOutOfRangeException(nameof(limit), "limit must be nonnegative");
            EnsureRollup(before);
            EnsureRollup(after);
            var categories = new List<object>();
            foreach (var name in Categories)
            {
                var b = before.categories.First(c => c.category == name);
                var a = after.categories.First(c => c.category == name);
                categories.Add(new Dictionary<string, object>
                {
                    ["category"] = name,
                    ["beforeUncompressedBytes"] = b.uncompressedBytes, ["afterUncompressedBytes"] = a.uncompressedBytes,
                    ["uncompressedDeltaBytes"] = Delta(b.uncompressedBytes, a.uncompressedBytes),
                    ["beforeDownloadBytes"] = b.downloadBytes, ["afterDownloadBytes"] = a.downloadBytes,
                    ["downloadDeltaBytes"] = Delta(b.downloadBytes, a.downloadBytes)
                });
            }
            var result = new Dictionary<string, object>
            {
                ["baselineBuildId"] = before.buildId, ["buildId"] = after.buildId,
                ["beforeDownloadBytes"] = before.downloadBytes, ["afterDownloadBytes"] = after.downloadBytes,
                ["downloadDeltaBytes"] = Delta(before.downloadBytes, after.downloadBytes),
                ["categories"] = categories, ["growers"] = null, ["shrinkers"] = null, ["assetDeltaError"] = null
            };
            if (!before.packedAssetsAvailable || !after.packedAssetsAvailable)
            {
                result["assetDeltaError"] = "Cannot compare packed bytes with missing packed asset coverage";
                return result;
            }
            var left = Keyed(before);
            var right = Keyed(after);
            var rows = new List<Dictionary<string, object>>();
            foreach (var path in left.Keys.Union(right.Keys).OrderBy(p => p, StringComparer.Ordinal))
            {
                bool inBefore = left.TryGetValue(path, out var b);
                bool inAfter = right.TryGetValue(path, out var a);
                long beforeBytes = inBefore ? b.packedBytes : 0, afterBytes = inAfter ? a.packedBytes : 0;
                if (beforeBytes < 0 || afterBytes < 0 || beforeBytes == afterBytes) continue;
                rows.Add(new Dictionary<string, object>
                {
                    ["path"] = path, ["category"] = (inAfter ? a : b).category ?? CategoryForType((inAfter ? a : b).type),
                    ["beforeBytes"] = beforeBytes, ["afterBytes"] = afterBytes, ["deltaBytes"] = afterBytes - beforeBytes,
                    ["change"] = !inBefore ? "added" : !inAfter ? "removed" : "changed"
                });
            }
            result["growers"] = rows.Where(r => (long)r["deltaBytes"] > 0).OrderByDescending(r => (long)r["deltaBytes"])
                .ThenBy(r => (string)r["path"], StringComparer.Ordinal).Take(limit).Cast<object>().ToList();
            result["shrinkers"] = rows.Where(r => (long)r["deltaBytes"] < 0).OrderBy(r => (long)r["deltaBytes"])
                .ThenBy(r => (string)r["path"], StringComparer.Ordinal).Take(limit).Cast<object>().ToList();
            return result;
        }

        private static Dictionary<string, AssetSize> Keyed(SizeInventory s)
        {
            var result = new Dictionary<string, AssetSize>(StringComparer.Ordinal);
            foreach (var asset in s.assets)
            {
                if (result.ContainsKey(asset.path)) throw new InvalidDataException("Duplicate inventory path: " + asset.path);
                result[asset.path] = asset;
            }
            return result;
        }

        public sealed class BudgetSettings
        {
            public long? maxDownloadBytes = DefaultMaxDownloadBytes;
            public double warnAtFraction = DefaultWarnAtFraction;
            public long? maxGrowthBytes;
            public bool failOnWarning;
            public string source = "default";
            public string profileKey = "default";
        }

        /// <summary>Resolves budget settings: built-in defaults, then profiles["*"], then profiles[profilePath].</summary>
        public static BudgetSettings LoadBudget(string json, string source, string profilePath)
        {
            var settings = new BudgetSettings();
            if (json == null) return settings;
            settings.source = source;
            if (!(Json.Parse(json) is Dictionary<string, object> root) || !(root.TryGetValue("profiles", out var value) && value is Dictionary<string, object> profiles))
                throw new InvalidDataException("Budget file must be a JSON object with a \"profiles\" object");
            if (profiles.TryGetValue("*", out var wildcard))
            {
                Apply(settings, wildcard, "*");
                settings.profileKey = "*";
            }
            if (!string.IsNullOrEmpty(profilePath) && profiles.TryGetValue(profilePath, out var exact))
            {
                Apply(settings, exact, profilePath);
                settings.profileKey = profilePath;
            }
            return settings;
        }

        private static void Apply(BudgetSettings settings, object entry, string key)
        {
            if (!(entry is Dictionary<string, object> values))
                throw new InvalidDataException("Budget profile " + key + " must be an object");
            foreach (var pair in values)
            {
                switch (pair.Key)
                {
                    case "maxDownloadBytes": settings.maxDownloadBytes = Bytes(pair.Value, key, pair.Key); break;
                    case "maxGrowthBytes": settings.maxGrowthBytes = Bytes(pair.Value, key, pair.Key); break;
                    case "warnAtFraction":
                        if (!(pair.Value is long || pair.Value is double)) throw new InvalidDataException($"Budget {key}.warnAtFraction must be a number");
                        double fraction = Convert.ToDouble(pair.Value, CultureInfo.InvariantCulture);
                        if (fraction <= 0 || fraction > 1) throw new InvalidDataException($"Budget {key}.warnAtFraction must be greater than 0 and at most 1");
                        settings.warnAtFraction = fraction;
                        break;
                    case "failOnWarning":
                        if (!(pair.Value is bool flag)) throw new InvalidDataException($"Budget {key}.failOnWarning must be true or false");
                        settings.failOnWarning = flag;
                        break;
                    default: throw new InvalidDataException($"Unknown budget key {key}.{pair.Key}");
                }
            }
        }

        private static long? Bytes(object value, string key, string name)
        {
            if (value == null) return null;
            if (value is long bytes && bytes >= 0) return bytes;
            throw new InvalidDataException($"Budget {key}.{name} must be a nonnegative integer or null");
        }

        /// <summary>diff may be null when there is no comparable baseline; growth checks are then skipped.</summary>
        public static Dictionary<string, object> Budget(SizeInventory after, Dictionary<string, object> diff, BudgetSettings settings)
        {
            EnsureRollup(after);
            var checks = new List<object>();
            bool web = after.platform == "WebGL";
            if (settings.maxDownloadBytes.HasValue)
            {
                if (!web)
                    checks.Add(Skipped("maxDownloadBytes", settings.maxDownloadBytes.Value, settings.warnAtFraction, "Download size is measured for WebGL builds only."));
                else
                    checks.Add(Check("maxDownloadBytes", after.downloadBytes >= 0 ? (long?)after.downloadBytes : null,
                        settings.maxDownloadBytes.Value, settings.warnAtFraction, "Download size"));
            }
            if (settings.maxGrowthBytes.HasValue)
            {
                if (!web)
                    checks.Add(Skipped("maxGrowthBytes", settings.maxGrowthBytes.Value, settings.warnAtFraction, "Download size is measured for WebGL builds only."));
                else if (diff == null)
                    checks.Add(Skipped("maxGrowthBytes", settings.maxGrowthBytes.Value, settings.warnAtFraction, "No comparable baseline build."));
                else
                    checks.Add(Check("maxGrowthBytes", diff["downloadDeltaBytes"] as long?, settings.maxGrowthBytes.Value,
                        settings.warnAtFraction, "Download growth"));
            }
            var statuses = checks.Cast<Dictionary<string, object>>().Select(c => (string)c["status"]).ToList();
            string status = statuses.Contains("fail") ? "fail" : statuses.Contains("warn") ? "warn" : "pass";
            return new Dictionary<string, object>
            {
                ["source"] = settings.source, ["profileKey"] = settings.profileKey, ["profilePath"] = after.profilePath ?? "",
                ["maxDownloadBytes"] = settings.maxDownloadBytes, ["warnAtFraction"] = settings.warnAtFraction,
                ["maxGrowthBytes"] = settings.maxGrowthBytes, ["failOnWarning"] = settings.failOnWarning,
                ["status"] = status, ["checks"] = checks
            };
        }

        private static Dictionary<string, object> Skipped(string name, long limit, double fraction, string message) => new Dictionary<string, object>
        {
            ["name"] = name, ["status"] = "skipped", ["measured"] = null, ["limit"] = limit, ["warnAt"] = WarnAt(limit, fraction), ["message"] = message
        };

        private static long WarnAt(long limit, double fraction) => (long)Math.Floor(limit * fraction);

        private static Dictionary<string, object> Check(string name, long? measured, long limit, double fraction, string label)
        {
            long warnAt = WarnAt(limit, fraction);
            string status, message;
            if (measured == null)
            {
                status = "fail";
                message = label + " could not be measured.";
            }
            else if (measured.Value > limit)
            {
                status = "fail";
                message = $"{label} {MiB(measured.Value)} exceeds the limit of {MiB(limit)}.";
            }
            else if (measured.Value >= warnAt)
            {
                status = "warn";
                message = $"{label} {MiB(measured.Value)} is within the limit of {MiB(limit)} but at or above the warning level of {MiB(warnAt)}.";
            }
            else
            {
                status = "pass";
                message = $"{label} {MiB(measured.Value)} is within the limit of {MiB(limit)}.";
            }
            return new Dictionary<string, object>
            {
                ["name"] = name, ["status"] = status, ["measured"] = measured, ["limit"] = limit, ["warnAt"] = warnAt, ["message"] = message
            };
        }

        private static string MiB(long bytes) => (bytes / 1048576.0).ToString("0.00", CultureInfo.InvariantCulture) + " MiB";

        /// <summary>0 pass, 1 budget failure, 3 warning with failOnWarning.</summary>
        public static int ExitCode(Dictionary<string, object> budget)
        {
            string status = (string)budget["status"];
            if (status == "fail") return 1;
            if (status == "warn" && (bool)budget["failOnWarning"]) return 3;
            return 0;
        }
    }

    /// <summary>Minimal JSON reader/writer: dictionaries, lists, strings, longs, doubles, booleans and null.</summary>
    public static class Json
    {
        public static object Parse(string text)
        {
            int index = 0;
            var value = ReadValue(text, ref index);
            SkipSpace(text, ref index);
            if (index != text.Length) throw Error(text, index, "unexpected trailing text");
            return value;
        }

        private static InvalidDataException Error(string text, int index, string message) =>
            new InvalidDataException($"Invalid JSON at character {index}: {message}");

        private static void SkipSpace(string text, ref int index)
        {
            while (index < text.Length && char.IsWhiteSpace(text[index])) index++;
        }

        private static object ReadValue(string text, ref int index)
        {
            SkipSpace(text, ref index);
            if (index >= text.Length) throw Error(text, index, "unexpected end");
            char c = text[index];
            if (c == '{')
            {
                index++;
                var result = new Dictionary<string, object>(StringComparer.Ordinal);
                SkipSpace(text, ref index);
                if (index < text.Length && text[index] == '}') { index++; return result; }
                while (true)
                {
                    SkipSpace(text, ref index);
                    if (index >= text.Length || text[index] != '"') throw Error(text, index, "expected a property name");
                    string key = ReadString(text, ref index);
                    SkipSpace(text, ref index);
                    if (index >= text.Length || text[index] != ':') throw Error(text, index, "expected ':'");
                    index++;
                    result[key] = ReadValue(text, ref index);
                    SkipSpace(text, ref index);
                    if (index < text.Length && text[index] == ',') { index++; continue; }
                    if (index < text.Length && text[index] == '}') { index++; return result; }
                    throw Error(text, index, "expected ',' or '}'");
                }
            }
            if (c == '[')
            {
                index++;
                var result = new List<object>();
                SkipSpace(text, ref index);
                if (index < text.Length && text[index] == ']') { index++; return result; }
                while (true)
                {
                    result.Add(ReadValue(text, ref index));
                    SkipSpace(text, ref index);
                    if (index < text.Length && text[index] == ',') { index++; continue; }
                    if (index < text.Length && text[index] == ']') { index++; return result; }
                    throw Error(text, index, "expected ',' or ']'");
                }
            }
            if (c == '"') return ReadString(text, ref index);
            foreach (var literal in new[] { ("true", (object)true), ("false", (object)false), ("null", (object)null) })
                if (string.CompareOrdinal(text, index, literal.Item1, 0, literal.Item1.Length) == 0)
                {
                    index += literal.Item1.Length;
                    return literal.Item2;
                }
            int start = index;
            while (index < text.Length && "+-0123456789.eE".IndexOf(text[index]) >= 0) index++;
            string number = text.Substring(start, index - start);
            if (number.Length == 0) throw Error(text, start, "unexpected character");
            if (long.TryParse(number, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var integer)) return integer;
            if (double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out var real)) return real;
            throw Error(text, start, "invalid number");
        }

        private static string ReadString(string text, ref int index)
        {
            var builder = new StringBuilder();
            index++;
            while (index < text.Length)
            {
                char c = text[index++];
                if (c == '"') return builder.ToString();
                if (c != '\\') { builder.Append(c); continue; }
                if (index >= text.Length) break;
                char escape = text[index++];
                switch (escape)
                {
                    case '"': case '\\': case '/': builder.Append(escape); break;
                    case 'b': builder.Append('\b'); break;
                    case 'f': builder.Append('\f'); break;
                    case 'n': builder.Append('\n'); break;
                    case 'r': builder.Append('\r'); break;
                    case 't': builder.Append('\t'); break;
                    case 'u':
                        if (index + 4 > text.Length) throw Error(text, index, "invalid unicode escape");
                        builder.Append((char)int.Parse(text.Substring(index, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                        index += 4;
                        break;
                    default: throw Error(text, index, "invalid escape");
                }
            }
            throw Error(text, index, "unterminated string");
        }

        public static string Write(object value)
        {
            var builder = new StringBuilder();
            WriteValue(builder, value, 0);
            builder.Append('\n');
            return builder.ToString();
        }

        private static void WriteValue(StringBuilder b, object value, int depth)
        {
            switch (value)
            {
                case null: b.Append("null"); return;
                case string s: WriteString(b, s); return;
                case bool flag: b.Append(flag ? "true" : "false"); return;
                case int _: case long _: case short _: case byte _: case uint _:
                    b.Append(Convert.ToInt64(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture)); return;
                case double _: case float _:
                    double d = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                    b.Append(double.IsNaN(d) || double.IsInfinity(d) ? "null" : d.ToString("R", CultureInfo.InvariantCulture)); return;
                case IDictionary<string, object> map:
                    if (map.Count == 0) { b.Append("{}"); return; }
                    b.Append("{\n");
                    int i = 0;
                    foreach (var pair in map)
                    {
                        Indent(b, depth + 1);
                        WriteString(b, pair.Key);
                        b.Append(": ");
                        WriteValue(b, pair.Value, depth + 1);
                        b.Append(++i < map.Count ? ",\n" : "\n");
                    }
                    Indent(b, depth);
                    b.Append('}');
                    return;
                case IEnumerable list:
                    var items = list.Cast<object>().ToList();
                    if (items.Count == 0) { b.Append("[]"); return; }
                    b.Append("[\n");
                    for (int j = 0; j < items.Count; j++)
                    {
                        Indent(b, depth + 1);
                        WriteValue(b, items[j], depth + 1);
                        b.Append(j + 1 < items.Count ? ",\n" : "\n");
                    }
                    Indent(b, depth);
                    b.Append(']');
                    return;
                default: WriteString(b, Convert.ToString(value, CultureInfo.InvariantCulture)); return;
            }
        }

        private static void Indent(StringBuilder b, int depth) => b.Append(' ', depth * 2);

        private static void WriteString(StringBuilder b, string s)
        {
            b.Append('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': b.Append("\\\""); break;
                    case '\\': b.Append("\\\\"); break;
                    case '\n': b.Append("\\n"); break;
                    case '\r': b.Append("\\r"); break;
                    case '\t': b.Append("\\t"); break;
                    default:
                        if (c < 0x20) b.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else b.Append(c);
                        break;
                }
            }
            b.Append('"');
        }
    }
}
