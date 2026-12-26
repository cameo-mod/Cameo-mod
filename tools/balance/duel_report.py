"""Build an offline comparison of two matched run_matches.py series.

Example from tools/balance:
  python duel_report.py --control old-01 old-02 --candidate new-01 new-02 --out duel.html
"""
import argparse
import json
from pathlib import Path

from paired_duels import check_series, read_pair, require


def summarize(record):
    stats = record["stats"]
    fields = stats["stats_timeline_fields"].split(",")
    require({"tick", "earned", "spent", "army_value", "kills_cost", "deaths_cost"} <= set(fields),
            "Missing DEV economy or combat series")
    points = [dict(zip(fields, values, strict=True)) for values in stats["stats_timeline"]]
    require(points and all(a["tick"] < b["tick"] for a, b in zip(points, points[1:])),
            "Missing or unordered timeline")
    return dict(home=record["player"]["home"], outcome=record["player"]["outcome"],
                spent=stats["resources_spent"], killed=stats["kills_cost"], lost=stats["deaths_cost"],
                points=points, arsenal=record["arsenal"])


def series(folders):
    pairs = [read_pair(folder) for folder in folders]
    cohort, _ = check_series(pairs)
    games = {}
    for setup, matches in pairs:
        for seed, row in matches:
            a, b = sorted(row["records"], key=lambda r: r["player"]["faction"])
            key = (seed, setup["map"], a["map_uid"], a["player"]["home"], b["player"]["home"])
            games[key] = dict(seed=seed, map=a["map_title"], ticks=a["duration_ticks"],
                              sides=[summarize(a), summarize(b)])
    return cohort, games


def compare(control, candidate):
    left, baseline = control
    right, experiment = candidate
    require(left[1:] == right[1:], "Different commits, settings or factions across series")
    require(baseline.keys() == experiment.keys(), "Unmatched seeds, map variants or homes across series")
    return dict(factions=left[-2:], bot=left[2], revision=left[1], hashes=[left[0], right[0]],
                games=[[baseline[k], experiment[k]] for k in sorted(baseline)])


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--control", type=Path, nargs="+", required=True)
    parser.add_argument("--candidate", type=Path, nargs="+", required=True)
    parser.add_argument("--labels", nargs=2, default=["Control", "Candidate"])
    parser.add_argument("--out", type=Path, required=True)
    args = parser.parse_args()
    try:
        data = compare(series(args.control), series(args.candidate))
    except (KeyError, ValueError, OSError, TypeError) as exc:
        parser.error(str(exc))
    data["labels"] = args.labels
    template = Path(__file__).with_suffix(".html").read_text(encoding="utf-8")
    payload = json.dumps(data, separators=(",", ":")).replace("<", "\\u003c")
    args.out.write_text(template.replace("__SERIES__", payload), encoding="utf-8")
    print(f"{args.out} · {len(data['games'])} games per series")


if __name__ == "__main__":
    main()
