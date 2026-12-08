# 外部ライブラリと再配布

本プロジェクトの独自コードは[MIT License](LICENSE)（Copyright (c) 2026 molpheus）で提供します。第三者のソース・バイナリ・ライセンス文書に、このMITを上書きして適用するものではありません。MITの著作権表示・許諾文を再配布物にも保持してください。

OBS/libobsやGPL構成のFFmpegを組み合わせた配布では、その結合物に適用されるGPL等の条件にも従う必要があります。独自コードがMITであることは、結合物全体をMITのみで配布できることを意味しません。

FFmpegの利用を検討する場合は、[FFmpegライセンス資料・目次](docs/licenses/ffmpeg/README.md)を参照してください。利用・配布の説明とLGPL/GPLの原文を配置しています。FFmpeg本体のバイナリはGit管理対象に含めていません。

|依存|用途・固定版|確認したライセンス/条件|
|---|---|---|
|.NET 10|SDK・Runtime|Microsoft/dotnetのMIT等。Runtime配布時はMicrosoftのライセンス・Third Party Noticesに従う|
|OBS libobs 32.2.2|OBS用ソースAPI・Windows x64でビルド/結合試験|公式ヘッダーはGPL-2.0-or-later表記。公開は独自ソースのみで、利用者がSDKを用意してビルド。libobsとの結合物の再配布はGPL条件に従う。[説明・原文](docs/licenses/obs/README.md)|
|FFmpeg.AutoGen 8.1.0|libavcodec等のC# binding|**当該NuGet内のLICENSE.txtはMIT**。docs/licensesに原文を保存|
|libaom 3.15.3|FFmpegを使わないAV1 encode/decode|BSD系・MIT・ISCの通知とAOM特許許諾を同梱。[表示方法・原文](docs/licenses/royaltyfree/README.md)|
|libvpx 1.16.0|FFmpegを使わないVP8/VP9 encode/decode|BSD-3-Clause・ISCの通知とGoogle特許許諾を同梱。[表示方法・原文](docs/licenses/royaltyfree/README.md)|
|NAudio.Wasapi / NAudio.Core 3.1.0|Windowsのマイク収録・音声再生|MIT。固定版のLICENSEをdocs/licensesと音声pluginに同梱|
|System.Numerics.Tensors 9.0.0|NAudio.Coreの推移的依存|NuGet同梱のMIT LICENSEとThird Party Noticesをdocs/licensesと音声pluginに同梱|
|FFmpeg 8.1 shared|native avcodec 62 / avutil 60 / swscale 9|一般にLGPL 2.1-or-later。構成でGPLへ変化。配布buildのconfigure、license、対応ソースを確認|
|libx264 / libx265|ソフトウェアH.264/H.265|通常GPL等。FFmpegに含めるとGPL構成になる。商用ライセンス選択肢は配布元で確認|
|GPU driver / NVENC・QSV・AMF runtime|GPUエンコード・D3D11VA|各ベンダー・OSの配布条件。GPU動作は当該PCで検証|
|xUnit 2.9.3 / runner 3.1.1|テストのみ|Apache-2.0|
|Microsoft.NET.Test.Sdk 17.14.1|テストのみ|MIT等、関連TestPlatformパッケージのnoticeも確認|

**今回固定したFFmpeg.AutoGen 8.1.0はMIT**です。NuGet nuspecのrepository commitは`444925cd53d3611fd4c8c295873fb631be56ab21`。package内licenseを実際に読み、.NET 10からのビルドとnative 8.1.2での実行を確認しました。保守状況は最新リポジトリで継続確認し、将来のABI更新をプラグイン内で行います。

今回検証に使ったGyan Windows FFmpeg 8.1.2 sharedは`--enable-gpl`、libx264/libx265を含む構成です。既定ではnative DLL/SOを成果物に同梱しません。build.ps1の-FFmpegDirectory指定時はそのフォルダーのDLLをコピーするため、配布者がnativeビルドのlicenseと対応ソース等を別途用意します。Windows配布ZIPに含むAutoGen bindingは動的リンクDLLとライセンス原文、対応pluginソースを提供します。利用者がbinding DLLを置換・再ビルドできる配置です。

FFmpegを配布する場合は、ビルドフラグ、版、元配布者、ライセンス原文、対応ソースへのアクセスと要求される変更/再リンク手段を配布物単位で確保してください。`--enable-nonfree`ビルドを無条件に再配布できるとは扱いません。コーデック特許・商用利用条件の評価はライセンスとは別に必要です。

資料: [FFmpeg legal](https://ffmpeg.org/legal.html)、[FFmpeg.AutoGen repository](https://github.com/Ruslan-B/FFmpeg.AutoGen)、[固定commit](https://github.com/Ruslan-B/FFmpeg.AutoGen/tree/444925cd53d3611fd4c8c295873fb631be56ab21)。

## WinUI 3

Microsoft.WindowsAppSDK 1.8.260921001（WinUI依存1.8.260803003）、Microsoft.Windows.SDK.BuildTools 10.0.26100.6901を使用します。Windows App SDKのNuGetに付属するMicrosoftライセンスとNOTICEを確認し、self-contained配布には該当noticeを含めます。GitHubリポジトリのMIT表記だけをすべてのruntime binaryに適用しません。
