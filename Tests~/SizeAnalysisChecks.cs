using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CrazyGames.Reporting;

// Mirrors SizeRollupDiffBudget in test_build_sizes.py with the same fixture numbers.
internal static class SizeAnalysisChecks
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private static void Throws<T>(Action action, string message) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new Exception("Expected " + typeof(T).Name + ": " + message);
    }

    private static SizeInventory Report(string id, long data = 20000, long wasm = 10000, long texture = 4000, string root = "C:/out/game")
    {
        var s = new SizeInventory
        {
            schemaVersion = 1, buildId = id, platform = "WebGL", profilePath = "Assets/Profiles/LOL.asset", packedAssetsAvailable = true, outputPath = root,
            buildEndedUtc = "2026-12-11T10:00:00.0000000Z"
        };
        void Packed(string path, string type, long bytes) => s.packedAssets.Add(new PackedSize { path = path, type = type, packedBytes = bytes });
        Packed("Assets/bg.png", "UnityEngine.Texture2D", texture);
        Packed("Assets/bg.png", "UnityEngine.Sprite", 100);
        Packed("Assets/music.ogg", "UnityEngine.AudioClip", 3000);
        Packed("Assets/Hero.fbx", "UnityEngine.Mesh", 700);
        Packed("Assets/Hero.fbx", "UnityEngine.AnimationClip", 50);
        Packed("Assets/Font.ttf", "UnityEngine.Font", 60);
        Packed("<internal>", "UnityEngine.Shader", 80);
        Packed("Assets/Player.cs", "UnityEditor.MonoScript", 5);
        Packed("Assets/Level.asset", "UnityEngine.MonoBehaviour", 9);
        s.assets.Add(new AssetSize { path = "Assets/bg.png", type = "UnityEngine.Texture2D", packedBytes = texture + 100 });
        s.assets.Add(new AssetSize { path = "Assets/music.ogg", type = "UnityEngine.AudioClip", packedBytes = 3000 });
        s.assets.Add(new AssetSize { path = "Assets/Hero.fbx", type = "UnityEngine.GameObject", packedBytes = 750 });
        s.assets.Add(new AssetSize { path = "Assets/Resources/unused.png", type = "UnityEngine.Texture2D", packedBytes = -1, inclusion = "resources-candidate" });
        void Output(string path, long bytes, string compression) => s.outputs.Add(new OutputSize { path = root + path, fileBytes = bytes, compression = compression });
        Output("/Build/game.data.br", data, "brotli");
        Output("/Build/game.wasm.br", wasm, "brotli");
        Output("/Build/game.framework.js.br", 500, "brotli");
        Output("/Build/game.loader.js", 40, "none-or-unknown");
        Output("/Build/game.symbols.json.br", 900, "brotli");
        Output("/StreamingAssets/intro.mp4", 1000, "none-or-unknown");
        Output("/index.html", 30, "none-or-unknown");
        Output("/TemplateData/style.css", 20, "none-or-unknown");
        return s;
    }

    private static CategorySize Category(SizeInventory s, string name) => s.categories.First(c => c.category == name);

    private static string[] Codes(AssetSize asset) => SizeAnalysis.UnoptimizedIssues(asset).Select(i => i.code).ToArray();

    private static AssetSize Texture(int w, int h, string compression = "Compressed", string npot = "None", string type = "Default",
        int maxSize = 2048, bool crunchEligible = false, int importedW = 0, int importedH = 0, string actual = "Unknown") =>
        new AssetSize
        {
            path = "Assets/t.png", texture = new TextureSizeSettings
            {
                sourceWidth = w, sourceHeight = h, compression = compression, npotScale = npot, textureType = type, maxSize = maxSize,
                crunchEligible = crunchEligible, importedWidth = importedW, importedHeight = importedH, actualFormat = actual, spriteMode = "None"
            }
        };

    private static void UnoptimizedChecks()
    {
        Check(Codes(Texture(1024, 1024)).Length == 0, "compressed POT texture is optimized");
        Check(Codes(Texture(1024, 1024, crunchEligible: true)).SequenceEqual(new[] { "texture-no-crunch" }), "crunch eligible");
        Check(Codes(Texture(512, 512, "Uncompressed")).SequenceEqual(new[] { "texture-uncompressed" }), "uncompressed setting");
        Check(Codes(Texture(512, 512, importedW: 512, importedH: 512, actual: "RGBA32")).SequenceEqual(new[] { "texture-uncompressed" }), "uncompressed actual format");
        // NPOT sprite: Unity does not scale it, so a side that is not a multiple of 4 blocks DXT/ETC compression.
        Check(Codes(Texture(1001, 600, type: "Sprite")).SequenceEqual(new[] { "texture-npot-uncompressed" }), "npot not multiple of 4");
        Check(Codes(Texture(1000, 600, type: "Sprite")).Length == 0, "npot multiple of 4 is fine");
        Check(Codes(Texture(1001, 600, type: "Sprite", importedW: 1001, importedH: 600, actual: "DXT5")).Length == 0, "imported compressed wins");
        Check(Codes(Texture(1001, 600, "Uncompressed", type: "Sprite")).SequenceEqual(new[] { "texture-uncompressed" }), "no double flag for uncompressed setting");
        // ToLarger scales 1025 up to 2048 (about 4x the pixels); ToNearest scales 1500 down to 1024.
        var upscaled = SizeAnalysis.UnoptimizedIssues(Texture(1025, 1025, npot: "ToLarger"));
        Check(upscaled.Select(i => i.code).SequenceEqual(new[] { "texture-npot-upscaled" }) && upscaled[0].reason.Contains("2048x2048"), "npot upscaled");
        Check(Codes(Texture(1500, 1500, npot: "ToNearest")).Length == 0, "nearest scales down");
        Check(Codes(Texture(1025, 1025, npot: "ToLarger", type: "Sprite")).SequenceEqual(new[] { "texture-npot-uncompressed" }), "sprites are not npot-scaled");
        Check(Codes(Texture(1025, 1025, npot: "ToLarger", maxSize: 1024)).Length == 0, "max size clamps the upscale");
        Check(Codes(Texture(4096, 4096, maxSize: 4096)).SequenceEqual(new[] { "texture-dimensions" }), "estimated over 2048");
        Check(Codes(Texture(4096, 4096, maxSize: 2048)).Length == 0, "max size 2048 clamps");
        Check(SizeAnalysis.EffectiveTextureSize(Texture(3000, 1500, maxSize: 1024).texture, out bool estimated, out _) == (1024, 512) && estimated, "aspect kept under max size");

        AssetSize Audio(string compression, float quality) => new AssetSize { path = "Assets/a.ogg", audio = new AudioSizeSettings { compression = compression, quality = quality } };
        Check(Codes(Audio("PCM", 1f)).SequenceEqual(new[] { "audio-pcm" }), "pcm");
        Check(Codes(Audio("Vorbis", 1f)).SequenceEqual(new[] { "audio-quality-high" }), "vorbis 100%");
        Check(Codes(Audio("Vorbis", 0.7f)).Length == 0, "vorbis 70% is fine");
        Check(Codes(new AssetSize { path = "Assets/m.fbx", model = new ModelSizeSettings { meshCompression = "Off" } }).SequenceEqual(new[] { "model-compression-off" }), "mesh compression off");
        Check(Codes(new AssetSize { path = "Assets/m.fbx", model = new ModelSizeSettings { meshCompression = "Low" } }).Length == 0, "mesh compression low");
        var flagged = new AssetSize { path = "Assets/t.png", texture = Texture(1001, 600, type: "Sprite", crunchEligible: true).texture };
        SizeAnalysis.MarkUnoptimized(flagged, SizeAnalysis.UnoptimizedIssues(flagged));
        Check(flagged.unoptimized && flagged.unoptimizedCodes.SequenceEqual(new[] { "texture-no-crunch", "texture-npot-uncompressed" }), "asset flag");

        // Mirrors unoptimized_report() in test_build_sizes.py.
        var s = new SizeInventory { schemaVersion = 2, platform = "WebGL", packedAssetsAvailable = true, outputPath = "C:/out" };
        s.assets.Add(new AssetSize { path = "Assets/bg.png", type = "UnityEngine.Texture2D", category = "textures", packedBytes = 4000, sourceBytes = 900 });
        s.assets.Add(new AssetSize { path = "Assets/icon.png", type = "UnityEngine.Texture2D", category = "textures", packedBytes = 600 });
        s.assets.Add(new AssetSize { path = "Assets/music.ogg", type = "UnityEngine.AudioClip", category = "audio", packedBytes = 3000 });
        s.assets.Add(new AssetSize { path = "Assets/Resources/odd.png", type = "UnityEngine.Texture2D", packedBytes = -1, inclusion = "resources-candidate" });
        s.assets.Add(new AssetSize { path = "Assets/ok.png", type = "UnityEngine.Texture2D", category = "textures", packedBytes = 9000 });
        void Finding(string path, string code, string severity = "warning") =>
            s.findings.Add(new SizeFinding { path = path, code = code, severity = severity, reason = code + " reason", recommendation = code + " fix" });
        Finding("Assets/bg.png", "texture-no-crunch"); Finding("Assets/bg.png", "texture-npot-uncompressed"); Finding("Assets/bg.png", "texture-npot", "info");
        Finding("Assets/icon.png", "texture-uncompressed"); Finding("Assets/music.ogg", "audio-quality-high");
        Finding("Assets/Resources/odd.png", "texture-npot-upscaled"); Finding("Assets/ok.png", "texture-readable"); Finding("Assets/ok.png", "large-packed-asset");
        var rows = SizeAnalysis.Unoptimized(s);
        Check(rows.Select(r => (string)r["path"]).SequenceEqual(new[] { "Assets/bg.png", "Assets/music.ogg", "Assets/icon.png", "Assets/Resources/odd.png" }), "unoptimized order");
        Check((string)rows[3]["category"] == "textures", "category from type");
        Check(SizeAnalysis.Unoptimized(s, "texture-no-crunch").Count == 1 && SizeAnalysis.Unoptimized(s, null, "audio").Count == 1, "unoptimized filters");
        var summary = (Dictionary<string, object>)SizeAnalysis.Summary(s)["unoptimized"];
        Check((int)summary["assets"] == 4 && (long)summary["packedBytes"] == -1, "unoptimized summary");
    }

    public static void Main()
    {
        Check(SizeAnalysis.CategoryForType("TMPro.TMP_FontAsset") == "fonts", "TMP font category");
        Check(SizeAnalysis.CategoryForType(null) == "otherAssets", "null type category");
        Check(SizeAnalysis.CategoryForOutput("C:\\out\\game\\Build\\g.wasm.gz", "C:/out/game", true, out var d) == "code" && d == "core", "wasm");
        Check(SizeAnalysis.CategoryForOutput("C:/out/game/Build/g.symbols.json", "C:/out/game", true, out d) == "code" && d == "none", "symbols");
        Check(SizeAnalysis.CategoryForOutput("C:/elsewhere/a", "C:/out/game", true, out d) == "other" && d == "none", "outside root");

        var after = Report("after");
        SizeAnalysis.Rollup(after);
        Check(after.downloadBytes == 31540, "download bytes " + after.downloadBytes);
        Check(!after.downloadCompressed, "loader is uncompressed");
        Check(string.Join(",", after.categories.Select(c => c.category)) == string.Join(",", SizeAnalysis.Categories), "category order");
        Check(Category(after, "textures").uncompressedBytes == 4100 && Category(after, "textures").downloadBytes == -1, "textures");
        Check(Category(after, "code").downloadBytes == 10500 && Category(after, "code").uncompressedBytes == -1 && Category(after, "code").outputFiles == 3, "code");
        Check(Category(after, "templateLoader").downloadBytes == 90, "template");
        Check(Category(after, "streamingAssets").uncompressedBytes == 1000, "streaming");
        Check(after.assets.First(a => a.path == "Assets/Hero.fbx").category == "meshes", "asset category from largest packed part");
        var missing = Report("missing");
        missing.packedAssetsAvailable = false;
        SizeAnalysis.Rollup(missing);
        Check(Category(missing, "textures").uncompressedBytes == -1 && Category(missing, "textures").packedBytes == -1, "missing coverage stays unknown");

        var before = Report("before", 18000, 10000, 4000);
        var grown = Report("grown", 20000, 9000, 6000);
        grown.assets.Add(new AssetSize { path = "Assets/new.wav", type = "UnityEngine.AudioClip", packedBytes = 500 });
        grown.assets.RemoveAll(a => a.path == "Assets/Hero.fbx");
        var diff = SizeAnalysis.Diff(before, grown);
        Check((long)diff["downloadDeltaBytes"] == 1000, "download delta");
        var categories = ((List<object>)diff["categories"]).Cast<Dictionary<string, object>>().ToDictionary(c => (string)c["category"]);
        Check((long)categories["data"]["downloadDeltaBytes"] == 2000 && (long)categories["code"]["downloadDeltaBytes"] == -1000, "category download deltas");
        Check((long)categories["textures"]["uncompressedDeltaBytes"] == 2000 && categories["textures"]["downloadDeltaBytes"] == null, "texture deltas");
        var growers = ((List<object>)diff["growers"]).Cast<Dictionary<string, object>>().ToList();
        Check(string.Join(",", growers.Select(g => g["path"])) == "Assets/bg.png,Assets/new.wav", "growers");
        Check((string)growers[0]["category"] == "textures" && (string)growers[1]["change"] == "added", "grower details");
        var shrinkers = ((List<object>)diff["shrinkers"]).Cast<Dictionary<string, object>>().ToList();
        Check(shrinkers.Count == 1 && (long)shrinkers[0]["deltaBytes"] == -750 && (string)shrinkers[0]["change"] == "removed", "shrinkers");
        Check(((List<object>)SizeAnalysis.Diff(before, grown, 1)["growers"]).Count == 1, "limit");
        var android = Report("android");
        android.platform = "Android";
        Throws<InvalidDataException>(() => SizeAnalysis.Diff(before, android), "platform");
        var poki = Report("poki");
        poki.profilePath = "Assets/Profiles/Poki.asset";
        Throws<InvalidDataException>(() => SizeAnalysis.Diff(before, poki), "profile");
        var noCoverage = Report("nocoverage");
        noCoverage.packedAssetsAvailable = false;
        var partial = SizeAnalysis.Diff(before, noCoverage);
        Check(partial["growers"] == null && ((string)partial["assetDeltaError"]).Contains("coverage"), "missing coverage diff");

        var defaults = SizeAnalysis.LoadBudget(null, null, "Assets/Profiles/LOL.asset");
        Check(defaults.maxDownloadBytes == 31457280 && defaults.warnAtFraction == 0.9 && defaults.maxGrowthBytes == null && !defaults.failOnWarning, "defaults");
        const string file = "{\"profiles\":{\"*\":{\"maxDownloadBytes\":1000,\"maxGrowthBytes\":50},\"Assets/Profiles/LOL.asset\":{\"maxGrowthBytes\":null,\"failOnWarning\":true}}}";
        var settings = SizeAnalysis.LoadBudget(file, "budget.json", "Assets/Profiles/LOL.asset");
        Check(settings.maxDownloadBytes == 1000 && settings.maxGrowthBytes == null && settings.failOnWarning && settings.profileKey == "Assets/Profiles/LOL.asset", "profile overrides");
        Check(SizeAnalysis.LoadBudget(file, "budget.json", "Assets/Other.asset").profileKey == "*", "wildcard");
        foreach (var bad in new[] { "{}", "{\"profiles\":[]}", "{\"profiles\":{\"*\":{\"maxDownloadBytes\":-1}}}", "{\"profiles\":{\"*\":{\"maxDownloadBytes\":1.5}}}",
                     "{\"profiles\":{\"*\":{\"warnAtFraction\":0}}}", "{\"profiles\":{\"*\":{\"failOnWarning\":1}}}", "{\"profiles\":{\"*\":{\"maxDownloadByte\":5}}}", "{not json" })
            Throws<InvalidDataException>(() => SizeAnalysis.LoadBudget(bad, "budget.json", ""), bad);

        SizeAnalysis.BudgetSettings With(long? max, double fraction = 0.9, bool failOnWarning = false, long? growth = null) =>
            new SizeAnalysis.BudgetSettings { maxDownloadBytes = max, warnAtFraction = fraction, failOnWarning = failOnWarning, maxGrowthBytes = growth };
        string FirstStatus(Dictionary<string, object> budget) => (string)((Dictionary<string, object>)((List<object>)budget["checks"])[0])["status"];
        Check((string)SizeAnalysis.Budget(after, null, With(40000))["status"] == "pass", "pass");
        var warn = SizeAnalysis.Budget(after, null, With(35000));
        var warnCheck = (Dictionary<string, object>)((List<object>)warn["checks"])[0];
        Check((string)warnCheck["status"] == "warn" && (long)warnCheck["warnAt"] == 31500 && SizeAnalysis.ExitCode(warn) == 0, "warn");
        Check(SizeAnalysis.ExitCode(SizeAnalysis.Budget(after, null, With(35000, failOnWarning: true))) == 3, "fail on warning");
        var fail = SizeAnalysis.Budget(after, null, With(31539));
        Check((string)fail["status"] == "fail" && SizeAnalysis.ExitCode(fail) == 1, "fail");
        Check(FirstStatus(SizeAnalysis.Budget(after, null, With(31540, 1.0))) == "warn", "equal is within the limit");
        Check(FirstStatus(SizeAnalysis.Budget(after, null, With(null, growth: 500))) == "skipped", "growth without baseline");
        var growth = SizeAnalysis.Budget(after, SizeAnalysis.Diff(Report("b", 19000), after), With(null, growth: 500));
        Check(FirstStatus(growth) == "fail", "growth failure");
        var windows = Report("win");
        windows.platform = "StandaloneWindows64";
        Check((string)SizeAnalysis.Budget(windows, null, With(10))["status"] == "pass", "non-web skipped");
        var broken = Report("broken");
        broken.outputs[0].fileBytes = -1;
        Check(FirstStatus(SizeAnalysis.Budget(broken, null, With(40000))) == "fail", "unknown download fails");

        var json = Json.Write(new Dictionary<string, object> { ["a"] = null, ["b"] = new List<object> { 1L, 2.5, "q\"\n", true } });
        var parsed = (Dictionary<string, object>)Json.Parse(json);
        var list = (List<object>)parsed["b"];
        Check(parsed["a"] == null && (long)list[0] == 1 && (double)list[1] == 2.5 && (string)list[2] == "q\"\n" && (bool)list[3], "json round trip");
        UnoptimizedChecks();
        Console.WriteLine("Size analysis checks passed: categories, rollup, diff, growers/shrinkers, budget resolution, checks and exit codes, JSON, unoptimized rules and rows.");
    }
}
