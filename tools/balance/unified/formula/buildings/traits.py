"""What every loaded building (and every unit that harvests or gives power) does, read from the resolved rules."""
import csv,json,pathlib,sys,re
sys.dont_write_bytecode=True; sys.stdout.reconfigure(encoding='utf-8')
H=pathlib.Path(__file__).resolve().parent; B_=H.parents[2]; R=pathlib.Path(__import__('os').environ['TREE'])
sys.path[:0]=[str(H),str(R/'tools/audit'),str(R/'tools/balance')]
import engine_rules; engine_rules.patch()
from cameo_model import Model
m=Model(R); rs=m.rs; low={n.lower():n for n in rs.actors}; base=lambda k:k.split('@')[0]
rd=lambda f:list(csv.DictReader(open(f,encoding='utf-8-sig')))
B=rd(H/'prod/buildings.csv'); U=rd(H/'prod/units.csv'); P=rd(H/'prod/production.csv')
names=lambda s:{t.strip() for t in str(s or '').split(',') if t.strip()}
ids=[(b['id'],'building') for b in B]+[(p,'building') for p in dict.fromkeys(r['producer'] for r in P) if p not in {b['id'] for b in B}]+[(u['id'],'unit') for u in U]
ok=lambda c: not c or c.strip()=='owned' or c.strip().startswith('!')
out={}
for i,what in ids:
    a=low.get(i.lower())
    if not a: continue
    r=rs.resolve(a); d=dict(what=what,power=0,cash=0,refinery=False,radar=False,harvester=False,build=False,free=[],armed=False,value=None,other=[])
    for c in r.children:
        k=base(c.key); cond=c.get('RequiresCondition') or ''
        if k=='Valued': d['value']=c.get('Cost')
        if k in ('FreeActor','FreeActorWithDelivery') and 'DEBUG' not in str(c.get('Actor')).upper(): d['free'].append(c.get('Actor'))
        if not ok(cond): continue
        if k in ('Power',): d['power']+=float(c.get('Amount') or 0)
        elif k=='CashTrickler': d['cash']+=float(c.get('Amount') or 15)*1500/float(c.get('Interval') or 50)
        elif k in ('Refinery','GeneralsRefinery'): d['refinery']=True
        elif k in ('ProvidesRadar',): d['radar']=True
        elif k=='Harvester': d['harvester']=True
        elif k=='_': pass
        elif k=='SlaveMinerSpawnerMaster' and 'upg' not in (c.get('PauseOnCondition') or ''): d['free']+= [x.strip() for x in (c.get('Actors') or '').split(',') if x.strip()]
        elif k.endswith('Production') and c.get('Produces'):
            if any(x.endswith('Building') for x in names(c.get('Produces'))): d['build']=True
        elif k=='Armament': d['armed']=True
    if what=='unit' and not (d['harvester'] or d['power']>0 or d['cash']): continue
    out[i]=d
json.dump(out,open(H/'traits.json','w'),indent=0)
import collections as C
bl={k:v for k,v in out.items() if v['what']=='building'}
print(len(bl),'buildings; power>0',sum(v['power']>0 for v in bl.values()),'cash',sum(v['cash']>0 for v in bl.values()),'refinery',sum(v['refinery'] for v in bl.values()),'base',sum(v['build'] for v in bl.values()),'radar',sum(v['radar'] for v in bl.values()))
print('units:',[(k,v['harvester'],v['power'],v['cash']) for k,v in out.items() if v['what']=='unit' and (v['power']>0 or v['cash'])][:20])
prod={r['producer'] for r in P}
for p in sorted(prod):
    v=out.get(p)
    if v and (v['build'] or v['refinery'] or v['power']>0 or v['cash'] or v['radar']): print(p,'base' if v['build'] else '','refinery' if v['refinery'] else '',f"power {v['power']:g}" if v['power']>0 else '',f"cash {v['cash']:g}" if v['cash'] else '','radar' if v['radar'] else '',v['value'])
