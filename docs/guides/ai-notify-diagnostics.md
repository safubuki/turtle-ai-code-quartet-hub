# AI の作業通知の解析 診断コード一覧

[ドキュメント一覧へ](../index.md)

歯車設定の「AI の作業通知」にある **「通知を解析」** で、作業中（緑）・完了（青）が表示されない原因を調べる。
結果は診断コード（N13・N31 など）で示す。利用者がコードを伝えれば、この一覧から原因と対処を特定できる。
コードだけで足りないときは、解析画面の「結果をコピー」で全文（見つかった問題と、確認した内容の一覧）を渡してもらう。

- 実装: `src/TurtleAIQuartetHub.Panel/Services/AiNotifyDiagnosticsService.cs`（判定・試験送信・修復）、`MainWindow.AiNotifyDiagnostics.cs`（画面）、`Models/AiNotifyDiagnosisModels.cs`
- 回帰テスト: `src/TurtleAIQuartetHub.Panel.Tests/AiNotifyDiagnosticsTests.cs`
- 結果のキーワードは診断ログにも 1 行残る（`AI notify analysis: N13・N31, elapsed=6.4s`）。修復したときも 1 行残る（`AI notify analysis fixes applied: ...`）。

## 何を確かめるか

通知は「AI ツール → フックのプログラム（PowerShell と ai-notify.ps1）→ ハブの受け口（名前付きパイプ）→ スロットの照合」の順に届く。解析は、届く側から順に次を確かめる。

| 段 | 確かめること | 動かして確かめるか |
|---|---|---|
| ① ハブ | 受け口が受け取れるか（ハブ自身から確認の知らせを送る）、管理者として実行していないか、ハブが複数起動していないか | 受け口へ 1 件送る |
| ② PowerShell | 通知スクリプトの有無と内容、フックと**同じコマンド**での試験送信、実行ポリシー（グループポリシー）、言語モード、起動にかかった時間、Git Bash 経由（Claude Code の実行方法）の試験送信 | PowerShell を最大 3 回、Git Bash を 1 回起動する |
| ③ 登録 | 5 ツールそれぞれのフック登録が、今の版の内容（知らせの種類と通知スクリプトのパス）と同じか | 読み取りだけ |
| ④ ツール側 | Claude Code の `disableAllHooks`・管理設定・`CLAUDE_CONFIG_DIR`、Codex の `[features] hooks`・管理設定・`CODEX_HOME`・フックの承認、Copilot のポリシー・VS Code のポリシー・`COPILOT_HOME`、VS Code の `chat.useHooks`・ポリシー `ChatHooks` | 読み取りだけ（ファイルとレジストリ）。Codex のフックの承認だけは、Codex 本体を一度起動して聞く |
| ⑤ ログと版 | 今日届いた知らせの件数（表示に使った・フォルダが合わない・使わない種類）、ツールごとに最後に知らせが届いた日時（ログに残っている数日分）、VS Code（GitHub Copilot を内蔵）と拡張機能の版・この PC でその版になった日時、ウィンドウを開いているスロット | 読み取りだけ |

