"""Step 3: weapon entries fitted against what the warheads can hurt, and every upgraded or elite state kept at today's advantage over the
unit's starting weapon. Rewrites numbers/unified_balance.tsv (the table of step 2 is kept as layers/before_states.tsv); writes
numbers/state_rows.csv, states.csv (every state of every unit, before and after) and states.json."""
import collections, csv, json, math, pathlib, re, shutil, sys

from where import HERE, IN, WORK, NUMBERS
H = WORK / 'layers'; OUT = NUMBERS
exec((HERE / 'fit_head.py').read_text(encoding='utf-8'))   # the fit's own tools: rs, S, parts, tg, hit, WP
state = ns['state']; X = json.load(open(IN / 'tables.json', encoding='utf-8'))
low_w = {n.lower(): n for n in rs.weapons if not n.startswith('^')}; low_a = {n.lower(): n for n in rs.actors if not n.startswith('^')}
before = H / 'before_states.tsv'
if not before.exists():
    shutil.copy(OUT / 'unified_balance.tsv', before)
tsv = before.read_text(encoding='utf-8').rstrip('\n').split('\n')
U = {p[1]: p for p in (l.split('\t') for l in tsv if l.startswith('U\t'))}
W = {(p[1], p[2]): p for p in (l.split('\t') for l in tsv if l.startswith('W\t'))}
TG = list(tg.items())


def weapon(n):
    return S['weapon'](low_w.get(n, n))


HURT = {}


def hurts(n):
    """targets (indices into TG) the weapon can aim at and one of its main warheads (half the largest or more) can hurt; and the set the old fit used"""
    if n in HURT:
        return HURT[n]
    w = weapon(n); major, old = [], []
    if w:
        top = max((h[0] for h in w['heads']), default=0)
        heads = [h for h in w['heads'] if (h[0] >= .5 * top if top else h[2])]
        for i, ((we, ty, g, ar, tt, mh), k) in enumerate(TG):
            if not (w['valid'] & tt) or w['invalid'] & tt:
                continue
            if not (hit(w, (), tt, mh) > 0 and hit(w, ar, tt, mh) > 0):
                continue
            old.append(i)
            if any(h[6] & tt and not h[7] & tt for h in heads):
                major.append(i)
    HURT[n] = (major, old)
    return HURT[n]


def layer(d, v, row, i):
    we, ty, g = TG[i][0][:3]
    return (X['damage_types'][d][we] * math.exp(sum(math.log(X['deliveries'][v][t]) for t in ty.split(' + ')) / len(ty.split(' + '))) * X['attackers'][row][g]) ** (1 / 3) / 100


def mean(idx, f):
    total = sum(TG[i][1] for i in idx)
    return sum(TG[i][1] * f(i) for i in idx) / total


def dmg(w, i, armor):
    (_we, _ty, _g, ar, tt, mh), _k = TG[i]
    return hit(w, ar if armor else (), tt, mh)


def fit(n, d, v, row, idx):
    w = weapon(n)
    return math.exp(mean(idx, lambda i: math.log(dmg(w, i, True) / dmg(w, i, False)) - math.log(layer(d, v, row, i))))


# ---- A. entries whose fit took in targets the main warheads cannot hurt
NEW = {k: list(p) for k, p in W.items()}; why = {}; repro = [0, 0]
for (n, atk), p in W.items():
    if not weapon(n):
        continue
    major, old = hurts(n)
    if not major or major == old:
        continue
    d, v, row = p[4], p[5], p[6]
    repro[1] += 1; repro[0] += abs(fit(n, d, v, row, old) / (int(p[3]) / 1e6) - 1) < .02
    NEW[n, atk][3] = str(round(fit(n, d, v, row, major) * 1e6)); why[n, atk] = 'fitted again against what its main warheads hurt'


def holds(cond):
    """is an armament on with nothing granted"""
    if not cond:
        return True
    e = re.sub(r'[A-Za-z_][A-Za-z0-9_.\-@]*', '0', cond).replace('&&', ' and ').replace('||', ' or ')
    e = re.sub(r'!(?!=)', ' not ', e)
    try:
        return bool(eval(e, {}, {}))                                                     # noqa: S307  digits and operators only
    except Exception:                                                                    # noqa: BLE001
        return False


