import re,sys
d=open(sys.argv[1],'rb').read(); pat=re.compile(sys.argv[2],re.I)
for m in re.finditer(rb'[\x20-\x7e]{4,}',d):
    s=m.group().decode()
    if pat.search(s): print('A',hex(m.start()),s)
for m in re.finditer(rb'(?:[\x20-\x7e]\x00){4,}',d):
    s=m.group().decode('utf-16le')
    if pat.search(s): print('W',hex(m.start()),s)
