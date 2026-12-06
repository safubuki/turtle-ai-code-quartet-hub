# ドキュメント一覧

Turtle AI Code Quartet Hub の資料を、目的別にまとめています。各ファイルの内容は下の一覧から確認できます。

整理日: 2026-11-12

## まず読みたい資料

| 知りたいこと | 読む資料 |
|---|---|
| AI のフックを設定し、完了通知が届く仕組みを知りたい | [AI の作業通知：フック設定と通知の流れ](guides/ai-notification-hooks.md) — 基本から実装までのベクター図付き |
| UI アニメーションの設計・使い分け・他アプリへの応用を知りたい | [UI アニメーション設計・実装ガイド](guides/ui-animation-guide.md) — シーン別一覧・5 層構造・フェイルセーフのベクター図付き |
| データ容量が増えた原因や診断コードを調べたい | [容量の解析・診断コード一覧](guides/data-folder-diagnostics.md) |
| IDE・CLI の起動やスロット管理の設計を知りたい | [複数アプリケーション起動の仕様](design/multi-application-launcher-spec.md) |
| 画面を安全に検証したい | [WPF UI の検証手順](development/wpf-ui-validation.md) |

## フォルダの役割

```text
docs/
├── index.md          ← 資料を探す入口（このページ）
├── guides/           ← 利用方法・機能の仕組み・診断コード
├── design/           ← 設計仕様・実装計画・検証記録
├── development/      ← 開発・画面検証の手順
├── investigations/   ← 不具合の原因調査・修正の経緯
└── assets/           ← ドキュメントから参照する SVG・画像
```

## 利用ガイド — `guides/`

| ファイル | この資料の内容 |
|---|---|
| [ai-notification-hooks.md](guides/ai-notification-hooks.md) | 現在の AI フック設定、設定ファイルの場所、通知がカルテットハブへ届く経路、バッジの見方、通知が届かないときの確認方法。 |
| [ui-animation-guide.md](guides/ui-animation-guide.md) | 本体起動・終了・最小化（タスクバーのボタンへ吸い込み）と復元（ボタンから広がる）、モード切替、ワークスペース起動／終了（5 層遮蔽・1 つずつランプ点灯・完了ワンクッション）、AI 通知のアニメーション設計と WPF 実装原則・5 重フェイルセーフ。 |
| [data-folder-diagnostics.md](guides/data-folder-diagnostics.md) | システムモニタの容量解析で表示する診断コード、容量増加の原因、対処方法と開発側の改善案。 |

## 設計・実装計画 — `design/`

| ファイル | この資料の内容・位置付け |
|---|---|
| [multi-application-launcher-spec.md](design/multi-application-launcher-spec.md) | IDE・CLI・補助アプリの分類、起動・配置・保存、画面構成の設計仕様。過去の画面仕様や後からの追記も含む設計資料。 |
| [micro-mode-ui-concepts.md](design/micro-mode-ui-concepts.md) | 極小表示（Micro モード）の UI/UX 改善比較（案 A〜C）、採用した円形オービット・ダイヤル（案 B）の仕様、および将来再利用できる超極小宝石展開（案 C）の設計メモ。 |
| [system-monitor-recovery-plan.md](design/system-monitor-recovery-plan.md) | フォルダ分類の折りたたみと、VS Code の終了・復旧機能の仕様・実装計画・検証記録。記載された実装フェーズは完了済み。 |

## 開発・検証 — `development/`

| ファイル | この資料の内容 |
|---|---|
| [wpf-ui-validation.md](development/wpf-ui-validation.md) | 実ウィンドウや利用者の保存状態へ影響を与えず、WPF 画面を非表示で描画・検証する手順。 |

## 不具合調査・修正記録 — `investigations/`

調査当時の現象・原因・修正内容・検証範囲を残した資料です。記載された環境固有のパス、テスト件数、未検証事項は、その調査時点の記録として読んでください。

| ファイル | この資料の内容 |
|---|---|
| [antigravity-close-memory-analysis-2026-08-24.md](investigations/antigravity-close-memory-analysis-2026-08-24.md) | 終了操作後にウィンドウが残る問題とメモリ使用を調べ、終了確認の修正を記録した報告。 |
| [antigravity-cli-detection-analysis-2026-10-03.md](investigations/antigravity-cli-detection-analysis-2026-10-03.md) | Antigravity CLI の検出漏れ、初回判断の訂正、探索先の追加を記録した報告。 |
| [vscode-proxy-persistence-analysis-2026-10-07.md](investigations/vscode-proxy-persistence-analysis-2026-10-07.md) | 専用プロファイルのプロキシ設定が起動時に戻る原因と、設定保持の修正記録。 |
| [manual-window-focus-analysis-2026-10-12.md](investigations/manual-window-focus-analysis-2026-10-12.md) | IDE の直接最大化・復元と、ハブのフォーカス状態が競合する問題の調査・修正記録。 |
| [window-layer-buttons-analysis-2026-10-14.md](investigations/window-layer-buttons-analysis-2026-10-14.md) | 最前面・最背面操作で起きるウィンドウの前後関係の競合と、その修正・検証記録。 |
| [memory-warning-analysis-2026-11-07.md](investigations/memory-warning-analysis-2026-11-07.md) | メモリバーと警告文・アイコン色の不一致を調べ、判定基準を統一した修正記録。 |

