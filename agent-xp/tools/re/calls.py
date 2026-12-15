import struct,sys,capstone,re
p=sys.argv[1]; d=open(p,'rb').read()
pe=struct.unpack_from('<I',d,0x3c)[0]; nsec=struct.unpack_from('<H',d,pe+6)[0]; osz=struct.unpack_from('<H',d,pe+20)[0]
opt=pe+24; base=struct.unpack_from('<I',d,opt+28)[0]; erva=struct.unpack_from('<I',d,opt+96)[0]; irva=struct.unpack_from('<I',d,opt+104)[0]
secs=[struct.unpack_from('<8sIIII',d,pe+24+osz+i*40) for i in range(nsec)]
def off(r):
    for n,vs,va,rs,ro in secs:
        if va<=r<va+max(vs,rs): return r-va+ro
e=off(erva); nf,nn=struct.unpack_from('<II',d,e+20); af,an,ao=struct.unpack_from('<III',d,e+28)
exp={}
for i in range(nn):
    o=off(struct.unpack_from('<I',d,off(an)+4*i)[0]); nm=d[o:d.index(b'\0',o)].decode()
    ordi=struct.unpack_from('<H',d,off(ao)+2*i)[0]; exp[nm]=base+struct.unpack_from('<I',d,off(af)+4*ordi)[0]
rev={v:k for k,v in exp.items()}
iat={}; i=off(irva)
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
def res(a):
    if a in rev: return rev[a]
    o=off(a-base)
    if o is None: return hex(a)
    ins=next(md.disasm(d[o:o+8],a),None)
    if ins and ins.mnemonic=='jmp' and '[' in ins.op_str:
        t=int(ins.op_str.split('[')[1].split(']')[0],16); return iat.get(t,hex(t))
    if ins and ins.mnemonic=='jmp':
        try: return res(int(ins.op_str,16))
        except: pass
    return hex(a)
def strat(a):
    o=off(a-base)
    if o is None: return None
    m=re.match(rb'[\x20-\x7e]{3,}\0',d[o:o+200])
    if m: return '"'+m.group()[:-1].decode()+'"'
    m=re.match(rb'(?:[\x20-\x7e]\0){3,}\0\0',d[o:o+400])
    if m: return 'L"'+m.group()[:-2].decode('utf-16le')+'"'
full='-v' in sys.argv
for n in [x for x in sys.argv[2:] if x!='-v']:
    a=exp[n]; print('=====',n,hex(a)); mxj=a; 
    for ins in md.disasm(d[off(a-base):off(a-base)+20000],a):
        s=ins.op_str
        if ins.mnemonic.startswith('j'):
            try: mxj=max(mxj,int(s,16))
            except: pass
        if ins.mnemonic=='call':
            try: print('  ',hex(ins.address),'call',res(int(s,16)))
            except: print('  ',hex(ins.address),'call',s)
        elif ins.mnemonic=='push' and s.startswith('0x') and int(s,16)>base:
            print('  ',hex(ins.address),'push',s,strat(int(s,16)) or '')
        elif full: print('  ',hex(ins.address),ins.mnemonic,s)
        if ins.mnemonic=='ret' and ins.address>=mxj: break
