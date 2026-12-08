# OBS受信設定JSON 生成仕様

仕様更新日: 2026-12-08。対象: `Dragonet.ObsBridge` / OBSソース `Dragonet 映像・音声受信`。

この仕様は、OBSソースの「受信設定JSON」に指定するファイルを、アプリ・スクリプト・AIなどが生成するためのものです。設定の読込型は`ObsBridgeSettings`（`AppSettings`を継承）です。OBS本体のシーンJSONや、Dragonet送信側の設定とは別のファイルです。

## 1. ファイル形式と生成規則

- UTF-8の`.json`ファイル。ルートはオブジェクト1個とし、配列にしない。
- キー名・列挙値は本書の表記と完全一致させる。例: `AudioEnabled`、`H264`。`audioEnabled`や`H.264`は使用しない。
- 整数・真偽値を文字列にしない。例: `5000`、`true`。`"5000"`、`"true"`は不可。
- コメント、末尾カンマ、重複キー、`null`を生成しない。
- 省略項目には実装の既定値が入る。ただし受信方式、映像形式、音声の有無は明示する。
- 未知のキーは現行実装では無視される。誤字でもエラーにならず既定値が使われるため、生成側でキー名を検査する。
- 本書の仕様日や独自の`Version`、`SchemaVersion`を受信設定に追加しない。現行実装には設定ファイルのバージョン切替機能はない。
- ローカルパスは絶対パスにする。JSONでは`"C:\\ffmpeg8\\bin"`、または`"C:/ffmpeg8/bin"`と記述する。
- ファイルは書込可能なフォルダーに保存する。隣に`<設定ファイル名>.bridge.log`が作られる。

実行ファイルのパスはこのJSONに含めない。OBSソースの別欄で`Dragonet.ObsBridge.exe`を指定する。

## 2. 受信方式を決める

| 用途 | `ReceiveTransportId` | `Codec` | `ReceiveCodecId` | 接続先の指定 |
|---|---|---|---|---|
| Dragonet独自UDP / BGRA | `transport.udp` | `Bgra` | `codec.raw` | `ReceivePort` |
| Dragonet独自UDP / H.264 | `transport.udp` | `H264` | `codec.ffmpeg` | `ReceivePort` |
| Dragonet独自UDP / H.265 | `transport.udp` | `H265` | `codec.ffmpeg` | `ReceivePort` |
| Dragonet独自UDP / VP8・VP9・AV1 | `transport.udp` | `Vp8` / `Vp9` / `Av1` | `codec.royaltyfree` | `ReceivePort`。CPU復号のみ |
| RTP / H.264またはH.265 | `transport.rtp2110` | `H264` / `H265` | `codec.ffmpeg` | ポート・PT・形式等を送信側と一致させる |
| RTMP / RTMPS | `transport.ffmpeg` | `H264`のみ | この経路では使用しない | `MediaUrl`と`MediaListen` |

`transport.udp`はDragonet独自プロトコルであり、一般のUDP/MPEG-TS受信ではない。RTPも任意の機器との互換性やST 2110準拠を保証する設定ではない。

### 生成時に明示する項目

全方式で`ReceiveTransportId`、`Width`、`Height`、`Fps`、`Codec`、`AudioEnabled`、`AudioOnly`、`Decoder`を出力する。音声有効時は`AudioBufferMs`も出力する。

UDP/RTPでは`ReceiveCodecId`、`ReceivePort`も出力する。音声有効時は、誤接続を避けるため`AudioReceivePort`を明示することを推奨する。

FFmpegを使う構成では`NativePath`と`DecoderThreads`を出力する。RTMPではさらに`MediaUrl`、`MediaListen`を出力する。

これは生成側の規則であり、すべてがJSONデシリアライズ時の必須項目という意味ではない。

## 3. 共通項目

