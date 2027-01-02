#!/usr/bin/env python3
"""Read-only queries, size summaries, diffs and budget checks for WebGL Optimizer inventories (schema 1 and 2).

Python 3.9+, no dependencies. Exit codes: 0 ok, 1 budget failure, 2 error, 3 budget warning with failOnWarning.
"""
import argparse
from datetime import datetime, timezone
import hashlib
import json
from pathlib import Path
import re
import sys

METRICS = ("packedBytes", "sourceBytes", "importedBytes", "compressedDownloadBytes", "fileBytes", "estimatedRgbaBaseBytes")
SCHEMAS = (1, 2)
CATEGORIES = ("code", "data", "textures", "audio", "meshes", "fonts", "shaders", "animations", "otherAssets",
              "streamingAssets", "templateLoader", "other")
PACKED_CATEGORIES = {"code", "textures", "audio", "meshes", "fonts", "shaders", "animations", "otherAssets"}
DEFAULT_MAX_DOWNLOAD_BYTES = 31457280  # LOL's 30 MiB limit on downloaded (compressed) bytes
DEFAULT_WARN_AT_FRACTION = 0.9
EXIT_OK, EXIT_BUDGET_FAILED, EXIT_ERROR, EXIT_BUDGET_WARNING = 0, 1, 2, 3
_TYPE_CATEGORIES = {
    "textures": ("Texture", "Texture2D", "Texture3D", "Texture2DArray", "Cubemap", "CubemapArray", "RenderTexture",
                 "CustomRenderTexture", "Sprite", "SpriteAtlas", "LightmapParameters"),
    "audio": ("AudioClip", "AudioMixerController", "AudioMixerGroupController", "AudioMixerSnapshotController"),
    "meshes": ("Mesh",),
    "fonts": ("Font", "TMP_FontAsset", "FontAsset"),
    "shaders": ("Shader", "ComputeShader", "ShaderVariantCollection", "RayTracingShader"),
    "animations": ("AnimationClip", "AnimatorController", "AnimatorOverrideController", "RuntimeAnimatorController", "Avatar", "AvatarMask"),
    "code": ("MonoScript",),
}
_TYPE_LOOKUP = {name: category for category, names in _TYPE_CATEGORIES.items() for name in names}
# Finding codes that mark an asset as unoptimized (a known, usually safe size win). Mirrors SizeAnalysis.UnoptimizedCodes.
UNOPTIMIZED_CODES = ("texture-uncompressed", "texture-no-crunch", "texture-npot-uncompressed", "texture-npot-upscaled",
                     "texture-dimensions", "audio-pcm", "audio-quality-high", "model-compression-off")
UNOPTIMIZED_LABELS = {
    "texture-uncompressed": "Uncompressed texture", "texture-no-crunch": "No Crunch",
    "texture-npot-uncompressed": "NPOT, not a multiple of 4", "texture-npot-upscaled": "NPOT scaled up",
    "texture-dimensions": "Over 2048 px", "audio-pcm": "PCM audio", "audio-quality-high": "Vorbis quality > 70%",
    "model-compression-off": "Mesh compression off",
}


def load(path):
    with Path(path).open(encoding="utf-8-sig") as stream:
        report = json.load(stream)
    if report.get("schemaVersion") not in SCHEMAS:
        raise ValueError("Unsupported inventory schemaVersion (expected 1 or 2)")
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


def unoptimized(report, code=None, category=None):
    """Assets with at least one unoptimized finding, largest packed contribution first (unknown last), with reasons.

    Built from findings, so reports captured before 2.13 work too (with the older codes only).
    """
    if code is not None and code not in UNOPTIMIZED_CODES:
        raise ValueError("Unknown unoptimized code %r (expected one of: %s)" % (code, ", ".join(UNOPTIMIZED_CODES)))
    assets = {}
    for asset in report.get("assets", []):
        assets.setdefault(asset.get("path", ""), asset)
    grouped = {}
    for f in report.get("findings", []):
        if f.get("code") in UNOPTIMIZED_CODES:
            grouped.setdefault(f.get("path", ""), []).append(f)
    rows = []
    for path, found in grouped.items():
        if code is not None and not any(f["code"] == code for f in found):
            continue
        asset = assets.get(path, {})
        kind = asset.get("category") or ("streamingAssets" if asset.get("inclusion") == "streaming-candidate"
                                         else category_for_type(asset.get("type")))
        row = dict(path=path, category=kind, packedBytes=asset.get("packedBytes", -1),
                   sourceBytes=asset.get("sourceBytes", -1),
                   reasons=[dict(code=f["code"], label=UNOPTIMIZED_LABELS[f["code"]], reason=f.get("reason"),
                                 recommendation=f.get("recommendation")) for f in found])
        if category is None or row["category"] == category:
            rows.append(row)
    rows.sort(key=lambda r: (r["packedBytes"] < 0, -r["packedBytes"], r["path"]))
    return rows


