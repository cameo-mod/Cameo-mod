"""Step 2: the layer table with no holes. Starts from layers/base.tsv (step 1) and follows every actor a row-carrying actor can turn into
or make. Two rules for actors without words, the same for every faction:
  form:   the same unit in another shape (it transforms into it, or it is the wreck it leaves): the unit's own words and damage factor;
  made:   an object it sends out (drone, missile, strike plane, mine, something a weapon leaves behind): weight Scout, the maker's class group,
          attacker class and damage factor, unit type Aircraft if it flies and Vehicle if not.
Every weapon with damage that a row-carrying actor can reach gets an entry for its attacker class.
Writes numbers/unified_balance.tsv, numbers/added_rows.csv and numbers/census.json."""
import collections, csv, glob, json, math, pathlib, re, shutil, sys
import numpy as np

from where import HERE, IN, WORK, TREES, NUMBERS
H = WORK / 'layers'; OUT = NUMBERS; OUT.mkdir(parents=True, exist_ok=True)
T = HERE; SNAP = TREES / 'e87c9d17'; sys.dont_write_bytecode = True
rd = lambda f: list(csv.DictReader(open(f, encoding='utf-8-sig')))
INV = H / 'inv_copy'                                            # fit_tables' helper writes into the inventory it reads
if INV.exists():
    shutil.rmtree(INV)
shutil.copytree(IN / 'inventory_upstream_only', INV)
sys.argv = ['fit_tables.py', '--root', str(SNAP), '--inventory', str(INV), '--out', str(H / 'unused.json')]
src = (T / 'fit_tables.py').read_text(encoding='utf-8'); src = src[:src.index('# attackers: weapon with the class group')]
ns = {'__file__': str(T / 'fit_tables.py'), '__name__': 'fit_head'}; sys.path.insert(0, str(T)); exec(compile(src, 'fit_tables_head', 'exec'), ns)
rs, lower, S, parts, tg = ns['rs'], ns['lower'], ns['S'], ns['parts'], ns['tg']
lower = {**{n.lower(): n for n in rs.actors if not n.startswith('^')}, **lower}
base = lambda k: k.split('@')[0]
X = json.load(open(IN / 'tables.json', encoding='utf-8'))

tsv = (H / 'base.tsv')            # made a moment before by overlay_make.py from the formula's result files
tsv = tsv.read_text(encoding='utf-8').rstrip('\n').split('\n')
U = {l.split('\t')[1]: l.split('\t') for l in tsv if l.startswith('U\t')}
W = {(p[1], p[2]) for p in (l.split('\t') for l in tsv if l.startswith('W\t'))}
start_u, start_w = len(U), len(W)

FORM = {('Transforms', 'IntoActor'), ('TransformOnCapture', 'IntoActor'), ('TransformOnCondition', 'IntoActor')}
MAKE = ('Actors', 'UnitTypes', 'ActorType', 'ActorTypes', 'Actor', 'DeliveringActor', 'Mine', 'PilotActor', 'DriverActor', 'DropItems', 'InitialUnits', 'IntoActor')
NOT_MAKE = {'ProvidesTeamProxyActor', 'UpdatesPlayerStatistics', 'LobbySystemActorConditionCheckbox', 'DuplicateUnitCrateAction', 'GrantConditionOnProduction',
            'BotTransportTopology', 'CrateSpawner', 'ColorPickerManager', 'ActorSpawnManager', 'GiveBaseBuilderCrateAction', 'StartingUnits'}
WCACHE, ACACHE = {}, {}
KILLER = {}                       # death weapons credited to the killer (DamageSource: Killer): any attacker class can be the firer


def damaging(w):
    r = rs.resolve_weapon(w)
    if r is None:
        return False
    for c in r.children:
        if base(c.key) == 'Warhead' and str(c.value) != 'DummyWarhead':
            d = str(c.get('Damage') or '0')
            if d.isdigit() and int(d) > 0:
                return True
    return False


