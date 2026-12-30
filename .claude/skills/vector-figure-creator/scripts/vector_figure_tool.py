#!/usr/bin/env python3
"""ベクター図解の「ガード」と「補助」のツール。図そのものは AI が SVG を直接描く。

Windows と Linux（Ubuntu）・macOS で追加依存なしに動くよう、Python 標準ライブラリのみで構成しています。

役割:
  - ガード（必ず使う）: 壊れた SVG・文字の重なりやはみ出し・極小文字・太すぎる線・不要なアニメ・
    リンク切れ画像・図の型の偏りを機械的に見つける（audit / plan-docs）。PNG にして目で確かめる（preview）
  - 補助（必要なときだけ）: アイコン素材と配色の照会（catalog）、座標計算（layout）、
    同じ形の部品を量産するときの定型生成（render）。図の型や構図をこのツールの部品に合わせる必要はない

サブコマンド:
  audit      SVG 単体またはフォルダを監査（data-audit-profile・data-figure-type を読む）
  plan-docs  Markdown を走査し、図の密度・リンク切れ・文書ごとの図の型の偏りと連続を棚卸し
  preview    ローカルの Chrome / Edge で PNG と一覧シートを作る
  catalog    図の型 ID（data-figure-type）・純粋 SVG ピクトグラム・配色の一覧
  layout     円環・グリッド・レーンなどの座標計算（任意）
  render     中間設計 JSON から定型の SVG を生成（任意。量産用の補助）
"""

from __future__ import annotations

import argparse
import base64
import json
import math
import os
import re
import shutil
import subprocess
import sys
import tempfile
import xml.etree.ElementTree as ET
from dataclasses import asdict, dataclass, field
from pathlib import Path
from typing import Any


# =====================================================================
# デザインシステム定数
# =====================================================================

UD_FONT = "BIZ UDPGothic, Yu Gothic UI, sans-serif"
MONO_FONT = "Consolas, monospace"

DEFAULT_WIDTH = 960
DEFAULT_HEIGHT = 440

IMAGE_MIME_TYPES: dict[str, str] = {
    ".png": "image/png",
    ".jpg": "image/jpeg",
    ".jpeg": "image/jpeg",
    ".webp": "image/webp",
    ".gif": "image/gif",
    ".svg": "image/svg+xml",
}

MAX_RECOMMENDED_EMBED_BYTES = 350 * 1024  # 350KB 超の埋め込み画像は軽量化・相対リンク推奨

THEMES: dict[str, dict[str, str]] = {
    "cyan": {
        "label": "シアン（仕組み・ループ・運用・システム）",
        "bg_start": "#f8fafc",
        "bg_end": "#ecfeff",
        "accent": "#0e7490",
        "accent_soft": "#ecfeff",
        "accent_mid": "#a5f3fc",
        "accent_bright": "#22d3ee",
        "secondary": "#9d174d",
        "secondary_soft": "#fdf2f8",
        "secondary_mid": "#f9a8d4",
        "ink": "#0f172a",
        "text": "#334155",
        "muted": "#64748b",
        "border": "#cbd5e1",
    },
    "lime": {
        "label": "ライム（知識・くらし・整理・持続可能性）",
        "bg_start": "#f8fafc",
        "bg_end": "#f7fee7",
        "accent": "#4d7c0f",
        "accent_soft": "#f7fee7",
        "accent_mid": "#d9f99d",
        "accent_bright": "#a3e635",
        "secondary": "#b45309",
        "secondary_soft": "#fffbeb",
        "secondary_mid": "#fcd34d",
        "ink": "#0f172a",
        "text": "#334155",
        "muted": "#64748b",
        "border": "#cbd5e1",
    },
    "fuchsia": {
        "label": "フクシア（可視化・思考・カタログ・構造）",
        "bg_start": "#f8fafc",
        "bg_end": "#fdf4ff",
        "accent": "#a21caf",
        "accent_soft": "#fdf4ff",
        "accent_mid": "#f0abfc",
        "accent_bright": "#e879f9",
        "secondary": "#ea580c",
        "secondary_soft": "#fff7ed",
        "secondary_mid": "#fdba74",
        "ink": "#0f172a",
        "text": "#334155",
        "muted": "#64748b",
        "border": "#cbd5e1",
    },
    "blue": {
        "label": "ブルー（構成・アーキテクチャ・アプリ）",
        "bg_start": "#f8fafc",
        "bg_end": "#eff6ff",
        "accent": "#1d4ed8",
        "accent_soft": "#eff6ff",
        "accent_mid": "#bfdbfe",
        "accent_bright": "#60a5fa",
        "secondary": "#059669",
        "secondary_soft": "#ecfdf5",
        "secondary_mid": "#6ee7b7",
        "ink": "#0f172a",
        "text": "#334155",
        "muted": "#64748b",
        "border": "#cbd5e1",
    },
    "amber": {
        "label": "アンバー（手順・成長・業務・ドキュメント）",
        "bg_start": "#f8fafc",
        "bg_end": "#fffbeb",
        "accent": "#b45309",
        "accent_soft": "#fffbeb",
        "accent_mid": "#fde68a",
        "accent_bright": "#f59e0b",
        "secondary": "#0f766e",
        "secondary_soft": "#f0fdfa",
        "secondary_mid": "#99f6e4",
        "ink": "#0f172a",
        "text": "#334155",
        "muted": "#64748b",
        "border": "#cbd5e1",
    },
    "teal": {
        "label": "ティール（並列・隔離・開発・自然）",
        "bg_start": "#f8fafc",
        "bg_end": "#f0fdfa",
        "accent": "#0f766e",
        "accent_soft": "#f0fdfa",
        "accent_mid": "#99f6e4",
        "accent_bright": "#2dd4bf",
        "secondary": "#4f46e5",
        "secondary_soft": "#eef2ff",
        "secondary_mid": "#a5b4fc",
        "ink": "#0f172a",
        "text": "#334155",
        "muted": "#64748b",
        "border": "#cbd5e1",
    },
}

SEMANTIC_TONES: dict[str, dict[str, str]] = {
    "ok": {"stroke": "#15803d", "fill": "#dcfce7", "text": "#166534"},
    "danger": {"stroke": "#dc2626", "fill": "#fee2e2", "text": "#991b1b"},
    "crimson": {"stroke": "#be123c", "fill": "#fff1f2", "text": "#9f1239"},
    "warn": {"stroke": "#d97706", "fill": "#fef3c7", "text": "#92400e"},
    "human": {"stroke": "#9d174d", "fill": "#fdf2f8", "text": "#831843"},
    "info": {"stroke": "#1d4ed8", "fill": "#eff6ff", "text": "#1e3a8a"},
    "purple": {"stroke": "#6d28d9", "fill": "#f5f3ff", "text": "#4c1d95"},
    "neutral": {"stroke": "#334155", "fill": "#ffffff", "text": "#0f172a"},
    "muted": {"stroke": "#94a3b8", "fill": "#f8fafc", "text": "#475569"},
}

# 図の型（figure type）。SVG ルートの data-figure-type に書き、audit / plan-docs が偏りを数える。
# 型の選び方・描き方は references/figure-patterns.md（自然言語）が正本。ここは ID と一言説明だけを持つ。
ARCHETYPES: list[dict[str, str]] = [
    {"id": "scene", "name": "情景イラスト", "best_for": "人・物・場所で状況や役割を一目で見せる（発表の場面、作業の様子）"},
    {"id": "mock-screen", "name": "実物モック（画面・スライド・帳票）", "best_for": "画面構成・スライドの作り方・UI を本物らしく見せる"},
    {"id": "before-after", "name": "悪い例／良い例", "best_for": "同じ題材の 2 つの姿を並べ、直し方を見せる"},
    {"id": "anatomy-callout", "name": "解剖図（実物＋引き出し線）", "best_for": "1 つの実物の各部の役割・ルールを説明する"},
    {"id": "branch-flow", "name": "分かれ道", "best_for": "1 つの起点から NG / OK など結果の違う道に分かれる"},
    {"id": "pipeline", "name": "配線・流れ", "best_for": "入力 → 処理 → 出力、関所、複数経路の合流"},
    {"id": "sequence", "name": "手順・コマ送り", "best_for": "順番に起きることを、同じ画面の変化として並べる"},
    {"id": "swimlane-timeline", "name": "時間軸とレーン", "best_for": "時間そのものが論点のとき（ずれ・重なり・期間）"},
    {"id": "bar-compare", "name": "量の比較（棒）", "best_for": "長さ・回数・時間などの量を 1 本の共通の目盛りで比べる"},
    {"id": "meter-scale", "name": "メーター・ものさし", "best_for": "範囲・しきい値・良い／悪いの目安ゾーンを見せる"},
    {"id": "matrix-2axis", "name": "2 軸マップ", "best_for": "2 つの観点で 4 つに分ける、位置で比べる"},
    {"id": "table-analogy", "name": "対応表・たとえ表", "best_for": "仕組みと身近なものの対応、項目ごとの比較"},
    {"id": "hub-spoke", "name": "中心と放射", "best_for": "1 つの原因から複数の効果、1 つの元から複数の行き先"},
    {"id": "cycle", "name": "循環", "best_for": "本当に回り続ける内容だけ（回らないものに使わない）"},
    {"id": "ladder-steps", "name": "はしご・段階", "best_for": "強さ・成熟度・段階が上がっていくこと"},
    {"id": "layers-stack", "name": "重ね合わせ・階層", "best_for": "透明シートの重なり、積み木の層、優先順"},
    {"id": "catalog-grid", "name": "型の一覧（小さな複製）", "best_for": "同じ枠の中で種類違いを並べる（スライドの型、グラフの種類）"},
    {"id": "storyboard", "name": "絵コンテ・サムネイル列", "best_for": "全体の構成を縮小版の並びで一度に見せる"},
    {"id": "zoom-panels", "name": "全体 → 拡大のコマ", "best_for": "全体から絞って詳細へ、の見方の順"},
    {"id": "checklist-sheet", "name": "チェックシート・早見表", "best_for": "確かめることを時期や場面ごとに一覧で渡す"},
    {"id": "tree-network", "name": "木・つながり", "best_for": "階層、部品構成、ノードのつながり"},
]

# 四角形そのものが表現の中身になる図の型（box_heavy を問わない）
RECT_NATIVE_TYPES = {"bar-compare", "storyboard", "catalog-grid", "mock-screen", "table-analogy", "checklist-sheet"}

AUDIT_PROFILES: dict[str, dict[str, float]] = {
    "icon-rich": {
        "max_chars": 200,
        "max_label_chars": 18,
        "min_visual_ratio": 0.5,
        "min_visual_shapes": 4,
        "min_font_size": 11.0,
        "max_animations": 0,
    },
    "diagram": {
        "max_chars": 420,
        "max_label_chars": 30,
        "min_visual_ratio": 0.25,
        "min_visual_shapes": 2,
        "min_font_size": 10.5,
        "max_animations": 0,
    },
    "ui-mock": {
        "max_chars": 550,
        "max_label_chars": 36,
        "min_visual_ratio": 0.1,
        "min_visual_shapes": 1,
        "min_font_size": 9.5,
        "max_animations": 0,
    },
}

EMOJI_RE = re.compile(
    "["
    "\U0001F300-\U0001F9FF"
    "\U0001FA70-\U0001FAFF"
    "\U00002600-\U000026FF"
    "\U00002700-\U000027BF"
    "]"
)

COPY_REGISTERS = ("auto", "business", "technical", "guide", "creative", "casual", "off")
EXPLICIT_COPY_REGISTERS = {"business", "technical", "guide", "creative", "casual", "off"}
JAPANESE_CHAR_RE = re.compile(r"[\u3040-\u30ff\u3400-\u9fff]")
PHYSICAL_TOOL_CONTEXT_RE = re.compile(
    r"治具|工具|器具|調理|料理|大工|工作|掃除|園芸|キャンプ|スポーツ|楽器|文具|画材|物理|キッチン|台所|農具|道具箱|手道具"
)
UNIVERSAL_COPY_REGS = frozenset({"universal", "business", "technical", "guide", "creative", "casual"})
PRO_GUIDE_COPY_REGS = frozenset({"business", "technical", "guide"})
PRO_ONLY_COPY_REGS = frozenset({"business", "technical"})


@dataclass(frozen=True)
class CopyRule:
    rule_id: str
    pattern: re.Pattern[str]
    registers: frozenset[str]
    suggestion: str
    physical_tool_guard: bool = False


COPY_RULES: tuple[CopyRule, ...] = (
    # --- Tier 1: 全文脈で不自然な日本語・モデル固有の言い回し ---
    CopyRule("ai-decrease", re.compile(r"AIの減り方"), UNIVERSAL_COPY_REGS, "「AIによる削減率」「AI導入の削減効果」など主語と対象を明示"),
    CopyRule("vague-decrease", re.compile(r"そこで減る"), UNIVERSAL_COPY_REGS, "「作業削減率」「この工程の削減率」など対象を明示"),
    CopyRule("input-answer", re.compile(r"(?:人数|金額|外注費|単価|時間|工数|件数|割合|数値|数字|価格|予算|費用|条件)を答える"), UNIVERSAL_COPY_REGS, "「〜を入力」「〜を指定」へ言い換え"),
    CopyRule("number-place", re.compile(r"(?:数字|数値|単価|割合|上限|下限|値)を置く"), UNIVERSAL_COPY_REGS, "「〜を設定」「〜を入力」へ言い換え"),
    CopyRule("feature-add", re.compile(r"足す機能|機能を足すと|機能を足す"), UNIVERSAL_COPY_REGS, "「追加機能」「機能追加後」へ言い換え"),
    CopyRule("vendor-dougu", re.compile(r"道具を売る会社|道具を作る会社|道具の会社"), UNIVERSAL_COPY_REGS, "「ベンダー」「ツール提供元」「メーカー」など定着した語へ"),
    CopyRule("print-suru", re.compile(r"(?:試作|立体|部品|モデル)を刷る"), UNIVERSAL_COPY_REGS, "「3Dプリント」「試作出力」「造形」へ言い換え"),
    CopyRule("ui-deru", re.compile(r"開くと出る|押すと出る|文で出ます|数字で出ます|表で出ます"), UNIVERSAL_COPY_REGS, "「展開で表示」「クリックで表示」「文章で表示」へ言い換え"),
    CopyRule("lead-time-watasu", re.compile(r"渡すまで(?:の時間|の日数|にかかる)"), UNIVERSAL_COPY_REGS, "「完了まで」「納品まで」「リードタイム」へ言い換え"),
    CopyRule("collision-butsukaru", re.compile(r"ぶつかる(?:所|ところ|場所)"), UNIVERSAL_COPY_REGS, "「干渉箇所」「衝突箇所」「競合箇所」へ言い換え"),
    CopyRule(
        "abstract-tokoro",
        re.compile(
            r"(?:変わった|変わる|分からない|わからない|ねらう|狙う|空いている|空いた|困っている|困った|"
            r"つまずく|重なる|違う|異なる|大事な|重要な|良い|いい|悪い|気になる|見直す|直す|変える|"
            r"削る|減る|増える|残る|詰まる|迷う|足りない|欠けている|抜けている)所"
        ),
        UNIVERSAL_COPY_REGS,
        "抽象的な「所」は「箇所」「点」またはひらがなの「ところ」へ",
    ),
    CopyRule("hiragana-kaeru", re.compile(r"(?:書き|置き|言い|作り|組み|入れ|切り|差し|取り|読み|見)かえ(?:る|て|た|ます|られ|ず|ない|よう)"), UNIVERSAL_COPY_REGS, "「書き換える」「置き換える」「切り替える」など一般的な漢字表記へ"),
    CopyRule("noun-phrase-comma", re.compile(r"(?:あたり|ごと|につき)の、(?:\d+(?:か月|ヶ月|週間|日|年|回|件|人|つ|枚|本)?|[一二三四五六七八九十]+(?:か月|ヶ月|週間|日|年|回|件|人)?)"), UNIVERSAL_COPY_REGS, "短い名詞句内の不要な読点を省く（例：「1人あたりの月間時間」）"),
    CopyRule("hollow-cliche", re.compile(r"革新的なソリューション|未来を切り拓く|次世代の.{0,12}体験|シームレスな体験"), UNIVERSAL_COPY_REGS, "空虚な宣伝表現を避け、具体的な仕組みや数値で示す"),
    # --- Tier 2a: guide / business / technical ---
    CopyRule("ai-tanomu", re.compile(r"(?:AI|チャット|モデル|ボット|ツール|言葉|文章|自然言語)(?:に|で|へ)頼む"), PRO_GUIDE_COPY_REGS, "「AIに指示」「自然言語で指示」「AIに任せる」へ言い換え"),
    CopyRule("owner-mochinushi", re.compile(r"持ち主"), PRO_GUIDE_COPY_REGS, "「オーナー」「管理担当」「担当者」へ言い換え"),
    CopyRule("profit-moukeru-chikara", re.compile(r"もうける力"), PRO_GUIDE_COPY_REGS, "「収益力」「利益を生む力」へ言い換え"),
    # --- Tier 2b: business / technical ---
    CopyRule("tool-as-dougu", re.compile(r"道具(?!を売る会社|を作る会社|の会社)"), PRO_ONLY_COPY_REGS, "ソフト・製品なら「ツール」「製品」（物理的な器具なら data-copy-allow で許容可）", physical_tool_guard=True),
    CopyRule("label-as-fuda", re.compile(r"(?:^札$|(?<=[のをにではが])札(?=[をにでがはと、。]|$)|札(?:付け|つけ|分け))"), PRO_ONLY_COPY_REGS, "「ラベル」「タグ」「バッジ」へ言い換え"),
    CopyRule("certainty-tashikasa", re.compile(r"確かさ"), PRO_ONLY_COPY_REGS, "「確度」「検証状況」「信頼度」へ言い換え"),
    CopyRule("profit-mouke", re.compile(r"もうけ(?!る力)(?:る|を|が|は|の)"), PRO_ONLY_COPY_REGS, "「収益」「利益」「粗利」へ言い換え"),
    CopyRule("reply-henji", re.compile(r"(?:客|顧客|お客様|取引先|相手|ユーザー|問い合わせ|問合せ|メール|チャット)(?:への|からの|に)?返事"), PRO_ONLY_COPY_REGS, "「回答」「返信」「応答」へ言い換え"),
    CopyRule("excessive-hiragana", re.compile(r"(?:(?:^|[\s、。「（(【・はがをにでと])だれ(?:が|も|でも|か|に|の)|くり返し|くりかえし|めざす|めざし|ふだん)"), PRO_ONLY_COPY_REGS, "業務・技術文脈では一般的な漢字表記（誰／繰り返し／目指す／普段）へ"),
    CopyRule("casual-ending", re.compile(r"やってみよう|みてみよう|してみよう"), PRO_ONLY_COPY_REGS, "「試す」「確認する」「検証する」など文脈に合う表現へ"),
)


def parse_copy_allow(raw: str | list[str] | None) -> set[str]:
    if not raw:
        return set()
    if isinstance(raw, list):
        return {str(part).strip() for part in raw if str(part).strip()}
    return {part.strip() for part in str(raw).split(",") if part.strip()}


def _is_copy_allowlisted(matched: str, allow_words: set[str]) -> bool:
    for word in allow_words:
        if word and (word == matched or word in matched or matched in word):
            return True
    return False


def check_svg_copy(texts: list[str], register: str, allow_words: set[str]) -> list[dict[str, str]]:
    """抽出済みの SVG テキスト群から、文脈に照らして不自然な日本語表現候補を検出する。"""

    if register == "off":
        return []
    hits: list[dict[str, str]] = []
    seen: set[tuple[str, str]] = set()
    for text in texts:
        if not JAPANESE_CHAR_RE.search(text):
            continue
        for rule in COPY_RULES:
            if register not in rule.registers:
                continue
            for match in rule.pattern.finditer(text):
                matched = match.group(0).strip()
                if not matched or _is_copy_allowlisted(matched, allow_words):
                    continue
                if rule.physical_tool_guard and PHYSICAL_TOOL_CONTEXT_RE.search(text):
                    continue
                key = (rule.rule_id, matched)
                if key in seen:
                    continue
                seen.add(key)
                hits.append({"rule": rule.rule_id, "matched": matched, "suggestion": rule.suggestion})
    return hits

XML_ESCAPES = {"&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&apos;"}


def configure_stdio() -> None:
    """Windows コンソール等でも UTF-8 出力で失敗しないよう標準入出力を整える。"""

    for stream in (sys.stdout, sys.stderr):
        if hasattr(stream, "reconfigure"):
            try:
                stream.reconfigure(encoding="utf-8", errors="replace")
            except OSError:
                pass


