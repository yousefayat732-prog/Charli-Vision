using System;
using System.Windows;
using System.Windows.Media;
namespace CharliVision;
internal readonly record struct BlackInkOptions(bool Enabled, bool AccentEnabled, double Accent, double Glow, double Lift, double Contrast, bool White=false)
{
    public static double Unit(double value,double fallback)=>double.IsFinite(value)?Math.Clamp(value,0,1):fallback;
    public static BlackInkOptions From(AppSettings s)=>s.LyricsTextColor=="White" ? WhiteOptions(s) : BlackOptions(s);
    public static BlackInkOptions BlackOptions(AppSettings s)=>new(s.LyricsTextColor=="Black",s.BlackInkTransitions,
        Unit(s.BlackInkAccent,.72),Unit(s.BlackInkGlow,.38),Unit(s.BlackInkLift,1),Unit(s.BlackInkContrast,.5));
    public static BlackInkOptions WhiteOptions(AppSettings s)=>new(s.LyricsTextColor=="White",s.WhiteInkTransitions,
        Unit(s.WhiteInkAccent,.80),Unit(s.WhiteInkGlow,.55),Unit(s.WhiteInkLift,1),Unit(s.WhiteInkContrast,.5),true);
    public Color Finished=>White?Colors.White:Colors.Black;
    public Color Pending=>Gray((byte)Math.Round((White?176:170)-(White?96:52)*Contrast));
    public Color Context(int distance)=>White?(Math.Abs(distance)>1?Gray(82):distance<0?Gray(140):Gray(154)):(Math.Abs(distance)>1?Gray(196):distance<0?Gray(160):Gray(142));
    private static Color Gray(byte v)=>Color.FromRgb(v,v,v);
    public Color AccentColor(Color source){
        double y=.2126*source.R+.7152*source.G+.0722*source.B;
        if(White){
            // Preserve visible album hue without allowing a nearly black transition.
            if(y<138) source=AlbumPalette.Mix(source,Colors.White,Math.Clamp((138-y)/(255-y),0,1));
            if(Math.Max(source.R,Math.Max(source.G,source.B))-Math.Min(source.R,Math.Min(source.G,source.B))<22)
                source=AlbumPalette.Mix(source,Color.FromRgb(95,195,255),.48);
            return source;
        }
        if(y>115) source=AlbumPalette.Mix(source,Colors.Black,1-115/y);
        if(y<25) source=AlbumPalette.Mix(source,Color.FromRgb(24,111,146),.65);
        return source;
    }
}
internal sealed class BlackInkBrush
{
    private readonly GradientStop _start=new(Colors.Black,0), _filled=new(Colors.Black,0),
        _accent=new(Colors.Gray,0), _pending=new(Colors.Gray,0), _end=new(Colors.Gray,1);
    private Color _inkAccent,_gray,_finished;
    private double _strength;
    public LinearGradientBrush Brush {get;}
    public BlackInkBrush(){
        Brush=new LinearGradientBrush{StartPoint=new Point(0,.5),EndPoint=new Point(1,.5),
            GradientStops=new GradientStopCollection{_start,_filled,_accent,_pending,_end}};
    }
    public void Theme(BlackInkOptions options,Color albumAccent){
        _gray=options.Pending;_finished=options.Finished;
        _inkAccent=options.AccentColor(albumAccent);
        _strength=options.AccentEnabled?options.Accent:0;
    }
    public void Progress(double progress){
        double p=Math.Clamp(progress,0,1);
        double width=.075*Math.Min(1,Math.Min(p,1-p)*12);
        _filled.Offset=Math.Max(0,p-width);
        _accent.Offset=p;
        _pending.Offset=Math.Min(1,p+width);
        double fade=Math.Min(1,Math.Min(p,1-p)*10);
        _accent.Color=p<=0?_gray:p>=1?_finished:AlbumPalette.Mix(AlbumPalette.Mix(_finished,_gray,.5),_inkAccent,_strength*fade);
        _start.Color=_filled.Color=p<=0?_gray:_finished;
        _end.Color=_pending.Color=p>=1?_finished:_gray;
    }
}