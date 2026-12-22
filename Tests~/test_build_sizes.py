import copy
from datetime import datetime, timezone
import hashlib
import importlib.util
import json
import re
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

SCRIPT = Path(__file__).resolve().parents[1] / "Tools~" / "build_sizes.py"
spec = importlib.util.spec_from_file_location("build_sizes", SCRIPT)
query = importlib.util.module_from_spec(spec)
spec.loader.exec_module(query)


class BuildSizeQueries(unittest.TestCase):
    def test_optimizer_menu_commands_are_distinct_leaves(self):
        editor = SCRIPT.parents[1] / "Editor"
        menu = "Tools/WebGL Optimizer"
        paths = []
        for source in editor.rglob("*.cs"):
            paths.extend(re.findall(r'^\s*\[MenuItem\(\s*"([^"]+)"',
                                    source.read_text(encoding="utf-8-sig"), re.MULTILINE))
        self.assertNotIn(menu, paths)
        for command in ("Open analysis window", "Export latest build inventory"):
            leaf = menu + "/" + command
            self.assertEqual(paths.count(leaf), 1, leaf)
            self.assertFalse(any(path.startswith(leaf + "/") for path in paths), leaf)

    def test_editor_metadata_guids_are_valid_and_unique(self):
        seen = {}
        editor = SCRIPT.parents[1] / "Editor"
        for path in sorted(editor.rglob("*.meta")):
            match = re.search(r"^guid: (\S+)\s*$", path.read_text(encoding="utf-8-sig"), re.MULTILINE)
            self.assertIsNotNone(match, str(path))
            guid = match.group(1)
            self.assertRegex(guid, r"^[0-9a-f]{32}$", str(path))
            self.assertNotIn(guid, seen, str(path) + " duplicates " + str(seen.get(guid)))
            seen[guid] = path

    def setUp(self):
        self.report = dict(schemaVersion=1, platform="WebGL", profilePath="", packedAssetsAvailable=True,
                           outputPath="/build/before", assets=[dict(path="Assets/large.png", packedBytes=4000, sourceBytes=100),
                           dict(path="Assets/small.png", packedBytes=5, sourceBytes=9000), dict(path="Assets/unknown", packedBytes=-1)],
                           outputs=[dict(path="/build/before/Build/game.data.br", fileBytes=80)], findings=[
                               dict(path="Assets/large.png", code="large-packed-asset", severity="warning"),
                               dict(path="Assets/small.png", code="texture-npot", severity="info"),
                               dict(path="Assets/large.png", code="texture-readable", severity="warning")])

    def test_metrics_are_independent_and_unknown_excluded(self):
        self.assertEqual("Assets/large.png", query.largest(self.report)[0]["path"])
        self.assertEqual("Assets/small.png", query.largest(self.report, metric="sourceBytes")[0]["path"])
        self.assertEqual(2, len(query.largest(self.report)))
        self.assertEqual([], query.largest(self.report, metric="compressedDownloadBytes"))

    def test_filters_do_not_label_npot_as_unoptimized(self):
        self.assertEqual(1, len(query.findings(self.report, suspicious=True)))
        self.assertEqual(2, len(query.findings(self.report, severity="warning")))
        self.assertEqual("texture-npot", query.findings(self.report, code="texture-npot")[0]["code"])

    def test_delta_handles_added_removed_and_unknown(self):
        after = copy.deepcopy(self.report)
        after["assets"] = [dict(path="Assets/large.png", packedBytes=1000), dict(path="Assets/new", packedBytes=2), dict(path="Assets/unknown", packedBytes=10)]
        rows = {r["path"]: r for r in query.delta(self.report, after)}
        self.assertEqual(-3000, rows["Assets/large.png"]["deltaBytes"])
        self.assertEqual("removed", rows["Assets/small.png"]["change"])
        self.assertEqual(-5, rows["Assets/small.png"]["deltaBytes"])
        self.assertEqual(2, rows["Assets/new"]["deltaBytes"])
        self.assertIsNone(rows["Assets/unknown"]["deltaBytes"])

    def test_output_delta_uses_relative_paths(self):
        after = copy.deepcopy(self.report)
        after["outputPath"] = "/build/after"
        after["outputs"] = [dict(path="/build/after/Build/game.data.br", fileBytes=65)]
        self.assertEqual(-15, query.delta(self.report, after, "outputs", "fileBytes")[0]["deltaBytes"])

    def test_delta_rejects_incomparable_coverage_or_platform(self):
        for key, value in (("platform", "Android"), ("profilePath", "Assets/Other.asset"), ("packedAssetsAvailable", False)):
            after = copy.deepcopy(self.report)
            after[key] = value
            with self.assertRaises(ValueError):
                query.delta(self.report, after)

    def test_duplicate_paths_are_not_silently_overwritten(self):
        self.report["assets"].append(self.report["assets"][0])
        with self.assertRaises(ValueError):
            query.delta(self.report, self.report)

    def test_status_detects_changes_and_keeps_successful_snapshot(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            source = root / "Assets/image.png"
            source.parent.mkdir()
            source.write_bytes(b"original")
            output = root / "game.data.br"
            output.write_bytes(b"compressed")
            stamp = lambda p: datetime.fromtimestamp(p.stat().st_mtime, timezone.utc).isoformat()
            paths = ["ProjectSettings/ProjectSettings.asset", "ProjectSettings/EditorBuildSettings.asset", "Packages/manifest.json", "Packages/packages-lock.json"]
            fingerprint = hashlib.sha256("\n".join(p + "\n" for p in paths).encode()).hexdigest()
            report = dict(schemaVersion=1, buildId="success", projectPath=str(root), platform="WebGL", profilePath="", coverageNotes=[],
                          packedAssetsAvailable=True, settingsFingerprint=fingerprint, buildEndedUtc=datetime.now(timezone.utc).isoformat(),
                          assets=[dict(path="Assets/image.png", sourcePath=str(source), sourceBytes=8, sourceWriteUtc=stamp(source), metaWriteUtc="")],
                          outputs=[dict(path=str(output), fileBytes=10, lastWriteUtc=stamp(output))])
            snapshot = root / "latest-success.json"
            snapshot.write_text(json.dumps(report))
            before = snapshot.read_bytes()
            self.assertFalse(query.status(report, snapshot)["stale"])
            report["packedAssetsAvailable"] = False
            self.assertTrue(any("coverage missing" in r for r in query.status(report, snapshot)["reasons"]))
            self.assertEqual([], query.largest(dict(assets=[dict(path="Assets/no-size", packedBytes=-1)])))
            report["packedAssetsAvailable"] = True
            (root / "status.json").write_text(json.dumps(dict(schemaVersion=1, state="Started", buildId="failed")))
            self.assertTrue(query.status(report, snapshot)["stale"])
            source.write_bytes(b"changed")
            output.unlink()
            reasons = query.status(report, snapshot)["reasons"]
            self.assertTrue(any("source/settings" in r for r in reasons))
            self.assertTrue(any("Output missing" in r for r in reasons))
            self.assertEqual(before, snapshot.read_bytes())

    def test_csharp_round_trip_stamps_parse_on_python_39_and_later(self):
        # C# DateTime.ToString("O") writes 7 fractional digits and a trailing Z.
        expected = datetime(2026, 12, 8, 10, 11, 12, 123456, timezone.utc).timestamp()
        self.assertEqual(expected, query._time("2026-12-08T10:11:12.1234567Z"))
        self.assertEqual(expected, query._time("2026-12-08T10:11:12.123456+00:00"))
        self.assertEqual(datetime(2026, 12, 8, 10, 11, 12, 500000, timezone.utc).timestamp(), query._time("2026-12-08T11:11:12.5+01:00"))
        self.assertEqual(datetime(2026, 12, 8, 10, 11, 12, tzinfo=timezone.utc).timestamp(), query._time("2026-12-08T10:11:12Z"))

    def test_status_reads_csharp_snapshot_stamps(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            output = root / "game.wasm.br"
            output.write_bytes(b"wasm")
            # Format like C#: whole seconds plus a 7-digit fraction, then Z.
            moment = datetime.fromtimestamp(output.stat().st_mtime, timezone.utc)
            csharp = lambda d: d.strftime("%Y-%m-%dT%H:%M:%S.") + "%06d0Z" % d.microsecond
            report = dict(schemaVersion=1, buildId="cs", projectPath=str(root), platform="WebGL", profilePath="", coverageNotes=[],
                          packedAssetsAvailable=True, settingsFingerprint="", buildEndedUtc=csharp(moment), assets=[],
                          outputs=[dict(path=str(output), fileBytes=4, lastWriteUtc=csharp(moment))])
            snapshot = root / "latest-success.json"
            snapshot.write_text(json.dumps(report))
            reasons = query.status(report, snapshot)["reasons"]
            self.assertFalse(any("Output missing" in r for r in reasons), reasons)
            result = subprocess.run([sys.executable, str(SCRIPT), "--report", str(snapshot), "status"], capture_output=True, text=True)
            self.assertEqual(0, result.returncode, result.stderr)

    def test_cli_json_and_errors(self):
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / "report.json"
            path.write_text(json.dumps(self.report))
            result = subprocess.run([sys.executable, str(SCRIPT), "--report", str(path), "largest"], capture_output=True, text=True)
            self.assertEqual(0, result.returncode, result.stderr)
            self.assertEqual(4000, json.loads(result.stdout)["result"][0]["packedBytes"])
            result = subprocess.run([sys.executable, str(SCRIPT), "--report", str(path), "largest", "--limit", "-1"], capture_output=True, text=True)
            self.assertEqual(2, result.returncode)
            self.assertIn("error", json.loads(result.stderr))
            path.write_text('{"schemaVersion": 99}')
            result = subprocess.run([sys.executable, str(SCRIPT), "--report", str(path), "largest"], capture_output=True, text=True)
            self.assertEqual(2, result.returncode)
            json.loads(result.stderr)

    def test_missing_report_status(self):
        with tempfile.TemporaryDirectory() as directory:
            result = subprocess.run([sys.executable, str(SCRIPT), "--project", directory, "status"], capture_output=True, text=True)
            self.assertEqual(0, result.returncode, result.stderr)
            self.assertTrue(json.loads(result.stdout)["result"]["stale"])


def web_report(build_id="after", data=20000, wasm=10000, texture=4000, ended="2026-12-11T10:00:00.0000000Z", root="C:/out/game"):
    """Schema 1 WebGL inventory as written by 2.11.x; schema 2 adds categories computed by the same rules."""
    return dict(schemaVersion=1, buildId=build_id, platform="WebGL", profilePath="Assets/Profiles/LOL.asset",
                packedAssetsAvailable=True, outputPath=root, buildEndedUtc=ended,
                packedAssets=[dict(path="Assets/bg.png", type="UnityEngine.Texture2D", packedBytes=texture),
                              dict(path="Assets/bg.png", type="UnityEngine.Sprite", packedBytes=100),
                              dict(path="Assets/music.ogg", type="UnityEngine.AudioClip", packedBytes=3000),
                              dict(path="Assets/Hero.fbx", type="UnityEngine.Mesh", packedBytes=700),
                              dict(path="Assets/Hero.fbx", type="UnityEngine.AnimationClip", packedBytes=50),
                              dict(path="Assets/Font.ttf", type="UnityEngine.Font", packedBytes=60),
                              dict(path="<internal>", type="UnityEngine.Shader", packedBytes=80),
                              dict(path="Assets/Player.cs", type="UnityEditor.MonoScript", packedBytes=5),
                              dict(path="Assets/Level.asset", type="UnityEngine.MonoBehaviour", packedBytes=9)],
                assets=[dict(path="Assets/bg.png", type="UnityEngine.Texture2D", packedBytes=texture + 100),
                        dict(path="Assets/music.ogg", type="UnityEngine.AudioClip", packedBytes=3000),
                        dict(path="Assets/Hero.fbx", type="UnityEngine.GameObject", packedBytes=750),
                        dict(path="Assets/Resources/unused.png", type="UnityEngine.Texture2D", packedBytes=-1, inclusion="resources-candidate")],
                outputs=[dict(path=root + "/Build/game.data.br", fileBytes=data, compression="brotli"),
                         dict(path=root + "/Build/game.wasm.br", fileBytes=wasm, compression="brotli"),
                         dict(path=root + "/Build/game.framework.js.br", fileBytes=500, compression="brotli"),
                         dict(path=root + "/Build/game.loader.js", fileBytes=40, compression="none-or-unknown"),
                         dict(path=root + "/Build/game.symbols.json.br", fileBytes=900, compression="brotli"),
                         dict(path=root + "/StreamingAssets/intro.mp4", fileBytes=1000, compression="none-or-unknown"),
                         dict(path=root + "/index.html", fileBytes=30, compression="none-or-unknown"),
                         dict(path=root + "/TemplateData/style.css", fileBytes=20, compression="none-or-unknown")],
                findings=[])


class SizeRollupDiffBudget(unittest.TestCase):
    def categories(self, report):
        return {c["category"]: c for c in query.rollup(report)["categories"]}

    def test_categories_follow_types_and_output_files(self):
        self.assertEqual("textures", query.category_for_type("UnityEngine.Sprite"))
        self.assertEqual("fonts", query.category_for_type("TMPro.TMP_FontAsset"))
        self.assertEqual("code", query.category_for_type("UnityEditor.MonoScript"))
        self.assertEqual("otherAssets", query.category_for_type("UnityEngine.MonoBehaviour"))
        self.assertEqual("otherAssets", query.category_for_type(None))
        self.assertEqual(("code", "core"), query.category_for_output("C:\\out\\game\\Build\\g.wasm.gz", "C:/out/game", True))
        self.assertEqual(("data", "core"), query.category_for_output("C:/out/game/Build/g.data.unityweb", "C:/out/game", True))
        self.assertEqual(("templateLoader", "core"), query.category_for_output("C:/out/game/Build/g.loader.js", "C:/out/game", True))
        self.assertEqual(("code", "none"), query.category_for_output("C:/out/game/Build/g.symbols.json", "C:/out/game", True))
        self.assertEqual(("streamingAssets", "streaming"), query.category_for_output("C:/out/game/StreamingAssets/a.bin", "C:/out/game", True))
        self.assertEqual(("other", "none"), query.category_for_output("C:/elsewhere/a.bin", "C:/out/game", True))
        self.assertEqual(("other", "none"), query.category_for_output("C:/out/game/game.exe", "C:/out/game", False))

    def test_rollup_for_schema_1_report(self):
        rolled = query.rollup(web_report())
        self.assertEqual(20000 + 10000 + 500 + 40 + 1000, rolled["downloadBytes"])
        self.assertFalse(rolled["downloadCompressed"])  # the loader is not compressed
        c = self.categories(web_report())
        self.assertEqual([n for n in query.CATEGORIES], [r["category"] for r in rolled["categories"]])
        self.assertEqual(4100, c["textures"]["packedBytes"])
        self.assertEqual(4100, c["textures"]["uncompressedBytes"])
        self.assertEqual(-1, c["textures"]["downloadBytes"])  # inside .data: never apportioned
        self.assertEqual(10500, c["code"]["downloadBytes"])  # symbols are not downloaded
        self.assertEqual(-1, c["code"]["uncompressedBytes"])  # brotli length unknown in schema 1
        self.assertEqual(3, c["code"]["outputFiles"])
        self.assertEqual(1000, c["streamingAssets"]["uncompressedBytes"])
        self.assertEqual(90, c["templateLoader"]["downloadBytes"])
        self.assertEqual(20000, c["data"]["downloadBytes"])
        for name, packed in (("audio", 3000), ("meshes", 700), ("animations", 50), ("fonts", 60), ("shaders", 80), ("otherAssets", 9)):
            self.assertEqual(packed, c[name]["packedBytes"], name)
        missing = web_report()
        missing["packedAssetsAvailable"] = False
        self.assertEqual(-1, self.categories(missing)["textures"]["uncompressedBytes"])
        self.assertEqual(-1, self.categories(missing)["code"]["uncompressedBytes"])

    def test_schema_2_report_uses_stored_rollup(self):
        report = web_report()
        report.update(schemaVersion=2, downloadBytes=123, downloadCompressed=True,
                      categories=[dict(category=n, packedObjects=0, outputFiles=0, packedBytes=0, outputFileBytes=0, uncompressedBytes=0, downloadBytes=-1) for n in query.CATEGORIES])
        self.assertEqual(123, query.summary(report)["downloadBytes"])
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / "report.json"
            path.write_text(json.dumps(report))
            self.assertEqual(2, query.load(path)["schemaVersion"])
            path.write_text(json.dumps(dict(report, schemaVersion=3)))
            with self.assertRaises(ValueError):
                query.load(path)

    def test_non_web_build_has_unknown_download(self):
        report = web_report()
        report["platform"] = "StandaloneWindows64"
        self.assertEqual(-1, query.rollup(report)["downloadBytes"])
        result = query.budget(report, None, query.load_budget(None, None, ""))
        self.assertEqual("pass", result["status"])
        self.assertEqual("skipped", result["checks"][0]["status"])

    def test_diff_categories_and_top_assets(self):
        before = web_report("before", data=18000, wasm=10000, texture=4000)
        after = web_report("after", data=20000, wasm=9000, texture=6000)
        after["assets"].append(dict(path="Assets/new.wav", type="UnityEngine.AudioClip", packedBytes=500))
        after["assets"] = [a for a in after["assets"] if a["path"] != "Assets/Hero.fbx"]
        result = query.diff(before, after)
        self.assertEqual(1000, result["downloadDeltaBytes"])
        cats = {c["category"]: c for c in result["categories"]}
        self.assertEqual(2000, cats["data"]["downloadDeltaBytes"])
        self.assertEqual(-1000, cats["code"]["downloadDeltaBytes"])
        self.assertEqual(2000, cats["textures"]["uncompressedDeltaBytes"])
        self.assertIsNone(cats["textures"]["downloadDeltaBytes"])
        self.assertIsNone(cats["code"]["uncompressedDeltaBytes"])
        self.assertEqual(["Assets/bg.png", "Assets/new.wav"], [r["path"] for r in result["growers"]])
        self.assertEqual("textures", result["growers"][0]["category"])
        self.assertEqual("added", result["growers"][1]["change"])
        self.assertEqual([("Assets/Hero.fbx", -750, "removed")], [(r["path"], r["deltaBytes"], r["change"]) for r in result["shrinkers"]])
        self.assertEqual(1, len(query.diff(before, after, limit=1)["growers"]))
        self.assertFalse(any(r["path"] == "Assets/Resources/unused.png" for r in result["growers"] + result["shrinkers"]))

    def test_diff_rejects_incomparable_and_reports_missing_coverage(self):
        before, after = web_report("before"), web_report("after")
        for key, value in (("platform", "Android"), ("profilePath", "Assets/Profiles/Poki.asset")):
            changed = copy.deepcopy(after)
            changed[key] = value
            with self.assertRaises(ValueError):
                query.diff(before, changed)
        after["packedAssetsAvailable"] = False
        result = query.diff(before, after)
        self.assertIsNone(result["growers"])
        self.assertIn("coverage", result["assetDeltaError"])
        self.assertEqual(0, result["downloadDeltaBytes"])

    def test_budget_settings_resolution_and_validation(self):
        defaults = query.load_budget(None, None, "Assets/Profiles/LOL.asset")
        self.assertEqual((31457280, 0.9, None, False, "default"), (defaults["maxDownloadBytes"], defaults["warnAtFraction"],
                         defaults["maxGrowthBytes"], defaults["failOnWarning"], defaults["profileKey"]))
        data = {"profiles": {"*": {"maxDownloadBytes": 1000, "maxGrowthBytes": 50}, "Assets/Profiles/LOL.asset": {"maxGrowthBytes": None, "failOnWarning": True}}}
        settings = query.load_budget(data, "budget.json", "Assets/Profiles/LOL.asset")
        self.assertEqual((1000, None, True, "Assets/Profiles/LOL.asset"), (settings["maxDownloadBytes"], settings["maxGrowthBytes"], settings["failOnWarning"], settings["profileKey"]))
        self.assertEqual("*", query.load_budget(data, "budget.json", "Assets/Other.asset")["profileKey"])
        for bad in ({}, {"profiles": []}, {"profiles": {"*": {"maxDownloadBytes": -1}}}, {"profiles": {"*": {"maxDownloadBytes": 1.5}}},
                    {"profiles": {"*": {"warnAtFraction": 0}}}, {"profiles": {"*": {"failOnWarning": 1}}}, {"profiles": {"*": {"maxDownloadByte": 5}}}):
            with self.assertRaises(ValueError, msg=str(bad)):
                query.load_budget(bad, "budget.json", "")

    def test_budget_checks_and_exit_codes(self):
        report = web_report()  # 31540 download bytes
        settings = lambda **kw: dict(query.load_budget(None, None, ""), **kw)
        self.assertEqual("pass", query.budget(report, None, settings(maxDownloadBytes=40000))["status"])
        warn = query.budget(report, None, settings(maxDownloadBytes=35000))
        self.assertEqual(("warn", 31540, 35000, 31500), tuple(warn["checks"][0][k] for k in ("status", "measured", "limit", "warnAt")))
        self.assertEqual(query.EXIT_OK, query.budget_exit_code(warn))
        self.assertEqual(query.EXIT_BUDGET_WARNING, query.budget_exit_code(query.budget(report, None, settings(maxDownloadBytes=35000, failOnWarning=True))))
        fail = query.budget(report, None, settings(maxDownloadBytes=31539))
        self.assertEqual("fail", fail["status"])
        self.assertEqual(query.EXIT_BUDGET_FAILED, query.budget_exit_code(fail))
        self.assertEqual("warn", query.budget(report, None, settings(maxDownloadBytes=31540, warnAtFraction=1.0))["checks"][0]["status"])  # equal is within the limit
        growth = settings(maxDownloadBytes=None, maxGrowthBytes=500)
        self.assertEqual("skipped", query.budget(report, None, growth)["checks"][0]["status"])
        comparison = query.diff(web_report("before", data=19000), report)
        result = query.budget(report, comparison, growth)
        self.assertEqual(("fail", 1000), (result["checks"][0]["status"], result["checks"][0]["measured"]))
        broken = web_report()
        broken["outputs"][0]["fileBytes"] = -1
        self.assertEqual("fail", query.budget(broken, None, settings())["checks"][0]["status"])

    def run_cli(self, *args):
        result = subprocess.run([sys.executable, str(SCRIPT), *map(str, args)], capture_output=True, text=True)
        return result.returncode, (json.loads(result.stdout) if result.stdout else json.loads(result.stderr))

    def test_cli_summary_diff_budget(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            older = root / "aaa-100.json"
            older.write_text(json.dumps(web_report("aaa", data=10000, ended="2026-12-10T10:00:00.1234567Z")))
            other = root / "zzz-150.json"
            other.write_text(json.dumps(dict(web_report("zzz", ended="2026-12-10T11:00:00Z"), profilePath="Assets/Profiles/Poki.asset")))
            latest = root / "latest-success.json"
            latest.write_text(json.dumps(web_report("bbb")))
            (root / "bbb-200.json").write_text(latest.read_text())
            code, out = self.run_cli("--report", latest, "summary")
            self.assertEqual(0, code)
            self.assertEqual(31540, out["result"]["downloadBytes"])
            code, out = self.run_cli("--report", latest, "diff")
            self.assertEqual(0, code)
            self.assertEqual(str(older), out["result"]["baselinePath"])  # Poki snapshot is not comparable
            self.assertEqual(10000, out["result"]["downloadDeltaBytes"])
            self.assertEqual(0, self.run_cli("--report", latest, "budget")[0])  # 31540 bytes is far below 30 MiB
            budget = root / "budget.json"
            budget.write_text(json.dumps({"profiles": {"*": {"maxDownloadBytes": 31000}}}))
            code, out = self.run_cli("--report", latest, "budget", "--budget", budget)
            self.assertEqual(1, code)
            self.assertEqual("fail", out["result"]["status"])
            budget.write_text(json.dumps({"profiles": {"*": {"maxDownloadBytes": 32000, "failOnWarning": True}}}))
            self.assertEqual(3, self.run_cli("--report", latest, "budget", "--budget", budget)[0])
            budget.write_text(json.dumps({"profiles": {"*": {"maxDownloadBytes": 40000, "maxGrowthBytes": 5000}}}))
            code, out = self.run_cli("--report", latest, "budget", "--budget", budget)
            self.assertEqual((1, "maxGrowthBytes"), (code, out["result"]["checks"][1]["name"]))
            self.assertEqual(0, self.run_cli("--report", latest, "budget", "--budget", budget, "--before", latest)[0])
            budget.write_text("{not json")
            code, out = self.run_cli("--report", latest, "budget", "--budget", budget)
            self.assertEqual(2, code)
            self.assertIn("error", out)
            self.assertEqual(2, self.run_cli("--report", latest, "diff", "--before", other)[0])
            self.assertEqual(2, self.run_cli("--report", older, "diff")[0])  # nothing earlier


def unoptimized_report():
    """Mirrors UnoptimizedRows in SizeAnalysisChecks.cs."""
    def finding(path, code, severity="warning"):
        return dict(path=path, code=code, severity=severity, reason=code + " reason", recommendation=code + " fix")
    return dict(schemaVersion=2, platform="WebGL", profilePath="", packedAssetsAvailable=True, outputPath="C:/out", outputs=[],
                assets=[dict(path="Assets/bg.png", type="UnityEngine.Texture2D", category="textures", packedBytes=4000, sourceBytes=900),
                        dict(path="Assets/icon.png", type="UnityEngine.Texture2D", category="textures", packedBytes=600),
                        dict(path="Assets/music.ogg", type="UnityEngine.AudioClip", category="audio", packedBytes=3000),
                        dict(path="Assets/Resources/odd.png", type="UnityEngine.Texture2D", packedBytes=-1, inclusion="resources-candidate"),
                        dict(path="Assets/ok.png", type="UnityEngine.Texture2D", category="textures", packedBytes=9000)],
                findings=[finding("Assets/bg.png", "texture-no-crunch"), finding("Assets/bg.png", "texture-npot-uncompressed"),
                          finding("Assets/bg.png", "texture-npot", "info"), finding("Assets/icon.png", "texture-uncompressed"),
                          finding("Assets/music.ogg", "audio-quality-high"), finding("Assets/Resources/odd.png", "texture-npot-upscaled"),
                          finding("Assets/ok.png", "texture-readable"), finding("Assets/ok.png", "large-packed-asset")])


class UnoptimizedAssets(unittest.TestCase):
    def test_rows_are_grouped_sorted_and_explained(self):
        rows = query.unoptimized(unoptimized_report())
        self.assertEqual(["Assets/bg.png", "Assets/music.ogg", "Assets/icon.png", "Assets/Resources/odd.png"], [r["path"] for r in rows])
        self.assertEqual(["texture-no-crunch", "texture-npot-uncompressed"], [x["code"] for x in rows[0]["reasons"]])
        self.assertEqual("No Crunch", rows[0]["reasons"][0]["label"])
        self.assertEqual("texture-no-crunch fix", rows[0]["reasons"][0]["recommendation"])
        self.assertEqual("textures", rows[3]["category"])  # derived from type when the asset has no category

    def test_review_only_findings_are_not_unoptimized(self):
        paths = [r["path"] for r in query.unoptimized(unoptimized_report())]
        self.assertNotIn("Assets/ok.png", paths)  # readable and large are review notes, not size wins

    def test_filters(self):
        report = unoptimized_report()
        self.assertEqual(["Assets/bg.png"], [r["path"] for r in query.unoptimized(report, code="texture-no-crunch")])
        self.assertEqual(["Assets/music.ogg"], [r["path"] for r in query.unoptimized(report, category="audio")])
        with self.assertRaises(ValueError):
            query.unoptimized(report, code="texture-npot")

    def test_summary_counts(self):
        result = query.summary(unoptimized_report())["unoptimized"]
        self.assertEqual(4, result["assets"])
        self.assertEqual(-1, result["packedBytes"])  # odd.png is unknown
        counts = {c["code"]: c["assets"] for c in result["byCode"]}
        self.assertEqual(list(query.UNOPTIMIZED_CODES), [c["code"] for c in result["byCode"]])
        self.assertEqual(1, counts["texture-no-crunch"])
        self.assertEqual(0, counts["audio-pcm"])

    def test_older_reports_use_existing_codes(self):
        report = dict(unoptimized_report(), schemaVersion=1, findings=[
            dict(path="Assets/icon.png", code="texture-uncompressed", severity="warning"),
            dict(path="Assets/icon.png", code="texture-readable", severity="warning")])
        rows = query.unoptimized(report)
        self.assertEqual(["Assets/icon.png"], [r["path"] for r in rows])
        self.assertIsNone(rows[0]["reasons"][0]["reason"])

    def test_cli_json_text_and_limit(self):
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / "report.json"
            path.write_text(json.dumps(unoptimized_report()))
            result = subprocess.run([sys.executable, str(SCRIPT), "--report", str(path), "unoptimized", "--limit", "2"], capture_output=True, text=True)
            self.assertEqual(0, result.returncode, result.stderr)
            self.assertEqual(["Assets/bg.png", "Assets/music.ogg"], [r["path"] for r in json.loads(result.stdout)["result"]])
            result = subprocess.run([sys.executable, str(SCRIPT), "--report", str(path), "unoptimized", "--format", "text"], capture_output=True, text=True)
            self.assertEqual(0, result.returncode, result.stderr)
            lines = result.stdout.strip().splitlines()
            self.assertEqual("4000\tAssets/bg.png\tNo Crunch, NPOT, not a multiple of 4", lines[0])
            self.assertEqual("?\tAssets/Resources/odd.png\tNPOT scaled up", lines[3])
            self.assertEqual("4 unoptimized asset(s), unknown packed bytes", lines[4])
            result = subprocess.run([sys.executable, str(SCRIPT), "--report", str(path), "unoptimized", "--code", "texture-npot"], capture_output=True, text=True)
            self.assertEqual(2, result.returncode)


if __name__ == "__main__":
    unittest.main()