- 試験の知らせはツール名 `quartet-diagnostic` で送り、ハブは `HandleAiHookEvent` の先頭で受け取ってスロットへ渡さない。ログには `AI notify analysis probe received` と出る（`AI event:` の件数には入らない）。
- 確認用のスクリプト（`diagnose-check-*.ps1`）は通知スクリプトと同じフォルダに一時的に書き、実行後すぐ消す。実行ポリシーや言語モードが、そのフォルダのスクリプトに実際にどう効くかを見るため。
- 解析は設定ファイルを変えない。変えるのは「直せる問題を修復」を押したときだけ。
- ログの日時は書いたときの形式（カルチャに依存しない西暦）のまま読む。地域設定で和暦を選んだ PC でも、今日の知らせを取り違えない（2026-12-11 に修正。それまでは「ログを表示」の本日分も 0 行になりえた）。
- 版と日時: VS Code は `インストール先\<版ごとのフォルダ>\resources\app` のうち最も新しく作られたフォルダの版（`package.json`）と作成日時、内蔵の Copilot は同じフォルダの `extensions\copilot\package.json`。拡張機能（Claude Code・Codex・旧来の Copilot Chat 拡張）は `~/.vscode/extensions/extensions.json` の `version` と `installedTimestamp`。「通知が届いている PC」と版を比べると、更新の影響かどうかを切り分けられる。
- この PC から確かめられないもの: Claude の管理コンソールから配布される設定（サーバー配布）、GitHub の組織設定（エディターのプレビュー機能など）。確認した内容の一覧に「—」で出す。
- Codex のフックの承認: Codex は、承認していないフックや、承認後に内容が変わったフックを、何も表示せずに読み飛ばす。`hooks.json` の登録が正しくても知らせは 1 件も届かない。解析は Codex 本体（VS Code の拡張機能に入っているもの → npm 版 → PATH の順）を `codex app-server` として起動し、`hooks/list` で状態を聞く。Codex の設定は変えない。本体が見つからない、応答しない、古い版で `hooks/list` が無いときは「—」で出す。
- 「VS Code の Copilot をフックなしで表示」の行に、設定のオン・オフと、オンのときに会話の記録から見つけた件数（ログの `Copilot watch:`）を出す。フックの知らせ（`AI event:`）の件数には入れない。

## 伝え方の例

```text
N13・N31
問題なし
```

N60 は最後に合わなかったフォルダとスロットのフォルダ、N15・N17・N18 は PowerShell / Git Bash の出力が「原因」に入る。コピーした全文を伝えてもらうと絞りやすい。

## 段階と修復

| 段階 | 色 | 意味 |
|---|---|---|
| 注意 | 黄 | 一部のツールや一部の知らせだけに影響する、または原因の候補 |
| 要対処 | 赤 | このままでは知らせが届かない（または表示されない） |

「修復できます」と出たものだけを「直せる問題を修復」で直す。直したあとは自動で解析し直す。

| 修復の種類 | 対象のコード | していること |
|---|---|---|
| フックの書き直し | N10・N11・N15・N20・N22 | 「フックを設定」と同じ。通知スクリプトを書き直し、インストール済みのツールの登録を今の内容に揃える。ほかの設定は残し、書き換え前を `.turtle-hub-backup` に残す。Codex の登録が変わったときは、続けて承認の画面を出す |
| Codex のフックの承認 | N43 | 実行されるコマンドを画面に見せ、「承認する」を押したときだけ、Codex 本体の `config/batchWrite` で `~/.codex/config.toml` の `hooks.state` に書く（VS Code の Codex 拡張の「Review hooks」と同じ手順）。対象はハブが書いたコマンドと完全に同じフックだけで、ほかのフックは承認しない。見せたあとに内容が変わったときは承認せず、見せ直す |
| `disableAllHooks` の取り除き | N30 | `~/.claude/settings.json` の `"disableAllHooks": true` だけを消す。フックの書き直しと両方行うときは書き直しを先にし、バックアップに利用者の `disableAllHooks` が残るようにする |

管理設定・グループポリシー・環境変数・ワークスペースの設定（N13・N14・N31〜N33・N40〜N42・N50〜N53）は、PC の管理者や利用者の判断が要るため修復しない。

## ① ハブ（N1〜N3）

