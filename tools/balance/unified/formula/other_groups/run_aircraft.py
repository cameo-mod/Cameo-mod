exec(open(__file__.replace('run_aircraft.py','solve.py'),encoding='utf-8').read().replace("what=sys.argv[1]","what='aircraft'"))
lvl=ground_level()
air=aircraft[can[aircraft].any(1)]
fighters=np.array([i for i in air if meta[i]['cls']=='Fighter']); support=np.array([i for i in air if meta[i]['cls']=='Economy and support'])
strike=np.array([i for i in air if meta[i]['cls'] not in ('Fighter','Economy and support')])
out={}
# aircraft that attack the ground army
hits=can[np.ix_(strike,J)].any(1); m_=strike[hits]
mix,_r,_a=mixed(m_,GROUND,gw); mix=mix*lvl; print('strike mixed',round(time.time()-T0),'s',flush=True)
so=solo(m_,J,ground_solo,jw); print('strike solo',round(time.time()-T0),'s',flush=True)
fair=np.sqrt(mix*so); hit_by=can[np.ix_(J,m_)].any(0)
pred,err,st1=formula(m_,GROUND,gw,fair,np.array([meta[i]['side'] for i in m_]))
for k,i in enumerate(m_): out[i]=(so[k],mix[k],fair[k],pred[k],err[k],'' if 10.5<fair[k]<89000 else 'the solved price runs into the limit of the search (10 to 90,000)')
# fighters, against a standard air force of every armed aircraft, class groups equal money
aw=weights(air); closed_solo=level(closed(air,aw),cost[air]); print('air force solo',round(time.time()-T0),'s',flush=True)
mx,_r,_a=mixed(air,air,aw); mx=level(mx,cost[air]); print('air force mixed',round(time.time()-T0),'s',flush=True)
pos={i:k for k,i in enumerate(air)}
f_=np.array([i for i in fighters if can[i,air].any()]); so2=np.array([closed_solo[pos[i]] for i in f_]); mix2=np.array([mx[pos[i]] for i in f_]); fair2=np.sqrt(so2*mix2)
pred2,err2,st2=formula(f_,air,aw,fair2,np.array([meta[i]['side'] for i in f_]))
for k,i in enumerate(f_): out[i]=(so2[k],mix2[k],fair2[k],pred2[k],err2[k],'' if 10.5<fair2[k]<89000 else 'the solved price runs into the limit of the search (10 to 90,000)')
M=np.array(sorted(aircraft,key=lambda i:meta[i]['id']))
def col(n): return np.array([out[i][n] if i in out else np.nan for i in M])
def why(n_,i):
    if not can[i].any(): return 'unarmed, or its weapons have no cell in the damage tables'
    if meta[i]['cls']=='Economy and support': return 'support aircraft: no opponent (priced from support.csv)'
    if i not in out: return 'cannot hurt anything in its standard opponent'
    return out[i][5]
def note(i):
    so_,mi,fa=out[i][:3]; n=['opponent: standard air force' if meta[i]['cls']=='Fighter' else 'opponent: ground army']
    if FACTOR[i]<.999: n.append(f'fires {FACTOR[i]:.0%} of the time')
    if abs(np.log(so_/mi))>np.log(1.5): n.append(f'solo and mixed differ x{np.exp(abs(np.log(so_/mi))):.1f}')
    return '; '.join(n)
rows=write('fair_aircraft.csv',M,col(0),col(1),col(2),col(3),col(4),why,note)
pickle.dump(dict(ids=[meta[i]['id'] for i in out],fair=np.array([out[i][2] for i in out])),open(H/'aircraft_fair.pkl','wb'))
pr=[r for r in rows if r['fair price']!='']; t=np.array([r['times today'] for r in pr])
print(len(M),'aircraft,',len(pr),'priced; reasons',C.Counter(r['note or reason'] for r in rows if r['fair price']==''))
print('times today q10/50/90',np.round(np.quantile(t,[.1,.5,.9]),2))
print('ground-attack, leave one side out:',st1); print('fighters, leave one side out:',st2); print(round(time.time()-T0),'s')
