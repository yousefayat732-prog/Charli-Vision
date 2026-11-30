"""Static PE direct-import inventory; not a full native vulnerability audit."""
import argparse,json,mmap,struct,ssl,sqlite3,sys
from pathlib import Path
def imports(path):
    with path.open("rb") as f,mmap.mmap(f.fileno(),0,access=mmap.ACCESS_READ) as b:
        def u16(o):return struct.unpack_from("<H",b,o)[0]
        def u32(o):return struct.unpack_from("<I",b,o)[0]
        def u64(o):return struct.unpack_from("<Q",b,o)[0]
        def cstr(o):
            end=b.find(b"\0",o,min(len(b),o+4096))
            if end<0:raise ValueError("Invalid PE string")
            return b[o:end].decode("ascii","replace")
        if b[:2]!=b"MZ":raise ValueError("Not PE")
        h=u32(0x3c)
        if b[h:h+4]!=b"PE\0\0":raise ValueError("Invalid PE")
        n=u16(h+6); size=u16(h+20); opt=h+24; magic=u16(opt)
        if magic not in (0x10b,0x20b) or n>96:raise ValueError("Unsupported PE")
        is64=magic==0x20b; width=8 if is64 else 4
        directory=opt+(112 if is64 else 96)
        sections=opt+size
        ranges=[]
        for i in range(n):
            pos=sections+i*40
            virtual_size,va,raw_size,raw=struct.unpack_from("<IIII",b,pos+8)
            ranges.append((va,raw_size,raw))
        def off(rva):
            for va,raw_size,raw in ranges:
                if va<=rva<va+raw_size:
                    o=raw+rva-va
                    if o>=len(b):raise ValueError("PE offset outside file")
                    return o
            if 0<rva<u32(opt+60) and rva<len(b):return rva
            raise ValueError("Unmapped PE RVA")
        result={}
        if directory+16>sections:return result
        rva,sz=struct.unpack_from("<II",b,directory+8)
        if not rva or not sz:return result
        descriptor=off(rva)
        for i in range(min(sz//20+1,4096)):
            lookup,timestamp,forward,name,iat=struct.unpack_from("<IIIII",b,descriptor+i*20)
            if not any((lookup,timestamp,forward,name,iat)):break
            dll=cstr(off(name))
            thunk=off(lookup or iat)
            names=[]
            for j in range(65536):
                entry=(u64 if is64 else u32)(thunk+j*width)
                if not entry:break
                if entry&(1<<(width*8-1)):names.append("#"+str(entry&65535))
                else:names.append(cstr(off(entry)+2))
            else:raise ValueError("Too many import thunks")
            result[dll]=names
        return result
def main():
    p=argparse.ArgumentParser(description=__doc__)
    p.add_argument("--root",type=Path,required=True)
    p.add_argument("--output",type=Path,required=True)
    args=p.parse_args()
    root=args.root.resolve(strict=True)
    rows=[]; errors=[]
    for base in (root/"python",root/"venv"):
        for path in base.rglob("*"):
            if not path.is_file() or path.suffix.lower() not in (".dll",".pyd",".exe"):continue
            if path.stat().st_size==0:continue
            try:
                imp=imports(path)
                matches={k:v for k,v in imp.items() if "ssl" in k.lower() or "crypto" in k.lower()}
                if matches:rows.append({"path":str(path.relative_to(root)),"direct_imports":matches})
            except Exception as exc:errors.append({"path":str(path.relative_to(root)),"error":str(exc)})
    context=ssl.create_default_context()
    result={"scope":"actual QA Python/venv direct PE imports; delayed, dynamic and static links not covered","openssl":ssl.OPENSSL_VERSION,"sqlite":sqlite3.sqlite_version,"default_crl_check":bool(context.verify_flags&(ssl.VERIFY_CRL_CHECK_LEAF|ssl.VERIFY_CRL_CHECK_CHAIN)),"hostname_validation":context.check_hostname,"tls_certificate_verification":context.verify_mode==ssl.CERT_REQUIRED,"direct_openssl_users":rows,"parse_errors":errors}
    args.output.write_text(json.dumps(result,indent=2),encoding="utf-8")
    print("DIRECT_IMPORT_USERS",len(rows),"PARSE_ERRORS",len(errors),"CRL_DEFAULT",result["default_crl_check"],flush=True)
    for row in rows:
        names=[n for ns in row["direct_imports"].values() for n in ns]
        flags=[n for n in names if any(t in n.lower() for t in ("quic","dane","cms_","pkcs7_","gcm_siv"))]
        print(row["path"],list(row["direct_imports"]),"relevant direct symbols",flags[:20],flush=True)
if __name__=="__main__":main()