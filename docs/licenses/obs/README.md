# OBSアダプターの公開・ライセンス

## 公開範囲

本リポジトリは、独自ソースコード・資料・ビルド手順を公開します。ビルド済みOBSプラグインDLL、受信EXE、配布ZIPは公開配布しません。OBS/libobsのソース・ヘッダー・バイナリ一式も同梱しません。利用者が別途OBSと対応する開発SDKを取得し、ローカルでビルド・利用します。

本プロジェクトで作成した独自ソースはMIT（Copyright (c) 2026 molpheus）です。MIT本文はリポジトリルートの `LICENSE` にあります。libobsのライセンスをMITへ変更するものではありません。

## libobsとの関係

`src/Dragonet.ObsPlugin/source.cpp` はOBSのAPIを呼び、CMakeで `OBS::libobs` にリンクします。検証に使ったOBS 32.2.2の `libobs/obs.h` はGPL-2.0-or-laterと明記しています。

OBS Projectは、libobsを必要とするプラグインをGPL上の結合物・派生物とみなし、バイナリを受け取る人への対応ソースの提供を求める立場です。独自ソースがMITであっても、libobsと結合した生成物全体をMITのみの条件で再配布できるという意味ではありません。

利用者が私的利用・同一組織内の利用のためにビルド・改変するだけで、そのコードを一般公開する義務が生じるわけではありません。別法人・顧客などへ生成物を渡す場合は再配布として確認してください。

## 生成物を他者へ再配布する場合

再配布者は、使用したOBS/libobsの版と適用条件を確認し、次を整えてください。

- 結合物に適用されるGPL本文、著作権表示、独自ソースのMIT本文・表示。
- 配布したバイナリに対応するソース、変更内容、ビルド・配置に必要な手順と、適用GPLが認める方法によるソース提供。
- libobsや追加ライブラリも同梱する場合の、それぞれのライセンス・通知と対応ソース等。
- FFmpegを利用・同梱する構成については、FFmpegのビルド構成に応じた条件の確認。

READMEやGPL本文を添付するだけでは、再配布時に必要な対応ソースの提供などが完了するわけではありません。ソースのみ公開する本プロジェクトの方針は、利用者による再配布を禁止する意味ではありません。

## 原文と取得元

[COPYING.GPLv2](COPYING.GPLv2) は、ローカル検証に用いた公式OBS Studio 32.2.2ソースの `COPYING` を2026-12-08に変更せず保存したものです。GPL-2.0-or-laterの原文資料として設置しています。GPL v3を選ぶ結合物など、別の版が適用される配布物では該当する本文も用意してください。

- [OBS Studio 32.2.2 COPYING](https://github.com/obsproject/obs-studio/blob/32.2.2/COPYING)
- [OBS Studio 32.2.2 libobs/obs.h](https://github.com/obsproject/obs-studio/blob/32.2.2/libobs/obs.h)
- [OBS公式のプラグイン配布方針](https://github.com/obsproject/obs-plugintemplate/wiki/Distribute-Your-Plugin)
- [GNU FAQ：私的な改変とソース公開](https://www.gnu.org/licenses/gpl-faq.html#GPLRequireSourcePostedPublic)

ローカルのOBSビルド出力では、この説明とGPL本文を `licenses/obs/`、独自ソースのMIT本文を出力ルートの `LICENSE` に配置します。