# ---- B. the states of every unit: slot = armament name and whether it shoots only at aircraft
def arms(unit):
    out = []
    for c in rs.resolve(low_a[unit]).children:
        if c.key.split('@')[0] != 'Armament' or not c.get('Weapon'):
            continue
        n = str(c.get('Weapon')).strip().lower(); w = weapon(n)
        if not w or not w['heads']:
            continue
        air = bool(w['valid']) and all('Air' in t for t in w['valid'])
        out.append(((str(c.get('Name') or 'primary'), air), n, holds(str(c.get('RequiresCondition') or '')), c.key))
    return out


PAIRS = []                                  # (unit, slot, start weapon, state weapon, armament)
for u in sorted(U):
    if u not in low_a:
        continue
    A = arms(u)
    for slot, n, on, key in A:
        if on:
            continue
        start = [m for s, m, o, _k in A if o and s == slot] or [m for s, m, o, _k in A if o and s[1] == slot[1]]
        if start and n != start[0]:
            PAIRS.append((u, slot, start[0], n, key))
STARTING = {(n, U[u][6]) for u in U if u in low_a for _s, n, on, _k in arms(u) if on}


def common(a, b):
    x = sorted(set(hurts(a)[0]) & set(hurts(b)[0]))
    return x or sorted(set(hurts(a)[1]) & set(hurts(b)[1]))


def advantage(u, start, st_, table):
    """(today, new) strength of the state over the start, against the targets both can hurt; None where one of them has no entry"""
    atk = U[u][6]; a, b = table.get((start, atk)), table.get((st_, atk)); idx = common(start, st_)
    if not (a and b and idx):
        return None
    wa, wb = weapon(start), weapon(st_)
    today = math.exp(mean(idx, lambda i: math.log(dmg(wb, i, True) / dmg(wa, i, True))))
    new = math.exp(mean(idx, lambda i: math.log(dmg(wb, i, False) / dmg(wa, i, False)) + math.log(layer(b[4], b[5], b[6], i) / layer(a[4], a[5], a[6], i)))) * int(b[3]) / int(a[3])
    return today, new


wrong, delivery = set(), {}
want = collections.defaultdict(list)        # entry -> (unit, factor that keeps today's advantage, today's advantage)
named = collections.defaultdict(list)
for u, slot, start, st_, key in PAIRS:
    atk = U[u][6]
    if (start, atk) not in NEW or (st_, atk) not in NEW:
        named['no entry for the start or the state'].append(f'{u}: {start} -> {st_}'); continue
    if (st_, atk) in STARTING:
        named['the state is a starting weapon of another unit of the same class, left as it is'].append(f'{u}: {start} -> {st_} ({atk})'); continue
    idx = common(start, st_)
    if not idx:
        named['start and state hurt no common target'].append(f'{u}: {start} -> {st_}'); continue
    cur = advantage(u, start, st_, {(start, atk): NEW[start, atk], (st_, atk): W[st_, atk]})
    if cur and abs(cur[1] / cur[0] - 1) > .02 or cur and cur[1] < .999 <= cur[0]:
        wrong.add((st_, atk))
    a, b = NEW[start, atk], list(W[st_, atk])
    if low_w.get(st_, st_) not in WP and st_ not in WP and b[4] == a[4]:
        b[5] = a[5]; delivery[st_, atk] = a[5]   # no profile row for this weapon, so its delivery was guessed blind: the starting weapon's
    wa, wb = weapon(start), weapon(st_)
    lf = math.log(int(a[3]) / 1e6) + mean(idx, lambda i: math.log(dmg(wb, i, True) / dmg(wa, i, True)) - math.log(dmg(wb, i, False) / dmg(wa, i, False)) - math.log(layer(b[4], b[5], b[6], i) / layer(a[4], a[5], a[6], i)))
    today = math.exp(mean(idx, lambda i: math.log(dmg(wb, i, True) / dmg(wa, i, True))))
    want[st_, atk].append((u, math.exp(lf), today))

