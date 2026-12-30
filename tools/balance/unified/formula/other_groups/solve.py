"""fair price of defences, aircraft and ships against the standard armies fixed in OTHER-GROUPS.md.
fair = geometric middle of the mixed-army price (mixed_prices.py's battle) and the solo price (fight_sim.py's fight), as fair_prices.py does for ground units.
Usage: py -u solve.py ground|defenses|aircraft|ships"""
import csv,pathlib,pickle,sys,time,collections as C
import numpy as np
sys.path.insert(0,str(pathlib.Path(__file__).resolve().parent)); import front  # version 4 front-rank limit, the same code as in ../tools
import splash  # version 5.1: every weapon's blast area against every target, the same code as in ../tools
from scipy.optimize import least_squares
H=pathlib.Path(__file__).resolve().parent; T0=time.time(); what=sys.argv[1]
F=pickle.load(open(H/'all_grid.pkl','rb')); meta=F['meta']; K=F['K'].copy(); Rg=F['R']; A=F['A']; LA=F['LA']; CR=F['CR']; v=F['v']; cost=F['cost']; dens=np.array([m['dens'] for m in meta]); N=len(meta); at={m['id']:i for i,m in enumerate(meta)}
rd=lambda f:list(csv.DictReader(open(f,encoding='utf-8-sig')))
GM={r['id']:r for r in rd(H/'ground_mixed.csv')}; GF={r['id']:r for r in rd(H/'ground_fair.csv')}
L=pickle.load(open(H/'ground_grid.pkl','rb')); GROUND=np.array([at[u['id']] for u in L['U']])
aircraft=np.array([i for i,m in enumerate(meta) if (m['group']=='aircraft' or m['type']=='Aircraft') and i not in set(GROUND)],dtype=int)
# the front-rank limit is room on the ground (or water) around the enemy; a flying unit passes over it and takes none
FLY=np.array([m['group']=='aircraft' or m['type']=='Aircraft' for m in meta])
# aircraft shoot only for their time on target (sorties.py's own simulation)
FACTOR=np.ones(N)
if (H/'air_factor.pkl').exists(): FACTOR=pickle.load(open(H/'air_factor.pkl','rb'))
K=K*FACTOR[:,None]; can=K>0
KB=K/LA  # version 5: the extra bodies in a blast are hit by every shot, landed or not
def weights(idx,cls_of=None):
    """every class group the same money, every unit an equal share inside its group"""
    g=[meta[i]['cls'] for i in idx]; size=C.Counter(g); w=np.array([1/size[x] for x in g]); return w/w.sum()
