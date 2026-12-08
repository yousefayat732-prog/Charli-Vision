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
        using var mutex=new Mutex(true,"Local\\CharliVisionRenaissanceV13",out bool owns);
        if(!owns){MessageBox.Show("Renaissance läuft bereits.","Charli Vision");return;}
        try{
            var app=new Application{ShutdownMode=ShutdownMode.OnMainWindowClose};
            var win=new RenaissanceWindow();app.MainWindow=win;
            app.Run(win);
        }finally{mutex.ReleaseMutex();}
    }
}