def esc(value: Any) -> str:
    """XML / SVG 属性・テキスト用に特殊文字をエスケープする。"""

    return "".join(XML_ESCAPES.get(ch, ch) for ch in str(value))


def est_text_width(text: str, font_size: float) -> float:
    """半角と全角を区別して SVG テキストの描画幅（px）を概算する。"""

    total = 0.0
    for ch in str(text):
        total += font_size * (0.56 if ord(ch) < 128 else 1.02)
    return total


def fmt_num(value: float) -> str:
    """不要な小数ゼロを省いた見やすい数値文字列を返す。"""

    rounded = round(float(value), 2)
    if abs(rounded - round(rounded)) < 1e-6:
        return str(int(round(rounded)))
    return f"{rounded:.2f}".rstrip("0").rstrip(".")


def resolve_tone(tone: str | None, theme: dict[str, str]) -> dict[str, str]:
    """トーン名または色コードから描画色辞書を解決する。"""

    key = (tone or "accent").strip().lower()
    if key == "accent":
        return {"stroke": theme["accent"], "fill": theme["accent_soft"], "text": theme["accent"]}
    if key == "secondary":
        return {"stroke": theme["secondary"], "fill": theme["secondary_soft"], "text": theme["secondary"]}
    if key in SEMANTIC_TONES:
        return dict(SEMANTIC_TONES[key])
    if key.startswith("#"):
        return {"stroke": key, "fill": "#ffffff", "text": key}
    return {"stroke": theme["accent"], "fill": theme["accent_soft"], "text": theme["accent"]}


# =====================================================================
# 純粋 SVG ピクトグラム庫（56種・中心 (0,0) / 標準約 48x48 座標系）
# =====================================================================

ICON_DESCRIPTIONS: dict[str, str] = {
    # --- 施設・現場・くらし・物流・食品・環境（情景に合うピクトグラム） ---
    "factory": "のこぎり屋根と煙突の工場（製造・生産・加工）",
    "store": "ひさし付きのお店・スーパー（販売・小売・飲食店）",
    "home": "屋根と窓のある家（家庭・くらし・自宅）",
    "building": "オフィス・ビル（会社・職場・組織）",
    "truck": "配送トラック（輸送・物流・納品）",
    "cart": "買い物カート（購入・買い物・注文）",
    "package": "梱包された箱（商品・納品物・在庫・未開封）",
    "fridge": "2ドア冷蔵庫（冷蔵保存・食品ストック）",
    "plate": "お皿とフォーク・ナイフ（食事・外食・食べ残し）",
    "knife": "包丁（調理・下ごしらえ・カット・皮むき）",
    "trash": "ゴミ箱（廃棄・ごみ・処分）",
    "leaf": "葉っぱ・新芽（自然・食材・エコ・持続可能性）",
    "globe": "地球（環境・CO2・世界規模・クラウド全体）",
    "money": "コイン・お金（コスト・食費・予算・節約）",
    "megaphone": "拡声器（周知・共有・啓発・お知らせ）",
    "sun": "太陽（エネルギー・日光・暖かさ・晴れ）",
    # --- 人・AI ---
    "robot": "アンテナ付きAIロボット（ダーク顔・親しみやすい表情）",
    "robot_light": "白顔・スレート枠のAIロボット",
    "person": "丸頭と肩の優しい人物シルエット",
    "team": "複数人・利用者グループ",
    # --- 文書・データ・IT・開発 ---
    "doc": "スケルトン横線つきの文書（長文回避に最適）",
    "card": "色帯ヘッダー＋スケルトン横線の知識・データカード",
    "book": "見開き本（手順書・教訓・ガイド）",
    "folder": "タブ付きフォルダ（リポジトリ・ディレクトリ）",
    "database": "円柱データベース（DB・索引）",
    "cloud": "ふんわり雲（クラウド・外部サービス）",
    "laptop": "ノートPC（手元の開発環境）",
    "browser": "3ドット付き画面ウィンドウ（Webアプリ・UI）",
    "server": "サーバーラック（API・バックエンド）",
    "git_branch": "Gitブランチ／PR合流マーク",
    # --- 仕組み・操作・検査・状態 ---
    "gear": "歯車（自動化・機械処理・バックグラウンド処理）",
    "key": "鍵（条件選択キー・認証）",
    "lock": "南京錠（絶対ルール・保護・セキュリティ）",
    "shield": "盾＋チェックマーク（安全・検査・ガード）",
    "gate": "赤白ストライプの遮断機バー（機械で止める・フック・CI・期限ライン）",
    "funnel": "じょうご（フィルタ・抽出・精製）",
    "bucket": "バケツ（貯めるだけの入れ物・オーバーフロー比喩）",
    "magnifier": "虫めがね（確認・調査・検索・見極め）",
    "wrench": "レンチ（修理・設定調整・メンテナンス）",
    "flask": "フラスコ（評価・実験・テスト）",
    "clipboard": "チェック付きクリップボード（事前確認・リスト・点検）",
    "clock": "時計（時間・期限・定期実行）",
    "calendar": "カレンダー（日付・期限・週次計画）",
    "bubble_alert": "「!」吹き出し（指摘・警告・アラート）",
    "bubble_chat": "会話吹き出し（相談・プロンプト・コメント）",
    "bug": "虫（不具合・バグ）",
    "heart": "ハート（利用者の声・満足・思いやり）",
    "bulb": "電球（ノウハウ・アイデア・気づき）",
    "star": "星（おいしさ・重要・おすすめ）",
    "check": "緑丸チェック（OK・成功・合格）",
    "cross": "赤丸バツ（NG・失敗・禁止・食べない）",
    "question": "琥珀丸はてな（迷い・未確定）",
    "chart_bar": "ミニ棒グラフ（比較・件数・振り返り）",
    "chart_line": "ミニ折れ線グラフ（推移・変化）",
    "network": "ミニノードリンク（つながり・グラフ）",
}


