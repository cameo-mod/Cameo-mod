"""fair prices for production, refineries, harvesters, money buildings and power. One number per kind for every side. Writes building_prices.csv and the before/after inventories."""
import csv,json,pathlib,statistics as st,sys,collections as C,shutil,re
H=pathlib.Path(__file__).resolve().parent; O50=H; H=H.parent/'buildings'; B_=H.parents[2]; I=B_/'Inventory'
rd=lambda f:list(csv.DictReader(open(f,encoding='utf-8-sig'))); num=lambda x:float(x or 0)
def wr(f,rows):
    with open(f,'w',newline='',encoding='utf-8-sig') as h: z=csv.DictWriter(h,list(rows[0]));z.writeheader();z.writerows(rows)
T=json.load(open(H/'traits.json')); B={b['id']:b for b in rd(H/'prod/buildings.csv')}; U={u['id']:u for u in rd(H/'prod/units.csv')}; P=rd(H/'prod/production.csv')
loaded={r['side'] for r in rd(H/'prod/sides.csv')}
# the harvester trip formula, the same as in economy.py
src=(H/'economy.py').read_text(encoding='utf-8')
g={'__file__':str(H/'economy.py')}; R=pathlib.Path(__import__('os').environ['TREE'])
sys.path[:0]=[str(H),str(R/'tools/audit')]; import engine_rules; engine_rules.patch(); from cameo_model import Model
m=Model(R); rs=m.rs; low={n.lower():n for n in rs.actors}; base=lambda k:k.split('@')[0]
world=rs.resolve(low['world']); terrain={c.get('Name'):{t.key:float(t.value) for t in (c.child('TerrainSpeeds').children if c.child('TerrainSpeeds') else [])} for c in world.children if 'Locomotor' in base(c.key)}
player=rs.resolve(low['player']); VALUE={c.key:float(c.value) for c in next(x for x in player.children if x.key=='PlayerResources').child('ResourceValues').children}
exec(src[src.index('f = lambda n, k, d:'):src.index('rows = []')])
price_of=lambda i: num(B[i]['cost']) if i in B else num(T.get(i,{}).get('value'))
def income_of(i):
    t=T[i]; v=[harvester(a,12) for a in t['free'] if a.lower() in low]; return sum(x['minute'] for x in v if x)
kind=lambda q: 'ship' if 'Naval' in q else 'aircraft' if 'Aircraft' in q else 'vehicle' if 'Vehicle' in q else 'infantry'
lanes=C.defaultdict(lambda:C.Counter()); pside={}; pname={}
for r in P:
    if r['side'] in loaded: lanes[r['producer']][kind(r['queue'])]+=num(r['credits a second, all lanes']); pside[r['producer']]=r['side']; pname[r['producer']]=r['name'] or r['producer']
mine=lambda i: (B[i]['costed for'] if i in B else pside.get(i,''))
def funcs(i):
    t=T.get(i,{}); return [k for k,on in (('base',t.get('build')),('resource intake',t.get('refinery')),('money',t.get('cash',0)>0),('power',t.get('power',0)>0),('radar',t.get('radar'))) if on]
# ---- the one number per kind
perside=C.defaultdict(lambda:C.defaultdict(list))
for i,k in lanes.items():
    if funcs(i) or len(k)>1 or price_of(i)<=0: continue   # the middle is taken from buildings that only produce one kind
    (kk,rate),=k.items(); perside[kk][mine(i)].append(rate/price_of(i)*1000)
MID={k:st.median(st.median(v) for v in s.values()) for k,s in perside.items()}
inc=[r for r in rd(I/'income.csv') if r['side'] in loaded]
MID_REF=st.median(num(r['minutes for the refinery to pay for itself']) for r in inc if num(r['minutes for the refinery to pay for itself']))
MID_HARV=st.median(num(r['minutes to pay for itself']) for r in inc if num(r['minutes to pay for itself']))
pw=[r for r in rd(I/'power.csv') if r['side'] in loaded]; MID_POW=st.median(num(r['power per 1,000 credits']) for r in pw if num(r['power per 1,000 credits']))
cashside=C.defaultdict(list)
for i,t in T.items():
    if t['what']=='building' and i in B and B[i]['costed for'] in loaded and funcs(i) and set(funcs(i))<={'money','radar'} and t['cash']>0 and i not in lanes and price_of(i)>0: cashside[B[i]['costed for']].append(price_of(i)/t['cash'])
