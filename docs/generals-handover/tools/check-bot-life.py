#!/usr/bin/env python3
"""check-bot-life.py <replay> <debug.log | -> [--live <replay>] [--bots china,usa]. Reads a bot match's replay and says per side whether the computer player placed
anything, deployed, built its war factory and ordered fighting vehicles, and whether it stood still; exit 1 when a side did not. A second replay (--live)
is printed beside it.
"""
import argparse
import collections
import importlib.util
import pathlib
import re
import sys

sys.dont_write_bytecode = True
HERE = pathlib.Path(__file__).resolve().parent
DATA = pathlib.Path(r"<out>/bot-life")
spec = importlib.util.spec_from_file_location("read_orders", HERE / "a154-bots/study/read-orders.py")
ro = importlib.util.module_from_spec(spec)
spec.loader.exec_module(ro)

SIDE = re.compile(r"^(usa|china|gla)_")
BUILDING = re.compile(r"(barracks|reactor|center|factory|dealer|stash|tower|cannon|bunker|airfield|patriot|firebase|stinger|network|demotrap|blackmarket|palace|facility|silo|storm|tunnel|supplydropzone|listeningoutpost)")
HARVEST = ("Harvest", "ForceDock", "Deliver")
ATTACK = ("Attack", "AttackMove", "AssaultMove", "ForceAttack")
STILL = 2000
ARMY_BY, ARMY_NEED = 6000, 3
FACTORY = {"china": ("china_weaponsfactory", "china_leangweaponsfactory"), "usa": ("usa_warfactory",), "gla": ("gla_weaponsdealer",)}
FIGHTERS = {
    "china": "assaulttroopcrawler attackoutpost battlemastertank combatcycle dragontank ecmtank emperoroverlord gattlingtank infernocannon leangcombatcycleterror leangdragontank leanggattlingtank "
             "leangoverlordtank listeningoutpost nuclearbattlemaster nuclearoverlord nukecannon overlordtank",
    "usa": "avenger crusadertank humvee humvee_bot1 humvee_bot2 lasercrusader microwavetank paladintank tomahawk",
    "gla": "battlebus battlebus_e1 battlebus_e2 battlebus_toxin bombtruck combatcycle combatcycle_e3 combatcycle_terror combatcycle_toxin demolitionmaraudertank maraudertank quadcannon "
           "rocketbuggy scorpiontank scudlauncher scudlauncher_exp scudlauncher_tox technical toxintractor",
}
FIGHTERS = {side: {"%s_%s" % (side, x) for x in names.split()} for side, names in FIGHTERS.items()}


def kind(item, placed):
    if "_promotion_" in item:
        return "promotions"
    if "_upgrade_" in item or item.endswith("_plug"):
        return "upgrades"
    if item in placed or BUILDING.search(item):
        return "buildings"
    return "units"


# side has no construction yard, no builder and no factory; the test maps' "COUNT Bot<side> buildings lost by <n>: ... standing 0" says the same. From that tick on a silent
# bot is not counted as standing still, and the army rule is judged at that tick. A recording with neither line judges as before: silence is a fault.
BEATEN = re.compile(r"\bBEATEN (usa|china|gla) tick (\d+)([^\r\n]*)")
NOTHING_LEFT = re.compile(r"\bCOUNT Bot(China|USA) buildings lost by (\d+): \d+ standing 0\b")


def beaten_by(lua_text):
    """{side: (tick, what was counted)}: the earliest tick at which the match shows that side beaten"""
    out = {}
    found = [(m.group(1), int(m.group(2)), m.group(3).strip(" :") or "no yard, builder or factory") for m in BEATEN.finditer(lua_text)]
    found += [(m.group(1).lower(), int(m.group(2)), "0 buildings") for m in NOTHING_LEFT.finditer(lua_text)]
    for side, tick, what in found:
        if side not in out or tick < out[side][0]:
            out[side] = (tick, what)
    return out


def lua_beside(log, replay):
    """the lua.log of this run: beside the debug log, under the same name with "debug" changed to "lua", and not older than the recording's match"""
    if log in (None, "-"):
        return ""
    f = pathlib.Path(log)
    f = f.with_name(f.name.replace("debug", "lua", 1))
    if f.name == pathlib.Path(log).name or not f.is_file() or f.stat().st_mtime < pathlib.Path(replay).stat().st_mtime - 3600:
        return ""
    return f.read_text(encoding="utf-8", errors="replace")


def paused_at(orders):
    """the tick from which the game stayed paused, or None. A match map's idle human seat that loses its starting units gets the end screen, and a one-player
    game pauses under it: every bot then stops ordering while the recording goes on"""
    at = None
    for frame, name, _, text in orders:
        if name == "PauseGame":
            at = frame * 3 if text == "Pause" and at is None else (None if text == "UnPause" else at)
    return at