def unoptimized_summary(report):
    rows = unoptimized(report)
    return dict(assets=len(rows), packedBytes=_sum_known(r["packedBytes"] for r in rows),
                byCode=[dict(code=c, assets=sum(1 for r in rows if any(x["code"] == c for x in r["reasons"])))
                        for c in UNOPTIMIZED_CODES])


def unoptimized_text(rows):
    """Plain list for people: bytes, path and short labels, tab-separated, largest first."""
    lines = ["%s\t%s\t%s" % ("?" if r["packedBytes"] < 0 else r["packedBytes"], r["path"],
                              ", ".join(x["label"] for x in r["reasons"])) for r in rows]
    known = _sum_known(r["packedBytes"] for r in rows)
    lines.append("%d unoptimized asset(s), %s packed bytes" % (len(rows), "unknown" if known < 0 else known))
    return "\n".join(lines)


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


def category_for_type(type_name):
    """Same rules as SizeAnalysis.CategoryForType in C#."""
    if not type_name:
        return "otherAssets"
    return _TYPE_LOOKUP.get(type_name.rsplit(".", 1)[-1], "otherAssets")


def _relative(path, root):
    if not path or not root:
        return None
    p, r = path.replace("\\", "/"), root.replace("\\", "/").rstrip("/") + "/"
    return p[len(r):] if p.lower().startswith(r.lower()) else None


def category_for_output(path, output_root, web):
    """Returns (category, download) where download is core, streaming, template or none."""
    relative = _relative(path, output_root) if web else None
    if relative is None:
        return "other", "none"
    lower = relative.lower()
    if lower.startswith("streamingassets/"):
        return "streamingAssets", "streaming"
    name = lower.rsplit("/", 1)[-1]
    for suffix in (".br", ".gz", ".unityweb"):
        if name.endswith(suffix):
            name = name[:-len(suffix)]
            break
    if name.endswith((".wasm", ".framework.js")):
        return "code", "core"
    if name.endswith(".data"):
        return "data", "core"
    if name.endswith(".loader.js"):
        return "templateLoader", "core"
    if name.endswith(".symbols.json"):
        return "code", "none"
    return "templateLoader", "template"


def _sum_known(values):
    total = 0
    for value in values:
        if value is None or value < 0:
            return -1
        total += value
    return total


def rollup(report):
    """Category rollup and download total. Schema 2 reports carry it; schema 1 rows are classified with the same rules."""
    if report.get("categories"):
        return dict(categories=report["categories"], downloadBytes=report.get("downloadBytes", -1),
                    downloadCompressed=report.get("downloadCompressed", False))
    web = report.get("platform") == "WebGL"
    packed = [dict(row, category=row.get("category") or category_for_type(row.get("type"))) for row in report.get("packedAssets", [])]
    outputs = []
    for row in report.get("outputs", []):
        row = dict(row)
        if not row.get("category") or not row.get("download"):
            row["category"], row["download"] = category_for_output(row.get("path"), report.get("outputPath"), web)
        if row.get("uncompressedBytes", -1) < 0 and row.get("fileBytes", -1) >= 0 and (row.get("compression") or "none-or-unknown") == "none-or-unknown":
            row["uncompressedBytes"] = row["fileBytes"]
        outputs.append(row)
    available = bool(report.get("packedAssetsAvailable"))
    categories = []
    for name in CATEGORIES:
        in_packed = [r for r in packed if r["category"] == name]
        in_outputs = [r for r in outputs if r["category"] == name]
        fetched = [r for r in in_outputs if r["download"] != "none"]
        packed_bytes = sum(r.get("packedBytes", 0) for r in in_packed) if available else -1
        output_uncompressed = _sum_known(r.get("uncompressedBytes", -1) for r in in_outputs)
        packed_part = packed_bytes if name in PACKED_CATEGORIES else 0
        categories.append(dict(category=name, packedObjects=len(in_packed), outputFiles=len(in_outputs), packedBytes=packed_bytes,
                               outputFileBytes=_sum_known(r.get("fileBytes", -1) for r in in_outputs),
                               uncompressedBytes=-1 if packed_part < 0 or output_uncompressed < 0 else packed_part + output_uncompressed,
                               downloadBytes=_sum_known(r.get("fileBytes", -1) for r in fetched) if fetched else -1))
    core = [r for r in outputs if r["download"] == "core"]
    downloaded = [r for r in outputs if r["download"] in ("core", "streaming")]
    return dict(categories=categories,
                downloadBytes=_sum_known(r.get("fileBytes", -1) for r in downloaded) if core else -1,
                downloadCompressed=bool(core) and all((r.get("compression") or "none-or-unknown") != "none-or-unknown" for r in core))


