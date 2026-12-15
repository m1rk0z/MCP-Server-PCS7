import sys,re,capstone,struct
sys.path.insert(0,__import__('os').path.dirname(__import__('os').path.abspath(__file__)))
from fd import PE
pe=PE(sys.argv[1]); pat=re.compile(sys.argv[2])
# linear sweep of .text
for n,vs,va,rs,ro in pe.secs:
    if not n.startswith(b'.text'): continue
    md=capstone.Cs(capstone.CS_ARCH_X86,capstone.CS_MODE_32); md.skipdata=True
    exps=sorted(pe.exp.items(),key=lambda x:x[1])
    import bisect; addrs=[a for _,a in exps]
    for i in md.disasm(pe.d[ro:ro+rs],pe.base+va):
        s='%s %s'%(i.mnemonic,i.op_str)
        if pat.search(s):
            k=bisect.bisect_right(addrs,i.address)-1
            print(hex(i.address),s,' <',exps[k][0] if k>=0 else '?')
