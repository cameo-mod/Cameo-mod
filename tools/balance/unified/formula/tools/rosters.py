#!/usr/bin/env python3
"""Who can BUILD each unit and defense: the faction lists the side test counts by (read through engine_rules.py).
Usage: py rosters.py --root TREE --inventory DIR        reads units.csv and buildings.csv there, writes rosters.csv there
Rule, after the engine's TechTree and ClassicProductionQueue:
 - a prerequisite token is granted by an owned actor's ProvidesPrerequisite trait (with its Factions and RequiresPrerequisites), by an owned
   actor with a build limit (its own name), or by the Player actor; lobby options count as they stand;
 - promotions are bought with points earned in play (the player actor itself produces them);
 - a faction owns its starting base (and what it deploys into) and whatever it can then build; a unit it merely starts with is not one it can
   build, and a captured building does not count;
 - a unit is buildable when an owned actor produces its queue and every plain prerequisite is granted; a "!" prerequisite is tried by taking
   every actor that grants it out of the game and asking again (an upgrade the player need not buy then changes nothing; a barracks the player must
   build takes the unit away)."""
import argparse, collections, csv, pathlib, sys, time
ap = argparse.ArgumentParser(); ap.add_argument('--root', required=True, type=pathlib.Path); ap.add_argument('--inventory', required=True, type=pathlib.Path); a_ = ap.parse_args()
ROOT = a_.root.resolve(); sys.dont_write_bytecode = True; sys.stdout.reconfigure(encoding='utf-8')
sys.path[:0] = [str(pathlib.Path(__file__).resolve().parent), str(ROOT / 'tools/audit'), str(ROOT / 'tools/balance')]
import engine_rules; engine_rules.patch()
from cameo_model import Model

T0 = time.time()
model = Model(ROOT); rs = model.rs
SIDES = [f.internal for f in model.real_factions() if f.selectable]
ACT = {}
for a in rs.actors:
    if not a.startswith(('^', '$', '-')):
        r = rs.resolve(a)
        if r is not None:
            ACT[a.lower()] = r
print(f'{len(ACT)} actors read in {time.time() - T0:.0f} s', flush=True)
base = lambda k: k.split('@')[0]
words = lambda s: [x.strip().lower() for x in str(s or '').split('#')[0].split(',') if x.strip()]
where = lambda n: f"{str(n.file).replace(chr(92), '/').split('mods/cameo/')[-1]}:{n.line}"
PROVIDE = ('ProvidesPrerequisite', 'ProvidesPrerequisiteValidatedFaction', 'ProvidesDelayedPrerequisite')
LOBBY = {t for t in model.lobby_tokens() if t not in ('generals-bossgenerals', 'disabled')}
OPTION = Model.OPTION_TOKEN_PREFIXES

# everything read once per actor: what it grants, what it produces, what it needs
TRAITS, PROD, BUILD, EXP = {}, {}, {}, {}


def provide_nodes(r, name):
    for c in r.children:
        if base(c.key) in PROVIDE:
            cond = c.get('RequiresCondition') or ''
            if name == 'player' and cond and cond != 'haspoints' and 'derricklimit' not in cond:
                continue  # counters and bot flags; points are earned in any match, and a build limit is open at the start
            if 'chose-china-boss' in cond.replace('!chose-china-boss', ''):
                continue
            yield ((c.get('Prerequisite') or name).strip().lower(), words(c.get('Factions')), [t.replace('~', '') for t in words(c.get('RequiresPrerequisites'))], c)


for a, r in ACT.items():
    g = list(provide_nodes(r, a))
    for c in r.children:
        if base(c.key) == 'ProvidesTeamProxyActor' and (c.get('Actor') or '').lower() in ACT:
            g += list(provide_nodes(ACT[c.get('Actor').lower()], c.get('Actor').lower()))
    b = r.child('Buildable')
    if b is not None and b.get('BuildLimit') and str(b.get('BuildLimit')).split()[0] != '0':
        g.append((a, [], [], b))
    TRAITS[a] = g
    made = set()
    for c in r.children:
        if c.get('Produces'):
            made |= set(words(c.get('Produces')))
    PROD[a] = made
    if b is not None and b.get('Queue'):
        pos, neg = [], []
        for t in words(b.get('Prerequisites')):
            (neg if '!' in t else pos).append(t.replace('~', '').replace('!', ''))
        BUILD[a] = (set(words(b.get('Queue'))), words(b.get('Factions')), pos, frozenset(neg))
    EXP[a] = [x.lower() for x in model._expansions(r)]
