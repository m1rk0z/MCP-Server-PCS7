# jt.py dll bytetable jumptable count [base]
import sys,struct
sys.path.insert(0,__import__('os').path.dirname(__import__('os').path.abspath(__file__)))
from fd import PE
pe=PE(sys.argv[1]); bt=int(sys.argv[2],16); jt=int(sys.argv[3],16); n=int(sys.argv[4],0); b=int(sys.argv[5],0) if len(sys.argv)>5 else 0
for i in range(n):
    k=pe.d[pe.va2off(bt)+i] if bt else i
    print(hex(i+b), hex(struct.unpack_from('<I',pe.d,pe.va2off(jt)+4*k)[0]))
