using TurtleAIQuartetHub.Panel.Services;

// 利用者の panel.log へテストの記録（模擬の例外など）を書かない。
var testLogPath = Path.Combine(Path.GetTempPath(), $"TurtleHub_Tests_{Environment.ProcessId}.log");
DiagnosticLog.RedirectForTests(testLogPath);
AppDomain.CurrentDomain.ProcessExit += (_, _) => File.Delete(testLogPath);

// フォアグラウンドロックの検証で、テスト自身を「最後の入力を注入した別プロセス」として起動する補助モード。
if (args.Length == 1 && args[0] == ForegroundActivationTests.NoOpInputHelperArgument)
{
    return ForegroundActivationTests.InjectNoOpInputAsHelperProcess();
}

// 時間のかかる全件実行を 3 つに分けて同時に走らせるための指定（省略時は全件）。
// core: 画面を出さないロジック / ai: AI の作業通知 / ui: ウィンドウや前面制御を伴うもの（互いに干渉するため 1 プロセスで順に実行する）。
var group = args.FirstOrDefault(arg => arg.StartsWith("--group=", StringComparison.Ordinal))?["--group=".Length..];
if (group is not (null or "core" or "ai" or "ui"))
{
    Console.Error.WriteLine($"不明なグループです: {group}（core・ai・ui のいずれか）");
    return 2;
}

var failures = new List<string>();

if (group is null or "core")
{
await VerifyAsync(
    "既に閉じている HWND は成功し、close を送らない",
    initiallyLive: false,
    requestAccepted: true,
    pollsUntilClosed: null,
    ManagedWindowCloseStatus.AlreadyClosed,
    expectedCloseRequests: 0);

await VerifyAsync(
    "WM_CLOSE 拒否時は管理解除しない結果を返す",
    initiallyLive: true,
    requestAccepted: false,
    pollsUntilClosed: null,
    ManagedWindowCloseStatus.RequestFailed,
    expectedCloseRequests: 1);

await VerifyAsync(
    "遅れて閉じるウィンドウは HWND 消滅後にだけ成功する",
    initiallyLive: true,
    requestAccepted: true,
    pollsUntilClosed: 3,
    ManagedWindowCloseStatus.Closed,
    expectedCloseRequests: 1);

await VerifyAsync(
    "待機期限ちょうどに閉じた HWND も終了済みと判定する",
    initiallyLive: true,
    requestAccepted: true,
    pollsUntilClosed: 4,
    ManagedWindowCloseStatus.Closed,
    expectedCloseRequests: 1);

await VerifyAsync(
    "閉じずに残るウィンドウはタイムアウトになり成功扱いしない",
    initiallyLive: true,
    requestAccepted: true,
    pollsUntilClosed: null,
    ManagedWindowCloseStatus.TimedOut,
    expectedCloseRequests: 1);

VscodeWorkspaceStateTests.Run(failures);
VscodeUserSettingsTests.Run(failures);
VscodeSettingsUnifyTests.Run(failures);
AppConfigTests.Run(failures);
WindowSlotCompactIdeToggleTests.Run(failures);
PanelOrderTests.Run(failures);
StoredSectionReturnTests.Run(failures);
GitHubRepositoryResolverTests.Run(failures);
WindowFocusSynchronizerTests.Run(failures);
SystemMonitorAndCardTitleTests.Run(failures);
await FolderUsageCalculationTests.RunAsync(failures);
await VscodeProcessRecoveryTests.RunAsync(failures);
UserDataReclaimTests.Run(failures);
await CacheStorageReclaimTests.RunAsync(failures);
DiskCleanupTests.Run(failures);
MemoryWarningTests.Run(failures);
TitleBarIndicatorTests.Run(failures);
DataFolderDiagnosticsTests.Run(failures);
}