| キー | JSON型 | 実装の既定値 | 制約・意味 |
|---|---|---|---|
| `ReceiveTransportId` | string | `"transport.udp"` | 上表の受信方式 |
| `Width` | integer | `1280` | 偶数、16〜3840 |
| `Height` | integer | `720` | 偶数、16〜2160 |
| `Fps` | integer | `30` | 1〜60。`29.97`などの小数は不可 |
| `Codec` | string | `"H264"` | `Bgra` / `H264` / `H265` / `Vp8` / `Vp9` / `Av1`。経路の対応は上表を参照 |
| `ReceiveCodecId` | string | `"codec.ffmpeg"` | UDP/RTPの復号プラグイン。BGRAは必ず`codec.raw` |
| `Decoder` | string | `"software"` | `software`推奨。`d3d11va`はWindowsのGPU復号＋CPU読戻し。`d3d11va-direct`はOBSブリッジで使用不可 |
| `DecoderThreads` | integer | `1` | 0=自動、1〜64=復号ワーカースレッド数。GPU使用率の上限ではない |
| `NativePath` | string | `""` | FFmpeg shared DLLのフォルダー。空でも実装の探索経路を使うが、生成時は絶対パスを指定する |
| `AudioEnabled` | boolean | `false` | `true`でOBSの音声ミキサーへ出力。省略すると音声は出ない |
| `AudioOnly` | boolean | `false` | 音声のみ。`true`は音声有効のRTPのみ。RTMPと独自UDPでは不可 |
| `AudioBufferMs` | integer | `80` | 40〜500ms。UDP/RTPの音声ジッターバッファ。RTMPではPTSをローカル時計へ対応させる際の追加再生余裕 |
| `AudioMonitorPair` | integer | `0` | UDP/RTPのみ。0=全ch、1=ch1/2、2=ch3/4、3=ch5/6、4=ch7/8。先頭chが存在するペアを選ぶ。末尾の相方chがない場合は無音。負数は不可 |

UDP/RTPの解像度・FPS・コーデックは送信側と一致させる。RTMPでも初期化に有効な解像度・整数FPSが必要だが、受信映像の寸法と再生時刻はコンテナー情報から取得する。`Width`等で受信映像をリサイズする機能ではない。

FFmpegが必要なのは、UDP/RTPのH.264/H.265、およびRTMP受信。FFmpeg 8.1 x64 sharedを使用する。映像復号はavcodec-62 / avutil-60 / swscale-9、RTMPは追加でavformat-62 / swresample-6と各依存DLLが必要。ffmpeg.exeだけのstaticビルドは不可。

VP8/VP9/AV1のDNET受信は`ReceiveCodecId=codec.royaltyfree`、`Decoder=software`、`MaxBitrate=0`、`VbvBufferSize=0`を使う。`NativePath`は不要で、同プラグインの`native/DragonetRoyaltyFree.dll`を読み込む。`scripts/build-obs.ps1`はこのプラグインと通知を配置する。ただし`test-obs.ps1`の統合試験対象はBGRA/H.264/H.265であり、新3形式のOBS実表示まで確認した記録はない。DNET往復の検証とは区別する。

## 4. Dragonet UDP / RTPのネットワーク項目

| キー | JSON型 | 既定値 | 制約・意味 |
|---|---|---|---|
| `ReceivePort` | integer | `5000` | 映像UDPポート、1〜65535。音声のみでも設定検証対象 |
| `AudioReceivePort` | integer | `0` | 0=自動計算。明示時は1〜65535で、`ReceivePort`と異なる値 |
| `JitterMs` | integer | `30` | 1〜500ms。映像受信・再構築の待機設定 |
| `PacingBps` | integer | `900000000` | 独自UDP初期化時の許容範囲は1000000〜900000000。OBS受信の帯域上限を指定する項目ではないため通常省略 |

`AudioReceivePort: 0`の場合:

- 独自UDP: 音声ポート = `ReceivePort + 1`。音声有効時の映像ポートは最大65534。
- RTP: 音声ポート = `ReceivePort + 2`。音声有効時の映像ポートは最大65533。

音声ポートを明示すれば上記の加算上限は適用されないが、音声ポート自身が1〜65535で映像ポートと異なる必要がある。送信側の音声送信先ポートを、受信側の`AudioReceivePort`に合わせる。

