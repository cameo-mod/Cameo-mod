"""Measure mobile unit exchanges on clear ground, with both orientations and two ranges."""
import argparse
import csv
import json
import os
from pathlib import Path
import re
import shutil
import struct
import sys

from paired_duels import require
from run_paired_duels import DEV, ROOT, fingerprints, runner

sys.path.insert(0, str(ROOT / "tools" / "audit"))
from miniyaml import Ruleset

TEMPLATE = ROOT / "mods/cameo/maps/ai_fransbot_smoke_20260928"
VARIANT = "cameo_unit_arena"


def group_sizes(left, right, budget):
    """Choose nearby groups within 5% of each other, with at most 35 actors per side."""
    require(min(left, right, budget) > 0, "Prices and budget must be positive")
    options = []
    for a in range(1, 36):
        for b in range(1, 36):
            x, y = a * left, b * right
            if abs(x - y) * 20 <= min(x, y) and max(abs(x - budget), abs(y - budget)) * 4 <= budget:
                options.append((abs(x - budget) + abs(y - budget), abs(x - y), a, b))
    require(options, f"No comparable group sizes for {left} vs {right} near {budget} credits")
    return min(options)[2:]


def fixtures(args):
    rules = Ruleset(ROOT)
    prices = {}
    for name in args.left + args.right:
        require(re.fullmatch(r"[a-zA-Z0-9_.-]+", name), f"Invalid unit name {name}")
        actor = rules.resolve(name)
        require(actor and actor.child("Mobile") and actor.child("Health") and actor.children_named("Armament"),
                f"Expected a mobile armed ground unit with health: {name}")
        prices[name] = int(actor.get("Valued", "Cost") or 0)
        require(prices[name] > 0, f"Missing price for {name}")
    cases = []
    for left in args.left:
        for right in args.right:
            a, b = group_sizes(prices[left], prices[right], args.budget)
            for gap in (4, 12):
                for orientation in (1, -1):
                    cases.append([left, a, right, b, gap, orientation, prices[left], prices[right]])
    require(len(cases) <= 48, "Use at most twelve matchups in one game")
    return cases


def make_map(folder, factions, cases):
    # The smoke map supplies only the mission wrapper. No AI issues orders.
    folder.mkdir(parents=True)
    text = (TEMPLATE / "map.yaml").read_text(encoding="utf-8")
    text = text.replace("AI Fransbot Smoke", "Cameo unit arena").replace("FransBot", "Opponent")
    text = text.replace("HardBot", "Opponent").replace("\t\tBot: fransbot\n", "")
    text = text.replace("Faction: td_gdi", "Faction: LEFT").replace("Faction: ra1_soviets", "Faction: RIGHT")
    text = text.replace("Faction: LEFT", "Faction: " + factions[0]).replace("Faction: RIGHT", "Faction: " + factions[1])
    require("\tBot:" not in text and "MapSize: 98,98" in text and "Tileset: RA_DESERT" in text,
            "The smoke map changed. Review the arena wrapper.")
    (folder / "map.yaml").write_text(text, encoding="utf-8")
    for filename in ("rules.yaml", "map.png"):
        shutil.copyfile(TEMPLATE / filename, folder / filename)
    # Binary map format 2, 98 x 98 cells of RA_DESERT tile 255 (clear) and no resources.
    cells = 98 * 98
    header = struct.pack("<BHHIII", 2, 98, 98, 17, 0, 17 + cells * 3)
    (folder / "map.bin").write_bytes(header + struct.pack("<HB", 255, 0) * cells + bytes(cells * 2))
    script = Path(__file__).with_suffix(".lua").read_text(encoding="utf-8")
    table = json.dumps(cases).replace("[", "{").replace("]", "}")
    (folder / "test.lua").write_text(script.replace("FIXTURES", table), encoding="utf-8")


