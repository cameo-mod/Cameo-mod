#!/usr/bin/env python3
"""CONSOLIDATE-03 P3 (b), ex_ref_trace (Opus 11-26): the expansion-refinery trace, scored from the DEV player-event logs. READ-ONLY, DEV logs only, no game code and no behaviour.

designer-expansion-refinery (user 11-22/11-24): after an MCV deploys a new yard, the refinery is the VERY NEXT building start, placed at THAT field. The smoke gate: at most ONE
other building starts between the deploy and the refinery start, and the refinery stands at the new yard's field. This reads the existing rows of cameo-ai-players-*.jsonl:

  conyard_deployed   the yard (cell "x,y"); the first one of a seat is taken as its base (a seat that starts with a pre-placed yard and emits no row would lose its first expansion),
                     every later one as an expansion (an MCV-REBUILD redeploy after a base loss is counted as one too)
  bb_pick            every admitted building start (stage S2ExpansionRefinery / S7RefineryPerField name a refinery start; the actor of those is a refinery type)
  bb_refinery_held   the gate label while the wanted refinery was held (adequate, unsafe_*, economy_*, ...)
  building_placed    the placed building (cell)

  ex_ref_trace.py GAME [--max-dist 20] [--max-between 1] [--refinery-types a,b] [--strict]    one line per expansion deploy
  ex_ref_trace.py --selftest

Per expansion deploy: deploy tick, refinery start tick (queued) and the stage, the other buildings started in between, the gate labels seen while held, the placed tick and cell,
the distance from the new yard (cells), and PASS or FAIL (reason). --strict exits 1 when any deploy FAILs; otherwise the exit code is 0. It never launches anything.
"""
from __future__ import annotations

import argparse
import json
import math
import pathlib
import sys
import tempfile

REFINERY_STAGES = ("S2ExpansionRefinery", "S7RefineryPerField")


def log_files(arg: str) -> list[pathlib.Path]:
    p = pathlib.Path(arg)
    if p.is_file():
        return [p]
    if (p / "Logs").is_dir():
        p = p / "Logs"
    files = sorted(p.glob("cameo-ai-players-*.jsonl"))
    if not files:
        raise SystemExit(f"no cameo-ai-players-*.jsonl under {arg}")
    return files


def load(arg: str) -> dict[str, list[dict]]:
    """Rows per seat, ordered by (tick, seq, file order)."""
    seats: dict[str, list[tuple[int, int, int, dict]]] = {}
    n = 0
    for f in log_files(arg):
        with f.open(encoding="utf-8") as fh:
            for line in fh:
                if '"kind"' not in line:
                    continue
                try:
                    r = json.loads(line)
                except json.JSONDecodeError:
                    continue
                if r.get("kind") not in ("conyard_deployed", "bb_pick", "bb_refinery_held", "building_placed"):
                    continue
                seats.setdefault(str(r.get("seat")), []).append((int(r.get("tick", 0)), int(r.get("seq", 0)), n, r))
                n += 1
    return {seat: [r for *_, r in sorted(v, key=lambda t: t[:3])] for seat, v in seats.items()}


def cell(r: dict):
    try:
        x, y = str(r.get("cell", "")).split(",")
        return int(x), int(y)
    except ValueError:
        return None


def trace(rows: list[dict], refinery_types: set[str] | None, max_dist: float, max_between: int) -> list[dict]:
    """One result per expansion deploy of one seat."""
    types = set(refinery_types or ())
    for r in rows:
        if r["kind"] == "bb_pick" and r.get("stage") in REFINERY_STAGES and r.get("actor"):
            types.add(r["actor"])

    deploys = [r for r in rows if r["kind"] == "conyard_deployed"][1:]  # the first yard of the seat is its base
    out = []
    for d in deploys:
        dt, dc = int(d["tick"]), cell(d)
        nxt_deploy = next((int(x["tick"]) for x in deploys if int(x["tick"]) > dt), None)
        window = [r for r in rows if int(r["tick"]) >= dt and (nxt_deploy is None or int(r["tick"]) < nxt_deploy)]
        res = {"deploy_tick": dt, "deploy_cell": d.get("cell"), "queued_tick": None, "stage": None, "between": 0, "gates": [], "placed_tick": None,
               "placed_cell": None, "dist": None, "verdict": "FAIL", "reason": ""}
        picks = [r for r in window if r["kind"] == "bb_pick"]
        # the expansion refinery = the first pick of a refinery TYPE made by a refinery STAGE (S2ExpansionRefinery / S7RefineryPerField), not any refinery-typed start
        q = next((p for p in picks if p.get("stage") in REFINERY_STAGES and p.get("actor") in types), None)
        if q is None:
            res["reason"] = "no refinery start before the next deploy"
            res["gates"] = sorted({r.get("gate") for r in window if r["kind"] == "bb_refinery_held"})
            out.append(res)
            continue

        qt = int(q["tick"])
        res.update(queued_tick=qt, stage=q.get("stage"))
        res["between"] = sum(1 for p in picks if p is not q and (int(p["tick"]), int(p["seq"])) < (qt, int(q["seq"])) and p.get("actor") not in types)
        res["gates"] = sorted({r.get("gate") for r in window if r["kind"] == "bb_refinery_held" and int(r["tick"]) <= qt})
        placed = next((r for r in window if r["kind"] == "building_placed" and r.get("actor") == q.get("actor") and int(r["tick"]) >= qt), None)
        reasons = []
        if res["between"] > max_between:
            reasons.append(f"{res['between']} other buildings started first (max {max_between})")
        if placed is None:
            reasons.append("refinery not placed before the next deploy")
        else:
            pc = cell(placed)
            res.update(placed_tick=int(placed["tick"]), placed_cell=placed.get("cell"))
            if pc and dc:
                res["dist"] = round(math.hypot(pc[0] - dc[0], pc[1] - dc[1]), 1)
                if res["dist"] > max_dist:
                    reasons.append(f"placed {res['dist']} cells from the new yard (max {max_dist:g})")
        res["verdict"] = "FAIL" if reasons else "PASS"
        res["reason"] = "; ".join(reasons)
        out.append(res)
    return out


