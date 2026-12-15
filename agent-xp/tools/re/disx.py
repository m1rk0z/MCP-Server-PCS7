import struct,sys,capstone
p=sys.argv[1]; names=sys.argv[2:]
d=open(p,'rb').read()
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
rev={v:k for k,v in exp.items()}
md=capstone.Cs(capstone.CS_ARCH_X86,capstone.CS_MODE_32)
for n in names:
    r=exp[n]; print('=====',n,hex(base+r))
    for k,ins in enumerate(md.disasm(d[off(r):off(r)+600],base+r)):
        print(hex(ins.address),ins.mnemonic,ins.op_str)
        if ins.mnemonic=='ret' or k>140: break
