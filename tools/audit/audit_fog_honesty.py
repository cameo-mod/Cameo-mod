#!/usr/bin/env python3
"""audit_fog_honesty — ratchet on global-actor-enumeration inside bot modules.

The acceptance contract (AI_ARCHITECTURE §0a, maintainer ruling 2026-09-28)
requires the candidate bot to fight WITHOUT map-wide vision. Nothing else
verifies that mechanically: a `World.Actors` scan in a targeting loop is an
omniscience leak whether or not anyone intended it.

This audit counts global-enumeration sites per bot-module source file and
compares them to a committed manifest
(tools/audit/fog_honesty_manifest.json):

  * a file's count INCREASING means a new unreviewed omniscience site — FAIL;
  * a count DECREASING is noted but does not fail (the manifest wants a
    deliberate `--write` so removals are recorded, not silent);
  * files in the Fransbot donor stack may not contain ANY unmanifested site —
    the donor is the fog-honest candidate in isolation.

What counts as a "site": `World.Actors`, `world.Actors`, `ActorsHavingTrait`,
`ActorsWithTrait` (missed until 2026-09-30: it sees every actor too), `ActorsInBox`, `FindActorsInCircle` on a World — enumerations that see every
actor regardless of shroud. Honest mechanisms (`Shroud.IsVisible`,
`CanBeViewedByPlayer`, `FrozenActor` memory, `Player.PlayerActor` scans) do not
match these patterns and are not counted. Sites inside `//` comments are
stripped before counting.

Second check (DESIGN §19.5; CP11 ratchet 2026-11-30): no module that can run for a `genericbot` bot may switch a
visibility check off (`Check…Visibility: false`, `UseFoggedObservation: false`, `RespectShroud: false`) unless its
own fog switches carry the frozen-memory contract: the generic `EngineerBotModule` needs `FogEngCrate` AND
`FogRemember` true, the generic `CratePickupBotModule` needs `FogEngCrate` true and a `SwitchCondition` that holds
for every reachable condition assignment. No module is exempt by name. Condition scopes are evaluated per bot with
unknown names tried both ways over a PRESENCE-ONLY grammar (names, true/false, && || ! ( )); numeric, comparison,
malformed and too-complex scopes fail closed. `classic` is the omniscient A/B reference and is not checked.

A count-only ratchet cannot tell "enumerating my own units" (honest — own
actors are always visible) from "enumerating enemy targets" (a cheat). It does
not try: the manifest freezes today's totals so any new site gets a human
review. Semantic review lives with the reviewer; the audit's job is to make
omniscience a deliberate act.

Third check (LC6): the runtime canaries — `CanaryObserved`/`CanaryObservedAll`
calls logging `FOGCANARY-VIOLATION` when a decision consumes an unseen actor —
are pinned per file by SITE NAME and count
(tools/audit/fog_canary_manifest.json). A name disappearing or its count
dropping means instrumentation was silently removed — FAIL. New sites or
higher counts are improvements the manifest only records after `--write`.

Usage:
  python tools/audit/audit_fog_honesty.py                # check
  python tools/audit/audit_fog_honesty.py --write        # re-baseline manifests
"""

from __future__ import annotations

import argparse
import json
import pathlib
import re
import sys
from itertools import product

REPO = pathlib.Path(__file__).resolve().parents[2]
MANIFEST = REPO / "tools" / "audit" / "fog_honesty_manifest.json"
CANARY_MANIFEST = REPO / "tools" / "audit" / "fog_canary_manifest.json"

# LC6 runtime canaries: a consumption point calls CanaryObserved(actor,
# "site-name")/CanaryObservedAll(list, "site-name") with a LITERAL site tag;
# the manifest pins each tag's count per file so a refactor cannot silently
# drop or rename instrumentation (the variable `site` inside CanaryObservedAll
# forwards — not a literal — and is not counted).
CANARY_SITE = re.compile(r'\bCanaryObserved(?:All)?\s*\([^,]+,\s*"([^"]+)"')

