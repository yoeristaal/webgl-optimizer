#!/usr/bin/env python3
"""Read-only queries for WebGL Optimizer schema v1. Python 3.9+, no dependencies."""
import argparse
from datetime import datetime, timezone
import hashlib
import json
from pathlib import Path
import re
import sys

METRICS = ("packedBytes", "sourceBytes", "importedBytes", "compressedDownloadBytes", "fileBytes", "estimatedRgbaBaseBytes")


def load(path):
    with Path(path).open(encoding="utf-8-sig") as stream:
        report = json.load(stream)
    if report.get("schemaVersion") != 1:
        raise ValueError("Unsupported inventory schemaVersion (expected 1)")
    return report


def largest(report, scope="assets", metric="packedBytes", limit=20, minimum=0):
    """Unknown values (-1) are omitted, never converted to zero."""
    return sorted((r for r in report[scope] if r.get(metric, -1) >= minimum),
                  key=lambda r: (-r[metric], r["path"]))[:limit]


def findings(report, suspicious=False, code=None, severity=None):
    return [f for f in report["findings"]
            if (not suspicious or f["code"] == "large-packed-asset")
            and (code is None or f["code"] == code)
            and (severity is None or f["severity"] == severity)]


def delta(before, after, scope="assets", metric="packedBytes"):
    if before["platform"] != after["platform"]:
        raise ValueError("Cannot compare builds for different platforms")
    if before.get("profilePath", "") != after.get("profilePath", ""):
        raise ValueError("Cannot compare builds for different profiles")
    if scope == "assets" and metric == "packedBytes" and not all(r.get("packedAssetsAvailable") for r in (before, after)):
        raise ValueError("Cannot compare packed bytes with missing packed asset coverage")

    def keyed(report):
        result = {}
        for row in report[scope]:
            key = row["path"]
            if scope == "outputs":
                # A build may be written into a different folder. Compare relative delivered paths.
                try:
                    key = Path(key).relative_to(Path(report["outputPath"])).as_posix()
                except ValueError:
                    raise ValueError("Output outside build root cannot be compared: " + key)
            if key in result:
                raise ValueError("Duplicate inventory path: " + key)
            result[key] = row.get(metric, -1)
        return result

    left, right = keyed(before), keyed(after)
    rows = []
    for path in sorted(left.keys() | right.keys()):
        a, b = left.get(path, 0), right.get(path, 0)
        # Missing rows represent additions/removals. Present but unknown sizes remain unknown.
        known = a >= 0 and b >= 0
        rows.append(dict(path=path, beforeBytes=a, afterBytes=b, deltaBytes=b-a if known else None,
                         change="added" if path not in left else "removed" if path not in right else "changed" if a != b else "unchanged"))
    return sorted(rows, key=lambda r: (r["deltaBytes"] is None, -(abs(r["deltaBytes"] or 0)), r["path"]))


_FRACTION = re.compile(r"\.(\d+)")


def _time(value):
    """Parse ISO 8601 stamps from C# ToString("O") (7 fractional digits) and Python.

    datetime.fromisoformat accepts only 3 or 6 fractional digits before Python 3.11,
    so the fraction is normalized to microseconds first.
    """
    text = value.strip()
    if text.endswith(("Z", "z")):
        text = text[:-1] + "+00:00"
    text = _FRACTION.sub(lambda m: "." + (m.group(1) + "000000")[:6], text, count=1)
    return datetime.fromisoformat(text).timestamp()


