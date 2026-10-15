# CPU エンコード・デコードのスレッド数指定の検証

2026-10-15、Windows x64 / .NET SDK 10.0.402 / FFmpeg 8.1.2 sharedで検証しました。

- 共通テスト53件成功。エンコード・デコードそれぞれの設定保存、旧JSONの既定値、プラグインへの伝達、不正入力の拒否を含みます。
- 映像テスト15件成功。H.264/libx264とH.265/libx265でエンコード1・4・自動（0）、デコード1・4・自動（0）の組み合わせを検証。640×360の各12フレームで即時の出力と画像誤差を確認しました。
- CLIで`--encoder-threads 4 --decoder-threads 4`を指定したUDPループバックはH.264/H.265とも640×360 / 30fps / 3秒で90フレーム受信、送受信エラーなし。
- `scripts/build.ps1`成功。共通ビルド・テスト、WinUI self-contained発行、出力プラグインのビルドで警告・エラー0。

エンコードはlibx264のslice threading、libx265のWPP用worker poolへ設定します。既定は1、自動は0、指定範囲は1〜64です。GPUエンコードには適用しません。GUIでの実操作とGPU経路は今回の検証には含みません。

# デコード CPU スレッド数指定の検証

2026-10-15、Windows x64 / .NET SDK 10.0.402 / FFmpeg 8.1.2 sharedで検証しました。

- 共通テスト43件成功。スレッド数の設定保存、旧JSONの既定値1、受信プラグインへの伝達、範囲外・不正入力の拒否を含みます。
- 映像テスト9件成功。H.264/H.265で1・4・自動（0）スレッド指定時に各12フレームを遅延なく返し、画像誤差とフレームIDを確認しました。
- `scripts/build.ps1`成功。共通ReleaseビルドとWinUI self-contained発行、出力プラグインのビルドで警告・エラー0。
- CLIの`--decoder-threads 4`でH.264のUDPループバックを実行し、320×180 / 30fps / 3秒で90フレーム受信、送受信エラーなし。

スレッド数はフレーム内の並列化へ適用します。特定コアへの固定・CPU使用率の制限ではなく、入力映像・デコーダーによって実際の並列度は変わります。GPUとGUIでの実操作は今回の検証には含みません。

# FFmpeg 8.1対応の検証

