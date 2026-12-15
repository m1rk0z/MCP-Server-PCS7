import os,sys,re,struct
pat=re.compile(sys.argv[1])
def imps(p):
    d=open(p,'rb').read()
    if d[:2]!=b'MZ': return {}
    o=struct.unpack_from('<I',d,0x3c)[0]
    if d[o:o+4]!=b'PE\0\0': return {}
    nsec=struct.unpack_from('<H',d,o+6)[0]; osz=struct.unpack_from('<H',d,o+20)[0]
    opt=o+24; magic=struct.unpack_from('<H',d,opt)[0]
    if magic!=0x10b: return {}
    irva=struct.unpack_from('<I',d,opt+104)[0]
    secs=[struct.unpack_from('<8sIIII',d,o+24+osz+i*40) for i in range(nsec)]
    def off(r):
        for n,vs,va,rs,ro in secs:
            if va<=r<va+max(vs,rs): return r-va+ro
    cs=lambda q:d[q:d.index(b'\0',q)].decode('latin1')
    im={}
    if not irva: return im
    i=off(irva)
    while i is not None:
        oft,_,_,nm,ft=struct.unpack_from('<IIIII',d,i)
        if not nm: break
        dll=cs(off(nm)); t=off(oft or ft); k=0; L=[]
        while t is not None:
            v=struct.unpack_from('<I',d,t+4*k)[0]
            if not v: break
            if not v&0x80000000: L.append(cs(off(v)+2))
            k+=1
        im[dll.lower()]=L; i+=20
    return im
for r in sys.argv[2:]:
  for dp,dn,fn in os.walk(r):
    for f in fn:
      if not f.lower().endswith(('.dll','.exe','.ocx')): continue
      p=os.path.join(dp,f)
      try: im=imps(p)
      except Exception as e: continue
      hits=[dll+'!'+n for dll,L in im.items() for n in L if pat.search(n)]
      if hits: print(p,'::',' '.join(sorted(set(hits)))[:600])
