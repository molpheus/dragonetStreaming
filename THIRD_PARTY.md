# 外部ライブラリと再配布

|依存|用途・固定版|確認したライセンス/条件|
|---|---|---|
|.NET 10|SDK・Runtime・Runtime|Microsoft/dotnetのMIT等。Runtime配布時はMicrosoftのライセンス・Third Party Noticesに従う|
|FFmpeg.AutoGen 7.1.1|libavcodec等のC# binding|**当該NuGet内のLICENSE.txtはLGPL v3**。docs/licensesに原文を保存|
|FFmpeg 7.1 shared|native avcodec 61 / avutil 59 / swscale 8|一般にLGPL 2.1-or-later。構成でGPLへ変化。配布buildのconfigure、license、対応ソースを確認|
|libx264 / libx265|ソフトウェアH.264/H.265|通常GPL等。FFmpegに含めるとGPL構成になる。商用ライセンス選択肢は配布元で確認|
|GPU driver / NVENC・QSV・AMF runtime|GPUエンコード・D3D11VA|各ベンダー・OSの配布条件。GPU動作は当該PCで検証|
|xUnit 2.9.3 / runner 3.1.1|テストのみ|Apache-2.0|
|Microsoft.NET.Test.Sdk 17.14.1|テストのみ|MIT等、関連TestPlatformパッケージのnoticeも確認|

AutoGenの現行upstreamはMITへ移行したと告知していますが、**今回固定した7.1.1はLGPL-3.0**です。NuGet nuspecのrepository commitは`d90d69ba6287e040ea09e68e0fc66c641ec77a34`。package内licenseを実際に読み、.NET 10からのビルドとnative 7.1.5での実行を確認しました。保守状況は最新リポジトリで継続確認し、将来のABI更新をプラグイン内で行います。

今回検証に使ったDebian FFmpeg 7.1.5は`--enable-gpl`、libx264/libx265を含む構成です。native DLL/SOは成果物に同梱しません。Windows配布ZIPに含むAutoGen bindingは動的リンクDLLとライセンス原文、対応pluginソースを提供します。利用者がbinding DLLを置換・再ビルドできる配置です。

FFmpegを配布する場合は、ビルドフラグ、版、元配布者、ライセンス原文、対応ソースへのアクセスと要求される変更/再リンク手段を配布物単位で確保してください。`--enable-nonfree`ビルドを無条件に再配布できるとは扱いません。コーデック特許・商用利用条件の評価はライセンスとは別に必要です。本リポジトリの独自コードについて利用者の意図なしにライセンスを設定していません。

資料: [FFmpeg legal](https://ffmpeg.org/legal.html)、[FFmpeg.AutoGen repository](https://github.com/Ruslan-B/FFmpeg.AutoGen)、[固定commit](https://github.com/Ruslan-B/FFmpeg.AutoGen/tree/d90d69ba6287e040ea09e68e0fc66c641ec77a34)。

## WinUI 3

Microsoft.WindowsAppSDK 1.8.260921001（WinUI依存1.8.260803003）、Microsoft.Windows.SDK.BuildTools 10.0.26100.6901を使用します。Windows App SDKのNuGetに付属するMicrosoftライセンスとNOTICEを確認し、self-contained配布には該当noticeを含めます。GitHubリポジトリのMIT表記だけをすべてのruntime binaryに適用しません。
