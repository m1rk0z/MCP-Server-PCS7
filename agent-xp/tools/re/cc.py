# call-centric compact disasm
import sys,re
sys.path.insert(0,__import__('os').path.dirname(__import__('os').path.abspath(__file__)))
from fd import PE
R32={'ax':'eax','cx':'ecx','dx':'edx','bx':'ebx','si':'esi','di':'edi','al':'eax','cl':'ecx','dl':'edx','bl':'ebx'}
def norm(r): return R32.get(r,r)
def fmt(x):
    x=x.replace('dword ptr ','').replace('word ptr ','w:').replace('byte ptr ','b:')
    x=re.sub(r'\[ebp \+ (0x[0-9a-f]+|\d+)\]',lambda m:'ARG%d'%((int(m.group(1),0)-8)//4) if int(m.group(1),0)>=8 else m.group(0),x)
    x=re.sub(r'\[ebp - (0x[0-9a-f]+|\d+)\]',lambda m:'L%x'%int(m.group(1),0),x)
    return x
def run(pe,a):
    L=pe.func(a); out=[]; defs={}; pend=[]; pushes=[]
    for i in L:
        m=i.mnemonic; ops=i.op_str
        if m in('mov','lea','movzx','movsx') and ',' in ops:
            dst,src=[t.strip() for t in ops.split(',',1)]
            if dst in R32 or dst in R32.values():
                s=fmt(src)
                if m=='lea': s='&'+s
                defs[norm(dst)]=(s,len(out)); out.append('%08x  %s %s'%(i.address,m,fmt(ops))); continue
        if m=='push':
            r=norm(ops)
            if r in defs:
                s,idx=defs.pop(r); out[idx]=None; pushes.append(s)
            else: pushes.append(fmt(ops))
            continue
        if m=='call':
            try: t=int(ops,16); n=pe.name(t) or 'sub_%x'%t
            except:
                mm=re.search(r'\[(0x[0-9a-f]+)\]',ops); n=pe.iat.get(int(mm.group(1),16),ops) if mm else ops
            args=[]
            for p in reversed(pushes):
                try:
                    v=int(p,16); st=pe.string(v)
                    if st: p+='='+st
                except: pass
                args.append(p)
            out.append('%08x  CALL %s(%s)'%(i.address,n.split('!')[-1],', '.join(args))); pushes=[]; defs={}; continue
        if m=='add' and ops.startswith('esp'): continue
        if pushes:
            out.append('          [pending pushes: %s]'%pushes); pushes=[]
        if m.startswith('j') or m=='ret': defs={}
        out.append('%08x  %s %s'%(i.address,m,fmt(ops)))
    txt=[l for l in out if l]
    # collapse result boilerplate
    res=[]
    for l in txt:
        if 'CALL rms_ErrorIdGet' in l: l=l[:10]+'eax=ErrId(..)'
        mm=re.search(r'CALL rms_ResultSet\(([^,]+), 0x10c00|CALL rms_ResultSet\(([^,]+), ([^,]+), ([^,]+), ',l)
        if 'CALL rms_ResultSet' in l:
            a=l.split('(',1)[1].rstrip(')').split(', ')
            l=l[:10]+'RESULT err=%s loc=%s'%(a[0],a[2] if len(a)>2 else '?')
        if re.search(r'mov (L4|L8|Lc|L28|L24), e[ad]x$',l): continue
        if re.match(r'^\w+  jmp 0x',l) and res and re.match(r'^\w+  jmp 0x',res[-1]) : pass
        res.append(l)
    return res
if __name__=='__main__':
    pe=PE(sys.argv[1])
    for n in sys.argv[2:]:
        a=int(n,16) if n.startswith('0x') else pe.exp[n]
        r=run(pe,a); print('=====',n,hex(a),len(r)); print('\n'.join(r))
