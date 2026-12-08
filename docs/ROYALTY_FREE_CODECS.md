# AV1・VP8・VP9の比較

## ビルドと起動

Windows x64、Visual Studio C++ Build Tools、CMake、.NET 10が必要です。最初の依存ビルドではネットワーク接続と数分程度の時間を要します。取得ソースとビルド済みバイナリは `work/`・`artifacts/` に保存し、コミットしません。

```powershell
./scripts/build-royaltyfree.ps1 -InstallDependencies
./scripts/build.ps1
./artifacts/Dragonet.WinUI/Dragonet.App.exe
```

GUIでコーデックを `Vp8`・`Vp9`・`Av1` から選び、「現在の設定でループバック」を押します。プラグインは `codec.royaltyfree`、通信は `transport.udp`、デコーダーはsoftwareに自動切替します。FFmpeg DLLフォルダーの設定は、このコーデックプラグインでは使いません。

FFmpeg不要の比較にはテスト映像入力を使用してください。Windowsカメラ入力もBGRAを取得する経路で利用できます。動画ファイル入力の読み出し自体には従来どおりFFmpegが必要です。

## 実装・対応範囲

| 項目 | AV1 | VP8 | VP9 |
| --- | --- | --- | --- |
| 実装 | libaom 3.15.3 | libvpx 1.16.0 | libvpx 1.16.0 |
| モード | realtime / CPU-used 10 | realtime / CPU-used 8 | realtime / CPU-used 8 |
| 入出力 | BGRA ↔ BT.601 limited-range I420（8bit、4:2:0、アルファ破棄） | 同左 | 同左 |
| レート制御 | CBR目標値、100msバッファ | 同左 | 同左 |
| 先読み | 0フレーム | 同左 | 同左 |
| キーフレーム間隔 | GOP指定、0なら約0.5秒 | 同左 | 同左 |
| スレッド | encode/decodeそれぞれ1〜64、0はCPU数から選択 | 同左 | 同左 |
| 通信 | DNET/UDP | 同左 | 同左 |

CPUプリセット（ultrafast等）・最大ビットレート・VBV指定・GPU処理は新プラグインの調整項目ではありません。GUIでは該当項目を無効にし、最大ビットレート/VBVを0にします。CLIで非ゼロの最大ビットレート/VBVやGPUデコーダーを指定するとエラーになります。目標ビットレートや100msバッファは、実際の通信帯域・遅延の厳密な上限を保証しません。

DNETの既存識別子（BGRA=0、H264=1、H265=2）を保持し、VP8=3、VP9=4、AV1=5を追加しました。旧受信アプリは新形式を受けられないため、送受信双方を更新してください。既存のH264/H265専用RTP・RTMP・SRTの送信経路には追加していません。

## CLIでの比較

```powershell
./scripts/compare-codecs.ps1 -Width 640 -Height 360 -Fps 30 -Bitrate 2000000 -Threads 1 -Duration 10
```

同じ条件で3形式を順番に送受信し、設定・受信フレーム数・圧縮フレームの平均サイズ・実測処理時間をJSONに保存します。保存先は既定で `artifacts/codec-comparison/<日時>/` です。H264/H265とも比べる場合は `-FFmpegDirectory <shared DLLフォルダー>` を追加してください。CPU専用の比較でありGPU性能の比較ではありません。

個別実行例:

```powershell
dotnet src/Dragonet.Headless/bin/Release/net10.0/Dragonet.Headless.dll loopback --codec Av1 --width 640 --height 360 --fps 30 --bitrate 2000000 --encoder-threads 1 --decoder-threads 1 --duration 10 --stats artifacts/av1.json
```

この比較は同一PCのテスト映像での処理・通信指標です。物理表示の遅延や画質の順位は測りません。実際に送る映像・解像度・FPSでプレビューと通信量も確認してください。異なるコーデックで同じ速度番号が同じ画質・演算量を意味するわけではありません。

2026-12-08の初回検証では、640×360・30fps・目標2Mbps・encode/decode各1スレッド・10秒のテスト映像で、3形式とも300フレームを送受信しました。平均encode/decode時間は、VP8が1.35/0.89ms、VP9が1.94/1.31ms、AV1が2.88/1.39msでした。これはこのPC・入力での測定値です。実際の圧縮量も異なるため、この値だけで画質・速度の一般的な順位は判断できません。[初回の検証記録](verification/royaltyfree/results.json)も参照してください。

同日にH264/H265も加えて取り直した最新のCPU比較と1080p・4K測定は[性能測定](../PERFORMANCE.md)にまとめています。各測定の原本を保持し、異なる試行の数値を混在させないようにしています。

## 検証とライセンス

`scripts/test-royaltyfree.ps1` は、3形式それぞれについて実際の圧縮→DNET分割・復元→復号を行い、画像の色誤差、フレーム情報、GOP、欠落後の復帰、再起動、不正入力を確認します。ネイティブライブラリ未配置を成功扱いにしません。

配布時に必要な原文・表示方法は[AV1・VP8・VP9 ライセンス表示](licenses/royaltyfree/README.md)を参照してください。プラグインのnative DLLには両ライブラリを静的リンクし、ライセンス・特許許諾・第三者通知をプラグイン配下に同梱します。