2026-10-15、Windows x64、.NET SDK 10.0.402 / runtime 10.0.13で検証しました。FFmpeg.AutoGen 8.1.0、[Gyan FFmpeg 8.1.2 full shared](https://github.com/GyanD/codexffmpeg/releases/tag/8.1.2)を使用しています。

- `scripts/build.ps1`: 共通Releaseビルド、共通テスト32件、WinUI self-contained発行、出力プラグインのビルドが成功。ビルドの警告・エラーは0。
- バージョン判定の追加10件: 8.1とパッチ更新を受理し、7.x・8.0・異なるABI major・ライブラリ混在を拒否。
- `Dragonet.MediaTests`: 5件成功。H.264/H.265の各12フレーム往復と画像誤差、Annex Bの全アクセスユニット、不正encoderエラーを確認。
- Headlessプラグイン経由の実UDPループバック: H.264/libx264とH.265/libx265の双方で320×180 / 30fps / 3秒、90フレーム受信、送受信エラーなし。checksum出力までを検証。
- 発行先のFFmpegプラグインに8.1.0 bindingとMITライセンス原文を配置。native DLLは既定の配布に含めていません。

FFmpeg 8.1の必要ライブラリはavcodec 62.28.100以上、avutil 60.26.100以上、swscale 9.5.100以上で、各ABI majorの一致が必要です。8.0はDLL番号が同じでも拒否します。GPU経路とGUIでの実映像表示は今回の検証には含みません。以下の旧検証記録・測定結果は当時の環境のまま保存しています。

# WinUI 3移行の検証

GUIと出力をWinUI 3へ移行し、FFmpeg不要のBGRA診断とワンクリックのループバック操作を追加しました。移行後の共通22件とFFmpeg5件のテストが成功。Linuxで320×180/15fpsのBGRA映像を実UDPで45フレーム受信しました。ログはdocs/verification/winui-migrationに保存しています。

Windowsのビルド・実画面操作はGitHub ActionsのWindows runnerで検証します。CIが失敗または未実行の場合、起動済みとして扱いません。操作手順・合格条件はWINUI_TESTING.mdに記載しています。

以下は移行前のWPF・共通伝送・FFmpegの検証記録です。docs/verification/final-*のログは旧WPF版で採取したもので、WinUIの成功証拠とは区別します。

# 移行前の検証記録

2026-10-14。新規リポジトリ`dragonetStreaming`へ.NET 10ソリューション、SDK、4種のプラグイン契約と各DLL、WPFアプリ、CLI検証器を実装しました。

## 成功した検証

- WPFを含む全ソリューションのReleaseビルド: エラー0、警告0。
- SDK/Core/UDP自動テスト: **20件成功**。ALCロードとアンロード、API不一致、不正DLL、設定保存、キュー所有権、UDP異常系/実ソケット/Plugin停止、圧縮入力バイパス、キーフレーム復旧。
- FFmpeg実映像テスト: **5件成功**。H.264/H.265のフレーム画像比較、Annex B parserのEOFとアクセスユニット保存、不正encoderエラー。
- H.264/H.265同一プロセスの映像UDP往復成功。640x360/30で表示88/90フレームの短時間試験。
- 別プロセスのloss/duplicate/jitter試験: 83フレーム表示、キーフレーム復旧。注入した障害と破棄の数値を記録。
- 1080p/4K・30/60指定の8条件をCPUで測定。最終版8条件すべてで表示あり。中間測定で表示0の失敗も保存し、最終版では受信Taskの扱いを改善。詳細はPERFORMANCE.md。

## 未実施・未実装

**Windows実機のGUI起動と映像表示、2台のPC間、GPU実機動作は未実施**。LinuxでWindows向けコンパイル・win-x64発行まで確認したものです。

Media Foundationは初期化/停止とNative Codecの交換基盤まで。MFTの列挙、フォーマット交渉、encode/decode、Direct NVENC/QSV/AMFは未実装で、Native選択時には明示エラーを返します。FFmpegプラグイン内のNVENC/QSV/AMFとD3D11VAの経路は実装あり・実機未検証です。

カメラ・HDMI・OBSライブ取得、GPUからWPFへの直接D3D11描画、GPU使用率、RTT、時刻同期、再送/FECは未実装。ソフトウェア経路の4K/60fps維持とglass-to-glass 100ms以下は達成していません。

## 既知の制約

- FFmpeg 7.1 shared nativeライブラリを別途用意する必要がある。bindingはFFmpeg.AutoGen 7.1.1固定、native ABI mismatchは拒否する。
- Decoder表示はCPU BGRA。D3D11VAもCPU転送後にWPFへコピーする。ゼロコピーとは表示しない。
- v1 Codecは1入力/最大1出力。Bフレーム/先読みは0固定。圧縮入力はAnnex B、dimensions/FPSを手動指定、1アクセスユニット単位。
- CPU不足時は古いRaw/圧縮フレームを破棄する。依存欠落やstaleで次のキーフレームまで表示が止まる。低速CPUではGOP復旧待ちが長い。
- 1ポート1ストリーム。送信再開のStream ID交換は旧送信が1秒間停止してから受理。UDPの物理切断通知はない。
- 短いペーシング待機のSpinWaitはCPUを消費する。低い帯域上限ではIフレームが再構築期限を超えることがある。
- managed ALCはアンロード検証済み。AutoGenのnativeライブラリはプロセス終了まで保持し、DLL/ABI交換には再起動が必要。

## 次に必要な作業

1. Windows 11実機でWPF起動、FFmpeg DLL配置、同時送受信、NIC・GPUの動作確認。
2. D3D11 texture所有権/fenceとWPF interopを実装し、GPU decodeから直接表示する。
3. Media Foundation MFTの列挙・交渉・ProcessInput/Outputを実装しFFmpegと比較する。
4. Windows capture/HDMI/OBS live Inputを追加し、実入力のglass-to-glass測定を行う。
5. 長時間・実LAN・障害試験で4K/60fpsと遅延目標を検証し、GPU/CPU/NICの結果に基づいて最適化する。
# 低遅延エンコード設定の追加検証（2026-10-15）

- CPUプリセット、最大ビットレート/VBV、GOPをGUI・CLI・保存設定からFFmpegへ接続。既定値はultrafast、最大レート/VBV未指定、GOP約0.5秒。既存のCPUスレッド指定を維持。
- 共通テスト69件成功。保存と旧設定の既定値、設定の受け渡し、数値範囲・不正文字列・VBV組み合わせを検証。
- FFmpeg 8.1.2 sharedによるメディアテスト17件成功。libx264/libx265にveryfast・4スレッド・最大5Mbps・VBV 500kbit・GOP 3を指定し、12フレーム連続の即時出力・復号とGOPを検証。
- WinUI Release x64とHeadless Releaseをビルドし、警告0・エラー0。実画面操作とGPU動作、回線上のレート制限精度、エンドツーエンド遅延は今回の確認対象外。
- 制限環境ではメディアテストホストの起動が停止したため中断し、通常環境でメディアテスト全件を実行して成功。
