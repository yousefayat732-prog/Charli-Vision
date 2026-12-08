using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;

namespace CharliVision.Renaissance;
internal sealed class OrbitWindow : Window
{
    private enum OrbitState { Hidden, Peek, Open }
    private OrbitState _state=OrbitState.Peek,_lastVisible=OrbitState.Peek;
    private readonly Window _host;
    private readonly Canvas _canvas=new(){Width=150,Height=150,ClipToBounds=true,Background=null};
    private readonly Button _disc=new(){Width=96,Height=96,Foreground=Brushes.Gainsboro,Background=new SolidColorBrush(Color.FromRgb(25,32,43)),BorderBrush=Brushes.SlateGray,BorderThickness=new Thickness(1)};
    private readonly Button[] _controls;
    private readonly DispatcherTimer _idle=new(){Interval=TimeSpan.FromSeconds(3)};
    private HwndSource? _source;private DesktopLayer? _layer;
    private bool _registered,_closing,_rendering,_playing,_reducedMotion,_gamingSuppressed;
    private int _hotkeyId=130;private string _hotkey;private double _scale;
    private double _angle;private long _angleAnchor=Stopwatch.GetTimestamp();
    private readonly RotateTransform _rotation=new();
    private readonly ImageBrush _coverBrush=new(){Stretch=Stretch.UniformToFill};
    private readonly Ellipse _cover=new(){Width=37,Height=37,Fill=new SolidColorBrush(Color.FromRgb(64,78,94))};
    private readonly Action<string> _notice;
    internal OrbitWindow(Window host,Func<string,Task> command,Action<string>? notice=null,string hotkey="Alt+M",double scale=1,bool reducedMotion=false){
        _host=host;_notice=notice??(_=>{});_hotkey=hotkey;_scale=Math.Clamp(scale,.5,1.5);_reducedMotion=reducedMotion;
        Title="Charli ORBIT";System.Windows.Automation.AutomationProperties.SetAutomationId(this,"orbit.window");WindowStyle=WindowStyle.None;ResizeMode=ResizeMode.NoResize;AllowsTransparency=true;Background=Brushes.Transparent;ShowInTaskbar=false;Topmost=false;ShowActivated=false;Content=_canvas;
        var style=new Style(typeof(Button));
        var template=new ControlTemplate(typeof(Button));var circle=new FrameworkElementFactory(typeof(Border));circle.SetValue(Border.CornerRadiusProperty,new CornerRadius(48));circle.SetBinding(Border.BackgroundProperty,new System.Windows.Data.Binding("Background"){RelativeSource=new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent)});circle.SetBinding(Border.BorderBrushProperty,new System.Windows.Data.Binding("BorderBrush"){RelativeSource=new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent)});circle.SetValue(Border.BorderThicknessProperty,new Thickness(1));
        var presenter=new FrameworkElementFactory(typeof(ContentPresenter));presenter.SetValue(ContentPresenter.HorizontalAlignmentProperty,HorizontalAlignment.Center);presenter.SetValue(ContentPresenter.VerticalAlignmentProperty,VerticalAlignment.Center);circle.AppendChild(presenter);template.VisualTree=circle;style.Setters.Add(new Setter(Control.TemplateProperty,template));var disabled=new Trigger{Property=UIElement.IsEnabledProperty,Value=false};disabled.Setters.Add(new Setter(UIElement.OpacityProperty,.32));style.Triggers.Add(disabled);var focus=new Trigger{Property=UIElement.IsKeyboardFocusedProperty,Value=true};focus.Setters.Add(new Setter(Control.BorderBrushProperty,Brushes.LightSkyBlue));style.Triggers.Add(focus);var hover=new Trigger{Property=UIElement.IsMouseOverProperty,Value=true};hover.Setters.Add(new Setter(Control.BorderBrushProperty,Brushes.LightSteelBlue));style.Triggers.Add(hover);
        var face=new Grid{Width=94,Height=94,IsHitTestVisible=false};
        var record=new Grid{Width=92,Height=92,RenderTransformOrigin=new Point(.5,.5),RenderTransform=_rotation};
        record.Children.Add(new Ellipse{Fill=new RadialGradientBrush(Color.FromRgb(49,56,66),Color.FromRgb(12,17,25))});
        foreach(double size in new[]{82d,74d,65d,56d,47d})record.Children.Add(new Ellipse{Width=size,Height=size,Stroke=new SolidColorBrush(Color.FromArgb(70,154,168,190)),StrokeThickness=.6});
        record.Children.Add(_cover);record.Children.Add(new Ellipse{Width=4,Height=4,Fill=Brushes.Black});
        face.Children.Add(record);_disc.Content=face;
        _disc.Style=style;_disc.ToolTip="ORBIT öffnen";System.Windows.Automation.AutomationProperties.SetName(_disc,"ORBIT öffnen oder zurückziehen");
        System.Windows.Automation.AutomationProperties.SetAutomationId(_disc,"orbit.disc");_disc.Click+=(_,_)=>SetState(_state==OrbitState.Open?OrbitState.Peek:OrbitState.Open);
        _canvas.Children.Add(_disc);
        _controls=new[]{Make("‹","Vorheriger Titel","previous",command),Make("▶","Wiedergabe / Pause","toggle",command),Make("›","Nächster Titel","next",command)};
        foreach(var b in _controls){b.Style=style;_canvas.Children.Add(b);}
        Canvas.SetLeft(_controls[0],7);Canvas.SetTop(_controls[0],18);Canvas.SetLeft(_controls[1],58);Canvas.SetTop(_controls[1],3);Canvas.SetLeft(_controls[2],109);Canvas.SetTop(_controls[2],18);
        MouseEnter+=(_,_)=>{if(_state==OrbitState.Peek)SetState(OrbitState.Open);_idle.Stop();};
        MouseLeave+=(_,_)=>Restart();GotKeyboardFocus+=(_,_)=>_idle.Stop();LostKeyboardFocus+=(_,_)=>Restart();
        _idle.Tick+=(_,_)=>{if(!IsMouseOver&&!IsKeyboardFocusWithin&&!IsMouseCaptureWithin){_idle.Stop();SetState(OrbitState.Peek);}};
        SourceInitialized+=(_,_)=>{
            _source=(HwndSource)PresentationSource.FromVisual(this);_source.AddHook(Hook);Rebind(_hotkey);
            _layer=new DesktopLayer(this,allowActivation:true);_layer.Attach();
        };
        SystemEvents.DisplaySettingsChanged+=DisplayChanged;_host.LocationChanged+=HostMoved;
        Closed+=(_,_)=>{
            _closing=true;_idle.Stop();StopRender();SystemEvents.DisplaySettingsChanged-=DisplayChanged;_host.LocationChanged-=HostMoved;
            _layer?.Dispose();if(_source!=null){if(_registered)UnregisterHotKey(_source.Handle,_hotkeyId);_source.RemoveHook(Hook);}
        };
        Loaded+=(_,_)=>SetState(OrbitState.Peek);
    }
    private Button Make(string glyph,string label,string command,Func<string,Task> action){
        var b=new Button{Width=34,Height=34,Content=glyph,ToolTip=label,FontSize=17,Foreground=Brushes.White,Background=new SolidColorBrush(Color.FromRgb(45,58,74)),BorderBrush=Brushes.SlateGray};System.Windows.Automation.AutomationProperties.SetName(b,label);
        System.Windows.Automation.AutomationProperties.SetAutomationId(b,"orbit."+command);b.Click+=async(_,_)=>{try{await action(command);}finally{Restart();}};return b;
    }
    internal bool Rebind(string value){
        uint mods=value switch{"Alt+M"=>1u,"Ctrl+Alt+M" or "Ctrl+Alt+F9" or "Ctrl+Alt+F10" or "Ctrl+Alt+F11"=>3u,"Ctrl+Shift+M"=>6u,_=>0u}; uint vk=value switch{"Ctrl+Alt+F9"=>0x78u,"Ctrl+Alt+F10"=>0x79u,"Ctrl+Alt+F11"=>0x7Au,_=>0x4Du};
        if(mods==0)return false;if(_source==null){_hotkey=value;return true;}
        if(_registered&&value==_hotkey)return true;
        int nextId=_hotkeyId==130?131:130;
        if(!RegisterHotKey(_source.Handle,nextId,mods|0x4000,vk)){_notice("ORBIT: "+value+" ist bereits belegt. Wähle eine andere Tastenkombination.");return false;}
        if(_registered)UnregisterHotKey(_source.Handle,_hotkeyId);
        _hotkeyId=nextId;_hotkey=value;_registered=true;return true;
    }
    internal void Configure(double scale,bool reduced){_scale=Math.Clamp(scale,.5,1.5);_reducedMotion=reduced;Place();}
    internal void UpdatePlayback(bool playing,bool permitted,BitmapSource? ownCover,bool canPlay,bool canPrev,bool canNext){
        bool spin=playing&&permitted;
        if(spin!=_playing){_angle=AngleAt();_angleAnchor=Stopwatch.GetTimestamp();_playing=spin;}
        if(ownCover!=_coverBrush.ImageSource){_coverBrush.ImageSource=ownCover;_cover.Fill=ownCover==null?new SolidColorBrush(Color.FromRgb(64,78,94)):_coverBrush;}
        _controls[0].IsEnabled=canPrev;_controls[1].IsEnabled=canPlay;_controls[2].IsEnabled=canNext;
        _controls[1].Content=playing?"Ⅱ":"▶";
    }
    private double AngleAt()=>_playing?(_angle+Math.Max(0,Stopwatch.GetTimestamp()-_angleAnchor)*60.0/Stopwatch.Frequency)%360:_angle;
    private void Render(object? sender,EventArgs e){if(_state!=OrbitState.Hidden&&IsVisible&&!_reducedMotion)_rotation.Angle=AngleAt();}
    private void StartRender(){if(!_rendering){CompositionTarget.Rendering+=Render;_rendering=true;}}
    private void StopRender(){if(_rendering){CompositionTarget.Rendering-=Render;_rendering=false;}}
    private void Restart(){_idle.Stop();if(_state==OrbitState.Open&&!_closing)_idle.Start();}
    private void HostMoved(object? sender,EventArgs e){if(_state!=OrbitState.Hidden)Place();}
    private void DisplayChanged(object? sender,EventArgs e){if(!_closing)Dispatcher.BeginInvoke(new Action(Place));}
    private void Place(){
        if(_closing||_source==null)return;
        var handle=new WindowInteropHelper(_host).Handle;
        var screen=System.Windows.Forms.Screen.FromHandle(handle);
        double dpi=Math.Max(96,GetDpiForWindow(handle));double factor=dpi/96;
        var area=screen.WorkingArea;double scale=Math.Min(_scale,Math.Min(area.Width,area.Height)/(150*factor));
        _canvas.LayoutTransform=new ScaleTransform(scale,scale);Width=Height=150*scale;
        int pixels=(int)Math.Ceiling(150*scale*factor);
        SetWindowPos(_source.Handle,IntPtr.Zero,area.Left,area.Bottom-pixels,pixels,pixels,0x0004|0x0010);
        _layer?.QueuePlacement();
    }
    internal void SetGamingSuppressed(bool suppressed){if(_closing||_gamingSuppressed==suppressed)return;_gamingSuppressed=suppressed;SetState(_state);}
    internal void RefreshOcclusion(){if(_closing||_gamingSuppressed||_state==OrbitState.Hidden||!IsVisible){StopRender();return;}if(_layer?.IsFullyOccluded()==true)StopRender();else StartRender();}
    private void SetState(OrbitState state){
        if(_closing)return;_state=state;_idle.Stop();
        if(state==OrbitState.Hidden||_gamingSuppressed){StopRender();Hide();return;}
        _lastVisible=state;
        if(!IsVisible)Show();
        Place();StartRender();
        double x=state==OrbitState.Peek?-77:27,y=state==OrbitState.Peek?130:54;
        Animate(Canvas.LeftProperty,x);Animate(Canvas.TopProperty,y);
        for(int i=0;i<_controls.Length;i++){
            var b=_controls[i];b.BeginAnimation(OpacityProperty,null);
            b.Visibility=state==OrbitState.Open?Visibility.Visible:Visibility.Collapsed;b.IsTabStop=state==OrbitState.Open;
            b.ClearValue(OpacityProperty);if(state==OrbitState.Open&&!_reducedMotion&&b.IsEnabled){b.BeginAnimation(OpacityProperty,new DoubleAnimation(0,1,TimeSpan.FromMilliseconds(150)){BeginTime=TimeSpan.FromMilliseconds(i*30),FillBehavior=FillBehavior.Stop});}
        }
        Restart();
    }
    private void Animate(DependencyProperty property,double target){
        var value=(double)_disc.GetValue(property);if(double.IsNaN(value))value=target;
        _disc.BeginAnimation(property,null);_disc.SetValue(property,target);
        if(!_reducedMotion)_disc.BeginAnimation(property,new DoubleAnimation(value,target,TimeSpan.FromMilliseconds(220)){EasingFunction=new QuadraticEase{EasingMode=EasingMode.EaseOut},FillBehavior=FillBehavior.Stop});
    }
    private IntPtr Hook(IntPtr hwnd,int message,IntPtr wp,IntPtr lp,ref bool handled){
        if(message==0x0312&&wp.ToInt32()==_hotkeyId&&_registered){handled=true;Dispatcher.BeginInvoke(new Action(()=>SetState(_state==OrbitState.Hidden?_lastVisible:OrbitState.Hidden)));}
        if(message==0x02E0)Dispatcher.BeginInvoke(new Action(Place));
        return IntPtr.Zero;
    }
    internal bool QaRegistered=>_registered;
    internal bool QaUsesCover(BitmapSource? cover)=>ReferenceEquals(_coverBrush.ImageSource,cover);
    internal bool QaInvokeControl(int index){
        if(index<0||index>=_controls.Length||!_controls[index].IsEnabled)return false;
        _controls[index].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));return true;
    }
    internal string QaState=>_state.ToString();
    internal bool QaRendering=>_rendering;
    internal bool QaSuppressed=>_gamingSuppressed;
    internal void QaSet(string state)=>SetState(Enum.Parse<OrbitState>(state));
    internal bool QaControlsVisible=>Array.TrueForAll(_controls,b=>b.Visibility==Visibility.Visible);
    [DllImport("user32.dll")]private static extern bool RegisterHotKey(IntPtr hwnd,int id,uint modifiers,uint key);
    [DllImport("user32.dll")]private static extern bool UnregisterHotKey(IntPtr hwnd,int id);
    [DllImport("user32.dll")]private static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll")]private static extern bool SetWindowPos(IntPtr hwnd,IntPtr after,int x,int y,int cx,int cy,uint flags);
}
