# GPU経路とD3D11直接描画

第3・第4段階の実装。`scripts/build.ps1`はC++ x64 Build ToolsとWindows SDKで小さいD3D11描画DLLもビルド・配置する。既存のCPU出力は保持する。

## 操作

GUIで「GPU方式を検証」を実行すると、各方式で3フレームを実際に圧縮/復号し、利用可否と理由を表示する。判定は試験した解像度・codec・driverに限定され、他の解像度や長時間の保証ではない。非対応方式をソフトウェアへ自動切替しない。

GPU直接描画はデコーダー「D3D11VA (GPU直接描画)」と出力「WinUI 3 GPU preview (D3D11)」を両方選ぶ。出力方式は保存・復元される。CPU出力はsoftwareまたはD3D11VA GPU→CPUと組み合わせる。

CLIの`gpu-probe --stats work/gpu.json`でも実動作判定できる。`scripts/test-gpu.ps1`はCPU・NVENC・QSV、ソフトウェア復号・GPU読戻し・GPU直接テクスチャを同じ1080p/30入力で比較する。ヘッドレスの直接経路はテクスチャ記述を検査するだけで、画素読戻し・GUI表示はしない。GUI描画は別に操作確認する。

## 所有権と同期

SDKの`ID3D11VideoBuffer`は`IVideoBuffer`の任意拡張。`MemoryKind.D3D11Texture`、CPUメモリ非公開、`NativeHandle=0`。`UseTexture`コールバック内だけテクスチャとarray sliceを借用する。外へ保持しない。FFmpegのAVFrameをcloneしてsurface pool・deviceを保持し、Disposeで一度だけ解放する。デコーダーのReset/Stop後も既存leaseは有効。実GPUテストで確認する。

`UseTexture`はleaseの解放と排他し、FFmpegのD3D11 device lockでデコードとimmediate context操作を直列化する。コールバック中にGPU video processorでNV12→BGRA変換を同じdevice/contextへ発行し、composition swap chainをSwapChainPanelへ接続してPresentする。後続のデコードとGPUコマンド順序を保ち、CPUへ転送しない。ホストはPresentAsync完了まで元frameを保持する。UI dispatchの取消も同じgateで保護し、取消後の解放済みframe参照を防ぐ。

この経路は「CPU読戻しなし」であり、GPU内の色変換・swap chainへの書込みはある。送信側のBGRA入力はGPUエンコーダーへuploadするため、入力から表示まで全体のゼロコピーとは呼ばない。色はフレームのBT.601/709・full/limited情報を使用し、HDR tone mappingは実装しない。

## 停止・変更・復旧

停止時にswap chainをpanelから外し、video processor・device参照を解放する。次の開始、device identity/寸法の変更時は描画リソースを再構築する。実GPU surfaceの寿命はデコーダーより長く保てる。

DXGI device removed/reset/hungを検出すると、ホストはデコーダーを再生成し、次のkeyframeから再開する。回復数を統計に出す。1セッションで4回目の喪失はエラー停止する。通常の復号済みフレームが表示期限に遅れただけなら、その表示を捨てて参照状態は保持する。GPU初期化中も参照を保つ有限16フレーム以上の待ち行列と、初期化の繰返しを防ぐ回帰テストを追加。

`DRAGONET_D3D11_TEST_LOSS_FRAME`を検証プロセスだけに設定すると、指定描画回に描画資源を破棄してdevice lost例外を一度注入できる。実ドライバーのTDR・抜線を起こす試験ではなく、同じホスト復旧分岐のソフトウェア試験。実際のGPU抜線/driver resetは未検証。

## 計測

`gpu_encoded_frames`/`gpu_upload_frames`、`gpu_decoded_frames`、`gpu_readback_frames`、`gpu_texture_frames`、`gpu_presented_frames`、`cpu_bgra_bytes`、`cpu_present_copy_bytes`で経路を区別する。処理時間はソフトウェア呼出の観測で、GPU completionや物理表示の時刻ではない。CPU比較は同じ設定・入力の短時間結果として扱う。

一次資料: [FFmpeg D3D11 frame/context](https://www.ffmpeg.org/doxygen/trunk/hwcontext__d3d11va_8c_source.html)、[Windows App SDK D3D interop](https://learn.microsoft.com/en-us/windows/windows-app-sdk/api/win32/microsoft.ui.xaml.media.dxinterop/)。
