using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
namespace CharliVision;

internal sealed class GenesisLiveWindow : Window
{
    private readonly string _audio, _language;
    private readonly GenesisOptions _options;
    private readonly AlbumPalette _palette;
    private readonly MediaPlayer _player=new();
    private readonly CancellationTokenSource _cancel=new();
    private readonly TaskCompletionSource<bool> _opened=new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TextBlock _status=new(){FontSize=13,Foreground=Brushes.LightSkyBlue,TextWrapping=TextWrapping.Wrap};
    private readonly TextBlock _lyrics=new(){FontSize=25,Foreground=Brushes.White,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,18,0,18)};
    private readonly Button _preview=new(){Content="Geprüfte Wiedergabe-Vorschau öffnen",IsEnabled=false,Padding=new Thickness(10)};
    private readonly Queue<string> _recent=new();
    private bool _closed,_started;
    private LocalAlignmentService.Preview? _result;

    internal GenesisLiveWindow(string audio,string language,GenesisOptions options,AlbumPalette palette,bool muted=false)
    {
        _audio=audio;_language=language;_options=options with {Device="cpu",Live=true};_palette=palette;
        Title="GENESIS AI — Live-Lyrics (lokale Audiodatei)";
        Width=730;Height=480;MinWidth=450;MinHeight=320;WindowStartupLocation=WindowStartupLocation.CenterOwner;
        Background=new SolidColorBrush(Color.FromRgb(12,23,32));
        Foreground=Brushes.White;
        var root=new DockPanel{Margin=new Thickness(24)};
        var head=new TextBlock{Text="LIVE KI · Verzögerte Erkennung, ungeprüfter Entwurf",FontSize=16,FontWeight=FontWeights.SemiBold,Foreground=Brushes.White};
        DockPanel.SetDock(head,Dock.Top);root.Children.Add(head);
        _status.Text="Lade lokale Audiodatei und Modell. Andere Musik bitte separat pausieren.";
        DockPanel.SetDock(_status,Dock.Top);root.Children.Add(_status);
        var controls=new StackPanel{Orientation=Orientation.Horizontal};
        var stop=new Button{Content="Beenden",Padding=new Thickness(10),Margin=new Thickness(0,0,8,0)};
        stop.Click+=(_,_)=>Close();
        _preview.Click+=(_,_)=>{if(_result is not null)new AlignmentPreviewWindow(_result,_palette){Owner=this}.Show();};
        controls.Children.Add(stop);controls.Children.Add(_preview);
        DockPanel.SetDock(controls,Dock.Bottom);root.Children.Add(controls);
        root.Children.Add(new ScrollViewer{Content=_lyrics,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        Content=root;
        _player.Volume=muted?0:0.75;
        _player.MediaOpened+=(_,_)=>_opened.TrySetResult(true);
        _player.MediaFailed+=(_,e)=>{_opened.TrySetException(e.ErrorException);_cancel.Cancel();};
        Loaded+=(_,_)=>BackgroundTask.Observe(RunAsync());
        Closed+=(_,_)=>{_closed=true;_cancel.Cancel();_player.Close();};
    }

    private void Progress(string message)
    {
        if(_closed)return;
        if(message=="LIVE_READY")
        {
            _player.Position=TimeSpan.Zero;
            _player.Play();_started=true;
            _status.Text="Live-Erkennung läuft. Ergebnisse folgen mit Verarbeitungspuffer.";
            return;
        }
        if(message.StartsWith("PARTIAL\t",StringComparison.Ordinal))
        {
            try
            {
                using var doc=JsonDocument.Parse(message[8..]);
                var r=doc.RootElement;
                string line=r.GetProperty("text").GetString()??"";
                long end=r.GetProperty("end_ms").GetInt64();
                bool uncertain=r.GetProperty("low_confidence").GetBoolean();
                _recent.Enqueue((uncertain?"[unsicher] ":"")+line.Trim());
                while(_recent.Count>5)_recent.Dequeue();
                _lyrics.Text=string.Join("\n",_recent);
                if(_started)_status.Text=$"LIVE · ungeprüft · letzte Zeile ca. {Math.Max(0,_player.Position.TotalMilliseconds-end)/1000:F1} s nach Wortende erkannt.";
            }
            catch(JsonException){_status.Text="Ungültiges Zwischenergebnis verworfen.";}
            return;
        }
        if(!_started)_status.Text=message;
    }

    private async Task RunAsync()
    {
        try
        {
            _player.Open(new Uri(Path.GetFullPath(_audio)));
            await _opened.Task.WaitAsync(TimeSpan.FromSeconds(15),_cancel.Token);
            _result=await GenesisTranscription.RunAsync(_audio,_language,new Progress<string>(Progress),_cancel.Token,_options);
            if(_closed)return;
            _player.Stop();
            _status.Text=(_result.FromCache?"Gespeichertes Ergebnis geladen. ":"Live-Erkennung abgeschlossen. ")+$"{_result.MatchedWords} zeitlich zugeordnete Wörter, {_result.UncertainLines.Count} unsichere Zeilen. Modell: {_result.ModelName}. Bitte prüfen.";
            _preview.IsEnabled=true;
        }
        catch(OperationCanceledException){if(!_closed)_status.Text="KI-Verarbeitung abgebrochen (auch Gaming-Schutz möglich).";}
        catch(Exception ex){if(!_closed)_status.Text="Live-KI: "+ex.Message;SettingsStore.Log(ex);}
        finally{if(!_closed)_player.Stop();}
    }
}
