using System.Reflection;
using System.Windows;
using TurtleAIQuartetHub.Panel.Models;
using TurtleAIQuartetHub.Panel.Services;

namespace TurtleAIQuartetHub.Panel;

// 歯車設定「AI の作業通知」の「通知を解析」。作業中・完了が表示されないときに、受け口・PowerShell・各ツールの登録・
// AI ツール側の設定と管理ポリシー・今日のログを確かめ、診断コード（N13 など）で示す。直せるものは修復ボタンで直す。
// 解析そのものは設定ファイルを変えない。試験の知らせはスロットへ渡さない（HandleAiHookEvent の先頭で受け取る）。
public partial class MainWindow
{
    private readonly AiNotifyProbeRegistry _aiNotifyProbeRegistry = new();
    private CancellationTokenSource? _aiNotifyAnalysisCancellation;
    private AiNotifyDiagnosis? _aiNotifyDiagnosis;
    private bool _aiNotifyFixRunning;

    private void AnalyzeAiNotifyButton_Click(object sender, RoutedEventArgs e)
    {
        HideAiHookSettingsPreviewDialog();
        AiNotifyAnalysisFixResultBorder.Visibility = Visibility.Collapsed;
        AiNotifyAnalysisOverlay.Visibility = Visibility.Visible;
        CloseAiNotifyAnalysisDialogButton.Focus();
        StartAiNotifyAnalysis();
    }

    private void RerunAiNotifyAnalysisButton_Click(object sender, RoutedEventArgs e)
    {
        AiNotifyAnalysisFixResultBorder.Visibility = Visibility.Collapsed;
        StartAiNotifyAnalysis();
    }

    private void CloseAiNotifyAnalysisButton_Click(object sender, RoutedEventArgs e) => HideAiNotifyAnalysisDialog();

    private void HideAiNotifyAnalysisDialog()
    {
        if (AiNotifyAnalysisOverlay.Visibility != Visibility.Visible) return;

        CancelAiNotifyAnalysis();
        AiNotifyAnalysisOverlay.Visibility = Visibility.Collapsed;
        if (SettingsOverlay.Visibility == Visibility.Visible && AnalyzeAiNotifyButton.IsVisible)
        {
            AnalyzeAiNotifyButton.Focus();
        }
    }

    // 取り消すだけで破棄はしない。裏の解析がまだトークンを使っているため、破棄は解析を始めた側の finally で行う。
    private void CancelAiNotifyAnalysis()
    {
        _aiNotifyAnalysisCancellation?.Cancel();
        _aiNotifyAnalysisCancellation = null;
    }