| コード | 現象 | 判定 | 想定原因 | 利用者の対処 | 開発側の改善案 |
|---|---|---|---|---|---|
| N1 | ハブの受け口が知らせを受け取れない（要対処） | ハブ自身から `TurtleAIQuartetHub.Commands` へ送った確認の知らせが 3 秒以内に戻らない | 待ち受けが止まった、別のプロセスが同じ名前の受け口を作った | ハブを再起動。TurtleAIQuartetHub が 1 つだけか確認 | 待ち受けの再作成ボタン。受け口の作成失敗をログに残す |
| N2 | ハブが管理者として実行されている（要対処） | トークンの昇格種別が Full（UAC で昇格） | 昇格したプロセスの受け口へは、通常権限の AI ツールから書き込めない（整合性レベル）。解析の試験送信は同じ権限で動くため届いてしまう | 「管理者として実行」を使わずに起動し直す。ショートカットの互換性設定を確認 | 受け口のセキュリティ記述子で中位の整合性レベルからの書き込みを許す |
| N3 | ハブのプロセスが複数ある（注意） | 同じセッションに同名のプロセスがほかにある | 応答しなくなった古いハブが残っている | すべて終了して 1 つだけ起動 | 起動時に古いプロセスを検出して知らせる |

## ② 通知スクリプトと PowerShell（N10〜N18）

| コード | 現象 | 判定 | 想定原因 | 利用者の対処 | 開発側の改善案 |
|---|---|---|---|---|---|
| N10 | 通知スクリプトがない（要対処・修復可） | `~/.turtle-ai-quartet-hub/ai-notify.ps1` がなく、どれかのツールの設定にハブの登録が残っている | ウイルス対策ソフトの隔離、フォルダの整理 | 修復。くり返すなら隔離の記録を確認 | 起動時の `RefreshOwnedFiles` でスクリプトだけ消えたときも書き直す |
| N11 | 通知スクリプトの内容が今の版と違う（注意・修復可） | 内容が `NotifyScript` と一致しない | 古い版のまま、ほかのソフトや手作業で書き換えた | 修復 | — |
| N12 | PATH に Windows PowerShell のフォルダがない（注意） | ハブのプロセスの PATH に `%SystemRoot%\System32\WindowsPowerShell\v1.0` がない | PATH の編集・上書き | PATH に戻し、AI ツールと VS Code を開き直す | フックのコマンドを powershell.exe の絶対パスにする（Codex の再承認が必要になる点に注意） |
| N13 | スクリプトの実行がグループポリシーで止められている（要対処） | 試験送信が届かず、確認用スクリプトが実行ポリシーのエラー（`UnauthorizedAccess` / `PSSecurityException`）で止まる、または MachinePolicy / UserPolicy が AllSigned / Restricted | グループポリシーで決めた実行ポリシーは `-ExecutionPolicy Bypass` より優先される | PC の管理者に通知スクリプトの実行許可を相談 | 通知スクリプトに署名する。PowerShell を使わない通知プログラム（小さな exe）へ切り替える |
| N14 | 制限付き言語モード（要対処） | 試験送信が届かず、言語モードが ConstrainedLanguage など、または `NamedPipeClientStream` を作れない | AppLocker・WDAC などのアプリ実行制限 | PC の管理者に通知スクリプトを信頼済みにできるか相談 | 同上（exe の通知プログラムなら言語モードの影響を受けない） |
| N15 | PowerShell は動いたのに届かない（要対処・修復可） | 受け口は正常（N1 なし）、PowerShell は終了、N13・N14 に当たらない | セキュリティソフトがパイプへの書き込みを止めた、スクリプトの破損 | 修復してから再解析。届かなければ全文をコピーして相談 | 通知スクリプトに失敗理由を書き出す診断モードを足す |
| N16 | PowerShell の起動が遅い（4 秒以上で注意、8 秒以上で要対処） | 試験送信は届いたが、起動から終了まで 4 秒以上 | セキュリティソフトの検査。AI ツールはフックを 10 秒で打ち切る | 再解析で毎回遅いか確認。PC の再起動、検査設定を管理者に相談 | フックの timeout を延ばす（Codex の再承認が要る）。exe の通知プログラム |
| N17 | PowerShell を起動できない・終わらない（要対処） | `powershell.exe` の起動で例外、または 20 秒以内に終わらない | powershell.exe がない、アプリの実行制限、セキュリティソフト | PowerShell が開けるか確認。管理者に相談 | 同上 |
| N18 | Git Bash 経由では届かない（Claude Code が設定済みなら要対処、ほかは注意） | PowerShell 直接なら届くのに、`bash.exe -c "<フックと同じコマンド>"` では届かない | Claude Code は Windows でもフックを Git Bash で実行する。Git Bash の中で powershell.exe が見つからない、Git Bash の起動が止められている | Git Bash で `powershell.exe -NoProfile -Command exit` を確認。PATH を戻すか Git for Windows を入れ直す。場所が違うときは `CLAUDE_CODE_GIT_BASH_PATH` | Claude Code のフックに `"shell": "powershell"` を指定して Git Bash を通さない |