def render_icon_inner(
    name: str,
    stroke: str,
    fill: str,
    accent: str,
    motion: bool = False,
    animate: str | None = None,
) -> str:
    """指定ピクトグラムの内部 SVG 要素群を中心 (0, 0) 基準で組み立てる（既定は静止画）。"""

    anim = animate if (motion and animate and animate != "none") else None

    # --- 新規拡充：施設・現場・くらし・物流・食品・環境 ---
    if name == "factory":
        return (
            f'<rect x="11" y="-21" width="7" height="17" rx="1.5" fill="{stroke}"/>'
            f'<circle cx="15" cy="-26" r="2.6" fill="#cbd5e1"/>'
            f'<circle cx="20" cy="-30" r="3.4" fill="#e2e8f0"/>'
            f'<path d="M -21 18 V -4 L -9 -12 V -4 L 3 -12 V -4 L 21 -4 V 18 Z" fill="{fill}" stroke="{stroke}" stroke-width="2.2" stroke-linejoin="round"/>'
            f'<g fill="{stroke}"><rect x="-14" y="4" width="6" height="6" rx="1"/><rect x="-3" y="4" width="6" height="6" rx="1"/><rect x="8" y="4" width="6" height="6" rx="1"/></g>'
        )
    if name == "store":
        return (
            f'<rect x="-19" y="-4" width="38" height="22" rx="2" fill="#ffffff" stroke="{stroke}" stroke-width="2.2"/>'
            f'<path d="M -22 -4 L -18 -18 H 18 L 22 -4 Z" fill="{fill}" stroke="{stroke}" stroke-width="2.2" stroke-linejoin="round"/>'
            f'<path d="M -22 -4 Q -16.5 3 -11 -4 Q -5.5 3 0 -4 Q 5.5 3 11 -4 Q 16.5 3 22 -4" fill="{fill}" stroke="{stroke}" stroke-width="2" stroke-linejoin="round"/>'
            f'<rect x="-12" y="5" width="11" height="8" rx="1.5" fill="{fill}" stroke="{stroke}" stroke-width="1.6"/>'
            f'<rect x="4" y="5" width="9" height="13" rx="1" fill="{stroke}"/>'
        )
    if name == "home":
        return (
            f'<path d="M -22 -2 L 0 -20 L 22 -2" fill="none" stroke="{stroke}" stroke-width="3" stroke-linecap="round" stroke-linejoin="round"/>'
            f'<path d="M -16 -5 V 18 H 16 V -5 L 0 -17 Z" fill="{fill}" stroke="{stroke}" stroke-width="2.2" stroke-linejoin="round"/>'
            f'<rect x="-5" y="4" width="10" height="14" rx="1.5" fill="{stroke}"/>'
            f'<rect x="-12" y="-3" width="6" height="5" rx="1" fill="#ffffff" stroke="{stroke}" stroke-width="1.4"/>'
            f'<rect x="6" y="-3" width="6" height="5" rx="1" fill="#ffffff" stroke="{stroke}" stroke-width="1.4"/>'
        )
    if name == "building":
        return (
            f'<rect x="-15" y="-19" width="30" height="37" rx="3" fill="{fill}" stroke="{stroke}" stroke-width="2.2"/>'
            f'<g fill="{stroke}">'
            f'<rect x="-9" y="-13" width="6" height="5" rx="1"/><rect x="3" y="-13" width="6" height="5" rx="1"/>'
            f'<rect x="-9" y="-4" width="6" height="5" rx="1"/><rect x="3" y="-4" width="6" height="5" rx="1"/>'
            f'<rect x="-4" y="7" width="8" height="11" rx="1"/>'
            f'</g>'
        )
    if name == "truck":
        return (
            f'<rect x="-22" y="-13" width="27" height="22" rx="3" fill="{fill}" stroke="{stroke}" stroke-width="2.2"/>'
            f'<path d="M 5 -6 H 16 L 22 2 V 9 H 5 Z" fill="#ffffff" stroke="{stroke}" stroke-width="2.2" stroke-linejoin="round"/>'
            f'<circle cx="-12" cy="12" r="5" fill="#ffffff" stroke="{stroke}" stroke-width="2.4"/>'
            f'<circle cx="13" cy="12" r="5" fill="#ffffff" stroke="{stroke}" stroke-width="2.4"/>'
        )
    if name == "cart":
        return (
            f'<path d="M -22 -14 H -15 L -10 6 H 14 L 19 -8 H -12" fill="{fill}" stroke="{stroke}" stroke-width="2.4" stroke-linecap="round" stroke-linejoin="round"/>'
            f'<circle cx="-7" cy="14" r="3.6" fill="{stroke}"/>'
            f'<circle cx="11" cy="14" r="3.6" fill="{stroke}"/>'
        )
    if name == "package":
        return (
            f'<rect x="-18" y="-16" width="36" height="32" rx="4" fill="{fill}" stroke="{stroke}" stroke-width="2.2"/>'
            f'<line x1="-18" y1="-5" x2="18" y2="-5" stroke="{stroke}" stroke-width="2"/>'
            f'<rect x="-5" y="-16" width="10" height="15" fill="#ffffff" stroke="{stroke}" stroke-width="1.8"/>'
        )
    if name == "fridge":
        return (
            f'<rect x="-14" y="-20" width="28" height="40" rx="4" fill="{fill}" stroke="{stroke}" stroke-width="2.2"/>'
            f'<line x1="-14" y1="-4" x2="14" y2="-4" stroke="{stroke}" stroke-width="2"/>'
            f'<line x1="-8" y1="-13" x2="-8" y2="-8" stroke="{stroke}" stroke-width="2.6" stroke-linecap="round"/>'
            f'<line x1="-8" y1="2" x2="-8" y2="10" stroke="{stroke}" stroke-width="2.6" stroke-linecap="round"/>'
        )
    if name == "plate":
        return (
            f'<circle cx="0" cy="0" r="14" fill="#ffffff" stroke="{stroke}" stroke-width="2.2"/>'
            f'<circle cx="0" cy="0" r="8.5" fill="{fill}" stroke="{stroke}" stroke-width="1.4"/>'
            f'<path d="M -20 -13 V -4 M -23 -13 V -6 C -23 -3 -17 -3 -17 -6 V -13 M -20 -4 V 14" fill="none" stroke="{stroke}" stroke-width="2" stroke-linecap="round"/>'
            f'<path d="M 20 -13 C 23 -10 23 -2 20 0 V 14" fill="none" stroke="{stroke}" stroke-width="2.2" stroke-linecap="round"/>'
        )
    if name == "knife":
        return (
            f'<path d="M -18 14 L -6 2 L 15 -17 C 21 -11 20 1 8 10 L -1 4 L -13 17 Z" fill="{fill}" stroke="{stroke}" stroke-width="2.2" stroke-linejoin="round"/>'
            f'<line x1="-16" y1="12" x2="-4" y2="0" stroke="{stroke}" stroke-width="4" stroke-linecap="round"/>'
        )
    if name == "trash":
        return (
            f'<path d="M -17 -12 H 17 M -7 -12 V -17 H 7 V -12" fill="none" stroke="{stroke}" stroke-width="2.4" stroke-linecap="round" stroke-linejoin="round"/>'
            f'<path d="M -13 -12 L -10 17 H 10 L 13 -12 Z" fill="{fill}" stroke="{stroke}" stroke-width="2.2" stroke-linejoin="round"/>'
            f'<line x1="-4" y1="-6" x2="-3" y2="11" stroke="{stroke}" stroke-width="2" stroke-linecap="round"/>'
            f'<line x1="4" y1="-6" x2="3" y2="11" stroke="{stroke}" stroke-width="2" stroke-linecap="round"/>'
        )
    if name == "leaf":
        return (
            f'<path d="M -14 15 C -18 -4 -4 -18 16 -16 C 18 4 4 18 -14 15 Z" fill="{fill}" stroke="{stroke}" stroke-width="2.2" stroke-linejoin="round"/>'
            f'<path d="M -17 18 Q -4 5 11 -10" fill="none" stroke="{stroke}" stroke-width="2.2" stroke-linecap="round"/>'
        )
    if name == "globe":
        return (
            f'<circle r="18" fill="{fill}" stroke="{stroke}" stroke-width="2.2"/>'
            f'<ellipse cx="0" cy="0" rx="8.5" ry="18" fill="none" stroke="{stroke}" stroke-width="1.6"/>'
            f'<line x1="-18" y1="0" x2="18" y2="0" stroke="{stroke}" stroke-width="1.6"/>'
            f'<path d="M -14 -9 Q 0 -6 14 -9 M -14 9 Q 0 6 14 9" fill="none" stroke="{stroke}" stroke-width="1.4"/>'
        )
    if name == "money":
        return (
            f'<circle r="17" fill="{fill}" stroke="{stroke}" stroke-width="2.4"/>'
            f'<path d="M -7 -9 L 0 0 L 7 -9 M 0 0 V 11 M -7 2 H 7 M -7 7 H 7" fill="none" stroke="{stroke}" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"/>'
        )
    if name == "megaphone":
        return (
            f'<path d="M -18 -3 H -8 L 14 -15 V 13 L -8 3 H -18 Z" fill="{fill}" stroke="{stroke}" stroke-width="2.2" stroke-linejoin="round"/>'
            f'<path d="M -12 3 L -9 14 H -3 L -6 3" fill="{stroke}"/>'
            f'<path d="M 19 -6 Q 23 -1 19 4" fill="none" stroke="{stroke}" stroke-width="2.2" stroke-linecap="round"/>'
        )
    if name == "sun":
        return (
            f'<circle r="10" fill="#fbbf24" stroke="{stroke}" stroke-width="2"/>'
            f'<g stroke="{stroke}" stroke-width="2.4" stroke-linecap="round">'
            f'<line x1="0" y1="-20" x2="0" y2="-14"/><line x1="0" y1="14" x2="0" y2="20"/>'
            f'<line x1="-20" y1="0" x2="-14" y2="0"/><line x1="14" y1="0" x2="20" y2="0"/>'
            f'<line x1="-14" y1="-14" x2="-10" y2="-10"/><line x1="10" y1="10" x2="14" y2="14"/>'
            f'<line x1="14" y1="-14" x2="10" y2="-10"/><line x1="-10" y1="10" x2="-14" y2="14"/>'
            f'</g>'
        )

    # --- 既存ピクトグラム（静止画を既定とする） ---
    if name == "robot":
        eye_color = "#22d3ee" if stroke == "#0f172a" else accent
        return (
            f'<rect x="-22" y="-18" width="44" height="36" rx="10" fill="#0f172a"/>'
            f'<line x1="0" y1="-18" x2="0" y2="-26" stroke="#0f172a" stroke-width="2.6" stroke-linecap="round"/>'
            f'<circle cx="0" cy="-29" r="3.6" fill="{eye_color}"/>'
            f'<circle cx="-9" cy="-3" r="4.8" fill="{eye_color}"/>'
            f'<circle cx="9" cy="-3" r="4.8" fill="{eye_color}"/>'
            f'<path d="M -8 8 Q 0 13 8 8" fill="none" stroke="{eye_color}" stroke-width="2.2" stroke-linecap="round"/>'
        )
    if name == "robot_light":
        return (
            f'<rect x="-22" y="-18" width="44" height="36" rx="10" fill="#ffffff" stroke="{stroke}" stroke-width="2.4"/>'
            f'<line x1="0" y1="-18" x2="0" y2="-26" stroke="{stroke}" stroke-width="2.4" stroke-linecap="round"/>'
            f'<circle cx="0" cy="-29" r="3.6" fill="{accent}"/>'
            f'<circle cx="-9" cy="-3" r="4.4" fill="{stroke}"/>'
            f'<circle cx="9" cy="-3" r="4.4" fill="{stroke}"/>'
            f'<rect x="-8" y="6" width="16" height="3.6" rx="1.8" fill="{stroke}"/>'
        )
    if name == "person":
        return (
            f'<circle cx="0" cy="-11" r="9" fill="{fill}" stroke="{stroke}" stroke-width="2.2"/>'
            f'<path d="M -16 18 C -16 2, 16 2, 16 18 Z" fill="{stroke}"/>'
        )
    if name == "team":
        return (
            f'<circle cx="-13" cy="-8" r="6" fill="{fill}" stroke="{stroke}" stroke-width="1.8"/>'
            f'<path d="M -23 14 C -23 2, -3 2, -3 14 Z" fill="{stroke}" opacity="0.75"/>'
            f'<circle cx="13" cy="-8" r="6" fill="{fill}" stroke="{stroke}" stroke-width="1.8"/>'
            f'<path d="M 3 14 C 3 2, 23 2, 23 14 Z" fill="{stroke}" opacity="0.75"/>'
            f'<circle cx="0" cy="-11" r="7.5" fill="{fill}" stroke="{stroke}" stroke-width="2"/>'
            f'<path d="M -13 18 C -13 3, 13 3, 13 18 Z" fill="{stroke}"/>'
        )
    if name == "doc":
        return (
            f'<rect x="-16" y="-20" width="32" height="40" rx="4" fill="#ffffff" stroke="{stroke}" stroke-width="2"/>'
            f'<g stroke="#cbd5e1" stroke-width="2.6" stroke-linecap="round">'
            f'<line x1="-9" y1="-9" x2="9" y2="-9"/>'
            f'<line x1="-9" y1="-1" x2="9" y2="-1"/>'
            f'<line x1="-9" y1="7" x2="4" y2="7"/>'
            f'</g>'
        )
    if name == "card":
        return (
            f'<rect x="-17" y="-21" width="34" height="42" rx="5" fill="#ffffff" stroke="{stroke}" stroke-width="2.2"/>'
            f'<path d="M -17 -12 V -16 A 5 5 0 0 1 -12 -21 H 12 A 5 5 0 0 1 17 -16 V -12 Z" fill="{stroke}"/>'
            f'<g stroke="#cbd5e1" stroke-width="2.6" stroke-linecap="round">'
            f'<line x1="-10" y1="-2" x2="10" y2="-2"/>'
            f'<line x1="-10" y1="6" x2="6" y2="6"/>'
            f'<line x1="-10" y1="14" x2="8" y2="14"/>'
            f'</g>'
        )
    if name == "book":
        return (
            f'<path d="M -22 -14 Q -11 -20 0 -14 L 0 16 Q -11 10 -22 16 Z" fill="#ffffff" stroke="{stroke}" stroke-width="2"/>'
            f'<path d="M 22 -14 Q 11 -20 0 -14 L 0 16 Q 11 10 22 16 Z" fill="{fill}" stroke="{stroke}" stroke-width="2"/>'
            f'<g stroke="#cbd5e1" stroke-width="2" stroke-linecap="round">'
            f'<line x1="-16" y1="-4" x2="-5" y2="-4"/><line x1="-16" y1="4" x2="-6" y2="4"/>'
            f'<line x1="5" y1="-4" x2="16" y2="-4"/><line x1="5" y1="4" x2="14" y2="4"/>'
            f'</g>'
        )
    if name == "folder":
        return (
            f'<path d="M -22 -16 H -4 L 2 -10 H 22 V 18 H -22 Z" fill="{fill}" stroke="{stroke}" stroke-width="2.2" stroke-linejoin="round"/>'
            f'<line x1="-14" y1="-2" x2="12" y2="-2" stroke="{stroke}" stroke-width="2" opacity="0.45" stroke-linecap="round"/>'
        )
    if name == "database":
        return (
            f'<ellipse cx="0" cy="-12" rx="18" ry="6" fill="{fill}" stroke="{stroke}" stroke-width="2"/>'
            f'<path d="M -18 -12 V 12 A 18 6 0 0 0 18 12 V -12" fill="{fill}" stroke="{stroke}" stroke-width="2"/>'
            f'<path d="M -18 0 A 18 6 0 0 0 18 0" fill="none" stroke="{stroke}" stroke-width="1.6"/>'
        )
    if name == "cloud":
        return (
            f'<path d="M -20 12 C -30 12, -30 -4, -18 -5 C -16 -18, 2 -21, 8 -10 C 16 -17, 29 -12, 27 -1 C 36 0, 36 12, 25 12 Z" '
            f'fill="#ffffff" stroke="{stroke}" stroke-width="2.2" stroke-linejoin="round"/>'
        )
    if name == "laptop":
        return (
            f'<rect x="-20" y="-16" width="40" height="26" rx="4" fill="#1e293b"/>'
            f'<rect x="-16" y="-12" width="32" height="18" rx="2" fill="{fill}"/>'
            f'<path d="M -26 12 L 26 12 L 22 18 L -22 18 Z" fill="{stroke}"/>'
        )
    if name == "browser":
        return (
            f'<rect x="-22" y="-16" width="44" height="32" rx="5" fill="#ffffff" stroke="{stroke}" stroke-width="2"/>'
            f'<path d="M -22 -7 V -11 A 5 5 0 0 1 -17 -16 H 17 A 5 5 0 0 1 22 -11 V -7 Z" fill="{fill}"/>'
            f'<circle cx="-15" cy="-11.5" r="2" fill="#ef4444"/>'
            f'<circle cx="-9" cy="-11.5" r="2" fill="#f59e0b"/>'
            f'<circle cx="-3" cy="-11.5" r="2" fill="#22c55e"/>'
            f'<g stroke="#cbd5e1" stroke-width="2.4" stroke-linecap="round">'
            f'<line x1="-14" y1="1" x2="10" y2="1"/><line x1="-14" y1="8" x2="14" y2="8"/>'
            f'</g>'
        )
    if name == "server":
        return (
            f'<rect x="-20" y="-18" width="40" height="14" rx="4" fill="{fill}" stroke="{stroke}" stroke-width="2"/>'
            f'<rect x="-20" y="2" width="40" height="14" rx="4" fill="{fill}" stroke="{stroke}" stroke-width="2"/>'
            f'<circle cx="-11" cy="-11" r="2.6" fill="{stroke}"/>'
            f'<circle cx="-11" cy="9" r="2.6" fill="#16a34a"/>'
            f'<line x1="-3" y1="-11" x2="12" y2="-11" stroke="{stroke}" stroke-width="2.2" stroke-linecap="round"/>'
            f'<line x1="-3" y1="9" x2="12" y2="9" stroke="{stroke}" stroke-width="2.2" stroke-linecap="round"/>'
        )
    if name == "gear":
        spin = (
            '<animateTransform attributeName="transform" type="rotate" from="0" to="360" dur="7s" repeatCount="indefinite"/>'
            if anim == "spin"
            else ""
        )
        return (
            f'<circle r="15" fill="none" stroke="{stroke}" stroke-width="8" stroke-dasharray="5.9 5.9">{spin}</circle>'
            f'<circle r="11" fill="{stroke}"/>'
            f'<circle r="4.5" fill="#ffffff"/>'
        )
    if name == "key":
        wiggle = (
            '<animateTransform attributeName="transform" type="rotate" values="-12;12;-12" dur="2.6s" repeatCount="indefinite"/>'
            if anim == "wiggle"
            else ""
        )
        return (
            f"<g>{wiggle}"
            f'<circle cx="-9" cy="0" r="8" fill="#ffffff" stroke="{stroke}" stroke-width="3"/>'
            f'<path d="M -1 0 H 18 M 11 0 V 7 M 16 0 V 6" fill="none" stroke="{stroke}" stroke-width="3" stroke-linecap="round"/>'
            f"</g>"
        )
    if name == "lock":
        return (
            f'<path d="M -8 -2 V -10 A 8 8 0 0 1 8 -10 V -2" fill="none" stroke="{stroke}" stroke-width="3.2" stroke-linecap="round"/>'
            f'<rect x="-14" y="-2" width="28" height="20" rx="4" fill="{stroke}"/>'
            f'<circle cx="0" cy="7" r="3" fill="#ffffff"/>'
        )
    if name == "shield":
        pulse = (
            '<animate attributeName="opacity" values="0.35;1;1;0.35" keyTimes="0;0.3;0.75;1" dur="2.4s" repeatCount="indefinite"/>'
            if anim == "pulse"
            else ""
        )
        return (
            f'<path d="M 0 -22 L 18 -14 V 0 C 18 12 10 19 0 23 C -10 19 -18 12 -18 0 V -14 Z" fill="{fill}" stroke="{stroke}" stroke-width="2.4" stroke-linejoin="round"/>'
            f'<polyline points="-8,1 -2,7 9,-6" fill="none" stroke="#15803d" stroke-width="3.2" stroke-linecap="round" stroke-linejoin="round">{pulse}</polyline>'
        )
    if name == "gate":
        return (
            f'<rect x="-22" y="-12" width="6" height="28" rx="1.5" fill="#334155"/>'
            f'<rect x="-16" y="-8" width="38" height="9" rx="2" fill="#ffffff" stroke="#dc2626" stroke-width="1.6"/>'
            f'<g fill="#dc2626"><rect x="-12" y="-8" width="6" height="9"/><rect x="0" y="-8" width="6" height="9"/><rect x="12" y="-8" width="6" height="9"/></g>'
        )
    if name == "funnel":
        return (
            f'<path d="M -20 -16 H 20 L 6 2 V 16 L -6 12 V 2 Z" fill="{fill}" stroke="{stroke}" stroke-width="2.2" stroke-linejoin="round"/>'
        )
    if name == "bucket":
        return (
            f'<path d="M -20 -14 L 20 -14 L 15 18 L -15 18 Z" fill="#e2e8f0" stroke="{stroke}" stroke-width="2.2" stroke-linejoin="round"/>'
            f'<rect x="-18" y="-12" width="36" height="7" rx="2" fill="{accent}"/>'
        )
    if name == "magnifier":
        wiggle = (
            '<animateTransform attributeName="transform" type="translate" values="-4,-2; 4,2; -4,2; -4,-2" dur="3.2s" repeatCount="indefinite"/>'
            if anim == "wiggle"
            else ""
        )
        return (
            f"<g>{wiggle}"
            f'<circle cx="-4" cy="-4" r="12" fill="#ffffff" stroke="{stroke}" stroke-width="3"/>'
            f'<path d="M 5 5 L 16 16" stroke="{stroke}" stroke-width="4" stroke-linecap="round"/>'
            f"</g>"
        )
    if name == "eye":
        raise ValueError("単独の目玉アイコン 'eye' は不気味な印象を与えやすいため廃止しました。確認・観察には 'magnifier'（虫めがね）または 'clipboard'（チェックリスト）を使用してください。")
    if name == "wrench":
        return (
            f'<line x1="-14" y1="14" x2="6" y2="-6" stroke="{stroke}" stroke-width="7.5" stroke-linecap="round"/>'
            f'<circle cx="10" cy="-10" r="10" fill="{stroke}"/>'
            f'<rect x="10" y="-20" width="8.5" height="8.5" fill="#ffffff" transform="rotate(45 14 -16)"/>'
        )
    if name == "flask":
        return (
            f'<path d="M -6 -18 H 6 V -5 L 16 14 Q 18 20 12 20 H -12 Q -18 20 -16 14 L -6 -5 Z" fill="{fill}" stroke="{stroke}" stroke-width="2.2" stroke-linejoin="round"/>'
            f'<path d="M -10 8 H 10 L 14 16 H -14 Z" fill="{accent}" opacity="0.75"/>'
        )
    if name == "clipboard":
        return (
            f'<rect x="-15" y="-16" width="30" height="36" rx="4" fill="{fill}" stroke="{stroke}" stroke-width="2"/>'
            f'<rect x="-8" y="-21" width="16" height="8" rx="2" fill="{stroke}"/>'
            f'<polyline points="-8,3 -2,9 9,-4" fill="none" stroke="#16a34a" stroke-width="3.2" stroke-linecap="round" stroke-linejoin="round"/>'
        )
    if name == "clock":
        spin = (
            '<animateTransform attributeName="transform" type="rotate" from="0 0 0" to="360 0 0" dur="5s" repeatCount="indefinite"/>'
            if anim == "spin"
            else ""
        )
        return (
            f'<circle r="18" fill="#ffffff" stroke="{stroke}" stroke-width="2.4"/>'
            f'<line x1="0" y1="0" x2="0" y2="-11" stroke="{stroke}" stroke-width="2.6" stroke-linecap="round">{spin}</line>'
            f'<line x1="0" y1="0" x2="8" y2="0" stroke="{stroke}" stroke-width="2.6" stroke-linecap="round"/>'
            f'<circle r="2.4" fill="{stroke}"/>'
        )
    if name == "calendar":
        return (
            f'<rect x="-18" y="-16" width="36" height="34" rx="5" fill="#ffffff" stroke="{stroke}" stroke-width="2"/>'
            f'<path d="M -18 -7 V -11 A 5 5 0 0 1 -13 -16 H 13 A 5 5 0 0 1 18 -11 V -7 Z" fill="{stroke}"/>'
            f'<g fill="#94a3b8"><rect x="-12" y="-1" width="5" height="5"/><rect x="-3" y="-1" width="5" height="5"/><rect x="6" y="-1" width="5" height="5"/><rect x="-12" y="8" width="5" height="5"/><rect x="-3" y="8" width="5" height="5"/></g>'
            f'<circle cx="9" cy="10" r="4.5" fill="none" stroke="#dc2626" stroke-width="2"/>'
        )
    if name == "bubble_alert":
        return (
            f'<path d="M -16 -14 H 16 Q 21 -14 21 -9 V 4 Q 21 9 16 9 H -3 L -10 17 L -9 9 H -16 Q -21 9 -21 4 V -9 Q -21 -14 -16 -14 Z" fill="#fff1f2" stroke="#e11d48" stroke-width="2"/>'
            f'<rect x="-1.8" y="-9" width="3.6" height="9" rx="1.8" fill="#e11d48"/>'
            f'<circle cx="0" cy="4" r="2" fill="#e11d48"/>'
        )
    if name == "bubble_chat":
        return (
            f'<path d="M -18 -14 H 18 Q 22 -14 22 -10 V 4 Q 22 8 18 8 H -4 L -12 16 L -10 8 H -18 Q -22 8 -22 4 V -10 Q -22 -14 -18 -14 Z" fill="{fill}" stroke="{stroke}" stroke-width="2"/>'
            f'<circle cx="-8" cy="-3" r="2.4" fill="{stroke}"/>'
            f'<circle cx="0" cy="-3" r="2.4" fill="{stroke}"/>'
            f'<circle cx="8" cy="-3" r="2.4" fill="{stroke}"/>'
        )
    if name == "bug":
        return (
            f'<ellipse cx="0" cy="3" rx="10" ry="13" fill="#f87171"/>'
            f'<circle cx="0" cy="-13" r="6.5" fill="#b91c1c"/>'
            f'<line x1="0" y1="-8" x2="0" y2="16" stroke="#7f1d1d" stroke-width="1.6"/>'
            f'<g stroke="#7f1d1d" stroke-width="2" stroke-linecap="round">'
            f'<line x1="-10" y1="-2" x2="-18" y2="-7"/><line x1="-10" y1="5" x2="-19" y2="5"/><line x1="-9" y1="12" x2="-17" y2="17"/>'
            f'<line x1="10" y1="-2" x2="18" y2="-7"/><line x1="10" y1="5" x2="19" y2="5"/><line x1="9" y1="12" x2="17" y2="17"/>'
            f'</g>'
        )
    if name == "heart":
        return (
            f'<path d="M 0 16 C -20 4, -22 -14, -9 -14 C -3 -14, 0 -9, 0 -6 C 0 -9, 3 -14, 9 -14 C 22 -14, 20 4, 0 16 Z" fill="#f43f5e" stroke="#be123c" stroke-width="1.6"/>'
        )
    if name == "bulb":
        return (
            f'<path d="M 0 -20 C 11 -20 16 -12 16 -4 C 16 3 9 7 7 12 H -7 C -9 7 -16 3 -16 -4 C -16 -12 -11 -20 0 -20 Z" fill="{fill}" stroke="{stroke}" stroke-width="2.4"/>'
            f'<rect x="-6.5" y="14" width="13" height="5.5" rx="2" fill="{stroke}"/>'
        )
    if name == "star":
        return (
            f'<path d="M 0 -18 L 5 -6 L 18 -5 L 8 4 L 11 17 L 0 10 L -11 17 L -8 4 L -18 -5 L -5 -6 Z" fill="#f59e0b" stroke="#b45309" stroke-width="1.6" stroke-linejoin="round"/>'
        )
    if name == "check":
        return (
            f'<circle r="15" fill="#dcfce7" stroke="#16a34a" stroke-width="2"/>'
            f'<polyline points="-7,0 -2,5 8,-6" fill="none" stroke="#16a34a" stroke-width="3.2" stroke-linecap="round" stroke-linejoin="round"/>'
        )
    if name == "cross":
        return (
            f'<circle r="15" fill="#fee2e2" stroke="#dc2626" stroke-width="2"/>'
            f'<path d="M -6 -6 L 6 6 M 6 -6 L -6 6" stroke="#dc2626" stroke-width="3.2" stroke-linecap="round"/>'
        )
    if name == "question":
        return (
            f'<circle r="15" fill="#f59e0b"/>'
            f'<text y="6" text-anchor="middle" font-size="18" font-weight="800" fill="#ffffff">?</text>'
        )
    if name == "git_branch":
        return (
            f'<circle cx="-10" cy="-12" r="5" fill="#ffffff" stroke="{stroke}" stroke-width="2.4"/>'
            f'<circle cx="-10" cy="12" r="5" fill="#ffffff" stroke="{stroke}" stroke-width="2.4"/>'
            f'<circle cx="11" cy="12" r="5" fill="#ffffff" stroke="{stroke}" stroke-width="2.4"/>'
            f'<path d="M -10 -7 V 7 M 11 7 V -2 C 11 -10, 4 -12, -5 -12" fill="none" stroke="{stroke}" stroke-width="2.4" stroke-linecap="round"/>'
        )
    if name == "chart_bar":
        return (
            f'<g fill="{stroke}">'
            f'<rect x="-17" y="-2" width="9" height="16" rx="2"/>'
            f'<rect x="-4.5" y="-14" width="9" height="28" rx="2"/>'
            f'<rect x="8" y="4" width="9" height="10" rx="2"/>'
            f'</g>'
            f'<line x1="-22" y1="15" x2="22" y2="15" stroke="#94a3b8" stroke-width="2" stroke-linecap="round"/>'
        )
    if name == "chart_line":
        return (
            f'<polyline points="-20,10 -9,0 1,4 11,-10 20,-14" fill="none" stroke="{stroke}" stroke-width="3" stroke-linecap="round" stroke-linejoin="round"/>'
            f'<line x1="-22" y1="15" x2="22" y2="15" stroke="#94a3b8" stroke-width="2" stroke-linecap="round"/>'
        )
    if name == "network":
        return (
            f'<g stroke="{stroke}" stroke-width="2" fill="none">'
            f'<path d="M -16 -10 L 0 0 L 18 -10 M 0 0 L -12 13 M 0 0 L 14 13 M -16 -10 L -12 13"/>'
            f'</g>'
            f'<g fill="{stroke}"><circle cx="0" cy="0" r="5"/><circle cx="-16" cy="-10" r="3.8"/><circle cx="18" cy="-10" r="3.8"/><circle cx="-12" cy="13" r="3.8"/><circle cx="14" cy="13" r="3.8"/></g>'
        )
    raise ValueError(f"未定義のアイコン名です: {name!r}（catalog コマンドで一覧を確認してください）")


# =====================================================================
# サブコマンド 1: catalog
# =====================================================================

def cmd_catalog(args: argparse.Namespace) -> int:
    section = args.section
    payload: dict[str, Any] = {}
    if section in ("all", "themes"):
        payload["themes"] = THEMES
        payload["semantic_tones"] = SEMANTIC_TONES
    if section in ("all", "icons"):
        payload["icons"] = ICON_DESCRIPTIONS
    if section in ("all", "archetypes"):
        payload["archetypes"] = ARCHETYPES

    if args.format == "json":
        print(json.dumps(payload, ensure_ascii=False, indent=2, sort_keys=True))
        return 0

    lines: list[str] = ["# Vector Figure Creator カタログ", ""]
    if "themes" in payload:
        lines.append("## テーマ配色（6種）")
        lines.append("| テーマ名 | 用途 | 背景グラデーション | アクセント | 副色 |")
        lines.append("|---|---|---|---|---|")
        for key, val in THEMES.items():
            lines.append(f"| `{key}` | {val['label']} | `{val['bg_start']}` → `{val['bg_end']}` | `{val['accent']}` | `{val['secondary']}` |")
        lines.append("")
    if "icons" in payload:
        lines.append(f"## 純粋SVGピクトグラム（{len(ICON_DESCRIPTIONS)}種）")
        lines.append("| アイコン名 | 見た目・用途 |")
        lines.append("|---|---|")
        for key, desc in ICON_DESCRIPTIONS.items():
            lines.append(f"| `{key}` | {desc} |")
        lines.append("")
    if "archetypes" in payload:
        lines.append(f"## 図の型（{len(ARCHETYPES)}種・data-figure-type に書く ID）")
        lines.append("| ID | 構図名 | 向いている説明 |")
        lines.append("|---|---|---|")
        for item in ARCHETYPES:
            lines.append(f"| `{item['id']}` | {item['name']} | {item['best_for']} |")
    print("\n".join(lines))
    return 0


# =====================================================================
# サブコマンド 2: layout（決定論的ジオメトリ計算）
# =====================================================================

