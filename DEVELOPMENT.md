# 開発と検証

## 環境

Windows 11 x64、.NET 10 SDK、PowerShell。WinUI 3とMedia FoundationはWindows専用です。CLIでビルド可能でVisual Studioは必須ではありません。global.jsonは10.0.100を基準にlatestFeatureへroll forwardします。FFmpeg 8.1対応の検証環境はWindows x64、SDK 10.0.402、runtime 10.0.13、FFmpeg 8.1.2 sharedです。過去のLinux/7.1.5測定値はPERFORMANCE.mdを参照してください。

```powershell
dotnet build Dragonet.Core.sln -c Release
dotnet test tests/Dragonet.Tests/Dragonet.Tests.csproj -c Release
# FFmpegをネイティブDLLフォルダーに指定した映像テスト
$env:DRAGONET_FFMPEG_PATH="C:\ffmpeg8\bin"
dotnet test tests/Dragonet.MediaTests/Dragonet.MediaTests.csproj -c Release
./scripts/build.ps1 -FFmpegDirectory C:\ffmpeg8\bin
```

Windows実機がないLinuxでも共通部分のDragonet.Core.slnを検証できます。WinUI XAMLはWindows専用コンパイラーが必要です。通常のSDK/UDPテストはFFmpegのロード不要です。MediaTestsは依存不足なら失敗し、成功した扱いにはしません。

## 技術選定と確認資料

- SDKとCoreは.NET標準ライブラリのみ。System.Net.SocketsはUDPの取消対応APIを使用。WinUI 3はWindows App SDKのNuGetパッケージを使い、Windows XAMLコンパイラーとWindows runnerで検証。
- [AssemblyLoadContext公式説明](https://github.com/dotnet/docs/blob/main/docs/core/dependency-loading/understanding-assemblyloadcontext.md)を確認。契約SDKをdefault contextと共有し、プラグイン単位でcollectible contextを作成。
- [FFmpeg.AutoGen公式リポジトリ](https://github.com/Ruslan-B/FFmpeg.AutoGen)を確認。8.1.0の.NET Standard 2.0/2.1 bindingを.NET 10から利用しビルド・実行互換を確認。8.1のABIを固定し、構造体のunsafe呼び出しは当該プラグインに隔離。CLI subprocessの映像処理ではなくlibavcodec/libswscaleを直接呼び出す。
- [FFmpeg 8.1 avcodec.h](https://github.com/FFmpeg/FFmpeg/blob/n8.1/libavcodec/avcodec.h)と[APIchanges](https://github.com/FFmpeg/FFmpeg/blob/n8.1/doc/APIchanges)を確認。send/receive API、max_pixels、AVPacket/AVFrameの解放を使用。avcodec 62.28.100、avutil 60.26.100、swscale 9.5.100以上かつABI major一致を要求し、8.0や9.xの混入を拒否する。色変換フラグは8.1 bindingのSwsFlagsを使用する。
- [Microsoft MFStartup公式仕様](https://learn.microsoft.com/windows/win32/api/mfapi/nf-mfapi-mfstartup)とそのSDK資料を確認。MFStartup(0x00020070) / MFShutdownだけをP/Invoke実装。MFTを動作可能とは表示しない。
- GPUはハードウェア未検証。FFmpegのencoder発見とavcodec_open2の成功が必要。software fallbackで成功を装わない。QSV/AMF/NVENCの低遅延オプションが未処理で残れば起動失敗。

FFmpeg.AutoGen 8.1.0のNuGet内LICENSE.txtはMITです。原文をdocs/licenses/FFmpeg.AutoGen-8.1.0.LICENSE.txtへ保存し、配布時にコピーします。native FFmpegと各コーデックのライセンスは別途確認します。

## 自動テストと実機テストの分離

`Dragonet.Tests`: ヘッダー往復、分割/再構築、順序、欠落、重複、不正長/予約値、fuzz、予算、metadata衝突、再起動、外部DLL、互換性拒否、管理ALCアンロード、設定JSON、キュー所有権、実UDP停止/Plugin単独停止、圧縮入力バイパス、欠落後キーフレーム復旧。

`Dragonet.MediaTests`: H.264/H.265の実映像12フレームencode/decode、サンプルRGB平均絶対誤差12以下、Annex B parserの全12アクセスユニットとEOF、存在しないencoderの明示エラー。

ヘッドレスmatrixはチェックサムまでの統合試験です。Windowsの実画面・2台間・GPU・カメラ・Media Foundationは自動試験の成功に含みません。

## 障害注入

3つのターミナルで実行します。順に受信、プロキシ、送信を開始してください。

```powershell
dotnet src/Dragonet.Headless/bin/Release/net10.0/Dragonet.Headless.dll receive --port 5000 --duration 15 --native-path C:\ffmpeg8\bin
dotnet src/Dragonet.NetworkLab/bin/Release/net10.0/Dragonet.NetworkLab.dll --listen 5001 --port 5000 --duration 12 --loss 1 --duplicate 1 --jitter 10 --mbps 50
dotnet src/Dragonet.Headless/bin/Release/net10.0/Dragonet.Headless.dll send --port 5001 --duration 10 --native-path C:\ffmpeg8\bin
```

seed=42。最大8192 datagramのpriority queue。ロス、0..指定値msのランダム遅延、重複、仮想帯域スケジュール、overflow数を記録します。これは近似試験器で、物理NICやOSシェーパーと等価ではありません。

## Windows発行

```powershell
./scripts/build.ps1
./artifacts/Dragonet.WinUI/Dragonet.App.exe
```

.NETとWindows App SDKのself-contained runtimeを含むため、BGRA診断は追加インストール不要です。H.264/H.265にはFFmpeg shared DLLが別途必要です。Windows App SDKと.NETのlicense/noticeを配布に含めます。

## WinUI 3移行

GUIはWinUI 3へ移行しました。Windowsで`./scripts/build.ps1`を使ってself-contained配布フォルダーを発行します。全ソリューションのGUIビルドにはWindowsが必要です。LinuxではDragonet.Core.slnを使用します。

公式資料は[unpackaged deployment](https://learn.microsoft.com/windows/apps/windows-app-sdk/deploy-unpackaged-apps)と[self-contained deployment](https://learn.microsoft.com/windows/apps/package-and-deploy/self-contained-deploy/deploy-self-contained-apps)を確認。ライブラリ側はself-contained設定にせず、ホストだけWindowsAppSDKSelfContainedを有効にしています。WinUI/WinRTの型はホストとOutputプラグインのALCで共有し、UI型の二重ロードを避けています。
