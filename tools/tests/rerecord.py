#!/usr/bin/env python3
"""rerecord.py — re-record pinned expectations, with an exact approved diff (FIXTURE-CONSOL-01 S1).

Contract (FIXTURE_CONSOL_01_PLAN_02 section 3), with the S1 FIX FIRST successor
(review R_FIXTURE_CONSOL_S1_13A88993_SONNET_01.md):
- Extraction is delegated to one registered extractor per pin kind. S1 ships the
  registry only. The real extractors (legacy digest or golden, verbatim) arrive with S3-S5.
  An unregistered kind is an error, never a guess.
- A change is any pin whose live value, leaf, generator or formula differs from the
  record. Each change entry carries every move (value, leaf, generator and formula
  pairs), so the approved diff and its digest cover everything that gets written.
- Canonical output: UTF-8, LF, sorted keys, sorted pin ids, two-space indent, trailing
  LF, NaN and Infinity rejected. Duplicate keys and duplicate pin ids are rejected.
- Canonical form includes pins sorted by id. --check exits 1 on FORMAT.
- --expect entries may come in any order; both sides are compared id-sorted, and the
  digest is taken over the id-sorted live diff.
- --apply refuses a manifest that is not already byte-canonical. Formatting is a
  separate reviewed step. A write would otherwise change rows outside the approved diff.
- --check is read-only. It prints each change with its cause class: yaml-leaf,
  generator-change, formula-change or unknown. Unknown is reported and never auto-accepted.
- --apply needs the reviewed exact diff, as --expect FILE or --expect-digest SHA256.
  Any drift from the live diff is refused. The plan is validated before any write, and
  the written file is re-planned to prove it records exactly what the extractors produce.
- Atomicity: temp file in the same directory, fsync, copy the old mode, re-check the
  manifest bytes, then os.replace. On any failure the old file survives.
- Paths: leaf files are repo-relative. Absolute paths and '..' are refused.
- Manifest and leaf files are JSON. YAML leaves are deferred to S3 (needs MiniYaml).

Usage:
  python tools/tests/rerecord.py --manifest PIN.json --check
  python tools/tests/rerecord.py --manifest PIN.json --apply --expect DIFF.json
  python tools/tests/rerecord.py --manifest PIN.json --apply --expect-digest SHA256

Exit codes: 0 nothing to change (check) or applied; 1 changes pending (check) or nothing
to write (apply); 2 error; 3 refused (drift, unknown cause, non-canonical file, race).
"""

from __future__ import annotations

import argparse
import copy
import glob
import hashlib
import json
import math
import os
import pathlib
import shutil
import sys
import tempfile
from dataclasses import dataclass
from typing import Callable

ROOT = pathlib.Path(__file__).resolve().parents[2]
TOOL_VERSION = "rerecord/1"
SCHEMA = 1

CAUSES = ("yaml-leaf", "generator-change", "formula-change", "unknown")

EXIT_OK = 0
EXIT_PENDING = 1
EXIT_ERROR = 2
EXIT_REFUSED = 3


class RerecordError(Exception):
    """A malformed manifest or input. Exits 2."""


class RefusedError(Exception):
    """The live state does not match the approved diff, or a rule forbids the write. Exits 3."""


@dataclass(frozen=True)
class Extractor:
    """One assertion kind. `compute(pin, root)` returns the live expected value as a string.

    `generator_version` and `formula_version` are code-side. A pin records the versions
    it was last recorded with, and a mismatch classifies the change.
    """

    kind: str
    generator_version: str
    formula_version: str
    compute: Callable[[dict, pathlib.Path], str]


def _reject_duplicates(pairs):
    out = {}
    for key, value in pairs:
        if key in out:
            raise RerecordError(f"duplicate JSON key: {key!r}")
        out[key] = value
    return out


def _reject_constant(name: str):
    raise RerecordError(f"non-JSON constant {name} is not allowed")


def parse_json_text(text: str, label: str):
    try:
        return json.loads(text, object_pairs_hook=_reject_duplicates, parse_constant=_reject_constant)
    except json.JSONDecodeError as exc:
        raise RerecordError(f"invalid JSON in {label}: {exc}") from exc


