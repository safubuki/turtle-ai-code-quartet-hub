# Turtle AI Code Quartet Hub

Turtle AI Code Quartet Hub は、4つの開発ワークスペースを A-D のスロットとしてまとめて起動し、画面上へ 2x2 に整列表示する Windows 向けランチャーアプリです。

VS Code だけを4面で開くためのツールではなく、スロットごとに VS Code / Google Antigravity IDE / Codex CLI / GitHub Copilot CLI / Antigravity CLI / Grok CLI / Claude CLI を選び、同じワークスペースを IDE と CLI のどちらでもすばやく開き直せることを重視しています。複数案件、複数AIエージェント、複数ターミナルを行き来する作業を、ひとつの小さな操作パネルに寄せるためのアプリです。

![標準表示・縮小表示・極小表示の 3 つの表示モード](docs/assets/display-modes.png)

## 特徴

- **4面ワークスペース起動**: `Launch Quartet（一括起動）` で A-D の各スロットに選択済みアプリを起動し、2x2 に配置します。
- **IDE / CLI の切り替え**: 各スロットで VS Code / Antigravity IDE と、Codex / Copilot / Antigravity / Grok / Claude CLI を選択できます。
- **同じ位置でアプリを差し替え**: 起動中スロットで別の IDE / CLI を押すと、現在のウィンドウを閉じて同じ象限へ開き直します。
- **ワークスペースを覚える**: スロットのタイトル、ワークスペースパス、選択アプリ、控え（最大 40 件）を保存します。
- **CLI をワークスペース直下で起動**: CLI は対象フォルダをカレントディレクトリにした terminal として開きます。
- **AI アプリも起動**: CLI とは別に、左揃えの `GPT/Codex` / Claude / Antigravity2 ボタンから各 Windows アプリを開けます。
- **控え一覧**: 同じ行の右端にある `控え一覧 >` ボタンで、パネルの横に控えの一覧を引き出します。1 行 4 枚 × 10 行（40 件）を並べ、パネルの上端に揃えて表示します（画面に入りきらないときだけスクロール）。
- **フォーカス表示と4面表示**: スロットボタンで1面フォーカス表示と4面表示を切り替えます。管理ウィンドウを直接最大化してもフォーカス表示に連動し、同じディスプレイの旧フォーカスは元の4面位置へ戻ります。
- **縮小モード**: 小さな操作バーとして常駐し、各スロットの 1 個の V / A ボタンで VS Code と Antigravity IDE を切り替えられます。V は VS Code ロゴに近い青、A は多色グラデーションの枠で表示します。ウィンドウ状態（緑の「起」／赤の「停」）、左側の AI アプリ起動、右端の控え一覧、タイトルバーのダウンロードフォルダ・Pull Request 受信箱も使えます。縮小表示の控え一覧は最初に 1〜20 を表示し、下の `21〜40 を表示` で残りを下に広げます。状態ボタンを押すと、起動中のウィンドウは終了、停止中は起動します。
- **極小モード**: 116 DIP 四方の 2x2 パネルです。切り替えると画面の中央に表示されます。上部の拡大アイコンで標準表示、タイルアイコンで縮小表示へ直接切り替えられます。標準表示と縮小表示の切り替えでは、ウィンドウの中心を保ったまま大きさが変わります。
- **タスクバー連携**: Jump List からスロット切替、表示モード切替、前面/背面操作を実行できます。
- **AI の作業通知**: Claude Code / Codex / GitHub Copilot / Grok / Antigravity のフック機能を使い、AI が作業中は、スロットのカードの枠線（角丸含む）の上を緑の LED の一筋の光がふわっとゆっくり一周し、最後の方で少しだけ加速して滑らかに繰り返します。許可や質問の確認中もその緑の周回のままです。応答が終わったときだけ、カードの枠と地、A〜D が少し早めのホタル点滅（約 3 秒周期）で青く光ります。作業中の表示は時間では消さず、AI 側で止めても終了の知らせが来ないとき（Copilot の停止ボタンなど）は、作業中だけカードのクリアボタンの横に出る停止ボタンで表示を止められます。作業中は経過時間も小さなストップウォッチ（例: 12:05）で表示し、完了すると時計を止めてそのタスクにかかった時間を青で表示し続けます。まだ見ていない完了の青は、同じウィンドウが開いていればカルテットハブを再起動しても戻り、ツールチップで完了時刻を確認できます。ボタンと IDE / CLI の枠内は塗りません。フォーカス表示中に終わった場合も光り、そのスロットのフォーカス表示を切り替える（1 面フォーカス⇔4 面表示）と消えます。VS Code や Antigravity のチャット欄・CLI のどちらで使っても通知されます。画面やログからの推定はしません。色はツールごとに変えません。

