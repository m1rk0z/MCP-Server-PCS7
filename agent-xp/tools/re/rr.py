# rr.py dll func lo hi : raw annotated lines of func between addresses
import sys
sys.path.insert(0,__import__('os').path.dirname(__import__('os').path.abspath(__file__)))
from fd import PE
pe=PE(sys.argv[1]); n=sys.argv[2]
a=int(n,16) if n.startswith('0x') else pe.exp[n]
lo,hi=int(sys.argv[3],16),int(sys.argv[4],16)
for l in pe.show(a):
    if lo<=int(l[:8],16)<=hi: print(l)
