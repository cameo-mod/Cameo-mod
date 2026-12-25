exec(open(__file__.replace('run_defenses.py','solve.py'),encoding='utf-8').read().replace("what=sys.argv[1]","what='defenses'"))
lvl=ground_level()
M=np.array([i for i,m in enumerate(meta) if m['group']=='defenses']); hits=can[np.ix_(M,J)].any(1); hit_by=can[np.ix_(J,M)].any(0); ok=hits&hit_by; m_=M[ok]
mix,_res,_a=mixed(m_,GROUND,gw); mix=mix*lvl; print('mixed done',round(time.time()-T0),'s',flush=True)
so=solo(m_,J,ground_solo,jw); print('solo done',round(time.time()-T0),'s',flush=True)
fair=np.sqrt(mix*so); sides=np.array([meta[i]['side'] for i in m_])
pred,err,stats=formula(m_,GROUND,gw,fair,sides)
full=lambda a: np.array([a[list(m_).index(i)] if i in m_ else np.nan for i in M])
def why(n_,i):
    if not hits[n_]: return 'cannot hurt any unit of the ground army (anti-air only or no damage in the tables)'
    if not hit_by[n_]: return 'nothing in the ground army can hit it'
    k=list(m_).index(i)
    if fair[k]>=89000 or fair[k]<=10.5: return 'the solved price runs into the limit of the search (10 to 90,000)'
    return ''
def note(i):
    k=list(m_).index(i); d=np.log(so[k]/mix[k]); return f'solo and mixed differ x{np.exp(abs(d)):.1f}' if abs(d)>np.log(1.5) else ''
rows=write('fair_defenses.csv',M,full(so),full(mix),full(fair),full(pred),full(err),why,note)
pickle.dump(dict(ids=[meta[i]['id'] for i in m_],fair=fair),open(H/'defence_fair.pkl','wb'))
pr=[r for r in rows if r['fair price']!='']; t=np.array([r['times today'] for r in pr]); gap=np.abs(np.log(so/mix))
print(len(M),'defences,',len(pr),'priced; reasons',C.Counter(r['note or reason'] for r in rows if r['fair price']==''))
print('times today q10/50/90',np.round(np.quantile(t,[.1,.5,.9]),2),'| solo/mixed typical gap x',round(float(np.exp(np.median(gap))),2))
print('leave one side out:',stats); print(round(time.time()-T0),'s')
