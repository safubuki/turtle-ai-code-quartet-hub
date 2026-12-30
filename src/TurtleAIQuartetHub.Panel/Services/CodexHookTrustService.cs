using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TurtleAIQuartetHub.Panel.Services;

public enum CodexHookTrustState
{
    // Codex 本体が見つからない・応答しない・ハブの登録がないため、承認の状態が分からない。
    Unknown,
    Approved,
    NeedsApproval,

    // 承認はあるが、利用者が Codex の画面でフックを切っている。
    Disabled
}

/// <summary>Codex が読み込んだハブのフック 1 件。Key と CurrentHash は Codex が決めた値で、承認はこの組に対して行う。</summary>
public sealed record CodexHookEntry(string Key, string EventName, string Command, string CurrentHash, bool IsTrusted, bool IsEnabled);

public sealed record CodexHookTrustReport(CodexHookTrustState State, IReadOnlyList<CodexHookEntry> HubHooks, string Detail)
{
    public IReadOnlyList<CodexHookEntry> PendingHooks => HubHooks.Where(hook => !hook.IsTrusted).ToList();

    public static CodexHookTrustReport Unknown(string detail) => new(CodexHookTrustState.Unknown, [], detail);
}

/// <summary>
/// Codex のフックの承認状態を調べ、利用者が画面で認めたときだけ承認する。
/// Codex は、承認していないフックや承認後に内容が変わったフックを、何も表示せずに読み飛ばす。hooks.json に正しく
/// 登録してあっても知らせは届かないため、登録の有無とは別に確かめる。
/// 状態は Codex 本体（codex app-server）の hooks/list に聞き、承認は config/batchWrite で書く。どちらも VS Code の
/// Codex 拡張の「Review hooks」と同じ手順で、ハッシュの計算や config.toml の書き換えをハブでは行わない。
/// </summary>
public sealed class CodexHookTrustService
{
    private static readonly TimeSpan SessionTimeout = TimeSpan.FromSeconds(25);
    private static readonly TimeSpan ExitGrace = TimeSpan.FromSeconds(3);

    // キーには Windows のパスが入る。JavaScript の JSON.stringify と同じく、日本語や ' をそのまま残す。
    private static readonly JsonSerializerOptions KeyPathOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly AiNotifyHookInstaller _installer;
    private readonly Func<string?> _findExecutable;

    public CodexHookTrustService(AiNotifyHookInstaller installer, Func<string?>? findExecutable = null)
    {
        _installer = installer;
        _findExecutable = findExecutable ?? (() => FindCodexExecutable(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            Environment.GetEnvironmentVariable("PATH")));
    }

    /// <summary>今の承認状態。Codex の設定は変えない。</summary>
    public Task<CodexHookTrustReport> CheckAsync(CancellationToken cancellationToken) =>
        RunAsync(ReadReportAsync, cancellationToken);

    /// <summary>
    /// 利用者が画面で確かめたフックを承認し、承認後の状態を返す。
    /// 確かめたあとに内容が変わったフックや、ハブ以外のフックは承認しない。
    /// </summary>
    public Task<CodexHookTrustReport> ApproveAsync(IReadOnlyList<CodexHookEntry> reviewed, CancellationToken cancellationToken) =>
        RunAsync(async (server, token) =>
        {
            var approvable = SelectApprovable(reviewed, await ReadReportAsync(server, token));
            if (approvable.Count > 0)
            {
                await server.RequestAsync("config/batchWrite", BuildApprovalParameters(approvable), token);
            }

            // 書き込みの応答だけでは判断せず、Codex が承認済みとして扱うかを聞き直す。
            return await ReadReportAsync(server, token);
        }, cancellationToken);

    private async Task<CodexHookTrustReport> ReadReportAsync(CodexAppServer server, CancellationToken cancellationToken)
    {
        // 特定のリポジトリのフックを混ぜないよう、一時フォルダを作業フォルダとして聞く。
        var result = await server.RequestAsync(
            "hooks/list", new JsonObject { ["cwds"] = new JsonArray(Path.GetTempPath()) }, cancellationToken);
        return BuildReport(result, _installer);
    }

