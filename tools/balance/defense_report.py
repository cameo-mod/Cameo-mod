"""Opt-in defense diagnostics. The mobile reports and writers have independent paths."""
from collections import Counter
import argparse
import hashlib
import json
import math
from pathlib import Path

import defense_model as dm
from diagnostic_output import write_outputs


def comparisons(sites, registry, rates):
    """Retain every actor, even if no comparison is possible."""
    for key, site in sites.items():
        if site["status"] != "screen":
            continue
        options = {}
        for name, spec in registry["anchors"].items():
            if site["role"] != spec["role"]:
                continue
            ref = sites[name]
            try:
                test = dm.price(site, ref, spec["targets"], registry["targets"])
                if rates:
                    if site["ledger"] in rates and ref["ledger"] in rates:
                        test["supply"] = dm.price(site, ref, spec["targets"], registry["targets"],
                                                  rates[site["ledger"]], rates[ref["ledger"]])
                    else:
                        test["missing_rate"] = True
                test["same_armor"] = site["armor"] == ref["armor"]
                options[name] = test
            except ValueError as exc:
                options[name] = {"pending": str(exc)}
        if not options:
            site.update(status="pending", reason="no approved profile")
            continue
        # References compare to themselves first. Other members use the declared
        # primary, never the cheapest prediction. Contrasts stay visible.
        primary = key if key in options else registry["primary"][site["role"]]
        site.update(reference=primary, comparisons=options)
        chosen = options[primary]
        if "pending" in chosen:
            site.update(status="pending", reason=chosen["pending"])
        elif chosen.get("missing_rate"):
            site.update(status="pending", reason="missing member or reference power rate")
        elif not chosen["same_armor"]:
            site.update(status="pending", reason="different armor, incoming mix required")
        else:
            site["status"] = "evaluated"


def saved_references(sites, registry):
    """Validate stored proposals against their routed sources. No automatic promotion."""
    import assign_references as ar
    import faction_routes as fr

    saved = json.loads(ar.OUT.read_text(encoding="utf-8"))["assignment"]
    peers = ar.rd.peer_rows()
    fr.register_source_ids(peers)
    lookup = {}
    for p in peers:
        lookup.setdefault((p["source"], p.get("id")), []).append(p)

    for key, site in sites.items():
        faction = fr.faction_of(key)
        site["peer_route"] = "routed" if fr.routes_for(faction) else "formula-only"
        review = site["saved"] = {}
        for source, match in sorted(saved.get(site["ledger_id"], {}).items()):
            pid = match.get("id")
            item = review[source] = dict(id=pid, name=match.get("name"))
            if site["status"] != "screen":
                item["reason"] = "outside ordinary screen"
                continue
            candidates = [p for p in lookup.get((source, pid), []) if p.get("type") == "defense"
                          and source in fr.routed_sources(faction) and fr.allows(faction, p)]
            if len(candidates) != 1:
                item["reason"] = "missing, ambiguous or unrouted defense"
                continue
            peer = candidates[0]
            fields = {"Flak": "dps_vs_INF", "Heavy": "dps_vs_VEH", "Helicopter": "dps_vs_AIR"}
            anchor = registry["primary"].get(site["role"])
            axes = registry["anchors"][anchor]["targets"] if anchor else ()
            if not axes or not all(float(peer.get(fields[a]) or 0) > 0 for a in axes):
                item["reason"] = "target evidence missing"
            else:
                item["reason"] = "review delivery and state"


def readiness(sites, registry, lo, hi, include_supply=False):
    """Use the complete membership of each role, including unresolved members."""
    answer = {}
    for key, profile in registry["anchors"].items():
        members = [r for r in sites.values() if r["route"] == dm.DIRECT and r["role"] == profile["role"]]
        scenarios = [m.get("comparisons", {}).get(key, {}) for m in members]
        def occupancy(ratios):
            return dict(comparable=len(ratios), missing=len(members) - len(ratios),
                        in_sweet_spot=sum(lo <= r <= hi for r in ratios),
                        complete=len(members) == len(ratios) and bool(members))

        usable = [s for s in scenarios if s.get("same_armor")]
        answer[key] = dict(role=profile["role"], members=len(members),
                           spare=occupancy([s["ratio"] for s in usable]))
        if include_supply:
            answer[key]["supply"] = occupancy([s["supply"]["ratio"] for s in usable if "supply" in s])
    return answer


