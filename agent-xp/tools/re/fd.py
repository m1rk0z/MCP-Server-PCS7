# fd.py <dll> <export-name-or-0xaddr> ...  : recursive-descent disasm with annotations
import struct,sys,re,capstone,functools
class PE:
    def __init__(s,p):
        d=s.d=open(p,'rb').read()
        pe=struct.unpack_from('<I',d,0x3c)[0]; nsec=struct.unpack_from('<H',d,pe+6)[0]; osz=struct.unpack_from('<H',d,pe+20)[0]
        opt=pe+24; s.base=struct.unpack_from('<I',d,opt+28)[0]
        erva=struct.unpack_from('<I',d,opt+96)[0]; irva=struct.unpack_from('<I',d,opt+104)[0]
        s.secs=[struct.unpack_from('<8sIIII',d,pe+24+osz+i*40) for i in range(nsec)]
        s.exp={}
        if erva:
            e=s.off(erva); nf,nn=struct.unpack_from('<II',d,e+20); af,an,ao=struct.unpack_from('<III',d,e+28)
            for i in range(nn):
                o=s.off(struct.unpack_from('<I',d,s.off(an)+4*i)[0]); nm=d[o:d.index(b'\0',o)].decode()
                ordi=struct.unpack_from('<H',d,s.off(ao)+2*i)[0]; s.exp[nm]=s.base+struct.unpack_from('<I',d,s.off(af)+4*ordi)[0]
        s.rev={}
        for k,v in s.exp.items(): s.rev.setdefault(v,k)
        s.iat={}
        i=s.off(irva)
        while irva:
            oft,_,_,nm,ft=struct.unpack_from('<IIIII',d,i)
            if not nm: break
            o=s.off(nm); dll=d[o:d.index(b'\0',o)].decode(); t=s.off(oft or ft); k=0
            while True:
                v=struct.unpack_from('<I',d,t+4*k)[0]
                if not v: break
                name=('#%d'%(v&0xffff)) if v&0x80000000 else (lambda q:d[q+2:d.index(b'\0',q+2)].decode())(s.off(v))
                s.iat[s.base+ft+4*k]=dll.split('.')[0]+'!'+name; k+=1
            i+=20
        s.md=capstone.Cs(capstone.CS_ARCH_X86,capstone.CS_MODE_32)
    def off(s,r):
        for n,vs,va,rs,ro in s.secs:
            if va<=r<va+max(vs,rs): return r-va+ro
    def va2off(s,a):
        return s.off(a-s.base)
    def ins_at(s,a):
        o=s.va2off(a)
        return next(s.md.disasm(s.d[o:o+16],a),None)
    @functools.lru_cache(None)
    def name(s,a):
        if a in s.rev: return s.rev[a]
        i=s.ins_at(a)
        if i and i.mnemonic=='jmp' and '[' in i.op_str:
            m=re.search(r'\[(0x[0-9a-f]+)\]',i.op_str)
            if m and int(m.group(1),16) in s.iat: return s.iat[int(m.group(1),16)]
        if i and i.mnemonic=='jmp':
            try:
                t=int(i.op_str,16)
                if t in s.rev: return s.rev[t]
                return 'j_'+s.name(t) if s.name(t) else None
            except: pass
        return None
    def string(s,a):
        o=s.va2off(a)
        if o is None or o>=len(s.d): return None
        b=s.d[o:o+120]; z=b.find(b'\0')
        if z>=3 and all(32<=c<127 for c in b[:z]): return repr(b[:z].decode())
        # utf16
        try:
            u=b.decode('utf-16le',errors='ignore'); z=u.find('\0')
            if z>=3 and all(32<=ord(c)<127 for c in u[:z]): return 'L'+repr(u[:z])
        except: pass
        return None
    def func(s,start,maxins=4000):
        seen={}; work=[start]
        while work and len(seen)<maxins:
            a=work.pop()
            while a not in seen:
                o=s.va2off(a)
                if o is None: break
                i=next(s.md.disasm(s.d[o:o+16],a),None)
                if not i: break
                seen[a]=i
                m=i.mnemonic
                if m=='ret': break
                if m.startswith('j'):
                    try: work.append(int(i.op_str,16))
                    except:
                        mm=re.search(r'\*4 \+ (0x[0-9a-f]+)\]',i.op_str)
                        if mm:
                            t=int(mm.group(1),16); k=0
                            while k<256:
                                o2=s.va2off(t+4*k); v=struct.unpack_from('<I',s.d,o2)[0]
                                if not (start<=v<start+0x20000): break
                                work.append(v); k+=1
                    if m=='jmp': break
                a=i.address+i.size
        return [seen[k] for k in sorted(seen)]
    def show(s,start):
        out=[]
        for i in s.func(start):
            ann=''
            if i.mnemonic=='call':
                try:
                    t=int(i.op_str,16); n=s.name(t); ann=n or 'sub_%x'%t
                except:
                    m=re.search(r'\[(0x[0-9a-f]+)\]',i.op_str)
                    if m: ann=s.iat.get(int(m.group(1),16),'')
            else:
                for m in re.finditer(r'0x[0-9a-f]{8}',i.op_str):
                    v=int(m.group(0),16); st=s.string(v)
                    if st: ann+=' '+st
                    elif int(m.group(0),16) in s.iat: ann+=' '+s.iat[v]
            out.append('%08x  %-6s %s%s'%(i.address,i.mnemonic,i.op_str,('   ; '+ann) if ann else ''))
        return out
if __name__=='__main__':
    pe=PE(sys.argv[1])
    for n in sys.argv[2:]:
        a=int(n,16) if n.startswith('0x') else pe.exp[n]
        print('=====',n,hex(a))
        print('\n'.join(pe.show(a)))
