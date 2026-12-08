# 開発と検証

ライブラリの組み込みは[プラグインDLL利用ガイド](docs/PLUGIN_BUNDLE_GUIDE.md)、WinUI・ヘッドレスCLIの操作は[検証用アプリの利用ガイド](docs/VALIDATION_APPS.md)を参照してください。この文書では開発環境とビルド・テスト手順を扱います。

## 環境

Windows 11 x64、.NET 10 SDK、PowerShell。WinUI 3とMedia FoundationはWindows専用です。Windowsアプリ一式のビルドにはVisual Studio C++ x64ツール・Windows SDK・CMake 3.28以降が必要です。Visual StudioのGUIを起動せずCLIからビルドできます。global.jsonは10.0.100を基準にlatestFeatureへroll forwardします。2026-12-08の性能再測定環境はWindows x64、SDK 10.0.404、runtime 10.0.15、FFmpeg 8.1.2 sharedです。最新の測定条件は[性能測定](PERFORMANCE.md)、過去のLinux/7.1.5測定値は[旧測定資料](docs/measurements/archive/2026-10-14-linux.md)を参照してください。

```powershell
# 初回のみ。固定版のlibaom/libvpxを取得・ビルドします。
./scripts/build-royaltyfree.ps1 -InstallDependencies
dotnet build Dragonet.Core.sln -c Release
dotnet test tests/Dragonet.Tests/Dragonet.Tests.csproj -c Release
# FFmpegをネイティブDLLフォルダーに指定した映像テスト
$env:DRAGONET_FFMPEG_PATH="C:\ffmpeg8\bin"
dotnet test tests/Dragonet.MediaTests/Dragonet.MediaTests.csproj -c Release
./scripts/test-media.ps1 -FFmpegDirectory C:\ffmpeg8\bin
./scripts/build.ps1 -FFmpegDirectory C:\ffmpeg8\bin
dotnet test tests/Dragonet.CaptureTests/Dragonet.CaptureTests.csproj -c Release
```

Windows実機がないLinuxでも共通部分のDragonet.Core.slnをビルドし、通常のSDK/UDPテストを検証できます。WinUI XAMLはWindows専用コンパイラーが必要です。通常のSDK/UDPテストはFFmpegのロード不要です。MediaTestsはFFmpeg、RoyaltyFreeTestsは専用nativeライブラリの準備が必要で、依存不足なら失敗し、成功した扱いにはしません。AV1/VP8/VP9の提供ビルド手順は[Windows x64向け](docs/ROYALTY_FREE_CODECS.md)です。

`Dragonet.Input.Windows`と`Dragonet.CaptureTests`はWindows専用のため、`Dragonet.sln`にのみ含めています。`build.ps1`はWindows入力プラグインとデバイス不要のキャプチャテストをビルド・実行し、WinUI/Headlessの両方へWinRT依存DLLとともに配置します。`-SkipTests`ではテストを省略します。CaptureTestsは偽バックエンドによるライフサイクル・所有権・切断・タイムアウト・再開の検証であり、実カメラの検証とは区別します。

