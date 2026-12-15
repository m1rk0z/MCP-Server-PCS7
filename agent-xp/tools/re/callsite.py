import sys,re
src=open('calls.py').read().split("full='-v'")[0]
exec(src)
target=sys.argv[2]; before=int(sys.argv[3]) if len(sys.argv)>3 else 30
# find text section
for n,vs,va,rs,ro in secs:
    if n.startswith(b'.text'): tva,tsz,tro=va,vs,ro
md.skipdata=True
code=d[tro:tro+tsz]
ins_list=list(md.disasm(code,base+tva))
for i,ins in enumerate(ins_list):
    if ins.mnemonic=='call':
        try: t=res(int(ins.op_str,16))
        except: 
            t=''
            if '[' in ins.op_str:
                try: t=iat.get(int(ins.op_str.split('[')[1].split(']')[0],16),'')
                except: pass
        if target in t:
            print('==== callsite',hex(ins.address))
            for j in ins_list[max(0,i-before):i+3]:
                extra=''
                for m in re.finditer(r'0x[0-9a-f]{7,8}',j.op_str):
                    v=int(m.group(),16); s=strat(v)
                    if s: extra+=' '+s
                    elif j.mnemonic=='call': extra+=' '+res(v)
                print('  ',hex(j.address),j.mnemonic,j.op_str,extra)
