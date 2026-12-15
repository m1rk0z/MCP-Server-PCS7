import sys,re
exec(open('calls.py').read().split("full='-v'")[0].replace("p=sys.argv[1]","p=sys.argv[1]"))
pat=re.compile(sys.argv[2])
for n,a in sorted(exp.items()):
    hits=set(); mxj=a
    for ins in md.disasm(d[off(a-base):off(a-base)+30000],a):
        s=ins.op_str
        if ins.mnemonic.startswith('j'):
            try: mxj=max(mxj,int(s,16))
            except: pass
        if ins.mnemonic=='call':
            try:
                t=res(int(s,16))
                if pat.search(t): hits.add(t)
            except: pass
        if ins.mnemonic=='ret' and ins.address>=mxj: break
    if hits: print(n,'->',' '.join(sorted(hits)))