def read_raw(path: pathlib.Path) -> str:
    """The exact bytes as UTF-8 text. No newline translation, so a CRLF file stays visibly non-canonical."""
    try:
        return path.read_bytes().decode("utf-8")
    except (OSError, UnicodeDecodeError) as exc:
        raise RerecordError(f"cannot read {path}: {exc}") from exc


def load_json(path: pathlib.Path):
    return parse_json_text(read_raw(path), str(path))


def canonical_json(obj) -> str:
    """The one serialisation used for writes and for digests: sorted keys, LF, trailing newline."""
    return json.dumps(obj, sort_keys=True, indent=2, ensure_ascii=False, allow_nan=False) + "\n"


def canonical_manifest_text(doc: dict) -> str:
    """The canonical form of a validated manifest: canonical JSON with pins sorted by id.

    Sorting is part of canonical form (R1). Otherwise --apply would reorder rows that
    are outside the approved diff.
    """
    ordered = dict(doc)
    ordered["pins"] = sorted(doc["pins"], key=lambda p: p["id"])
    return canonical_json(ordered)


def render_golden(value: float, decimals: int) -> str:
    """Stable numeric rendering for numeric goldens: fixed decimals, no locale, no exponent."""
    if isinstance(value, bool) or not isinstance(value, (int, float)):
        raise RerecordError(f"golden value must be a number, got {value!r}")
    if not math.isfinite(value):
        raise RerecordError(f"golden value must be finite, got {value!r}")
    if decimals < 0:
        raise RerecordError("decimals must be >= 0")
    return f"{float(value):.{decimals}f}"


def _safe_relative(rel: str) -> None:
    posix = pathlib.PurePosixPath(rel)
    windows = pathlib.PureWindowsPath(rel)
    if posix.is_absolute() or windows.is_absolute() or windows.drive:
        raise RerecordError(f"leaf file must be repo-relative: {rel!r}")
    if ".." in posix.parts or ".." in windows.parts:
        raise RerecordError(f"leaf file must not contain '..': {rel!r}")


def validate_manifest(doc) -> list[dict]:
    if not isinstance(doc, dict) or doc.get("schema") != SCHEMA:
        raise RerecordError(f"manifest must be an object with \"schema\": {SCHEMA}")
    pins = doc.get("pins")
    if not isinstance(pins, list):
        raise RerecordError("manifest.pins must be a list")
    seen = set()
    for pin in pins:
        if not isinstance(pin, dict):
            raise RerecordError("each pin must be an object")
        for field in ("id", "kind", "expected", "generator", "formula"):
            if field not in pin:
                raise RerecordError(f"pin {pin.get('id', '?')!r} is missing {field!r}")
        pin_id = pin["id"]
        if not isinstance(pin_id, str) or not pin_id:
            raise RerecordError("pin id must be a non-empty string")
        if pin_id in seen:
            raise RerecordError(f"duplicate pin id: {pin_id!r}")
        seen.add(pin_id)
        for field in ("kind", "expected", "generator", "formula"):
            if not isinstance(pin[field], str):
                raise RerecordError(f"pin {pin_id!r}: {field} must be a string")
        if "leaf" in pin:
            leaf = pin["leaf"]
            if not isinstance(leaf, dict):
                raise RerecordError(f"pin {pin_id!r}: leaf must be an object")
            if not isinstance(leaf.get("file"), str):
                raise RerecordError(f"pin {pin_id!r}: leaf.file must be a string")
            _safe_relative(leaf["file"])
            path_keys = leaf.get("path")
            if not isinstance(path_keys, list) or not all(isinstance(k, str) for k in path_keys):
                raise RerecordError(f"pin {pin_id!r}: leaf.path must be a list of strings")
            if "recorded" not in leaf:
                raise RerecordError(f"pin {pin_id!r}: leaf.recorded is missing")
    return pins


def _read_leaf(leaf: dict, root: pathlib.Path):
    node = load_json(root / leaf["file"])
    for key in leaf["path"]:
        if not isinstance(node, dict) or key not in node:
            raise RerecordError(f"leaf path {leaf['path']!r} not found in {leaf['file']}")
        node = node[key]
    return node


