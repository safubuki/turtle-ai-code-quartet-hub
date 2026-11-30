using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using TurtleAIQuartetHub.Panel.Models;
using TurtleAIQuartetHub.Panel.Services;

// D を 1 面フォーカス（最大化）→ D のウィンドウの最小化ボタンで手動最小化 → パネルで C をクリック、
// としたときに、C ではなく D がフォーカス表示へ戻ってしまう不具合の回帰チェック。
// 「最大化中に最小化」された窓は、SW_RESTORE で戻すと最大化状態へ復元される。パネル側の処理が
// D をそうやって戻すと、WindowFocusSynchronizer は「最小化→最大化への変化」を手動最大化と判定し、
// C のフォーカスを外して D をフォーカスにしてしまう。
internal static class ManualMinimizeFocusSwitchTests
{
    public const int Count = 2;

    private const int SW_MAXIMIZE = 3;
    private const int SW_MINIMIZE = 6;

    public static async Task RunAsync(List<string> failures)
    {
        await RunCaseAsync("最大化→手動最小化した D を、C のフォーカス切替の背面整列で戻しても最大化を経由せず、D がフォーカスを奪わない", TestBackgroundArrangeRestoresMinimizedMaximizedAsTileAsync, failures);
        await RunCaseAsync("ソース構成：フォーカス切替の下地づくり・フォーカス維持のレイヤー適用で、最小化中の窓を SW_RESTORE で戻さない", TestSourceGuardsAsync, failures);
    }

    private static async Task RunCaseAsync(string name, Func<Task> check, List<string> failures)
    {
        try
        {
            await check();
        }
        catch (Exception ex)
        {
            failures.Add($"手動最小化後のフォーカス切替 [{name}]: {ex.Message}");
        }
    }

    private static async Task TestBackgroundArrangeRestoresMinimizedMaximizedAsTileAsync()
    {
        var arranger = new WindowArranger();
        using var winC = new ForegroundActivationTests.IsolatedTestWindow("C", 40, 40, 360, 240);
        using var winD = new ForegroundActivationTests.IsolatedTestWindow("D", 60, 60, 360, 240);
        var slots = CreateSlots(winC.Handle, winD.Handle);
        var slotC = slots[2];
        var slotD = slots[3];

        // D: 1 面フォーカス（最大化）→ ウィンドウの最小化ボタンで手動最小化、を再現する。
        await PrepareMaximizedThenMinimizedAsync(arranger, winD.Handle);

        // C: パネルからフォーカス表示した直後（最大化済み・フォーカス中）。
        _ = ShowWindowAsync(winC.Handle, SW_MAXIMIZE);
        await WaitUntilAsync(() => IsZoomed(winC.Handle), 500);
        slotC.IsFocused = true;

        var synchronizer = new WindowFocusSynchronizer(arranger.GetWindowState, _ => 0, arranger.IsAbove);
        synchronizer.Observe(slots);

        // 本番の状態更新（約 1 秒ごとの ReconcileExternalWindowFocus）はいつでも走り得るので、
        // 背面整列の間も細かく同期判定を回し、D が一度でも最大化として見えたら失敗にする。
        var sawDMaximized = false;
        var reconcileFocusedD = false;
        using var pollStop = new CancellationTokenSource();
        var poller = Task.Run(async () =>
        {
            while (!pollStop.IsCancellationRequested)
            {
                if (arranger.GetWindowState(winD.Handle) == ManagedWindowState.Maximized)
                {
                    sawDMaximized = true;
                }

                lock (slots)
                {
                    var changes = synchronizer.Reconcile(slots);
                    if (changes.Focused.Contains(slotD))
                    {
                        reconcileFocusedD = true;
                    }
                }

                await Task.Delay(2);
            }
        });

        try
        {
            _ = await arranger.ArrangeExceptBehindFocusAsync(
                slots,
                excludedSlot: slotC,
                gap: 6,
                monitorIndex: 0,
                keepAboveHandle: winC.Handle);
            await Task.Delay(250);
        }
        finally
        {
            pollStop.Cancel();
            await poller;
        }

        if (sawDMaximized || reconcileFocusedD || slotD.IsFocused)
        {
            throw new InvalidOperationException(
                $"背面整列中に D が最大化で復元され、手動最大化として D にフォーカスが移りました (sawMax={sawDMaximized}, focusedD={reconcileFocusedD}/{slotD.IsFocused})。");
        }

        if (!slotC.IsFocused)
        {
            throw new InvalidOperationException("背面整列後に C のフォーカスが外れました。");
        }

        if (arranger.IsMinimized(winD.Handle) || IsZoomed(winD.Handle))
        {
            throw new InvalidOperationException(
                $"D が 4 面の象限（通常状態）へ戻っていません (minimized={arranger.IsMinimized(winD.Handle)}, zoomed={IsZoomed(winD.Handle)})。");
        }
    }

