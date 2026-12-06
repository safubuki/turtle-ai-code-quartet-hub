---
name: vector-figure-creator
description: 文字だらけの枠囲い図や視覚ノイズを避け、認知科学・情報デザインセオリー（ゲシュタルト・Mayer 4原則・NN/gアイコン認知・共通軸比較・正円サイクル）に基づき親しみやすく一瞬で伝わる静止画原則のベクター図解（SVG）を設計・生成・品質監査するスキル。情景に合う純粋SVGピクトグラムとキャラ向け画像生成AI埋め込みを環境とレートリミットに応じて使い分け、座標計算・標準SVG生成・衝突や不要アニメ監査・Markdown棚卸しを scripts/vector_figure_tool.py に委譲する。「ベクターゴー」「ベクターコ゚ー」「ベクター図を作成」「SVG図解を作成」「図解を作って」「イラスト図を作成」「分かりやすい図にして」「ドキュメントを図解化」「vector-figure-creator」「図を多めに説明」などで発火。
---

# Vector Figure Creator

## スキル読み込み通知

このスキルが読み込まれたら、必ず以下の通知をユーザーに表示してください：

> **Vector Figure Creator スキルを読み込みました**  
> 認知デザインのセオリー（静止画原則・具象ピクトグラム・共通軸比較・正円サイクル・十分な余白）に基づき、親しみやすく誰にでも一瞬で伝わるベクター図解を設計・生成・品質監査します（定型計算・生成・監査は `scripts/vector_figure_tool.py` で実行します）。

## 概要

このスキルは、単体の図解作成・新規ドキュメントの図多め解説・既存資料の図解リファクタリングにおいて、**「文字だらけ枠囲い」「無意味な動き」「意味不明・不気味なアイコン」「比較軸の欠落や文字の詰まり」「図と本文の重複」** を防ぎ、人間が直感的に認知しやすい SVG ベクター図解と相補的な解説を作るためのスキルです。

- **採用パターン**: **パターン B（AI 設計 ＋ スクリプト実行型）＋ 決定論的品質監査**
- **クロスプラットフォーム**: Python 標準ライブラリのみで動作し、外部パッケージや環境固有パスに依存しません。

## 役割分担（3 層分離）

| 層 | 担当 | 担う処理 |
|---|---|---|
| **層 3: 判断・設計・執筆（確率論）** | AI（自然言語） | 対象・ワークスペースの理解、最適な表現型（時間軸バー／共通軸比較／正円サイクル／配線フロー等）の選定、NN/g 具象メタファー判定（違和感・不気味アイコン排除）、画像生成 AI の環境判定とクォータ節約、図と重複しない深掘り本文の執筆、既存資料の不要説明整理、監査警告の解釈 |
| **層 2: 可変境界（引数・中間データ）** | CLI 引数 / 中間仕様 JSON（Figure Spec） | テーマ配色（`--theme`）、動きの例外許可（`--motion`, `motion_reason`, `--allow-motion`）、画像参照方式（`--image-mode`）、監査閾値（`--profile`, `--max-chars` 等）、中間設計 JSON、構造化監査レポート |
| **層 1: 決定論コア（固定）** | `scripts/vector_figure_tool.py` | 55 種ピクトグラム＆6 テーマ照会（`catalog`）、正円サイクル安全バッファ含む幾何座標計算（`layout`）、静止画既定・時間軸バー（`timeline_bar`）・共通軸比較（`compare_rows`）・`<image>` 埋め込み・上書き保護付き SVG 生成（`render`）、文字過多・枠偏重・不要アニメ・**テキスト衝突/近接**・画像リンク切れの機械監査（`audit`）、Markdown 図解棚卸し（`plan-docs`） |

## 認知科学に基づく 8 つの設計鉄則

理論的背景と具体チェックリストは [references/visual-design-guide.md](references/visual-design-guide.md) を参照してください。

1. **静止画を原則とし、無意味な動きは付けない（Mayer 一貫性原則）**:  
   静止画で伝わるなら動かさない（既定 `motion: false`）。矢印が流れる・時計や歯車が回るだけの装飾アニメは視覚ノイズになるため禁止。状態変化・段階展開・連動切替など「動き自体に必須の説明価値がある時」だけ `motion: true`＋`motion_reason` で使う。
2. **「具象メタファー」優先＆不気味なアイコン禁止（NN/g アイコン認知セオリー）**:  
   - **ラベル隠しテスト（Out-of-Context Test）**: ラベルを隠してアイコン単体を見たとき、対象（工場・お店・冷蔵庫・お皿等）が連想できない抽象流用（例：傷みやすい→盾、長持ち→星、工場→歯車）は禁止。
   - **親しみやすさの死守**: 単独の目玉（`eye` は廃止済み）など身体器官のクローズアップで不気味な印象を与えるモチーフは使わない（確認・見極めは虫めがね `magnifier` 等を使う）。
