"""Adds a row with a reason for every loaded member of a group that is not in the grid, so every member is accounted for."""
import csv,pathlib,pickle,collections as C
H=pathlib.Path(__file__).resolve().parent; I=H.parents[2]/'Inventory'/'upstream_only'
rd=lambda p:list(csv.DictReader(open(p,encoding='utf-8-sig')))
P={r['id']:r for r in rd(I/'unit_profile.csv')}; T={r['id']:r for r in rd(I/'three_words.csv')}; U=rd(I/'units.csv'); B=rd(I/'buildings.csv')
meta=pickle.load(open(H/'all_grid.pkl','rb'))['meta']; grid={m['id']:m for m in meta}
groups={'fair_defenses.csv':[b for b in B if b['group']=='defenses'],
        'fair_aircraft.csv':[u for u in U if (u['group']=='aircraft' or T.get(u['id'],{}).get('unit type')=='Aircraft')],
        'fair_ships.csv':[u for u in U if u['group']=='naval']}
for f,members in groups.items():
    rows=rd(H/f); have={r['id'] for r in rows}; added=C.Counter()
    for u in members:
        if u['id'] in have: continue
        p=P.get(u['id'],{}); t=T.get(u['id'],{}); ab=p.get('abilities','') or ''
        if f=='fair_aircraft.csv' and u['id'] in grid: why='priced with the ground army (flying infantry is in its population)'
        elif not p: why='not in unit_profile.csv'
        elif not p.get('weapons'): why=('damage comes from launched craft or missiles, which the fight model does not have' if any(x in ab for x in ('launches craft','missile is a unit','spawns units')) else 'no weapon on a freshly built unit'+(' (one needs a state)' if p.get('weapons that need a state') else ''))
        else:
            twin=next((m for m in meta if m['id']!=u['id'] and m['side']==u['costed for'] and m['name']==u['name'] and m['cost']==float(u['cost'] or 0)),None)
            why=f'same entry as {twin["id"]} (name, side, price, weapons): counted once' if twin else 'its weapons do no direct damage the model reads'
        added[why.split(' (')[0].split(' as ')[0]]+=1
        row={k:'' for k in rows[0]}; row.update({'id':u['id'],'name':u['name'],'side':u['costed for'],'class group':t.get('class group',''),'price today':u['cost'],'note or reason':why}); rows.append(row)
    rows.sort(key=lambda r:r['id'])
    with open(H/f,'w',newline='',encoding='utf-8-sig') as h: w=csv.DictWriter(h,list(rows[0]));w.writeheader();w.writerows(rows)
    print(f,'members',len(members),'rows',len(rows),'priced',sum(bool(r['fair price']) for r in rows),'| added',dict(added))
