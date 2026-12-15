import struct,sys
def exports(p):
    d=open(p,'rb').read()
    pe=struct.unpack_from('<I',d,0x3c)[0]; nsec=struct.unpack_from('<H',d,pe+6)[0]; osz=struct.unpack_from('<H',d,pe+20)[0]
    opt=pe+24; magic=struct.unpack_from('<H',d,opt)[0]; ddoff=opt+(96 if magic==0x10b else 112)
    erva=struct.unpack_from('<I',d,ddoff)[0]
    secs=[struct.unpack_from('<8sIIII',d,pe+24+osz+i*40) for i in range(nsec)]
    def off(r):
        for n,vs,va,rs,ro in secs:
            if va<=r<va+max(vs,rs): return r-va+ro
    if not erva: return []
    e=off(erva); n=struct.unpack_from('<I',d,e+24)[0]; names=off(struct.unpack_from('<I',d,e+32)[0])
    out=[]
    for i in range(n):
        o=off(struct.unpack_from('<I',d,names+4*i)[0]); out.append(d[o:d.index(b'\0',o)].decode())
    return out
for p in sys.argv[1:]:
    ex=exports(p); print('==',p.split('/')[-1],len(ex))
    for x in ex: print(x)