# Bot-module roots, relative to the repo. The engine copy is gitignored but
# present in built worktrees; a missing dir is skipped, not an error.
SCAN_ROOTS = [
    ("OpenRA.Mods.Fransbot/Traits", True),   # donor stack — strictest
    ("OpenRA.Mods.CA/Traits/BotModules", False),
    ("OpenRA.Mods.Cameo/Traits/BotModules", False),
    ("engine/OpenRA.Mods.Common/Traits/BotModules", False),
    ("engine/OpenRA.Mods.AS/Traits/BotModules", False),
]
# Cameo keeps bot traits at Traits/ root rather than BotModules/ — globbed.
SCAN_GLOBS = [
    ("OpenRA.Mods.Cameo/Traits", "*Bot*.cs"),
    ("OpenRA.Mods.Cameo/Traits", "Ai*Log*.cs"),
    ("OpenRA.Mods.Cameo/Traits", "AiSituation*.cs"),
    ("OpenRA.Mods.Cameo/Traits", "BeaconTracker.cs"),
]

PATTERNS = re.compile(
    r"\b(?:World|world)\.Actors\b"
    r"|\bActorsHavingTrait\b"
    r"|\bActorsWithTrait\b"
    r"|\bActorsInBox\b"
    r"|\bFindActorsInCircle\b"
    r"|\bWorld\.FindActorsInCircle\b"
)

LINE_COMMENT = re.compile(r"//.*$")


def iter_sources():
    seen = set()
    for rel, strict in SCAN_ROOTS:
        root = REPO / rel
        if not root.is_dir():
            continue
        for cs in sorted(root.rglob("*.cs")):
            relname = cs.relative_to(REPO).as_posix()
            if relname in seen:
                continue
            seen.add(relname)
            yield relname, strict
    for dirname, pattern in SCAN_GLOBS:
        root = REPO / dirname
        if not root.is_dir():
            continue
        for cs in sorted(root.glob(pattern)):
            relname = cs.relative_to(REPO).as_posix()
            if relname not in seen:
                seen.add(relname)
                yield relname, False


def count_sites(path: pathlib.Path) -> int:
    count = 0
    for line in path.read_text(encoding="utf-8", errors="replace").splitlines():
        code = LINE_COMMENT.sub("", line)
        count += len(PATTERNS.findall(code))
    return count


def canary_sites(path: pathlib.Path) -> dict[str, int]:
    sites: dict[str, int] = {}
    for line in path.read_text(encoding="utf-8", errors="replace").splitlines():
        code = LINE_COMMENT.sub("", line)
        for m in CANARY_SITE.finditer(code):
            sites[m.group(1)] = sites.get(m.group(1), 0) + 1
    return sites


# DESIGN §19.5 fog contract (CP11, CHATGPT_BOT_CODE_PROPOSALS_03 + CHATGPT_03_VERIFY_01): no NAME-based unlimited
# exemption any more. A visibility switch may be off for a generic (Frankenstein) bot only where the module's own fog
# switches enforce the frozen-memory behaviour instead:
#   * EngineerBotModule (generic): FogEngCrate AND FogRemember true; then CheckCapture/CheckRepairTargetsForVisibility may be false;
#   * CratePickupBotModule (generic): FogEngCrate true and a SwitchCondition that holds for EVERY reachable assignment;
#     then CheckTargetsForVisibility may be false.
# CaptureManagerBotModuleCA has no exemption: it is classic-only by RequiresCondition, and if that scope ever reached a
# generic bot it would fail. `classic` (the omniscient A/B reference) is not checked.
VISIBILITY_SWITCH = re.compile(r"^(Check\w*Visibility|UseFoggedObservation|RespectShroud)$")
FOG_CONTRACT_MODULES = ("EngineerBotModule", "CratePickupBotModule")
# Engine identifier shape (OpenRA VariableExpression): starts with a letter or `_`, continues with letters, digits,
# `_` and the "mixed" characters . $ - @, and may not END with a mixed character.
IDENT = re.compile(r"[A-Za-z_](?:[A-Za-z0-9_.$@\-]*[A-Za-z0-9_])?")
MAX_UNKNOWN = 12   # audit resource guard (2^12 assignments), not a gameplay threshold: more unknown names fail closed


