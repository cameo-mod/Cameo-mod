"""Share of its full fire an aircraft delivers over a whole sortie cycle, from sorties.py's own simulation (30 cells each way for those that fly back)."""
import pathlib,pickle,csv,numpy as np,collections as C
H=pathlib.Path(__file__).resolve().parent
src=(H.parent/'sorties.py').read_text(encoding='utf-8')
a="    pool=dict(ammo="
assert src.count(a)==1
src=src.replace(a,"    USE[u['id']]=(use,fp)\n"+a)
src=src.replace("with open(H/'sorties.csv','w'","with open(H/'sorties_copy.csv','w'")
g={'__file__':str(H.parent/'sorties.py'),'__name__':'sorties_part','USE':{}}; exec(compile(src,'sorties.py','exec'),g)
rows={r['id']:r for r in g['out']}; F=pickle.load(open(H/'all_grid.pkl','rb')); meta=F['meta']; factor=np.ones(len(meta))
for i,m in enumerate(meta):
    r=rows.get(m['id'])
    if not r or m['id'] not in g['USE']: continue
    use,fp=g['USE'][m['id']]; _s,d,_t,_l,_w=g['simulate']([dict(a_,uses=False,pause='') for a_ in use],None,None,False,25*60); free=d*fp/60
    cycle=r.get('real damage a second over the whole cycle') or r.get('real damage a second')
    if r['kind'] in ('flies back to rearm','reloads in flight') and free and cycle not in (None,''): factor[i]=min(1.0,max(float(cycle)/free,0.002))
pickle.dump(factor,open(H/'air_factor.pkl','wb'))
f=factor[factor<0.999]; print('units with a factor below 1:',len(f),'quantiles 10/50/90',np.round(np.quantile(f,[.1,.5,.9]),3))
