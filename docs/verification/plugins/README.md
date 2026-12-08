# プラグインDLLパッケージ検証

この資料の件数・結果は2026-10-20のパッケージに対する履歴です。その後のRoyaltyFreeプラグイン追加後の検証結果は[royaltyfree/results.json](../royaltyfree/results.json)、現在のパッケージ作成・検証手順は[開発手順](../../../DEVELOPMENT.md)を参照してください。

2026-10-20。`scripts/package-plugins.ps1` でSDK/Core、9プラグインアセンブリ（14プラグインID）、AI向け資料、設定例、DLL参照サンプルをZIP化した。

`scripts/verify-plugin-bundle.ps1` でZIPを新しいフォルダーへ展開して確認した。結果とZIPのSHA-256は [results.json](results.json) に記録している。

- 同梱72ファイルのSHA-256一致。
- 展開先のサンプルをビルド成功。SDK/CoreはバンドルのDLL参照のみ。プラグインのProjectReferenceなし。
- WinUI出力以外の12プラグインIDを実ロードし、manifestと完全一致。Catalog.Errorsなし。
- 8ch L24/48kHz音声単独RTP: 499ブロック受信（5ms単位）、全8chで非ゼロPCM確認。TX/RXエラーなし。
- BGRA/DNET映像診断: 75フレーム受信。TX/RXエラーなし。
- パッケージ作成時の既存テスト: Core 152件・Capture 12件が成功。Mediaテストはこの作成処理では実行していない。

FFmpeg native DLLは外部依存としZIPへ含めていない。WinUI出力はビルドとファイル同梱までで、このパッケージ検証ではUIホストの実行をしていない。今回の送受信はテスト信号とローカル通信によるもので、実8ch機器・別PC・PTP精度・規格適合の確認を追加したものではない。

再現:

```powershell
./scripts/verify-plugin-bundle.ps1
```

このコマンドはZIPを一意の `work/plugin-bundle/verify-*` フォルダーへ展開し、サンプルのビルド、一覧照合、音声・映像の送受信を実行する。
