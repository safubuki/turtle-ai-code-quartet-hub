using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using TurtleAIQuartetHub.Panel.Models;

namespace TurtleAIQuartetHub.Panel.Services;

public enum AiNotifyHookStatus
{
    NotInstalled,
    Installed,
    ToolMissing,
    Error
}

public sealed record AiNotifyHookToolResult(string Tool, string DisplayName, AiNotifyHookStatus Status, string Message);

/// <summary>
/// 登録済みのフックが、今の版のハブが書く内容（イベントの一覧と通知スクリプトのパス）と同じか。
/// 解析で「設定済み」でも古い登録や足りないイベントがないかを確かめるために使う。
/// </summary>
public sealed record AiNotifyHookRegistrationReport(
    string Tool,
    string DisplayName,
    string SettingsPath,
    AiNotifyHookStatus Status,
    bool IsCurrent,
    string Detail);

// Claude Code / Codex / GitHub Copilot / Grok / Antigravity のユーザー設定へ、応答の開始・完了をハブへ知らせるフックを足し引きする。
// 既存の設定は残し、ハブが足した項目（通知スクリプトのパスを含むコマンド）だけを扱う。
public sealed class AiNotifyHookInstaller
{
    public const string ScriptFolderName = ".turtle-ai-quartet-hub";
    public const string ScriptFileName = "ai-notify.ps1";
    public const string CopilotHookFileName = "turtle-ai-quartet-hub.json";
    public const string AntigravityHookName = "turtle-ai-quartet-hub";
    public const int SettingsPreviewCharacterLimit = 256 * 1024;
    private const string BackupSuffix = ".turtle-hub-backup";

    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    internal static readonly JsonDocumentOptions ReadOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    // Claude Code / Codex / Grok は同じ形式（event → [{ hooks: [{ type, command, timeout }] }]）。
    // ツールの前後（PreToolUse / PostToolUse）は登録しない。ツールのたびにスクリプトが起動して AI を遅くするうえ、
    // 作業中は時間で片付けないため使い道がない。停止ボタンで終了の知らせが来ない AI は、カードの停止ボタンで止める。
    // 古い版で登録したツールの前後のフックは、起動時の RefreshOwnedFiles で取り除く。
    private static readonly string[] ClaudeEvents = ["UserPromptSubmit", "Stop", "StopFailure", "SessionEnd", "Notification"];
    private static readonly string[] CodexEvents = ["UserPromptSubmit", "Stop", "PermissionRequest", "Interrupt", "SessionEnd"];
    private static readonly string[] CopilotEvents = ["userPromptSubmitted", "agentStop", "errorOccurred", "sessionEnd"];
    // Grok は中断と API エラーを Stop ではなく StopCancelled / StopFailure で知らせる。
    private static readonly string[] GrokEvents = ["UserPromptSubmit", "Stop", "StopFailure", "StopCancelled", "Notification"];
    // Antigravity は名前付きフックの下に平坦なイベント配列（PreInvocation / Stop）を持つ。
    private static readonly string[] AntigravityEvents = ["PreInvocation", "Stop"];
    // @google/gemini-cli のみの環境（~/.gemini/settings.json のみ）と区別するため、Antigravity 固有フォルダの有無を確認する。
    private static readonly string[] AntigravityDataDirectories = ["config", "antigravity", "antigravity-cli", "antigravity-ide"];

    private readonly string _homeDirectory;

    public AiNotifyHookInstaller(string? homeDirectory = null)
    {
        _homeDirectory = string.IsNullOrWhiteSpace(homeDirectory)
            ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
            : homeDirectory;
    }

    // AppData は MSIX 版だとアプリ専用の場所へ振り替えられ、AI ツールから見えないことがあるため、ホーム直下に置く。
    public string ScriptPath => Path.Combine(_homeDirectory, ScriptFolderName, ScriptFileName);

    public string ClaudeSettingsPath => Path.Combine(_homeDirectory, ".claude", "settings.json");

    public string CodexHooksPath => Path.Combine(_homeDirectory, ".codex", "hooks.json");

    public string CopilotHookPath => Path.Combine(_homeDirectory, ".copilot", "hooks", CopilotHookFileName);

    // 専用ファイル名は Copilot と同じ。ほかの ~/.grok/hooks/*.json や config.toml は触らない。
    public string GrokHooksPath => Path.Combine(_homeDirectory, ".grok", "hooks", CopilotHookFileName);

    public string AntigravityHooksPath => Path.Combine(_homeDirectory, ".gemini", "config", "hooks.json");

    public string HomeDirectory => _homeDirectory;

