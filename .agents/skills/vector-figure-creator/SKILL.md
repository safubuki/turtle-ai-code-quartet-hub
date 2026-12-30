---
name: vector-figure-creator
description: 伝えたいことに合わせて図の型（情景・実物モック・悪い例と良い例・解剖図・分かれ道・絵コンテ・メーター・チェックシートなど 21 種）を自由に選び、図ごとに「絵で見せる（アイコンと分かりやすい絵）」か「言葉で組み立てを見せる（構造・流れに短い説明文）」かと対象文脈に合う自然な日本語表現を決めて SVG を描き、親しみやすく一瞬で伝わる静止画のベクター図解を作るスキル。図の多様性・本物らしさ・細い線と落ち着いた配色・文脈に合う語調を自然言語のルールで守り、壊れた SVG・文字の重なりやはみ出し・極小文字・太すぎる線・不要なアニメ・図の型の偏り・不自然な日本語表現の検出と PNG プレビューだけを scripts/vector_figure_tool.py に任せる。「ベクターゴー」「ベクターコ゚ー」「ベクター図を作成」「SVG図解を作成」「図解を作って」「イラスト図を作成」「分かりやすい図にして」「ドキュメントを図解化」「vector-figure-creator」「図を多めに説明」などで発火。
---

# Vector Figure Creator

## スキル読み込み通知

このスキルが読み込まれたら、必ず以下の通知をユーザーに表示してください：

> **Vector Figure Creator スキルを読み込みました**  
> 伝えたいことに合わせて図の型と文字の量（絵で見せる／言葉で組み立てを見せる）を図ごとに選び、SVG で図解を作ります。図の多様性・本物らしさ・細い線と落ち着いた配色を守り、仕上げに機械の監査（重なり・はみ出し・太い線・型の偏り）と PNG での目視確認をします（`scripts/vector_figure_tool.py`）。

## 概要

単体の図、図を多く使う新しい文書、既存文書の図解化で、**一目で伝わり、見ていて気持ちのよい SVG 図** を作るスキルです。

- **構図は図ごとに AI が考えて、SVG を描く。** 決まった部品に当てはめず、伝えたいことに合う型と構図を毎回選ぶ。アイコン素材（`catalog`）や定型部品（`render`）は、合う場面では使ってよい。ただし、図をそれらに合わせて曲げない。
- **図の中の文字の量はケースバイケース。** 場面や物は「絵で見せる図」（アイコンと分かりやすい絵が主役で、言葉は短いラベル）にする。構造・流れ・フローは「言葉で組み立てを見せる図」（箱や矢印に短い文で丁寧な説明を添える）にする。図ごとにどちらかを選ぶ。
- **スクリプトはガードと補助。** 壊れ・重なり・はみ出し・太い線・型の偏りを機械で見つけ、PNG にして目で確かめるために使う。
- **採用パターン**：AI の自由な設計・描画 ＋ 決定論的な品質ガード。Python 標準ライブラリのみ（Windows / Linux / macOS）。

## 役割分担（3 層分離）

| 層 | 担当 | 担う処理 |
|---|---|---|
| **層 3：判断・設計・描画（自然言語）** | AI | 文書全体の図の計画（伝えたいこと → 型）、対象文脈に応じたレジスタ選定と自然な日本語コピー設計（[references/copy-and-tone.md](references/copy-and-tone.md)）、構図・配色・線・余白の設計、SVG の直接執筆、本物らしい画面やスライドのモック、図と重複しない本文、PNG を見た自己レビュー |
| **層 2：可変境界** | SVG ルート属性・CLI 引数 | `data-figure-type`（図の型 ID）、`data-audit-profile`（監査の厳しさ）、`data-copy-register` / `data-copy-allow` / `data-copy-ignore`（文脈・許容語・引用除外）、`--profile`・`--copy-register`・`--copy-allow`・`--max-chars` などの閾値、プレビューの幅・拡大率 |
| **層 1：ガードと補助（決定論）** | `scripts/vector_figure_tool.py` | `audit`（XML・ID・viewBox・文字の重なり/はみ出し・極小文字・太い線・不要アニメ・画像リンク・型の偏り・不自然な日本語表現 `awkward_copy`）、`plan-docs`（図の密度・リンク切れ・文書ごとの型の並び）、`preview`（PNG と一覧シート）、`catalog`（型 ID・アイコン素材・配色）、任意の `layout` / `render` |

