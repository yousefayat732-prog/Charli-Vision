using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
namespace CharliVision.Renaissance;
internal static class GamingPolicyQa
{
    internal static async Task<int> Run(string output)
    {
        Directory.CreateDirectory(output);using var log=new StreamWriter(Path.Combine(output,"gaming-policy-report.txt")){AutoFlush=true};
        int fails=0;void Check(string n,bool b){log.WriteLine((b?"PASS ":"FAIL ")+n);if(!b)fails++;}
        RenaissanceWindow? win=null;
        try{
            win=new RenaissanceWindow(isolatedRun:true){Title="Renaissance isolated gaming policy QA",ShowActivated=false,ShowInTaskbar=false};
            win.Show();win.QaStartUiSession();win.QaShowOrbit();win.QaOrbitTransition("Open");
            await Task.Delay(550);
            var position=win.QaPosition;var frames=win.QaRenderFrames;
            Check("Real local audio and renderer active",win.QaPlaying&&win.QaRendering&&win.QaAnalysisEnabled&&frames>0);
            Check("Actual open dock visible and rendering",win.QaOrbitVisible&&win.QaOrbitRendering);
            win.QaSetGamingProtection(true);
            await Task.Delay(850);
            Check("Gaming transition stops main render callbacks",!win.QaRendering&&win.QaRenderFrames==frames);
            Check("Gaming transition disables spectral analysis",!win.QaAnalysisEnabled&&win.QaAudioAnalysisPeak==0);
            Check("Gaming hides ORBIT without discarding open state",!win.QaOrbitVisible&&!win.QaOrbitRendering&&win.QaOrbitState=="Open");
            Check("Muted audio clock continues during protection",win.QaPosition>position+400&&win.QaPlaying);
            win.QaSetGamingProtection(false);await Task.Delay(350);
            Check("Recovery restarts rendering and analysis",win.QaRendering&&win.QaAnalysisEnabled&&win.QaRenderFrames>frames);
            Check("Recovery restores previous dock state",win.QaOrbitVisible&&win.QaOrbitState=="Open");
            win.QaOrbitTransition("Hidden");win.QaSetGamingProtection(true);win.QaSetGamingProtection(false);await Task.Delay(100);
            Check("User-hidden ORBIT stays hidden across protection",!win.QaOrbitVisible&&!win.QaOrbitRendering&&win.QaOrbitState=="Hidden");
            win.QaNavigate("settings");await Task.Delay(200);
            Check("Settings page disables expensive audio analysis",!win.QaRendering&&!win.QaAnalysisEnabled&&win.QaAudioAnalysisPeak==0);
            win.QaSeek(500);await Task.Delay(350);
            Check("Seek recreates output without re-enabling hidden DSP",!win.QaAnalysisEnabled&&win.QaAudioAnalysisPeak==0&&win.QaPosition>=500);
            win.QaNavigate("experience");await Task.Delay(450);
            Check("Return to Experience recovers DSP without stale timeline",win.QaRendering&&win.QaAnalysisEnabled&&win.QaPosition>500);
            win.WindowState=WindowState.Minimized;await Task.Delay(250);
            Check("Minimized window stops analysis and renderer",!win.QaRendering&&!win.QaAnalysisEnabled);
            win.WindowState=WindowState.Normal;await Task.Delay(350);
            Check("Restore enables active analysis and renderer",win.QaRendering&&win.QaAnalysisEnabled);
            log.WriteLine("Scope: actual WPF/NAudio playback, explicit injected protection transition in isolated QA. Does not prove external fullscreen detection, occlusion on real games, physical display latency, GPU load or gaming FPS regression.");
        }catch(Exception e){log.WriteLine("FAIL "+e);fails++;}
        finally{win?.Close();}
        log.WriteLine("FAILURES="+fails);return fails==0?0:1;
    }
}