def status(report, report_path):
    """Conservative disk checks. Unity StaleReasons also checks imported dependency hashes."""
    reasons = list(report.get("staleAtCapture") or [])
    if not report.get("packedAssetsAvailable"):
        reasons.append("Packed asset coverage missing; rebuild with DetailedBuildReport.")
    root = Path(report["projectPath"])
    settings = ["ProjectSettings/ProjectSettings.asset", "ProjectSettings/EditorBuildSettings.asset", "Packages/manifest.json", "Packages/packages-lock.json"]
    if report.get("profilePath"):
        settings.append(report["profilePath"])
    contents = []
    for path in settings:
        full = root / path
        text = full.read_bytes().decode("utf-8-sig") if full.is_file() else ""
        contents.append(path + "\n" + text)
    digest = hashlib.sha256("\n".join(contents).encode()).hexdigest()
    if digest != report.get("settingsFingerprint"):
        reasons.append("Project/build settings changed or project is unavailable.")
    ended = _time(report["buildEndedUtc"])
    for asset in report["assets"]:
        if asset["path"] == "<internal>":
            continue
        source = Path(asset.get("sourcePath") or root / asset["path"])
        for file, stamp in ((source, asset.get("sourceWriteUtc")), (Path(str(source) + ".meta"), asset.get("metaWriteUtc"))):
            if not stamp:
                if file.is_file():
                    reasons.append("Asset source/settings newly present: " + str(file))
                continue
            recorded = _time(stamp)
            size_changed = file == source and asset.get("sourceBytes", -1) >= 0 and file.is_file() and file.stat().st_size != asset["sourceBytes"]
            if not file.is_file() or abs(file.stat().st_mtime-recorded) > 0.001 or size_changed:
                reasons.append("Asset source/settings missing or changed: " + str(file))
            elif recorded > ended:
                reasons.append("Asset source/settings newer than build: " + str(file))
    for output in report["outputs"]:
        path = Path(output["path"])
        if (not path.is_file() or path.stat().st_size != output["fileBytes"]
                or not output.get("lastWriteUtc") or abs(path.stat().st_mtime-_time(output["lastWriteUtc"])) > 0.001):
            reasons.append("Output missing or changed: " + str(path))
    attempt_path = Path(report_path).parent / "status.json"
    attempt = load(attempt_path) if attempt_path.exists() else None
    if attempt and (attempt["state"] != "Succeeded" or attempt["buildId"] != report["buildId"]):
        reasons.append("Latest build attempt is unfinished, failed, or differs: " + attempt["state"])
    return dict(schemaVersion=1, buildId=report["buildId"], stale=bool(reasons), reasons=reasons,
                coverageNotes=report["coverageNotes"], latestAttempt=attempt,
                freshnessScope="disk-only; use Unity BuildSizeInventory.StaleReasons() for current platform/profile and dependency checks")


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--project", type=Path, default=Path.cwd(), help="Unity project root")
    parser.add_argument("--report", type=Path, help="Explicit successful snapshot")
    commands = parser.add_subparsers(dest="command", required=True)
    for name in ("largest", "suspicious", "unoptimized", "findings", "delta", "status"):
        command = commands.add_parser(name)
        if name in ("largest", "delta"):
            command.add_argument("--scope", choices=("assets", "outputs"), default="assets")
            command.add_argument("--metric", choices=METRICS, default=None)
            command.add_argument("--limit", type=int, default=20)
        if name == "largest":
            command.add_argument("--min-bytes", type=int, default=0)
        if name in ("suspicious", "unoptimized", "findings"):
            command.add_argument("--code")
            command.add_argument("--severity", choices=("info", "warning", "error"))
        if name == "delta":
            command.add_argument("--before", type=Path, required=True)
    args = parser.parse_args(argv)
    path = args.report or args.project / "BuildReports" / "WebGLOptimizer" / "latest-success.json"
    try:
        if args.command == "status" and not path.exists():
            result = dict(schemaVersion=1, stale=True, reasons=["No successful inventory exists."], latestAttempt=None)
        else:
            report = load(path)
            if args.command == "status":
                result = status(report, path)
            elif args.command in ("largest", "delta"):
                if args.limit < 0:
                    raise ValueError("--limit must be nonnegative")
                metric = args.metric or ("fileBytes" if args.scope == "outputs" else "packedBytes")
                if args.command == "largest":
                    if args.min_bytes < 0:
                        raise ValueError("--min-bytes must be nonnegative")
                    result = largest(report, args.scope, metric, args.limit, args.min_bytes)
                else:
                    result = delta(load(args.before), report, args.scope, metric)[:args.limit]
            else:
                severity = args.severity or ("warning" if args.command == "unoptimized" else None)
                result = findings(report, args.command == "suspicious", args.code, severity)
        print(json.dumps(dict(schemaVersion=1, command=args.command, report=str(path), result=result), indent=2))
        return 0
    except (OSError, ValueError, KeyError, TypeError) as exc:
        print(json.dumps(dict(schemaVersion=1, error=str(exc))), file=sys.stderr)
        return 2


if __name__ == "__main__":
    sys.exit(main())
