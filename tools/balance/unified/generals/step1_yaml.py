"""Step 1b: the Generals price and health file.   py step1_yaml.py TREE_TODAY TREE OUT.yaml
The values are the formula's prices and health (data/generals_complete.yaml) under a fixed header; then the repair and heal steps that follow the
new health are added, so that repairing or self-healing takes as long as today. TREE_TODAY is the mod before the balance, TREE the same mod with the
price file switched in (build.py puts it there); TREE's price file is written over while the added values are checked."""
import collections, pathlib, re, sys, time

HERE = pathlib.Path(__file__).resolve().parent; T0 = time.time(); sys.dont_write_bytecode = True
NOBAL = pathlib.Path(sys.argv[1]).resolve(); TREE = pathlib.Path(sys.argv[2]).resolve(); NUM = pathlib.Path(sys.argv[3]).resolve()
F = "mods/cameo/ContentPacks/Generals/yaml/unified_balance.yaml"
sys.path[:0] = [str(HERE / "tools"), str(TREE / "tools" / "audit"), str(TREE / "tools" / "balance")]
import engine_rules; engine_rules.patch(); from cameo_model import Model  # noqa: E401,E702
RULES = TREE / F

# the price file: the formula's values under the header, switched in behind every content pack
src = (HERE / "data" / "generals_complete.yaml").read_text(encoding="utf-8-sig").replace("\r", "")
body = "\n".join(l for l in src.split("\n") if not l.startswith("#")).strip("\n")
head = ("# Unified balance for Generals: new prices and health. The damage rows are in cameo|rules/unified_balance.tsv.\n"
        "# Listed by unified_balance_switch.yaml, so it is read only when the unified balance is on, and after the Generals packs.\n"
        "# Some entries write today's value on an actor that copies a changed one; keep them. Generated.\n")
RULES.parent.mkdir(parents=True, exist_ok=True)
RULES.write_text(head + "\n" + body + "\n", encoding="utf-8", newline="\n")
switch = TREE / "mods" / "cameo" / "unified_balance_switch.yaml"
text = switch.read_text(encoding="utf-8-sig").replace("\r", "").rstrip("\n")
if "ContentPacks|Generals/yaml/unified_balance.yaml" not in text:
    switch.write_text(text + "\n\tContentPacks|Generals/yaml/unified_balance.yaml\n", encoding="utf-8", newline="\n")
mod = TREE / "mods" / "cameo" / "mod.yaml"
b = mod.read_bytes(); nl = b"\r\n" if b"\r\n" in b else b"\n"; ls = b.split(nl)
at = [k for k, l in enumerate(ls) if l.strip() == b"Include: unified_balance_switch.yaml"]; assert len(at) == 1, "no switch line"
start = at[0]
while start and ls[start - 1].startswith(b"# Unified balance"):
    start -= 1
del ls[start:at[0] + 1]
while ls and not ls[-1].strip():
    ls.pop()
ls += [b"", b"# Unified balance: the next line is the switch. Without it prices, health and damage are the old ones. It has to stay behind every pack.",
       b"Include: unified_balance_switch.yaml", b""]
mod.write_bytes(nl.join(ls))
NUM_TEXT = BRANCH_TEXT = RULES.read_text(encoding="utf-8")
base = lambda k: k.split("@")[0]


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
    ht, hb = num(t.get('GeneralsHealth/HP')), num(b.get('GeneralsHealth/HP'))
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
    assert RULES.parts[-4:] == ('ContentPacks', 'Generals', 'yaml', 'unified_balance.yaml')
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
for a, k in kind:
    counts[kind[a, k]] += 1
print("written | actors with a new value", len(want), "| values", dict(collections.Counter(kind.values())), "| written back on inheritors", sum(map(len, restored.values())))