    private async void StartAiNotifyAnalysis()
    {
        CancelAiNotifyAnalysis();
        var cancellation = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        _aiNotifyAnalysisCancellation = cancellation;
        _aiNotifyDiagnosis = null;

        AiNotifyAnalysisStatusText.Text = "解析中…（PowerShell で試験の知らせを送っています。数秒〜20 秒ほどかかります）";
        AiNotifyAnalysisResultPanel.Visibility = Visibility.Collapsed;
        SetAiNotifyAnalysisButtonsEnabled(false);

        // スロットの情報は UI スレッドで集め、ファイル・レジストリ・プロセスの確認は裏で行う。
        var slots = _statusStore.Slots.ToList();
        var openSlots = slots
            .Where(slot => slot.WindowHandle != IntPtr.Zero)
            .Select(slot => (slot.Name, Path: GetAiActivityMatchPaths(slot).FirstOrDefault() ?? string.Empty))
            .ToList();
        var installer = _aiNotifyHookInstaller;
        var registry = _aiNotifyProbeRegistry;
        var watchCopilotWithoutHooks = _statusStore.Config.WatchCopilotWithoutHooks;
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            var diagnosis = await Task.Run(async () =>
            {
                var environment = AiNotifyDiagnosticsEnvironment.CreateDefault(installer.HomeDirectory, slots.Count, openSlots, watchCopilotWithoutHooks);
                var probes = await AiNotifyDiagnosticsService.RunProbesAsync(installer, registry, environment, cancellation.Token);
                return AiNotifyDiagnosticsService.Analyze(installer, environment, probes);
            }, cancellation.Token);
            if (!ReferenceEquals(_aiNotifyAnalysisCancellation, cancellation)) return;

            ApplyAiNotifyDiagnosis(diagnosis, stopwatch.Elapsed);
            DiagnosticLog.Write(LogLevel.Info, $"AI notify analysis: {diagnosis.KeywordText}, elapsed={stopwatch.Elapsed.TotalSeconds:0.0}s");
        }
        catch (OperationCanceledException)
        {
            if (ReferenceEquals(_aiNotifyAnalysisCancellation, cancellation))
            {
                AiNotifyAnalysisStatusText.Text = "2 分以内に解析が終わらなかったため中断しました。PowerShell の起動が止まっている可能性があります。";
            }
        }
        catch (Exception ex)
        {
            DiagnosticLog.Write(ex);
            if (ReferenceEquals(_aiNotifyAnalysisCancellation, cancellation))
            {
                AiNotifyAnalysisStatusText.Text = $"解析できませんでした: {ex.Message}";
            }
        }
        finally
        {
            if (ReferenceEquals(_aiNotifyAnalysisCancellation, cancellation))
            {
                _aiNotifyAnalysisCancellation = null;
                SetAiNotifyAnalysisButtonsEnabled(true);
            }

            cancellation.Dispose();
        }
    }

    private void SetAiNotifyAnalysisButtonsEnabled(bool enabled)
    {
        RerunAiNotifyAnalysisButton.IsEnabled = enabled && !_aiNotifyFixRunning;
        CopyAiNotifyAnalysisButton.IsEnabled = enabled && _aiNotifyDiagnosis is not null;
        FixAiNotifyProblemsButton.IsEnabled = enabled && !_aiNotifyFixRunning && _aiNotifyDiagnosis is { FixableCount: > 0 };
    }

    private void ApplyAiNotifyDiagnosis(AiNotifyDiagnosis diagnosis, TimeSpan elapsed)
    {
        _aiNotifyDiagnosis = diagnosis;
        var levelBrush = SystemMonitorService.GetHealthBrush(diagnosis.Level);
        AiNotifyAnalysisConclusionBorder.BorderBrush = levelBrush;
        AiNotifyAnalysisConclusionText.Foreground = levelBrush;
        AiNotifyAnalysisConclusionText.Text = diagnosis.ConclusionText;
        AiNotifyAnalysisSummaryText.Text = diagnosis.FixableCount > 0
            ? $"確認 {diagnosis.Checks.Count} 項目・このうち {diagnosis.FixableCount} 件は「直せる問題を修復」で直せます。"
            : $"確認 {diagnosis.Checks.Count} 項目。" + (diagnosis.Findings.Count > 0 ? "見つかった問題は、下の「対処」の手順で直してください。" : string.Empty);
        AiNotifyAnalysisKeywordText.Text = diagnosis.KeywordText;
        AiNotifyAnalysisFindingsItemsControl.ItemsSource = diagnosis.Findings;
        AiNotifyAnalysisFindingsItemsControl.Visibility = diagnosis.Findings.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        AiNotifyAnalysisChecksItemsControl.ItemsSource = diagnosis.Checks;
        FixAiNotifyProblemsButton.Content = diagnosis.FixableCount > 0 ? $"直せる問題を修復（{diagnosis.FixableCount} 件）" : "直せる問題を修復";
        AiNotifyAnalysisStatusText.Text = $"解析完了（{DateTime.Now:HH:mm:ss}・{elapsed.TotalSeconds:0.0} 秒）";
        AiNotifyAnalysisResultPanel.Visibility = Visibility.Visible;
        AiNotifyAnalysisScrollViewer.ScrollToHome();
    }

    private async void FixAiNotifyProblemsButton_Click(object sender, RoutedEventArgs e)
    {
        if (_aiNotifyDiagnosis is not { FixableCount: > 0 } diagnosis || _aiNotifyFixRunning) return;

        _aiNotifyFixRunning = true;
        SetAiNotifyAnalysisButtonsEnabled(false);
        AiNotifyAnalysisStatusText.Text = "修復しています…";
        AiNotifyFixOutcome outcome;
        try
        {
            var installer = _aiNotifyHookInstaller;
            outcome = await Task.Run(() => AiNotifyDiagnosticsService.ApplyFixes(installer, diagnosis));
            RefreshAiNotifySettingsStatus(outcome.InstallResults);

            // Codex は、登録を書き直したあとも承認し直すまで動かない。承認待ちなら、続けて中身を見せて尋ねる。
            if (diagnosis.Findings.Any(finding => finding.Fix is AiNotifyFixKind.ApproveCodexHooks or AiNotifyFixKind.ReinstallHooks))
            {
                await RefreshCodexHookTrustAsync();
                if (_codexHookTrust is { State: CodexHookTrustState.NeedsApproval } report
                    && AiNotifyAnalysisOverlay.Visibility == Visibility.Visible)
                {
                    var approved = await AskCodexHookApprovalAsync(report);
                    outcome = outcome with
                    {
                        Messages = [.. outcome.Messages, approved ? CodexHookApprovedMessage : "Codex のフックは、まだ承認していません。"]
                    };
                }
            }
        }
        catch (Exception ex)
        {
            DiagnosticLog.Write(ex);
            outcome = new AiNotifyFixOutcome([$"修復できませんでした: {ex.Message}"], null);
        }
        finally
        {
            _aiNotifyFixRunning = false;
        }

        DiagnosticLog.Write(LogLevel.Info, $"AI notify analysis fixes applied: {diagnosis.KeywordText} -> {string.Join(" / ", outcome.Messages)}");
        AiNotifyAnalysisFixResultText.Text = "修復の結果: " + string.Join(" ", outcome.Messages) + " 下は、修復のあとに解析し直した結果です。";
        AiNotifyAnalysisFixResultBorder.Visibility = Visibility.Visible;
        StartAiNotifyAnalysis();
    }

    private void CopyAiNotifyAnalysisButton_Click(object sender, RoutedEventArgs e)
    {
        if (_aiNotifyDiagnosis is not { } diagnosis) return;

        var version = Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "不明";
        try
        {
            Clipboard.SetText(diagnosis.BuildReportText(version));
            AiNotifyAnalysisStatusText.Text = $"解析結果をコピーしました（{DateTime.Now:HH:mm:ss}）。メモやチャットに貼り付けて使えます。";
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            DiagnosticLog.Write(ex);
            AiNotifyAnalysisStatusText.Text = "クリップボードへコピーできませんでした。少し待ってからもう一度押してください。";
        }
    }
}
