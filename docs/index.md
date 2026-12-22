# ドキュメント一覧

Turtle AI Code Quartet Hub の資料を、目的別にまとめています。各ファイルの内容は下の一覧から確認できます。

整理日: 2026-11-12

## まず読みたい資料

| 知りたいこと | 読む資料 |
|---|---|
| AI のフックを設定し、完了通知が届く仕組みを知りたい | [AI の作業通知：フック設定と通知の流れ](guides/ai-notification-hooks.md) — 基本から実装までのベクター図付き |
| UI アニメーションの設計・使い分け・他アプリへの応用を知りたい | [UI アニメーション設計・実装ガイド](guides/ui-animation-guide.md) — シーン別一覧・5 層構造・フェイルセーフのベクター図付き |
| データ容量が増えた原因や診断コードを調べたい | [容量の解析・診断コード一覧](guides/data-folder-diagnostics.md) |
| AI の作業中・完了が表示されない原因（N13 などの診断コード）を調べたい | [AI の作業通知の解析・診断コード一覧](guides/ai-notify-diagnostics.md) |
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
| [ai-notification-hooks.md](guides/ai-notification-hooks.md) | 現在の AI フック設定、設定ファイルの場所、通知がカルテットハブへ届く経路、バッジの見方、通知が届かないときの確認方法、VS Code の GitHub Copilot でフックが使えないときのつなぎの表示。 |
| [ui-animation-guide.md](guides/ui-animation-guide.md) | 本体起動・終了・最小化（タスクバーのボタンへ吸い込み）と復元（ボタンから広がる）、モード切替、ワークスペース起動／終了（5 層遮蔽・1 つずつランプ点灯・完了ワンクッション）、AI 通知のアニメーション設計と WPF 実装原則・5 重フェイルセーフ。 |
| [data-folder-diagnostics.md](guides/data-folder-diagnostics.md) | システムモニタの容量解析で表示する診断コード、容量増加の原因、対処方法と開発側の改善案。 |
| [ai-notify-diagnostics.md](guides/ai-notify-diagnostics.md) | 「通知を解析」で確かめる内容（受け口・PowerShell・登録・AI ツール側の設定と管理ポリシー・ログ）、診断コード、修復の範囲と開発側の改善案。 |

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
| [vscode-proxy-persistence-analysis-2026-10-07.md](investigations/vscode-proxy-persistence-analysis-2026-10-07.md) | 専用プロファイルのプロキシ設定が起動時に戻る原因と、設定保持の修正記録（引き継ぎは 2026-12-22 の資料で更新）。 |
| [manual-window-focus-analysis-2026-10-12.md](investigations/manual-window-focus-analysis-2026-10-12.md) | IDE の直接最大化・復元と、ハブのフォーカス状態が競合する問題の調査・修正記録。 |
| [window-layer-buttons-analysis-2026-10-14.md](investigations/window-layer-buttons-analysis-2026-10-14.md) | 最前面・最背面操作で起きるウィンドウの前後関係の競合と、その修正・検証記録。 |
| [memory-warning-analysis-2026-11-07.md](investigations/memory-warning-analysis-2026-11-07.md) | メモリバーと警告文・アイコン色の不一致を調べ、判定基準を統一した修正記録。 |
| [vscode-settings-unify-analysis-2026-12-22.md](investigations/vscode-settings-unify-analysis-2026-12-22.md) | 単体の VS Code で変えた設定がパネルへ届かない原因、AI のモデル設定の保存場所、更新を妨げる残留プロセスの調査と修正記録。 |

## 図・画像 — `assets/`

| ファイル | 使用する資料・内容 |
|---|---|
| [display-modes.svg](assets/display-modes.svg) / [display-modes.png](assets/display-modes.png) | 標準・縮小・極小の 3 つの表示モードを並べた図（README で使用）。実際の画面を見本データで描画したものを SVG に埋め込み、PNG は SVG から書き出したもの。極小表示は円形ダイヤルの普段（半透明）とマウスを乗せたときの 2 つの状態を載せている。 |
| [readme-overview-scene.svg](assets/readme-overview-scene.svg) | README 用：スロット A のカードの `CLI ▾` から Claude CLI を選ぶと、モニターの 2×2 のうち左上が同じ位置のまま VS Code からターミナルに差し替わる情景図（中央に極小表示のハブ）。 |
| [readme-reserve-swap.svg](assets/readme-reserve-swap.svg) | README 用：控えのカードを選ぶ → スロットが「▶ ここに表示」に変わる → 入れ替わり、元のワークスペースが控えへ戻る、の 3 コマ図。 |
| [readme-ai-notify-card.svg](assets/readme-ai-notify-card.svg) | README 用：作業中（緑の光の筋・経過時間・停止ボタン）と完了（青い枠・止まった時計）のカードを並べ、番号で各部の意味を示す解剖図。 |
| [readme-monitor-zoom.svg](assets/readme-monitor-zoom.svg) | README 用：タイトルバーの PR 赤丸とシステムモニタの色、GitHub ボタンの右クリックメニュー（6 ページ）、システムモニタ内の容量解析・ディスク整理・VS Code 復旧を示す図。 |
| [readme-setup-branches.svg](assets/readme-setup-branches.svg) | README 用：.NET 10 SDK の準備から、開発（`Build-Panel.ps1 -Run`）と配布（`publish.bat`）へ分かれ、起動を止められたら `Test-LaunchBlockers.ps1` で直す分かれ道の図。 |
| [readme-profile-folders.svg](assets/readme-profile-folders.svg) | README 用：`useDedicatedUserDataDirs` の標準（共有）とスロット専用で、窓と VS Code 設定フォルダのつながり方・容量・プロキシの違いを比べる図。 |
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
