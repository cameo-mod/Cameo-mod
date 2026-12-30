"""Price band per loaded ground unit, from docs/balance/class_anchors.json and the price rules (the column 'C0 from' names the source). No price is proposed.
carriers.txt: units that carry passengers from the start, read once from the rules of e87c9d17.
Usage: bands.py --root CHECKOUT --inventory DIR --out bands.csv"""
import argparse,csv,json,pathlib,collections as C
ap=argparse.ArgumentParser(); [ap.add_argument('--'+k,required=True,type=pathlib.Path) for k in ('root','inventory','out')]; a_=ap.parse_args(); H=pathlib.Path(__file__).parent; I=a_.inventory; R=a_.root
rd=lambda n:list(csv.DictReader(open(I/n,encoding='utf-8-sig')))
A=json.loads((R/'docs/balance/class_anchors.json').read_text(encoding='utf-8'))
T={r['id']:r for r in rd('three_words.csv')}
cargo=set((H/'carriers.txt').read_text(encoding='utf-8').split())
harvests={r['id'] for r in rd('unit_profile.csv') if 'harvests' in r['abilities']}
r10=lambda x:int(round(x/10.0)*10)
out=[]
for u in rd('units.csv'):
    ut=T.get(u['id'],{}).get('unit type','')
    if u['group'] not in ('infantry','vehicles') or ut in ('Aircraft','Naval'): continue
    cls=u['upstream class']; a=A.get(cls) if cls else None
    c0=(a.get('spec') or {}).get('cost0') or a.get('cost0') if a else None; c0=float(c0) if c0 else None
    name=(u['name']+' '+u['id']).lower()
    exempt='no'; why=[]
    if u['build limit']=='1': exempt='yes'; why.append('BuildLimit 1')
    if cls=='support': exempt='yes'; why.append('support class: exempt by BALANCE_PIPELINE 8.4b (class_anchors.json calls it ability-priced)')
    if u['id'] in cargo: exempt='yes'; why.append('has Cargo: price is the sum of the passengers at full load')
    if u['id'] in harvests or 'harvest' in name or 'construction vehicle' in name or 'miner' in name.split() or 'mobileconstructionvehicle' in name: exempt='yes'; why.append('harvester or MCV: manual review, not fitted')
    if not a: why.append('no anchor: class '+(cls or 'not set')+', so no band')
    notes=[]
    if a:
        if str(a.get('signed_off')).lower()!='true': notes.append('anchor not signed off')
        if a.get('verifier_actor') in (None,'None'): notes.append('no verifier unit')
    if cls=='commando': notes.append('anchor comment: keep commandos as they are for now')
    if 'Aircraft' in ut: notes.append('flying infantry')
    price=float(u['cost'] or 0); band=c0 is not None and exempt=='no'
    out.append({'id':u['id'],'name':u['name'],'side':u['costed for'],'class':cls or 'none','C0':int(c0) if c0 else 'none','C0 from':f'class_anchors.json: {cls}.{"spec.cost0" if (a.get("spec") or {}).get("cost0") else "cost0"}' if c0 else 'none',
        'lowest price (50%)':r10(.5*c0) if band else '','practical floor (75%)':r10(.75*c0) if band else '','preferred from (100%)':r10(c0) if band else '','gate needed above (200%)':r10(2*c0) if band else '','preferred to (250%)':r10(2.5*c0) if band else '','highest price (350%)':r10(3.5*c0) if band else '',
        'exempt':exempt,'why':'; '.join(why),'price step':'exact passenger sum' if u['id'] in cargo else '10 (100 where the class has that price free)','health step':1000,'damage step':10,
        'price today':u['cost'],'today / C0':round(price/c0,2) if c0 and price else '','today against band':('' if not band else 'below 50%' if price<.5*c0-5 else 'above 350%' if price>3.5*c0+5 else 'below 75%' if price<.75*c0 else 'inside'),'note':'; '.join(notes)})
with open(a_.out,'w',newline='',encoding='utf-8-sig') as f:
    x=csv.DictWriter(f,list(out[0]));x.writeheader();x.writerows(out)
print(len(out),'units;','with band',sum(o['highest price (350%)']!='' for o in out),'exempt',sum(o['exempt']=='yes' for o in out),'no anchor',sum(o['C0']=='none' for o in out))
print('today against band',C.Counter(o['today against band'] for o in out))
print('why',C.Counter(w.split(':')[0] for o in out for w in o['why'].split('; ') if w))
print('heroes without build limit',sum(T.get(o['id'],{}).get('class group')=='Hero' and 'BuildLimit' not in o['why'] for o in out),'of',sum(T.get(o['id'],{}).get('class group')=='Hero' for o in out))
print('anchors signed',sum(str(v.get('signed_off')).lower()=='true' for v in A.values() if isinstance(v,dict)),'of',sum(isinstance(v,dict) for v in A.values()))
