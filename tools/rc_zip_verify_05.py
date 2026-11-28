#!/usr/bin/env python3
"""RC-ZIP-VERIFY-04: independent gate on a release zip. Stdlib only; reads the zip directory, never extracts.

Successor to rc_zip_verify_04.py (7bdc3fa4, script 04950892, not edited). Changes in 05 (FIX_STATIC by Sol):
  - engine/mods allowlist is case-insensitive (Engine/Mods/RA/mod.yaml is rejected), and ambiguous path
    components (empty, '.', '..', trailing space or dot, ':') are rejected before any allowlist check.

Changes carried over from 04:
  - test-tool name rule: *.dll, *.exe, *.dll.config, *.exe.config, *.deps.json, *.runtimeconfig.json and
    .msCoverage* only (Orchestrator ruling). *.pdb is forbidden everywhere by extension. Game assets are never
    rejected by name. Allowlist: mods/cameo/sequences/test.yaml (reason printed).
  - DEV assembly: any file whose name starts with OpenRA.Mods.Cameo.Dev is forbidden, wherever it sits.
  - engine subtree allowlist (engine/mods/...): only common, common-content, and cnc/fluent and ts/fluent.
    The full ra, d2k, cnc-content, ts-content and all trees are rejected.
  - required actual runtime files: a required prefix must hold at least one FILE entry. An empty directory
    entry does not count (a zip with only launcher, config, exe and an empty engine/glsl/ is FAIL).
  - required exact files now include mods/cameo/mod.yaml.

Usage: python -I rc_zip_verify_04.py <zip>
Exit 0 = PASS, 2 = FAIL (a forbidden entry, or a required entry missing), 1 = usage or unreadable zip.
"""
import re
import sys
import zipfile
from collections import defaultdict

FORBIDDEN_DIRS = {"tools", ".claude", ".devin", ".git", ".github", ".pytest_cache", ".vscode", ".windsurf",
                  "results", "__pycache__"}
FORBIDDEN_EXT = (".py", ".pdb", ".jsonl", ".log")
NAME_RULE_PARTS = ("test", "xunit", "nunit", "moq", "coverlet", "testplatform")
BINARY_EXT = (".dll", ".exe", ".dll.config", ".exe.config", ".deps.json", ".runtimeconfig.json")
BINARY_MARK = ".mscoverage"  # .msCoverage* metadata (compared lowercase)
NAME_RULE_ALLOWLIST = {
    "mods/cameo/sequences/test.yaml":
        "unused asset: its reference is commented out at mods/cameo/mod.yaml:326 (the game never loads it); "
        "also shipped by the official packaging",
}
DEV_ASSEMBLY_PREFIX = "openra.mods.cameo.dev"
DEV_RULES_RE = re.compile(r"^mods/[^/]+/rules/dev(/|$)", re.IGNORECASE)
# Engine subtree allowlist. Release files under engine/mods/ must sit under one of these prefixes.
ENGINE_MODS_ALLOWED = ("engine/mods/common/", "engine/mods/common-content/",
                       "engine/mods/cnc/fluent/", "engine/mods/ts/fluent/")
# Directory entries that are only containers on the way to an allowed prefix.
ENGINE_MODS_CONTAINERS = {"engine/mods", "engine/mods/cnc", "engine/mods/ts"}
REQUIRED_FILES = ("launch-game.cmd", "mod.config", "engine/bin/OpenRA.exe", "mods/cameo/mod.yaml",
                  "engine/bin/OpenRA.Game.dll", "engine/bin/OpenRA.Mods.Cameo.dll")
# Each prefix must hold at least one FILE entry (shaders, common, common-content, fluent, Cameo rules and bits).
REQUIRED_FILE_PREFIXES = ("engine/glsl/", "engine/mods/common/", "engine/mods/common-content/",
                          "engine/mods/common/fluent/", "engine/mods/cnc/fluent/", "engine/mods/ts/fluent/",
                          "mods/cameo/rules/", "mods/cameo/bits/")
TOP_N = 10


def is_name_rule_binary(base: str) -> bool:
    """True for a binary or binary metadata file (base name, lowercase)."""
    return base.endswith(BINARY_EXT) or BINARY_MARK in base


def ambiguous_reason(name: str) -> str | None:
    """Reason a path has a component that could be read two ways (Windows or zip tools), or None.

    Empty segments (a double slash), '.' and '..' are rejected, and so are components that Windows strips or
    reads as a drive or stream: a trailing space or dot, or a colon. Checked before any allowlist comparison.
    """
    segs = name.split("/")
    if name.endswith("/"):
        segs = segs[:-1]  # the directory marker is not a component
    for s in segs:
        if s in ("", ".", ".."):
            return f"ambiguous path component '{s}'"
        if s != s.rstrip(" ."):
            return f"ambiguous trailing space or dot in '{s}'"
        if ":" in s:
            return f"ambiguous ':' in '{s}'"
    return None