BUDGET_M,SHARE=50000.0,0.2
FINE=int(__import__('os').environ.get('FINE','4'))  # mixed_prices.py --fine: time steps this many times smaller than version 5's
import ctypes
from concurrent.futures import ThreadPoolExecutor
def mixed(M,army,aw,rounds=14):
    """mixed_prices.py's battle (compiled, battle.rs), the replaced unit taken from any row of the grid. army: grid indices; aw: money weights."""
    M=np.asarray(M); S=np.asarray(army); nS=len(S); n=nS+1
    lib=ctypes.CDLL(str(H/'battle.dll')); D=np.ctypeslib.ndpointer(np.float64,flags='C_CONTIGUOUS'); B=np.ctypeslib.ndpointer(np.uint8,flags='C_CONTIGUOUS')
    lib.battle.argtypes=[ctypes.c_size_t,ctypes.c_size_t,ctypes.c_double,D,D,D,D,D,B,D,D,D,D,ctypes.c_double,ctypes.c_double,ctypes.c_int,B,ctypes.c_int]; lib.battle.restype=ctypes.c_double
    PACE=float(np.median(v[S])); far=float(np.quantile(Rg[np.ix_(S,S)][can[np.ix_(S,S)]],.98))
    reachS=np.where(can[np.ix_(S,S)],Rg[np.ix_(S,S)],0).max(1); n0S=(BUDGET_M*aw/cost[S])
    start=lambda reach,vv: np.where(reach<2,np.maximum(0,far-reach)/np.maximum(PACE+vv,.1),np.maximum(0,far-reach)/(2*PACE))
    sS=start(reachS,v[S]); Kss=(K*can)[np.ix_(S,S)]; Bss=(KB*can)[np.ix_(S,S)]; wss=A[np.ix_(S,S)]*dens[S][None]; cS=can[np.ix_(S,S)]
    def one(i):
        reachM=float(np.where(can[i,S],Rg[i,S],0).max()); u=np.r_[S,i]
        def aug(ss,row,col_,dtype=float):
            out=np.zeros((n,n),dtype); out[:nS,:nS]=ss; out[nS,:nS]=row; out[:nS,nS]=col_; return np.ascontiguousarray(out)
        kt=aug(Kss,(K*can)[i,S],(K*can)[S,i]); kb=aug(Bss,(KB*can)[i,S],(KB*can)[S,i]); ar=aug(wss,A[i,S]*dens[S],A[S,i]*dens[i]); cn=aug(cS,can[i,S],can[S,i],np.uint8)
        reach=np.ascontiguousarray(np.r_[reachS,reachM]); st_=np.ascontiguousarray(np.r_[sS,start(np.array(reachM),v[i])])
        short=np.ascontiguousarray(((reach<2)&~FLY[u]).astype(np.uint8))
        args=[np.ascontiguousarray(cost[u].astype(float)),kt,kb,ar,np.ascontiguousarray(np.zeros(n)),cn,reach,st_,np.ascontiguousarray(dens[u].astype(float)),np.ascontiguousarray(np.r_[n0S,0.0])]
        battle=lambda price: lib.battle(n,nS,float(price),*args,BUDGET_M,SHARE,1,short,FINE)
        price=float(cost[i]); armed=bool(can[i,S].any())
        for r in range(rounds):
            m=battle(price)
            if armed: price=float(np.clip(price*np.exp(np.clip(m*(4 if r<7 else 2.5 if r<9 else 1.25),-.7,.7)),10,90000))
        return price,battle(price),armed
    with ThreadPoolExecutor(4) as pool: res=list(pool.map(one,[int(i) for i in M]))
    return np.array([r[0] for r in res]),np.array([r[1] for r in res]),np.array([r[2] for r in res])