    // 解析で、別の場所（CLAUDE_CONFIG_DIR など）の設定にハブの項目があるかを確かめる。
    // 読み取りだけで、ファイルやフォルダは作らない。読めないときは false。
    public static bool FileHasHubCommand(string path)
    {
        try
        {
            return File.Exists(path) && IsHubCommandText(File.ReadAllText(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    // JSON の形に関係なく、通知スクリプトを呼ぶ文字列が含まれているか（パスの区切りは / でも \ でもよい）。
    private static bool IsHubCommandText(string text) =>
        text.Contains(ScriptFolderName, StringComparison.OrdinalIgnoreCase)
        && text.Contains(ScriptFileName, StringComparison.OrdinalIgnoreCase);

    // 登録済みのフックが、今の版で書く内容と同じかを確かめる。読み取りだけで、ファイルは変えない。
    public IReadOnlyList<AiNotifyHookRegistrationReport> InspectRegistrations(IReadOnlyList<AiNotifyHookToolResult>? statuses = null)
    {
        statuses ??= GetStatus();
        return statuses.Select(Inspect).ToList();

        AiNotifyHookRegistrationReport Inspect(AiNotifyHookToolResult status)
        {
            var path = status.Tool switch
            {
                "claude" => ClaudeSettingsPath,
                "codex" => CodexHooksPath,
                "copilot" => CopilotHookPath,
                "grok" => GrokHooksPath,
                _ => AntigravityHooksPath
            };
            if (status.Status != AiNotifyHookStatus.Installed)
            {
                return new AiNotifyHookRegistrationReport(status.Tool, status.DisplayName, path, status.Status, false, status.Message);
            }

            try
            {
                var detail = status.Tool switch
                {
                    "copilot" => string.Equals(File.ReadAllText(CopilotHookPath), BuildCopilotHookFileText(), StringComparison.Ordinal)
                        ? string.Empty
                        : "専用ファイルの内容が今の版と違います",
                    "antigravity" => DescribeRegistrationDifference(
                        "antigravity", AntigravityEvents, ReadAntigravityHubRegistrations(out var enabled), enabled),
                    _ => DescribeRegistrationDifference(
                        status.Tool, GetExpectedEvents(status.Tool), ReadStandardHubRegistrations(path), enabled: true)
                };
                return new AiNotifyHookRegistrationReport(status.Tool, status.DisplayName, path, status.Status, detail.Length == 0, detail);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                return new AiNotifyHookRegistrationReport(status.Tool, status.DisplayName, path, AiNotifyHookStatus.Error, false, "設定ファイルを読めません");
            }
        }
    }

    internal static IReadOnlyList<string> GetExpectedEvents(string tool) => tool switch
    {
        "claude" => ClaudeEvents,
        "codex" => CodexEvents,
        "copilot" => CopilotEvents,
        "grok" => GrokEvents,
        "antigravity" => AntigravityEvents,
        _ => []
    };

    private string DescribeRegistrationDifference(
        string tool,
        IReadOnlyList<string> expectedEvents,
        IReadOnlyList<(string Event, string Command)> actual,
        bool enabled)
    {
        var expected = expectedEvents.Select(hookEvent => (hookEvent, BuildCommand(tool, hookEvent))).ToHashSet();
        var actualSet = actual.ToHashSet();
        var missing = expectedEvents
            .Where(hookEvent => !actualSet.Contains((hookEvent, BuildCommand(tool, hookEvent))))
            .ToList();
        var stale = actual.Count(item => !expected.Contains(item));
        var duplicated = actual.Count - actualSet.Count;
        var parts = new List<string>();
        if (missing.Count > 0) parts.Add($"足りない知らせ: {string.Join(", ", missing)}");
        if (stale > 0) parts.Add($"古い登録（通知先のパスや知らせの種類が今と違う）: {stale} 件");
        if (duplicated > 0) parts.Add($"重複した登録: {duplicated} 件");
        if (!enabled) parts.Add("ハブのフックが無効（enabled が false）になっています");
        return string.Join("／", parts);
    }

    private static List<(string Event, string Command)> ReadStandardHubRegistrations(string path)
    {
        var result = new List<(string, string)>();
        if (JsonNode.Parse(File.ReadAllText(path), documentOptions: ReadOptions) is not JsonObject root
            || root["hooks"] is not JsonObject hooks)
        {
            return result;
        }

        foreach (var (eventName, node) in hooks)
        {
            if (node is not JsonArray groups) continue;
            foreach (var handler in groups.OfType<JsonObject>()
                         .Select(group => group["hooks"]).OfType<JsonArray>()
                         .SelectMany(handlers => handlers.OfType<JsonObject>()))
            {
                var command = ReadCommand(handler);
                if (IsHubCommand(command)) result.Add((eventName, command!));
            }
        }

        return result;
    }

    private List<(string Event, string Command)> ReadAntigravityHubRegistrations(out bool enabled)
    {
        enabled = true;
        var result = new List<(string, string)>();
        if (JsonNode.Parse(File.ReadAllText(AntigravityHooksPath), documentOptions: ReadOptions) is not JsonObject root)
        {
            return result;
        }

        foreach (var (hookName, hookNode) in root)
        {
            if (hookNode is not JsonObject namedHook) continue;
            var before = result.Count;
            foreach (var (eventName, eventNode) in namedHook)
            {
                if (eventNode is not JsonArray handlers) continue;
                foreach (var handler in handlers.OfType<JsonObject>())
                {
                    var command = ReadCommand(handler);
                    if (IsHubCommand(command)) result.Add((eventName, command!));
                }
            }

            if (result.Count > before
                && namedHook["enabled"] is JsonValue flag && flag.TryGetValue<bool>(out var isEnabled) && !isEnabled)
            {
                enabled = false;
            }
        }

        return result;
    }

    // ~/.claude/settings.json の "disableAllHooks": true は、ハブを含むすべてのフックを止める。
    // 解析の修復から呼び、キーだけを取り除く（ほかの設定は残し、書き換え前の内容を .turtle-hub-backup に残す）。
    public bool RemoveClaudeDisableAllHooks()
    {
        if (!TryLoadRootJsonObject(ClaudeSettingsPath, createIfMissing: false, out var root, out var originalText)
            || root["disableAllHooks"] is not JsonValue value
            || !value.TryGetValue<bool>(out var disabled)
            || !disabled)
        {
            return false;
        }

        root.Remove("disableAllHooks");
        WriteWithBackup(ClaudeSettingsPath, originalText, root.ToJsonString(WriteOptions) + Environment.NewLine);
        return true;
    }

    public static bool ReadDisableAllHooks(string path)
    {
        try
        {
            return File.Exists(path)
                && JsonNode.Parse(File.ReadAllText(path), documentOptions: ReadOptions) is JsonObject root
                && root["disableAllHooks"] is JsonValue value
                && value.TryGetValue<bool>(out var disabled)
                && disabled;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    public bool IsScriptCurrent()
    {
        try
        {
            return File.Exists(ScriptPath)
                && string.Equals(File.ReadAllText(ScriptPath), NotifyScript, StringComparison.Ordinal);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    // 保存先の確認は読み取りだけ。未導入ツールのフォルダやフックを暗黙に作らない。
    // codexHookTrust は、Codex に聞いた承認の状態（まだ聞いていなければ null）。登録済みでも承認待ちなら知らせは届かない。
    public IReadOnlyList<AiNotifyHookLocation> GetSettingsLocations(
        IReadOnlyList<AiNotifyHookToolResult>? statuses = null,
        CodexHookTrustReport? codexHookTrust = null)
    {
        statuses ??= GetStatus();
        return
        [
            Location("claude", "Claude Code", ClaudeSettingsPath, "~/.claude/settings.json"),
            Location("codex", "Codex", CodexHooksPath, "~/.codex/hooks.json"),
            Location("copilot", "GitHub Copilot", CopilotHookPath, $"~/.copilot/hooks/{CopilotHookFileName}"),
            Location("grok", "Grok", GrokHooksPath, $"~/.grok/hooks/{CopilotHookFileName}"),
            Location("antigravity", "Antigravity", AntigravityHooksPath, "~/.gemini/config/hooks.json")
        ];

        AiNotifyHookLocation Location(string tool, string displayName, string path, string displayPath)
        {
            var status = statuses.FirstOrDefault(result => string.Equals(result.Tool, tool, StringComparison.OrdinalIgnoreCase));
            var statusKind = status?.Status ?? AiNotifyHookStatus.Error;
            var statusText = statusKind switch
            {
                AiNotifyHookStatus.Installed => "設定済み",
                AiNotifyHookStatus.NotInstalled => "未設定",
                AiNotifyHookStatus.ToolMissing => "未インストール",
                _ => "設定エラー"
            };
            var statusDetail = status?.Message ?? "設定状態を確認できませんでした。";
            if (tool == "codex" && statusKind == AiNotifyHookStatus.Installed)
            {
                (statusText, statusDetail) = codexHookTrust?.State switch
                {
                    CodexHookTrustState.NeedsApproval => ("設定済み・承認待ち", "承認するまで、Codex はこのフックを動かしません。作業中・完了は表示されません。"),
                    CodexHookTrustState.Disabled => ("設定済み・Codex でオフ", "Codex のフックの画面でオフになっています。作業中・完了は表示されません。"),
                    _ => (statusText, statusDetail)
                };
            }

            var folder = Path.GetDirectoryName(path)!;
            return new AiNotifyHookLocation(tool, displayName, statusKind, statusText,
                statusDetail, path, displayPath, folder,
                Directory.Exists(folder), File.Exists(path));
        }
    }

    public AiNotifyHookSettingsPreview ReadSettingsPreview(AiNotifyHookLocation location)
    {
        ArgumentNullException.ThrowIfNull(location);
        var knownPath = location.Tool switch
        {
            "claude" => ClaudeSettingsPath,
            "codex" => CodexHooksPath,
            "copilot" => CopilotHookPath,
            "grok" => GrokHooksPath,
            "antigravity" => AntigravityHooksPath,
            _ => null
        };
        try
        {
            // UI の保存先モデルが差し替わっても、既知のフック設定以外は読まない。
            if (knownPath is null || !string.Equals(Path.GetFullPath(location.SettingsPath), Path.GetFullPath(knownPath), StringComparison.OrdinalIgnoreCase))
            {
                return new AiNotifyHookSettingsPreview(false, string.Empty, "通知フックの設定ファイルではありません。", false);
            }

            using var stream = new FileStream(knownPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            var buffer = new char[SettingsPreviewCharacterLimit + 1];
            var read = reader.ReadBlock(buffer, 0, buffer.Length);
            var truncated = read > SettingsPreviewCharacterLimit;
            var length = Math.Min(read, SettingsPreviewCharacterLimit);
            // 上限がサロゲートペアの間に来ても、表示文字を壊さない。
            if (truncated && length > 0 && char.IsHighSurrogate(buffer[length - 1]) && char.IsLowSurrogate(buffer[length])) length--;
            return new AiNotifyHookSettingsPreview(true, new string(buffer, 0, length),
                truncated ? $"ファイルが大きいため、先頭 {length:N0} 文字だけを表示しています。" : string.Empty,
                truncated);
        }
        catch (FileNotFoundException)
        {
            return new AiNotifyHookSettingsPreview(false, string.Empty, "設定ファイルはまだありません。フックを設定してから確認してください。", false);
        }
        catch (DirectoryNotFoundException)
        {
            return new AiNotifyHookSettingsPreview(false, string.Empty, "設定フォルダはまだありません。フックを設定してから確認してください。", false);
        }
        catch (UnauthorizedAccessException)
        {
            return new AiNotifyHookSettingsPreview(false, string.Empty, "設定ファイルを読み取る権限がありません。", false);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException)
        {
            return new AiNotifyHookSettingsPreview(false, string.Empty, "設定ファイルを読み取れませんでした。フォルダからファイルの状態を確認してください。", false);
        }
    }

    public IReadOnlyList<AiNotifyHookToolResult> GetStatus()
    {
        return
        [
            ReadStatus("claude", "Claude Code", ClaudeSettingsPath, ".claude", HasStandardHubEntries),
            ReadStatus("codex", "Codex", CodexHooksPath, ".codex", HasStandardHubEntries),
            ReadCopilotStatus(),
            ReadStatus("grok", "Grok", GrokHooksPath, ".grok", HasStandardHubEntries),
            ReadStatus("antigravity", "Antigravity", AntigravityHooksPath, ".gemini", HasAntigravityHubEntries)
        ];
    }

    public IReadOnlyList<AiNotifyHookToolResult> Install()
    {
        WriteScript();
        return
        [
            Run("claude", "Claude Code", ".claude", () => UpdateEventHookFile(ClaudeSettingsPath, "claude", ClaudeEvents, install: true)),
            Run("codex", "Codex", ".codex", () => UpdateEventHookFile(CodexHooksPath, "codex", CodexEvents, install: true)),
            Run("copilot", "GitHub Copilot", ".copilot", WriteCopilotHookFile),
            Run("grok", "Grok", ".grok", () => UpdateEventHookFile(GrokHooksPath, "grok", GrokEvents, install: true)),
            Run("antigravity", "Antigravity", ".gemini", () => UpdateAntigravityHookFile(install: true))
        ];
    }

    public IReadOnlyList<AiNotifyHookToolResult> Uninstall()
    {
        var results = new List<AiNotifyHookToolResult>
        {
            Run("claude", "Claude Code", ".claude", () => UpdateEventHookFile(ClaudeSettingsPath, "claude", ClaudeEvents, install: false)),
            Run("codex", "Codex", ".codex", () => UpdateEventHookFile(CodexHooksPath, "codex", CodexEvents, install: false)),
            Run("copilot", "GitHub Copilot", ".copilot", () =>
            {
                if (File.Exists(CopilotHookPath))
                {
                    File.Delete(CopilotHookPath);
                }
            }),
            Run("grok", "Grok", ".grok", () =>
            {
                UpdateEventHookFile(GrokHooksPath, "grok", GrokEvents, install: false);
                // 空の {} を残すと Grok が読み続ける。ハブの項目だけだった専用ファイルは消す。
                DeleteIfEmptyJsonObject(GrokHooksPath);
            }),
            Run("antigravity", "Antigravity", ".gemini", () =>
            {
                UpdateAntigravityHookFile(install: false);
                // 空の {} を残さない。ほかの名前付きフックが残っているときはファイルを残す。
                DeleteIfEmptyJsonObject(AntigravityHooksPath);
            })
        };

        if (results.All(result => result.Status != AiNotifyHookStatus.Installed))
        {
            TryDeleteScript();
        }

        return results;
    }

    public string BuildCommand(string tool, string hookEvent)
    {
        if (string.Equals(tool, "antigravity", StringComparison.OrdinalIgnoreCase))
        {
            // Antigravity の Windows 実行系は -File "..." の引用符を不正パスとして拒否する。
            // 空白がないときは無引用の / パス、空白があるときは hooks.json 基準の相対パスを使う。
            var unquotedScript = ScriptPath.Any(char.IsWhiteSpace)
                ? $"../../{ScriptFolderName}/{ScriptFileName}"
                : ScriptPath.Replace('\\', '/');
            return $"powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File {unquotedScript} -Tool {tool} -HookEvent {hookEvent}";
        }

        // Claude Code は Windows でも Git Bash 経由で実行するため、パスは / 区切りで引用符に入れる。
        var script = ScriptPath.Replace('\\', '/');
        return $"powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{script}\" -Tool {tool} -HookEvent {hookEvent}";
    }

    public static bool IsHubCommand(string? command)
    {
        return !string.IsNullOrEmpty(command)
            && command.Contains(ScriptFolderName, StringComparison.OrdinalIgnoreCase)
            && command.Contains(ScriptFileName, StringComparison.OrdinalIgnoreCase);
    }

    private bool IsToolInstalled(string tool, string toolFolder)
    {
        if (string.Equals(tool, "antigravity", StringComparison.OrdinalIgnoreCase))
        {
            var geminiRoot = Path.Combine(_homeDirectory, ".gemini");
            return AntigravityDataDirectories.Any(name => Directory.Exists(Path.Combine(geminiRoot, name)));
        }

        return Directory.Exists(Path.Combine(_homeDirectory, toolFolder));
    }

    private AiNotifyHookToolResult Run(string tool, string displayName, string toolFolder, Action action)
    {
        if (!IsToolInstalled(tool, toolFolder))
        {
            return new AiNotifyHookToolResult(tool, displayName, AiNotifyHookStatus.ToolMissing, "未インストール");
        }

        try
        {
            action();
            return tool switch
            {
                "claude" => ReadStatus(tool, displayName, ClaudeSettingsPath, toolFolder, HasStandardHubEntries),
                "codex" => ReadStatus(tool, displayName, CodexHooksPath, toolFolder, HasStandardHubEntries),
                "grok" => ReadStatus(tool, displayName, GrokHooksPath, toolFolder, HasStandardHubEntries),
                "antigravity" => ReadStatus(tool, displayName, AntigravityHooksPath, toolFolder, HasAntigravityHubEntries),
                _ => ReadCopilotStatus()
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            DiagnosticLog.Write(ex);
            return new AiNotifyHookToolResult(tool, displayName, AiNotifyHookStatus.Error, ex.Message);
        }
    }

    private AiNotifyHookToolResult ReadStatus(string tool, string displayName, string path, string toolFolder, Func<JsonObject, bool> hasHubEntries)
    {
        if (!IsToolInstalled(tool, toolFolder))
        {
            return new AiNotifyHookToolResult(tool, displayName, AiNotifyHookStatus.ToolMissing, "未インストール");
        }

        try
        {
            if (!File.Exists(path))
            {
                return new AiNotifyHookToolResult(tool, displayName, AiNotifyHookStatus.NotInstalled, "未設定");
            }

            var root = JsonNode.Parse(File.ReadAllText(path), documentOptions: ReadOptions) as JsonObject;
            var installed = root is not null && hasHubEntries(root);
            return installed && File.Exists(ScriptPath)
                ? new AiNotifyHookToolResult(tool, displayName, AiNotifyHookStatus.Installed, "設定済み")
                : new AiNotifyHookToolResult(tool, displayName, AiNotifyHookStatus.NotInstalled, "未設定");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new AiNotifyHookToolResult(tool, displayName, AiNotifyHookStatus.Error, "設定ファイルを読めません");
        }
    }

    private AiNotifyHookToolResult ReadCopilotStatus()
    {
        if (!Directory.Exists(Path.Combine(_homeDirectory, ".copilot")))
        {
            return new AiNotifyHookToolResult("copilot", "GitHub Copilot", AiNotifyHookStatus.ToolMissing, "未インストール");
        }

        return File.Exists(CopilotHookPath) && File.Exists(ScriptPath)
            ? new AiNotifyHookToolResult("copilot", "GitHub Copilot", AiNotifyHookStatus.Installed, "設定済み")
            : new AiNotifyHookToolResult("copilot", "GitHub Copilot", AiNotifyHookStatus.NotInstalled, "未設定");
    }

    private static bool TryLoadRootJsonObject(string path, bool createIfMissing, out JsonObject root, out string? originalText)
    {
        if (File.Exists(path))
        {
            originalText = File.ReadAllText(path);
            root = string.IsNullOrWhiteSpace(originalText)
                ? new JsonObject()
                : JsonNode.Parse(originalText, documentOptions: ReadOptions) as JsonObject
                    ?? throw new InvalidOperationException($"{path} が JSON オブジェクトではありません");
            return true;
        }

        originalText = null;
        root = new JsonObject();
        return createIfMissing;
    }

    private void UpdateEventHookFile(string path, string tool, IReadOnlyList<string> events, bool install)
    {
        if (!TryLoadRootJsonObject(path, install, out var root, out var originalText))
        {
            return;
        }

        if (root["hooks"] is not null and not JsonObject)
        {
            throw new InvalidOperationException($"{path} の hooks が想定外の形式です");
        }

        var hooks = root["hooks"] as JsonObject ?? new JsonObject();
        var removed = RemoveHubEntries(hooks);
        if (install)
        {
            foreach (var hookEvent in events)
            {
                if (hooks[hookEvent] is not JsonArray groups)
                {
                    if (hooks[hookEvent] is not null)
                    {
                        throw new InvalidOperationException($"{path} の hooks.{hookEvent} が想定外の形式です");
                    }

                    groups = [];
                    hooks[hookEvent] = groups;
                }

                groups.Add(new JsonObject
                {
                    ["hooks"] = new JsonArray
                    {
                        new JsonObject
                        {
                            ["type"] = "command",
                            ["command"] = BuildCommand(tool, hookEvent),
                            ["timeout"] = 10
                        }
                    }
                });
            }
        }
        else if (removed == 0)
        {
            return;
        }

        if (hooks.Count == 0)
        {
            root.Remove("hooks");
        }
        else if (root["hooks"] is null)
        {
            root["hooks"] = hooks;
        }

        WriteWithBackup(path, originalText, root.ToJsonString(WriteOptions) + Environment.NewLine);
    }

    private void UpdateAntigravityHookFile(bool install)
    {
        if (!TryLoadRootJsonObject(AntigravityHooksPath, install, out var root, out var originalText))
        {
            return;
        }

        var removed = RemoveAntigravityHubEntries(root);
        if (install)
        {
            if (root[AntigravityHookName] is not null and not JsonObject)
            {
                throw new InvalidOperationException($"{AntigravityHooksPath} の {AntigravityHookName} が想定外の形式です");
            }

            var hubHook = root[AntigravityHookName] as JsonObject ?? new JsonObject();
            hubHook["enabled"] = true;
            foreach (var hookEvent in AntigravityEvents)
            {
                if (hubHook[hookEvent] is not JsonArray handlers)
                {
                    if (hubHook[hookEvent] is not null)
                    {
                        throw new InvalidOperationException($"{AntigravityHooksPath} の {AntigravityHookName}.{hookEvent} が想定外の形式です");
                    }

                    handlers = [];
                    hubHook[hookEvent] = handlers;
                }

                // Antigravity は PreInvocation / Stop の直下にハンドラ配列を取る（matcher / hooks で包まない）。
                handlers.Add(new JsonObject
                {
                    ["type"] = "command",
                    ["command"] = BuildCommand("antigravity", hookEvent),
                    ["timeout"] = 10
                });
            }

            root[AntigravityHookName] = hubHook;
        }
        else if (removed == 0)
        {
            return;
        }

        WriteWithBackup(AntigravityHooksPath, originalText, root.ToJsonString(WriteOptions) + Environment.NewLine);
    }

    // 古い版のハブが書いた内容を今の内容に揃える。
    // ・共通スクリプトと Copilot の専用フックはハブだけが書くファイルなので書き直す。
    // ・Claude Code / Codex は、すでにハブの項目がある設定だけ、ハブの項目を足し直す（利用者の設定は残し、バックアップも取る）。
    // ファイルやハブの項目が無い（未設定・解除済み）ときは何も作らない。
    public IReadOnlyList<string> RefreshOwnedFiles()
    {
        var refreshed = new List<string>();
        if (!File.Exists(ScriptPath))
        {
            return refreshed;
        }

        TryRefresh(refreshed, "script", () =>
        {
            if (string.Equals(File.ReadAllText(ScriptPath), NotifyScript, StringComparison.Ordinal))
            {
                return false;
            }

            WriteScript();
            return true;
        });
        TryRefresh(refreshed, "claude", () => RefreshHubEvents(ClaudeSettingsPath, "claude", ClaudeEvents));
        TryRefresh(refreshed, "codex", () => RefreshHubEvents(CodexHooksPath, "codex", CodexEvents));
        TryRefresh(refreshed, "copilot", () =>
        {
            if (!File.Exists(CopilotHookPath)
                || string.Equals(File.ReadAllText(CopilotHookPath), BuildCopilotHookFileText(), StringComparison.Ordinal))
            {
                return false;
            }

            WriteCopilotHookFile();
            return true;
        });
        return refreshed;
    }

    // 1 つのツールの設定が読めなくても、ほかのツールの更新は続ける。
    private static void TryRefresh(List<string> refreshed, string name, Func<bool> refresh)
    {
        try
        {
            if (refresh())
            {
                refreshed.Add(name);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            DiagnosticLog.Write(ex);
        }
    }

    // ハブの項目はあるが、登録しているイベントが今の一覧と違う（古い版で設定した）ときだけ足し直す。
    private bool RefreshHubEvents(string path, string tool, IReadOnlyList<string> expectedEvents)
    {
        if (!File.Exists(path)
            || JsonNode.Parse(File.ReadAllText(path), documentOptions: ReadOptions) is not JsonObject root
            || root["hooks"] is not JsonObject hooks)
        {
            return false;
        }

        var hubEvents = hooks
            .Where(pair => pair.Value is JsonArray groups && CountHubHandlers(groups) > 0)
            .Select(pair => pair.Key)
            .ToHashSet(StringComparer.Ordinal);
        if (hubEvents.Count == 0 || hubEvents.SetEquals(expectedEvents))
        {
            return false;
        }

        UpdateEventHookFile(path, tool, expectedEvents, install: true);
        return true;
    }

    private void WriteCopilotHookFile()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(CopilotHookPath)!);
        File.WriteAllText(CopilotHookPath, BuildCopilotHookFileText(), new UTF8Encoding(false));
    }

    private string BuildCopilotHookFileText()
    {
        var hooks = new JsonObject();
        foreach (var hookEvent in CopilotEvents)
        {
            var command = BuildCommand("copilot", hookEvent);
            hooks[hookEvent] = new JsonArray
            {
                new JsonObject
                {
                    ["type"] = "command",
                    ["powershell"] = command,
                    ["command"] = command,
                    ["timeoutSec"] = 10
                }
            };
        }

        var root = new JsonObject
        {
            ["version"] = 1,
            ["hooks"] = hooks
        };

        return root.ToJsonString(WriteOptions) + Environment.NewLine;
    }

    internal static int RemoveHubEntries(JsonObject hooks)
    {
        var removed = 0;
        foreach (var (eventName, node) in hooks.ToList())
        {
            if (node is not JsonArray groups)
            {
                continue;
            }

            for (var groupIndex = groups.Count - 1; groupIndex >= 0; groupIndex--)
            {
                if (groups[groupIndex] is not JsonObject group || group["hooks"] is not JsonArray handlers)
                {
                    continue;
                }

                var count = RemoveMatchingHandlers(handlers);
                removed += count;

                if (handlers.Count == 0)
                {
                    groups.RemoveAt(groupIndex);
                }
            }

            if (groups.Count == 0)
            {
                hooks.Remove(eventName);
            }
        }

        return removed;
    }

    internal static int RemoveAntigravityHubEntries(JsonObject root)
    {
        var removed = 0;
        foreach (var (hookName, hookNode) in root.ToList())
        {
            if (hookNode is not JsonObject namedHook)
            {
                continue;
            }

            var removedInHook = 0;
            foreach (var (eventName, eventNode) in namedHook.ToList())
            {
                if (eventNode is not JsonArray handlers)
                {
                    continue;
                }

                var count = RemoveMatchingHandlers(handlers);
                removed += count;
                removedInHook += count;

                if (handlers.Count == 0)
                {
                    namedHook.Remove(eventName);
                }
            }

            if (removedInHook > 0 && namedHook.All(pair => string.Equals(pair.Key, "enabled", StringComparison.OrdinalIgnoreCase)))
            {
                root.Remove(hookName);
            }
        }

        return removed;
    }

    private static int RemoveMatchingHandlers(JsonArray handlers)
    {
        var removed = 0;
        for (var i = handlers.Count - 1; i >= 0; i--)
        {
            if (handlers[i] is JsonObject handler && IsHubCommand(ReadCommand(handler)))
            {
                handlers.RemoveAt(i);
                removed++;
            }
        }

        return removed;
    }

    private static bool HasStandardHubEntries(JsonObject root) =>
        root["hooks"] is JsonObject hooks && CountHubEntries(hooks) > 0;

    private static bool HasAntigravityHubEntries(JsonObject root) =>
        CountAntigravityHubEntries(root) > 0;

    private static int CountHubEntries(JsonObject hooks)
    {
        return hooks
            .Select(pair => pair.Value)
            .OfType<JsonArray>()
            .Sum(CountHubHandlers);
    }

    private static int CountHubHandlers(JsonArray groups)
    {
        return groups
            .OfType<JsonObject>()
            .Select(group => group["hooks"])
            .OfType<JsonArray>()
            .SelectMany(handlers => handlers.OfType<JsonObject>())
            .Count(handler => IsHubCommand(ReadCommand(handler)));
    }

    private static int CountAntigravityHubEntries(JsonObject root)
    {
        return root
            .Select(pair => pair.Value)
            .OfType<JsonObject>()
            .SelectMany(namedHook => namedHook.Select(pair => pair.Value))
            .OfType<JsonArray>()
            .SelectMany(handlers => handlers.OfType<JsonObject>())
            .Count(handler => IsHubCommand(ReadCommand(handler)));
    }

    private static string? ReadCommand(JsonObject handler)
    {
        return handler["command"] is JsonValue value && value.TryGetValue<string>(out var command) ? command : null;
    }

    private static void WriteWithBackup(string path, string? originalText, string newText)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (originalText is not null)
        {
            File.WriteAllText(path + BackupSuffix, originalText, new UTF8Encoding(false));
        }

        // 途中で失敗しても元の設定を半端に壊さないよう、一時ファイルに書いてから置き換える。
        var temporaryPath = path + ".turtle-hub-tmp";
        File.WriteAllText(temporaryPath, newText, new UTF8Encoding(false));
        File.Move(temporaryPath, path, overwrite: true);
    }

    // 中身が空オブジェクトのときだけ消す。ほかのキーや、同じフォルダの別ファイルは残す。
    private static void DeleteIfEmptyJsonObject(string path)
    {
        if (!File.Exists(path))
        {
            return;
        }

        if (JsonNode.Parse(File.ReadAllText(path), documentOptions: ReadOptions) is JsonObject { Count: 0 })
        {
            File.Delete(path);
        }
    }

    private void WriteScript()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(ScriptPath)!);
        File.WriteAllText(ScriptPath, NotifyScript, new UTF8Encoding(false));
    }

    private void TryDeleteScript()
    {
        try
        {
            if (File.Exists(ScriptPath))
            {
                File.Delete(ScriptPath);
            }

            var folder = Path.GetDirectoryName(ScriptPath)!;
            if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any())
            {
                Directory.Delete(folder);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            DiagnosticLog.Write(ex);
        }
    }

    // Windows PowerShell 5.1 は BOM なし UTF-8 を ANSI として読むため、スクリプトは ASCII だけで書く。
    // $Event は PowerShell の自動変数なので引数名は HookEvent にする。
    internal const string NotifyScript = """
        # Turtle AI Quartet Hub - AI activity notifier (written by the hub; safe to delete via the hub settings).
        # AI tool hooks call this when a prompt starts or a response ends.
        # It only sends the tool name, the event name and the working folder to the running hub.
        # It never changes the AI's behavior: it always prints {} and exits 0.
        param([string]$Tool = '', [string]$HookEvent = '')
        $ErrorActionPreference = 'SilentlyContinue'
        $pipeName = 'TurtleAIQuartetHub.Commands'
        try {
            # Hub not running: finish immediately instead of waiting for the connect timeout.
            if (-not ([System.IO.Directory]::GetFiles('\\.\pipe\') -contains ('\\.\pipe\' + $pipeName))) {
                Write-Output '{}'
                exit 0
            }
            $raw = ''
            if ([Console]::IsInputRedirected) {
                $reader = New-Object System.IO.StreamReader([Console]::OpenStandardInput(), (New-Object System.Text.UTF8Encoding($false)))
                $raw = $reader.ReadToEnd()
            }
            $data = $null
            if ($raw) {
                try { $data = $raw | ConvertFrom-Json } catch { $data = $null }
            }
            $cwd = ''
            $session = ''
            $detail = ''
            if ($data) {
                if ($data.cwd) { $cwd = [string]$data.cwd }
                elseif ($data.workspacePaths) {
                    foreach ($wp in @($data.workspacePaths)) {
                        if ($wp) { $cwd = [string]$wp; break }
                    }
                }
                elseif ($data.workspaceRoot) { $cwd = [string]$data.workspaceRoot }
                elseif ($data.workspace_root) { $cwd = [string]$data.workspace_root }
                if ($data.session_id) { $session = [string]$data.session_id }
                elseif ($data.sessionId) { $session = [string]$data.sessionId }
                elseif ($data.conversationId) { $session = [string]$data.conversationId }
                elseif ($data.conversation_id) { $session = [string]$data.conversation_id }
                if ($data.notification_type) { $detail = [string]$data.notification_type }
                elseif ($data.notificationType) { $detail = [string]$data.notificationType }
                elseif ($data.terminationReason) { $detail = [string]$data.terminationReason }
                elseif ($data.termination_reason) { $detail = [string]$data.termination_reason }
                elseif ($data.reason) { $detail = [string]$data.reason }
                elseif ($data.stop_reason) { $detail = [string]$data.stop_reason }
                elseif ($data.stopReason) { $detail = [string]$data.stopReason }
                elseif ($null -ne $data.recoverable) {
                    if ([bool]$data.recoverable) { $detail = 'recoverable' }
                    else { $detail = 'fatal' }
                }
                if ($HookEvent -eq 'Stop' -and (-not $detail -or $detail -eq 'NO_TOOL_CALL')) {
                    if (($null -ne $data.fullyIdle -and (-not [bool]$data.fullyIdle)) -or ($null -ne $data.fully_idle -and (-not [bool]$data.fully_idle))) {
                        $detail = 'background_tasks_running'
                    }
                }
            }
            if (-not $cwd) { $cwd = (Get-Location).Path }
            $payload = ConvertTo-Json -Compress -InputObject @('--ai-event', $Tool, $HookEvent, $cwd, $session, $detail)
            for ($attempt = 0; $attempt -lt 2; $attempt++) {
                $pipe = $null
                try {
                    $pipe = New-Object System.IO.Pipes.NamedPipeClientStream('.', $pipeName, [System.IO.Pipes.PipeDirection]::Out)
                    $pipe.Connect(400)
                    $writer = New-Object System.IO.StreamWriter($pipe, (New-Object System.Text.UTF8Encoding($false)))
                    $writer.Write($payload)
                    $writer.Flush()
                    $pipe.Dispose()
                    $pipe = $null
                    break
                } catch {
                    if ($pipe) { try { $pipe.Dispose() } catch { } }
                    if ($attempt -eq 0) { Start-Sleep -Milliseconds 30 }
                }
            }
        } catch { }
        Write-Output '{}'
        exit 0

        """;
}
