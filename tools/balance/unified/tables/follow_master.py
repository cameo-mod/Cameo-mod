"""Step 7: the unified balance follows master 9cba6a67: the V1 truck is now ra1_soviets_katyusha, and three tuned weapons got other raw damage
(typed here from the two rules files, before and after). Their factors change so that a hit stays what was calculated. Rewrites the two files
of trees/2cc83929b (the merge with that master) and of the numbers folder."""
import pathlib,re,statistics as st,sys
sys.stdout.reconfigure(encoding="utf-8"); sys.dont_write_bytecode=True
from where import TREES, NUMBERS
N=TREES/"2cc83929b"; sys.path[:0]=[str(N/"tools/audit")]
from miniyaml import Ruleset
rs=Ruleset(N); T=N/"mods/cameo/rules/unified_balance.tsv"; units=[l.split("\t")[1] for l in T.read_text(encoding="utf-8").splitlines() if l.startswith("U\t")]; low={k.lower():k for k in rs.actors}; hp=[]
for u in units:
    if u not in low: continue
    r=rs.resolve(low[u]); 
    if r is None or not any(c.key=="Buildable" for c in r.children): continue
    h=next((c for c in r.children if c.key=="Health"),None); v=h and next((c.value for c in h.children if c.key=="HP"),None)
    if v: hp.append(int(v))
hit={"ra1_soviets_ak47conscript_rifle":(lambda h:560+h*28/10000,lambda h:4000+h*160/10000),"ra1_soviets_dragunovantimaterialsniper_dragunovsniper":(lambda h:207030+5*h*103/250000,lambda h:40000+5*h*20/250000),"hydraspit":(lambda h:18000.0,lambda h:8000.0)}
f={}
for w,(o,n) in hit.items(): q=[o(h)/n(h) for h in hp]; f[w]=st.fmean(q); print(w,"old hit / new hit over",len(hp),"units: mean %.4f, %.4f to %.4f"%(f[w],min(q),max(q)))
for p in (T,NUMBERS/"unified_balance.tsv"):
    b=p.read_bytes(); s=b.decode("utf-8-sig"); L=s.split("\n"); done=[]
    for i,l in enumerate(L):
        c=l.rstrip("\r").split("\t")
        if c[0]=="W" and c[1] in f: c[3]=str(round(int(c[3])*f[c[1]])); done.append((c[1],l.split("\t")[3],c[3])); L[i]="\t".join(c)+("\r" if l.endswith("\r") else "")
    s="\n".join(L); n=s.count("ra1_soviets_v1rockettruck"); s=s.replace("ra1_soviets_v1rockettruck","ra1_soviets_katyusha"); p.write_bytes((b"\xef\xbb\xbf" if b[:3]==b"\xef\xbb\xbf" else b"")+s.encode("utf-8")); print(p.name,done,"names",n)
for p in (N/"mods/cameo/rules/unified_balance.yaml",NUMBERS/"unified_balance.yaml"):
    b=p.read_bytes(); n=b.count(b"ra1_soviets_v1rockettruck"); p.write_bytes(b.replace(b"ra1_soviets_v1rockettruck",b"ra1_soviets_katyusha")); print(p.name,"names",n)