Git Bash は `CLAUDE_CODE_GIT_BASH_PATH`、`%ProgramFiles%\Git\bin\bash.exe`、`%ProgramFiles(x86)%\Git\bin\bash.exe`、`%LOCALAPPDATA%\Programs\Git\bin\bash.exe`、PATH の `git.exe` の隣の `..\bin\bash.exe` の順に探す（WSL の `System32\bash.exe` は使わない）。見つからないときは、Claude Code も PowerShell でフックを動かすため確認を飛ばす。

## ③ フックの登録（N20〜N22）

| コード | 現象 | 判定 | 想定原因 | 利用者の対処 | 開発側の改善案 |
|---|---|---|---|---|---|
| N20 | フックが未設定のツールがある（注意。設定済みのツールが 1 つもなければ要対処・修復可） | ツールの設定フォルダはあるが、ハブの登録がない | まだ「フックを設定」していない、解除した、ツールを後から入れた | 使っているツールなら修復 | ツールの追加を検出して設定を促す |
| N21 | フックの設定ファイルを読めない（要対処） | JSON として読めない、読み取りを拒否された | 手作業の編集ミス、ほかのツールの書き込み途中 | 「設定を見る」で直す。`.turtle-hub-backup` から戻す | 壊れた箇所の行・列を表示する |
| N22 | 登録内容が今の版と違う（注意・修復可） | 登録している（知らせ, コマンド）の組が今の版と一致しない。足りない知らせ・古い登録・重複・Antigravity の `enabled: false` を示す | ユーザー名やホームフォルダの変更、古い版で登録、手作業の書き換え | 修復。Codex は続けて承認し直す（N43） | — |

## ④ AI ツール側の設定・管理ポリシー（N30〜N53）