def mixed_np(M,army,aw,rounds=14):
    """mixed_prices.py's battle, the replaced unit taken from any row of the grid. army: grid indices; aw: money weights."""
    M=np.asarray(M); S=np.asarray(army); C_=cost[S].astype(np.float32); n0=(BUDGET_M*aw/cost[S]).astype(np.float32); dS=dens[S]
    Kss=(K[np.ix_(S,S)]*can[np.ix_(S,S)]).astype(np.float32); Kms=(K[np.ix_(M,S)]*can[np.ix_(M,S)]).astype(np.float32); Ksm=(K[np.ix_(S,M)]*can[np.ix_(S,M)]).astype(np.float32)
    Bss=(KB[np.ix_(S,S)]*can[np.ix_(S,S)]).astype(np.float32); Bms=(KB[np.ix_(M,S)]*can[np.ix_(M,S)]).astype(np.float32); Bsm=(KB[np.ix_(S,M)]*can[np.ix_(S,M)]).astype(np.float32)
    cSS=can[np.ix_(S,S)].astype(np.float32); cMS=can[np.ix_(M,S)].astype(np.float32); cSM=can[np.ix_(S,M)].astype(np.float32)
    PACE=float(np.median(v[S])); far=float(np.quantile(Rg[np.ix_(S,S)][can[np.ix_(S,S)]],.98))
    def start_of(idx):
        reach=np.where(can[np.ix_(idx,S)],Rg[np.ix_(idx,S)],0).max(1); vv=v[idx]
        return np.where(reach<2,np.maximum(0,far-reach)/np.maximum(PACE+vv,.1),np.maximum(0,far-reach)/(2*PACE)).astype(np.float32)
    sS,sM=start_of(S),start_of(M)
    reachS=np.where(can[np.ix_(S,S)],Rg[np.ix_(S,S)],0).max(1); reachM=np.where(can[np.ix_(M,S)],Rg[np.ix_(M,S)],0).max(1); dM=dens[M]
    melS=(reachS<2)&~FLY[S]; melM=(reachM<2)&~FLY[M]; nM=len(M); nS=len(S)
    mel_=np.concatenate([np.broadcast_to(melS,(nM,nS)),melM[:,None]],1); reach_=np.concatenate([np.broadcast_to(reachS,(nM,nS)),reachM[:,None]],1); dens_=np.concatenate([np.broadcast_to(dS,(nM,nS)),dM[:,None]],1)
    wss=(A[np.ix_(S,S)]*dS[None]).astype(np.float32); wms=(A[np.ix_(M,S)]*dS[None]).astype(np.float32); wsm=(A[np.ix_(S,M)]*dM[None]).astype(np.float32)
    SPL=splash.Splash(wss,Bss)
    n=len(M); price=cost[M].astype(np.float32).copy(); armed=can[np.ix_(M,S)].any(1)
    def battle(price):
        X=np.repeat(n0[None]*(1-SHARE),n,0); Y=np.repeat(n0[None],n,0); E=(SHARE*BUDGET_M/price).astype(np.float32); t=np.zeros(n,np.float32); live=np.ones(n,bool)
        left=lambda:((X@C_+E*price)/BUDGET_M,(Y@C_)/BUDGET_M)
        for _ in range(90):
            on=(t[:,None]>=sS[None]).astype(np.float32); oni=(t>=sM).astype(np.float32)
            vy,vx=Y*C_,X*C_; by_b,bx_b=Y.sum(1),X.sum(1)+E
            fx,fy,fe=X*on,Y*on,E*oni
            tot=np.concatenate([X,E[:,None]],1); onb=np.concatenate([on>0,oni[:,None]>0],1); Yp=np.concatenate([Y,np.zeros((n,1))],1)
            sX=front.share(tot,onb,mel_,reach_,dens_,Yp)  # front-rank limit
            sY=front.share(Yp,onb,mel_,reach_,dens_,tot)
            fx=np.where(melS[None],fx*sX[:,None],fx); fe=np.where(melM,fe*sX,fe); fy=np.where(melS[None],fy*sY[:,None],fy)
            by=np.maximum(vy@cSS.T,1e-6); byM=np.maximum((vy*cMS).sum(1),1e-6); bx=np.maximum(vx@cSS.T+(E*price)[:,None]*cSM.T,1e-6)
            ey,ex=np.maximum(by_b-1,0),np.maximum(bx_b-1,0)  # bodies beside the one aimed at, in each battle
            ay,ax,ae=fx/by,fy/bx,(fe/byM)[:,None]; hitY=(ay@Kss+SPL(ay,ey)+ae*(Kms+np.minimum(ey[:,None],wms)*Bms))*vy; hitX=(ax@Kss+SPL(ax,ex))*vx; hitE=(ax*(Ksm.T+np.minimum(ex[:,None],wsm.T)*Bsm.T)).sum(1)*E*price
            rate=np.maximum((hitY/np.maximum(Y,1e-6)).max(1),np.maximum((hitX/np.maximum(X,1e-6)).max(1),hitE/np.maximum(E,1e-6)))
            dt=np.where(rate>0,np.minimum(.35/np.maximum(np.maximum((hitY@C_)/np.maximum(vy.sum(1),1e-6),(hitX@C_+hitE*price)/np.maximum(vx.sum(1)+E*price,1e-6)),1e-6)*.15,2.0),1.0)*live
            Y=np.maximum(Y-hitY*dt[:,None],0); X=np.maximum(X-hitX*dt[:,None],0); E=np.maximum(E-hitE*dt,0); t+=dt.astype(np.float32); lx,ly=left(); live&=(np.minimum(lx,ly)>.3)
            if not live.any(): break
        lx,ly=left(); return lx-ly
    for r in range(rounds):
        m=battle(price); price=np.where(armed,np.clip(price*np.exp(np.clip(m*(4 if r<7 else 2.5 if r<9 else 1.25),-.7,.7)),10,90000),price).astype(np.float32)
    return price.astype(float),battle(price),armed