## 図づくりの 8 つの原則

詳しい理由とチェックリストは [references/visual-design-guide.md](references/visual-design-guide.md)、型ごとの描き方は [references/figure-patterns.md](references/figure-patterns.md) にあります。

1. **型は「伝えたいこと」から選び、文書の中で偏らせない。** 同じ型は 1 つの文書で 2 枚まで、続けて使わない。時間軸のバーは「時間そのもの」が論点のときだけ、輪（循環）は本当に回り続ける内容のときだけ使う。
2. **実物は実物らしく描く。** 画面・スライド・帳票・カードの話は、四角と文字ではなく、本物に似たモック（見出し・写真の場所・ボタン・ページ番号）で見せる。悪い例と良い例を同じ題材で並べると、直し方が一目で伝わる。
3. **線は細く、色は意味で使う。** 枠や区切りは 1〜1.5、強調でも 2〜2.5。土台は白と淡いグレー、主役の色は 1 つ、良い＝緑・悪い＝赤・注意＝黄のように意味のある色だけ足す。濃い茶色や黒ベタで重くしない。
4. **目安や基準は、全体に 1 本だけ薄く引く。** 「5 分」「20 秒」などの基準線は、行ごとに色を変えて何本も引かず、全体にかかる薄い帯か点線 1 本にする。良い／悪いの範囲は色帯とラベル（短すぎ・ちょうど・長すぎ）で示す。
5. **静止画を原則にする（Mayer の一貫性原則）。** 流れる矢印や回る歯車など、意味のない動きは付けない。動きが説明の本体のとき（状態の変化、段階の展開）だけ、理由を書いて使う。
6. **アイコンは具体物で、ラベルを添える（NN/g）。** ラベルを隠しても何か分かる絵を選ぶ（工場・家・虫めがね・ストップウォッチ）。単独の目玉など不気味なモチーフは使わない。絵文字は OS で崩れるので図には入れない。
7. **文字の量は、図の役目で決める。**
   - **絵で見せる図**（場面・物・比較・量）：アイコンと絵が主役。ラベルは 2〜8 字。1 枚の文字は 20〜180 字ほど。
   - **言葉で組み立てを見せる図**（構造・流れ・フロー・判断の道筋）：箱や矢印の中に、短い文（1 行 25 字まで、2 行まで）で丁寧に説明する。1 枚 150〜400 字ほど。
   - **実物モック**（画面・スライド）：本物にある見出しや文言を入れる。
   - どのモードでも、「何と何を比べているか」の軸名は削らない。図に入りきらない長い説明は本文と `aria-label` へ。
   - **言葉遣いは対象文脈に合わせる**（[references/copy-and-tone.md](references/copy-and-tone.md)）。業務・技術・ガイド・クリエイティブ・個人などの場面に応じて `data-copy-register` を選び、過剰な和語置換（`道具を売る会社` 等）や破綻したコロケーション（`AIの減り方`、`人数を答える` 等）を避けつつ、物理的な器具や固有の用語は残す。
8. **図と本文で同じことを繰り返さない。** 図で見せたことを表で書き写さず、本文は「なぜ」「放っておくと」「コツと例外」を書く。動的ガイド（HTML）の良い可視化があれば、その静止画版を Markdown にも 1〜2 枚入れる。

## 実行環境

作業前に Python 3.10 以上を確認します（Windows は `python` → `py -3`、Linux / macOS は `python3` → `python` の順）：

```bash
# Windows
python --version
py -3 --version

# Linux / macOS
python3 --version
```

見つからない場合は勝手にインストールせず、ユーザーに選んでもらいます。

