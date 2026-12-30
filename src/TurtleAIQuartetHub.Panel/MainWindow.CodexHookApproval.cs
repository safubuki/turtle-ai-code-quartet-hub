using System.Windows;
using TurtleAIQuartetHub.Panel.Models;
using TurtleAIQuartetHub.Panel.Services;

namespace TurtleAIQuartetHub.Panel;

// Codex のフックの承認。Codex は、承認していないフックを何も表示せずに読み飛ばすため、登録だけでは作業中・完了が出ない。
// 設定画面を開いたときに承認の状態を Codex に聞き、承認待ちなら案内を出す。
// 承認は、実行されるコマンドを見せたうえで、利用者が「承認する」を押したときだけ行う（自動では承認しない）。
public partial class MainWindow
{
    private const string CodexHookApprovedMessage =
        "Codex のフックを承認しました。開いたままの会話には反映されないため、Codex で新しい会話を始めるか、VS Code のウィンドウを再読み込みしてください。";

    private CodexHookTrustService? _codexHookTrustService;
    private CodexHookTrustReport? _codexHookTrust;
    private CancellationTokenSource? _codexHookTrustCancellation;
    private IReadOnlyList<CodexHookEntry> _codexHooksUnderReview = [];
    private TaskCompletionSource<bool>? _codexHookApprovalCompletion;
    private bool _codexHookApprovalRunning;

    private CodexHookTrustService CodexHookTrust => _codexHookTrustService ??= new CodexHookTrustService(_aiNotifyHookInstaller);

    // Codex の起動に数秒かかるため裏で聞き、分かったところで表示へ反映する。
    private async Task RefreshCodexHookTrustAsync()
    {
        _codexHookTrustCancellation?.Cancel();
        _codexHookTrustCancellation = null;
        if (_aiNotifyHookInstaller.GetStatus().All(status => status.Tool != "codex" || status.Status != AiNotifyHookStatus.Installed))
        {
            ApplyCodexHookTrust(null);
            return;
        }

        var cancellation = new CancellationTokenSource();
        _codexHookTrustCancellation = cancellation;
        try
        {
            var service = CodexHookTrust;
            var report = await Task.Run(() => service.CheckAsync(cancellation.Token), cancellation.Token);
            if (!ReferenceEquals(_codexHookTrustCancellation, cancellation)) return;

            ApplyCodexHookTrust(report);
            DiagnosticLog.Write(LogLevel.Info, $"Codex hook trust: {report.State} ({report.Detail})");
        }
        catch (OperationCanceledException)
        {
            // 新しい確認に置き換わった。
        }
        catch (Exception ex)
        {
            DiagnosticLog.Write(ex);
        }
        finally
        {
            if (ReferenceEquals(_codexHookTrustCancellation, cancellation)) _codexHookTrustCancellation = null;
            cancellation.Dispose();
        }
    }

    private void ApplyCodexHookTrust(CodexHookTrustReport? report)
    {
        _codexHookTrust = report;
        CodexHookApprovalNoticeBorder.Visibility = report?.State == CodexHookTrustState.NeedsApproval ? Visibility.Visible : Visibility.Collapsed;
        RefreshAiNotifySettingsStatus(_aiNotifyHookResults);
    }

    private async void ReviewCodexHooksButton_Click(object sender, RoutedEventArgs e)
    {
        if (_codexHookTrust is not { State: CodexHookTrustState.NeedsApproval } report) return;

        if (await AskCodexHookApprovalAsync(report))
        {
            ShowAiNotifyAccessMessage(CodexHookApprovedMessage);
        }
        else if (ReviewCodexHooksButton.IsVisible)
        {
            ReviewCodexHooksButton.Focus();
        }
    }

    // 承認待ちのフックの中身を見せて、承認するかを尋ねる。承認できたら true、やめたら false。
    private Task<bool> AskCodexHookApprovalAsync(CodexHookTrustReport report)
    {
        CloseCodexHookApprovalDialog(approved: false);
        _codexHooksUnderReview = report.PendingHooks;
        CodexHookApprovalItemsControl.ItemsSource = _codexHooksUnderReview;
        CodexHookApprovalScopeText.Text =
            $"承認するのは、カルテットハブが登録した上の {_codexHooksUnderReview.Count} 件だけです。ほかのフックの承認は変えません。"
            + "承認は Codex の設定（~/.codex/config.toml）に入り、VS Code・CLI・アプリの Codex に共通で効きます。";
        CodexHookApprovalStatusText.Visibility = Visibility.Collapsed;
        SetCodexHookApprovalRunning(false);
        CodexHookApprovalOverlay.Visibility = Visibility.Visible;
        CancelCodexHookApprovalButton.Focus();

        var completion = new TaskCompletionSource<bool>();
        _codexHookApprovalCompletion = completion;
        return completion.Task;
    }

    private async void ConfirmCodexHookApprovalButton_Click(object sender, RoutedEventArgs e)
    {
        if (_codexHookApprovalRunning) return;

        SetCodexHookApprovalRunning(true);
        ShowCodexHookApprovalStatus("Codex に承認を書き込んでいます…");
        CodexHookTrustReport report;
        try
        {
            var service = CodexHookTrust;
            var reviewed = _codexHooksUnderReview;
            report = await Task.Run(() => service.ApproveAsync(reviewed, CancellationToken.None));
        }
        catch (Exception ex)
        {
            DiagnosticLog.Write(ex);
            report = CodexHookTrustReport.Unknown(ex.Message);
        }

        SetCodexHookApprovalRunning(false);
        DiagnosticLog.Write(LogLevel.Info, $"Codex hook approval by user: {report.State} ({report.Detail})");
        if (report.State is CodexHookTrustState.Unknown)
        {
            ShowCodexHookApprovalStatus($"承認できませんでした。{report.Detail} Codex CLI の /hooks でも承認できます。");
            return;
        }

        ApplyCodexHookTrust(report);
        if (report.State == CodexHookTrustState.NeedsApproval)
        {
            // 見せたあとに登録の内容が変わった。古い内容のまま承認せず、今の内容を見せ直す。
            _codexHooksUnderReview = report.PendingHooks;
            CodexHookApprovalItemsControl.ItemsSource = _codexHooksUnderReview;
            ShowCodexHookApprovalStatus("まだ承認待ちのフックがあります。上の内容を確かめて、もう一度押してください。");
            return;
        }

        CloseCodexHookApprovalDialog(approved: true);
    }

    private void CancelCodexHookApprovalButton_Click(object sender, RoutedEventArgs e) => HideCodexHookApprovalDialog();

    // 書き込みの途中では閉じない（承認できたかどうかが分からなくなるため）。
    private void HideCodexHookApprovalDialog()
    {
        if (!_codexHookApprovalRunning) CloseCodexHookApprovalDialog(approved: false);
    }

    private void CloseCodexHookApprovalDialog(bool approved)
    {
        CodexHookApprovalOverlay.Visibility = Visibility.Collapsed;
        CodexHookApprovalItemsControl.ItemsSource = null;
        _codexHooksUnderReview = [];
        var completion = _codexHookApprovalCompletion;
        _codexHookApprovalCompletion = null;
        completion?.TrySetResult(approved);
    }

    private void SetCodexHookApprovalRunning(bool running)
    {
        _codexHookApprovalRunning = running;
        ConfirmCodexHookApprovalButton.IsEnabled = !running;
        CancelCodexHookApprovalButton.IsEnabled = !running;
    }

    private void ShowCodexHookApprovalStatus(string message)
    {
        CodexHookApprovalStatusText.Text = message;
        CodexHookApprovalStatusText.Visibility = Visibility.Visible;
    }
}
