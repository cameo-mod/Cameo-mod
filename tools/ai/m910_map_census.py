#!/usr/bin/env python3
"""FIFTH-SCOPE-SHADOW-01 (a): census of the raw map values in DEV exposure rows. Offline, read-only, shadow only.

Input: learn_all_exposure_*.jsonl files (one seat record per line; MAPFEAT-LOG-01 gives each record "map_features", a list of
{"value": int, "present": bool} in contract order, and "feature_contract" {"version": int, "sha256": hex}).

Output (stdout): one "#" summary line, one header line, then one tab-separated line per field:
  index, name, games, agree_games, present_games, distinct, min, q10, q50, q90, max, game_level, spread
- games: games with at least one seat that carries a usable vector.
- agree_games: games where every such seat gives the same presence and, when present, the same value.
- present_games, distinct, min..max: over the games that agree and hold a value. The quantiles are nearest-rank over the DISTINCT
  values, so a map played often does not weigh more than a map played once.
- game_level: 1 when every game agrees (the live form of the game-level test, design cd8c64b7 section 2.4), else 0.
- spread: 1 when q90 > q10, else 0.

The tool measures and judges nothing else: which field may enter a contract is the freeze procedure's decision.
It writes no file, changes no snapshot and prints no game id, map name, UID or any other identity. A game is only a grouping key in memory.

Exit: 0 written; 5 an input line is not a JSON object or a file cannot be read; 6 the records were written under more than one feature contract.
Run: python -I -B tools/ai/m910_map_census.py <exposure.jsonl> [<exposure.jsonl> ...]
"""
import argparse
import json
import os
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
try:
    from audit_context_features import SCHEMAS  # the ordered names, used as labels only
except Exception:  # pylint: disable=broad-except
    SCHEMAS = {}

EXIT_OK = 0
EXIT_INPUT = 5
EXIT_MIXED = 6
COLUMNS = ("index", "name", "games", "agree_games", "present_games", "distinct", "min", "q10", "q50", "q90", "max", "game_level", "spread")


class CensusError(Exception):
    def __init__(self, code, message):
        super().__init__(message)
        self.code = code


def _is_int(value):
    return isinstance(value, int) and not isinstance(value, bool)


def contract_of(record):
    """(version, lower-case sha256) of a record, or None when it has no well-formed feature contract."""
    contract = record.get("feature_contract")
    if not isinstance(contract, dict):
        return None
    version = contract.get("version")
    sha = contract.get("sha256")
    if not _is_int(version) or not isinstance(sha, str) or not sha:
        return None
    return (version, sha.lower())


def vector_of(record):
    """The seat's vector as a tuple of (present, value); None when the record has no usable one. A missing field is (False, None):
    its stored value is not read, so missing never equals a measured number."""
    features = record.get("map_features")
    if not isinstance(features, list) or not features:
        return None
    out = []
    for item in features:
        if not isinstance(item, dict) or not isinstance(item.get("present"), bool):
            return None
        if item["present"]:
            if not _is_int(item.get("value")):
                return None
            out.append((True, item["value"]))
        else:
            out.append((False, None))
    return tuple(out)


def read_records(lines, where="input"):
    """One dict per non-empty line."""
    records = []
    for number, line in enumerate(lines, 1):
        text = line.strip()
        if not text:
            continue
        try:
            record = json.loads(text)
        except ValueError as error:
            raise CensusError(EXIT_INPUT, "%s line %d is not JSON: %s" % (where, number, error))
        if not isinstance(record, dict):
            raise CensusError(EXIT_INPUT, "%s line %d is not a JSON object" % (where, number))
        records.append(record)
    return records


def quantile(ordered, permille):
    """Nearest rank on an ascending list: the smallest value with at least permille/1000 of the list at or below it."""
    rank = max(1, -(-len(ordered) * permille // 1000))
    return ordered[rank - 1]


def census(records):
    """(summary dict, list of per-field dicts). Raises CensusError(6) on more than one feature contract."""
    games = {}
    contracts = {}
    rows = 0
    rows_without_map = 0
    rows_bad_length = 0
    width = None
    for record in records:
        rows += 1
        vector = vector_of(record)
        contract = contract_of(record)
        game_id = record.get("game_id")
        if vector is None or contract is None or not isinstance(game_id, str) or not game_id:
            rows_without_map += 1
            continue
        contracts[contract] = contracts.get(contract, 0) + 1
        if width is None:
            width = len(vector)
        if len(vector) != width:
            rows_bad_length += 1
            continue
        games.setdefault(game_id, []).append(vector)

    if len(contracts) > 1:
        seen = ", ".join("v%d %s (%d rows)" % (c[0], c[1][:8], n) for c, n in sorted(contracts.items()))
        raise CensusError(EXIT_MIXED, "more than one feature contract, run the census per contract: " + seen)

    width = width or 0
    names = SCHEMAS.get("map_features", ())
    if len(names) != width:
        names = ()

    fields = []
    for i in range(width):
        agree_games = 0
        values = set()
        present_games = 0
        for vectors in games.values():
            first = vectors[0][i]
            if any(v[i] != first for v in vectors[1:]):
                continue
            agree_games += 1
            if first[0]:
                present_games += 1
                values.add(first[1])
        ordered = sorted(values)
        row = {
            "index": i,
            "name": names[i] if names else "field_%d" % i,
            "games": len(games),
            "agree_games": agree_games,
            "present_games": present_games,
            "distinct": len(ordered),
            "min": ordered[0] if ordered else "",
            "q10": quantile(ordered, 100) if ordered else "",
            "q50": quantile(ordered, 500) if ordered else "",
            "q90": quantile(ordered, 900) if ordered else "",
            "max": ordered[-1] if ordered else "",
            "game_level": 1 if games and agree_games == len(games) else 0,
        }
        row["spread"] = 1 if ordered and row["q90"] > row["q10"] else 0
        fields.append(row)

    contract = next(iter(contracts), None)
    summary = {
        "rows": rows,
        "rows_without_map": rows_without_map,
        "rows_bad_length": rows_bad_length,
        "games": len(games),
        "fields": width,
        "contract_version": contract[0] if contract else "",
        "contract_sha256": contract[1] if contract else "",
    }
    return summary, fields


def report(summary, fields):
    """The text of the report; every line ends with a newline."""
    keys = ("rows", "rows_without_map", "rows_bad_length", "games", "fields", "contract_version", "contract_sha256")
    lines = ["# m910_map_census " + " ".join("%s=%s" % (k, summary[k]) for k in keys), "\t".join(COLUMNS)]
    for row in fields:
        lines.append("\t".join(str(row[c]) for c in COLUMNS))
    return "\n".join(lines) + "\n"


def main(argv=None):
    parser = argparse.ArgumentParser(description="Census of the raw map values in DEV exposure rows (shadow, read-only).")
    parser.add_argument("exposures", nargs="+", help="learn_all_exposure_*.jsonl files")
    args = parser.parse_args(argv)
    try:
        records = []
        for position, path in enumerate(args.exposures, 1):
            try:
                with open(path, "r", encoding="utf-8") as handle:
                    lines = handle.readlines()
            except (OSError, UnicodeError) as error:
                raise CensusError(EXIT_INPUT, "input %d cannot be read: %s" % (position, type(error).__name__))
            records.extend(read_records(lines, "input %d" % position))
        summary, fields = census(records)
    except CensusError as error:
        sys.stderr.write("m910_map_census: %s\n" % error)
        return error.code
    sys.stdout.write(report(summary, fields))
    return EXIT_OK


if __name__ == "__main__":
    raise SystemExit(main())