    // 応答からハブのフックだけを取り出す。~/.codex/hooks.json にあり、今の版のハブが書くコマンドと完全に同じものに限る。
    internal static CodexHookTrustReport BuildReport(JsonNode? hooksListResult, AiNotifyHookInstaller installer)
    {
        var expectedCommands = AiNotifyHookInstaller.GetExpectedEvents("codex")
            .ToDictionary(hookEvent => installer.BuildCommand("codex", hookEvent), StringComparer.Ordinal);
        var hooks = new List<CodexHookEntry>();
        foreach (var hook in (hooksListResult?["data"] as JsonArray ?? [])
                     .Select(entry => entry?["hooks"]).OfType<JsonArray>()
                     .SelectMany(items => items.OfType<JsonObject>()))
        {
            var command = ReadText(hook, "command");
            if (!expectedCommands.TryGetValue(command, out var eventName)
                || !IsSamePath(ReadText(hook, "sourcePath"), installer.CodexHooksPath)
                || ReadText(hook, "key") is not { Length: > 0 } key
                || ReadText(hook, "currentHash") is not { Length: > 0 } hash
                || hooks.Any(known => known.Key == key))
            {
                continue;
            }

            var enabled = hook["enabled"] is not JsonValue flag || !flag.TryGetValue<bool>(out var isEnabled) || isEnabled;
            var trusted = ReadText(hook, "trustStatus") is "trusted" or "managed";
            hooks.Add(new CodexHookEntry(key, eventName, command, hash, trusted, enabled));
        }

        if (hooks.Count == 0)
        {
            return CodexHookTrustReport.Unknown("Codex が読み込んだフックに、ハブの登録がありません。");
        }

        var pending = hooks.Where(hook => !hook.IsTrusted).Select(hook => hook.EventName).ToList();
        if (pending.Count > 0)
        {
            return new CodexHookTrustReport(CodexHookTrustState.NeedsApproval, hooks, $"未承認: {string.Join("、", pending)}");
        }

        var disabled = hooks.Where(hook => !hook.IsEnabled).Select(hook => hook.EventName).ToList();
        return disabled.Count > 0
            ? new CodexHookTrustReport(CodexHookTrustState.Disabled, hooks, $"オフ: {string.Join("、", disabled)}")
            : new CodexHookTrustReport(CodexHookTrustState.Approved, hooks, $"ハブのフック {hooks.Count} 件を承認済みです。");
    }

    // 画面で見せた内容（キー・ハッシュ・コマンド）と、今 Codex が読んでいる内容が同じフックだけを承認の対象にする。
    internal static IReadOnlyList<CodexHookEntry> SelectApprovable(IReadOnlyList<CodexHookEntry> reviewed, CodexHookTrustReport current) =>
        current.PendingHooks
            .Where(hook => reviewed.Any(seen =>
                seen.Key == hook.Key && seen.CurrentHash == hook.CurrentHash && seen.Command == hook.Command))
            .ToList();

    internal static JsonObject BuildApprovalParameters(IReadOnlyList<CodexHookEntry> hooks) => new()
    {
        ["edits"] = new JsonArray(hooks.Select(hook => (JsonNode)new JsonObject
        {
            ["keyPath"] = $"hooks.state.{JsonSerializer.Serialize(hook.Key, KeyPathOptions)}.trusted_hash",
            ["value"] = hook.CurrentHash,
            ["mergeStrategy"] = "upsert"
        }).ToArray()),
        ["reloadUserConfig"] = true
    };

