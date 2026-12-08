using System;
using System.Linq;
using System.Threading;
using System.Windows;
using Velopack;
using CharliVision.Renaissance;
namespace CharliVision;
internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        VelopackApp.Build().SetAutoApplyOnStartup(autoApply:false).Run();
        if(args.Length==2&&args[0]=="--renaissance-core-qa"){Environment.ExitCode=CoreQa.Run(args[1]);return;}
        if(args.Length==3&&args[0]=="--renaissance-render-qa"){var qaApp=new Application();Environment.ExitCode=RenaissanceQa.Run(args[1],args[2]);qaApp.Shutdown();return;}
        if(args.Length==3&&args[0]=="--renaissance-playback-qa"&&Environment.GetEnvironmentVariable("CHARLI_RENAISSANCE_QA")=="1"){Environment.ExitCode=PlaybackQa.Run(args[1],args[2]).GetAwaiter().GetResult();return;}
        if(args.Length==3&&args[0]=="--renaissance-parser-qa"&&Environment.GetEnvironmentVariable("CHARLI_RENAISSANCE_QA")=="1"){Environment.ExitCode=ParserQa.Run(args[1],args[2]);return;}
        if(args.Length==2&&args[0]=="--renaissance-orbit-qa"&&Environment.GetEnvironmentVariable("CHARLI_RENAISSANCE_QA")=="1"){var testApp=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};testApp.Startup+=async(_,_)=>{int result=await OrbitQa.Run(args[1]);testApp.Shutdown(result);};Environment.ExitCode=testApp.Run();return;}
        if(args.Length==2&&args[0]=="--renaissance-artwork-qa"&&Environment.GetEnvironmentVariable("CHARLI_RENAISSANCE_QA")=="1"){Environment.ExitCode=ArtworkQa.Run(args[1]);return;}
        if(args.Length==2&&args[0]=="--renaissance-layout-qa"&&Environment.GetEnvironmentVariable("CHARLI_RENAISSANCE_QA")=="1"){var testApp=new Application();Environment.ExitCode=LayoutQa.Run(args[1]);testApp.Shutdown();return;}
        if(args.Length==2&&args[0]=="--renaissance-resolver-qa"&&Environment.GetEnvironmentVariable("CHARLI_RENAISSANCE_QA")=="1"){Environment.ExitCode=ResolverQa.Run(args[1]).GetAwaiter().GetResult();return;}
        if(args.Length==3&&args[0]=="--renaissance-integration-qa"&&Environment.GetEnvironmentVariable("CHARLI_RENAISSANCE_QA")=="1"){var testApp=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};testApp.Startup+=async(_,_)=>{int result=await IntegrationQa.Run(args[1],args[2]);testApp.Shutdown(result);};Environment.ExitCode=testApp.Run();return;}
        if(args.Length==3&&args[0]=="--renaissance-genesis-qa"&&Environment.GetEnvironmentVariable("CHARLI_RENAISSANCE_QA")=="1"){Environment.ExitCode=GenesisQa.Run(args[1],args[2]).GetAwaiter().GetResult();return;}
        if(args.Length==2&&args[0]=="--renaissance-migration-qa"&&Environment.GetEnvironmentVariable("CHARLI_RENAISSANCE_QA")=="1"){Environment.ExitCode=MigrationQa.Run(args[1]);return;}
        if(args.Length==3&&args[0]=="--renaissance-epoch-qa"&&Environment.GetEnvironmentVariable("CHARLI_RENAISSANCE_QA")=="1"){var testApp=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};testApp.Startup+=async(_,_)=>{int result=await EpochQa.Run(args[1],args[2]);testApp.Shutdown(result);};Environment.ExitCode=testApp.Run();return;}
        if(args.Length==3&&args[0]=="--renaissance-recording-qa"&&Environment.GetEnvironmentVariable("CHARLI_RENAISSANCE_QA")=="1"){Environment.ExitCode=RecordingIdentityQa.Run(args[1],args[2]);return;}
        if(args.Length==3&&args[0]=="--renaissance-halo-qa"&&Environment.GetEnvironmentVariable("CHARLI_RENAISSANCE_QA")=="1"){var testApp=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};testApp.Startup+=async(_,_)=>{int result=await HaloQa.Run(args[1],args[2]);testApp.Shutdown(result);};Environment.ExitCode=testApp.Run();return;}
        if(args.Length==3&&args[0]=="--renaissance-soak-qa"&&Environment.GetEnvironmentVariable("CHARLI_RENAISSANCE_QA")=="1"){var testApp=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};testApp.Startup+=async(_,_)=>{int result=await SoakQa.Run(args[1],args[2]);testApp.Shutdown(result);};Environment.ExitCode=testApp.Run();return;}
        if(args.Length==3&&args[0]=="--renaissance-living-lyrics-qa"&&Environment.GetEnvironmentVariable("CHARLI_RENAISSANCE_QA")=="1"){var testApp=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};testApp.Startup+=async(_,_)=>{int result=await LivingLyricsQa.Run(args[1],args[2]);testApp.Shutdown(result);};Environment.ExitCode=testApp.Run();return;}
        if(args.Length==3&&args[0]=="--renaissance-update-trust-qa"&&Environment.GetEnvironmentVariable("CHARLI_RENAISSANCE_QA")=="1"){Environment.ExitCode=UpdateTrustQa.Run(args[1],args[2]).GetAwaiter().GetResult();return;}
        if(args.Length==3&&args[0]=="--renaissance-asr-selection-qa"&&Environment.GetEnvironmentVariable("CHARLI_RENAISSANCE_QA")=="1"){Environment.ExitCode=AsrSelectionQa.Run(args[1],args[2]).GetAwaiter().GetResult();return;}
        if(args.Length==1&&args[0]=="--renaissance-winapp-qa"&&Environment.GetEnvironmentVariable("CHARLI_RENAISSANCE_QA")=="1"){var testApp=new Application{ShutdownMode=ShutdownMode.OnMainWindowClose};var testWin=new RenaissanceWindow(isolatedRun:true){Title="Renaissance WinApp QA",ShowActivated=false};testApp.MainWindow=testWin;testWin.Loaded+=(_,_)=>testWin.QaStartUiSession();testApp.Run(testWin);return;}
        if(args.Length==2&&args[0]=="--renaissance-gaming-policy-qa"&&Environment.GetEnvironmentVariable("CHARLI_RENAISSANCE_QA")=="1"){var testApp=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};testApp.Startup+=async(_,_)=>{int result=await GamingPolicyQa.Run(args[1]);testApp.Shutdown(result);};Environment.ExitCode=testApp.Run();return;}
        if(args.Length==2&&args[0]=="--renaissance-idle-qa"&&Environment.GetEnvironmentVariable("CHARLI_RENAISSANCE_QA")=="1"){var testApp=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};testApp.Startup+=async(_,_)=>{int result=await IdleQa.Run(args[1]);testApp.Shutdown(result);};Environment.ExitCode=testApp.Run();return;}
        using var mutex=new Mutex(true,"Local\\CharliVisionRenaissanceV13",out bool owns);
        if(!owns){MessageBox.Show("Renaissance läuft bereits.","Charli Vision");return;}
        try{
            var app=new Application{ShutdownMode=ShutdownMode.OnMainWindowClose};
            var win=new RenaissanceWindow();app.MainWindow=win;
            app.Run(win);
        }finally{mutex.ReleaseMutex();}
    }
}
