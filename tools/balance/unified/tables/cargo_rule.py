"""Step 4: the maintainer's rule that a carrier sold with its passengers inside costs what the passengers cost. Every carrier that keeps the
rule today keeps it with the new prices. Reads trees/base and trees/repo; writes into numbers/unified_balance.yaml."""
import pathlib, re, subprocess, sys, json
from where import TREES, NUMBERS
def loads(which):
    code = """import sys,json,pathlib
R=pathlib.Path('.').resolve();sys.path[:0]=[str(R/'tools/audit'),str(R/'tools/balance')]
from cameo_model import Model
import cargo_pricing
rs=Model(R).rs;out={}
for n in rs.actors:
    if n.startswith('^'): continue
    try: a=rs.resolve(n)
    except Exception: continue
    if a is None or a.child('Cargo') is None or a.child('Valued') is None: continue
    try: l=cargo_pricing.authored_load(rs,n)
    except Exception as e: continue
    if not l or l.get('issues') or not l.get('passenger_sum'): continue
    out[n]=[l['passenger_sum'],int(a.child('Valued').get('Cost'))]
print('JSON'+json.dumps(out))"""
    r = subprocess.run([sys.executable, "-B", "-c", code], cwd=TREES / which, capture_output=True, text=True, encoding="utf-8", timeout=200, creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0)); assert "JSON" in r.stdout, r.stderr[-600:]
    return json.loads(r.stdout.split("JSON")[1])
a, b = loads("base"), loads("repo"); keep = [n for n in a if a[n][0] == a[n][1]]; print("carriers with a load", len(a), "keep the rule today", len(keep)); p = NUMBERS / "unified_balance.yaml"; y = p.read_text(encoding="utf-8"); done = []
for n in keep:
    want, now = b[n]
    if want == now: continue
    m = re.search(rf"(?m)^{re.escape(n)}:\n((?:\t.*\n)+)", y)
    if m:
        blk = m[1]; blk = re.sub(r"(\tValued:\n\t\tCost: )\d+", rf"\g<1>{want}", blk) if "Valued:" in blk else f"\tValued:\n\t\tCost: {want}\n" + blk; y = y[:m.start(1)] + blk + y[m.end(1):]
    else: y = y.rstrip("\n") + f"\n{n}:\n\tValued:\n\t\tCost: {want}\n"
    done.append((n, a[n][1], now, want))
p.write_text(y, encoding="utf-8", newline="\n"); print("today, before, now:", done); print("carriers off the rule already today:", [(n, *a[n]) for n in a if n not in keep][:12])
