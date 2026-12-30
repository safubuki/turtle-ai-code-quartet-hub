# スクリプト入出力契約（`scripts/vector_figure_tool.py`）

## 目的と境界

このツールは **図を描く道具ではなく、図の品質を守るガードと、必要なときの補助** です。図の型・構図・文字の量は AI が図ごとに決め、SVG を描きます（[../SKILL.md](../SKILL.md)、[figure-patterns.md](figure-patterns.md)）。

| 層 | 担当 | 内容 |
|---|---|---|
| **層 1：ガード（必ず使う）** | `audit`、`plan-docs`、`preview` | 壊れた SVG、文字の重なりやはみ出し、極小文字、太すぎる線、不要なアニメ、画像リンク切れ、図の型の偏り・連続・未記入、不自然な日本語表現（`awkward_copy`）を機械で見つける。PNG と一覧シートで目視を助ける |
| **層 1：補助（任意）** | `catalog`、`layout`、`render` | 図の型 ID・ピクトグラム素材・配色の照会、座標計算、同じ形の部品を量産するときの定型生成。図をこれらに合わせて曲げない |
| **層 2：可変境界** | SVG ルート属性、CLI 引数 | `data-figure-type`、`data-audit-profile`、`data-copy-register`、`data-copy-allow`、`data-copy-ignore`、閾値、プレビューの幅・拡大率 |
| **層 3：判断（AI）** | 自然言語 | 図の計画表、型・文字モード・文脈レジスタの選択、構図・配色・線、自然な図中コピー、SVG の執筆、PNG を見た自己レビュー、本文 |

Python 3.10 以上、標準ライブラリのみ。Windows / Linux / macOS。`preview` だけはローカルの Chrome / Edge / Chromium を使います。

---

## SVG ルートに書く属性（AI が描く図の約束）

```xml
<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 960 440" role="img"
     aria-label="図で省いた説明"
     font-family="BIZ UDPGothic, Yu Gothic UI, Meiryo, sans-serif"
     data-figure-type="before-after"
     data-audit-profile="diagram"
     data-copy-register="business">
  <title>図のタイトル</title>
  ...
</svg>
```

| 属性 | 必須 | 意味 |
|---|---|---|
| `viewBox` | ○ | 幅 960 が基本。高さは中身に合わせる |
| `role="img"` と `aria-label`（または `<title>`） | ○ | 読み上げ用。図で省いた説明を文章で書く |
| `font-family` | ○ | UD フォント |
| `data-figure-type` | ○ | 図の型 ID（`catalog --section archetypes`）。`audit` と `plan-docs` が偏りを数える |
| `data-audit-profile` | 推奨 | `icon-rich`（絵で見せる）／`diagram`（言葉で組み立てを見せる）／`ui-mock`（画面・スライドのモック）。フォルダ一括の `audit` でもファイルごとに適用される |
| `data-copy-register` | 推奨 | `business`／`technical`／`guide`／`creative`／`casual`／`off`。文脈に合う日本語表現の監査強さを切り替える（未指定時は全文脈共通ルールのみ） |
| `data-copy-allow` | 任意 | カンマ区切りの許容語（固有の業務語や物理的な器具など）。悪い例を引用する `<g>` や `<text>` には `data-copy-ignore="true"` を付けられる |

---

## サブコマンド

### 1. `audit` — SVG の品質ガード

```bash
python vector_figure_tool.py audit --input <svg-file-or-dir> [--profile icon-rich|diagram|ui-mock] [--copy-register auto|business|technical|guide|creative|casual|off] [--copy-allow 語1,語2] [--format text|json] [--strict]
```

- ファイルの `data-audit-profile` があればそれを使う（`--force-profile` で `--profile` に統一）。
- `--copy-register` は既定 `auto`（SVG の `data-copy-register` を採用し、未指定なら全文脈共通ルール `universal` のみ適用）。明示指定すると対象ファイルにそのレジスタを適用する。
- 個別閾値：`--max-chars`、`--max-label-chars`、`--min-visual-ratio`、`--min-visual-shapes`、`--min-font-size`、`--max-animations`、`--allow-motion`、`--exclude`、`--copy-allow`。

| プロファイル | 総文字数の目安上限 | 1 ラベルの上限 | 最小文字 | 向いている図 |
|---|---:|---:|---:|---|
| `icon-rich` | 200 | 18 | 11 | 絵で見せる図 |
| `diagram` | 420 | 30 | 10.5 | 言葉で組み立てを見せる図 |
| `ui-mock` | 550 | 36 | 9.5 | 画面・スライドのモック、一覧 |

**エラー（必ず直す）**：`xml_parse_error`、`invalid_root`、`missing_viewbox`、`invalid_viewbox`、`duplicate_id`、`broken_ref_id`、`broken_image_ref`、`forbidden_script`、`forbidden_event_handler`、`empty_file`

