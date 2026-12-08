using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace CharliVision.Renaissance;

// Local prototype. Not a desktop-layer/fullscreen acceptance claim.
internal sealed class OrbitWindow : Window
{
    private enum OrbitState { Hidden, Peek, Open }
    private OrbitState _state=OrbitState.Peek;
    private readonly Canvas _canvas=new(){Width=150,Height=150,ClipToBounds=true,Background=null};
    private readonly Button _disc=new(){Width=96,Height=96,Content="◉",FontSize=42,Foreground=Brushes.Gainsboro,Background=new SolidColorBrush(Color.FromRgb(25,32,43)),BorderBrush=Brushes.SlateGray,BorderThickness=new Thickness(1)};
    private readonly Button[] _controls;
    private readonly DispatcherTimer _idle=new(){Interval=TimeSpan.FromSeconds(3)};
    private HwndSource? _source;private bool _registered,_closing;
    private readonly Action<string> _notice;
    internal OrbitWindow(Func<string,Task> command,Action<string>? notice=null){
        _notice=notice??(_=>{});
        Title="Charli ORBIT";WindowStyle=WindowStyle.None;ResizeMode=ResizeMode.NoResize;AllowsTransparency=true;Background=Brushes.Transparent;ShowInTaskbar=false;Topmost=false;ShowActivated=false;Width=150;Height=150;Content=_canvas;
        var style=new Style(typeof(Button));
        var template=new ControlTemplate(typeof(Button));var circle=new FrameworkElementFactory(typeof(Border));circle.SetValue(Border.CornerRadiusProperty,new CornerRadius(48));circle.SetBinding(Border.BackgroundProperty,new System.Windows.Data.Binding("Background"){RelativeSource=new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent)});circle.SetBinding(Border.BorderBrushProperty,new System.Windows.Data.Binding("BorderBrush"){RelativeSource=new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent)});circle.SetValue(Border.BorderThicknessProperty,new Thickness(1));
        var presenter=new FrameworkElementFactory(typeof(ContentPresenter));presenter.SetValue(ContentPresenter.HorizontalAlignmentProperty,HorizontalAlignment.Center);presenter.SetValue(ContentPresenter.VerticalAlignmentProperty,VerticalAlignment.Center);circle.AppendChild(presenter);template.VisualTree=circle;style.Setters.Add(new Setter(Control.TemplateProperty,template));
        _disc.Style=style;_disc.ToolTip="ORBIT öffnen";_disc.Click+=(_,_)=>SetState(_state==OrbitState.Open?OrbitState.Peek:OrbitState.Open);
        _canvas.Children.Add(_disc);
        _controls=new[]{Make("‹","Vorheriger Titel","previous",command),Make("Ⅱ","Wiedergabe / Pause","toggle",command),Make("›","Nächster Titel","next",command)};
        foreach(var b in _controls){b.Style=style;_canvas.Children.Add(b);}
        Canvas.SetLeft(_controls[0],5);Canvas.SetTop(_controls[0],8);Canvas.SetLeft(_controls[1],43);Canvas.SetTop(_controls[1],0);Canvas.SetLeft(_controls[2],84);Canvas.SetTop(_controls[2],17);
        MouseEnter+=(_,_)=>{if(_state==OrbitState.Peek)SetState(OrbitState.Open);_idle.Stop();};
        MouseLeave+=(_,_)=>Restart();GotKeyboardFocus+=(_,_)=>_idle.Stop();LostKeyboardFocus+=(_,_)=>Restart();
        _idle.Tick+=(_,_)=>{if(!IsMouseOver&&!IsKeyboardFocusWithin){_idle.Stop();SetState(OrbitState.Peek);}};
        SourceInitialized+=(_,_)=>{_source=(HwndSource)PresentationSource.FromVisual(this);_source.AddHook(Hook);_registered=RegisterHotKey(_source.Handle,130,0x4001,0x4D);if(!_registered)_notice("ORBIT: Alt+M ist bereits belegt. Die Beta-Hotkeys bleiben unverändert.");};
        Closed+=(_,_)=>{_closing=true;_idle.Stop();if(_source!=null){if(_registered)UnregisterHotKey(_source.Handle,130);_source.RemoveHook(Hook);}};
        Loaded+=(_,_)=>SetState(OrbitState.Peek);
    }
    private Button Make(string glyph,string label,string command,Func<string,Task> action){
        var b=new Button{Width=34,Height=34,Content=glyph,ToolTip=label,FontSize=17,Foreground=Brushes.White,Background=new SolidColorBrush(Color.FromRgb(45,58,74)),BorderBrush=Brushes.SlateGray};System.Windows.Automation.AutomationProperties.SetName(b,label);
        b.Click+=async(_,_)=>{await action(command);Restart();};return b;
    }
    private void Restart(){_idle.Stop();if(_state==OrbitState.Open&&!_closing)_idle.Start();}
    private void SetState(OrbitState state){
        if(_closing)return;_state=state;_idle.Stop();
        if(state==OrbitState.Hidden){Hide();return;}
        if(!IsVisible)Show();
        Rect area=SystemParameters.WorkArea;Left=area.Left;Top=area.Bottom-150;
        double x=state==OrbitState.Peek?-77:-22,y=state==OrbitState.Peek?130:78;
        Animate(Canvas.LeftProperty,x);Animate(Canvas.TopProperty,y);
        foreach(var b in _controls){b.Visibility=state==OrbitState.Open?Visibility.Visible:Visibility.Collapsed;b.IsTabStop=state==OrbitState.Open;}
        Restart();
    }
    private void Animate(DependencyProperty property,double target){
        var value=(double)_disc.GetValue(property);if(double.IsNaN(value))value=target;
        _disc.BeginAnimation(property,new DoubleAnimation(value,target,TimeSpan.FromMilliseconds(220)){EasingFunction=new QuadraticEase{EasingMode=EasingMode.EaseOut}});
    }
    private IntPtr Hook(IntPtr hwnd,int message,IntPtr wp,IntPtr lp,ref bool handled){
        if(message==0x0312&&wp.ToInt32()==130){handled=true;Dispatcher.BeginInvoke(new Action(()=>SetState(_state==OrbitState.Hidden?OrbitState.Peek:OrbitState.Hidden)));}
        return IntPtr.Zero;
    }
    [DllImport("user32.dll")]private static extern bool RegisterHotKey(IntPtr hwnd,int id,uint modifiers,uint key);
    [DllImport("user32.dll")]private static extern bool UnregisterHotKey(IntPtr hwnd,int id);
}
