# ST 2110-22を対象とした移行

2026-10-20。圧縮映像を維持するユーザー指定により、H.264/H.265のRTP経路を実装した。規格適合は未検証。

## 実装した範囲

映像はRFC 6184 single NAL / FU-A / STAP-A受信、RFC 7798 single NAL / FU / AP受信に対応。送信はsingle NALとFU。90kHz、動的Payload Type 96..127。interleaved H.264とH.265 DONL、JPEG XSは対象外。

`RtpFrameBytes`はIPv4・UDP・RTPを含む固定フレームIPバイト数。送信は8,192..1,048,576、標準131,072。`ceil(bytes/1000)`パケットにcodec fillerとRTP paddingを加え、バイト数・パケット数を固定する。予算超過は明示エラー。送信UDP payloadは最大1,200バイト。131,072 byte×30fps×8=31,457,280bit/sで、エンコーダーの平均ビットレートとは異なる。

フレーム内のパケットを均等配置し、ST 2110-21のWモデルに基づくソフトウェアのleaky bucketで送信を制限する。CMAX=max(16,ceil(packet/s÷21600))、beta=1.1。送信呼出時のCINST・違反数を統計へ出す。実NIC出口の時刻を測っていないため、送出適合を証明する測定ではない。TP/SSNをSDPで宣言しない。

受信は有限窓で順序変更・欠落・重複・SSRC・送信元・sequence wrapを処理。SDPに私有の固定予算属性がなければ`RtpFrameBytes=0`の自動受信になり、markerまで最大8,192パケット・8MiBで制限する。動的PT、寸法、整数FPS 1..60、codec parameter sets、映像・音声の別アドレス/ポートをSDPから読み込む。入力は64KiB以内、IPv4 RTP/AVP、映像1本＋任意の音声1本。分数FPS・SRTP・複数映像は明示エラー。

音声は別RTPセッションで48kHz L16/L24、1msパケット。1..8chを送受信し、受信時にmonoへ変換しない。内部PCM16/24を区別して24bitの下位ビットまで保持する。元音源が16bitならその精度を超えない。5msホストブロックを分割/再構成し、欠落スロットを無音補完。既定音声ポートは映像+2（+1はRTCP用に予約、RTCP自体は未実装）。明示ポートも指定できる。映像・音声は共通参照時計を使う。GUIでWASAPI入力/出力を列挙・選択・保存し、保存した機器がなければエラーとする。

IPv4 ASMマルチキャストとNICの明示選択に対応。映像と音声はそれぞれgroupを指定できる。SSM/source-filter・IGMP運用管理は対象外。AV同時受信では映像と同一IPを要求し、音声単独モードでは最初の有効な音声送信元/SSRCを固定する。

## PTP時計

通常はローカル時計で未同期表示。`ptp`選択時は明示NIC・leader IPv4を要求し、PTPv2 E2E followerを起動する。domain標準127、UDP319/320、Announce/Sync/FollowUp/DelayReq/DelayResp、one-step/two-step、correction、往復遅延を処理する。leader IPとparent identityを固定し、SDPのgrandmaster identityも一致確認する。3回以上の安定サンプルでsoftware lock、同期喪失・期限切れは送受信エラーとして停止する。OS時計を変更せずQPCとの対応を保持し、同期後の補正をslewする。

同一PCのモックleaderとのUDP交換でlockとSync喪失を自動確認した。BMCA・master機能・peer delay・ハードウェアtimestampには非対応。実grandmasterとの精度、ST 2059の全要件への適合は未検証。software lock表示は放送精度の保証ではない。

## 操作

GUIの共有設定でSDPファイルの絶対パスを指定し「SDPから受信設定を読み込む」。NIC・group・Payload Type・時計・音声機器も共有設定で指定できる。「RTP移行でループバック」は音声有効設定を保ち、このPCの選択NIC宛に送受信する。送信時は設定フォルダーに`sender.sdp`を保存。PTPを含むSDPの読込後はleader IPとNICを明示する。

CLI例（事前に`scripts/build.ps1`で配置）:

```powershell
dotnet src/Dragonet.Headless/bin/Release/net10.0/Dragonet.Headless.dll loopback --transport transport.rtp2110 --codec H264 --audio true --audio-input audio.test.tone --audio-output checksum --rtp-frame-bytes 131072 --port 15700 --duration 5 --sdp work/session.sdp --stats work/session.json
dotnet src/Dragonet.Headless/bin/Release/net10.0/Dragonet.Headless.dll receive --sdp-input work/session.sdp --audio-output checksum --duration 10
dotnet src/Dragonet.Headless/bin/Release/net10.0/Dragonet.Headless.dll audio-devices
```

動画は`--source`、HDMI音声は`--audio-device`にaudio-devicesで得たIDを指定。別の既定マイクに黙って切り替えない。`--interface`、`--receive-group`、`--audio-receive-group`でNIC/groupを指定。`--audio-send-port`、`--audio-receive-port`、`--audio-ip`、`--audio-payload-type`、`--audio-encoding L24|L16`、`--audio-channels`で音声フローを設定。`--clock ptp --ptp-master <IPv4> --ptp-domain 127 --interface <localIPv4>`でPTPを選択。

## 残る検証・対象外

ST 2110準拠は宣言しない。実grandmasterでの同期精度、NIC出口でのST 2110-21適合測定、放送用機器・別PCとの相互接続、長時間・4K60・物理的な映像音声同期は機器環境での検証が必要。NMOS、ST 2022-7、ANC、RTCP、JPEG XS、分数FPSは今回の実装範囲外。H.264/H.265を扱えるだけで他のST 2110-22機器との相互接続を保証しない。

## 一次資料

- [ST 2110-22:2022](https://pub.smpte.org/pub/st2110-22/st2110-22-2022.pdf)
- [ST 2110-10:2022](https://pub.smpte.org/pub/st2110-10/st2110-10-2022.pdf)
- [ST 2110-21:2022](https://pub.smpte.org/pub/st2110-21/st2110-21-2022.pdf)
- [ST 2059-2:2015](https://pub.smpte.org/doc/st2059-2/20150326-pub/st2059-2-2015.pdf)
- [RFC 6184](https://www.rfc-editor.org/rfc/rfc6184.html)、[RFC 7798](https://www.rfc-editor.org/rfc/rfc7798.html)、[RFC 3190](https://www.rfc-editor.org/rfc/rfc3190.html)、[RFC 7273](https://www.rfc-editor.org/rfc/rfc7273.html)

音声単独SDP・ch順序・モニターペア・WAV入力の詳細は[音声実装計画](AUDIO_IMPLEMENTATION_PLAN.md)。