## 図・画像 — `assets/`

| ファイル | 使用する資料・内容 |
|---|---|
| [display-modes.svg](assets/display-modes.svg) / [display-modes.png](assets/display-modes.png) | 標準・縮小・極小の 3 つの表示モードを並べた図（README で使用）。実際の画面を見本データで描画したものを SVG に埋め込み、PNG は SVG から書き出したもの。極小表示は円形ダイヤルの普段（半透明）とマウスを乗せたときの 2 つの状態を載せている。 |
| [readme-overview-map.svg](assets/readme-overview-map.svg) | README 用：控え 40 件・3 表示モード・2×2 スロット（A〜D）・IDE / CLI / AI アプリ＆連携の全体構成図。 |
| [readme-daily-loop.svg](assets/readme-daily-loop.svg) | README 用：控えから配置 → 一括起動・2×2 整列 → 1 面集中⇄4 面 → AI 通知で戻る、日々の 4 ステップ正円サイクル図。 |
| [readme-ai-notify-states.svg](assets/readme-ai-notify-states.svg) | README 用：AI 作業通知の光のサイン（緑 LED 周回・青ホタル点滅・複数会話・■ 停止ボタン）と経過時間の共通時間軸比較図。 |
| [readme-ops-toolbox.svg](assets/readme-ops-toolbox.svg) | README 用：GitHub（PR 受信箱・6 ページ直行）・フォルダ起動と、システム監視・容量解析・ディスク整理・VS Code 復旧の 6 ツール一覧図。 |
| [readme-profile-compare.svg](assets/readme-profile-compare.svg) | README 用：VS Code プロファイル設定の標準共有（既定）とスロット専用を 5 つの共通軸で比較する図。 |
| [readme-setup-and-launch.svg](assets/readme-setup-and-launch.svg) | README 用：.NET 10 SDK 導入から開発起動・配布ビルド・Windows 起動ブロック診断・対処／署名までの 4 ステップ図。 |
| [ai-notification-who-moves.svg](assets/ai-notification-who-moves.svg) | 色が変わるまでに動く5つ。AIツールの判断、フックのプログラムの起動、カルテットハブへの短い知らせ、スロットの判断、バッジの色。 |
| [ai-notification-flow.svg](assets/ai-notification-flow.svg) | AI フックの設定ファイルから、通知スクリプト、カルテットハブ、対象スロットへ届く全体の流れ。 |
| [ai-notification-states.svg](assets/ai-notification-states.svg) | AI の作業中・完了・確認中・中断と、バッジ表示の関係。青は完了だけ。 |
| [animation-scenes-map.svg](assets/animation-scenes-map.svg) | 本体起動・終了、モード切替、ワークスペース起動／終了、AI 通知の 5 シーン別アニメーション一覧マップ。 |
| [animation-five-layer-architecture.svg](assets/animation-five-layer-architecture.svg) | 中央 HUD〜黒い全画面シールド〜裏の実ウィンドウの 5 層 Z 順構造と、起動・終了タイムラインの違い。 |
| [animation-wpf-pitfalls-and-failsafe.svg](assets/animation-wpf-pitfalls-and-failsafe.svg) | WPF で必ず避けるべき 5 大落とし穴と、黒画面残留・操作不能を防ぐ 5 重フェイルセーフ構造。 |

SVG は [フック設定の解説](guides/ai-notification-hooks.md) から画像として参照しています。ブラウザで開いたり拡大したりしても、文字や線が鮮明に表示されます。

## 読むとき・追加するときの目安

- 資料内のコマンドは、特記がなければリポジトリのルートから実行します。`src/...` や `scripts/...` と書かれたコード上のパスも、ルートを基準にしています。
- 2026-11-12 に、直下の既存16文書を上記のカテゴリへ移動しました。ファイル名は維持しているので、旧パスを見かけた場合はこの一覧から同じ名前の移動先を探せます。
- 新しい文書は目的に合うフォルダへ置き、この一覧に用途を1行追加してください。説明図・画像は `assets/` に置き、本文から相対パスで参照します。