def build_report(mode, sites, registry, args):
    import check_band as band

    sites = {key: dict(site) for key, site in sites.items()}
    if mode == "assign_references":
        saved_references(sites, registry)
    inputs = dict(mode=mode, sites=sites, registry=registry, rates=args.rates, role=args.role,
                  faction=sorted(args.faction or []), prefix=sorted(args.actor_prefix or []))
    fingerprint = hashlib.sha256(json.dumps(inputs, sort_keys=True, allow_nan=False,
                                           separators=(",", ":")).encode()).hexdigest()
    if mode in {"check_band", "anchor_readiness"}:
        comparisons(sites, registry, args.rates)
    rows = [r for k, r in sites.items() if (not args.role or "defense." + r["role"] == args.role)
            and (not args.faction or r["ledger"] in args.faction)
            and (not args.actor_prefix or k.startswith(tuple(args.actor_prefix)))]
    if not rows:
        raise ValueError("no defenses selected")
    flags = []
    for row in rows:
        if row["status"] == "evaluated":
            test = row["comparisons"][row["reference"]]
            if any(not band.SOFT_FLOOR <= scenario["ratio"] <= band.CEIL
                   for scenario in [test] + ([test["supply"]] if "supply" in test else [])):
                flags.append(row["actor"])
    checks = mode == "check_band"
    incomplete = checks and (not any(r["status"] == "evaluated" for r in rows)
                             or any(r["route"] in (dm.DIRECT, "unreviewed") and r["status"] == "pending" for r in rows))
    result = dict(mode=mode, basis="static raw, powered, base. Diagnostic only.", inputs_sha256=fingerprint,
                  power_rates=args.rates, targets=registry["targets"], primary=registry["primary"],
                  rows=rows, dispositions=Counter(r["status"] for r in rows),
                  routes=Counter(r["route"] for r in rows), flags=flags, incomplete=incomplete)
    if mode == "anchor_readiness":
        # Recompute on all members, never infer full coverage from a filtered subset.
        result["full_role_coverage"] = readiness(sites, registry, band.SWEET_LO, band.SWEET_HI, bool(args.rates))
    return result, 2 if incomplete else 1 if checks and flags else 0


def main(mode):
    parser = argparse.ArgumentParser(description=__doc__, allow_abbrev=False)
    parser.add_argument("--defenses", action="store_true", required=True)
    parser.add_argument("--class", dest="role", help="e.g. defense.anti-infantry")
    parser.add_argument("--faction", action="append", help="ledger stem")
    parser.add_argument("--actor-prefix", action="append")
    parser.add_argument("--json", type=Path, help="new diagnostic file outside the checkout")
    if mode in {"check_band", "anchor_readiness"}:
        parser.add_argument("--power-rates", type=Path, help="optional JSON of credits per power by ledger")
    args = parser.parse_args()
    try:
        args.rates = {}
        if getattr(args, "power_rates", None):
            args.rates = json.loads(args.power_rates.read_text(encoding="utf8"))
            if not isinstance(args.rates, dict) or not args.rates or any(
                    type(v) not in (int, float) or v < 0 or not math.isfinite(v) for v in args.rates.values()):
                raise ValueError("expected finite non-negative per-ledger power rates")
        sites = dm.load_sites()
        registry = dm.load_anchors(sites)
        report, code = build_report(mode, sites, registry, args)
        text = json.dumps(report, sort_keys=True, allow_nan=False, indent=2)
        if args.json:
            path = args.json.resolve()
            if path.is_relative_to(dm.ROOT) or path.suffix != ".json":
                raise ValueError("use a .json path outside the checkout")
            write_outputs(dm.ROOT, {path: text + "\n"})
            print(f"{len(report['rows'])} defenses, {report['dispositions']}, {len(report['flags'])} flags")
        else:
            print(text)
        return code
    except (ValueError, TypeError, KeyError, OSError, OverflowError) as exc:
        parser.error(str(exc))