def main(argv: list[str]) -> int:
    ap = argparse.ArgumentParser(add_help=True)
    ap.add_argument("game", nargs="?")
    ap.add_argument("--max-dist", type=float, default=20.0)
    ap.add_argument("--max-between", type=int, default=1)
    ap.add_argument("--refinery-types", default="")
    ap.add_argument("--strict", action="store_true")
    ap.add_argument("--selftest", action="store_true")
    a = ap.parse_args(argv[1:])
    if a.selftest:
        return selftest()
    if not a.game:
        ap.error("GAME or --selftest")

    types = {t for t in a.refinery_types.split(",") if t}
    bad = 0
    total = 0
    for seat, rows in sorted(load(a.game).items()):
        for r in trace(rows, types, a.max_dist, a.max_between):
            total += 1
            bad += r["verdict"] != "PASS"
            print(f"{seat} deploy@{r['deploy_tick']} {r['deploy_cell']} queued@{r['queued_tick']} ({r['stage']}) between={r['between']} gates={','.join(r['gates']) or '-'} "
                  f"placed@{r['placed_tick']} {r['placed_cell']} dist={r['dist']} {r['verdict']}{(' - ' + r['reason']) if r['reason'] else ''}")
    print(f"TOTAL expansion deploys={total} fail={bad}")
    return 1 if a.strict and bad else 0


def selftest() -> int:
    def row(kind, tick, seq, seat="s1", **kw):
        return {"kind": kind, "tick": tick, "seq": seq, "seat": seat, **kw}

    base = [row("conyard_deployed", 10, 1, cell="10,10")]
    good = base + [
        row("conyard_deployed", 1000, 2, cell="60,60"),
        row("bb_refinery_held", 1010, 3, gate="economy_WaitFactory"),
        row("bb_pick", 1100, 4, actor="proc", stage="S2ExpansionRefinery", candidate="proc", bank=900),
        row("building_placed", 1200, 5, actor="proc", cell="63,61"),
    ]
    r = trace(good, None, 20, 1)
    assert len(r) == 1 and r[0]["verdict"] == "PASS" and r[0]["dist"] == 3.2 and r[0]["gates"] == ["economy_WaitFactory"], r

    late = base + [
        row("conyard_deployed", 1000, 2, cell="60,60"),
        row("bb_pick", 1050, 3, actor="barr", stage="S3Opening", candidate="barr", bank=900),
        row("bb_pick", 1060, 4, actor="powr", stage="S1Power", candidate="powr", bank=900),
        row("bb_pick", 1100, 5, actor="proc", stage="S7RefineryPerField", candidate="proc", bank=900),
        row("building_placed", 1200, 6, actor="proc", cell="12,12"),
    ]
    r = trace(late, {"proc"}, 20, 1)
    assert r[0]["verdict"] == "FAIL" and r[0]["between"] == 2 and "2 other buildings" in r[0]["reason"] and r[0]["stage"] == "S7RefineryPerField" and "12,12" in r[0]["placed_cell"], r

    first = base + [
        row("conyard_deployed", 1000, 2, cell="60,60"),
        row("bb_pick", 1050, 3, actor="proc", stage="S10Fractions", candidate="proc", bank=900),
        row("bb_pick", 1100, 4, actor="proc", stage="S2ExpansionRefinery", candidate="proc", bank=900),
        row("building_placed", 1200, 5, actor="proc", cell="62,60"),
    ]
    r = trace(first, {"proc"}, 20, 1)
    assert r[0]["queued_tick"] == 1100 and r[0]["stage"] == "S2ExpansionRefinery" and r[0]["verdict"] == "PASS", r

    only_other = base + [
        row("conyard_deployed", 1000, 2, cell="60,60"),
        row("bb_pick", 1050, 3, actor="proc", stage="S10Fractions", candidate="proc", bank=900),
        row("building_placed", 1200, 4, actor="proc", cell="12,12"),
    ]
    r = trace(only_other, {"proc"}, 20, 1)
    assert r[0]["verdict"] == "FAIL" and r[0]["queued_tick"] is None, r

    none = base + [row("conyard_deployed", 1000, 2, cell="60,60"), row("bb_refinery_held", 1100, 3, gate="adequate")]
    r = trace(none, {"proc"}, 20, 1)
    assert r[0]["verdict"] == "FAIL" and r[0]["gates"] == ["adequate"] and r[0]["queued_tick"] is None, r

    assert trace(base, None, 20, 1) == [], "the base yard is no expansion"

    with tempfile.TemporaryDirectory() as d:
        p = pathlib.Path(d) / "cameo-ai-players-1.jsonl"
        p.write_text("\n".join(json.dumps(x) for x in good) + "\n", encoding="utf-8")
        assert main(["x", str(p), "--strict"]) == 0
        p.write_text("\n".join(json.dumps(x) for x in none) + "\n", encoding="utf-8")
        assert main(["x", str(p), "--strict", "--refinery-types", "proc"]) == 1
    print("selftest ok")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