def _tokens(expr: str) -> list[str]:
    """PRESENCE-ONLY grammar: names, true/false, `&&`, `||`, `!`, `(`, `)`. Anything else — a number, `==`, `!=`,
    `<`, `>`, `<=`, `>=`, `+`, `-`, `*`, `/`, `%`, `~` or any other character — raises ValueError. In the engine a
    condition is an integer COUNT (VariableExpression), so `stacked > 1` is NOT the presence of `stacked`; this audit
    does not model counts and fails closed instead of guessing (Sol FIX on c30fc6b8)."""
    out, i = [], 0
    while i < len(expr):
        c = expr[i]
        if c.isspace():
            i += 1
        elif expr.startswith(("&&", "||"), i):
            out.append(expr[i:i + 2])
            i += 2
        elif c == "!" and not expr.startswith("!=", i):
            out.append("!")
            i += 1
        elif c in "()":
            out.append(c)
            i += 1
        else:
            m = IDENT.match(expr, i)
            end = m.end() if m else i
            if not m or (end < len(expr) and (expr[end].isalnum() or expr[end] in "_.$@-")):
                raise ValueError(f"unsupported condition grammar at {i} in {expr!r} (presence-only: names, true/false, && || ! ( ))")
            out.append(m.group(0))
            i = end
    return out


def _parse(toks: list[str]):
    """Recursive descent with the engine precedence ! > && > ||. Returns a function env(name)->bool -> bool."""
    pos = 0

    def peek():
        return toks[pos] if pos < len(toks) else None

    def take(t=None):
        nonlocal pos
        cur = peek()
        if cur is None or (t is not None and cur != t):
            raise ValueError(f"malformed condition: expected {t or 'an operand'} at token {pos}")
        pos += 1
        return cur

    def unary():
        t = peek()
        if t == "!":
            take()
            inner = unary()
            return lambda env: not inner(env)
        if t == "(":
            take()
            inner = disj()
            take(")")
            return inner
        if t is None or t in ("&&", "||", ")"):
            raise ValueError(f"malformed condition: expected an operand at token {pos}")
        take()
        if t in ("true", "false"):
            return lambda env, b=(t == "true"): b
        return lambda env, n=t: env(n)

    def conj():
        left = unary()
        while peek() == "&&":
            take()
            right, prev = unary(), left
            left = lambda env, a=prev, b=right: a(env) and b(env)
        return left

    def disj():
        left = conj()
        while peek() == "||":
            take()
            right, prev = conj(), left
            left = lambda env, a=prev, b=right: a(env) or b(env)
        return left

    f = disj()
    if pos != len(toks):
        raise ValueError(f"malformed condition: trailing token {toks[pos]!r}")
    return f


def may_be_active(expr: str, granted: set[str], known: set[str]) -> bool:
    """Can `expr` hold for a bot granted `granted`? Names in `known` are decided by `granted`; every other name
    (prerequisites, personalities, conditions granted without a bot list) is tried as BOTH true and false, so a
    negation cannot hide a reachable scope (the old `unknown = true` rule was wrong under `!`). The literals
    true/false are constants, not names. The grammar is PRESENCE-ONLY (see _tokens): a numeric or comparison
    scope raises ValueError, as do more than MAX_UNKNOWN unknown names and malformed input; callers fail closed."""
    if not expr.strip():
        return True
    toks = _tokens(expr)
    f = _parse(toks)
    names = {t for t in toks if t not in ("&&", "||", "!", "(", ")", "true", "false")}
    unknown = sorted(names - known)
    if len(unknown) > MAX_UNKNOWN:
        raise ValueError(f"{len(unknown)} unresolved names in condition scope")
    for bits in product((False, True), repeat=len(unknown)):
        env = dict(zip(unknown, bits))
        if f(lambda n: n in granted if n in known else env[n]):
            return True
    return False


def fog_contract_failures(node, bot: str, granted: set[str], known: set[str]) -> list[str]:
    """§19.5 failures of one resolved Player child for one bot (empty = honest or out of scope)."""
    if node.key.startswith("-"):
        return []
    base = node.key.split("@", 1)[0]
    off = {k.key for k in node.children if VISIBILITY_SWITCH.fullmatch(k.key) and k.value.strip().lower() == "false"}
    if not off and base not in FOG_CONTRACT_MODULES:
        return []   # only visibility-switch-bearing nodes and the two contract modules are evaluated
    expr = node.get("RequiresCondition") or ""
    try:
        if not may_be_active(expr, granted, known):
            return []
    except (ValueError, SyntaxError, NameError, TypeError) as ex:
        return [f"unresolved visibility scope ({expr!r}: {ex})"]
    if bot == "classic" and "genericbot" not in granted:
        return []   # the isolated omniscient reference, not a mixed generic instance

    def on(key: str) -> bool:
        return (node.get(key) or "").strip().lower() == "true"
    if "genericbot" in granted and base == "EngineerBotModule":
        if not on("FogEngCrate") or not on("FogRemember"):
            return ["generic engineer requires FogEngCrate: true and FogRemember: true"]
        off -= {"CheckCaptureTargetsForVisibility", "CheckRepairTargetsForVisibility"}
    elif "genericbot" in granted and base == "CratePickupBotModule":
        sw = node.get("SwitchCondition")
        if not on("FogEngCrate") or not sw:
            return ["generic crate pickup requires FogEngCrate: true and a SwitchCondition"]
        try:   # the switch must hold for ALL reachable assignments, not merely one
            if may_be_active("!(" + sw + ")", granted, known):
                return [f"generic crate pickup SwitchCondition {sw!r} can be inactive"]
        except (ValueError, SyntaxError, NameError, TypeError) as ex:
            return [f"unresolved crate SwitchCondition scope ({sw!r}: {ex})"]
        off -= {"CheckTargetsForVisibility"}
    return [f"{k}: false reaches this bot" for k in sorted(off)]