## 必要環境

- Windows 10 / Windows 11
- .NET 10 SDK
- VS Code
- VS Code の `code` コマンド

任意で使用するツール:

- Google Antigravity IDE
- Codex CLI
- GitHub Copilot CLI
- Antigravity CLI
- Grok CLI
- Claude CLI / Claude Code
- Codex / Claude / Antigravity2 の Windows アプリ版

`code` コマンドが使えない場合は、設定ファイルの `codeCommand` に `Code.exe` のパスを指定してください。

## .NET 環境構築

PowerShell で .NET 10 SDK を導入します。Windows 10 / Windows 11 のどちらでも同じ手順です。

```powershell
winget install --id Microsoft.DotNet.SDK.10 --exact --accept-package-agreements --accept-source-agreements
```

導入後に新しい PowerShell または VS Code ターミナルを開き、SDK が見えていることを確認してください。

```powershell
dotnet --list-sdks
dotnet --info
```

`dotnet` コマンドが見つからない場合は、端末を開き直して PATH を再読み込みしてください。

## 起動方法

開発中は、実行中の本体が既定の `bin\Debug` をロックしていても通る `Build-Panel.ps1` を使うのがおすすめです。

```powershell
.\scripts\Build-Panel.ps1
```

ビルドしてそのまま起動する場合:

```powershell
.\scripts\Build-Panel.ps1 -Run
```

通常ビルド:

```powershell
dotnet build .\src\TurtleAIQuartetHub.Panel\TurtleAIQuartetHub.Panel.csproj
```

通常の開発実行:

```powershell
dotnet run --project .\src\TurtleAIQuartetHub.Panel\TurtleAIQuartetHub.Panel.csproj
```

`dotnet build` と `dotnet run` は既定の `src\TurtleAIQuartetHub.Panel\bin\Debug\net10.0-windows` を使うため、その場所の exe が起動中だとロックで失敗することがあります。反復確認では `Build-Panel.ps1` か `--artifacts-path` を使ってください。

