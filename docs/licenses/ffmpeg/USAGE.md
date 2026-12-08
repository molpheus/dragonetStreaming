# FFmpegの利用・配布について

## 本プロジェクトとの関係

Dragonetは、H.264/H.265の処理、動画ファイル入力、FFmpeg経由のメディア転送などで、別途配置されたFFmpeg sharedライブラリを利用できます。C#からはFFmpeg.AutoGen 8.1.0を経由してnative DLLを動的に読み込みます。FFmpeg.AutoGenはMITですが、FFmpeg本体のライセンスは別です。

FFmpeg本体のDLL・EXEはコミットしていません。`artifacts/` と `work/` はGit管理対象外です。ただし、`scripts/build.ps1 -FFmpegDirectory <DLLフォルダー>` を指定すると、ローカル成果物の `plugins/Dragonet.Codec.FFmpeg/native/` にDLLがコピーされます。以前の成果物にDLLが残る場合もあるため、配布の際は実ファイルを確認してください。

## 検証に使用した構成

| 項目 | 確認内容 |
| --- | --- |
| 配布元・版 | Gyan Windows FFmpeg 8.1.2 full_build shared |
| 確認方法 | ローカルの `ffmpeg.exe -L` の出力を確認（2026-12-08） |
| 主なフラグ | `--enable-gpl --enable-version3 --enable-shared --enable-libx264 --enable-libx265` |
| バイナリが示すライセンス | GPL v3 またはそれ以降 |

この検証構成をLGPLのみの構成として扱うことはできません。他のFFmpegビルドについては、そのビルド自身の条件を確認してください。

## 利用・配布時に確認すること

FFmpegは通常LGPL v2.1以降ですが、GPLの機能・外部ライブラリを含む構成ではGPLになります。`--enable-version3` や `--enable-nonfree` の有無も確認してください。`--enable-nonfree` の構成を再配布可能なものとして扱わないでください。

ローカルでの利用と、他者へのDLL・アプリ一式の提供では確認事項が異なります。配布する場合は、次の情報・手段を実際の配布物に対応させて用意してください。

- 使用版、配布元、ビルドフラグ、変更内容。
- 適用ライセンス本文と著作権表示。外部ライブラリについても個別に確認。
- 実際のバイナリに対応するソース、ビルド手順と、適用ライセンスが要求する方法でのソース提供。
- LGPL構成では、適用条項に応じたライブラリの交換・再リンク等の手段と利用条件。
- GPL構成では、リンクするプログラムを含む配布全体のライセンス整合性とソース提供範囲。

動的リンクや利用者による別途導入だけを理由に、GPLの影響がなくなるとは判断しません。ソース非公開での配布を予定する場合は、GPLを含まない構成への変更と、残るLGPL上の条件を検討してください。ライセンス本文を同梱するだけでは、対応ソースの提供などの義務は完了しません。

H.264/H.265などの特許に関する条件は、OSSライセンスとは別に、用途や提供地域に応じて確認してください。

## 参照先

- [FFmpeg公式のライセンス・法的事項](https://ffmpeg.org/legal.html)
- [FFmpeg公式の構成別ライセンス説明](https://github.com/FFmpeg/FFmpeg/blob/master/LICENSE.md)
- [Gyan Windows builds](https://www.gyan.dev/ffmpeg/builds/)
- [ライセンス原文の目次](README.md)