独自UDPはIPv4の全インターフェースで受け付ける。送信先IPを受信JSONの`Destination`へ設定する必要はない。同じポートを他の受信アプリやOBSソースと共用しない。

独自UDPのBGRAは1フレーム8MiBまでなので、`Width × Height × 4 <= 8388608`も満たす必要がある。共通の最大寸法を指定できても、4Kの生BGRAはこの経路では送れない。

## 5. RTP追加項目

| キー | JSON型 | 既定値 | 制約・意味 |
|---|---|---|---|
| `RtpPayloadType` | integer | `96` | 映像PT、96〜127。H.265でも自動で98には変わらない。送信側に合わせる |
| `RtpAudioPayloadType` | integer | `97` | 音声PT、96〜127。送信側に合わせる |
| `RtpFrameBytes` | integer | `131072` | 固定フレームIPバイト予算、8192〜1048576。送信側と一致させる。受信時のみ0で固定予算検査を無効化可能 |
| `RtpParameterSets` | string | `""` | SDP由来のBase64 NALをカンマ連結。H.264はSPS/PPS、H.265はVPS/SPS/PPS。インバンドで付く場合は空。SDP全文ではない |
| `RtpAudioEncoding` | string | `"L24"` | `L16` / `L24`。音声サンプルレートは48kHz固定 |
| `RtpAudioChannels` | integer | `1` | 1〜8。送信側に合わせる。OBSへ全ch出力する場合7chは不可 |
| `AudioChannelOrder` | string | `""` | 空=チャンネル数に応じた`SMPTE2110.(Uxx)`。指定する場合はグループの合計ch数を一致させる。例: 2ch=`SMPTE2110.(ST)` |
| `ReceiveGroup` | string | `""` | 映像のIPv4マルチキャストグループ。空=ユニキャスト |
| `AudioReceiveGroup` | string | `""` | 音声のIPv4マルチキャストグループ。空=ユニキャスト |
| `LocalInterface` | string | `""` | ローカルNICのIPv4アドレス。例: `192.168.1.20`。アダプター名や送信元PCのIPではない。空=既定 |
| `RtpClockMode` | string | `"local"` | `local` / `ptp`。通常は`local` |
| `PtpMasterAddress` | string | `""` | `ptp`時のleader IPv4アドレス |
| `PtpDomain` | integer | `127` | PTP domain、0〜127 |
| `PtpExpectedIdentity` | string | `""` | 空=期待GMの照合なし。指定時は取得したgrandmaster identityと照合 |

`AudioChannelOrder`はチャンネルの並べ替え指示ではない。送信側の並びをOBSのmono / stereo / 2.1 / quad / 4.1 / 5.1 / 7.1に合わせる。7chを受ける場合は`AudioMonitorPair`で2chを選ぶ。PTPには対応したネットワークとleaderが必要で、設定だけでST 2110準拠になるわけではない。詳細は[移行仕様](ST2110_MIGRATION.md)。

現行ブリッジにはSDPファイルを読み込むJSON項目はない。`SdpPath`や`SdpInput`を生成しない。必要な内容を上表の項目に展開する。

## 6. RTMP / RTMPS追加項目

| キー | JSON型 | 既定値 | 制約・意味 |
|---|---|---|---|
| `MediaUrl` | string | `""` | `transport.ffmpeg`では実質必須。`rtmp://host[:port]/app/stream`または`rtmps://host[:port]/app/stream` |
| `MediaListen` | boolean | `false` | `true`=送信者1台を直接待ち受ける。`false`=サーバーへ再生接続 |

