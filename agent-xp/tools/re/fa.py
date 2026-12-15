import struct,sys,re,capstone
# usage: fa.py dll [-c] name_or_hexaddr...
#  -c compact: only calls (with reconstructed pushed args), arg accesses, cmps, string refs
p=sys.argv[1]; args=sys.argv[2:]
compact='-c' in args; args=[a for a in args if a!='-c']
d=open(p,'rb').read()
pe=struct.unpack_from('<I',d,0x3c)[0]; nsec=struct.unpack_from('<H',d,pe+6)[0]; osz=struct.unpack_from('<H',d,pe+20)[0]
opt=pe+24; base=struct.unpack_from('<I',d,opt+28)[0]; erva=struct.unpack_from('<I',d,opt+96)[0]; irva=struct.unpack_from('<I',d,opt+104)[0]
secs=[struct.unpack_from('<8sIIII',d,pe+24+osz+i*40) for i in range(nsec)]
def off(r):
    for n,vs,va,rs,ro in secs:
        if va<=r<va+max(vs,rs): return r-va+ro
def rd(va,n): o=off(va-base); return d[o:o+n] if o is not None else b''
e=off(erva); nf,nn=struct.unpack_from('<II',d,e+20); af,an,ao=struct.unpack_from('<III',d,e+28)
exp={}
for i in range(nn):
    o=off(struct.unpack_from('<I',d,off(an)+4*i)[0]); nm=d[o:d.index(b'\0',o)].decode()
    ordi=struct.unpack_from('<H',d,off(ao)+2*i)[0]; exp[nm]=base+struct.unpack_from('<I',d,off(af)+4*ordi)[0]
rev={}
for k,v in exp.items(): rev.setdefault(v,k)
iat={}
i=off(irva)
while True:
    oft,_,_,nm,ft=struct.unpack_from('<IIIII',d,i)
    if not nm: break
    o=off(nm); dll=d[o:d.index(b'\0',o)].decode().split('.')[0]; t=off(oft or ft); k=0
    while True:
        v=struct.unpack_from('<I',d,t+4*k)[0]
        if not v: break
        name=('#%d'%(v&0xffff)) if v&0x80000000 else (lambda q:d[q+2:d.index(b'\0',q+2)].decode())(off(v))
        iat[base+ft+4*k]=dll+'!'+name; k+=1
    i+=20
md=capstone.Cs(capstone.CS_ARCH_X86,capstone.CS_MODE_32); md.detail=False
def ins_at(a):
    b=rd(a,16)
    for x in md.disasm(b,a): return x
def callname(t):
    if t in rev: return rev[t]
    x=ins_at(t)
    if x and x.mnemonic=='jmp' and x.op_str.startswith('dword ptr [0x'):
        g=int(x.op_str[11:-1],16); return iat.get(g,'?iat%x'%g)
    return 'sub_%x'%t
def cstr(a):
    b=rd(a,80)
    if not b: return None
    z=b.split(b'\0')[0]
    if len(z)>=3 and all(32<=c<127 for c in z): return z.decode()
    return None
def func(start):
    seen={}; work=[start]
    while work:
        a=work.pop()
        while a not in seen:
            x=ins_at(a)
            if x is None: break
            seen[a]=x; m=x.mnemonic
            if m=='ret': break
            if m=='jmp':
                if x.op_str.startswith('0x'): a=int(x.op_str,16); continue
                mm=re.match(r'dword ptr \[(\w+)\*4 \+ (0x[0-9a-f]+)\]',x.op_str)
                if mm:
                    tb=int(mm.group(2),16)
                    # find bound: previous cmp
                    n=64
                    for j in range(n):
                        t=struct.unpack('<I',rd(tb+4*j,4))[0]
                        if not (start<=t<start+0x8000): break
                        work.append(t)
                break
            if m.startswith('j') and x.op_str.startswith('0x'):
                work.append(int(x.op_str,16))
            if m=='call' and x.op_str.startswith('0x'):
                n=callname(int(x.op_str,16))
                if 'ExitProcess' in n or '_CxxThrow' in n: break
            a=x.address+x.size
    return [seen[k] for k in sorted(seen)]
for a in args:
    st=exp[a] if a in exp else int(a,16)
    L=func(st)
    print('=====',a,hex(st),'n=',len(L))
    pushes=[]; regdef={}
    argsused=set()
    skip_after_err=0
    for x in L:
        s=x.op_str; m=x.mnemonic
        for mm in re.finditer(r'ebp \+ (0x[0-9a-f]+|\d+)\]',s): argsused.add(int(mm.group(1),0))
        ann=''
        for mm in re.finditer(r'0x1[0-9a-f]{7}',s):
            v=int(mm.group(0),16); c=cstr(v)
            if c: ann+=' ; "%s"'%c
        if m=='call':
            if s.startswith('0x'): n=callname(int(s,16))
            elif s.startswith('dword ptr [0x'): n=iat.get(int(s[11:-1],16),s)
            else: n=s
            pushes_r=list(reversed(pushes)); pushes=[]; regdef={}
            if 'rms_ResultSet' in n:
                print('%x  RESULT code=%s loc=%s'%(x.address,pushes_r[0] if pushes_r else '?',pushes_r[1] if len(pushes_r)>1 else '?'))
                continue
            if 'rms_ErrorIdGet' in n: continue
            print('%x  CALL %s(%s)'%(x.address,n,', '.join(pushes_r)))
            continue
        if m=='push':
            v=s
            r=s.split()[0] if s else s
            if r in regdef: v=regdef[r]
            pushes.append(v+ann); continue
        if m in('mov','lea','movzx','movsx') and ',' in s:
            dst,src=[t.strip() for t in s.split(',',1)]
            full={'ax':'eax','cx':'ecx','dx':'edx','al':'eax','cl':'ecx','dl':'edx'}.get(dst,dst)
            if full in('eax','ebx','ecx','edx','esi','edi'):
                if src in regdef: src=regdef[src]
                regdef[full]=('&' if m=='lea' else '')+src
        elif m=='xor' and s.split(',')[0]==s.split(',')[-1].strip():
            regdef[s.split(',')[0]]='0'
        else:
            regdef.pop(s.split(',')[0].strip(),None)
        if m=='add' and s.startswith('esp'): continue
        if m=='jmp' and '*4 +' in s:
            tb=int(re.search(r'(0x[0-9a-f]+)\]',s).group(1),16); cs=[]
            for j in range(64):
                t=struct.unpack('<I',rd(tb+4*j,4))[0]
                if not (st<=t<st+0x8000): break
                cs.append('%d:%x'%(j,t))
            print('%x  SWITCH %s'%(x.address,' '.join(cs))); continue
        if m=='jmp' and s.startswith('0x') and compact: continue
        if compact and not ('ebp +' in s or m in('cmp','ret') or ann or (m=='jmp' and '*4' in s)): continue
        print('%x  %s %s%s'%(x.address,m,s,ann))
    print('  args used (ebp+):',sorted(hex(v) for v in argsused if v>=8))
