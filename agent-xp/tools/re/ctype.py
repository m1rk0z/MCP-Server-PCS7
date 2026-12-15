import struct,sys,bisect
exec(open(sys.argv[0].replace('ctype.py','xref.py')).read().split("tgt=sys.argv[1]")[0])
T=load(sys.argv[1]); d=T['d']; base=T['base']; n,vs,va,rs,ro=T['text']
tgt=int(sys.argv[2],16)
fst=sorted(T['exp'].values()); rev={v:k for k,v in T['exp'].items()}
res={}
for i in range(ro,ro+rs-5):
    if d[i]!=0xE8: continue
    a=base+va+i-ro
    if (a+5+struct.unpack_from('<i',d,i+1)[0])&0xffffffff!=tgt: continue
    # find 'push imm8' 4th-arg: scan back for 6A xx within 40 bytes, take the pushes order: arg4 is 4th push from call
    w=d[i-48:i]
    import capstone
    md=capstone.Cs(capstone.CS_ARCH_X86,capstone.CS_MODE_32)
    for back in range(48,10,-1):
        L=list(md.disasm(d[i-back:i+5],a-back))
        if L and L[-1].address==a: break
    pushes=[x.op_str for x in L if x.mnemonic=='push']
    ty=pushes[-4] if len(pushes)>=4 else '?'
    k=bisect.bisect_right(fst,a)-1
    res.setdefault(ty,set()).add(rev[fst[k]])
for k in sorted(res): print(k, sorted(res[k])[:8])
