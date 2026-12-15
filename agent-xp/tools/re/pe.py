import struct,sys
def pe(p):
    d=open(p,'rb').read()
    o=struct.unpack_from('<I',d,0x3c)[0]; nsec=struct.unpack_from('<H',d,o+6)[0]; osz=struct.unpack_from('<H',d,o+20)[0]
    opt=o+24; magic=struct.unpack_from('<H',d,opt)[0]; dd=opt+(96 if magic==0x10b else 112)
    erva=struct.unpack_from('<I',d,dd)[0]; irva=struct.unpack_from('<I',d,dd+8)[0]; clr=struct.unpack_from('<I',d,dd+14*8)[0]
    secs=[struct.unpack_from('<8sIIII',d,o+24+osz+i*40) for i in range(nsec)]
    def off(r):
        for n,vs,va,rs,ro in secs:
            if va<=r<va+max(vs,rs): return r-va+ro
    cs=lambda q:d[q:d.index(b'\0',q)].decode('latin1')
    ex=[]
    if erva:
        e=off(erva); nf,nn=struct.unpack_from('<II',d,e+20); af,an,ao=struct.unpack_from('<III',d,e+28)
        ex=[cs(off(struct.unpack_from('<I',d,off(an)+4*i)[0])) for i in range(nn)]
    im={}
    if irva:
        i=off(irva)
        while True:
            oft,_,_,nm,ft=struct.unpack_from('<IIIII',d,i)
            if not nm: break
            dll=cs(off(nm)); t=off(oft or ft); k=0; L=[]
            while True:
                v=struct.unpack_from('<I',d,t+4*k)[0]
                if not v: break
                L.append(('#%d'%(v&0xffff)) if v&0x80000000 else cs(off(v)+2)); k+=1
            im[dll]=L; i+=20
    return ex,im,clr
for p in sys.argv[1:]:
    ex,im,clr=pe(p); print('#####',p,'CLR' if clr else '')
    print('EXPORTS:',' '.join(ex))
    for k,v in im.items(): print('  IMP',k,':',' '.join(v) if len(v)<80 else ' '.join(v[:80])+' ...')