MID_CASH=st.median(st.median(v) for v in cashside.values())
# ---- "what it does besides": the cheapest thing that does only that
mcv=min((num(u['cost']),i) for i,u in U.items() if u['costed for'] in loaded and ('mobileconstructionvehicle' in i.lower() or i.lower().endswith('mcv')) and num(u['cost'])>0)
def only(fn):
    v=[(price_of(i),i) for i,t in T.items() if t['what']=='building' and i in B and B[i]['costed for'] in loaded and funcs(i)==[fn] and not t['free'] and not t['armed'] and i not in lanes and price_of(i)>0]
    return min(v) if v else None
BASE=mcv; INTAKE=only('resource intake'); RADAR=only('radar')
print('middles: production per 1,000 a second',{k:round(v,1) for k,v in MID.items()},'| refinery minutes',round(MID_REF,3),'harvester',round(MID_HARV,3),'money',round(MID_CASH,3),'| power per 1,000',MID_POW)
print('yardsticks: base',BASE,'| intake only',INTAKE,'| radar only',RADAR,flush=True)
def extras(i,skip=()):
    t=T.get(i,{}); total=0; txt=[]
    for fn in funcs(i):
        if fn in skip: continue
        if fn=='base': v=BASE[0]; txt.append(f'also a base (+{v:,.0f}, price of the cheapest MCV)')
        elif fn=='resource intake': v=INTAKE[0] if INTAKE else 0; txt.append(f'takes in resources (+{v:,.0f}, cheapest building that only does that)' if INTAKE else 'takes in resources (no building does only that: not priced)')
        elif fn=='money': v=t['cash']*MID_CASH; txt.append(f'pays {t["cash"]:,.0f} a minute (+{v:,.0f})')
        elif fn=='power': v=t['power']/MID_POW*1000; txt.append(f'gives {t["power"]:g} power (+{v:,.0f})')
        elif fn=='radar': v=RADAR[0] if RADAR else 0; txt.append(f'radar (+{v:,.0f}, cheapest building that only does that)')
        total+=v
    if t.get('armed'): txt.append('armed (defence value not priced here)')
    if t.get('power',0)<0: txt.append(f'uses {-t["power"]:g} power (not priced)')
    return total,txt
rows=[]
# the game multiplies some tags by an always-on ProductionCostMultiplier (order_prices.py): the player pays tag x multiplier
MULT={r['id']:float(r['one order costs'])/float(r['tag']) for r in rd(B_/'Inventory'/'upstream_only'/'order_prices.csv') if r['kind']=='buildings'}
OLD_TAGS=__import__('os').environ.get('OLD_TAGS')=='1'  # as delivered: the bare tag
if OLD_TAGS: MULT={}
def row(i,name,side,kinds,today,fair,txt,reason=''):
    m=MULT.get(i,1.0); paid=today*m; new=''; off=''; tag=''
    if fair is not None and today>0:
        n=min(max(fair,paid/1.5),paid*1.5); tag=int(round(n/m/10.0)*10); new=int(round(tag*m)); off=round(fair/new,2) if abs(fair/new-1)>0.02 else ''
    elif reason: tag=int(today); new=int(round(paid)); txt=[reason]+txt
    rows.append({'id':i,'name':name,'side':side,'kind':kinds,'price today':int(round(paid)),'fair price':'' if fair is None else round(fair),'new price':new,'new tag':tag,'multiplier':f'{m:g}','still off by':off,'what else it does':'; '.join(txt)})
done=set()
for i,k in sorted(lanes.items()):
    fair=sum(rate/MID[kk]*1000 for kk,rate in k.items()); ex,txt=extras(i); free=income_of(i) if i in T and T[i]['free'] else 0
    if free: fair_h=free*MID_REF; ex+=fair_h; txt.append(f'comes with harvesters earning {free:,.0f} a minute (+{fair_h:,.0f})')
    row(i,B[i]['name'] if i in B else pname[i],mine(i),'production: '+' + '.join(sorted(k)),price_of(i) or num(next(r['producer cost'] for r in P if r['producer']==i)),fair+ex,txt); done.add(i)
