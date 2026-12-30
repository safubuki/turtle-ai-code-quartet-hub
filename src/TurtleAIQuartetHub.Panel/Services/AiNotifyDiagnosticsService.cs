using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Win32;
using TurtleAIQuartetHub.Panel.Models;

namespace TurtleAIQuartetHub.Panel.Services;

/// <summary>
/// 解析で使う環境の情報。実機では <see cref="CreateDefault"/> で集め、テストでは差し替える。
/// 環境変数・レジストリ・ログ・スロットは読み取るだけで、どれも変更しない。
/// </summary>
public sealed class AiNotifyDiagnosticsEnvironment
{
    private static readonly IReadOnlyDictionary<string, string> NoValues = new Dictionary<string, string>();

    public required string HomeDirectory { get; init; }

    // プロセス → ユーザー → マシンの順で、最初に値がある環境変数を返す。
    public Func<string, string?> GetEnvironmentVariable { get; init; } = _ => null;

    public string ProgramFilesDirectory { get; init; } = string.Empty;

    public string ProgramDataDirectory { get; init; } = string.Empty;

    public string SystemDirectory { get; init; } = string.Empty;

    // VS Code のユーザー単位のインストール先（%LOCALAPPDATA%\Programs）と、ユーザー設定（%APPDATA%\Code\User）を探す起点。
    public string LocalAppDataDirectory { get; init; } = string.Empty;

    public string AppDataDirectory { get; init; } = string.Empty;

    // ログの「今日」を決める時刻。テストでは固定する。
    public DateTimeOffset Now { get; init; } = DateTimeOffset.Now;

    // ("HKLM" または "HKCU", サブキー) → 値の名前と文字列（DWORD は数字の文字列）。キーが無ければ空。
    public Func<string, string, IReadOnlyDictionary<string, string>> ReadPolicyValues { get; init; } = (_, _) => NoValues;

    // UAC で昇格した（管理者として実行した）プロセスか。UAC を使わない管理者アカウントは false。
    public bool IsElevated { get; init; }

    public int OtherHubProcessCount { get; init; }

    // ハブのログの末尾（数日分）。今日の件数と、ツールごとに最後に知らせが届いた日時を数える。
    public IReadOnlyList<string> LogLines { get; init; } = [];

    public int SlotCount { get; init; }

    // ウィンドウを開いているスロットの名前とワークスペース（知らせを照合する相手）。
    public IReadOnlyList<(string Name, string Path)> OpenSlots { get; init; } = [];

    // 歯車設定「VS Code の GitHub Copilot をフックなしで表示する」（既定はオフ）。
    public bool WatchCopilotWithoutHooks { get; init; }

    public static AiNotifyDiagnosticsEnvironment CreateDefault(
        string homeDirectory,
        int slotCount,
        IReadOnlyList<(string Name, string Path)> openSlots,
        bool watchCopilotWithoutHooks)
    {
        return new AiNotifyDiagnosticsEnvironment
        {
            HomeDirectory = homeDirectory,
            GetEnvironmentVariable = ReadEnvironmentVariable,
            ProgramFilesDirectory = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            ProgramDataDirectory = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            SystemDirectory = Environment.SystemDirectory,
            LocalAppDataDirectory = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            AppDataDirectory = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            Now = DateTimeOffset.Now,
            ReadPolicyValues = ReadRegistryValues,
            IsElevated = IsElevatedWithSplitToken(),
            OtherHubProcessCount = CountOtherHubProcesses(),
            LogLines = DiagnosticLog.ReadRecentLines(),
            SlotCount = slotCount,
            OpenSlots = openSlots,
            WatchCopilotWithoutHooks = watchCopilotWithoutHooks
        };
    }

    private static string? ReadEnvironmentVariable(string name)
    {
        foreach (var target in new[] { EnvironmentVariableTarget.Process, EnvironmentVariableTarget.User, EnvironmentVariableTarget.Machine })
        {
            try
            {
                var value = Environment.GetEnvironmentVariable(name, target);
                if (!string.IsNullOrWhiteSpace(value)) return value;
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or ArgumentException)
            {
            }
        }

        return null;
    }

    private static IReadOnlyDictionary<string, string> ReadRegistryValues(string hive, string subKey)
    {
        try
        {
            var root = string.Equals(hive, "HKLM", StringComparison.OrdinalIgnoreCase) ? Registry.LocalMachine : Registry.CurrentUser;
            using var key = root.OpenSubKey(subKey);
            if (key is null) return NoValues;

            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var name in key.GetValueNames())
            {
                values[name] = key.GetValue(name) switch
                {
                    string[] lines => string.Join("\n", lines),
                    null => string.Empty,
                    var value => Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty
                };
            }

            return values;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return NoValues;
        }
    }

    // 昇格したプロセスが作った受け口には、通常権限の AI ツールから書き込めない（整合性レベルが違う）。
    // UAC を切った管理者は分割トークンを持たず、AI ツールも同じ権限で動くので問題にしない。
    private static bool IsElevatedWithSplitToken()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            return GetTokenInformation(identity.Token, TokenElevationTypeClass, out var type, sizeof(int), out _)
                && type == TokenElevationTypeFull;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static int CountOtherHubProcesses()
    {
        try
        {
            using var current = Process.GetCurrentProcess();
            var processes = Process.GetProcessesByName(current.ProcessName);
            var count = processes.Count(process => process.Id != current.Id && process.SessionId == current.SessionId);
            foreach (var process in processes) process.Dispose();
            return count;
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
        {
            return 0;
        }
    }

    private const int TokenElevationTypeClass = 18;
    private const int TokenElevationTypeFull = 2;

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(IntPtr tokenHandle, int tokenInformationClass, out int tokenInformation, int tokenInformationLength, out int returnLength);
}

/// <summary>
/// 解析の試験送信を待ち受ける。試験の知らせ（ツール名 quartet-diagnostic）はスロットへ渡さず、ここで受け取る。
/// </summary>
public sealed class AiNotifyProbeRegistry
{
    private readonly ConcurrentDictionary<string, TaskCompletionSource<bool>> _waiters = new(StringComparer.Ordinal);

    public Task<bool> Register(string token)
    {
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _waiters[token] = completion;
        return completion.Task;
    }

    public void Forget(string token) => _waiters.TryRemove(token, out _);

    public static bool IsProbe(IReadOnlyList<string>? args) =>
        args is { Count: >= 3 }
        && string.Equals(args[0], AiHookEventParser.CommandName, StringComparison.OrdinalIgnoreCase)
        && string.Equals(args[1].Trim(), AiNotifyDiagnosticsService.ProbeToolName, StringComparison.OrdinalIgnoreCase);

    // 試験の知らせなら true（待っている解析へ届いたことを伝える）。遅れて届いた試験も、スロットへは渡さない。
    public bool TryAccept(IReadOnlyList<string>? args)
    {
        if (!IsProbe(args)) return false;

        var token = args!.Count > 4 ? args[4].Trim() : string.Empty;
        if (_waiters.TryRemove(token, out var completion))
        {
            completion.TrySetResult(true);
        }

        return true;
    }
}

public sealed record AiNotifyFixOutcome(IReadOnlyList<string> Messages, IReadOnlyList<AiNotifyHookToolResult>? InstallResults);

/// <summary>
/// AI の作業通知が届かない原因を調べる。①ハブの受け口 ②通知スクリプトと PowerShell ③各ツールの登録
/// ④AI ツール側の設定と管理ポリシー ⑤今日届いた知らせ（ログ）の順に確かめ、診断コード（N1、N13 など）で示す。
/// 実際に動かす確認は、ハブ自身から受け口へ送る自己テストと、フックと同じコマンドでの試験送信だけ。
/// 設定ファイルは変えない（変えるのは利用者が「直せる問題を修復」を押したときの <see cref="ApplyFixes"/> だけ）。
/// コードの意味は docs/guides/ai-notify-diagnostics.md と対応する。
/// </summary>
public static class AiNotifyDiagnosticsService
{
    public const string ProbeToolName = "quartet-diagnostic";
    public const string ProbeEventName = "Probe";

    // AI ツールに登録しているフックの打ち切り時間（timeout / timeoutSec）。
    public const int HookTimeoutSeconds = 10;

    private static readonly TimeSpan ProcessTimeout = TimeSpan.FromSeconds(20);

    // N63: 更新の直前までそのツールを使っていたとみなす幅。
    private static readonly TimeSpan StalledAfterUpdateWindow = TimeSpan.FromDays(3);
    private static readonly TimeSpan DeliveryGrace = TimeSpan.FromSeconds(3);
    private const int PipeConnectTimeoutMilliseconds = 1500;

    private const string CheckScriptText = """
        # Turtle AI Quartet Hub - temporary check for the notification analysis (deleted right after it runs).
        $ErrorActionPreference = 'Continue'
        Write-Output ('LANG=' + $ExecutionContext.SessionState.LanguageMode)
        Write-Output ('PSVERSION=' + $PSVersionTable.PSVersion)
        foreach ($item in (Get-ExecutionPolicy -List)) { Write-Output ('POLICY=' + $item.Scope + ':' + $item.ExecutionPolicy) }
        Write-Output ('EFFECTIVE=' + (Get-ExecutionPolicy))
        try {
            $client = New-Object System.IO.Pipes.NamedPipeClientStream('.', 'TurtleAIQuartetHub.Diagnostics.Unused', [System.IO.Pipes.PipeDirection]::Out) -ErrorAction Stop
            $client.Dispose()
            Write-Output 'PIPECLASS=ok'
        } catch { Write-Output 'PIPECLASS=blocked' }
        exit 0

        """;

    // スクリプトファイルを使わない確認。スクリプトが止められていても、実行ポリシーと言語モードは読める。
    private const string CheckCommandText =
        "$ErrorActionPreference='Continue'; 'LANG=' + $ExecutionContext.SessionState.LanguageMode; "
        + "foreach ($item in (Get-ExecutionPolicy -List)) { 'POLICY=' + $item.Scope + ':' + $item.ExecutionPolicy }; "
        + "'EFFECTIVE=' + (Get-ExecutionPolicy)";

    static AiNotifyDiagnosticsService()
    {
        // Windows PowerShell のエラー出力は OEM コードページ（日本語環境は 932）で届く。
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    // ---------------------------------------------------------------- 動かして確かめる部分

    public static async Task<AiNotifyProbeResults> RunProbesAsync(
        AiNotifyHookInstaller installer,
        AiNotifyProbeRegistry registry,
        AiNotifyDiagnosticsEnvironment environment,
        CancellationToken cancellationToken)
    {
        var pipeDelivered = await RunPipeSelfTestAsync(registry, environment.HomeDirectory, cancellationToken);

        AiNotifyProbe? powerShellProbe = null;
        AiNotifyProcessRun? powerShellCheck = null;
        AiNotifyProcessRun? powerShellCommandCheck = null;
        string? gitBashPath = null;
        AiNotifyProbe? gitBashProbe = null;

        var probeCommand = installer.BuildCommand(ProbeToolName, ProbeEventName);
        if (File.Exists(installer.ScriptPath))
        {
            var probeTask = RunDeliveryProbeAsync(registry, environment.HomeDirectory, () => CreateDirectPowerShellStartInfo(probeCommand), cancellationToken);
            var checkTask = RunCheckScriptAsync(installer, cancellationToken);
            await Task.WhenAll(probeTask, checkTask);
            powerShellProbe = probeTask.Result;
            powerShellCheck = checkTask.Result;
        }

        if (powerShellCheck is null || !powerShellCheck.StandardOutput.Contains("LANG=", StringComparison.Ordinal))
        {
            powerShellCommandCheck = await RunProcessAsync(CreatePowerShellCommandStartInfo(), null, ProcessTimeout, cancellationToken);
        }

        // Claude Code は Windows でもフックを Git Bash で実行する。PATH の違いで Git Bash からだけ届かないことがある。
        if (powerShellProbe is not null && IsClaudeRelevant(installer, environment))
        {
            gitBashPath = FindGitBash(environment);
            if (gitBashPath is not null)
            {
                var bash = gitBashPath;
                gitBashProbe = await RunDeliveryProbeAsync(registry, environment.HomeDirectory, () =>
                {
                    var startInfo = new ProcessStartInfo(bash);
                    startInfo.ArgumentList.Add("-c");
                    startInfo.ArgumentList.Add(probeCommand);
                    return startInfo;
                }, cancellationToken);
            }
        }

        // PowerShell の起動時間（N16）に影響しないよう、試験送信が終わってから Codex を起動して聞く。
        var codexHookTrust = installer.GetStatus().Any(status => status.Tool == "codex" && status.Status == AiNotifyHookStatus.Installed)
            ? await new CodexHookTrustService(installer).CheckAsync(cancellationToken)
            : null;

        return new AiNotifyProbeResults(
            pipeDelivered, powerShellProbe, powerShellCheck, powerShellCommandCheck, gitBashPath, gitBashProbe, codexHookTrust);
    }

    private static async Task<bool> RunPipeSelfTestAsync(AiNotifyProbeRegistry registry, string homeDirectory, CancellationToken cancellationToken)
    {
        var token = NewToken();
        var waiter = registry.Register(token);
        try
        {
            try
            {
                using var client = new NamedPipeClientStream(".", SingleInstanceCoordinator.DefaultPipeName, PipeDirection.Out, PipeOptions.Asynchronous);
                await client.ConnectAsync(PipeConnectTimeoutMilliseconds, cancellationToken);
                var payload = JsonSerializer.Serialize(new[] { AiHookEventParser.CommandName, ProbeToolName, ProbeEventName, homeDirectory, token, "pipe" });
                var bytes = new UTF8Encoding(false).GetBytes(payload);
                await client.WriteAsync(bytes, cancellationToken);
                await client.FlushAsync(cancellationToken);
            }
            catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException)
            {
                return false;
            }

            return await WaitDeliveredAsync(waiter, DeliveryGrace, cancellationToken);
        }
        finally
        {
            registry.Forget(token);
        }
    }

