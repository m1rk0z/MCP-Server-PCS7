import winreg as W, re, sys
pat=re.compile(sys.argv[1],re.I)
F32=W.KEY_READ|W.KEY_WOW64_32KEY; F64=W.KEY_READ|W.KEY_WOW64_64KEY
def subkeys(h,path,fl):
    try: k=W.OpenKey(h,path,0,fl)
    except OSError: return []
    out=[];i=0
    while True:
        try: out.append(W.EnumKey(k,i)); i+=1
        except OSError: break
    return out
def val(h,path,name='',fl=F32):
    try:
        k=W.OpenKey(h,path,0,fl); return W.QueryValueEx(k,name)[0]
    except OSError: return None
HK=W.HKEY_CLASSES_ROOT
print('### TYPELIBS')
for fl,tag in ((F32,'32'),(F64,'64')):
  for g in subkeys(HK,'TypeLib',fl):
    for v in subkeys(HK,'TypeLib\\'+g,fl):
        nm=val(HK,'TypeLib\\%s\\%s'%(g,v),'',fl) or ''
        paths=[]
        for lc in subkeys(HK,'TypeLib\\%s\\%s'%(g,v),fl):
            for pl in subkeys(HK,'TypeLib\\%s\\%s\\%s'%(g,v,lc),fl):
                p=val(HK,'TypeLib\\%s\\%s\\%s\\%s'%(g,v,lc,pl),'',fl)
                if p: paths.append(pl+':'+p)
        s=' | '.join([nm]+paths)
        if pat.search(s): print(tag,g,v,s)
print('### PROGIDS')
seen=set()
for fl,tag in ((F32,'32'),(F64,'64')):
  for c in subkeys(HK,'CLSID',fl):
    pid=val(HK,'CLSID\\%s\\ProgID'%c,'',fl) or ''
    nm=val(HK,'CLSID\\%s'%c,'',fl) or ''
    srv=val(HK,'CLSID\\%s\\LocalServer32'%c,'',fl) or val(HK,'CLSID\\%s\\InprocServer32'%c,'',fl) or ''
    s='%s | %s | %s'%(pid,nm,srv)
    if pat.search(s) and (c,s) not in seen:
        seen.add((c,s)); print(tag,c,s)
