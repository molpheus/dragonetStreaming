# AV1・VP8・VP9 ライセンス表示

## 目次

| ファイル | 対象・内容 |
| --- | --- |
| [libaom-3.15.3-NOTICES.txt](libaom-3.15.3-NOTICES.txt) | AV1実装libaomのライセンス、AOM特許許諾、fastfeat・vector・x86incの原文 |
| [libvpx-1.16.0-NOTICES.txt](libvpx-1.16.0-NOTICES.txt) | VP8/VP9実装libvpxのBSDライセンスとx86incのISCライセンス |
| [libvpx-PATENTS.txt](libvpx-PATENTS.txt) | Googleによる追加の特許許諾原文 |

原文は2026-12-08にvcpkgでビルドした固定版から保存しました。vcpkg revisionは `828c4e248a7f60233c957a81b24559d30b2235dc` です。NOTICESはvcpkgが各ソースの原文を連結して生成した `share/aom/copyright` と `share/libvpx/copyright` のコピーです。libvpxのPATENTSは同じビルドのソースからコピーしています。

## 配布時に必要な表示

この実装はlibaom・libvpxを `DragonetRoyaltyFree.dll` に静的リンクします。元のライブラリDLLを単独で配布しなくても、これらの通知の同梱が必要です。

1. 上記3つの `.txt` を省略・改変せず、DLLまたはアプリと一緒に配布します。著作権表示、許諾条件、免責条項を保持してください。
2. バイナリ配布では、ドキュメントなどの付属資料で表示できるようにします。本プロジェクトではプラグイン配下の `licenses/` にコピーします。アプリ内の「ライセンス」からも閲覧できます。
3. ソースを再配布する場合も、使用したコードの著作権・ライセンス表示を保持します。第三者コードの再利用時にはそのファイルに適用される条件も確認してください。
4. BSDの推奨・宣伝への名称使用制限に従い、権利者・貢献者の名前を無断で製品の推奨・宣伝に使用しないでください。

独自コード全体のソース公開や、動画へのウォーターマークの追加を、今回のBSD/MIT/ISCライセンスは要求しません。アプリ画面にライセンス全文を常時表示する義務もありません。配布資料として原文を読める形で付けることが基本です。特許許諾文はソフトウェアライセンスと併せて保持し、その適用範囲・終了条件にも従ってください。

## アプリ・配布資料の表示例

> 本ソフトウェアのAV1機能はlibaom 3.15.3、VP8/VP9機能はlibvpx 1.16.0を使用しています。各著作権表示、ライセンスおよび特許許諾文は、Dragonet.Codec.RoyaltyFree/licenses/ を参照してください。

原文の同梱に加え、上記のような案内を「ライセンス」画面やREADMEに置くと利用者が見つけやすくなります。文例だけで原文の代わりにはなりません。

## ロイヤリティーと特許

実装ライブラリの利用料と映像規格の特許は別の問題です。AOM/WebMにはロイヤリティーフリーの特許許諾がありますが、その対象は許諾者が許諾できる権利です。あらゆる第三者の特許について無条件の保証を与えるものではありません。ライブラリを更新したら、版・原文・同梱する第三者コードと配布条件を再確認してください。

## 公式資料

- [libaom LICENSE](https://aomedia.googlesource.com/aom/+/refs/tags/v3.15.3/LICENSE)
- [libaom PATENTS](https://aomedia.googlesource.com/aom/+/refs/tags/v3.15.3/PATENTS)
- [AOMedia Patent License](https://aomedia.org/license/patent-license/)
- [libvpx LICENSE](https://github.com/webmproject/libvpx/blob/v1.16.0/LICENSE)
- [libvpx PATENTS](https://github.com/webmproject/libvpx/blob/v1.16.0/PATENTS)
- [比較方法と実装範囲](../../../docs/ROYALTY_FREE_CODECS.md)
