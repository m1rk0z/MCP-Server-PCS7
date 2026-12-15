import struct,sys,re,capstone
p=sys.argv[1]; d=open(p,'rb').read()
pe=struct.unpack_from('<I',d,0x3c)[0]; nsec=struct.unpack_from('<H',d,pe+6)[0]; osz=struct.unpack_from('<H',d,pe+20)[0]
opt=pe+24; base=struct.unpack_from('<I',d,opt+28)[0]; erva=struct.unpack_from('<I',d,opt+96)[0]
secs=[struct.unpack_from('<8sIIII',d,pe+24+osz+i*40) for i in range(nsec)]
def off(r):
    for n,vs,va,rs,ro in secs:
        if va<=r<va+max(vs,rs): return r-va+ro
e=off(erva); nf,nn=struct.unpack_from('<II',d,e+20); af,an,ao=struct.unpack_from('<III',d,e+28)
exp={}
for i in range(nn):
    o=off(struct.unpack_from('<I',d,off(an)+4*i)[0]); nm=d[o:d.index(b'\0',o)].decode()
    ordi=struct.unpack_from('<H',d,off(ao)+2*i)[0]; exp[nm]=struct.unpack_from('<I',d,off(af)+4*ordi)[0]
md=capstone.Cs(capstone.CS_ARCH_X86,capstone.CS_MODE_32)
pat=re.compile(sys.argv[2])
for n in sorted(k for k in exp if pat.search(k)):
    r=exp[n]; mx=0; cnt=0
    for ins in md.disasm(d[off(r):off(r)+3000],base+r):
        for m in re.finditer(r'ebp \+ (0x[0-9a-f]+|\d+)\]',ins.op_str): mx=max(mx,int(m.group(1),0))
        cnt+=1
        if ins.mnemonic=='ret': break
    print(f"{n:45s} argbytes~{max(0,mx-4)}")