def fight(M,J,cm,cj):
    """fight_sim.py's fight (overkill, splash, crushing) between the units M and the units J at the prices given."""
    BUDGET,LIMIT=10000.0,20.0
    kmj=K[np.ix_(M,J)]; kjm=K[np.ix_(J,M)].T; Rm=Rg[np.ix_(M,J)]; Rj=Rg[np.ix_(J,M)].T; n0x=BUDGET/cm[:,None]; n0y=BUDGET/cj[None,:]
    x=np.repeat(n0x,len(J),1); y=np.repeat(n0y,len(M),0); gap=Rm-Rj; c_=(kmj>0)&(kjm>0); vm=v[M][:,None]; vj=v[J][None,:]
    free=np.where(c_,np.minimum(LIMIT,np.abs(gap)/np.where(gap>0,vj,vm)),0.0); Aa=dens[J][None,:]*A[np.ix_(M,J)]; Ab=dens[M][:,None]*A[np.ix_(J,M)].T; La=LA[np.ix_(M,J)]; Lb=LA[np.ix_(J,M)].T
    t=np.zeros_like(x); meet=np.minimum(Rm,Rj)/vm; meet2=np.minimum(Rm,Rj)/vj; crm=CR[np.ix_(M,J)]; crj=CR[np.ix_(J,M)].T
    rg_g=Rg[:,GROUND].max(1); short=(np.where(rg_g>0,rg_g,Rg.max(1))<2)&~FLY  # reach against the ground army, as in the ../tools ground grid
    SX=short[M][:,None]&(Rm>0); SY=short[J][None,:]&(Rj>0); Dc=dens[J][None,:]; Dr=dens[M][:,None]
    for _ in range(220):
        xs=np.where(SX,np.minimum(x,front.room(y,Dc,Dr,Rm)),x); ys=np.where(SY,np.minimum(y,front.room(x,Dr,Dc,Rj)),y)
        early=t<free; fx=~(early&(gap<0)); fy=~(early&(gap>0))
        sx=1+np.minimum(np.maximum(y-1,0),Aa)/La; sy=1+np.minimum(np.maximum(x-1,0),Ab)/Lb
        ky=xs*kmj*sx*fx+x*crm*(t>free+meet); kx=ys*kjm*sy*fy+y*crj*(t>free+meet2)
        dt=0.06*np.minimum(y/np.maximum(ky,1e-12),x/np.maximum(kx,1e-12)); dt=np.minimum(dt,np.where(early,np.maximum(free-t,1e-3),30.0)); dt=np.where((x>.02*n0x)&(y>.02*n0y),dt,0.0)
        y=np.maximum(y-ky*dt,0); x=np.maximum(x-kx*dt,0); t+=dt
    a_,b_=x/n0x,y/n0y
    return np.where(a_>b_,np.where(b_<=.05,a_,0),np.where(a_<=.05,-b_,0))
def solo(M,J,cj,jw,rounds=12):
    """price of each of M alone against each of J for equal money, opponents held at cj"""
    cm=cost[M].astype(float).copy(); M=np.asarray(M); J=np.asarray(J)
    for t_ in range(rounds):
        m=fight(M,J,cm,cj)@jw; cm=np.clip(cm*np.exp((.55 if t_<8 else .3)*m),10,90000)
    return cm
