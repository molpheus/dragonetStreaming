# Dragonet Streaming

.NET 10 / C# / Windows 11 WPF のLAN向け映像伝送アプリです。外部DLLのInput・Codec・Transport・OutputプラグインをAssemblyLoadContextで読み込みます。送受信を独立して制御し、同時送受信とループバックに対応します。

## 現在の実装範囲

|機能|状態|
|---|---|
|外部DLLロード・API互換性検査・設定JSON・ログ|実装・自動テスト済み|
|UDP IPv4 Unicast / 1200-byte datagram / 分割・復元・順序・期限・メモリ上限・ペーシング|実装・実ソケット検証済み|
|BGRAテスト映像 / 圧縮済みAnnex Bファイル|実装・H.264/H.265検証済み|
|FFmpeg libavcodecソフトウェアH.264/H.265|実装・画像比較テスト済み|
|NVENC / QSV / AMFエンコード|実装あり。実機未検証。明示選択し起動時に開けなければエラー|
|D3D11VAデコード|実装あり。Windows GPU実機未検証。表示にはCPU転送が必要|
|WPFアプリ・CPUプレビュー|Windows向けビルド済み。Windows起動・画面確認は未実施|
|Media Foundation Native Codec|MFStartup/MFShutdownと交換基盤のみ。エンコード・デコードは利用不可|
|D3D11直接描画 / GPUゼロコピー / カメラ・HDMI・OBSライブ入力|未実装|
|4K/60fps / glass-to-glass 100ms以下|設定・測定可能。達成未確認。CPU環境で60fps維持は未達|
|再送・FEC・RTT・時刻同期・GPU使用率|未実装|

## Windowsでビルド・起動

1. Windows 11 x64に **.NET 10 SDK** をインストールします。
2. **FFmpeg 7.1のx64 sharedビルド** を用意します。ffmpeg.exeだけのstaticビルドは使用できません。avcodec-61.dll / avutil-59.dll / swscale-8.dll とそれらの依存DLLが必要です。libx264/libx265を含むかは配布ビルドに依存します。DLLは本成果物に同梱していません。
3. PowerShellでリポジトリのルートから実行します。

```powershell
./scripts/build.ps1 -FFmpegDirectory C:\ffmpeg7\bin
dotnet ./src/Dragonet.App/bin/Release/net10.0-windows/Dragonet.App.dll
```

通常の`dotnet build`だけではプラグイン配置が完了しません。`build.ps1`はビルド・SDK/UDPテスト・プラグイン配置を行います。映像テストはFFmpegが必要なため別実行です。

GUIでInput=`Test pattern`、Codec=`FFmpeg`、Output=`WPF CPU preview`、H264 / libx264、640x360・30fps、宛先127.0.0.1、送受信ポート5000を選びます。受信開始後に送信開始すると同一アプリ内でプレビューできます。H265を選ぶ際はlibx265を選んでください。送受信は別々に停止できます。

FFmpegフォルダー欄を空にすると、プラグインの`native`フォルダーを使用します。別フォルダーも指定できます。設定とログは`%LOCALAPPDATA%\Dragonet`へ保存します。

**Windows配布用ZIP** は別途.NET 10 Desktop Runtime x64とFFmpeg shared DLLが必要です。`plugins/Dragonet.Codec.FFmpeg/native/`にDLLを配置して`Dragonet.App.exe`を起動します。このZIPはWindows向け発行済みですが、Windows実機起動は未検証です。

## ヘッドレス検証

```powershell
dotnet ./src/Dragonet.Headless/bin/Release/net10.0/Dragonet.Headless.dll loopback --duration 5 --native-path C:\ffmpeg7\bin --stats artifacts/h264.json
dotnet ./src/Dragonet.Headless/bin/Release/net10.0/Dragonet.Headless.dll loopback --duration 5 --codec H265 --encoder libx265 --native-path C:\ffmpeg7\bin
```

Linuxで共通部分を検証する場合は.NET 10 SDKとFFmpeg 7.1 sharedライブラリを用意し、`dotnet build Dragonet.sln -c Release`、`bash scripts/stage-linux.sh`を実行します。WPFはLinuxで起動できません。FFmpegは標準で`/usr/lib/x86_64-linux-gnu`を検索し、別配置は`--native-path`で指定します。

圧縮済み入力は`--source path/to/video.h264`で選択します。H265なら`--codec H265`も指定してください。解像度・FPSはファイルと一致させます。Bフレームなし、独立復旧用SPS/PPS/VPSをキーフレームに付けたAnnex Bアクセスユニットを使用してください。MP4/TS、ライブOBSソケット、音声は未対応です。ファイルEOFで送信は正常終了します。

## 2台のPCでの検証

受信PCでGUIの受信ポート5000を設定し受信開始。送信PCでは送信先に受信PCのLAN IPv4を指定します。受信PCのWindows FirewallではPrivateネットワークの該当UDPポートを許可する必要があります。両PCで同じプロトコル/APIバージョンのプラグインを使います。コーデック変更は送信を停止してから行ってください。新しいStream IDは旧ストリームが1秒間停止した後に受け入れます。

この実機試験は本環境では未実施です。受信側デコーダー設定は送信コーデックに合わせ、D3D11VAやGPUエンコーダーはソフトウェアで疎通した後に明示選択してください。

## ドキュメント

- [ARCHITECTURE.md](ARCHITECTURE.md): パイプライン、所有権、キュー、実装状況
- [PLUGIN_API.md](PLUGIN_API.md): 外部DLLの開発・ロード・停止仕様
- [UDP_PROTOCOL.md](UDP_PROTOCOL.md): 固定64バイトヘッダーと異常系
- [PERFORMANCE.md](PERFORMANCE.md): 測定結果と測定上の制約
- [DEVELOPMENT.md](DEVELOPMENT.md): ビルド・テスト・技術選定
- [THIRD_PARTY.md](THIRD_PARTY.md): 依存ライブラリのライセンス
- [VERIFICATION.md](VERIFICATION.md): 最終検証結果・残作業
