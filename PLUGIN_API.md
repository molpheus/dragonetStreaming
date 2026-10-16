# プラグインSDK v1

SDKアセンブリのバージョン1.0.0.0とPluginInfo.ApiVersion=1に一致するプラグインを受け入れます。互換性が変わる契約追加時はAPIまたはSDKアセンブリバージョンを更新してください。

## DLLの配置と検出

```text
Dragonet.App.dll
Dragonet.Sdk.dll
plugins/
  Dragonet.Transport.Udp/
    Dragonet.Transport.Udp.dll
    Dragonet.Transport.Udp.deps.json
  Dragonet.Codec.FFmpeg/
    Dragonet.Codec.FFmpeg.dll
    Dragonet.Codec.FFmpeg.deps.json
    FFmpeg.AutoGen.dll
    native/  # FFmpeg 8.1のshared DLLと依存DLL
```

ホストは`plugins`以下の`Dragonet.*.dll`を探索します。外部プラグイン名はこの接頭辞にしてください。非abstract・引数なしコンストラクター・IPlugin実装を検出します。コンストラクターとCapabilitiesは軽量とし、実デバイスを開始しないでください。同じDLLでInputとCodecを実装する複数型を提供できます。SDK DLLはホストと型を共有し、プラグインのSDKのコピーはロードしません。

API不一致、SDKアセンブリバージョン不一致、ID重複、不正DLLはErrorsへ記録して対象DLLを拒否します。DLL内の型の登録はまとめて確定するため、途中失敗でアンロード済みの型を公開しません。

AssemblyDependencyResolverでmanaged/native依存を解決し、追加のnativeサブフォルダーも探索します。FFmpeg.AutoGenのライブラリ探索は当該プラグイン内のNativeRuntimeが担当し、指定フォルダーとABIを検証します。

## ライフサイクル

`InitializeAsync → StartAsync → 操作 → StopAsync → DisposeAsync`。初期化失敗もDisposeします。実行中の設定更新はPluginBaseでは拒否し、停止後にUpdateSettingsAsyncします。本体GUIは停止して新しいSessionを生成します。同じインスタンスでの同時開始は許可しません。送受信は別インスタンスを作成します。

入力、エンコード、デコード、受信、出力のフレーム所有権は[ARCHITECTURE.md](ARCHITECTURE.md)を参照してください。IInputPluginはIsCompressedとDevices、IAsyncEnumerableで取得。ICodecPluginはEncodeAsync/DecodeAsync/ResetDecoderAsync。ITransportPluginはCodecに依存しないSendAsync/ReceiveAsync。IOutputPluginは表示Viewと借用PresentAsyncです。

PluginInfoにはID・名前・バージョン・API。Capabilitiesは実装済み機能と依存条件・利用不可の説明を返します。LastErrorとMetricBookでエラー・統計を提供します。GPUの有無やFFmpegのビルド設定は初期化・実際のコーデック開始で検証し、GPUからソフトウェアへの暗黙の切り替えをしません。

v1 Codecの返却は1入力につき最大1出力なので、Bフレーム・先読み・複数フレームを含むPacketは未対応です。H.264/H.265 Annex Bアクセスユニットを1フレームとして返してください。エンコードが遅延してEAGAINになった場合は初期実装ではエラーとします。将来のAPIでは非同期多出力・フラッシュとGPU fence契約が必要です。

FFmpegプラグインは`PluginSettings.Values["decoderThreads"]`を受け取ります。省略時1、0はFFmpegの自動選択、1〜64はデコード用スレッド数です。範囲外・整数以外は初期化時に拒否します。デコーダー生成・リセット後の再生成時に`AVCodecContext.thread_count`へ適用し、`thread_type=FF_THREAD_SLICE`でフレーム遅延を追加するframe threadingを避けます。CPUエンコードは`PluginSettings.Values["encoderThreads"]`（省略時1、0は自動、1〜64）で指定します。libx264はthread_countとslice threading、libx265はframe-threads=1を維持したままworker pool（1はnone、0は自動、複数は指定数）とWPPを設定します。GPUエンコーダーにはこの設定を適用しません。