for i,t in sorted(T.items()):
    if i in done or t['what']!='building' or i not in B or B[i]['costed for'] not in loaded: continue
    today=price_of(i); nm=B[i]['name']; sd=B[i]['costed for']
    if t['refinery']:
        c=income_of(i)
        if c: ex,txt=extras(i,skip=('resource intake',)); row(i,nm,sd,'refinery',today,c*MID_REF+ex,[f'harvesters that come with it earn {c:,.0f} a minute']+txt)
        else: ex,txt=extras(i,skip=('resource intake',)); row(i,nm,sd,'resource drop-off',today,None,txt,'comes with no harvester, so no time to pay for itself: kept')
    elif t['cash']>0: ex,txt=extras(i,skip=('money',)); row(i,nm,sd,'money',today,t['cash']*MID_CASH+ex,[f'pays {t["cash"]:,.0f} a minute']+txt)
    elif t['power']>0:
        ex,txt=extras(i,skip=('power',)); row(i,nm,sd,'power',today,t['power']/MID_POW*1000+ex,[f'gives {t["power"]:g} power']+txt)
    elif t['build']: ex,txt=extras(i,skip=('base',)); row(i,nm,sd,'construction',today,None,txt,'builds buildings only; priced with the MCV yardstick: kept')
    else: continue
    done.add(i)
for i,u in sorted(U.items()):
    if u['costed for'] not in loaded: continue
    today=num(u['cost']); t=T.get(i,{})
    if ('mobileconstructionvehicle' in i.lower() or i.lower().endswith('mcv')): row(i,u['name'],u['costed for'],'construction (MCV)',today,None,[],'the yardstick for the base function: kept (the cheapest one prices that function)')
    elif t.get('harvester'):
        h=harvester(i,12); row(i,u['name'],u['costed for'],'harvester',today,h['minute']*MID_HARV if h and h['minute'] else None,[f'earns {h["minute"]:,.0f} a minute, {h["hp"]:,.0f} health'] if h else [],'' if h and h['minute'] else 'no income worked out')
    elif t.get('free') and t.get('refinery') is not None and i=='yuri_slaveminer':
        v=[harvester(a,12) for a in t['free'] if a.lower() in low]; c=sum(x['minute'] for x in v if x)
        row(i,u['name'],u['costed for'],'refinery (slave miner)',today,c*MID_REF if c else None,[f'its slaves earn {c:,.0f} a minute'],'' if c else 'slaves not read')
    elif t.get('cash',0)>0 and 'impulseitems' in i: row(i,u['name'],u['costed for'],'one-time cash',today,None,[],'pays once and disappears: not an income building')
    elif t.get('power',0)>0: row(i,u['name'],u['costed for'],'power and supply',today,t['power']/MID_POW*1000,[f'gives {t["power"]:g} power']+(['also does other things (not priced here)'] if i=='zerg_broodweaver' else []))
# two producers with no armed unit are in the delivered file but not made by price.py: kept as they are there, with the multiplier; delivered order
_was=rd(H.parent/'building_prices.csv'); _at={r['id']:n for n,r in enumerate(_was)}
for r in _was:
    if r['id'] not in {x['id'] for x in rows}:
        m=MULT.get(r['id'],1.0); t=int(float(r['price today']))
        rows.append({**{k:r[k] for k in ('id','name','side','kind','fair price','still off by','what else it does')},'price today':int(round(t*m)),'new price':int(round(float(r['new price'])*m)) if r['new price'] else '','new tag':r['new price'],'multiplier':f'{m:g}'})