def compute_layout(
    layout_type: str,
    count: int,
    width: float,
    height: float,
    margin_x: float,
    margin_top: float,
    margin_bottom: float,
    gap: float,
    rx: float | None,
    ry: float | None,
    start_angle: float,
    cols: int | None,
    in_count: int,
    out_count: int,
) -> dict[str, Any]:
    """各種図解構図の座標・領域・接続ベジェ曲線を三角関数・等間隔計算で厳密に算出する。"""

    if count < 1 and layout_type != "fan":
        raise ValueError("--count は 1 以上を指定してください")

    usable_w = width - 2 * margin_x
    usable_h = height - margin_top - margin_bottom
    cx = width / 2.0
    cy = margin_top + usable_h / 2.0

    if layout_type in ("ring", "ellipse"):
        # 正円（ring）をサイクル図の標準とし、上下のタイトル・ラベル余白と中央バッファを安全確保する
        if layout_type == "ring":
            eff_top = max(margin_top, 96.0)
            eff_bottom = max(margin_bottom, 48.0)
            cy = eff_top + (height - eff_top - eff_bottom) / 2.0
            max_r = min((width - 2 * margin_x) * 0.32, (height - eff_top - eff_bottom) * 0.40)
            rad_x = rx if rx is not None else max_r
            rad_y = ry if ry is not None else rad_x
        else:
            rad_x = rx if rx is not None else usable_w * 0.39
            rad_y = ry if ry is not None else usable_h * 0.41
        nodes = []
        arrows = []
        for idx in range(count):
            deg = start_angle + (360.0 * idx / count)
            rad = math.radians(deg)
            x = cx + rad_x * math.cos(rad)
            y = cy + rad_y * math.sin(rad)
            label_pos = "top" if math.sin(rad) < -0.5 else ("bottom" if math.sin(rad) > 0.5 else ("right" if math.cos(rad) >= 0 else "left"))
            nodes.append({"index": idx + 1, "x": round(x, 1), "y": round(y, 1), "angle_deg": round(deg, 1), "recommended_label_pos": label_pos})
            mid_deg = start_angle + (360.0 * (idx + 0.5) / count)
            mid_rad = math.radians(mid_deg)
            ax = cx + rad_x * math.cos(mid_rad)
            ay = cy + rad_y * math.sin(mid_rad)
            arrows.append({"x": round(ax, 1), "y": round(ay, 1), "rotate_deg": round(mid_deg + 90.0, 1)})
        # ノード半径 42 + 余白バッファ 26 を差し引いた中央の安全配置半径
        safe_center_r = max(24.0, round(min(rad_x, rad_y) - 68.0, 1))
        return {
            "type": layout_type,
            "canvas": {"width": width, "height": height},
            "center": {"x": round(cx, 1), "y": round(cy, 1)},
            "rx": round(rad_x, 1),
            "ry": round(rad_y, 1),
            "safe_center_radius": safe_center_r,
            "nodes": nodes,
            "midpoint_arrows": arrows,
        }

    if layout_type == "columns":
        col_w = (usable_w - gap * (count - 1)) / count
        panels = []
        for idx in range(count):
            px = margin_x + idx * (col_w + gap)
            panels.append({
                "index": idx + 1,
                "x": round(px, 1),
                "y": round(margin_top, 1),
                "w": round(col_w, 1),
                "h": round(usable_h, 1),
                "cx": round(px + col_w / 2.0, 1),
                "cy": round(margin_top + usable_h / 2.0, 1),
            })
        return {"type": "columns", "canvas": {"width": width, "height": height}, "panels": panels}

    if layout_type == "grid":
        n_cols = cols if cols and cols > 0 else max(1, math.ceil(math.sqrt(count)))
        n_rows = math.ceil(count / n_cols)
        cell_w = (usable_w - gap * (n_cols - 1)) / n_cols
        cell_h = (usable_h - gap * (n_rows - 1)) / n_rows
        cells = []
        for idx in range(count):
            r = idx // n_cols
            c = idx % n_cols
            px = margin_x + c * (cell_w + gap)
            py = margin_top + r * (cell_h + gap)
            cells.append({
                "index": idx + 1,
                "row": r + 1,
                "col": c + 1,
                "x": round(px, 1),
                "y": round(py, 1),
                "w": round(cell_w, 1),
                "h": round(cell_h, 1),
                "cx": round(px + cell_w / 2.0, 1),
                "cy": round(py + cell_h / 2.0, 1),
            })
        return {"type": "grid", "canvas": {"width": width, "height": height}, "cols": n_cols, "rows": n_rows, "cells": cells}

    if layout_type == "steps":
        step_w = usable_w / count
        base_y = height - margin_bottom
        min_h = 56.0
        max_h = usable_h * 0.68
        step_inc = (max_h - min_h) / max(count - 1, 1)
        steps = []
        for idx in range(count):
            sh = min_h + idx * step_inc
            sx = margin_x + idx * step_w
            sy = base_y - sh
            steps.append({
                "index": idx + 1,
                "x": round(sx, 1),
                "y": round(sy, 1),
                "w": round(step_w, 1),
                "h": round(sh, 1),
                "cx": round(sx + step_w / 2.0, 1),
                "icon_y": round(sy - 38.0, 1),
                "label_y": round(sy + 32.0, 1),
            })
        return {"type": "steps", "canvas": {"width": width, "height": height}, "steps": steps}

    if layout_type == "lanes":
        lane_h = usable_h / count
        lanes = []
        for idx in range(count):
            ly = margin_top + lane_h * (idx + 0.5)
            lanes.append({
                "index": idx + 1,
                "y": round(ly, 1),
                "x_start": round(margin_x + 40, 1),
                "x_mid": round(width * 0.48, 1),
                "x_end": round(width - margin_x - 60, 1),
            })
        return {"type": "lanes", "canvas": {"width": width, "height": height}, "lanes": lanes}

    if layout_type == "radial":
        rad_x = rx if rx is not None else usable_w * 0.36
        rad_y = ry if ry is not None else usable_h * 0.36
        spokes = []
        for idx in range(count):
            deg = start_angle + (360.0 * idx / count)
            rad = math.radians(deg)
            nx = cx + rad_x * math.cos(rad)
            ny = cy + rad_y * math.sin(rad)
            spokes.append({
                "index": idx + 1,
                "x": round(nx, 1),
                "y": round(ny, 1),
                "path_from_center": f"M {fmt_num(cx)} {fmt_num(cy)} L {fmt_num(nx)} {fmt_num(ny)}",
            })
        return {"type": "radial", "canvas": {"width": width, "height": height}, "center": {"x": round(cx, 1), "y": round(cy, 1)}, "spokes": spokes}

    if layout_type == "fan":
        if in_count < 1 or out_count < 1:
            raise ValueError("fan レイアウトでは --in-count と --out-count を 1 以上にしてください")
        hub_x = width * 0.45
        hub_y = cy
        left_x = margin_x + 80
        right_x = width - margin_x - 240
        in_nodes = []
        in_paths = []
        for idx in range(in_count):
            ny = margin_top + usable_h * ((idx + 0.5) / in_count)
            in_nodes.append({"index": idx + 1, "x": round(left_x, 1), "y": round(ny, 1)})
            in_paths.append(
                f"M {fmt_num(left_x + 28)} {fmt_num(ny)} C {fmt_num(left_x + 110)} {fmt_num(ny)}, {fmt_num(hub_x - 100)} {fmt_num(hub_y)}, {fmt_num(hub_x - 46)} {fmt_num(hub_y)}"
            )
        out_nodes = []
        out_paths = []
        for idx in range(out_count):
            ny = margin_top + usable_h * ((idx + 0.5) / out_count)
            out_nodes.append({"index": idx + 1, "x": round(right_x, 1), "y": round(ny, 1)})
            out_paths.append(
                f"M {fmt_num(hub_x + 46)} {fmt_num(hub_y)} C {fmt_num(hub_x + 115)} {fmt_num(hub_y)}, {fmt_num(right_x - 80)} {fmt_num(ny)}, {fmt_num(right_x - 6)} {fmt_num(ny)}"
            )
        return {
            "type": "fan",
            "canvas": {"width": width, "height": height},
            "hub": {"x": round(hub_x, 1), "y": round(hub_y, 1)},
            "inputs": in_nodes,
            "input_paths": in_paths,
            "outputs": out_nodes,
            "output_paths": out_paths,
        }

    raise ValueError(f"未対応のレイアウト種別です: {layout_type}")


def cmd_layout(args: argparse.Namespace) -> int:
    result = compute_layout(
        layout_type=args.type,
        count=args.count,
        width=args.width,
        height=args.height,
        margin_x=args.margin_x,
        margin_top=args.margin_top,
        margin_bottom=args.margin_bottom,
        gap=args.gap,
        rx=args.rx,
        ry=args.ry,
        start_angle=args.start_angle,
        cols=args.cols,
        in_count=args.in_count,
        out_count=args.out_count,
    )
    print(json.dumps(result, ensure_ascii=False, indent=2))
    return 0


# =====================================================================
# サブコマンド 3: render（中間 JSON → 決定論的 SVG 生成）
# =====================================================================