def chain(w, seen):
    """the weapon and every weapon it sets off; the actors its warheads leave behind"""
    r = rs.resolve_weapon(w)
    if r is None or w.lower() in seen[0] or len(seen[0]) > 40:
        return seen
    seen[0][w.lower()] = w
    for c in r.children:
        if base(c.key) == 'Warhead':
            for key in ('Weapon', 'Weapons', 'DetonationWeapon', 'AirburstWeapon'):
                for x in str(c.get(key) or '').split(','):
                    if x.strip():
                        chain(x.strip(), seen)
            for key in ('Actors', 'Actor'):
                for x in str(c.get(key) or '').split(','):
                    if x.strip().lower() in lower:
                        seen[1].add(x.strip().lower())
        for x in c.children:                                    # projectile settings that name a weapon
            if base(c.key) == 'Projectile' and 'Weapon' in x.key:
                for y in str(x.value or '').split(','):
                    if y.strip():
                        chain(y.strip(), seen)
    return seen


def facts(a):
    """(weapons by name, actors it turns into, actors it makes, has health, flies)"""
    if a in ACACHE:
        return ACACHE[a]
    r = rs.resolve(lower[a]); weapons, forms, made = {}, set(), set()

    def walk(node, trait):
        for c in node.children:
            key = base(c.key)
            field = base(node.key) if key.isdigit() else key
            vals = [x.strip() for x in str(c.value or '').split(',') if x.strip()]
            if ('Weapon' in field and not field.startswith('Dynamic')) or (trait == 'FallsToEarth' and field == 'Explosion'):
                for v in vals:
                    if rs.resolve_weapon(v) is not None:
                        got = chain(v, ({}, set())); weapons.update(got[0]); made.update(got[1])
            names = [v.lower() for v in vals if v.lower() in lower and not v.startswith('^')]
            if names and len(names) == len(vals) and trait not in NOT_MAKE:
                if (trait, field) in FORM:
                    forms.update(names)
                elif field in MAKE:
                    made.update(names)
            walk(c, trait)

    for t in r.children:
        walk(t, base(t.key))
        if str(t.get('DamageSource') or '') == 'Killer':
            for key in ('Weapon', 'EmptyWeapon'):
                if t.get(key):
                    KILLER.update(chain(str(t.get(key)), ({}, set()))[0])
    ACACHE[a] = (weapons, forms, made, r.child('Health') is not None, any(base(c.key) == 'Aircraft' for c in r.children))
    return ACACHE[a]


added, kind = {}, collections.Counter()
todo = sorted(U)
while todo:
    nxt = []
    for i in todo:
        if i not in lower:
            continue
        weapons, forms, made, _h, _f = facts(i)
        for rel, targets in (('form', forms), ('made', made)):
            for a in sorted(targets):
                if a in U:
                    continue
                w2, f2, m2, health, flies = facts(a)
                if not (health or any(damaging(n) for n in w2.values()) or f2 or m2):
                    continue                                    # a camera, a marker: nothing fights it and it fights nothing
                m = U[i]
                wreck = rel == 'made' and 'husk' in a
                if rel == 'form' or wreck:
                    U[a] = ['U', a, m[2], m[3], m[4], m[5], m[6], m[7]]
                    added[a] = ('form' if not wreck else 'wreck', i)
                else:
                    U[a] = ['U', a, 'Scout', 'Aircraft' if flies else 'Vehicle', m[4], '10', m[6], m[7]]
                    added[a] = ('made', i)
                kind[added[a][0]] += 1
                nxt.append(a)
    todo = sorted(nxt)

# ---- weapon entries for every attacker class that reaches a weapon
need = {}
for i in sorted(U):
    if i not in lower:
        continue
    for low, name in facts(i)[0].items():
        if damaging(name) and (low, U[i][6]) not in W:
            need.setdefault((low, U[i][6]), (name, i))

for low, name in sorted(KILLER.items()):
    if damaging(name):
        for atk in sorted({r[6] for r in U.values()}):
            if (low, atk) not in W:
                need.setdefault((low, atk), (name, 'killer'))

