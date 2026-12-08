# FFmpeg ライセンス資料・目次

FFmpegを利用する場合に参照する説明とライセンス原文です。FFmpeg本体のDLL・EXEやソース一式は、このフォルダーにもGit管理対象にも含めていません。

## 目次

| ファイル | 内容 |
| --- | --- |
| [利用・配布について](USAGE.md) | 本プロジェクトとの関係、検証構成、利用・配布時の確認事項 |
| [COPYING.LGPLv2.1](COPYING.LGPLv2.1) | GNU Lesser General Public License v2.1 原文 |
| [COPYING.LGPLv3](COPYING.LGPLv3) | GNU Lesser General Public License v3 原文。GPL v3の本文と併せて参照 |
| [COPYING.GPLv2](COPYING.GPLv2) | GNU General Public License v2 原文 |
| [COPYING.GPLv3](COPYING.GPLv3) | GNU General Public License v3 原文 |
| [FFmpeg.AutoGen 8.1.0 MITライセンス](../FFmpeg.AutoGen-8.1.0.LICENSE.txt) | 本プロジェクトで参照するC# bindingのライセンス |

原文4点は2026-12-08に[FFmpeg公式リポジトリ](https://github.com/FFmpeg/FFmpeg)の `master` から取得し、変更せず保存しました。取得元は以下のとおりです。

- https://raw.githubusercontent.com/FFmpeg/FFmpeg/master/COPYING.LGPLv2.1
- https://raw.githubusercontent.com/FFmpeg/FFmpeg/master/COPYING.LGPLv3
- https://raw.githubusercontent.com/FFmpeg/FFmpeg/master/COPYING.GPLv2
- https://raw.githubusercontent.com/FFmpeg/FFmpeg/master/COPYING.GPLv3

複数の原文を置いているのは構成によって適用条件が変わるためです。利用者が任意のライセンスを選べるという意味ではありません。実際に使用するバイナリに付属するライセンスとビルド構成を確認してください。

この資料の設置だけでバイナリの再配布条件を満たすものではありません。独自コードのMITライセンスは[ルートのLICENSE](../../../LICENSE)、依存全体は[外部ライブラリと再配布](../../../THIRD_PARTY.md)を参照してください。