class SvgBuilder:
    """中間設計 JSON（Figure Spec）から標準準拠の SVG 文字列を決定論的に構築する。"""

    def __init__(
        self,
        spec: dict[str, Any],
        spec_dir: Path,
        output_path: Path | None = None,
        theme_override: str | None = None,
        motion_mode: str = "auto",
        image_mode: str = "auto",
    ) -> None:
        self.spec = spec
        self.spec_dir = spec_dir
        self.output_path = output_path
        self.image_mode = image_mode
        self.width = float(spec.get("width", DEFAULT_WIDTH))
        self.height = float(spec.get("height", DEFAULT_HEIGHT))
        if self.width <= 0 or self.height <= 0:
            raise ValueError("width と height は正の数である必要があります")

        theme_name = (theme_override or spec.get("theme") or "cyan").strip().lower()
        if theme_name not in THEMES:
            raise ValueError(f"未知のテーマ名です: {theme_name!r}（有効: {', '.join(THEMES.keys())}）")
        self.theme = dict(THEMES[theme_name])
        overrides = spec.get("palette_overrides")
        if isinstance(overrides, dict):
            for k, v in overrides.items():
                if isinstance(v, str) and v.strip():
                    self.theme[k] = v.strip()

        raw_prefix = str(spec.get("id_prefix") or "vf")
        self.prefix = re.sub(r"[^A-Za-z0-9_-]", "", raw_prefix) or "vf"

        # 原則は静止画（motion=False）。本当に動きに意味がある図だけ明示的に有効化する。
        if motion_mode == "on":
            self.motion = True
        elif motion_mode == "off":
            self.motion = False
        else:
            self.motion = bool(spec.get("motion", False))

        self.motion_reason = str(spec.get("motion_reason") or "").strip()
        self.title = str(spec.get("title") or "").strip()
        self.subtitle = str(spec.get("subtitle") or "").strip()
        self.aria_label = str(spec.get("aria_label") or self.title or "ベクター図解").strip()

        self.defs: list[str] = []
        self.markers: dict[str, str] = {}
        self.body: list[str] = []
        self.path_counter = 0
        self.clip_counter = 0
        self.build_warnings: list[str] = []

        if self.motion and not self.motion_reason:
            self.build_warnings.append(
                "motion=true が指定されていますが motion_reason が未記載です。動きが本当に必要か確認し、理由を明記してください。"
            )

    def ensure_marker(self, color: str) -> str:
        safe_id = f"{self.prefix}-arr-{re.sub(r'[^a-zA-Z0-9]', '', color)}"
        if safe_id not in self.markers:
            self.markers[safe_id] = (
                f'    <marker id="{safe_id}" viewBox="0 0 10 10" refX="8" refY="5" '
                f'markerWidth="7" markerHeight="7" orient="auto">'
                f'<path d="M 0 1 L 10 5 L 0 9 z" fill="{esc(color)}"/>'
                f"</marker>"
            )
        return safe_id

    def next_path_id(self) -> str:
        self.path_counter += 1
        return f"{self.prefix}-p{self.path_counter}"

    def next_clip_id(self) -> str:
        self.clip_counter += 1
        return f"{self.prefix}-clip{self.clip_counter}"

    def add_element(self, el: dict[str, Any], index: int) -> None:
        if not isinstance(el, dict) or "type" not in el:
            raise ValueError(f"elements[{index}] に 'type' がありません")
        etype = str(el["type"]).strip().lower()
        handler = getattr(self, f"_el_{etype}", None)
        if handler is None:
            raise ValueError(f"elements[{index}] の type={etype!r} は未対応です")
        handler(el)

    def _el_panel(self, el: dict[str, Any]) -> None:
        x, y, w, h = float(el["x"]), float(el["y"]), float(el["w"]), float(el["h"])
        tone = resolve_tone(el.get("tone", "muted"), self.theme)
        rx = float(el.get("rx", 14))
        fill = str(el.get("fill") or "#ffffff")
        stroke = str(el.get("stroke") or (tone["stroke"] if el.get("highlight") else "#cbd5e1"))
        sw = float(el.get("stroke_width", 2.2 if el.get("highlight") else 1.5))
        opacity_attr = f' opacity="{fmt_num(el["opacity"])}"' if "opacity" in el else ""
        self.body.append(
            f'  <rect x="{fmt_num(x)}" y="{fmt_num(y)}" width="{fmt_num(w)}" height="{fmt_num(h)}" '
            f'rx="{fmt_num(rx)}" fill="{esc(fill)}" stroke="{esc(stroke)}" stroke-width="{fmt_num(sw)}"{opacity_attr}/>'
        )
        title = str(el.get("title") or "").strip()
        if title:
            align = str(el.get("title_align") or "middle")
            tx = x + w / 2.0 if align == "middle" else (x + 18.0 if align == "start" else x + w - 18.0)
            ty = y + float(el.get("title_y_offset", 30))
            t_color = str(el.get("title_color") or tone["text"])
            self.body.append(
                f'  <text x="{fmt_num(tx)}" y="{fmt_num(ty)}" text-anchor="{esc(align)}" '
                f'font-size="{fmt_num(el.get("title_size", 15))}" font-weight="800" fill="{esc(t_color)}">{esc(title)}</text>'
            )

    def _el_ring_track(self, el: dict[str, Any]) -> None:
        cx, cy = float(el["cx"]), float(el["cy"])
        rx = float(el.get("rx", el.get("r", 145)))
        ry = float(el.get("ry", el.get("r", 145)))
        stroke = str(el.get("stroke") or self.theme["accent_mid"])
        sw = float(el.get("stroke_width", 16))
        use_motion_dot = self.motion and bool(el.get("motion_dot", False))
        pid = self.next_path_id()
        if use_motion_dot:
            d = f"M {fmt_num(cx)} {fmt_num(cy - ry)} A {fmt_num(rx)} {fmt_num(ry)} 0 1 1 {fmt_num(cx - 0.1)} {fmt_num(cy - ry)}"
            self.defs.append(f'    <path id="{pid}" d="{d}"/>')
        self.body.append(
            f'  <ellipse cx="{fmt_num(cx)}" cy="{fmt_num(cy)}" rx="{fmt_num(rx)}" ry="{fmt_num(ry)}" '
            f'fill="none" stroke="{esc(stroke)}" stroke-width="{fmt_num(sw)}"/>'
        )
        arrow_count = int(el.get("arrows", 0))
        arrow_color = str(el.get("arrow_color") or self.theme["accent"])
        start_deg = float(el.get("start_angle", -90))
        if arrow_count > 0:
            for idx in range(arrow_count):
                deg = start_deg + (360.0 * (idx + 0.5) / arrow_count)
                rad = math.radians(deg)
                ax = cx + rx * math.cos(rad)
                ay = cy + ry * math.sin(rad)
                rot = math.degrees(math.atan2(ry * math.cos(rad), -rx * math.sin(rad)))
                self.body.append(
                    f'  <path d="M -7 -7 L 7 0 L -7 7 Z" fill="{esc(arrow_color)}" '
                    f'transform="translate({fmt_num(ax)} {fmt_num(ay)}) rotate({fmt_num(rot)})"/>'
                )
        if use_motion_dot:
            dur = str(el.get("dur") or "6s")
            dot_color = str(el.get("dot_color") or self.theme["accent"])
            glow_color = str(el.get("glow_color") or self.theme["accent_bright"])
            self.body.append(
                f'  <g><circle r="10" fill="{esc(glow_color)}" opacity="0.45"/>'
                f'<circle r="6" fill="{esc(dot_color)}"/>'
                f'<animateMotion dur="{esc(dur)}" repeatCount="indefinite"><mpath href="#{pid}"/></animateMotion></g>'
            )

    def _el_oval_track(self, el: dict[str, Any]) -> None:
        x1, x2 = float(el.get("x1", 130)), float(el.get("x2", 830))
        y1, y2 = float(el.get("y1", 120)), float(el.get("y2", 420))
        ym = (y1 + y2) / 2.0
        bend = float(el.get("bend", 150))
        stroke = str(el.get("stroke") or self.theme["accent_mid"])
        sw = float(el.get("stroke_width", 20))
        pid = self.next_path_id()
        d = (
            f"M {fmt_num(x1)} {fmt_num(ym)} "
            f"C {fmt_num(x1)} {fmt_num(y1 + 40)}, {fmt_num(x1 + bend * 0.45)} {fmt_num(y1)}, {fmt_num(x1 + bend)} {fmt_num(y1)} "
            f"L {fmt_num(x2 - bend)} {fmt_num(y1)} "
            f"C {fmt_num(x2 - bend * 0.45)} {fmt_num(y1)}, {fmt_num(x2)} {fmt_num(y1 + 40)}, {fmt_num(x2)} {fmt_num(ym)} "
            f"C {fmt_num(x2)} {fmt_num(y2 - 40)}, {fmt_num(x2 - bend * 0.45)} {fmt_num(y2)}, {fmt_num(x2 - bend)} {fmt_num(y2)} "
            f"L {fmt_num(x1 + bend)} {fmt_num(y2)} "
            f"C {fmt_num(x1 + bend * 0.45)} {fmt_num(y2)}, {fmt_num(x1)} {fmt_num(y2 - 40)}, {fmt_num(x1)} {fmt_num(ym)} Z"
        )
        self.defs.append(f'    <path id="{pid}" d="{d}"/>')
        self.body.append(f'  <use href="#{pid}" fill="none" stroke="{esc(stroke)}" stroke-width="{fmt_num(sw)}" stroke-linejoin="round"/>')
        if self.motion and bool(el.get("motion_dot", False)):
            dur = str(el.get("dur") or "7s")
            dot_color = str(el.get("dot_color") or self.theme["accent"])
            self.body.append(
                f'  <g><circle r="10" fill="{esc(self.theme["accent_bright"])}" opacity="0.4"/>'
                f'<circle r="6" fill="{esc(dot_color)}"/>'
                f'<animateMotion dur="{esc(dur)}" repeatCount="indefinite"><mpath href="#{pid}"/></animateMotion></g>'
            )

    def _el_icon(self, el: dict[str, Any]) -> None:
        name = str(el["name"])
        x, y = float(el["x"]), float(el["y"])
        scale = float(el.get("scale", 1.0))
        tone = resolve_tone(el.get("tone", "accent"), self.theme)
        stroke = str(el.get("stroke") or tone["stroke"])
        fill = str(el.get("fill") or tone["fill"])
        inner = render_icon_inner(name, stroke=stroke, fill=fill, accent=self.theme["accent_bright"], motion=self.motion, animate=el.get("animate"))
        tf = f"translate({fmt_num(x)} {fmt_num(y)})" + (f" scale({fmt_num(scale)})" if abs(scale - 1.0) > 1e-4 else "")
        opacity_attr = f' opacity="{fmt_num(el["opacity"])}"' if "opacity" in el else ""
        self.body.append(f'  <g transform="{tf}"{opacity_attr}>{inner}</g>')

    def _el_image(self, el: dict[str, Any]) -> None:
        """画像生成 AI 等で作ったイラスト画像を相対リンクまたは Base64 で SVG 内へ安全に配置する。"""

        raw_src = str(el.get("src") or "").strip()
        if not raw_src:
            raise ValueError("image 要素には 'src' が必要です")
        x, y = float(el["x"]), float(el["y"])
        w, h = float(el["w"]), float(el["h"])
        if w <= 0 or h <= 0:
            raise ValueError("image 要素の w と h は正の数である必要があります")

        preserve = str(el.get("preserve_aspect_ratio") or "xMidYMid meet")
        opacity_attr = f' opacity="{fmt_num(el["opacity"])}"' if "opacity" in el else ""

        if raw_src.startswith("data:image/"):
            href = raw_src
        else:
            src_path = Path(raw_src)
            if not src_path.is_absolute():
                # 1. spec ファイル基準 → 2. カレントディレクトリ基準 の順で解決
                candidate = (self.spec_dir / src_path).resolve()
                src_path = candidate if candidate.exists() else src_path.resolve()
            if not src_path.exists() or not src_path.is_file():
                raise FileNotFoundError(f"埋め込み対象の画像ファイルが見つかりません: {raw_src}")

            if self.image_mode == "embed":
                should_embed = True
            elif self.image_mode == "link":
                should_embed = False
            else:
                should_embed = bool(el.get("embed", False))

            if should_embed:
                mime = IMAGE_MIME_TYPES.get(src_path.suffix.lower())
                if not mime:
                    raise ValueError(f"未対応の画像形式です: {src_path.suffix}（対応: {', '.join(IMAGE_MIME_TYPES.keys())}）")
                raw_bytes = src_path.read_bytes()
                if len(raw_bytes) > MAX_RECOMMENDED_EMBED_BYTES:
                    self.build_warnings.append(
                        f"Base64 埋め込み画像が大きめです（{src_path.name}: {len(raw_bytes) // 1024}KB）。複数図で共有する場合は相対リンク（embed=false）またはリサイズを検討してください。"
                    )
                b64 = base64.b64encode(raw_bytes).decode("ascii")
                href = f"data:{mime};base64,{b64}"
            else:
                if self.output_path is not None:
                    base_dir = self.output_path.expanduser().resolve().parent
                    rel = os.path.relpath(src_path, base_dir).replace("\\", "/")
                    href = rel
                else:
                    href = raw_src.replace("\\", "/")

        clip_rx = float(el.get("clip_rx", 0))
        clip_attr = ""
        if clip_rx > 0:
            cid = self.next_clip_id()
            self.defs.append(
                f'    <clipPath id="{cid}"><rect x="{fmt_num(x)}" y="{fmt_num(y)}" '
                f'width="{fmt_num(w)}" height="{fmt_num(h)}" rx="{fmt_num(clip_rx)}"/></clipPath>'
            )
            clip_attr = f' clip-path="url(#{cid})"'

        if el.get("bg"):
            self.body.append(
                f'  <rect x="{fmt_num(x)}" y="{fmt_num(y)}" width="{fmt_num(w)}" height="{fmt_num(h)}" '
                f'rx="{fmt_num(clip_rx)}" fill="{esc(el["bg"])}"/>'
            )

        self.body.append(
            f'  <image href="{esc(href)}" x="{fmt_num(x)}" y="{fmt_num(y)}" width="{fmt_num(w)}" height="{fmt_num(h)}" '
            f'preserveAspectRatio="{esc(preserve)}"{clip_attr}{opacity_attr}/>'
        )
        if el.get("border"):
            self.body.append(
                f'  <rect x="{fmt_num(x)}" y="{fmt_num(y)}" width="{fmt_num(w)}" height="{fmt_num(h)}" '
                f'rx="{fmt_num(clip_rx)}" fill="none" stroke="{esc(el["border"])}" stroke-width="{fmt_num(el.get("border_width", 1.6))}"/>'
            )

    def _el_node(self, el: dict[str, Any]) -> None:
        x, y = float(el["x"]), float(el["y"])
        shape = str(el.get("shape", "circle")).lower()
        tone = resolve_tone(el.get("tone", "accent"), self.theme)
        fill = str(el.get("fill") or "#ffffff")
        stroke = str(el.get("stroke") or tone["stroke"])
        sw = float(el.get("stroke_width", 2.4))
        r = float(el.get("r", 42))
        w = float(el.get("w", r * 2.2))
        h = float(el.get("h", r * 1.6))
        opacity_attr = f' opacity="{fmt_num(el["opacity"])}"' if "opacity" in el else ""

        parts: list[str] = [f"  <g{opacity_attr}>"]
        if shape == "circle":
            parts.append(f'    <circle cx="{fmt_num(x)}" cy="{fmt_num(y)}" r="{fmt_num(r)}" fill="{esc(fill)}" stroke="{esc(stroke)}" stroke-width="{fmt_num(sw)}"/>')
        elif shape == "diamond":
            hw, hh = w / 2.0, h / 2.0
            d = f"M {fmt_num(x)} {fmt_num(y - hh)} L {fmt_num(x + hw)} {fmt_num(y)} L {fmt_num(x)} {fmt_num(y + hh)} L {fmt_num(x - hw)} {fmt_num(y)} Z"
            parts.append(f'    <path d="{d}" fill="{esc(fill)}" stroke="{esc(stroke)}" stroke-width="{fmt_num(sw)}" stroke-linejoin="round"/>')
        else:
            rx = float(el.get("rx", 12))
            parts.append(
                f'    <rect x="{fmt_num(x - w / 2.0)}" y="{fmt_num(y - h / 2.0)}" width="{fmt_num(w)}" height="{fmt_num(h)}" '
                f'rx="{fmt_num(rx)}" fill="{esc(fill)}" stroke="{esc(stroke)}" stroke-width="{fmt_num(sw)}"/>'
            )

        icon_name = el.get("icon")
        if icon_name:
            icon_scale = float(el.get("icon_scale", 0.92))
            icon_y = y + float(el.get("icon_dy", 0))
            inner = render_icon_inner(
                str(icon_name),
                stroke=str(el.get("icon_color") or tone["stroke"]),
                fill=str(el.get("icon_fill") or tone["fill"]),
                accent=self.theme["accent_bright"],
                motion=self.motion,
                animate=el.get("icon_animate"),
            )
            tf = f"translate({fmt_num(x)} {fmt_num(icon_y)})" + (f" scale({fmt_num(icon_scale)})" if abs(icon_scale - 1.0) > 1e-4 else "")
            parts.append(f'    <g transform="{tf}">{inner}</g>')

        label = str(el.get("label") or "").strip()
        lpos = str(el.get("label_pos", "bottom" if icon_name else "center")).lower()
        if label:
            lsize = float(el.get("label_size", 14))
            lcolor = str(el.get("label_color") or self.theme["ink"])
            rad_y = r if shape == "circle" else h / 2.0
            rad_x = r if shape == "circle" else w / 2.0
            if lpos == "top":
                lx, ly, anchor = x, y - rad_y - 12, "middle"
            elif lpos == "left":
                lx, ly, anchor = x - rad_x - 14, y + 5, "end"
            elif lpos == "right":
                lx, ly, anchor = x + rad_x + 14, y + 5, "start"
            elif lpos == "center":
                lx, ly, anchor = x, y + 5, "middle"
            else:
                lx, ly, anchor = x, y + rad_y + 22, "middle"
            parts.append(
                f'    <text x="{fmt_num(lx)}" y="{fmt_num(ly)}" text-anchor="{anchor}" '
                f'font-size="{fmt_num(lsize)}" font-weight="800" fill="{esc(lcolor)}">{esc(label)}</text>'
            )
            sub = str(el.get("sub") or "").strip()
            if sub:
                parts.append(
                    f'    <text x="{fmt_num(lx)}" y="{fmt_num(ly + 17)}" text-anchor="{anchor}" '
                    f'font-size="11.5" fill="{esc(self.theme["muted"])}">{esc(sub)}</text>'
                )

        badge = str(el.get("badge") or "").strip()
        if badge:
            btone = resolve_tone(el.get("badge_tone", el.get("tone", "accent")), self.theme)
            bw = max(38.0, est_text_width(badge, 11.0) + 18.0)
            if lpos == "top":
                bx = x + (r * 0.98 if shape == "circle" else w * 0.45) - bw / 2.0
                by = y - (r * 0.72 if shape == "circle" else h * 0.42) - 10.0
            else:
                bx = x + (r * 0.72 if shape == "circle" else w * 0.35) - bw / 2.0
                by = y - (r if shape == "circle" else h / 2.0) - 10.0
            parts.append(
                f'    <rect x="{fmt_num(bx)}" y="{fmt_num(by)}" width="{fmt_num(bw)}" height="20" rx="10" fill="{esc(btone["stroke"])}"/>'
                f'    <text x="{fmt_num(bx + bw / 2.0)}" y="{fmt_num(by + 14)}" text-anchor="middle" font-size="11" font-weight="800" fill="#ffffff">{esc(badge)}</text>'
            )
        parts.append("  </g>")
        self.body.extend(parts)

    def _el_card(self, el: dict[str, Any]) -> None:
        x, y, w, h = float(el["x"]), float(el["y"]), float(el["w"]), float(el["h"])
        tone = resolve_tone(el.get("tone", "accent"), self.theme)
        rx = float(el.get("rx", 12))
        fill = str(el.get("fill") or "#ffffff")
        stroke = str(el.get("stroke") or tone["stroke"])
        sw = float(el.get("stroke_width", 2.0))
        opacity_attr = f' opacity="{fmt_num(el["opacity"])}"' if "opacity" in el else ""
        parts = [f"  <g{opacity_attr}>"]
        parts.append(
            f'    <rect x="{fmt_num(x)}" y="{fmt_num(y)}" width="{fmt_num(w)}" height="{fmt_num(h)}" '
            f'rx="{fmt_num(rx)}" fill="{esc(fill)}" stroke="{esc(stroke)}" stroke-width="{fmt_num(sw)}"/>'
        )
        if el.get("header_bar"):
            hh = float(el.get("header_height", 26))
            parts.append(
                f'    <path d="M {fmt_num(x)} {fmt_num(y + hh)} V {fmt_num(y + rx)} '
                f'A {fmt_num(rx)} {fmt_num(rx)} 0 0 1 {fmt_num(x + rx)} {fmt_num(y)} '
                f'H {fmt_num(x + w - rx)} A {fmt_num(rx)} {fmt_num(rx)} 0 0 1 {fmt_num(x + w)} {fmt_num(y + rx)} '
                f'V {fmt_num(y + hh)} Z" fill="{esc(stroke)}"/>'
            )

        icon_name = el.get("icon")
        text_x = x + 16.0
        if icon_name:
            iscale = float(el.get("icon_scale", 0.65))
            ix = x + 28.0
            iy = y + h / 2.0
            inner = render_icon_inner(str(icon_name), stroke=tone["stroke"], fill=tone["fill"], accent=self.theme["accent_bright"], motion=self.motion, animate=el.get("icon_animate"))
            parts.append(f'    <g transform="translate({fmt_num(ix)} {fmt_num(iy)}) scale({fmt_num(iscale)})">{inner}</g>')
            text_x = x + 56.0

        title = str(el.get("title") or "").strip()
        sub = str(el.get("sub") or "").strip()
        if title:
            if el.get("header_bar"):
                parts.append(
                    f'    <text x="{fmt_num(x + 14)}" y="{fmt_num(y + 18)}" font-size="12.5" font-weight="800" fill="#ffffff">{esc(title)}</text>'
                )
            else:
                ty = y + (h / 2.0 - 4.0 if sub else h / 2.0 + 5.0)
                parts.append(
                    f'    <text x="{fmt_num(text_x)}" y="{fmt_num(ty)}" font-size="{fmt_num(el.get("title_size", 14))}" font-weight="800" fill="{esc(self.theme["ink"])}">{esc(title)}</text>'
                )
        if sub:
            font_attr = f' font-family="{MONO_FONT}"' if el.get("sub_mono") else ""
            sy = y + (44.0 if el.get("header_bar") else h / 2.0 + 15.0)
            parts.append(
                f'    <text x="{fmt_num(x + 14 if el.get("header_bar") else text_x)}" y="{fmt_num(sy)}" '
                f'font-size="11.5" fill="{esc(tone["text"] if el.get("sub_mono") else self.theme["muted"])}"{font_attr}>{esc(sub)}</text>'
            )

        skel = int(el.get("skeleton_lines", 0))
        if skel > 0:
            sx = x + 16.0
            sy0 = y + (44.0 if el.get("header_bar") else 36.0)
            avail = max(24.0, w - 32.0)
            ratios = [0.85, 0.65, 0.78, 0.52, 0.72]
            for i in range(skel):
                lw = avail * ratios[i % len(ratios)]
                parts.append(f'    <rect x="{fmt_num(sx)}" y="{fmt_num(sy0 + i * 14)}" width="{fmt_num(lw)}" height="7" rx="3.5" fill="#e2e8f0"/>')
        parts.append("  </g>")
        self.body.extend(parts)

    def _el_flow(self, el: dict[str, Any]) -> None:
        """矢印・接続線。既定は静止（dash_flow=False, motion_dot=False）。"""

        d = str(el.get("d") or "").strip()
        if not d:
            x1, y1, x2, y2 = float(el["x1"]), float(el["y1"]), float(el["x2"]), float(el["y2"])
            d = f"M {fmt_num(x1)} {fmt_num(y1)} L {fmt_num(x2)} {fmt_num(y2)}"
        tone = resolve_tone(el.get("tone", "accent"), self.theme)
        stroke = str(el.get("stroke") or tone["stroke"])
        sw = float(el.get("stroke_width", 2.6))
        dashed = bool(el.get("dashed", False))
        dash_attr = f' stroke-dasharray="{esc(el.get("dash", "7 5"))}"' if dashed else ""
        arrow_attr = f' marker-end="url(#{self.ensure_marker(stroke)})"' if el.get("arrow", True) else ""
        use_motion_dot = self.motion and bool(el.get("motion_dot", False))
        pid = self.next_path_id()
        if use_motion_dot:
            self.defs.append(f'    <path id="{pid}" d="{esc(d)}"/>')

        dash_anim = ""
        if self.motion and dashed and bool(el.get("dash_flow", False)):
            dash_anim = '<animate attributeName="stroke-dashoffset" from="24" to="0" dur="1.1s" repeatCount="indefinite"/>'

        if dash_anim:
            self.body.append(
                f'  <path d="{esc(d)}" fill="none" stroke="{esc(stroke)}" stroke-width="{fmt_num(sw)}" '
                f'stroke-linecap="round"{dash_attr}{arrow_attr}>{dash_anim}</path>'
            )
        else:
            self.body.append(
                f'  <path d="{esc(d)}" fill="none" stroke="{esc(stroke)}" stroke-width="{fmt_num(sw)}" '
                f'stroke-linecap="round"{dash_attr}{arrow_attr}/>'
            )

        if use_motion_dot:
            dur = str(el.get("dot_dur") or "2.8s")
            begin = str(el.get("dot_begin") or "0s")
            dot_color = str(el.get("dot_color") or stroke)
            dot_r = float(el.get("dot_r", 5.5))
            self.body.append(
                f'  <g><circle r="{fmt_num(dot_r)}" fill="{esc(dot_color)}"/>'
                f'<animateMotion dur="{esc(dur)}" begin="{esc(begin)}" repeatCount="indefinite"><mpath href="#{pid}"/></animateMotion></g>'
            )

    def _el_pill(self, el: dict[str, Any]) -> None:
        x, y = float(el["x"]), float(el["y"])
        text = str(el["text"])
        tone = resolve_tone(el.get("tone", "accent"), self.theme)
        fsize = float(el.get("font_size", 12.5))
        solid = bool(el.get("solid", False))
        w = float(el.get("w") or max(54.0, est_text_width(text, fsize) + 26.0))
        h = float(el.get("h", 26.0))
        fill = tone["stroke"] if solid else tone["fill"]
        tcolor = "#ffffff" if solid else tone["text"]
        stroke = tone["stroke"]
        self.body.append(
            f'  <g><rect x="{fmt_num(x - w / 2.0)}" y="{fmt_num(y - h / 2.0)}" width="{fmt_num(w)}" height="{fmt_num(h)}" '
            f'rx="{fmt_num(h / 2.0)}" fill="{esc(fill)}" stroke="{esc(stroke)}" stroke-width="1.8"/>'
            f'<text x="{fmt_num(x)}" y="{fmt_num(y + fsize * 0.36)}" text-anchor="middle" '
            f'font-size="{fmt_num(fsize)}" font-weight="800" fill="{esc(tcolor)}">{esc(text)}</text></g>'
        )

    def _el_steps(self, el: dict[str, Any]) -> None:
        items = list(el.get("items") or [])
        if not items:
            return
        n = len(items)
        x0 = float(el.get("x", 44))
        total_w = float(el.get("w", self.width - 88))
        base_y = float(el.get("base_y", self.height - 42))
        min_h = float(el.get("min_h", 64))
        max_h = float(el.get("max_h", 230))
        step_w = total_w / n
        inc = (max_h - min_h) / max(n - 1, 1)
        shades = [self.theme["accent_soft"], self.theme["accent_mid"], self.theme["accent_bright"], self.theme["accent"]]
        for idx, item in enumerate(items):
            sh = min_h + idx * inc
            sx = x0 + idx * step_w
            sy = base_y - sh
            fill = shades[min(idx, len(shades) - 1)]
            is_dark = idx == n - 1 and n >= 4
            tfill = "#ffffff" if is_dark else self.theme["ink"]
            self.body.append(
                f'  <rect x="{fmt_num(sx)}" y="{fmt_num(sy)}" width="{fmt_num(step_w)}" height="{fmt_num(sh)}" '
                f'rx="6" fill="{esc(fill)}" stroke="{esc(self.theme["accent"])}" stroke-width="1.8"/>'
            )
            title = str(item.get("title") or "")
            sub = str(item.get("sub") or "")
            self.body.append(
                f'  <text x="{fmt_num(sx + step_w / 2.0)}" y="{fmt_num(sy + 30)}" text-anchor="middle" '
                f'font-size="13.5" font-weight="800" fill="{esc(tfill)}">{esc(title)}</text>'
            )
            if sub:
                self.body.append(
                    f'  <text x="{fmt_num(sx + step_w / 2.0)}" y="{fmt_num(sy + 50)}" text-anchor="middle" '
                    f'font-size="11.5" fill="{esc("#f8fafc" if is_dark else self.theme["text"])}">{esc(sub)}</text>'
                )
            if item.get("icon"):
                inner = render_icon_inner(
                    str(item["icon"]),
                    stroke=self.theme["accent"],
                    fill="#ffffff",
                    accent=self.theme["accent_bright"],
                    motion=self.motion,
                    animate=item.get("icon_animate"),
                )
                self.body.append(f'  <g transform="translate({fmt_num(sx + step_w / 2.0)} {fmt_num(sy - 32)}) scale(0.95)">{inner}</g>')

    def _el_bars(self, el: dict[str, Any]) -> None:
        x, y = float(el["x"]), float(el["y"])
        values = [float(v) for v in (el.get("values") or [])]
        if not values:
            return
        bw = float(el.get("bar_w", 12))
        gap = float(el.get("gap", 4))
        max_h = float(el.get("max_h", 34))
        vmax = max(values) or 1.0
        tone = resolve_tone(el.get("tone", "danger"), self.theme)
        fill = str(el.get("fill") or tone["stroke"])
        total_w = len(values) * bw + (len(values) - 1) * gap
        parts = ["  <g>"]
        for idx, val in enumerate(values):
            bh = max(3.0, (val / vmax) * max_h)
            bx = x + idx * (bw + gap)
            parts.append(f'    <rect x="{fmt_num(bx)}" y="{fmt_num(y - bh)}" width="{fmt_num(bw)}" height="{fmt_num(bh)}" rx="2" fill="{esc(fill)}"/>')
        parts.append(f'    <line x1="{fmt_num(x - 4)}" y1="{fmt_num(y)}" x2="{fmt_num(x + total_w + 4)}" y2="{fmt_num(y)}" stroke="#475569" stroke-width="1.5"/>')
        caption = str(el.get("caption") or "").strip()
        if caption:
            parts.append(
                f'    <text x="{fmt_num(x + total_w / 2.0)}" y="{fmt_num(y + 18)}" text-anchor="middle" '
                f'font-size="11.5" font-weight="800" fill="{esc(tone["text"])}">{esc(caption)}</text>'
            )
        parts.append("  </g>")
        self.body.extend(parts)

    def _el_skeleton(self, el: dict[str, Any]) -> None:
        x, y = float(el["x"]), float(el["y"])
        widths = [float(w) for w in (el.get("widths") or [84, 62, 94, 52])]
        lh = float(el.get("line_h", 8))
        gap = float(el.get("gap", 14))
        fill = str(el.get("fill") or "#cbd5e1")
        parts = [f'  <g fill="{esc(fill)}">']
        for idx, lw in enumerate(widths):
            parts.append(f'    <rect x="{fmt_num(x)}" y="{fmt_num(y + idx * (lh + gap))}" width="{fmt_num(lw)}" height="{fmt_num(lh)}" rx="{fmt_num(lh / 2.0)}"/>')
        parts.append("  </g>")
        self.body.extend(parts)

    def _el_axis(self, el: dict[str, Any]) -> None:
        x1, y1, x2, y2 = float(el["x1"]), float(el["y1"]), float(el["x2"]), float(el["y2"])
        color = str(el.get("color") or "#64748b")
        mid = self.ensure_marker(color)
        self.body.append(
            f'  <path d="M {fmt_num(x1)} {fmt_num(y1)} L {fmt_num(x2)} {fmt_num(y2)}" '
            f'fill="none" stroke="{esc(color)}" stroke-width="2.2" marker-end="url(#{mid})"/>'
        )
        label = str(el.get("label") or "").strip()
        if label:
            lx = float(el.get("label_x", (x1 + x2) / 2.0))
            ly = float(el.get("label_y", (y1 + y2) / 2.0 + 20))
            rot = el.get("label_rotate")
            tf = f' transform="rotate({fmt_num(rot)} {fmt_num(lx)} {fmt_num(ly)})"' if rot is not None else ""
            self.body.append(
                f'  <text x="{fmt_num(lx)}" y="{fmt_num(ly)}" text-anchor="middle" font-size="12" font-weight="800" fill="{esc(color)}"{tf}>{esc(label)}</text>'
            )

    def _el_legend(self, el: dict[str, Any]) -> None:
        x, y = float(el["x"]), float(el["y"])
        items = list(el.get("items") or [])
        direction = str(el.get("direction", "horizontal")).lower()
        step = float(el.get("step", 130 if direction == "horizontal" else 28))
        parts = [f'  <g font-size="12" fill="{esc(self.theme["text"])}">']
        for idx, item in enumerate(items):
            ix = x + (idx * step if direction == "horizontal" else 0)
            iy = y + (0 if direction == "horizontal" else idx * step)
            tone = resolve_tone(item.get("tone", "accent"), self.theme)
            badge = str(item.get("badge") or "").strip()
            label = str(item.get("label") or "")
            if badge:
                parts.append(
                    f'    <rect x="{fmt_num(ix)}" y="{fmt_num(iy - 14)}" width="40" height="20" rx="10" fill="{esc(tone["stroke"])}"/>'
                    f'    <text x="{fmt_num(ix + 20)}" y="{fmt_num(iy)}" text-anchor="middle" font-size="11" font-weight="800" fill="#ffffff">{esc(badge)}</text>'
                    f'    <text x="{fmt_num(ix + 48)}" y="{fmt_num(iy + 1)}">{esc(label)}</text>'
                )
            else:
                parts.append(
                    f'    <circle cx="{fmt_num(ix + 6)}" cy="{fmt_num(iy - 4)}" r="6" fill="{esc(tone["stroke"])}"/>'
                    f'    <text x="{fmt_num(ix + 18)}" y="{fmt_num(iy)}">{esc(label)}</text>'
                )
        parts.append("  </g>")
        self.body.extend(parts)

    def _el_label(self, el: dict[str, Any]) -> None:
        x, y = float(el["x"]), float(el["y"])
        text = str(el["text"])
        tone = resolve_tone(el.get("tone", "neutral"), self.theme)
        color = str(el.get("color") or tone["text"])
        size = float(el.get("size", 13))
        weight = str(el.get("weight", "800"))
        anchor = str(el.get("anchor", "middle"))
        font_attr = f' font-family="{MONO_FONT}"' if el.get("mono") else ""
        self.body.append(
            f'  <text x="{fmt_num(x)}" y="{fmt_num(y)}" text-anchor="{esc(anchor)}" '
            f'font-size="{fmt_num(size)}" font-weight="{esc(weight)}" fill="{esc(color)}"{font_attr}>{esc(text)}</text>'
        )

    def _el_timeline_bar(self, el: dict[str, Any]) -> None:
        """共通の時間軸上に複数の帯バーを並べて期間・しきい値の違いを直感的に比較する。"""

        x = float(el.get("x", 36))
        y = float(el.get("y", 74))
        w = float(el.get("w", self.width - 72))
        rows = list(el.get("rows") or [])
        if not rows:
            return
        label_col_w = float(el.get("label_col_w", 216))
        bar_x = x + label_col_w + 16.0
        bar_w = max(200.0, w - label_col_w - 24.0)
        marker_ratio = float(el.get("marker_ratio", 0.5))
        marker_x = bar_x + bar_w * marker_ratio
        row_h = float(el.get("row_h", 122))
        row_gap = float(el.get("row_gap", 18))

        parts: list[str] = ['  <g data-visual="timeline-bar">']
        # 共通時間軸ヘッダー
        axis_y = y + 18.0
        mid_arr = self.ensure_marker("#64748b")
        parts.append(
            f'    <path d="M {fmt_num(bar_x)} {fmt_num(axis_y)} H {fmt_num(bar_x + bar_w)}" '
            f'fill="none" stroke="#64748b" stroke-width="2" marker-end="url(#{mid_arr})"/>'
        )
        axis_labels = list(el.get("axis_labels") or ["はじまり", "区切り", "その後"])
        if len(axis_labels) >= 1 and axis_labels[0]:
            parts.append(f'    <text x="{fmt_num(bar_x)}" y="{fmt_num(axis_y - 8)}" text-anchor="start" font-size="11.5" font-weight="800" fill="#64748b">{esc(axis_labels[0])}</text>')
        if len(axis_labels) >= 2 and axis_labels[1]:
            parts.append(f'    <text x="{fmt_num(marker_x)}" y="{fmt_num(axis_y - 8)}" text-anchor="middle" font-size="12" font-weight="800" fill="#0f172a">{esc(axis_labels[1])}</text>')
        if len(axis_labels) >= 3 and axis_labels[2]:
            parts.append(f'    <text x="{fmt_num(bar_x + bar_w - 6)}" y="{fmt_num(axis_y - 8)}" text-anchor="end" font-size="11.5" font-weight="800" fill="#64748b">{esc(axis_labels[2])}</text>')

        start_y = axis_y + 18.0
        for idx, row in enumerate(rows):
            ry = start_y + idx * (row_h + row_gap)
            rtone = resolve_tone(row.get("tone", "accent"), self.theme)
            parts.append(
                f'    <rect x="{fmt_num(x)}" y="{fmt_num(ry)}" width="{fmt_num(w)}" height="{fmt_num(row_h)}" '
                f'rx="14" fill="#ffffff" stroke="{esc(rtone["stroke"])}" stroke-width="2"/>'
            )
            rtitle = str(row.get("title") or "")
            rsub = str(row.get("sub") or "")
            rex = str(row.get("examples") or "")
            parts.append(
                f'    <text x="{fmt_num(x + 20)}" y="{fmt_num(ry + 36)}" font-size="16" font-weight="800" fill="{esc(rtone["text"])}">{esc(rtitle)}</text>'
            )
            if rsub:
                parts.append(
                    f'    <text x="{fmt_num(x + 20)}" y="{fmt_num(ry + 58)}" font-size="12" font-weight="700" fill="#475569">{esc(rsub)}</text>'
                )
            if rex:
                pw = min(label_col_w - 20.0, max(96.0, est_text_width(rex, 11.5) + 22.0))
                parts.append(
                    f'    <rect x="{fmt_num(x + 20)}" y="{fmt_num(ry + 74)}" width="{fmt_num(pw)}" height="24" rx="12" fill="{esc(rtone["fill"])}" stroke="{esc(rtone["stroke"])}" stroke-width="1.4"/>'
                    f'    <text x="{fmt_num(x + 20 + pw / 2.0)}" y="{fmt_num(ry + 90)}" text-anchor="middle" font-size="11.5" font-weight="800" fill="{esc(rtone["text"])}">{esc(rex)}</text>'
                )

            # 帯セグメント
            bar_y = ry + 32.0
            bar_h = 46.0
            for seg in row.get("segments") or []:
                s0 = max(0.0, min(1.0, float(seg.get("from", 0.0))))
                s1 = max(s0, min(1.0, float(seg.get("to", 1.0))))
                sx = bar_x + bar_w * s0 + 2.0
                sw = max(12.0, bar_w * (s1 - s0) - 4.0)
                stone = resolve_tone(seg.get("tone", "ok"), self.theme)
                parts.append(
                    f'    <rect x="{fmt_num(sx)}" y="{fmt_num(bar_y)}" width="{fmt_num(sw)}" height="{fmt_num(bar_h)}" '
                    f'rx="10" fill="{esc(stone["fill"])}" stroke="{esc(stone["stroke"])}" stroke-width="2"/>'
                )
                slabel = str(seg.get("label") or "").strip()
                if slabel:
                    parts.append(
                        f'    <text x="{fmt_num(sx + sw / 2.0)}" y="{fmt_num(bar_y + 28)}" text-anchor="middle" '
                        f'font-size="13.5" font-weight="800" fill="{esc(stone["text"])}">{esc(slabel)}</text>'
                    )

            # 期限・しきい値の縦区切り線
            div_style = str(row.get("divider_style", "solid")).lower()
            div_color = rtone["stroke"]
            dash = ' stroke-dasharray="6 4"' if div_style == "dashed" else ""
            parts.append(
                f'    <path d="M {fmt_num(marker_x)} {fmt_num(bar_y - 12)} V {fmt_num(bar_y + bar_h + 12)}" '
                f'fill="none" stroke="{esc(div_color)}" stroke-width="3" stroke-linecap="round"{dash}/>'
            )
            badge_txt = str(row.get("marker_badge") or "").strip()
            if badge_txt:
                bw = max(54.0, est_text_width(badge_txt, 11.0) + 18.0)
                parts.append(
                    f'    <rect x="{fmt_num(marker_x - bw / 2.0)}" y="{fmt_num(bar_y + bar_h + 14)}" width="{fmt_num(bw)}" height="20" rx="10" fill="{esc(div_color)}"/>'
                    f'    <text x="{fmt_num(marker_x)}" y="{fmt_num(bar_y + bar_h + 28)}" text-anchor="middle" font-size="11" font-weight="800" fill="#ffffff">{esc(badge_txt)}</text>'
                )

        parts.append("  </g>")
        self.body.extend(parts)

    def _el_compare_rows(self, el: dict[str, Any]) -> None:
        """中央に共通カテゴリ軸（比べる観点）を揃え、左右に A vs B の特徴を対比配置する。"""

        x = float(el.get("x", 32))
        y = float(el.get("y", 296))
        w = float(el.get("w", self.width - 64))
        rows = list(el.get("rows") or [])
        if not rows:
            return
        row_h = float(el.get("row_h", 32))
        gap = float(el.get("gap", 8))
        axis_w = float(el.get("axis_w", 124))
        side_w = (w - axis_w - 24.0) / 2.0
        left_x = x
        axis_cx = x + side_w + 12.0 + axis_w / 2.0
        right_x = x + side_w + 24.0 + axis_w

        ltone = resolve_tone(el.get("left_tone", "ok"), self.theme)
        rtone = resolve_tone(el.get("right_tone", "accent"), self.theme)

        parts: list[str] = ['  <g data-visual="compare-rows">']
        for idx, row in enumerate(rows):
            ry = y + idx * (row_h + gap)
            mid_y = ry + row_h / 2.0
            axis_label = str(row.get("axis") or "")
            left_text = str(row.get("left") or "")
            right_text = str(row.get("right") or "")

            # 左値カード（右揃えまたは中央揃えで軸に寄せて空間近接を高める）
            parts.append(
                f'    <rect x="{fmt_num(left_x)}" y="{fmt_num(ry)}" width="{fmt_num(side_w)}" height="{fmt_num(row_h)}" '
                f'rx="9" fill="{esc(ltone["fill"])}" stroke="{esc(ltone["stroke"])}" stroke-width="1.6"/>'
                f'    <text x="{fmt_num(left_x + side_w / 2.0)}" y="{fmt_num(mid_y + 4.5)}" text-anchor="middle" '
                f'font-size="13" font-weight="800" fill="{esc(ltone["text"])}">{esc(left_text)}</text>'
            )
            # 中央の共通カテゴリ軸ピル
            parts.append(
                f'    <rect x="{fmt_num(axis_cx - axis_w / 2.0)}" y="{fmt_num(ry + 2)}" width="{fmt_num(axis_w)}" height="{fmt_num(row_h - 4)}" '
                f'rx="{fmt_num((row_h - 4) / 2.0)}" fill="#334155"/>'
                f'    <text x="{fmt_num(axis_cx)}" y="{fmt_num(mid_y + 4.5)}" text-anchor="middle" '
                f'font-size="12" font-weight="800" fill="#ffffff">{esc(axis_label)}</text>'
            )
            # 軸と左右を結ぶ控えめなガイド線（視線誘導）
            parts.append(
                f'    <path d="M {fmt_num(left_x + side_w + 1)} {fmt_num(mid_y)} H {fmt_num(axis_cx - axis_w / 2.0 - 2)} '
                f'M {fmt_num(axis_cx + axis_w / 2.0 + 2)} {fmt_num(mid_y)} H {fmt_num(right_x - 1)}" '
                f'fill="none" stroke="#94a3b8" stroke-width="1.8" stroke-linecap="round"/>'
            )
            # 右値カード
            parts.append(
                f'    <rect x="{fmt_num(right_x)}" y="{fmt_num(ry)}" width="{fmt_num(side_w)}" height="{fmt_num(row_h)}" '
                f'rx="9" fill="{esc(rtone["fill"])}" stroke="{esc(rtone["stroke"])}" stroke-width="1.6"/>'
                f'    <text x="{fmt_num(right_x + side_w / 2.0)}" y="{fmt_num(mid_y + 4.5)}" text-anchor="middle" '
                f'font-size="13" font-weight="800" fill="{esc(rtone["text"])}">{esc(right_text)}</text>'
            )
        parts.append("  </g>")
        self.body.extend(parts)

    def _el_raw_svg(self, el: dict[str, Any]) -> None:
        fragment = str(el.get("svg") or "").strip()
        if not fragment:
            return
        if "<script" in fragment.lower():
            raise ValueError("raw_svg に <script> タグは含められません")
        self.body.append(f"  {fragment}")

    def build(self) -> str:
        for d in self.spec.get("defs_svg") or []:
            frag = str(d).strip()
            if frag:
                if "<script" in frag.lower():
                    raise ValueError("defs_svg に <script> タグは含められません")
                self.defs.append(f"    {frag}")

        elements = self.spec.get("elements") or []
        if not isinstance(elements, list):
            raise ValueError("spec の 'elements' は配列である必要があります")
        for idx, el in enumerate(elements):
            self.add_element(el, idx)

        bg_id = f"{self.prefix}-bg"
        extra = ""
        if self.spec.get("figure_type"):
            extra += f' data-figure-type="{esc(self.spec["figure_type"])}"'
        if self.spec.get("audit_profile"):
            extra += f' data-audit-profile="{esc(self.spec["audit_profile"])}"'
        if self.spec.get("copy_register"):
            extra += f' data-copy-register="{esc(self.spec["copy_register"])}"'
        if self.spec.get("copy_allow"):
            allow_val = ",".join(sorted(parse_copy_allow(self.spec["copy_allow"])))
            if allow_val:
                extra += f' data-copy-allow="{esc(allow_val)}"'
        lines: list[str] = [
            f'<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 {fmt_num(self.width)} {fmt_num(self.height)}" '
            f'role="img" aria-label="{esc(self.aria_label)}" font-family="{UD_FONT}"{extra}>',
            f"  <title>{esc(self.title or self.aria_label)}</title>",
            "  <defs>",
            f'    <linearGradient id="{bg_id}" x1="0" y1="0" x2="1" y2="1">',
            f'      <stop offset="0" stop-color="{esc(self.theme["bg_start"])}"/>',
            f'      <stop offset="1" stop-color="{esc(self.theme["bg_end"])}"/>',
            "    </linearGradient>",
        ]
        lines.extend(self.markers.values())
        lines.extend(self.defs)
        lines.append("  </defs>")
        lines.append("")
        lines.append(
            f'  <rect width="{fmt_num(self.width)}" height="{fmt_num(self.height)}" rx="18" '
            f'fill="url(#{bg_id})" stroke="{esc(self.theme["border"])}" stroke-width="1.5"/>'
        )
        if self.title:
            lines.append(
                f'  <text x="{fmt_num(self.width / 2.0)}" y="38" text-anchor="middle" '
                f'font-size="18" font-weight="800" fill="{esc(self.theme["ink"])}">{esc(self.title)}</text>'
            )
        if self.subtitle:
            lines.append(
                f'  <text x="{fmt_num(self.width / 2.0)}" y="58" text-anchor="middle" '
                f'font-size="12" fill="{esc(self.theme["muted"])}">{esc(self.subtitle)}</text>'
            )
        lines.extend(self.body)
        lines.append("</svg>")
        return "\n".join(lines) + "\n"