初めて PowerShell スクリプトを使う PC で「このシステムではスクリプトの実行が無効になっている」と表示された場合は、次のように実行します。

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\Build-Panel.ps1 -Run
```

### 別の PC でビルドした exe が起動できないとき

別の PC でクローンしてビルドすると、起動したときに Windows に止められることがあります。原因の多くは Smart App Control です。この機能は、署名がなく、Microsoft のクラウドでも安全と判断できない exe の起動を止めます。自分でビルドした exe はビルドのたびに中身が変わるため、この機能がオンの PC ではほぼ必ず止められます。ビルドやコードの不具合ではありません。

`Build-Panel.ps1` と `publish.bat` は、ビルドした PC で起動を止める設定を見つけると、理由と対処を表示します。手動で確かめるときは次を実行します。

```powershell
.\scripts\Test-LaunchBlockers.ps1 -ExecutablePath <exe のパス>
```

対処は次のどれかです。

| 状況 | 対処 |
| --- | --- |
| 自分の PC で使う（別の PC も同じ） | Windows セキュリティ > アプリとブラウザーの制御 > スマート アプリ コントロールの設定 を「オフ」にする。2026年4月以降の更新が入った Windows 11 なら、あとからオンに戻せる。それより前の Windows では、オンに戻すには PC の初期化が必要 |
| 署名して使う | 信頼された認証局のコード署名証明書で署名する（[Smart App Control とコード署名](#smart-app-control-とコード署名)） |

「アプリの入手先の選択」が「Microsoft Store のみ」の PC では、「Microsoft 検証済みアプリではありません」と表示されて止められることもあります。この場合は、設定 > アプリ > アプリの詳細設定 > アプリの入手先の選択 を「場所を選ばない」にします。上のスクリプトはこの設定も確かめます。

## 基本操作

1. A-D の各スロットにワークスペースを登録します。
2. スロット内の `IDE` または `CLI` から起動したいアプリを選びます。
3. `Launch Quartet（一括起動）` を押すと、未起動スロットがまとめて開きます。
4. 起動中スロットの別アプリボタンを押すと、同じ位置でアプリを切り替えます。
5. スロットボタンを押すと、1面フォーカス表示と4面表示を切り替えます。
   管理ウィンドウの最大化ボタンやタイトルバーのダブルクリックでもフォーカス表示に切り替わります。直接復元すると元の4面位置へ戻り、直接最小化した窓は最小化のまま維持します。同期は状態更新の間隔（既定は約1秒）で行います。
6. 右上の消しゴムアイコンで、このアプリに登録したスロット情報（タイトル・ワークスペース・選択アプリ）を確認付きでクリアできます。フォルダやファイル本体は削除されません。
7. 控え一覧のカードを右クリックすると、スロット A〜D への表示、フォルダの登録 / 変更、名前の編集、エクスプローラー / GitHub で開く、控えのクリアをまとめて操作できます。
8. タイトルバーのシステムモニタアイコンは、CPU・メモリ・ディスク空き容量・ページファイルのうち最も悪い状態を色で示します（緑＝正常、黄＝注意、赤＝警告）。ツールチップに原因の項目を表示します。
9. Pull Request 受信箱アイコンは、GitHub CLI（`gh`）がサインイン済みなら約 3 分ごとに未読の Pull Request 通知（コメント・レビュー・レビュー依頼・CI 結果など）を確認し、新しい更新があると右下に赤丸を出します。受信箱を開くと既読扱いになり赤丸が消えます。
10. システムモニタの「アプリのデータ（ハブ・IDE）」の各行にある虫眼鏡ボタンで、Hub データ・VS Code・Antigravity IDE のデータの内訳と、容量が増えた原因を解析できます（読み取りのみ）。結果は診断コード（H1・V3 など）と大きさで表示され、意味と対処は [docs/guides/data-folder-diagnostics.md](docs/guides/data-folder-diagnostics.md) にまとめています。
11. 控えは `控え一覧 >` で開く一覧から使います。カードをクリックして選ぶと本体のスロット A〜D が「▶ ここに表示」に変わり、押したスロットにその控えを表示します（もとの内容は控えへ移ります）。もう一度カードを押すか Esc で選択を取り消せます。カードをスロットへドラッグしても表示できます。カードの名前はダブルクリックで変更でき、カード同士のドラッグで並べ替えられます。カードを右クリックすると、その行の上に区切り線（名前も付けられます）を引いて控えをまとめられます。区切り線はダブルクリックで名前を変更、右クリックで消せます。標準・縮小表示とも同じ操作です。
12. AI の作業通知を使うには、歯車設定の「AI の作業通知」で `フックを設定` を押します。Codex は初回に CLI の `/hooks` で承認してください。Grok と Antigravity は、設定したあとに開いているセッションやウィンドウを開き直してください。各行の「フォルダ」「設定を見る」から設定場所と内容を確認できます。通知は作業フォルダに対応する管理スロットへ表示されます。設定先・ツールごとのバックアップや解除の扱い・通知の流れは [フック設定の図解ガイド](docs/guides/ai-notification-hooks.md) を参照してください。

## CLI インストール例

アプリ内の `?` ヘルプにも同じ内容を表示します。IDE と Windows アプリは各製品の公式サイトを参照してください。

Codex CLI（Windows PowerShell・推奨）:

```powershell
powershell -ExecutionPolicy ByPass -c "irm https://chatgpt.com/codex/install.ps1 | iex"
```

Codex CLI（npm）:

```powershell
npm install -g @openai/codex
```

GitHub Copilot CLI（Windows・推奨）:

```powershell
winget install GitHub.Copilot
```

GitHub Copilot CLI（npm）:

```powershell
npm install -g @github/copilot
```

Antigravity CLI（Windows PowerShell・推奨）:

```powershell
irm https://antigravity.google/cli/install.ps1 | iex
```

Antigravity CLI（Windows CMD）:

```cmd
curl -fsSL https://antigravity.google/cli/install.cmd -o install.cmd && install.cmd && del install.cmd
```

Claude Code（PowerShell・推奨）:

```powershell
irm https://claude.ai/install.ps1 | iex
```

Claude Code（CMD）:

```cmd
curl -fsSL https://claude.ai/install.cmd -o install.cmd && install.cmd && del install.cmd
```

Claude Code（npm）:

```powershell
npm install -g @anthropic-ai/claude-code
```

Grok Build CLI（PowerShell）:

```powershell
irm https://x.ai/cli/install.ps1 | iex
```

Grok Build CLI（Git Bash／WSL）:

```bash
curl -fsSL https://x.ai/cli/install.sh | bash
```

自律実行向けの起動オプション例:

```powershell
codex --ask-for-approval never --sandbox workspace-write
copilot --allow-all
agy --dangerously-skip-permissions
claude --permission-mode bypassPermissions
```

これらは承認確認を減らす、または権限を広げるための例です。信頼できるワークスペースでのみ使ってください。

## 設定

ユーザー設定は `%LOCALAPPDATA%` 側に置くのがおすすめです。

```powershell
$configDir = Join-Path $env:LOCALAPPDATA 'TurtleAIQuartetHub\config'
New-Item -ItemType Directory -Force $configDir
Copy-Item .\config\turtle-ai-quartet-hub.example.json (Join-Path $configDir 'turtle-ai-quartet-hub.json')
```

設定ファイルは次の順で読み込まれます。

1. `%LOCALAPPDATA%\TurtleAIQuartetHub\config\turtle-ai-quartet-hub.json`
2. `config\turtle-ai-quartet-hub.json`
3. `config\turtle-ai-quartet-hub.example.json`
4. アプリ内の既定値

主な設定項目:

- `codeCommand`: VS Code の起動コマンドまたは `Code.exe` のパス
- `launchTimeoutSeconds`: VS Code / Antigravity / CLI 起動待ち時間
- `remoteReconnectTimeoutSeconds`: SSH / Remote 接続の再接続待ち時間
- `statusRefreshIntervalMilliseconds`: 管理中ウィンドウ状態とワークスペース表示の更新間隔
- `checkPullRequestUpdates`: Pull Request 受信箱アイコンの赤丸のため、`gh api notifications` で未読通知を確認するか。既定は `true`。`gh` が無い・未サインインのときは確認しない。`false` にすると `gh` を起動せず GitHub へも問い合わせない
- `useDedicatedUserDataDirs`: スロット別に VS Code user-data-dir を切るか。既定は `false`（標準プロファイル共有）。`true` にするとウィンドウ識別は容易になるが、キャッシュがスロット数だけ増える。専用時は `User/settings.json` が無い初回だけ `%APPDATA%/Code/User/settings.json`（Roaming）へリンクする。既存ファイルや VS Code での保存によりリンクが外れたファイルは再リンクせず、その窓のプロキシの有効・無効を保持する。Roaming の内容はハブから書き換えない
- `inheritMainUserState`: 専用 user-data-dir 利用時に、通常 VS Code の設定やスニペットをスロットへ引き継ぐか。`settings.json` は未作成のときだけ種としてコピーし、既存のパネル設定は上書きしない。`globalStorage` や Chromium キャッシュはコピーしない
- `manageVsCodeUserSettings` / `vsCodeUseHttpProxy` / `vsCodeHttpProxy` / `vsCodeHttpNoProxy`: 歯車設定の「VS Code 共通ユーザー設定」。プロキシはハブ設定へ保存し、VS Code 起動時にプロセス環境変数として渡す。専用窓に保存済みの設定があれば環境変数もその内容を優先し、起動時にプロキシキーを上書きしない。「全パネルへ適用」を押した場合は専用プロファイルのプロキシキーを更新する。標準の `%APPDATA%/Code/User/settings.json` は変更しない
- `defaultWorkspaceApplicationId`: スロットの既定アプリ。未設定時は `vscode`
- `applications`: VS Code、Antigravity IDE、Codex CLI、GitHub Copilot CLI、Antigravity CLI、Claude CLI、Codex / ChatGPT / Claude Windows アプリなどの起動定義と検出候補
- `slots[].applicationId`: スロットごとの起動対象アプリ

ハブ起動時は、VS Code がすべて終了している場合にキャッシュをバックグラウンドで回収します。ブラウザ保存領域では `CacheStorage` だけを対象とし、設定・サインイン情報・チャット履歴は保持します。窓を閉じても VS Code のプロセスが残っている場合は見送ります。H5 / V10 の警告には CacheStorage の容量を表示します。詳細は [容量の解析と診断コード](docs/guides/data-folder-diagnostics.md) を参照してください。

`applications[].command` には、実行ファイルのフルパスまたはコマンド名を指定できます。未指定または検出できない場合は、PATH、App Paths、スタートメニュー、WindowsApps、一般的なインストール先から検出します。CLI については、npm / pnpm / Volta の shim 置き場、`%LOCALAPPDATA%\agy\bin`、`~\.gemini\bin`、`~\.local\bin` も探索します。旧設定の `gemini` アプリ ID は読み込み時に `antigravity-cli` へ移行されます。

実行時データは `%LOCALAPPDATA%\TurtleAIQuartetHub\` に保存されます。

## データとプライバシー

- スロット、控え、ワークスペース履歴、VS Code スロット別 user-data-dir はローカルに保存されます。
- アプリ独自の利用状況送信は行いません。
- AI の作業通知は、PC 内の名前付きパイプでツール名・イベント名・作業フォルダ・セッション ID だけを受け取ります。プロンプトや応答の内容は受け取らず、外部へも送りません。

## 配布ビルド

Windows で自己完結型の win-x64 exe を作る場合は、リポジトリ直下の `publish.bat` をダブルクリックします。コマンドからも実行できます。

```powershell
.\publish.bat
```

生成先は `dist\turtle-ai-quartet-hub\TurtleAIQuartetHub.exe` です。配布するときは、同じフォルダの `LICENSE.txt` と設定例を含め、フォルダの中身をまとめて渡してください。

実行前に `TurtleAIQuartetHub.exe` が起動している場合は、`publish.bat`（`scripts\Stop-RunningPanel.ps1`）が自動的にアプリを終了させてロックを解除してからビルド・発行を行います（管理中の VS Code やターミナル等の子プロセスは終了しません）。

発行する PC には .NET 10 SDK が必要です。`publish.bat` はまずその PC の NuGet 設定で必要なパッケージを復元し、失敗した場合は公式の `https://api.nuget.org/v3/index.json` を取得先として再試行します。発行時の NuGet 脆弱性監査は省きます。通常発行時の署名状態の表示は、確認に失敗しても発行を止めません。`--sign` を指定した場合の署名失敗はエラーになります。

