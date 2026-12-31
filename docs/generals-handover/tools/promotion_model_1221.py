#!/usr/bin/env python3
"""Shared reading of the Promotions window for fix-promotion-nodes-1221.py and fix-ladder-columns-1221.py. Writes nothing.

resolved(tree, section, skip, extra)  the manifest's files for rules or sequences, without the names in `skip`, then `extra`, resolved with the engine's own removal replay
                                      (tools/find-dangling-node-removals.py). Returns (removal findings, {name: node}).
nodes(actors)                         every actor with a Buildable in the Promotions queue that is not ~disabled.
ever_listed(nodes, tokens)            every node a player holding `tokens` sees in the window at any point of buying everything it can.
players()                             the kinds of Generals player: side tokens and the general pick.
listing(nodes, ours)                  {player: set of names} plus "other": a player of every non-Generals faction at once.
factions(tree)                        the lobby factions of the Generals pack."""
import pathlib
import re
import runpy
import sys

sys.dont_write_bytecode = True
P = pathlib.Path(__file__).resolve().parent.parent
RANKS = {"rank%d" % i for i in range(1, 9)}
GIVEN = ["canselectfrenzy", "canselectrepair", "rank_carpetbomb", "rank_gpsscrambler"]  # a Generals base grants these
USA = ["usa_side", "usaselected", "generals_menu"]
CHINA = ["china_side", "chselected", "genredguardtrainingprereq", "generals_menu", "generals_menu_china"]
GLA = ["gla_side", "glaselected", "glmarauderprereq", "normalscudlauncher", "glbikeprereq", "generals_menu", "generals_menu_gla"]
PICKS = {
    "usa": (USA, ["usa_normal", "usa_airforcegeneral", "usa_lasergeneral", "usa_superweaponsgeneral"]),
    "china": (CHINA, ["china_normal", "china_tankgeneral", "china_infantrygeneral", "china_nukegeneral"]),
    "gla": (GLA, ["gla_normalgeneral", "gla_toxingeneral", "gla_demolitiongeneral", "gla_stealthgeneral"]),
}
_engine = None


def engine(t):
    global _engine
    if _engine is None:
        e = runpy.run_path(str(P / "tools/find-dangling-node-removals.py"), run_name="engine")
        sys.path.insert(0, str(t / "tools/audit"))
        import miniyaml
        _engine = (e, miniyaml)
    return _engine


def resolved(t, section, skip=(), extra=()):
    e, miniyaml = engine(t)
    paths = [p for p in getattr(miniyaml.load_manifest(t), section) if p.name not in skip] + list(extra)
    tree, _dupes = e["build_tree"](paths)
    findings, tops = e["resolve_all"](tree)
    return findings, {n.key: n for n in tops}


def child(node, key):
    return next((c for c in node.children if c.key == key), None) if node is not None else None


def val(node, key):
    c = child(node, key)
    return (c.value or "").strip() if c is not None else ""


class Tree(dict):
    """The promotion nodes, with the tokens Player traits grant once a condition's prerequisites are held: [(token, [prerequisite list], factions or None)]."""
    derived = ()


def player_grants(actors):
    player = actors.get("Player")
    if player is None:
        return []
    conditions = {}
    for c in player.children:
        if c.key.split("@")[0] == "GrantConditionOnPrerequisite":
            conditions.setdefault(val(c, "Condition"), []).append([x.strip().lower() for x in val(c, "Prerequisites").split(",") if x.strip()])
    out = []
    for c in player.children:
        if c.key.split("@")[0] == "ProvidesPrerequisite" and val(c, "RequiresCondition") in conditions:
            factions = {x.strip() for x in val(c, "Factions").split(",") if x.strip()} or None
            out.append((val(c, "Prerequisite").lower(), conditions[val(c, "RequiresCondition")], factions))
    return out


def derive(tree, held):
    """`held` with every Player-granted token it earns (a lobby faction is told by the player's side token)."""
    faction = {"usaselected": "usa", "chselected": "china", "glaselected": "gla"}
    mine = {faction[t] for t in faction if t in held}
    for _ in range(3):
        for token, wants, factions in tree.derived:
            if token not in held and (factions is None or mine & factions) and any(all(met(p, held) for p in w) for w in wants):
                held.add(token)
    return held


