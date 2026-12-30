"""One kill-rate grid with ground units, defences, aircraft and ships: the ../tools fight_sim.py, population widened, saved to all_grid.pkl."""
import pathlib,pickle,sys,time,csv
import numpy as np
H=pathlib.Path(__file__).resolve().parent; B=H.parents[2]; R=pathlib.Path(__import__('os').environ['TREE']); I=B/'Inventory'/'upstream_only'
sys.path.insert(0,str(H)); sys.dont_write_bytecode=True; T0=time.time()
s=(H/'fight_sim.py').read_text(encoding='utf-8'); s=s[:s.index('def fight(')]
def sub(a,b):
    global s
    assert s.count(a)==1,a; s=s.replace(a,b)
sub('if u["group"] not in DENS or w["unit type"] == "Aircraft" or not s["arms"] or key in seen: continue','if u["group"] not in DENS or not s["arms"] or key in seen: continue')
sub('"vehicles": 0.5 * a.density}','"vehicles": 0.5 * a.density, "aircraft": 0.5 * a.density, "naval": 0.5 * a.density, "defenses": 0.5 * a.density}')
sys.argv=['fight_sim.py','--root',str(R),'--inventory',str(I),'--tables',str(H/'tables.json'),'--armor','10']
g={'__file__':str(H/'fight_sim.py'),'__name__':'fight_part'}; exec(compile(s,'fight_sim.py','exec'),g)
U,K1,Rg,A,LA,CR,v,cost,lands,NEW,rs,S,base=(g[k] for k in ('U','K1','R','A','LA','CR','v','cost','lands','NEW','rs','S','base'))
print('units in grid',len(U),round(time.time()-T0),'s',flush=True)
# only a unit that detects under water can shoot a submerged one
def reads(i):
    r=rs.resolve(S['lower'][U[i]['id'].lower()]); sub_=U[i]['g']=='Submarine' and any(c.key.startswith('Cloak@underwater') for c in r.children)
    see=any(base(c.key)=='DetectCloaked' and not c.get('RequiresCondition') and 'Underwater' in (c.get('DetectionTypes') or 'Cloak') for c in r.children)
    return sub_,see
F=[reads(i) for i in range(len(U))]; subm=np.array([f[0] for f in F]); sees=np.array([f[1] for f in F])
K1=K1.copy(); K1[np.ix_(~sees,subm)]=0
W={r['id']:r for r in csv.DictReader(open(I/'three_words.csv',encoding='utf-8-sig'))}
rows={u['id']:u for u,_s,_x in S['rows']}
meta=[dict(id=u['id'],name=rows[u['id']]['name'],side=u['side'],group=rows[u['id']]['group'],type=W[u['id']]['unit type'],cls=u['g'],cost=u['c'],dens=u['dens'],arms=[(n,r) for n,r,_w in u['s']['arms']],fp=u['s']['fp']) for u in U]
missing={m['id']:[n for n,_r in m['arms'] if f"{n} | {U[i]['atk']}" not in NEW['weapons']] for i,m in enumerate(meta)}
pickle.dump(dict(meta=meta,K=K1,R=Rg,A=A,LA=LA,CR=CR,v=v,cost=cost,subm=subm,sees=sees,missing=missing),open(H/'all_grid.pkl','wb'))
# check against the ../tools grid on the ground units it holds
L=pickle.load(open(H/'ground_grid.pkl','rb')); at={m['id']:i for i,m in enumerate(meta)}
J=np.array([at[u['id']] for u in L['U'] if u['id'] in at]); LJ=np.array([n for n,u in enumerate(L['U']) if u['id'] in at])
A_,B_=K1[np.ix_(J,J)],L['K1'][np.ix_(LJ,LJ)]; rel=np.abs(A_-B_)/np.maximum(B_,1e-9)
print('lead units found',len(J),'of',len(L['U']),'| cells differing by more than 0.1%:',int(((rel>1e-3)&(B_>0)).sum()+((B_==0)&(A_>0)).sum()),'of',A_.size)
import collections as C
for grp_,test in (('defence',lambda m:m['group']=='defenses'),('aircraft',lambda m:m['group']=='aircraft' or m['type']=='Aircraft'),('ship',lambda m:m['group']=='naval')):
    ids=[m['id'] for m in meta if test(m)]; print(grp_,len(ids),'armed in grid; with a weapon missing from the tables',sum(bool(missing[i]) for i in ids))
L_,M_=LA[np.ix_(J,J)],L['LA'][np.ix_(LJ,LJ)]; print('LA cells differing by more than 0.1%:',int((np.abs(L_-M_)>1e-3*M_).sum()), '| A:',int((np.abs(A[np.ix_(J,J)]-L['A'][np.ix_(LJ,LJ)])>1e-3*np.maximum(L['A'][np.ix_(LJ,LJ)],1e-9)).sum()))
print(round(time.time()-T0),'s')