print(f'traits read, {len(BUILD)} buildable actors, {time.time() - T0:.0f} s', flush=True)


def closure(side, banned=frozenset()):
    """what the side can build without ever owning an actor that grants a banned token; first[token] = (provider, trait)"""
    owned, have, made, can, first = set(), set(), set(), set(), {}
    todo = []

    def own(a):
        if a in owned or a not in ACT or any(t in banned for t, facs, need, node in TRAITS[a] if not facs or side in facs):
            return
        owned.add(a); made.update(PROD[a]); todo.append(a)
        for x in EXP[a]:
            own(x)

    own('player')
    for x in model.starting_actors(side):
        own(x.lower())
    waiting = [a for a, (queues, facs, pos, neg) in BUILD.items() if not facs or side in facs]
    pending = []  # grants waiting for their own requirement
    changed = True
    while changed:
        changed = False
        while todo:
            a = todo.pop()
            pending += [(a, t, facs, need, node) for t, facs, need, node in TRAITS[a] if not facs or side in facs]
        rest = []
        for a, t, facs, need, node in pending:
            if t in have:
                continue
            if any((x.lstrip('!') in have) == x.startswith('!') for x in need):
                rest.append((a, t, facs, need, node)); continue
            have.add(t); first[t] = (a, node); changed = True
        pending = rest
        left = []
        for a in waiting:
            queues, facs, pos, neg = BUILD[a]
            if queues & made and all(t in have or t in LOBBY or t.startswith(OPTION) for t in pos):
                can.add(a); own(a); changed = True
            else:
                left.append(a)
        waiting = left
    return can, have, first


BEGIN, START = {}, {}
for s in SIDES:
    BEGIN[s] = {x.lower() for x in model.starting_actors(s)}
    begin = set(BEGIN[s]) | {'player'}
    for x in BEGIN[s]:
        begin.update(EXP.get(x, ()))
    START[s] = {t for a in begin for t, facs, need, node in TRAITS.get(a, ()) if not facs or s in facs}


def how(a, side, first):
    """the plain prerequisites of a, followed back to the starting base"""
    steps, todo, seen = [], [a], set()
    while todo:
        cur = todo.pop(0)
        for t in BUILD[cur][2]:
            if t in START[side] or t in LOBBY or t.startswith(OPTION) or t in seen:
                continue
            seen.add(t)
            p, node = first[t]
            steps.append(f"{t} from {p} ({where(node)})")
            if p in BUILD:
                todo.append(p)
    return '; '.join(steps)


rd = lambda f: list(csv.DictReader(open(f, encoding='utf-8-sig')))
wanted = {}
for f in ('units.csv', 'buildings.csv'):
    for r in rd(a_.inventory / f):
        wanted[r['id']] = r['costed for']
FIRST = {s: closure(s) for s in SIDES}
BANNED, rows = {}, []
for i in sorted(wanted):
    a = i.lower()
    if a not in BUILD or 'disabled' in BUILD[a][2]:
        continue
    neg = BUILD[a][3]
    b = ACT[a].child('Buildable'); line = f"{where(b.child('Prerequisites') or b)}: {b.get('Prerequisites')}"
    for s in SIDES:
        can, have, first = FIRST[s]
        if a not in can or neg & START[s]:
            continue
        if neg:
            if (s, neg) not in BANNED:
                BANNED[s, neg] = closure(s, neg)
            can, have, first = BANNED[s, neg]
            if a not in can:
                continue
        rows.append(dict(unit=i, faction=s, costed_for=wanted[i], how=how(a, s, first) or 'starting base only', rule_line=line, starts_with='yes' if a in BEGIN[s] else ''))
with open(a_.inventory / 'rosters.csv', 'w', newline='', encoding='utf-8-sig') as h:
    POOL = {x.lower() for x in model.random_pool()}  # a faction is in the game when Random draws from it
    z = csv.DictWriter(h, ['unit', 'faction', 'costed_for', 'how', 'rule_line', 'starts_with', 'in the game']); z.writeheader(); z.writerows(r | {'in the game': 'yes' if r['faction'].lower() in POOL else 'no'} for r in rows)
assert POOL, 'the rules give no Random pool'
none = sorted(i for i in wanted if i.lower() in BUILD and not any(r['unit'] == i for r in rows))
print(f'rosters.csv: {len(rows)} rows for {len(SIDES)} factions, {time.time() - T0:.0f} s; buildable by nobody: {len(none)} {none[:12]}')
