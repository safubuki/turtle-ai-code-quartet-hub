# スクリプト入出力契約（`scripts/vector_figure_tool.py`）

## 目的

認知科学・情報デザインセオリー（静止画原則・具象ピクトグラム・時間軸比較・共通軸比較・正円サイクル余白・画像埋め込み）を決定論的な計算・生成・監査で支え、親しみやすく分かりやすい SVG ベクター図解を安定生産する。

## 採用パターンと 3 層境界

- **採用パターン**: パターン B（AI 設計 ＋ スクリプト実行型）＋ 決定論的品質監査
- **層 1（決定論コア・固定）**: `scripts/vector_figure_tool.py` — 55 種具象ピクトグラム＆6 テーマ照会、正円安全バッファ含む幾何座標計算、静止画既定・`timeline_bar`・`compare_rows`・`<image>` 埋め込み・上書き保護付き SVG 生成、XML/ID/文字過多/枠偏重/不要アニメ/**テキスト衝突・近接**/画像リンク切れの機械監査、Markdown 棚卸し
- **層 2（可変境界）**: CLI 引数（`--theme`, `--motion`, `--image-mode`, `--profile`, `--max-chars`, `--allow-motion`, `--max-animations`, `--target-lines-per-figure` 等）、中間設計 JSON（Figure Spec v2）、構造化監査レポート
- **層 3（確率論的判断・AI）**: 対象理解、表現型選定、NN/g ラベル隠しテスト・不気味モチーフ回避、画像生成 AI の環境判定とクォータ節約、図と重複しない深掘り本文執筆、既存資料スリム化、監査警告の解釈

## 対象スクリプト

`scripts/vector_figure_tool.py`（Python 3.10+ 標準ライブラリのみ・外部依存ゼロ・Windows / Linux 両対応）

---

## サブコマンドと CLI 引数

### 1. `catalog` — デザインシステム照会
- `--section {all,themes,icons,archetypes}`（既定: `all`）
- `--format {json,markdown}`（既定: `json`）
- ※ 単独目玉アイコン `eye` は不気味な印象を与えるため廃止済み（確認・観察には `magnifier` や `clipboard` を使用）

### 2. `layout` — 幾何座標の決定論的計算
- `--type {ring,ellipse,columns,grid,steps,lanes,radial,fan}`（必須。サイクル図は正円 `ring` を第一推奨）
- `--count <INT>`（既定: `4`）、`--width <FLOAT>`（既定: `960`）、`--height <FLOAT>`（既定: `440`、正円サイクルは `480` 推奨）
- `--margin-x`, `--margin-top`, `--margin-bottom`, `--gap`, `--rx`, `--ry`, `--start-angle`, `--cols`, `--in-count`, `--out-count`
- `ring` / `ellipse` は中央要素が外周ノードと衝突しない最大半径 **`safe_center_radius`** を併せて返す

### 3. `render` — 中間仕様 JSON（Figure Spec v2）→ SVG 生成
- `--spec <PATH>` / `--input <PATH>`（必須）
- `--output <PATH>`（任意、省略時は stdout）
- `--theme {cyan,lime,fuchsia,blue,amber,teal}`（任意）
- `--motion {auto,on,off}`（既定: `auto`＝JSON 既定 `false` の静止画原則）
- `--image-mode {auto,link,embed}`（既定: `auto`。Markdown `![]()` 埋め込み用途は `embed` 推奨）
- `--profile {icon-rich,diagram,ui-mock}`（既定: `icon-rich`）
- `--dry-run` / `--force` / `--verbose`

