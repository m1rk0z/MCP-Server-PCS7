import struct,sys,re,bisect
exec(open(sys.argv[0].replace('impx.py','xref.py')).read().split("tgt=sys.argv[1]")[0])
p=sys.argv[1]; pat=re.compile(sys.argv[2])
T=load(p); d=T['d']; base=T['base']; n,vs,va,rs,ro=T['text']
tg={a:nm for a,(dl,nm) in T['iat'].items() if pat.search(nm)}
thunks={}
for i in range(ro,ro+rs-6):
    if d[i]==0xFF and d[i+1]==0x25:
        g=struct.unpack_from('<I',d,i+2)[0]
        if g in tg: thunks[base+va+i-ro]=tg[g]
fstarts=sorted(T['exp'].values()); rev={v:k for k,v in T['exp'].items()}
for i in range(ro,ro+rs-6):
    a=base+va+i-ro; nm=None
    if d[i]==0xE8:
        t=(a+5+struct.unpack_from('<i',d,i+1)[0])&0xffffffff; nm=thunks.get(t)
    elif d[i]==0xFF and d[i+1]==0x15:
        nm=tg.get(struct.unpack_from('<I',d,i+2)[0])
    if nm:
        k=bisect.bisect_right(fstarts,a)-1
        print('%-34s @%x in %s+%x'%(nm,a,rev[fstarts[k]],a-fstarts[k]))