自己完結型 exe に必要な .NET ランタイムパックがその PC にない場合は、NuGet からの取得が必要です。再試行後も `NU1100` などで失敗する場合は、`dotnet nuget list source` で設定を確認し、`https://api.nuget.org/v3/index.json` への接続または必要なパッケージを含む社内ソースを用意してください。オフラインの PC では、接続できる PC で発行した `dist\turtle-ai-quartet-hub` フォルダを配布できます。必要なパッケージが取得できなければ、自己完結型の発行を成功扱いにはしません。

### Smart App Control とコード署名

通常の `publish.bat` が作る exe は未署名です。Windows の Smart App Control はクラウドで安全と判断できた exe は通しますが、判断できない未署名 exe はブロックします。コードや発行内容が変わって exe のハッシュが変わると、以前の exe が起動できても新しい exe の起動は保証されません。バッチは、exe の署名状態と、発行した PC で起動を止める設定（`scripts\Test-LaunchBlockers.ps1`）を確認して表示します。自己署名の証明書では、この問題は解決しません。

配布用 exe を署名するには、Microsoft Trusted Root Program に含まれる認証局が発行したコード署名証明書を Windows の `CurrentUser/My` または `LocalMachine/My` に用意し、証明書の秘密鍵へアクセスできる状態にします。証明書の拇印と、発行元が指定する RFC 3161 タイムスタンプ URL を環境変数に設定して発行します。秘密鍵や証明書のパスワードはリポジトリに保存しません。