def plan_changes(pins: list[dict], extractors: dict[str, Extractor], root: pathlib.Path) -> list[dict]:
    """Compute every change and its cause. Nothing is written here."""
    changes = []
    for pin in sorted(pins, key=lambda p: p["id"]):
        extractor = extractors.get(pin["kind"])
        if extractor is None:
            raise RerecordError(f"no extractor registered for kind {pin['kind']!r} (pin {pin['id']!r})")
        try:
            live = extractor.compute(pin, root)
        except Exception as exc:  # any extractor failure aborts the whole plan; nothing is written
            raise RerecordError(f"extractor {pin['kind']!r} failed for pin {pin['id']!r}: {exc}") from exc
        if not isinstance(live, str):
            raise RerecordError(f"extractor {pin['kind']!r} must return a string")

        leaf_diff = None
        leaf = pin.get("leaf")
        if leaf is not None:
            live_leaf = _read_leaf(leaf, root)
            if live_leaf != leaf["recorded"]:
                leaf_diff = {"before": leaf["recorded"], "after": live_leaf}

        value_moved = live != pin["expected"]
        generator_moved = extractor.generator_version != pin["generator"]
        formula_moved = extractor.formula_version != pin["formula"]
        if not (value_moved or leaf_diff is not None or generator_moved or formula_moved):
            continue

        if leaf_diff is not None:
            cause = "yaml-leaf"
        elif generator_moved:
            cause = "generator-change"
        elif formula_moved:
            cause = "formula-change"
        else:
            cause = "unknown"

        entry = {"id": pin["id"], "old": pin["expected"], "new": live, "cause": cause}
        if leaf_diff is not None:
            entry["leaf_diff"] = leaf_diff
        if generator_moved:
            entry["generator"] = [pin["generator"], extractor.generator_version]
        if formula_moved:
            entry["formula"] = [pin["formula"], extractor.formula_version]
        changes.append(entry)
    return changes


def diff_digest(changes: list[dict]) -> str:
    return hashlib.sha256(canonical_json(changes).encode("utf-8")).hexdigest()


def load_expected(path: pathlib.Path) -> list[dict]:
    doc = load_json(path)
    if not isinstance(doc, dict) or not isinstance(doc.get("changes"), list):
        raise RerecordError("expect file must be an object with a \"changes\" list")
    entries = doc["changes"]
    for entry in entries:
        if not isinstance(entry, dict) or not isinstance(entry.get("id"), str):
            raise RerecordError("each expect entry must be an object with a string id")
    return entries


def apply_changes(doc: dict, changes: list[dict], extractors: dict[str, Extractor]) -> dict:
    """Return a new manifest doc with only the changed rows updated and stamped."""
    new_doc = copy.deepcopy(doc)
    rows = {p["id"]: p for p in new_doc["pins"]}
    for change in changes:
        row = rows[change["id"]]
        extractor = extractors[row["kind"]]
        row["expected"] = change["new"]
        row["generator"] = extractor.generator_version
        row["formula"] = extractor.formula_version
        if "leaf" in row and "leaf_diff" in change:
            row["leaf"]["recorded"] = change["leaf_diff"]["after"]
        row["provenance"] = {"last_reason": change["cause"], "tool_version": TOOL_VERSION}
    new_doc["pins"] = sorted(new_doc["pins"], key=lambda p: p["id"])
    return new_doc


def write_atomic(path: pathlib.Path, text: str) -> None:
    """Write LF UTF-8 to a temp file in the same directory, keep the old mode, then replace.

    The old file survives any failure. The temp file is removed on any error.
    """
    fd, tmp = tempfile.mkstemp(dir=str(path.parent), prefix=path.name + ".", suffix=".tmp")
    try:
        with os.fdopen(fd, "w", encoding="utf-8", newline="\n") as handle:
            handle.write(text)
            handle.flush()
            os.fsync(handle.fileno())
        shutil.copymode(path, tmp)
        os.replace(tmp, path)
    except BaseException:
        try:
            os.unlink(tmp)
        except OSError:
            pass
        raise


def leftover_temp_files(manifest: pathlib.Path) -> list[str]:
    """Temp files a crashed run may have left. Reported, never deleted here."""
    return sorted(glob.glob(glob.escape(str(manifest)) + ".*.tmp"))


