"""One sortie per armed aircraft, stepped tick by tick from the resolved rules (engine: AmmoPool, ReloadAmmoPool, Rearmable, FlyAttack)."""
import pathlib,sys,re,csv,math,collections as C
sys.dont_write_bytecode=True; sys.stdout.reconfigure(encoding='utf-8')
H=pathlib.Path(__file__).parent; B=H.parents[1]; R=pathlib.Path(__import__('os').environ['TREE'])
sys.path[:0]=[str(H/'groups'),str(R/'tools/audit'),str(R/'tools/balance')]
import engine_rules; engine_rules.patch()
from cameo_model import Model
rs=Model(R).rs; low={k.lower():k for k in rs.actors}
rd=lambda n:list(csv.DictReader(open(B/'Inventory/upstream_only'/n,encoding='utf-8-sig')))
T={r['id']:r for r in rd('three_words.csv')}; units=rd('units.csv')
base=lambda k:k.split('@')[0]
AWAY=30   # cells to the pad, each way: a chosen figure, not from the rules
def num(s,d=0.0):
    try: return float(s)
    except (TypeError,ValueError): return d
def ev(expr,vals):
    """Condition expression; unknown names are 0."""
    if not expr: return True
    s=re.sub(r'[A-Za-z_][\w\-.]*',lambda m:str(vals.get(m.group(0),0)),expr).replace('&&',' and ').replace('||',' or ')
    s=re.sub(r'!(?!=)',' not ',s)
    return bool(eval(s.strip(),{'__builtins__':{}}))
FLAT={'AreaDamage','SpreadDamage','TargetDamage','GeneralsAreaDamage'}
def wfacts(n):
    w=rs.resolve_weapon(n)
    heads=[c for c in w.children if base(c.key)=='Warhead']
    dmg=sum(max(num(c.get('Damage')),0) for c in heads if str(c.value) in FLAT)
    pct=any('Percentage' in str(c.value) and num(c.get('Damage'))>0 for c in heads)
    burst=int(num(w.get('Burst'),1)) or 1
    dl=[num(x) for x in str(w.get('BurstDelays') or w.get('BurstDelay') or '5').split(',')]
    valid={x.strip() for x in (w.get('ValidTargets') or 'Ground, Water').split(',')}
    return dict(dmg=dmg,pct=pct,burst=burst,delays=dl,reload=max(num(w.get('ReloadDelay'),1),1),valid=valid)
def simulate(arms,pool,rel,rearmable,limit=25*120):
    ammo=pool['ammo'] if pool else None; name=pool['cond'] if pool else None
    st=[dict(a,wait=0,left=a['f']['burst']) for a in arms]; shots=0; dmg=0.0; rt=rel['delay'] if rel else 0; t=0; last=0
    while t<limit:
        vals={name:ammo} if name else {}
        if rel and ammo<pool['ammo']:
            rt-=1
            if rt<=0: ammo=min(pool['ammo'],ammo+rel['count']); rt=rel['delay']
            vals={name:ammo} if name else {}
        paused=[not ev(a['pause'],vals) if False else bool(a['pause']) and ev(a['pause'],vals) for a in st]
        if rearmable and pool and all(paused) and shots: return shots,dmg,last,ammo,True
        for a,p in zip(st,paused):
            if a['wait']>0: a['wait']-=1; continue
            if p or (a['uses'] and ammo<=0): continue
            shots+=1; dmg+=a['f']['dmg']; last=t+1
            if a['uses']:
                ammo=max(ammo-a['usage'],0)
                if rel and rel['reset']: rt=rel['delay']
            a['left']-=1
            if a['left']>0: i=a['f']['burst']-a['left']-1; a['wait']=max(int(a['f']['delays'][i%len(a['f']['delays'])])-1,0)
            else: a['left']=a['f']['burst']; a['wait']=int(a['f']['reload'])-1
        t+=1
    return shots,dmg,limit,ammo,False