def summary(report):
    rolled = rollup(report)
    return dict(buildId=report.get("buildId"), platform=report.get("platform"), profilePath=report.get("profilePath", ""),
                outputPath=report.get("outputPath"), downloadBytes=rolled["downloadBytes"], downloadCompressed=rolled["downloadCompressed"],
                packedAssetsAvailable=bool(report.get("packedAssetsAvailable")), unoptimized=unoptimized_summary(report),
                categories=rolled["categories"])


def comparable(before, after):
    return before.get("platform") == after.get("platform") and before.get("profilePath", "") == after.get("profilePath", "")


def _delta(a, b):
    return b - a if a is not None and b is not None and a >= 0 and b >= 0 else None


def diff(before, after, limit=20):
    """Per-category delta and top asset growers/shrinkers. Same rules as delta(): incomparable builds are rejected."""
    if limit < 0:
        raise ValueError("--limit must be nonnegative")
    if not comparable(before, after):
        delta(before, after)  # raises the platform/profile error
    left, right = rollup(before), rollup(after)
    rows = []
    for name in CATEGORIES:
        b = next(c for c in left["categories"] if c["category"] == name)
        a = next(c for c in right["categories"] if c["category"] == name)
        rows.append(dict(category=name, beforeUncompressedBytes=b["uncompressedBytes"], afterUncompressedBytes=a["uncompressedBytes"],
                         uncompressedDeltaBytes=_delta(b["uncompressedBytes"], a["uncompressedBytes"]),
                         beforeDownloadBytes=b["downloadBytes"], afterDownloadBytes=a["downloadBytes"],
                         downloadDeltaBytes=_delta(b["downloadBytes"], a["downloadBytes"])))
    result = dict(baselineBuildId=before.get("buildId"), buildId=after.get("buildId"),
                  beforeDownloadBytes=left["downloadBytes"], afterDownloadBytes=right["downloadBytes"],
                  downloadDeltaBytes=_delta(left["downloadBytes"], right["downloadBytes"]),
                  categories=rows, growers=None, shrinkers=None, assetDeltaError=None)
    try:
        assets = delta(before, after)
    except ValueError as exc:
        if "packed asset coverage" not in str(exc):
            raise
        result["assetDeltaError"] = str(exc)
        return result
    kinds = {}
    for report in (before, after):
        for row in report.get("assets", []):
            kinds[row["path"]] = row.get("category") or category_for_type(row.get("type"))
    changed = [dict(path=r["path"], category=kinds.get(r["path"], "otherAssets"), beforeBytes=r["beforeBytes"], afterBytes=r["afterBytes"],
                    deltaBytes=r["deltaBytes"], change=r["change"]) for r in assets if r["deltaBytes"]]
    result["growers"] = sorted((r for r in changed if r["deltaBytes"] > 0), key=lambda r: (-r["deltaBytes"], r["path"]))[:limit]
    result["shrinkers"] = sorted((r for r in changed if r["deltaBytes"] < 0), key=lambda r: (r["deltaBytes"], r["path"]))[:limit]
    return result


def _bytes_setting(value, key, name):
    if value is None:
        return None
    if isinstance(value, bool) or not isinstance(value, int) or value < 0:
        raise ValueError("Budget %s.%s must be a nonnegative integer or null" % (key, name))
    return value


