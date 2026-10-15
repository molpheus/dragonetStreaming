# システム構造

```mermaid
flowchart LR
  Input[Input DLL] --> Raw[容量1 BGRAキュー]
  Raw --> Encoder[Codec DLL encode]
  Input -->|圧縮済み: encodeを省略| Transport[Transport DLL send]
  Encoder --> Transport
  Transport --> UDP[独自UDP v1]
  UDP --> Reassembly[期限とメモリ上限付き再構築]
  Reassembly --> Encoded[容量3 圧縮フレームキュー]
  Encoded --> Recovery[Frame ID gap検査 / キーフレーム待機]
  Recovery --> Decoder[Codec DLL decode]
  Decoder --> Output[Output DLL / WinUI 3 CPU preview]
```

`Dragonet.Sdk`は純粋な.NET契約・バッファ・統計。`Dragonet.Core`はSDKのみを参照し、FFmpeg、UDP実装、WinUI 3に依存しません。ホストはCoreとSDKを参照し、プラグイン型はロード後の契約で操作します。プラグイン追加時の本体再コンパイルは不要です。

|プロジェクト|責務|
|---|---|
|Dragonet.Sdk|IPlugin/Input/Codec/Transport/Output、VideoFrame、CPU/GPUバッファ契約|
|Dragonet.Core|ALC、JSON設定、ファイルログ、独立SenderSession/ReceiverSession、容量付きキュー|
|Dragonet.Transport.Udp|パケット化、再構築、欠落・重複・順序統計、ペーシング|
|Dragonet.Input.Test|再利用する背景＋移動矩形、CPU BGRA|
|Dragonet.Codec.Raw|FFmpeg不要の独立BGRAフレーム、8MiB上限付き診断|
|Dragonet.Codec.FFmpeg|libavcodec/libswscale、Annex B parser、FFmpeg.AutoGen隔離|
|Dragonet.Codec.Native|Media Foundationランタイム初期化と利用不可Codecの明示|
|Dragonet.Output.WinUI|DispatcherQueue上でWinUI WriteableBitmapへCPUコピー|
|Dragonet.App|WinUI 3設定・独立開始停止・500ms統計更新|
|Dragonet.Headless|同じCoreで実映像UDP往復と画像チェックサム|
|Dragonet.NetworkLab|ロス・重複・ジッター・帯域上限を模擬する有限UDPプロキシ|

## メモリ所有権

VideoFrameはバッファを独占所有します。生成側は返却またはキュー投入で所有権を移します。最終消費者がDisposeします。CodecとTransport、Outputに渡す引数は呼び出し中の借用です。Codecの返却フレームは呼び出し側が所有します。CPUにはArrayPoolを使用し、二重Disposeは安全です。送信メタデータの差し替えは借用ビューを使い、ペイロードはコピーしません。

`IVideoBuffer`はMemoryKind、CpuMemory、NativeHandle、Lengthを持ちます。GPUを実装するプラグインはNativeHandleのCOM参照を所有し、DisposeでReleaseします。CPUメモリを持たないGPUバッファのCpuMemoryは利用不可として例外を返します。初期実装はCPUバッファのみ。D3D11VAはCPU転送後に返します。

## バックプレッシャーと復旧

Rawキューは容量1で古い入力をDispose。圧縮済み入力は送信速度に合わせて取得し、送信前に勝手に間引きません。送信Frame IDは送出アクセスユニットごとの連番なので、Rawキュー破棄は受信側の依存フレーム欠落として扱われません。

受信圧縮キューは容量3。溢れた古いフレームをDisposeし、次のFrame IDの飛びでデコーダーをリセットしてキーフレームまで破棄します。UDPが期限切れやメモリ制限で破棄したフレームも同じ経路で復旧します。新しいStream ID、Codec、解像度でもリセットします。初期ソフトウェアエンコーダーはB=0、先読み=0、約0.5秒ごとのキーフレームと繰り返しパラメーターセットです。実際のFPSが低いと復旧待ちが長くなります。

受信完了からデコード後まで100ms超（再構築期限が大きければその2倍）のフレームは表示せず、デコーダーをリセットします。ネットワーク上の送信時刻はこの判定に使いません。CPUが足りない場合は多数破棄される可能性があります。

WinUI 3のPresentAsyncはDispatcherQueue操作の終了まで待機し、その間フレームの借用を維持します。複数の描画DispatcherQueue操作を積み続けません。UI統計は500ms周期、動画の各段階はバックグラウンド処理です。CPUコピーやWinUI 3合成の追加遅延があるため、GPUゼロコピーとは表示しません。

## 実装フェーズ

Phase 1/2は実装と自動検証済み。Phase 3/4の共通CPU H.264/H.265往復は検証済み。GUIはWinUI 3へ移行し、Windowsのビルド・起動・実操作をGitHub Actionsで検証する。GPU実機は未検証。Phase 5はNative初期化・切り替え基盤まで。Phase 6は短時間CPU測定・背景再利用・ペーシング改善までで、GPU最適化と60fps維持は未完了です。
