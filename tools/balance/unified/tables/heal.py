"""Step 6: repair and self-heal follow health for every actor whose health the balance file changes, in the repository's own rounding
(audit_stat_formulas.py F1, F2, F4): repair = round(HP/20), self-heal = round(HP/2500), infantry round(HP/1000), upgrade shield regen =
2 x self-heal where they hold exactly today; otherwise the step is scaled by new health / old health. Upgrade and rank heals with a fixed
step that are the unit's own are scaled too; percentage heals stay; F7 (defence power) stays. Reads trees/repo (balance on) and trees/base
(balance off), rewrites numbers/unified_balance.yaml, and checks on a copy that only repair, heal and shield-regen fields move."""
import collections, pathlib, re, shutil, sys, time
from where import HERE, WORK, TREES, NUMBERS
T0 = time.time(); H = WORK / 'heal'; H.mkdir(parents=True, exist_ok=True); NOBAL = TREES / 'base'; BEFORE = TREES / 'repo'; TREE = H / 'healtree'
NUM = NUMBERS / 'unified_balance.yaml'; sys.dont_write_bytecode = True
sys.path[:0] = [str(HERE), str(BEFORE / 'tools' / 'audit'), str(BEFORE / 'tools' / 'balance')]
import engine_rules; engine_rules.patch(); from cameo_model import Model  # noqa: E401,E702
keep = H / 'unified_balance.before_heal.yaml'
if not keep.exists():
    shutil.copy(NUM, keep)
if TREE.exists():
    shutil.rmtree(TREE)
shutil.copytree(BEFORE, TREE, ignore=lambda d, n: {x for x in n if x == '__pycache__'})
RULES = TREE / 'mods' / 'cameo' / 'rules' / 'unified_balance.yaml'
NUM_TEXT, BRANCH_TEXT = keep.read_text(encoding='utf-8'), (BEFORE / 'mods/cameo/rules/unified_balance.yaml').read_text(encoding='utf-8')
base = lambda k: k.split('@')[0]


def resolved(root):
    m = Model(root); rs = m.rs; out = {}
    for n in rs.actors:
        if n.startswith('^'):
            continue
        r = rs.resolve(n)
        if r is None:
            continue
        flat = {}

        def walk(node, path):
            for c in node.children:
                flat[path + c.key] = c.value
                walk(c, path + c.key + '/')
        walk(r, ''); out[n] = flat
    return m, out


def num(v):
    return int(v) if v is not None and re.fullmatch(r'-?\d+', str(v).strip()) else None


_m_t, TODAY = resolved(NOBAL)
m_b, BAL = resolved(TREE)
rs = m_b.rs
want = collections.defaultdict(dict); kind = {}; counts = collections.Counter(); notes = collections.defaultdict(list)


def put(actor, path, value, what):
    if str(value) != str(BAL[actor].get(path)):
        want[actor][path] = str(value); kind[actor, path] = what


def scaled(old, ht, hb):
    v = round(old * hb / ht)
    return max(1, v) if old >= 1 else v


for n, t in TODAY.items():
    b = BAL.get(n)
    if not b:
        continue
    ht, hb = num(t.get('Health/HP')), num(b.get('Health/HP'))
    if not ht or not hb or ht == hb:
        continue
    counts['actors whose health changes'] += 1
    try:
        ut = m_b.unit_type(n.lower())
    except Exception:                                   # noqa: BLE001
        ut = None
    div_heal = 1000 if ut == 'inf' else 2500
    heal_today = heal_new = None
    heals = [k for k in t if base(k.split('/')[0]) == 'ChangesHealth' and k.endswith('/Step') and k.count('/') == 1]
    main = 'ChangesHealth@SelfHealing/Step' if 'ChangesHealth@SelfHealing/Step' in heals else ('ChangesHealth/Step' if 'ChangesHealth/Step' in heals else None)
    local = rs.actor(n)
    for k in heals:
        old = num(t.get(k))
        if old is None or old <= 0:
            continue
        trait = k.split('/')[0]
        if t.get(trait + '/PercentageStep') not in (None, '', '0'):
            continue
        if k == main:
            exact = old == round(ht / div_heal)
            new = max(1, round(hb / div_heal)) if exact else scaled(old, ht, hb)
            heal_today, heal_new = old, new
            put(n, k, new, 'self-heal')
        else:
            own = local is not None and local.child(trait) is not None and local.child(trait).child('Step') is not None
            if own:
                put(n, k, scaled(old, ht, hb), 'own upgrade or rank heal')
            else:
                counts['fixed heals from shared templates, left'] += 1
    for k in [k for k in t if k.endswith('/HpPerStep') and k.count('/') == 1]:
        old = num(t.get(k))
        if old is None or old <= 0:
            continue
        exact = old == round(ht / 20)
        put(n, k, max(1, round(hb / 20)) if exact else scaled(old, ht, hb), 'repair')
    for k in [k for k in t if base(k.split('/')[0]) == 'Shielded' and k.endswith('/RegenAmount')]:
        trait = k.split('/')[0]
        cond = t.get(trait + '/RequiresCondition') or ''
        if not any(x.startswith('up') or 'upgrade' in x for x in re.findall(r'[\w.]+', cond)):
            continue
        old = num(t.get(k))
        if old is not None and heal_today is not None and old == 2 * heal_today:
            put(n, k, 2 * heal_new, 'upgrade shield regen')


