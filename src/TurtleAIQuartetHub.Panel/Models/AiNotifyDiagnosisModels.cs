using System.Text;
using System.Windows.Media;
using TurtleAIQuartetHub.Panel.Services;

namespace TurtleAIQuartetHub.Panel.Models;

/// <summary>解析で見つかった問題を、ハブがその場で直せるか。直せるものは「直せる問題を修復」でまとめて直す。</summary>
public enum AiNotifyFixKind
{
    None,

    // 通知スクリプトと、インストール済みツールのフック登録を今の内容で書き直す（「フックを設定」と同じ）。
    ReinstallHooks,

    // ~/.claude/settings.json の "disableAllHooks": true を取り除く（バックアップを残す）。
    RemoveClaudeDisableAllHooks,

    // Codex のフックを承認する。実行されるコマンドを画面で見せ、利用者が「承認する」を押したときだけ書く。
    ApproveCodexHooks
}

/// <summary>確認した項目 1 行の結果。問題がなくても並べ、何を確かめたかを見せる。</summary>
public enum AiNotifyCheckState
{
    Ok,
    Warning,
    Problem,
    Skipped
}

/// <summary>
/// 見つかった問題 1 件。<see cref="Code"/> は口頭で伝えるための記号（N13、N31 など）で、
/// 意味は docs/guides/ai-notify-diagnostics.md の一覧と対応する。番号は変えずに追記していく。
/// </summary>
public sealed record AiNotifyFinding(
    string Code,
    SystemHealthLevel Level,
    string Symptom,
    string Cause,
    string Remedy,
    AiNotifyFixKind Fix = AiNotifyFixKind.None)
{
    public string LevelText => Level == SystemHealthLevel.Critical ? "要対処" : "注意";

    public Brush LevelBrush => SystemMonitorService.GetHealthBrush(Level);

    public bool CanFix => Fix != AiNotifyFixKind.None;

    public string FixText => CanFix ? "修復できます" : string.Empty;
}

public sealed record AiNotifyCheck(string Name, AiNotifyCheckState State, string Result)
{
    public string StateText => State switch
    {
        AiNotifyCheckState.Ok => "OK",
        AiNotifyCheckState.Warning => "注意",
        AiNotifyCheckState.Problem => "問題",
        _ => "—"
    };

    public Brush StateBrush => State switch
    {
        AiNotifyCheckState.Ok => SystemMonitorService.GetHealthBrush(SystemHealthLevel.Normal),
        AiNotifyCheckState.Warning => SystemMonitorService.GetHealthBrush(SystemHealthLevel.Warning),
        AiNotifyCheckState.Problem => SystemMonitorService.GetHealthBrush(SystemHealthLevel.Critical),
        _ => Brushes.Gray
    };
}

public sealed record AiNotifyDiagnosis(
    IReadOnlyList<AiNotifyFinding> Findings,
    IReadOnlyList<AiNotifyCheck> Checks,
    DateTimeOffset AnalyzedAt)
{
    public SystemHealthLevel Level => Findings.Count == 0
        ? SystemHealthLevel.Normal
        : Findings.Max(finding => finding.Level);

    public int FixableCount => Findings.Count(finding => finding.CanFix);

    public string ConclusionText => Level switch
    {
        SystemHealthLevel.Critical => $"通知が届かない原因が見つかりました（{Findings.Count} 件）",
        SystemHealthLevel.Warning => $"注意が必要な点があります（{Findings.Count} 件）",
        _ => "問題は見つかりませんでした"
    };

    /// <summary>口頭で伝える 1 行。例: 「N13・N31」。問題がなければ「問題なし」。</summary>
    public string KeywordText => Findings.Count == 0
        ? "問題なし"
        : string.Join("・", Findings.Select(finding => finding.Code).Distinct(StringComparer.Ordinal));

    /// <summary>「結果をコピー」で渡す全文。別の PC から結果を伝えるときに貼り付けて使う。</summary>
    public string BuildReportText(string appVersion)
    {
        var builder = new StringBuilder();
        builder.AppendLine($"AI の作業通知の解析（{AnalyzedAt.LocalDateTime:yyyy-MM-dd HH:mm:ss}・ハブ {appVersion}）");
        builder.AppendLine($"結論: {ConclusionText}");
        builder.AppendLine($"キーワード: {KeywordText}");
        foreach (var finding in Findings)
        {
            builder.AppendLine();
            builder.AppendLine($"[{finding.Code}] {finding.LevelText}: {finding.Symptom}");
            builder.AppendLine($"  原因: {finding.Cause}");
            builder.AppendLine($"  対処: {finding.Remedy}");
            if (finding.CanFix) builder.AppendLine("  （「直せる問題を修復」で直せます）");
        }

        builder.AppendLine();
        builder.AppendLine("確認した内容:");
        foreach (var check in Checks)
        {
            builder.AppendLine($"  [{check.StateText}] {check.Name}: {check.Result}");
        }

        return builder.ToString();
    }
}

/// <summary>
/// AI ツールが動く土台（VS Code 本体・拡張機能）の版と、この PC で入れ替わった日時。
/// Tool は、その土台がフックを起動するツール（copilot / claude / codex）。更新のあとに知らせが止まったかを見るのに使う。
/// </summary>
public sealed record AiToolComponent(string Tool, string Name, string Version, DateTimeOffset? UpdatedAt, string Source);

/// <summary>ハブのログに残っている AI の知らせ 1 件（時刻・ツール・出来事の名前）。</summary>
public sealed record AiNotifyLoggedEvent(DateTimeOffset At, string Tool, string EventName);

/// <summary>外部プロセス（PowerShell・Git Bash）を 1 回動かした結果。</summary>
public sealed record AiNotifyProcessRun(
    bool Started,
    bool TimedOut,
    int ExitCode,
    TimeSpan Elapsed,
    string StandardOutput,
    string StandardError,
    string StartError)
{
    public static AiNotifyProcessRun NotStarted(string error) =>
        new(false, false, -1, TimeSpan.Zero, string.Empty, string.Empty, error);
}

/// <summary>実際に知らせを送ってみた結果。Run は外部プロセスの結果、Delivered はハブが受け取れたか。</summary>
public sealed record AiNotifyProbe(AiNotifyProcessRun Run, bool Delivered);

/// <summary>解析のうち、実際に動かして確かめる部分の結果。動かさなかった項目は null。</summary>
public sealed record AiNotifyProbeResults(
    bool PipeSelfTestDelivered,
    AiNotifyProbe? PowerShellProbe,
    AiNotifyProcessRun? PowerShellCheck,
    AiNotifyProcessRun? PowerShellCommandCheck,
    string? GitBashPath,
    AiNotifyProbe? GitBashProbe,
    CodexHookTrustReport? CodexHookTrust = null);
