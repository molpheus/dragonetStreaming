# 音声の実装計画と進捗

2026-10-20の計画・検証記録です。機器形式や「このPC」「今回」は当時の検証環境を指します。現在の操作手順は[検証アプリの説明](VALIDATION_APPS.md)、検証の条件と制限は[検証記録](../VERIFICATION.md)を参照してください。ユーザー指定によりST 2110向け多チャンネル音声を優先し、映像ST 2110-22と音声PCMの計画を独立に管理しています。

## A1. PCM・機器・ファイル

- [x] SDKのAudioPacketに形式情報を追加。48kHz、1〜8ch、16/24bitのインターリーブPCMを扱う。既存コンストラクターとmono16の既定値を維持。
- [x] WASAPI入力/出力にチャンネル数と16/24bitを接続。機器一覧に現在のch数・サンプルレートを表示。
- [x] 要求ch数が実機の現在の形式を超える場合はエラー。2ch機器を8ch取得/再生できたとは扱わない。
- [x] FFmpegファイル入力を多チャンネル・24bitへ拡張。24bitはS32変換後の有効24bitを保持する。音声単独ではWAV/FLAC/AIFF/MP3等も読み込める。
- [x] 映像なしの8ch/24bit WAVを作る自動試験で、全チャンネルと下位ビットの完全一致を確認。

ファイルは指定した出力ch数へFFmpegで変換する。元のch数と同じ設定で保持を検証。元が16bitの音源をL24へ格納しても元音源の精度は増えない。

## A2. ST 2110-30を対象とする音声RTP

- [x] 48kHz・1ms・1〜8chのL16/L24送受信。RTP timestampはチャンネル数によらず48 sample framesずつ進める。
- [x] 受信時の自動mono化を廃止。8ch/24bitの1ms payloadは1152 byte、RTP込み1164 byte。
- [x] 映像を取得・圧縮せず、音声だけの送信・受信・ループバックを実装。
- [x] 音声だけのSDP読込/出力、動的PT、ptime/maxptime、SMPTE2110チャンネル順序を接続。
- [x] M/ST/DM/LtRt/51/71/SGRP/Uxx等のグループを検査し、宣言とch数が一致しない設定を拒否。
- [x] NIC・マルチキャスト・既存PTP参照時計へ接続。音声だけの受信も時計喪失を検出する。
- [x] 不正なpayloadで音声受信元が固定されない回帰試験を追加。

現在は1本の音声フロー・最大8ch。ST 2110-30:2017のLevel Aで使われる48kHz/1ms/1〜8chを対象とする。規格適合を宣言したものではない。2025改訂の全要件、実PTP精度、AES67タイミング等は別途評価する。

## A3. 再生・監視・操作

- [x] 再生バッファを16/24bit・1〜8chへ拡張。全chを同じ時間軸で補間し、欠落はその時間の無音として補完する。
- [x] ネットワークの全chを維持したまま、ローカル出力は全ch/指定ペア/メーターのみを明示選択できる。
- [x] GUIに音声のみ・ch数・ch順序・入力/出力選択・モニターペア・送信音量/ミュート・送受信ch別レベルを追加。
- [x] 音量/ミュートは送信中も変更可能。元の借用PCMを変更しない。
- [x] 保存/読込とCLIのaudio-only/audio-channels/channel-order/monitor-pair/audio-gain-db/audio-muteを接続。

モニターペアは指定chを選ぶ機能であり、自動ダウンミックスではない。例えば8ch受信からCH5-6だけを2ch機器へ出力できる。メーターのみでは再生機器を開かない。ネットワーク受信のch数は変えない。

## A4. 検証

- [x] 1/2/4/8ch×16/24bitのRTP往復、全chの並びと下位ビットを自動検査。
- [x] 再生・欠落補完、チャンネル順序、音量/ミュート/メーター、ペア選択を自動検査。
- [x] カメラ/映像コーデックを開かない8ch音声単独の実UDP試験。
- [x] 8ch合成音源でユニキャスト・マルチキャスト、別プロセスSDP受信を確認。
- [x] 自アプリ→FFmpeg、FFmpeg→自アプリの8ch L24音声単独受信を確認。
- [x] 3秒の8ch/24bit合成動画で映像90/90表示、8chすべての音声信号と音声欠落スロット0を確認。
- [x] ShadowCastの実2ch/24bit取得とRTP往復、8ch受信→CH1-2のWASAPI出力を確認。
- [x] GUIで送受信8chレベルを確認。実行中ミュートで全ch −∞、解除で全ch復帰、送信gain -12→-6dBで送受信全ch -38→-32dBFSを確認。停止・再開・保存も検証。
- [ ] 実8ch以上の音声機器で、各端子とチャンネル順序・クロストーク・実音を検証。
- [ ] 実PTP grandmaster・放送用音声機器・別PCで同期精度、時計差、長時間を評価。

このPCの現在の音声機器形式は2ch。8ch物理入出力とソフトウェア8ch検証は区別する。詳細はVERIFICATION.md、原本work/audio-multichannel/。

## 次の拡張

複数の音声RTPフローによる16ch以上、125µsパケット/高位Level、96kHz、NMOS、ST 2022-7、ST 2110-31/AES3、入力別ミックス/任意ルーティングは未実装。現在の8ch/1msの実装を64ch対応とは表示しない。

一次資料: [SMPTE ST 2110-30:2017](https://pub.smpte.org/doc/st2110-30/20170918-pub/st2110-30-2017.pdf)、[RFC 3190](https://www.rfc-editor.org/rfc/rfc3190.html)。

## 使い方

GUIの共有設定で「音声を送受信する」と「音声のみで送受信（RTP）」を有効にし、ch数・L16/L24・順序を設定する。「RTP移行でループバック」で音声だけの往復を開始できる。8ch送信には8chファイルまたは対応入力機器を使う。ShadowCastの現在の形式は2chなのでch数2で使う。

2chの再生機器で8chを受信する場合は「モニター CH1-2」等を明示選択する。「全チャンネル」のまま対応ch数を超えるとエラー。音を出さず全8chのメーターを見る場合は「メーターのみ」を選ぶ。送信音量とミュートは稼働中も変更可能で、停止・保存すると次回も保持する。

CLIの機器不要8ch確認（音は出ない）:

```powershell
dotnet src/Dragonet.Headless/bin/Release/net10.0/Dragonet.Headless.dll loopback --transport transport.rtp2110 --audio-only true --audio-channels 8 --audio-encoding L24 --channel-order "SMPTE2110.(SGRP,SGRP)" --audio-input audio.test.tone --audio-output checksum --duration 5 --sdp work/audio.sdp --stats work/audio.json
dotnet src/Dragonet.Headless/bin/Release/net10.0/Dragonet.Headless.dll receive --sdp-input work/audio.sdp --monitor-pair 1 --duration 10
```

`--source`にWAV等を指定して音声単独送信も可能。`--audio-send-port`/`--audio-receive-port`でport指定、`--audio-ip`/`--audio-receive-group`/`--interface`で宛先groupとNICを指定。チャンネル順序はpayload位置の宣言であり、自動のスピーカー配置変換や任意ルーティングは行わない。再生機器の端子順との照合は実機で必要。
