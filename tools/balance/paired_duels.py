"""Check a frozen series of paired DEV duels from the handoff run_matches.py.

Pass one output directory per seed. Each contains setup.json, two results.jsonl
rows, and the original game folders. Use one build and one faction pairing.
The rules hash covers YAML only. Record the engine and mod DLLs separately.
"""
import argparse
import json
from collections import Counter
from pathlib import Path
import re


def require(ok, message):
    if not ok:
        raise ValueError(message)


def read_pair(folder):
    setup = json.loads((folder / "setup.json").read_text(encoding="utf-8-sig"))
    rows = (folder / "results.jsonl").read_text(encoding="utf-8-sig").splitlines()
    games = []
    for line in rows:
        if not line.strip():
            continue
        row = json.loads(line)
        log = Path(row["folder"]) / "Logs" / "server.log"
        seeds = set(re.findall(r"DEV SEED pinned - RandomSeed=(\d+)\b", log.read_text(encoding="utf-8-sig")))
        require(len(seeds) == 1, f"{log} needs one pinned server seed")
        seed = int(seeds.pop())
        require(setup.get("seed", seed) == seed, f"{log} does not match the requested seed")
        games.append((seed, row))
    return setup, games


def check_series(pairs):
    """Return one result per game, rejecting mixed builds, repeats and unmatched starts."""
    results = []
    seen_ids, seeds, variants = set(), set(), {}
    cohort = None
    binaries = set()
    for setup, games in pairs:
        binaries.add(setup.get("dll_hash"))
        require(len(binaries) == 1, "Mixed or missing DLL fingerprints within series")
        require(len(games) == 2, "Expected exactly two games per seed")
        seed = games[0][0]
        require(seed not in seeds, f"Repeated seed {seed}")
        seeds.add(seed)
        starts = []
        for actual_seed, row in games:
            require(actual_seed == seed, "Different server seeds within a pair")
            require(row["status"] == "ok" and row["exit_code"] == 0 and not row["crash_logs"],
                    f"Failed game at seed {seed}")
            require(len(row["records"]) == 2, "Expected exactly two player records")
            a, b = sorted(row["records"], key=lambda r: r["player"]["faction"])
            p, q = a["player"], b["player"]
            for key in ("game_uid", "map_uid", "duration_ticks", "timestep"):
                require(a[key] and a[key] == b[key], f"Inconsistent {key} at seed {seed}")
            require(a["game_uid"] not in seen_ids, "Duplicate game")
            seen_ids.add(a["game_uid"])
            require(p["faction"] != q["faction"], "Mirror match needs a separate analysis")
            require(p["bot_type"] == q["bot_type"] == setup["bot"], "Different bot types")
            require(p["handicap"] == q["handicap"] == 0, "Nonzero handicap")
            require(not p["team"] or p["team"] != q["team"], "Allied players")
            require(all(r["stats"]["resources_spent"] > 0 for r in (a, b)), "Inactive economy")
            require(setup["rules_hash"] and setup["cameo_commit"], "Missing rules or revision")
            current = (setup["rules_hash"], setup["cameo_commit"], setup["bot"], setup["time_limit"],
                       a["timestep"], p["faction"], q["faction"])
            if cohort is None:
                cohort = current
            require(current == cohort, "Mixed rules, revisions, settings or factions")
            start = (p["home"], q["home"])
            require(all(start) and start[0] != start[1], "Invalid home positions")
            starts.append(start)
            # Changing the faction in a generated map changes its UID.
            key = (setup["map"], start)
            require(variants.setdefault(key, a["map_uid"]) == a["map_uid"], "Changed map variant")
            outcomes = p["outcome"], q["outcome"]
            require(outcomes in (("won", "lost"), ("lost", "won"), ("lost", "lost")), "Invalid outcomes")
            results.append((setup["map"], p["home"], "unresolved" if outcomes[0] == outcomes[1] else outcomes[0]))
        require(starts[0] == starts[1][::-1], f"Starts were not swapped at seed {seed}")
    require(cohort, "No matches")
    return cohort, results


def verdict(results):
    counts = Counter(outcome for _, _, outcome in results)
    if counts["unresolved"] or len(results) < 30:
        return "incomplete"
    return "inside" if 2 * len(results) <= 5 * counts["won"] <= 3 * len(results) else "outside"


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("folders", type=Path, nargs="+")
    args = parser.parse_args()
    try:
        cohort, results = check_series(read_pair(f) for f in args.folders)
    except (OSError, KeyError, TypeError, ValueError) as exc:
        parser.error(str(exc))
    print(f"{cohort[-2]} vs {cohort[-1]}, {cohort[2]}, rules {cohort[0]}")
    for name, home in sorted({(m, h) for m, h, _ in results}):
        counts = Counter(o for m, h, o in results if (m, h) == (name, home))
        print(name, home, dict(counts))
    print(f"{len(results)} games, {verdict(results)} the proposed 40–60% band"
          if verdict(results) != "incomplete" else "Incomplete evidence for the proposed 40–60% band")
    return 0 if verdict(results) == "inside" else 1


if __name__ == "__main__":
    raise SystemExit(main())
