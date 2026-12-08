# OBSでDragonet / RTMPの映像・音声を取り込む（Windows x64）

OBS専用ソース`Dragonet 映像・音声受信`から、Dragonet UDP/RTPまたはRTMPの映像と音声を取り込みます。復号したCPU BGRA映像と48kHz float32音声を別プロセスからOBSへ渡し、プレビューと音声ミキサーへ出力します。OBSの[非同期映像・音声ソースAPI](https://docs.obsproject.com/reference-sources)を使います。

JSONをアプリやAIから生成する場合は[受信設定JSON生成仕様](OBS_SETTINGS_JSON.md)を参照してください。キー名・型・既定値・組合せ制約と用途別の完成例を定義しています。

## 公開・ライセンス方針

公開するのはソースコード・資料・ビルド手順です。利用者がOBS開発SDKを別途用意してビルド・利用します。ビルド済みのOBSプラグインDLL・受信EXE・配布ZIP、およびOBS/libobs本体は公開配布しません。

独自ソースはルートのMITライセンスで提供します。libobsと結合した生成物を他者へ再配布する場合は、適用されるGPL条件と対応ソースの提供方法を別途整えてください。個人・同一組織内でビルドして利用するだけで、改変コードをインターネットへ公開する義務が生じるわけではありません。[OBSライセンス説明・原文](licenses/obs/README.md)を参照してください。

## ビルドと配置

.NET 10 SDK、Visual Studio C++ x64ツール、CMake 3.28以降、およびOBSのlibobs開発SDK（`libobsConfig.cmake`、ヘッダー、インポートライブラリ、その依存パッケージ）を用意します。OBS本体の通常インストールだけでは開発SDKはそろいません。SDKは使用するOBSに対応するものを使います。

```powershell
# 初回のみ。AV1/VP8/VP9用の依存ライブラリをビルドします。
./scripts/build-royaltyfree.ps1 -InstallDependencies
./scripts/build-obs.ps1 -ObsSdkDirectory C:\obs-sdk
```

生成先は`artifacts/Dragonet.OBS`です。OBS終了後、その中の`obs-plugins/64bit/obs-dragonet.dll`をOBSの同名フォルダーへ、`data/obs-plugins/obs-dragonet`をOBSの同名フォルダーへ配置します。OBS本体のDLLは同梱・上書きしません。ビルドスクリプトはOBSのインストール先を変更しません。

**以前の映像専用版から更新する場合は、DLLとbridgeフォルダーを両方更新してください。** 内部の映像音声通信形式をバージョン2へ変更しました。ソースIDは同じなので、既存シーンのソースを引き継げます。

## 初回確認

1. `receive-bgra-audio.json`を編集できる任意の場所へコピーします。映像のみの場合は`receive-bgra.json`を使います。
2. OBSを起動し、ソースを追加して`Dragonet 映像・音声受信`を選びます。
3. 受信設定JSONを選択します。実行ファイル欄には同梱の`bridge/Dragonet.ObsBridge.exe`が入ります。必要ならファイルを選び直します。
4. Dragonet送信側をBGRA、320×180、15fps、UDP、OBSのPCのIP、映像ポート5000、音声有効にして開始します。既定の音声ポートは5001です。WinUIのBGRA診断は音声無効・ローカル送信へ戻すため、映像音声の確認には手動で設定して送信開始してください。
5. OBSのプレビューと音声ミキサーのレベルを確認します。OBSの録画・配信トラックにこのソースを含めます。PCのスピーカーで聞く場合はOBSの音声詳細プロパティで音声モニタリングを設定します。

H.264は`receive-h264.json`をコピーして送信側と形式を合わせ、`NativePath`をFFmpeg 8.1 shared DLLの絶対パスに変更します。この例は音声有効です。H.265は`Codec`を`H265`にします。RTPは`ReceiveTransportId`を`transport.rtp2110`にし、解像度、FPS、動的PT、フレーム予算、音声形式・チャンネル数、マルチキャスト/NIC等を送信側と合わせます（[RTP設定仕様](ST2110_MIGRATION.md)）。RTP音声の既定ポートは映像+2です。`AudioReceivePort` / `AudioSendPort`で個別ポートも指定できます。JSONは`AppSettings`互換で、WinUI設定も使用できます。パスは絶対パスにします。

音声は既存の有限ジッターバッファを使用し、並び替え・欠落時の無音補完・時計の速度差補正を行います。`AudioBufferMs`は40〜500、既定80msです。UDPはmono PCM16、RTPはPCM16/24の1〜8chを受け取ります。OBS出力のチャンネル配置は1=mono、2=stereo、3=2.1、4=quad、5=4.1、6=5.1、8=7.1です。送信側のチャンネル順序をこの配置に合わせてください。7chはOBSに対応配置がないため、`AudioMonitorPair`を1〜4にして2chを選びます。0は全チャンネル保持、1はch1/2、2はch3/4です。音声のみのRTPは`AudioOnly: true`でも受信できます。

## RTMPも同じソースで取り込む

FFmpeg **8.1 shared** DLL一式を用意します。`NativePath`にはavcodec-62 / avutil-60 / swscale-9に加え、avformat-62 / swresample-6と依存DLLを含むフォルダーを指定します。受信側ではffmpeg.exeを起動しません。ffmpeg.exeだけのstaticビルドでは動きません。

直接送信を受ける場合:

1. `receive-rtmp-listen.json`をコピーし、`NativePath`を変更します。`ReceiveTransportId`は`transport.ffmpeg`、`MediaListen`は`true`です。
2. OBSの同じソースの受信設定JSONをこのファイルへ変更し、OKを押して待ち受けを開始します。
3. 送信側をH.264 / AAC、URLを`rtmp://OBSのPCのIP:1935/live/dragonet`にして送信します。`0.0.0.0`は受信側の待ち受け指定専用です。
4. OBSの映像と音声ミキサーを確認します。必要なら受信側のTCPポート1935を通します。

既存ファイルをFFmpegから送る例:

```powershell
ffmpeg -re -i sample.mp4 -c:v libx264 -preset ultrafast -tune zerolatency -bf 0 -g 30 -pix_fmt yuv420p -c:a aac -ar 48000 -ac 2 -f flv rtmp://127.0.0.1:1935/live/dragonet
```

配信サーバーから受ける場合は`receive-rtmp.json`を使い、`MediaUrl`を再生用URLへ、`MediaListen`を`false`にします。RTMPSもこのサーバー接続方式で設定できます。直接待ち受けはplain RTMPで送信元1台のみです。中継サーバーとして複数クライアントへ配信する機能ではありません。映像H.264・音声AACに対応し、音声は48kHz stereo float32へ変換します。H.265のRTMPは対象外です。

コンテナーのPTSをローカルの共通時計へ写し、映像と音声の相対時刻を保持します。`AudioBufferMs`は受信後の追加再生余裕で、接続・ストリーム解析・ネットワークの遅延も発生します。送信はBフレームなしの低遅延設定を推奨します。`AudioEnabled: false`なら音声はOBSへ出力しません。RTMPでは`AudioOnly`は使用できません。

設定変更後はソースのプロパティでOKを押して受信を再起動します。ポートをDragonetアプリの受信や別ソースと共用しないでください。非表示中も受信を継続し、ソース削除・OBS終了・設定更新時に受信プロセスを停止します。切断後の自動再接続はありません。OBSログと設定JSONの隣の`設定名.json.bridge.log`を確認し、プロパティで再起動してください。直接RTMP待ち受けを再起動した場合は送信側からも再接続します。ログ出力先への書込権限が必要です。

## 対応範囲と検証

映像は最大3840×2160・60fps・偶数寸法です。CPUへの読戻しとプロセス間コピーを行うためGPUゼロコピーではありません。`d3d11va-direct`は明示的に拒否します。OBSソースへ取り込んだ映像・音声はOBSの録画・配信に使用できます。このアダプターからDragonetへ送り返す機能は含みません。

2026-10-22、Windows x64 / OBS 32.2.2 / NVIDIA RTX 4060 Tiで以下を確認しました。ビルド検証には同版の公式OBSヘッダーと、インストール済みobs.dllのエクスポートから生成したインポートライブラリを使用しました。OBS本体の設定・インストール先は変更していません。

- .NETテスト189件成功。ヘッダー・画素保持・不正サイズ拒否・借用バッファ所有権・PCM16/24変換・映像音声の同時UDP受信・RTMP設定検証・映像音声PTSの相対時刻保持を含みます。
- `build-obs.ps1`によるネイティブDLLとself-contained受信実行ファイルの生成成功。
- 実際のlibobs / D3D11で320×180 / 15fpsのUDP映像音声とRTMP H.264/AACを受信。初回・設定更新後とも映像と非無音の音声を確認し、OBSの最終音声ミキサーからも非無音データを取得しました。
- ソース解放・libobs終了後に受信子プロセスが残らないことを確認しました。

再現手順（先に`build-obs.ps1`を実行）:

```powershell
./scripts/test-obs.ps1
./scripts/test-obs.ps1 -Codec H264 -NativePath C:\ffmpeg8\bin
./scripts/test-obs.ps1 -Codec H265 -NativePath C:\ffmpeg8\bin
./scripts/test-obs.ps1 -Transport Rtmp -Codec H264 -NativePath C:\ffmpeg8\bin
```

ログは`artifacts/obs-smoke/<Transport>-<Codec>/libobs.log`へ保存します。RTMP試験用の送信ツールはソース再起動時に再接続します。OBSの通常画面での操作・目視・スピーカー試聴、複数ソース、RTPでのOBS取り込み、外部RTMPサーバー・RTMPS、別PC、長時間、厳密なリップシンク測定、高解像度・60fpsの維持は未検証です。最大寸法とFPSは入力の許容範囲であり、性能保証ではありません。