def blocks(text):
    head, out, cur = [], {}, None
    for line in text.split('\n'):
        if line and not line.startswith(('\t', '#')):
            cur = line.rstrip().rstrip(':'); out[cur] = [line]
        elif cur is None:
            head.append(line)
        elif line.strip():
            out[cur].append(line)
    return head, out


def merged(text, changes):
    head, out = blocks(text)
    low = {k.lower(): k for k in out}
    for actor, fields in sorted(changes.items()):
        key = low.get(actor.lower())
        if key is None:
            key = actor; out[key] = [actor + ':']; low[actor.lower()] = key
        block = out[key]
        for path, value in sorted(fields.items()):
            trait, field = path.split('/', 1)
            if '\t' + trait + ':' not in block:
                block += ['\t' + trait + ':', '\t\t' + field + ': ' + value]
                continue
            i = block.index('\t' + trait + ':') + 1
            while i < len(block) and block[i].startswith('\t\t') and not block[i].strip().startswith(field + ':'):
                i += 1
            if i < len(block) and block[i].startswith('\t\t') and block[i].strip().startswith(field + ':'):
                block[i] = '\t\t' + field + ': ' + value
            else:
                block.insert(i, '\t\t' + field + ': ' + value)
    return '\n'.join(head + [l for b in out.values() for l in b]) + '\n'


restored = {}
for turn in range(4):
    allc = {a: dict(v) for a, v in want.items()}
    for a, v in restored.items():
        allc.setdefault(a, {}).update(v)
    RULES.write_text(merged(BRANCH_TEXT, allc), encoding='utf-8', newline='\n')
    _m, AFTER = resolved(TREE)
    unwanted, missed = {}, []
    for actor in set(AFTER) | set(BAL):
        a_, b_ = AFTER.get(actor, {}), BAL.get(actor, {})
        for key in set(a_) | set(b_):
            if a_.get(key) != b_.get(key) and key not in want.get(actor, {}):
                unwanted.setdefault(actor, {})[key] = b_.get(key)
        for key, value in want.get(actor, {}).items():
            if a_.get(key) != value:
                missed.append((actor, key, value, a_.get(key)))
    print(f'turn {turn}: {sum(map(len, want.values()))} values on {len(want)} actors, {len(missed)} not arriving, {sum(map(len, unwanted.values()))} unintended | {round(time.time() - T0)} s', flush=True)
    if not unwanted:
        break
    for actor, v in unwanted.items():
        for key, value in v.items():
            if value is not None and key.count('/') == 1:
                restored.setdefault(actor, {})[key] = value
            else:
                notes['cannot write back'].append((actor, key, value))
if missed:
    print('NOT ARRIVING', missed[:10])
NUM.write_text(merged(NUM_TEXT, allc), encoding='utf-8', newline='\n')
for (a, k), w in kind.items():
    counts[w] += 1
print('written', NUM, '| actors with a new value', len(want), '| values', dict(collections.Counter(kind.values())), '| written back on inheritors', sum(map(len, restored.values())))
print(dict(counts), dict(notes))
print('price lines before/after', NUM_TEXT.count('Cost:'), NUM.read_text(encoding='utf-8').count('Cost:'), '| health', NUM_TEXT.count('HP:'), NUM.read_text(encoding='utf-8').count('HP:'))
