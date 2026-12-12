#!/usr/bin/env python3
"""rerecord.py — re-record pinned expectations, with an exact approved diff (FIXTURE-CONSOL-01 S1).

Contract (FIXTURE_CONSOL_01_PLAN_02 section 3):
- Extraction is delegated to one registered extractor per pin kind. Each extractor
  reuses the legacy digest or golden function verbatim. S1 ships the engine only;
  the real extractors arrive with S3-S5. Until then every kind must be registered
  by the caller, and an unregistered kind is an error, never a guess.
- Canonical output: UTF-8, LF, sorted keys, sorted pin ids, two-space indent.
  Duplicate keys are rejected at JSON load. Two --apply runs on the same inputs are
  byte-identical.
- --check is strictly read-only. It prints each changed pin with its old value, new
  value and cause class: yaml-leaf, generator-change, formula-change or unknown.
  Unknown is reported and never auto-accepted.
- --apply requires the reviewed exact diff, either as --expect FILE or as
  --expect-digest SHA256. The live diff must match it exactly, or the write is refused.
  A ticket and a non-empty diff alone never authorise a write. Provenance stamps
  (last_reason, tool_version) are written only on changed rows.
- Atomicity: the whole plan is computed and validated before anything is written.
  The new manifest goes to a temp file in the same directory, then os.replace. On any
  error the old file is left untouched.
- Manifest and leaf files are JSON. YAML leaves are deferred to S3, which needs the
  repo's MiniYaml reader.

Usage:
  python tools/tests/rerecord.py --manifest PIN.json --check
  python tools/tests/rerecord.py --manifest PIN.json --apply --expect DIFF.json
  python tools/tests/rerecord.py --manifest PIN.json --apply --expect-digest SHA256

Exit codes: 0 nothing to change, or applied; 1 changes pending (check) or nothing
written (apply with no changes); 2 error; 3 refused (drift, unknown cause, digest mismatch).
"""

from __future__ import annotations

import argparse
import hashlib
import json
import math
import os
import pathlib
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
    """The live state does not match the approved diff, or a cause is unknown. Exits 3."""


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


def load_json(path: pathlib.Path):
    try:
        text = path.read_text(encoding="utf-8")
    except (OSError, UnicodeDecodeError) as exc:
        raise RerecordError(f"cannot read {path}: {exc}") from exc
    try:
        return json.loads(text, object_pairs_hook=_reject_duplicates)
    except json.JSONDecodeError as exc:
        raise RerecordError(f"invalid JSON in {path}: {exc}") from exc


def canonical_json(obj) -> str:
    """The one serialisation used for writes and for digests: sorted keys, LF, trailing newline."""
    return json.dumps(obj, sort_keys=True, indent=2, ensure_ascii=False) + "\n"


def render_golden(value: float, decimals: int) -> str:
    """Stable numeric rendering for numeric goldens: fixed decimals, no locale, no exponent."""
    if isinstance(value, bool) or not isinstance(value, (int, float)):
        raise RerecordError(f"golden value must be a number, got {value!r}")
    if not math.isfinite(value):
        raise RerecordError(f"golden value must be finite, got {value!r}")
    if decimals < 0:
        raise RerecordError("decimals must be >= 0")
    return f"{float(value):.{decimals}f}"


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
        if not isinstance(pin["id"], str) or not pin["id"]:
            raise RerecordError("pin id must be a non-empty string")
        if pin["id"] in seen:
            raise RerecordError(f"duplicate pin id: {pin['id']!r}")
        seen.add(pin["id"])
        if not isinstance(pin["expected"], str):
            raise RerecordError(f"pin {pin['id']!r}: expected must be a string")
    return pins


def _read_leaf(leaf: dict, root: pathlib.Path):
    rel = leaf.get("file")
    path_keys = leaf.get("path")
    if not isinstance(rel, str) or not isinstance(path_keys, list):
        raise RerecordError("leaf needs a file string and a path list")
    node = load_json(root / rel)
    for key in path_keys:
        if not isinstance(node, dict) or key not in node:
            raise RerecordError(f"leaf path {path_keys!r} not found in {rel}")
        node = node[key]
    return node