- `Codec`は必ず`H264`、`AudioOnly`は必ず`false`。
- 音声コーデックはAAC。音声出力は48kHz stereoへ変換される。`AudioEnabled: false`ならOBSへの音声出力を省略する。
- `MediaListen: true`はplain `rtmp://`のみ。`rtmps://`での直接待ち受けは不可。
- URLは最大8192文字で、ホストと空でないパスが必要。単なる`rtmp://host`ではなくアプリ名・ストリーム名を含める。
- 全NICでの直接待ち受け例: `rtmp://0.0.0.0:1935/live/dragonet`。同一PC限定なら`127.0.0.1`。
- `0.0.0.0`をサーバーへの接続先・送信先に使わない。送信者はOBSのPCの実IPへ接続する。
- ポートはURL内で指定する。`ReceivePort`、`AudioReceivePort`、RTP項目、`ReceiveCodecId`、`AudioMonitorPair`はこの経路の動作を変更しない。
- 任意のFFmpegオプション辞書は受け付けない。`listen`、`url`、`direction`などを小文字の独立キーとして生成しない。内部では`direction=receive`、probe size=32768、analyze duration=1000msを固定している。
- 実装は`MediaUrl`の`srt://`も受け付けるが、本書のRTMP例とは分けて扱う。SRTのlistenerはURLの`mode=listener`を使い、`MediaListen`は`false`にする。OBSでのSRT実機検証は未実施。

## 7. 用途別の完成例

以下はそのままJSONファイルに保存できる。IP、ポート、解像度・FPS、FFmpegパスは利用環境に合わせる。

### 7.1 UDP / BGRA映像＋mono音声

```json
{
  "ReceiveTransportId": "transport.udp",
  "ReceiveCodecId": "codec.raw",
  "ReceivePort": 5000,
  "AudioReceivePort": 5001,
  "Width": 320,
  "Height": 180,
  "Fps": 15,
  "Codec": "Bgra",
  "Decoder": "software",
  "AudioEnabled": true,
  "AudioOnly": false,
  "AudioBufferMs": 80
}
```

FFmpeg不要。映像のみなら`AudioEnabled`を`false`にする。独自UDPの音声は48kHz mono PCM16で、`RtpAudioChannels`を変えてもstereoにはならない。

### 7.2 UDP / H.264映像＋mono音声

```json
{
  "ReceiveTransportId": "transport.udp",
  "ReceiveCodecId": "codec.ffmpeg",
  "ReceivePort": 5000,
  "AudioReceivePort": 5001,
  "Width": 1280,
  "Height": 720,
  "Fps": 30,
  "Codec": "H264",
  "Decoder": "software",
  "DecoderThreads": 1,
  "NativePath": "C:\\ffmpeg8\\bin",
  "AudioEnabled": true,
  "AudioOnly": false,
  "AudioBufferMs": 80
}
```

H.265受信は`Codec`だけを`H265`に変更する。受信JSONの`Encoder`を変更する必要はない。

### 7.3 RTP / H.264映像＋stereo L24音声

```json
{
  "ReceiveTransportId": "transport.rtp2110",
  "ReceiveCodecId": "codec.ffmpeg",
  "ReceivePort": 5000,
  "AudioReceivePort": 5002,
  "Width": 1280,
  "Height": 720,
  "Fps": 30,
  "Codec": "H264",
  "RtpPayloadType": 96,
  "RtpFrameBytes": 131072,
  "RtpAudioPayloadType": 97,
  "RtpAudioEncoding": "L24",
  "RtpAudioChannels": 2,
  "AudioChannelOrder": "SMPTE2110.(ST)",
  "RtpClockMode": "local",
  "Decoder": "software",
  "DecoderThreads": 1,
  "NativePath": "C:\\ffmpeg8\\bin",
  "AudioEnabled": true,
  "AudioOnly": false,
  "AudioMonitorPair": 0,
  "AudioBufferMs": 80
}
```

RTPの音声のみなら、`AudioOnly`と`AudioEnabled`をともに`true`にする。映像の`Codec`・寸法等は有効値のまま保持する。音声のみでもCoreの共通設定検証とプラグイン初期化は行われる。

### 7.4 RTMP / H.264＋AACを直接待ち受ける

