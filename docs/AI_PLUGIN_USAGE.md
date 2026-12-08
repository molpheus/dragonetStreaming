# AI向け利用契約 — Dragonet.PluginBundle

対象はこのバンドルのDLLです。Web上の同名ライブラリからAPIを推測せず、同梱契約を使ってC#/.NET 10のホストを実装してください。

## 読む順序

1. `bundle-manifest.json`: 実在するDLL、ID、SDK/APIバージョン。
2. `plugin-usage.json`: 設定の範囲、選択条件、機能の限界。
3. `samples/Dragonet.PluginHost/Program.cs` と `.csproj`: 実際にコンパイル・実行する組み込み例。
4. `contracts/Contracts.cs`, `Audio.cs`, `AudioPcm.cs`, `Gpu.cs`, `SettingsStore.cs`: 正確な型・メソッド・既定値。
5. 詳細は `docs/PLUGIN_API.md`, `ARCHITECTURE.md`, `GPU_RENDERING.md`。

## 用途からの選択

|目的|プラグイン/設定|
|---|---|
|8ch音声の送受信|`transport.rtp2110`, `AudioEnabled=true`, `AudioOnly=true`, `RtpAudioChannels=8`, `RtpAudioEncoding=L24`|
|独自PCM入力|`IAudioInputPlugin`を実装。240 sample frames、8ch24なら5760 bytes。`AudioPacket.Format=new AudioPcmFormat(8,24)`を必ず指定|
|Windows録音/再生|`audio.wasapi.microphone` / `audio.wasapi.speaker`。`IAudioDeviceProvider`でIDと現在のch数を列挙|
|テスト音声|`audio.test.tone`。chごとに異なる周波数|
|動画・WAV等|`input.mediafile` + FFmpeg native。映像入力と音声入力で同一実体を二重に開始しない|
|カメラ・HDMI映像|`input.windows.capture` + `IVideoCaptureInput`で機器ID・形式IDを列挙|
|H264/H265符号化・復号化|`codec.ffmpeg` + FFmpeg 8.1 shared。GPU可否は`ICodecProbe`で実測|
|AV1/VP8/VP9符号化・復号化|`codec.royaltyfree` + `transport.udp`、`Codec=Av1/Vp8/Vp9`。libaom/libvpx用native DLLと通知を含めて配置。CPUのみ、FFmpeg不要|
|GPU直接表示|`output.winui.d3d11` + `Decoder=d3d11va-direct`。WinUIホストが必要|
|FFmpeg不要の映像診断|`input.test` + `codec.raw` + `transport.udp`, `Codec=Bgra`。ST 2110ではない|
|SRT/RTMP(S)|`transport.ffmpeg` + `IMediaTransportPlugin`。CoreのSenderSession/ReceiverSessionとは別の契約。`docs/MEDIA_TRANSPORT.md`を参照|

## 守る契約