3. **無理に矢印フローへ当てはめず、目的に合う表現型を選ぶ（Tufte & 構造適合）**:  
   - 期間・期限・しきい値の差 → 矢印フローではなく **共通時間軸バー比較（`timeline_bar`）**
   - A vs B の特徴対比 → 無題タイルではなく **共通カテゴリ軸比較（`compare_rows`）**
   - 均等な 3〜6 ステップの循環 → 潰れた楕円ではなく **正円サイクル（`ring` / `rx == ry`）**
4. **「削りすぎ」を防ぎ、比較の軸（何の話か）は必ず示す（空間近接原則）**:  
   図の文字は 1 枚 **20〜180 文字**・各ラベル **2〜8 文字** に絞るが、**「甲羅の形」「足の形」「食べ物」といった比較の軸（カテゴリ名）まで削らない**。一目で何か分からない謎の手描き記号も描かない。
5. **余白（ホワイトスペース）とシリーズ統一感を守る（ゲシュタルト原則）**:  
   タイトル直下やサイクル中央と外周ノードの間には十分な安全余白を取り、`audit` の `text_collision`（重なり・過密近接検出）を必ず 0 件にする。同一ドキュメント内では色・外枠・線幅のテイストを統一する。
6. **純粋 SVG ピクトグラムと画像生成 AI を環境・クォータに応じて使い分ける**:  
   - 構造・流れ・グラフ・単純記号 → **純粋 SVG**（クォータ消費ゼロ）。
   - キャラクター・生き物・料理など複雑な曲線が要る主役 → 画像生成が使える環境（Antigravity 等）なら **代表カットを 1〜2 枚だけ生成して `<image>`（Markdown 埋め込み前提なら Base64 `embed: true`）で複数図に使い回す**（レートリミット注意・3 枚以上は事前確認）。Claude Code 等の非対応環境ではミニマル記号で表現するかユーザー提供画像を案内する。
7. **図と本文で同じことを繰り返さない（Mayer 冗長性原則）**:  
   図で既に示した内容を直下の表や箇条書きで書き写さない。本文では「なぜそう起きるか（背景・構造要因）」「放置するとどうなるか（影響）」「落とし穴・例外・具体的なコツ」を深掘りする。
8. **既存ドキュメントへの図追加時は不要・重複部分を整理する**:  
   新しい図で一目瞭然になった重複文章・同じ内容のまとめ表・分かりにくい旧図はスリム化する（大幅削除時は事前確認）。

## 実行環境

実行前に Python ランタイムを確認します（Windows では `python3` がストアエイリアスになることがあるため `python` / `py -3` の順で確認します）：

```bash
# Windows
python --version
py -3 --version

# Linux (Ubuntu) / macOS
python3 --version
python --version
```

Python が見つからない場合は勝手にインストールせず、ユーザーへ選択式で確認します：

1. Python をインストールしてからスクリプトを実行する（Windows: `winget install Python.Python.3` / Ubuntu: `sudo apt update && sudo apt install python3`）
2. 今回は実行を見送り、環境準備後に再実行する
3. 小規模な 1 枚の図のみ、[references/visual-design-guide.md](references/visual-design-guide.md) のルールに従って AI が直接 SVG を執筆する（座標・XML・衝突チェックは手動確認の注意付き）

## 手順

> **ポータブルなパス解決**: 以下の `<SKILL_DIR>` は、この `SKILL.md` が置かれているディレクトリ（例: `.agents/skills/vector-figure-creator`、`.claude/skills/vector-figure-creator`、`.github/skills/vector-figure-creator`、グローバル配置の `~/.claude/skills/vector-figure-creator` 等）に読み替えて実行してください。

### Step 1: 対象把握・表現型選定・画像生成の要否判定

1. 対象ワークスペースや既存資料を読み取り、各見出しに対して **最適な表現型（`timeline_bar` / `compare_rows` / 正円 `ring` / 配線 `lanes` 等）** を決めます。既存資料がある場合は `plan-docs` で棚卸しします。

   ```bash
   python <SKILL_DIR>/scripts/vector_figure_tool.py plan-docs --input <docs-dir> --target-lines-per-figure 50 --format markdown
   ```

2. 生き物やキャラクター等が必要な場合のみ、環境で画像生成が使えるかを確認し、最小限（1〜2 枚）の代表カット生成を計画します。新規まとめは専用フォルダ（`<topic>/README.md` と `<topic>/assets/*.svg`）に整理します。

### Step 2: ピクトグラム照会と幾何座標（安全余白含む）の決定論的計算

`catalog` で情景に合う具象ピクトグラム（55 種）を確認し、`layout` で座標を計算します（サイクル図は正円 `ring` を使い、出力される `safe_center_radius` 内に中央要素を収めます）。