# A support-power decision carrying IgnoreVisibility: true strikes enemies the
# bot has never seen (engine-side SupportPowerBotASModule does
# `IgnoreVisibility || CanBeViewedByPlayer` over all IOccupySpace actors).
# §19.5's two sanctioned exceptions do not cover this class. The resolved
# Player carried 56 such decisions; RV2 (AI_MASTER_PLAN §3) flipped the 28
# genericbot-shared ones to seen/remembered-only — classic is unaffected at
# runtime because its RevealsMap leaves nothing invisible. The remaining 28
# live outside the merged AS block. A NEW invisible-strike decision fails
# the audit, removing one is free. (NOVA VERIFY_2026-09-30 finding 1; flip
# ruled by the maintainer-documented RV2 row.)
IGNORE_VISIBILITY_ENEMY_BASELINE = 28


def visibility_switch_failures() -> list[str]:
    """§19.5 over the resolved Player: every generic (Frankenstein) bot and `classic`, per module (CP11)."""
    sys.path.insert(0, str(REPO / "tools" / "audit"))
    import miniyaml  # noqa: E402

    player = miniyaml.Ruleset(REPO).resolve("Player")
    if player is None:
        return ["Player actor does not resolve"]
    bots: dict[str, set[str]] = {}
    for c in player.children:
        if c.key.split("@", 1)[0] == "GrantConditionOnBotOwner":
            for b in (c.get("Bots") or "").split(","):
                cond = (c.get("Condition") or "").strip()
                if cond:
                    bots.setdefault(b.strip(), set()).add(cond)
    # Conditions granted without a Bots list are not tied to one bot type: they stay UNKNOWN (tried both ways).
    unbound = bots.pop("", set())
    known = (set().union(*bots.values()) - unbound) if bots else set()
    scope = sorted(b for b, conds in bots.items() if "genericbot" in conds or b == "classic")
    failures = []
    for c in player.children:
        for bot in scope:
            for why in fog_contract_failures(c, bot, bots[bot], known):
                failures.append(f"Player.{c.key} [{bot}]: {why} (DESIGN §19.5)")
    return failures