```powershell
$env:TURTLE_CODE_SIGN_THUMBPRINT = '<証明書の40文字の拇印>'
$env:TURTLE_CODE_SIGN_TIMESTAMP_URL = '<発行元指定のRFC 3161タイムスタンプURL>'
.\publish.bat --sign
Get-AuthenticodeSignature .\dist\turtle-ai-quartet-hub\TurtleAIQuartetHub.exe
```

`--sign` は証明書の用途、有効期限、信頼チェーン、失効状態を確認し、SHA-256 で署名・タイムスタンプ後に署名を検証します。証明書がない場合や署名に失敗した場合は配布成功と表示しません。署名後に exe を変更すると署名が無効になるため、ファイルの加工は署名前に済ませてください。署名済みでも別のセキュリティ判定が行われる可能性があるため、配布前には Smart App Control が有効な端末で起動を確認します。

手動で発行する場合は次のコマンドも使えます。

```powershell
dotnet publish .\src\TurtleAIQuartetHub.Panel\TurtleAIQuartetHub.Panel.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -p:NuGetAudit=false -p:RestoreIgnoreFailedSources=true -o .\dist\turtle-ai-quartet-hub
```

## 関連ドキュメント

- [ドキュメント一覧](docs/index.md): 目的別の資料案内と、各ファイルの内容
- [AI の作業通知：フック設定と通知の流れ](docs/guides/ai-notification-hooks.md): 設定場所・アプリへの通知経路・バッジ表示を SVG 図で解説
- [docs/design/multi-application-launcher-spec.md](docs/design/multi-application-launcher-spec.md): 複数アプリケーション起動対応 仕様書

## ライセンス

GNU General Public License v3.0 です。詳細は [LICENSE.txt](LICENSE.txt) を参照してください。