    private async Task<CodexHookTrustReport> RunAsync(
        Func<CodexAppServer, CancellationToken, Task<CodexHookTrustReport>> action,
        CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(SessionTimeout);
        try
        {
            if (_findExecutable() is not { } executable)
            {
                return CodexHookTrustReport.Unknown("Codex の本体（VS Code の拡張機能・CLI）が見つかりません。");
            }

            // ハブがフックを登録したフォルダを、そのまま Codex に読ませる。
            await using var server = CodexAppServer.Start(executable, Path.GetDirectoryName(_installer.CodexHooksPath)!);
            await server.InitializeAsync(timeout.Token);
            return await action(server, timeout.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return CodexHookTrustReport.Unknown($"Codex が {SessionTimeout.TotalSeconds:0} 秒以内に応答しませんでした。");
        }
        catch (Exception ex) when (ex is IOException or Win32Exception or InvalidOperationException or JsonException or UnauthorizedAccessException)
        {
            // hooks/list を持たない古い版の Codex もここに来る。
            DiagnosticLog.Write(LogLevel.Warn, $"Codex hook trust check failed ({ex.GetType().Name}): {ex.Message}");
            return CodexHookTrustReport.Unknown($"Codex に確かめられませんでした: {ex.Message}");
        }
    }

    // VS Code の拡張機能に入っている本体を優先し、なければ npm 版・PATH の codex.exe を使う。
    // Windows アプリ版（WindowsApps）の本体は、ほかのアプリから直接起動できないことがあるため使わない。
    // 承認は ~/.codex/config.toml に入り、どの Codex にも共通で効くので、どの本体に聞いてもよい。
    internal static string? FindCodexExecutable(string homeDirectory, string appDataDirectory, string? path)
    {
        foreach (var editor in new[] { ".vscode", ".vscode-insiders" })
        {
            var found = EnumerateFolders(Path.Combine(homeDirectory, editor, "extensions"), "openai.chatgpt-*")
                .OrderByDescending(folder => folder.CreationTimeUtc)
                .SelectMany(folder => EnumerateFolders(Path.Combine(folder.FullName, "bin"), "windows-*"))
                .Select(folder => Path.Combine(folder.FullName, "codex.exe"))
                .FirstOrDefault(File.Exists);
            if (found is not null) return found;
        }

        var npmPackage = Path.Combine(appDataDirectory, "npm", "node_modules", "@openai", "codex", "node_modules", "@openai");
        var npm = EnumerateFolders(npmPackage, "codex-win32-*")
            .SelectMany(folder => EnumerateFolders(Path.Combine(folder.FullName, "vendor"), "*"))
            .Select(folder => Path.Combine(folder.FullName, "bin", "codex.exe"))
            .FirstOrDefault(File.Exists);
        return npm ?? (path ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(folder => !folder.Contains("WindowsApps", StringComparison.OrdinalIgnoreCase))
            .Select(folder => Path.Combine(folder.Trim('"'), "codex.exe"))
            .FirstOrDefault(File.Exists);
    }

    private static IReadOnlyList<DirectoryInfo> EnumerateFolders(string parent, string pattern)
    {
        try
        {
            return Directory.Exists(parent) ? new DirectoryInfo(parent).GetDirectories(pattern) : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static string ReadText(JsonObject source, string name) =>
        source[name] is JsonValue value && value.TryGetValue<string>(out var text) ? text : string.Empty;

    private static bool IsSamePath(string left, string right)
    {
        try
        {
            return left.Length > 0
                && string.Equals(Path.GetFullPath(left), Path.GetFullPath(right), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    /// <summary>codex app-server との 1 回分のやり取り。標準入出力に 1 行 1 件の JSON を流し、終わったら必ず片付ける。</summary>
    private sealed class CodexAppServer : IAsyncDisposable
    {
        private readonly Process _process;
        private int _lastRequestId;

        private CodexAppServer(Process process) => _process = process;

        public static CodexAppServer Start(string executable, string codexHome)
        {
            var utf8 = new UTF8Encoding(false);
            var startInfo = new ProcessStartInfo(executable)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardInputEncoding = utf8,
                StandardOutputEncoding = utf8,
                StandardErrorEncoding = utf8,
                WorkingDirectory = Path.GetTempPath()
            };
            startInfo.ArgumentList.Add("app-server");
            startInfo.Environment["CODEX_HOME"] = codexHome;
            var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Codex を起動できませんでした。");

            // 標準エラーを読まずにおくと、出力が多いときに Codex が書き込みで止まる。内容は使わない。
            process.ErrorDataReceived += (_, _) => { };
            process.BeginErrorReadLine();
            return new CodexAppServer(process);
        }

        public async Task InitializeAsync(CancellationToken cancellationToken)
        {
            await RequestAsync("initialize", new JsonObject
            {
                ["clientInfo"] = new JsonObject { ["name"] = "turtle_ai_quartet_hub", ["version"] = "1" }
            }, cancellationToken);
            await SendAsync(new JsonObject { ["method"] = "initialized" }, cancellationToken);
        }

        public async Task<JsonNode?> RequestAsync(string method, JsonObject parameters, CancellationToken cancellationToken)
        {
            var id = ++_lastRequestId;
            await SendAsync(new JsonObject { ["id"] = id, ["method"] = method, ["params"] = parameters }, cancellationToken);
            while (await _process.StandardOutput.ReadLineAsync(cancellationToken) is { } line)
            {
                // 応答の前後に、頼んでいない通知（method だけで id が無い）も流れてくる。
                if (string.IsNullOrWhiteSpace(line)
                    || JsonNode.Parse(line) is not JsonObject message
                    || message.ContainsKey("method")
                    || message["id"] is not JsonValue idValue || !idValue.TryGetValue<int>(out var responseId) || responseId != id)
                {
                    continue;
                }

                if (message["error"] is JsonObject error)
                {
                    throw new InvalidOperationException($"{method}: {ReadText(error, "message")}");
                }

                return message["result"];
            }

            throw new IOException($"{method} の応答の前に Codex が終了しました。");
        }

        private async Task SendAsync(JsonObject message, CancellationToken cancellationToken)
        {
            await _process.StandardInput.WriteAsync((message.ToJsonString() + "\n").AsMemory(), cancellationToken);
            await _process.StandardInput.FlushAsync(cancellationToken);
        }

        // 標準入力を閉じると app-server は自分で終わる。終わらないときだけ、自分が起動したプロセスを止める。
        public async ValueTask DisposeAsync()
        {
            try
            {
                _process.StandardInput.Close();
                using var grace = new CancellationTokenSource(ExitGrace);
                await _process.WaitForExitAsync(grace.Token);
            }
            catch (Exception ex) when (ex is OperationCanceledException or IOException or InvalidOperationException)
            {
                try
                {
                    _process.Kill(entireProcessTree: true);
                }
                catch (Exception killError) when (killError is InvalidOperationException or Win32Exception)
                {
                }
            }

            _process.Dispose();
        }
    }
}
