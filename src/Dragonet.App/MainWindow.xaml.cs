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
    private readonly PluginCatalog catalog=new([typeof(Window).Assembly,Assembly.Load("WinRT.Runtime"),Assembly.Load("Microsoft.Windows.SDK.NET")]);
    private SenderSession? sender;private ReceiverSession? receiver;
    private readonly string dataDirectory=Environment.GetEnvironmentVariable("DRAGONET_DATA_DIRECTORY") is {Length:>0} directory
        ?Path.GetFullPath(directory):Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Dragonet");
    private readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromMilliseconds(500)};
    private readonly Dictionary<MetricBook,(double Time,Dictionary<string,long> Counts)> previous=[];
    private TimeSpan lastCpu=Process.GetCurrentProcess().TotalProcessorTime;private long lastTick=Stopwatch.GetTimestamp();
    private long receivedFrames,lastReceiveTick;private string receiveCodec="";
    private int sourceRevision,pendingCaptureQueries;private string expectedPtpIdentity="",rtpParameterSets="";
    private readonly CancellationTokenSource captureQueries=new();
    private bool closed,closing,busy,loaded,applying;private Task? loading;
    public MainWindow() {
        InitializeComponent();
        var display=DisplayArea.GetFromWindowId(AppWindow.Id,DisplayAreaFallback.Nearest);
        var area=display.WorkArea;
        AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(area.X+20,area.Y+20,Math.Min(1380,area.Width-40),Math.Min(1000,area.Height-40)));
        AppWindow.Closing+=OnClosing;timer.Tick+=(_,_)=>{UpdateStats();UpdateButtons();};
    }
    private static AppSettings DiagnosticSettings()=>new(){Width=320,Height=180,Fps=15,Codec="Bgra",CodecId="codec.raw",ReceiveCodecId="codec.raw",OutputId="output.winui",JitterMs=100,PacingBps=150_000_000};
    private async void ShowLicenses(object sender,RoutedEventArgs e) {
        try {
            string directory=Path.Combine(AppContext.BaseDirectory,"plugins","Dragonet.Codec.RoyaltyFree","licenses");
            var content=new StringBuilder("AV1: libaom 3.15.3 / VP8・VP9: libvpx 1.16.0\n著作権表示・ライセンス・特許許諾文\n\n");
            if(Directory.Exists(directory))foreach(string file in Directory.GetFiles(directory,"*.txt").Order())
                content.AppendLine(Path.GetFileName(file)).AppendLine(await File.ReadAllTextAsync(file)).AppendLine();
            else content.AppendLine("ライセンス資料がありません。scripts/build.ps1で配布ファイルを再配置してください。");
            await new ContentDialog{XamlRoot=RootGrid.XamlRoot,Title="AV1 / VP8 / VP9 ライセンス",CloseButtonText="閉じる",
                Content=new ScrollViewer{MaxHeight=480,Content=new TextBlock{Text=content.ToString(),TextWrapping=TextWrapping.Wrap,IsTextSelectionEnabled=true}}}.ShowAsync();
        } catch(Exception ex){Message.Text=ex.Message;}
    }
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
            ApplySettings(settings);await UpdateDevicesAsync(settings.Device,settings.CaptureFormatId);await RefreshAudioDevicesAsync(settings.AudioInputDevice,settings.AudioOutputDevice);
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
        SelectPlugin(SendTransportChoice,s.TransportId);SelectPlugin(ReceiveTransportChoice,s.ReceiveTransportId);SelectPlugin(OutputChoice,s.OutputId);
        SelectText(CodecChoice,s.Codec);SelectText(ResolutionChoice,$"{s.Width}x{s.Height}");SelectText(FpsChoice,s.Fps.ToString());SelectTag(EncoderChoice,s.Encoder);SelectTag(DecoderChoice,s.Decoder);
        SelectTag(MonitorPair,s.AudioMonitorPair.ToString());AudioOnly.IsChecked=s.AudioOnly;ChannelOrder.Text=s.AudioChannelOrder;AudioGain.Value=s.AudioGainDb;AudioMute.IsChecked=s.AudioMute;RtpPayloadType.Text=s.RtpPayloadType.ToString();RtpAudioPayloadType.Text=s.RtpAudioPayloadType.ToString();RtpAudioChannels.Text=s.RtpAudioChannels.ToString();SelectText(AudioEncoding,s.RtpAudioEncoding);
        LocalInterface.Text=s.LocalInterface;ReceiveGroup.Text=s.ReceiveGroup;AudioReceiveGroup.Text=s.AudioReceiveGroup;AudioSendPort.Text=s.AudioSendPort.ToString();AudioReceivePort.Text=s.AudioReceivePort.ToString();AudioDestination.Text=s.AudioDestination;
        SelectTag(ClockMode,s.RtpClockMode);PtpMaster.Text=s.PtpMasterAddress;PtpDomain.Text=s.PtpDomain.ToString();expectedPtpIdentity=s.PtpExpectedIdentity;rtpParameterSets=s.RtpParameterSets;
        SelectAudio(AudioInputChoice,s.AudioInputDevice,false);SelectAudio(AudioOutputChoice,s.AudioOutputDevice,true);
        RtpFrameBytes.Text=s.RtpFrameBytes.ToString();AudioEnabled.IsChecked=s.AudioEnabled;AudioBuffer.Text=s.AudioBufferMs.ToString();EncoderPreset.ItemsSource=EncoderTuning.Presets;EncoderPreset.SelectedItem=s.EncoderPreset;MaxBitrate.Text=s.MaxBitrate.ToString();VbvBufferSize.Text=s.VbvBufferSize.ToString();GopFrames.Text=s.GopFrames.ToString();EncoderThreads.Value=s.EncoderThreads;DecoderThreads.Value=s.DecoderThreads;Bitrate.Text=s.Bitrate.ToString();Pacing.Text=s.PacingBps.ToString();Destination.Text=s.Destination;SendPort.Text=s.SendPort.ToString();ReceivePort.Text=s.ReceivePort.ToString();Jitter.Text=s.JitterMs.ToString();NativePath.Text=s.NativePath;SourcePath.Text=s.SourcePath;UpdateCodecControls(s.Codec);UpdateSourceControls();
    }
    private async void InputChanged(object sender,SelectionChangedEventArgs e){if(!loaded || applying)return;try{await UpdateDevicesAsync();UpdateSourceControls();}catch(Exception ex){Report(ex);}}
    private static void SelectAudio(ComboBox box,string id,bool output) {
        if(box.ItemsSource==null)box.ItemsSource=new[]{new AudioDevice("",output?"Windowsの既定出力":"Windowsの既定入力")};
        var found=box.Items.Cast<AudioDevice>().FirstOrDefault(d=>d.Id==id);
        if(found==null && id.Length>0){var list=box.Items.Cast<AudioDevice>().ToList();found=new(id,"保存した音声機器（未接続）");list.Add(found);box.ItemsSource=list;}
        box.SelectedItem=found??box.Items.Cast<AudioDevice>().First();
    }
    private async Task RefreshAudioDevicesAsync(string? input=null,string? output=null) {
        input??=(AudioInputChoice.SelectedItem as AudioDevice)?.Id??"";output??=(AudioOutputChoice.SelectedItem as AudioDevice)?.Id??"";
        pendingCaptureQueries++;UpdateButtons();using var timeout=CancellationTokenSource.CreateLinkedTokenSource(captureQueries.Token);timeout.CancelAfter(TimeSpan.FromSeconds(15));
        try {
            await using var plugin=AudioPlugin("audio.wasapi.microphone");var provider=(IAudioDeviceProvider)plugin;
            var inputs=await provider.GetAudioDevicesAsync(false,timeout.Token);var outputs=await provider.GetAudioDevicesAsync(true,timeout.Token);
            if(closing)return;bool before=applying;applying=true;
            try{AudioInputChoice.ItemsSource=new[]{new AudioDevice("","Windowsの既定入力")}.Concat(inputs).ToArray();AudioOutputChoice.ItemsSource=new[]{new AudioDevice("","Windowsの既定出力")}.Concat(outputs).ToArray();SelectAudio(AudioInputChoice,input,false);SelectAudio(AudioOutputChoice,output,true);}finally{applying=before;}
        }finally{pendingCaptureQueries--;UpdateSourceControls();UpdateButtons();}
    }
    private async void RefreshAudioDevices(object sender,RoutedEventArgs e)=>await OperateAsync(async()=>{if(this.sender!=null || receiver!=null)throw new InvalidOperationException("送受信を停止してから音声機器を更新してください。");await RefreshAudioDevicesAsync();});
    private void AudioDeviceChanged(object sender,SelectionChangedEventArgs e){if(loaded && !applying)UpdateSourceControls();}
    private async void ImportSdp(object sender,RoutedEventArgs e)=>await OperateAsync(async()=>{
        if(this.sender!=null || receiver!=null)throw new InvalidOperationException("送受信を停止してください。");
        string path=Path.GetFullPath(SdpPath.Text.Trim());if(new FileInfo(path).Length>65536)throw new InvalidDataException("SDPは64KiB以下にしてください。");
        var settings=RtpSettings.ImportSdp(ReadSettings(),await File.ReadAllTextAsync(path));
        foreach(var pair in new[]{(ResolutionChoice,$"{settings.Width}x{settings.Height}"),(FpsChoice,settings.Fps.ToString())})if(!pair.Item1.Items.Cast<ComboBoxItem>().Any(i=>Equals(i.Content,pair.Item2)))pair.Item1.Items.Add(new ComboBoxItem{Content=pair.Item2});
        applying=true;try{ApplySettings(settings);}finally{applying=false;}UpdateSourceControls();LoopbackStatus.Text="SDPを読み込みました。受信開始で接続します。";
    });
    private void ConfigureLoopbackAddresses() {
        string address=Entry(SendTransportChoice).Is<IRtpSessionTransport>() && LocalInterface.Text.Trim().Length>0?LocalInterface.Text.Trim():"127.0.0.1";
        Destination.Text=address;SendPort.Text=ReceivePort.Text;AudioDestination.Text=address;AudioSendPort.Text=AudioReceivePort.Text;ReceiveGroup.Text="";AudioReceiveGroup.Text="";
    }
    private bool IsMediaFile=>InputChoice.SelectedItem is PluginEntry entry && entry.Is<IMediaFileInput>();
    private bool IsCaptureInput=>InputChoice.SelectedItem is PluginEntry entry && entry.Is<IVideoCaptureInput>();
    private void UpdateSourceControls() {
        ResolutionChoice.IsEnabled=!IsMediaFile && !IsCaptureInput;FpsChoice.IsEnabled=ResolutionChoice.IsEnabled;
        CaptureOptions.Visibility=IsCaptureInput?Visibility.Visible:Visibility.Collapsed;
        AudioInputChoice.IsEnabled=!IsMediaFile && sender==null && !busy;
        AudioOutputChoice.IsEnabled=receiver==null && !busy;
        string source=IsMediaFile?"ファイル内の音声（音声なしなら映像のみ）":(AudioInputChoice.SelectedItem as AudioDevice)?.Name??"Windowsの既定入力";
        AudioSourceSummary.Text=$"送信: {source} ／ 受信: {(AudioOutputChoice.SelectedItem as AudioDevice)?.Name??"Windowsの既定出力"}";
    }
    private Task UpdateDevicesAsync(string? device=null,string? format=null)=>RefreshInputAsync(true,device,format);
    private async void DeviceChanged(object sender,SelectionChangedEventArgs e) {
        if(!loaded || applying || !IsCaptureInput)return;
        try{await RefreshInputAsync(false);}catch(Exception ex){Report(ex);}
    }
    private async void RefreshInputDevices(object sender,RoutedEventArgs e)=>await OperateAsync(()=>UpdateDevicesAsync(
        (DeviceChoice.SelectedItem as VideoCaptureDevice)?.Id,(CaptureFormatChoice.SelectedItem as VideoCaptureFormat)?.Id));
    private async Task RefreshInputAsync(bool devices,string? device=null,string? format=null) {
        if(InputChoice.SelectedItem is not PluginEntry entry)return;
        int revision=++sourceRevision;pendingCaptureQueries++;UpdateButtons();
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(captureQueries.Token);timeout.CancelAfter(TimeSpan.FromSeconds(15));
        try {
            await using var plugin=entry.Create();
            if(plugin is not IVideoCaptureInput capture) {
                if(devices) {
                    bool before=applying;applying=true;
                    try{DeviceChoice.ItemsSource=((IInputPlugin)plugin).Devices;DeviceChoice.SelectedItem=device;if(DeviceChoice.SelectedItem==null)DeviceChoice.SelectedIndex=0;CaptureFormatChoice.ItemsSource=null;}
                    finally{applying=before;}
                }
                return;
            }
            CaptureFormatChoice.ItemsSource=null;CaptureSummary.Text="対応形式を確認中…";
            if(devices) {
                var found=await capture.GetDevicesAsync(timeout.Token);
                if(revision!=sourceRevision || closing)return;
                bool before=applying;applying=true;
                try {
                    DeviceChoice.ItemsSource=found;
                    // A saved/explicit device must not silently switch to a different camera.
                    DeviceChoice.SelectedItem=device==null?found.FirstOrDefault():found.FirstOrDefault(d=>d.Id==device);
                }finally{applying=before;}
            }
            if(DeviceChoice.SelectedItem is not VideoCaptureDevice selectedDevice) {
                CaptureSummary.Text="選択した機器がありません。接続を確認し、機器一覧を更新して選択してください。";return;
            }
            var formats=await capture.GetFormatsAsync(selectedDevice.Id,timeout.Token);
            if(revision!=sourceRevision || closing)return;
            CaptureFormatChoice.ItemsSource=formats;
            var match=formats.FirstOrDefault(f=>f.Id==format);
            if(string.IsNullOrEmpty(format))match=formats.FirstOrDefault(f=>f.Width==1920 && f.Height==1080 && Math.Abs(f.FrameRate-30)<.1)??formats.FirstOrDefault();
            CaptureFormatChoice.SelectedItem=match;
            CaptureSummary.Text=formats.Count==0?"対応形式がありません（偶数寸法・最大3840×2160 / 60fps）。":match==null?"保存した形式が見つかりません。対応形式を選び直してください。":"形式変更は次回の送信開始時に適用します。";
            ApplyCaptureFormat();
        }catch(OperationCanceledException)when(closing){}
        catch{if(revision==sourceRevision && IsCaptureInput)CaptureSummary.Text="対応形式を取得できませんでした。機器の使用状況・アクセス許可を確認し、一覧を更新してください。";throw;}
        finally{pendingCaptureQueries--;UpdateSourceControls();UpdateButtons();}
    }
    private void CaptureFormatChanged(object sender,SelectionChangedEventArgs e){if(IsCaptureInput){ApplyCaptureFormat();if(CaptureFormatChoice.SelectedItem!=null)CaptureSummary.Text="形式変更は次回の送信開始時に適用します。";}}
    private void ApplyCaptureFormat() {
        if(CaptureFormatChoice.SelectedItem is not VideoCaptureFormat format)return;
        static void SetValue(ComboBox box,string value) {
            if(!box.Items.Cast<ComboBoxItem>().Any(i=>Equals(i.Content,value)))box.Items.Add(new ComboBoxItem{Content=value});
            SelectText(box,value);
        }
        SetValue(ResolutionChoice,$"{format.Width}x{format.Height}");SetValue(FpsChoice,format.NominalFps.ToString());
    }
    private void UpdateCodecControls(string codec) {
        if(CodecSelection.IsRoyaltyFree(codec)) {
            EncoderChoice.IsEnabled=DecoderChoice.IsEnabled=EncoderPreset.IsEnabled=MaxBitrate.IsEnabled=VbvBufferSize.IsEnabled=false;
            EncoderThreads.IsEnabled=DecoderThreads.IsEnabled=GopFrames.IsEnabled=Bitrate.IsEnabled=true;
            return;
        }
        bool compressed=codec!="Bgra";EncoderChoice.IsEnabled=compressed;DecoderChoice.IsEnabled=compressed;DecoderThreads.IsEnabled=compressed;EncoderThreads.IsEnabled=compressed && EncoderChoice.SelectedItem is ComboBoxItem item && item.Tag is "libx264" or "libx265";EncoderPreset.IsEnabled=EncoderThreads.IsEnabled;MaxBitrate.IsEnabled=compressed;VbvBufferSize.IsEnabled=compressed;GopFrames.IsEnabled=compressed;Bitrate.IsEnabled=compressed;
    }
    private void CodecChanged(object sender,SelectionChangedEventArgs e) {
        if(!loaded || applying)return;
        applying=true;
        try {
            string codec=SelectedText(CodecChoice);SelectPlugin(SendCodecChoice,CodecSelection.Plugin(codec));SelectPlugin(ReceiveCodecChoice,CodecSelection.Plugin(codec));
            if(codec!="Bgra")SelectTag(EncoderChoice,CodecSelection.Encoder(codec));
            if(CodecSelection.IsRoyaltyFree(codec)) {
                SelectTag(DecoderChoice,"software");MaxBitrate.Text="0";VbvBufferSize.Text="0";
                SelectPlugin(SendTransportChoice,"transport.udp");SelectPlugin(ReceiveTransportChoice,"transport.udp");
            }
            UpdateCodecControls(codec);
        }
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
        string[] size=SelectedText(ResolutionChoice).Split('x');return new(){AudioMonitorPair=int.Parse(SelectedTag(MonitorPair)),AudioOnly=AudioOnly.IsChecked==true,AudioChannelOrder=ChannelOrder.Text.Trim(),AudioGainDb=AudioGain.Value,AudioMute=AudioMute.IsChecked==true,RtpFrameBytes=int.Parse(RtpFrameBytes.Text),RtpPayloadType=int.Parse(RtpPayloadType.Text),RtpAudioPayloadType=int.Parse(RtpAudioPayloadType.Text),RtpAudioEncoding=SelectedText(AudioEncoding),RtpAudioChannels=int.Parse(RtpAudioChannels.Text),LocalInterface=LocalInterface.Text.Trim(),ReceiveGroup=ReceiveGroup.Text.Trim(),AudioReceiveGroup=AudioReceiveGroup.Text.Trim(),AudioDestination=AudioDestination.Text.Trim(),AudioSendPort=int.Parse(AudioSendPort.Text),AudioReceivePort=int.Parse(AudioReceivePort.Text),AudioInputDevice=(AudioInputChoice.SelectedItem as AudioDevice)?.Id??"",AudioOutputDevice=(AudioOutputChoice.SelectedItem as AudioDevice)?.Id??"",RtpClockMode=SelectedTag(ClockMode),PtpMasterAddress=PtpMaster.Text.Trim(),PtpDomain=int.Parse(PtpDomain.Text),PtpExpectedIdentity=expectedPtpIdentity,RtpParameterSets=rtpParameterSets,Width=int.Parse(size[0]),Height=int.Parse(size[1]),Fps=int.Parse(SelectedText(FpsChoice)),Bitrate=int.Parse(Bitrate.Text),AudioEnabled=AudioEnabled.IsChecked==true || AudioOnly.IsChecked==true,AudioBufferMs=int.Parse(AudioBuffer.Text),EncoderPreset=EncoderPreset.SelectedItem?.ToString()??"ultrafast",MaxBitrate=int.Parse(MaxBitrate.Text),VbvBufferSize=int.Parse(VbvBufferSize.Text),GopFrames=int.Parse(GopFrames.Text),PacingBps=int.Parse(Pacing.Text),Destination=Destination.Text.Trim(),SendPort=int.Parse(SendPort.Text),ReceivePort=int.Parse(ReceivePort.Text),JitterMs=int.Parse(Jitter.Text),Codec=SelectedText(CodecChoice),Encoder=SelectedTag(EncoderChoice),Decoder=SelectedTag(DecoderChoice),DecoderThreads=ReadThreadCount(DecoderThreads,"デコード"),EncoderThreads=ReadThreadCount(EncoderThreads,"エンコード"),InputId=Entry(InputChoice).Info.Id,CodecId=Entry(SendCodecChoice).Info.Id,ReceiveCodecId=Entry(ReceiveCodecChoice).Info.Id,TransportId=Entry(SendTransportChoice).Info.Id,ReceiveTransportId=Entry(ReceiveTransportChoice).Info.Id,Device=DeviceChoice.SelectedItem is VideoCaptureDevice captureDevice?captureDevice.Id:DeviceChoice.SelectedItem?.ToString()??"",CaptureFormatId=(CaptureFormatChoice.SelectedItem as VideoCaptureFormat)?.Id??"",OutputId=Entry(OutputChoice).Info.Id,NativePath=NativePath.Text.Trim(),SourcePath=SourcePath.Text.Trim()};
    }
    private void UpdateButtons() {
        bool tx=sender!=null,rx=receiver!=null;
        AudioOnly.IsEnabled=RtpAudioChannels.IsEnabled=ChannelOrder.IsEnabled=AudioEncoding.IsEnabled=MonitorPair.IsEnabled=!busy && !closing && !tx && !rx;
        bool inputReady=pendingCaptureQueries==0 && (AudioOnly.IsChecked==true || !IsCaptureInput || (DeviceChoice.SelectedItem is VideoCaptureDevice && CaptureFormatChoice.SelectedItem is VideoCaptureFormat));
        SendStart.IsEnabled=loaded && !busy && !closing && !tx && inputReady;ReceiveStart.IsEnabled=loaded && !busy && !closing && !rx;
        InputChoice.IsEnabled=!tx && !busy && !closing && pendingCaptureQueries==0;DeviceChoice.IsEnabled=InputChoice.IsEnabled;
        CaptureFormatChoice.IsEnabled=DeviceChoice.IsEnabled;RefreshDevices.IsEnabled=DeviceChoice.IsEnabled;
        SendStop.IsEnabled=!busy && !closing && tx;ReceiveStop.IsEnabled=!busy && !closing && rx;
        DiagnosticStart.IsEnabled=loaded && !busy && !closing && !tx && !rx && pendingCaptureQueries==0;
        ImportSdpButton.IsEnabled=!busy && !closing && !tx && !rx;AudioInputChoice.IsEnabled=!busy && !closing && !tx && !IsMediaFile;AudioOutputChoice.IsEnabled=!busy && !closing && !rx;
        LoopbackStart.IsEnabled=DiagnosticStart.IsEnabled && inputReady;RtpStart.IsEnabled=LoopbackStart.IsEnabled;StopAll.IsEnabled=!busy && !closing && (tx || rx);
    }
    private void Faulted(string message)=>DispatcherQueue.TryEnqueue(()=>{Message.Text=message;LoopbackStatus.Text="エラー — 停止して設定を確認してください";UpdateButtons();});
    private void AudioOnlyChanged(object sender,RoutedEventArgs e){if(AudioOnly.IsChecked==true)AudioEnabled.IsChecked=true;UpdateButtons();}
    private void AudioGainChanged(NumberBox sender,NumberBoxValueChangedEventArgs e)=>UpdateAudioControls();
    private void AudioMuteChanged(object sender,RoutedEventArgs e)=>UpdateAudioControls();
    private void UpdateAudioControls(){if(!loaded || applying || !double.IsFinite(AudioGain.Value))return;sender?.AudioControls.Set(AudioGain.Value,AudioMute.IsChecked==true);}
    private static string FormatLevels(IReadOnlyList<double>? levels)=>levels==null || levels.Count==0?"待機中":string.Join(" / ",levels.Select((value,index)=>$"CH{index+1} {(double.IsNegativeInfinity(value)?"−∞":value.ToString("F1"))} dBFS"));
    private IPlugin AudioPlugin(string id)=>(catalog.Entries.FirstOrDefault(e=>e.Info.Id==id)??throw new InvalidOperationException("音声プラグインがありません。scripts/build.ps1を実行してください。")).Create();
    private async void ProbeGpu(object sender,RoutedEventArgs e)=>await OperateAsync(async()=>{
        if(this.sender!=null || receiver!=null)throw new InvalidOperationException("GPU検証は送受信を停止して実行してください。");
        string path=NativePath.Text.Trim();GpuResults.Text="GPU方式を検証しています…";
        await using var plugin=Entry(ReceiveCodecChoice).Create();
        if(plugin is not ICodecProbe probe)throw new NotSupportedException("FFmpegコーデックを選択してください。");
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var results=await probe.ProbeAsync(path,timeout.Token);
        GpuResults.Text=string.Join("\n",results.Select(r=>$"{r.Codec} / {r.Mode}: {(r.Available?"実動作OK":"利用不可")} / {r.Detail}"));
        foreach(var item in EncoderChoice.Items.Cast<ComboBoxItem>()) {
            string mode=item.Tag?.ToString()??"";var result=results.FirstOrDefault(r=>r.Mode==mode);
            if(result!=null && mode is not("libx264" or "libx265")){item.Content=$"{mode} (GPU / {(result.Available?"実動作OK":"利用不可")})";item.IsEnabled=result.Available;}
        }
    });
    private async Task StartSenderAsync() {
        var config=ReadSettings();sender=new((IInputPlugin)Entry(InputChoice).Create(),(ICodecPlugin)Entry(SendCodecChoice).Create(),(ITransportPlugin)Entry(SendTransportChoice).Create(),config.AudioEnabled && !IsMediaFile?(IAudioInputPlugin)AudioPlugin("audio.wasapi.microphone"):null);sender.Faulted+=Faulted;
        try {await sender.StartAsync(config);if(sender.SessionDescription is {} sdp){Directory.CreateDirectory(dataDirectory);await File.WriteAllTextAsync(Path.Combine(dataDirectory,"sender.sdp"),sdp);}var format=sender.ActiveFormat!;SendStatus.Text=config.AudioOnly?$"音声送信中 / 48kHz / {config.RtpAudioChannels}ch":$"送信中 / {format.Width}×{format.Height} / {format.Fps}fps / "+(sender.IsCompressed?"再エンコードなし":config.Codec);}
        catch{await sender.DisposeAsync();sender=null;throw;}
    }
    private async Task StartReceiverAsync() {
        var config=ReadSettings();receiver=new((ITransportPlugin)Entry(ReceiveTransportChoice).Create(),(ICodecPlugin)Entry(ReceiveCodecChoice).Create(),(IOutputPlugin)Entry(OutputChoice).Create(),config.AudioEnabled?(IAudioOutputPlugin)AudioPlugin("audio.wasapi.speaker"):null);receiver.Faulted+=Faulted;
        try {await receiver.StartAsync(config);receivedFrames=lastReceiveTick=0;receiveCodec=config.AudioOnly?$"PCM / {config.RtpAudioChannels}ch":config.Codec;Preview.Content=config.AudioOnly?new TextBlock{Text=$"音声受信 / 48kHz / {config.RtpAudioChannels}ch"}:receiver.View;Statistics.Text="受信待機";ReceiveStatus.Text="受信待機 / "+receiveCodec;}
        catch{await receiver.DisposeAsync();receiver=null;throw;}
    }
    private async Task StopSenderAsync(){if(sender!=null){await sender.DisposeAsync();sender=null;}SendStatus.Text="停止中";}
    private async Task StopReceiverAsync(){if(receiver!=null){await receiver.DisposeAsync();receiver=null;}receivedFrames=lastReceiveTick=0;Preview.Content=null;ReceiveStatus.Text="停止中";}
    private async Task OperateAsync(Func<Task> action) {
        if(busy || closing)return;busy=true;UpdateButtons();
        try{await action();Message.Text="";}catch(Exception ex){Report(ex);}finally{busy=false;UpdateButtons();}
    }
    private async void StartSend(object sender,RoutedEventArgs e)=>await OperateAsync(StartSenderAsync);
    private async void StartReceive(object sender,RoutedEventArgs e)=>await OperateAsync(StartReceiverAsync);
    private async void StopSend(object sender,RoutedEventArgs e)=>await OperateAsync(StopSenderAsync);
    private async void StopReceive(object sender,RoutedEventArgs e)=>await OperateAsync(StopReceiverAsync);
    private async void StopEverything(object sender,RoutedEventArgs e)=>await OperateAsync(async()=>{await StopSenderAsync();await StopReceiverAsync();LoopbackStatus.Text="停止中";});
    private async void StartDiagnostic(object sender,RoutedEventArgs e)=>await OperateAsync(async()=>{
        applying=true;
        try{ApplySettings(DiagnosticSettings());await UpdateDevicesAsync();}finally{applying=false;}
        await StartLoopbackAsync("BGRA診断中 / 320×180 / 15fps / 音声なし");
    });
    private async void StartLoopback(object sender,RoutedEventArgs e)=>await OperateAsync(async()=>{
        // Loopback always targets this receiver; keep the selected input and codec settings.
        ConfigureLoopbackAddresses();
        await StartLoopbackAsync("ループバック中 — 現在の入力・圧縮設定を使用しています");
    });
    private async void StartRtpLoopback(object sender,RoutedEventArgs e)=>await OperateAsync(async()=>{
        if(CodecSelection.IsRoyaltyFree(SelectedText(CodecChoice)) && AudioOnly.IsChecked!=true)
            throw new NotSupportedException("AV1/VP8/VP9の比較はUDPと「現在の設定でループバック」を使用してください。RTPはH264/H265専用です。");
        if(!catalog.Entries.Any(p=>p.Info.Id=="transport.rtp2110"))throw new InvalidOperationException("RTPプラグインを配置してください。");
        if(SelectedText(CodecChoice)=="Bgra")SelectText(CodecChoice,"H264");
        SelectPlugin(SendCodecChoice,"codec.ffmpeg");SelectPlugin(ReceiveCodecChoice,"codec.ffmpeg");
        SelectPlugin(SendTransportChoice,"transport.rtp2110");SelectPlugin(ReceiveTransportChoice,"transport.rtp2110");
        ConfigureLoopbackAddresses();
        await StartLoopbackAsync("RTP / 規格適合未検証 / "+(AudioOnly.IsChecked==true?$"音声のみ / {RtpAudioChannels.Text}ch":AudioEnabled.IsChecked==true?"映像＋音声":"映像のみ"));
    });
    private async Task StartLoopbackAsync(string status) {
        if(Entry(ReceiveTransportChoice).Is<IRtpSessionTransport>() && AudioOnly.IsChecked!=true) {
            await using var probe=(IInputPlugin)Entry(InputChoice).Create();var format=await PipelineSession.ProbeInputFormatAsync(probe,ReadSettings());
            SelectText(ResolutionChoice,$"{format.Width}x{format.Height}");SelectText(FpsChoice,format.Fps.ToString());
            if(SelectedText(ResolutionChoice)!=$"{format.Width}x{format.Height}" || SelectedText(FpsChoice)!=format.Fps.ToString())throw new NotSupportedException("RTP受信形式を設定できません。この入力形式はCLIで指定してください。");
        }
        try{await StartReceiverAsync();await Task.Delay(100);await StartSenderAsync();LoopbackStatus.Text=status;}
        catch{await StopSenderAsync();await StopReceiverAsync();throw;}
    }
    private async void SaveSettings(object sender,RoutedEventArgs e){try{await SettingsStore.SaveAsync(Path.Combine(dataDirectory,"winui-settings.json"),ReadSettings());Message.Text="設定を保存しました。";}catch(Exception ex){Report(ex);}}
    private async void ChooseNativeFolder(object sender,RoutedEventArgs e) {
        try{var picker=new FolderPicker();picker.FileTypeFilter.Add("*");WinRT.Interop.InitializeWithWindow.Initialize(picker,WinRT.Interop.WindowNative.GetWindowHandle(this));var folder=await picker.PickSingleFolderAsync();if(folder!=null)NativePath.Text=folder.Path;}
        catch(Exception ex){Report(ex);}
    }
    private async void ChooseSourceFile(object sender,RoutedEventArgs e) {
        try{var picker=new FileOpenPicker();foreach(string extension in new[]{".mp4",".mkv",".mov",".avi",".webm",".m4v",".ts",".mts",".wmv",".h264",".h265",".264",".265",".wav",".flac",".aiff",".mp3"})picker.FileTypeFilter.Add(extension);WinRT.Interop.InitializeWithWindow.Initialize(picker,WinRT.Interop.WindowNative.GetWindowHandle(this));var file=await picker.PickSingleFileAsync();if(file==null)return;
            bool annex=new[]{".h264",".h265",".264",".265"}.Contains(file.FileType,StringComparer.OrdinalIgnoreCase);
            applying=true;
            try {
                SourcePath.Text=file.Path;if(new[]{".wav",".flac",".aiff",".mp3"}.Contains(file.FileType,StringComparer.OrdinalIgnoreCase))AudioOnly.IsChecked=true;SelectPlugin(InputChoice,annex?"input.annexb":"input.mediafile");
                string codec=annex?(file.FileType.EndsWith("265")?"H265":"H264"):(SelectedText(CodecChoice)=="H265"?"H265":"H264");
                SelectText(CodecChoice,codec);SelectTag(EncoderChoice,codec=="H265"?"libx265":"libx264");
                SelectPlugin(SendCodecChoice,"codec.ffmpeg");SelectPlugin(ReceiveCodecChoice,"codec.ffmpeg");AudioEnabled.IsChecked=!annex;
                await UpdateDevicesAsync();UpdateCodecControls(codec);UpdateSourceControls();
                Message.Text=annex?"Annex B映像を選択しました。解像度とFPSを元映像に合わせてください。":"動画を選択しました。ファイルの映像・音声を送信します。「現在の設定でループバック」で確認できます。";
            } finally{applying=false;}}
        catch(Exception ex){Report(ex);}
    }
    private void Report(Exception ex){Message.Text=ex.Message;try{new FileLog(Path.Combine(dataDirectory,"dragonet.log")).Write(ex.ToString());}catch(IOException){}catch(UnauthorizedAccessException){}}
    private void UpdateStats() {
        if(sender!=null && !sender.IsRunning)SendStatus.Text=sender.Error==null?"送信完了 — 停止すると最初から再送できます":"送信エラー — 停止して再開してください";
        if(receiver!=null) {
            bool audioOnly=AudioOnly.IsChecked==true;long count=receiver.Metrics.Snapshot().Counters.GetValueOrDefault(audioOnly?"audio_received_packets":"received_frames");
            if(count>receivedFrames)lastReceiveTick=Stopwatch.GetTimestamp();
            receivedFrames=count;
            // UDP has no disconnect event. Treat two seconds without complete video frames as waiting.
            ReceiveStatus.Text=!receiver.IsRunning
                ?(receiver.Error==null?"受信終了 — 停止して再開してください":"受信エラー — 停止して再開してください")
                :lastReceiveTick==0?"受信待機 / "+receiveCodec
                :Stopwatch.GetElapsedTime(lastReceiveTick).TotalSeconds<2?"受信中 / "+receiveCodec
                :"受信待機（データが届いていません） / "+receiveCodec;
        }
        AudioLevels.Text="送信: "+FormatLevels(sender?.AudioControls.Meter.Levels)+"\n受信: "+FormatLevels(receiver?.AudioMeter.Levels);var b=new StringBuilder();var books=new List<(string,MetricBook)>();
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
        if((sender?.ClockStatus??receiver?.ClockStatus) is {} clock)b.AppendLine("参照時計: "+clock);
        var process=Process.GetCurrentProcess();var now=Stopwatch.GetTimestamp();var cpu=process.TotalProcessorTime;
        b.AppendLine($"CPU: {(cpu-lastCpu).TotalSeconds/Math.Max(.001,Stopwatch.GetElapsedTime(lastTick,now).TotalSeconds)/Environment.ProcessorCount*100:F1}%  RSS: {process.WorkingSet64/1048576} MiB");lastCpu=cpu;lastTick=now;
        b.AppendLine("GPU利用率 / RTT / 正確な片道遅延: 未計測");
        if(receiver?.Error is {} error)b.AppendLine("RX error: "+error);
        Statistics.Text=b.ToString();
    }
    private async void OnClosing(AppWindow sender,AppWindowClosingEventArgs e) {
        if(closed)return;e.Cancel=true;if(closing)return;closing=true;captureQueries.Cancel();UpdateButtons();timer.Stop();
        try{if(loading!=null)await loading;while(busy || pendingCaptureQueries>0)await Task.Delay(20);await StopSenderAsync();await StopReceiverAsync();Preview.Content=null;InputChoice.ItemsSource=null;SendCodecChoice.ItemsSource=null;ReceiveCodecChoice.ItemsSource=null;OutputChoice.ItemsSource=null;await catalog.DisposeAsync();}
        catch(Exception ex){Report(ex);}finally{closed=true;Close();}
    }
}
