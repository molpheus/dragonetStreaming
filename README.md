# Dragonet Streaming

Dragonet Streamingは、映像・音声の取得、圧縮、ネットワーク送受信、表示・再生を.NETアプリケーションへ組み込むためのライブラリとプラグイン群です。C# / .NET 10を使用し、SDK/CoreとInput・Codec・Transport・Outputの実装を分離しています。

主な対象はWindows x64です。ホストアプリケーションから必要なプラグインを選び、送受信パイプラインを構成できます。WinUIの検証用アプリとヘッドレスCLIも同梱しています。操作手順は[検証用アプリの利用ガイド](docs/VALIDATION_APPS.md)を参照してください。

## 提供する機能

| 領域 | 対応内容 |
| --- | --- |
| 映像入力 | Windowsカメラ・キャプチャ機器、動画ファイル、H.264/H.265 Annex B、テスト映像 |
| 映像コーデック | 非圧縮BGRA、H.264/H.265、AV1・VP8・VP9 |
| 音声 | Windows WASAPIによる収録・再生、PCM送受信、映像との同期、音量・ミュート・メーター |
| 通信 | 独自UDP（DNET）、H.264/H.265のRTP、SRT・RTMP(S) |
| 出力・連携 | WinUIのCPU/GPU表示、OBS向け受信アダプター、自作ホストへの組み込み |

コーデックと通信経路の対応は次のとおりです。

| 経路 | 映像・音声 | 主な依存・条件 |
| --- | --- | --- |
| DNET / UDP | BGRA、H.264/H.265、AV1・VP8・VP9。音声は48kHz・16bit・モノラルPCM | BGRAはFFmpeg不要。H.264/H.265はFFmpeg、AV1・VP8・VP9はlibaom/libvpxを使用 |
| RTP / UDP | H.264/H.265、48kHz・1〜8chのL16/L24音声、音声単独送受信 | SDP、マルチキャスト、NIC指定、PTP follower。ST 2110への適合は未認証 |
| SRT / RTMP(S) | H.264映像とAAC音声 | FFmpegを使用。`IMediaTransportPlugin`による別経路 |

AV1・VP8・VP9の符号化・復号はFFmpegを経由せず、libaom/libvpxを直接利用します。現状はCPU処理・DNET/UDP経路に対応しています。詳細は[コーデックの比較と対応範囲](docs/ROYALTY_FREE_CODECS.md)を参照してください。

## アプリケーションへの組み込み

`Dragonet.Sdk`はプラグイン契約・フレーム・バッファ・統計を、`Dragonet.Core`はプラグインの読み込み・設定・送受信セッションを提供します。SDK/CoreはWinUIやFFmpegの実装に依存しません。

自作ホストはSDK/Coreを参照し、`PluginCatalog`で必要なDLLを読み込み、`SenderSession` / `ReceiverSession`を構成します。SRT・RTMP(S)は`IMediaTransportPlugin`を使います。WinUI検証用アプリのGUIを組み込む必要はありません。

- [プラグインDLL利用ガイド](docs/PLUGIN_BUNDLE_GUIDE.md)：ビルドしたDLLの配置、実行サンプル、ホストへの接続方法
- [プラグインAPI](PLUGIN_API.md)：契約、メモリ所有権、開始・停止・解放の規則
- [組み込みサンプル](samples/Dragonet.PluginHost/Program.cs)：SDK/Coreと外部DLLだけで動くホストの実装
- [AI向け利用契約](docs/AI_PLUGIN_USAGE.md)：機械可読資料とサンプルの読み方

## ソースからビルドする

ソースコード・資料・ビルド手順を公開し、利用者がビルドして使う運用です。ビルド済みDLL・EXE・ZIPは公開配布していません。生成物はローカルの`artifacts/`に作成します。

Windows一式のビルドには、Windows 11 x64、.NET 10 SDK、PowerShell、Visual Studio C++ x64ツール、Windows SDK、CMake 3.28以降が必要です。リポジトリのルートで実行します。

```powershell
# 初回のみ：AV1・VP8・VP9用の依存ライブラリを取得・ビルド
./scripts/build-royaltyfree.ps1 -InstallDependencies

# SDK/Core・プラグイン・資料・組み込みサンプルをローカルに作成
./scripts/package-plugins.ps1
```

生成先は`artifacts/Dragonet.PluginBundle/`と同名のZIPです。現在の標準ビルドではWinUI検証用ホストもビルド・配置します。既存のバンドルは上書きしません。環境構築、個別ビルド、テストは[開発と検証](DEVELOPMENT.md)を参照してください。

H.264/H.265や動画ファイル入力には、別途FFmpeg 8.1 x64 sharedライブラリが必要です。FFmpeg本体はリポジトリ・プラグインバンドルに含めていません。OBSアダプターにはOBS開発SDKも必要です。[FFmpegの利用条件](docs/licenses/ffmpeg/README.md)、[OBSのビルド手順](docs/OBS_INPUT.md)を確認してください。

## 利用範囲と制約

信頼できるローカルネットワーク内での利用を想定しています。DNET/UDP・現在のRTP経路には送信者認証・暗号化がなく、インターネットへの直接公開には対応していません。改善は[Issue #3](https://github.com/molpheus/dragonetStreaming/issues/3)で管理します。

ST 2110の規格適合、物理的な映像・音声同期、機器間の遅延や4K/60fps維持は、対応機能の存在だけでは保証しません。検証済みの構成と未確認範囲は[検証記録](VERIFICATION.md)を参照してください。`codec.native`は将来実装用で、符号化・復号には利用できません。

ビルドと試験はローカルで実行します。現在、GitHub Actionsによる自動ビルド・自動テストは設定していません。

## 詳細資料

| 目的 | 資料 |
| --- | --- |
| GUI・CLIで動作を確認する | [検証用アプリ](docs/VALIDATION_APPS.md)、[画面操作試験](WINUI_TESTING.md) |
| OBSへ映像・音声を取り込む | [OBS取り込み手順](docs/OBS_INPUT.md)、[受信設定JSON](docs/OBS_SETTINGS_JSON.md) |
| 通信経路を理解する | [DNET仕様](UDP_PROTOCOL.md)、[RTP・ST 2110移行](docs/ST2110_MIGRATION.md)、[SRT・RTMP(S)](MEDIA_TRANSPORT.md) |
| GPU・音声の構成を確認する | [GPU描画](docs/GPU_RENDERING.md)、[音声の実装・操作](docs/AUDIO_IMPLEMENTATION_PLAN.md) |
| 実装・性能・検証を確認する | [システム構造](ARCHITECTURE.md)、[性能測定](PERFORMANCE.md)、[検証記録](VERIFICATION.md) |

## ライセンス

独自コードは[MIT License](LICENSE)（Copyright (c) 2026 molpheus）で提供します。第三者ライブラリにはそれぞれの条件が適用されます。OBS/libobsやGPL構成のFFmpegとの結合物の再配布は、MITだけでは完結しません。[外部ライブラリと再配布](THIRD_PARTY.md)、[OBSライセンス説明](docs/licenses/obs/README.md)を参照してください。