air=[u for u in units if u['group']=='aircraft' or 'Aircraft' in T.get(u['id'],{}).get('unit type','')]
out=[]
for u in air:
    r=rs.resolve(low[u['id'].lower()]); first=lambda t:next((c for c in r.children if base(c.key)==t and ev(c.get('RequiresCondition'),{})),None)
    fly=first('Aircraft') or first('Mobile'); speed=num(fly.get('Speed')) if fly else 0
    fp=1.0
    for c in r.children:
        if base(c.key)=='FirepowerMultiplier' and ev(c.get('RequiresCondition'),{}): fp*=num(c.get('Modifier'),100)/100
    pl=first('AmmoPool'); rl=first('ReloadAmmoPool'); rearm=first('Rearmable'); att=next((c for c in r.children if base(c.key)=='AttackAircraft'),None)
    row={'id':u['id'],'name':u['name'],'side':u['costed for'],'class group':T.get(u['id'],{}).get('class group',''),'cost':u['cost'],'speed':f'{speed:g}',
         'attack style':'hovers' if att is not None and att.get('AttackType')=='Hover' else 'attack runs' if att is not None else 'turret or other'}
    names=(pl.get('Armaments') or 'primary, secondary') if pl else ''
    pooled={x.strip() for x in names.split(',')}
    arms=[]
    for c in r.children:
        if base(c.key)!='Armament' or not ev(c.get('RequiresCondition'),{}) or not c.get('Weapon'): continue
        f=wfacts(c.get('Weapon'))
        if not f: continue
        arms.append(dict(n=c.get('Weapon'),f=f,pause=c.get('PauseOnCondition') or '',uses=bool(pl) and (c.get('Name') or 'primary') in pooled,usage=int(num(c.get('AmmoUsage'),1))))
    real=[a for a in arms if a['f']['dmg']>0 or a['f']['pct']]
    ground=[a for a in real if a['f']['valid']&{'Ground','Water','Vehicle','Structure','Infantry','Building'}]
    use=ground or real
    if not use:
        row.update({'kind':'no sortie','note':'unarmed' if not arms else 'armed only with weapons that do no direct warhead damage: '+', '.join(sorted({a['n'] for a in arms}))}); out.append(row); continue
    pool=dict(ammo=int(num(pl.get('Ammo'),1)),cond=pl.get('AmmoCondition')) if pl else None
    rel=dict(delay=max(int(num(rl.get('Delay'),50)),1),count=int(num(rl.get('Count'),1)),reset=(rl.get('ResetOnFire') or '').lower()=='true') if rl and pl else None
    if not pool or not any(a['uses'] for a in use):
        s,d,t,_,_=simulate(use,None,None,False,25*60)
        row.update({'kind':'no ammo limit','against':'ground' if ground else 'air','weapons':', '.join(a['n'] for a in use),'real damage a second':round(d*fp/60),'note':'shots and damage not limited; damage a second over 60 s of fire'})
    else:
        # a weapon that uses no ammo keeps the aircraft on station, so it is left out of the sortie and named
        free=[a['n'] for a in use if not a['uses']]; arms_=[a for a in use if a['uses']]
        for a in arms_:
            if not a['pause']: a['pause']=f"!{pool['cond']}" if pool['cond'] else ''
        if rearm is None and not rel:
            row.update({'kind':'no sortie','note':'has ammo, no self reload and no Rearmable trait'}); out.append(row); continue
        s,d,t,left,went=simulate(arms_,pool,rel,rearm is not None,25*(60 if rearm is None else 120))
        row.update({'against':'ground' if ground else 'air','weapons':', '.join(a['n'] for a in arms_),'ammo':pool['ammo']})
        notes=[]
        if free: notes.append('also fires without ammo: '+', '.join(free))
        if rearm is not None and went:
            prd=int(num(pl.get('ReloadDelay'),50)); prc=int(num(pl.get('ReloadCount'),1)); pad=math.ceil((pool['ammo']-left)/prc)*prd
            if rel: pad=min(pad,math.ceil((pool['ammo']-left)/rel['count'])*rel['delay'])
            fly_s=2*AWAY*1024/speed/25 if speed else 0
            row.update({'kind':'flies back to rearm','shots a sortie':s,'real damage a sortie':round(d*fp),'seconds to empty':round(t/25,1),'rearm seconds':round(pad/25,1),f'flight seconds, {AWAY} cells each way':round(fly_s,1),
                        'share of time on target':round(t/25/(t/25+pad/25+fly_s),2),'real damage a second over the whole cycle':round(d*fp/(t/25+pad/25+fly_s))})
        else:
            row.update({'kind':'reloads in flight','real damage a second':round(d*fp/(25*60 if rearm is None else t)*25) if t else 0})
            if rel:
                per=rel['count']*25/rel['delay']; row['note']=''; notes.append(f'ammo comes back at {per:.2f} a second; magazine {pool["ammo"]}; damage a second is over the first 60 s')
            if rearm is not None: notes.append('has a pad but self reload keeps it from running dry')
        row['note']='; '.join(notes)
    if any(a['f']['pct'] for a in use): row['note']=(row.get('note','')+'; also does percentage damage, not counted').strip('; ')
    out.append(row)
cols=['id','name','side','class group','cost','kind','against','weapons','ammo','shots a sortie','real damage a sortie','seconds to empty','rearm seconds','speed',f'flight seconds, {AWAY} cells each way','share of time on target','real damage a second over the whole cycle','real damage a second','attack style','note']
with open(H/'sorties.csv','w',newline='',encoding='utf-8-sig') as f:
    x=csv.DictWriter(f,cols);x.writeheader();x.writerows(out)
print(len(out),'aircraft;',C.Counter(o['kind'] for o in out))
for k in ('flies back to rearm','reloads in flight','no ammo limit','no sortie'):
    ex=[o for o in out if o['kind']==k]
    for o in ex[:4]: print(' ',k,'|',o['id'],o.get('ammo',''),o.get('shots a sortie',''),o.get('real damage a sortie',''),o.get('seconds to empty',''),o.get('rearm seconds',''),o.get('share of time on target',''),o.get('real damage a second',''),'|',o.get('note','')[:90])
s=sorted(o['share of time on target'] for o in out if o.get('share of time on target')); print('share on target q10/50/90',s[len(s)//10],s[len(s)//2],s[9*len(s)//10],len(s))