def cmd_render(args: argparse.Namespace) -> int:
    spec_path: Path = args.spec
    if not spec_path.exists():
        raise FileNotFoundError(f"入力仕様ファイルが存在しません: {spec_path}")
    raw_text = spec_path.read_text(encoding="utf-8-sig")
    if not raw_text.strip():
        raise ValueError(f"入力仕様ファイルが空です: {spec_path}")
    spec = json.loads(raw_text)
    if not isinstance(spec, dict):
        raise ValueError("入力仕様 JSON のルートはオブジェクトである必要があります")

    builder = SvgBuilder(
        spec,
        spec_dir=spec_path.expanduser().resolve().parent,
        output_path=args.output,
        theme_override=args.theme,
        motion_mode=args.motion,
        image_mode=args.image_mode,
    )
    svg_text = builder.build()

    # 意図的に motion_reason 付きで motion=True にした図のみ max_animations の上限を緩和
    auto_max_anim = None
    if builder.motion and builder.motion_reason:
        auto_max_anim = 20

    base_dir = args.output.expanduser().resolve().parent if args.output else spec_path.expanduser().resolve().parent
    audit_res = audit_svg_content(
        svg_text,
        source_name=str(args.output or spec_path),
        base_dir=base_dir,
        profile=args.profile,
        max_animations=auto_max_anim,
    )
    for bw in builder.build_warnings:
        audit_res.warnings.append({"code": "build_notice", "message": bw})

    if args.dry_run:
        plan = {
            "dry_run": True,
            "spec": str(spec_path),
            "output": str(args.output) if args.output else None,
            "would_overwrite": bool(args.output and args.output.exists()),
            "bytes": len(svg_text.encode("utf-8")),
            "motion": builder.motion,
            "audit": asdict(audit_res),
        }
        print(json.dumps(plan, ensure_ascii=False, indent=2))
        return 0 if not audit_res.errors else 1

    if args.output is None:
        sys.stdout.write(svg_text)
        if args.verbose:
            print(f"[verbose] audit score={audit_res.score}, warnings={len(audit_res.warnings)}, errors={len(audit_res.errors)}", file=sys.stderr)
        return 0 if not audit_res.errors else 1

    if args.output.exists() and not args.force:
        raise FileExistsError(
            f"出力ファイルが既に存在します: {args.output}（上書きするには --force を指定してください）"
        )

    args.output.parent.mkdir(parents=True, exist_ok=True)
    args.output.write_text(svg_text, encoding="utf-8", newline="\n")

    summary = {
        "written": str(args.output),
        "bytes": len(svg_text.encode("utf-8")),
        "motion": builder.motion,
        "audit": asdict(audit_res),
    }
    print(json.dumps(summary, ensure_ascii=False, indent=2))
    if audit_res.warnings:
        print(f"[warning] {len(audit_res.warnings)} 件の品質警告があります（audit.warnings を確認してください）", file=sys.stderr)
    return 0 if not audit_res.errors else 1


# =====================================================================
# サブコマンド 4: audit（SVG 決定論的品質監査・アンチパターン検出）
# =====================================================================

@dataclass
class AuditIssue:
    code: str
    message: str


@dataclass
class AuditResult:
    file: str
    ok: bool
    score: int
    metrics: dict[str, Any] = field(default_factory=dict)
    errors: list[dict[str, str]] = field(default_factory=list)
    warnings: list[dict[str, str]] = field(default_factory=list)


def parse_number(value: str | None) -> float | None:
    if not value:
        return None
    m = re.match(r"^\s*([+-]?(?:\d+\.?\d*|\.\d+))", value)
    return float(m.group(1)) if m else None


