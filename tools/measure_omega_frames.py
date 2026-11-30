"""Repeatable isolated WPF callback diagnostics, not GPU-present FPS."""
import argparse,datetime,json,os,shutil,statistics,subprocess,sys,uuid
from pathlib import Path
ROOT=Path(__file__).resolve().parents[1]
def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--dotnet",type=Path,required=True)
    parser.add_argument("--candidate",type=Path,required=True)
    parser.add_argument("--repeat",type=int,choices=range(1,6),default=3)
    args=parser.parse_args()
    dotnet=args.dotnet.resolve(strict=True)
    candidate=args.candidate.resolve(strict=True)
    run_id=datetime.datetime.now().strftime("%Y%m%d-%H%M%S-")+uuid.uuid4().hex[:8]
    out=ROOT/"OMEGA_FINALITY"/"frame-runs"/run_id
    out.mkdir(parents=True,exist_ok=False)
    rows=[]
    def save():
        (out/"results.json").write_text(json.dumps({"scope":"WPF vinyl test callback spacing, synthetic art, not present FPS or full playback","results":rows},indent=2),encoding="utf-8")
    # Interleave profiles to reduce time-dependent bias; never run concurrently.
    for i in range(args.repeat):
        for mode in ("Balanced","Smooth","High"):
            slot="Frame-"+uuid.uuid4().hex[:16]
            profile=Path(os.environ["APPDATA"])/("CharliVision-Reconstructed-QA-"+slot)
            env=dict(os.environ,CHARLI_VISION_RECON_QA="1",CHARLI_VISION_QA_SLOT=slot)
            record={"mode":mode,"repeat":i+1}
            try:
                subprocess.run([str(dotnet),str(candidate),"--vinyl-frame-test-"+mode.lower()],env=env,check=True,timeout=60)
                report=profile/("ultimate-frame-test-"+mode+".txt")
                shutil.copyfile(report,out/(mode+"-"+str(i+1)+".txt"))
                fields=dict(x.split("=",1) for x in report.read_text(encoding="utf-8-sig").splitlines() if "=" in x)
                if fields.get("RESULT")!="PASS":raise RuntimeError("Insufficient visible frames")
                for key in ("MEAN_MS","P50_MS","P95_MS","P99_MS","RAM_MB","CPU_ONE_CORE_PERCENT","RAW_CALLBACK_P50_MS","RAW_CALLBACK_P95_MS"):
                    record[key]=float(fields[key].replace(",","."))
                record["MEASURED_UI_CALLBACKS"]=int(fields["MEASURED_UI_CALLBACKS"])
                record["status"]="PASS"
                screenshot=profile/"ultimate-vinyl-frame-preview.png"
                if screenshot.is_file():shutil.copyfile(screenshot,out/(mode+"-"+str(i+1)+".png"))
            except Exception as exc:
                record.update(status="FAIL",error=str(exc))
            rows.append(record);save()
            print(json.dumps(record),flush=True)
    print("REPORT="+str(out),flush=True)
    return int(any(x["status"]!="PASS" for x in rows))
if __name__=="__main__":sys.exit(main())