def closed(M,jw,rounds=12):
    """a group that only fights itself: all prices move together, as fair_prices.py does"""
    M=np.asarray(M); c_=cost[M].astype(float).copy()
    for t_ in range(rounds):
        m=fight(M,M,c_,c_)@jw; c_=np.clip(c_*np.exp((.55 if t_<8 else .3)*m),10,90000)
    return c_
level=lambda p,ref: p*np.exp((np.log(ref)-np.log(p)).mean())
def formula(M,army,aw,price,sides,speed_term=True):
    """price_formula.py's reference battle of the opponent army with itself, then offence, staying power, range and speed of each member; leave one side out."""
    S=np.asarray(army); M=np.asarray(M); cS=cost[S]; B0=50000.0; canS=can[np.ix_(S,S)]; KSS=K[np.ix_(S,S)]; KBSS=KB[np.ix_(S,S)]
    far=float(np.quantile(Rg[np.ix_(S,S)][canS],.98)); pace=float(np.median(v[S]))
    start_of=lambda reach,vv: np.where(reach<2,np.maximum(0,far-reach)/np.maximum(pace+vv,.1),np.maximum(0,far-reach)/(2*pace))
    start=start_of(np.where(canS,Rg[np.ix_(S,S)],0).max(1),v[S]); wide=A[np.ix_(S,S)]*dens[S][None]; n=B0*aw/cS; t=0.0; steps=[]
    while (n@cS)>.3*B0 and t<200:
        on=t>=start; value=n*cS; can_v=np.maximum(canS@value,1e-9); caught=np.minimum(max(n.sum()-1,0),wide); reachF=np.where(canS,Rg[np.ix_(S,S)],0).max(1); fr=np.where((reachF<2)&~FLY[S],front.share(n,on,(reachF<2)&~FLY[S],reachF,dens[S],n),1.0); shoot=n*on*fr/can_v; taken=shoot@(KSS+caught*KBSS); dead=taken*value
        rate=max((dead@cS)/max(value.sum(),1e-9),1e-6); dt=min(.05/rate,1.0); steps.append((t,dt*value.sum()/B0,value,max(n.sum()-1,0),shoot,None,float(np.max(front.share(n,on,(reachF<2)&~FLY[S],reachF,dens[S],n))))); n=np.maximum(n-dead*dt,0); t+=dt
    T_=sum(s[1] for s in steps); times=np.array([s[0] for s in steps]); WT=np.array([s[1] for s in steps]); VAL=np.array([s[2] for s in steps]); OTH=np.array([s[3] for s in steps]); SHs=(WT[:,None]*np.array([s[4] for s in steps])).sum(0); FR=np.array([s[6] for s in steps]); SH_=np.array([s[4] for s in steps])
    X=[]
    for i in M:
        k=K[i,S]; c_=k>0; r_=Rg[i,S]; reach=r_[c_].max() if c_.any() else 0.0; st_=float(start_of(np.array(reach),v[i])); caught=np.minimum(OTH[:,None],(A[i,S]*dens[S])[None,:])
        frm=FR if 0<reach<2 and not FLY[i] else 1.0  # price_formula.py: every short-reach unit gets the army's share of that moment
        off=float((WT*(times>=st_)*frm*(VAL@(k*cS)+(VAL*caught)@(KB[i,S]*cS))/np.maximum(VAL@c_.astype(float),1e-9)).sum()/T_)
        caught_at_me=np.minimum(OTH[:,None],(A[S,i]*dens[i])[None,:]); harm_=(WT[:,None]*SH_*(K[S,i][None,:]+caught_at_me*KB[S,i][None,:])).sum(); stay=T_/max(float(harm_/T_),1e-12)
        X.append((off,stay,max(float(np.average(r_,weights=aw*c_+1e-15)) if c_.any() else .5,.5),max(float(v[i]),.05)))
    X=np.array(X); use=(X[:,0]>0)&(price>10.5)&(price<89000)&(X[:,1]<1e11); Lx=np.log(np.maximum(X,1e-9)); Lx=Lx-np.median(Lx[use],0)
    cols=[0,1,2,3] if speed_term and np.ptp(Lx[use,3])>1e-6 else [0,1,2]; D=np.column_stack([np.ones(len(M))]+[Lx[:,c] for c in cols]); y=np.log(price)
    fit=lambda idx: least_squares(lambda p:D[idx]@p-y[idx],np.r_[np.median(y[idx]),[.5,.5,.1,0][:len(cols)]],loss='soft_l1',f_scale=.1).x
    err=np.full(len(M),np.nan)
    for s_ in sorted(set(sides[use])):
        te=use&(sides==s_); tr=np.where(use&(sides!=s_))[0]; p=fit(tr); err[te]=D[te]@p-y[te]
    p=fit(np.where(use)[0]); pred=np.exp(D@p); e=err[use]
    stats=dict(n=int(use.sum()),sides=len(set(sides[use])),within15=float((np.abs(e)<=np.log(1.15)).mean()),within25=float((np.abs(e)<=np.log(1.25)).mean()),typical=float(np.exp(np.median(np.abs(e)))),terms=['constant']+[['offence','staying power','range','speed'][c] for c in cols],p=[float(x) for x in p])
    formula.X=X
    return pred,np.where(use,np.exp(err),np.nan),stats