def audit_svg_content(
    content: str,
    source_name: str,
    base_dir: Path | None = None,
    profile: str = "icon-rich",
    max_chars: int | None = None,
    max_label_chars: int | None = None,
    min_visual_ratio: float | None = None,
    min_visual_shapes: int | None = None,
    min_font_size: float | None = None,
    max_animations: int | None = None,
    copy_register: str = "auto",
    copy_allow: set[str] | None = None,
) -> AuditResult:
    """SVG 文字列を XML・ID・文字過多・枠偏重・不要アニメ・画像リンク・日本語文言観点で決定論監査する。"""

    cfg = dict(AUDIT_PROFILES.get(profile, AUDIT_PROFILES["icon-rich"]))
    if max_chars is not None:
        cfg["max_chars"] = max_chars
    if max_label_chars is not None:
        cfg["max_label_chars"] = max_label_chars
    if min_visual_ratio is not None:
        cfg["min_visual_ratio"] = min_visual_ratio
    if min_visual_shapes is not None:
        cfg["min_visual_shapes"] = min_visual_shapes
    if min_font_size is not None:
        cfg["min_font_size"] = min_font_size
    if max_animations is not None:
        cfg["max_animations"] = max_animations

    errors: list[AuditIssue] = []
    warnings: list[AuditIssue] = []
    cleaned = content.lstrip("\ufeff")

    if not cleaned.strip():
        errors.append(AuditIssue("empty_file", "SVG ファイルが空です"))
        return AuditResult(file=source_name, ok=False, score=0, errors=[asdict(e) for e in errors])

    try:
        root = ET.fromstring(cleaned)
    except ET.ParseError as exc:
        errors.append(AuditIssue("xml_parse_error", f"XML パースエラー: {exc}"))
        return AuditResult(file=source_name, ok=False, score=0, errors=[asdict(e) for e in errors])

    root_tag = root.tag.split("}")[-1]
    if root_tag != "svg":
        errors.append(AuditIssue("invalid_root", f"ルート要素が <svg> ではありません: <{root_tag}>"))

    vb_str = root.attrib.get("viewBox", "").strip()
    vb_nums: list[float] = []
    if not vb_str:
        errors.append(AuditIssue("missing_viewbox", "ルート <svg> に viewBox 属性がありません"))
    else:
        parts = [p for p in re.split(r"[\s,]+", vb_str) if p]
        try:
            vb_nums = [float(p) for p in parts]
        except ValueError:
            vb_nums = []
        if len(vb_nums) != 4 or vb_nums[2] <= 0 or vb_nums[3] <= 0:
            errors.append(AuditIssue("invalid_viewbox", f"viewBox の値が不正です: {vb_str!r}"))

    vb_x, vb_y, vb_w, vb_h = (vb_nums[0], vb_nums[1], vb_nums[2], vb_nums[3]) if len(vb_nums) == 4 else (0.0, 0.0, 960.0, 440.0)

    root_copy_reg = (root.attrib.get("data-copy-register") or "").strip().lower()
    if copy_register == "off":
        eff_copy_register = "off"
    elif copy_register != "auto":
        eff_copy_register = copy_register
    elif root_copy_reg in EXPLICIT_COPY_REGISTERS:
        eff_copy_register = root_copy_reg
    else:
        eff_copy_register = "universal"
    eff_copy_allow = parse_copy_allow(root.attrib.get("data-copy-allow")) | (copy_allow or set())

    ids: dict[str, int] = {}
    ref_ids: set[str] = set()
    tag_counts: dict[str, int] = {}
    text_lengths: list[tuple[str, int]] = []
    copy_texts: list[str] = []
    long_labels: list[str] = []
    small_fonts: list[float] = []
    emoji_hits: list[str] = []
    overflow_hits: list[str] = []
    large_images: list[str] = []
    text_boxes: list[tuple[float, float, float, float, str, bool, bool]] = []
    pill_boxes: list[tuple[float, float, float, float]] = []
    has_title = False
    has_font_family = bool(root.attrib.get("font-family"))
    stroked_shapes = 0
    heavy_strokes: list[float] = []
    marker_paths = 0
    image_count = 0
    visual_component_bonus = 0

    translate_re = re.compile(r"translate\(\s*([+-]?(?:\d+\.?\d*|\.\d+))(?:[\s,]+([+-]?(?:\d+\.?\d*|\.\d+)))?\s*\)")

    def walk(
        el: ET.Element,
        inherited_fs: float | None,
        offset_x: float,
        offset_y: float,
        has_complex_tf: bool,
        in_marker: bool,
        in_defs: bool,
        in_copy_ignore: bool,
    ) -> None:
        nonlocal has_title, has_font_family, marker_paths, image_count, visual_component_bonus, stroked_shapes
        tag = el.tag.split("}")[-1]
        tag_counts[tag] = tag_counts.get(tag, 0) + 1

        ignore_attr = el.attrib.get("data-copy-ignore")
        now_copy_ignore = in_copy_ignore or (
            ignore_attr is not None and ignore_attr.strip().lower() not in {"false", "0", "no"}
        )

        if el.attrib.get("data-visual") in ("timeline-bar", "compare-rows"):
            visual_component_bonus += 10

        if tag == "script":
            errors.append(AuditIssue("forbidden_script", "SVG 内に <script> タグが含まれています"))
        for attr_name in el.attrib:
            if attr_name.lower().startswith("on"):
                errors.append(AuditIssue("forbidden_event_handler", f"SVG にイベントハンドラ属性 {attr_name!r} が含まれています"))

        if tag == "title" and (el.text or "").strip():
            has_title = True
            if not now_copy_ignore:
                copy_texts.append(re.sub(r"\s+", " ", (el.text or "")).strip())
        if el.attrib.get("font-family") or (tag == "style" and el.text and "font-family" in el.text):
            has_font_family = True

        eid = el.attrib.get("id")
        if eid:
            ids[eid] = ids.get(eid, 0) + 1

        for k, v in el.attrib.items():
            for m in re.finditer(r"url\(#([^)]+)\)", v):
                ref_ids.add(m.group(1))
            if k.endswith("href") and v.startswith("#"):
                ref_ids.add(v[1:])

        if tag == "image":
            image_count += 1
            href = el.attrib.get("href") or el.attrib.get("{http://www.w3.org/1999/xlink}href") or ""
            if href.startswith("data:image/"):
                if len(href) > int(MAX_RECOMMENDED_EMBED_BYTES * 1.4):
                    large_images.append(f"{len(href) // 1024}KB")
            elif href and not href.startswith(("http://", "https://")) and base_dir is not None:
                resolved = (base_dir / href).resolve()
                if not resolved.exists():
                    errors.append(AuditIssue("broken_image_ref", f"<image> の参照先ファイルが見つかりません: {href}"))

        if in_marker and tag in ("path", "polygon", "circle", "rect"):
            marker_paths += 1

        # 線の太さ（marker・defs の中は除く）。太い線が多いと重たく見える
        if not in_marker and not in_defs and tag in ("path", "line", "rect", "circle", "ellipse", "polyline", "polygon"):
            style = el.attrib.get("style", "")
            sm = re.search(r"stroke-width\s*:\s*([0-9.]+)", style)
            sw_val = parse_number(sm.group(1)) if sm else parse_number(el.attrib.get("stroke-width"))
            stroke_val = (el.attrib.get("stroke") or "").strip()
            sm2 = re.search(r"stroke\s*:\s*([^;]+)", style)
            if sm2:
                stroke_val = sm2.group(1).strip()
            if stroke_val and stroke_val != "none":
                stroked_shapes += 1
                if sw_val is not None and sw_val >= 3.0:
                    heavy_strokes.append(sw_val)

        cur_fs = parse_number(el.attrib.get("font-size")) or inherited_fs
        tf = el.attrib.get("transform", "").strip()
        cur_ox, cur_oy, cur_complex = offset_x, offset_y, has_complex_tf
        if tf:
            if any(fn in tf for fn in ("rotate", "scale", "skew", "matrix")):
                cur_complex = True
            else:
                for tm in translate_re.finditer(tf):
                    cur_ox += float(tm.group(1))
                    cur_oy += float(tm.group(2) or 0.0)
        now_marker = in_marker or tag == "marker"
        now_defs = in_defs or tag == "defs"

        if tag == "rect" and not now_defs and not cur_complex:
            rx_val = parse_number(el.attrib.get("rx")) or 0.0
            rw_val = parse_number(el.attrib.get("width")) or 0.0
            rh_val = parse_number(el.attrib.get("height")) or 0.0
            if rx_val >= 8.0 and 16.0 <= rh_val <= 30.0 and 24.0 <= rw_val <= 180.0:
                rx0 = (parse_number(el.attrib.get("x")) or 0.0) + cur_ox
                ry0 = (parse_number(el.attrib.get("y")) or 0.0) + cur_oy
                pill_boxes.append((rx0, ry0, rx0 + rw_val, ry0 + rh_val))

        if tag == "text" and not now_defs:
            full_text = re.sub(r"\s+", " ", "".join(el.itertext())).strip()
            if full_text:
                text_lengths.append((full_text, len(full_text)))
                if not now_copy_ignore:
                    copy_texts.append(full_text)
                if EMOJI_RE.search(full_text):
                    emoji_hits.append(full_text[:24])
                fs = cur_fs or 13.0
                if fs < cfg["min_font_size"]:
                    small_fonts.append(fs)
                raw_tx = parse_number(el.attrib.get("x"))
                raw_ty = parse_number(el.attrib.get("y"))
                abs_x = (raw_tx if raw_tx is not None else 0.0) + cur_ox
                abs_y = (raw_ty if raw_ty is not None else 0.0) + cur_oy
                is_title_line = not cur_complex and abs_y <= 46 and fs >= 16
                is_subtitle_line = not cur_complex and 46 < abs_y <= 64 and fs <= 13 and abs(abs_x - vb_w / 2.0) <= 20
                if not is_title_line and len(full_text) > cfg["max_label_chars"]:
                    long_labels.append(f"{full_text[:22]}...({len(full_text)}文字)")

                if not cur_complex and len(vb_nums) == 4:
                    w_est = est_text_width(full_text, fs)
                    anchor = (el.attrib.get("text-anchor") or "start").strip()
                    if anchor == "middle":
                        left, right = abs_x - w_est / 2.0, abs_x + w_est / 2.0
                    elif anchor == "end":
                        left, right = abs_x - w_est, abs_x
                    else:
                        left, right = abs_x, abs_x + w_est
                    top, bottom = abs_y - fs * 0.82, abs_y + fs * 0.22
                    text_boxes.append((left, top, right, bottom, full_text, is_title_line, is_subtitle_line))
                    if left < vb_x - 6 or right > vb_x + vb_w + 6:
                        overflow_hits.append(f"{full_text[:18]} (est [{left:.0f}..{right:.0f}] vs [0..{vb_w:.0f}])")

        for child in el:
            walk(child, cur_fs, cur_ox, cur_oy, cur_complex, now_marker, now_defs, now_copy_ignore)

    walk(root, parse_number(root.attrib.get("font-size")), 0.0, 0.0, False, False, False, False)

    # テキスト同士およびテキストとピル・バッジ枠の重なり・過密近接を機械検出
    collision_hits: list[str] = []
    for i in range(len(text_boxes)):
        ax1, ay1, ax2, ay2, alabel, a_title, a_sub = text_boxes[i]
        for j in range(i + 1, len(text_boxes)):
            bx1, by1, bx2, by2, blabel, b_title, b_sub = text_boxes[j]
            if (a_title and b_sub) or (b_title and a_sub):
                continue
            # タイトル行と本文・上ラベルの縦余白は最低 13px、通常テキスト同士は重なり＋2px マージンを検証
            v_pad = 13.0 if (a_title or b_title) else 2.0
            h_overlap = ax1 < bx2 + 3.0 and bx1 < ax2 + 3.0
            v_overlap = ay1 < by2 + v_pad and by1 < ay2 + v_pad
            if h_overlap and v_overlap:
                collision_hits.append(f"「{alabel[:12]}」と「{blabel[:12]}」")

    for ax1, ay1, ax2, ay2, alabel, a_title, _ in text_boxes:
        if a_title:
            continue
        tcx = (ax1 + ax2) / 2.0
        tcy = (ay1 + ay2) / 2.0
        for px1, py1, px2, py2 in pill_boxes:
            # ピル内部のラベル自身はスキップ
            if px1 - 2.0 <= tcx <= px2 + 2.0 and py1 - 2.0 <= tcy <= py2 + 2.0:
                continue
            if ax1 < px2 + 3.0 and px1 < ax2 + 3.0 and ay1 < py2 + 3.5 and py1 < ay2 + 3.5:
                collision_hits.append(f"「{alabel[:12]}」と近接バッジ枠")
                break

    for eid, cnt in sorted(ids.items()):
        if cnt > 1:
            errors.append(AuditIssue("duplicate_id", f"重複する id 属性があります: #{eid} ({cnt}回)"))
    for rid in sorted(ref_ids):
        if rid not in ids:
            errors.append(AuditIssue("broken_ref_id", f"参照先の id が定義されていません: #{rid}"))

    total_chars = sum(n for _, n in text_lengths)
    text_count = len(text_lengths)
    avg_label_chars = round(total_chars / text_count, 1) if text_count else 0.0
    rect_count = tag_counts.get("rect", 0)
    raw_visual = sum(tag_counts.get(t, 0) for t in ("circle", "ellipse", "path", "polygon", "polyline"))
    use_count = tag_counts.get("use", 0)
    # <image> や構造比較コンポーネント（timeline-bar / compare-rows）は視覚表現として適切に計上
    visual_shapes = max(0, raw_visual - marker_paths) + use_count + image_count * 6 + visual_component_bonus
    visual_ratio = round(visual_shapes / max(rect_count, 1), 2)
    anim_count = sum(tag_counts.get(t, 0) for t in ("animate", "animateMotion", "animateTransform"))

    if total_chars > cfg["max_chars"]:
        warnings.append(
            AuditIssue(
                "too_many_chars",
                f"図内の総文字数が多すぎます: {total_chars}文字（目安上限 {int(cfg['max_chars'])}文字）。説明文は本文 Markdown や aria-label へ移し、図内は短い名詞・動詞に絞ってください。",
            )
        )
    if long_labels:
        warnings.append(
            AuditIssue(
                "long_label",
                f"文章に近い長いラベルが {len(long_labels)} 件あります（上限 {int(cfg['max_label_chars'])}文字）: {', '.join(long_labels[:3])}",
            )
        )
    # 棒グラフ・絵コンテ・一覧・モック・表・チェックシートは、四角そのものが中身なので枠の多さを問わない
    figure_type = (root.attrib.get("data-figure-type") or "").strip()
    if figure_type not in RECT_NATIVE_TYPES and (visual_ratio < cfg["min_visual_ratio"] or visual_shapes < cfg["min_visual_shapes"]):
        warnings.append(
            AuditIssue(
                "box_heavy",
                f"枠（rect={rect_count}）に対してイラスト・ピクトグラム・画像（{visual_shapes}, 比率 {visual_ratio}）が少なく「枠囲い図」寄りです（推奨比率 >= {cfg['min_visual_ratio']}）。情景に合ったアイコンや画像を活用してください。",
            )
        )
    if anim_count > cfg["max_animations"]:
        warnings.append(
            AuditIssue(
                "noisy_animation",
                f"アニメーション要素が {anim_count} 個あります（静止画原則の既定上限 {int(cfg['max_animations'])}）。矢印の流れや時計の回転など装飾的な動きは視覚ノイズになるため削除してください。状態変化など動き自体に必須の意味がある場合のみ --allow-motion / --max-animations で許可します。",
            )
        )
    if large_images:
        warnings.append(
            AuditIssue(
                "large_embedded_image",
                f"埋め込み画像データが大きめです（{', '.join(large_images)}）。リサイズまたは相対パス参照での再利用を検討してください。",
            )
        )
    if small_fonts:
        warnings.append(
            AuditIssue(
                "small_font",
                f"文字サイズが小さすぎる箇所があります（最小 {min(small_fonts)}px < 推奨 {cfg['min_font_size']}px）。",
            )
        )
    if overflow_hits:
        warnings.append(
            AuditIssue(
                "text_overflow",
                f"キャンバス外へのはみ出しが疑われるテキストが {len(overflow_hits)} 件あります: {'; '.join(overflow_hits[:3])}",
            )
        )
    if collision_hits:
        warnings.append(
            AuditIssue(
                "text_collision",
                f"テキスト同士の重なり・過密近接（タイトル直下の詰まり含む）が {len(collision_hits)} 組あります: {', '.join(collision_hits[:3])}。余白や配置半径を広げてください。",
            )
        )
    if len(heavy_strokes) >= 4 and len(heavy_strokes) / max(stroked_shapes, 1) > 0.2:
        warnings.append(
            AuditIssue(
                "heavy_stroke",
                f"太い線（stroke-width >= 3）が {len(heavy_strokes)} / {stroked_shapes} 本あります。枠や区切りは 1〜1.5、強調でも 2〜2.5 を目安にし、重たい印象を避けてください。",
            )
        )
    if emoji_hits:
        warnings.append(
            AuditIssue(
                "unicode_emoji",
                f"Unicode 絵文字が {len(emoji_hits)} 箇所で使われています（OS 差で崩れやすい）。純粋 SVG ピクトグラムまたは画像への置換を推奨します。",
            )
        )
    if root.attrib.get("role") != "img" or (not root.attrib.get("aria-label") and not has_title):
        warnings.append(
            AuditIssue(
                "missing_a11y",
                'アクセシビリティ属性（role="img" と aria-label または <title>）が不足しています。図で省いた説明は aria-label に補ってください。',
            )
        )
    if not has_font_family:
        warnings.append(
            AuditIssue(
                "missing_font",
                f'font-family が未指定です。UD フォント（"{UD_FONT}"）の指定を推奨します。',
            )
        )

    copy_hits = check_svg_copy(copy_texts, eff_copy_register, eff_copy_allow)
    if copy_hits:
        sample = " / ".join(f"「{h['matched']}」（{h['suggestion']}）" for h in copy_hits[:3])
        warnings.append(
            AuditIssue(
                "awkward_copy",
                f"[{eff_copy_register}] 文脈に合わない・不自然な日本語表現の候補が {len(copy_hits)} 件あります: {sample}。自然な表現へ見直すか、意図的な固有語・引用なら data-copy-allow / data-copy-ignore=\"true\" を指定してください。",
            )
        )

    score = 100
    score -= len(errors) * 35
    penalties = {
        "too_many_chars": 20,
        "long_label": 15,
        "box_heavy": 25,
        "noisy_animation": 12,
        "large_embedded_image": 6,
        "small_font": 8,
        "text_overflow": 12,
        "text_collision": 15,
        "unicode_emoji": 10,
        "heavy_stroke": 8,
        "missing_a11y": 8,
        "missing_font": 4,
        "awkward_copy": 8,
    }
    for w in warnings:
        score -= penalties.get(w.code, 5)
    score = max(0, score)

    metrics = {
        "viewBox": vb_str,
        "width": vb_w,
        "height": vb_h,
        "total_chars": total_chars,
        "text_count": text_count,
        "avg_label_chars": avg_label_chars,
        "rect_count": rect_count,
        "image_count": image_count,
        "visual_shapes": visual_shapes,
        "visual_ratio": visual_ratio,
        "animation_count": anim_count,
        "stroked_shapes": stroked_shapes,
        "heavy_strokes": len(heavy_strokes),
        "figure_type": figure_type,
        "profile": profile,
        "copy_register": eff_copy_register,
        "copy_hits": copy_hits,
    }
    return AuditResult(
        file=source_name,
        ok=(len(errors) == 0),
        score=score,
        metrics=metrics,
        errors=[asdict(e) for e in errors],
        warnings=[asdict(w) for w in warnings],
    )


def cmd_audit(args: argparse.Namespace) -> int:
    target: Path = args.input
    if not target.exists():
        raise FileNotFoundError(f"監査対象パスが存在しません: {target}")

    if target.is_file():
        files = [target]
    else:
        excluded = {part.strip() for part in args.exclude.split(",") if part.strip()}
        files = sorted(
            p for p in target.rglob("*.svg") if not any(part in excluded for part in p.parts)
        )

    eff_max_anim = args.max_animations
    if args.allow_motion and eff_max_anim is None:
        eff_max_anim = 20

    def file_profile(text: str) -> str:
        """SVG ルートの data-audit-profile があればそれを使う（画面モックは ui-mock など）。"""
        m = re.search(r"<svg\b[^>]*\bdata-audit-profile=\"([A-Za-z-]+)\"", text)
        if m and m.group(1) in AUDIT_PROFILES and not args.force_profile:
            return m.group(1)
        return args.profile

    cli_copy_allow = parse_copy_allow(args.copy_allow)
    texts = {p: p.read_text(encoding="utf-8-sig", errors="replace") for p in files}
    results = [
        audit_svg_content(
            texts[p],
            source_name=str(p),
            base_dir=p.resolve().parent,
            profile=file_profile(texts[p]),
            max_chars=args.max_chars,
            max_label_chars=args.max_label_chars,
            min_visual_ratio=args.min_visual_ratio,
            min_visual_shapes=args.min_visual_shapes,
            min_font_size=args.min_font_size,
            max_animations=eff_max_anim,
            copy_register=args.copy_register,
            copy_allow=cli_copy_allow,
        )
        for p in files
    ]

    error_files = sum(1 for r in results if r.errors)
    warning_files = sum(1 for r in results if r.warnings)
    avg_score = round(sum(r.score for r in results) / len(results), 1) if results else 100.0
    variety = check_variety([(Path(r.file).name, r.metrics.get("figure_type", "")) for r in results])
    summary = {
        "files_checked": len(results),
        "error_files": error_files,
        "warning_files": warning_files,
        "average_score": avg_score,
        "profile": args.profile,
        "copy_register": args.copy_register,
        "variety": variety,
        "results": [asdict(r) for r in results],
    }

    if args.format == "json":
        print(json.dumps(summary, ensure_ascii=False, indent=2))
    else:
        if not results:
            print("対象の SVG ファイルは 0 件でした。")
        for r in results:
            status = "FAIL" if r.errors else ("WARN" if r.warnings else "PASS")
            m = r.metrics
            print(
                f"[{status}] score={r.score:>3}  chars={m.get('total_chars', 0):>4}  "
                f"rect={m.get('rect_count', 0):>2}  visual={m.get('visual_shapes', 0):>2}  "
                f"anim={m.get('animation_count', 0):>2}  {r.file}"
            )
            for e in r.errors:
                print(f"    ERROR [{e['code']}]: {e['message']}")
            for w in r.warnings:
                print(f"    WARN  [{w['code']}]: {w['message']}")
        if variety["counts"]:
            dist = ", ".join(f"{k}={v}" for k, v in sorted(variety["counts"].items(), key=lambda kv: -kv[1]))
            print(f"Figure types: {dist}")
        for w in variety["warnings"]:
            print(f"    WARN  [{w['code']}]: {w['message']}")
        print(f"Summary: checked={len(results)}, error_files={error_files}, warning_files={warning_files}, avg_score={avg_score}")

    if error_files > 0 or (args.strict and (warning_files > 0 or variety["warnings"])):
        return 1
    return 0