def read_results(log, cases):
    """Require CLEAN 1, result 1, CLEAN 2, ... and terminal CLEAN N+1."""
    rows = []
    clean = False
    for line in log.splitlines():
        # The older diagnostic script logged RESIDUAL just before spawning.
        marker = line.lstrip()
        require(not marker.startswith("RESIDUAL "), f"Residual actor at round start: {line}")
        if not marker.startswith("ARENA"):
            continue
        boundary = len(rows) + 1
        if line.startswith("ARENA_CLEAN "):
            require(not clean and line == f"ARENA_CLEAN {boundary},0,0",
                    f"Invalid cleanup proof for boundary {boundary}: {line}")
            clean = True
            continue
        require(not line.startswith("ARENA_UNCLEARED"), f"Arena cleanup failed: {line}")
        require(line.startswith("ARENA "), f"Unexpected arena record: {line}")
        require(clean, f"Missing cleanup proof before round {boundary}")
        clean = False
        i, ticks, a, b, hp, enemy_hp, hit, enemy_hit = map(int, line[6:].split(","))
        require(i == len(rows) + 1 and i <= len(cases), "Missing or duplicate round")
        left, n, right, m, gap, orientation, price, enemy_price = cases[i - 1]
        require(0 <= a <= n and 0 <= b <= m, "Invalid survivor count")
        outcome = "unresolved" if bool(a) == bool(b) else ("won" if a else "lost")
        rows.append(dict(round=i, unit=left, opponent=right, count=n, enemy_count=m,
                         cost=n * price, enemy_cost=m * enemy_price, gap=gap, orientation=orientation,
                         ticks=ticks, survived=a, enemy_survived=b, hp=hp, enemy_hp=enemy_hp,
                         first_hurt=hit, enemy_first_hurt=enemy_hit, outcome=outcome))
    require(len(rows) == len(cases), "Not all rounds finished")
    require(clean, "Missing cleanup proof after the final round")
    return rows


def run(args):
    out = args.out.resolve()
    require(not out.exists() and not out.is_relative_to(ROOT), "Choose a new directory outside the checkout")
    require(0 < args.seed <= 2147483647, "Use a positive 32-bit seed")
    require(all(re.fullmatch(r"[a-z0-9_-]+", x) for x in args.factions), "Invalid faction")
    cases = fixtures(args)
    make_map(out / "variants" / VARIANT, args.factions, cases)
    (out / "fixtures.json").write_text(json.dumps(cases), encoding="utf-8")
    if args.dry_run:
        return
    before = fingerprints(DEV)
    setup = dict(seed=args.seed, factions=args.factions, rules_hash=before[0], dll_hash=before[1])
    (out / "setup.json").write_text(json.dumps(setup), encoding="utf-8")
    os.environ["CAMEO_DEV_SEED"] = str(args.seed)
    support = runner.prepare_match_support(out, out / "variants", VARIANT, 1, 0, 1, "trial")
    launch = ["Game.Mod=cameo-dev", "Sound.Device=none", "Game.Platform=Null",
              f"Engine.EngineDir={DEV}", f"Engine.ModSearchPaths={DEV / 'mods'}",
              f"Engine.SupportDir={support}", f"Launch.Map={VARIANT}", "Launch.Benchmark=duel-lab",
              "Graphics.VSync=False"]
    code, output, status = runner.run_match(DEV / ("OpenRA.exe" if os.name == "nt" else "OpenRA"),
                                            DEV, launch, 1200)
    logs = support / "Logs"
    require(code == 0 and status == "ok" and not any(logs.glob("exception-*.log")), runner.output_tail(output))
    require(before == fingerprints(DEV), "Rules or DLLs changed during the trial")
    seeds = set(re.findall(r"DEV SEED pinned - RandomSeed=(\d+)\b", (logs / "server.log").read_text()))
    require(seeds == {str(args.seed)}, "Seed mismatch")
    rows = read_results((logs / "lua.log").read_text(encoding="utf-8-sig"), cases)
    with (out / "duels.csv").open("w", newline="", encoding="utf-8") as stream:
        writer = csv.DictWriter(stream, fieldnames=rows[0])
        writer.writeheader()
        writer.writerows(rows)
    print(f"{len(rows)} rounds recorded in {out}")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--left", nargs="+", required=True)
    parser.add_argument("--right", nargs="+", required=True)
    parser.add_argument("--factions", nargs=2, required=True)
    parser.add_argument("--budget", type=int, default=3000)
    parser.add_argument("--seed", type=int, required=True)
    parser.add_argument("--out", type=Path, required=True)
    parser.add_argument("--dry-run", action="store_true")
    try:
        run(parser.parse_args())
    except (ValueError, OSError) as exc:
        parser.error(str(exc))