**警告（原則ゼロにする）**：`text_collision`（文字の重なり・詰まり）、`text_overflow`（はみ出し）、`small_font`、`heavy_stroke`（stroke-width 3 以上の線が多い）、`noisy_animation`、`missing_a11y`、`missing_font`、`unicode_emoji`

**警告（目安。意図があればプロファイルや属性で吸収）**：`too_many_chars`、`long_label`、`box_heavy`、`large_embedded_image`、`awkward_copy`（不自然な日本語表現・レジスタ不整合。物理的な器具や固有語は `data-copy-allow`、悪い例の引用パネルは `data-copy-ignore="true"` で明示）

**フォルダ全体の警告**：`low_variety`（同じ型が全体の 1/3 または 2 枚を超える）、`missing_figure_type`、`unknown_figure_type`

### 2. `plan-docs` — 文書の棚卸し

```bash
python vector_figure_tool.py plan-docs --input <docs-dir> [--target-lines-per-figure 60] [--format markdown|json]
```

- 文書ごとに：行数、見出し数、参照 SVG 数、リンク切れ、追加推奨枚数、**図の型の並び（登場順）**。
- 文書ごとの警告：同じ型が 3 枚以上（`low_variety`）、同じ型の連続（`same_type_in_a_row`）、型の未記入。

### 3. `preview` — PNG で目視確認

```bash
python vector_figure_tool.py preview --input <svg-file-or-dir> --out-dir <work-dir> [--sheet] [--width 960] [--scale 1] [--browser <path>]
```

- 各 SVG を PNG に（高さは viewBox の比率）。`--sheet` で全図を 2 列に並べた `_sheet.png`（型 ID つき）も作る。
- ブラウザは `--browser`、環境変数 `VFC_BROWSER`、OS ごとの既定の場所の順に探す。出力先の同名 PNG は作り直す（作業用フォルダを指定する）。
- 出力は JSON（`pngs`、`failed`、`sheet`）。失敗があれば終了コード 1。

### 4. `catalog` — 素材と ID の照会（任意）

```bash
python vector_figure_tool.py catalog --section archetypes|icons|themes|all --format markdown|json
```

図の型 ID（21 種）、純粋 SVG ピクトグラム（55 種、`eye` は廃止）、配色テーマ。

### 5. `layout` — 座標計算（任意）

```bash
python vector_figure_tool.py layout --type ring|ellipse|columns|grid|steps|lanes|radial|fan --count N --width 960 --height 440
```

円環の `safe_center_radius` なども返す。

### 6. `render` — 定型 SVG の生成（任意・量産用）

```bash
python vector_figure_tool.py render --spec <spec.json> --output <figure.svg> [--dry-run] [--force]
```

- 同じ形の部品（アイコン付きノード、凡例、ピルなど）をたくさん並べるときの補助。型や構図をこの部品に合わせる必要はない。
- spec のルートキー：`width`、`height`、`theme`、`title`、`subtitle`、`aria_label`、`figure_type`（→ `data-figure-type`）、`audit_profile`（→ `data-audit-profile`）、`copy_register`（→ `data-copy-register`）、`copy_allow`（→ `data-copy-allow`）、`motion`、`motion_reason`、`palette_overrides`、`defs_svg`、`elements`。
- `elements[].type`：`panel`、`ring_track`、`oval_track`、`timeline_bar`、`compare_rows`、`node`、`card`、`icon`、`image`、`flow`、`pill`、`steps`、`bars`、`skeleton`、`axis`、`legend`、`label`、`raw_svg`。
- 生成後に自動で `audit` を実行し、`--dry-run` で書き込まずに結果を見られる。既存ファイルは `--force` なしでは上書きしない。

---

## 出力・終了コード・安全性

- データは標準出力、エラーと進捗は標準エラー出力。UTF-8。
- 終了コード：`0` 正常、`1` エラー（`--strict` のときは警告でも 1）。
- `<script>` と `on*` 属性は拒否・検出する。ネットワークやシークレットにはアクセスしない（`preview` はローカルのブラウザでローカルファイルを開くだけ）。

## 検証コマンド

```bash
python <SKILL_DIR>/scripts/vector_figure_tool.py --help
python <SKILL_DIR>/scripts/vector_figure_tool.py catalog --section archetypes --format markdown
python <SKILL_DIR>/scripts/vector_figure_tool.py audit --input <assets-dir> --format text
python <SKILL_DIR>/scripts/vector_figure_tool.py plan-docs --input <docs-dir> --format markdown
python <SKILL_DIR>/scripts/vector_figure_tool.py preview --input <assets-dir> --out-dir <work-dir> --sheet
```