def engine_mods_reason(name: str, is_dir: bool) -> str | None:
    """Reason a path under engine/mods is outside the release allowlist, or None.

    The comparison is case-insensitive: Windows treats Engine/Mods/RA and engine/mods/ra as one path.
    """
    low = name.lower()
    if low != "engine/mods" and not low.startswith("engine/mods/"):
        return None
    path = low.rstrip("/")
    if is_dir and path in ENGINE_MODS_CONTAINERS:
        return None
    probe = path + ("/" if is_dir else "")
    if any(probe.startswith(p) for p in ENGINE_MODS_ALLOWED):
        return None
    return f"engine/mods subtree not in release allowlist ({probe})"


def violations_for(name: str, is_dir: bool) -> list[str]:
    """Reasons this entry is forbidden. Paths use forward slashes; a trailing slash marks a directory."""
    parts = [p for p in name.rstrip("/").split("/") if p]
    dir_parts = parts if is_dir else parts[:-1]
    reasons = []
    amb = ambiguous_reason(name)
    if amb:
        reasons.append(amb)
    for d in dir_parts:
        if d.lower() in {x.lower() for x in FORBIDDEN_DIRS}:
            reasons.append(f"forbidden folder '{d}'")
        elif d.startswith("."):
            reasons.append(f"dot-folder '{d}'")
        if d.lower() == "cameo-dev" or d.lower().startswith("openra.mods.cameo.dev"):
            reasons.append(f"dev folder '{d}'")
    if DEV_RULES_RE.match(name):
        reasons.append("mods/*/rules/dev")
    engine_reason = engine_mods_reason(name, is_dir)
    if engine_reason:
        reasons.append(engine_reason)
    if not is_dir and parts:
        base = parts[-1].lower()
        if base.startswith(DEV_ASSEMBLY_PREFIX) or base.endswith(".dev.dll"):
            reasons.append(f"dev assembly '{parts[-1]}'")
        if base.endswith(FORBIDDEN_EXT):
            reasons.append(f"forbidden extension ({base.rsplit('.', 1)[-1]})")
        if is_name_rule_binary(base) and name.lower() not in NAME_RULE_ALLOWLIST:
            for part in NAME_RULE_PARTS:
                if part in base:
                    reasons.append(f"test-tool name contains '{part}'")
    return reasons


def missing_required(file_names: set[str]) -> list[str]:
    """Missing required entries. file_names holds FILE entries only; directory entries never satisfy a prefix."""
    missing = [f for f in REQUIRED_FILES if f not in file_names]
    for prefix in REQUIRED_FILE_PREFIXES:
        if not any(f.startswith(prefix) for f in file_names):
            missing.append(prefix + " (at least one file entry)")
    return missing


def main(argv: list[str]) -> int:
    if len(argv) != 2:
        print("usage: rc_zip_verify_05.py <zip>", file=sys.stderr)
        return 1
    try:
        zf = zipfile.ZipFile(argv[1], "r")
    except (OSError, zipfile.BadZipFile) as e:
        print(f"unreadable zip: {e}", file=sys.stderr)
        return 1

    infos = zf.infolist()  # directory listing only; no entry is read or extracted
    files = [i for i in infos if not i.filename.endswith("/")]
    dirs = [i for i in infos if i.filename.endswith("/")]
    file_names = {i.filename.replace("\\", "/") for i in files}
    lower_names = {i.filename.replace("\\", "/").lower() for i in infos}

    violations = []  # one entry per forbidden path, with every reason it matched
    for info in infos:
        name = info.filename.replace("\\", "/")
        reasons = violations_for(name, info.filename.endswith("/"))
        if reasons:
            violations.append(("; ".join(dict.fromkeys(reasons)), name))

    missing = missing_required(file_names)

    total = sum(i.file_size for i in files)
    dir_size = defaultdict(int)
    for info in files:
        parts = info.filename.replace("\\", "/").split("/")[:-1]
        for k in range(1, len(parts) + 1):
            dir_size["/".join(parts[:k])] += info.file_size
    top = sorted(dir_size.items(), key=lambda kv: kv[1], reverse=True)[:TOP_N]

    print(f"entries: {len(infos)} (files {len(files)}, dirs {len(dirs)})")
    print(f"total size of files (uncompressed): {total} bytes ({total / (1024 * 1024):.1f} MiB)")
    print(f"top {TOP_N} dirs by size (cumulative, files underneath):")
    for path, size in top:
        print(f"  {size:>14}  {path}")
    print("name rule (test-tool names): *.dll *.exe *.dll.config *.exe.config *.deps.json *.runtimeconfig.json "
          "*.msCoverage* only; game assets never rejected by name; *.pdb forbidden by extension")
    print("engine/mods allowlist: common, common-content, cnc/fluent, ts/fluent")
    for path, reason in NAME_RULE_ALLOWLIST.items():
        present = "present" if path in lower_names else "absent"
        print(f"  name-rule allowlist: {path} ({present} in zip) - {reason}")
    print(f"forbidden entries (paths): {len(violations)}")
    for reason, name in violations[:200]:
        print(f"  FORBIDDEN [{reason}] {name}")
    if len(violations) > 200:
        print(f"  ... {len(violations) - 200} more not shown")
    print(f"required entries missing: {missing if missing else 'none'}")

    ok = not violations and not missing
    print("RESULT: PASS" if ok else "RESULT: FAIL")
    return 0 if ok else 2


if __name__ == "__main__":
    sys.exit(main(sys.argv))