def plan_changes(pins: list[dict], extractors: dict[str, Extractor], root: pathlib.Path) -> list[dict]:
    """Compute every changed pin and its cause. Nothing is written here."""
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
            if live_leaf != leaf.get("recorded"):
                leaf_diff = {"before": leaf.get("recorded"), "after": live_leaf}

        if live == pin["expected"] and leaf_diff is None:
            continue

        if leaf_diff is not None:
            cause = "yaml-leaf"
        elif extractor.generator_version != pin["generator"]:
            cause = "generator-change"
        elif extractor.formula_version != pin["formula"]:
            cause = "formula-change"
        else:
            cause = "unknown"

        entry = {"id": pin["id"], "old": pin["expected"], "new": live, "cause": cause}
        if leaf_diff is not None:
            entry["leaf_diff"] = leaf_diff
        changes.append(entry)
    return changes


def diff_digest(changes: list[dict]) -> str:
    return hashlib.sha256(canonical_json(changes).encode("utf-8")).hexdigest()


def load_expected(path: pathlib.Path) -> list[dict]:
    doc = load_json(path)
    if not isinstance(doc, dict) or not isinstance(doc.get("changes"), list):
        raise RerecordError("expect file must be an object with a \"changes\" list")
    return doc["changes"]


def apply_changes(doc: dict, pins: list[dict], changes: list[dict], extractors: dict[str, Extractor], root: pathlib.Path) -> dict:
    """Return a new manifest doc with only the changed rows updated and stamped."""
    by_id = {p["id"]: p for p in pins}
    new_doc = json.loads(canonical_json(doc), object_pairs_hook=_reject_duplicates)
    new_by_id = {p["id"]: p for p in new_doc["pins"]}
    for change in changes:
        pin = by_id[change["id"]]
        extractor = extractors[pin["kind"]]
        row = new_by_id[pin["id"]]
        row["expected"] = change["new"]
        row["generator"] = extractor.generator_version
        row["formula"] = extractor.formula_version
        if "leaf" in row and "leaf_diff" in change:
            row["leaf"]["recorded"] = change["leaf_diff"]["after"]
        row["provenance"] = {"last_reason": change["cause"], "tool_version": TOOL_VERSION}
    new_doc["pins"] = sorted(new_doc["pins"], key=lambda p: p["id"])
    return new_doc


def write_atomic(path: pathlib.Path, text: str) -> None:
    """Write LF UTF-8 to a temp file in the same directory, then replace. The old file survives any failure."""
    fd, tmp = tempfile.mkstemp(dir=str(path.parent), prefix=path.name + ".", suffix=".tmp")
    try:
        with os.fdopen(fd, "w", encoding="utf-8", newline="\n") as handle:
            handle.write(text)
            handle.flush()
            os.fsync(handle.fileno())
        os.replace(tmp, path)
    except BaseException:
        try:
            os.unlink(tmp)
        except OSError:
            pass
        raise


def run_check(manifest: pathlib.Path, extractors: dict[str, Extractor], root: pathlib.Path, out) -> int:
    doc = load_json(manifest)
    pins = validate_manifest(doc)
    changes = plan_changes(pins, extractors, root)
    for change in changes:
        line = f"{change['id']}\t{change['old']}\t{change['new']}\t{change['cause']}"
        if change["cause"] == "unknown":
            line += "\tUNKNOWN (blocked from --apply)"
        if "leaf_diff" in change:
            line += f"\tleaf {change['leaf_diff']['before']!r} -> {change['leaf_diff']['after']!r}"
        print(line, file=out)
    print(f"changes: {len(changes)}  digest: {diff_digest(changes)}", file=out)
    return EXIT_PENDING if changes else EXIT_OK


def run_apply(manifest: pathlib.Path, extractors: dict[str, Extractor], root: pathlib.Path,
              expect: pathlib.Path | None, expect_digest: str | None, out) -> int:
    if (expect is None) == (expect_digest is None):
        raise RerecordError("--apply needs exactly one of --expect FILE or --expect-digest SHA256")
    doc = load_json(manifest)
    pins = validate_manifest(doc)
    changes = plan_changes(pins, extractors, root)

    if any(c["cause"] == "unknown" for c in changes):
        ids = [c["id"] for c in changes if c["cause"] == "unknown"]
        raise RefusedError(f"unknown-cause pins are never auto-accepted: {ids}")

    if expect is not None:
        if changes != load_expected(expect):
            raise RefusedError("live diff does not match the approved --expect diff (drift)")
    elif diff_digest(changes) != expect_digest.lower():
        raise RefusedError("live diff digest does not match --expect-digest")

    if not changes:
        print("no changes; nothing written", file=out)
        return EXIT_PENDING

    new_doc = apply_changes(doc, pins, changes, extractors, root)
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


if __name__ == "__main__":
    sys.exit(main())