Windows入力の実装資料: [MediaFrameReader](https://learn.microsoft.com/en-us/windows/apps/develop/camera/process-media-frames-with-mediaframereader)、[SystemRelativeTimeのQPC単位](https://learn.microsoft.com/en-us/uwp/api/windows.media.capture.frames.mediaframereference.systemrelativetime)、[SoftwareBitmap.CopyToBuffer](https://learn.microsoft.com/en-us/uwp/api/windows.graphics.imaging.softwarebitmap.copytobuffer)。

Windowsの`test-media.ps1`は必要なshared DLLの存在を確認し、単一ビルドワーカー・共有コンパイラーなしでビルドしてからテストを実行します。60秒間テストの進行がない場合は打ち切り、結果を`artifacts/media-tests/media.trx`へ保存します。`build.ps1 -FFmpegDirectory ...`でも、`-SkipTests`がなければメディアテストを実行します。制限環境ではテストホストの起動・通信が停止する場合があるため、ビルド成功とテスト成功を分けて確認してください。テストが進まない場合は通常の実行環境で再確認します。

## 検証の実行場所とCI

現在の検証はローカルで実行します。`scripts/build.ps1` は既定でAV1/VP8/VP9・共通・キャプチャのテストを実行し、`-FFmpegDirectory` 指定時はメディアテストも実行します。`-SkipTests` はテストを省略します。実画面の自動操作はビルド後に別途 `scripts/ui-smoke.ps1` をWindows PowerShellから実行してください。

GitHub Actionsには、自動ビルド・自動テストのworkflowはありません。現在置いている `delete-artifacts.yml` は手動の成果物削除用です。ビルド済みDLL・EXE・ZIPをGitHubへ公開する運用ではありません。以前のActions実行履歴・成果物は公開準備で削除済みです。

日付付きの検証記録は、その時点のコードと環境での結果です。現在の全コミットに対するCI合格表示として扱わないでください。画面操作と結果の確認方法は[WINUI_TESTING.md](WINUI_TESTING.md)を参照してください。

## 技術選定と確認資料

- SDKとCoreは.NET標準ライブラリのみ。System.Net.SocketsはUDPの取消対応APIを使用。WinUI 3はWindows App SDKのNuGetパッケージを使い、Windows XAMLコンパイラーとローカルWindows環境で検証。
- [AssemblyLoadContext公式説明](https://github.com/dotnet/docs/blob/main/docs/core/dependency-loading/understanding-assemblyloadcontext.md)を確認。契約SDKをdefault contextと共有し、プラグイン単位でcollectible contextを作成。
- [FFmpeg.AutoGen公式リポジトリ](https://github.com/Ruslan-B/FFmpeg.AutoGen)を確認。8.1.0の.NET Standard 2.0/2.1 bindingを.NET 10から利用しビルド・実行互換を確認。8.1のABIを固定し、構造体のunsafe呼び出しは当該プラグインに隔離。CLI subprocessの映像処理ではなくlibavcodec/libswscaleを直接呼び出す。
- [FFmpeg 8.1 avcodec.h](https://github.com/FFmpeg/FFmpeg/blob/n8.1/libavcodec/avcodec.h)と[APIchanges](https://github.com/FFmpeg/FFmpeg/blob/n8.1/doc/APIchanges)を確認。send/receive API、max_pixels、AVPacket/AVFrameの解放を使用。avcodec 62.28.100、avutil 60.26.100、swscale 9.5.100以上かつABI major一致を要求し、8.0や9.xの混入を拒否する。色変換フラグは8.1 bindingのSwsFlagsを使用する。
- [Microsoft MFStartup公式仕様](https://learn.microsoft.com/windows/win32/api/mfapi/nf-mfapi-mfstartup)とそのSDK資料を確認。MFStartup(0x00020070) / MFShutdownだけをP/Invoke実装。MFTを動作可能とは表示しない。
- GPUは方式・構成別に検証結果を記録する。FFmpegのencoder発見とavcodec_open2の成功が必要。software fallbackで成功を装わない。QSV/AMF/NVENCの低遅延オプションが未処理で残れば起動失敗。

FFmpeg.AutoGen 8.1.0のNuGet内LICENSE.txtはMITです。原文をdocs/licenses/FFmpeg.AutoGen-8.1.0.LICENSE.txtへ保存し、配布時にコピーします。native FFmpegと各コーデックのライセンスは別途確認します。

## 自動テストと実機テストの分離

GUI試験は`DRAGONET_DATA_DIRECTORY`を結果フォルダー配下のprofileへ設定し、保存・再起動を検証します。未指定時の通常保存先は従来どおり`%LOCALAPPDATA%\Dragonet`です。試験終了時に環境変数を復元します。`scripts/ui-smoke.ps1`は通常設定を使わず、設定保存後に再起動して値を検査します。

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

## RTP拡張の開発・検証

`docs/ST2110_MIGRATION.md`にPTP follower、SDP import、L16/L24、NIC/group設定の範囲とCLI例を記載。`RtpExtensionTests`はSDP動的PT/音声/マルチキャスト、PCM符号/ダウンミックス、順序変更/欠落、共通参照時計、Wバッファ、PTP往復計算とモックleaderによる実UDP lock/Sync喪失を検証する。PTPテストは標準319/320を使わず専用高位ポートを使う。ソフトウェアの送信観測値を実NIC出口の規格適合と解釈しない。試験結果原本は`work/rtp-phase2/`（機器ID等を含むため非追跡）、公開集計は`docs/verification/rtp-phase2/results.json`。

第3/4段階: build.ps1はVS C++ x64 Build Tools/Windows SDKも必要です。GPU寿命テストはDRAGONET_GPU_TESTS=1で明示有効化し、対応Windows GPUで実行。scripts/test-gpu.ps1で方式判定とCPU/GPU比較を再現できます。明示有効化せずに省略されたGPUテストは実GPU成功に含めません。現在はビルド・テストを自動実行するCIはありません。契約・復旧・測定制限はdocs/GPU_RENDERING.md。

音声試験はdocs/AUDIO_IMPLEMENTATION_PLAN.mdを参照。MultichannelAudioTestsは1〜8ch PCM16/24と音声だけの実UDP、MultichannelFileTestsは音声のみの8ch WAV全バイト一致とstereo24の下位ビット保持を検査する。WASAPIの8ch物理確認は実機が必要で、2ch機器のmonitor pair検証とは別に扱う。
