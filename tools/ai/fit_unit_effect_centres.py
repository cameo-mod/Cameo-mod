"""UNIT-EFFECT-01 DEV learner: steps the learned unit-effect centres by one small step per bot game.

    python tools/ai/fit_unit_effect_centres.py <game-dir-or-unit_roll.csv> [...] [--state mods/cameo/ai/learned/unit_effect_centres.yaml] [--write]

Input: the DEV unit_roll.csv rows "ub_unit_effect_total" (UnitBuilderBotModuleCA.UnitEffect.cs), the last one per seat of each game:
    tick,seat,ub_unit_effect_total,,,own=<faction>;personality=<p>;enemies=<f>|<f>...;main=<f>;totals=<type>:<TotalD>:<TotalX>|...
(D and X are UNdecayed match totals in milli-credits; factions are the public, lobby-visible ones, "" = unknown.)

The rule (design p0/unit_effect/UNIT_EFFECT_01_DESIGN.md 4b66333a section 5; designer rules 11-14 and 11-19, BINDING):
- per own type t with match exposure X_t >= K: y_t = clamp((D_t / X_t) / (sum D / sum X), 0.5, 2.0); a type under K takes no step.
- every scope of the seat's own personality table moves v <- v x y_t^eta (eta 0.05), clamped 500..2000 per mille:
  GLOBAL, OWN FACTION, every ENEMY FACTION the seat played against (once per distinct public faction; unknown factions take no step),
  OBSERVED STYLE (only when the row names a style; none does yet).
- a new own or enemy value starts at the (pre-step) global value; a new style value at the 3-value result; a new global at 1000.
- never reset, never retrain from scratch, no pull toward global: the file is read, stepped and written back. A game is stepped once
  (its content hash is recorded under Processed).
DEV only: release builds never run this; they read the last accepted snapshot of the file.
"""
import argparse
import hashlib
import math
import pathlib
import sys

ETA = 0.05
K_MILLI = 4000 * 1000
LO, HI = 500, 2000
ANY = "any"


def clamp(v, lo, hi):
    return max(lo, min(hi, v))


def parse_detail(detail):
    out = {}
    for part in detail.split(";"):
        if "=" in part:
            k, v = part.split("=", 1)
            out[k] = v
    return out


def last_totals(path):
    """seat -> parsed detail of the last ub_unit_effect_total row of that seat in one unit_roll.csv."""
    seats = {}
    for line in pathlib.Path(path).read_text(encoding="utf-8", errors="replace").splitlines():
        cols = line.split(",", 5)
        if len(cols) == 6 and cols[2] == "ub_unit_effect_total":
            tick = int(cols[0])
            prev = seats.get(cols[1])
            if prev is None or tick >= prev[0]:
                seats[cols[1]] = (tick, parse_detail(cols[5]))
    return {s: d for s, (_, d) in seats.items()}


def totals_of(detail):
    t = {}
    for item in filter(None, detail.get("totals", "").split("|")):
        name, d, x = item.rsplit(":", 2)
        t[name] = (int(d), int(x))
    return t


def results(totals):
    """type -> y_t (types under K exposure are absent)."""
    sum_d = sum(d for d, _ in totals.values())
    sum_x = sum(x for _, x in totals.values())
    if sum_d <= 0 or sum_x <= 0:
        return {}
    ref = sum_d / sum_x
    return {t: clamp((d / x) / ref, 0.5, 2.0) for t, (d, x) in totals.items() if x >= K_MILLI}


def geomean(values):
    return math.exp(sum(math.log(v) for v in values) / len(values))


def step(v, y):
    return clamp(v * y ** ETA, LO, HI)


def new_state():
    return {"tables": {}, "processed": set()}


def table(state, personality):
    return state["tables"].setdefault(personality or ANY, {"Global": {}, "Own": {}, "Enemy": {}, "Style": {}})


