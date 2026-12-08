# Dragonet プラグインDLL利用ガイド

このパッケージは、映像・多チャンネル音声の取得、圧縮、RTP送受信、表示・再生の実装を、.NETプラグインDLLとして組み込むためのものです。単一のネイティブDLLではありません。C#ホストからSDK/Coreを参照し、必要なプラグインを読み込みます。AIに渡す場合は、まず `AI_README.md`、次に `bundle-manifest.json` と `plugin-usage.json` を読ませてください。

GitHubにはソースと資料を保存し、ビルド済みDLL・EXE・ZIPは公開しません。必要なパッケージはローカルでビルドします。SRT/RTMP(S)用の `transport.ffmpeg` もFFmpeg DLL内に含まれますが、RTPのCore Sessionとは別の `IMediaTransportPlugin` 契約です。詳細は `docs/MEDIA_TRANSPORT.md` を参照してください。

## 動作条件と配置

- Windows x64、.NET 10。開発サンプルのビルドには.NET 10 SDKが必要です。
- `lib/Dragonet.Sdk.dll` と `lib/Dragonet.Core.dll` をホストから参照します。
- `plugins/` はサブフォルダー、`.deps.json`、依存DLLを含めて配置します。
- H264/H265・メディアファイル入力は別途FFmpeg 8.1 shared DLLが必要です。このパッケージには含めません。`AppSettings.NativePath` に配置先の絶対パスを指定します。AutoGen bindingとそのライセンスは同梱しています。
- AV1/VP8/VP9は `codec.royaltyfree` と `transport.udp` で利用できます。専用native DLLと `licenses/` を含めて配置してください。テスト映像・Windowsカメラ入力ではFFmpeg不要です。[比較手順](ROYALTY_FREE_CODECS.md)と[表示条件](licenses/royaltyfree/README.md)を参照してください。
- WinUI出力はWinUI 3ホストと対応するWindows App SDKランタイムが必要です。コンソールサンプルはWinUI出力を読み込みません。元のDragonet GUIビルドには対応ランタイムを含みます。
- 独自コードはMITです。同梱するルートの `LICENSE` を再配布時にも保持してください。第三者ライブラリの利用・再配布条件は `docs/THIRD_PARTY.md` と `docs/licenses/` を参照してください。

```text
Dragonet.PluginBundle/
  AI_README.md                 AIが最初に読む説明
  bundle-manifest.json         同梱DLL・プラグインID・バージョン
  plugin-usage.json            設定範囲・依存・非対応条件
  checksums.sha256.json        同梱ファイルのSHA-256
  lib/                        ホストが参照するSDK/Core
  plugins/                    10個のプラグインアセンブリ
  contracts/                  SDK契約と設定・ローダーのC#ソース
  examples/                   AppSettings形式のJSON
  samples/Dragonet.PluginHost/ DLL参照だけの実行可能C#サンプル
  docs/                       詳細API・構成・音声/GPU資料
```

## 最短の動作確認

展開先でPowerShellを開いて実行します。これらはテスト信号をこのPC内に送るだけで、マイク・カメラ・スピーカーを開きません。

```powershell
$bundle = (Get-Location).Path
dotnet build ./samples/Dragonet.PluginHost -c Release
$hostDll = './samples/Dragonet.PluginHost/bin/Release/net10.0/Dragonet.PluginHost.dll'
dotnet $hostDll list $bundle
dotnet $hostDll audio $bundle 18500
dotnet $hostDll video $bundle 18510
```

`audio` はRTP L24/48kHz/8chを送受信し、8chすべてに非ゼロのPCMが届くことを検査します。`video` はFFmpeg不要のBGRA/DNET診断です。成功時は終了コード0、JSONの `passed: true` と受信数を返します。ポートが使用中なら末尾の番号を変更してください。音声は指定番号+2を使用します。`list` はWinUI出力以外の実ロード結果で、Capabilitiesも返します。ST 2110の適合検査や画面・音の物理測定ではありません。

## 自作ホストへの組み込み

1. サンプルのcsprojのようにSDK/Core DLLを参照します。NuGet公開やCOM登録は不要です。
2. `PluginCatalog([typeof(AppSettings).Assembly])` を生成し、選択したプラグインのフォルダーを `LoadAsync` します。`Errors` を検査し、IDで `Entries` を検索して `Create()` します。
3. `SenderSession` / `ReceiverSession` に実体を渡し、`AppSettings` で開始します。送信用と受信用は別インスタンスにします。
4. 停止後にSessionを `DisposeAsync`、最後にCatalogを破棄します。Sessionは再開始せず、新規作成します。

正確なコンストラクターと停止順序は `samples/Dragonet.PluginHost/Program.cs` を利用してください。既存ホストのGUIを組み込む必要はありません。独自の映像出力は `IOutputPlugin`、音声処理は `IAudioOutputPlugin` を実装して接続できます。音声単独でも現在のSessionコンストラクターには未使用の映像Input/Codec/Outputが必要です。サンプルでは軽量な診断プラグインとSinkで満たしています。

WinUI出力を使うホストはUIスレッドで生成・操作し、既存GUIと同様にWinUI/WinRTのアセンブリをCatalogのsharedAssembliesへ追加してください。元リポジトリの `src/Dragonet.App/MainWindow.xaml.cs` が実装例です。GPU直接出力は `decoder=d3d11va-direct` と `output.winui.d3d11` の組合せに限ります。

`examples/*.json` は `SettingsStore.LoadAsync` で読み込むAppSettingsです。CLIへそのまま渡すファイルではありません。機器ID、入力ファイル、NIC/IP、外部FFmpegパスは利用環境に合わせて設定します。表示名だけから機器IDを推測しないでください。

`audio8-test.json` の送信元は、サンプルと同じく `audio.test.tone` を `SenderSession` の第4引数へ渡してください。音声入力のプラグインIDはAppSettingsの項目ではなく、ホストがインスタンスを選んで渡します。`video-h264.json` は `NativePath` を設定したうえでWinUIホスト、または独自の映像Sinkとともに使用します。

## 対応範囲

圧縮映像はDNET/UDPでH.264/H.265・AV1・VP8・VP9、RTPでH.264/H.265に対応します。RTP音声は48kHz・1〜8ch・L16/L24・1msの1フローです。ローカルPCMは5ms単位です。8chを2ch機器へ自動で縮約せず、モニターペアを選びます。チャンネル順序はラベル指定で、任意の配線変更機能はありません。

ST 2110-22/-30への移行用実装です。PTPはソフトウェアfollowerを提供しますが、放送機器との厳密な相互接続、実グランドマスター精度、NIC送出タイミング、実8ch機器の入出力は未検証です。`codec.native` は将来実装用で、符号化・復号化には選択しないでください。

## 再作成

元リポジトリで `./scripts/package-plugins.ps1` を実行します。ビルドと既定テスト後、`artifacts/Dragonet.PluginBundle` とZIPを作成します。既存成果物は上書きしません。以前のフォルダーとZIPを別名へ移動してから再作成します。`-SkipBuild` は最新ビルドを用意済みの場合のみ指定してください。FFmpegのネイティブDLLをパッケージへコピーする機能は設けていません。
