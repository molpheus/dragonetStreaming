# 開発と検証

## 環境

Windows 11 x64、.NET 10 SDK、PowerShell。WinUI 3とMedia FoundationはWindows専用です。CLIでビルド可能でVisual Studioは必須ではありません。global.jsonは10.0.100を基準にlatestFeatureへroll forwardします。今回の実行環境はLinux、SDK 10.0.402、runtime 10.0.13、FFmpeg 7.1.5でした。

```powershell
dotnet build Dragonet.Core.sln -c Release
dotnet test tests/Dragonet.Tests/Dragonet.Tests.csproj -c Release
# FFmpegをネイティブDLLフォルダーに指定した映像テスト
$env:DRAGONET_FFMPEG_PATH="C:\ffmpeg7\bin"
dotnet test tests/Dragonet.MediaTests/Dragonet.MediaTests.csproj -c Release
./scripts/build.ps1 -FFmpegDirectory C:\ffmpeg7\bin
```

Windows実機がないLinuxでも共通部分のDragonet.Core.slnを検証できます。WinUI XAMLはWindows専用コンパイラーが必要です。通常のSDK/UDPテストはFFmpegのロード不要です。MediaTestsは依存不足なら失敗し、成功した扱いにはしません。

## 技術選定と確認資料

- SDKとCoreは.NET標準ライブラリのみ。System.Net.SocketsはUDPの取消対応APIを使用。WinUI 3は.NETのWindows Desktop参照パックでコンパイル確認。
- [AssemblyLoadContext公式説明](https://github.com/dotnet/docs/blob/main/docs/core/dependency-loading/understanding-assemblyloadcontext.md)を確認。契約SDKをdefault contextと共有し、プラグイン単位でcollectible contextを作成。
- [FFmpeg.AutoGen公式リポジトリ](https://github.com/Ruslan-B/FFmpeg.AutoGen)を確認。7.1.1の.NET Standard 2.0/2.1 bindingを.NET 10から利用しビルド・実行互換を確認。7.1のABIを固定し、構造体のunsafe呼び出しは当該プラグインに隔離。CLI subprocessの映像処理ではなくlibavcodec/libswscaleを直接呼び出す。
- [FFmpeg 7.1.5 avcodec.h](https://github.com/FFmpeg/FFmpeg/blob/n7.1.5/libavcodec/avcodec.h)と[APIchanges](https://github.com/FFmpeg/FFmpeg/blob/n7.1.5/doc/APIchanges)を確認。send/receive API、max_pixels、AVPacket/AVFrameの解放を使用。FFmpeg側のminor updateはABI majorが一致することを確認する。
- [Microsoft MFStartup公式仕様](https://learn.microsoft.com/windows/win32/api/mfapi/nf-mfapi-mfstartup)とそのSDK資料を確認。MFStartup(0x00020070) / MFShutdownだけをP/Invoke実装。MFTを動作可能とは表示しない。
- GPUはハードウェア未検証。FFmpegのencoder発見とavcodec_open2の成功が必要。software fallbackで成功を装わない。QSV/AMF/NVENCの低遅延オプションが未処理で残れば起動失敗。

FFmpeg.AutoGenは現行upstreamでライセンスと管理モデル移行を告知しています。7.1.1は旧バージョンを固定しており、そのLICENSE.txtはLGPL-3.0です。最新READMEのMIT表記をこの固定パッケージに適用しません。バインディング更新はFFmpeg ABIとlicenseの再確認を伴います。

## 自動テストと実機テストの分離

`Dragonet.Tests`: ヘッダー往復、分割/再構築、順序、欠落、重複、不正長/予約値、fuzz、予算、metadata衝突、再起動、外部DLL、互換性拒否、管理ALCアンロード、設定JSON、キュー所有権、実UDP停止/Plugin単独停止、圧縮入力バイパス、欠落後キーフレーム復旧。

`Dragonet.MediaTests`: H.264/H.265の実映像12フレームencode/decode、サンプルRGB平均絶対誤差12以下、Annex B parserの全12アクセスユニットとEOF、存在しないencoderの明示エラー。

ヘッドレスmatrixはチェックサムまでの統合試験です。Windowsの実画面・2台間・GPU・カメラ・Media Foundationは自動試験の成功に含みません。

## 障害注入

3つのターミナルで実行します。順に受信、プロキシ、送信を開始してください。

```powershell
dotnet src/Dragonet.Headless/bin/Release/net10.0/Dragonet.Headless.dll receive --port 5000 --duration 15 --native-path C:\ffmpeg7\bin
dotnet src/Dragonet.NetworkLab/bin/Release/net10.0/Dragonet.NetworkLab.dll --listen 5001 --port 5000 --duration 12 --loss 1 --duplicate 1 --jitter 10 --mbps 50
dotnet src/Dragonet.Headless/bin/Release/net10.0/Dragonet.Headless.dll send --port 5001 --duration 10 --native-path C:\ffmpeg7\bin
```

seed=42。最大8192 datagramのpriority queue。ロス、0..指定値msのランダム遅延、重複、仮想帯域スケジュール、overflow数を記録します。これは近似試験器で、物理NICやOSシェーパーと等価ではありません。

## Windows発行

```powershell
dotnet publish src/Dragonet.App -c Release -r win-x64 --self-contained false -o artifacts/windows
# build.ps1で配置したpluginsをartifacts/windows/pluginsへコピー
```

発行後は.NET 10 Desktop Runtime x64、FFmpeg shared DLLが必要です。native DLLは勝手に再配布せず、THIRD_PARTY.mdに沿って配布物ごとの条件を確認してください。

## WinUI 3移行

GUIはWinUI 3へ移行しました。Windowsで`./scripts/build.ps1`を使ってself-contained配布フォルダーを発行します。全ソリューションのGUIビルドにはWindowsが必要です。LinuxではDragonet.Core.slnを使用します。

公式資料は[unpackaged deployment](https://learn.microsoft.com/windows/apps/windows-app-sdk/deploy-unpackaged-apps)と[self-contained deployment](https://learn.microsoft.com/windows/apps/package-and-deploy/self-contained-deploy/deploy-self-contained-apps)を確認。ライブラリ側はself-contained設定にせず、ホストだけWindowsAppSDKSelfContainedを有効にしています。WinUI/WinRTの型はホストとOutputプラグインのALCで共有し、UI型の二重ロードを避けています。
