# Turtle AI Code Quartet Hub

**4 つの開発ワークスペース（スロット A〜D）を 2×2 に整列し、IDE・AI CLI・AI アプリをひとつの小さなパネルから自在に操る Windows 向け開発ランチャー**です。

複数案件・複数 AI エージェント・複数ターミナルを行き来する作業を、迷わず素早く切り替えられるように設計しています。

- [全体像と対応アプリ](#全体像と対応アプリ)
- [3 つの表示モード](#3-つの表示モード)
- [日々の使い方と基本操作](#日々の使い方と基本操作)
- [AI の作業通知](#ai-の作業通知)
- [GitHub 連携とシステム監視・保守](#github-連携とシステム監視保守)
- [導入・起動・配布ビルド](#導入起動配布ビルド)
- [CLI インストール例](#cli-インストール例)
- [設定とプロファイル管理](#設定とプロファイル管理)
- [データとプライバシー](#データとプライバシー)
- [関連ドキュメント・ライセンス](#関連ドキュメントライセンス)

---

## 全体像と対応アプリ

![小さなハブ 1 つで、4 つのワークスペースを同じ位置のまま IDE と AI CLI に差し替える](docs/assets/readme-overview-scene.svg)

VS Code を 4 画面で並べるだけのツールではなく、**同じワークスペースを同じ位置（象限）のまま、IDE と AI CLI のあいだで瞬時に差し替えられる**のが特徴です。CLI は対象フォルダをカレントディレクトリにしてターミナルで開くため、毎回 `cd` で移動する手間がありません。

| カテゴリ | 対応ツール | 起動・使い方のポイント |
|---|---|---|
| **IDE（2 種）** | VS Code / Google Antigravity IDE | 各スロットから選択して起動。起動中に別アプリを押すと閉じて同じ位置へ開き直す |
| **CLI（5 種）** | Codex / GitHub Copilot / Antigravity (`agy`) / Grok Build / Claude CLI | 標準表示は各カードの `CLI ▾` ポップオーバーに集約。対象フォルダ直下で起動 |
| **AI アプリ（3 種）** | `GPT/Codex` / Claude / Antigravity2（Windows アプリ版） | 左端の `✦ AIアプリ ▾` ポップオーバーから 1 クリックで起動（標準・縮小・極小共通） |

---

## 3 つの表示モード

作業の段階に合わせて、タイトルバー右上のシルエットアイコン（または極小ダイヤル上弧・タスクバーの Jump List）から**どのモードへも直接切り替えられます**。

![標準表示・縮小表示・極小表示の 3 つの表示モード](docs/assets/display-modes.png)

- **標準表示（フル 4 タイル）**  
  4 スロットのすべての操作を行うメイン画面です。各カードに `VS Code` / `Antigravity` / `CLI ▾` と、下段のフォルダ・GitHub・画面移動・控え移動・起動ボタンを備え、最下部 1 行に `最前面` / `最背面` / `非表示` / `すべて閉じる` / `▶ 一括起動` をまとめています。
- **縮小表示（横長スリムバー・最小幅 403 DIP）**  
  作業中に邪魔にならず常駐させる操作バーです。各スロットの `V` / `A` ボタン（V は青枠、A は多色枠）で IDE を切り替え、状態ボタン（緑の `起`／赤の `停`）で起動・終了できます。中央の **4 タイルボタン** は左クリックで全ウィンドウの非表示／表示、右クリックで `一括起動`・`すべて閉じる` を呼び出せます。カード右クリックから標準表示と同じ操作一式も使えます。
- **極小表示（直径 116 DIP の円形オービット・ダイヤル）**  
  4 分割画面の中央交差点へ置いても角が視界を遮らない真円ダイヤルです。
  - **ゴースト透過**: 普段は半透明（既定 `30%`）で待機し、右クリックメニューから `10%〜90%`（10% 刻み）または `透過しない（100%）` へ変更・保存できます。AI 完了時だけは自動で濃く表示され、見落としを防ぎます。
  - **ホバー展開**: マウスを乗せると不透明になり、周囲へボタンが開花します（上弧：標準／縮小／最小化／閉じる、左弧：ダウンロード／PR 受信箱＋赤丸、下弧：`AIアプリ`／`前`／`背`／`控え`）。
  - **安全操作**: 4 扇・中央ボタンのドラッグで移動でき、中央ボタン右クリックで `一括起動`・`すべて閉じる` を実行できます。未起動スロットの誤起動を防ぐため、起動は右クリックメニューから明示的に行います。

> **心地よい操作感とタスクバー連携**  
> モード切替の四角 ⇄ 真円モーフィング、タスクバーボタンへ吸い込まれる最小化・復元、一括起動／一括終了時の 5 層遮蔽＆1 つずつランプ点灯演出（OS のアニメーション設定を尊重）、黒×緑の読みやすい自動改行ツールチップ、タスクバー Jump List 操作に対応しています。詳しくは [UI アニメーション設計・実装ガイド](docs/guides/ui-animation-guide.md) を参照してください。

---

## 日々の使い方と基本操作

![控えのカードを選び、入れ替えたいスロットを押すだけで入れ替わる 3 コマ](docs/assets/readme-reserve-swap.svg)

### 1. 控え一覧（最大 40 件）でプロジェクトを整理する

パネル横へ引き出せる `控え一覧 >` に、最大 40 件（1 行 4 枚 × 10 行）のワークスペースを保存できます。

- **スロットへ配置**: カードをクリックすると本体スロット A〜D が「▶ ここに表示」に変わり、押したスロットと入れ替わります（ドラッグ＆ドロップでも配置可能。再クリックまたは `Esc` で解除）。
- **整理とカスタマイズ**: カードのダブルクリックで名前変更、カード同士のドラッグで並べ替え、右クリックで**名前付き区切り線**の追加・削除ができます（縮小・極小表示の控え一覧はスクロールバー非表示のままマウスホイールでスクロール可能）。
- **控えカードの右クリック操作**: スロット A〜D への表示、フォルダの登録／変更、名前編集、エクスプローラー／GitHub 各ページで開く、控えのクリアをまとめて実行できます。

### 2. 起動・差し替え・1 面フォーカス切替

- **一括起動と個別差し替え**: `▶ 一括起動` で未起動スロットを 2×2 に整列起動します。起動中に別 IDE / CLI を選ぶと、現在のウィンドウを閉じて同じ象限へ開き直します。
- **1 面フォーカス ⇄ 4 面表示**: スロットボタンで 1 面集中表示と 4 面表示を切り替えます。管理中ウィンドウを直接最大化・復元しても状態が自動連動し（約 1 秒周期）、手動最小化したウィンドウは勝手に復元しません。
- **スロット情報のクリア**: カード右上の消しゴムアイコンで、ハブに登録したスロット情報（タイトル・パス・選択アプリ）だけを確認付きで消せます。実際のフォルダやファイルは一切削除されません。

---

## AI の作業通知

![AI の作業通知：緑の光は作業中、青は完了。カードの各部の見方](docs/assets/readme-ai-notify-card.svg)

Claude Code / Codex / GitHub Copilot / Grok / Antigravity の**公式フック機能だけ**を使い、画面やログからの推測なしで作業中・完了をリアルタイム表示します。IDE のチャット欄・CLI のどちらで使っても同じ色・動きで通知されます。

> 会社の設定などで **VS Code の GitHub Copilot のフックが使えない PC** では、歯車設定の「VS Code の GitHub Copilot をフックなしで表示する」（既定オフ）をオンにすると、PC に残る会話の記録から同じ表示をします。完了は最大 1 分ほど遅れることがあります。[くわしく](docs/guides/ai-notification-hooks.md#vs-code-の-github-copilot-でフックが使えないとき)

- **複数会話の独立管理**: 同じウィンドウ内で複数の AI 会話を並行実行しても会話ごとに管理し（1 スロット最大 8 件）、**作業中の会話 1 つにつき 1 筋（最大 4 筋）の緑 LED** がカード枠線（極小表示は本体円の外周）を滑らかに周回します。先に 1 つ完了しても他の会話の作業中表示は消えません。
- **経過時間と再起動復元**: 作業中は小さなストップウォッチ（例: `12:05`）が進み、応答完了で時計を止めて所要時間を青で表示し続けます。未確認の青表示は、対象ウィンドウが開いていればハブを再起動しても復元され、ツールチップで完了時刻を確認できます。
- **手動停止と一括リセット**: Copilot の停止ボタンなど、ツール側から中断通知が届かない場合は、作業中だけカード右上に出る **`■` 停止ボタン**（縮小・極小は右クリックメニュー）で表示だけを止められます。全スロットを一括で待機へ戻すときは、歯車設定の `AI 状態をリセット` を使います。

### フックの有効化手順

1. タイトルバーの歯車アイコンから設定を開き、**「AI の作業通知」→ `フックを設定`** を押します。
2. **Codex** は設定後に承認が必要です。「Codex のフックが承認待ちです」と出たら **`内容を見て承認`** を押し、Codex で新しい会話を始めるか VS Code のウィンドウを再読み込みしてください（承認するまで作業中・完了は表示されません）。**Grok** と **Antigravity** は設定後、開いているセッションやウィンドウを開き直すと反映されます。
3. 各行の `フォルダ` / `設定を見る` から実ファイルを確認でき、`仕組みを見る` からオフライン図解ガイドをアプリ内で閲覧できます。設定先の詳細やツールごとの挙動差は [AI の作業通知：フック設定と通知の流れ](docs/guides/ai-notification-hooks.md) を参照してください。
4. 作業中・完了が表示されないときは **`通知を解析`** を押します。ハブの受け口、PowerShell の実行制限（グループポリシー・制限付き言語モード・起動の遅さ）、Git Bash 経由の経路、各ツールの登録、`disableAllHooks` や管理者が配布する設定、Codex のフックの承認、今日届いた知らせを調べて診断コード（N13 など）で示し、通知スクリプトや登録の不足は `直せる問題を修復` で直せます。コードの意味は [AI の作業通知の解析 診断コード一覧](docs/guides/ai-notify-diagnostics.md) を参照してください。

---

## GitHub 連携とシステム監視・保守

![タイトルバーで PR の新着と PC の状態を確かめ、システムモニタで解析・整理・復旧する](docs/assets/readme-monitor-zoom.svg)

タイトルバーと各カードに、日々の開発効率と PC の安定動作を支えるツールをまとめています。

- **Pull Request 受信箱**: GitHub CLI（`gh`）がサインイン済みなら約 3 分ごとに未読 PR 通知（コメント・レビュー・レビュー依頼・CI 結果など）を確認し、新着があると赤丸を表示します（開くと既読になり消灯）。
- **GitHub 6 ページ直行**: 標準表示の GitHub ボタンは左クリックでリポジトリトップ（Code）、**右クリックで `Code` / `Issues` / `Pull Requests` / `Actions` / `Projects` / `Settings` へ直接ジャンプ**できます（縮小・極小・控え一覧は右クリックの「GitHub を開く」サブメニューから利用可能）。
- **システムモニタ**: タイトルバーのアイコン色（緑＝正常／黄＝注意／赤＝警告）で CPU・メモリ・ディスク・ページファイルの最悪状態を一目で把握でき、開くとリアルタイム使用率と折りたたみ式のフォルダ別容量を確認できます。
- **容量解析・ディスク整理・VS Code 復旧**:
  - **容量解析（虫眼鏡ボタン）**: Hub データ・VS Code・Antigravity IDE の容量肥大原因を読み取り専用で診断し、診断コード（`H1`・`V3` 等）で表示します（詳細は [容量の解析と診断コード](docs/guides/data-folder-diagnostics.md)）。
  - **ディスク整理**: 不要キャッシュ等の削除候補を **安全／注意／保持** の 3 段階ラベル付きでスキャンし、確認のうえ整理できます。
  - **VS Code の終了・復旧**: VS Code（通常版 / Insiders）のプロセスを「裏に残っているもの」と「使用中」に分けて表示します。更新に失敗するときは **残っているものだけ終了** を選ぶと、開いている窓に触れずに片付けられます。応答しないときは **すべて強制終了** も選べます。残っていることに気付いたらハブが一度だけ知らせますが、自動では終了しません（管理者起動のプロセスがある場合のみ、その対象に限って管理者確認を行います）。

---

## 導入・起動・配布ビルド

![開発は Build-Panel、配布は publish.bat、起動を止められたら診断スクリプト](docs/assets/readme-setup-branches.svg)

### 必要環境

- **必須**: Windows 10 / Windows 11、.NET 10 SDK、VS Code（`code` コマンド。使えない場合は設定の `codeCommand` に `Code.exe` のパスを指定）
- **任意**: Google Antigravity IDE、Codex / GitHub Copilot / Antigravity / Grok Build / Claude CLI、Codex / Claude / Antigravity2 の Windows アプリ版、GitHub CLI（`gh`）

### 1. .NET 10 SDK の導入

```powershell
winget install --id Microsoft.DotNet.SDK.10 --exact --accept-package-agreements --accept-source-agreements
```

導入後に新しい PowerShell を開き、`dotnet --list-sdks` と `dotnet --info` で認識を確認してください。

### 2. 開発起動（推奨: `Build-Panel.ps1`）

`dotnet build` / `dotnet run` は既定の `bin\Debug` を使うため、本体が起動中だと exe のロックで失敗することがあります。反復確認ではロックを回避する `Build-Panel.ps1` がおすすめです。

```powershell
# ビルドしてそのまま起動
.\scripts\Build-Panel.ps1 -Run

# ビルドのみ
.\scripts\Build-Panel.ps1
```

スクリプト実行が無効な PC では、次のように実行します。

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\Build-Panel.ps1 -Run
```

通常コマンドでビルド・実行する場合:

```powershell
dotnet build .\src\TurtleAIQuartetHub.Panel\TurtleAIQuartetHub.Panel.csproj
dotnet run --project .\src\TurtleAIQuartetHub.Panel\TurtleAIQuartetHub.Panel.csproj
```

### 3. 配布用の自己完結型 exe ビルド（`publish.bat`）

```powershell
.\publish.bat
```

- 出力先は `dist\turtle-ai-quartet-hub\TurtleAIQuartetHub.exe` です。配布時は同フォルダの `LICENSE.txt` と設定例ごとまとめて渡してください。
- 実行前に本体が起動している場合は自動終了してロックを解除してから発行します（管理中の VS Code やターミナル等の子プロセスは終了しません）。
- NuGet 復元に失敗した場合は公式 `https://api.nuget.org/v3/index.json` へ自動フォールバックして再試行します。オフライン端末へは接続可能な PC で発行した `dist\turtle-ai-quartet-hub` フォルダをそのまま配布できます。

<details>
<summary>手動の <code>dotnet publish</code> コマンドを表示</summary>

```powershell
dotnet publish .\src\TurtleAIQuartetHub.Panel\TurtleAIQuartetHub.Panel.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -p:NuGetAudit=false -p:RestoreIgnoreFailedSources=true -o .\dist\turtle-ai-quartet-hub
```

</details>

### 4. Windows の警告で起動できないとき（ブロック診断とコード署名）

自分でビルドした未署名 exe は、Windows の安全機能によって起動を止められることがあります（不具合ではありません）。次のコマンドで原因と対処を自動確認できます（Windows の設定は変更しません）。

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\Test-LaunchBlockers.ps1
```

`Build-Panel.ps1` と `publish.bat` もビルド時に自動でチェックし、変更が必要な場合だけ案内します。主に次の 2 点を見直します。

1. **スマート アプリ コントロール（Smart App Control）をオフにする**（原因の大半）  
   `Windows セキュリティ > アプリとブラウザーの制御 > スマート アプリ コントロールの設定 > オフ`（「評価」も自動オンになる場合があるためオフにします。2026年4月以降の更新が入った Windows 11 は後からオンに戻せますが、それ以前は PC 初期化が必要です）
2. **アプリの入手先を「場所を選ばない」にする**（「Microsoft 検証済みアプリではありません」と出た場合）  
   `設定 > アプリ > アプリの詳細設定 > アプリの入手先の選択 > 場所を選ばない`

<details>
<summary>Smart App Control をオンのまま使いたい場合（正規コード署名 <code>publish.bat --sign</code>）</summary>

自己署名証明書では解決しません。Microsoft Trusted Root Program に含まれる認証局のコード署名証明書を Windows の `CurrentUser/My` または `LocalMachine/My` へ用意し、環境変数を設定して発行します（秘密鍵やパスワードはリポジトリに保存しません）。

```powershell
$env:TURTLE_CODE_SIGN_THUMBPRINT = '<証明書の40文字の拇印>'
$env:TURTLE_CODE_SIGN_TIMESTAMP_URL = '<発行元指定のRFC 3161タイムスタンプURL>'
.\publish.bat --sign
Get-AuthenticodeSignature .\dist\turtle-ai-quartet-hub\TurtleAIQuartetHub.exe
```

`--sign` は証明書の用途・有効期限・信頼チェーン・失効状態を確認し、SHA-256 署名と RFC 3161 タイムスタンプの付与後に検証します。配布前には Smart App Control 有効端末で起動を確認してください。

</details>

---

## CLI インストール例

アプリ内の `?` ヘルプにも同じ内容を掲載しています。CLI ごとに方法を並べており、**どれか 1 つを実行すれば入ります**（全部実行する必要はありません）。IDE と Windows アプリは各製品の公式サイトを参照してください。

<details open>
<summary>各 AI CLI のインストールコマンドと自律実行オプションを開く</summary>

### Codex CLI（どちらか 1 つ）

Windows PowerShell（推奨）:

```powershell
powershell -ExecutionPolicy ByPass -c "irm https://chatgpt.com/codex/install.ps1 | iex"
```

または npm:

```powershell
npm install -g @openai/codex
```

### GitHub Copilot CLI（どちらか 1 つ）

Windows（推奨）:

```powershell
winget install GitHub.Copilot
```

または npm:

```powershell
npm install -g @github/copilot
```

### Antigravity CLI（どちらか 1 つ）

Windows PowerShell（推奨）:

```powershell
irm https://antigravity.google/cli/install.ps1 | iex
```

または Windows CMD:

```cmd
curl -fsSL https://antigravity.google/cli/install.cmd -o install.cmd && install.cmd && del install.cmd
```

### Claude Code（どれか 1 つ）

PowerShell（推奨）:

```powershell
irm https://claude.ai/install.ps1 | iex
```

または CMD:

```cmd
curl -fsSL https://claude.ai/install.cmd -o install.cmd && install.cmd && del install.cmd
```

または npm:

```powershell
npm install -g @anthropic-ai/claude-code
```

### Grok Build CLI（どちらか 1 つ）

PowerShell:

```powershell
irm https://x.ai/cli/install.ps1 | iex
```

または Git Bash／WSL:

```bash
curl -fsSL https://x.ai/cli/install.sh | bash
```

### 自律実行の起動オプション

```powershell
codex --ask-for-approval never --sandbox workspace-write
copilot --allow-all
agy --dangerously-skip-permissions
claude --permission-mode bypassPermissions
grok --always-approve
```

※ 承認確認を減らす、または権限を広げる例です。信頼できるワークスペースでのみ使ってください。

</details>

---

## 設定とプロファイル管理

![VS Code の設定フォルダ：標準（共有）とスロット専用の違い](docs/assets/readme-profile-folders.svg)

### VS Code の設定はどれが使われるか

歯車設定の **「VS Code の設定」** で、使い方の切り替えと、いま各パネルで効いている設定の確認ができます。

| 選び方 | 設定・拡張機能の状態・サインイン | AI のモデル／エフォート |
|---|---|---|
| **いつもの VS Code と同じ**（既定・おすすめ） | 単体で開いた VS Code と全パネルで共通。どこで変えても、あとから開く窓に引き継がれる | 全パネル共通 |
| **パネルごとに分ける** | パネルごとに別。いつもの VS Code で変えた設定項目は、次にそのパネルを開くときに引き継ぐ（パネル側で変えた項目は残す） | Copilot はパネルごと。Claude（`~\.claude`）と Codex（`~\.codex`）は全パネル共通 |

- どちらでも、開いたフォルダに `.vscode/settings.json` があれば VS Code の通常の仕組みどおりそちらが優先されます。SSH などのリモートでは、接続先の設定と接続先のホームフォルダにある AI の設定が使われます。
- 切り替えは、パネルの VS Code をすべて閉じてから行います。「パネルごとに分ける」から戻しても、以前のパネル専用データは残ります。不要なら「片付ける」で消せます。
- 「パネルごとに分ける」で違いが出たときは、**いつもの設定に揃える** で一括してそろえられます（元の内容は `.quartet-bak` に残します）。

### 設定ファイルの配置と読み込み順

ユーザー設定は `%LOCALAPPDATA%` 側に置くのがおすすめです（歯車設定から保存すると自動でここへ書き込まれます）。

```powershell
$configDir = Join-Path $env:LOCALAPPDATA 'TurtleAIQuartetHub\config'
New-Item -ItemType Directory -Force $configDir
Copy-Item .\config\turtle-ai-quartet-hub.example.json (Join-Path $configDir 'turtle-ai-quartet-hub.json')
```

読み込み優先順:  
1. `%LOCALAPPDATA%\TurtleAIQuartetHub\config\turtle-ai-quartet-hub.json`  
2. `config\turtle-ai-quartet-hub.json`  
3. `config\turtle-ai-quartet-hub.example.json`  
4. アプリ内の既定値

### 主な設定項目

| 設定キー | 既定値 | 役割と補足 |
|---|---|---|
| `codeCommand` | `"code"` | VS Code の起動コマンドまたは `Code.exe` のパス |
| `launchTimeoutSeconds` / `remoteReconnectTimeoutSeconds` | `20` / `5` | 起動待ち時間・SSH/Remote 再接続待ち時間（秒） |
| `statusRefreshIntervalMilliseconds` | `1000` | 管理中ウィンドウ状態とワークスペース表示の更新間隔（ミリ秒） |
| `checkPullRequestUpdates` | `true` | `gh api notifications` で PR 未読通知を確認するか（`false` で `gh` 非実行） |
| `watchCopilotWithoutHooks` | `false` | フックが使えない PC 用。VS Code の GitHub Copilot の作業中・完了を、会話の記録から表示するか（歯車設定「AI の作業通知」で切り替え） |
| `microGhostOpacityEnabled` / `microGhostOpacityPercent` | `true` / `30` | 極小ダイヤルの非ホバー透過と濃度（`10`〜`90` の 10% 刻み） |
| `useDedicatedUserDataDirs` / `inheritMainUserState` | `false` / `false` | 上図の比較参照。歯車設定の「VS Code の設定」で切り替え可能。専用時は、いつもの VS Code で変わった項目だけを起動時に引き継ぐ。いつもの `settings.json` はハブから書き換えない |
| `keepDedicatedUserData` | `false` | 専用から共有へ画面で切り替えたとき、以前の `user-data` を自動削除しないための印（「片付ける」で解除） |
| `manageVsCodeUserSettings` / `vsCodeUseHttpProxy` / `vsCodeHttpProxy` / `vsCodeHttpNoProxy` | `false` 等 | 歯車設定の「プロキシをハブから指定する」。プロキシをプロセス環境変数で渡し、標準 Roaming 設定は変更しない |
| `defaultWorkspaceApplicationId` / `applications` / `slots[].applicationId` | `"vscode"` | 既定アプリ・各アプリの検出定義・スロットごとの起動対象 |

- **アプリの自動検出**: `applications[].command` が未指定でも、PATH・App Paths・スタートメニュー・WindowsApps・npm / pnpm / Volta の shim・`%LOCALAPPDATA%\agy\bin`・`~\.gemini\bin`・`~\.local\bin` から自動探索します（旧設定の `gemini` ID は自動で `antigravity-cli` へ移行）。
- **キャッシュの自動回収**: ハブ起動時、VS Code がすべて終了している場合のみ `CacheStorage` をバックグラウンド回収します（設定・サインイン情報・チャット履歴は保持。プロセス残存時は見送り）。
- **環境変数の更新**: ハブを起動したままでも、VS Code や CLI を開く直前に Windows の最新の環境変数（PATH など）を読み直します。
- **設定が壊れていたとき**: 読めない設定ファイルは `.broken-日時` として残し、既定値で起動して画面で知らせます。
- **実行時データ保存先**: `%LOCALAPPDATA%\TurtleAIQuartetHub\`

---

## データとプライバシー

- スロット、控え、ワークスペース履歴、VS Code 専用 user-data-dir はすべてローカル PC 内に保存されます。
- アプリ独自の利用状況送信（テレメトリ）は一切行いません。
- AI の作業通知は、PC 内の名前付きパイプで **ツール名・イベント名・作業フォルダ・セッション ID のみ** を受け取ります。プロンプトや応答の本文は受け取らず、外部へも送信しません。
- 「VS Code の GitHub Copilot をフックなしで表示する」（既定オフ）をオンにしたときだけ、VS Code と Copilot が PC に残す会話の記録ファイルを読みます。使うのは **種類・時刻・状態・作業フォルダ・会話 ID のみ** で、本文は保存も表示も送信もしません。

---

## 関連ドキュメント・ライセンス

### 関連ドキュメント

- [ドキュメント一覧（docs/index.md）](docs/index.md) — 目的別の資料案内と全ファイル一覧
- [AI の作業通知：フック設定と通知の流れ](docs/guides/ai-notification-hooks.md) — 設定場所・通知経路・状態表示の SVG 図解ガイド
- [UI アニメーション設計・実装ガイド](docs/guides/ui-animation-guide.md) — 起動／終了・モード切替・5 層遮蔽・5 重フェイルセーフの設計と WPF 実装原則
- [容量の解析と診断コード](docs/guides/data-folder-diagnostics.md) — システムモニタの診断コード（H1・V3 等）の意味と対処
- [AI の作業通知の解析と診断コード](docs/guides/ai-notify-diagnostics.md) — 「通知を解析」の診断コード（N13・N31 等）の意味・対処・修復の範囲
- [複数アプリケーション起動対応 仕様書](docs/design/multi-application-launcher-spec.md) — IDE・CLI・補助アプリの設計仕様
- [極小表示（円形オービット・ダイヤル）UI 設計メモ](docs/design/micro-mode-ui-concepts.md) — 採用した円形ダイヤルの仕様と案の比較

### ライセンス

GNU General Public License v3.0 です。詳細は [LICENSE.txt](LICENSE.txt) を参照してください。
