# プラグインSDK v1

配布物と組み込み手順は[プラグインDLL利用ガイド](docs/PLUGIN_BUNDLE_GUIDE.md)、AIが読む入口は[AI向け利用契約](docs/AI_PLUGIN_USAGE.md)を参照してください。`scripts/package-plugins.ps1` が資料・DLL・契約ソース・実行サンプルを一緒にパッケージ化します。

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
  Dragonet.Codec.RoyaltyFree/
    Dragonet.Codec.RoyaltyFree.dll
    Dragonet.Codec.RoyaltyFree.deps.json
    native/DragonetRoyaltyFree.dll
    licenses/  # libaom/libvpxの通知・特許許諾文
```

ホストは`plugins`以下の`Dragonet.*.dll`を探索します。外部プラグイン名はこの接頭辞にしてください。非abstract・引数なしコンストラクター・IPlugin実装を検出します。コンストラクターとCapabilitiesは軽量とし、実デバイスを開始しないでください。同じDLLでInputとCodecを実装する複数型を提供できます。SDK DLLはホストと型を共有し、プラグインのSDKのコピーはロードしません。

API不一致、SDKアセンブリバージョン不一致、ID重複、不正DLLはErrorsへ記録して対象DLLを拒否します。DLL内の型の登録はまとめて確定するため、途中失敗でアンロード済みの型を公開しません。

AssemblyDependencyResolverでmanaged/native依存を解決し、追加のnativeサブフォルダーも探索します。FFmpeg.AutoGenのライブラリ探索は当該プラグイン内のNativeRuntimeが担当し、指定フォルダーとABIを検証します。

## ライフサイクル

`InitializeAsync → StartAsync → 操作 → StopAsync → DisposeAsync`。初期化失敗もDisposeします。実行中の設定更新はPluginBaseでは拒否し、停止後にUpdateSettingsAsyncします。本体GUIは停止して新しいSessionを生成します。同じインスタンスでの同時開始は許可しません。送受信は別インスタンスを作成します。

入力、エンコード、デコード、受信、出力のフレーム所有権は[ARCHITECTURE.md](ARCHITECTURE.md)を参照してください。IInputPluginはIsCompressedとDevices、IAsyncEnumerableで取得。ICodecPluginはEncodeAsync/DecodeAsync/ResetDecoderAsync。ITransportPluginはCodecに依存しないSendAsync/ReceiveAsync。IOutputPluginは表示Viewと借用PresentAsyncです。

PluginInfoにはID・名前・バージョン・API。Capabilitiesは実装済み機能と依存条件・利用不可の説明を返します。LastErrorとMetricBookでエラー・統計を提供します。GPUの有無やFFmpegのビルド設定は初期化・実際のコーデック開始で検証し、GPUからソフトウェアへの暗黙の切り替えをしません。

v1 Codecの返却は1入力につき最大1出力なので、送信CodecではBフレーム・先読み・複数の表示フレームを含むPacketは未対応です。H.264/H.265はAnnex Bアクセスユニット、VP8/VP9は圧縮フレーム、AV1は1フレーム分のOBU列を返します。VP8/VP9/AV1にIVF等のファイルヘッダーは付けません。FFmpegエンコードが遅延してEAGAINになった場合はエラーとします。メディアファイル入力の復号は別の契約で、元ファイルのBフレームも処理します。

| CodecId | 値 | プラグイン | 現在の映像Transport |
| --- | ---: | --- | --- |
| Bgra | 0 | `codec.raw` | DNET/UDP |
| H264 / H265 | 1 / 2 | `codec.ffmpeg` | DNET/UDP、H264/H265用RTP |
| Vp8 / Vp9 / Av1 | 3 / 4 / 5 | `codec.royaltyfree` | DNET/UDP |

`codec.royaltyfree`はlibvpx/libaomを直接呼び、FFmpegを使いません。`role=encode/decode`、CPU BGRA入力/出力、software decodeを使用します。encode/decode各スレッド数は既定1、0はCPU数から1〜64に選択します。目標`bitrate`と`gop`を受け付け、先読み0・100msのCBRバッファを使います。`maxBitrate`・`vbvBufferSize`は0のみ、CPUプリセットは調整に使用しません。`NativePath`はFFmpeg用で、このプラグインは自身の`native/`を参照します。詳細は[コーデック資料](docs/ROYALTY_FREE_CODECS.md)を参照してください。

FFmpegプラグインは`PluginSettings.Values["decoderThreads"]`を受け取ります。省略時1、0はFFmpegの自動選択、1〜64はデコード用スレッド数です。範囲外・整数以外は初期化時に拒否します。デコーダー生成・リセット後の再生成時に`AVCodecContext.thread_count`へ適用し、`thread_type=FF_THREAD_SLICE`でフレーム遅延を追加するframe threadingを避けます。CPUエンコードは`PluginSettings.Values["encoderThreads"]`（省略時1、0は自動、1〜64）で指定します。libx264はthread_countとslice threading、libx265はframe-threads=1を維持したままworker pool（1はnone、0は自動、複数は指定数）とWPPを設定します。GPUエンコーダーにはこの設定を適用しません。

FFmpegの低遅延エンコード設定は`preset`（CPU用、既定ultrafast）、`maxBitrate`（bps、既定0）、`vbvBufferSize`（bit、既定0）、`gop`（フレーム、既定0）です。`EncoderTuning`でホストとプラグインの入力を検証します。maxBitrate/vbvBufferSizeは両方0または両方正値とし、最大値はそれぞれ800,000,000、maxBitrateは目標bitrate以上です。gopは0〜600で、0は従来のmax(1,FPS/2)へ変換します。AVCodecContextのrc_max_rate/rc_buffer_size/gop_sizeに適用し、GPU固有のレート制御モードは従来のままです。CPUではpresetを変更してもtune=zerolatency、B=0、先読み=0を維持します。実行中変更はできません。

## オプションの音声契約

既存映像インターフェースは変更せず、`IAudioInputPlugin`、`IAudioOutputPlugin`、`IAudioTransportPlugin`を追加しています。映像のみのv1プラグインはそのまま利用できます。音声を有効にしたホストは音声対応Transportと入出力を要求し、対応していなければ開始時に拒否します。

AudioPacketは48kHz・240 sample frames（5ms）の管理PCM配列を所有します。Formatに1〜8chと16/24bitを持ち、PCMはinterleaved signed little-endianです。既定は従来のmono16/480byte、8ch24bitは5760byteです。入力はReadAudioAsyncの返却で配列を渡します。TransportとOutputは呼び出し中の借用で、後で使う場合はコピーします。TimestampUsは送信側QPCをマイクロ秒へ換算した値、VideoClockFrequencyは同じ送信側Stopwatch.Frequencyです。映像のCaptureTimestampは従来のticksのまま、受信側は送信側周波数を使って変換します。音声のStreamIdはSenderSessionが映像と同じ値を設定します。

PlaybackPositionは再生中の送信元時刻、StreamId、送信側時計周波数と、観測した受信側Stopwatch時刻です。受信Coreはこの位置を基準に映像を表示します。音声が届かない場合は待機を打ち切り、映像だけの表示を継続してav_clock_unavailableに記録します。AudioBufferMs=40〜500（既定80）、既定音声ポートはDNETが映像+1、RTPが映像+2で明示指定も可能です。

ファイル入力用のオプション契約IMediaFileInputはIInputPluginとIAudioInputPluginを兼ね、SourceFormat（送信用の寸法・FPS・Codec）とHasAudioを公開します。ホストは入力初期化後にSourceFormatをエンコーダー・Transportへ渡し、HasAudio=falseの場合はマイクへフォールバックしません。映像・音声の両方を読む場合もライフサイクルを二重に呼ばず、映像EOF後に音声タスクの完了も待ちます。audioEnabled=falseのとき音声デコードは省略できます。

## オプションのWindowsキャプチャ契約

`IVideoCaptureInput`は既存IInputPluginを変更せず追加するオプション契約です。`GetDevicesAsync`は`VideoCaptureDevice(Id,Name)`、`GetFormatsAsync(deviceId)`は`VideoCaptureFormat`（形式ID、寸法、FPSの分子・分母、サブタイプ）を返します。ホストは表示名ではなくIDを保存し、`device`と`captureFormat`で初期化へ渡します。従来の映像プラグインはこの契約を実装する必要がありません。

初期化後の`SourceFormat`は、選択した形式の実寸法・切り上げた整数FPS・送信コーデックです。Coreはこれでエンコーダーを設定します。取得時刻はフレームごとのQPCを保持するため、29.97fps等の入力間隔を整数FPSに再配置しません。形式は偶数寸法・最大3840×2160・1〜60fpsに制限します。

WindowsプラグインIDは`input.windows.capture`。同期的な`Devices`は使わず、ホストは非同期列挙を使います。コンストラクター・Capabilitiesでは機器を開かず、形式列挙時のみ一時的に開いて終了時に解放します。ReadAsyncは単一消費者で、正常停止はEOF、失敗や無映像は例外、呼出側取消はOperationCanceledExceptionとして通知します。返したフレームの所有権は呼出側へ移り、未消費フレームは入力が破棄します。

## 停止・アンロード（共通）

ホストはCancellationTokenで取得・送受信を停止し、全ワーカーをjoinしてからStop/Disposeします。プラグインはCOM、AVCodecContext、AVFrame、AVPacket、Socket、所有バッファを解放し、スレッド・イベント購読を残してはいけません。ALC.Unload後、型・インスタンス・UI選択肢への参照をすべて外したときGCがアンロードを完了します。管理プラグインについてGCまで確認する自動テストがあります。

FFmpeg.AutoGenが動的ロードするnativeライブラリはプロセス寿命扱いです。AVリソースは停止時に解放しますが、FFmpegのnative DLL交換・ABI更新はアプリを終了して行ってください。GUIの実行中DLLホット交換・同一プロセス内で複数ABIは対応しません。ALCは信頼できないコードの隔離機構ではありません。

## 最小サンプル

`samples/Dragonet.SampleInput`はSDKだけを参照するBGRA入力です。

```powershell
dotnet build samples/Dragonet.SampleInput -c Release
# 停止したアプリの plugins/Dragonet.SampleInput/ にDLLとdeps.jsonを配置し再起動
```

再送/FECや直接GPU描画を追加する際は、新しいTransport/Output DLLを同じSDK契約で選択できます。プロトコルの変更はバージョンを更新し、旧受信機への暗黙互換を避けてください。
# RTP接続情報のオプション契約

`IRtpSessionTransport : ITransportPlugin`は`CreateSessionDescription(IPEndPoint)`でSDPを返します。送信入力の実形式でTransportを初期化した後に呼びます。既存プラグインのAPI v1は変更せず、DNET Transportには実装を要求しません。`SenderSession.SessionDescription`からGUI/CLIが出力できます。ローカル時計の移行モードはPTP同期やST 2110適合をSDPへ宣言しません。`RtpFrameBytes`はIPヘッダー込みの固定フレーム予算としてCoreから`rtpFrameBytes`キーで渡します。

## RTP拡張契約（2026-10-20）

`IAudioDeviceProvider.GetAudioDevicesAsync(output, token)`は安定IDと表示名を返す任意契約。Coreから`microphoneDevice`/`speakerDevice`を渡し、WASAPIは明示機器の不在をエラーにする。`IRtpClockStatus.ClockStatus`はローカル未同期またはPTP software followerの状態を公開する。SDPはTransport開始・PTP lockの後に生成する。

RTP Transportは`IAudioTransportPlugin`も実装し、内部の48kHz・1〜8ch PCM16/24・5msをL16/L24・1msへ変換する。映像90kHzと音声48kHzは同じ`IMediaReferenceClock`へ対応付ける。音声RTP timestampは初期参照時刻以降、ブロックsequenceと実サンプル数で進め、取得時刻の揺れをパケット重複にしない。

Core設定キーは`rtpPayloadType`/`rtpParameterSets`、`rtpAudioPayloadType`/`rtpAudioEncoding`/`rtpAudioChannels`、`audioPort`/`audioDestination`、`receiveGroup`/`audioReceiveGroup`/`localInterface`、`rtpClockMode`/`ptpMasterAddress`/`ptpDomain`/`ptpExpectedIdentity`。音声portは明示値を優先し、既定はRTP映像+2、DNET映像+1。受信専用のframe budget=0はSDPに固定予算がない場合の有限自動受信。SDKの`RtpSessionDescription.Parse`とCoreの`RtpSettings.ImportSdp`が入力を検査する。

## GPU拡張契約

ID3D11VideoBufferはUseTexture(Action<D3D11Texture>)内でだけtextureとarray sliceを借用します。CPUメモリは利用不可、NativeHandleは0です。AVFrame cloneでpoolとdeviceを所有し、Disposeで一度だけ解放。callback全体をFFmpeg device lockで守り、同期・非同期いずれもcallback外へpointerを持ち出してはいけません。IGpuVideoOutput.AcceptsGpuTexturesでホストがdirect decoderと出力の組合せを開始前に検証します。ICodecProbeは実際の3フレームによる方式判定結果を返します。GpuDeviceLostExceptionではホストがdecoderを再生成しkeyframe待ちへ移行し、4回目の喪失で停止。詳細はdocs/GPU_RENDERING.md。

audioChannels/audioBitsが入出力へ渡る。audioOnlyは映像なし、audioChannelOrderはSDPのSMPTE2110.(...)、audioMonitorPairは0=全ch、1〜4=ローカル選択ペア、-1=メーターのみ。AudioPacketの既存コンストラクター/Deconstructは変更せずFormat init propertyを追加した。旧DNET wireは変更せずmono16以外を拒否する。