- SDKとCoreはホストで型を共有する。プラグインフォルダーへ別バージョンのSDKを置かない。API v1だけでは多チャンネル拡張の有無を判定できないため、このバンドルのSDK/全DLLを一組で使用する。
- DLLはC ABI/COM用ではない。Python/C++から直接エクスポート関数を呼ぶ形式ではない。.NETのホスト/ブリッジを別途用意する。
- `PluginCatalog`は任意コードを実行する。信頼するプラグインだけを読む。`LoadAsync`後は`Errors`を確認し、`Capabilities.Available`と詳細を読む。GPU可否は実プローブが必要。
- ライフサイクルはInitialize→Start→操作→Stop→Dispose。Core Session利用時はSessionに委譲し、プラグインを重ねて操作しない。開始失敗時もSessionを破棄する。受信・送信に同じ実体を使わない。
- `VideoFrame`は取得側が所有しDispose。`PresentAsync`と送信中は借用で、出力でDisposeしない。保持するならコピーする。GPUテクスチャは`UseTexture`コールバック内だけ借用し、ポインターを外へ出さない。
- PCMはsigned little-endian interleaved、48kHz、1ブロック240 sample frames。L24の下位8bitを落とさない。RTP wireはnetwork byte orderでTransportが変換する。
- RTP timestampの増分はch数を掛けない。48kHz/1msは48。チャンネル順序は`SMPTE2110.(SGRP,SGRP)`など総数が一致する表記を使う。Windowsのスピーカー配置を自動変換するものではない。
- `AudioMonitorPair=-1`はメーターのみ、0は全ch、1〜4はCH1-2〜CH7-8。送信ch数を変更しない。2ch機器で8chを再生するときはペアを選択する。
- 送信音量/ミュートの実行中変更は `SenderSession.AudioControls.Set(gainDb, muted)`。それ以外の設定変更は停止し新規Session。レベル値はdBFSで無音は負の無限大。JSONではnull等へ変換する。
- 受信設定は`RtpSettings.ImportSdp(settings, sdpText)`で取り込む。音声単独SDPではVideoがnullになり得る。送信SDPはStart完了後の`SenderSession.SessionDescription`を使う。ローカル時計をPTP同期済みと表記しない。
- RTP映像の寸法/FPS/codec変更時は新しいSDPとSessionが必要。ローカルファイル入力はProbeInputFormatAsyncで受信開始前に実形式を確認する。
- 音声単独受信は最初の有効送信元endpoint/SSRCに固定。送信元変更時は受信Sessionを作り直す。
- UIのViewはWinUIホストが扱う。コンソールサンプルはUI DLLを読み込まない。ALC破棄は全Session停止と参照解放後。FFmpeg native DLLの更新にはプロセス再起動が必要。
- AV1/VP8/VP9は`Decoder=software`、`MaxBitrate=0`、`VbvBufferSize=0`を使用する。`NativePath`はFFmpeg用で新プラグインには適用しない。RTPやGPUを選択しない。設定範囲は`plugin-usage.json`と`docs/ROYALTY_FREE_CODECS.md`を参照する。

## エラーからの対応

|症状|確認と対応|
|---|---|
|Plugin unavailable / Catalog.Errors|manifestのID、DLL名、deps.json、依存DLL、SDKバージョン、WinUIホスト条件|
|FFmpeg初期化失敗|NativePathの絶対パス、8.1 sharedとABI、x64、必要なエンコーダーの有無|
|AV1/VP8/VP9初期化失敗|`codec.royaltyfree`と専用native DLLの配置、software decode、対応Transport、最大bitrate/VBVが0であることを確認|
|音声機器ch不足|列挙された実ch数を確認。取得ch数を減らすか対応機器へ変更。受信モニターはペア選択|
|RTP受信なし|IPv4/port/PT/SDP、AudioEnabled、グループとNIC、ファイアウォール、送信元固定を確認|
|映像サイズ/フレーム予算エラー|入力実形式とSDPを一致。RtpFrameBytesを圧縮フレームに十分な値へ。受信自動予算0は受信専用|
|PTP lock失敗/喪失|NIC/master/domain/identityを確認。ローカル時計へ黙って切り替えない|
|GPU unavailable|ICodecProbeで検証。選択を明示変更し、暗黙のCPUフォールバックを追加しない|

## 検証の判定

最初に同梱サンプルのlist/audio/videoと、使用する場合はvp8/vp9/av1を実行して終了コードとJSONを確認する。次に利用用途の実機で確認する。メーターの信号検出、WASAPIへの書き込み、実際にスピーカーから聴こえたことを区別する。8chソフトウェア経路・FFmpeg双方向相互受信・実ShadowCastの2ch取得に加え、AV1/VP8/VP9のDNET往復も検証済み。実8ch入出力、別PC、実PTP精度は未検証。性能値と測定条件は`PERFORMANCE.md`（元リポジトリ）を参照する。

未対応: 8ch超/複数音声フロー、96kHz、125µs RTP、ST 2110-31、NMOS、ST 2022-7、RTCP、SSM、任意チャンネルルーティング。ST 2110への適合認証済みと説明しない。`codec.native`は未実装のため選択しない。
