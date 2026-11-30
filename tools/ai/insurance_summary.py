"""Read schema-1 observational insurance streams; absent/incomplete evidence is UNKNOWN."""
import json
import math
import pathlib

MAX_BYTES = 128 * 1024 * 1024
MAX_LINE = 65536
MAX_ROWS = 200000
REASONS = {"dynamic_rescue", "dynamic_purifier_bonus", "legacy_secondaryinsurance"}
# The producer's pinned label (InsuranceTelemetry.cs). It is wrong for production refunds: the engine credits queue
# cancel/refund payouts to Earned (ProductionQueue.cs GiveResources/GiveCash without isRefund), so "income" below is the
# engine Earned total (refunds and other grants included), NOT natural income, and income_share = insurance / Earned is a
# LOWER BOUND on the natural-income share (CP14, CHATGPT_03_VERIFY_01 section 5). The string stays as written: renaming it
# would break the strict schema-1 check and the byte-identical release stream. The reader reports the honest quantity instead
# (earned_minus_insurance, labelled below). Do not feed the share to learning until refunds are separated.
BASIS = "engine_earned_delta_excludes_starting_cash_and_refunds"


def _object(pairs):
    result = {}
    for key, value in pairs:
        if key in result:
            raise ValueError("duplicate field")
        result[key] = value
    return result


def read(path):
    """One match per file, complete tick-zero start and covered end per bot."""
    try:
        with pathlib.Path(path).open("rb") as stream:
            data = stream.read(MAX_BYTES + 1)
        if len(data) > MAX_BYTES:
            raise ValueError("file bound")
        lines = data.splitlines(keepends=True)
        if not lines or len(lines) > MAX_ROWS:
            raise ValueError("row bound")
        states = {}
        match = None
        for line in lines:
            if len(line) > MAX_LINE or not line.endswith(b"\n"):
                raise ValueError("line bound/truncated")
            r = json.loads(line, object_pairs_hook=_object)
            if not isinstance(r, dict) or r.get("schema") != "cameo-insurance" or type(r.get("version")) is not int or r["version"] != 1:
                raise ValueError("schema")
            uid = r.get("game_uid")
            if not isinstance(uid, str) or not 0 < len(uid) <= 128 or match not in (None, uid):
                raise ValueError("match")
            match = uid
            for k in ("slot", "seq", "tick", "timestep", "requested", "credited", "cumulative"):
                limit = (1 << 63) - 1 if k in ("credited", "cumulative") else (1 << 31) - 1
                if type(r.get(k)) is not int or not 0 <= r[k] <= limit:
                    raise ValueError("integer")
            if r.get("kind") == "dropped":
                # SPK-01: a counted drop. The stream is incomplete by design; it is reported as UNKNOWN, not a crash.
                if r.get("complete") is not False or r.get("reason") != "row_budget" or not 0 < r["requested"] \
                        or r["credited"] != 0 or r.get("income_basis") != BASIS:
                    raise ValueError("dropped")
            elif r.get("complete") is not True or r.get("income_basis") != BASIS:
                raise ValueError("incomplete")
            for k in ("difficulty", "faction"):
                if not isinstance(r.get(k), str) or not 0 < len(r[k]) <= 128:
                    raise ValueError("profile")
            slot = r["slot"]
            if slot not in states:
                if len(states) >= 64 or r.get("kind") != "start" or r["seq"] != 0 or r["tick"] != 0 or r["cumulative"]:
                    raise ValueError("start")
                states[slot] = {"seq": -1, "tick": 0, "total": 0, "end": False, "reasons": {},
                                "difficulty": r["difficulty"], "faction": r["faction"], "timestep": r["timestep"]}
            s = states[slot]
            if s["end"] or r["seq"] != s["seq"] + 1 or r["tick"] < s["tick"] or any(r[k] != s[k] for k in ("difficulty", "faction", "timestep")):
                raise ValueError("sequence/identity")
            s["seq"], s["tick"] = r["seq"], r["tick"]
            kind = r.get("kind")
            if kind == "payout":
                if r.get("reason") not in REASONS or r["requested"] <= 0 or r["credited"] > r["requested"]:
                    raise ValueError("payout")
                s["total"] += r["credited"]
                s["reasons"][r["reason"]] = s["reasons"].get(r["reason"], 0) + r["credited"]
            elif kind in ("start", "end"):
                if r.get("reason") != "none" or r["requested"] or r["credited"] or (kind == "start" and r["seq"] != 0):
                    raise ValueError("boundary")
            elif kind == "dropped":
                s.update(end=True, dropped=r["requested"])
            else:
                raise ValueError("kind")
            # A dropped row's cumulative may include credits the budget refused, so it is not checked against the file.
            if kind != "dropped" and r["cumulative"] != s["total"]:
                raise ValueError("total")
            if kind == "end":
                income = r.get("income")
                share = r.get("income_share")
                if type(income) is not int or not s["total"] <= income < (1 << 31):
                    raise ValueError("income")
                if income == 0:
                    if share is not None:
                        raise ValueError("zero denominator")
                elif type(share) not in (int, float) or not math.isfinite(share) or abs(share - s["total"] / income) > 1e-12:
                    raise ValueError("share")
                # income is the engine Earned total (refunds and other grants included), so this is not natural income either.
                s.update(end=True, income=income, share=share, earned_minus_insurance=income - s["total"])
            elif r.get("income") is not None or r.get("income_share") is not None:
                raise ValueError("premature summary")
        if not states or any(not s["end"] for s in states.values()):
            raise ValueError("missing terminal")
        dropped = max((s.get("dropped", 0) for s in states.values()), default=0)
        if dropped:
            return [{"status": "UNKNOWN", "path": f"{path}: incomplete, {dropped} rows dropped by the row budget"}]
        return [{"game_uid": match, "slot": slot, **s, "status": "RECORDED"} for slot, s in sorted(states.items())]
    except (OSError, ValueError, TypeError, KeyError, UnicodeError, OverflowError):
        return [{"status": "UNKNOWN", "path": str(path)}]


