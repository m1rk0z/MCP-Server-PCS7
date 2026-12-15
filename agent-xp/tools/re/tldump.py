import pythoncom,sys
VT={2:'short',3:'long',4:'float',5:'double',6:'CY',7:'DATE',8:'BSTR',9:'IDispatch*',10:'SCODE',11:'VARIANT_BOOL',12:'VARIANT',13:'IUnknown*',16:'char',17:'byte',18:'ushort',19:'ulong',20:'int64',21:'uint64',22:'int',23:'uint',24:'void',25:'HRESULT',26:'PTR',27:'SAFEARRAY',28:'CARRAY',29:'USERDEF',30:'LPSTR',31:'LPWSTR'}
TK=['ENUM','RECORD','MODULE','INTERFACE','DISPATCH','COCLASS','ALIAS','UNION']
def tdesc(ti,td):
    if isinstance(td,int): return VT.get(td,str(td))
    vt,sub=td
    if vt==26: return tdesc(ti,sub)+'*'
    if vt==27: return 'SAFEARRAY('+tdesc(ti,sub)+')'
    if vt==29:
        try: return ti.GetRefTypeInfo(sub).GetDocumentation(-1)[0]
        except Exception: return 'USERDEF'
    return VT.get(vt,str(vt))
def dump(path,filt=None):
    try: tl=pythoncom.LoadTypeLib(path)
    except Exception as e:
        print('#### LOADFAIL',path,e); return
    la=tl.GetLibAttr(); print('#### TYPELIB',path,tl.GetDocumentation(-1)[0],la[0],'v%d.%d'%(la[3],la[4]),'|',tl.GetDocumentation(-1)[1])
    for i in range(tl.GetTypeInfoCount()):
        ti=tl.GetTypeInfo(i); ta=ti.GetTypeAttr(); nm,doc=ti.GetDocumentation(-1)[:2]
        k=TK[ta.typekind]
        if filt and not any(f.lower() in nm.lower() for f in filt): continue
        print('\n== %s %s %s %s'%(k,nm,ta.iid,('// '+doc) if doc else ''))
        if k=='COCLASS':
            for j in range(ta.cImplTypes):
                r=ti.GetRefTypeOfImplType(j); print('   implements',ti.GetRefTypeInfo(r).GetDocumentation(-1)[0],'flags',ti.GetImplTypeFlags(j))
            continue
        if k in('INTERFACE','DISPATCH') and ta.cImplTypes:
            try: print('   base',ti.GetRefTypeInfo(ti.GetRefTypeOfImplType(0)).GetDocumentation(-1)[0])
            except Exception: pass
        for j in range(ta.cVars):
            vd=ti.GetVarDesc(j); n=ti.GetNames(vd.memid)[0]
            val=vd.value if k in ('ENUM','MODULE') else ''
            print('   var',n,'=',val, tdesc(ti,vd.elemdescVar[0]) if k!='ENUM' else '')
        for j in range(ta.cFuncs):
            fd=ti.GetFuncDesc(j); names=ti.GetNames(fd.memid)
            if names[0] in('QueryInterface','AddRef','Release','GetTypeInfoCount','GetTypeInfo','GetIDsOfNames','Invoke'): continue
            ik={1:'',2:'propget ',4:'propput ',8:'propputref '}.get(fd.invkind,'')
            ps=[]
            for p in range(len(fd.args)):
                ed=fd.args[p]; fl=ed[1]; f=[]
                if fl&1: f.append('in')
                if fl&2: f.append('out')
                if fl&8: f.append('retval')
                if fl&16: f.append('opt')
                pn=names[p+1] if p+1<len(names) else 'p%d'%p
                ps.append('[%s] %s %s'%(','.join(f),tdesc(ti,ed[0]),pn))
            print('   %s%s %s(%s) id=%d'%(ik,tdesc(ti,fd.rettype[0]),names[0],', '.join(ps),fd.memid))
for p in sys.argv[1:]: dump(p)