def check_variety(items: list[tuple[str, str]], ordered: bool = False) -> dict[str, Any]:
    """図の型（data-figure-type）の偏りを数える。型の良し悪しは判断せず、偏り・連続・未記入だけを知らせる。"""

    counts: dict[str, int] = {}
    missing = [name for name, t in items if not t]
    unknown = sorted({t for _, t in items if t and t not in {a["id"] for a in ARCHETYPES}})
    for _, t in items:
        if t:
            counts[t] = counts.get(t, 0) + 1
    warnings: list[dict[str, str]] = []
    n = len(items)
    if n >= 3 and missing:
        warnings.append({"code": "missing_figure_type", "message": f"data-figure-type が書かれていない図が {len(missing)} 枚あります: {', '.join(missing[:5])}"})
    if unknown:
        warnings.append({"code": "unknown_figure_type", "message": f"一覧にない図の型 ID があります: {', '.join(unknown)}（catalog --section archetypes で確認。新しい型なら一覧へ追加）"})
    if n >= 4 and counts:
        limit = max(2, n // 3)
        over = {k: v for k, v in counts.items() if v > limit}
        if over:
            warnings.append({"code": "low_variety", "message": f"同じ型が多すぎます（{n} 枚中、上限 {limit} 枚）: " + ", ".join(f"{k}={v}" for k, v in over.items()) + "。伝えたいことに合う別の型（references/figure-patterns.md）を検討してください。"})
    if ordered:
        for (a_name, a_t), (b_name, b_t) in zip(items, items[1:]):
            if a_t and a_t == b_t:
                warnings.append({"code": "same_type_in_a_row", "message": f"同じ型 {a_t} が続いています: {a_name} → {b_name}"})
    return {"counts": counts, "missing": missing, "warnings": warnings}


# =====================================================================
# サブコマンド 5: plan-docs（ワークスペース Markdown 図解棚卸し）
# =====================================================================

IMG_LINK_RE = re.compile(r"!\[([^\]]*)\]\(([^)]+)\)")
H2_RE = re.compile(r"^##\s+(.+?)\s*$", re.MULTILINE)


def cmd_plan_docs(args: argparse.Namespace) -> int:
    target: Path = args.input
    if not target.exists():
        raise FileNotFoundError(f"対象パスが存在しません: {target}")

    excluded = {part.strip() for part in args.exclude.split(",") if part.strip()}
    if target.is_file():
        md_files = [target]
        base_dir = target.parent
    else:
        md_files = sorted(
            p for p in target.rglob("*.md") if not any(part in excluded for part in p.parts)
        )
        base_dir = target

    target_lpf = max(10, int(args.target_lines_per_figure))
    rows: list[dict[str, Any]] = []
    for md in md_files:
        text = md.read_text(encoding="utf-8-sig", errors="replace")
        line_count = len(text.splitlines())
        headings = [m.group(1).strip() for m in H2_RE.finditer(text)]
        svg_links: list[str] = []
        broken_svgs: list[str] = []
        for match in IMG_LINK_RE.finditer(text):
            raw_target = match.group(2).strip().split()[0].strip("<>")
            if raw_target.lower().endswith(".svg"):
                svg_links.append(raw_target)
                if not raw_target.startswith(("http://", "https://")):
                    resolved = (md.parent / raw_target).resolve()
                    if not resolved.exists():
                        broken_svgs.append(raw_target)

        fig_types: list[tuple[str, str]] = []
        for link in svg_links:
            if link.startswith(("http://", "https://")) or link in broken_svgs:
                continue
            try:
                head = (md.parent / link).resolve().read_text(encoding="utf-8-sig", errors="replace")[:4000]
            except OSError:
                continue
            tm = re.search(r"<svg\b[^>]*\bdata-figure-type=\"([^\"]+)\"", head)
            fig_types.append((Path(link).name, tm.group(1).strip() if tm else ""))
        doc_variety = check_variety(fig_types, ordered=True)
        doc_variety["warnings"] = [w for w in doc_variety["warnings"] if w["code"] != "low_variety"]
        same_doc = {k: v for k, v in doc_variety["counts"].items() if v > 2}
        if same_doc:
            doc_variety["warnings"].append({"code": "low_variety", "message": "1 つの文書で同じ型が 3 枚以上: " + ", ".join(f"{k}={v}" for k, v in same_doc.items())})

        recommended_total = max(1, math.ceil(line_count / target_lpf)) if line_count >= 25 else 0
        suggested_add = max(0, recommended_total - len(svg_links))
        rel = str(md.relative_to(base_dir)).replace("\\", "/") if md != base_dir else md.name
        rows.append({
            "file": rel,
            "lines": line_count,
            "h2_count": len(headings),
            "h2_headings": headings[:12],
            "svg_count": len(svg_links),
            "svgs": svg_links,
            "broken_svgs": broken_svgs,
            "lines_per_figure": round(line_count / len(svg_links), 1) if svg_links else None,
            "suggested_additional_figures": suggested_add,
            "figure_types": [t for _, t in fig_types],
            "variety_warnings": doc_variety["warnings"],
        })

    all_types: dict[str, int] = {}
    for r in rows:
        for t in r["figure_types"]:
            if t:
                all_types[t] = all_types.get(t, 0) + 1
    payload = {
        "target": str(target),
        "figure_type_counts": all_types,
        "target_lines_per_figure": target_lpf,
        "markdown_files": len(rows),
        "total_svgs_referenced": sum(r["svg_count"] for r in rows),
        "total_broken_svgs": sum(len(r["broken_svgs"]) for r in rows),
        "total_suggested_additions": sum(r["suggested_additional_figures"] for r in rows),
        "documents": rows,
    }

    if args.format == "json":
        print(json.dumps(payload, ensure_ascii=False, indent=2))
        return 0

    lines = [
        f"# ドキュメント図解棚卸し（対象: {target} / 目安: {target_lpf}行ごとに1枚）",
        "",
        "| ファイル | 行数 | H2見出し | 既存SVG | リンク切れ | 追加推奨 | 図の型（登場順） |",
        "|---|---:|---:|---:|---:|---:|---|",
    ]
    for r in rows:
        types = " → ".join(t or "?" for t in r["figure_types"]) or "—"
        lines.append(
            f"| `{r['file']}` | {r['lines']} | {r['h2_count']} | {r['svg_count']} | {len(r['broken_svgs'])} | +{r['suggested_additional_figures']} | {types} |"
        )
    if not rows:
        lines.append("| (Markdown ファイルなし) | 0 | 0 | 0 | 0 | 0 | — |")
    if all_types:
        lines += ["", "**図の型の内訳**：" + "、".join(f"`{k}` {v}" for k, v in sorted(all_types.items(), key=lambda kv: -kv[1]))]
    notes = [f"- `{r['file']}`：{w['message']}" for r in rows for w in r["variety_warnings"]]
    if notes:
        lines += ["", "**型の偏り・連続の注意**", *notes]
    print("\n".join(lines))
    return 0


# =====================================================================
# サブコマンド 6: preview（ローカルの Chrome / Edge で PNG にする：AI が目で見て確かめるため）
# =====================================================================

def find_browser(explicit: str | None = None) -> str | None:
    """Chrome / Edge / Chromium の実行ファイルを探す（引数 → 環境変数 VFC_BROWSER → OS ごとの既定の場所）。"""

    candidates: list[str] = []
    if explicit:
        candidates.append(explicit)
    if os.environ.get("VFC_BROWSER"):
        candidates.append(os.environ["VFC_BROWSER"])
    if sys.platform.startswith("win"):
        for base in (os.environ.get("PROGRAMFILES(X86)"), os.environ.get("PROGRAMFILES"), os.environ.get("LOCALAPPDATA")):
            if base:
                candidates.append(os.path.join(base, "Microsoft", "Edge", "Application", "msedge.exe"))
                candidates.append(os.path.join(base, "Google", "Chrome", "Application", "chrome.exe"))
    elif sys.platform == "darwin":
        candidates += [
            "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome",
            "/Applications/Microsoft Edge.app/Contents/MacOS/Microsoft Edge",
            "/Applications/Chromium.app/Contents/MacOS/Chromium",
        ]
    for name in ("google-chrome", "google-chrome-stable", "chromium", "chromium-browser", "microsoft-edge", "msedge", "chrome"):
        found = shutil.which(name)
        if found:
            candidates.append(found)
    for cand in candidates:
        if cand and Path(cand).exists():
            return cand
    return None


def svg_viewbox_size(path: Path) -> tuple[float, float]:
    head = path.read_text(encoding="utf-8-sig", errors="replace")[:4000]
    m = re.search(r'viewBox="\s*[-\d.]+[\s,]+[-\d.]+[\s,]+([\d.]+)[\s,]+([\d.]+)', head)
    if m:
        return float(m.group(1)), float(m.group(2))
    return float(DEFAULT_WIDTH), float(DEFAULT_HEIGHT)


def svg_figure_type(path: Path) -> str:
    head = path.read_text(encoding="utf-8-sig", errors="replace")[:4000]
    m = re.search(r'<svg\b[^>]*\bdata-figure-type="([^"]+)"', head)
    return m.group(1) if m else ""


def browser_screenshot(browser: str, url: str, out_png: Path, width: int, height: int, scale: float, timeout: int) -> bool:
    with tempfile.TemporaryDirectory(prefix="vfc-profile-") as profile_dir:
        cmd = [
            browser, "--headless=new", "--disable-gpu", "--hide-scrollbars", "--no-first-run",
            "--no-default-browser-check", f"--user-data-dir={profile_dir}",
            f"--window-size={width},{height}", f"--force-device-scale-factor={scale}",
            f"--screenshot={out_png}", url,
        ]
        try:
            subprocess.run(cmd, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, timeout=timeout, check=False)
        except subprocess.TimeoutExpired:
            return False
    return out_png.exists() and out_png.stat().st_size > 0


def cmd_preview(args: argparse.Namespace) -> int:
    target: Path = args.input
    if not target.exists():
        raise FileNotFoundError(f"対象パスが存在しません: {target}")
    files = [target] if target.is_file() else sorted(target.glob("*.svg"))
    if not files:
        raise FileNotFoundError(f"SVG が見つかりません: {target}")
    out_dir: Path = args.out_dir
    plan = [{"svg": str(f), "png": str(out_dir / (f.stem + ".png"))} for f in files]
    sheet_png = out_dir / "_sheet.png"
    if args.dry_run:
        print(json.dumps({"dry_run": True, "files": plan, "sheet": str(sheet_png) if args.sheet else None}, ensure_ascii=False, indent=2))
        return 0

    browser = find_browser(args.browser)
    if not browser:
        raise RuntimeError("Chrome / Edge / Chromium が見つかりません。--browser か環境変数 VFC_BROWSER で実行ファイルを指定してください。")
    out_dir.mkdir(parents=True, exist_ok=True)
    made: list[str] = []
    failed: list[str] = []
    width = int(args.width)
    for f in files:
        vw, vh = svg_viewbox_size(f)
        height = max(50, int(round(width * vh / vw)))
        png = (out_dir / (f.stem + ".png")).resolve()
        if png.exists():
            png.unlink()
        ok = browser_screenshot(browser, f.resolve().as_uri(), png, width, height, args.scale, args.timeout)
        (made if ok else failed).append(str(png))

    sheet_made = None
    if args.sheet and files:
        col_w = 780
        cells = []
        heights = []
        for f in files:
            vw, vh = svg_viewbox_size(f)
            heights.append(col_w * vh / vw + 34)
            ftype = svg_figure_type(f) or "type?"
            cells.append(
                f'<figure style="margin:0;background:#fff;border:1px solid #cbd5e1;border-radius:8px;padding:6px">'
                f'<img src="{f.resolve().as_uri()}" style="width:100%;display:block">'
                f'<figcaption style="font:12px sans-serif;color:#334155;margin-top:4px">{esc(f.name)} ・ <b>{esc(ftype)}</b></figcaption></figure>'
            )
        rows_h = sum(max(heights[i:i + 2]) + 10 for i in range(0, len(heights), 2))
        html = (
            '<!DOCTYPE html><html><body style="margin:0;padding:10px;background:#e2e8f0;width:1600px;'
            'display:grid;grid-template-columns:1fr 1fr;gap:10px;align-items:start">' + "".join(cells) + "</body></html>"
        )
        sheet_html = out_dir / "_sheet.html"
        sheet_html.write_text(html, encoding="utf-8")
        if sheet_png.exists():
            sheet_png.unlink()
        if browser_screenshot(browser, sheet_html.resolve().as_uri(), sheet_png.resolve(), 1620, int(rows_h + 30), 1.0, args.timeout):
            sheet_made = str(sheet_png.resolve())

    print(json.dumps({"browser": browser, "pngs": made, "failed": failed, "sheet": sheet_made}, ensure_ascii=False, indent=2))
    return 0 if not failed else 1


# =====================================================================
# CLI パーサー定義
# =====================================================================

def build_parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(
        description="ベクター図解のガード（監査・プレビュー）と補助（素材照会・座標計算・定型生成）のツール。図は AI が SVG を直接描く"
    )
    subparsers = parser.add_subparsers(dest="command", required=True)

    # catalog
    p_cat = subparsers.add_parser("catalog", help="図の型 ID・純粋 SVG ピクトグラム・配色の一覧を表示")
    p_cat.add_argument("--section", choices=["all", "themes", "icons", "archetypes"], default="all", help="表示セクション")
    p_cat.add_argument("--format", choices=["json", "markdown"], default="json", help="出力形式（既定: json）")
    p_cat.set_defaults(func=cmd_catalog)

    # layout
    p_lay = subparsers.add_parser("layout", help="（任意）円環・グリッド・レーンなどの座標を計算")
    p_lay.add_argument(
        "--type",
        choices=["ring", "ellipse", "columns", "grid", "steps", "lanes", "radial", "fan"],
        required=True,
        help="レイアウト種別",
    )
    p_lay.add_argument("--count", type=int, default=4, help="ノード・列・段数（既定: 4）")
    p_lay.add_argument("--width", type=float, default=DEFAULT_WIDTH, help="キャンバス幅（既定: 960）")
    p_lay.add_argument("--height", type=float, default=DEFAULT_HEIGHT, help="キャンバス高さ（既定: 440）")
    p_lay.add_argument("--margin-x", type=float, default=32.0, help="左右余白")
    p_lay.add_argument("--margin-top", type=float, default=64.0, help="上余白（タイトル領域含む）")
    p_lay.add_argument("--margin-bottom", type=float, default=32.0, help="下余白")
    p_lay.add_argument("--gap", type=float, default=20.0, help="要素間隔")
    p_lay.add_argument("--rx", type=float, help="円環/楕円の横半径")
    p_lay.add_argument("--ry", type=float, help="円環/楕円の縦半径")
    p_lay.add_argument("--start-angle", type=float, default=-90.0, help="開始角度（度、-90=12時方向）")
    p_lay.add_argument("--cols", type=int, help="grid 時の列数")
    p_lay.add_argument("--in-count", type=int, default=3, help="fan 時の左入力数")
    p_lay.add_argument("--out-count", type=int, default=4, help="fan 時の右出力数")
    p_lay.set_defaults(func=cmd_layout)

    # render
    p_ren = subparsers.add_parser("render", help="（任意・量産用の補助）中間設計 JSON から定型の SVG を生成")
    p_ren.add_argument("--spec", "--input", dest="spec", type=Path, required=True, help="中間設計 JSON ファイルパス")
    p_ren.add_argument("--output", type=Path, help="出力先 SVG ファイルパス（省略時は標準出力へ SVG 出力）")
    p_ren.add_argument("--theme", choices=list(THEMES.keys()), help="テーマ配色を上書き指定")
    p_ren.add_argument("--motion", choices=["auto", "on", "off"], default="auto", help="アニメーション制御（既定: auto＝JSON 既定 false の静止画）")
    p_ren.add_argument("--image-mode", choices=["auto", "link", "embed"], default="auto", help="image 要素の扱い（auto: JSON指定 / link: 相対参照 / embed: Base64埋め込み）")
    p_ren.add_argument("--profile", choices=list(AUDIT_PROFILES.keys()), default="icon-rich", help="生成後自動監査のプロファイル")
    p_ren.add_argument("--dry-run", action="store_true", help="ファイルを書き込まずに生成予定と品質監査結果を表示")
    p_ren.add_argument("--force", action="store_true", help="既存出力ファイルの上書きを許可")
    p_ren.add_argument("--verbose", action="store_true", help="進捗情報を標準エラー出力へ表示")
    p_ren.set_defaults(func=cmd_render)

    # audit
    p_aud = subparsers.add_parser("audit", help="SVG の XML・文字の重なり/はみ出し・極小文字・太い線・不要アニメ・画像リンク・図の型の偏りを監査")
    p_aud.add_argument("--input", type=Path, required=True, help="監査対象の SVG ファイルまたはディレクトリ")
    p_aud.add_argument("--profile", choices=list(AUDIT_PROFILES.keys()), default="icon-rich", help="監査プロファイル（既定: icon-rich）")
    p_aud.add_argument("--max-chars", type=int, help="総文字数の警告上限を上書き")
    p_aud.add_argument("--max-label-chars", type=int, help="1ラベル文字数の警告上限を上書き")
    p_aud.add_argument("--min-visual-ratio", type=float, help="非矩形図形/rect 比率の下限を上書き")
    p_aud.add_argument("--min-visual-shapes", type=int, help="非矩形図形数の下限を上書き")
    p_aud.add_argument("--min-font-size", type=float, help="最小フォントサイズの下限を上書き")
    p_aud.add_argument("--max-animations", type=int, help="アニメーション要素数の警告上限（既定: 0＝静止画原則）")
    p_aud.add_argument("--allow-motion", action="store_true", help="動きに明確な意味がある図の監査時にアニメーション警告を緩和")
    p_aud.add_argument("--exclude", default=".git,node_modules,.venv,dist,build", help="ディレクトリ走査時の除外名（カンマ区切り）")
    p_aud.add_argument("--format", choices=["json", "text"], default="text", help="出力形式（既定: text）")
    p_aud.add_argument("--strict", action="store_true", help="警告がある場合も終了コード 1 を返す")
    p_aud.add_argument("--force-profile", action="store_true", help="SVG の data-audit-profile を無視して --profile を全ファイルに使う")
    p_aud.add_argument(
        "--copy-register",
        choices=list(COPY_REGISTERS),
        default="auto",
        help="日本語コピーの文脈レジスタ（既定: auto＝SVG の data-copy-register を採用、未指定時は全文脈共通ルールのみ）",
    )
    p_aud.add_argument("--copy-allow", help="awkward_copy 検査で許容する固有語（カンマ区切り）")
    p_aud.set_defaults(func=cmd_audit)

    # plan-docs
    p_pln = subparsers.add_parser("plan-docs", help="Markdown 文書群の図解密度・SVG リンク切れ・文書ごとの図の型の偏りを棚卸し")
    p_pln.add_argument("--input", type=Path, required=True, help="対象ディレクトリまたは Markdown ファイル")
    p_pln.add_argument("--target-lines-per-figure", type=int, default=60, help="図1枚あたりの目安行数（既定: 60）")
    p_pln.add_argument("--exclude", default=".git,node_modules,.venv,dist,build,output", help="除外ディレクトリ名（カンマ区切り）")
    p_pln.add_argument("--format", choices=["json", "markdown"], default="json", help="出力形式（既定: json）")
    p_pln.set_defaults(func=cmd_plan_docs)

    # preview
    p_pre = subparsers.add_parser("preview", help="SVG をローカルの Chrome / Edge で PNG にして目で確かめる（一覧シートも作れる）")
    p_pre.add_argument("--input", type=Path, required=True, help="SVG ファイル、または SVG が入ったフォルダ")
    p_pre.add_argument("--out-dir", type=Path, required=True, help="PNG の出力先（作業用フォルダを推奨。同名の PNG は作り直す）")
    p_pre.add_argument("--width", type=float, default=960, help="PNG の幅（既定: 960。高さは viewBox の比率で決まる）")
    p_pre.add_argument("--scale", type=float, default=1.0, help="拡大率（既定: 1。細部を見たいときは 2）")
    p_pre.add_argument("--sheet", action="store_true", help="全 SVG を 2 列に並べた一覧シート _sheet.png も作る（型の偏りを一目で見る）")
    p_pre.add_argument("--browser", help="Chrome / Edge の実行ファイル（省略時は自動検出、または環境変数 VFC_BROWSER）")
    p_pre.add_argument("--timeout", type=int, default=60, help="1 枚あたりの待ち時間の上限（秒）")
    p_pre.add_argument("--dry-run", action="store_true", help="作る予定の PNG だけを表示する")
    p_pre.set_defaults(func=cmd_preview)

    return parser


def main(argv: list[str] | None = None) -> int:
    configure_stdio()
    args = build_parser().parse_args(argv)
    return args.func(args)


if __name__ == "__main__":
    try:
        raise SystemExit(main())
    except Exception as exc:
        print(f"Error: {exc}", file=sys.stderr)
        raise SystemExit(1)
