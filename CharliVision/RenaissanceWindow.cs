using System;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Text.Json;
using Microsoft.Win32;

namespace CharliVision.Renaissance;
internal sealed class RenaissanceSettings
{
    public int SchemaVersion{get;set;}=1;
    public string Profile{get;set;}="Hyper";
    public bool ReducedMotion{get;set;}
    public bool OrbitEnabled{get;set;}
    public double OrbitScale{get;set;}=1;
    internal static RenaissanceSettings Load(){
        try{var p=Path.Combine(V13Paths.Root,"settings.json");if(File.Exists(p)&&new FileInfo(p).Length<65536){var s=JsonSerializer.Deserialize<RenaissanceSettings>(File.ReadAllText(p));if(s?.SchemaVersion==1)return s;}}catch{}
        return new();
    }
}
internal sealed class RenaissanceWindow : Window
{
    private readonly MediaBroker _media=new();
    private readonly LocalPlayer _local=new();
    private readonly Timeline _clock=new();
    private readonly RenaissanceSettings _settings=RenaissanceSettings.Load();
    private readonly float[] _bands=new float[92];
    private readonly VinylVisual _disc=new(){HyperPulseEnabled=true,TargetRotationRpm=10};
    private readonly TextBlock _title=Text("Keine Wiedergabe",30,true),_artist=Text("Wähle eine lokale Audiodatei oder eine Windows-Mediensitzung.",14),_tier=Text("UNAVAILABLE",12),_status=Text("Bereit",13),_time=Text("00:00",13),_duration=Text("—",13);
    private readonly TextBlock _previous=Text("",20,true),_current=Text("",25,true),_next=Text("",20,true);
    private readonly Slider _seek=new(){Minimum=0,Maximum=1,VerticalAlignment=VerticalAlignment.Center,IsMoveToPointEnabled=true};
    private readonly StackPanel _lyrics=new(){VerticalAlignment=VerticalAlignment.Center};
    private readonly Grid _body=new();
    private readonly Button _play=Button("▶"),_prev=Button("‹"),_nextButton=Button("›");
    private readonly DispatcherTimer _poll=new(){Interval=TimeSpan.FromMilliseconds(350)};
    private readonly Stopwatch _motion=Stopwatch.StartNew();
    private SessionView? _session;
    private LocalLyrics _result=new();
    private long _lastEpoch=-1,_lastTick;
    private bool _reading,_closed,_updatingSeek,_lastPlaying; private Grid? _experience;
    private int _line=-2;
    private readonly System.Collections.Generic.List<(Run Run,WordTiming Timing)> _wordRuns=new();
    private OrbitWindow? _orbit;
    private static Brush B(string hex)=>new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
    private static readonly Brush BackgroundBrush=B("#10131A"),Surface=B("#1B202A"),Secondary=B("#B0B5C4"),Accent=B("#A8C7DD"),White=B("#F2F1F4"),BorderBrushToken=B("#343B4B");
    private static TextBlock Text(string text,double size,bool bold=false)=>new(){Text=text,FontSize=size,FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal,Foreground=White,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,4)};
        private static Button Button(string label){
        var b=new Button{Content=label,Padding=new Thickness(14,8,14,8),Margin=new Thickness(4),Foreground=White,Background=Surface,BorderBrush=BorderBrushToken,Cursor=System.Windows.Input.Cursors.Hand,MinHeight=36};
        var template=new ControlTemplate(typeof(Button));var border=new FrameworkElementFactory(typeof(Border));border.SetValue(Border.CornerRadiusProperty,new CornerRadius(10));border.SetValue(Border.BorderThicknessProperty,new Thickness(1));foreach(var p in new[]{(Border.BackgroundProperty,"Background"),(Border.BorderBrushProperty,"BorderBrush"),(Border.PaddingProperty,"Padding")})border.SetBinding(p.Item1,new System.Windows.Data.Binding(p.Item2){RelativeSource=new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent)});
        var cp=new FrameworkElementFactory(typeof(ContentPresenter));cp.SetValue(ContentPresenter.HorizontalAlignmentProperty,HorizontalAlignment.Center);cp.SetValue(ContentPresenter.VerticalAlignmentProperty,VerticalAlignment.Center);border.AppendChild(cp);template.VisualTree=border;
        var hover=new Trigger{Property=UIElement.IsMouseOverProperty,Value=true};hover.Setters.Add(new Setter(System.Windows.Controls.Control.BackgroundProperty,B("#2C3A4B")));template.Triggers.Add(hover);var disabled=new Trigger{Property=UIElement.IsEnabledProperty,Value=false};disabled.Setters.Add(new Setter(UIElement.OpacityProperty,.45));template.Triggers.Add(disabled);b.Template=template;return b;
    }
    private static Border Card(UIElement content)=>new(){Child=content,Background=Surface,CornerRadius=new CornerRadius(20),BorderBrush=BorderBrushToken,BorderThickness=new Thickness(1),Padding=new Thickness(24)};
    private static string Assets(string name)=>Path.Combine(AppContext.BaseDirectory,"RenaissanceAssets",name);
    internal RenaissanceWindow(bool qa=false){
        Title="Charli Vision — Renaissance";Width=1180;Height=740;MinWidth=720;MinHeight=540;WindowStartupLocation=WindowStartupLocation.CenterScreen;Background=BackgroundBrush;FontFamily=new FontFamily("Segoe UI Variable, Segoe UI");Foreground=White;
        var root=new DockPanel{Margin=new Thickness(28)};
        var header=new DockPanel{LastChildFill=true,Margin=new Thickness(0,0,0,20)};
        var brand=new StackPanel();brand.Children.Add(Text("CHARLI",18,true));var v=Text("VISION  /  RENAISSANCE",12);v.Foreground=Accent;brand.Children.Add(v);DockPanel.SetDock(brand,Dock.Left);header.Children.Add(brand);
        var nav=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};
        foreach(var p in new[]{("Erlebnis",(Action)ShowExperience),("Einstellungen",ShowSettings),("Diagnose",ShowDiagnostics)}){var b=Button(p.Item1);b.Click+=(_,_)=>p.Item2();nav.Children.Add(b);}
        header.Children.Add(nav);DockPanel.SetDock(header,Dock.Top);root.Children.Add(header);
        var footer=new DockPanel{Margin=new Thickness(0,16,0,0)};var controls=new StackPanel{Orientation=Orientation.Horizontal};
        _prev.Click+=async(_,_)=>await Control("previous");_play.Click+=async(_,_)=>await Control("toggle");_nextButton.Click+=async(_,_)=>await Control("next");
        controls.Children.Add(_prev);controls.Children.Add(_play);controls.Children.Add(_nextButton);DockPanel.SetDock(controls,Dock.Right);footer.Children.Add(controls);
        DockPanel.SetDock(_duration,Dock.Right);_duration.Margin=new Thickness(12);footer.Children.Add(_duration);DockPanel.SetDock(_time,Dock.Left);_time.Margin=new Thickness(12);footer.Children.Add(_time);footer.Children.Add(_seek);
        var footerStack=new StackPanel();footerStack.Children.Add(Card(footer));_status.Foreground=Secondary;footerStack.Children.Add(_status);DockPanel.SetDock(footerStack,Dock.Bottom);root.Children.Add(footerStack);
        _seek.PreviewMouseLeftButtonUp+=async(_,_)=>{if(!_updatingSeek){if(_local.FilePath!=null)_local.Seek(_seek.Value);else await _media.Command("seek",_seek.Value);}};
        root.Children.Add(_body);Content=new Border{Child=root,Background=new LinearGradientBrush((Color)ColorConverter.ConvertFromString("#182235"),(Color)ColorConverter.ConvertFromString("#10131A"),new Point(0,.35),new Point(1,1))};
        ApplyProfile();ShowExperience();
        _poll.Tick+=async(_,_)=>await Poll();if(!qa)_poll.Start();
        if(!qa)CompositionTarget.Rendering+=Render;
        Closed+=(_,_)=>{_closed=true;_poll.Stop();CompositionTarget.Rendering-=Render;_orbit?.Close();_local.Dispose();_media.Dispose();};
        if(!qa)Loaded+=async(_,_)=>{await Poll();if(_settings.OrbitEnabled)ShowOrbit();};
    }
    private void ShowExperience(){
        _body.Children.Clear();_body.ColumnDefinitions.Clear();if(_experience!=null){_body.Children.Add(_experience);return;}var exp=new Grid();_experience=exp;exp.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(46,GridUnitType.Star)});exp.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(54,GridUnitType.Star)});
        var left=new DockPanel{Margin=new Thickness(0,0,20,0)};
        var info=new StackPanel();var label=Text("JETZT LÄUFT",12,true);label.Foreground=Secondary;info.Children.Add(label);info.Children.Add(_title);_artist.Foreground=Secondary;info.Children.Add(_artist);
        var actions=new WrapPanel();var open=Button("Lokale Musik öffnen");open.Click+=(_,_)=>OpenLocal();var demo=Button("Renaissance-Demo");demo.Click+=(_,_)=>OpenDemo();var ext=Button("Windows-Medien");ext.Click+=async(_,_)=>{_local.Dispose();_result=new();_line=-2;_lastEpoch=-1;await Poll();};actions.Children.Add(open);actions.Children.Add(demo);actions.Children.Add(ext);info.Children.Add(actions);
        DockPanel.SetDock(info,Dock.Top);left.Children.Add(info);left.Children.Add(_disc);exp.Children.Add(left);
        var right=new DockPanel();var head=Text("LIVING LYRICS",13,true);head.Foreground=Secondary;DockPanel.SetDock(head,Dock.Top);right.Children.Add(head);
        _tier.Foreground=Accent;DockPanel.SetDock(_tier,Dock.Top);right.Children.Add(_tier);
        _lyrics.Children.Clear();_previous.Foreground=Secondary;_next.Foreground=Secondary;_previous.Margin=_next.Margin=new Thickness(0,18,0,18);_lyrics.Children.Add(_previous);_lyrics.Children.Add(_current);_lyrics.Children.Add(_next);right.Children.Add(_lyrics);
        var card=Card(right);Grid.SetColumn(card,1);exp.Children.Add(card);_body.Children.Add(exp);_line=-2;
    }
    private void ShowSettings(){
        _body.Children.Clear();_body.ColumnDefinitions.Clear();
        var panel=new StackPanel();panel.Children.Add(Text("Einstellungen",30,true));panel.Children.Add(Text("Dein Erlebnis. Deine Kontrolle.",14));
        var profile=new ComboBox{ItemsSource=new[]{"Balanced","Hyper","Reduced Motion"},SelectedItem=_settings.Profile,Margin=new Thickness(0,8,0,12),MinHeight=34};panel.Children.Add(Text("Darstellung und Leistung",16,true));panel.Children.Add(profile);
        profile.SelectionChanged+=(_,_)=>{if(profile.SelectedItem is string s){_settings.Profile=s;ApplyProfile();Save();}};
        var reduced=new CheckBox{Content="Bewegung reduzieren",IsChecked=_settings.ReducedMotion,Foreground=White,Margin=new Thickness(0,8,0,8)};panel.Children.Add(reduced);reduced.Click+=(_,_)=>{_settings.ReducedMotion=reduced.IsChecked==true;ApplyProfile();Save();};
        panel.Children.Add(Text("ORBIT Micro-Dock",16,true));var orbit=new CheckBox{Content="ORBIT anzeigen (Vorschau)",IsChecked=_settings.OrbitEnabled,Foreground=White,Margin=new Thickness(0,8,0,8)};panel.Children.Add(orbit);orbit.Click+=(_,_)=>{_settings.OrbitEnabled=orbit.IsChecked==true;if(_settings.OrbitEnabled)ShowOrbit();else{_orbit?.Close();_orbit=null;}Save();};
        panel.Children.Add(Text("Audio & Datenschutz",16,true));panel.Children.Add(Text("Nur selbst ausgewählte lokale Dateien werden analysiert. Externe Windows-Sessions bleiben im Metadatenmodus. Keine Systemmix-Aufnahme und keine KI-Verarbeitung von Streaming-Inhalten.",14));
        panel.Children.Add(Text("Integrationen und Updates",16,true));panel.Children.Add(Text("Separater V13-Kanal. Automatische Updates bleiben deaktiviert, bis ein eigener signierter Feed eingerichtet ist.",14));var reset=Button("V13-Darstellung zurücksetzen");reset.Click+=(_,_)=>{_settings.Profile="Hyper";_settings.ReducedMotion=false;ApplyProfile();Save();ShowSettings();};panel.Children.Add(reset);
        _body.Children.Add(Card(new ScrollViewer{Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto}));
    }
    private void ShowDiagnostics(){
        _body.Children.Clear();_body.ColumnDefinitions.Clear();var p=new StackPanel();p.Children.Add(Text("Diagnose",30,true));p.Children.Add(Text("V13 · isolierter Entwicklungsbuild",16,true));p.Children.Add(Text("App-ID: "+V13Paths.AppId,14));p.Children.Add(Text("Daten und Einstellungen: "+V13Paths.Root,14));p.Children.Add(Text("Renderer: WPF + übernommene FLUID-PULSE-Geometrie",14));p.Children.Add(Text("Media: Windows GSMTC · lokale Datei",14));p.Children.Add(Text("GENESIS, Online-Lyrics und signierte V13-Updates: noch nicht integriert",14));p.Children.Add(Text("Quelle: "+(_local.FilePath!=null?"Lokale Datei":_session?.Source??"Keine Session"),14));_body.Children.Add(Card(p));
    }
    private void ApplyProfile(){_disc.HyperPulseEnabled=_settings.Profile!="Balanced";_disc.RotationEnabled=!_settings.ReducedMotion&&_settings.Profile!="Reduced Motion"&&_local.FilePath!=null;}
    private void Save()=>V13Paths.Save("settings.json",_settings);
    private void OpenLocal(){var picker=new OpenFileDialog{Filter="Audio|*.wav;*.mp3;*.flac;*.m4a;*.aac;*.wma",CheckFileExists=true};if(picker.ShowDialog(this)!=true)return;try{OpenPath(picker.FileName,false);}catch(Exception ex){_status.Text="Lokale Datei konnte nicht geöffnet werden: "+ex.GetType().Name;}}
    private void OpenDemo(){try{OpenPath(Assets("demo.wav"),true);}catch(Exception ex){_status.Text="Demo nicht verfügbar: "+ex.GetType().Name;}}
    private void OpenPath(string path,bool demo){
        _local.Open(path);_line=-2;
        _result=demo?LocalLyrics.Demo(Assets("demo_timing.json")):LocalLyrics.FromSidecar(path,_local.Duration);
        BitmapSource? cover=null;if(demo){var bmp=new BitmapImage();bmp.BeginInit();bmp.UriSource=new Uri(Assets("ARTWORK_1.png"));bmp.CacheOption=BitmapCacheOption.OnLoad;bmp.EndInit();bmp.Freeze();cover=bmp;}
        _title.Text=demo?"Horizont":Path.GetFileNameWithoutExtension(path);_artist.Text=demo?"Originale Designstudie · synthetisches Demo-Audio":"Lokale Datei · eigene Audioquelle";_tier.Text=_result.Tier;_disc.SetPaletteImmediate(cover==null?AlbumPalette.Neutral:AlbumPalette.Analyze(cover));_disc.SetTrack(true,cover,true);_lastPlaying=true;ApplyProfile();_status.Text=demo?"Demo-Wortzeiten sind manuell gesetzt, keine Gesangsausrichtung.":"Lokale Audioanalyse aktiv.";
    }
    private async Task Poll(){
        if(_reading||_closed||_local.FilePath!=null)return;_reading=true;
        try{var s=await _media.ReadAsync();if(_closed||_local.FilePath!=null)return;_session=s;
            if(s==null||string.IsNullOrWhiteSpace(s.Title)){_title.Text="Keine Wiedergabe";_artist.Text="Keine unterstützte Windows-Mediensitzung";_result=new();_tier.Text="UNAVAILABLE";_lastEpoch=-1;_clock.Set(0,null,false,1,Stopwatch.GetTimestamp());return;}
            _clock.Set(s.Position,s.Duration,s.Playing,s.Rate,Stopwatch.GetTimestamp());_title.Text=s.Title;_artist.Text=s.Artist+" · "+s.Source;
            if(s.Epoch!=_lastEpoch){_lastEpoch=s.Epoch;_result=new();_line=-2;_disc.SetTrack(false,null,true);_disc.SetPaletteImmediate(AlbumPalette.Neutral);_disc.RotationEnabled=false;}
            _tier.Text="METADATENMODUS";_status.Text="Windows-Mediensitzung · keine Audioanalyse oder KI-Ingestion.";
        }catch(Exception ex){_status.Text="Mediensitzung vorübergehend nicht verfügbar: "+ex.GetType().Name;}
        finally{_reading=false;}
    }
    private async Task Control(string command){
        try{if(_local.FilePath!=null){if(command=="toggle")_local.Toggle();else _status.Text="Keine lokale Wiedergabeliste verfügbar.";return;}
            if(_session==null)return;if(command=="toggle")command=_session.Playing?"pause":"play";
            if(!await _media.Command(command))_status.Text="Diese Aktion wird von der Quelle nicht unterstützt.";await Poll();
        }catch(Exception ex){_status.Text="Wiedergabesteuerung: "+ex.GetType().Name;}
    }
    private void Render(object? sender,EventArgs e){
        if(_closed||WindowState==WindowState.Minimized||!IsVisible)return;
        long tick=_motion.ElapsedTicks;double dt=Math.Clamp((tick-_lastTick)/(double)Stopwatch.Frequency,0,.2);_lastTick=tick;
        bool local=_local.FilePath!=null,playing=local?_local.Playing:_session?.Playing==true;
        double pos=local?_local.Position:_clock.At(Stopwatch.GetTimestamp()),dur=local?_local.Duration:_session?.Duration??0;
        if(local){if(playing!=_lastPlaying){_disc.SetTrack(playing,null,false);_lastPlaying=playing;}_local.Snapshot(_bands);_disc.Tick(dt,playing?_bands:null);}else _disc.Tick(dt,null);
        _play.Content=playing?"Ⅱ":"▶";_play.IsEnabled=local||(_session!=null&&(playing?_session.CanPause:_session.CanPlay));_prev.IsEnabled=!local&&_session?.CanPrev==true;_nextButton.IsEnabled=!local&&_session?.CanNext==true;
        _seek.IsEnabled=local||_session?.CanSeek==true;
        if(!_seek.IsMouseCaptureWithin){_updatingSeek=true;_seek.Maximum=Math.Max(1,dur);_seek.Value=Math.Clamp(pos,0,_seek.Maximum);_updatingSeek=false;}
        _time.Text=Fmt(pos);_duration.Text=dur>0?Fmt(dur):"—";UpdateLyrics(pos);
    }
    private static string Fmt(double ms)=>TimeSpan.FromMilliseconds(Math.Clamp(ms,0,86400000)).ToString(@"mm\:ss");
    private void UpdateLyrics(double pos){
        var lines=_result.Lines;int i=Array.FindLastIndex(lines,l=>l.Start<=pos&&pos<l.End);
        if(i!=_line){_line=i;_wordRuns.Clear();_current.Inlines.Clear();_previous.Text=i>0?lines[i-1].Text:"";_next.Text=i>=0&&i+1<lines.Length?lines[i+1].Text:"";
            if(i<0){_current.Text=lines.Length==0?"Keine synchronisierten Lyrics":" ";return;}
            if(_result.Tier=="PLAIN_LYRICS"){_current.Text=string.Join("\n",lines.Select(x=>x.Text));return;}
            var line=lines[i];if(line.Words.Length==0){_current.Text=line.Text;return;}
            foreach(var word in line.Words){var run=new Run(word.Text){Foreground=Secondary};_current.Inlines.Add(run);if(_result.Tier.StartsWith("DEMO",StringComparison.Ordinal))_current.Inlines.Add(new Run(" "));_wordRuns.Add((run,word));}
        }
        foreach(var (run,w) in _wordRuns){
            double f=Math.Clamp((pos-w.Start)/(w.End-w.Start),0,1);
            if(f<=0)run.Foreground=Secondary;else if(f>=1)run.Foreground=White;else{var g=new LinearGradientBrush{StartPoint=new Point(0,.5),EndPoint=new Point(1,.5)};g.GradientStops.Add(new GradientStop(((SolidColorBrush)White).Color,0));g.GradientStops.Add(new GradientStop(((SolidColorBrush)White).Color,f));g.GradientStops.Add(new GradientStop(((SolidColorBrush)Secondary).Color,f));g.GradientStops.Add(new GradientStop(((SolidColorBrush)Secondary).Color,1));run.Foreground=g;}
        }
    }
    internal void QaDemo(double position,float[] levels){
        _title.Text="Horizont";_artist.Text="Originale Designstudie · synthetisches Demo-Audio";_result=LocalLyrics.Demo(Assets("demo_timing.json"));_tier.Text=_result.Tier;_line=-2;
        var bmp=new BitmapImage();bmp.BeginInit();bmp.UriSource=new Uri(Assets("ARTWORK_1.png"));bmp.CacheOption=BitmapCacheOption.OnLoad;bmp.EndInit();bmp.Freeze();
        _disc.RotationEnabled=true;_disc.SetPaletteImmediate(AlbumPalette.Analyze(bmp));_disc.SetTrack(true,bmp,true);
        for(int i=0;i<60;i++)_disc.Tick(1.0/60,levels);
        _seek.Maximum=8000;_seek.Value=position;_time.Text=Fmt(position);_duration.Text="00:08";UpdateLyrics(position);_status.Text="QA · synthetisches Demo, keine Gesangsausrichtung";
    }
    internal void QaNavigate(string page){if(page=="settings")ShowSettings();else if(page=="diagnostics")ShowDiagnostics();else ShowExperience();}
    internal string QaCurrentLine=>string.Concat(_current.Inlines.OfType<Run>().Select(x=>x.Text));    private void ShowOrbit(){if(_orbit!=null)return;_orbit=new OrbitWindow(async c=>await Control(c),s=>_status.Text=s);_orbit.Closed+=(_,_)=>_orbit=null;_orbit.Show();}
}
