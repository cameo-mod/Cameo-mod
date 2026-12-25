"""The fit's tools for step 3: the head of fit_tables.py (reference targets, today's damage, damage type and delivery of a weapon)."""
import collections,csv,json,math,pathlib,shutil,sys
import numpy as np
from where import HERE, IN, WORK, TREES
H=WORK/"layers"; T=HERE; SNAP=TREES/"e87c9d17"; sys.dont_write_bytecode=True
INV=H/"inv_copy"
if not INV.exists(): shutil.copytree(IN/"inventory_upstream_only",INV)
sys.argv=["fit_tables.py","--root",str(SNAP),"--inventory",str(INV),"--out",str(H/"unused.json")]
src=(T/"fit_tables.py").read_text(encoding="utf-8"); src=src[:src.index("# attackers: weapon with the class group")]
ns={"__file__":str(T/"fit_tables.py"),"__name__":"f"}; sys.path.insert(0,str(T)); exec(compile(src,"f","exec"),ns)
rs,S,parts,tg,hit,WP=ns["rs"],ns["S"],ns["parts"],ns["tg"],ns.get("hit") or ns["S"]["hit"],ns["WP"]