def run_check(manifest: pathlib.Path, extractors: dict[str, Extractor], root: pathlib.Path, out) -> int:
    raw = read_raw(manifest)
    doc = parse_json_text(raw, str(manifest))
    pins = validate_manifest(doc)
    format_ok = raw == canonical_manifest_text(doc)
    if not format_ok:
        print("FORMAT: manifest is not byte-canonical; --apply will refuse until it is formatted", file=out)
    for leftover in leftover_temp_files(manifest):
        print(f"WARNING: leftover temp file from an earlier crash: {leftover}", file=out)
    changes = plan_changes(pins, extractors, root)
    for change in changes:
        line = f"{change['id']}\t{change['old']}\t{change['new']}\t{change['cause']}"
        if change["cause"] == "unknown":
            line += "\tUNKNOWN (blocked from --apply)"
        if "leaf_diff" in change:
            line += f"\tleaf {change['leaf_diff']['before']!r} -> {change['leaf_diff']['after']!r}"
        if "generator" in change:
            line += f"\tgenerator {change['generator'][0]} -> {change['generator'][1]}"
        if "formula" in change:
            line += f"\tformula {change['formula'][0]} -> {change['formula'][1]}"
        print(line, file=out)
    print(f"changes: {len(changes)}  digest: {diff_digest(changes)}", file=out)
    return EXIT_PENDING if (changes or not format_ok) else EXIT_OK


def run_apply(manifest: pathlib.Path, extractors: dict[str, Extractor], root: pathlib.Path,
              expect: pathlib.Path | None, expect_digest: str | None, out) -> int:
    if (expect is None) == (expect_digest is None):
        raise RerecordError("--apply needs exactly one of --expect FILE or --expect-digest SHA256")
    raw = read_raw(manifest)
    doc = parse_json_text(raw, str(manifest))
    pins = validate_manifest(doc)
    if raw != canonical_manifest_text(doc):
        raise RefusedError("manifest is not byte-canonical; format it in a separate reviewed step first")

    changes = plan_changes(pins, extractors, root)
    if any(c["cause"] == "unknown" for c in changes):
        ids = [c["id"] for c in changes if c["cause"] == "unknown"]
        raise RefusedError(f"unknown-cause pins are never auto-accepted: {ids}")

    if expect is not None:
        if changes != sorted(load_expected(expect), key=lambda c: c["id"]):
            raise RefusedError("live diff does not match the approved --expect diff (drift)")
    elif diff_digest(changes) != expect_digest.lower():
        raise RefusedError("live diff digest does not match --expect-digest")

    if not changes:
        print("no changes; nothing written", file=out)
        return EXIT_PENDING

    new_doc = apply_changes(doc, changes, extractors)
    new_pins = validate_manifest(new_doc)
    if plan_changes(new_pins, extractors, root):
        raise RefusedError("re-plan of the new document still shows changes; the write would not match the extractors")

    if read_raw(manifest) != raw:
        raise RefusedError("manifest changed on disk since it was read; nothing written")

    write_atomic(manifest, canonical_json(new_doc))
    print(f"applied {len(changes)} change(s)", file=out)
    return EXIT_OK


def main(argv: list[str] | None = None, extractors: dict[str, Extractor] | None = None,
         root: pathlib.Path | None = None, out=None) -> int:
    out = out if out is not None else sys.stdout
    parser = argparse.ArgumentParser(description="Re-record pinned expectations with an exact approved diff.")
    parser.add_argument("--manifest", required=True, type=pathlib.Path)
    mode = parser.add_mutually_exclusive_group(required=True)
    mode.add_argument("--check", action="store_true")
    mode.add_argument("--apply", action="store_true")
    parser.add_argument("--expect", type=pathlib.Path)
    parser.add_argument("--expect-digest")
    args = parser.parse_args(argv)

    use_root = root if root is not None else ROOT
    use_extractors = extractors if extractors is not None else {}
    manifest = args.manifest if args.manifest.is_absolute() else use_root / args.manifest
    try:
        if args.check:
            if args.expect or args.expect_digest:
                raise RerecordError("--check takes no --expect options")
            return run_check(manifest, use_extractors, use_root, out)
        return run_apply(manifest, use_extractors, use_root, args.expect, args.expect_digest, out)
    except RefusedError as exc:
        print(f"REFUSED: {exc}", file=sys.stderr)
        return EXIT_REFUSED
    except RerecordError as exc:
        print(f"ERROR: {exc}", file=sys.stderr)
        return EXIT_ERROR
    except OSError as exc:
        print(f"ERROR: file system: {exc}", file=sys.stderr)
        return EXIT_ERROR


if __name__ == "__main__":
    sys.exit(main())