left_w, new_w, anyone_fit = [], [], []
for (low, atk), (name, unit) in sorted(need.items()):
    n = next((k for k in (low, name) if rs.resolve_weapon(k) is not None), None)
    try:
        w = S['weapon'](n)
    except Exception as e:                                       # noqa: BLE001  the fit cannot read it: named below
        w, why = None, f'the fit cannot read it ({type(e).__name__})'
    else:
        why = 'no damage warhead the fit can read'
    if not w:
        left_w.append((name, atk, unit, why)); continue
    d, v = parts(n)
    row = atk if atk in X['attackers'] else 'Defence'            # buildings have no attacker row: a building's blast takes the only other row that stands still

    def fit(anyone):
        out = []
        for (we, ty, g, ar, tt, mh), k in tg.items():
            if not anyone and (not (w['valid'] & tt) or w['invalid'] & tt):
                continue
            seen_as = frozenset(w['valid']) if anyone else tt
            full, now = S['hit'](w, (), seen_as, mh), S['hit'](w, ar, seen_as, mh)
            if full > 0 and now > 0:
                table = (X['damage_types'][d][we] * math.exp(np.mean([math.log(X['deliveries'][v][t]) for t in ty.split(' + ')])) * X['attackers'][row][g]) ** (1 / 3)
                out.append((k, math.log(now / full) - math.log(table / 100)))
        return out

    acc = fit(False)
    if not acc:
        acc = fit(True)
        if acc:
            anyone_fit.append(f'{name} | {atk}')
    if not acc:
        left_w.append((name, atk, unit, 'does no damage to any target of the reference set')); continue
    factor = math.exp(sum(k * x for k, x in acc) / sum(k for k, _x in acc))
    new_w.append(['W', low, atk, str(round(factor * 1e6)), d, v, row]); W.add((low, atk))

# ---- write the table in the order the loader reads it
head = [l for l in tsv if not l.startswith(('U\t', 'W\t', 'T\t', 'P\t'))]
lines = head + ['\t'.join(U[i]) for i in sorted(U)] + [l for l in tsv if l.startswith('W\t')] + ['\t'.join(r) for r in new_w] + [l for l in tsv if l.startswith(('T\t', 'P\t'))]
(OUT / 'unified_balance.tsv').write_text('\n'.join(lines) + '\n', encoding='utf-8', newline='\n')
with open(OUT / 'added_rows.csv', 'w', newline='', encoding='utf-8-sig') as h:
    z = csv.writer(h); z.writerow(['actor', 'rule', 'from', 'weight', 'unit type', 'class group', 'attacker class', 'damage factor'])
    z.writerows([a, r, p, U[a][2], U[a][3], U[a][4], U[a][6], int(U[a][7]) / 1e6] for a, (r, p) in sorted(added.items()))

# ---- what is left, with the reason
fighters = []
for a in sorted(lower):
    if a in U or a.startswith('^'):
        continue
    try:
        w2 = facts(a)[0]
    except Exception:                                            # noqa: BLE001
        continue
    d = sorted(n for n in w2.values() if damaging(n))
    if d:
        fighters.append((a, d[:4]))
report = {'rows': {'units before': start_u, 'units now': len(U), 'added by rule': dict(kind), 'weapon entries before': start_w, 'weapon entries now': len(W)},
          'weapon entries fitted against every unit (no target in the fresh state)': anyone_fit, 'weapon pairs left': left_w, 'weapons credited to the killer': sorted(KILLER.values()),
          'actors with a damaging weapon and no row': fighters}
json.dump(report, open(OUT / 'census.json', 'w', encoding='utf-8'), indent=1)
shutil.rmtree(INV); (H / 'unused.json').unlink(missing_ok=True)
for k, v in report.items():
    print(k, ':', v if isinstance(v, (int, dict)) else f'{len(v)} {json.dumps(v)[:600]}')