def read(path, log_text="", named=(), lua_text=""):
    """(bots by side, match totals, last tick)"""
    orders, last, bad = ro.read(str(path))
    if bad or not orders:
        raise ValueError("%s: %d unreadable packets, %d orders" % (path, bad, len(orders)))
    end = last * 3
    paused = paused_at(orders)
    if paused is not None:
        end = min(end, paused)
    placed_items = {t for _, n, _, t in orders if n == "PlaceBuilding" and t}
    sides = set(named)
    player = {}          # side -> actor id of the player actor (it gives the placement orders)
    for _, name, subject, text in orders:
        m = SIDE.match(text or "")
        if name in ("StartProduction", "PlaceBuilding") and m:
            sides.add(m.group(1))
            if name == "PlaceBuilding":
                player.setdefault(m.group(1), subject)
            elif "_promotion_" in text:
                player.setdefault(m.group(1), subject)
    sides |= set(re.findall(r"\bBot\w+ side (usa|china|gla)_", log_text))
    bots = {s: {"deploy": None, "placed": [], "orders": collections.Counter(), "ticks": [], "factory": None, "army": []} for s in sorted(sides, key=lambda s: player.get(s, 1 << 30))}
    totals = collections.Counter()
    deploys = {}
    for frame, name, subject, text in orders:
        tick = frame * 3
        m = SIDE.match(text or "")
        if name in ("StartProduction", "PlaceBuilding") and m:
            b = bots[m.group(1)]
            b["ticks"].append(tick)
            if name == "PlaceBuilding":
                b["placed"].append(tick)
                if text in FACTORY[m.group(1)] and b["factory"] is None:
                    b["factory"] = tick
            else:
                b["orders"][kind(text, placed_items)] += 1
                if text in FIGHTERS[m.group(1)]:
                    b["army"].append(tick)
        elif name == "DeployTransform":
            deploys.setdefault(subject, tick)
        elif name in HARVEST:
            totals["harvester"] += 1
        elif name in ATTACK:
            totals["attack"] += 1
    totals["deploy"] = sum(1 for _, n, _, _ in orders if n == "DeployTransform")
    if paused is not None:
        totals["paused"] = paused
    # the starting vehicles are the lowest ids that ever deployed; bots that placed something take them first, in player-actor order
    takers = [s for s in bots if bots[s]["placed"]] + ([s for s in bots if not bots[s]["placed"]] if len(deploys) >= len(bots) else [])
    takers.sort(key=lambda s: player.get(s, 1 << 30))
    for side, actor in zip(takers, sorted(deploys)):
        bots[side]["deploy"] = deploys[actor]
        bots[side]["ticks"].append(deploys[actor])
    beaten = beaten_by(lua_text)
    for side, b in bots.items():
        b["beaten"] = beaten.get(side)
        until = min(end, b["beaten"][0]) if b["beaten"] else end
        points = sorted(t for t in b["ticks"] if t <= until) + [until]
        gaps = [(y - x, x) for x, y in zip([0] + points[:-1], points)]
        b["still"], b["since"] = max(gaps)
    return bots, totals, end


def army(b):
    """(war factory standing, fighting vehicles ordered) by ARMY_BY, or by the side's defeat when that came first"""
    by = min(ARMY_BY, b["beaten"][0]) if b.get("beaten") else ARMY_BY
    return b["factory"] is not None and b["factory"] <= by, sum(t <= by for t in b["army"])


def verdicts(bots, expect, end=ARMY_BY):
    bad = []
    for side, b in bots.items():
        factory, n = army(b)
        beaten = b.get("beaten")
        if (end >= ARMY_BY or beaten) and not (factory and n >= ARMY_NEED):
            bad.append("the %s bot has no army by tick %d: war factory %s, %d fighting vehicles ordered (%d wanted)" % (
                side, min(ARMY_BY, beaten[0]) if beaten else ARMY_BY, "standing" if factory else "none", n, ARMY_NEED))
    if len(bots) < expect:
        bad.append("only %d of %d bots gave any order at all" % (len(bots), expect))
    for side, b in bots.items():
        if not b["placed"]:
            bad.append("the %s bot placed nothing" % side)
        if b["deploy"] is None:
            bad.append("the %s bot never deployed" % side)
        if b["still"] > STILL:
            bad.append("the %s bot stood still for %d ticks from tick %d" % (side, b["still"], b["since"]))
    return bad


