using System.ComponentModel;
using System.IO;
using System.Diagnostics;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Dragonet.Core;
using Dragonet.Sdk;
namespace Dragonet.App;
public partial class MainWindow : Window {
    private readonly PluginCatalog catalog=new();private SenderSession? sender;private ReceiverSession? receiver;
    private readonly string dataDirectory=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Dragonet");
    private readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromMilliseconds(500)};
    private readonly Dictionary<MetricBook,(double Time,Dictionary<string,long> Counts)> previous=[];
    private TimeSpan lastCpu=Process.GetCurrentProcess().TotalProcessorTime;private long lastTick=Stopwatch.GetTimestamp();private bool closed;
    public MainWindow(){InitializeComponent();timer.Tick+=(_,_)=>UpdateStats();}
    private async void OnLoaded(object sender,RoutedEventArgs e) {
        try {
            await catalog.LoadAsync(Path.Combine(AppContext.BaseDirectory,"plugins"));
            SetChoices(InputChoice,catalog.Entries.Where(e=>e.Is<IInputPlugin>()));SetChoices(SendCodecChoice,catalog.Entries.Where(e=>e.Is<ICodecPlugin>()));SetChoices(ReceiveCodecChoice,catalog.Entries.Where(e=>e.Is<ICodecPlugin>()));
            SetChoices(SendTransportChoice,catalog.Entries.Where(e=>e.Is<ITransportPlugin>()));SetChoices(ReceiveTransportChoice,catalog.Entries.Where(e=>e.Is<ITransportPlugin>()));SetChoices(OutputChoice,catalog.Entries.Where(e=>e.Is<IOutputPlugin>()));
            var s=await SettingsStore.LoadAsync(Path.Combine(dataDirectory,"settings.json"));
            SelectPlugin(InputChoice,s.InputId);SelectPlugin(SendCodecChoice,s.CodecId);SelectPlugin(ReceiveCodecChoice,s.ReceiveCodecId);SelectPlugin(SendTransportChoice,s.TransportId);SelectPlugin(ReceiveTransportChoice,s.ReceiveTransportId);SelectPlugin(OutputChoice,s.OutputId);
            DeviceChoice.SelectedItem=s.Device;SelectText(CodecChoice,s.Codec);SelectText(ResolutionChoice,$"{s.Width}x{s.Height}");SelectText(FpsChoice,s.Fps.ToString());SelectTag(EncoderChoice,s.Encoder);SelectTag(DecoderChoice,s.Decoder);
            Pacing.Text=s.PacingBps.ToString();Bitrate.Text=s.Bitrate.ToString();Destination.Text=s.Destination;SendPort.Text=s.SendPort.ToString();ReceivePort.Text=s.ReceivePort.ToString();Jitter.Text=s.JitterMs.ToString();NativePath.Text=s.NativePath;SourcePath.Text=s.SourcePath;
            CapabilityText.Text=string.Join("\n",catalog.Entries.SelectMany(e=>e.Capabilities.Select(c=>$"{e.Info.Id} / {c.Name}: {(c.Available?"実装済・依存条件あり":"利用不可")} — {c.Detail}")));
            Message.Text=catalog.Errors.Count==0?$"{catalog.Entries.Count}個の外部プラグインを読み込みました。":string.Join("\n",catalog.Errors);timer.Start();
        }catch(Exception ex){Report(ex);}
    }
    private static void SetChoices(ComboBox box,IEnumerable<PluginEntry> entries){box.ItemsSource=entries.ToArray();box.SelectedIndex=0;}
    private static void SelectPlugin(ComboBox box,string id){var item=box.Items.Cast<PluginEntry>().FirstOrDefault(e=>e.Info.Id==id);if(item!=null)box.SelectedItem=item;}
    private static void SelectText(ComboBox box,string text){box.SelectedItem=box.Items.Cast<ComboBoxItem>().FirstOrDefault(i=>Equals(i.Content,text));if(box.SelectedItem==null)box.SelectedIndex=0;}
    private static void SelectTag(ComboBox box,string text){box.SelectedItem=box.Items.Cast<ComboBoxItem>().FirstOrDefault(i=>Equals(i.Tag,text));if(box.SelectedItem==null)box.SelectedIndex=0;}
    private static PluginEntry Entry(ComboBox box)=>(PluginEntry)(box.SelectedItem??throw new InvalidOperationException("Required plugin unavailable."));
    private static string Text(ComboBox box)=>((ComboBoxItem)box.SelectedItem).Content.ToString()!;
    private static string SelectedTag(ComboBox box)=>((ComboBoxItem)box.SelectedItem).Tag.ToString()!;
    private void InputChanged(object sender,SelectionChangedEventArgs e) {
        if(InputChoice.SelectedItem is not PluginEntry entry || DeviceChoice==null)return;
        // Plugin constructors are lightweight; dispose temporary discovery instances.
        _=UpdateDevices(entry);
    }
    private async Task UpdateDevices(PluginEntry entry){await using var p=entry.Create();DeviceChoice.ItemsSource=((IInputPlugin)p).Devices;DeviceChoice.SelectedIndex=0;}
    private AppSettings ReadSettings() {
        string[] size=Text(ResolutionChoice).Split('x');return new(){Width=int.Parse(size[0]),Height=int.Parse(size[1]),Fps=int.Parse(Text(FpsChoice)),Bitrate=int.Parse(Bitrate.Text),PacingBps=int.Parse(Pacing.Text),Destination=Destination.Text.Trim(),SendPort=int.Parse(SendPort.Text),ReceivePort=int.Parse(ReceivePort.Text),JitterMs=int.Parse(Jitter.Text),Codec=Text(CodecChoice),Encoder=SelectedTag(EncoderChoice),Decoder=SelectedTag(DecoderChoice),InputId=Entry(InputChoice).Info.Id,CodecId=Entry(SendCodecChoice).Info.Id,ReceiveCodecId=Entry(ReceiveCodecChoice).Info.Id,TransportId=Entry(SendTransportChoice).Info.Id,ReceiveTransportId=Entry(ReceiveTransportChoice).Info.Id,Device=DeviceChoice.SelectedItem?.ToString()??"",OutputId=Entry(OutputChoice).Info.Id,NativePath=NativePath.Text.Trim(),SourcePath=SourcePath.Text.Trim()};
    }
    private async void StartSend(object sender,RoutedEventArgs e) {
        SendStart.IsEnabled=false;
        try {
            this.sender=new((IInputPlugin)Entry(InputChoice).Create(),(ICodecPlugin)Entry(SendCodecChoice).Create(),(ITransportPlugin)Entry(SendTransportChoice).Create());
            this.sender.Faulted+=message=>Dispatcher.BeginInvoke(()=>{SendStatus.Text="エラー: "+message;Message.Text=message;SendStop.IsEnabled=true;});
            await this.sender.StartAsync(ReadSettings());SendStop.IsEnabled=true;SendStatus.Text="送信中 / "+(this.sender.IsCompressed?"再エンコードなし":SelectedTag(EncoderChoice));Message.Text="";
        }catch(Exception ex){if(this.sender!=null){await this.sender.DisposeAsync();this.sender=null;}SendStart.IsEnabled=true;Report(ex);}
    }
    private async void StopSend(object sender,RoutedEventArgs e) {
        SendStop.IsEnabled=false;try{if(this.sender!=null)await this.sender.DisposeAsync();this.sender=null;SendStatus.Text="停止中";}catch(Exception ex){Report(ex);}finally{SendStart.IsEnabled=true;}
    }
    private async void StartReceive(object sender,RoutedEventArgs e) {
        ReceiveStart.IsEnabled=false;
        try {
            receiver=new((ITransportPlugin)Entry(ReceiveTransportChoice).Create(),(ICodecPlugin)Entry(ReceiveCodecChoice).Create(),(IOutputPlugin)Entry(OutputChoice).Create());
            receiver.Faulted+=message=>Dispatcher.BeginInvoke(()=>{ReceiveStatus.Text="エラー: "+message;Message.Text=message;ReceiveStop.IsEnabled=true;});
            await receiver.StartAsync(ReadSettings());Preview.Content=receiver.View;ReceiveStop.IsEnabled=true;ReceiveStatus.Text="受信待機 / "+SelectedTag(DecoderChoice);Message.Text="";
        }catch(Exception ex){if(receiver!=null){await receiver.DisposeAsync();receiver=null;}ReceiveStart.IsEnabled=true;Report(ex);}
    }
    private async void StopReceive(object sender,RoutedEventArgs e) {
        ReceiveStop.IsEnabled=false;try{if(receiver!=null)await receiver.DisposeAsync();receiver=null;Preview.Content=null;ReceiveStatus.Text="停止中";}catch(Exception ex){Report(ex);}finally{ReceiveStart.IsEnabled=true;}
    }
    private async void SaveSettings(object sender,RoutedEventArgs e){try{await SettingsStore.SaveAsync(Path.Combine(dataDirectory,"settings.json"),ReadSettings());Message.Text="設定を保存しました。";}catch(Exception ex){Report(ex);}}
    private void Report(Exception ex){Message.Text=ex.Message;new FileLog(Path.Combine(dataDirectory,"dragonet.log")).Write(ex.ToString());}
    private void UpdateStats() {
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
    private async void OnClosing(object? sender,CancelEventArgs e) {
        if(closed)return;e.Cancel=true;IsEnabled=false;timer.Stop();
        try{if(this.sender!=null)await this.sender.DisposeAsync();if(receiver!=null)await receiver.DisposeAsync();await catalog.DisposeAsync();}
        finally{closed=true;Close();}
    }
}