```json
{
  "ReceiveTransportId": "transport.ffmpeg",
  "MediaUrl": "rtmp://0.0.0.0:1935/live/dragonet",
  "MediaListen": true,
  "Width": 1280,
  "Height": 720,
  "Fps": 30,
  "Codec": "H264",
  "Decoder": "software",
  "DecoderThreads": 1,
  "NativePath": "C:\\ffmpeg8\\bin",
  "AudioEnabled": true,
  "AudioOnly": false,
  "AudioBufferMs": 80
}
```

OBS側を先に開始し、送信側は`rtmp://OBSのPCのIP:1935/live/dragonet`へ送る。待ち受け1つにつき送信者1台。

### 7.5 RTMP配信サーバーから受信する

```json
{
  "ReceiveTransportId": "transport.ffmpeg",
  "MediaUrl": "rtmp://192.168.1.10:1935/live/dragonet",
  "MediaListen": false,
  "Width": 1280,
  "Height": 720,
  "Fps": 30,
  "Codec": "H264",
  "Decoder": "software",
  "DecoderThreads": 1,
  "NativePath": "C:\\ffmpeg8\\bin",
  "AudioEnabled": true,
  "AudioOnly": false,
  "AudioBufferMs": 80
}
```

サーバーの再生用URLを使用する。RTMPSの場合はサーバー指定の`rtmps://` URLに置き換え、`MediaListen: false`を維持する。

## 8. 生成不要な互換項目

WinUIとの互換性のため`AppSettings`の送信・入力項目も読み込まれるが、OBS受信を設定するために生成する必要はない。

`Destination`、`SendPort`、`TransportId`、`CodecId`、`InputId`、`Device`、`SourcePath`、`CaptureFormatId`、`OutputId`、`Encoder`、`EncoderThreads`、`EncoderPreset`、`Bitrate`、`MaxBitrate`、`VbvBufferSize`、`GopFrames`、`AudioSendPort`、`AudioDestination`、`AudioInputDevice`、`AudioOutputDevice`、`AudioGainDb`、`AudioMute`。

特に`TransportId`ではなく`ReceiveTransportId`、`CodecId`ではなく`ReceiveCodecId`を使う。受信音量・ミュート・録画トラック・スピーカーモニターはOBS側で設定する。

ただしUDP/RTPはCoreの共通検証を通るため、互換項目を既存設定からコピーする場合、`SendPort`が1〜65535、`EncoderThreads`が0〜64、`EncoderPreset`が有効なプリセットなどの制約を受ける。音声有効時は`AudioSendPort`（0なら送信映像ポート+1/+2）も有効範囲かつ`SendPort`と異なる必要がある。`MaxBitrate`と`VbvBufferSize`は両方0または両方指定とし、`GopFrames`は0〜600。受信専用JSONは本書の必要項目だけを生成して、送信設定は既定値のままにすることを推奨する。

## 9. 保存・反映・生成前チェック

1. 受信方式に合うキーを選び、映像形式と音声の有無を明示する。
2. UDP/RTPは送信側と形式・ポート・PT・音声ch数を照合する。RTMPはURLと待ち受け方向を照合する。
3. 値の型・大小文字・範囲・組合せを確認し、FFmpegパスの実在を確認する。
4. 完成したJSONを保存し、OBSソースの受信設定JSON欄で選ぶ。
5. ファイルを書き換えただけでは再読込されない。ソースのプロパティでOKを押して受信を再起動する。
6. プレビューと音声ミキサーを確認する。失敗時はOBSログとJSON隣の`.bridge.log`を確認する。

設定ファイルは受信条件のみを保持する。自動再接続、OBSの録画開始、配信開始、音声モニター有効化は指示できない。RTMP直接待ち受けを再起動した場合は送信側も再接続する。

実装参照: `src/Dragonet.ObsBridge/ObsBridgeSettings.cs`、`Program.cs`、`PipeAudioOutput.cs`、`src/Dragonet.Core/SettingsStore.cs`、`Pipeline.cs`、`RtpSettings.cs`。導入と検証範囲は[OBS取り込み手順](OBS_INPUT.md)。
