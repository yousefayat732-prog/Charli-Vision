using System;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Animation;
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
    public double OrbitScale{get;set;}=1; public string OrbitHotkey{get;set;}="Alt+M";
    internal static RenaissanceSettings Load(){
        try{var p=Path.Combine(V13Paths.Root,"settings.json");if(File.Exists(p)&&new FileInfo(p).Length<65536){var s=JsonSerializer.Deserialize<RenaissanceSettings>(File.ReadAllText(p));if(s?.SchemaVersion==1){s.OrbitScale=double.IsFinite(s.OrbitScale)?Math.Clamp(s.OrbitScale,.5,1.5):1;s.Profile=s.Profile is "Balanced" or "Hyper" or "Reduced Motion"?s.Profile:"Hyper";s.OrbitHotkey=s.OrbitHotkey is "Alt+M" or "Ctrl+Alt+M" or "Ctrl+Shift+M" or "Ctrl+Alt+F9" or "Ctrl+Alt+F10" or "Ctrl+Alt+F11"?s.OrbitHotkey:"Alt+M";return s;}}}catch{}
        return new();
    }
}
internal sealed class RenaissanceWindow : Window
{
    private readonly MediaBroker _media=new(); private readonly LrcLibProvider _online=new(); private readonly LyricsResolver _resolver; private readonly EpochGate _localEpoch=new(); private (long Epoch,CancellationToken Token) _localRequest; private bool _demoLocal;
    private readonly LocalPlayer _local=new();
    private readonly Timeline _clock=new();
    private RenaissanceSettings _settings=RenaissanceSettings.Load();
    private readonly float[] _bands=new float[92];
    private readonly VinylVisual _disc=new(){HyperPulseEnabled=true,TargetRotationRpm=10};
    private readonly TextBlock _title=Text("Keine Wiedergabe",30,true),_artist=Text("Wähle eine lokale Audiodatei oder eine Windows-Mediensitzung.",14),_tier=Text("UNAVAILABLE",12),_status=Text("Bereit",13),_time=Text("00:00",13),_duration=Text("—",13);
    private readonly TextBlock _previous=Text("",20,true),_current=Text("",25,true),_next=Text("",20,true);
    private readonly Slider _seek=new(){Minimum=0,Maximum=1,VerticalAlignment=VerticalAlignment.Center,IsMoveToPointEnabled=true};
    private readonly Grid _lyrics=new(){VerticalAlignment=VerticalAlignment.Stretch,ClipToBounds=true};
    private readonly ScrollViewer _currentScroll=new(){VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,VerticalContentAlignment=VerticalAlignment.Center};
    private readonly Grid _body=new();
    private readonly Button _play=Button("▶"),_prev=Button("‹"),_nextButton=Button("›");
    private readonly DispatcherTimer _poll=new(){Interval=TimeSpan.FromMilliseconds(350)};
    private readonly Stopwatch _motion=Stopwatch.StartNew();
    private SessionView? _session;
    private LocalLyrics _result=new();
    private long _lastEpoch=-1,_lastTick;
    private bool _reading,_closed,_updatingSeek,_lastPlaying,_renderSubscribed,_qaMode; private Grid? _experience;private ScrollViewer? _experienceHost;private DockPanel? _experienceLeft;private Border? _experienceRight;private bool _narrow;private bool _isolatedRun;
    private int _line=-2; private double _lastLyricsPosition=double.NaN;
    private readonly System.Collections.Generic.List<(Run Run,WordTiming Timing,LinearGradientBrush Mask)> _wordRuns=new();
    private readonly ComboBox _sourcePicker=new(){MinWidth=150,MaxWidth=320,Margin=new Thickness(4),MinHeight=36};
    private bool _refreshingSources;private long _lastControlsTick;private bool _controlBusy;
    private static bool RightToLeft(string text)=>text.Any(c=>c>=0x0590&&c<=0x08ff);
    private static LinearGradientBrush WordMask(string text){
        bool rtl=RightToLeft(text);var g=new LinearGradientBrush{StartPoint=new Point(rtl?1:0,.5),EndPoint=new Point(rtl?0:1,.5)};
        g.GradientStops.Add(new GradientStop(((SolidColorBrush)White).Color,0));g.GradientStops.Add(new GradientStop(((SolidColorBrush)White).Color,0));g.GradientStops.Add(new GradientStop(((SolidColorBrush)Secondary).Color,0));g.GradientStops.Add(new GradientStop(((SolidColorBrush)Secondary).Color,1));return g;
    }
    private OrbitWindow? _orbit;private BitmapSource? _ownCover;
    private static Brush B(string hex)=>new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
    private static readonly Brush BackgroundBrush=B("#10131A"),Surface=B("#1B202A"),Secondary=B("#B0B5C4"),Accent=B("#A8C7DD"),White=B("#F2F1F4"),BorderBrushToken=B("#343B4B");
    private static TextBlock Text(string text,double size,bool bold=false)=>new(){Text=text,FontSize=size,FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal,Foreground=White,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,4)};
        private static Button Button(string label){
        var b=new Button{Content=label,Padding=new Thickness(14,8,14,8),Margin=new Thickness(4),Foreground=White,Background=Surface,BorderBrush=BorderBrushToken,Cursor=System.Windows.Input.Cursors.Hand,MinHeight=36};
        var template=new ControlTemplate(typeof(Button));var border=new FrameworkElementFactory(typeof(Border));border.SetValue(Border.CornerRadiusProperty,new CornerRadius(10));border.SetValue(Border.BorderThicknessProperty,new Thickness(1));foreach(var p in new[]{(Border.BackgroundProperty,"Background"),(Border.BorderBrushProperty,"BorderBrush"),(Border.PaddingProperty,"Padding")})border.SetBinding(p.Item1,new System.Windows.Data.Binding(p.Item2){RelativeSource=new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent)});
        var cp=new FrameworkElementFactory(typeof(ContentPresenter));cp.SetValue(ContentPresenter.HorizontalAlignmentProperty,HorizontalAlignment.Center);cp.SetValue(ContentPresenter.VerticalAlignmentProperty,VerticalAlignment.Center);border.AppendChild(cp);template.VisualTree=border;
        var hover=new Trigger{Property=UIElement.IsMouseOverProperty,Value=true};hover.Setters.Add(new Setter(System.Windows.Controls.Control.BackgroundProperty,B("#2C3A4B")));template.Triggers.Add(hover);var disabled=new Trigger{Property=UIElement.IsEnabledProperty,Value=false};disabled.Setters.Add(new Setter(UIElement.OpacityProperty,.45));template.Triggers.Add(disabled);var focus=new Trigger{Property=UIElement.IsKeyboardFocusedProperty,Value=true};focus.Setters.Add(new Setter(System.Windows.Controls.Control.BorderBrushProperty,Accent));template.Triggers.Add(focus);b.Template=template;return b;
    }
    private static void A11y(DependencyObject element,string id,string? name=null){
        AutomationProperties.SetAutomationId(element,id);
        if(name!=null)AutomationProperties.SetName(element,name);
    }
    private readonly DispatcherTimer _seekCommit=new(){Interval=TimeSpan.FromMilliseconds(120)};
    private bool _seekPending,_gamingProtected;
    private readonly DispatcherTimer _settingsCommit=new(){Interval=TimeSpan.FromMilliseconds(250)};
    private async Task CommitSeek(){
        _seekCommit.Stop();
        if(!_seekPending||_closed)return;
        _seekPending=false;
        try{if(_local.FilePath!=null)_local.Seek(_seek.Value);else if(_session?.CanSeek==true&&!_isolatedRun)await _media.Command("seek",_seek.Value);}
        catch(Exception ex){_status.Text="Seek: "+ex.GetType().Name;}
    }
    internal void QaStartUiSession(){
        if(!_isolatedRun)throw new InvalidOperationException("Isolated UI QA required.");
        _settings.OrbitHotkey="Ctrl+Alt+F11";
        OpenPath(Assets("demo.wav"),true,0);
    }
    private static Border Card(UIElement content)=>new(){Child=content,Background=Surface,CornerRadius=new CornerRadius(20),BorderBrush=BorderBrushToken,BorderThickness=new Thickness(1),Padding=new Thickness(24)};
    private static string Assets(string name)=>Path.Combine(AppContext.BaseDirectory,"RenaissanceAssets",name);
    internal RenaissanceWindow(bool qa=false,bool isolatedRun=false){_qaMode=qa;_isolatedRun=isolatedRun;if(isolatedRun)_settings=new RenaissanceSettings();RenaissanceTheme.Apply(this); System.Windows.Automation.AutomationProperties.SetName(_play,"Wiedergabe oder Pause");System.Windows.Automation.AutomationProperties.SetName(_prev,"Vorheriger Titel");System.Windows.Automation.AutomationProperties.SetName(_nextButton,"Naechster Titel");System.Windows.Automation.AutomationProperties.SetName(_seek,"Wiedergabeposition");System.Windows.Automation.AutomationProperties.SetName(_sourcePicker,"Medienquelle"); _resolver=new LyricsResolver(new ILyricsProvider[]{_online});_localRequest=_localEpoch.Advance();
        Title="Charli Vision — Renaissance";A11y(this,"vision.main");A11y(_play,"playback.toggle","Wiedergabe oder Pause");A11y(_prev,"playback.previous","Vorheriger Titel");A11y(_nextButton,"playback.next","Nächster Titel");A11y(_seek,"playback.seek","Wiedergabeposition in Millisekunden");A11y(_sourcePicker,"source.selector","Medienquelle");A11y(_title,"track.title");A11y(_tier,"lyrics.tier");A11y(_current,"lyrics.current");A11y(_time,"playback.time");A11y(_status,"vision.status");MinWidth=720;MinHeight=540;
        // Give the record room on larger monitors while keeping smaller work areas usable.
        Width=Math.Max(MinWidth,Math.Min(1400,SystemParameters.WorkArea.Width-40));
        Height=Math.Max(MinHeight,Math.Min(900,SystemParameters.WorkArea.Height-40));
        WindowStartupLocation=WindowStartupLocation.CenterScreen;Background=BackgroundBrush;FontFamily=new FontFamily("Segoe UI Variable, Segoe UI");Foreground=White;
        var root=new DockPanel{Margin=new Thickness(28)};
        var header=new DockPanel{LastChildFill=true,Margin=new Thickness(0,0,0,20)};
        var brand=new StackPanel();brand.Children.Add(Text("CHARLI",18,true));var v=Text("VISION  /  RENAISSANCE",12);v.Foreground=Accent;brand.Children.Add(v);DockPanel.SetDock(brand,Dock.Left);header.Children.Add(brand);
        var nav=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};
        foreach(var p in new[]{("Erlebnis",(Action)ShowExperience),("Einstellungen",ShowSettings),("Diagnose",ShowDiagnostics)}){var b=Button(p.Item1);A11y(b,p.Item1=="Erlebnis"?"nav.experience":p.Item1=="Einstellungen"?"nav.settings":"nav.diagnostics",p.Item1);b.Click+=(_,_)=>p.Item2();nav.Children.Add(b);}
        header.Children.Add(nav);DockPanel.SetDock(header,Dock.Top);root.Children.Add(header);
        var footer=new DockPanel{Margin=new Thickness(0,16,0,0)};var controls=new StackPanel{Orientation=Orientation.Horizontal};
        _prev.Click+=async(_,_)=>await Control("previous");_play.Click+=async(_,_)=>await Control("toggle");_nextButton.Click+=async(_,_)=>await Control("next");
        controls.Children.Add(_prev);controls.Children.Add(_play);controls.Children.Add(_nextButton);DockPanel.SetDock(controls,Dock.Right);footer.Children.Add(controls);
        DockPanel.SetDock(_duration,Dock.Right);_duration.Margin=new Thickness(12);footer.Children.Add(_duration);DockPanel.SetDock(_time,Dock.Left);_time.Margin=new Thickness(12);footer.Children.Add(_time);footer.Children.Add(_seek);
        var footerStack=new StackPanel();var footerCard=Card(footer);footerCard.Padding=new Thickness(14,8,14,8);footerStack.Children.Add(footerCard);_status.Foreground=Secondary;footerStack.Children.Add(_status);DockPanel.SetDock(footerStack,Dock.Bottom);root.Children.Add(footerStack);
                _seek.ValueChanged+=(_,_)=>{if(_updatingSeek||_qaMode||!_seek.IsEnabled)return;_seekPending=true;_seekCommit.Stop();if(!_seek.IsMouseCaptureWithin)_seekCommit.Start();};
        _seekCommit.Tick+=async(_,_)=>await CommitSeek();_settingsCommit.Tick+=(_,_)=>{_settingsCommit.Stop();Save();};
        _seek.PreviewMouseLeftButtonUp+=async(_,_)=>await CommitSeek();
        _seek.LostMouseCapture+=(_,_)=>{if(_seekPending)_seekCommit.Start();};
        root.Children.Add(_body);Content=new Border{Child=root,Background=new LinearGradientBrush((Color)ColorConverter.ConvertFromString("#182235"),(Color)ColorConverter.ConvertFromString("#10131A"),new Point(0,.35),new Point(1,1))};
        ApplyProfile();ShowExperience();
        _poll.Tick+=async(_,_)=>{if(!_isolatedRun)SetGamingProtection(DisplayProbe.FullscreenForeground());await Poll();if(!_renderSubscribed)Render(null,EventArgs.Empty);RefreshOrbit();};if(!qa)_poll.Start();
        if(!qa){IsVisibleChanged+=(_,_)=>RefreshRendering();StateChanged+=(_,_)=>RefreshRendering();}
        Closed+=(_,_)=>{_closed=true;if(_settingsCommit.IsEnabled){_settingsCommit.Stop();Save();}_seekCommit.Stop();_poll.Stop();CompositionTarget.Rendering-=Render;_orbit?.Close();_localEpoch.Dispose();_local.Dispose();_media.Dispose();_online.Dispose();};
        if(!qa)Loaded+=async(_,_)=>{await Poll();if(_settings.OrbitEnabled)ShowOrbit();};
    }
    private void ShowExperience(){
        _body.Children.Clear();_body.ColumnDefinitions.Clear();if(_experience!=null){_body.Children.Add(_experienceHost!);UpdateResponsive();RefreshRendering();return;}var exp=new Grid();_experience=exp;exp.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(46,GridUnitType.Star)});exp.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(54,GridUnitType.Star)});
        var left=new DockPanel{Margin=new Thickness(0,0,20,0)};_experienceLeft=left;
        var info=new StackPanel();var label=Text("JETZT LÄUFT",12,true);label.Foreground=Secondary;info.Children.Add(label);info.Children.Add(_title);_artist.Foreground=Secondary;info.Children.Add(_artist);
        var actions=new WrapPanel();var open=Button("Lokale Musik öffnen");open.Click+=(_,_)=>OpenLocal();var demo=Button("Renaissance-Demo");demo.Click+=(_,_)=>OpenDemo();var art=Button("Eigenes Cover auswählen");art.Click+=(_,_)=>ChooseOwnArtwork();actions.Children.Add(art);var ext=Button("Windows-Medien");ext.Click+=async(_,_)=>{_seekCommit.Stop();_seekPending=false;_localRequest=_localEpoch.Advance();_local.Dispose();_sourcePicker.IsEnabled=true;RefreshRendering();_result=new();_line=-2;_lastEpoch=-1;await Poll();};actions.Children.Add(open);actions.Children.Add(demo);actions.Children.Add(ext);var lyricsSearch=Button("Online-Lyrics (lokal)");lyricsSearch.Click+=async(_,_)=>await SearchLocalLyrics();actions.Children.Add(lyricsSearch);var genesis=Button("GENESIS");genesis.Click+=async(_,_)=>await OpenGenesis();actions.Children.Add(genesis);actions.Children.Add(_sourcePicker);_sourcePicker.SelectionChanged+=async(_,_)=>{if(_refreshingSources)return;_seekCommit.Stop();_seekPending=false;_media.Select(_sourcePicker.SelectedIndex<=0?null:_sourcePicker.SelectedItem as string);_session=null;_lastEpoch=-1;_result=new();_line=-2;_clock.Set(0,null,false,1,Stopwatch.GetTimestamp());await Poll();};var sourceExpander=new Expander{Header="Quelle & Lyrics",Foreground=Secondary,FontSize=13,Content=actions,Margin=new Thickness(0,5,0,0),IsExpanded=false};A11y(sourceExpander,"source.expand","Quelle und Lyrics");A11y(open,"source.openFile");A11y(demo,"source.demo");A11y(art,"source.artwork");A11y(ext,"source.windows");A11y(lyricsSearch,"lyrics.search");A11y(genesis,"lyrics.genesis");if(_isolatedRun){ext.IsEnabled=false;lyricsSearch.IsEnabled=false;genesis.IsEnabled=false;open.IsEnabled=false;art.IsEnabled=false;}info.Children.Add(sourceExpander);
        DockPanel.SetDock(info,Dock.Top);left.Children.Add(info);left.Children.Add(_disc);exp.Children.Add(left);
        var right=new DockPanel();var head=Text("LIVING LYRICS",13,true);head.Foreground=Secondary;DockPanel.SetDock(head,Dock.Top);right.Children.Add(head);
        _tier.Foreground=Accent;DockPanel.SetDock(_tier,Dock.Top);right.Children.Add(_tier);
        _lyrics.Children.Clear();_lyrics.RowDefinitions.Clear();
        _lyrics.RowDefinitions.Add(new RowDefinition{Height=new GridLength(1,GridUnitType.Star)});
        _lyrics.RowDefinitions.Add(new RowDefinition{Height=new GridLength(1.7,GridUnitType.Star)});
        _lyrics.RowDefinitions.Add(new RowDefinition{Height=new GridLength(1,GridUnitType.Star)});
        _previous.Foreground=Secondary;_next.Foreground=Secondary;
        _previous.VerticalAlignment=_next.VerticalAlignment=VerticalAlignment.Center;
        _previous.TextTrimming=_next.TextTrimming=TextTrimming.CharacterEllipsis;
        _previous.ClipToBounds=_next.ClipToBounds=true;
        _previous.Margin=_next.Margin=new Thickness(0,6,0,6);
        _currentScroll.Content=_current;_current.VerticalAlignment=VerticalAlignment.Center;
        Grid.SetRow(_previous,0);Grid.SetRow(_currentScroll,1);Grid.SetRow(_next,2);
        _lyrics.Children.Add(_previous);_lyrics.Children.Add(_currentScroll);_lyrics.Children.Add(_next);right.Children.Add(_lyrics);
        var card=Card(right);_experienceRight=card;Grid.SetColumn(card,1);exp.Children.Add(card);_experienceHost=new ScrollViewer{Content=exp,VerticalScrollBarVisibility=ScrollBarVisibility.Disabled,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};_body.Children.Add(_experienceHost);_body.SizeChanged+=(_,_)=>UpdateResponsive();_line=-2;UpdateResponsive();RefreshRendering();
    }
    private void UpdateResponsive(){
        if(_experience==null||_experienceHost==null||_experienceLeft==null||_experienceRight==null)return;
        bool narrow=_body.ActualWidth>0&&_body.ActualWidth<820;
        if(narrow==_narrow&&_experience.ColumnDefinitions.Count>0)return;
        _narrow=narrow;_experience.ColumnDefinitions.Clear();_experience.RowDefinitions.Clear();
        if(narrow){
            _experience.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
            _experience.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
            _experience.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
            Grid.SetRow(_experienceLeft,0);Grid.SetColumn(_experienceLeft,0);_experienceLeft.Margin=new Thickness(0,0,0,14);_experienceLeft.Height=370;
            Grid.SetRow(_experienceRight,1);Grid.SetColumn(_experienceRight,0);_experienceRight.MinHeight=320;
            _experienceHost.VerticalScrollBarVisibility=ScrollBarVisibility.Auto;
        }else{
            _experience.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(46,GridUnitType.Star)});
            _experience.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(54,GridUnitType.Star)});
            _experience.RowDefinitions.Add(new RowDefinition{Height=new GridLength(1,GridUnitType.Star)});
            Grid.SetRow(_experienceLeft,0);Grid.SetColumn(_experienceLeft,0);_experienceLeft.Margin=new Thickness(0,0,20,0);_experienceLeft.Height=double.NaN;
            Grid.SetRow(_experienceRight,0);Grid.SetColumn(_experienceRight,1);_experienceRight.MinHeight=0;
            _experienceHost.VerticalScrollBarVisibility=ScrollBarVisibility.Disabled;
        }
    }
    private void ShowSettings(){
        _body.Children.Clear();_body.ColumnDefinitions.Clear();RefreshRendering();
        var panel=new StackPanel();panel.Children.Add(Text("Einstellungen",30,true));panel.Children.Add(Text("Dein Erlebnis. Deine Kontrolle.",14));
        var profile=new ComboBox{ItemsSource=new[]{"Balanced","Hyper","Reduced Motion"},SelectedItem=_settings.Profile,Margin=new Thickness(0,8,0,12),MinHeight=34};panel.Children.Add(Text("Darstellung und Leistung",16,true));A11y(profile,"settings.profile","Darstellungsprofil");panel.Children.Add(profile);
        profile.SelectionChanged+=(_,_)=>{if(profile.SelectedItem is string s){_settings.Profile=s;ApplyProfile();Save();}};
        var reduced=new CheckBox{Content="Bewegung reduzieren",IsChecked=_settings.ReducedMotion,Foreground=White,Margin=new Thickness(0,8,0,8)};A11y(reduced,"settings.reducedMotion","Bewegung reduzieren");panel.Children.Add(reduced);void ChangeReduced(){_settings.ReducedMotion=reduced.IsChecked==true;ApplyProfile();Save();}reduced.Checked+=(_,_)=>ChangeReduced();reduced.Unchecked+=(_,_)=>ChangeReduced();
        panel.Children.Add(Text("ORBIT Micro-Dock",16,true));var orbit=new CheckBox{Content="ORBIT anzeigen (Vorschau)",IsChecked=_settings.OrbitEnabled,Foreground=White,Margin=new Thickness(0,8,0,8)};A11y(orbit,"settings.orbitEnabled","ORBIT anzeigen");panel.Children.Add(orbit);void ChangeOrbit(){_settings.OrbitEnabled=orbit.IsChecked==true;if(_settings.OrbitEnabled)ShowOrbit();else{_orbit?.Close();_orbit=null;}Save();}orbit.Checked+=(_,_)=>ChangeOrbit();orbit.Unchecked+=(_,_)=>ChangeOrbit();
                var hotkeys=new ComboBox{ItemsSource=new[]{"Alt+M","Ctrl+Alt+M","Ctrl+Shift+M","Ctrl+Alt+F9","Ctrl+Alt+F10","Ctrl+Alt+F11"},SelectedItem=_settings.OrbitHotkey,Margin=new Thickness(0,8,0,8),MinHeight=34};panel.Children.Add(Text("ORBIT Tastenkombination",14));A11y(hotkeys,"settings.orbitHotkey","ORBIT Tastenkombination");panel.Children.Add(hotkeys);
        bool changing=false;hotkeys.SelectionChanged+=(_,_)=>{if(changing||hotkeys.SelectedItem is not string key)return;if(_orbit!=null&&!_orbit.Rebind(key)){changing=true;hotkeys.SelectedItem=_settings.OrbitHotkey;changing=false;return;}_settings.OrbitHotkey=key;Save();};
        var scale=new Slider{Minimum=.5,Maximum=1.5,TickFrequency=.1,IsSnapToTickEnabled=true,Value=_settings.OrbitScale};panel.Children.Add(Text("ORBIT Größe 50–150 %",14));A11y(scale,"settings.orbitScale","ORBIT Größe");panel.Children.Add(scale);scale.ValueChanged+=(_,_)=>{_settings.OrbitScale=scale.Value;_orbit?.Configure(scale.Value,_settings.ReducedMotion||_settings.Profile=="Reduced Motion");_settingsCommit.Stop();_settingsCommit.Start();};scale.PreviewMouseLeftButtonUp+=(_,_)=>Save();scale.LostKeyboardFocus+=(_,_)=>Save();scale.ValueChanged+=(_,_)=>{if(!scale.IsMouseCaptureWithin)Save();};
        panel.Children.Add(Text("Audio & Datenschutz",16,true));panel.Children.Add(Text("Nur selbst ausgewählte lokale Dateien werden analysiert. Externe Windows-Sessions bleiben im Metadatenmodus. Keine Systemmix-Aufnahme und keine KI-Verarbeitung von Streaming-Inhalten.",14));
                panel.Children.Add(Text("Beta-Einstellungen übernehmen",16,true));
        panel.Children.Add(Text("Nur kompatible Darstellungswerte. Die Beta wird nicht verändert. Hotkeys, Updates, KI und private Caches bleiben getrennt.",14));
        var migrate=Button("Vorschau der Übernahme");migrate.Click+=(_,_)=>{
            try{
                var plan=RenaissanceMigration.Preview(RenaissanceMigration.BetaSettings,_settings);
                if(plan.Changes.Length==0){_status.Text="Keine kompatiblen Unterschiede.";return;}
                if(MessageBox.Show(this,string.Join(Environment.NewLine,plan.Changes),"Darstellung übernehmen?",MessageBoxButton.YesNo,MessageBoxImage.Question)!=MessageBoxResult.Yes)return;
                _settings=RenaissanceMigration.Commit(plan,RenaissanceMigration.BetaSettings,V13Paths.Root);ApplyProfile();ShowSettings();_status.Text="Darstellung übernommen. Rückgängig verfügbar.";
            }catch(Exception ex){_status.Text="Migration: "+ex.GetType().Name;}
        };A11y(migrate,"settings.migrate");if(_isolatedRun)migrate.IsEnabled=false;panel.Children.Add(migrate);
        var rollback=Button("Übernahme rückgängig machen");rollback.IsEnabled=RenaissanceMigration.HasRollback(V13Paths.Root);
        rollback.Click+=(_,_)=>{try{_settings=RenaissanceMigration.Rollback(V13Paths.Root);ApplyProfile();ShowSettings();_status.Text="Vorherige Renaissance-Einstellungen wiederhergestellt.";}catch(Exception ex){_status.Text="Rollback: "+ex.GetType().Name;}};A11y(rollback,"settings.rollback");if(_isolatedRun)rollback.IsEnabled=false;panel.Children.Add(rollback);
        panel.Children.Add(Text("Integrationen und Updates",16,true));panel.Children.Add(Text("Separater V13-Kanal. Automatische Updates bleiben deaktiviert, bis ein eigener signierter Feed eingerichtet ist.",14));var reset=Button("V13-Darstellung zurücksetzen");reset.Click+=(_,_)=>{_settings.Profile="Hyper";_settings.ReducedMotion=false;ApplyProfile();Save();ShowSettings();};A11y(reset,"settings.reset");panel.Children.Add(reset);
        _body.Children.Add(Card(new ScrollViewer{Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto}));
    }
    private void ShowDiagnostics(){
        _body.Children.Clear();_body.ColumnDefinitions.Clear();RefreshRendering();var p=new StackPanel();p.Children.Add(Text("Diagnose",30,true));p.Children.Add(Text("V13 · isolierter Entwicklungsbuild",16,true));p.Children.Add(Text("App-ID: "+V13Paths.AppId,14));p.Children.Add(Text("Daten und Einstellungen: "+V13Paths.Root,14));p.Children.Add(Text("Renderer: WPF + übernommene FLUID-PULSE-Geometrie",14));p.Children.Add(Text("Media: Windows GSMTC · lokale Datei",14));p.Children.Add(Text("GENESIS: "+(RenaissanceGenesis.Ready?"Lokale Offline-Runtime vorhanden":"Runtime fehlt")+" · signierte V13-Updates noch nicht aktiviert. LRCLIB nur für ausdrücklich freigegebene lokale Tracks.",14));p.Children.Add(Text("Quelle: "+(_local.FilePath!=null?"Lokale Datei":_session?.Source??"Keine Session"),14));_body.Children.Add(Card(p));
    }
    private void ApplyProfile(){_disc.HyperPulseEnabled=_settings.Profile!="Balanced";_disc.RotationEnabled=!_settings.ReducedMotion&&_settings.Profile!="Reduced Motion"&&_local.FilePath!=null;_orbit?.Configure(_settings.OrbitScale,_settings.ReducedMotion||_settings.Profile=="Reduced Motion");}
    private void Save(){if(!_isolatedRun)V13Paths.Save("settings.json",_settings);}
    private void OpenLocal(){var picker=new OpenFileDialog{Filter="Audio|*.wav;*.mp3;*.flac;*.m4a;*.aac;*.wma",CheckFileExists=true};if(picker.ShowDialog(this)!=true)return;try{OpenPath(picker.FileName,false);}catch(Exception ex){_status.Text="Lokale Datei konnte nicht geöffnet werden: "+ex.GetType().Name;}}
    private void OpenDemo(){try{OpenPath(Assets("demo.wav"),true,_isolatedRun?0:1);}catch(Exception ex){_status.Text="Demo nicht verfügbar: "+ex.GetType().Name;}}
    private void ChooseOwnArtwork(){
        if(_local.FilePath==null){_status.Text="Wähle zuerst eine lokale Audiodatei aus.";return;}
        var picker=new OpenFileDialog{Title="Eigenes oder zur Darstellung freigegebenes Cover auswählen",Filter="Bilder|*.png;*.jpg;*.jpeg",CheckFileExists=true};
        if(picker.ShowDialog(this)!=true)return;
        try{
            ApplyOwnArtwork(picker.FileName);
        }catch(Exception ex){_status.Text="Cover konnte nicht geladen werden: "+ex.GetType().Name;}
    }
    private void ApplyOwnArtwork(string path){
        if(_local.FilePath==null)throw new InvalidOperationException("Local audio required.");
        var cover=RenaissanceArtwork.Load(path);
        _ownCover=cover;_disc.SetPaletteImmediate(AlbumPalette.Analyze(cover));
        _disc.SetTrack(_local.Playing,cover,true);RefreshOrbit();
        _status.Text="Eigenes Cover geladen. Beim Titelwechsel wird es zurückgesetzt.";
    }
    internal void QaApplyOwnArtwork(string path)=>ApplyOwnArtwork(path);
    internal BitmapSource? QaOwnArtwork=>_ownCover;
    private void OpenPath(string path,bool demo,float streamGain=1){
        _seekCommit.Stop();_seekPending=false;_localRequest=_localEpoch.Advance();_local.Open(path,streamGain);_sourcePicker.IsEnabled=false;_demoLocal=demo;_line=-2;_result=new();RefreshRendering();
        try{_result=demo?LocalLyrics.Demo(Assets("demo_timing.json")):LocalLyrics.FromSidecar(path,_local.Duration);}catch(Exception ex){_status.Text="Lyrics-Import: "+ex.GetType().Name;_result=new();}
        BitmapSource? cover=null;if(demo){var bmp=new BitmapImage();bmp.BeginInit();bmp.UriSource=new Uri(Assets("ARTWORK_1.png"));bmp.CacheOption=BitmapCacheOption.OnLoad;bmp.EndInit();bmp.Freeze();cover=bmp;}
        _ownCover=cover;_title.Text=demo?"Horizont":Path.GetFileNameWithoutExtension(path);_artist.Text=demo?"Originale Designstudie · synthetisches Demo-Audio":"Lokale Datei · eigene Audioquelle";_tier.Text=_result.Tier;_disc.SetPaletteImmediate(cover==null?AlbumPalette.Neutral:AlbumPalette.Analyze(cover));_disc.SetTrack(true,cover,true);_lastPlaying=true;ApplyProfile();_status.Text=demo?"Demo-Wortzeiten sind manuell gesetzt, keine Gesangsausrichtung.":"Lokale Audioanalyse aktiv.";
    }
    private CancellationTokenSource? _genesisCancel;
    private async Task OpenGenesis(){
        string? path=_local.FilePath;
        if(path==null||_demoLocal){_status.Text="GENESIS benötigt eine ausdrücklich ausgewählte lokale Audiodatei.";return;}
        if(!RenaissanceGenesis.Ready){_status.Text="Die isolierte GENESIS-Runtime oder die lokalen Modelle fehlen.";return;}
        if(_genesisCancel!=null){_genesisCancel.Cancel();return;}
        var dialog=new Window{Owner=this,Title="GENESIS AI NEXT · Offline",Width=500,Height=440,WindowStartupLocation=WindowStartupLocation.CenterOwner,Background=BackgroundBrush,Foreground=White,ResizeMode=ResizeMode.NoResize};
        RenaissanceTheme.Apply(dialog);var stack=new StackPanel{Margin=new Thickness(24)};
        stack.Children.Add(Text("Lokale KI-Analyse",24,true));
        stack.Children.Add(Text("Nur deine eigene oder zur Analyse freigegebene Datei. Kein Streaming-Capture, kein Upload, kein automatischer Modelldownload. CPU/int8, maximal vier Threads; beim Vollbild-Gaming wird die Analyse abgebrochen.",14));
        var mode=new ComboBox{ItemsSource=new[]{"Transkription (KI-Schätzung)","Alignment mit eigenem Text"},SelectedIndex=0,Margin=new Thickness(0,8,0,8)};stack.Children.Add(mode);
        var lang=new ComboBox{ItemsSource=new[]{"auto","en","de","es","fr","it","ar"},SelectedIndex=0,Margin=new Thickness(0,8,0,8)};stack.Children.Add(lang);
        var consent=new CheckBox{Content="Ich darf diese Audiodatei und ggf. den Text lokal verarbeiten.",Foreground=White,Margin=new Thickness(0,10,0,10)};stack.Children.Add(consent);
        var go=Button("Analyse starten");go.IsEnabled=false;consent.Checked+=(_,_)=>go.IsEnabled=true;consent.Unchecked+=(_,_)=>go.IsEnabled=false;
        go.Click+=(_,_)=>dialog.DialogResult=true;stack.Children.Add(go);dialog.Content=stack;
        if(dialog.ShowDialog()!=true)return;
        string language=lang.SelectedItem as string??"auto";string? ownText=null;
        if(mode.SelectedIndex==1){
            if(language!="en"){_status.Text="Aktuell ist nur das englische Alignment-Modell lokal verifiziert. Andere Sprachen können transkribiert werden.";return;}
            var pick=new OpenFileDialog{Filter="Eigener Liedtext|*.txt",CheckFileExists=true};
            if(pick.ShowDialog(this)!=true)return;
            if(new FileInfo(pick.FileName).Length>160000){_status.Text="Textdatei zu groß.";return;}
            ownText=File.ReadAllText(pick.FileName);
        }
        _localRequest=_localEpoch.Advance();var request=_localRequest;
        using var cts=CancellationTokenSource.CreateLinkedTokenSource(request.Token);_genesisCancel=cts;
        try{
            _status.Text="GENESIS analysiert lokal … Klick auf GENESIS bricht ab.";
            var progress=new Progress<int>(value=>{if(!_closed&&_localEpoch.Accept(request.Epoch))_status.Text=$"GENESIS · {value}% · Klick zum Abbrechen";});
            var result=await RenaissanceGenesis.Analyze(path,ownText,language,true,cts.Token,progress);
            if(_closed||!_localEpoch.Accept(request.Epoch))return;
            if(Rank(_result.Tier)<=1||ownText!=null&&Rank(_result.Tier)<3){_result=result.Lyrics;_line=-2;_tier.Text=_result.Tier;}
            _status.Text=$"GENESIS · lokale Schätzung · Wortabdeckung {result.Coverage:P0}. Vorhandene bessere Lyrics bleiben erhalten.";
        }catch(OperationCanceledException){if(!_closed&&_localEpoch.Accept(request.Epoch))_status.Text="GENESIS abgebrochen.";}
        catch(Exception ex){if(!_closed&&_localEpoch.Accept(request.Epoch))_status.Text="GENESIS: "+ex.GetType().Name+" · Offline-Runtime, Modell, Sprache oder Gaming-Schutz prüfen.";}
        finally{_genesisCancel=null;}
    }
    private async Task SearchLocalLyrics(){
        string? path=_local.FilePath;
        if(path==null||_demoLocal){_status.Text="Online-Suche nur für ausdrücklich ausgewählte lokale Musikdateien.";return;}
        if(MessageBox.Show(this,"Für diese Suche werden Titel, Künstler, Album und Dauer deiner lokalen Datei an LRCLIB gesendet. Bestätige nur, wenn du die nötigen Rechte zur Nutzung der betreffenden Liedtexte hast. Es werden weder Audio noch Dateipfad übertragen.","Online-Lyrics · Einzelfreigabe",MessageBoxButton.YesNo,MessageBoxImage.Question)!=MessageBoxResult.Yes)return;
        _localRequest=_localEpoch.Advance();var request=_localRequest;
        try{
            _status.Text="Online-Lyrics werden gesucht …";
            var file=await Windows.Storage.StorageFile.GetFileFromPathAsync(path).AsTask().WaitAsync(TimeSpan.FromSeconds(3),request.Token);
            var tags=await file.Properties.GetMusicPropertiesAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3),request.Token);
            if(!_localEpoch.Accept(request.Epoch)||_closed)return;
            var track=new AuthorizedTrack(tags.Title??"",tags.Artist??"",tags.Album??"",_local.Duration,true);
            if(!track.Valid){_status.Text="Eindeutige Titel-, Künstler- und Albumdaten fehlen. Lokale Lyrics bleiben erhalten.";return;}
            var outcome=await _resolver.Resolve(track,request.Token);
            if(_closed||!_localEpoch.Accept(request.Epoch))return;
            if(outcome.Lyrics!=null)TryApplyLyrics(request.Epoch,outcome.Lyrics);
            _status.Text="LRCLIB: "+outcome.Status+" · lokale Lyrics bleiben bei Fehlern erhalten.";
        }catch(OperationCanceledException){}catch(Exception ex){if(!_closed&&_localEpoch.Accept(request.Epoch))_status.Text="Lyrics-Suche: "+ex.GetType().Name;}
    }
    private bool TryApplyLyrics(long epoch,LocalLyrics lyrics){
        if(_closed||!_localEpoch.Accept(epoch)||Rank(lyrics.Tier)<=Rank(_result.Tier))return false;
        _result=lyrics;_line=-2;_tier.Text=_result.Tier;UpdateLyrics(_local.Position);return true;
    }
    internal async Task<bool> QaApplyDelayedLyrics(Task<LocalLyrics> provider){
        var request=_localRequest;var result=await provider;return TryApplyLyrics(request.Epoch,result);
    }
    private static int Rank(string tier)=>tier.Contains("WORD",StringComparison.Ordinal)?3:tier.Contains("LINE",StringComparison.Ordinal)?2:tier=="LOCAL_AI_ALIGNMENT"?2:tier is "PLAIN_LYRICS" or "ESTIMATED_TRANSCRIPTION"?1:0;
    private async Task Poll(){
        if(_reading||_closed||_local.FilePath!=null)return;_reading=true;
        try{var s=await _media.ReadAsync();if(_closed||_local.FilePath!=null)return;_session=s;
            var sources=new[]{"Automatische Quelle"}.Concat(_media.Sources).ToArray();
            if(!_sourcePicker.Items.Cast<string>().SequenceEqual(sources)){
                string? old=_sourcePicker.SelectedItem as string;_refreshingSources=true;
                try{_sourcePicker.ItemsSource=sources;_sourcePicker.SelectedItem=old!=null&&sources.Contains(old)?old:sources[0];}finally{_refreshingSources=false;}
            }
            if(s==null||string.IsNullOrWhiteSpace(s.Title)){_title.Text="Keine Wiedergabe";_artist.Text="Keine unterstützte Windows-Mediensitzung";_result=new();_line=-2;_session=null;_disc.SetTrack(false,null,true);_disc.SetPaletteImmediate(AlbumPalette.Neutral);_tier.Text="UNAVAILABLE";_lastEpoch=-1;_clock.Set(0,null,false,1,Stopwatch.GetTimestamp());return;}
            _clock.Set(s.Position,s.Duration,s.Playing,s.Rate,Stopwatch.GetTimestamp());_title.Text=s.Title;_artist.Text=s.Artist+" · "+s.Source;
            if(s.Epoch!=_lastEpoch){_ownCover=null;_lastEpoch=s.Epoch;_result=new();_line=-2;_disc.SetTrack(false,null,true);_disc.SetPaletteImmediate(AlbumPalette.Neutral);_disc.RotationEnabled=false;}
            _tier.Text="METADATENMODUS";_status.Text="Windows-Mediensitzung · keine Audioanalyse oder KI-Ingestion.";
        }catch(Exception ex){_session=null;_lastEpoch=-1;_result=new();_line=-2;_title.Text="Quelle nicht verfügbar";_tier.Text="UNAVAILABLE";_clock.Set(0,null,false,1,Stopwatch.GetTimestamp());_status.Text="Mediensitzung vorübergehend nicht verfügbar: "+ex.GetType().Name;}
        finally{_reading=false;}
    }
    private async Task Control(string command){if(_controlBusy)return;_controlBusy=true;
        try{if(_local.FilePath!=null){if(command=="toggle")_local.Toggle();else _status.Text="Keine lokale Wiedergabeliste verfügbar.";return;}
            if(_session==null||_isolatedRun)return;if(command=="toggle")command=_session.Playing?"pause":"play";
            if(!await _media.Command(command))_status.Text="Diese Aktion wird von der Quelle nicht unterstützt.";await Poll();
        }catch(Exception ex){_status.Text="Wiedergabesteuerung: "+ex.GetType().Name;}finally{_controlBusy=false;}
    }
    private void SetGamingProtection(bool active){if(_gamingProtected==active)return;_gamingProtected=active;RefreshRendering();_orbit?.SetGamingSuppressed(active);if(active)_genesisCancel?.Cancel();}
    internal void QaSetGamingProtection(bool active){if(!_isolatedRun)throw new InvalidOperationException("Isolated QA required");SetGamingProtection(active);}
    internal bool QaAnalysisEnabled=>_local.AnalysisEnabled;
    internal double QaAudioAnalysisPeak{get{var values=new float[92];_local.Snapshot(values);return values.Max();}}
    internal bool QaOrbitVisible=>_orbit?.IsVisible==true;
    internal bool QaOrbitRendering=>_orbit?.QaRendering==true;
    private void RefreshRendering(){
        bool active=!_qaMode&&!_closed&&!_gamingProtected&&IsVisible&&WindowState!=WindowState.Minimized&&_local.FilePath!=null&&_experienceHost?.Parent==_body;
        _local.SetAnalysisEnabled(active||_qaMode);if(active==_renderSubscribed)return;
        _renderSubscribed=active;_lastTick=_motion.ElapsedTicks;
        if(active)CompositionTarget.Rendering+=Render;else CompositionTarget.Rendering-=Render;
    }
    private void RefreshOrbit(){
        _orbit?.SetGamingSuppressed(_gamingProtected);if(!_isolatedRun)_orbit?.RefreshOcclusion();
        bool local=_local.FilePath!=null,playing=local?_local.Playing:_session?.Playing==true;
        _orbit?.UpdatePlayback(playing,local,local?_ownCover:null,local||(_session!=null&&(playing?_session.CanPause:_session.CanPlay)),!local&&_session?.CanPrev==true,!local&&_session?.CanNext==true);
    }
    // Isolated QA only: exercise the integrated dock with a dedicated optional hotkey.
    internal void QaShowOrbit(){_settings.OrbitHotkey="Ctrl+Alt+F11";ShowOrbit();}
    internal bool QaOrbitTransition(string state){
        if(_orbit==null)return false;
        _orbit.QaSet(state);
        return _orbit.QaState==state&&(state=="Hidden"?!_orbit.IsVisible&&!_orbit.QaRendering:_orbit.IsVisible&&_orbit.QaRendering);
    }
    internal string QaOrbitState=>_orbit?.QaState??"Absent";
    internal void QaOpenLocal(string path)=>OpenPath(path,false,0);
    internal void QaPauseOrResume()=>_local.Toggle();
    internal void QaSeek(double ms)=>_local.Seek(ms);
    internal double QaPosition=>_local.Position;
    internal bool QaPlaying=>_local.Playing;
    internal double QaPeak=>_bands.Max();
    internal double QaAngle=>_disc.RotationDegrees;
    internal bool QaRendering=>_renderSubscribed;
    private long _qaRenderFrames;
    internal long QaRenderFrames=>_qaRenderFrames;
    internal double QaRecordDiameter=>Math.Min(_disc.ActualWidth,_disc.ActualHeight)*278.0/350.0;
    internal bool QaLocal=>_local.FilePath!=null;
    internal void QaSetHaloCallback(Action<double,double,double,double,double,double>? callback){
        if(callback==null){_disc.QaRendered=null;return;}
        _disc.QaRendered=_=>callback(_local.Position,_disc.QaRenderedBand(0,180),_disc.QaRenderedBand(180,2500),_disc.QaRenderedBand(2500,20000),_disc.QaWaveMaxRadius,_disc.LastRenderMs);
    }
    private void Render(object? sender,EventArgs e){
        if(_closed||WindowState==WindowState.Minimized||!IsVisible){_lastTick=_motion.ElapsedTicks;return;}
        if(_isolatedRun&&_renderSubscribed)_qaRenderFrames++;
        long tick=_motion.ElapsedTicks;double dt=Math.Clamp((tick-_lastTick)/(double)Stopwatch.Frequency,0,.2);_lastTick=tick;
        bool local=_local.FilePath!=null,playing=local?_local.Playing:_session?.Playing==true;
        double pos=local?_local.Position:_clock.At(Stopwatch.GetTimestamp()),dur=local?_local.Duration:_session?.Duration??0;
        if(!_gamingProtected&&local&&_experienceHost?.Parent==_body){if(playing!=_lastPlaying){_disc.SetTrack(playing,null,false);_lastPlaying=playing;}_local.Snapshot(_bands);_disc.Tick(dt,playing?_bands:null);}else if(!_gamingProtected&&_experienceHost?.Parent==_body)_disc.Tick(dt,null);
        if(tick-_lastControlsTick>=Stopwatch.Frequency/15){_lastControlsTick=tick;_orbit?.UpdatePlayback(playing,local,local?_ownCover:null,local||(_session!=null&&(playing?_session.CanPause:_session.CanPlay)),!local&&_session?.CanPrev==true,!local&&_session?.CanNext==true);_play.Content=playing?"Ⅱ":"▶";AutomationProperties.SetName(_play,playing?"Wiedergabe pausieren":"Wiedergabe starten");_play.IsEnabled=local||(_session!=null&&(playing?_session.CanPause:_session.CanPlay));_prev.IsEnabled=!local&&_session?.CanPrev==true;_nextButton.IsEnabled=!local&&_session?.CanNext==true;
        _seek.IsEnabled=local||_session?.CanSeek==true;
        if(!_seek.IsMouseCaptureWithin&&!_seekPending){_updatingSeek=true;_seek.Maximum=Math.Max(1,dur);_seek.Value=Math.Clamp(pos,0,_seek.Maximum);_updatingSeek=false;}
        _time.Text=Fmt(pos);_duration.Text=dur>0?Fmt(dur):"—";}if(!_gamingProtected&&_experienceHost?.Parent==_body)UpdateLyrics(pos);
    }
    private static string Fmt(double ms)=>TimeSpan.FromMilliseconds(Math.Clamp(ms,0,86400000)).ToString(@"mm\:ss");
    private bool MotionReduced=>_settings.ReducedMotion||_settings.Profile=="Reduced Motion"||!SystemParameters.ClientAreaAnimation;
    private void UpdateLyrics(double pos){
        var lines=_result.Lines;
        bool plain=_result.Tier=="PLAIN_LYRICS";
        int i=plain&&lines.Length>0?0:Array.FindLastIndex(lines,l=>l.Start<=pos&&pos<l.End);
        bool jump=!double.IsFinite(_lastLyricsPosition)||Math.Abs(pos-_lastLyricsPosition)>350||pos<_lastLyricsPosition-20;
        _lastLyricsPosition=pos;
        if(i!=_line){
            int old=_line;_line=i;_wordRuns.Clear();_current.Inlines.Clear();
            _current.BeginAnimation(OpacityProperty,null);_current.Opacity=1;
            _previous.Visibility=_next.Visibility=plain?Visibility.Collapsed:Visibility.Visible;
            Grid.SetRow(_currentScroll,plain?0:1);Grid.SetRowSpan(_currentScroll,plain?3:1);
            _currentScroll.ScrollToTop();
            _previous.Text=!plain&&i>0?lines[i-1].Text:"";
            _next.Text=!plain&&i>=0&&i+1<lines.Length?lines[i+1].Text:"";
            _current.FlowDirection=FlowDirection.LeftToRight;
            if(i<0){_current.Text=lines.Length==0?"Keine synchronisierten Lyrics":" ";return;}
            if(plain){_current.Text=string.Join("\n",lines.Select(x=>x.Text));_current.FlowDirection=RightToLeft(_current.Text)?FlowDirection.RightToLeft:FlowDirection.LeftToRight;return;}
            var line=lines[i];_current.FlowDirection=RightToLeft(line.Text)?FlowDirection.RightToLeft:FlowDirection.LeftToRight;
            if(line.Words.Length==0)_current.Text=line.Text;
            else foreach(var word in line.Words){var run=new Run(word.Text){Foreground=Secondary};_current.Inlines.Add(run);if(_result.Tier.StartsWith("DEMO",StringComparison.Ordinal))_current.Inlines.Add(new Run(" "));_wordRuns.Add((run,word,WordMask(word.Text)));}
            if(!MotionReduced&&!jump&&old>=0&&i==old+1)
                _current.BeginAnimation(OpacityProperty,new DoubleAnimation(.72,1,TimeSpan.FromMilliseconds(140)){FillBehavior=FillBehavior.Stop,EasingFunction=new QuadraticEase{EasingMode=EasingMode.EaseOut}});
        }
        foreach(var (run,w,g) in _wordRuns){
            double f=Math.Clamp((pos-w.Start)/(w.End-w.Start),0,1);
            if(MotionReduced){if(run.Foreground!=(f>=1?White:Secondary))run.Foreground=f>=1?White:Secondary;}
            else if(f<=0){if(run.Foreground!=Secondary)run.Foreground=Secondary;}
            else if(f>=1){if(run.Foreground!=White)run.Foreground=White;}
            else{g.GradientStops[1].Offset=f;g.GradientStops[2].Offset=f;if(run.Foreground!=g)run.Foreground=g;}
        }
    }
    internal void QaSetLyrics(LocalLyrics lyrics,double position){_result=lyrics;_tier.Text=lyrics.Tier;_line=-2;_lastLyricsPosition=double.NaN;UpdateLyrics(position);}
    internal void QaLyricClock(double position)=>UpdateLyrics(position);
    internal void QaScrollLyricsIntoView()=>_experienceHost?.ScrollToEnd();
    internal double QaOuterScroll=>_experienceHost?.VerticalOffset??0;
    internal void QaReducedMotion(bool reduced){_settings.ReducedMotion=reduced;ApplyProfile();if(reduced){_current.BeginAnimation(OpacityProperty,null);_current.Opacity=1;}}
    internal (int Words,int GradientWords,double FirstProgress,bool Rtl,double Height,bool Animated,bool Plain) QaLyricsState=>(_wordRuns.Count,_wordRuns.Count(x=>x.Run.Foreground==x.Mask),_wordRuns.Count==0?-1:_wordRuns[0].Mask.GradientStops[1].Offset,_current.FlowDirection==FlowDirection.RightToLeft,_currentScroll.ActualHeight,_current.HasAnimatedProperties,Grid.GetRowSpan(_currentScroll)==3);
    internal void QaDemo(double position,float[] levels){
        _title.Text="Horizont";_artist.Text="Originale Designstudie · synthetisches Demo-Audio";_result=LocalLyrics.Demo(Assets("demo_timing.json"));_tier.Text=_result.Tier;_line=-2;
        var bmp=new BitmapImage();bmp.BeginInit();bmp.UriSource=new Uri(Assets("ARTWORK_1.png"));bmp.CacheOption=BitmapCacheOption.OnLoad;bmp.EndInit();bmp.Freeze();
        _disc.RotationEnabled=true;_disc.SetPaletteImmediate(AlbumPalette.Analyze(bmp));_disc.SetTrack(true,bmp,true);
        for(int i=0;i<60;i++)_disc.Tick(1.0/60,levels);
        _seek.Maximum=8000;_seek.Value=position;_time.Text=Fmt(position);_duration.Text="00:08";UpdateLyrics(position);_status.Text="QA · synthetisches Demo, keine Gesangsausrichtung";
    }
    internal void QaNavigate(string page){if(page=="settings")ShowSettings();else if(page=="diagnostics")ShowDiagnostics();else ShowExperience();}
    internal string QaCurrentLine=>string.Concat(_current.Inlines.OfType<Run>().Select(x=>x.Text));    private void ShowOrbit(){if(_orbit!=null)return;_orbit=new OrbitWindow(this,async c=>await Control(c),s=>_status.Text=s,_settings.OrbitHotkey,_settings.OrbitScale,_settings.ReducedMotion||_settings.Profile=="Reduced Motion");_orbit.Closed+=(_,_)=>_orbit=null;_orbit.Show();_orbit.SetGamingSuppressed(_gamingProtected);}
}
