import os,sys,re
pat=re.compile(sys.argv[1].encode())
roots=sys.argv[2:]
for r in roots:
  for dp,dn,fn in os.walk(r):
    for f in fn:
      if not f.lower().endswith(('.dll','.exe','.ocx')): continue
      p=os.path.join(dp,f)
      try: d=open(p,'rb').read()
      except Exception: continue
      m=sorted(set(x.decode('latin1') for x in pat.findall(d)))
      if m: print(p,'::',' '.join(m[:40]))