def apply_seat(state, detail):
    """One seat of one game: one step per scope for every type with enough exposure. Returns the number of types stepped."""
    ys = results(totals_of(detail))
    if not ys:
        return 0
    tab = table(state, detail.get("personality", ""))
    own = detail.get("own", "")
    enemies = sorted({e for e in detail.get("enemies", "").split("|") if e})
    style = detail.get("style", "")
    for t, y in ys.items():
        g = tab["Global"].get(t, 1000.0)
        o = tab["Own"].setdefault(own, {}) if own else None
        e_maps = [tab["Enemy"].setdefault(e, {}) for e in enemies]
        if style:
            # a new style value starts at the 3-value result (G x F_own x E_eff)^(1/3), with the pre-step values
            f_own = o.get(t, g) if o is not None else g
            e_vals = [m.get(t, g) for m in e_maps] or [g]
            s_map = tab["Style"].setdefault(style, {})
            s_map[t] = step(s_map.get(t, geomean([g, f_own, geomean(e_vals)])), y)
        if o is not None:
            o[t] = step(o.get(t, g), y)
        for m in e_maps:
            m[t] = step(m.get(t, g), y)
        tab["Global"][t] = step(g, y)
    return len(ys)


def game_key(path):
    return hashlib.sha256(pathlib.Path(path).read_bytes()).hexdigest()[:16]


def load(path):
    """Reads the yaml this script writes (tab-indented MiniYaml, integer per mille)."""
    state = new_state()
    p = pathlib.Path(path)
    if not p.exists():
        return state
    stack = []
    for raw in p.read_text(encoding="utf-8").splitlines():
        if not raw.strip() or raw.lstrip().startswith("#"):
            continue
        depth = len(raw) - len(raw.lstrip("\t"))
        key, _, value = raw.strip().partition(":")
        value = value.strip()
        stack = stack[:depth] + [key]
        if stack[0] == "Processed" and depth == 1:
            state["processed"].add(key)
        elif stack[0] == "UnitEffectCentres" and depth == 3 and value:
            tab = table(state, stack[1][len("Table@"):])
            kind, _, label = stack[2].partition("@")
            if kind == "Global":
                tab["Global"][key] = float(value)
            elif kind in ("Own", "Enemy", "Style") and label:
                tab[kind].setdefault(label, {})[key] = float(value)
    return state


def dump(state, games):
    lines = ["# GENERATED by tools/ai/fit_unit_effect_centres.py (DEV learner, UNIT-EFFECT-01) - do not edit by hand.",
             f"# Incremental: {len(state['processed'])} games stepped in total ({games} new in this run). Never reset.",
             "UnitEffectCentres:"]
    for p in sorted(state["tables"]):
        tab = state["tables"][p]
        lines.append(f"\tTable@{p}:")
        scopes = [("Global", tab["Global"])] + [(f"{k}@{lab}", m) for k in ("Own", "Enemy", "Style") for lab, m in sorted(tab[k].items())]
        for name, m in scopes:
            if not m:
                continue
            lines.append(f"\t\t{name}:")
            lines += [f"\t\t\t{t}: {round(v)}" for t, v in sorted(m.items())]
    lines.append("Processed:")
    lines += [f"\t{k}:" for k in sorted(state["processed"])]
    return "\n".join(lines) + "\n"


def csv_paths(args):
    for a in args:
        a = pathlib.Path(a)
        if a.is_dir():
            yield from sorted(a.rglob("unit_roll.csv"))
        else:
            yield a


def main(argv=None):
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("inputs", nargs="+")
    ap.add_argument("--state", default="mods/cameo/ai/learned/unit_effect_centres.yaml")
    ap.add_argument("--write", action="store_true", help="write the stepped state back to --state")
    a = ap.parse_args(argv)
    state = load(a.state)
    games = 0
    for path in csv_paths(a.inputs):
        key = game_key(path)
        if key in state["processed"]:
            print(f"skip {path} (already stepped)")
            continue
        stepped = sum(apply_seat(state, d) for d in last_totals(path).values())
        state["processed"].add(key)
        games += 1
        print(f"{path}: {stepped} seat-type steps")
    text = dump(state, games)
    if a.write:
        pathlib.Path(a.state).write_text(text, encoding="utf-8", newline="\n")
    else:
        sys.stdout.write(text)
    return 0


if __name__ == "__main__":
    sys.exit(main())