    private static Task TestSourceGuardsAsync()
    {
        var repoRoot = FindRepoRoot();
        var mainWindowText = File.ReadAllText(Path.Combine(repoRoot, "src", "TurtleAIQuartetHub.Panel", "MainWindow.xaml.cs"));

        // C を最大化する前の下地づくり。同じ面の他タイルを手前へ出すが、最小化中の窓を
        // BringToFrontWithoutTopmost（内部で SW_RESTORE）へ渡すと、最大化中に最小化された D が最大化で戻る。
        var backdrop = ExtractMethodBody(mainWindowText, "private void PrepareFocusTransitionBackdrop(");
        if (!backdrop.Contains("IsMinimized(", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("PrepareFocusTransitionBackdrop が最小化中の窓を除外していません。");
        }

        // 「最前面」などのフォーカス維持のレイヤー適用。フォーカスのある面の最小化窓を戻すと同じ誤判定が起きる。
        var layer = ExtractMethodBody(mainWindowText, "private void ApplyLayerPreservingFocusMode(");
        if (!layer.Contains("IsMinimized(", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("ApplyLayerPreservingFocusMode がフォーカス面の最小化窓を除外していません。");
        }

        return Task.CompletedTask;
    }

    private static async Task PrepareMaximizedThenMinimizedAsync(WindowArranger arranger, IntPtr handle)
    {
        _ = ShowWindowAsync(handle, SW_MAXIMIZE);
        await WaitUntilAsync(() => IsZoomed(handle), 500);
        if (!IsZoomed(handle))
        {
            throw new InvalidOperationException("事前条件（D の最大化）を整えられませんでした。");
        }

        _ = ShowWindowAsync(handle, SW_MINIMIZE);
        await WaitUntilAsync(() => arranger.IsMinimized(handle), 500);
        if (!arranger.IsMinimized(handle))
        {
            throw new InvalidOperationException("事前条件（D の最小化）を整えられませんでした。");
        }
    }

    private static WindowSlot[] CreateSlots(IntPtr handleC, IntPtr handleD)
    {
        var slots = Enumerable.Range(0, 4)
            .Select(index => new WindowSlot(new SlotConfig { Name = ((char)('A' + index)).ToString() }))
            .ToArray();
        slots[2].WindowHandle = handleC;
        slots[3].WindowHandle = handleD;
        return slots;
    }

    private static string ExtractMethodBody(string source, string signature)
    {
        var start = source.IndexOf(signature, StringComparison.Ordinal);
        if (start < 0)
        {
            throw new InvalidOperationException($"MainWindow.xaml.cs に '{signature}' が見つかりません。");
        }

        // 次のメンバー宣言（4 スペース字下げの private/public/internal）までを本体とみなす。
        var next = Regex.Match(source[(start + signature.Length)..], @"\n    (private|public|internal|protected) ");
        return next.Success ? source.Substring(start, signature.Length + next.Index) : source[start..];
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "src", "TurtleAIQuartetHub.Panel", "MainWindow.xaml.cs")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("リポジトリルートを検出できませんでした。");
    }

    private static async Task WaitUntilAsync(Func<bool> predicate, int timeoutMs)
    {
        var deadline = DateTimeOffset.UtcNow + TimeSpan.FromMilliseconds(timeoutMs);
        while (!predicate() && DateTimeOffset.UtcNow < deadline)
        {
            await Task.Delay(8);
        }
    }

    [DllImport("user32.dll")]
    private static extern bool ShowWindowAsync(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool IsZoomed(IntPtr hWnd);
}