if (group is null or "ai")
{
await AiActivityTests.RunAsync(failures);
AiHookLocationTests.Run(failures);
await AiNotifyDiagnosticsTests.RunAsync(failures);
await CodexHookTrustTests.RunAsync(failures);
CopilotActivityWatcherTests.Run(failures);
}

if (group is null or "ui")
{
AiOrbitGlowTests.Run(failures);
AiDoneFireflyTests.Run(failures);
ClickStallTests.Run(failures);
await PublishStopPanelTests.RunAsync(failures);
await LaunchPresentationTests.RunAsync(failures);
MinimizeAnimationTests.Run(failures);
RestoreAnimationTests.Run(failures);
MicroDialTests.Run(failures);
ToolTipLayoutTests.Run(failures);
await FocusSwitchBackgroundRestoreTests.RunAsync(failures);
await ForegroundActivationTests.RunAsync(failures);
await ManualMinimizeFocusSwitchTests.RunAsync(failures);
}

if (failures.Count > 0)
{
    foreach (var failure in failures)
    {
        Console.Error.WriteLine($"FAIL: {failure}");
    }

    return 1;
}

Console.WriteLine("Managed window close regression checks passed (5/5).");
Console.WriteLine($"VS Code workspace title matching regression checks passed ({VscodeWorkspaceStateTests.Count}/{VscodeWorkspaceStateTests.Count}).");
Console.WriteLine("VS Code 設定保持の回帰チェックに合格しました (22/22)。");
Console.WriteLine("Application configuration migration regression checks passed (4/4).");
Console.WriteLine("Compact IDE toggle regression checks passed (4/4).");
Console.WriteLine("Panel ordering and persistence regression checks passed (10/10).");
Console.WriteLine($"控え一覧 5列10行・区切り領域復帰チェックに合格しました ({StoredSectionReturnTests.Count}/{StoredSectionReturnTests.Count})。");
Console.WriteLine($"GitHub URL 解決の回帰チェックに合格しました ({GitHubRepositoryResolverTests.Count}/{GitHubRepositoryResolverTests.Count})。");
Console.WriteLine("ウィンドウ直接操作のフォーカス同期チェックに合格しました (12/12)。");
Console.WriteLine($"メインカードタイトル視認性＆システムモニタ回帰チェックに合格しました ({SystemMonitorAndCardTitleTests.Count}/{SystemMonitorAndCardTitleTests.Count})。");
Console.WriteLine("巨大フォルダ・ドライブの使用量計測チェックに合格しました (11/11)。");
Console.WriteLine($"VS Code 終了・復旧の安全性チェックに合格しました ({VscodeProcessRecoveryTests.Count}/{VscodeProcessRecoveryTests.Count})。");
Console.WriteLine("VS Code user-data 回収のリンク保護チェックに合格しました (3/3)。");
Console.WriteLine($"CacheStorage の安全な自動回収チェックに合格しました ({CacheStorageReclaimTests.Count}/{CacheStorageReclaimTests.Count})。");
Console.WriteLine("ディスク整理・ページファイル表示のチェックに合格しました (26/26)。");
Console.WriteLine($"メモリ警告・アイコン色の整合チェックに合格しました ({MemoryWarningTests.Count}/{MemoryWarningTests.Count})。");
Console.WriteLine($"タイトルバーの状態表示・控えのフォルダ変更のチェックに合格しました ({TitleBarIndicatorTests.Count}/{TitleBarIndicatorTests.Count})。");
Console.WriteLine($"容量の解析（診断コード）のチェックに合格しました ({DataFolderDiagnosticsTests.Count}/{DataFolderDiagnosticsTests.Count})。");
Console.WriteLine($"AI の作業通知（状態・スロット特定・フック設定）のチェックに合格しました ({AiActivityTests.Count}/{AiActivityTests.Count})。");
Console.WriteLine($"AI フックの保存先・閲覧チェックに合格しました ({AiHookLocationTests.Count}/{AiHookLocationTests.Count})。");
Console.WriteLine($"AI の作業通知の解析・修復のチェックに合格しました ({AiNotifyDiagnosticsTests.Count}/{AiNotifyDiagnosticsTests.Count})。");
Console.WriteLine($"Codex のフックの承認のチェックに合格しました ({CodexHookTrustTests.Executed}/{CodexHookTrustTests.Executed})。{CodexHookTrustTests.RealCodexNote}");
Console.WriteLine($"VS Code の GitHub Copilot をフックなしで表示する機能のチェックに合格しました ({CopilotActivityWatcherTests.Count}/{CopilotActivityWatcherTests.Count})。");
Console.WriteLine($"AI 作業中 LED 周回エフェクトのチェックに合格しました ({AiOrbitGlowTests.Count}/{AiOrbitGlowTests.Count})。");
Console.WriteLine($"AI 完了ホタル点滅・IDE/CLI 枠切り抜きのチェックに合格しました ({AiDoneFireflyTests.Count}/{AiDoneFireflyTests.Count})。");
Console.WriteLine($"クリックした瞬間に光の動きが止まらないことのチェックに合格しました ({ClickStallTests.Count}/{ClickStallTests.Count})。");
Console.WriteLine($"配布ビルド前のアプリ自動終了チェックに合格しました ({PublishStopPanelTests.Count}/{PublishStopPanelTests.Count})。");
Console.WriteLine($"起動演出・ステルス起動・一斉表示のチェックに合格しました ({LaunchPresentationTests.Count}/{LaunchPresentationTests.Count})。");
Console.WriteLine($"最小化のタスクバー吸い込み演出のチェックに合格しました ({MinimizeAnimationTests.Count}/{MinimizeAnimationTests.Count})。");
Console.WriteLine($"最小化からの復元演出のチェックに合格しました ({RestoreAnimationTests.Count}/{RestoreAnimationTests.Count})。");
Console.WriteLine($"極小表示（円形オービット・ダイヤル）のチェックに合格しました ({MicroDialTests.Count}/{MicroDialTests.Count})。");
Console.WriteLine($"ツールチップの見た目・日本語の折り返しチェックに合格しました ({ToolTipLayoutTests.Count}/{ToolTipLayoutTests.Count})。");
Console.WriteLine($"フォーカス切替時の背面復元・Z順維持チェックに合格しました ({FocusSwitchBackgroundRestoreTests.Count}/{FocusSwitchBackgroundRestoreTests.Count})。");
Console.WriteLine($"フォアグラウンド前面化・ロック突破チェックに合格しました ({ForegroundActivationTests.Count}/{ForegroundActivationTests.Count})。");
Console.WriteLine($"手動最小化後のフォーカス切替チェックに合格しました ({ManualMinimizeFocusSwitchTests.Count}/{ManualMinimizeFocusSwitchTests.Count})。");
return 0;

async Task VerifyAsync(
    string name,
    bool initiallyLive,
    bool requestAccepted,
    int? pollsUntilClosed,
    ManagedWindowCloseStatus expectedStatus,
    int expectedCloseRequests)
{
    var live = initiallyLive;
    var polls = 0;
    var closeRequests = 0;
    var service = new ManagedWindowCloseService(
        _ => live,
        _ =>
        {
            closeRequests++;
            return requestAccepted;
        },
        (_, _) =>
        {
            polls++;
            if (pollsUntilClosed.HasValue && polls >= pollsUntilClosed.Value)
            {
                live = false;
            }

            return Task.CompletedTask;
        },
        timeout: TimeSpan.FromMilliseconds(400),
        pollInterval: TimeSpan.FromMilliseconds(100));

    var result = await service.CloseAndWaitAsync(new IntPtr(42));
    if (result.Status != expectedStatus)
    {
        failures.Add($"{name}: expected={expectedStatus}, actual={result.Status}");
    }

    if (closeRequests != expectedCloseRequests)
    {
        failures.Add($"{name}: close requests expected={expectedCloseRequests}, actual={closeRequests}");
    }
}