def show(title, bots, totals, end):
    print("%s (recording ends at tick %d)" % (title, end))
    for side, b in bots.items():
        o = b["orders"]
        print("  %-5s first deploy %s | placed by 1500: %d, by 3000: %d, in all: %d | orders: buildings %d, units %d, upgrades %d, promotions %d | longest still %d" % (
            side, b["deploy"] if b["deploy"] is not None else "NEVER", sum(t <= 1500 for t in b["placed"]), sum(t <= 3000 for t in b["placed"]), len(b["placed"]),
            o["buildings"], o["units"], o["upgrades"], o["promotions"], b["still"]))
        factory, n = army(b)
        print("        war factory %s | fighting vehicles ordered by %d: %d%s" % ("at tick %d" % b["factory"] if b["factory"] is not None else "NEVER", ARMY_BY, n,
                                                                        "" if end >= ARMY_BY else " (recording ends before %d: army not judged)" % ARMY_BY))
    for side, b in bots.items():
        if b.get("beaten"):
            print("  note: the %s bot was beaten by tick %d (%s, the match's own count); silence after that is not counted" % (side, b["beaten"][0], b["beaten"][1]))
    if "paused" in totals:
        print("  note: the game was PAUSED from tick %d (end screen of a seat that lost, or a menu); nothing after it is judged" % totals["paused"])
    print("  match: deploy orders %d, harvester orders %d, attack orders %d" % (totals["deploy"], totals["harvester"], totals["attack"]))


def run(replay, log, live, named, expect, quiet=False, lua=None):
    log_text = "" if log in (None, "-") else pathlib.Path(log).read_text(encoding="utf-8", errors="replace")
    lua_text = pathlib.Path(lua).read_text(encoding="utf-8", errors="replace") if lua else lua_beside(log, replay)
    bots, totals, end = read(replay, log_text, named, lua_text)
    bad = verdicts(bots, expect, end)
    if not quiet:
        show("THIS MATCH " + pathlib.Path(replay).name, bots, totals, end)
        if log_text:
            print("  debug log: %d lines from the pack's bot modules (GeneralsSkillSet, GeneralsExpand)" % len(re.findall(r"^Generals[A-Za-z]+:", log_text, re.M)))
        if live and pathlib.Path(live).is_file():
            show("LIVE, same map " + pathlib.Path(live).name, *read(live))
        else:
            print("LIVE: no recording to compare with")
        for x in bad:
            print("FAIL: " + x)
        print("bot life: %s" % ("FAIL (%d)" % len(bad) if bad else "PASS"))
    return bad


def selftest():
    dead, live = DATA / "dead-match.orarep", DATA / "live-match.orarep"
    if not dead.is_file() or not live.is_file():
        print("selftest: needs %s and %s" % (dead, live))
        return 2
    d, l = run(dead, "-", None, (), 2, quiet=True), run(live, "-", None, (), 2, quiet=True)
    print("dead recording: %s" % ("; ".join(d) or "passes"))
    print("live recording: %s" % ("; ".join(l) or "passes"))
    hit = beaten_by("x BEATEN china tick 5100: yards 0, builders 0, factories 0\nCOUNT BotUSA buildings lost by 6000: 1 standing 9\nCOUNT BotChina buildings lost by 6000: 7 standing 0")
    print("beaten lines: %s" % hit)
    halt = paused_at([(10, "StartProduction", 1, "x"), (2353, "PauseGame", None, "Pause")])
    back = paused_at([(5, "PauseGame", None, "Pause"), (9, "PauseGame", None, "UnPause")])
    print("pause: stays from %s, lifted %s" % (halt, back))
    ok = halt == 7059 and back is None and list(hit) == ["china"] and hit["china"][0] == 5100 and bool(d) and any("placed nothing" in x for x in d) and any("never deployed" in x for x in d) and not l
    print("selftest: %s" % ("PASS" if ok else "FAIL"))
    return 0 if ok else 1


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("replay", nargs="?")
    ap.add_argument("log", nargs="?")
    ap.add_argument("--live", default=str(DATA / "live-match.orarep"))
    ap.add_argument("--bots", default="", help="sides that must be there, e.g. china,usa (a bot that gave no order at all is then reported by side)")
    ap.add_argument("--expect", type=int, default=2, help="bots in the match (the match gate map has 2)")
    ap.add_argument("--lua", default="", help="the run's lua.log; without it the one beside the debug log is read")
    ap.add_argument("--selftest", action="store_true")
    a = ap.parse_args()
    if a.selftest:
        return selftest()
    if not a.replay or not a.log or not pathlib.Path(a.replay).is_file() or (a.log != "-" and not pathlib.Path(a.log).is_file()):
        print(__doc__)
        return 2
    try:
        return 1 if run(a.replay, a.log, a.live, tuple(x for x in a.bots.split(",") if x), a.expect, lua=a.lua or None) else 0
    except ValueError as e:
        print("bot life: cannot judge: %s" % e)
        return 2


if __name__ == "__main__":
    sys.exit(main())
