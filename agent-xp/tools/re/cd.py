# compact disasm: collapses rms_ResultSet / rms_ErrorIdGet boilerplate
import sys,re
sys.path.insert(0,__import__('os').path.dirname(__import__('os').path.abspath(__file__)))
from fd import PE
pe=PE(sys.argv[1])
for n in sys.argv[2:]:
    a=int(n,16) if n.startswith('0x') else pe.exp[n]
    L=pe.show(a); out=[]; i=0
    print('=====',n,hex(a),len(L),'ins')
    while i<len(L):
        l=L[i]
        if 'rms_ResultSet' in l and len(out)>=5 and all(' push ' in x for x in out[-4:]):
            # previous 5: lea, push, push mod, push n, push code
            codes=[x.split('push',1)[1].strip() for x in out[-3:]]
            out=out[:-5]; out.append('%s  RESULT(err=%s,loc=%s)'%(l[:8],codes[2],codes[1])); i+=2; continue
        if 'rms_ErrorIdGet' in l and len(out)>=4 and ' push ' in out[-1]:
            out=out[:-4]; out.append(l[:8]+'  eax=ErrId(last)'); i+=2; continue
        out.append(l); i+=1
    print('\n'.join(out))