def nodes(actors):
    out = Tree()
    out.derived = player_grants(actors)
    for a, n in actors.items():
        if a.startswith("^"):
            continue
        b = child(n, "Buildable")
        if b is None or "Promotions" not in [x.strip() for x in val(b, "Queue").split(",")]:
            continue
        pre = [x.strip().lower() for x in val(b, "Prerequisites").split(",") if x.strip()]
        if "~disabled" in pre or "disabled" in pre:
            continue
        low = a.lower()
        provides = [(val(c, "Prerequisite") or low).lower() for c in n.children if c.key.split("@")[0] == "ProvidesPrerequisite"]
        rank = max((int(m.group(1)) for p in pre for m in [re.fullmatch(r"rank([0-9])", p)] if m), default=1)
        if "rank_gpsscrambler" in pre:
            rank = max(rank, 5)
        elif "rank_carpetbomb" in pre:
            rank = max(rank, 3)
        order = int(val(b, "BuildPaletteOrder") or 9999)
        out[low] = dict(name=a, pre=pre, provides=provides, order=order, rank=rank, node=n)
    return out


def met(p, held):
    t = p.lstrip("~")
    return (t[1:] not in held) if t.startswith("!") else (t in held)


def ever_listed(tree, tokens):
    held, seen, bought = derive(tree, set(tokens) | RANKS), set(), set()
    while True:
        seen |= {a for a, i in tree.items() if all(met(p, held) for p in i["pre"] if p.startswith("~"))}
        buy = {a for a in seen - bought if all(met(p, held) for p in tree[a]["pre"])}
        if not buy:
            return seen
        bought |= buy
        held |= {t for a in buy for t in tree[a]["provides"]}
        derive(tree, held)


def players():
    out = {}
    for side, (base, picks) in PICKS.items():
        for pick in picks:
            extra = ["generals_tank_paradrop"] if pick == "china_tankgeneral" else []
            out[side + ":" + pick] = base + GIVEN + [pick] + extra
    out["china:leang"] = ["chselected", "leangselected", "china_commandcenterleang", "china_branchpick_boss", "generals_menu", "generals_menu_china"] + GIVEN
    return out


def listing(tree, ours):
    out = {k: ever_listed(tree, v) for k, v in players().items()}
    mine = {t for v in players().values() for t in v}
    other = {p.lstrip("~") for a, i in tree.items() if a not in ours for p in i["pre"] if p.startswith("~") and not p.startswith("~!")} - mine
    out["other"] = ever_listed(tree, other)
    return out


def side_of(name):
    return "shared" if name.startswith("upemergencyrepair") else name.split("_")[0]


def factions(t):
    text = (t / "mods/cameo/ContentPacks/Generals/yaml/rules_generals.yaml").read_text(encoding="utf-8-sig")
    return [x for x in re.findall(r"^\s*InternalName:\s*(\S+)\s*$", text, re.M) if not x.startswith("Random")]


def ours_in(t):
    """Lower-case names of the actors the Generals pack and rules/generals.yaml define."""
    mod = t / "mods/cameo"
    out = set()
    for f in list((mod / "ContentPacks/Generals").rglob("*.yaml")) + [mod / "rules/generals.yaml"]:
        for line in f.read_text(encoding="utf-8-sig", errors="replace").splitlines():
            if line and line[0] not in " \t#^" and line.rstrip().endswith(":"):
                out.add(line.rstrip()[:-1].lower())
    return out


def registered(raw, rels):
    return all(pathlib.Path(x).name.encode() in raw for x in rels)


def register(raw, pairs):
    """content.yaml with each (section header, relative path) added as the last line of that list."""
    lines = raw.splitlines(keepends=True)
    for header, rel in pairs:
        start = next(i for i, l in enumerate(lines) if l.rstrip() == header) + 1
        end = next((i for i in range(start, len(lines)) if re.match(rb"^[^\t #\r\n]", lines[i])), len(lines))
        last = [i for i in range(start, end) if lines[i].strip() and not lines[i].lstrip().startswith(b"#")][-1]
        nl = b"\r\n" if lines[last].endswith(b"\r\n") else b"\n"
        if not lines[last].endswith(nl):
            lines[last] += nl
        lines.insert(last + 1, b"\tContentPacks|" + rel.split("ContentPacks/")[1].encode() + nl)
    return b"".join(lines)