rows.sort(key=lambda r:_at.get(r['id'],len(_at)))
wr(O50/'building_prices.csv',rows)
new={r['id']:float(r['new price']) for r in rows if r['new price']!=''}
print(len(rows),'rows',C.Counter(r['kind'].split(':')[0] for r in rows),'| with a fair price',sum(r['fair price']!='' for r in rows),'| clamped',sum(r['still off by']!='' for r in rows))
t=sorted(float(r['fair price'])/r['price today'] for r in rows if r['fair price']!='' and r['price today']>0); n=len(t); print('fair over today q10/50/90',[round(t[int(n*q)],2) for q in (.1,.5,.9)])
# ---- inventories for the two minute models, loaded sides only
sides_all=rd(I/'sides.csv'); prod=rd(I/'production.csv'); income=rd(I/'income.csv'); power=rd(I/'power.csv'); blds=rd(I/'buildings.csv'); units=rd(I/'units.csv'); econ=rd(I/'economy.csv'); strength=rd(I/'strength.csv')
tagb={b['id']:num(b['cost']) for b in blds}
oldb={i:v*MULT.get(i,1.0) for i,v in tagb.items()}
def extra(needed): return sum(oldb[x]-tagb[x] for x in (s.strip() for s in (needed or '').split(',')) if x in tagb)
_need={b['id']:b['buildings needed first'] for b in blds}
for r in prod:
    i=r['producer']; c=num(r['producer cost']); first=num(r['cost to have the first one'])+extra(_need.get(i))+c*(MULT.get(i,1.0)-1); r['producer cost']=c*MULT.get(i,1.0); r['cost to have the first one']=first
_byname={(x['side'],x['name']):x['id'] for x in rows}
for r in income:
    for col,who in (('refinery cost','refinery'),('its cost','extra harvester')):
        j=_byname.get((r['side'],r.get(who)))
        if j in MULT and r.get(col): r[col]=num(r[col])*MULT[j]
for r in power:
    j=_byname.get((r['side'],r['first power source']))
    if j in MULT: r['its cost']=num(r['its cost'])*MULT[j]
for r in blds: r['cost of those buildings']=int(num(r['cost of those buildings'])+extra(r['buildings needed first'])); r['cost']=int(round(oldb[r['id']]))
for r in units: r['cost of those buildings']=int(num(r['cost of those buildings'])+extra(r['buildings needed first']))
def delta(needed): return sum(new[x]-oldb[x] for x in (s.strip() for s in (needed or '').split(',')) if x in new and x in oldb)
def emit(d,use_new,harvest):
    d=O50/d.name
    d.mkdir(exist_ok=True); n=new if use_new else {}
    needed={b['id']:b['buildings needed first'] for b in blds}
    wr(d/'sides.csv',[r for r in sides_all if r['side'] in loaded])
    p=[]
    for r in prod:
        if r['side'] not in loaded: continue
        r=dict(r); i=r['producer']; old=num(r['producer cost'])
        if use_new: first=num(r['cost to have the first one'])-old+delta(needed.get(i)); pr=n.get(i,old); r['producer cost']=pr; r['cost to have the first one']=first+pr
        p.append(r)
    wr(d/'production.csv',p)
    byname={(x['side'],x['name']):x['id'] for x in rows}
    inc_=[]
    for r in income:
        if r['side'] not in loaded: continue
        r=dict(r); i=byname.get((r['side'],r['refinery'])); 
        if i in n: r['refinery cost']=n[i]
        j=byname.get((r['side'],r.get('extra harvester')))
        if harvest and j in n: r['its cost']=n[j]; r['minutes to pay for itself']=''
        inc_.append(r)
    wr(d/'income.csv',inc_)
    pw_=[]
    for r in power:
        if r['side'] not in loaded: continue
        r=dict(r); i=byname.get((r['side'],r['first power source']))
        if i in n: r['its cost']=n[i]
        pw_.append(r)
    wr(d/'power.csv',pw_)
    def upd(table,costcol):
        out=[]
        for r in table:
            r=dict(r)
            if use_new:
                if costcol and r['id'] in n: r['cost']=int(n[r['id']])
                r['cost of those buildings']=int(num(r['cost of those buildings'])+delta(r['buildings needed first']))
            out.append(r)
        return out
    wr(d/'buildings.csv',upd(blds,True)); wr(d/'units.csv',upd(units,False)); wr(d/'economy.csv',econ); wr(d/'strength.csv',strength)
    return sum(1 for a,b in zip(p,[r for r in prod if r['side'] in loaded]) if num(a['producer cost'])!=num(b['producer cost']))
emit(H/'inv_before',False,False); print('producer prices changed',emit(H/'inv_after',True,False),emit(H/'inv_after_harvest',True,True))
