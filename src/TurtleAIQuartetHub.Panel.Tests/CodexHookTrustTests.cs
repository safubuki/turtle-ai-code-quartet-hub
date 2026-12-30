using System.IO;
using System.Text.Json.Nodes;
using TurtleAIQuartetHub.Panel.Models;
using TurtleAIQuartetHub.Panel.Services;

// Codex のフックの承認。未承認のフックは Codex が黙って読み飛ばすため、登録とは別に確かめて画面から承認できるようにした。
// 利用者の ~/.codex には触れず、すべて一時フォルダのホームで確かめる。
internal static class CodexHookTrustTests
{
    public static int Executed { get; private set; }

    public static string RealCodexNote { get; private set; } = string.Empty;

    public static async Task RunAsync(List<string> failures)
    {
        Executed = 0;
        var root = Path.Combine(Path.GetTempPath(), "turtle-codex-trust-" + Guid.NewGuid().ToString("N"));
        try
        {
            CheckReport(failures, Path.Combine(root, "report"));
            CheckApprovalScope(failures, Path.Combine(root, "scope"));
            CheckExecutableSearch(failures, Path.Combine(root, "search"));
            CheckDiagnosis(failures, Path.Combine(root, "diagnosis"));
            await CheckUnavailableCodexAsync(failures, Path.Combine(root, "unavailable"));
            await CheckRealCodexAsync(failures, Path.Combine(root, "real"));
        }
        finally
        {
            try
            {
                if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    private static void CheckReport(List<string> failures, string home)
    {
        var installer = CreateInstalled(home);
        var untrusted = CodexHookTrustService.BuildReport(HooksList(installer, "untrusted"), installer);
        Check(failures, "未承認なら承認待ちとし、ハブの 5 件だけを取り出す（ほかのツールのフックは含めない）",
            untrusted.State == CodexHookTrustState.NeedsApproval && untrusted.PendingHooks.Count == 5
            && untrusted.HubHooks.Select(hook => hook.EventName).ToHashSet().SetEquals(AiNotifyHookInstaller.GetExpectedEvents("codex"))
            && untrusted.HubHooks.All(hook => AiNotifyHookInstaller.IsHubCommand(hook.Command)));
        Check(failures, "承認済み・管理者の承認は Approved、承認後に内容が変わった modified は承認待ち",
            CodexHookTrustService.BuildReport(HooksList(installer, "trusted"), installer).State == CodexHookTrustState.Approved
            && CodexHookTrustService.BuildReport(HooksList(installer, "managed"), installer).State == CodexHookTrustState.Approved
            && CodexHookTrustService.BuildReport(HooksList(installer, "modified"), installer).State == CodexHookTrustState.NeedsApproval);
        Check(failures, "承認済みでも Codex の画面でオフなら Disabled",
            CodexHookTrustService.BuildReport(HooksList(installer, "trusted", enabled: false), installer).State == CodexHookTrustState.Disabled);
        Check(failures, "同じコマンドでも ~/.codex/hooks.json 以外（リポジトリの設定など）から来たフックは対象にしない",
            CodexHookTrustService.BuildReport(HooksList(installer, "untrusted", sourcePath: @"C:\repo\.codex\hooks.json"), installer).State == CodexHookTrustState.Unknown);
        Check(failures, "ハブのスクリプト名を含んでいても、ハブが書くコマンドと違えば対象にしない",
            CodexHookTrustService.BuildReport(HooksList(installer, "untrusted", commandSuffix: " ; calc.exe"), installer).State == CodexHookTrustState.Unknown);
        Check(failures, "応答が空・想定外の形でも例外にせず Unknown",
            CodexHookTrustService.BuildReport(null, installer).State == CodexHookTrustState.Unknown
            && CodexHookTrustService.BuildReport(JsonNode.Parse("{\"data\":[{\"hooks\":null},{}]}"), installer).State == CodexHookTrustState.Unknown);
    }

    private static void CheckApprovalScope(List<string> failures, string home)
    {
        var installer = CreateInstalled(home);
        var current = CodexHookTrustService.BuildReport(HooksList(installer, "untrusted"), installer);
        var reviewed = current.PendingHooks;
        Check(failures, "見せた内容と同じフックだけを承認の対象にする",
            CodexHookTrustService.SelectApprovable(reviewed, current).SequenceEqual(reviewed)
            && CodexHookTrustService.SelectApprovable([], current).Count == 0
            && CodexHookTrustService.SelectApprovable(reviewed.Take(2).ToList(), current).Count == 2);

        var changed = current with { HubHooks = current.HubHooks.Select(hook => hook with { CurrentHash = "sha256:changed" }).ToList() };
        Check(failures, "見せたあとに中身が変わった（ハッシュが違う）フックは承認しない",
            CodexHookTrustService.SelectApprovable(reviewed, changed).Count == 0);

        var parameters = CodexHookTrustService.BuildApprovalParameters(
            [new CodexHookEntry(@"C:\Users\亀's\.codex\hooks.json:stop:0:0", "Stop", "x", "sha256:abc", false, true)]);
        var edit = parameters["edits"]![0]!;
        Check(failures, "承認は hooks.state のそのキーの trusted_hash だけを書き、パスの \\・日本語・' を正しく囲む",
            parameters["edits"]!.AsArray().Count == 1
            && (string)edit["keyPath"]! == """hooks.state."C:\\Users\\亀's\\.codex\\hooks.json:stop:0:0".trusted_hash"""
            && (string)edit["value"]! == "sha256:abc" && (string)edit["mergeStrategy"]! == "upsert");
    }

    private static void CheckExecutableSearch(List<string> failures, string root)
    {
        var home = Path.Combine(root, "home");
        var appData = Path.Combine(root, "appdata");
        var apps = Path.Combine(root, "WindowsApps");
        var bin = Path.Combine(root, "bin");
        CreateFile(Path.Combine(apps, "codex.exe"));
        CreateFile(Path.Combine(bin, "codex.exe"));
        Check(failures, "Codex が無ければ null、PATH では WindowsApps を飛ばす",
            CodexHookTrustService.FindCodexExecutable(home, appData, null) is null
            && CodexHookTrustService.FindCodexExecutable(home, appData, apps) is null
            && CodexHookTrustService.FindCodexExecutable(home, appData, $"{apps};{bin}") == Path.Combine(bin, "codex.exe"));

        var npm = Path.Combine(appData, "npm", "node_modules", "@openai", "codex", "node_modules", "@openai",
            "codex-win32-x64", "vendor", "x86_64-pc-windows-msvc", "bin", "codex.exe");
        CreateFile(npm);
        var npmFound = CodexHookTrustService.FindCodexExecutable(home, appData, bin);
        var older = Path.Combine(home, ".vscode", "extensions", "openai.chatgpt-1.0.0-win32-x64");
        var newer = Path.Combine(home, ".vscode", "extensions", "openai.chatgpt-2.0.0-win32-x64");
        CreateFile(Path.Combine(older, "bin", "windows-x86_64", "codex.exe"));
        CreateFile(Path.Combine(newer, "bin", "windows-x86_64", "codex.exe"));
        Directory.SetCreationTimeUtc(older, DateTime.UtcNow.AddDays(-3));
        Check(failures, "VS Code の拡張機能の新しい版 → npm 版 → PATH の順に選ぶ",
            npmFound == npm
            && CodexHookTrustService.FindCodexExecutable(home, appData, bin) == Path.Combine(newer, "bin", "windows-x86_64", "codex.exe"));
    }

    private static void CheckDiagnosis(List<string> failures, string home)
    {
        var installer = CreateInstalled(home);
        var pending = CodexHookTrustService.BuildReport(HooksList(installer, "untrusted"), installer);
        var diagnosis = Diagnose(installer, pending);
        Check(failures, "未承認は N43（要対処・画面から直せる）",
            diagnosis.Findings.SingleOrDefault(finding => finding.Code == "N43") is
            { Level: SystemHealthLevel.Critical, Fix: AiNotifyFixKind.ApproveCodexHooks });
        Check(failures, "オフは N44、承認済み・確かめられないときはどちらも出さない",
            Codes(Diagnose(installer, CodexHookTrustService.BuildReport(HooksList(installer, "trusted", enabled: false), installer))).Contains("N44")
            && !Codes(Diagnose(installer, CodexHookTrustService.BuildReport(HooksList(installer, "trusted"), installer))).Overlaps(["N43", "N44"])
            && !Codes(Diagnose(installer, CodexHookTrustReport.Unknown("応答なし"))).Overlaps(["N43", "N44"])
            && !Codes(Diagnose(installer, null)).Overlaps(["N43", "N44"]));

        var before = Snapshot(home);
        var onlyApproval = diagnosis with { Findings = diagnosis.Findings.Where(finding => finding.Code == "N43").ToList() };
        var outcome = AiNotifyDiagnosticsService.ApplyFixes(installer, onlyApproval);
        Check(failures, "修復の処理だけでは承認を書かない（利用者が画面で認めるまで、ファイルを変えない）",
            before.SequenceEqual(Snapshot(home)) && outcome.Messages.Count == 0);

        string CodexStatus(CodexHookTrustReport? trust) =>
            installer.GetSettingsLocations(codexHookTrust: trust).Single(item => item.Tool == "codex").StatusText;
        Check(failures, "設定の一覧で、承認待ちを「設定済み」とだけ見せない",
            CodexStatus(pending) == "設定済み・承認待ち" && CodexStatus(null) == "設定済み"
            && installer.GetSettingsLocations(codexHookTrust: pending).Where(item => item.Tool != "codex").All(item => !item.StatusText.Contains("承認")));
    }

    private static async Task CheckUnavailableCodexAsync(List<string> failures, string home)
    {
        var installer = CreateInstalled(home);
        var missing = await new CodexHookTrustService(installer, () => null).CheckAsync(CancellationToken.None);
        var notCodex = await new CodexHookTrustService(installer, () => Path.Combine(Environment.SystemDirectory, "where.exe")).CheckAsync(CancellationToken.None);
        var broken = await new CodexHookTrustService(installer, () => Path.Combine(home, "none.exe")).CheckAsync(CancellationToken.None);
        Check(failures, "Codex が無い・起動できない・応答せずに終わるときは、例外にせず Unknown と理由を返す",
            new[] { missing, notCodex, broken }.All(report => report.State == CodexHookTrustState.Unknown && report.Detail.Length > 0));
    }

    // 承認の手順は Codex の版で変わりうるため、この PC に Codex があれば本物で確かめる（一時フォルダの CODEX_HOME だけを使う）。
    private static async Task CheckRealCodexAsync(List<string> failures, string home)
    {
        var executable = CodexHookTrustService.FindCodexExecutable(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            Environment.GetEnvironmentVariable("PATH"));
        if (executable is null)
        {
            RealCodexNote = "Codex が無いため、本物の Codex での確認は省略しました。";
            return;
        }

        var installer = CreateInstalled(home);
        var configPath = Path.Combine(home, ".codex", "config.toml");
        File.WriteAllText(configPath, "# 利用者のコメント\nmodel_reasoning_effort = \"high\"\n");
        var service = new CodexHookTrustService(installer, () => executable);
        var before = await service.CheckAsync(CancellationToken.None);
        Check(failures, $"本物の Codex: 登録しただけのフックは承認待ち（{before.Detail}）",
            before.State == CodexHookTrustState.NeedsApproval && before.PendingHooks.Count == 5
            && !File.ReadAllText(configPath).Contains("trusted_hash", StringComparison.Ordinal));

        var approved = await service.ApproveAsync(before.PendingHooks, CancellationToken.None);
        var config = File.ReadAllText(configPath);
        Check(failures, $"本物の Codex: 承認するとハブの 5 件だけが承認済みになり、ほかの設定と、ほかのフックの承認は変えない（{approved.Detail}）",
            approved.State == CodexHookTrustState.Approved
            && config.Split("trusted_hash").Length - 1 == 5
            && config.Contains("# 利用者のコメント", StringComparison.Ordinal) && config.Contains("model_reasoning_effort = \"high\"", StringComparison.Ordinal));

        File.WriteAllText(installer.CodexHooksPath, File.ReadAllText(installer.CodexHooksPath).Replace("\"timeout\": 10", "\"timeout\": 9"));
        var changed = await service.CheckAsync(CancellationToken.None);
        Check(failures, $"本物の Codex: 承認後に登録の内容が変わると、また承認待ちになる（{changed.Detail}）",
            changed.State == CodexHookTrustState.NeedsApproval);
        RealCodexNote = "本物の Codex（一時フォルダの設定）でも確認しました。";
    }

    private static AiNotifyHookInstaller CreateInstalled(string home)
    {
        // 利用者がほかのツールのフックを先に登録している状態から始める。
        var hooksPath = Path.Combine(home, ".codex", "hooks.json");
        CreateFile(hooksPath, """{"hooks":{"UserPromptSubmit":[{"hooks":[{"type":"command","command":"powershell.exe -File other.ps1","timeout":10}]}]}}""");
        var installer = new AiNotifyHookInstaller(home);
        installer.Install();
        return installer;
    }

    private static JsonNode HooksList(
        AiNotifyHookInstaller installer, string trustStatus, bool enabled = true, string? sourcePath = null, string commandSuffix = "")
    {
        var hooks = new JsonArray(Hook("UserPromptSubmit:0:0", "powershell.exe -File other.ps1", "untrusted"));
        foreach (var hookEvent in AiNotifyHookInstaller.GetExpectedEvents("codex"))
        {
            hooks.Add(Hook($"{hookEvent}:1:0", installer.BuildCommand("codex", hookEvent) + commandSuffix, trustStatus));
        }

        return new JsonObject { ["data"] = new JsonArray(new JsonObject { ["cwd"] = @"C:\work", ["hooks"] = hooks }) };

        JsonNode Hook(string suffix, string command, string trust)
        {
            // Codex はドライブ文字の大文字・小文字などが違うパスを返すことがある。
            var source = sourcePath ?? installer.CodexHooksPath.ToUpperInvariant();
            return new JsonObject
            {
                ["key"] = $"{source}:{suffix}",
                ["handlerType"] = "command",
                ["command"] = command,
                ["sourcePath"] = source,
                ["enabled"] = enabled,
                ["currentHash"] = $"sha256:{suffix}",
                ["trustStatus"] = trust
            };
        }
    }

    private static AiNotifyDiagnosis Diagnose(AiNotifyHookInstaller installer, CodexHookTrustReport? trust) =>
        AiNotifyDiagnosticsService.Analyze(
            installer,
            new AiNotifyDiagnosticsEnvironment { HomeDirectory = installer.HomeDirectory },
            new AiNotifyProbeResults(true, null, null, null, null, null, trust));

    private static HashSet<string> Codes(AiNotifyDiagnosis diagnosis) =>
        diagnosis.Findings.Select(finding => finding.Code).ToHashSet(StringComparer.Ordinal);

    private static List<string> Snapshot(string folder) =>
        Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
            .Select(path => $"{path}|{File.ReadAllText(path)}").ToList();

    private static void CreateFile(string path, string content = "")
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    private static void Check(List<string> failures, string name, bool condition)
    {
        Executed++;
        if (!condition) failures.Add($"Codex フック承認: {name}");
    }
}