    private static async Task<AiNotifyProbe> RunDeliveryProbeAsync(
        AiNotifyProbeRegistry registry,
        string homeDirectory,
        Func<ProcessStartInfo> createStartInfo,
        CancellationToken cancellationToken)
    {
        var token = NewToken();
        var waiter = registry.Register(token);
        try
        {
            // フックの標準入力と同じ形。cwd はどのスロットにも渡さない（試験の知らせはハブが手前で受け取る）。
            var input = JsonSerializer.Serialize(new Dictionary<string, string>
            {
                ["session_id"] = token,
                ["cwd"] = homeDirectory,
                ["hook_event_name"] = ProbeEventName
            });
            var run = await RunProcessAsync(createStartInfo(), input, ProcessTimeout, cancellationToken);
            var delivered = waiter.IsCompletedSuccessfully
                || (run.Started && await WaitDeliveredAsync(waiter, DeliveryGrace, cancellationToken));
            return new AiNotifyProbe(run, delivered);
        }
        finally
        {
            registry.Forget(token);
        }
    }

    internal static async Task<AiNotifyProcessRun> RunCheckScriptAsync(AiNotifyHookInstaller installer, CancellationToken cancellationToken)
    {
        // 通知スクリプトと同じフォルダ・同じ起動方法で動かし、そのフォルダのスクリプトが実行できるかを確かめる。
        var folder = Path.GetDirectoryName(installer.ScriptPath)!;
        var path = Path.Combine(folder, $"diagnose-check-{Guid.NewGuid():N}.ps1");
        try
        {
            File.WriteAllText(path, CheckScriptText, new UTF8Encoding(false));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return AiNotifyProcessRun.NotStarted($"確認用のスクリプトを書けませんでした: {ex.Message}");
        }

        try
        {
            var startInfo = new ProcessStartInfo("powershell.exe");
            foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", path })
            {
                startInfo.ArgumentList.Add(argument);
            }

            return await RunProcessAsync(startInfo, null, ProcessTimeout, cancellationToken);
        }
        finally
        {
            try
            {
                File.Delete(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                DiagnosticLog.Write(LogLevel.Warn, $"AI notify analysis: could not delete the temporary check script ({ex.GetType().Name}).");
            }
        }
    }

    private static ProcessStartInfo CreateDirectPowerShellStartInfo(string hookCommand)
    {
        // フックのコマンドは「powershell.exe 引数…」。引数の部分はフックに書いたものをそのまま渡す。
        const string prefix = "powershell.exe ";
        var arguments = hookCommand.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? hookCommand[prefix.Length..] : hookCommand;
        return new ProcessStartInfo("powershell.exe", arguments);
    }

    internal static ProcessStartInfo CreatePowerShellCommandStartInfo()
    {
        var startInfo = new ProcessStartInfo("powershell.exe");
        foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-Command", CheckCommandText })
        {
            startInfo.ArgumentList.Add(argument);
        }

        return startInfo;
    }

    internal static async Task<AiNotifyProcessRun> RunProcessAsync(
        ProcessStartInfo startInfo,
        string? standardInput,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var oemEncoding = GetOemEncoding();
        startInfo.UseShellExecute = false;
        startInfo.CreateNoWindow = true;
        startInfo.RedirectStandardInput = true;
        startInfo.RedirectStandardOutput = true;
        startInfo.RedirectStandardError = true;
        startInfo.StandardInputEncoding = new UTF8Encoding(false);
        startInfo.StandardOutputEncoding = oemEncoding;
        startInfo.StandardErrorEncoding = oemEncoding;

        var stopwatch = Stopwatch.StartNew();
        Process? process;
        try
        {
            process = Process.Start(startInfo);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or FileNotFoundException)
        {
            return AiNotifyProcessRun.NotStarted(ex.Message);
        }

        if (process is null)
        {
            return AiNotifyProcessRun.NotStarted("プロセスを開始できませんでした。");
        }

        using (process)
        {
            var outputTask = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
            var errorTask = process.StandardError.ReadToEndAsync(CancellationToken.None);
            try
            {
                if (standardInput is not null)
                {
                    await process.StandardInput.WriteAsync(standardInput);
                }

                process.StandardInput.Close();
            }
            catch (IOException)
            {
                // すぐ終了したプロセスへの書き込みは失敗してよい。終了コードと出力で判断する。
            }

            var timedOut = false;
            using var timeoutCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCancellation.CancelAfter(timeout);
            try
            {
                await process.WaitForExitAsync(timeoutCancellation.Token);
            }
            catch (OperationCanceledException)
            {
                timedOut = true;
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
                {
                }

                cancellationToken.ThrowIfCancellationRequested();
            }

            var elapsed = stopwatch.Elapsed;
            var output = await ReadWithLimitAsync(outputTask);
            var error = await ReadWithLimitAsync(errorTask);
            return new AiNotifyProcessRun(true, timedOut, timedOut ? -1 : process.ExitCode, elapsed, output, error, string.Empty);
        }
    }

    private static async Task<string> ReadWithLimitAsync(Task<string> readTask)
    {
        var completed = await Task.WhenAny(readTask, Task.Delay(TimeSpan.FromSeconds(2)));
        return completed == readTask && readTask.IsCompletedSuccessfully ? readTask.Result : string.Empty;
    }

    private static Encoding GetOemEncoding()
    {
        try
        {
            return Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            return Encoding.UTF8;
        }
    }

    private static async Task<bool> WaitDeliveredAsync(Task<bool> waiter, TimeSpan timeout, CancellationToken cancellationToken)
    {
        if (waiter.IsCompletedSuccessfully) return waiter.Result;
        var completed = await Task.WhenAny(waiter, Task.Delay(timeout, cancellationToken));
        cancellationToken.ThrowIfCancellationRequested();
        return completed == waiter && waiter.IsCompletedSuccessfully && waiter.Result;
    }

    private static string NewToken() => "diag-" + Guid.NewGuid().ToString("N");

    internal static string? FindGitBash(AiNotifyDiagnosticsEnvironment environment)
    {
        var candidates = new List<string>();
        var configured = environment.GetEnvironmentVariable("CLAUDE_CODE_GIT_BASH_PATH");
        if (!string.IsNullOrWhiteSpace(configured)) candidates.Add(configured.Trim().Trim('"'));
        if (environment.ProgramFilesDirectory.Length > 0) candidates.Add(Path.Combine(environment.ProgramFilesDirectory, "Git", "bin", "bash.exe"));
        var programFilesX86 = environment.GetEnvironmentVariable("ProgramFiles(x86)");
        if (!string.IsNullOrWhiteSpace(programFilesX86)) candidates.Add(Path.Combine(programFilesX86, "Git", "bin", "bash.exe"));
        var localAppData = environment.GetEnvironmentVariable("LOCALAPPDATA");
        if (!string.IsNullOrWhiteSpace(localAppData)) candidates.Add(Path.Combine(localAppData, "Programs", "Git", "bin", "bash.exe"));

        // git.exe が PATH にあれば、同じ Git for Windows の bin\bash.exe（WSL の System32\bash.exe は使わない）。
        foreach (var folder in (environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            try
            {
                if (File.Exists(Path.Combine(folder, "git.exe")))
                {
                    candidates.Add(Path.GetFullPath(Path.Combine(folder, "..", "bin", "bash.exe")));
                }
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
            }
        }

        return candidates.FirstOrDefault(File.Exists);
    }

    private static bool IsClaudeRelevant(AiNotifyHookInstaller installer, AiNotifyDiagnosticsEnvironment environment) =>
        Directory.Exists(Path.Combine(installer.HomeDirectory, ".claude"))
        || !string.IsNullOrWhiteSpace(environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR"));

    // ---------------------------------------------------------------- 判定

    public static AiNotifyDiagnosis Analyze(
        AiNotifyHookInstaller installer,
        AiNotifyDiagnosticsEnvironment environment,
        AiNotifyProbeResults probes,
        DateTimeOffset? analyzedAt = null)
    {
        var findings = new List<AiNotifyFinding>();
        var checks = new List<AiNotifyCheck>();
        var statuses = installer.GetStatus();
        var registrations = installer.InspectRegistrations(statuses);

        AnalyzeHub(environment, probes, findings, checks);
        AnalyzeScriptAndPowerShell(installer, environment, probes, statuses, findings, checks);
        AnalyzeGitBash(installer, environment, probes, statuses, findings, checks);
        AnalyzeRegistrations(installer, statuses, registrations, findings, checks);
        AnalyzeClaude(installer, environment, findings, checks);
        AnalyzeCodex(installer, environment, probes.CodexHookTrust, findings, checks);
        AnalyzeCopilot(installer, environment, findings, checks);
        AnalyzeVsCodeSettings(installer, environment, findings, checks);
        var components = DetectComponents(environment);
        AnalyzeLog(environment, probes, statuses, components, findings, checks);

        var ordered = findings
            .OrderByDescending(finding => finding.Level)
            .ThenBy(finding => int.TryParse(finding.Code.AsSpan(1), out var number) ? number : int.MaxValue)
            .ToList();
        return new AiNotifyDiagnosis(ordered, checks, analyzedAt ?? DateTimeOffset.Now);
    }

    private static void AnalyzeHub(
        AiNotifyDiagnosticsEnvironment environment,
        AiNotifyProbeResults probes,
        List<AiNotifyFinding> findings,
        List<AiNotifyCheck> checks)
    {
        if (probes.PipeSelfTestDelivered)
        {
            checks.Add(new AiNotifyCheck("ハブの受け口（名前付きパイプ）", AiNotifyCheckState.Ok, "ハブ自身から送った確認の知らせを受け取れました。"));
        }
        else
        {
            checks.Add(new AiNotifyCheck("ハブの受け口（名前付きパイプ）", AiNotifyCheckState.Problem, "ハブ自身から送った確認の知らせが届きませんでした。"));
            findings.Add(new AiNotifyFinding("N1", SystemHealthLevel.Critical,
                "ハブの受け口が知らせを受け取れません",
                "受け口（名前付きパイプ TurtleAIQuartetHub.Commands）の待ち受けが止まっているか、別のプロセスが同じ名前の受け口を使っています。",
                "カルテットハブを終了して起動し直してください。直らないときは、タスクマネージャーで TurtleAIQuartetHub が 1 つだけになっているかを確かめてください。"));
        }

        if (environment.IsElevated)
        {
            checks.Add(new AiNotifyCheck("ハブの実行権限", AiNotifyCheckState.Problem, "管理者として実行されています。"));
            findings.Add(new AiNotifyFinding("N2", SystemHealthLevel.Critical,
                "カルテットハブが管理者として実行されています",
                "管理者として動いているハブの受け口へは、通常の権限で動く AI ツールのフックから書き込めません（Windows の整合性レベルの制限）。この解析の試験送信は同じ管理者権限で動くため届いても、実際の AI ツールからは届きません。",
                "カルテットハブを終了し、「管理者として実行」を使わずに起動し直してください。ショートカットの「互換性」で管理者として実行する設定になっていないかも確かめてください。"));
        }
        else
        {
            checks.Add(new AiNotifyCheck("ハブの実行権限", AiNotifyCheckState.Ok, "通常の権限で実行されています。"));
        }

        if (environment.OtherHubProcessCount > 0)
        {
            checks.Add(new AiNotifyCheck("ハブの起動数", AiNotifyCheckState.Warning, $"このほかに {environment.OtherHubProcessCount} 個のハブのプロセスがあります。"));
            findings.Add(new AiNotifyFinding("N3", SystemHealthLevel.Warning,
                "カルテットハブのプロセスが複数あります",
                "応答しなくなった古いハブが残っていると、知らせがそちらへ届いて画面に出ないことがあります。",
                "すべてのハブを終了（タスクマネージャーで TurtleAIQuartetHub を終了）してから、1 つだけ起動してください。"));
        }
        else
        {
            checks.Add(new AiNotifyCheck("ハブの起動数", AiNotifyCheckState.Ok, "1 つだけ起動しています。"));
        }
    }

    private static void AnalyzeScriptAndPowerShell(
        AiNotifyHookInstaller installer,
        AiNotifyDiagnosticsEnvironment environment,
        AiNotifyProbeResults probes,
        IReadOnlyList<AiNotifyHookToolResult> statuses,
        List<AiNotifyFinding> findings,
        List<AiNotifyCheck> checks)
    {
        var scriptExists = File.Exists(installer.ScriptPath);
        var anyRegistration = statuses.Any(status => status.Status != AiNotifyHookStatus.ToolMissing)
            && new[] { installer.ClaudeSettingsPath, installer.CodexHooksPath, installer.CopilotHookPath, installer.GrokHooksPath, installer.AntigravityHooksPath }
                .Any(AiNotifyHookInstaller.FileHasHubCommand);
        if (!scriptExists)
        {
            if (anyRegistration)
            {
                checks.Add(new AiNotifyCheck("通知スクリプト", AiNotifyCheckState.Problem, $"ありません（{installer.ScriptPath}）。"));
                findings.Add(new AiNotifyFinding("N10", SystemHealthLevel.Critical,
                    "通知スクリプトがありません",
                    "AI ツールにはフックが登録されていますが、フックが起動する ai-notify.ps1 が消えています。ウイルス対策ソフトの隔離や、フォルダの整理で消えることがあります。",
                    "「直せる問題を修復」で書き直します。くり返し消えるときは、ウイルス対策ソフトの隔離の記録を確かめてください。",
                    AiNotifyFixKind.ReinstallHooks));
            }
            else
            {
                checks.Add(new AiNotifyCheck("通知スクリプト", AiNotifyCheckState.Skipped, "まだありません（フックが未設定のため）。"));
            }
        }
        else if (!installer.IsScriptCurrent())
        {
            checks.Add(new AiNotifyCheck("通知スクリプト", AiNotifyCheckState.Warning, "内容が今の版と違います。"));
            findings.Add(new AiNotifyFinding("N11", SystemHealthLevel.Warning,
                "通知スクリプトの内容が今の版と違います",
                "古い版のハブが書いたままか、ほかのソフトや手作業で書き換えられています。",
                "「直せる問題を修復」で今の内容に書き直します。",
                AiNotifyFixKind.ReinstallHooks));
        }
        else
        {
            checks.Add(new AiNotifyCheck("通知スクリプト", AiNotifyCheckState.Ok, "今の版の内容です。"));
        }

        var powerShellPath = Path.Combine(environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        var powerShellFolder = Path.GetDirectoryName(powerShellPath)!;
        var pathFolders = (environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(folder => Environment.ExpandEnvironmentVariables(folder).TrimEnd('\\'));
        if (environment.SystemDirectory.Length > 0
            && !pathFolders.Any(folder => string.Equals(folder, powerShellFolder, StringComparison.OrdinalIgnoreCase)))
        {
            checks.Add(new AiNotifyCheck("PATH の PowerShell", AiNotifyCheckState.Warning, $"PATH に {powerShellFolder} がありません。"));
            findings.Add(new AiNotifyFinding("N12", SystemHealthLevel.Warning,
                "環境変数 PATH に Windows PowerShell のフォルダがありません",
                "フックは「powershell.exe」という名前で PowerShell を呼びます。PATH から外れていると、AI ツールやシェルによっては powershell.exe を見つけられません。",
                $"システムの環境変数 PATH に {powerShellFolder} を戻し、AI ツールと VS Code を開き直してください。"));
        }
        else if (environment.SystemDirectory.Length > 0)
        {
            checks.Add(new AiNotifyCheck("PATH の PowerShell", AiNotifyCheckState.Ok, "PATH に Windows PowerShell のフォルダがあります。"));
        }

        var check = ParseCheckOutput(probes.PowerShellCheck, probes.PowerShellCommandCheck);
        AddPowerShellEnvironmentChecks(check, checks);

        if (probes.PowerShellProbe is not { } probe)
        {
            checks.Add(new AiNotifyCheck("PowerShell からの試験送信", AiNotifyCheckState.Skipped, "通知スクリプトが無いため行いませんでした。"));
            return;
        }

        var run = probe.Run;
        if (!run.Started)
        {
            checks.Add(new AiNotifyCheck("PowerShell からの試験送信", AiNotifyCheckState.Problem, $"PowerShell を起動できませんでした（{run.StartError}）。"));
            findings.Add(new AiNotifyFinding("N17", SystemHealthLevel.Critical,
                "PowerShell を起動できません",
                $"powershell.exe が見つからないか、セキュリティソフトやアプリの実行制限（AppLocker など）で起動を止められています。詳細: {run.StartError}",
                "PowerShell が使える状態か（スタートメニューから Windows PowerShell が開けるか）を確かめてください。止められているときは、PC の管理者に powershell.exe の利用可否を確認してください。"));
            return;
        }

        if (run.TimedOut)
        {
            checks.Add(new AiNotifyCheck("PowerShell からの試験送信", AiNotifyCheckState.Problem, $"{ProcessTimeout.TotalSeconds:0} 秒たっても終わりませんでした。"));
            findings.Add(new AiNotifyFinding("N17", SystemHealthLevel.Critical,
                "PowerShell が終わりません",
                $"通知スクリプトが {ProcessTimeout.TotalSeconds:0} 秒以内に終わりませんでした。セキュリティソフトの検査で止まっているか、PowerShell の起動処理が固まっています。AI ツールは {HookTimeoutSeconds} 秒でフックを打ち切るため、知らせが届きません。",
                "PC を再起動してから、もう一度解析してください。くり返すときは、セキュリティソフトの検査対象から通知スクリプトのフォルダを外せるか、PC の管理者に相談してください。"));
            return;
        }

        if (probe.Delivered)
        {
            var seconds = run.Elapsed.TotalSeconds;
            var slow = seconds >= 4;
            checks.Add(new AiNotifyCheck("PowerShell からの試験送信", slow ? AiNotifyCheckState.Warning : AiNotifyCheckState.Ok,
                $"届きました（{seconds:0.0} 秒）。フックと同じコマンドで、PowerShell → ハブの経路が動いています。"));
            if (slow)
            {
                var critical = seconds >= HookTimeoutSeconds - 2;
                findings.Add(new AiNotifyFinding("N16", critical ? SystemHealthLevel.Critical : SystemHealthLevel.Warning,
                    $"PowerShell の起動が遅く、知らせに {seconds:0.0} 秒かかりました",
                    $"AI ツールはフックを {HookTimeoutSeconds} 秒で打ち切ります。セキュリティソフトの検査などで PowerShell の起動が遅いと、知らせを送る前に打ち切られることがあります。",
                    "「再解析」で何度か試し、毎回遅いかを確かめてください。毎回遅いときは、PC の再起動や、セキュリティソフトの検査の設定を PC の管理者に相談してください。"));
            }

            return;
        }

        checks.Add(new AiNotifyCheck("PowerShell からの試験送信", AiNotifyCheckState.Problem,
            $"PowerShell は動きましたが、知らせが届きませんでした（終了コード {run.ExitCode}・{run.Elapsed.TotalSeconds:0.0} 秒）。"));
        if (!probes.PipeSelfTestDelivered)
        {
            // 受け口そのものが受け取れない（N1）。PowerShell 側の原因を重ねて出さない。
            return;
        }

        if (check.ScriptBlocked || check.PolicyBlocksScripts)
        {
            findings.Add(new AiNotifyFinding("N13", SystemHealthLevel.Critical,
                "PowerShell のスクリプトの実行が、グループポリシーで止められています",
                $"実行ポリシーがグループポリシーで決められていると、フックの「-ExecutionPolicy Bypass」は効きません（{check.PolicySummary}）。通知スクリプト ai-notify.ps1 が実行されないため、知らせが届きません。",
                "PC の管理者が配布するポリシーの変更が必要です。PC の管理者に、ユーザーのホームフォルダの .turtle-ai-quartet-hub\\ai-notify.ps1 の実行を許可できるか相談してください。"));
        }
        else if (check.ConstrainedLanguage)
        {
            findings.Add(new AiNotifyFinding("N14", SystemHealthLevel.Critical,
                "PowerShell が制限付き言語モード（ConstrainedLanguage）で動いています",
                "アプリの実行制限（AppLocker・WDAC など）が有効だと、PowerShell は制限付き言語モードになり、通知スクリプトがハブの受け口へ書き込む処理（.NET の NamedPipeClientStream）を使えません。",
                "PC の管理者が配布するポリシーの変更が必要です。PC の管理者に、通知スクリプトを信頼済みのスクリプトとして許可できるか相談してください。"));
        }
        else
        {
            var error = Shorten(run.StandardError);
            findings.Add(new AiNotifyFinding("N15", SystemHealthLevel.Critical,
                "PowerShell は動きましたが、知らせがハブに届きません",
                $"通知スクリプトは終わりましたが、受け口への書き込みが届きませんでした（終了コード {run.ExitCode}）。セキュリティソフトがスクリプトの通信を止めている可能性があります。"
                + (error.Length > 0 ? $" PowerShell の出力: {error}" : string.Empty),
                "「直せる問題を修復」で通知スクリプトを書き直してから、もう一度解析してください。それでも届かないときは、「結果をコピー」で全文を控えて相談してください。",
                AiNotifyFixKind.ReinstallHooks));
        }
    }

    private static void AnalyzeGitBash(
        AiNotifyHookInstaller installer,
        AiNotifyDiagnosticsEnvironment environment,
        AiNotifyProbeResults probes,
        IReadOnlyList<AiNotifyHookToolResult> statuses,
        List<AiNotifyFinding> findings,
        List<AiNotifyCheck> checks)
    {
        if (probes.PowerShellProbe is null || !IsClaudeRelevant(installer, environment)) return;

        const string name = "Git Bash からの試験送信（Claude Code の経路）";
        if (probes.GitBashPath is null || probes.GitBashProbe is not { } probe)
        {
            checks.Add(new AiNotifyCheck(name, AiNotifyCheckState.Skipped,
                "Git Bash が見つかりません。Claude Code は Git Bash が無いとき PowerShell でフックを実行します（上の試験送信と同じ経路）。"));
            return;
        }

        if (probe.Delivered)
        {
            checks.Add(new AiNotifyCheck(name, AiNotifyCheckState.Ok, $"届きました（{probe.Run.Elapsed.TotalSeconds:0.0} 秒・{probes.GitBashPath}）。"));
            return;
        }

        var detail = !probe.Run.Started
            ? $"Git Bash を起動できませんでした（{probe.Run.StartError}）"
            : probe.Run.TimedOut
                ? $"{ProcessTimeout.TotalSeconds:0} 秒たっても終わりませんでした"
                : $"終了コード {probe.Run.ExitCode}" + (Shorten(probe.Run.StandardError) is { Length: > 0 } error ? $"・出力: {error}" : string.Empty);
        checks.Add(new AiNotifyCheck(name, AiNotifyCheckState.Problem, $"届きませんでした（{detail}・{probes.GitBashPath}）。"));
        if (!probes.PowerShellProbe.Delivered) return;

        var claudeInstalled = statuses.Any(status => status.Tool == "claude" && status.Status == AiNotifyHookStatus.Installed);
        findings.Add(new AiNotifyFinding("N18", claudeInstalled ? SystemHealthLevel.Critical : SystemHealthLevel.Warning,
            "Git Bash 経由では知らせが届きません（Claude Code のフックの経路）",
            $"Claude Code は Windows でもフックを Git Bash で実行します。PowerShell から直接なら届くのに Git Bash からだけ届かないときは、Git Bash の中で powershell.exe を見つけられないか、Git Bash の起動が止められています（{detail}）。",
            "Git Bash を開いて「powershell.exe -NoProfile -Command exit」が動くかを確かめてください。動かないときは、Windows の PATH に C:\\Windows\\System32\\WindowsPowerShell\\v1.0 を戻すか、Git for Windows を入れ直してください。Git Bash の場所が違うときは、環境変数 CLAUDE_CODE_GIT_BASH_PATH で bash.exe を指定できます。"));
    }

    private static void AddPowerShellEnvironmentChecks(PowerShellCheckResult check, List<AiNotifyCheck> checks)
    {
        if (!check.HasData)
        {
            checks.Add(new AiNotifyCheck("PowerShell の実行ポリシー", AiNotifyCheckState.Skipped, "読み取れませんでした。"));
            return;
        }

        checks.Add(new AiNotifyCheck("PowerShell の実行ポリシー",
            check.PolicyBlocksScripts || check.ScriptBlocked ? AiNotifyCheckState.Problem : AiNotifyCheckState.Ok,
            check.PolicySummary + (check.ScriptBlocked ? "。通知スクリプトと同じフォルダのスクリプトを実行できませんでした" : string.Empty) + "。"));
        if (check.LanguageMode.Length > 0)
        {
            checks.Add(new AiNotifyCheck("PowerShell の言語モード",
                check.ConstrainedLanguage ? AiNotifyCheckState.Problem : AiNotifyCheckState.Ok,
                check.LanguageMode + (check.PipeClassBlocked ? "（受け口へ書き込む .NET のクラスを使えません）" : string.Empty)
                + (check.Version.Length > 0 ? $"・PowerShell {check.Version}" : string.Empty)));
        }
    }

    private static void AnalyzeRegistrations(
        AiNotifyHookInstaller installer,
        IReadOnlyList<AiNotifyHookToolResult> statuses,
        IReadOnlyList<AiNotifyHookRegistrationReport> registrations,
        List<AiNotifyFinding> findings,
        List<AiNotifyCheck> checks)
    {
        var unset = new List<string>();
        var outdated = new List<string>();
        foreach (var report in registrations)
        {
            var name = $"{report.DisplayName} のフック登録";
            switch (report.Status)
            {
                case AiNotifyHookStatus.ToolMissing:
                    checks.Add(new AiNotifyCheck(name, AiNotifyCheckState.Skipped, "未インストール（設定フォルダがありません）。"));
                    break;
                case AiNotifyHookStatus.Error:
                    checks.Add(new AiNotifyCheck(name, AiNotifyCheckState.Problem, $"設定ファイルを読めません（{report.SettingsPath}）。"));
                    findings.Add(new AiNotifyFinding("N21", SystemHealthLevel.Critical,
                        $"{report.DisplayName} のフック設定ファイルを読めません",
                        $"{report.SettingsPath} が JSON として読めないか、読み取りを拒否されています。AI ツールも同じファイルを読めず、フックを使えません。",
                        "設定画面の「設定を見る」で内容を確かめ、JSON の誤り（カンマの過不足など）を直してください。同じフォルダの .turtle-hub-backup から戻すこともできます。"));
                    break;
                case AiNotifyHookStatus.NotInstalled when !File.Exists(installer.ScriptPath)
                                                          && AiNotifyHookInstaller.FileHasHubCommand(report.SettingsPath):
                    // 登録は残っていて、スクリプトだけが無い（N10 で直す）。未設定（N20）とは重ねない。
                    checks.Add(new AiNotifyCheck(name, AiNotifyCheckState.Problem, "登録はありますが、通知スクリプトがありません（N10）。"));
                    break;
                case AiNotifyHookStatus.NotInstalled:
                    checks.Add(new AiNotifyCheck(name, AiNotifyCheckState.Warning, "未設定です。"));
                    unset.Add(report.DisplayName);
                    break;
                default:
                    if (report.IsCurrent)
                    {
                        checks.Add(new AiNotifyCheck(name, AiNotifyCheckState.Ok, "設定済み（今の版の内容）。"));
                    }
                    else
                    {
                        checks.Add(new AiNotifyCheck(name, AiNotifyCheckState.Warning, $"設定済みですが、内容が今の版と違います（{report.Detail}）。"));
                        outdated.Add($"{report.DisplayName}（{report.Detail}）");
                    }

                    break;
            }
        }

        if (unset.Count > 0)
        {
            var noneInstalled = statuses.All(status => status.Status != AiNotifyHookStatus.Installed);
            findings.Add(new AiNotifyFinding("N20", noneInstalled ? SystemHealthLevel.Critical : SystemHealthLevel.Warning,
                $"フックが未設定のツールがあります: {string.Join("、", unset)}",
                "設定フォルダはありますが、ハブへ知らせるフックが登録されていません。このツールの作業中・完了は表示されません。",
                "使っているツールなら、「直せる問題を修復」（または「フックを設定」）で登録します。Codex は登録のあとに承認が必要です。",
                AiNotifyFixKind.ReinstallHooks));
        }

        if (outdated.Count > 0)
        {
            findings.Add(new AiNotifyFinding("N22", SystemHealthLevel.Warning,
                "フックの登録内容が今の版と違います",
                $"{string.Join("、", outdated)}。ユーザー名やホームフォルダが変わった、古い版のハブで登録した、手作業で書き換えた、のいずれかです。",
                "「直せる問題を修復」で登録し直します（ほかの設定は残し、書き換え前の内容を .turtle-hub-backup に残します）。Codex は登録し直したあとに承認し直しが必要です。",
                AiNotifyFixKind.ReinstallHooks));
        }
    }

    private static void AnalyzeClaude(
        AiNotifyHookInstaller installer,
        AiNotifyDiagnosticsEnvironment environment,
        List<AiNotifyFinding> findings,
        List<AiNotifyCheck> checks)
    {
        if (!IsClaudeRelevant(installer, environment)) return;

        if (AiNotifyHookInstaller.ReadDisableAllHooks(installer.ClaudeSettingsPath))
        {
            checks.Add(new AiNotifyCheck("Claude Code の disableAllHooks", AiNotifyCheckState.Problem, "~/.claude/settings.json で true になっています。"));
            findings.Add(new AiNotifyFinding("N30", SystemHealthLevel.Critical,
                "Claude Code のユーザー設定で、すべてのフックが止められています",
                "~/.claude/settings.json に \"disableAllHooks\": true があり、ハブの通知を含むすべてのフック（ステータスラインなども）が動きません。",
                "「直せる問題を修復」で disableAllHooks を取り除きます（書き換え前の内容を settings.json.turtle-hub-backup に残します）。わざと止めているときは、修復せずにそのままにしてください。",
                AiNotifyFixKind.RemoveClaudeDisableAllHooks));
        }
        else
        {
            checks.Add(new AiNotifyCheck("Claude Code の disableAllHooks", AiNotifyCheckState.Ok, "ユーザー設定では使われていません。"));
        }

        var managedSources = new List<string>();
        var managedRestrictions = new List<string>();
        var managedFolder = Path.Combine(environment.ProgramFilesDirectory, "ClaudeCode");
        var managedFiles = new List<string> { Path.Combine(managedFolder, "managed-settings.json") };
        managedFiles.AddRange(SafeEnumerateFiles(Path.Combine(managedFolder, "managed-settings.d"), "*.json"));
        foreach (var file in managedFiles.Where(File.Exists))
        {
            managedSources.Add(file);
            managedRestrictions.AddRange(ReadHookRestrictionFlags(SafeReadAllText(file), includeDisableAllHooks: true).Select(flag => $"{flag}（{file}）"));
        }

        foreach (var hive in new[] { "HKLM", "HKCU" })
        {
            var values = environment.ReadPolicyValues(hive, @"SOFTWARE\Policies\ClaudeCode");
            if (values.TryGetValue("Settings", out var json) && json.Length > 0)
            {
                var source = $@"{hive}\SOFTWARE\Policies\ClaudeCode\Settings";
                managedSources.Add(source);
                managedRestrictions.AddRange(ReadHookRestrictionFlags(json, includeDisableAllHooks: true).Select(flag => $"{flag}（{source}）"));
            }
        }

        if (managedRestrictions.Count > 0)
        {
            checks.Add(new AiNotifyCheck("Claude Code の管理設定", AiNotifyCheckState.Problem, $"フックを制限しています: {string.Join("、", managedRestrictions)}。"));
            findings.Add(new AiNotifyFinding("N31", SystemHealthLevel.Critical,
                "Claude Code の管理設定で、ユーザーのフックが止められています",
                $"PC の管理者が配布する設定（managed settings）に、ユーザーの ~/.claude/settings.json のフックを動かさない指定があります: {string.Join("、", managedRestrictions)}。",
                "利用者側では変更できません。PC の管理者に、カルテットハブの通知フックを許可できるか（allowManagedHooksOnly の解除、または管理設定へのフックの追加）を相談してください。"));
        }
        else
        {
            checks.Add(new AiNotifyCheck("Claude Code の管理設定", AiNotifyCheckState.Ok,
                managedSources.Count == 0 ? "ありません。" : $"あります（フックの制限はありません）: {string.Join("、", managedSources)}。"));
        }

        var configDirectory = environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
        if (!string.IsNullOrWhiteSpace(configDirectory) && !IsSamePath(configDirectory, Path.GetDirectoryName(installer.ClaudeSettingsPath)!))
        {
            var otherSettings = Path.Combine(configDirectory.Trim().Trim('"'), "settings.json");
            if (AiNotifyHookInstaller.FileHasHubCommand(otherSettings))
            {
                checks.Add(new AiNotifyCheck("CLAUDE_CONFIG_DIR", AiNotifyCheckState.Ok, $"{configDirectory} を使っています（ハブのフックがあります）。"));
            }
            else
            {
                checks.Add(new AiNotifyCheck("CLAUDE_CONFIG_DIR", AiNotifyCheckState.Problem, $"{configDirectory} を使っています（ハブのフックがありません）。"));
                findings.Add(new AiNotifyFinding("N32", SystemHealthLevel.Critical,
                    "Claude Code が別の場所の設定を読んでいます（CLAUDE_CONFIG_DIR）",
                    $"環境変数 CLAUDE_CONFIG_DIR が {configDirectory} になっていて、Claude Code は ~/.claude/settings.json ではなく {otherSettings} を読みます。ハブはフックを ~/.claude に登録するため、届きません。",
                    "CLAUDE_CONFIG_DIR を使う必要がなければ解除し、Claude Code と VS Code を開き直してください。使い続けるときは、~/.claude/settings.json の hooks をその場所の settings.json へ写してください。"));
            }
        }

        var workspaceFiles = environment.OpenSlots
            .SelectMany(slot => new[] { "settings.json", "settings.local.json" }.Select(name => (slot.Name, Path: SafeCombine(slot.Path, ".claude", name))))
            .Where(item => item.Path.Length > 0 && AiNotifyHookInstaller.ReadDisableAllHooks(item.Path))
            .ToList();
        if (workspaceFiles.Count > 0)
        {
            checks.Add(new AiNotifyCheck("ワークスペースの disableAllHooks", AiNotifyCheckState.Warning,
                string.Join("、", workspaceFiles.Select(item => $"{item.Name}: {item.Path}")) + "。"));
            findings.Add(new AiNotifyFinding("N33", SystemHealthLevel.Warning,
                "ワークスペースの Claude Code 設定で、フックが止められています",
                $"{string.Join("、", workspaceFiles.Select(item => $"スロット {item.Name} の {item.Path}"))} に \"disableAllHooks\": true があります。そのフォルダで動く Claude Code はフックを使いません。",
                "わざと止めているのでなければ、そのファイルから disableAllHooks を取り除いてください（リポジトリで共有している設定のときは、チームに確認してください）。"));
        }
    }

    private static void AnalyzeCodex(
        AiNotifyHookInstaller installer,
        AiNotifyDiagnosticsEnvironment environment,
        CodexHookTrustReport? hookTrust,
        List<AiNotifyFinding> findings,
        List<AiNotifyCheck> checks)
    {
        var codexHome = environment.GetEnvironmentVariable("CODEX_HOME");
        var defaultFolder = Path.GetDirectoryName(installer.CodexHooksPath)!;
        if (!Directory.Exists(defaultFolder) && string.IsNullOrWhiteSpace(codexHome)) return;

        var effectiveFolder = string.IsNullOrWhiteSpace(codexHome) ? defaultFolder : codexHome.Trim().Trim('"');
        var configPath = Path.Combine(effectiveFolder, "config.toml");
        var disabled = FindCodexHookRestrictions(SafeReadAllText(configPath), managed: false);
        if (disabled.Count > 0)
        {
            checks.Add(new AiNotifyCheck("Codex の hooks 機能", AiNotifyCheckState.Problem, $"{configPath} で {string.Join("、", disabled)}。"));
            findings.Add(new AiNotifyFinding("N40", SystemHealthLevel.Critical,
                "Codex の設定でフックの機能が切られています",
                $"{configPath} の [features] に {string.Join("、", disabled)} があり、Codex は hooks.json を読みません。",
                "config.toml の [features] から hooks = false（または codex_hooks = false）を取り除き、Codex を開き直してください。"));
        }
        else
        {
            checks.Add(new AiNotifyCheck("Codex の hooks 機能", AiNotifyCheckState.Ok, "config.toml で切られていません。"));
        }

        var managedFolder = Path.Combine(environment.ProgramDataDirectory, "OpenAI", "Codex");
        var managed = SafeEnumerateFiles(managedFolder, "*.toml")
            .SelectMany(file => FindCodexHookRestrictions(SafeReadAllText(file), managed: true).Select(flag => $"{flag}（{file}）"))
            .ToList();
        if (managed.Count > 0)
        {
            checks.Add(new AiNotifyCheck("Codex の管理設定", AiNotifyCheckState.Problem, string.Join("、", managed) + "。"));
            findings.Add(new AiNotifyFinding("N41", SystemHealthLevel.Critical,
                "Codex の管理設定で、ユーザーのフックが止められています",
                $"PC の管理者が配布する Codex の設定に、ユーザーのフックを動かさない指定があります: {string.Join("、", managed)}。",
                "利用者側では変更できません。PC の管理者に、カルテットハブの通知フックを許可できるかを相談してください。"));
        }
        else
        {
            checks.Add(new AiNotifyCheck("Codex の管理設定", AiNotifyCheckState.Ok,
                Directory.Exists(managedFolder) ? $"{managedFolder} にフックの制限はありません。" : "ありません。"));
        }

        if (!string.IsNullOrWhiteSpace(codexHome) && !IsSamePath(codexHome, defaultFolder))
        {
            var otherHooks = Path.Combine(effectiveFolder, "hooks.json");
            if (AiNotifyHookInstaller.FileHasHubCommand(otherHooks))
            {
                checks.Add(new AiNotifyCheck("CODEX_HOME", AiNotifyCheckState.Ok, $"{codexHome} を使っています（ハブのフックがあります）。"));
            }
            else
            {
                checks.Add(new AiNotifyCheck("CODEX_HOME", AiNotifyCheckState.Problem, $"{codexHome} を使っています（ハブのフックがありません）。"));
                findings.Add(new AiNotifyFinding("N42", SystemHealthLevel.Critical,
                    "Codex が別の場所の設定を読んでいます（CODEX_HOME）",
                    $"環境変数 CODEX_HOME が {codexHome} になっていて、Codex は ~/.codex/hooks.json ではなく {otherHooks} を読みます。ハブはフックを ~/.codex に登録するため、届きません。",
                    "CODEX_HOME を使う必要がなければ解除し、Codex と VS Code を開き直してください。使い続けるときは、~/.codex/hooks.json をその場所へ写して /hooks で承認してください。"));
            }
        }

        AnalyzeCodexHookTrust(hookTrust, findings, checks);
    }

    // Codex は、承認していないフックを何も表示せずに読み飛ばす。登録が正しくても知らせは 1 件も届かない。
    private static void AnalyzeCodexHookTrust(CodexHookTrustReport? hookTrust, List<AiNotifyFinding> findings, List<AiNotifyCheck> checks)
    {
        const string name = "Codex のフックの承認";
        switch (hookTrust?.State)
        {
            case null:
                checks.Add(new AiNotifyCheck(name, AiNotifyCheckState.Skipped, "Codex のフックが未設定のため、確かめていません。"));
                break;
            case CodexHookTrustState.Approved:
                checks.Add(new AiNotifyCheck(name, AiNotifyCheckState.Ok, hookTrust.Detail));
                break;
            case CodexHookTrustState.NeedsApproval:
                checks.Add(new AiNotifyCheck(name, AiNotifyCheckState.Problem, $"{hookTrust.Detail}。"));
                findings.Add(new AiNotifyFinding("N43", SystemHealthLevel.Critical,
                    "Codex のフックが承認されていません",
                    $"フックは登録してありますが、Codex の承認がありません（{hookTrust.Detail}）。Codex は、承認していないフックを何も表示せずに読み飛ばすため、作業中・完了の知らせが届きません。初めて設定したとき、登録の内容が変わったとき、Codex の設定（config.toml）を作り直したときに起こります。",
                    "「直せる問題を修復」を押し、実行されるコマンドを確かめて承認してください（Codex CLI の /hooks でも承認できます）。承認したあとは、Codex で新しい会話を始めるか、VS Code のウィンドウを再読み込みしてください。",
                    AiNotifyFixKind.ApproveCodexHooks));
                break;
            case CodexHookTrustState.Disabled:
                checks.Add(new AiNotifyCheck(name, AiNotifyCheckState.Problem, $"{hookTrust.Detail}。"));
                findings.Add(new AiNotifyFinding("N44", SystemHealthLevel.Warning,
                    "Codex の画面で、ハブのフックがオフになっています",
                    $"フックは承認済みですが、Codex のフックの画面でオフになっています（{hookTrust.Detail}）。オフの知らせは届きません。",
                    "わざとオフにしたのでなければ、Codex CLI の /hooks か、VS Code の Codex の設定にあるフックの画面でオンに戻してください。"));
                break;
            default:
                checks.Add(new AiNotifyCheck(name, AiNotifyCheckState.Skipped,
                    $"{hookTrust.Detail} Codex CLI の /hooks で承認しているかを確かめてください。"));
                break;
        }
    }

    private static void AnalyzeCopilot(
        AiNotifyHookInstaller installer,
        AiNotifyDiagnosticsEnvironment environment,
        List<AiNotifyFinding> findings,
        List<AiNotifyCheck> checks)
    {
        var copilotHome = environment.GetEnvironmentVariable("COPILOT_HOME");
        var defaultFolder = Path.Combine(installer.HomeDirectory, ".copilot");
        if (!Directory.Exists(defaultFolder) && string.IsNullOrWhiteSpace(copilotHome)) return;

        var restrictions = new List<string>();
        var policyFolder = Path.Combine(environment.ProgramDataDirectory, "GitHub", "Copilot", "policy.d");
        foreach (var file in SafeEnumerateFiles(policyFolder, "*.json"))
        {
            restrictions.AddRange(ReadHookRestrictionFlags(SafeReadAllText(file), includeDisableAllHooks: false).Select(flag => $"{flag}（{file}）"));
        }

        foreach (var hive in new[] { "HKLM", "HKCU" })
        {
            const string subKey = @"SOFTWARE\Policies\GitHub\Copilot";
            foreach (var (name, value) in environment.ReadPolicyValues(hive, subKey))
            {
                var source = $@"{hive}\{subKey}\{name}";
                if ((string.Equals(name, "allowManagedHooksOnly", StringComparison.OrdinalIgnoreCase)
                     || string.Equals(name, "strictPluginOnlyCustomization", StringComparison.OrdinalIgnoreCase))
                    && IsTruthy(value))
                {
                    restrictions.Add($"{name}（{source}）");
                }
                else if (value.TrimStart().StartsWith('{'))
                {
                    restrictions.AddRange(ReadHookRestrictionFlags(value, includeDisableAllHooks: false).Select(flag => $"{flag}（{source}）"));
                }
            }
        }

        if (restrictions.Count > 0)
        {
            checks.Add(new AiNotifyCheck("GitHub Copilot のポリシー", AiNotifyCheckState.Problem, string.Join("、", restrictions) + "。"));
            findings.Add(new AiNotifyFinding("N50", SystemHealthLevel.Critical,
                "GitHub Copilot のポリシーで、ユーザーのフックが止められています",
                $"PC の管理者が配布する Copilot のポリシーに、~/.copilot/hooks のフックを動かさない指定があります: {string.Join("、", restrictions)}。",
                "利用者側では変更できません。PC の管理者に、カルテットハブの通知フックを許可できるかを相談してください。" + DescribeCopilotWatchAlternative(environment)));
        }
        else
        {
            checks.Add(new AiNotifyCheck("GitHub Copilot のポリシー", AiNotifyCheckState.Ok, "フックの制限はありません。"));
        }

        var vsCodeRestrictions = new List<string>();
        foreach (var hive in new[] { "HKLM", "HKCU" })
        {
            const string subKey = @"SOFTWARE\Policies\Microsoft\VSCode";
            if (environment.ReadPolicyValues(hive, subKey).TryGetValue("ChatAllowManagedHooksOnly", out var value) && IsTruthy(value))
            {
                vsCodeRestrictions.Add($@"{hive}\{subKey}\ChatAllowManagedHooksOnly");
            }
        }

        if (vsCodeRestrictions.Count > 0)
        {
            checks.Add(new AiNotifyCheck("VS Code のチャットのポリシー", AiNotifyCheckState.Problem, string.Join("、", vsCodeRestrictions) + "。"));
            findings.Add(new AiNotifyFinding("N51", SystemHealthLevel.Critical,
                "VS Code のポリシーで、チャットのフックが管理者のものだけに限られています",
                $"VS Code のポリシー ChatAllowManagedHooksOnly が有効です（{string.Join("、", vsCodeRestrictions)}）。VS Code の Copilot チャットは ~/.copilot/hooks のフックを動かしません（Copilot CLI には影響しません）。",
                "利用者側では変更できません。PC の管理者に、ポリシーの変更を相談してください。" + DescribeCopilotWatchAlternative(environment)));
        }
        else
        {
            checks.Add(new AiNotifyCheck("VS Code のチャットのポリシー", AiNotifyCheckState.Ok, "フックの制限はありません。"));
        }

        if (!string.IsNullOrWhiteSpace(copilotHome) && !IsSamePath(copilotHome, defaultFolder))
        {
            var otherHook = Path.Combine(copilotHome.Trim().Trim('"'), "hooks", AiNotifyHookInstaller.CopilotHookFileName);
            if (AiNotifyHookInstaller.FileHasHubCommand(otherHook))
            {
                checks.Add(new AiNotifyCheck("COPILOT_HOME", AiNotifyCheckState.Ok, $"{copilotHome} を使っています（ハブのフックがあります）。"));
            }
            else
            {
                checks.Add(new AiNotifyCheck("COPILOT_HOME", AiNotifyCheckState.Problem, $"{copilotHome} を使っています（ハブのフックがありません）。"));
                findings.Add(new AiNotifyFinding("N52", SystemHealthLevel.Critical,
                    "GitHub Copilot が別の場所のフックを読んでいます（COPILOT_HOME）",
                    $"環境変数 COPILOT_HOME が {copilotHome} になっていて、Copilot は ~/.copilot/hooks ではなく {Path.GetDirectoryName(otherHook)} を読みます。ハブはフックを ~/.copilot に登録するため、届きません。",
                    "COPILOT_HOME を使う必要がなければ解除し、VS Code と Copilot CLI を開き直してください。使い続けるときは、~/.copilot/hooks/turtle-ai-quartet-hub.json をその場所の hooks フォルダへ写してください。"));
            }
        }

        var userSettings = Path.Combine(defaultFolder, "settings.json");
        if (AiNotifyHookInstaller.ReadDisableAllHooks(userSettings))
        {
            checks.Add(new AiNotifyCheck("GitHub Copilot の disableAllHooks", AiNotifyCheckState.Warning, $"{userSettings} で true になっています。"));
            findings.Add(new AiNotifyFinding("N53", SystemHealthLevel.Warning,
                "GitHub Copilot のユーザー設定に disableAllHooks があります",
                $"{userSettings} に \"disableAllHooks\": true があります。Copilot CLI がフックを動かさないことがあります。",
                "わざと止めているのでなければ、そのファイルから disableAllHooks を取り除き、Copilot CLI を開き直してください。"));
        }

        checks.Add(new AiNotifyCheck("GitHub の組織設定", AiNotifyCheckState.Skipped,
            "この PC からは確かめられません（組織の設定で、エディターのプレビュー機能やフックが止められていることがあります）。" + DescribeCopilotWatchAlternative(environment)));
        checks.Add(DescribeCopilotWatch(environment));
    }

    // VS Code の Copilot でフックを使えないときの代わり（フックなしの表示）の案内。
    private static string DescribeCopilotWatchAlternative(AiNotifyDiagnosticsEnvironment environment) =>
        environment.WatchCopilotWithoutHooks
            ? "VS Code の Copilot は、「フックなしで表示する」がオンなので、会話の記録から作業中・完了を表示します。"
            : "VS Code の Copilot でフックが使えないあいだは、歯車設定「AI の作業通知」の「VS Code の GitHub Copilot をフックなしで表示する」をオンにすると、作業中・完了を表示できます。";

    private static AiNotifyCheck DescribeCopilotWatch(AiNotifyDiagnosticsEnvironment environment)
    {
        const string name = "VS Code の Copilot をフックなしで表示";
        if (!environment.WatchCopilotWithoutHooks)
        {
            return new AiNotifyCheck(name, AiNotifyCheckState.Ok, "オフ（既定）です。フックだけで表示します。");
        }

        const string marker = "] Copilot watch: copilot ";
        var today = 0;
        DateTimeOffset? last = null;
        foreach (var line in environment.LogLines.Where(line => line.Contains(marker, StringComparison.Ordinal)))
        {
            if (!TryReadLineTime(line, out var at)) continue;
            last = at;
            today += at.Date == environment.Now.Date ? 1 : 0;
        }

        return new AiNotifyCheck(name, AiNotifyCheckState.Ok,
            $"オンです。会話の記録から見つけた開始・完了・中断は今日 {today} 件"
            + (last is { } time ? $"（最後は {time.ToString("M/d HH:mm", CultureInfo.InvariantCulture)}）。" : "（まだありません）。"));
    }

    // VS Code のユーザー設定・ポリシーで、チャットのフックを切っていないか（Copilot のフックを動かすのは VS Code 本体）。
    private static void AnalyzeVsCodeSettings(
        AiNotifyHookInstaller installer,
        AiNotifyDiagnosticsEnvironment environment,
        List<AiNotifyFinding> findings,
        List<AiNotifyCheck> checks)
    {
        if (!Directory.Exists(Path.Combine(installer.HomeDirectory, ".copilot"))
            && string.IsNullOrWhiteSpace(environment.GetEnvironmentVariable("COPILOT_HOME")))
        {
            return;
        }

        var disabled = new List<string>();
        if (environment.AppDataDirectory.Length > 0)
        {
            foreach (var product in new[] { "Code", "Code - Insiders" })
            {
                var settingsPath = Path.Combine(environment.AppDataDirectory, product, "User", "settings.json");
                if (TryParseJsonObject(SafeReadAllText(settingsPath)) is not { } settings) continue;
                foreach (var key in new[] { "chat.useHooks", "chat.hooks.enabled" })
                {
                    if (settings[key] is JsonValue value && value.TryGetValue<bool>(out var enabled) && !enabled)
                    {
                        disabled.Add($"{key}: false（{settingsPath}）");
                    }
                }
            }
        }

        foreach (var hive in new[] { "HKLM", "HKCU" })
        {
            const string subKey = @"SOFTWARE\Policies\Microsoft\VSCode";
            if (environment.ReadPolicyValues(hive, subKey).TryGetValue("ChatHooks", out var value)
                && (value.Trim() == "0" || value.Trim().Equals("false", StringComparison.OrdinalIgnoreCase)))
            {
                disabled.Add($@"ポリシー ChatHooks（{hive}\{subKey}）");
            }
        }

        if (disabled.Count == 0)
        {
            checks.Add(new AiNotifyCheck("VS Code のチャットのフック設定", AiNotifyCheckState.Ok, "切られていません。"));
            return;
        }

        checks.Add(new AiNotifyCheck("VS Code のチャットのフック設定", AiNotifyCheckState.Warning, string.Join("、", disabled) + "。"));
        findings.Add(new AiNotifyFinding("N54", SystemHealthLevel.Warning,
            "VS Code の設定で、チャットのフックが切られています",
            $"{string.Join("、", disabled)}。公式の説明では chat.useHooks はリポジトリとカスタムエージェントのフックだけを止めますが、VS Code の版や会話の種類（ローカルの会話など）によっては ~/.copilot/hooks のフックも動かなくなります。",
            "ユーザー設定なら true に戻すか行を消し、VS Code を開き直してください。ポリシー（ChatHooks）のときは PC の管理者に相談してください。" + DescribeCopilotWatchAlternative(environment)));
    }

    private static void AnalyzeLog(
        AiNotifyDiagnosticsEnvironment environment,
        AiNotifyProbeResults probes,
        IReadOnlyList<AiNotifyHookToolResult> statuses,
        IReadOnlyList<AiToolComponent> components,
        List<AiNotifyFinding> findings,
        List<AiNotifyCheck> checks)
    {
        var summary = SummarizeLog(environment.LogLines, environment.Now.Date);
        var total = summary.Matched + summary.Unmatched + summary.Ignored;
        var installed = statuses.Where(status => status.Status == AiNotifyHookStatus.Installed).ToList();
        var lastText = summary.LastMatched.Length > 0 ? $"最後は {summary.LastMatchedTime} の {summary.LastMatched}" : "スロットに結びついた知らせはありません";
        checks.Add(new AiNotifyCheck("今日届いた AI の知らせ（ログ）",
            summary.UnmatchedDisplay > 0 || total == 0 ? AiNotifyCheckState.Warning : AiNotifyCheckState.Ok,
            $"{total} 件（表示に使った {summary.Matched}・フォルダが合わない {summary.Unmatched}"
            + (summary.Unmatched > 0 ? $"〈うち開始・完了 {summary.UnmatchedDisplay}〉" : string.Empty)
            + $"・使わない種類 {summary.Ignored}）。{lastText}。"));

        // 「昨日までは届いていた」をそのまま確かめられるよう、ツールごとに最後に届いた日時を出す（ログに残っている数日分）。
        var perTool = statuses
            .Where(status => status.Status != AiNotifyHookStatus.ToolMissing)
            .Select(status => $"{status.DisplayName}: " + (summary.LastByTool.TryGetValue(status.Tool, out var last)
                ? FormatLoggedEvent(last, environment.Now)
                : "記録なし"))
            .ToList();
        if (perTool.Count > 0)
        {
            checks.Add(new AiNotifyCheck("ツールごとの最後の知らせ（ログに残っている範囲）", AiNotifyCheckState.Ok, string.Join("／", perTool) + "。"));
        }

        foreach (var component in components)
        {
            checks.Add(new AiNotifyCheck(component.Name, AiNotifyCheckState.Ok,
                $"{component.Version}"
                + (component.UpdatedAt is { } updatedAt ? $"（{FormatTime(updatedAt, environment.Now)} にこの版になりました）" : string.Empty)
                + "。"));
        }

        var slotText = environment.OpenSlots.Count == 0
            ? "なし"
            : string.Join("、", environment.OpenSlots.Select(slot => $"{slot.Name}: {slot.Path}"));
        checks.Add(new AiNotifyCheck("ウィンドウを開いているスロット",
            environment.OpenSlots.Count == 0 ? AiNotifyCheckState.Warning : AiNotifyCheckState.Ok,
            $"{environment.OpenSlots.Count} / {environment.SlotCount}（{slotText}）。"));

        if (summary.UnmatchedDisplay > 0)
        {
            findings.Add(new AiNotifyFinding("N60", summary.Matched == 0 ? SystemHealthLevel.Critical : SystemHealthLevel.Warning,
                $"今日 {summary.UnmatchedDisplay} 件の開始・完了の知らせが、どのスロットのフォルダとも合いませんでした",
                $"知らせはハブに届いていますが、AI が作業しているフォルダが、スロットで開いているフォルダの外です（最後は {summary.LastUnmatchedTime}・{summary.LastUnmatchedCwd}）。いまのスロット: {slotText}。",
                "AI を、カルテットハブのスロットで開いているフォルダ（またはその中のフォルダ）で動かしてください。ネットワークドライブの文字と UNC パス（\\\\server\\...）のように、同じ場所でも書き方が違うと合いません。"));
        }

        if (environment.OpenSlots.Count == 0)
        {
            findings.Add(new AiNotifyFinding("N62", SystemHealthLevel.Warning,
                "ウィンドウを開いているスロットがありません",
                "知らせは、ウィンドウを開いているスロットのフォルダと照合します。スロットにウィンドウが無いと、知らせが届いても表示する先がありません。",
                "カルテットハブから VS Code などを起動するか、開いているウィンドウをスロットへ割り当ててください。"));
        }

        var probeDelivered = probes.PowerShellProbe?.Delivered ?? probes.PipeSelfTestDelivered;
        if (total == 0 && probeDelivered && installed.Count > 0)
        {
            var lastReceived = summary.LastAny is { } lastAny
                ? $"最後に届いたのは {FormatLoggedEvent(lastAny, environment.Now)} の {DisplayNameOf(lastAny.Tool, statuses)} です。"
                : "ログに残っている範囲では、AI ツールからの知らせは 1 件もありません。";
            findings.Add(new AiNotifyFinding("N61", SystemHealthLevel.Warning,
                "AI ツールからの知らせが、今日は 1 件もハブに届いていません",
                $"{lastReceived}受け口・PowerShell の経路・フックの登録は正常で、フックと同じコマンドなら届きます。それでも 0 件なのは、AI ツールがフックを起動していないためです（今日まだ AI を使っていないだけなら問題ありません）。"
                + "考えられるのは、VS Code や AI ツールの更新でフックの扱いが変わった、この PC からは見えない組織の設定（GitHub の組織設定でのプレビュー機能の停止、Claude の管理コンソールからの配布）、Codex の未承認、Grok・Antigravity の開き直し忘れです。",
                "AI に短い指示を出して終わるのを待ち、「再解析」を押してください。それでも 0 件なら、ツールの画面で確かめてください。"
                + "GitHub Copilot（VS Code）: コマンドパレットで「hooks」と入力してチャットのフックの一覧を開き、turtle-ai-quartet-hub のフックが載っているか、「Won't run」（動かない）の表示がないか。"
                + "Claude Code: CLI の /hooks に載っているか。Codex: 「確認した内容」の「Codex のフックの承認」が OK か。"
                + "「確認した内容」の VS Code・拡張機能の版を、通知が届いている PC の版と比べると、更新の影響かどうかを切り分けられます。"));
        }

        // 更新のあとから、そのツールの知らせが止まっている（更新の直前まで届いていた）。
        // 拡張機能は頻繁に更新されるため、しばらく使っていなかったツール（最後の知らせが更新より 3 日以上前）は対象にしない。
        var installedTools = installed.Select(status => status.Tool).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var stalled = components
            .Where(component => component.UpdatedAt is { } updatedAt
                && installedTools.Contains(component.Tool)
                && summary.LastByTool.TryGetValue(component.Tool, out var last)
                && updatedAt > last.At
                && updatedAt - last.At <= StalledAfterUpdateWindow)
            .GroupBy(component => component.Tool)
            .Select(group =>
            {
                var last = summary.LastByTool[group.Key];
                var updates = string.Join("・", group.Select(component => $"{component.Name} {component.Version}（{FormatTime(component.UpdatedAt!.Value, environment.Now)}）"));
                return $"{DisplayNameOf(group.Key, statuses)}: 最後の知らせ {FormatLoggedEvent(last, environment.Now)} → そのあとに更新 {updates}";
            })
            .ToList();
        if (stalled.Count > 0)
        {
            findings.Add(new AiNotifyFinding("N63", SystemHealthLevel.Warning,
                "更新のあとから、知らせが届かなくなったツールがあります",
                $"{string.Join("／", stalled)}。更新の前までは届いていたので、更新でフックの読み込み方や実行のしかたが変わった可能性があります（更新のあとにまだそのツールを使っていないだけなら問題ありません）。",
                "そのツールで短い指示を出してから「再解析」を押してください。届かないままなら、版と N63 を伝えてください。拡張機能なら「別のバージョンをインストール」で 1 つ前の版に戻すと、更新の影響かを切り分けられます。"));
        }
    }

    private static string DisplayNameOf(string tool, IReadOnlyList<AiNotifyHookToolResult> statuses) =>
        statuses.FirstOrDefault(status => string.Equals(status.Tool, tool, StringComparison.OrdinalIgnoreCase))?.DisplayName ?? tool;

    private static string FormatLoggedEvent(AiNotifyLoggedEvent loggedEvent, DateTimeOffset now) =>
        $"{FormatTime(loggedEvent.At, now)}（{loggedEvent.EventName}）";

    // 今日なら「今日 15:21」、それ以外は「12/10 18:32」。年が違えば年も付ける。
    private static string FormatTime(DateTimeOffset value, DateTimeOffset now)
    {
        var local = value.ToOffset(now.Offset);
        var invariant = CultureInfo.InvariantCulture;
        return local.Date == now.Date
            ? "今日 " + local.ToString("HH:mm", invariant)
            : local.Year == now.Year
                ? local.ToString("MM/dd HH:mm", invariant)
                : local.ToString("yyyy/MM/dd HH:mm", invariant);
    }

    // ---------------------------------------------------------------- 版と更新日時

    // VS Code 本体（Copilot を内蔵）と、フックを起動する拡張機能の版・この PC で入れ替わった日時を集める。読み取りだけ。
    internal static List<AiToolComponent> DetectComponents(AiNotifyDiagnosticsEnvironment environment)
    {
        var components = new List<AiToolComponent>();
        var installs = new List<(string Name, string Root)>();
        if (environment.LocalAppDataDirectory.Length > 0)
        {
            installs.Add(("VS Code", Path.Combine(environment.LocalAppDataDirectory, "Programs", "Microsoft VS Code")));
            installs.Add(("VS Code Insiders", Path.Combine(environment.LocalAppDataDirectory, "Programs", "Microsoft VS Code Insiders")));
        }

        if (environment.ProgramFilesDirectory.Length > 0)
        {
            installs.Add(("VS Code", Path.Combine(environment.ProgramFilesDirectory, "Microsoft VS Code")));
            installs.Add(("VS Code Insiders", Path.Combine(environment.ProgramFilesDirectory, "Microsoft VS Code Insiders")));
        }

        foreach (var (name, root) in installs)
        {
            if (FindVsCodeApp(root) is not { } app) continue;

            components.Add(new AiToolComponent("copilot", $"{name} の版（GitHub Copilot を内蔵）",
                ReadJsonVersion(Path.Combine(app.AppDirectory, "package.json")), app.UpdatedAt, root));
            var copilotPackage = Path.Combine(app.AppDirectory, "extensions", "copilot", "package.json");
            if (File.Exists(copilotPackage))
            {
                components.Add(new AiToolComponent("copilot", $"{name} 内蔵の GitHub Copilot Chat の版",
                    ReadJsonVersion(copilotPackage), app.UpdatedAt, Path.GetDirectoryName(copilotPackage)!));
            }
        }

        var knownExtensions = new Dictionary<string, (string Tool, string Name)>(StringComparer.OrdinalIgnoreCase)
        {
            ["github.copilot-chat"] = ("copilot", "GitHub Copilot Chat 拡張の版"),
            ["anthropic.claude-code"] = ("claude", "Claude Code 拡張の版"),
            ["openai.chatgpt"] = ("codex", "Codex 拡張の版")
        };
        foreach (var (folder, suffix) in new[] { (".vscode", string.Empty), (".vscode-insiders", "（Insiders）") })
        {
            var listPath = Path.Combine(environment.HomeDirectory, folder, "extensions", "extensions.json");
            if (TryParseJsonArray(SafeReadAllText(listPath)) is not { } entries) continue;

            foreach (var entry in entries.OfType<JsonObject>())
            {
                var id = entry["identifier"]?["id"] is JsonValue idValue && idValue.TryGetValue<string>(out var idText) ? idText : string.Empty;
                if (!knownExtensions.TryGetValue(id, out var known)) continue;

                var version = entry["version"] is JsonValue versionValue && versionValue.TryGetValue<string>(out var versionText) ? versionText : "不明";
                DateTimeOffset? installedAt = entry["metadata"]?["installedTimestamp"] is JsonValue stamp && stamp.TryGetValue<long>(out var milliseconds)
                    ? DateTimeOffset.FromUnixTimeMilliseconds(milliseconds).ToLocalTime()
                    : null;
                components.Add(new AiToolComponent(known.Tool, known.Name + suffix, version, installedAt, listPath));
            }
        }

        return components;
    }

    // 新しい VS Code は「インストール先\<版ごとのフォルダ>\resources\app」に入り、更新のたびに版ごとのフォルダが増える。
    // いちばん新しく作られたものを今の版とし、そのフォルダの作成日時を更新日時とする（package.json の日時はビルド日時）。
    // 古い配置（インストール先\resources\app）は Code.exe の更新日時を使う。
    private static (string AppDirectory, DateTimeOffset UpdatedAt)? FindVsCodeApp(string root)
    {
        try
        {
            if (!Directory.Exists(root)) return null;

            var candidates = new List<(string, DateTimeOffset)>();
            foreach (var folder in Directory.GetDirectories(root))
            {
                var app = Path.Combine(folder, "resources", "app");
                if (File.Exists(Path.Combine(app, "package.json")))
                {
                    candidates.Add((app, new DateTimeOffset(Directory.GetCreationTime(folder))));
                }
            }

            var legacy = Path.Combine(root, "resources", "app");
            if (File.Exists(Path.Combine(legacy, "package.json")))
            {
                var exe = Directory.GetFiles(root, "Code*.exe").FirstOrDefault();
                candidates.Add((legacy, new DateTimeOffset(File.GetLastWriteTime(exe ?? Path.Combine(legacy, "package.json")))));
            }

            return candidates.Count == 0 ? null : candidates.MaxBy(candidate => candidate.Item2);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    private static string ReadJsonVersion(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            using var document = JsonDocument.Parse(stream, AiNotifyHookInstaller.ReadOptions);
            return document.RootElement.TryGetProperty("version", out var version) && version.ValueKind == JsonValueKind.String
                ? version.GetString() ?? "不明"
                : "不明";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return "不明";
        }
    }

    private static JsonObject? TryParseJsonObject(string text)
    {
        try
        {
            return string.IsNullOrWhiteSpace(text) ? null : JsonNode.Parse(text, documentOptions: AiNotifyHookInstaller.ReadOptions) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static JsonArray? TryParseJsonArray(string text)
    {
        try
        {
            return string.IsNullOrWhiteSpace(text) ? null : JsonNode.Parse(text, documentOptions: AiNotifyHookInstaller.ReadOptions) as JsonArray;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // ---------------------------------------------------------------- 修復

    public static AiNotifyFixOutcome ApplyFixes(AiNotifyHookInstaller installer, AiNotifyDiagnosis diagnosis)
    {
        var kinds = diagnosis.Findings.Select(finding => finding.Fix).Where(kind => kind != AiNotifyFixKind.None).ToHashSet();
        var messages = new List<string>();
        IReadOnlyList<AiNotifyHookToolResult>? installResults = null;

        // 先にフックを書き直してから disableAllHooks を外す。バックアップには「利用者の disableAllHooks が残った内容」が残る。
        if (kinds.Contains(AiNotifyFixKind.ReinstallHooks))
        {
            var before = installer.InspectRegistrations().ToDictionary(report => report.Tool, StringComparer.OrdinalIgnoreCase);
            installResults = installer.Install();
            messages.Add("通知スクリプトと、インストール済みのツールのフック登録を書き直しました。");
            var failed = installResults.Where(result => result.Status == AiNotifyHookStatus.Error).Select(result => result.DisplayName).ToList();
            if (failed.Count > 0)
            {
                messages.Add($"書き直せなかったツール: {string.Join("、", failed)}（設定ファイルを確かめてください）。");
            }

            var codexAfter = installResults.FirstOrDefault(result => result.Tool == "codex");
            if (codexAfter?.Status == AiNotifyHookStatus.Installed
                && (!before.TryGetValue("codex", out var codexBefore) || !codexBefore.IsCurrent))
            {
                messages.Add("Codex は登録が変わったため、承認し直しが必要です。");
            }

            if (installResults.Any(result => result.Tool is "grok" or "antigravity" && result.Status == AiNotifyHookStatus.Installed))
            {
                messages.Add("Grok・Antigravity は、開いているセッションやウィンドウを開き直してください。");
            }
        }

        // Codex の承認はここでは行わない。画面でコマンドを見せ、利用者が認めてから書く（MainWindow.CodexHookApproval.cs）。
        if (kinds.Contains(AiNotifyFixKind.RemoveClaudeDisableAllHooks))
        {
            try
            {
                if (installer.RemoveClaudeDisableAllHooks())
                {
                    messages.Add("Claude Code の disableAllHooks を取り除きました（書き換え前の内容は settings.json.turtle-hub-backup）。");
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
            {
                DiagnosticLog.Write(ex);
                messages.Add($"Claude Code の disableAllHooks を取り除けませんでした: {ex.Message}");
            }
        }

        if (messages.Count == 0 && !kinds.Contains(AiNotifyFixKind.ApproveCodexHooks))
        {
            messages.Add("修復が必要なものはありませんでした。");
        }

        return new AiNotifyFixOutcome(messages, installResults);
    }

    // ---------------------------------------------------------------- 読み取りの補助

    internal sealed record PowerShellCheckResult(
        bool HasData,
        string LanguageMode,
        string Version,
        IReadOnlyList<(string Scope, string Policy)> Policies,
        bool ScriptBlocked,
        bool PipeClassBlocked)
    {
        public bool ConstrainedLanguage =>
            LanguageMode.Equals("ConstrainedLanguage", StringComparison.OrdinalIgnoreCase)
            || LanguageMode.Equals("RestrictedLanguage", StringComparison.OrdinalIgnoreCase)
            || LanguageMode.Equals("NoLanguage", StringComparison.OrdinalIgnoreCase)
            || PipeClassBlocked;

        // グループポリシー（MachinePolicy / UserPolicy）で決められた値は -ExecutionPolicy Bypass より優先される。
        // RemoteSigned はローカルで書いたスクリプトを止めないので、止めるのは AllSigned と Restricted だけ。
        public bool PolicyBlocksScripts =>
            Policies.Any(item => item.Scope is "MachinePolicy" or "UserPolicy"
                && (item.Policy.Equals("AllSigned", StringComparison.OrdinalIgnoreCase)
                    || item.Policy.Equals("Restricted", StringComparison.OrdinalIgnoreCase)));

        public string PolicySummary
        {
            get
            {
                var machine = Policies.FirstOrDefault(item => item.Scope == "MachinePolicy").Policy ?? "不明";
                var user = Policies.FirstOrDefault(item => item.Scope == "UserPolicy").Policy ?? "不明";
                var groupPolicySet = !machine.Equals("Undefined", StringComparison.OrdinalIgnoreCase) && machine != "不明"
                    || !user.Equals("Undefined", StringComparison.OrdinalIgnoreCase) && user != "不明";
                return $"グループポリシー: MachinePolicy={machine}・UserPolicy={user}"
                    + (groupPolicySet ? "（グループポリシーで決められています）" : "（決められていないため -ExecutionPolicy Bypass が効きます）");
            }
        }
    }

    internal static PowerShellCheckResult ParseCheckOutput(AiNotifyProcessRun? scriptRun, AiNotifyProcessRun? commandRun)
    {
        var language = string.Empty;
        var version = string.Empty;
        var policies = new List<(string, string)>();
        var pipeBlocked = false;
        var scriptBlocked = false;

        if (scriptRun is { Started: true })
        {
            var scriptOutput = scriptRun.StandardOutput;
            scriptBlocked = !scriptOutput.Contains("LANG=", StringComparison.Ordinal)
                && (scriptRun.StandardError.Contains("UnauthorizedAccess", StringComparison.OrdinalIgnoreCase)
                    || scriptRun.StandardError.Contains("PSSecurityException", StringComparison.OrdinalIgnoreCase)
                    || scriptRun.StandardError.Contains("about_Execution_Policies", StringComparison.OrdinalIgnoreCase));
        }

        foreach (var run in new[] { scriptRun, commandRun })
        {
            if (run is not { Started: true }) continue;
            foreach (var rawLine in run.StandardOutput.Split('\n'))
            {
                var line = rawLine.Trim();
                if (line.StartsWith("LANG=", StringComparison.Ordinal) && language.Length == 0) language = line[5..];
                else if (line.StartsWith("PSVERSION=", StringComparison.Ordinal) && version.Length == 0) version = line[10..];
                else if (line.StartsWith("PIPECLASS=blocked", StringComparison.Ordinal)) pipeBlocked = true;
                else if (line.StartsWith("POLICY=", StringComparison.Ordinal))
                {
                    var parts = line[7..].Split(':', 2);
                    if (parts.Length == 2 && !policies.Any(item => item.Item1 == parts[0]))
                    {
                        policies.Add((parts[0].Trim(), parts[1].Trim()));
                    }
                }
            }
        }

        return new PowerShellCheckResult(language.Length > 0 || policies.Count > 0, language, version, policies, scriptBlocked, pipeBlocked);
    }

    // Claude Code の managed settings と、Copilot の policy.d が持つ「ユーザーのフックを止める」指定。
    internal static List<string> ReadHookRestrictionFlags(string json, bool includeDisableAllHooks)
    {
        var flags = new List<string>();
        if (string.IsNullOrWhiteSpace(json)) return flags;

        JsonObject? root;
        try
        {
            root = JsonNode.Parse(json, documentOptions: AiNotifyHookInstaller.ReadOptions) as JsonObject;
        }
        catch (JsonException)
        {
            return flags;
        }

        if (root is null) return flags;
        if (IsTrueNode(root["allowManagedHooksOnly"])) flags.Add("allowManagedHooksOnly");
        if (includeDisableAllHooks && IsTrueNode(root["disableAllHooks"])) flags.Add("disableAllHooks");
        var strict = root["strictPluginOnlyCustomization"];
        if (IsTrueNode(strict)
            || strict is JsonArray items && items.Any(item => item is JsonValue value && value.TryGetValue<string>(out var text)
                && text.Equals("hooks", StringComparison.OrdinalIgnoreCase)))
        {
            flags.Add("strictPluginOnlyCustomization");
        }

        return flags;
    }

    private static bool IsTrueNode(JsonNode? node) =>
        node is JsonValue value
        && ((value.TryGetValue<bool>(out var flag) && flag)
            || (value.TryGetValue<string>(out var text) && IsTruthy(text))
            || (value.TryGetValue<int>(out var number) && number == 1));

    private static bool IsTruthy(string? value) =>
        value is not null
        && (value.Trim().Equals("true", StringComparison.OrdinalIgnoreCase) || value.Trim() == "1");

    // config.toml / requirements.toml の [features] hooks = false と allow_managed_hooks_only = true を探す。
    internal static List<string> FindCodexHookRestrictions(string text, bool managed)
    {
        var flags = new List<string>();
        var table = string.Empty;
        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine;
            var comment = line.IndexOf('#');
            if (comment >= 0) line = line[..comment];
            line = line.Trim();
            if (line.Length == 0) continue;
            if (line.StartsWith('['))
            {
                table = line.Trim('[', ']', ' ').Trim('"');
                continue;
            }

            var separator = line.IndexOf('=');
            if (separator <= 0) continue;
            var key = line[..separator].Trim().Trim('"');
            var value = line[(separator + 1)..].Trim().Trim('"').ToLowerInvariant();
            var fullKey = table.Length > 0 ? $"{table}.{key}" : key;
            if (fullKey is "features.hooks" or "features.codex_hooks" && value == "false")
            {
                flags.Add($"{fullKey} = false");
            }
            else if (managed && key == "allow_managed_hooks_only" && value == "true")
            {
                flags.Add("allow_managed_hooks_only = true");
            }
        }

        return flags;
    }

    // 件数は今日の分だけ。UnmatchedDisplay は、合っていれば光を変えたはずの知らせ（開始・応答終了）だけの数。
    // 会話を閉じた（sessionEnd など）知らせは、スロットのフォルダを閉じたあとに届くことが多く、表示には関係しない。
    // LastByTool / LastAny は日付に関係なく、ログに残っている範囲で最後に届いた知らせ（表示に使ったか・合ったかは問わない）。
    internal sealed record AiNotifyLogSummary(
        int Matched,
        int Unmatched,
        int UnmatchedDisplay,
        int Ignored,
        string LastMatched,
        string LastMatchedTime,
        string LastUnmatchedCwd,
        string LastUnmatchedTime,
        IReadOnlyDictionary<string, AiNotifyLoggedEvent> LastByTool,
        AiNotifyLoggedEvent? LastAny);

    internal static AiNotifyLogSummary SummarizeLog(IReadOnlyList<string> lines, DateTime today)
    {
        int matched = 0, unmatched = 0, unmatchedDisplay = 0, ignored = 0;
        string lastMatched = string.Empty, lastMatchedTime = string.Empty, lastUnmatchedCwd = string.Empty, lastUnmatchedTime = string.Empty;
        var lastByTool = new Dictionary<string, AiNotifyLoggedEvent>(StringComparer.OrdinalIgnoreCase);
        AiNotifyLoggedEvent? lastAny = null;
        foreach (var line in lines)
        {
            const string matchedMarker = "] AI event: ";
            const string unmatchedMarker = "] AI event unmatched: ";
            const string ignoredMarker = "] AI event ignored: ";
            string marker;
            int index;
            if ((index = line.IndexOf(matchedMarker, StringComparison.Ordinal)) >= 0) marker = matchedMarker;
            else if ((index = line.IndexOf(unmatchedMarker, StringComparison.Ordinal)) >= 0) marker = unmatchedMarker;
            else if ((index = line.IndexOf(ignoredMarker, StringComparison.Ordinal)) >= 0) marker = ignoredMarker;
            else continue;

            // 行頭の時刻は "O"（カルチャに依存しない）。地域設定の暦に関係なく読む。
            if (!TryReadLineTime(line, out var at)) continue;

            var cwdIndex = line.IndexOf(" cwd=", index, StringComparison.Ordinal);
            var description = (cwdIndex >= 0 ? line[(index + marker.Length)..cwdIndex] : line[(index + marker.Length)..]).Trim();
            var parts = description.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2 && !string.Equals(parts[0], ProbeToolName, StringComparison.OrdinalIgnoreCase))
            {
                var loggedEvent = new AiNotifyLoggedEvent(at, parts[0].ToLowerInvariant(), parts[1]);
                lastByTool[loggedEvent.Tool] = loggedEvent;
                lastAny = loggedEvent;
            }

            if (at.Date != today.Date) continue;

            var time = at.ToString("HH:mm", CultureInfo.InvariantCulture);
            if (marker == matchedMarker)
            {
                matched++;
                lastMatched = line[(index + marker.Length)..].Trim();
                lastMatchedTime = time;
            }
            else if (marker == unmatchedMarker)
            {
                unmatched++;
                if (ClassifyLoggedEvent(description) is AiHookEventKind.Start or AiHookEventKind.Stop)
                {
                    unmatchedDisplay++;
                    lastUnmatchedCwd = cwdIndex >= 0 ? line[(cwdIndex + 5)..].Trim() : string.Empty;
                    lastUnmatchedTime = time;
                }
            }
            else
            {
                ignored++;
            }
        }

        return new AiNotifyLogSummary(matched, unmatched, unmatchedDisplay, ignored, lastMatched, lastMatchedTime,
            lastUnmatchedCwd, lastUnmatchedTime, lastByTool, lastAny);
    }

    // "[2026-12-11T15:21:33.2501953+09:00] [INFO] ..." の時刻。書いたときの時差のまま返す（Date はその時点の日付）。
    private static bool TryReadLineTime(string line, out DateTimeOffset at)
    {
        at = default;
        var close = line.IndexOf(']');
        return line.Length > 1 && line[0] == '[' && close > 1
            && DateTimeOffset.TryParse(line[1..close], CultureInfo.InvariantCulture, DateTimeStyles.None, out at);
    }

    // ログの「tool event (detail) […session]」から、ハブが知らせをどう扱うかを判定し直す。
    private static AiHookEventKind ClassifyLoggedEvent(string description)
    {
        var parts = description.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2) return AiHookEventKind.Unknown;

        var detail = string.Empty;
        var open = description.IndexOf('(');
        var close = open >= 0 ? description.IndexOf(')', open) : -1;
        if (open >= 0 && close > open) detail = description[(open + 1)..close];
        return AiHookEventParser.Classify(parts[1], detail);
    }

    private static string SafeReadAllText(string path)
    {
        try
        {
            return File.Exists(path) ? File.ReadAllText(path) : string.Empty;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return string.Empty;
        }
    }

    private static IEnumerable<string> SafeEnumerateFiles(string folder, string pattern)
    {
        try
        {
            return Directory.Exists(folder)
                ? Directory.GetFiles(folder, pattern).OrderBy(file => file, StringComparer.OrdinalIgnoreCase).ToList()
                : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return [];
        }
    }

    private static string SafeCombine(string root, params string[] parts)
    {
        try
        {
            return Path.IsPathFullyQualified(root) ? Path.Combine([root, .. parts]) : string.Empty;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            return string.Empty;
        }
    }

    private static bool IsSamePath(string first, string second)
    {
        try
        {
            return string.Equals(
                Path.GetFullPath(first.Trim().Trim('"')).TrimEnd('\\', '/'),
                Path.GetFullPath(second).TrimEnd('\\', '/'),
                StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    private static string Shorten(string text)
    {
        var singleLine = string.Join(" ", text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        return singleLine.Length <= 300 ? singleLine : singleLine[..300] + "…";
    }
}