1. Python を入れてからスクリプトを実行する（Windows：`winget install Python.Python.3` ／ Ubuntu：`sudo apt install python3`）
2. 今回はスクリプトを見送り、環境を整えてから監査する
3. 図は AI が描き、監査は [references/visual-design-guide.md](references/visual-design-guide.md) のチェックリストで手作業で行う（重なり・はみ出しの見落としに注意）

`preview` はローカルの Chrome / Edge / Chromium を使います（`--browser` か環境変数 `VFC_BROWSER` で指定もできます）。

## 手順

> `<SKILL_DIR>` は、この `SKILL.md` があるフォルダ（例：`.claude/skills/vector-figure-creator`）に読み替えます。

### Step 1：図の計画表を作る（描く前に、文書全体で）

1. 対象の文書・題材・参考資料（手元のリポジトリ、実際の画面、過去の資料、ある場合は動的ガイド）を読み、**各節で読み手に一目で分かってほしいこと** を 1 行で書く。あわせて、対象がどの文脈（`business` / `technical` / `guide` / `creative` / `casual`）で語られているかを判断し、図の語調（`data-copy-register`）と残すべき固有語（`data-copy-allow`）を決める（[references/copy-and-tone.md](references/copy-and-tone.md)）。既存の文書なら `plan-docs` で棚卸しする。
2. その 1 行ごとに、[references/figure-patterns.md](references/figure-patterns.md) から型を選び、次のような計画表を作ってからユーザーに見せる（大きな作業のときは、ここで方向を確認する）。

   | 節 | 一目で分かってほしいこと | 型（ID） | 文字のモード | 主役になる絵 |
   |---|---|---|---|---|
   | 1 章 2 節 | スライドは読ませるより見せる | `before-after` | 実物モック | 悪いスライドと良いスライドのモック |
   | 2 章 1 節 | 台本 85 字は 20 秒にちょうどよい | `meter-scale` | 絵で見せる | 文字数のものさしと目安の色帯 |
   | 3 章 2 節 | 遅れたら次の頭から話す理由 | `swimlane-timeline` | 言葉で組み立て | 2 人の話のずれと、その説明文 |

3. 計画表で **同じ型が 3 枚以上、または続けて並んでいないか** を見直す。迷ったら「実物モック」「情景」「解剖図」など、具体物が見える型を優先する。

```bash
python <SKILL_DIR>/scripts/vector_figure_tool.py plan-docs --input <docs-dir> --format markdown
python <SKILL_DIR>/scripts/vector_figure_tool.py catalog --section archetypes --format markdown
```

### Step 2：SVG を直接描く

- [references/visual-design-guide.md](references/visual-design-guide.md) の寸法・線・色・文字の基準に従い、1 枚ずつ SVG を書く。同じ形を何度も描くときは、自分で小さな生成スクリプトを書いてもよい（構図は毎回考える）。
- ルートには必ず次を付ける。

```xml
<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 960 440" role="img"
     aria-label="図で省いた説明を、ここに文章で書く"
     font-family="BIZ UDPGothic, Yu Gothic UI, Meiryo, sans-serif"
     data-figure-type="before-after" data-audit-profile="diagram"
     data-copy-register="business">
```

- `data-figure-type` は `catalog --section archetypes` の ID。`data-audit-profile` は文字のモードに合わせる。絵で見せる図は `icon-rich`、言葉で組み立てを見せる図は `diagram`、画面・スライドのモックは `ui-mock`。
- `data-copy-register` は Step 1 で決めた文脈（`business` / `technical` / `guide` / `creative` / `casual`、非日本語や反例集のみ `off`）。固有語を残すときは `data-copy-allow="語1,語2"`、`before-after` 図で悪い日本語を引用するパネルには `<g data-copy-ignore="true">` を付ける。
- 絵で見せる図では、`catalog --section icons` のピクトグラムをそのまま使ってよい（必要なら形を描き直す）。同じ形の部品を何度も並べるときは `render` も使える（[references/script-contract.md](references/script-contract.md)）。どちらも、型や構図をそれに合わせるためには使わない。

