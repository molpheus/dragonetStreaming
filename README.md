# Dragonet Streaming — WinUI 3 検証アプリ

C# / .NET 10 / WinUI 3で、送受信設定、映像プレビュー、FPS・bitrate・処理時間を操作して確認するWindowsアプリです。SDK/CoreとInput・Codec・Transport・Outputの外部DLLは分離しています。

## 最初に画面で確認する

1. GitHub Actionsの **Windows WinUI build and UI verification** を開き、成功した実行のArtifactsから **Dragonet-WinUI-Windows-x64** をダウンロードします。
2. ZIPをすべて展開し、`Dragonet.App.exe`を起動します。
3. **「テスト映像でループバック」** を押します。
4. 移動するテスト映像と送受信・表示FPSを確認します。
5. **「すべて停止」** を押します。再度ループバックを開始することもできます。

初期確認は320×180 / 15fpsの実BGRA画像を独自UDPで送受信します。**FFmpegのDLLや追加ランタイムのインストールは不要**です。アプリは.NETとWindows App SDKを含むself-contained / unpackaged形式で発行します。BGRA診断はH.264/H.265圧縮の確認とは分けています。Windows 11 x64を対象とします。

GUIには送信・受信を別々に開始／停止するボタンもあり、同時送受信に対応します。送信先IPとポートを変更すれば別PCとの確認に使えます。現在1ポート1ストリームです。

Windowsのビルドと画面操作試験はGitHub Actionsで実行します。結果とスクリーンショットは **WinUI-verification** artifactに保存します。失敗した実行を起動確認済みとして扱わないでください。詳細は[WINUI_TESTING.md](WINUI_TESTING.md)を参照してください。

## Windowsでビルドして起動

Windows 11 x64に.NET 10 SDKを用意して、PowerShellでリポジトリのルートから実行します。WinUI XAMLコンパイラーはWindows専用です。Windows SDK BuildToolsはNuGetで固定しています。必要なnative build toolのエラーがある場合はVisual Studio Build ToolsとWindows SDKを確認してください。

```powershell
./scripts/build.ps1
./artifacts/Dragonet.WinUI/Dragonet.App.exe
```

`build.ps1`は共通ビルドとテスト、WinUI self-contained発行、外部プラグイン配置まで行います。通常の`dotnet build`だけではプラグイン配置は完了しません。

## H.264/H.265の確認

FFmpeg 8.1 x64 **sharedビルド** を別途用意します。avcodec-62.dll / avutil-60.dll / swscale-9.dllとその依存DLLが必要です。ffmpeg.exeだけのstaticビルドは使用できません。

GUIの「FFmpegフォルダーを選択」でDLLフォルダーを指定し、コーデックでH264またはH265を選びます。Codec PluginはFFmpeg、encoderはlibx264またはlibx265、decoderはsoftwareで始めてください。受信開始→送信開始でテスト映像を圧縮して確認できます。GPUモードは明示選択し、起動できなければエラーにします。

受信設定の「デコード CPU スレッド数」で、FFmpegのデコード用ワーカースレッド数を指定できます。既定は1、0は自動、指定範囲は1〜64です。「設定を保存」で保持され、変更は受信を停止して再開すると適用されます。CLIでは`--decoder-threads 4`のように指定します。特定のCPUコアへの固定やCPU使用率の制限ではありません。低遅延を保つためフレーム内の並列化を使用し、実際の並列度は映像のスライス・タイル等とデコーダーに依存します。BGRA診断には影響せず、GPUデコードのGPU使用量を指定する設定ではありません。

送信設定の「エンコード CPU スレッド数」で、libx264 / libx265のCPUエンコード用スレッド数も指定できます。既定は1、0は自動、指定範囲は1〜64です。設定を保存でき、変更は送信を停止して再開すると適用されます。CLIでは`--encoder-threads 4`を指定します。GPUエンコーダーと再エンコードしない圧縮済み入力では使いません。低遅延を保つためフレーム内を並列化します。指定値はコーデックのワーカースレッド設定で、プロセス全体のスレッド数やCPU使用率の上限ではありません。

ビルド時にnative DLLを配置する場合:

```powershell
./scripts/build.ps1 -FFmpegDirectory C:\ffmpeg8\bin
```

圧縮済み入力は「圧縮済みファイルを選択」でAnnex Bの`.h264` / `.h265`を指定します。再エンコードを省略します。解像度/FPSを元映像と一致させ、Bフレームなし・キーフレームにSPS/PPS/VPSを付けた入力を使用してください。MP4/TS、OBSライブソケット、カメラ・HDMIは未対応です。

設定とログは`%LOCALAPPDATA%\Dragonet`へ保存します。WinUI設定は`winui-settings.json`です。以前のWPF設定は自動読込しません。

## 低遅延エンコードの調整

