using System.Text.Json;
using Dragonet.Core;
using Dragonet.ObsBridge;
using Dragonet.Sdk;

// stdout belongs exclusively to the binary frame protocol, including during plugin loading.
using var video = Console.OpenStandardOutput();
Console.SetOut(Console.Error);
try {
    if (args.Length != 1) throw new ArgumentException("Usage: Dragonet.ObsBridge SETTINGS.json");
    var settings = JsonSerializer.Deserialize<ObsBridgeSettings>(await File.ReadAllTextAsync(args[0]))
        ?? throw new InvalidDataException("Settings must be a JSON object.");
    if (settings.Decoder == "d3d11va-direct")
        throw new NotSupportedException("OBS bridge requires CPU frames. Use software or a decoder with CPU readback.");
    await using var catalog = new PluginCatalog([typeof(AppSettings).Assembly]);
    await catalog.LoadAsync(Path.Combine(AppContext.BaseDirectory, "plugins"));
    if (catalog.Errors.Count != 0) throw new InvalidOperationException(string.Join(Environment.NewLine, catalog.Errors));
    T Create<T>(string id) where T : IPlugin => (T)(catalog.Entries.Single(e => e.Info.Id == id).Create());
    var writer = new PipeMediaWriter(video);
    using var stop = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
    if (settings.ReceiveTransportId == "transport.ffmpeg") {
        await using var media = Create<IMediaTransportPlugin>("transport.ffmpeg");
        try { await MediaReceiver.RunAsync(media, settings, writer, stop.Token); }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        return 0;
    }
    var audio = settings.AudioEnabled ? new PipeAudioOutput(writer) : null;
    await using var receiver = new ReceiverSession(Create<ITransportPlugin>(settings.ReceiveTransportId),
        Create<ICodecPlugin>(settings.ReceiveCodecId), new PipeVideoOutput(writer), audio);
    await receiver.StartAsync(settings);
    try {
        while (!stop.IsCancellationRequested && receiver.Error == null && audio?.LastError == null)
            await Task.Delay(100, stop.Token);
    } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    if (receiver.Error != null) throw new IOException(receiver.Error);
    if (audio?.LastError != null) throw new IOException(audio.LastError);
    return 0;
} catch (Exception e) {
    Console.Error.WriteLine(e);
    return 1;
}
