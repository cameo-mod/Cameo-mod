#!/usr/bin/env python3
"""audit_armor_upgrade_harm.py — the ARMOR PLATING layer's invariants.

AreaDamageWarhead.VersusFrom combines the class modifiers first, then multiplies
by the active plating percentage. A missing plating row leaves class damage
unchanged. A value above 100 is an intended vulnerability to that damage type.

Check the main AreaDamage class tables, including hand-tuned and unsuffixed
families. Separate percentage damage, auxiliary SpreadDamage chips and flat
slices without class tables are outside this audit. The three checks cover
plating completeness, column means and the counter/exposure cycle.
"""
from __future__ import annotations

import pathlib
import re
import statistics
import sys

ROOT = pathlib.Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "tools" / "balance"))

if hasattr(sys.stdout, "reconfigure"):
    sys.stdout.reconfigure(encoding="utf-8")

HEADER = re.compile(r"^\^Warhead_\w+:$")

# The plating taxonomy and its target column mean, read from the generator so this file
# cannot drift from what actually ships. `Shield` is NOT a plating: it is a layer of its
# own, already selected in yaml via `!shielded`.
import gen_weapon_template as _gen  # noqa: E402

PLATINGS = tuple(_gen.PLATING_CYCLE)
TARGET_MEAN = _gen.PLATING_TARGET_MEAN

# Only these deliberately flat slices can omit the entire class table.
FLAT_SLICES = {
    ("^Warhead_TankBusterBeam_Unscoped_Flat", "Warhead@TankBusterBeamUnscoped"),
    ("^Warhead_CabalLaser_GroundSlice", "Warhead@CabalLaserGround"),
    ("^Warhead_ProtonLaser_GroundSlice", "Warhead@ProtonLaserGround"),
}


def templates(text: str):
    """Read each primary AreaDamage table without leaking into the next weapon."""
    name = None
    primary = versus = False
    out = []
    for raw in text.splitlines():
        line = raw.partition("#")[0].rstrip()
        if not line:
            continue
        depth = len(line) - len(line.lstrip("\t"))
        key, _, value = line.strip().partition(":")
        if depth == 0:
            name = key if HEADER.fullmatch(line) else None
            primary = versus = False
        elif name and depth == 1:
            primary = key.startswith("Warhead@") and value.strip() == "AreaDamage" and not key.endswith(
                ("_ExtraDamage", "_FriendlyFire", "_Percentage"))
            versus = False
            if primary:
                rows = {}
                flat = (name, key) in FLAT_SLICES
                if not flat:
                    out.append((name, rows))
        elif name and primary and depth == 2:
            versus = key == "Versus"
            if versus and flat:
                out.append((name, rows))
        elif versus and depth == 3 and key in PLATINGS:
            if key in rows:
                raise ValueError(f"{name} repeats {key}")
            rows[key] = int(value)
    return out


def main() -> int:
    path = ROOT / "mods" / "cameo" / "weapons" / "weapons.yaml"
    found = templates(path.read_text(encoding="utf-8"))
    if not found:
        raise ValueError("No primary AreaDamage tables found")

    print("# Armor plating coverage")
    print()
    print(f"Checked **{len(found)}** primary AreaDamage tables against **{len(PLATINGS)}** platings.")
    print()

    gaps = [(n, p) for n, r in found for p in PLATINGS if p not in r]
    means = {p: [r[p] for _n, r in found if p in r] for p in PLATINGS}
    no_counter, no_exposure = [], []
    for n, r in found:
        vals = [r[p] for p in PLATINGS if p in r]
        if not vals:
            continue
        if min(vals) >= TARGET_MEAN:
            no_counter.append((n, min(vals)))
        if max(vals) <= TARGET_MEAN:
            no_exposure.append((n, max(vals)))

    failed = 0

    print("## I1 — no gaps (a missing row leaves class damage unchanged)")
    print()
    if gaps:
        failed = 1
        print(f"**FAIL — {len(gaps)} missing plating row(s).** A plated unit hit by one of")
        print("these weapons receives no modifier from the missing plating.")
        print()
        print("| template | missing plating |")
        print("|---|---|")
        for n, p in gaps[:40]:
            print(f"| `{n}` | `{p}` |")
        if len(gaps) > 40:
            print(f"\n_... and {len(gaps) - 40} more._")
    else:
        print("_clean_ — every template carries a row for every plating.")
    print()

    print(f"## I2 — the column law (every plating averages {TARGET_MEAN:g} "
          f"across all templates)")
    print()
    print("| plating | mean | min | max |")
    print("|---|--:|--:|--:|")
    for p in PLATINGS:
        v = means[p]
        if not v:
            continue
        mean = statistics.fmean(v)
        flag = "" if abs(mean - TARGET_MEAN) <= 1.0 else " ⚠"
        if abs(mean - TARGET_MEAN) > 1.0:
            failed = 1
        print(f"| `{p}` | **{mean:.2f}**{flag} | {min(v)} | {max(v)} |")
    print()

    print("## I3 — closure (every family has a counter and an exposure)")
    print()
    if no_counter or no_exposure:
        failed = 1
        for n, v in no_counter:
            print(f"- **FAIL** `{n}` has no counter — its lowest plating row is {v}.")
        for n, v in no_exposure:
            print(f"- **FAIL** `{n}` has no exposure — its highest plating row is {v}.")
    else:
        print("_clean_ — every family is countered by at least one plating and beats "
              "at least one.")
    print()

    if failed:
        print("Fix: `docs/design/ARMOR_LAYERS.md` §F/§G. The plating columns "
              "are generated by `gen_weapon_template.plating_rows` — check the "
              "composition table and hand-tuned rows.")
    return failed


if __name__ == "__main__":
    raise SystemExit(main())
