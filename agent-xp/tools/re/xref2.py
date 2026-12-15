import struct,sys,re,capstone
sys.argv=[sys.argv[0]]+sys.argv[1:]
exec(open(sys.argv[0].replace('xref2.py','xref.py')).read().split("tgt=sys.argv[1]")[0])
p=sys.argv[1]; pat=re.compile(sys.argv[2]); verbose='-v' in sys.argv
T=load(p); d=T['d']; base=T['base']
n,vs,va,rs,ro=T['text']
md=capstone.Cs(capstone.CS_ARCH_X86,capstone.CS_MODE_32)
tg={v:k for k,v in T['exp'].items() if pat.search(k)}
# also thunks? exports are direct here
fstarts=sorted(T['exp'].values())
import bisect
rev={v:k for k,v in T['exp'].items()}
for i in range(ro,ro+rs-5):
    if d[i]!=0xE8: continue
    a=base+va+(i-ro); t=(a+5+struct.unpack_from('<i',d,i+1)[0])&0xffffffff
    if t not in tg: continue
    nx=next(md.disasm(d[i+5:i+12],a+5),None)
    adj=nx.op_str if nx and nx.mnemonic=='add' else '-'
    k=bisect.bisect_right(fstarts,a)-1; fn=rev.get(fstarts[k],'?') if k>=0 else '?'
    print('%-40s call@%x add %-10s in %s'%(tg[t],a,adj,fn))
    if verbose:
        # try to sync disasm from a window back
        for back in range(60,20,-1):
            L=list(md.disasm(d[i-back:i+5],a-back))
            if L and L[-1].address==a:
                for y in L[-14:-1]: print('       ',y.mnemonic,y.op_str)
                break