### 4. `audit` — SVG 品質監査
- `--input <PATH>`（必須：単体 `.svg` またはディレクトリ）
- `--profile {icon-rich,diagram,ui-mock}`（既定: `icon-rich`、`max_animations=0`）
- 個別閾値上書き: `--max-chars`, `--max-label-chars`, `--min-visual-ratio`, `--min-visual-shapes`, `--min-font-size`, `--max-animations`, `--allow-motion`
- `--exclude <CSV>`, `--format {text,json}`, `--strict`
- **主な検出コード**:
  - エラー: `xml_parse_error`, `invalid_root`, `missing_viewbox`, `invalid_viewbox`, `duplicate_id`, `broken_ref_id`, `broken_image_ref`, `forbidden_script`, `forbidden_event_handler`
  - 警告: `text_collision`（テキスト重なり・タイトル直下の詰まり）, `noisy_animation`, `too_many_chars`, `long_label`, `box_heavy`, `large_embedded_image`, `small_font`, `text_overflow`, `unicode_emoji`, `missing_a11y`, `missing_font`

### 5. `plan-docs` — Markdown 図解密度・リンク切れ棚卸し
- `--input <PATH>`（必須）、`--target-lines-per-figure <INT>`（既定: `60`）、`--exclude <CSV>`、`--format {json,markdown}`

---

## 中間仕様 JSON（Figure Spec v2）対応要素

ルートキー: `id_prefix`, `width`, `height`, `theme`, `title`, `subtitle`, `aria_label`, `motion`（既定 `false`）, `motion_reason`, `palette_overrides`, `defs_svg`, `elements`

対応する `elements[].type` 一覧：

- `panel`: `x, y, w, h, title?, tone?, highlight?, rx?, fill?, stroke?, opacity?`
- `ring_track`: `cx, cy, r (または rx, ry), arrows?, start_angle?, motion_dot?(既定 false), dur?`
- `oval_track`: `x1, x2, y1, y2, bend?, motion_dot?(既定 false), dur?`
- `timeline_bar`: 共通時間軸上の帯バー比較。`x?, y?, w?, label_col_w?, axis_labels:[start, mid, end], marker_ratio, row_h?, row_gap?, rows:[{title, sub?, examples?, tone?, divider_style?(solid|dashed), marker_badge?, segments:[{from, to, label, tone}]}]`
- `compare_rows`: 中央に共通カテゴリ軸を揃える左右対比。`x?, y?, w?, row_h?, gap?, axis_w?, left_tone?, right_tone?, rows:[{axis, left, right}]`
- `node`: `x, y, shape?(circle|rect|diamond), r?(または w, h), icon?, icon_scale?, icon_animate?, label?, label_pos?, sub?, badge?, badge_tone?, tone?, opacity?`
- `card`: `x, y, w, h, title?, sub?, sub_mono?, icon?, header_bar?, skeleton_lines?, tone?, opacity?`
- `icon`: `name, x, y, scale?, tone?, animate?, opacity?`
- `image`: `src, x, y, w, h, embed?(既定 false), clip_rx?, bg?, border?, border_width?, preserve_aspect_ratio?, opacity?`
- `flow`: `d (または x1, y1, x2, y2), tone?, stroke_width?, dashed?, dash_flow?(既定 false), arrow?, motion_dot?(既定 false)`
- `pill`, `steps`, `bars`, `skeleton`, `axis`, `legend`, `label`, `raw_svg`

---

## 出力・終了コード・安全性ポリシー

- データ本体は stdout、エラー・進捗は stderr。UTF-8（出力 LF）。終了コード `0`＝正常、`1`＝エラーまたは `--strict` 警告検出
- `--dry-run` は書き込みなし、`--force` なし既存ファイル保護、`<script>` / `on*` 拒否、ネットワーク・シークレットアクセスなし

## 検証コマンド

`<SKILL_DIR>` はこのスキルを配置したディレクトリ（`.agents/skills/vector-figure-creator`、`.claude/skills/vector-figure-creator` 等）に読み替えます：

```bash
python <SKILL_DIR>/scripts/vector_figure_tool.py --help
python <SKILL_DIR>/scripts/vector_figure_tool.py layout --type ring --count 4 --width 960 --height 480
python <SKILL_DIR>/scripts/vector_figure_tool.py render --spec <SKILL_DIR>/assets/example-spec.json --dry-run
python <SKILL_DIR>/scripts/vector_figure_tool.py audit --input <assets-dir> --profile icon-rich --strict
```
