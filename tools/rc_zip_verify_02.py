#!/usr/bin/env python3
"""RC-ZIP-VERIFY-02: independent gate on a release zip. Stdlib only; reads the zip directory, never extracts.

Successor to rc_zip_verify_01.py (0ca96a20, pinned, not edited). Orchestrator ruling: the test-tool name rule
applies ONLY to *.dll, *.exe, *.deps.json, *.runtimeconfig.json and .msCoverage* files. *.pdb stays forbidden
everywhere by extension (FORBIDDEN_EXT). Game assets are never rejected by name. Every other rule is unchanged.

Usage: python -I rc_zip_verify_02.py <zip>
Exit 0 = PASS, 2 = FAIL (a forbidden entry, or a required entry missing), 1 = usage or unreadable zip.
"""
import re
import sys
import zipfile
from collections import defaultdict

FORBIDDEN_DIRS = {"tools", ".claude", ".devin", ".git", ".github", ".pytest_cache", ".vscode", ".windsurf",
                  "results", "__pycache__"}
FORBIDDEN_EXT = (".py", ".pdb", ".jsonl", ".log")
# Name rule: applies to these binaries and metadata files only (ruling, RC-ZIP-VERIFY-02 + pdb correction).
NAME_RULE_PARTS = ("test", "xunit", "nunit", "moq", "coverlet", "testplatform")
BINARY_EXT = (".dll", ".exe", ".deps.json", ".runtimeconfig.json")
BINARY_MARK = ".mscoverage"  # matches .msCoverage* metadata (compared lowercase)
# Explicit exceptions to the name rule: lowercase path -> reason. Each entry is printed in the report.
NAME_RULE_ALLOWLIST = {
    "mods/cameo/sequences/test.yaml":
        "unused asset: its reference is commented out at mods/cameo/mod.yaml:326 (the game never loads it); "
        "also shipped by the official packaging",
}
DEV_RULES_RE = re.compile(r"^mods/[^/]+/rules/dev(/|$)", re.IGNORECASE)
REQUIRED_FILES = ("launch-game.cmd", "mod.config", "engine/bin/OpenRA.exe")
REQUIRED_PREFIXES = ("engine/glsl/",)
TOP_N = 10


def is_name_rule_binary(base: str) -> bool:
    """True for a binary or binary metadata file (base name, lowercase)."""
    return base.endswith(BINARY_EXT) or BINARY_MARK in base


def violations_for(name: str, is_dir: bool) -> list[str]:
    """Reasons this entry is forbidden. Paths use forward slashes; a trailing slash marks a directory."""
    parts = [p for p in name.rstrip("/").split("/") if p]
    dir_parts = parts if is_dir else parts[:-1]
    reasons = []
    for d in dir_parts:
        if d.lower() in {x.lower() for x in FORBIDDEN_DIRS}:
            reasons.append(f"forbidden folder '{d}'")
        elif d.startswith("."):
            reasons.append(f"dot-folder '{d}'")
        if d.lower() == "cameo-dev" or d.lower().startswith("openra.mods.cameo.dev"):
            reasons.append(f"dev folder '{d}'")
    if DEV_RULES_RE.match(name):
        reasons.append("mods/*/rules/dev")
    if not is_dir and parts:
        base = parts[-1].lower()
        if base.endswith(FORBIDDEN_EXT):
            reasons.append(f"forbidden extension ({base.rsplit('.', 1)[-1]})")
        if is_name_rule_binary(base) and name.lower() not in NAME_RULE_ALLOWLIST:
            for part in NAME_RULE_PARTS:
                if part in base:
                    reasons.append(f"test-tool name contains '{part}'")
    return reasons


def main(argv: list[str]) -> int:
    if len(argv) != 2:
        print("usage: rc_zip_verify_02.py <zip>", file=sys.stderr)
        return 1
    try:
        zf = zipfile.ZipFile(argv[1], "r")
    except (OSError, zipfile.BadZipFile) as e:
        print(f"unreadable zip: {e}", file=sys.stderr)
        return 1

    infos = zf.infolist()  # directory listing only; no entry is read or extracted
    files = [i for i in infos if not i.filename.endswith("/")]
    dirs = [i for i in infos if i.filename.endswith("/")]
    names = {i.filename.replace("\\", "/") for i in infos}
    lower_names = {n.lower() for n in names}

    violations = []  # one entry per forbidden path, with every reason it matched
    for info in infos:
        name = info.filename.replace("\\", "/")
        reasons = violations_for(name, info.filename.endswith("/"))
        if reasons:
            violations.append(("; ".join(dict.fromkeys(reasons)), name))

    missing = [f for f in REQUIRED_FILES if f not in names]
    for prefix in REQUIRED_PREFIXES:
        if not any(n.startswith(prefix) for n in names):
            missing.append(prefix.rstrip("/") + "/ (any entry)")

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
    print("name rule (test-tool names): *.dll *.exe *.deps.json *.runtimeconfig.json *.msCoverage* only; "
          "game assets never rejected by name")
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
