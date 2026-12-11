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


if __name__ == "__main__":
    unittest.main()