送信設定からCPUプリセット、最大ビットレート（bps）、VBVバッファ（bit）、キーフレーム最大間隔（フレーム）を指定できます。CPUプリセットはlibx264/libx265用で、既定は`ultrafast`です。`veryfast`等に変更すると圧縮効率を上げられますが、処理が遅くなるため送信FPSとencode_msを確認してください。GPUではCPUプリセットとCPUスレッド数を使用しません。

最大ビットレートとVBVは両方0で従来の動作、使用時は両方を指定します。最大ビットレートは目標ビットレート以上かつ800Mbps以下、VBVは1〜800,000,000bitです。例えば最大8Mbps・VBV 800,000bitは約100ms分のバッファ容量です。これはエンドツーエンドの遅延保証やUDP送出量の厳密な上限ではありません。小さいVBVは画質を下げる場合があります。GPUへの反映・対応はエンコーダーとドライバーに依存し、実機検証が必要です。

キーフレーム間隔は0で従来の約0.5秒、1〜600で最大フレーム間隔を指定します。短くすると欠落後に復旧しやすくなりますが、圧縮効率は下がります。全項目は保存でき、送信停止・再開時に反映します。圧縮済み入力では再エンコードしないため影響しません。Bフレーム・先読みは0を維持します。

CLIの指定例（4スレッド・CPUプリセットveryfast・目標6Mbps・最大8Mbps・VBV 800kbit・GOP 15フレーム）:

```powershell
dotnet src/Dragonet.Headless/bin/Release/net10.0/Dragonet.Headless.dll loopback --codec H264 --encoder libx264 --encoder-threads 4 --preset veryfast --bitrate 6000000 --maxrate 8000000 --bufsize 800000 --gop 15 --native-path C:\ffmpeg8\bin
```

## ヘッドレス・共通部分の確認

Linuxでも.NET 10 SDKで共通部分をビルドできます。

```bash
dotnet build Dragonet.Core.sln -c Release
dotnet test tests/Dragonet.Tests -c Release
bash scripts/stage-linux.sh
dotnet src/Dragonet.Headless/bin/Release/net10.0/Dragonet.Headless.dll loopback --codec Bgra --width 320 --height 180 --fps 15 --jitter 100 --duration 5
```

H.264/H.265ではFFmpeg 8.1 sharedライブラリを用意し、`--codec H264` / `--codec H265`を使います。別配置は`--native-path`で指定します。GUI本体はLinuxで起動・XAMLビルドできません。

## SRT・RTMPメディアトランスポート

`Dragonet.Codec.FFmpeg` の追加エントリー `transport.ffmpeg` は、SDKの `IMediaTransportPlugin` からSRT/MPEG-TS・RTMP(S)/FLVのH.264映像とAAC音声を送受信します。FFmpeg 8.1 shared DLLをプラグイン内で使用し、ffmpeg.exeは起動しません。設定・所有権・制限・検証は [MEDIA_TRANSPORT.md](MEDIA_TRANSPORT.md) を参照してください。既存の独自UDP用ITransportPluginとは別の、URLベースの映像音声APIです。Dragonet検証アプリのUDP操作画面は変更していません。

## 実装と制約

外部DLLロード・API検査、JSON設定、ログ、独自UDP（1200-byte上限）、有限メモリ再構築、期限・欠落・重複・順序検査、ペーシング、キーフレーム復旧、BGRA診断、FFmpeg H.264/H.265、WinUI CPUプレビューを実装しています。

Media Foundationは初期化と交換基盤まででNative Codecは利用不可。D3D11直接描画・GPUゼロコピー、カメラ/HDMI/OBSライブ入力、再送・FEC・RTT・GPU使用率は未実装です。GPUや2台の実PC間、4K/60fps維持とglass-to-glass 100ms以下は別途実機検証が必要です。

BGRAは1フレーム8MiB上限とLAN帯域の制約があり4K診断には使いません。圧縮の性能目標の検証にはH.264/H.265を使用します。期限超過やCPU不足で破棄が発生すると、圧縮映像は次のキーフレームまで表示を待ちます。

- [WINUI_TESTING.md](WINUI_TESTING.md): 画面での操作・合格条件・CIの確認
- [ARCHITECTURE.md](ARCHITECTURE.md) / [PLUGIN_API.md](PLUGIN_API.md): 所有権とプラグイン構造
- [UDP_PROTOCOL.md](UDP_PROTOCOL.md): 独自UDP仕様
- [PERFORMANCE.md](PERFORMANCE.md): CPU経路の測定原本と制約
- [DEVELOPMENT.md](DEVELOPMENT.md) / [THIRD_PARTY.md](THIRD_PARTY.md): 開発・依存・ライセンス
- [VERIFICATION.md](VERIFICATION.md): 検証記録と残作業
