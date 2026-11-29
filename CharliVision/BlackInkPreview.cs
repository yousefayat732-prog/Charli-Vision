using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
namespace CharliVision;
internal static class BlackInkPreview
{
    internal static FrameworkElement Create(AppSettings settings,Func<Color> accent,bool white=false){
        var brush=new BlackInkBrush();
        var word=new TextBlock{Text="Feel the rhythm",FontSize=23,FontWeight=FontWeights.Bold,Foreground=brush.Brush,HorizontalAlignment=HorizontalAlignment.Center};
        var lift=new TranslateTransform();
        var glow=new DropShadowEffect{BlurRadius=3,ShadowDepth=0};
        word.RenderTransform=lift;word.Effect=glow;
        var card=new Border{Background=white?new SolidColorBrush(Color.FromRgb(19,23,31)):Brushes.White,CornerRadius=new CornerRadius(10),Height=76,Padding=new Thickness(12),Margin=new Thickness(0,12,0,8),Child=word};
        word.VerticalAlignment=VerticalAlignment.Center;
        var clock=new Stopwatch();
        var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(33)};
        timer.Tick+=(_,__)=>{
            var options=(white?BlackInkOptions.WhiteOptions(settings):BlackInkOptions.BlackOptions(settings)) with {Enabled=true};
            Color tint=accent();brush.Theme(options,tint);
            double t=clock.Elapsed.TotalSeconds%3.3,p=Math.Clamp((t-.35)/1.9,0,1);
            brush.Progress(p);
            double liftAmount=p*p*(3-2*p);
            if(t>2.25)liftAmount*=Math.Clamp(1-(t-2.25)/.145,0,1);
            lift.Y=settings.ReducedMotion?0:-4.1*options.Lift*liftAmount;
            glow.Color=options.AccentEnabled?options.AccentColor(tint):options.Finished;
            glow.Opacity=options.Glow*(.025+.15*Math.Sin(Math.PI*p));
        };
        card.Loaded+=(_,__)=>{clock.Restart();timer.Start();};
        card.Unloaded+=(_,__)=>{timer.Stop();clock.Stop();};
        return card;
    }
}