def count_ignore_visibility_enemy() -> int | None:
    """Resolved-Player count of IgnoreVisibility: true decisions whose
    Consideration targets Enemy. None when Player does not resolve."""
    sys.path.insert(0, str(REPO / "tools" / "audit"))
    import miniyaml  # noqa: E402

    player = miniyaml.Ruleset(REPO).resolve("Player")
    if player is None:
        return None

    hits = 0
    stack = list(player.children)
    while stack:
        node = stack.pop()
        iv = node.get("IgnoreVisibility")
        if isinstance(iv, str) and iv.strip().lower() == "true":
            if any(c.key.startswith("Consideration")
                   and isinstance(c.get("Against"), str)
                   and c.get("Against").strip().lower() == "enemy"
                   for c in node.children):
                hits += 1
        stack.extend(node.children)
    return hits


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--write", action="store_true", help="re-baseline the manifest")
    args = ap.parse_args()

    current: dict[str, int] = {}
    canary_current: dict[str, dict[str, int]] = {}
    strict_files: set[str] = set()
    for rel, strict in iter_sources():
        n = count_sites(REPO / rel)
        if n:
            current[rel] = n
        canary = canary_sites(REPO / rel)
        if canary:
            canary_current[rel] = canary
        if strict:
            strict_files.add(rel)

    if args.write:
        MANIFEST.write_text(json.dumps(current, indent=2, sort_keys=True) + "\n", encoding="utf-8")
        CANARY_MANIFEST.write_text(json.dumps(canary_current, indent=2, sort_keys=True) + "\n", encoding="utf-8")
        print(f"wrote {MANIFEST.name}: {len(current)} files, {sum(current.values())} sites")
        print(f"wrote {CANARY_MANIFEST.name}: {len(canary_current)} files, "
              f"{sum(sum(f.values()) for f in canary_current.values())} canary sites")
        return 0

    if not MANIFEST.is_file():
        print(f"FAIL: manifest missing ({MANIFEST}) — run with --write to seed it")
        return 1
    baseline = json.loads(MANIFEST.read_text(encoding="utf-8"))

    failures: list[str] = []
    notes: list[str] = []
    switch_failures = visibility_switch_failures()
    iv_count = count_ignore_visibility_enemy()
    if iv_count is None:
        switch_failures.append("Player actor does not resolve — IgnoreVisibility ratchet cannot run")
    elif iv_count > IGNORE_VISIBILITY_ENEMY_BASELINE:
        switch_failures.append(
            f"{iv_count} IgnoreVisibility(enemy) support-power decisions "
            f"(baseline {IGNORE_VISIBILITY_ENEMY_BASELINE}) — new invisible strikes need a §19.5 maintainer ruling")
    elif iv_count < IGNORE_VISIBILITY_ENEMY_BASELINE:
        notes.append(f"IgnoreVisibility(enemy) decisions: {IGNORE_VISIBILITY_ENEMY_BASELINE} -> "
                     f"{iv_count} (fewer invisible strikes — lower the baseline)")
    for rel, n in sorted(current.items()):
        base = baseline.get(rel)
        if base is None:
            kind = "NEW FILE (fransbot stack — no unmanifested sites allowed)" if rel in strict_files else "NEW FILE"
            if n > 0:
                failures.append(f"{rel}: {n} enumeration site(s), none manifested - {kind}")
        elif n > base:
            failures.append(f"{rel}: {base} -> {n} (+{n - base}) enumeration site(s) added - review for fog honesty")
        elif n < base:
            notes.append(f"{rel}: {base} -> {n} (sites removed - refresh manifest with --write)")
    for rel in baseline:
        if rel not in current:
            notes.append(f"{rel}: manifest entry stale (file gone or clean) - refresh with --write")

    # LC6 canary ratchet: every manifested site name must still exist with at
    # least its recorded call count — a vanished tag is coverage silently lost.
    if not CANARY_MANIFEST.is_file():
        failures.append(f"canary manifest missing ({CANARY_MANIFEST}) — run with --write to seed it")
    else:
        canary_baseline = json.loads(CANARY_MANIFEST.read_text(encoding="utf-8"))
        for rel, sites in sorted(canary_baseline.items()):
            got = canary_current.get(rel, {})
            for site, n in sites.items():
                if site not in got:
                    failures.append(f"{rel}: canary site \"{site}\" removed ({n} call(s) manifested)")
                elif got[site] < n:
                    failures.append(f"{rel}: canary site \"{site}\" {n} -> {got[site]} call(s) — coverage dropped")
                elif got[site] > n:
                    notes.append(f"{rel}: canary site \"{site}\" {n} -> {got[site]} call(s) — refresh with --write")
            for site in sorted(set(got) - set(sites)):
                notes.append(f"{rel}: new canary site \"{site}\" ({got[site]} call(s)) — refresh with --write")
        for rel in sorted(set(canary_current) - set(canary_baseline)):
            for site, n in sorted(canary_current[rel].items()):
                notes.append(f"{rel}: new canary site \"{site}\" ({n} call(s)) — refresh with --write")

    for note in notes:
        print(f"  note: {note}")
    for f in switch_failures:
        print(f"FAIL: {f}")
    if switch_failures and not failures:
        print(f"{len(switch_failures)} Frankenstein module(s) switch a visibility check off")
        return 1
    if failures:
        for f in failures:
            print(f"FAIL: {f}")
        print(f"{len(failures)} file(s) gained unreviewed global-actor enumeration")
        return 1
    print(f"PASS: {len(current)} files, {sum(current.values())} manifested enumeration sites, no new omniscience")
    return 0


if __name__ == "__main__":
    sys.exit(main())
