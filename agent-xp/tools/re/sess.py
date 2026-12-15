import sys,re
exec(open(sys.argv[0].replace('sess.py','fa.py')).read().split("for a in args:")[0].replace("p=sys.argv[1]; args=sys.argv[2:]","p=sys.argv[1]; args=[]"))
pat=re.compile(sys.argv[2])
for n in sorted(k for k in exp if pat.search(k)):
    L=func(exp[n]); so=None
    for i in range(len(L)-2):
        a,b,c=L[i],L[i+1],L[i+2]
        m=re.match(r'(e\wx), dword ptr \[ebp \+ (0x[0-9a-f]+)\]',a.op_str)
        if a.mnemonic=='mov' and m and b.mnemonic=='and' and b.op_str.endswith('0xffff') and c.mnemonic=='cmp' and c.op_str.endswith('0xffff'):
            so=int(m.group(2),16); break
    print('%-36s session@%s  slots_before=%s'%(n, hex(so) if so else '?', (so-8)//4 if so else '?'))