### Step 3：機械のガードを通す

```bash
python <SKILL_DIR>/scripts/vector_figure_tool.py audit --input <assets-dir> --format text
# 文脈レジスタを明示して一括確認する場合（SVG の data-copy-register があれば自動で適用）
python <SKILL_DIR>/scripts/vector_figure_tool.py audit --input <assets-dir> --copy-register business --format text
```

- **エラー（壊れた XML・ID・画像リンク）は必ず直す。**
- `text_collision`・`text_overflow`・`small_font`・`heavy_stroke` は原則ゼロにする。
- `awkward_copy`（不自然な日本語表現・レジスタ不整合）が出たら文脈に照らして自然な表現へ直す。物理的な器具や固有語など意図的な例外なら `data-copy-allow` / `data-copy-ignore="true"` で明示する。
- `low_variety`（同じ型が多すぎる）・`missing_figure_type` が出たら、計画表に戻って型を見直す。
- `box_heavy`・`too_many_chars` は目安。モックや一覧で意図した場合は `data-audit-profile` を合わせる。

### Step 4：PNG にして目で確かめる

```bash
python <SKILL_DIR>/scripts/vector_figure_tool.py preview --input <assets-dir> --out-dir <作業用フォルダ> --sheet
```

`_sheet.png`（全図の一覧）と各 PNG を実際に見て、[references/visual-design-guide.md](references/visual-design-guide.md) の「目視チェックリスト」で確かめます。主な観点は次のとおりです。

- 一覧で見て、同じような図ばかりになっていないか
- 線が重くないか
- 基準線が行ごとにばらばらの色になっていないか
- 実物らしく見えるか
- 文字が詰まっていないか

直したら Step 3 からもう一度通します。

### Step 5：本文を仕上げる

図の下に、図と同じ内容の表や箇条書きを置いていないかを確かめます。本文には背景・理由・影響・コツを書きます。新しい図で不要になった古い図や重複した説明は整理します（大きく消すときは確認します）。最後に `plan-docs` で、リンク切れが 0 であることと、各文書の図の型の並びを確かめます。

## 失敗時の確認ポイント

- 終了コードが `0` 以外：標準エラー出力の原因（XML の閉じ忘れ、重複 ID、画像の参照先、ブラウザが見つからない）を確認する
- `preview` が失敗する：`--browser` で Chrome / Edge の実行ファイルを指定する。日本語が豆腐になるなら、その環境に日本語フォントがあるかを確かめる
- Markdown で画像が出ない：`plan-docs` の `broken_svgs` を確認する。SVG 内の外部画像は、Markdown 表示ではブロックされることがあるので Base64 で埋め込む

## スクリプト更新・見直し条件

- 同じ見落とし（重なり・太い線・偏りなど）を 2 回以上、目視で見つけたとき → `audit` の検査に足す
- 監査が見た目の判断とずれて、誤検知が続くとき → 閾値を緩めるか、`data-audit-profile` で吸収する。図の型や構図を監査に合わせて変えない
- 新しい図の型を 2 回以上使ったとき → `ARCHETYPES` と [references/figure-patterns.md](references/figure-patterns.md) に足す

## 参照

- [references/figure-patterns.md](references/figure-patterns.md) — 図の型 21 種：いつ使うか・描き方・落とし穴
- [references/visual-design-guide.md](references/visual-design-guide.md) — 認知科学の土台、寸法・線・色・文字の基準、目視チェックリスト
- [references/copy-and-tone.md](references/copy-and-tone.md) — 対象文脈別（business / technical / guide / creative / casual）の自然な図中コピー設計と例外ルール
- [references/script-contract.md](references/script-contract.md) — CLI 引数、SVG ルート属性、監査コード、任意の `render` 仕様
- [scripts/vector_figure_tool.py](scripts/vector_figure_tool.py) — ガード（audit / plan-docs / preview）と補助（catalog / layout / render）
- [assets/example-spec.json](assets/example-spec.json) — 任意の `render` 用の中間設計 JSON 例
