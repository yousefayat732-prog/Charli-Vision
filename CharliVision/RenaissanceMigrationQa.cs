using System;
using System.IO;
using System.Linq;
using System.Text.Json;
namespace CharliVision.Renaissance;
internal static class MigrationQa
{
    internal static int Run(string output){
        Directory.CreateDirectory(output);using var log=new StreamWriter(Path.Combine(output,"migration-report.txt")){AutoFlush=true};
        int fails=0;void Check(string n,bool b){log.WriteLine((b?"PASS ":"FAIL ")+n);if(!b)fails++;}
        try{
            string beta=Path.Combine(output,"beta-fixture.json"),target=Path.Combine(output,"isolated-v13");
            Directory.CreateDirectory(target);
            string original="{\"ReducedMotion\":true,\"HyperPulseEnabled\":true,\"AutomaticUpdateChecks\":true,\"Hotkeys\":{\"Orbit\":\"Alt+M\"},\"GenesisDevice\":\"cuda\"}";
            File.WriteAllText(beta,original);
            var prior=new RenaissanceSettings{Profile="Hyper",OrbitHotkey="Ctrl+Alt+F9",OrbitScale=1.2};
            string current=Path.Combine(target,"settings.json");
            File.WriteAllText(current,JsonSerializer.Serialize(prior));
            var plan=RenaissanceMigration.Preview(beta,prior);
            Check("Preview is read-only and lists allowed differences",plan.Changes.Length==2&&File.ReadAllText(beta)==original&&JsonSerializer.Deserialize<RenaissanceSettings>(File.ReadAllText(current))!.Profile=="Hyper");
            Check("No Beta hotkeys, updates or GPU options migrated",plan.After.OrbitHotkey==prior.OrbitHotkey&&plan.After.OrbitScale==prior.OrbitScale&&plan.After.Profile=="Reduced Motion");
            var committed=RenaissanceMigration.Commit(plan,beta,target);
            Check("Atomic copy-on-import persisted",committed.ReducedMotion&&JsonSerializer.Deserialize<RenaissanceSettings>(File.ReadAllText(current))!.Profile=="Reduced Motion");
            Check("Beta source unchanged",File.ReadAllText(beta)==original);
            Check("Rollback record persisted",RenaissanceMigration.HasRollback(target));
            var restored=RenaissanceMigration.Rollback(target);
            Check("Rollback restores previous V13 state",JsonSerializer.Serialize(restored)==JsonSerializer.Serialize(prior)&&!RenaissanceMigration.HasRollback(target));
            plan=RenaissanceMigration.Preview(beta,prior);
            File.AppendAllText(beta," ");
            try{RenaissanceMigration.Commit(plan,beta,target);Check("Changed source rejected",false);}catch(IOException){Check("Changed source rejected",true);}
            File.WriteAllText(beta,original);
            plan=RenaissanceMigration.Preview(beta,prior);
            File.WriteAllText(current,JsonSerializer.Serialize(new RenaissanceSettings{Profile="Balanced"}));
            try{RenaissanceMigration.Commit(plan,beta,target);Check("Concurrent target change rejected",false);}catch(IOException){Check("Concurrent target change rejected",true);}
            // Real Beta dry-run, only booleans and count are reported.
            var real=RenaissanceMigration.Preview(RenaissanceMigration.BetaSettings,new RenaissanceSettings());
            Check("Actual Beta profile is readable in dry-run",real.SourceSha256.Length==64);
            log.WriteLine("No production Beta or Renaissance settings modified.");
        }catch(Exception e){log.WriteLine("FAIL "+e.GetType().Name+": "+e.Message);fails++;}
        log.WriteLine("FAILURES="+fails);return fails==0?0:1;
    }
}