def summaries(paths, timestep=None):
    import capture_provenance

    found = False
    seen = set()
    results = []
    for arg in paths:
        p = pathlib.Path(arg)
        files = [p] if p.is_file() and p.name.startswith("cameo-ai-insurance-") else list(p.rglob("cameo-ai-insurance-*.jsonl")) if p.is_dir() else []
        for f in sorted(files):
            resolved = f.resolve()
            if resolved in seen:
                continue
            seen.add(resolved)
            verdict, why = capture_provenance.assess_file(f)
            if verdict == capture_provenance.SENTINEL:
                continue
            if verdict == capture_provenance.REJECT:
                raise ValueError(f"unbound provenance for {f}: {why}")
            found = True
            results.extend(read(f))
    counts = {}
    for r in results:
        if r["status"] == "RECORDED":
            key = r["game_uid"], r["slot"]
            counts[key] = counts.get(key, 0) + 1
    for r in results:
        if r["status"] == "RECORDED":
            if counts[r["game_uid"], r["slot"]] > 1:
                yield {"status": "UNKNOWN", "path": "duplicate insurance match/slot evidence"}
                continue
            if timestep is not None and r["timestep"] != timestep:
                continue
        yield r
    if not found:
        yield {"status": "UNKNOWN", "path": "insurance telemetry absent"}


def print_summary(paths, timestep=None):
    print("insurance credits (engine Earned ledger; starting cash excluded, but production refunds and other grants ARE counted in Earned,"
          " so 'income' is not natural income and the share is a lower bound; do not use it for learning):")
    for r in summaries(paths, timestep):
        if r["status"] == "UNKNOWN":
            print(f"  UNKNOWN: {r['path']}")
        else:
            share = "UNKNOWN (zero income)" if r["share"] is None else f"{100 * r['share']:.2f}%"
            print(f"  match {r['game_uid']} slot {r['slot']} {r['difficulty']}/{r['faction']}: "
                  f"{r['total']} insurance credits / {r['income']} income ({share}); {r['reasons']}; "
                  f"earned minus insurance {r['earned_minus_insurance']} (not natural income: refunds and other grants included)")
