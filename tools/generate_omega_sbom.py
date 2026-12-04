"""Generate scoped CycloneDX inventory for actual QA runtime and locked packages.

Not a complete final self-contained release SBOM or a license/security clearance.
"""
import argparse,base64,datetime,hashlib,importlib.metadata as md,json,os,re,ssl,sqlite3,subprocess,sys,uuid,xml.etree.ElementTree as ET,zipfile
from pathlib import Path
ROOT=Path(__file__).resolve().parents[1]
def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--dotnet",type=Path,required=True)
    parser.add_argument("--runtime",type=Path,required=True)
    parser.add_argument("--candidate",type=Path,required=True)
    parser.add_argument("--gpu-runtime",type=Path,required=True)
    parser.add_argument("--output",type=Path,required=True)
    args=parser.parse_args()
    out=args.output.resolve();out.mkdir(parents=True,exist_ok=False)
    dotnet=args.dotnet.resolve(strict=True)
    logs=out/"nuget-verify";logs.mkdir()
    runtime=args.runtime.resolve(strict=True);candidate=args.candidate.resolve(strict=True);gpu=args.gpu_runtime.resolve(strict=True)
    components=[];issues=[];native=[]
    def hashfile(path,algorithm="sha256"):
        with path.open("rb") as f:return hashlib.file_digest(f,algorithm).hexdigest()
    def component(name,version,kind="library",**extra):
        c={"type":kind,"name":name,"version":str(version),"bom-ref":kind+":"+name+":"+str(version),**extra};components.append(c);return c
    def prop(name,value):return {"name":name,"value":str(value)}
    for dist in sorted(md.distributions(),key=lambda x:x.metadata["Name"].lower()):
        name=dist.metadata["Name"];version=dist.version
        lic=dist.metadata.get("License-Expression") or dist.metadata.get("License") or ""
        if len(lic)>200:lic="See installed license file"
        files=dist.metadata.get_all("License-File") or []
        extra={"purl":"pkg:pypi/"+name.lower()+"@"+version,"properties":[prop("charli:license-files",",".join(files))]}
        if lic:extra["licenses"]=[{"license":{"name":lic}}]
        else:issues.append("Python distribution license metadata missing: "+name)
        component(name,version,**extra)
    lock=json.loads((ROOT/"packages.lock.json").read_text(encoding="utf-8-sig"))
    seen=set()
    nuget=Path(os.environ["USERPROFILE"])/".nuget"/"packages"
    for target,pkgs in lock["dependencies"].items():
        for name,entry in pkgs.items():
            version=entry.get("resolved")
            if not version or (name,version) in seen:continue
            seen.add((name,version))
            sha=base64.b64decode(entry["contentHash"]).hex()
            package=nuget/name.lower()/version/(name.lower()+"."+version+".nupkg")
            extra={"purl":"pkg:nuget/"+name+"@"+version,"properties":[prop("charli:source","packages.lock.json"),prop("charli:scope",target),prop("charli:nuget-content-sha512",sha)]}
            if package.is_file():
                raw=hashfile(package,"sha512")
                extra["hashes"]=[{"alg":"SHA-512","content":raw}]
                # NuGet contentHash excludes package signature metadata; do not
                # compare it to the raw signed ZIP digest.
                if raw!=sha:
                    result=subprocess.run([str(dotnet),"nuget","verify",str(package),"--all"],capture_output=True,timeout=90)
                    (logs/(name+"-"+version+".txt")).write_bytes(result.stdout+result.stderr)
                    if result.returncode!=0 or entry["contentHash"].encode() not in result.stdout:
                        raise ValueError("NuGet content hash/signature not verified: "+name)
                    extra["properties"].append(prop("charli:nuget-verification","SDK signature and content hash verified"))
                else:extra["properties"].append(prop("charli:nuget-verification","raw archive matches locked content hash"))
                with zipfile.ZipFile(package) as z:
                    manifest=next((x for x in z.namelist() if x.lower().endswith(".nuspec")),None)
                    if manifest:
                        node=ET.fromstring(z.read(manifest))
                        def find(tag):return next((x for x in node.iter() if x.tag.rsplit("}",1)[-1]==tag),None)
                        lic=find("license")
                        if lic is not None and lic.text:
                            extra["licenses"]=[{"license":{"name":lic.text}}]
                            extra["properties"].append(prop("charli:license-metadata-type",lic.attrib.get("type","")))
                        else:
                            legacy=find("licenseUrl")
                            if legacy is not None and legacy.text:extra["properties"].append(prop("charli:license-url",legacy.text))
                            issues.append("NuGet explicit license expression/file needs review: "+name)
                        repo=find("repository")
                        if repo is not None and repo.attrib.get("url"):extra["externalReferences"]=[{"type":"vcs","url":repo.attrib["url"]}]
            else:issues.append("NuGet archive absent from local cache: "+name)
            component(name,version,**extra)
    component("CPython",sys.version.split()[0],properties=[prop("charli:source","Astral python-build-standalone 20261201"),prop("charli:archive-sha256","d43c7fd5ee3382cc92cdc4f7de18d075f9d8354565a7d47b2ca8d83ae0750e0d")],licenses=[{"license":{"name":"Python Software Foundation License"}}])
    component("OpenSSL",ssl.OPENSSL_VERSION.split()[1],licenses=[{"license":{"id":"Apache-2.0"}}],properties=[prop("charli:scope","Actual loaded library; native security gate remains open")])
    component("SQLite",sqlite3.sqlite_version,licenses=[{"license":{"name":"Public Domain"}}])
    import av
    for name,version in av.library_versions.items():component("FFmpeg "+name,".".join(map(str,version)),properties=[prop("charli:source","Actual linked PyAV library; compile-time license/configuration requires review")])
    gpu_receipt=json.loads((gpu/"manifest.json").read_text(encoding="utf-8-sig"))
    for scope,root in (("runtime-python",runtime/"python"),("runtime-venv",runtime/"venv"),("candidate-framework-dependent",candidate),("optional-cuda",gpu)):
        if not root.is_dir():raise ValueError("Missing inventory root "+scope)
        for f in sorted(root.rglob("*")):
            if not f.is_file() or f.suffix.lower() not in (".dll",".pyd",".exe"):continue
            if f.resolve()!=f.absolute():
                issues.append("Linked binary needs review: "+scope+"/"+str(f.relative_to(root)));continue
            sha=hashfile(f)
            row={"scope":scope,"path":str(f.relative_to(root)).replace("\\","/"),"bytes":f.stat().st_size,"sha256":sha}
            if scope=="optional-cuda":
                if gpu_receipt.get(f.name)!=sha:raise ValueError("CUDA receipt mismatch")
                row["provenance"]="Verified existing NVIDIA wheel installation receipt; optional separate download"
            native.append(row)
    for name,version,sha in (("nvidia-cublas-cu12","12.6.4.1","9e4fa264f4d8a4eb0cdbd34beadc029f453b3bafae02401e999cf3d5a5af75f8"),("nvidia-cudnn-cu12","9.4.0.58","cbbc57da0cbab1f7f3a9b7790f702b75c9adb00ee67499e84dba2b458065749b"),("nvidia-cuda-runtime-cu12","12.6.77","86c58044c824bf3c173c49a2dbc7a6c8b53cb4e4dca50068be0bf64e9dab3f7f")):
        component(name,version,properties=[prop("charli:wheel-sha256",sha),prop("charli:license-review","NVIDIA terms; no bundled redistribution claimed")])
    models=json.loads((ROOT/"LocalAlignment"/"asr-model-manifest.json").read_text(encoding="utf-8-sig"))
    for name,entry in models.items():
        component("optional ASR "+name,entry["revision"],"machine-learning-model",properties=[prop("charli:source",entry["repo"]),prop("charli:scope","Pinned optional model; may not be installed"),prop("charli:files",json.dumps(entry["files"],sort_keys=True)),prop("charli:license-review","Upstream model card and base model terms require verification")])
    align=json.loads((ROOT/"LocalAlignment"/"alignment-model-manifest.json").read_text(encoding="utf-8-sig"))
    for lang,e in align.items():
        component("optional CTC "+lang,e["sha256"][:12],"machine-learning-model",hashes=[{"alg":"SHA-256","content":e["sha256"]}],licenses=[{"license":{"id":"MIT" if lang=="en" else "CC-BY-NC-4.0"}}],properties=[prop("charli:source",e["url"]),prop("charli:scope","Pinned optional checkpoint")])
    issues.extend(["Final self-contained Windows publish/installer package not inventoried by this run","PE version/provenance for transitive static and delayed native links remains open","OpenSSL 3.5.10 final package and applicability review remain open","PyAV FFmpeg build configuration/license and NVIDIA redistribution terms require final review","Optional vocal checkpoint and complete upstream model license review remain open"])
    bom={"bomFormat":"CycloneDX","specVersion":"1.6","serialNumber":"urn:uuid:"+str(uuid.uuid4()),"version":1,"metadata":{"timestamp":datetime.datetime.now(datetime.timezone.utc).isoformat(),"component":{"type":"application","name":"Charli Vision QA candidate","version":ET.parse(ROOT/"CharliVision.csproj").getroot().findtext("./PropertyGroup/Version")},"properties":[prop("charli:scope","QA inventory only; NOT FINAL RELEASE SBOM"),prop("charli:unresolved-count",len(issues))]},"components":components}
    (out/"qa-cyclonedx.json").write_text(json.dumps(bom,indent=2,ensure_ascii=False),encoding="utf-8")
    (out/"native-binaries.json").write_text(json.dumps(native,indent=2),encoding="utf-8")
    (out/"unresolved.json").write_text(json.dumps(issues,indent=2),encoding="utf-8")
    print("QA_SBOM_COMPONENTS",len(components),"NATIVE_BINARIES",len(native),"UNRESOLVED",len(issues),flush=True)
if __name__=="__main__":main()