using System.Diagnostics;
using System.Reflection;
using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Windowing;
using Windows.Storage.Pickers;
using Dragonet.Core;
using Dragonet.Sdk;
namespace Dragonet.App;
public partial class MainWindow : Window {
    private readonly PluginCatalog catalog=new([typeof(Window).Assembly,Assembly.Load("WinRT.Runtime")]);
    private SenderSession? sender;private ReceiverSession? receiver;
    private readonly string dataDirectory=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Dragonet");
    private readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromMilliseconds(500)};
    private readonly Dictionary<MetricBook,(double Time,Dictionary<string,long> Counts)> previous=[];
    private TimeSpan lastCpu=Process.GetCurrentProcess().TotalProcessorTime;private long lastTick=Stopwatch.GetTimestamp();
    private bool closed,closing,busy,loaded,applying;private Task? loading;
    public MainWindow() {
        InitializeComponent();
        var display=DisplayArea.GetFromWindowId(AppWindow.Id,DisplayAreaFallback.Nearest);
        var area=display.WorkArea;
        AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(area.X+20,area.Y+20,Math.Min(1380,area.Width-40),Math.Min(1000,area.Height-40)));
        AppWindow.Closing+=OnClosing;timer.Tick+=(_,_)=>{UpdateStats();UpdateButtons();};
    }
    private static AppSettings DiagnosticSettings()=>new(){Width=320,Height=180,Fps=15,Codec="Bgra",CodecId="codec.raw",ReceiveCodecId="codec.raw",OutputId="output.winui",JitterMs=100,PacingBps=150_000_000};
    private async void OnLoaded(object sender,RoutedEventArgs e) {
        if(loading!=null)return;loading=LoadAsync();await loading;
    }
    private async Task LoadAsync() {
        try {
            await catalog.LoadAsync(Path.Combine(AppContext.BaseDirectory,"plugins"));
            applying=true;
            SetChoices(InputChoice,catalog.Entries.Where(e=>e.Is<IInputPlugin>()));
            SetChoices(SendCodecChoice,catalog.Entries.Where(e=>e.Is<ICodecPlugin>()));SetChoices(ReceiveCodecChoice,catalog.Entries.Where(e=>e.Is<ICodecPlugin>()));
            SetChoices(SendTransportChoice,catalog.Entries.Where(e=>e.Is<ITransportPlugin>()));SetChoices(ReceiveTransportChoice,catalog.Entries.Where(e=>e.Is<ITransportPlugin>()));
            SetChoices(OutputChoice,catalog.Entries.Where(e=>e.Is<IOutputPlugin>()));
            string path=Path.Combine(dataDirectory,"winui-settings.json");var settings=File.Exists(path)?await SettingsStore.LoadAsync(path):DiagnosticSettings();
            ApplySettings(settings);await UpdateDevicesAsync();DeviceChoice.SelectedItem=settings.Device;
            CapabilityText.Text=string.Join("\n",catalog.Entries.SelectMany(e=>e.Capabilities.Select(c=>$"{e.Info.Name} / {c.Name}: {(c.Available?"実装済・依存条件あり":"利用不可")} — {c.Detail}")));
            loaded=catalog.Entries.Any(e=>e.Info.Id=="output.winui") && catalog.Entries.Any(e=>e.Info.Id=="codec.raw") && catalog.Entries.Any(e=>e.Info.Id=="transport.udp");
            Message.Text=catalog.Errors.Count==0?$"{catalog.Entries.Count}個のプラグインを読み込みました。":string.Join("\n",catalog.Errors);
            LoopbackStatus.Text=loaded?"準備完了 — テスト映像で画面を確認できます":"プラグイン不足 — scripts/build.ps1を実行してください";
            timer.Start();
        }catch(Exception ex){Report(ex);}
        finally{applying=false;UpdateButtons();}
    }
    private static void SetChoices(ComboBox box,IEnumerable<PluginEntry> entries){box.ItemsSource=entries.ToArray();box.SelectedIndex=0;}
    private static void SelectPlugin(ComboBox box,string id){var item=box.Items.Cast<PluginEntry>().FirstOrDefault(e=>e.Info.Id==id);if(item!=null)box.SelectedItem=item;}
    private static void SelectText(ComboBox box,string text){box.SelectedItem=box.Items.Cast<ComboBoxItem>().FirstOrDefault(i=>Equals(i.Content,text));if(box.SelectedItem==null)box.SelectedIndex=0;}
    private static void SelectTag(ComboBox box,string text){box.SelectedItem=box.Items.Cast<ComboBoxItem>().FirstOrDefault(i=>Equals(i.Tag,text));if(box.SelectedItem==null)box.SelectedIndex=0;}
    private static PluginEntry Entry(ComboBox box)=>(PluginEntry)(box.SelectedItem??throw new InvalidOperationException("プラグインが配置されていません。scripts/build.ps1を実行してください。"));
    private static string SelectedText(ComboBox box)=>((ComboBoxItem)box.SelectedItem).Content.ToString()!;
    private static string SelectedTag(ComboBox box)=>((ComboBoxItem)box.SelectedItem).Tag.ToString()!;
    private void ApplySettings(AppSettings s) {
        SelectPlugin(InputChoice,s.InputId);SelectPlugin(SendCodecChoice,s.CodecId);SelectPlugin(ReceiveCodecChoice,s.ReceiveCodecId);
        SelectPlugin(SendTransportChoice,s.TransportId);SelectPlugin(ReceiveTransportChoice,s.ReceiveTransportId);SelectPlugin(OutputChoice,"output.winui");
        SelectText(CodecChoice,s.Codec);SelectText(ResolutionChoice,$"{s.Width}x{s.Height}");SelectText(FpsChoice,s.Fps.ToString());SelectTag(EncoderChoice,s.Encoder);SelectTag(DecoderChoice,s.Decoder);
        AudioEnabled.IsChecked=s.AudioEnabled;AudioBuffer.Text=s.AudioBufferMs.ToString();EncoderPreset.ItemsSource=EncoderTuning.Presets;EncoderPreset.SelectedItem=s.EncoderPreset;MaxBitrate.Text=s.MaxBitrate.ToString();VbvBufferSize.Text=s.VbvBufferSize.ToString();GopFrames.Text=s.GopFrames.ToString();EncoderThreads.Value=s.EncoderThreads;DecoderThreads.Value=s.DecoderThreads;Bitrate.Text=s.Bitrate.ToString();Pacing.Text=s.PacingBps.ToString();Destination.Text=s.Destination;SendPort.Text=s.SendPort.ToString();ReceivePort.Text=s.ReceivePort.ToString();Jitter.Text=s.JitterMs.ToString();NativePath.Text=s.NativePath;SourcePath.Text=s.SourcePath;UpdateCodecControls(s.Codec);UpdateSourceControls();
    }
    private async void InputChanged(object sender,SelectionChangedEventArgs e){if(!loaded || applying)return;try{await UpdateDevicesAsync();UpdateSourceControls();}catch(Exception ex){Report(ex);}}
    private bool IsMediaFile=>InputChoice.SelectedItem is PluginEntry entry && entry.Is<IMediaFileInput>();
    private void UpdateSourceControls() {
        ResolutionChoice.IsEnabled=!IsMediaFile;FpsChoice.IsEnabled=!IsMediaFile;
        AudioSourceSummary.Text=IsMediaFile?"送信: 選択した動画ファイルの音声（音声トラックがなければ無音） ／ 受信: 既定の再生デバイス":"送信: Windowsの既定マイク ／ 受信: 既定の再生デバイス";
    }
    private async Task UpdateDevicesAsync(){if(InputChoice.SelectedItem is not PluginEntry entry)return;await using var p=entry.Create();DeviceChoice.ItemsSource=((IInputPlugin)p).Devices;DeviceChoice.SelectedIndex=0;}
    private void UpdateCodecControls(string codec) {
        bool compressed=codec!="Bgra";EncoderChoice.IsEnabled=compressed;DecoderChoice.IsEnabled=compressed;DecoderThreads.IsEnabled=compressed;EncoderThreads.IsEnabled=compressed && EncoderChoice.SelectedItem is ComboBoxItem item && item.Tag is "libx264" or "libx265";EncoderPreset.IsEnabled=EncoderThreads.IsEnabled;MaxBitrate.IsEnabled=compressed;VbvBufferSize.IsEnabled=compressed;GopFrames.IsEnabled=compressed;Bitrate.IsEnabled=compressed;
    }
    private void CodecChanged(object sender,SelectionChangedEventArgs e) {
        if(!loaded || applying)return;
        applying=true;
        try {string codec=SelectedText(CodecChoice);SelectPlugin(SendCodecChoice,codec=="Bgra"?"codec.raw":"codec.ffmpeg");SelectPlugin(ReceiveCodecChoice,codec=="Bgra"?"codec.raw":"codec.ffmpeg");if(codec!="Bgra")SelectTag(EncoderChoice,codec=="H265"?"libx265":"libx264");UpdateCodecControls(codec);}
        finally{applying=false;}
    }
    private void EncoderChanged(object sender,SelectionChangedEventArgs e) {
        if(!loaded || applying)return;
        UpdateCodecControls(SelectedText(CodecChoice));
    }
    private static int ReadThreadCount(NumberBox control,string operation) {
        double value=control.Value;
        if(!double.IsFinite(value) || value<0 || value>64 || value!=Math.Truncate(value))
            throw new ArgumentException($"{operation} CPU スレッド数は0（自動）または1〜64の整数を指定してください。");
        return (int)value;
    }
    private AppSettings ReadSettings() {
        string[] size=SelectedText(ResolutionChoice).Split('x');return new(){Width=int.Parse(size[0]),Height=int.Parse(size[1]),Fps=int.Parse(SelectedText(FpsChoice)),Bitrate=int.Parse(Bitrate.Text),AudioEnabled=AudioEnabled.IsChecked==true,AudioBufferMs=int.Parse(AudioBuffer.Text),EncoderPreset=EncoderPreset.SelectedItem?.ToString()??"ultrafast",MaxBitrate=int.Parse(MaxBitrate.Text),VbvBufferSize=int.Parse(VbvBufferSize.Text),GopFrames=int.Parse(GopFrames.Text),PacingBps=int.Parse(Pacing.Text),Destination=Destination.Text.Trim(),SendPort=int.Parse(SendPort.Text),ReceivePort=int.Parse(ReceivePort.Text),JitterMs=int.Parse(Jitter.Text),Codec=SelectedText(CodecChoice),Encoder=SelectedTag(EncoderChoice),Decoder=SelectedTag(DecoderChoice),DecoderThreads=ReadThreadCount(DecoderThreads,"デコード"),EncoderThreads=ReadThreadCount(EncoderThreads,"エンコード"),InputId=Entry(InputChoice).Info.Id,CodecId=Entry(SendCodecChoice).Info.Id,ReceiveCodecId=Entry(ReceiveCodecChoice).Info.Id,TransportId=Entry(SendTransportChoice).Info.Id,ReceiveTransportId=Entry(ReceiveTransportChoice).Info.Id,Device=DeviceChoice.SelectedItem?.ToString()??"",OutputId=Entry(OutputChoice).Info.Id,NativePath=NativePath.Text.Trim(),SourcePath=SourcePath.Text.Trim()};
    }
    private void UpdateButtons() {
        bool tx=sender!=null,rx=receiver!=null;
        SendStart.IsEnabled=loaded && !busy && !closing && !tx;ReceiveStart.IsEnabled=loaded && !busy && !closing && !rx;
        SendStop.IsEnabled=!busy && !closing && tx;ReceiveStop.IsEnabled=!busy && !closing && rx;
        LoopbackStart.IsEnabled=loaded && !busy && !closing && !tx && !rx;StopAll.IsEnabled=!busy && !closing && (tx || rx);
    }
    private void Faulted(string message)=>DispatcherQueue.TryEnqueue(()=>{Message.Text=message;LoopbackStatus.Text="エラー — 停止して設定を確認してください";UpdateButtons();});
    private IPlugin AudioPlugin(string id)=>(catalog.Entries.FirstOrDefault(e=>e.Info.Id==id)??throw new InvalidOperationException("音声プラグインがありません。scripts/build.ps1を実行してください。")).Create();
    private async Task StartSenderAsync() {
        var config=ReadSettings();sender=new((IInputPlugin)Entry(InputChoice).Create(),(ICodecPlugin)Entry(SendCodecChoice).Create(),(ITransportPlugin)Entry(SendTransportChoice).Create(),config.AudioEnabled && !IsMediaFile?(IAudioInputPlugin)AudioPlugin("audio.wasapi.microphone"):null);sender.Faulted+=Faulted;
        try {await sender.StartAsync(config);var format=sender.ActiveFormat!;SendStatus.Text=$"送信中 / {format.Width}×{format.Height} / {format.Fps}fps / "+(sender.IsCompressed?"再エンコードなし":config.Codec);}
        catch{await sender.DisposeAsync();sender=null;throw;}
    }
    private async Task StartReceiverAsync() {
        var config=ReadSettings();receiver=new((ITransportPlugin)Entry(ReceiveTransportChoice).Create(),(ICodecPlugin)Entry(ReceiveCodecChoice).Create(),(IOutputPlugin)Entry(OutputChoice).Create(),config.AudioEnabled?(IAudioOutputPlugin)AudioPlugin("audio.wasapi.speaker"):null);receiver.Faulted+=Faulted;
        try {await receiver.StartAsync(config);Preview.Content=receiver.View;Statistics.Text="受信待機";ReceiveStatus.Text="受信待機 / "+config.Codec;}
        catch{await receiver.DisposeAsync();receiver=null;throw;}
    }
    private async Task StopSenderAsync(){if(sender!=null){await sender.DisposeAsync();sender=null;}SendStatus.Text="停止中";}
    private async Task StopReceiverAsync(){if(receiver!=null){await receiver.DisposeAsync();receiver=null;}Preview.Content=null;ReceiveStatus.Text="停止中";}
    private async Task OperateAsync(Func<Task> action) {
        if(busy || closing)return;busy=true;UpdateButtons();
        try{await action();Message.Text="";}catch(Exception ex){Report(ex);}finally{busy=false;UpdateButtons();}
    }
    private async void StartSend(object sender,RoutedEventArgs e)=>await OperateAsync(StartSenderAsync);
    private async void StartReceive(object sender,RoutedEventArgs e)=>await OperateAsync(StartReceiverAsync);
    private async void StopSend(object sender,RoutedEventArgs e)=>await OperateAsync(StopSenderAsync);
    private async void StopReceive(object sender,RoutedEventArgs e)=>await OperateAsync(StopReceiverAsync);
    private async void StopEverything(object sender,RoutedEventArgs e)=>await OperateAsync(async()=>{await StopSenderAsync();await StopReceiverAsync();LoopbackStatus.Text="停止中";});
    private async void StartLoopback(object sender,RoutedEventArgs e)=>await OperateAsync(async()=>{
        applying=true;
        try{if(!IsMediaFile && Entry(InputChoice).Info.Id!="input.annexb")ApplySettings(DiagnosticSettings() with{AudioEnabled=AudioEnabled.IsChecked==true,AudioBufferMs=int.Parse(AudioBuffer.Text)});await UpdateDevicesAsync();}finally{applying=false;}
        try{await StartReceiverAsync();await Task.Delay(100);await StartSenderAsync();LoopbackStatus.Text="ループバック中 — プレビューと送受信FPSを確認してください";}
        catch{await StopSenderAsync();await StopReceiverAsync();throw;}
    });
    private async void SaveSettings(object sender,RoutedEventArgs e){try{await SettingsStore.SaveAsync(Path.Combine(dataDirectory,"winui-settings.json"),ReadSettings());Message.Text="設定を保存しました。";}catch(Exception ex){Report(ex);}}
    private async void ChooseNativeFolder(object sender,RoutedEventArgs e) {
        try{var picker=new FolderPicker();picker.FileTypeFilter.Add("*");WinRT.Interop.InitializeWithWindow.Initialize(picker,WinRT.Interop.WindowNative.GetWindowHandle(this));var folder=await picker.PickSingleFolderAsync();if(folder!=null)NativePath.Text=folder.Path;}
        catch(Exception ex){Report(ex);}
    }
    private async void ChooseSourceFile(object sender,RoutedEventArgs e) {
        try{var picker=new FileOpenPicker();foreach(string extension in new[]{".mp4",".mkv",".mov",".avi",".webm",".m4v",".ts",".mts",".wmv",".h264",".h265",".264",".265"})picker.FileTypeFilter.Add(extension);WinRT.Interop.InitializeWithWindow.Initialize(picker,WinRT.Interop.WindowNative.GetWindowHandle(this));var file=await picker.PickSingleFileAsync();if(file==null)return;
            bool annex=new[]{".h264",".h265",".264",".265"}.Contains(file.FileType,StringComparer.OrdinalIgnoreCase);
            applying=true;
            try {
                SourcePath.Text=file.Path;SelectPlugin(InputChoice,annex?"input.annexb":"input.mediafile");
                string codec=annex?(file.FileType.EndsWith("265")?"H265":"H264"):(SelectedText(CodecChoice)=="H265"?"H265":"H264");
                SelectText(CodecChoice,codec);SelectTag(EncoderChoice,codec=="H265"?"libx265":"libx264");
                SelectPlugin(SendCodecChoice,"codec.ffmpeg");SelectPlugin(ReceiveCodecChoice,"codec.ffmpeg");AudioEnabled.IsChecked=!annex;
                await UpdateDevicesAsync();UpdateCodecControls(codec);UpdateSourceControls();
                Message.Text=annex?"Annex B映像を選択しました。解像度とFPSを元映像に合わせてください。":"動画を選択しました。ファイルの映像・音声を送信します。「選択した入力でループバック」で確認できます。";
            } finally{applying=false;}}
        catch(Exception ex){Report(ex);}
    }
    private void Report(Exception ex){Message.Text=ex.Message;try{new FileLog(Path.Combine(dataDirectory,"dragonet.log")).Write(ex.ToString());}catch(IOException){}catch(UnauthorizedAccessException){}}
    private void UpdateStats() {
        if(sender!=null && !sender.IsRunning && sender.Error==null)SendStatus.Text="送信完了 — 停止すると最初から再送できます";
        var b=new StringBuilder();var books=new List<(string,MetricBook)>();
        if(sender!=null)books.AddRange(sender.Books.Select(m=>("TX",m)));if(receiver!=null)books.AddRange(receiver.Books.Select(m=>("RX",m)));
        var active=books.Select(x=>x.Item2).ToHashSet();foreach(var key in previous.Keys.Where(k=>!active.Contains(k)).ToArray())previous.Remove(key);
        foreach(var (label,book) in books) {
            var snap=book.Snapshot();previous.TryGetValue(book,out var old);double seconds=snap.Seconds-old.Time;
            foreach(var c in snap.Counters) {
                long delta=c.Value-(old.Counts?.GetValueOrDefault(c.Key)??0);
                if(c.Key.EndsWith("_frames"))b.AppendLine($"{label} {c.Key}: {delta/Math.Max(seconds,.001):F1} fps ({c.Value})");
                else if(c.Key.EndsWith("_bytes"))b.AppendLine($"{label} {c.Key}: {delta*8/Math.Max(seconds,.001)/1e6:F2} Mbps");
                else b.AppendLine($"{label} {c.Key}: {c.Value}");
            }
            if(snap.Counters.TryGetValue("received_packets",out long received)) {
                long loss=Math.Max(0,snap.Counters.GetValueOrDefault("sequence_gaps_observed")-snap.Counters.GetValueOrDefault("sequence_gaps_recovered"));
                b.AppendLine($"RX 推定パケットロス: {loss*100.0/Math.Max(1,received+loss):F3}% (stream末尾欠落は検出不可)");
            }
            foreach(var (name,t) in snap.Timings)b.AppendLine($"{label} {name} mean/max/P95/P99: {t.Mean:F2}/{t.Max:F2}/{t.P95:F2}/{t.P99:F2}");
            previous[book]=(snap.Seconds,new(snap.Counters));
        }
        var process=Process.GetCurrentProcess();var now=Stopwatch.GetTimestamp();var cpu=process.TotalProcessorTime;
        b.AppendLine($"CPU: {(cpu-lastCpu).TotalSeconds/Math.Max(.001,Stopwatch.GetElapsedTime(lastTick,now).TotalSeconds)/Environment.ProcessorCount*100:F1}%  RSS: {process.WorkingSet64/1048576} MiB");lastCpu=cpu;lastTick=now;
        b.AppendLine("GPU利用率 / RTT / 正確な片道遅延: 未計測");
        if(receiver?.Error is {} error)b.AppendLine("RX error: "+error);
        Statistics.Text=b.ToString();
    }
    private async void OnClosing(AppWindow sender,AppWindowClosingEventArgs e) {
        if(closed)return;e.Cancel=true;if(closing)return;closing=true;UpdateButtons();timer.Stop();
        try{if(loading!=null)await loading;while(busy)await Task.Delay(20);await StopSenderAsync();await StopReceiverAsync();Preview.Content=null;InputChoice.ItemsSource=null;SendCodecChoice.ItemsSource=null;ReceiveCodecChoice.ItemsSource=null;OutputChoice.ItemsSource=null;await catalog.DisposeAsync();}
        catch(Exception ex){Report(ex);}finally{closed=true;Close();}
    }
}