def load_budget(data, source, profile_path):
    """Built-in defaults, then profiles["*"], then profiles[profile_path]. data is the parsed budget file or None."""
    settings = dict(maxDownloadBytes=DEFAULT_MAX_DOWNLOAD_BYTES, warnAtFraction=DEFAULT_WARN_AT_FRACTION, maxGrowthBytes=None,
                    failOnWarning=False, source="default", profileKey="default")
    if data is None:
        return settings
    settings["source"] = source
    profiles = data.get("profiles") if isinstance(data, dict) else None
    if not isinstance(profiles, dict):
        raise ValueError('Budget file must be a JSON object with a "profiles" object')
    for key in ("*", profile_path):
        if not key or key not in profiles:
            continue
        entry = profiles[key]
        if not isinstance(entry, dict):
            raise ValueError("Budget profile %s must be an object" % key)
        for name, value in entry.items():
            if name in ("maxDownloadBytes", "maxGrowthBytes"):
                settings[name] = _bytes_setting(value, key, name)
            elif name == "warnAtFraction":
                if isinstance(value, bool) or not isinstance(value, (int, float)) or not 0 < value <= 1:
                    raise ValueError("Budget %s.warnAtFraction must be greater than 0 and at most 1" % key)
                settings[name] = float(value)
            elif name == "failOnWarning":
                if not isinstance(value, bool):
                    raise ValueError("Budget %s.failOnWarning must be true or false" % key)
                settings[name] = value
            else:
                raise ValueError("Unknown budget key %s.%s" % (key, name))
        settings["profileKey"] = key
    return settings


def _mib(value):
    return "%.2f MiB" % (value / 1048576.0)


def _check(name, measured, limit, fraction, label):
    warn_at = int(limit * fraction)
    if measured is None:
        status, message = "fail", label + " could not be measured."
    elif measured > limit:
        status, message = "fail", "%s %s exceeds the limit of %s." % (label, _mib(measured), _mib(limit))
    elif measured >= warn_at:
        status, message = "warn", "%s %s is within the limit of %s but at or above the warning level of %s." % (label, _mib(measured), _mib(limit), _mib(warn_at))
    else:
        status, message = "pass", "%s %s is within the limit of %s." % (label, _mib(measured), _mib(limit))
    return dict(name=name, status=status, measured=measured, limit=limit, warnAt=warn_at, message=message)


def _skipped(name, limit, fraction, message):
    return dict(name=name, status="skipped", measured=None, limit=limit, warnAt=int(limit * fraction), message=message)


def budget(report, comparison, settings):
    """comparison is a diff() result or None when there is no comparable baseline."""
    web = report.get("platform") == "WebGL"
    download = rollup(report)["downloadBytes"]
    fraction = settings["warnAtFraction"]
    checks = []
    if settings["maxDownloadBytes"] is not None:
        limit = settings["maxDownloadBytes"]
        checks.append(_check("maxDownloadBytes", download if download >= 0 else None, limit, fraction, "Download size") if web
                      else _skipped("maxDownloadBytes", limit, fraction, "Download size is measured for WebGL builds only."))
    if settings["maxGrowthBytes"] is not None:
        limit = settings["maxGrowthBytes"]
        if not web:
            checks.append(_skipped("maxGrowthBytes", limit, fraction, "Download size is measured for WebGL builds only."))
        elif comparison is None:
            checks.append(_skipped("maxGrowthBytes", limit, fraction, "No comparable baseline build."))
        else:
            checks.append(_check("maxGrowthBytes", comparison["downloadDeltaBytes"], limit, fraction, "Download growth"))
    statuses = [c["status"] for c in checks]
    status = "fail" if "fail" in statuses else "warn" if "warn" in statuses else "pass"
    return dict(source=settings["source"], profileKey=settings["profileKey"], profilePath=report.get("profilePath", ""),
                maxDownloadBytes=settings["maxDownloadBytes"], warnAtFraction=settings["warnAtFraction"],
                maxGrowthBytes=settings["maxGrowthBytes"], failOnWarning=settings["failOnWarning"], status=status, checks=checks)


def budget_exit_code(result):
    if result["status"] == "fail":
        return EXIT_BUDGET_FAILED
    if result["status"] == "warn" and result["failOnWarning"]:
        return EXIT_BUDGET_WARNING
    return EXIT_OK


