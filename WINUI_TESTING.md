# WinUI 3テストアプリの操作確認

## テストアプリ

`Dragonet.App`はMicrosoft.UI.Xamlを使用するWinUI 3アプリです。Microsoft.WindowsAppSDK 1.8.260921001を固定し、unpackaged / Windows App SDK self-contained / .NET self-contained / win-x64で発行します。WPFフロントエンドとWPF出力プラグインはWinUI版へ置き換えました。

アプリをダウンロードする場合はGitHub Actionsの成功した実行から`Dragonet-WinUI-Windows-x64` artifactを取得します。ソースからはWindowsで`./scripts/build.ps1`を実行します。配布フォルダー全体が必要です。EXE単体の移動やsingle-file形式は対応しません。

## ワンクリック確認（FFmpeg不要）

|操作|確認する結果|
|---|---|
|Dragonet.App.exeを起動|WinUIウィンドウと「準備完了」が現れ、ループバックボタンが有効|
|「選択した入力でループバック」を押す（テスト映像入力時）|320×180/15fps、BGRA codec、127.0.0.1、UDP 5000に設定され送受信を開始|
|映像を見る|背景と移動する矩形が見え、受信・表示のframesとFPSが増加|
|「すべて停止」を押す|送受信の状態が停止中になり、映像バッファが解放されループバックボタンが再度有効|
|再び開始→停止|同じポートを使用して再開でき、framesが新しいSessionとして増加|
|ウィンドウを閉じる|パイプラインを停止してから終了。バックグラウンドプロセスを残さない|

この確認には実BGRA画像と実UDPを使います。静止ダミー表示やH.264の代替成功表示ではありません。GPU表示や物理カメラのglass-to-glass遅延の検証とは区別します。

## 手動の送受信

送受信の開始/停止を個別に操作できます。送信設定でInput・Codec・Transport、解像度・FPS・bitrate・ペーシング・宛先を指定。受信設定でCodec・Transport・Output・decoder・ポート・再構築期限を指定します。別PCとの確認では送信先IPv4を受信PCへ変更し、Windows FirewallのPrivateネットワークで受信ポートを許可します。

H.264/H.265はFFmpeg shared DLLが必要です。フォルダーピッカーで指定し、コーデック選択に合わせてFFmpegとlibx264/libx265が選ばれます。BGRAのcodecはH.264/H.265を圧縮・復号できません。4KはFFmpeg経路で検証してください。

## 動画ファイルでの手動確認

「動画ファイルを選択」で音声付きMP4などを選び、FFmpeg 8.1 sharedのDLLフォルダーを指定します。入力がVideo file with audioへ切り替わり、解像度/FPSが自動扱い、「音声を送受信する」が有効になり、音声入力元がファイルと表示されることを確認します。「選択した入力でループバック」で選択ファイルを保持して送受信し、映像とファイルの音声を確認します。マイクは開きません。停止して再開すると先頭から再送します。音声なしの動画も映像だけで送信できます。

受信を別PCで行う場合は受信側でも音声を有効にし、映像用UDPポートとその次の音声用ポートを許可してください。

## 画面の自動操作

Windowsでビルドした後、Windows PowerShell（UIAutomationClientがある.NET Framework側）で実行します。

```powershell
powershell -File scripts/ui-smoke.ps1
```

自動試験は実ウィンドウを開き、UI AutomationのInvokePatternで「選択した入力でループバック」「すべて停止」の**実ボタン**を2回操作します。WinUI出力の`displayed_frames`を確認し、プレビューのスクリーンショットとJSONを`artifacts/ui-smoke`に保存します。最後にWindowPatternで閉じ、正常終了を確認します。対話デスクトップが必要で、Windows service/session 0での実行は対象外です。

GitHub Actionsの`windows-winui.yml`はWindows hosted runnerでビルド・共通テスト・同じUI試験を実行し、結果と配布物をartifactへ保存します。artifactは公開リリースではありません。private repositoryではアクセス権のあるGitHubユーザーがダウンロードできます。

## 確認範囲

成功したUI試験はWinUIの起動、実UDP/BGRAプレビュー、停止・再開・終了を確認した結果です。FFmpegのnative DLL、GPU、カメラ、物理NIC、2台間、長時間、4K/60fps、100ms目標を確認したという意味ではありません。
