import struct,sys,capstone
p=sys.argv[1]; d=open(p,'rb').read()
pe=struct.unpack_from('<I',d,0x3c)[0]; nsec=struct.unpack_from('<H',d,pe+6)[0]; osz=struct.unpack_from('<H',d,pe+20)[0]
opt=pe+24; base=struct.unpack_from('<I',d,opt+28)[0]; irva=struct.unpack_from('<I',d,opt+104)[0]
secs=[struct.unpack_from('<8sIIII',d,pe+24+osz+i*40) for i in range(nsec)]
def off(r):
    for n,vs,va,rs,ro in secs:
        if va<=r<va+max(vs,rs): return r-va+ro
iat={}
i=off(irva)
while True:
    oft,_,_,nm,ft=struct.unpack_from('<IIIII',d,i)
    if not nm: break
    o=off(nm); dll=d[o:d.index(b'\0',o)].decode(); t=off(oft or ft); k=0
    while True:
        v=struct.unpack_from('<I',d,t+4*k)[0]
        if not v: break
        name=('#%d'%(v&0xffff)) if v&0x80000000 else (lambda q:d[q+2:d.index(b'\0',q+2)].decode())(off(v))
        iat[base+ft+4*k]=dll+'!'+name; k+=1
    i+=20
md=capstone.Cs(capstone.CS_ARCH_X86,capstone.CS_MODE_32)
for a in sys.argv[2:]:
    a=int(a,16); ins=next(md.disasm(d[off(a-base):off(a-base)+8],a))
    tgt=int(ins.op_str.split('[')[1].split(']')[0],16) if '[' in ins.op_str else None
    print(hex(a),ins.mnemonic,ins.op_str,'->',iat.get(tgt))
