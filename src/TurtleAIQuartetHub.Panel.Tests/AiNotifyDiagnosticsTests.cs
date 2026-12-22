using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using TurtleAIQuartetHub.Panel.Models;
using TurtleAIQuartetHub.Panel.Services;

// 「通知を解析」の判定と修復。実際の受け口（実行中のハブ）へは送らず、試験送信の結果は合成して渡す。
internal static class AiNotifyDiagnosticsTests
{
    public const int Count = 55;

    private const string HealthyCheckOutput =
        "LANG=FullLanguage\nPSVERSION=5.1.26100.1\nPOLICY=MachinePolicy:Undefined\nPOLICY=UserPolicy:Undefined\n"
        + "POLICY=Process:Bypass\nPOLICY=CurrentUser:RemoteSigned\nPOLICY=LocalMachine:Restricted\nEFFECTIVE=Bypass\nPIPECLASS=ok\n";

    public static async Task RunAsync(List<string> failures)
    {
        CheckProbeRegistry(failures);
        CheckParsers(failures);
        CheckCalendarIndependence(failures);
        await CheckProcessRunnerAsync(failures);

        var root = Path.Combine(Path.GetTempPath(), "turtle-notify-diagnostics-" + Guid.NewGuid().ToString("N"));
        try
        {
            CheckHealthyAndReadOnly(failures, Path.Combine(root, "healthy"));
            CheckHubAndPowerShell(failures, Path.Combine(root, "powershell"));
            CheckRegistrationsAndFixes(failures, Path.Combine(root, "fixes"));
            CheckToolPolicies(failures, Path.Combine(root, "policies"));
            CheckLog(failures, Path.Combine(root, "log"));
            CheckVsCode(failures, Path.Combine(root, "vscode"));
        }
        finally
        {
            try
            {
                if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    private static void CheckProbeRegistry(List<string> failures)
    {
        var registry = new AiNotifyProbeRegistry();
        var waiter = registry.Register("diag-1");
        var accepted = registry.TryAccept(["--ai-event", AiNotifyDiagnosticsService.ProbeToolName, "Probe", @"C:\work", "diag-1", "pipe"]);
        Check(failures, "試験の知らせは受け取り、待っている解析へ届いたことを伝える",
            accepted && waiter.IsCompletedSuccessfully && waiter.Result);
        Check(failures, "遅れて届いた試験の知らせ（待ち手なし）もスロットへ渡さない",
            registry.TryAccept(["--ai-event", "Quartet-Diagnostic", "Probe", @"C:\work", "diag-unknown", ""]));
        Check(failures, "AI ツールの本物の知らせは試験として扱わない",
            !registry.TryAccept(["--ai-event", "claude", "Stop", @"C:\work", "abc", ""])
            && !registry.TryAccept(["--activate"]) && !registry.TryAccept(null));
    }

    private static void CheckParsers(List<string> failures)
    {
        var blocked = AiNotifyDiagnosticsService.ParseCheckOutput(
            new AiNotifyProcessRun(true, false, 1, TimeSpan.FromSeconds(1), string.Empty,
                "このシステムではスクリプトの実行が無効になっているため... + FullyQualifiedErrorId : UnauthorizedAccess", string.Empty),
            new AiNotifyProcessRun(true, false, 0, TimeSpan.FromSeconds(1),
                "LANG=FullLanguage\r\nPOLICY=MachinePolicy:AllSigned\r\nPOLICY=UserPolicy:Undefined\r\n", string.Empty, string.Empty));
        Check(failures, "スクリプトが実行ポリシーで止められたことを、英語の識別子と GPO の値で見分ける",
            blocked.ScriptBlocked && blocked.PolicyBlocksScripts && !blocked.ConstrainedLanguage
            && blocked.PolicySummary.Contains("MachinePolicy=AllSigned", StringComparison.Ordinal));

        var remoteSigned = AiNotifyDiagnosticsService.ParseCheckOutput(
            new AiNotifyProcessRun(true, false, 0, TimeSpan.FromSeconds(1),
                "LANG=FullLanguage\nPOLICY=MachinePolicy:RemoteSigned\nPOLICY=UserPolicy:Undefined\n", string.Empty, string.Empty), null);
        Check(failures, "GPO の RemoteSigned はローカルの通知スクリプトを止めないので問題にしない",
            !remoteSigned.PolicyBlocksScripts && !remoteSigned.ScriptBlocked);

        var constrained = AiNotifyDiagnosticsService.ParseCheckOutput(
            new AiNotifyProcessRun(true, false, 0, TimeSpan.FromSeconds(1), "LANG=ConstrainedLanguage\nPIPECLASS=blocked\n", string.Empty, string.Empty), null);
        Check(failures, "制限付き言語モードと、受け口へ書き込むクラスが使えないことを見分ける",
            constrained.ConstrainedLanguage && constrained.PipeClassBlocked);

        var codex = AiNotifyDiagnosticsService.FindCodexHookRestrictions(
            "model = \"gpt\"\n# [features] hooks = false はコメント\n[features]\nhooks = false # 切った\n[hooks]\nenabled = true\n", managed: false);
        var dotted = AiNotifyDiagnosticsService.FindCodexHookRestrictions("features.codex_hooks = false\n", managed: false);
        var managed = AiNotifyDiagnosticsService.FindCodexHookRestrictions("allow_managed_hooks_only = true\n[features]\nhooks = true\n", managed: true);
        Check(failures, "Codex の config.toml の [features] hooks = false・ドット記法・管理設定を読み分ける（コメントと [hooks] は無視）",
            codex.SequenceEqual(["features.hooks = false"]) && dotted.SequenceEqual(["features.codex_hooks = false"])
            && managed.SequenceEqual(["allow_managed_hooks_only = true"]));

        var flags = AiNotifyDiagnosticsService.ReadHookRestrictionFlags(
            "{ // 管理設定\n \"allowManagedHooksOnly\": true, \"disableAllHooks\": true, \"strictPluginOnlyCustomization\": [\"skills\", \"hooks\"] }", includeDisableAllHooks: true);
        var harmless = AiNotifyDiagnosticsService.ReadHookRestrictionFlags(
            "{ \"allowManagedHooksOnly\": false, \"strictPluginOnlyCustomization\": [\"skills\"], \"permissions\": {} }", includeDisableAllHooks: true);
        Check(failures, "管理設定のフック制限（allowManagedHooksOnly・disableAllHooks・strictPluginOnlyCustomization の hooks）を見つける",
            flags.SequenceEqual(["allowManagedHooksOnly", "disableAllHooks", "strictPluginOnlyCustomization"])
            && harmless.Count == 0
            && AiNotifyDiagnosticsService.ReadHookRestrictionFlags("{ 壊れた", includeDisableAllHooks: true).Count == 0);

        var log = AiNotifyDiagnosticsService.SummarizeLog(
        [
            "[2026-12-10T18:32:00.0000000+09:00] [INFO] AI event: copilot agentStop (end_turn) […aaaa1111] -> B:Done",
            "[2026-12-11T09:00:01.0000000+09:00] [INFO] AI event: claude UserPromptSubmit […6ffc2354] -> D:Working",
            "[2026-12-11T09:05:02.0000000+09:00] [INFO] AI event unmatched: copilot agentStop (end_turn) […b8c4414b] cwd=c:\\other\\repo",
            "[2026-12-11T09:05:40.0000000+09:00] [INFO] AI event unmatched: copilot sessionEnd (user_exit) […b8c4414b] cwd=c:\\closed",
            "[2026-12-11T09:06:03.0000000+09:00] [INFO] AI event ignored: codex PermissionRequest",
            "[2026-12-11T09:07:04.0000000+09:00] [INFO] AI notify analysis probe received (pipe)."
        ], Today.Date);
        Check(failures, "今日のログから、表示に使った・合わない（うち開始・完了）・使わない知らせを数え、試験の知らせは数えない",
            log is { Matched: 1, Unmatched: 2, UnmatchedDisplay: 1, Ignored: 1 } && log.LastMatchedTime == "09:00"
            && log.LastByTool["copilot"].EventName == "sessionEnd" && log.LastByTool["claude"].At.Hour == 9
            && log.LastByTool["codex"].EventName == "PermissionRequest" && log.LastAny!.Tool == "codex"
            && log.LastUnmatchedCwd == @"c:\other\repo" && log.LastUnmatchedTime == "09:05"
            && log.LastMatched.StartsWith("claude UserPromptSubmit", StringComparison.Ordinal));
    }

    private static void CheckCalendarIndependence(List<string> failures)
    {
        // 地域設定で和暦を選んだ PC でも、ログの「今日」を取り違えない（yyyy が元号の年にならない）。
        var original = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            var japanese = new System.Globalization.CultureInfo("ja-JP");
            japanese.DateTimeFormat.Calendar = new System.Globalization.JapaneseCalendar();
            System.Globalization.CultureInfo.CurrentCulture = japanese;
            var summary = AiNotifyDiagnosticsService.SummarizeLog(
                ["[2026-12-11T09:00:01.0000000+09:00] [INFO] AI event: claude Stop […6ffc2354] -> D:Done"], Today.Date);
            Check(failures, "和暦の地域設定でも、ログの今日の知らせを数え、本日分のログの日付を西暦で照合する",
                summary.Matched == 1 && summary.LastMatchedTime == "09:00"
                && DiagnosticLog.FormatLineDate(Today) == "2026-12-11");
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = original;
        }
    }

    private static async Task CheckProcessRunnerAsync(List<string> failures)
    {
        var exitCode = new ProcessStartInfo("powershell.exe");
        foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-Command", "[Console]::In.ReadToEnd().Trim(); exit 3" })
        {
            exitCode.ArgumentList.Add(argument);
        }

        var run = await AiNotifyDiagnosticsService.RunProcessAsync(exitCode, "hello-probe", TimeSpan.FromSeconds(30), CancellationToken.None);
        Check(failures, "外部プロセスへ標準入力を渡し、出力と終了コードを受け取る",
            run is { Started: true, TimedOut: false, ExitCode: 3 } && run.StandardOutput.Contains("hello-probe", StringComparison.Ordinal));

        var missing = await AiNotifyDiagnosticsService.RunProcessAsync(
            new ProcessStartInfo(Path.Combine(Path.GetTempPath(), "no-such-" + Guid.NewGuid().ToString("N") + ".exe")),
            null, TimeSpan.FromSeconds(5), CancellationToken.None);
        Check(failures, "起動できないプロセスは例外を外へ出さず、起動できなかった結果を返す",
            !missing.Started && missing.StartError.Length > 0);

        // 本物の Windows PowerShell で、確認用スクリプト（-File）とコマンド（-Command）が読める形で答えるか。受け口へは送らない。
        var home = Path.Combine(Path.GetTempPath(), "turtle-notify-check-" + Guid.NewGuid().ToString("N"));
        try
        {
            var installer = new AiNotifyHookInstaller(home);
            Directory.CreateDirectory(Path.GetDirectoryName(installer.ScriptPath)!);
            var scriptRun = await AiNotifyDiagnosticsService.RunCheckScriptAsync(installer, CancellationToken.None);
            var commandRun = await AiNotifyDiagnosticsService.RunProcessAsync(
                AiNotifyDiagnosticsService.CreatePowerShellCommandStartInfo(), null, TimeSpan.FromSeconds(30), CancellationToken.None);
            var parsed = AiNotifyDiagnosticsService.ParseCheckOutput(scriptRun, commandRun);
            var commandOnly = AiNotifyDiagnosticsService.ParseCheckOutput(null, commandRun);
            Check(failures, "確認用スクリプトとコマンドが、言語モード・実行ポリシー 5 段を答え、確認用スクリプトは残さない",
                parsed.HasData && parsed.LanguageMode.Length > 0 && parsed.Policies.Count == 5
                && commandOnly.HasData && commandOnly.Policies.Count == 5
                && Directory.GetFiles(Path.GetDirectoryName(installer.ScriptPath)!).Length == 0);
        }
        finally
        {
            if (Directory.Exists(home)) Directory.Delete(home, recursive: true);
        }
    }

    private static void CheckHealthyAndReadOnly(List<string> failures, string home)
    {
        var installer = CreateInstalled(home, ".claude", ".codex");
        var workspace = Directory.CreateDirectory(Path.Combine(home, "work")).FullName;
        var environment = Env(home, workspace);
        var before = Snapshot(home);
        var diagnosis = AiNotifyDiagnosticsService.Analyze(installer, environment, HealthyProbes());
        Check(failures, "すべて正常なら問題なし・修復なしで、確認した内容は並べる",
            diagnosis.Findings.Count == 0 && diagnosis.KeywordText == "問題なし" && diagnosis.FixableCount == 0
            && diagnosis.Level == SystemHealthLevel.Normal && diagnosis.Checks.Count >= 10
            && diagnosis.Checks.Any(check => check.Name == "PowerShell からの試験送信" && check.State == AiNotifyCheckState.Ok)
            && diagnosis.Checks.Any(check => check.Name.StartsWith("Git Bash", StringComparison.Ordinal) && check.State == AiNotifyCheckState.Ok));
        Check(failures, "解析（判定）は設定ファイル・バックアップ・スクリプトを作らず変えない",
            Snapshot(home).SequenceEqual(before));

        var report = diagnosis.BuildReportText("1.2.3.4");
        Check(failures, "コピー用の全文に結論・キーワード・確認した内容・版を入れる",
            report.Contains("キーワード: 問題なし", StringComparison.Ordinal) && report.Contains("ハブ 1.2.3.4", StringComparison.Ordinal)
            && report.Contains("[OK] ハブの受け口", StringComparison.Ordinal));
    }

    private static void CheckHubAndPowerShell(List<string> failures, string home)
    {
        var installer = CreateInstalled(home, ".claude");
        var workspace = Directory.CreateDirectory(Path.Combine(home, "work")).FullName;
        var environment = Env(home, workspace);

        var pipeDown = AiNotifyDiagnosticsService.Analyze(installer, environment,
            HealthyProbes() with { PipeSelfTestDelivered = false, PowerShellProbe = Probe(delivered: false), GitBashProbe = Probe(delivered: false) });
        Check(failures, "受け口が受け取れないときは N1 だけを出し、PowerShell 側の原因（N13〜N15・N18）を重ねない",
            Codes(pipeDown).Contains("N1") && !Codes(pipeDown).Overlaps(["N13", "N14", "N15", "N18"]));

        var elevated = AiNotifyDiagnosticsService.Analyze(installer, Env(home, workspace, elevated: true), HealthyProbes());
        Check(failures, "ハブが管理者として実行されていれば、試験送信が届いても N2（要対処）",
            Find(elevated, "N2") is { Level: SystemHealthLevel.Critical });

        var many = AiNotifyDiagnosticsService.Analyze(installer, Env(home, workspace, otherHubs: 1), HealthyProbes());
        Check(failures, "ハブのプロセスが複数なら N3（注意）", Find(many, "N3") is { Level: SystemHealthLevel.Warning });

        var noPath = AiNotifyDiagnosticsService.Analyze(installer, Env(home, workspace, path: @"C:\Other"), HealthyProbes());
        Check(failures, "PATH に Windows PowerShell のフォルダが無ければ N12（注意）", Find(noPath, "N12") is { Level: SystemHealthLevel.Warning });

        var gpo = AiNotifyDiagnosticsService.Analyze(installer, environment, HealthyProbes() with
        {
            PowerShellProbe = Probe(delivered: false),
            PowerShellCheck = new AiNotifyProcessRun(true, false, 1, TimeSpan.FromSeconds(1), string.Empty, "FullyQualifiedErrorId : UnauthorizedAccess", string.Empty),
            PowerShellCommandCheck = new AiNotifyProcessRun(true, false, 0, TimeSpan.FromSeconds(1),
                "LANG=FullLanguage\nPOLICY=MachinePolicy:AllSigned\nPOLICY=UserPolicy:Undefined\n", string.Empty, string.Empty),
            GitBashProbe = Probe(delivered: false)
        });
        Check(failures, "グループポリシーでスクリプトが止められて届かないときは N13（修復なし）で、Git Bash の N18 は重ねない",
            Find(gpo, "N13") is { Level: SystemHealthLevel.Critical, CanFix: false } && !Codes(gpo).Overlaps(["N14", "N15", "N18"]));

        var clm = AiNotifyDiagnosticsService.Analyze(installer, environment, HealthyProbes() with
        {
            PowerShellProbe = Probe(delivered: false),
            PowerShellCheck = new AiNotifyProcessRun(true, false, 0, TimeSpan.FromSeconds(1), "LANG=ConstrainedLanguage\nPOLICY=MachinePolicy:Undefined\nPIPECLASS=blocked\n", string.Empty, string.Empty)
        });
        Check(failures, "制限付き言語モードで届かないときは N14", Find(clm, "N14") is { Level: SystemHealthLevel.Critical } && !Codes(clm).Contains("N15"));

        var unknown = AiNotifyDiagnosticsService.Analyze(installer, environment, HealthyProbes() with { PowerShellProbe = Probe(delivered: false, error: "何かのエラー") });
        Check(failures, "PowerShell は動いたのに届かない原因不明のときは N15（スクリプトの書き直しで修復を試せる）",
            Find(unknown, "N15") is { CanFix: true, Fix: AiNotifyFixKind.ReinstallHooks } finding && finding.Cause.Contains("何かのエラー", StringComparison.Ordinal));

        var slow = AiNotifyDiagnosticsService.Analyze(installer, environment, HealthyProbes() with { PowerShellProbe = Probe(delivered: true, seconds: 5) });
        var verySlow = AiNotifyDiagnosticsService.Analyze(installer, environment, HealthyProbes() with { PowerShellProbe = Probe(delivered: true, seconds: 9) });
        Check(failures, "PowerShell の起動が遅いと N16（4 秒以上は注意、打ち切り 10 秒の 2 秒前からは要対処）",
            Find(slow, "N16") is { Level: SystemHealthLevel.Warning } && Find(verySlow, "N16") is { Level: SystemHealthLevel.Critical });

        var notStarted = AiNotifyDiagnosticsService.Analyze(installer, environment, HealthyProbes() with
        {
            PowerShellProbe = new AiNotifyProbe(AiNotifyProcessRun.NotStarted("アクセスが拒否されました。"), false)
        });
        var timedOut = AiNotifyDiagnosticsService.Analyze(installer, environment, HealthyProbes() with
        {
            PowerShellProbe = new AiNotifyProbe(new AiNotifyProcessRun(true, true, -1, TimeSpan.FromSeconds(20), string.Empty, string.Empty, string.Empty), false)
        });
        Check(failures, "PowerShell を起動できない・終わらないときは N17",
            Find(notStarted, "N17") is { } started && started.Cause.Contains("アクセスが拒否されました。", StringComparison.Ordinal)
            && Find(timedOut, "N17") is not null);

        var bash = AiNotifyDiagnosticsService.Analyze(installer, environment, HealthyProbes() with
        {
            GitBashProbe = new AiNotifyProbe(new AiNotifyProcessRun(true, false, 127, TimeSpan.FromSeconds(1), string.Empty, "bash: powershell.exe: command not found", string.Empty), false)
        });
        Check(failures, "PowerShell 直接なら届くのに Git Bash からだけ届かないときは N18（Claude Code 設定済みなら要対処）",
            Find(bash, "N18") is { Level: SystemHealthLevel.Critical } finding18 && finding18.Cause.Contains("command not found", StringComparison.Ordinal));

        var noBash = AiNotifyDiagnosticsService.Analyze(installer, environment, HealthyProbes() with { GitBashPath = null, GitBashProbe = null });
        Check(failures, "Git Bash が無い PC では Git Bash の確認を飛ばし、問題にしない",
            !Codes(noBash).Contains("N18")
            && noBash.Checks.Any(check => check.Name.StartsWith("Git Bash", StringComparison.Ordinal) && check.State == AiNotifyCheckState.Skipped));
    }

    private static void CheckRegistrationsAndFixes(List<string> failures, string home)
    {
        var installer = CreateInstalled(home, ".claude", ".grok");
        var workspace = Directory.CreateDirectory(Path.Combine(home, "work")).FullName;
        var environment = Env(home, workspace);

        File.Delete(installer.ScriptPath);
        var missingScript = AiNotifyDiagnosticsService.Analyze(installer, environment, HealthyProbes() with { PowerShellProbe = null, GitBashProbe = null });
        Check(failures, "登録はあるのにスクリプトだけ消えていれば N10（修復できる）で、PowerShell の試験は飛ばす",
            Find(missingScript, "N10") is { Level: SystemHealthLevel.Critical, Fix: AiNotifyFixKind.ReinstallHooks }
            && missingScript.Checks.Any(check => check.Name == "PowerShell からの試験送信" && check.State == AiNotifyCheckState.Skipped)
            && !Codes(missingScript).Contains("N20"));
        var outcome = AiNotifyDiagnosticsService.ApplyFixes(installer, missingScript);
        Check(failures, "修復でスクリプトを書き直し、解析し直すと N10 が消える",
            File.Exists(installer.ScriptPath) && outcome.InstallResults is not null
            && !Codes(AiNotifyDiagnosticsService.Analyze(installer, environment, HealthyProbes())).Contains("N10"));

        File.WriteAllText(installer.ScriptPath, "# 書き換えられた", new UTF8Encoding(false));
        var stale = AiNotifyDiagnosticsService.Analyze(installer, environment, HealthyProbes());
        Check(failures, "スクリプトの内容が今の版と違えば N11（修復できる）", Find(stale, "N11") is { Fix: AiNotifyFixKind.ReinstallHooks });

        // Claude Code の Stop だけを消し、Grok は手作業で別のパスへ書き換える。
        installer.Install();
        var claude = JsonNode.Parse(File.ReadAllText(installer.ClaudeSettingsPath))!.AsObject();
        claude["hooks"]!.AsObject().Remove("Stop");
        claude["userKey"] = "残す";
        File.WriteAllText(installer.ClaudeSettingsPath, claude.ToJsonString());
        File.WriteAllText(installer.GrokHooksPath, File.ReadAllText(installer.GrokHooksPath).Replace("ai-notify.ps1", "ai-notify.ps1 -Old", StringComparison.Ordinal));
        var outdated = AiNotifyDiagnosticsService.Analyze(installer, environment, HealthyProbes());
        var registration = installer.InspectRegistrations();
        Check(failures, "足りない知らせや古い通知先は N22 で、ツールごとの違いを示す",
            Find(outdated, "N22") is { Fix: AiNotifyFixKind.ReinstallHooks } finding22
            && finding22.Cause.Contains("Claude Code（足りない知らせ: Stop）", StringComparison.Ordinal)
            && finding22.Cause.Contains("Grok", StringComparison.Ordinal)
            && registration.Single(report => report.Tool == "claude") is { IsCurrent: false }
            && registration.Single(report => report.Tool == "grok") is { IsCurrent: false });
        AiNotifyDiagnosticsService.ApplyFixes(installer, outdated);
        Check(failures, "修復で登録を揃え、利用者の設定キーは残す",
            installer.InspectRegistrations().Where(report => report.Status != AiNotifyHookStatus.ToolMissing).All(report => report.IsCurrent)
            && JsonNode.Parse(File.ReadAllText(installer.ClaudeSettingsPath))!["userKey"]!.GetValue<string>() == "残す");

        Directory.CreateDirectory(Path.Combine(home, ".copilot"));
        var unset = AiNotifyDiagnosticsService.Analyze(installer, environment, HealthyProbes());
        Check(failures, "設定フォルダはあるのにフックが未設定のツールは N20（ほかに設定済みがあれば注意）",
            Find(unset, "N20") is { Level: SystemHealthLevel.Warning, Fix: AiNotifyFixKind.ReinstallHooks } finding20
            && finding20.Symptom.Contains("GitHub Copilot", StringComparison.Ordinal));

        File.WriteAllText(installer.GrokHooksPath, "{ 壊れた JSON");
        var broken = AiNotifyDiagnosticsService.Analyze(installer, environment, HealthyProbes());
        Check(failures, "読めない設定ファイルは N21（修復で上書きしない）", Find(broken, "N21") is { CanFix: false });
        File.Delete(installer.GrokHooksPath);

        var settings = JsonNode.Parse(File.ReadAllText(installer.ClaudeSettingsPath))!.AsObject();
        settings["disableAllHooks"] = true;
        File.WriteAllText(installer.ClaudeSettingsPath, settings.ToJsonString());
        var disabled = AiNotifyDiagnosticsService.Analyze(installer, environment, HealthyProbes());
        Check(failures, "Claude Code のユーザー設定の disableAllHooks: true は N30（修復できる）",
            Find(disabled, "N30") is { Level: SystemHealthLevel.Critical, Fix: AiNotifyFixKind.RemoveClaudeDisableAllHooks });
        AiNotifyDiagnosticsService.ApplyFixes(installer, disabled);
        var afterFix = JsonNode.Parse(File.ReadAllText(installer.ClaudeSettingsPath))!.AsObject();
        var backup = File.ReadAllText(installer.ClaudeSettingsPath + ".turtle-hub-backup");
        Check(failures, "修復は disableAllHooks だけを取り除き、利用者の値はバックアップに残す",
            !afterFix.ContainsKey("disableAllHooks") && afterFix["userKey"]!.GetValue<string>() == "残す"
            && backup.Contains("disableAllHooks", StringComparison.Ordinal)
            && !Codes(AiNotifyDiagnosticsService.Analyze(installer, environment, HealthyProbes())).Contains("N30"));
    }

    private static void CheckToolPolicies(List<string> failures, string home)
    {
        var installer = CreateInstalled(home, ".claude", ".codex", ".copilot");
        var workspace = Directory.CreateDirectory(Path.Combine(home, "work")).FullName;
        var programFiles = Path.Combine(home, "ProgramFiles");
        var programData = Path.Combine(home, "ProgramData");

        Directory.CreateDirectory(Path.Combine(programFiles, "ClaudeCode", "managed-settings.d"));
        File.WriteAllText(Path.Combine(programFiles, "ClaudeCode", "managed-settings.d", "10-hooks.json"), "{ \"allowManagedHooksOnly\": true }");
        var managedFile = AiNotifyDiagnosticsService.Analyze(installer, Env(home, workspace), HealthyProbes());
        Check(failures, "Claude Code の管理設定（managed-settings.d）の allowManagedHooksOnly は N31",
            Find(managedFile, "N31") is { CanFix: false } finding31 && finding31.Cause.Contains("10-hooks.json", StringComparison.Ordinal));
        Directory.Delete(Path.Combine(programFiles, "ClaudeCode"), recursive: true);

        var registryPolicy = AiNotifyDiagnosticsService.Analyze(installer, Env(home, workspace, policies: new()
        {
            [@"HKLM|SOFTWARE\Policies\ClaudeCode"] = new() { ["Settings"] = "{\"strictPluginOnlyCustomization\": [\"hooks\"]}" }
        }), HealthyProbes());
        Check(failures, "レジストリで配布された Claude Code の管理設定も N31",
            Find(registryPolicy, "N31") is { } fromRegistry && fromRegistry.Cause.Contains(@"HKLM\SOFTWARE\Policies\ClaudeCode", StringComparison.Ordinal));

        var otherConfig = Path.Combine(home, "claude-work");
        var configDir = AiNotifyDiagnosticsService.Analyze(installer, Env(home, workspace, variables: new() { ["CLAUDE_CONFIG_DIR"] = otherConfig }), HealthyProbes());
        Directory.CreateDirectory(otherConfig);
        File.Copy(installer.ClaudeSettingsPath, Path.Combine(otherConfig, "settings.json"));
        var configDirWithHooks = AiNotifyDiagnosticsService.Analyze(installer, Env(home, workspace, variables: new() { ["CLAUDE_CONFIG_DIR"] = otherConfig }), HealthyProbes());
        Check(failures, "CLAUDE_CONFIG_DIR が別の場所でハブのフックが無ければ N32、写してあれば問題にしない",
            Find(configDir, "N32") is not null && !Codes(configDirWithHooks).Contains("N32"));

        Directory.CreateDirectory(Path.Combine(workspace, ".claude"));
        File.WriteAllText(Path.Combine(workspace, ".claude", "settings.local.json"), "{ \"disableAllHooks\": true }");
        var workspaceDisabled = AiNotifyDiagnosticsService.Analyze(installer, Env(home, workspace), HealthyProbes());
        Check(failures, "スロットのワークスペースの disableAllHooks は N33（注意・修復しない）",
            Find(workspaceDisabled, "N33") is { Level: SystemHealthLevel.Warning, CanFix: false });
        Directory.Delete(Path.Combine(workspace, ".claude"), recursive: true);

        File.WriteAllText(Path.Combine(home, ".codex", "config.toml"), "[features]\nhooks = false\n");
        Directory.CreateDirectory(Path.Combine(programData, "OpenAI", "Codex"));
        File.WriteAllText(Path.Combine(programData, "OpenAI", "Codex", "requirements.toml"), "allow_managed_hooks_only = true\n");
        var codexHome = Path.Combine(home, "codex-work");
        var codex = AiNotifyDiagnosticsService.Analyze(installer, Env(home, workspace), HealthyProbes());
        var codexMoved = AiNotifyDiagnosticsService.Analyze(installer, Env(home, workspace, variables: new() { ["CODEX_HOME"] = codexHome }), HealthyProbes());
        Check(failures, "Codex の hooks = false は N40、管理設定は N41、CODEX_HOME は N42",
            Codes(codex).IsSupersetOf(["N40", "N41"]) && Codes(codexMoved).Contains("N42") && !Codes(codexMoved).Contains("N40"));
        File.Delete(Path.Combine(home, ".codex", "config.toml"));
        Directory.Delete(Path.Combine(programData, "OpenAI"), recursive: true);

        Directory.CreateDirectory(Path.Combine(programData, "GitHub", "Copilot", "policy.d"));
        File.WriteAllText(Path.Combine(programData, "GitHub", "Copilot", "policy.d", "org.json"), "{ \"allowManagedHooksOnly\": true }");
        var copilot = AiNotifyDiagnosticsService.Analyze(installer, Env(home, workspace,
            variables: new() { ["COPILOT_HOME"] = Path.Combine(home, "copilot-work") },
            policies: new()
            {
                [@"HKCU|SOFTWARE\Policies\Microsoft\VSCode"] = new() { ["ChatAllowManagedHooksOnly"] = "1" },
                [@"HKLM|SOFTWARE\Policies\GitHub\Copilot"] = new() { ["strictPluginOnlyCustomization"] = "true" }
            }), HealthyProbes());
        Check(failures, "Copilot のポリシー（policy.d とレジストリ）は N50、VS Code の ChatAllowManagedHooksOnly は N51、COPILOT_HOME は N52",
            Codes(copilot).IsSupersetOf(["N50", "N51", "N52"])
            && Find(copilot, "N50")!.Cause.Contains("org.json", StringComparison.Ordinal)
            && Find(copilot, "N50")!.Cause.Contains(@"HKLM\SOFTWARE\Policies\GitHub\Copilot", StringComparison.Ordinal));
        Directory.Delete(Path.Combine(programData, "GitHub"), recursive: true);

        var clean = AiNotifyDiagnosticsService.Analyze(installer, Env(home, workspace), HealthyProbes());
        Check(failures, "制限を取り除くと、ツール側の問題は出ない", clean.Findings.Count == 0);
    }

    private static void CheckLog(List<string> failures, string home)
    {
        var installer = CreateInstalled(home, ".claude");
        var workspace = Directory.CreateDirectory(Path.Combine(home, "work")).FullName;

        var unmatchedOnly = AiNotifyDiagnosticsService.Analyze(installer, Env(home, workspace, log:
        [
            "[2026-12-11T10:00:00.0000000+09:00] [INFO] AI event unmatched: claude Stop […12345678] cwd=D:\\elsewhere"
        ]), HealthyProbes());
        Check(failures, "知らせが届いてもフォルダが合わないだけなら N60（1 件も合わなければ要対処）と、最後のフォルダ・スロットを示す",
            Find(unmatchedOnly, "N60") is { Level: SystemHealthLevel.Critical } finding60
            && finding60.Cause.Contains(@"D:\elsewhere", StringComparison.Ordinal) && finding60.Cause.Contains("A: ", StringComparison.Ordinal));

        var closedOnly = AiNotifyDiagnosticsService.Analyze(installer, Env(home, workspace, log:
        [
            "[2026-12-11T10:00:00.0000000+09:00] [INFO] AI event: claude Stop […12345678] -> A:Done",
            "[2026-12-11T10:01:00.0000000+09:00] [INFO] AI event unmatched: copilot sessionEnd (user_exit) […b8c4414b] cwd=D:\\closed",
            "[2026-12-11T10:02:00.0000000+09:00] [INFO] AI event unmatched: claude Notification (idle_prompt) […12345678] cwd=D:\\closed"
        ]), HealthyProbes());
        Check(failures, "会話を閉じた・入力待ちの知らせだけが合わないときは N60 を出さない（表示に関係しない）",
            !Codes(closedOnly).Contains("N60")
            && closedOnly.Checks.Any(check => check.Name.StartsWith("今日届いた", StringComparison.Ordinal) && check.State == AiNotifyCheckState.Ok));

        var none = AiNotifyDiagnosticsService.Analyze(installer, Env(home, workspace, log: []), HealthyProbes());
        var noneButBroken = AiNotifyDiagnosticsService.Analyze(installer, Env(home, workspace, log: []),
            HealthyProbes() with { PowerShellProbe = Probe(delivered: false) });
        Check(failures, "試験送信は届くのに今日の知らせが 0 件なら N61（AI ツール側）。経路が壊れているときは N61 を出さない",
            Find(none, "N61") is { Level: SystemHealthLevel.Warning } && !Codes(noneButBroken).Contains("N61"));

        var stoppedSinceYesterday = AiNotifyDiagnosticsService.Analyze(installer, Env(home, workspace, log:
        [
            "[2026-12-10T18:32:00.0000000+09:00] [INFO] AI event: claude Stop […12345678] -> A:Done"
        ]), HealthyProbes());
        Check(failures, "今日 0 件の N61 は、最後に届いた日時（昨日など）を示し、ツールの画面での確認手順を案内する",
            Find(stoppedSinceYesterday, "N61") is { } finding61
            && finding61.Cause.Contains("12/10 18:32（Stop）", StringComparison.Ordinal)
            && finding61.Remedy.Contains("hooks", StringComparison.Ordinal)
            && stoppedSinceYesterday.Checks.Any(check => check.Name.StartsWith("ツールごとの最後の知らせ", StringComparison.Ordinal)
                && check.Result.Contains("Claude Code: 12/10 18:32（Stop）", StringComparison.Ordinal)));

        var noSlots = AiNotifyDiagnosticsService.Analyze(installer, Env(home, workspace, openSlots: false), HealthyProbes());
        Check(failures, "ウィンドウを開いているスロットが無ければ N62", Find(noSlots, "N62") is not null);

        var ordered = AiNotifyDiagnosticsService.Analyze(installer, Env(home, workspace, elevated: true, otherHubs: 1, log: []),
            HealthyProbes() with { PowerShellProbe = Probe(delivered: true, seconds: 5) });
        Check(failures, "見つかった問題は要対処を先に、同じ段階はコード番号順に並べ、キーワードはその順で重複しない",
            ordered.Findings.Select(finding => finding.Code).SequenceEqual(["N2", "N3", "N16", "N61"])
            && ordered.KeywordText == "N2・N3・N16・N61" && ordered.Level == SystemHealthLevel.Critical);
    }

    private static void CheckVsCode(List<string> failures, string home)
    {
        var installer = CreateInstalled(home, ".claude", ".copilot");
        var workspace = Directory.CreateDirectory(Path.Combine(home, "work")).FullName;

        // 新しい配置（インストール先\<版ごとのフォルダ>\resources\app）。新しい版のフォルダの作成日時が更新日時。
        var root = Path.Combine(home, "LocalAppData", "Programs", "Microsoft VS Code");
        var oldApp = Directory.CreateDirectory(Path.Combine(root, "aaaa111111", "resources", "app")).FullName;
        File.WriteAllText(Path.Combine(oldApp, "package.json"), "{ \"version\": \"1.149.0\" }");
        Directory.SetCreationTime(Path.Combine(root, "aaaa111111"), new DateTime(2026, 12, 1, 8, 0, 0));
        var newApp = Directory.CreateDirectory(Path.Combine(root, "bbbb222222", "resources", "app")).FullName;
        File.WriteAllText(Path.Combine(newApp, "package.json"), "{ \"version\": \"1.150.0\" }");
        Directory.CreateDirectory(Path.Combine(newApp, "extensions", "copilot"));
        File.WriteAllText(Path.Combine(newApp, "extensions", "copilot", "package.json"), "{ \"name\": \"copilot-chat\", \"version\": \"0.78.0\" }");
        Directory.SetCreationTime(Path.Combine(root, "bbbb222222"), new DateTime(2026, 12, 11, 1, 28, 0));
        Directory.CreateDirectory(Path.Combine(home, ".vscode", "extensions"));
        var claudeInstalled = new DateTimeOffset(2026, 12, 9, 10, 0, 0, TimeSpan.FromHours(9)).ToUnixTimeMilliseconds();
        File.WriteAllText(Path.Combine(home, ".vscode", "extensions", "extensions.json"),
            "[{\"identifier\":{\"id\":\"anthropic.claude-code\"},\"version\":\"2.1.341\",\"metadata\":{\"installedTimestamp\":" + claudeInstalled + "}},"
            + "{\"identifier\":{\"id\":\"ms-python.python\"},\"version\":\"1.0.0\"}]");

        var environment = Env(home, workspace);
        var components = AiNotifyDiagnosticsService.DetectComponents(environment);
        Check(failures, "VS Code は新しい版のフォルダ、内蔵 Copilot、フックを起動する拡張機能の版と入れ替わった日時を読む（関係ない拡張機能は読まない）",
            components.Count == 3
            && components[0] is { Tool: "copilot", Version: "1.150.0" } vsCode && vsCode.UpdatedAt!.Value.Day == 11
            && components[1] is { Tool: "copilot", Version: "0.78.0" }
            && components[2] is { Tool: "claude", Version: "2.1.341" } claude && claude.UpdatedAt!.Value.ToUnixTimeMilliseconds() == claudeInstalled);

        var stalled = AiNotifyDiagnosticsService.Analyze(installer, Env(home, workspace, log:
        [
            "[2026-12-10T18:32:00.0000000+09:00] [INFO] AI event: copilot agentStop (end_turn) […aaaa1111] -> A:Done",
            "[2026-12-11T09:00:00.0000000+09:00] [INFO] AI event: claude Stop […12345678] -> A:Done"
        ]), HealthyProbes());
        Check(failures, "VS Code の更新のあとから Copilot の知らせが止まっていれば N63（更新のあとも届いている Claude は出さない）",
            Find(stalled, "N63") is { Level: SystemHealthLevel.Warning } finding63
            && finding63.Cause.Contains("GitHub Copilot: 最後の知らせ 12/10 18:32（agentStop）", StringComparison.Ordinal)
            && finding63.Cause.Contains("1.150.0", StringComparison.Ordinal)
            && !finding63.Cause.Contains("Claude Code:", StringComparison.Ordinal)
            && stalled.Checks.Any(check => check.Name.StartsWith("VS Code の版", StringComparison.Ordinal) && check.Result.StartsWith("1.150.0", StringComparison.Ordinal)));

        var afterUpdate = AiNotifyDiagnosticsService.Analyze(installer, Env(home, workspace, log:
        [
            "[2026-12-11T09:00:00.0000000+09:00] [INFO] AI event: copilot agentStop (end_turn) […aaaa1111] -> A:Done"
        ]), HealthyProbes());
        Check(failures, "更新のあとにも届いていれば N63 を出さない", !Codes(afterUpdate).Contains("N63"));

        var dormant = AiNotifyDiagnosticsService.Analyze(installer, Env(home, workspace, log:
        [
            "[2026-12-04T00:34:00.0000000+09:00] [INFO] AI event: copilot agentStop (end_turn) […aaaa1111] -> A:Done",
            "[2026-12-11T09:00:00.0000000+09:00] [INFO] AI event: claude Stop […12345678] -> A:Done"
        ]), HealthyProbes());
        Check(failures, "更新より 3 日以上前から使っていなかったツールは N63 にしない（拡張機能の頻繁な更新で誤って出さない）",
            !Codes(dormant).Contains("N63"));

        Directory.CreateDirectory(Path.Combine(home, "AppData", "Code", "User"));
        File.WriteAllText(Path.Combine(home, "AppData", "Code", "User", "settings.json"), "{\n  // コメント\n  \"chat.useHooks\": false,\n}");
        var setting = AiNotifyDiagnosticsService.Analyze(installer, Env(home, workspace), HealthyProbes());
        File.Delete(Path.Combine(home, "AppData", "Code", "User", "settings.json"));
        var policy = AiNotifyDiagnosticsService.Analyze(installer, Env(home, workspace, policies: new()
        {
            [@"HKLM|SOFTWARE\Policies\Microsoft\VSCode"] = new() { ["ChatHooks"] = "0" }
        }), HealthyProbes());
        Check(failures, "VS Code のユーザー設定 chat.useHooks: false と、ポリシー ChatHooks の無効化は N54（注意・修復しない）",
            Find(setting, "N54") is { Level: SystemHealthLevel.Warning, CanFix: false } fromSetting
            && fromSetting.Cause.Contains("chat.useHooks: false", StringComparison.Ordinal)
            && Find(policy, "N54") is { } fromPolicy && fromPolicy.Cause.Contains("ChatHooks", StringComparison.Ordinal));

        var watching = AiNotifyDiagnosticsService.Analyze(installer, Env(home, workspace, watchCopilot: true, log:
        [
            "[2026-12-10T09:00:00.0000000+09:00] [INFO] Copilot watch: copilot agentStop (complete) […aaaa1111] at=08:59:30 -> A:Done",
            "[2026-12-11T09:05:00.0000000+09:00] [INFO] Copilot watch: started.",
            "[2026-12-11T09:06:00.0000000+09:00] [INFO] Copilot watch: copilot userPromptSubmitted […aaaa1111] at=09:05:58 -> A:Working"
        ]), HealthyProbes());
        const string watchCheck = "VS Code の Copilot をフックなしで表示";
        Check(failures, "フックが止められているときの対処でフックなしの表示を案内し、オン・オフと検出した件数を確認項目に出す",
            Find(policy, "N54")!.Remedy.Contains("フックなしで表示する」をオンにすると", StringComparison.Ordinal)
            && policy.Checks.Single(check => check.Name == watchCheck).Result.StartsWith("オフ", StringComparison.Ordinal)
            && watching.Checks.Single(check => check.Name == watchCheck).Result.Contains("今日 1 件（最後は 12/11 09:06）", StringComparison.Ordinal)
            && watching.Checks.Single(check => check.Name.StartsWith("今日届いた", StringComparison.Ordinal)).Result.StartsWith("0 件", StringComparison.Ordinal));
    }

    // ---------------------------------------------------------------- 補助

    private static AiNotifyHookInstaller CreateInstalled(string home, params string[] toolFolders)
    {
        foreach (var folder in toolFolders)
        {
            Directory.CreateDirectory(Path.Combine(home, folder));
        }

        var installer = new AiNotifyHookInstaller(home);
        installer.Install();
        return installer;
    }

    private static AiNotifyDiagnosticsEnvironment Env(
        string home,
        string workspace,
        bool elevated = false,
        int otherHubs = 0,
        string? path = null,
        Dictionary<string, string>? variables = null,
        Dictionary<string, Dictionary<string, string>>? policies = null,
        IReadOnlyList<string>? log = null,
        bool openSlots = true,
        bool watchCopilot = false)
    {
        var system = Path.Combine(home, "Windows", "System32");
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["PATH"] = path ?? $@"C:\Tools;{Path.Combine(system, "WindowsPowerShell", "v1.0")}\"
        };
        foreach (var (name, value) in variables ?? [])
        {
            values[name] = value;
        }

        return new AiNotifyDiagnosticsEnvironment
        {
            HomeDirectory = home,
            GetEnvironmentVariable = name => values.TryGetValue(name, out var value) ? value : null,
            ProgramFilesDirectory = Path.Combine(home, "ProgramFiles"),
            ProgramDataDirectory = Path.Combine(home, "ProgramData"),
            LocalAppDataDirectory = Path.Combine(home, "LocalAppData"),
            AppDataDirectory = Path.Combine(home, "AppData"),
            Now = Today,
            SystemDirectory = system,
            ReadPolicyValues = (hive, subKey) => policies is not null && policies.TryGetValue($"{hive}|{subKey}", out var found)
                ? found
                : new Dictionary<string, string>(),
            IsElevated = elevated,
            OtherHubProcessCount = otherHubs,
            LogLines = log ?? ["[2026-12-11T09:00:00.0000000+09:00] [INFO] AI event: claude Stop […12345678] -> A:Done"],
            SlotCount = 4,
            OpenSlots = openSlots ? [("A", workspace)] : [],
            WatchCopilotWithoutHooks = watchCopilot
        };
    }

    private static readonly DateTimeOffset Today = new(2026, 12, 11, 12, 0, 0, TimeSpan.FromHours(9));

    private static AiNotifyProbeResults HealthyProbes() => new(
        true,
        Probe(delivered: true),
        new AiNotifyProcessRun(true, false, 0, TimeSpan.FromSeconds(1), HealthyCheckOutput, string.Empty, string.Empty),
        null,
        @"C:\Program Files\Git\bin\bash.exe",
        Probe(delivered: true));

    private static AiNotifyProbe Probe(bool delivered, double seconds = 1.2, string error = "") =>
        new(new AiNotifyProcessRun(true, false, 0, TimeSpan.FromSeconds(seconds), "{}", error, string.Empty), delivered);

    private static HashSet<string> Codes(AiNotifyDiagnosis diagnosis) =>
        diagnosis.Findings.Select(finding => finding.Code).ToHashSet(StringComparer.Ordinal);

    private static AiNotifyFinding? Find(AiNotifyDiagnosis diagnosis, string code) =>
        diagnosis.Findings.FirstOrDefault(finding => finding.Code == code);

    private static List<string> Snapshot(string home) =>
        Directory.GetFiles(home, "*", SearchOption.AllDirectories)
            .OrderBy(file => file, StringComparer.Ordinal)
            .Select(file => $"{file}|{Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(file)))}")
            .ToList();

    private static void Check(List<string> failures, string name, bool condition)
    {
        if (!condition) failures.Add($"AI 通知の解析: {name}");
    }
}