FFmpegの低遅延エンコード設定は`preset`（CPU用、既定ultrafast）、`maxBitrate`（bps、既定0）、`vbvBufferSize`（bit、既定0）、`gop`（フレーム、既定0）です。`EncoderTuning`でホストとプラグインの入力を検証します。maxBitrate/vbvBufferSizeは両方0または両方正値とし、最大値はそれぞれ800,000,000、maxBitrateは目標bitrate以上です。gopは0〜600で、0は従来のmax(1,FPS/2)へ変換します。AVCodecContextのrc_max_rate/rc_buffer_size/gop_sizeに適用し、GPU固有のレート制御モードは従来のままです。CPUではpresetを変更してもtune=zerolatency、B=0、先読み=0を維持します。実行中変更はできません。

## オプションの音声契約

既存映像インターフェースは変更せず、`IAudioInputPlugin`、`IAudioOutputPlugin`、`IAudioTransportPlugin`を追加しています。映像のみのv1プラグインはそのまま利用できます。音声を有効にしたホストは音声対応Transportと入出力を要求し、対応していなければ開始時に拒否します。

AudioPacketは48kHz/mono/PCM16LEの240サンプル（480byte）を所有する管理配列です。入力はReadAudioAsyncの返却で配列を渡します。TransportとOutputは呼び出し中の借用で、後で使う場合はコピーします。TimestampUsは送信側QPCをマイクロ秒へ換算した値、VideoClockFrequencyは同じ送信側Stopwatch.Frequencyです。映像のCaptureTimestampは従来のticksのまま、受信側は送信側周波数を使って変換します。音声のStreamIdはSenderSessionが映像と同じ値を設定します。

PlaybackPositionは再生中の送信元時刻、StreamId、送信側時計周波数と、観測した受信側Stopwatch時刻です。受信Coreはこの位置を基準に映像を表示します。音声が届かない場合は待機を打ち切り、映像だけの表示を継続してav_clock_unavailableに記録します。AudioBufferMs=40〜500（既定80）、映像ポート+1が音声ポートです。

ファイル入力用のオプション契約IMediaFileInputはIInputPluginとIAudioInputPluginを兼ね、SourceFormat（送信用の寸法・FPS・Codec）とHasAudioを公開します。ホストは入力初期化後にSourceFormatをエンコーダー・Transportへ渡し、HasAudio=falseの場合はマイクへフォールバックしません。映像・音声の両方を読む場合もライフサイクルを二重に呼ばず、映像EOF後に音声タスクの完了も待ちます。audioEnabled=falseのとき音声デコードは省略できます。

## 停止・アンロード

ホストはCancellationTokenで取得・送受信を停止し、全ワーカーをjoinしてからStop/Disposeします。プラグインはCOM、AVCodecContext、AVFrame、AVPacket、Socket、所有バッファを解放し、スレッド・イベント購読を残してはいけません。ALC.Unload後、型・インスタンス・UI選択肢への参照をすべて外したときGCがアンロードを完了します。管理プラグインについてGCまで確認する自動テストがあります。

FFmpeg.AutoGenが動的ロードするnativeライブラリはプロセス寿命扱いです。AVリソースは停止時に解放しますが、FFmpegのnative DLL交換・ABI更新はアプリを終了して行ってください。GUIの実行中DLLホット交換・同一プロセス内で複数ABIは対応しません。ALCは信頼できないコードの隔離機構ではありません。

## 最小サンプル

`samples/Dragonet.SampleInput`はSDKだけを参照するBGRA入力です。

```powershell
dotnet build samples/Dragonet.SampleInput -c Release
# 停止したアプリの plugins/Dragonet.SampleInput/ にDLLとdeps.jsonを配置し再起動
```

再送/FECや直接GPU描画を追加する際は、新しいTransport/Output DLLを同じSDK契約で選択できます。プロトコルの変更はバージョンを更新し、旧受信機への暗黙互換を避けてください。