def find_baseline(report, report_path):
    """Newest earlier snapshot <buildId>-<ticks>.json beside report_path with another build id, same platform and profile."""
    candidates = []
    for path in Path(report_path).parent.glob("*-*.json"):
        ticks = path.stem.rsplit("-", 1)[-1]
        if ticks.isdigit():
            candidates.append((int(ticks), path))
    ended = report.get("buildEndedUtc")
    for _, path in sorted(candidates, reverse=True):
        if path.name.startswith(str(report.get("buildId")) + "-"):
            continue
        try:
            candidate = load(path)
        except (OSError, ValueError):
            continue
        if candidate.get("buildId") == report.get("buildId") or not comparable(candidate, report):
            continue
        if ended and candidate.get("buildEndedUtc") and _time(candidate["buildEndedUtc"]) > _time(ended):
            continue
        return path, candidate
    return None, None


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
    for name in ("largest", "suspicious", "unoptimized", "findings", "delta", "status", "summary", "diff", "budget"):
        command = commands.add_parser(name)
        if name in ("largest", "delta"):
            command.add_argument("--scope", choices=("assets", "outputs"), default="assets")
            command.add_argument("--metric", choices=METRICS, default=None)
            command.add_argument("--limit", type=int, default=20)
        if name == "largest":
            command.add_argument("--min-bytes", type=int, default=0)
        if name in ("suspicious", "findings"):
            command.add_argument("--code")
            command.add_argument("--severity", choices=("info", "warning", "error"))
        if name == "unoptimized":
            command.add_argument("--code", choices=UNOPTIMIZED_CODES)
            command.add_argument("--category", choices=CATEGORIES)
            command.add_argument("--limit", type=int, default=0, help="Largest N assets (default: all)")
            command.add_argument("--format", choices=("json", "text"), default="json",
                                 help="text prints one tab-separated line per asset instead of the JSON response")
        if name == "delta":
            command.add_argument("--before", type=Path, required=True)
        if name in ("diff", "budget"):
            command.add_argument("--before", type=Path, help="Baseline report (default: newest earlier comparable snapshot beside --report)")
        if name == "diff":
            command.add_argument("--limit", type=int, default=20)
        if name == "budget":
            command.add_argument("--budget", type=Path, help="Budget JSON (default: 30 MiB maxDownloadBytes, warn at 90%%)")
    args = parser.parse_args(argv)
    path = args.report or args.project / "BuildReports" / "WebGLOptimizer" / "latest-success.json"
    try:
        if args.command == "status" and not path.exists():
            result = dict(schemaVersion=1, stale=True, reasons=["No successful inventory exists."], latestAttempt=None)
        else:
            report = load(path)
            code = EXIT_OK
            if args.command == "status":
                result = status(report, path)
            elif args.command == "summary":
                result = summary(report)
            elif args.command in ("diff", "budget"):
                if args.before:
                    baseline_path, baseline = args.before, load(args.before)
                else:
                    baseline_path, baseline = find_baseline(report, path)
                if args.command == "diff":
                    if baseline is None:
                        raise ValueError("No comparable baseline snapshot found; pass --before")
                    result = dict(baselinePath=str(baseline_path), **diff(baseline, report, args.limit))
                else:
                    comparison = diff(baseline, report) if baseline is not None else None
                    data = None
                    if args.budget:
                        with args.budget.open(encoding="utf-8-sig") as stream:
                            data = json.load(stream)
                    settings = load_budget(data, str(args.budget) if args.budget else None, report.get("profilePath", ""))
                    result = budget(report, comparison, settings)
                    result["baselinePath"] = str(baseline_path) if baseline_path else None
                    code = budget_exit_code(result)
            elif args.command == "unoptimized":
                if args.limit < 0:
                    raise ValueError("--limit must be nonnegative")
                result = unoptimized(report, args.code, args.category)
                if args.limit:
                    result = result[:args.limit]
                if args.format == "text":
                    print(unoptimized_text(result))
                    return EXIT_OK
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
                result = findings(report, args.command == "suspicious", args.code, args.severity)
        print(json.dumps(dict(schemaVersion=1, command=args.command, report=str(path), result=result), indent=2))
        return code if args.command == "budget" else EXIT_OK
    except (OSError, ValueError, KeyError, TypeError) as exc:
        print(json.dumps(dict(schemaVersion=1, error=str(exc))), file=sys.stderr)
        return 2


if __name__ == "__main__":
    sys.exit(main())