def write(name,M,solo_p,mix_p,fair,pred,err,reason_of,extra=None):
    rows=[]
    for n_,i in enumerate(M):
        m=meta[i]; why=reason_of(n_,i)
        rows.append({'id':m['id'],'name':m['name'],'side':m['side'],'class group':m['cls'],'price today':round(m['cost']),'solo price':'' if why else round(float(solo_p[n_])),'mixed price':'' if why else round(float(mix_p[n_])),'fair price':'' if why else round(float(fair[n_])),'times today':'' if why else round(float(fair[n_]/m['cost']),2),
            'formula price':'' if why or pred is None else round(float(pred[n_])),'formula / fair, side held out':'' if why or err is None or np.isnan(err[n_]) else round(float(err[n_]),2),'note or reason':why or (extra(i) if extra else '')})
    with open(H/name,'w',newline='',encoding='utf-8-sig') as f: z=csv.DictWriter(f,list(rows[0]));z.writeheader();z.writerows(rows)
    return rows
# ---- the ground army, and the level the ground prices are on
judged=np.array([GM.get(meta[i]['id'],{}).get('judged')=='yes' for i in range(N)])
gsize=C.Counter(meta[i]['cls'] for i in GROUND if judged[i]); gw=np.array([1/gsize[meta[i]['cls']] if judged[i] else 0 for i in GROUND]); gw/=gw.sum()
J=GROUND[gw>0]; jw=gw[gw>0]
def ground_level():
    f=H/'ground_level.pkl'
    if f.exists(): return pickle.load(open(f,'rb'))
    p,_m,_a=mixed(J,GROUND,gw); lvl=float(np.exp((np.log(cost[J])-np.log(p)).mean()))
    ref=np.array([float(GM[meta[i]['id']]['even price']) for i in J]); r=(p*lvl)/ref
    print(f'ground check: {len(J)} mixed prices against the ../tools file, middle ratio {np.median(r):.4f}, within 2%: {(np.abs(np.log(r))<0.02).mean():.1%}; level x{lvl:.3f}',flush=True)
    pickle.dump(lvl,open(f,'wb')); return lvl
ground_solo=np.array([float(GF[meta[i]['id']]['solo price']) for i in J])
if what=='ground': ground_level(); print(round(time.time()-T0),'s'); sys.exit()