```bash
python <SKILL_DIR>/scripts/vector_figure_tool.py catalog --section icons --format markdown
python <SKILL_DIR>/scripts/vector_figure_tool.py layout --type ring --count 4 --width 960 --height 480
```

### Step 3: 中間設計 JSON（Figure Spec）を作成し、ドライランで確認する

[references/script-contract.md](references/script-contract.md) と [assets/example-spec.json](assets/example-spec.json) に従い、**既定は静止画（`motion: false`）** で中間設計 JSON を作成し、`--dry-run` で自動監査（衝突・文字過多・不要アニメ等）を確認します：

```bash
python <SKILL_DIR>/scripts/vector_figure_tool.py render --spec <spec.json> --output <assets/figure.svg> --dry-run
```

### Step 4: 本実行して SVG を生成する

ドライランでエラー・警告がゼロであることを確認し、`--dry-run` を外して出力します（既存ファイルの上書きが必要な場合のみ確認のうえ `--force` を付けます）：

```bash
python <SKILL_DIR>/scripts/vector_figure_tool.py render --spec <spec.json> --output <assets/figure.svg>
```

### Step 5: 厳格品質監査（`audit`）と本文の非重複チェック

生成した SVG フォルダ全体を `audit` にかけ、特に `text_collision`・`noisy_animation`・`too_many_chars`・`box_heavy` がゼロであることを確認します：

```bash
python <SKILL_DIR>/scripts/vector_figure_tool.py audit --input <assets-dir> --profile icon-rich --format text
```

主な警告コードと改善アクション：

| 警告コード | 意味 | AI の改善アクション |
|---|---|---|
| `text_collision` | テキスト同士の重なり・過密近接（タイトル直下の詰まり含む） | キャンバス高さや正円半径・余白を広げ、中央要素を `safe_center_radius` 内に収める |
| `noisy_animation` | 静止画原則に反するアニメーションがある | 装飾アニメを削除する。必須の動きなら `motion_reason` 明記＋ `--allow-motion` |
| `too_many_chars` / `long_label` | 文字過多・文章ラベル化 | 説明を本文・`aria-label` へ移し、図内は 2〜8 文字に圧縮する（ただし比較軸は残す） |
| `box_heavy` | 四角枠ばかりで視覚表現が乏しい | `timeline_bar`・`compare_rows`・情景ピクトグラム・`image` 要素を活用する |
| `broken_image_ref`（エラー） | `<image>` 参照先不在 | パス修正、または Markdown 埋め込み向けに `--image-mode embed` を使用する |
| `text_overflow` / `small_font` | はみ出し・極小文字 | ラベル短縮・座標見直し・`11px` 以上へ引き上げる |

最後に本文を読み直し、**「図の書き写し表や重複説明がないか」「背景・理由・影響・具体策を深掘りできているか」** を確認して完了します。

## 失敗時の確認ポイント

- 終了コードが `0` 以外の場合は標準エラー出力（stderr）の原因（廃止済み `eye` 等、未定義アイコン、画像ファイル不在、XML/ID エラー）を確認する
- 既存ファイル保護で停止した場合は、別名にするかユーザー確認のうえ `--force` を付ける
- Markdown から SVG を参照した場合は `plan-docs` を再実行し、`broken_svgs` が `0` であることを確認する

## スクリプト更新・見直し条件

- よく使う構造パターンや情景ピクトグラムを `raw_svg` で 2 回以上繰り返し描いたとき → `scripts/vector_figure_tool.py` の標準要素・ピクトグラムへ昇格する
- 案件ごとの配色・画像埋め込み方式・監査閾値を変えたいとき → スクリプト本体を書き換えず CLI 引数・`palette_overrides` で吸収する
- 特定の 1 枚だけ特殊な曲線イラストが必要なとき → スクリプトへ無理に描画コードを増やさず、画像生成 AI（利用可能時）＋ `image` 要素で対応する

## 参照

- [scripts/vector_figure_tool.py](scripts/vector_figure_tool.py) — 55 種ピクトグラム・幾何計算・`timeline_bar` / `compare_rows` / `image` 生成・衝突＆不要アニメ監査・Markdown 棚卸し
- [references/visual-design-guide.md](references/visual-design-guide.md) — 認知科学 4 大セオリー（NN/g・Mayer・ゲシュタルト・Tufte）、正円サイクル・共通軸比較・画像生成使い分け・非重複ルール
- [references/script-contract.md](references/script-contract.md) — CLI 引数・Figure Spec v2 スキーマ・全監査コード・検証コマンド
- [assets/example-spec.json](assets/example-spec.json) — 正円サイクル・静止画原則に準拠した中間設計 JSON サンプル