| コード | 現象 | 判定 | 想定原因 | 利用者の対処 | 開発側の改善案 |
|---|---|---|---|---|---|
| N30 | Claude Code のユーザー設定ですべてのフックが止められている（要対処・修復可） | `~/.claude/settings.json` に `"disableAllHooks": true` | 利用者や別のツールが設定した | 修復（わざとならそのまま） | — |
| N31 | Claude Code の管理設定でユーザーのフックが止められている（要対処） | `%ProgramFiles%\ClaudeCode\managed-settings.json`、`managed-settings.d\*.json`、`HKLM` / `HKCU\SOFTWARE\Policies\ClaudeCode` の値 `Settings` に `allowManagedHooksOnly: true`、`disableAllHooks: true`、`strictPluginOnlyCustomization`（true または `hooks` を含む配列）のどれか | PC の管理者が配布した設定 | 管理者に相談（`allowManagedHooksOnly` の解除、または管理設定へのフックの追加） | 管理設定へ入れるためのフック定義を出力する |
| N32 | Claude Code が別の場所の設定を読んでいる（要対処） | 環境変数 `CLAUDE_CONFIG_DIR` が `~/.claude` 以外で、その場所の `settings.json` にハブの登録がない | 設定フォルダを移している | 解除するか、hooks をその場所へ写す | `CLAUDE_CONFIG_DIR` を見て登録先を変える |
| N33 | ワークスペースの設定でフックが止められている（注意） | 開いているスロットのフォルダの `.claude/settings.json` / `settings.local.json` に `"disableAllHooks": true` | リポジトリやローカルの設定 | わざとでなければ取り除く（共有設定はチームに確認） | — |
| N40 | Codex の設定でフックの機能が切られている（要対処） | `config.toml`（`CODEX_HOME` があればその中）の `[features]` に `hooks = false` / `codex_hooks = false` | 利用者が切った | 取り除いて Codex を開き直す | — |
| N41 | Codex の管理設定でユーザーのフックが止められている（要対処） | `%ProgramData%\OpenAI\Codex\*.toml` に `allow_managed_hooks_only = true` または `[features] hooks = false` | PC の管理者が配布した設定 | 管理者に相談 | — |
| N42 | Codex が別の場所の設定を読んでいる（要対処） | 環境変数 `CODEX_HOME` が `~/.codex` 以外で、その場所の `hooks.json` にハブの登録がない | 設定フォルダを移している | 解除するか、hooks.json を写して `/hooks` で承認 | `CODEX_HOME` を見て登録先を変える |
| N43 | Codex のフックが承認されていない（要対処・修復可） | `hooks/list` で、ハブのフックに `trusted`・`managed` 以外（`untrusted`・`modified`）がある | 初めて設定した、登録の内容が変わった、Codex の設定（`config.toml`）を作り直した | 修復でコマンドを確かめて承認（Codex CLI の `/hooks` でもよい）。そのあと、Codex で新しい会話を始めるか VS Code のウィンドウを再読み込みする（開いたままの会話には反映されない） | — |
| N44 | Codex の画面でハブのフックがオフ（注意） | 承認済みだが `enabled` が false | 利用者が Codex のフックの画面で切った | Codex のフックの画面でオンに戻す（利用者の選択なので、ハブからは戻さない） | — |
| N50 | GitHub Copilot のポリシーでユーザーのフックが止められている（要対処） | `%ProgramData%\GitHub\Copilot\policy.d\*.json`、または `HKLM` / `HKCU\SOFTWARE\Policies\GitHub\Copilot` に `allowManagedHooksOnly` / `strictPluginOnlyCustomization`（hooks） | PC の管理者が配布したポリシー | 管理者に相談。VS Code の Copilot は、歯車設定の「[フックなしで表示する](ai-notification-hooks.md#vs-code-の-github-copilot-でフックが使えないとき)」で代わりに表示できる | — |
| N51 | VS Code のポリシーでチャットのフックが管理者のものだけ（要対処） | `HKLM` / `HKCU\SOFTWARE\Policies\Microsoft\VSCode` の `ChatAllowManagedHooksOnly` が有効 | PC の管理者が配布した VS Code のポリシー（Copilot CLI には影響しない） | 管理者に相談。許可されるまでは「フックなしで表示する」（N50 と同じ） | — |
| N52 | Copilot が別の場所のフックを読んでいる（要対処） | 環境変数 `COPILOT_HOME` が `~/.copilot` 以外で、その場所の `hooks\turtle-ai-quartet-hub.json` にハブの登録がない | 設定フォルダを移している | 解除するか、専用ファイルを写す | `COPILOT_HOME` を見て登録先を変える |
| N53 | Copilot のユーザー設定に `disableAllHooks` がある（注意） | `~/.copilot/settings.json` に `"disableAllHooks": true` | 利用者が設定した | わざとでなければ取り除く | — |
| N54 | VS Code の設定でチャットのフックが切られている（注意） | `%APPDATA%\Code\User\settings.json`（Insiders も）の `chat.useHooks` / `chat.hooks.enabled` が false、またはポリシー `ChatHooks`（`HKLM` / `HKCU\SOFTWARE\Policies\Microsoft\VSCode`）が 0 | 利用者の設定、または PC の管理者のポリシー。公式の説明では `chat.useHooks` はリポジトリとカスタムエージェントのフックだけを止めるが、版や会話の種類によってはユーザーのフックにも効く | 設定なら true に戻すか消して VS Code を開き直す。ポリシーは管理者に相談。許可されるまでは「フックなしで表示する」（N50 と同じ） | — |

環境変数は、ハブのプロセス → ユーザー → マシンの順に読む。AI ツールを VS Code の設定などで別の環境変数付きで起動しているときは、解析と食い違うことがある。

根拠: Claude Code の [settings](https://code.claude.com/docs/en/settings)・[hooks](https://code.claude.com/docs/en/hooks)・[managed settings](https://code.claude.com/docs/en/managed-settings)、VS Code の [agent hooks](https://code.visualstudio.com/docs/copilot/customization/hooks)・[AI 設定の管理](https://code.visualstudio.com/docs/enterprise/manage-ai-settings)、GitHub Copilot の [hooks reference](https://docs.github.com/en/copilot/reference/hooks-reference)、Codex の [hooks](https://developers.openai.com/codex/hooks)（2026-12-11 確認）。

## ⑤ 届いた知らせ（N60〜N62）

| コード | 現象 | 判定 | 想定原因 | 利用者の対処 | 開発側の改善案 |
|---|---|---|---|---|---|
| N60 | 開始・完了の知らせがどのスロットのフォルダとも合わない（スロットに結びついた知らせが今日 0 件なら要対処、ほかは注意） | 今日のログの `AI event unmatched:` のうち、開始・応答終了として扱う知らせがある（会話の終了 `sessionEnd`・入力待ち `idle_prompt` などは数えない） | AI をスロット外のフォルダで動かした。ネットワークドライブと UNC、サブストドライブ、シンボリックリンクなど、同じ場所の書き方の違い | スロットで開いているフォルダ（またはその中）で AI を動かす | 書き方の違う同じ場所（UNC とドライブ文字、リンク先）を同一視する |
| N61 | AI ツールからの知らせが今日は 1 件もハブに届いていない（注意） | 今日のログに AI の知らせが 1 件もなく、試験送信は届き、設定済みのツールがある。原因に「最後に届いた日時とツール」を入れる | 受け口・PowerShell・登録は正常なので、AI ツールがフックを起動していない（VS Code や AI ツールの更新、この PC からは見えない組織の設定、Codex の未承認、開き直し忘れ）。今日まだ AI を使っていないだけのこともある | AI に短い指示を出してから再解析。0 件のままなら、ツールの画面で確かめる（VS Code: コマンドパレットで「hooks」→ チャットのフック一覧に turtle-ai-quartet-hub があるか・「Won't run」の表示がないか。Claude Code: `/hooks`。Codex: 確認した内容の「Codex のフックの承認」）。通知が届いている PC と版を比べる | VS Code・拡張機能の版と更新日時の表示（N63 と同時に実装済み）。VS Code 側でフックが読み込まれたかを確かめる手段を探す |
| N63 | 更新のあとから知らせが届かなくなったツールがある（注意） | VS Code（内蔵 Copilot）・拡張機能がこの PC でその版になった日時が、そのツールの最後の知らせより後で、かつ最後の知らせが更新の 3 日前以内（更新の直前まで使っていた） | 更新でフックの読み込み方や実行のしかたが変わった。更新のあとにまだそのツールを使っていないだけのこともある | そのツールで指示を出して再解析。届かないままなら版と N63 を伝える。拡張機能なら「別のバージョンをインストール」で 1 つ前の版に戻して切り分ける | 版ごとのフックの仕様変更を調べ、ハブの登録を合わせる |
| N62 | ウィンドウを開いているスロットがない（注意） | ウィンドウを持つスロットが 0 | 照合する相手がない | ハブから VS Code などを起動する | — |

## 判定を追加・変更するとき

1. `AiNotifyDiagnosticsService` の該当する `Analyze...` に判定を追加する（コード番号は既存を変えず、空いている番号か末尾に足す）。
2. 修復できるものは `AiNotifyFixKind` を足し、`ApplyFixes` に処理を書く。利用者の設定を書き換えるときは `.turtle-hub-backup` を残す。
3. `AiNotifyDiagnosticsTests` に、その現象を合成データで再現するテストを足す（実行中のハブの受け口へは送らない）。
4. この一覧に行を追加する。
