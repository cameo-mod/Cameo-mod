exec(open(__file__.replace('run_ships.py','solve.py'),encoding='utf-8').read().replace("what=sys.argv[1]","what='ships'"))
lvl=ground_level()
ships=np.array([i for i,m in enumerate(meta) if m['group']=='naval' and can[i].any()])
support=[i for i in ships if meta[i]['cls']=='Economy and support']
art=np.array([i for i in ships if meta[i]['cls']=='Artillery']); rest=np.array([i for i in ships if meta[i]['cls'] not in ('Artillery','Economy and support')])
out={}
# the standard fleet: every armed ship, class groups equal money
fw=weights(ships); solo_fleet=level(closed(ships,fw),cost[ships]); mx,_r,_a=mixed(ships,ships,fw); flvl=float(np.exp((np.log(cost[ships])-np.log(mx)).mean())); mx=mx*flvl
pos={i:k for k,i in enumerate(ships)}; m_=np.array([i for i in rest if can[i,ships].any()])
so=np.array([solo_fleet[pos[i]] for i in m_]); mi=np.array([mx[pos[i]] for i in m_]); fair=np.sqrt(so*mi)
pred,err,st1=formula(m_,ships,fw,fair,np.array([meta[i]['side'] for i in m_]))
for k,i in enumerate(m_): out[i]=(so[k],mi[k],fair[k],pred[k],err[k],'standard fleet')
print('fleet done',round(time.time()-T0),'s',flush=True)
# artillery ships: the defence line and the standard fleet, half the money each
D=pickle.load(open(H/'defence_fair.pkl','rb')); didx=np.array([at[i] for i in D['ids']]); dfair=D['fair']
line=np.array([i for i,m in enumerate(meta) if m['group']=='defenses']); army=np.r_[line,ships]; aw=np.r_[np.full(len(line),.5/len(line)),.5*fw]
a_=np.array([i for i in art if can[i,army].any()])
if len(a_):
    mi2,_r,_a=mixed(a_,army,aw); mi2=mi2*flvl
    cj=np.r_[dfair,solo_fleet]; J2=np.r_[didx,ships]; jw2=np.r_[np.full(len(didx),.5/len(didx)),.5*fw]
    so2=solo(a_,J2,cj,jw2); fair2=np.sqrt(so2*mi2)
    pred2,err2,st2=formula(a_,army,aw,fair2,np.array([meta[i]['side'] for i in a_]))
    for k,i in enumerate(a_): out[i]=(so2[k],mi2[k],fair2[k],pred2[k],err2[k],'defence line and fleet, half each')
M=np.array(sorted([i for i,m in enumerate(meta) if m['group']=='naval'],key=lambda i:meta[i]['id']))
def col(n): return np.array([out[i][n] if i in out else np.nan for i in M])
def why(n_,i):
    if meta[i]['cls']=='Economy and support': return 'support ship: no opponent (priced from support.csv)'
    if i not in out: return 'unarmed or cannot hurt anything in its standard opponent'
    return '' if 10.5<out[i][2]<89000 else 'the solved price runs into the limit of the search (10 to 90,000)'
def note(i):
    so_,mm=out[i][:2]; n=['opponent: '+out[i][5]]
    if abs(np.log(so_/mm))>np.log(1.5): n.append(f'solo and mixed differ x{np.exp(abs(np.log(so_/mm))):.1f}')
    return '; '.join(n)
rows=write('fair_ships.csv',M,col(0),col(1),col(2),col(3),col(4),why,note)
pr=[r for r in rows if r['fair price']!='']; t=np.array([r['times today'] for r in pr])
print(len(M),'ships in grid,',len(pr),'priced; reasons',C.Counter(r['note or reason'] for r in rows if r['fair price']==''))
print('by class',C.Counter(r['class group'] for r in pr)); print('times today q10/50/90',np.round(np.quantile(t,[.1,.5,.9]),2))
print('fleet, leave one side out:',st1); print('artillery ships, leave one side out:',st2 if len(a_) else None); print(round(time.time()-T0),'s')