for k, L in want.items():
    if k not in wrong:
        continue                              # within 2% of today's advantage and not below its start: left as it is
    if k in delivery:
        NEW[k][5] = delivery[k]
    f = math.exp(sum(math.log(x) for _u, x, _t in L) / len(L))
    if max(x for _u, x, _t in L) / min(x for _u, x, _t in L) > 1.1:
        named['one entry shared by units that need different values (the middle taken)'].append(f"{k[0]} ({k[1]}): " + ', '.join(f'{u} {x:.2f}' for u, x, _t in L))
    for _u, x, t in L:                       # no state below its start unless it is below today
        if t >= 1 and f * t < x:
            f = x / t
    NEW[k][3] = str(round(f * 1e6)); why[k] = "state kept at today's advantage over the starting weapon"

# ---- the list of states, before and after
rows = []
for u, slot, start, st_, key in PAIRS:
    a, b = advantage(u, start, st_, W), advantage(u, start, st_, NEW)
    if a and b:
        rows.append([u, U[u][6], key, start, st_, round(a[0], 3), round(a[1], 3), round(b[1], 3), 'yes' if abs(a[1] / a[0] - 1) > .1 else '', 'yes' if abs(b[1] / b[0] - 1) > .1 else '',
                     'yes' if b[1] < .999 and b[0] >= .999 else ''])
with open(OUT / 'states.csv', 'w', newline='', encoding='utf-8-sig') as h:
    z = csv.writer(h); z.writerow(['unit', 'attacker class', 'armament', 'starting weapon', 'state weapon', "advantage today", 'advantage before the fix', 'advantage now', 'off by over 10% before', 'off by over 10% now', 'below start now though not today']); z.writerows(rows)

changed = sorted(k for k in NEW if NEW[k] != W[k])
lines = []
for l in tsv:
    p = l.split('\t')
    lines.append('\t'.join(NEW[p[1], p[2]]) if p[0] == 'W' else l)
(OUT / 'unified_balance.tsv').write_text('\n'.join(lines) + '\n', encoding='utf-8', newline='\n')

# ---- the sheets
start_changed = [k for k in changed if k in STARTING]
users = collections.defaultdict(set); elite = collections.defaultdict(set)
for u in U:
    if u in low_a:
        for _s, n, on, _k in arms(u):
            (users if on else elite)[n, U[u][6]].add(u)
sheet = sorted({u for k in start_changed for u in users[k] if abs(int(NEW[k][3]) / int(W[k][3]) - 1) > .02})
with open(OUT / 'state_rows.csv', 'w', newline='', encoding='utf-8-sig') as h:
    z = csv.writer(h); z.writerow(['weapon', 'attacker class', 'factor before', 'factor now', 'delivery before', 'delivery now', 'starting weapon of', 'why'])
    z.writerows([k[0], k[1], int(W[k][3]) / 1e6, int(NEW[k][3]) / 1e6, W[k][5], NEW[k][5], ' '.join(sorted(users[k])), why.get(k, '')] for k in changed)
rep = {'states compared': len(rows), 'off by over 10% before': sum(r[8] == 'yes' for r in rows), 'off by over 10% now': sum(r[9] == 'yes' for r in rows),
       'below start though not today, before': sum(r[6] < .999 and r[5] >= .999 for r in rows), 'below start though not today, now': sum(r[10] == 'yes' for r in rows),
       'entries changed': len(changed), 'of them starting weapons': len(start_changed), 'the old fit reproduced within 2% on refitted entries': f'{repro[0]} of {repro[1]}',
       'units whose sheet figures were worked out with a changed starting entry (over 2%)': sheet, 'named': dict(named)}
json.dump(rep, open(OUT / 'states.json', 'w', encoding='utf-8'), indent=1)
for k, v in rep.items():
    if k == 'named':
        for a, b in v.items():
            print(' -', a, len(b), b[:4])
    else:
        print(k, ':', (len(v), v[:25]) if isinstance(v, list) else v)
print('starting entries changed:', [(k, int(W[k][3]) / 1e6, int(NEW[k][3]) / 1e6, sorted(users[k])) for k in start_changed])
print('below start now:', [r[:8] for r in rows if r[10] == 'yes'])
for n in ('ra2virusgun', 'ra2virusgun2', 'ra2virusgun3', 'ra2virusgun_elite'):
    print(n, int(W[n, 'Sniper'][3]) / 1e6, '->', int(NEW[n, 'Sniper'][3]) / 1e6, NEW[n, 'Sniper'][5], [r[5:8] for r in rows if r[4] == n][:1])
